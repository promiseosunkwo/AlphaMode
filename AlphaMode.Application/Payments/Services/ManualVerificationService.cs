using System.Text.Json;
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

public sealed partial class ManualVerificationService(IApplicationDbContext db, IManualPaymentAuthorization authorization,
    ITournamentRegistrationLock tournamentLock, ILeagueTransaction leagueLock, TournamentPlayerRegistrationService registration,
    TimeProvider clock) : IManualVerificationService
{
    public async Task<Result<ManualVerificationOutcome>> DecideAsync(Guid requestId, ManualPaymentDecisionKind decision,
        string? reason, BankCreditVerification? credit = null, string? playerMessage = null, CancellationToken token = default)
    {
        return await DecideCoreAsync(requestId, decision, reason, credit, playerMessage, false, token);
    }

    internal Task<Result<ManualVerificationOutcome>> VerifyPilotCreditAsync(Guid requestId, BankCreditVerification evidence,
        CancellationToken token) => DecideCoreAsync(requestId, ManualPaymentDecisionKind.Approve,
            "Independent pilot simulation verification", evidence, null, true, token);

    private async Task<Result<ManualVerificationOutcome>> DecideCoreAsync(Guid requestId, ManualPaymentDecisionKind decision,
        string? reason, BankCreditVerification? credit, string? playerMessage, bool simulated, CancellationToken token)
    {
        var actor = await AuthorizedActorAsync();
        if (actor is null) return Result<ManualVerificationOutcome>.Failure("Access denied.");
        reason = reason?.Trim();
        playerMessage = playerMessage?.Trim();
        if (reason is null || reason.Length is < 1 or > 500 || playerMessage?.Length > 500)
            return Result<ManualVerificationOutcome>.Failure("Enter a verification reason of up to 500 characters.");
        if (decision is not (ManualPaymentDecisionKind.Approve or ManualPaymentDecisionKind.Reject or ManualPaymentDecisionKind.RequestInformation))
            return Result<ManualVerificationOutcome>.Failure("Select a supported verification decision.");
        if (decision == ManualPaymentDecisionKind.RequestInformation && string.IsNullOrWhiteSpace(playerMessage))
            return Result<ManualVerificationOutcome>.Failure("Enter what the player needs to clarify.");

        var target = await db.ManualPaymentRequests.AsNoTracking().Where(x => x.Id == requestId)
            .Select(x => new { x.TournamentId, x.ReceivingBankAccountId }).SingleOrDefaultAsync(token);
        if (target is null) return Result<ManualVerificationOutcome>.Failure("Payment request was not found.");

        var reference = credit?.TransactionId?.Trim().ToUpperInvariant();
        var currency = credit?.Currency?.Trim().ToUpperInvariant();
        var approve = decision == ManualPaymentDecisionKind.Approve;
        if (approve && (reference?.StartsWith("SIM:", StringComparison.Ordinal) == true) != simulated)
            return Result<ManualVerificationOutcome>.Failure("The settlement reference does not match this verification workflow.");
        if (approve && (credit is not { IndependentlyConfirmed: true } || reference is null ||
            reference.Length is < 1 or > 150 || reference.Any(char.IsControl) ||
            currency is null || currency.Length != 3 || currency.Any(c => c is < 'A' or > 'Z') ||
            credit.Amount <= 0 || credit.Amount > 9_999_999_999_999_999.99m ||
            decimal.Round(credit.Amount, 2) != credit.Amount || credit.PostedAt == default ||
            credit.PostedAt.Offset != TimeSpan.Zero || credit.PostedAt > clock.GetUtcNow()))
            return Result<ManualVerificationOutcome>.Failure("Confirm the bank credit independently and enter a valid transaction identifier, amount, currency and posting time.");

        async Task<bool> ClaimedAsync(CancellationToken ct) =>
            await db.BankReceiptClaims.AsNoTracking().AnyAsync(x => x.ReceivingBankAccountId == target.ReceivingBankAccountId &&
                x.NormalizedBankTransactionId == reference, ct);

        Result<ManualVerificationOutcome> result;
        try
        {
            result = await ManualPaymentTransactions.ExecuteAsync(db, tournamentLock, leagueLock, target.TournamentId, async (tier, ct) =>
            {
                var now = clock.GetUtcNow();
                var request = await db.ManualPaymentRequests.SingleOrDefaultAsync(x => x.Id == requestId, ct);
                if (request is not null && (request.SettlementIntent == SettlementIntent.PilotSimulation) != simulated)
                    return Result<ManualVerificationOutcome>.Failure("Use the verification workflow for this payment request.");
                if (simulated && request is not null && !await db.PilotReceivingAccountFixtures.AnyAsync(
                    x => x.ReceivingBankAccountRevisionId == request.ReceivingBankAccountRevisionId, ct))
                    return Result<ManualVerificationOutcome>.Failure("The simulated payment requires a registered pilot fixture.");
                if (request is null || request.Status == ManualTransferStatus.Verified ||
                    await db.BankReceiptClaims.AnyAsync(x => x.ManualPaymentRequestId == requestId, ct))
                    return Result<ManualVerificationOutcome>.Failure("This payment request has already been verified or is unavailable.");
                if (approve && await ClaimedAsync(ct))
                    return Result<ManualVerificationOutcome>.Failure("This bank transaction is already claimed for this receiving account.");
                var hasSubmission = await db.ManualTransferSubmissions.AnyAsync(x => x.ManualPaymentRequestId == requestId, ct);
                if (!approve && !hasSubmission)
                    return Result<ManualVerificationOutcome>.Failure("This request has no transfer submission to review.");

                await ManualPaymentExpiry.ReleaseExpiredAsync(db, request.TournamentId, tier, now, ct);
                if (request.Status is not (ManualTransferStatus.Submitted or ManualTransferStatus.NeedsInformation or ManualTransferStatus.Expired)
                    && !(approve && request.Status is ManualTransferStatus.Rejected or ManualTransferStatus.AwaitingTransfer))
                    return Result<ManualVerificationOutcome>.Failure("This payment request cannot accept that decision.");
                if (decision == ManualPaymentDecisionKind.RequestInformation &&
                    (request.Status != ManualTransferStatus.Submitted || ManualPaymentExpiry.Deadline(request) <= now))
                    return Result<ManualVerificationOutcome>.Failure("Only an active submitted request can receive a request for more information.");

                var tournament = await db.Tournaments.SingleAsync(x => x.Id == request.TournamentId, ct);
                var recipient = await db.Players.Where(x => x.Id == request.PlayerId).Select(x => x.UserId).SingleAsync(ct);
                if (approve && recipient == actor) return Result<ManualVerificationOutcome>.Failure("You cannot verify your own bank credit.");
                var ordinary = await FindOrdinaryHoldAsync(request, ct);
                var seat = await FindLeagueSeatAsync(request, tier, ct);
                var transferTopUp = await db.PaidLeagueTransferTerms.AsNoTracking().AnyAsync(x => x.TopUpRequestId == request.Id, ct);
                string? reconciliation = null;
                if (approve)
                {
                    if (!await HasOriginalReceivingAccountAsync(request, ct) ||
                        !hasSubmission && !transferTopUp && (tier is null ? ordinary is null : seat is null))
                        return Result<ManualVerificationOutcome>.Failure("The original receiving account or player reservation cannot be verified.");

                    var hasLiveHold = ManualPaymentExpiry.Deadline(request) > now &&
                        (tier is null
                            ? ordinary is { ReleasedAtUtc: null } && ordinary.ExpiresAtUtc > now && ordinary.HeldAtUtc <= now
                            : seat is { ReleasedAtUtc: null } && seat.ExpiresAtUtc > now && seat.ReservedAtUtc <= now);
                    if (credit!.PostedAt < request.IssuedAtUtc)
                        reconciliation = "The bank credit was posted before this payment request was issued.";
                    else if (transferTopUp)
                        reconciliation = "This top-up is reserved for the approved paid tier transfer.";
                    else if (hasLiveHold)
                        reconciliation = await CheckReservedFulfilmentAsync(request, tournament, tier, seat, credit.Amount, currency!, now, ct);
                    else
                        reconciliation = await ManualRegistrationFulfilment.TryRegisterReleasedAsync(db, registration, request,
                            tournament, tier, credit.Amount, currency!, now, ct);

                    if (hasLiveHold && reconciliation is null)
                    {
                        var entry = registration.StageRegistration(request.TournamentId, request.PlayerId);
                        request.TournamentRegistrationId = entry.Id;
                        if (seat is not null)
                        {
                            var member = await ManualPaymentExpiry.PendingClaimAsync(db, seat, ct);
                            if (member is null) throw new InvalidOperationException("The validated league claim disappeared under its lock.");
                            member.State = LeagueMembershipState.Active;
                            member.TournamentRegistrationId = entry.Id;
                            seat.ReleasedAtUtc = now;
                            tier!.RosterRevision++;
                        }
                    }
                    var payment = new Payment
                    {
                        PlayerId = request.PlayerId, TournamentId = request.TournamentId, TournamentRegistrationId = request.TournamentRegistrationId,
                        Amount = credit!.Amount, Currency = currency!, Status = PaymentStatus.Completed,
                        Type = PaymentType.TournamentEntry, Method = PaymentMethod.BankTransfer, TransactionReference = request.Reference,
                        PaidAt = credit.PostedAt.UtcDateTime
                    };
                    db.Payments.Add(payment);
                    db.BankReceiptClaims.Add(new BankReceiptClaim
                    {
                        ReceivingBankAccountId = request.ReceivingBankAccountId, ManualPaymentRequestId = request.Id,
                        SettlementProvenance = simulated ? SettlementProvenance.PilotSimulated : SettlementProvenance.IndependentlyVerifiedBank,
                        PaymentId = payment.Id, NormalizedBankTransactionId = reference!, CreditedAmount = credit.Amount,
                        Currency = currency!, BankPostedAt = credit.PostedAt, VerifiedByAdminId = actor, VerifiedAtUtc = now
                    });
                    request.Status = ManualTransferStatus.Verified;
                    request.FulfilmentStatus = request.TournamentRegistrationId is null
                        ? ManualPaymentFulfilmentStatus.ReconciliationRequired : ManualPaymentFulfilmentStatus.Registered;
                }
                else if (decision == ManualPaymentDecisionKind.Reject)
                {
                    request.Status = ManualTransferStatus.Rejected;
                    request.FulfilmentStatus = ManualPaymentFulfilmentStatus.Closed;
                }
                else
                {
                    request.Status = ManualTransferStatus.NeedsInformation;
                }

                if (decision != ManualPaymentDecisionKind.RequestInformation)
                {
                    if (ordinary is { ReleasedAtUtc: null } && ordinary.HeldAtUtc <= now) ordinary.ReleasedAtUtc = now;
                    if (!transferTopUp && seat is not null && tier is not null)
                        await ManualPaymentExpiry.ReleaseLeagueSeatAsync(db, seat, tier, now, ct);
                }

                WriteDecision(request, actor, decision, reason, playerMessage, recipient, tournament.Name, reconciliation, now);
                await db.SaveChangesAsync(ct);
                return Result<ManualVerificationOutcome>.Success(new(request.Status, request.FulfilmentStatus, reconciliation));
            }, token);
        }
        catch (DbUpdateException)
        {
            result = Result<ManualVerificationOutcome>.Failure("The verification could not be saved. No decision was committed.");
        }

        // The database uniqueness constraint arbitrates cross-tournament approvals using different tournament locks.
        return !result.Succeeded && approve && await ClaimedAsync(token)
            ? Result<ManualVerificationOutcome>.Failure("This bank transaction is already claimed for this receiving account.")
            : result;
    }

    private Task<bool> HasOriginalReceivingAccountAsync(ManualPaymentRequest request, CancellationToken token) =>
        db.ReceivingBankAccountRevisions.AsNoTracking().AnyAsync(x => x.Id == request.ReceivingBankAccountRevisionId &&
            x.ReceivingBankAccountId == request.ReceivingBankAccountId && x.BankCode == request.BankCode &&
            x.BankName == request.BankName && x.AccountNumber == request.AccountNumber &&
            x.AccountHolder == request.AccountHolder && x.Currency == request.Currency &&
            db.ReceivingBankAccountVerifications.Any(v => v.ReceivingBankAccountRevisionId == x.Id), token);

    private Task<TournamentEntryHold?> FindOrdinaryHoldAsync(ManualPaymentRequest request, CancellationToken token) =>
        db.TournamentEntryHolds.SingleOrDefaultAsync(x => x.Id == request.TournamentEntryHoldId &&
            x.TournamentId == request.TournamentId && x.PlayerId == request.PlayerId, token);

    private Task<LeagueSeatReservation?> FindLeagueSeatAsync(ManualPaymentRequest request, LeagueTier? tier, CancellationToken token) =>
        tier is null ? Task.FromResult<LeagueSeatReservation?>(null) :
            db.LeagueSeatReservations.SingleOrDefaultAsync(x => x.Id == request.LeagueSeatReservationId &&
                x.PlayerId == request.PlayerId && x.LeagueTierId == tier.Id && x.LeagueSeasonId == tier.LeagueSeasonId &&
                x.TransferLegId == null &&
                (x.AdmissionSource == LeagueAdmissionSource.DirectSelection || x.AdmissionSource == LeagueAdmissionSource.OpenRegistration ||
                    x.AdmissionSource == LeagueAdmissionSource.Qualification && db.TournamentInvitations.Any(i =>
                        i.LeagueSeatReservationId == x.Id && i.State == LeagueInvitationState.Accepted)), token);

    private async Task<string?> CheckReservedFulfilmentAsync(ManualPaymentRequest request, Tournament tournament, LeagueTier? tier,
        LeagueSeatReservation? seat, decimal amount, string currency, DateTimeOffset now, CancellationToken token)
    {
        if (request.ExpectedAmount != amount || request.Currency != currency)
            return "Credited amount or currency differs from the payment request.";
        if (tier is null)
        {
            if (await ManualPaymentTransactions.HasFixturesOrLockedStageAsync(db, tournament.Id, token))
                return "The tournament roster is locked or fixtures have been generated.";
        }
        else
        {
            if (seat is null) return "The league reservation does not match the payment request.";
            var validation = await LeaguePaymentReservationPolicy.ValidateAsync(db, tier, tournament, request.PlayerId, seat.Id, now, token);
            if (!validation.Succeeded) return validation.Error;
            if (await LeagueRosterQueries.CountOccupiedAsync(db, tier, now, token) > Math.Min(tier.Capacity, tournament.MaxPlayers))
                return "The league roster exceeds its capacity.";
        }

        var registrationCheck = await registration.ValidateNewRegistrationAsync(
            new() { TournamentId = request.TournamentId, PlayerId = request.PlayerId }, now, token, applyingOwnedHold: true, enforceCapacity: true);
        return registrationCheck.Succeeded ? null : registrationCheck.Error;
    }

    private void WriteDecision(ManualPaymentRequest request, string actor, ManualPaymentDecisionKind decision, string reason,
        string? playerMessage, string recipient, string tournament, string? reconciliation, DateTimeOffset now)
    {
        db.ManualPaymentDecisions.Add(new ManualPaymentDecision
        {
            ManualPaymentRequestId = request.Id, AdministratorId = actor, Kind = decision,
            Reason = reason, PlayerMessage = playerMessage, DecidedAtUtc = now
        });
        // Sensitive bank identifiers and free-text notes stay in the restricted decision and receipt records.
        var audit = new AuditLog
        {
            Action = "ManualPaymentDecision", EntityName = nameof(ManualPaymentRequest), EntityId = request.Id.ToString(), UserId = actor,
            Changes = JsonSerializer.Serialize(new
            {
                request.TournamentId, Intent = request.SettlementIntent.ToString(), Decision = decision.ToString(), Settlement = request.Status.ToString(),
                Fulfilment = request.FulfilmentStatus.ToString(), ReconciliationReason = reconciliation
            })
        };
        db.AuditLogs.Add(audit);
        var (title, message) = (decision, request.FulfilmentStatus) switch
        {
            (ManualPaymentDecisionKind.Approve, ManualPaymentFulfilmentStatus.Registered) =>
                ("Tournament registration confirmed", $"Your bank transfer for {tournament} was verified. Follow the tournament check-in instructions."),
            (ManualPaymentDecisionKind.Approve, _) =>
                ("Payment received", $"Your bank transfer for {tournament} was verified. Your registration requires resolution."),
            (ManualPaymentDecisionKind.RequestInformation, _) =>
                ("Transfer information requested", $"Open your bank transfer request for {tournament} to see what needs clarification."),
            _ => ("Transfer submission rejected", $"Open your bank transfer request for {tournament} to review its status.")
        };
        if (request.SettlementIntent == SettlementIntent.PilotSimulation)
        {
            title = "Pilot settlement recorded";
            message = $"A simulated settlement for {tournament} was recorded. No funds moved.";
        }
        db.Notifications.Add(new Notification { UserId = recipient, Title = title, Message = message });
        db.LeagueNotificationOutbox.Add(new LeagueNotificationOutbox
        {
            EventId = audit.Id, RecipientUserId = recipient, NotificationKind = "ManualPaymentDecision",
            Title = title, Message = message, CreatedAtUtc = now, DeliveredAtUtc = now
        });
    }

    private Task<string?> AuthorizedActorAsync() => authorization.GetAuthorizedActorIdAsync(ManualPaymentPermission.VerifyTransfers);
}
