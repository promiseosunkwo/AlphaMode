using AlphaMode.Application.Common.Models;
using AlphaMode.Application.PlayerTournamentRegistrations.DTOs;
using AlphaMode.Application.PlayerTournamentRegistrations.Services;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Leagues;

public sealed partial class LeagueQualificationService
{
    public async Task<Result<Guid>> AcceptPaidTransferTermsAsync(Guid invitation, Guid termsId,
        IQualificationAdministrator identity, TournamentPlayerRegistrationService registration, CancellationToken token = default)
    {
        var user = await identity.GetUserIdAsync();
        if (user is null) return Result<Guid>.Failure("Sign in to confirm your transfer terms.");

        Task<Guid?> ExistingAsync() => (from terms in db.PaidLeagueTransferTerms.AsNoTracking()
            join offer in db.TournamentInvitations on terms.InvitationId equals offer.Id
            join seat in db.LeagueSeatReservations on offer.LeagueSeatReservationId equals seat.Id
            join player in db.Players on seat.PlayerId equals player.Id
            where terms.Id == termsId && terms.InvitationId == invitation && player.UserId == user && terms.CommittedAtUtc != null
            select terms.DestinationRegistrationId).SingleOrDefaultAsync(token);
        var existing = await ExistingAsync();
        if (existing is { } registered) return Result<Guid>.Success(registered, "Transferred");

        var outcome = await ExecutePaidTransferAsync(invitation, user, async (context, ct) =>
        {
            var terms = await LatestTransferTermsAsync(invitation, ct);
            if (terms is null || terms.Id != termsId || terms.OriginalReceiptId != context.Receipt.Id ||
                terms.OriginalCredit != context.Receipt.CreditedAmount || terms.DestinationFee != context.Tournament.EntryFee ||
                terms.DestinationAccountRevisionId != context.Account?.Id || terms.OperatingEntityId != context.Entity)
                return Result<Guid>.Failure("Financial terms or operating-entity verification changed. Review revised terms.");
            var request = await db.LeagueTransferRequests.SingleAsync(x => x.OperationId == invitation, ct);
            var leg = await db.LeagueTransferLegs.SingleAsync(x => x.LeagueTransferRequestId == request.Id, ct);
            if (request.State != LeagueTransferState.Pending || !leg.IsOpen || leg.SourceMembershipId != context.Member.Id)
                return Result<Guid>.Failure("The transfer is no longer pending.");
            var firstConsent = terms.ConsentedAtUtc is null;
            terms.ConsentedAtUtc ??= context.Now;
            leg.ConfirmationSatisfiedAtUtc = terms.ConsentedAtUtc;
            if (firstConsent)
                TransferJournal(context, user, "PaidTierTransferTermsAccepted", "You accepted the approved transfer terms.", new { terms.Id, terms.Revision });

            ManualPaymentRequest? topUp = null;
            Payment? bankPayment = null;
            if (terms.TopUp > 0)
            {
                if (terms.TopUpRequestId is null)
                {
                    var account = context.Account!;
                    var settings = await db.TournamentManualPaymentSettings.SingleAsync(x => x.TournamentId == context.Tournament.Id, ct);
                    var deadline = Min(context.Now.AddHours(settings.PaymentWindowHours), context.Invite.DeadlineAtUtc, context.Seat.ExpiresAtUtc);
                    topUp = new ManualPaymentRequest
                    {
                        SettlementIntent = context.Original.SettlementIntent,
                        PlayerId = context.Player.Id, TournamentId = context.Tournament.Id, LeagueSeatReservationId = context.Seat.Id,
                        ReceivingBankAccountId = account.ReceivingBankAccountId, ReceivingBankAccountRevisionId = account.Id,
                        BankName = account.BankName, BankCode = account.BankCode, AccountNumber = account.AccountNumber,
                        AccountHolder = account.AccountHolder, Currency = "NGN", ExpectedAmount = terms.TopUp,
                        Reference = "AT-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)),
                        IssuedAtUtc = context.Now, PaymentDeadlineUtc = deadline,
                        VerificationHoldUntilUtc = Min(deadline.AddHours(settings.VerificationGraceHours), context.Invite.DeadlineAtUtc, context.Seat.ExpiresAtUtc), Instructions = "Send only the approved Tier 1 transfer top-up."
                    };
                    db.ManualPaymentRequests.Add(topUp);
                    terms.TopUpRequestId = topUp.Id;
                    await db.SaveChangesAsync(ct);
                    return Result<Guid>.Success(topUp.Id, "TopUp");
                }

                topUp = await db.ManualPaymentRequests.SingleAsync(x => x.Id == terms.TopUpRequestId, ct);
                var claim = await db.BankReceiptClaims.SingleOrDefaultAsync(x => x.ManualPaymentRequestId == topUp.Id, ct);
                if (claim is null) return Result<Guid>.Success(topUp.Id, "TopUp");
                if (claim.SettlementProvenance != context.Receipt.SettlementProvenance ||
                    topUp.Status != ManualTransferStatus.Verified || topUp.PlayerId != context.Player.Id ||
                    topUp.TournamentId != context.Tournament.Id || topUp.LeagueSeatReservationId != context.Seat.Id ||
                    topUp.ReceivingBankAccountRevisionId != context.Account!.Id || claim.ReceivingBankAccountId != context.Account.ReceivingBankAccountId ||
                    claim.CreditedAmount != terms.TopUp || claim.Currency != "NGN" || claim.BankPostedAt < topUp.IssuedAtUtc ||
                    claim.BankPostedAt > topUp.PaymentDeadlineUtc || claim.VerifiedAtUtc > (topUp.VerificationHoldUntilUtc ?? topUp.PaymentDeadlineUtc) ||
                    await db.ManualPaymentReconciliationCases.AnyAsync(x => x.BankReceiptClaimId == claim.Id, ct))
                    return Result<Guid>.Failure("The verified top-up requires reconciliation.");
                bankPayment = await db.Payments.SingleAsync(x => x.Id == claim.PaymentId, ct);
                if (bankPayment.Status != PaymentStatus.Completed || bankPayment.Amount != terms.TopUp ||
                    bankPayment.Currency != "NGN" || bankPayment.Method != PaymentMethod.BankTransfer ||
                    bankPayment.PlayerId != context.Player.Id || bankPayment.TournamentId != context.Tournament.Id ||
                    bankPayment.TournamentRegistrationId != null)
                    return Result<Guid>.Failure("The top-up payment is unavailable.");
            }

            var eligibility = await registration.ValidateNewRegistrationAsync(new RegisterPlayerForTournamentRequest
                { PlayerId = context.Player.Id, TournamentId = context.Tournament.Id }, context.Now, ct, applyingOwnedHold: true);
            if (!eligibility.Succeeded) return Result<Guid>.Failure(eligibility.Error!);

            var sourceRegistration = await db.TournamentRegistrations.SingleAsync(x => x.Id == context.Member.TournamentRegistrationId, ct);
            sourceRegistration.Status = TournamentRegistrationStatus.Withdrawn;
            context.Member.State = LeagueMembershipState.Ended;
            context.Member.EndedAtUtc = context.Now;
            // Release the filtered membership uniqueness before inserting the destination under the same transaction.
            await db.SaveChangesAsync(ct);
            var entry = registration.StageRegistration(context.Tournament.Id, context.Player.Id);
            db.LeagueMemberships.Add(new LeagueMembership
            {
                LeagueSeasonId = context.Seat.LeagueSeasonId, LeagueTierId = context.Destination.Id,
                PlayerId = context.Player.Id, TournamentRegistrationId = entry.Id, State = LeagueMembershipState.Active,
                AdmissionSource = LeagueAdmissionSource.Qualification, EffectiveFromUtc = context.Now
            });
            context.Seat.ReleasedAtUtc = context.Now;
            context.Invite.State = LeagueInvitationState.Accepted;
            context.Invite.RespondedAtUtc = context.Now;
            context.Source.RosterRevision++;
            context.Destination.RosterRevision++;
            terms.CommittedAtUtc = context.Now;
            terms.DestinationRegistrationId = entry.Id;
            if (topUp is not null && bankPayment is not null)
            {
                topUp.TournamentRegistrationId = entry.Id;
                topUp.FulfilmentStatus = ManualPaymentFulfilmentStatus.Registered;
                bankPayment.TournamentRegistrationId = entry.Id;
            }
            if (terms.RefundObligation > 0)
            {
                // SQL validates that a transfer obligation references already committed terms within this transaction.
                await db.SaveChangesAsync(ct);
                db.ManualPaymentReconciliationCases.Add(new ManualPaymentReconciliationCase
                {
                    BankReceiptClaimId = context.Receipt.Id, PaidLeagueTransferTermsId = terms.Id,
                    State = ManualPaymentReconciliationState.RefundRequired,
                    OriginalReason = "Refund of unused verified Tier 2 credit after the committed Tier 1 transfer.",
                    CreatedAtUtc = context.Now, UpdatedAtUtc = context.Now
                });
            }
            leg.IsOpen = false;
            leg.EligibilityValidatedAtUtc = leg.PaymentSatisfiedAtUtc = context.Now;
            request.State = LeagueTransferState.Completed;
            request.ResolvedAtUtc = context.Now;
            db.MembershipTransferHistory.Add(new MembershipTransferHistory
            {
                LeagueTransferLegId = leg.Id, AdministratorId = terms.ApprovedBy, Reason = terms.Reason, EffectiveAtUtc = context.Now
            });
            TransferJournal(context, user, "PaidTierTransferCompleted", "Your Tier 1 registration is confirmed.",
                new { terms.Id, terms.CreditAllocation, terms.TopUp, terms.RefundObligation, RegistrationId = entry.Id });
            await db.SaveChangesAsync(ct);
            return Result<Guid>.Success(entry.Id, "Transferred");
        }, token);
        return !outcome.Succeeded && await ExistingAsync() is { } replay
            ? Result<Guid>.Success(replay, "Transferred") : outcome;
    }
}
