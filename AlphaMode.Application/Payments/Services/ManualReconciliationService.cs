using System.Security.Cryptography;
using System.Text;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Leagues;
using AlphaMode.Application.Leagues.Interfaces;
using AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;
using AlphaMode.Application.PlayerTournamentRegistrations.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Payments.Services;

public sealed partial class ManualReconciliationService(IApplicationDbContext db, IManualPaymentAuthorization authorization,
    ITournamentRegistrationLock tournamentLock, ILeagueTransaction leagueLock, TournamentPlayerRegistrationService registration,
    TimeProvider clock) : IManualReconciliationService
{
    public async Task<Result> DecideAsync(Guid receiptId, ManualPaymentReconciliationAction action, string? reason,
        byte[]? version = null, RecordedBankRefund? refund = null, CancellationToken token = default)
    {
        return await DecideCoreAsync(receiptId, action, reason, version, refund, false, token);
    }

    internal Task<Result> RecordPilotRefundAsync(Guid receiptId, byte[] version, RecordedBankRefund refund, CancellationToken token) =>
        DecideCoreAsync(receiptId, ManualPaymentReconciliationAction.RecordRefund, "Independent pilot refund verification",
            version, refund, true, token);

    internal Task<Result> UpdatePilotCaseAsync(Guid receiptId, ManualPaymentReconciliationAction action,
        byte[]? version, CancellationToken token) => action is ManualPaymentReconciliationAction.OpenCase or ManualPaymentReconciliationAction.MarkRefundRequired
            ? DecideCoreAsync(receiptId, action, "Pilot-only reconciliation", version, null, true, token)
            : Task.FromResult(Result.Failure("Unsupported pilot case action."));

    private async Task<Result> DecideCoreAsync(Guid receiptId, ManualPaymentReconciliationAction action, string? reason,
        byte[]? version, RecordedBankRefund? refund, bool simulated, CancellationToken token)
    {
        var actor = await AuthorizedActorAsync();
        if (actor is null) return Result.Failure("Access denied.");
        reason = reason?.Trim();
        if (reason is null || reason.Length is < 1 or > 500 || !Enum.IsDefined(action))
            return Result.Failure("Choose a supported action and enter a reason of up to 500 characters.");

        var target = await (from claim in db.BankReceiptClaims.AsNoTracking()
                            join request in db.ManualPaymentRequests.AsNoTracking() on claim.ManualPaymentRequestId equals request.Id
                            where claim.Id == receiptId
                            select (Guid?)request.TournamentId).SingleOrDefaultAsync(token);
        if (target is null) return Result.Failure("Verified bank credit was not found.");

        var reference = refund?.TransactionReference?.Trim().ToUpperInvariant();
        var institution = refund?.DebitInstitution?.Trim();
        var fingerprint = refund?.DebitFingerprint?.Trim().ToUpperInvariant();
        var currency = refund?.Currency?.Trim().ToUpperInvariant();
        if (refund?.DebitAccountNumber is { } rawNumber)
        {
            var number = string.Concat(rawNumber.Where(c => c != ' ' && c != '-'));
            if (number.Length != 10 || number.Any(c => c is < '0' or > '9') || !string.IsNullOrEmpty(fingerprint))
                return Result.Failure("Enter a valid ten-digit debit account number or its fingerprint.");
            fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(number)));
        }
        var recordingRefund = action == ManualPaymentReconciliationAction.RecordRefund;
        if (recordingRefund && ((reference?.StartsWith("SIM:", StringComparison.Ordinal) == true) != simulated ||
            (institution == "000000") != simulated))
            return Result.Failure("The refund reference does not match this evidence workflow.");
        var inputError = "Independently verify the external debit and enter its bank code, account fingerprint, reference, amount, currency and UTC posting time.";
        if (recordingRefund && (refund is not { IndependentlyConfirmed: true } ||
            reference is null || reference.Length is < 1 or > 150 || reference.Any(char.IsControl) ||
            institution is null || institution.Length != 6 || institution.Any(c => c is < '0' or > '9') ||
            fingerprint is null || fingerprint.Length != 64 || fingerprint.Any(c => !char.IsAsciiHexDigit(c)) ||
            currency is null || currency.Length != 3 || currency.Any(c => c is < 'A' or > 'Z') ||
            refund.Amount <= 0 || decimal.Round(refund.Amount, 2) != refund.Amount ||
            refund.BankPostedAt == default || refund.BankPostedAt.Offset != TimeSpan.Zero || refund.BankPostedAt > clock.GetUtcNow()))
            return Result.Failure(inputError);

        Task<bool> DuplicateAsync(CancellationToken ct) => db.ManualPaymentReconciliationEvents.AsNoTracking().AnyAsync(e =>
            e.Action == ManualPaymentReconciliationAction.RecordRefund && e.DebitBankInstitutionCode == institution &&
            e.DebitAccountNumberFingerprint == fingerprint && e.NormalizedRefundTransactionReference == reference, ct);

        Result<bool> result;
        try
        {
            result = await ManualPaymentTransactions.ExecuteAsync(db, tournamentLock, leagueLock, target.Value, async (tier, ct) =>
            {
                var now = clock.GetUtcNow();
                var claim = await db.BankReceiptClaims.SingleAsync(x => x.Id == receiptId, ct);
                if ((claim.SettlementProvenance == SettlementProvenance.PilotSimulated) != simulated)
                    return Result<bool>.Failure("Use the reconciliation workflow for this settlement provenance.");
                var request = await db.ManualPaymentRequests.SingleAsync(x => x.Id == claim.ManualPaymentRequestId, ct);
                if (recordingRefund && await db.Players.AnyAsync(x => x.Id == request.PlayerId && x.UserId == actor, ct))
                    return Result<bool>.Failure("You cannot record your own refund.");
                var entry = await db.ManualPaymentReconciliationCases.SingleOrDefaultAsync(x => x.BankReceiptClaimId == receiptId, ct);
                var transferRefund = entry?.PaidLeagueTransferTermsId is { } termsId
                    ? await db.PaidLeagueTransferTerms.SingleOrDefaultAsync(x => x.Id == termsId &&
                        x.CommittedAtUtc != null && x.OriginalReceiptId == receiptId && x.RefundObligation > 0, ct)
                    : null;
                var topUpOffer = await (from terms in db.PaidLeagueTransferTerms
                    join offer in db.TournamentInvitations on terms.InvitationId equals offer.Id
                    where terms.TopUpRequestId == request.Id
                    select offer).SingleOrDefaultAsync(ct);
                if (topUpOffer is not null && (action == ManualPaymentReconciliationAction.ResolveByRegistration ||
                    topUpOffer.State == LeagueInvitationState.Pending && topUpOffer.DeadlineAtUtc > now))
                    return Result<bool>.Failure("A transfer top-up cannot independently register a player or be reconciled while its offer is pending.");
                if (entry?.PaidLeagueTransferTermsId != null && (transferRefund is null ||
                    action != ManualPaymentReconciliationAction.RecordRefund))
                    return Result<bool>.Failure("This transfer obligation supports only recording a verified refund.");
                if (request.Status != ManualTransferStatus.Verified || request.TournamentId != target.Value ||
                    (transferRefund is null && (request.FulfilmentStatus != ManualPaymentFulfilmentStatus.ReconciliationRequired || request.TournamentRegistrationId is not null)) ||
                    (transferRefund is not null && (request.FulfilmentStatus != ManualPaymentFulfilmentStatus.Registered || request.TournamentRegistrationId is null)))
                    return Result<bool>.Failure("The verified credit is no longer awaiting reconciliation.");
                var payment = await db.Payments.SingleAsync(x => x.Id == claim.PaymentId, ct);
                if (payment.Status != PaymentStatus.Completed || payment.Method != PaymentMethod.BankTransfer ||
                    payment.TournamentRegistrationId != (transferRefund is null ? null : request.TournamentRegistrationId) || payment.PlayerId != request.PlayerId || payment.TournamentId != request.TournamentId ||
                    payment.Amount != claim.CreditedAmount || payment.Currency != claim.Currency)
                    return Result<bool>.Failure("The linked payment does not match the verified credit.");

                if (action == ManualPaymentReconciliationAction.OpenCase && entry is not null)
                    return Result<bool>.Success(true);
                if (entry is null && action != ManualPaymentReconciliationAction.OpenCase)
                    return Result<bool>.Failure("Open a reconciliation case first.");
                if (entry is not null && (version is null || !entry.Version.SequenceEqual(version)))
                    return Result<bool>.Failure("The case has changed. Refresh its history before deciding.");
                var previous = entry?.State;
                var refunded = entry is null ? 0m : await db.ManualPaymentReconciliationEvents
                    .Where(e => e.ReconciliationCaseId == entry.Id && e.Action == ManualPaymentReconciliationAction.RecordRefund)
                    .SumAsync(e => e.RefundAmount, ct) ?? 0m;
                var remaining = (transferRefund?.RefundObligation ?? claim.CreditedAmount) - refunded;
                ManualPaymentReconciliationState state;
                var tournament = await db.Tournaments.SingleAsync(x => x.Id == request.TournamentId, ct);

                switch (action)
                {
                    case ManualPaymentReconciliationAction.OpenCase:
                        state = ManualPaymentReconciliationState.Open;
                        entry = new ManualPaymentReconciliationCase
                        {
                            BankReceiptClaimId = receiptId, CreatedAtUtc = now,
                            OriginalReason = await OriginalReasonAsync(request.Id, ct)
                        };
                        db.ManualPaymentReconciliationCases.Add(entry);
                        break;
                    case ManualPaymentReconciliationAction.MarkRefundRequired when previous == ManualPaymentReconciliationState.Open:
                        state = ManualPaymentReconciliationState.RefundRequired;
                        break;
                    case ManualPaymentReconciliationAction.RecordRefund when previous is ManualPaymentReconciliationState.RefundRequired
                        or ManualPaymentReconciliationState.PartiallyRefunded:
                        if (refund!.Currency is null || currency != claim.Currency || refund.Amount > remaining ||
                            refund.BankPostedAt < claim.BankPostedAt || refund.BankPostedAt > now)
                            return Result<bool>.Failure("The refund must match the credit currency, posting timeline and remaining balance.");
                        if (await DuplicateAsync(ct))
                            return Result<bool>.Failure("That refund reference is already recorded for this debit account.");
                        remaining -= refund.Amount;
                        state = remaining == 0m ? ManualPaymentReconciliationState.Refunded : ManualPaymentReconciliationState.PartiallyRefunded;
                        if (remaining == 0m && transferRefund is null) request.FulfilmentStatus = ManualPaymentFulfilmentStatus.Closed;
                        break;
                    case ManualPaymentReconciliationAction.ResolveByRegistration when refunded == 0 &&
                        previous is ManualPaymentReconciliationState.Open or ManualPaymentReconciliationState.RefundRequired:
                        var blocked = await FulfilAsync(request, claim, payment, tournament, tier, now, ct);
                        if (blocked is not null) return Result<bool>.Failure(blocked);
                        state = ManualPaymentReconciliationState.ResolvedByRegistration;
                        remaining = 0;
                        break;
                    default:
                        return Result<bool>.Failure("This case state does not allow that action.");
                }

                entry!.State = state;
                entry.UpdatedAtUtc = now;
                var item = new ManualPaymentReconciliationEvent
                {
                    ReconciliationCaseId = entry.Id, AdministratorId = actor, Action = action, Reason = reason,
                    RecordedAtUtc = now, PreviousState = previous, ResultingState = state
                };
                if (recordingRefund)
                {
                    item.RefundAmount = refund!.Amount;
                    item.RefundCurrency = currency;
                    item.RefundBankPostedAtUtc = refund.BankPostedAt;
                    item.NormalizedRefundTransactionReference = reference;
                    item.DebitBankInstitutionCode = institution;
                    item.DebitAccountNumberFingerprint = fingerprint;
                }
                db.ManualPaymentReconciliationEvents.Add(item);
                var recipient = await db.Players.Where(x => x.Id == request.PlayerId).Select(x => x.UserId).SingleAsync(ct);
                var message = state switch
                {
                    ManualPaymentReconciliationState.Refunded => "Your tournament payment refund has been recorded in full.",
                    ManualPaymentReconciliationState.PartiallyRefunded => "A partial refund of your tournament payment has been recorded.",
                    ManualPaymentReconciliationState.ResolvedByRegistration => "Your tournament registration is confirmed. Follow the tournament check-in instructions.",
                    ManualPaymentReconciliationState.RefundRequired => "Your tournament payment is marked for refund.",
                    _ => "Your tournament payment is under reconciliation review."
                };
                if (claim.SettlementProvenance == SettlementProvenance.PilotSimulated)
                    message = "Your simulated reconciliation case was updated. No funds moved.";
                ManualPaymentJournal.Stage(db, "ManualPaymentReconciliation", nameof(ManualPaymentReconciliationCase), entry.Id,
                    actor, new { ReceiptId = receiptId, PaymentId = payment.Id, request.TournamentId, EventId = item.Id, Action = action.ToString(),
                        Previous = previous?.ToString(), State = state.ToString(), Provenance = claim.SettlementProvenance.ToString(), item.RefundAmount, item.RefundCurrency, Remaining = remaining },
                    recipient, "Tournament payment update", message, now);
                await db.SaveChangesAsync(ct);
                return Result<bool>.Success(true);
            }, token);
        }
        catch (DbUpdateException)
        {
            result = Result<bool>.Failure("The case could not be saved. Refresh before trying again.");
        }
        if (!result.Succeeded && recordingRefund && await DuplicateAsync(token))
            return Result.Failure("That refund reference is already recorded for this debit account.");
        return result.Succeeded ? Result.Success() : Result.Failure(result.Error!);
    }

    private async Task<string?> FulfilAsync(ManualPaymentRequest request, BankReceiptClaim credit, Payment payment, Tournament tournament,
        LeagueTier? tier, DateTimeOffset now, CancellationToken token)
    {
        await ManualPaymentExpiry.ReleaseExpiredAsync(db, tournament.Id, tier, now, token);
        var blocked = await ManualRegistrationFulfilment.TryRegisterReleasedAsync(db, registration, request, tournament, tier,
            credit.CreditedAmount, credit.Currency, now, token);
        if (blocked is null) payment.TournamentRegistrationId = request.TournamentRegistrationId;
        return blocked;
    }

    private Task<string?> AuthorizedActorAsync() => authorization.GetAuthorizedActorIdAsync(ManualPaymentPermission.ReconcileReceipts);
}
