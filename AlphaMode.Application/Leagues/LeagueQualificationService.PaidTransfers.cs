using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Payments;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Application.PlayerTournamentRegistrations.DTOs;
using AlphaMode.Application.PlayerTournamentRegistrations.Services;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Leagues;

public sealed record PaidTransferPreview(Guid OriginalReceiptId, Guid OriginalAccountRevisionId, Guid? DestinationAccountRevisionId,
    Guid OperatingEntityId, decimal OriginalCredit, decimal DestinationFee, decimal CreditAllocation, decimal TopUp,
    decimal RefundObligation, DateTimeOffset Deadline);

public sealed partial class LeagueQualificationService
{
    private sealed record TransferContext(TournamentInvitation Invite, LeagueSeatReservation Seat, LeagueMembership Member,
        LeagueTier Source, LeagueTier Destination, Tournament Tournament, Player Player, BankReceiptClaim Receipt,
        ManualPaymentRequest Original, ReceivingBankAccountRevision? Account, Guid? Entity, DateTimeOffset Now);

    public async Task<Result<Guid>> RequestPaidTransferAsync(Guid invitationId, IQualificationAdministrator identity,
        CancellationToken token = default)
    {
        var user = await identity.GetUserIdAsync();
        if (user is null) return Result<Guid>.Failure("Sign in to request a transfer.");
        return await ExecutePaidTransferAsync(invitationId, user, async (context, ct) =>
        {
            var existing = await db.LeagueTransferRequests.SingleOrDefaultAsync(x => x.OperationId == invitationId, ct);
            if (existing is not null)
                return Result<Guid>.Success(existing.Id);
            var request = new LeagueTransferRequest
            {
                LeagueSeasonId = context.Seat.LeagueSeasonId, OperationId = invitationId,
                CreatedAtUtc = context.Now, Reason = "Player requested their Tier 1 qualification place."
            };
            db.LeagueTransferRequests.Add(request);
            db.LeagueTransferLegs.Add(new LeagueTransferLeg
            {
                LeagueSeasonId = request.LeagueSeasonId, LeagueTransferRequestId = request.Id,
                SourceMembershipId = context.Member.Id, SourceTierId = context.Source.Id,
                DestinationTierId = context.Destination.Id, PlayerId = context.Player.Id, IsOpen = true
            });
            TransferJournal(context, user, "PaidTierTransferRequested", "Your transfer was requested. Your Tier 2 place remains active.", new { request.Id });
            await db.SaveChangesAsync(ct);
            return Result<Guid>.Success(request.Id);
        }, token);
    }

    public async Task<Result<PaidTransferPreview>> PreviewPaidTransferAsync(Guid invitation, IManualPaymentAuthorization finance,
        CancellationToken token = default)
    {
        if (await finance.GetAuthorizedActorIdAsync(ManualPaymentPermission.ApprovePaidLeagueTransfers) is null)
            return Result<PaidTransferPreview>.Failure("Financial approval is required.");
        return await ExecutePaidTransferAsync(invitation, null, (context, _) =>
            Task.FromResult(Preview(context) is { } preview
                ? Result<PaidTransferPreview>.Success(preview)
                : Result<PaidTransferPreview>.Failure("Current matching operating-entity verification is required.")), token);
    }

    private static PaidTransferPreview? Preview(TransferContext context)
    {
        if (context.Entity is not { } entity) return null;
        var amount = context.Receipt.CreditedAmount;
        var fee = context.Tournament.EntryFee;
        var allocation = Math.Min(amount, fee);
        return new(context.Receipt.Id, context.Original.ReceivingBankAccountRevisionId, context.Account?.Id, entity,
            amount, fee, allocation, fee - allocation, amount - allocation, context.Invite.DeadlineAtUtc);
    }

    public async Task<Result<Guid>> ApprovePaidTransferAsync(Guid invitationId, int expectedRevision, string reason,
        IManualPaymentAuthorization finance, PaidTransferPreview? expected = null, CancellationToken token = default)
    {
        var admin = await finance.GetAuthorizedActorIdAsync(ManualPaymentPermission.ApprovePaidLeagueTransfers);
        if (admin is null) return Result<Guid>.Failure("Financial approval is required.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500)
            return Result<Guid>.Failure("Enter a reason of up to 500 characters.");
        return await ExecutePaidTransferAsync(invitationId, null, async (context, ct) =>
        {
            if (context.Player.UserId == admin) return Result<Guid>.Failure("You cannot approve your own transfer.");
            var request = await db.LeagueTransferRequests.SingleOrDefaultAsync(x => x.OperationId == invitationId, ct);
            var previous = await LatestTransferTermsAsync(invitationId, ct);
            if (request?.State != LeagueTransferState.Pending || (previous?.Revision ?? 0) != expectedRevision || previous?.TopUpRequestId != null)
                return Result<Guid>.Failure("Reload the transfer. Terms with an issued top-up require financial review.");
            if (Preview(context) is not { } preview || expected != preview)
                return Result<Guid>.Failure("Current matching operating-entity verification and a fresh financial preview are required.");
            var allocation = preview.CreditAllocation;
            var terms = new PaidLeagueTransferTerms
            {
                InvitationId = invitationId, OriginalReceiptId = context.Receipt.Id, OperatingEntityId = preview.OperatingEntityId,
                DestinationAccountRevisionId = context.Account?.Id, Revision = expectedRevision + 1,
                OriginalCredit = context.Receipt.CreditedAmount, DestinationFee = context.Tournament.EntryFee, CreditAllocation = allocation,
                TopUp = context.Tournament.EntryFee - allocation, RefundObligation = context.Receipt.CreditedAmount - allocation,
                ApprovedAtUtc = context.Now, ApprovedBy = admin, Reason = reason.Trim()
            };
            request.AdministratorId = admin;
            db.PaidLeagueTransferTerms.Add(terms);
            TransferJournal(context, admin, "PaidTierTransferTermsApproved", "Review your approved Tier 1 transfer terms.",
                new { terms.Id, terms.Revision, terms.CreditAllocation, terms.TopUp, terms.RefundObligation, terms.Reason });
            await db.SaveChangesAsync(ct);
            return Result<Guid>.Success(terms.Id);
        }, token);
    }

    private Task<PaidLeagueTransferTerms?> LatestTransferTermsAsync(Guid invitation, CancellationToken token) =>
        db.PaidLeagueTransferTerms.Where(x => x.InvitationId == invitation).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(token);

    private async Task<Result<T>> ExecutePaidTransferAsync<T>(Guid invitation, string? user,
        Func<TransferContext, CancellationToken, Task<Result<T>>> action, CancellationToken token)
    {
        var runId = await (from offer in db.TournamentInvitations
            join seat in db.LeagueSeatReservations on offer.LeagueSeatReservationId equals seat.Id
            join candidate in db.LeagueQualificationCandidates on seat.QualificationCandidateId equals candidate.Id
            join player in db.Players on seat.PlayerId equals player.Id
            where offer.Id == invitation && offer.PaidSourceMembershipId != null && (user == null || player.UserId == user)
            select (Guid?)candidate.LeagueQualificationRunId).SingleOrDefaultAsync(token);
        var route = runId is { } id ? await FindRunRouteAsync(id, token) : null;
        if (route is null) return Result<T>.Failure("Paid Tier 1 opportunity not found.");
        var ids = await LeagueRosterQueries.GetTournamentIdsAsync(db, route.SeasonId, token);
        return await transaction.ExecuteSerializableAsync(route.SeasonId, ids.Append(route.SourceId).ToArray(), async ct =>
        {
            if (!(await LeagueRosterQueries.GetTournamentIdsAsync(db, route.SeasonId, ct)).ToHashSet().SetEquals(ids))
                return Result<T>.Failure("League linkage changed. Reload and retry.");
            var now = clock.GetUtcNow();
            var invite = await db.TournamentInvitations.SingleAsync(x => x.Id == invitation, ct);
            var seat = await db.LeagueSeatReservations.SingleAsync(x => x.Id == invite.LeagueSeatReservationId, ct);
            var player = await db.Players.AsNoTracking().SingleAsync(x => x.Id == seat.PlayerId, ct);
            if (invite.State != LeagueInvitationState.Pending || invite.DeadlineAtUtc <= now ||
                seat.ReleasedAtUtc != null || seat.ExpiresAtUtc <= now || !player.IsActive || (user != null && player.UserId != user))
                return Result<T>.Failure("The qualification offer is unavailable or expired.");
            var sourceMemberId = invite.PaidSourceMembershipId;
            if (!await PaidTierTwoPlaces(route.SeasonId).AnyAsync(x => x.Id == sourceMemberId && x.PlayerId == player.Id, ct))
                return Result<T>.Failure("A fulfilled, active Tier 2 place is required.");
            var member = await db.LeagueMemberships.SingleAsync(x => x.Id == sourceMemberId, ct);
            var source = await db.LeagueTiers.SingleAsync(x => x.Id == member.LeagueTierId, ct);
            var dest = await db.LeagueTiers.SingleAsync(x => x.Id == route.TierId, ct);
            if (dest.Ordinal != 1 || seat.LeagueTierId != dest.Id || seat.LeagueSeasonId != route.SeasonId)
                return Result<T>.Failure("The reservation does not belong to the destination tier.");
            var blocked = await LeagueRosterQueries.GetRosterBlockAsync(db, source, now, ct) ??
                await LeagueRosterQueries.GetRosterBlockAsync(db, dest, now, ct);
            if (blocked is not null) return Result<T>.Failure(blocked);
            var run = await db.LeagueQualificationRuns.SingleAsync(x => x.Id == route.RunId, ct);
            var evidence = await ReadSourceAsync(route.SourceId, route.GameId, ct);
            if (!run.IsCurrent || run.State != LeagueQualificationRunState.Captured ||
                run.FingerprintVersion != FingerprintVersion || evidence is null || evidence.Fingerprint != run.SourceFingerprint ||
                (await FindRuleAsync(dest.Id, ct))?.Id != run.QualificationRuleId)
                return Result<T>.Failure("The qualification result requires review.");
            var cup = await db.Tournaments.SingleAsync(x => x.Id == dest.TournamentId, ct);
            var qualification = await db.LeagueSeatReservations.Where(x => x.LeagueTierId == dest.Id &&
                    x.AdmissionSource == LeagueAdmissionSource.Qualification && x.ReleasedAtUtc == null && x.ExpiresAtUtc > now)
                .Select(x => x.PlayerId).Union(db.LeagueMemberships.Where(x => x.LeagueTierId == dest.Id &&
                    x.AdmissionSource == LeagueAdmissionSource.Qualification && x.State == LeagueMembershipState.Active)
                    .Select(x => x.PlayerId)).CountAsync(ct);
            if (qualification > dest.QualificationPlaces || await LeagueRosterQueries.CountOccupiedAsync(db, dest, now, ct) >
                Math.Min(dest.Capacity, cup.MaxPlayers))
                return Result<T>.Failure("Tier 1 capacity or qualification allocation is unavailable.");
            if (cup.Status != TournamentStatus.RegistrationOpen || cup.RegistrationDeadline <= now.UtcDateTime || cup.EntryFee < 0)
                return Result<T>.Failure("Tier 1 registration is closed.");
            var original = await db.ManualPaymentRequests.SingleAsync(x => x.TournamentRegistrationId == member.TournamentRegistrationId &&
                x.FulfilmentStatus == ManualPaymentFulfilmentStatus.Registered, ct);
            var receipt = await db.BankReceiptClaims.SingleAsync(x => x.ManualPaymentRequestId == original.Id, ct);
            if (receipt.SettlementProvenance == SettlementProvenance.HistoricalUnresolved || original.Currency != "NGN" || await db.ManualPaymentReconciliationCases.AnyAsync(x => x.BankReceiptClaimId == receipt.Id, ct) ||
                await db.PaidLeagueTransferTerms.AnyAsync(x => x.OriginalReceiptId == receipt.Id && x.CommittedAtUtc != null, ct))
                return Result<T>.Failure("The original credit is unavailable for allocation.");
            ReceivingBankAccountRevision? account = null;
            if (cup.EntryFee > 0)
                account = await (from settings in db.TournamentManualPaymentSettings
                    join revision in db.ReceivingBankAccountRevisions on settings.ReceivingBankAccountRevisionId equals revision.Id
                    join bank in db.ReceivingBankAccounts on revision.ReceivingBankAccountId equals bank.Id
                    where settings.TournamentId == cup.Id && settings.Currency == "NGN" && revision.Currency == "NGN" &&
                        bank.Status == ReceivingBankAccountStatus.Active && bank.CurrentRevision == revision.RevisionNumber &&
                        db.ReceivingBankAccountVerifications.Any(x => x.ReceivingBankAccountRevisionId == revision.Id)
                    select revision).SingleOrDefaultAsync(ct);
            if (account is not null && await db.PilotReceivingAccountFixtures.AnyAsync(x => x.ReceivingBankAccountRevisionId == account.Id, ct) !=
                (receipt.SettlementProvenance == SettlementProvenance.PilotSimulated))
                return Result<T>.Failure("The destination account must match the original settlement provenance.");
            var entity = cup.EntryFee > 0 && account is null ? null :
                await ReceivingAccountOwnershipService.FindCompatibleEntityAsync(db, original.ReceivingBankAccountRevisionId, account?.Id, ct);
            return await action(new(invite, seat, member, source, dest, cup, player, receipt, original, account, entity, now), ct);
        }, token);
    }

    public async Task<Result<bool>> ReviewTopUpEntitlementAsync(Guid requestId, IManualPaymentAuthorization finance,
        CancellationToken token = default)
    {
        if (await finance.GetAuthorizedActorIdAsync(ManualPaymentPermission.ApprovePaidLeagueTransfers) is null)
            return Result<bool>.Failure("Financial approval permission is required.");
        var user = await (from request in db.ManualPaymentRequests
            join player in db.Players on request.PlayerId equals player.Id
            where request.Id == requestId select player.UserId).SingleOrDefaultAsync(token);
        return user is null ? Result<bool>.Failure("The top-up is unavailable.") :
            await WithTopUpEntitlementAsync(requestId, user, (_, _) => Task.FromResult(Result<bool>.Success(true)), token);
    }

    internal async Task<Result<T>> WithTopUpEntitlementAsync<T>(Guid requestId, string user,
        Func<LeagueTier, CancellationToken, Task<Result<T>>> action, CancellationToken token)
    {
        var invitation = await db.PaidLeagueTransferTerms.AsNoTracking().Where(x => x.TopUpRequestId == requestId)
            .Select(x => (Guid?)x.InvitationId).SingleOrDefaultAsync(token);
        if (invitation is null) return Result<T>.Failure("The top-up requires review.");
        return await ExecutePaidTransferAsync(invitation.Value, user, async (context, ct) =>
        {
            var terms = await LatestTransferTermsAsync(invitation.Value, ct);
            var payment = await db.ManualPaymentRequests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == requestId, ct);
            if (terms is null || terms.TopUpRequestId != requestId || terms.CommittedAtUtc != null ||
                terms.ConsentedAtUtc == null || terms.TopUp <= 0 || terms.OriginalReceiptId != context.Receipt.Id ||
                terms.DestinationFee != context.Tournament.EntryFee || terms.OriginalCredit != context.Receipt.CreditedAmount ||
                terms.DestinationAccountRevisionId != context.Account?.Id || terms.OperatingEntityId != context.Entity ||
                payment is null || payment.PlayerId != context.Player.Id || payment.LeagueSeatReservationId != context.Seat.Id ||
                payment.TournamentId != context.Tournament.Id || payment.Currency != "NGN" ||
                payment.ExpectedAmount != terms.TopUp || payment.ReceivingBankAccountRevisionId != terms.DestinationAccountRevisionId)
                return Result<T>.Failure("The approved payment entitlement changed. The top-up requires review.");
            return await action(context.Destination, ct);
        }, token);
    }

    private void TransferJournal(TransferContext context, string user, string action, string notification, object audit) =>
        ManualPaymentJournal.Stage(db, action, nameof(TournamentInvitation), context.Invite.Id, user,
            audit, context.Player.UserId, "Tier 1 transfer", notification, context.Now);
}
