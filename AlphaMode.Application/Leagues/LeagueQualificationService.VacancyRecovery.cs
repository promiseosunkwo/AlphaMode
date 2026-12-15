using AlphaMode.Application.Common.Models;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Leagues;

public sealed record QualificationVacancyRecoveryInput(Guid ReservationId, Guid ReviewedRunId, Guid OperationId, string Reason);

public sealed record QualificationVacancyReview(Guid ReservationId, string Player, LeagueInvitationState State,
    Guid OriginalRunId, Guid? OfficialDisputeId, Guid? ReviewedRunId, string? ReviewedFingerprint);

public sealed partial class LeagueQualificationService
{
    public async Task<Result<IReadOnlyList<QualificationVacancyReview>>> GetVacancyReviewsAsync(Guid season, Guid tier,
        CancellationToken token = default)
    {
        if (await authorization.GetAuthorizedActorIdAsync(LeaguePermission.ReviewQualification) is null)
            return Result<IReadOnlyList<QualificationVacancyReview>>.Failure("Access denied.");
        var rows = await (from seat in db.LeagueSeatReservations.AsNoTracking()
            join invitation in db.TournamentInvitations on seat.Id equals invitation.LeagueSeatReservationId
            join candidate in db.LeagueQualificationCandidates on seat.QualificationCandidateId equals candidate.Id
            join player in db.Players on seat.PlayerId equals player.Id
            let review = db.LeagueQualificationVacancyRecoveries.Where(x => x.ReservationId == seat.Id)
                .OrderByDescending(x => x.RecordedAtUtc).ThenByDescending(x => x.Id).FirstOrDefault()
            let scope = db.LeagueQualificationDisputes.Where(x => x.VacancyReservationId == seat.Id && x.SupersededAtUtc == null)
                .Select(x => (Guid?)x.Id).FirstOrDefault()
            where seat.LeagueSeasonId == season && seat.LeagueTierId == tier && seat.ReleasedAtUtc != null &&
                !db.TournamentInvitations.Any(x => x.ReplacesReservationId == seat.Id) &&
                (invitation.State == LeagueInvitationState.Expired || invitation.State == LeagueInvitationState.Declined ||
                 invitation.State == LeagueInvitationState.Accepted && !db.LeagueMemberships.Any(x =>
                     x.LeagueTierId == tier && x.PlayerId == seat.PlayerId && (x.State != LeagueMembershipState.Ended || x.TournamentRegistrationId != null)))
            orderby seat.ReleasedAtUtc, seat.Id
            select new QualificationVacancyReview(seat.Id, player.GamerTag, invitation.State, candidate.LeagueQualificationRunId,
                scope, review == null ? null : review.ReviewedRunId, review == null ? null : review.SourceFingerprint))
            .Take(100).ToListAsync(token);
        return Result<IReadOnlyList<QualificationVacancyReview>>.Success(rows);
    }

    public async Task<Result<Guid>> RecoverVacancyAsync(QualificationVacancyRecoveryInput input, CancellationToken token = default)
    {
        var administrator = await authorization.GetAuthorizedActorIdAsync(LeaguePermission.ReviewQualification);
        if (administrator is null) return Result<Guid>.Failure("Access denied.");
        if (input.OperationId == Guid.Empty || string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Trim().Length > 500)
            return Result<Guid>.Failure("Supply an operation identifier and a recovery reason of up to 500 characters.");
        var route = await FindRunRouteAsync(input.ReviewedRunId, token);
        if (route is null) return Result<Guid>.Failure("Choose the current reviewed qualification run.");
        var ids = await LeagueRosterQueries.GetTournamentIdsAsync(db, route.SeasonId, token);
        return await transaction.ExecuteSerializableAsync(route.SeasonId, ids.Append(route.SourceId).ToArray(), async ct =>
        {
            if (!(await LeagueRosterQueries.GetTournamentIdsAsync(db, route.SeasonId, ct)).ToHashSet().SetEquals(ids))
                return Result<Guid>.Failure("League linkage changed. Reload and retry.");
            var replay = await db.LeagueQualificationVacancyRecoveries.SingleOrDefaultAsync(x => x.OperationId == input.OperationId, ct);
            if (replay is not null)
                return replay.ReservationId == input.ReservationId && replay.ReviewedRunId == input.ReviewedRunId
                    ? Result<Guid>.Success(replay.Id) : Result<Guid>.Failure("This operation belongs to another vacancy.");
            var run = await db.LeagueQualificationRuns.SingleAsync(x => x.Id == route.RunId, ct);
            var evidence = await ReadSourceAsync(route.SourceId, route.GameId, ct);
            if (!run.IsCurrent || run.State != LeagueQualificationRunState.Captured || run.FingerprintVersion != FingerprintVersion ||
                evidence is null || evidence.Fingerprint != run.SourceFingerprint ||
                (await FindRuleAsync(route.TierId, ct))?.Id != run.QualificationRuleId)
                return Result<Guid>.Failure("Capture and review current source results before recovering this vacancy.");
            var seat = await db.LeagueSeatReservations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == input.ReservationId &&
                x.LeagueSeasonId == route.SeasonId && x.LeagueTierId == route.TierId && x.QualificationCandidateId != null && x.ReleasedAtUtc != null, ct);
            if (seat is null || await db.TournamentInvitations.AnyAsync(x => x.ReplacesReservationId == input.ReservationId, ct))
                return Result<Guid>.Failure("The vacancy is either unavailable or already filled.");
            var offer = await db.TournamentInvitations.SingleOrDefaultAsync(x => x.LeagueSeatReservationId == seat.Id, ct);
            if (offer is null || offer.State is not (LeagueInvitationState.Declined or LeagueInvitationState.Expired or LeagueInvitationState.Accepted))
                return Result<Guid>.Failure("This invitation does not represent a recoverable vacancy.");
            if (offer.State == LeagueInvitationState.Accepted && (
                await db.LeagueMemberships.AnyAsync(x => x.LeagueTierId == seat.LeagueTierId && x.PlayerId == seat.PlayerId &&
                    (x.State != LeagueMembershipState.Ended || x.TournamentRegistrationId != null), ct) ||
                await db.ManualPaymentRequests.AnyAsync(x => x.LeagueSeatReservationId == seat.Id &&
                    x.Status == ManualTransferStatus.Verified, ct)))
                return Result<Guid>.Failure("Accepted or verified admission requires separate financial and competition reconciliation.");
            var tier = await db.LeagueTiers.SingleAsync(x => x.Id == route.TierId, ct);
            var now = clock.GetUtcNow();
            if (await LeagueRosterQueries.GetRosterBlockAsync(db, tier, now, ct) is { } block)
                return Result<Guid>.Failure(block);
            if (tier.ScheduledRosterLockAtUtc.AddHours(-tier.ReplacementCutoffHours) <= now)
                return Result<Guid>.Failure("The replacement cutoff has passed.");
            var scope = await db.LeagueQualificationDisputes.SingleOrDefaultAsync(x =>
                x.VacancyReservationId == seat.Id && x.SupersededAtUtc == null, ct);
            if (scope is not null && scope.LeagueQualificationRunId == run.Id)
            {
                if (scope.ResolvedAtUtc is null)
                    return Result<Guid>.Failure("Complete the current official playoff before reopening this vacancy.");
                var winners = await ReadDisputeAwardsAsync(scope.Id, ct);
                var claimed = LeagueRosterQueries.ClaimedPlayers(db, route.SeasonId, now);
                var paidTierTwo = PaidTierTwoPlaces(route.SeasonId);
                if (await db.Players.AnyAsync(x => winners.Contains(x.Id) && x.IsActive && (!claimed.Contains(x.Id) ||
                    tier.Ordinal == 1 && paidTierTwo.Any(m => m.PlayerId == x.Id)) &&
                    !db.LeagueSeatReservations.Any(s => s.LeagueTierId == route.TierId && s.PlayerId == x.Id &&
                        s.QualificationCandidateId != null), ct))
                    return Result<Guid>.Failure("The previous official playoff winner is still eligible.");
            }
            if (scope is not null) scope.SupersededAtUtc = now;
            var recovery = new LeagueQualificationVacancyRecovery
            {
                OperationId = input.OperationId, ReservationId = seat.Id, ReviewedRunId = run.Id,
                SupersededDisputeId = scope?.Id, AdministratorId = administrator,
                Reason = input.Reason.Trim(), SourceFingerprint = evidence.Fingerprint, RecordedAtUtc = now
            };
            db.LeagueQualificationVacancyRecoveries.Add(recovery);
            Audit(administrator, nameof(LeagueQualificationVacancyRecovery), recovery.Id, "LeagueVacancyRecovered",
                new { input.OperationId, recovery.ReservationId, recovery.ReviewedRunId, recovery.SupersededDisputeId, recovery.Reason, evidence.Fingerprint });
            await db.SaveChangesAsync(ct);
            return Result<Guid>.Success(recovery.Id);
        }, token);
    }
}
