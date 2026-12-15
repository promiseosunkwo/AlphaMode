using AlphaMode.Application.Common.Models;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Leagues;

public sealed record LeagueQualificationReview(Guid RunId, LeagueQualificationRunState State, string? CapturedFingerprint,
    string? CurrentFingerprint, int AcceptedInvitations, bool IsCurrent);

public sealed partial class LeagueQualificationService
{
    public async Task<Result<LeagueQualificationReview>> ReviewStatusAsync(Guid runId, CancellationToken token = default)
    {
        var actor = await authorization.GetAuthorizedActorIdAsync(LeaguePermission.ReviewQualification);
        if (actor is null) return Result<LeagueQualificationReview>.Failure("Access denied.");
        var route = await FindRunRouteAsync(runId, token);
        if (route is null) return Result<LeagueQualificationReview>.Failure("Qualification run not found.");
        return await transaction.ExecuteSerializableAsync(route.SeasonId, [route.SourceId], async ct =>
        {
            var run = await db.LeagueQualificationRuns.SingleAsync(x => x.Id == runId, ct);
            var source = await ReadSourceAsync(route.SourceId, route.GameId, ct);
            if (run.IsCurrent && run.State == LeagueQualificationRunState.Captured &&
                (source is null || source.Fingerprint != run.SourceFingerprint || run.FingerprintVersion != FingerprintVersion))
            {
                run.State = LeagueQualificationRunState.ReviewRequired;
                Audit(actor, nameof(LeagueQualificationRun), run.Id, "LeagueQualificationSourceChanged",
                    new { Previous = run.SourceFingerprint, Current = source?.Fingerprint });
                await db.SaveChangesAsync(ct);
            }
            var accepted = await (from candidate in db.LeagueQualificationCandidates
                join seat in db.LeagueSeatReservations on candidate.Id equals seat.QualificationCandidateId
                join invitation in db.TournamentInvitations on seat.Id equals invitation.LeagueSeatReservationId
                where candidate.LeagueQualificationRunId == runId && invitation.State == LeagueInvitationState.Accepted
                select invitation.Id).CountAsync(ct);
            return Result<LeagueQualificationReview>.Success(new(runId, run.State, run.SourceFingerprint,
                source?.Fingerprint, accepted, run.IsCurrent));
        }, token);
    }

    public async Task<Result<bool>> AuthorizeRecaptureAsync(Guid runId, string fingerprint, string reason, CancellationToken token = default)
    {
        var actor = await authorization.GetAuthorizedActorIdAsync(LeaguePermission.ReviewQualification);
        if (actor is null) return Result<bool>.Failure("Access denied.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500)
            return Result<bool>.Failure("Enter the qualification review decision and reason.");
        var route = await FindRunRouteAsync(runId, token);
        if (route is null) return Result<bool>.Failure("Qualification run not found.");
        return await transaction.ExecuteSerializableAsync(route.SeasonId, [route.SourceId], async ct =>
        {
            var run = await db.LeagueQualificationRuns.SingleAsync(x => x.Id == runId, ct);
            if (!run.IsCurrent || run.State != LeagueQualificationRunState.ReviewRequired)
                return Result<bool>.Failure("Only a current run under review can be superseded.");
            var source = await ReadSourceAsync(route.SourceId, route.GameId, ct);
            if (source is null || source.Fingerprint != fingerprint)
                return Result<bool>.Failure("The source changed or is unavailable. Review the current evidence.");
            run.State = LeagueQualificationRunState.Superseded;
            run.IsCurrent = false;
            Audit(actor, nameof(LeagueQualificationRun), run.Id, "LeagueQualificationRecaptureAuthorized",
                new { Previous = run.SourceFingerprint, Current = fingerprint, Reason = reason.Trim() });
            await db.SaveChangesAsync(ct);
            return Result<bool>.Success(true);
        }, token);
    }

    private Task<PlayoffRoute?> FindRunRouteAsync(Guid id, CancellationToken token) =>
        (from run in db.LeagueQualificationRuns.AsNoTracking()
         join rule in db.QualificationRules on run.QualificationRuleId equals rule.Id
         join season in db.LeagueSeasons on rule.LeagueSeasonId equals season.Id
         where run.Id == id
         select new PlayoffRoute(season.Id, season.GameId, rule.SourceTournamentId, run.Id, rule.LeagueTierId)).SingleOrDefaultAsync(token);
}
