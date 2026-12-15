using AlphaMode.Application.Common.Models;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Leagues;

public sealed record QualificationSourceOption(Guid Id, string Name);
public sealed record QualificationAdminMatch(Guid Id, string Home, string Away, MatchStatus Status);
public sealed record QualificationAdminRound(Guid Id, int Sequence, TournamentFormat Format, bool Finalized,
    IReadOnlyList<QualificationAdminMatch> Matches);
public sealed record QualificationAdminDispute(Guid Id, int First, int Last, int Places, bool Resolved, bool HasChildScopes, bool IsReplacement,
    IReadOnlyList<QualificationAdminRound> Rounds);
public sealed record QualificationAdminView(string Season, LeagueSeasonState State, int Tier, int Places, Guid? Source,
    int First, int Last, int Revision, Guid? RunId, LeagueQualificationRunState? RunState, int CandidateCount,
    IReadOnlyList<QualificationSourceOption> Sources, IReadOnlyList<QualificationAdminDispute> Disputes);

public sealed partial class LeagueQualificationService
{
    public async Task<Result<QualificationAdminView>> GetAdminAsync(Guid seasonId, Guid tierId, CancellationToken token = default)
    {
        if (await authorization.GetAuthorizedActorIdAsync(LeaguePermission.ViewSeasons) is null)
            return Result<QualificationAdminView>.Failure("Access denied.");
        var season = await db.LeagueSeasons.AsNoTracking().SingleOrDefaultAsync(x => x.Id == seasonId, token);
        var tier = await db.LeagueTiers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tierId && x.LeagueSeasonId == seasonId, token);
        if (season is null || tier is null || tier.AdmissionMode is not (LeagueAdmissionMode.QualificationBased or LeagueAdmissionMode.Hybrid))
            return Result<QualificationAdminView>.Failure("Qualification is unavailable for this tier.");
        var sources = await db.Tournaments.AsNoTracking().Where(x => x.GameId == season.GameId && x.Format == TournamentFormat.League &&
            x.Status == TournamentStatus.Completed && !db.LeagueQualificationPlayoffRounds.Any(p => p.TournamentId == x.Id))
            .OrderBy(x => x.Name).ThenBy(x => x.Id).Select(x => new QualificationSourceOption(x.Id, x.Name)).ToListAsync(token);
        var rule = await FindRuleAsync(tierId, token);
        var run = rule is null ? null : await db.LeagueQualificationRuns.AsNoTracking().Where(x => x.QualificationRuleId == rule.Id)
            .OrderByDescending(x => x.RunRevision).FirstOrDefaultAsync(token);
        var disputes = new List<QualificationAdminDispute>();
        var count = 0;
        if (run is not null)
        {
            count = await db.LeagueQualificationCandidates.CountAsync(x => x.LeagueQualificationRunId == run.Id, token);
            var rows = await db.LeagueQualificationDisputes.AsNoTracking().Where(x => x.LeagueQualificationRunId == run.Id)
                .OrderBy(x => x.FirstAffectedRank).ToListAsync(token);
            var disputeIds = rows.Select(x => x.Id).ToArray();
            var rounds = await db.LeagueQualificationPlayoffRounds.AsNoTracking().Where(x => disputeIds.Contains(x.DisputeId))
                .OrderBy(x => x.Sequence).ToListAsync(token);
            var tournamentIds = rounds.Select(x => x.TournamentId).ToArray();
            var matches = await db.Matches.AsNoTracking().Where(x => x.TournamentId.HasValue && tournamentIds.Contains(x.TournamentId.Value))
                .OrderBy(x => x.RoundNumber).ThenBy(x => x.Id)
                .Select(x => new { TournamentId = x.TournamentId!.Value,
                    Match = new QualificationAdminMatch(x.Id, x.PlayerOne == null ? "Unassigned" : x.PlayerOne.GamerTag,
                        x.PlayerTwo == null ? "Unassigned" : x.PlayerTwo.GamerTag, x.Status) }).ToListAsync(token);
            var byTournament = matches.ToLookup(x => x.TournamentId, x => x.Match);
            foreach (var dispute in rows)
                disputes.Add(new(dispute.Id, dispute.FirstAffectedRank, dispute.LastAffectedRank, dispute.PlacesAvailable,
                    dispute.ResolvedAtUtc.HasValue, rows.Any(child => rounds.Any(round => round.DisputeId == dispute.Id && child.ParentRoundId == round.Id)), dispute.VacancyReservationId.HasValue, rounds.Where(x => x.DisputeId == dispute.Id)
                        .Select(x => new QualificationAdminRound(x.Id, x.Sequence, x.Format, x.FinalizedAtUtc.HasValue,
                            byTournament[x.TournamentId].ToArray())).ToArray()));
        }
        return Result<QualificationAdminView>.Success(new(season.Name, season.State, tier.Ordinal, tier.QualificationPlaces,
            rule?.SourceTournamentId, rule?.FirstRank ?? 1, rule?.LastRank ?? tier.QualificationPlaces, rule?.Revision ?? 0,
            run?.Id, run?.State, count, sources, disputes));
    }
}
