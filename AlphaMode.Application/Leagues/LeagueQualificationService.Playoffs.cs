using AlphaMode.Application.Common.Models;
using AlphaMode.Application.TournamentFixtures.Services;
using AlphaMode.Application.TournamentMatches.Services;
using AlphaMode.Application.TournamentStandings.Interfaces;
using AlphaMode.Application.Tournaments.DTOs;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Leagues;

public sealed record QualificationPlayoffRequest(Guid DisputeId, Guid OperationId);
public sealed record QualificationPlayoffScore(Guid RoundId, Guid MatchId, int Home, int Away,
    bool ExtraTime, int? HomePenalties, int? AwayPenalties);

public sealed partial class LeagueQualificationService
{
    private sealed record PlayoffRoute(Guid SeasonId, Guid GameId, Guid SourceId, Guid RunId, Guid TierId);

    public async Task<Result<Guid>> CreatePlayoffAsync(QualificationPlayoffRequest input, TournamentService tournaments,
        ITournamentStandingsQueryService standings, CancellationToken token = default)
    {
        var actor = await authorization.GetAuthorizedActorIdAsync(LeaguePermission.RunQualification);
        if (actor is null) return Result<Guid>.Failure("Access denied.");
        if (input.OperationId == Guid.Empty) return Result<Guid>.Failure("A playoff operation identifier is required.");
        var route = await FindPlayoffRouteAsync(input.DisputeId, token);
        if (route is null) return Result<Guid>.Failure("Dispute not found.");
        var tournamentId = Guid.NewGuid();
        var targetIds = await LeagueRosterQueries.GetTournamentIdsAsync(db, route.SeasonId, token);
        var result = await transaction.ExecuteSerializableAsync(route.SeasonId,
            targetIds.Concat([route.SourceId, tournamentId]).ToArray(), async ct =>
        {
            var replay = await db.LeagueQualificationPlayoffRounds.AsNoTracking().SingleOrDefaultAsync(x => x.OperationId == input.OperationId, ct);
            if (replay is not null)
                return replay.DisputeId == input.DisputeId ? Result<Guid>.Success(replay.Id) : Result<Guid>.Failure("Operation belongs to another dispute.");
            if (!(await LeagueRosterQueries.GetTournamentIdsAsync(db, route.SeasonId, ct)).ToHashSet().SetEquals(targetIds))
                return Result<Guid>.Failure("League linkage changed. Reload and retry.");
            var run = await db.LeagueQualificationRuns.SingleAsync(x => x.Id == route.RunId, ct);
            if (!await VerifySourceAsync(run, route, actor, ct))
                return Result<Guid>.Success(Guid.Empty, "Qualification is paused for source review.");
            var dispute = await db.LeagueQualificationDisputes.SingleAsync(x => x.Id == input.DisputeId, ct);
            if (dispute.ResolvedAtUtc is not null || await IsSupersededDisputeAsync(dispute, ct)) return Result<Guid>.Failure("The dispute is already resolved.");
            var previous = await db.LeagueQualificationPlayoffRounds.AsNoTracking().Where(x => x.DisputeId == dispute.Id)
                .OrderByDescending(x => x.Sequence).FirstOrDefaultAsync(ct);
            if (previous?.FinalizedAtUtc is null && previous is not null)
                return Result<Guid>.Failure("An official playoff is already open.");
            var rule = await db.QualificationRules.AsNoTracking().SingleAsync(x => x.Id == run.QualificationRuleId, ct);
            Guid[] entrants;
            var first = dispute.FirstAwardRank ?? Math.Max(rule.FirstRank, dispute.FirstAffectedRank);
            var places = dispute.PlacesAvailable;
            if (previous is null)
            {
                entrants = await db.LeagueQualificationDisputePlayers.AsNoTracking().Where(x => x.DisputeId == dispute.Id)
                    .OrderBy(x => x.PlayerId).Select(x => x.PlayerId).ToArrayAsync(ct);
                if (entrants.Length == 0)
                    entrants = await db.LeagueQualificationCandidates.AsNoTracking().Where(x => x.LeagueQualificationRunId == run.Id &&
                        x.Rank == dispute.FirstAffectedRank).OrderBy(x => x.PlayerId).Select(x => x.PlayerId).ToArrayAsync(ct);
            }
            else
            {
                if (await db.LeagueQualificationDisputes.AnyAsync(x => x.ParentRoundId == previous.Id, ct))
                    return Result<Guid>.Failure("Resolve the independent child playoff scopes.");
                var unresolved = await ReadUnresolvedGroupAsync(previous, ct);
                if (unresolved is null) return Result<Guid>.Failure("The previous playoff did not leave an unresolved boundary.");
                entrants = unresolved.Value.Players;
                first = unresolved.Value.First;
                places = unresolved.Value.Places;
            }
            if (entrants.Length <= places || entrants.Length < 2 ||
                await db.Players.CountAsync(x => entrants.Contains(x.Id) && x.IsActive, ct) != entrants.Length)
                return Result<Guid>.Failure("The recorded tied entrants must all be eligible before creating an official playoff.");
            var now = clock.GetUtcNow();
            var tier = await db.LeagueTiers.AsNoTracking().SingleAsync(x => x.Id == route.TierId, ct);
            if (tier.RosterLockedAtUtc != null || tier.ScheduledRosterLockAtUtc <= now)
                return Result<Guid>.Failure("The tier roster is locked.");
            var format = entrants.Length == 2 && places == 1 ? TournamentFormat.SingleElimination : TournamentFormat.League;
            var sequence = (previous?.Sequence ?? 0) + 1;
            var created = await tournaments.CreateCoreAsync(new CreateTournamentRequest
            {
                Name = $"Qualification playoff {dispute.Id:N} round {sequence}", GameId = route.GameId, Format = format,
                MaxPlayers = entrants.Length, StartDate = now.UtcDateTime, EndDate = tier.ScheduledRosterLockAtUtc.UtcDateTime,
                Legs = 1
            }, tournamentId, ct);
            if (!created.Succeeded) return Result<Guid>.Failure(created.Error!);
            var eventItem = await db.Tournaments.SingleAsync(x => x.Id == tournamentId, ct);
            eventItem.Status = TournamentStatus.Upcoming;
            var round = new LeagueQualificationPlayoffRound
            {
                DisputeId = dispute.Id, TournamentId = tournamentId, OperationId = input.OperationId, Sequence = sequence,
                FirstAwardRank = first, PlacesAvailable = places, Format = format, CreatedAtUtc = now
            };
            db.LeagueQualificationPlayoffRounds.Add(round);
            db.LeagueQualificationPlayoffEntrants.AddRange(entrants.Select(x => new LeagueQualificationPlayoffEntrant
                { PlayoffRoundId = round.Id, PlayerId = x }));
            db.Matches.AddRange(TournamentFixtureService.BuildQualificationPlayoff(tournamentId, route.GameId, format, entrants));
            if (format == TournamentFormat.League)
            {
                var initialized = await standings.InitialiseAsync(tournamentId, entrants, ct);
                if (!initialized.Succeeded) return Result<Guid>.Failure(initialized.Error!);
            }
            Audit(actor, nameof(LeagueQualificationPlayoffRound), round.Id, "LeagueQualificationPlayoffCreated",
                new { round.DisputeId, round.TournamentId, round.Sequence, Entrants = entrants, first, places });
            await db.SaveChangesAsync(ct);
            return Result<Guid>.Success(round.Id);
        }, token);
        return result.Succeeded && result.Value == Guid.Empty ? Result<Guid>.Failure(result.Message!) : result;
    }

    public async Task<Result<bool>> RecordPlayoffScoreAsync(QualificationPlayoffScore input, MatchResultProcessor processor,
        CancellationToken token = default)
    {
        var actor = await authorization.GetAuthorizedActorIdAsync(LeaguePermission.RunQualification);
        if (actor is null) return Result<bool>.Failure("Access denied.");
        return await InPlayoffAsync(input.RoundId, async (round, route, ct) =>
        {
            if (round.FinalizedAtUtc.HasValue) return Result<bool>.Failure("Finalized playoffs cannot accept score changes.");
            var scope = await db.LeagueQualificationDisputes.SingleAsync(x => x.Id == round.DisputeId, ct);
            if (await IsSupersededDisputeAsync(scope, ct))
                return Result<bool>.Failure("This playoff was superseded by vacancy review.");
            var match = await db.Matches.Include(x => x.Tournament).Include(x => x.Score).Include(x => x.PlayerOne).Include(x => x.PlayerTwo)
                .SingleOrDefaultAsync(x => x.Id == input.MatchId && x.TournamentId == round.TournamentId, ct);
            if (match is null || match.Status is not (MatchStatus.Pending or MatchStatus.Scheduled or MatchStatus.Live) ||
                match.IsRanked || match.PlayerOne?.IsActive != true || match.PlayerTwo?.IsActive != true)
                return Result<bool>.Failure("This match cannot accept a playoff score.");
            var entrants = await db.LeagueQualificationPlayoffEntrants.Where(x => x.PlayoffRoundId == round.Id)
                .Select(x => x.PlayerId).ToListAsync(ct);
            if (!entrants.Contains(match.PlayerOne.Id) || !entrants.Contains(match.PlayerTwo.Id))
                return Result<bool>.Failure("Fixture participants differ from the recorded playoff entrants.");
            var scored = await processor.ProcessPlayoffAsync(match, input.Home, input.Away, input.ExtraTime, input.HomePenalties, input.AwayPenalties, ct);
            if (!scored.Succeeded) return Result<bool>.Failure(scored.Error!);
            Audit(actor, nameof(Match), match.Id, "LeagueQualificationPlayoffScoreRecorded", new
                { RoundId = round.Id, input.Home, input.Away, input.HomePenalties, input.AwayPenalties });
            await db.SaveChangesAsync(ct);
            return Result<bool>.Success(true);
        }, token);
    }

    public async Task<Result<bool>> FinalizePlayoffAsync(Guid roundId, CancellationToken token = default)
    {
        var actor = await authorization.GetAuthorizedActorIdAsync(LeaguePermission.RunQualification);
        if (actor is null) return Result<bool>.Failure("Access denied.");
        var result = await InPlayoffAsync(roundId, async (round, route, ct) =>
        {
            if (round.FinalizedAtUtc.HasValue) return Result<bool>.Success(true);
            var run = await db.LeagueQualificationRuns.SingleAsync(x => x.Id == route.RunId, ct);
            if (!await VerifySourceAsync(run, route, actor, ct))
                return Result<bool>.Success(false, "Qualification is paused for source review.");
            var entrants = await db.LeagueQualificationPlayoffEntrants.Where(x => x.PlayoffRoundId == round.Id).ToArrayAsync(ct);
            var ids = entrants.Select(x => x.PlayerId).ToHashSet();
            if (await db.Players.CountAsync(x => ids.Contains(x.Id) && x.IsActive, ct) != ids.Count)
                return Result<bool>.Failure("A recorded playoff entrant is no longer eligible.");
            var fixtures = await db.Matches.Include(x => x.Score).AsNoTracking().Where(x => x.TournamentId == round.TournamentId)
                .OrderBy(x => x.Id).ToArrayAsync(ct);
            var expected = (long)ids.Count * (ids.Count - 1) / 2;
            if (fixtures.Length != expected || fixtures.Any(x => x.Status != MatchStatus.Completed || x.Score is null ||
                x.ResultType != MatchResultType.Played || x.IsRanked || !x.PlayerOneId.HasValue || !x.PlayerTwoId.HasValue ||
                x.PlayerOneId == x.PlayerTwoId || !ids.Contains(x.PlayerOneId.Value) || !ids.Contains(x.PlayerTwoId.Value)) ||
                fixtures.Select(x => x.PlayerOneId!.Value.CompareTo(x.PlayerTwoId!.Value) < 0
                    ? (x.PlayerOneId, x.PlayerTwoId) : (x.PlayerTwoId, x.PlayerOneId)).Distinct().LongCount() != expected)
                return Result<bool>.Failure("The complete official fixture set and finalized scores are required.");
            IReadOnlyList<CompetitiveRank> rankings;
            if (round.Format == TournamentFormat.SingleElimination)
            {
                if (fixtures.Length != 1 || fixtures[0].WinnerId is not { } winner || !ids.Contains(winner))
                    return Result<bool>.Failure("The deciding match requires a valid winner.");
                rankings = ids.Select(id => new CompetitiveRank(id, id == winner ? 1 : 2)).ToArray();
            }
            else
            {
                var table = await db.TournamentStandings.AsNoTracking().Where(x => x.TournamentId == round.TournamentId)
                    .Select(x => new CompetitiveScore(x.PlayerId, x.Points, x.ScoreFor, x.ScoreAgainst, x.Wins)).ToListAsync(ct);
                if (!table.Select(x => x.PlayerId).ToHashSet().SetEquals(ids))
                    return Result<bool>.Failure("The playoff standings are inconsistent.");
                rankings = Rank(table);
            }
            var dispute = await db.LeagueQualificationDisputes.SingleAsync(x => x.Id == round.DisputeId, ct);
            if (await IsSupersededDisputeAsync(dispute, ct)) return Result<bool>.Failure("This playoff was superseded by vacancy review.");
            var skip = dispute.FirstAwardRank.HasValue ? 0 : Math.Max(0, round.FirstAwardRank - dispute.FirstAffectedRank);
            var upper = skip + round.PlacesAvailable;
            var unresolved = false;
            var now = clock.GetUtcNow();
            var firstPosition = round.FirstAwardRank - skip;
            foreach (var group in rankings.GroupBy(x => x.Rank))
            {
                var end = group.Key + group.Count() - 1;
                var firstAward = Math.Max(group.Key, skip + 1);
                var overlap = Math.Min(end, upper) - firstAward + 1;
                foreach (var rank in group) entrants.Single(x => x.PlayerId == rank.PlayerId).PlayoffRank = rank.Rank;
                if (overlap <= 0) continue;
                if (overlap != group.Count())
                {
                    unresolved = true;
                    StageDispute(run.Id, dispute.FirstAffectedRank + group.Key - 1, dispute.FirstAffectedRank + end - 1, firstPosition + firstAward - 1,
                        overlap, group.Select(x => x.PlayerId), now, parentRound: round.Id);
                    continue;
                }
                foreach (var rank in group)
                {
                    var entrant = entrants.Single(x => x.PlayerId == rank.PlayerId);
                    if (group.Count() == 1) entrant.AwardedQualificationRank = firstPosition + group.Key - 1;
                    else entrant.QualifiedAtRank = firstPosition + group.Key - 1;
                }
            }
            round.FinalizedAtUtc = now;
            round.ResultFingerprint = Hash(fixtures.Select(x => new
            {
                x.Id, x.PlayerOneId, x.PlayerTwoId, x.WinnerId, x.Score!.PlayerOneScore, x.Score.PlayerTwoScore,
                x.Score.PlayerOnePenaltyScore, x.Score.PlayerTwoPenaltyScore
            }));
            if (!unresolved)
            {
                dispute.ResolvedAtUtc = now;
                var leaf = dispute;
                while (leaf.ParentRoundId is { } parentRound)
                {
                    if (await db.LeagueQualificationDisputes.AnyAsync(x => x.ParentRoundId == parentRound &&
                        x.Id != leaf.Id && x.ResolvedAtUtc == null, ct))
                        break;
                    var parentId = await db.LeagueQualificationPlayoffRounds.Where(x => x.Id == parentRound)
                        .Select(x => x.DisputeId).SingleAsync(ct);
                    leaf = await db.LeagueQualificationDisputes.SingleAsync(x => x.Id == parentId, ct);
                    leaf.ResolvedAtUtc = now;
                }
            }
            var tournament = await db.Tournaments.SingleAsync(x => x.Id == round.TournamentId, ct);
            tournament.Status = TournamentStatus.Completed;
            Audit(actor, nameof(LeagueQualificationPlayoffRound), round.Id, "LeagueQualificationPlayoffFinalized",
                new { round.ResultFingerprint, Unresolved = unresolved, Outcomes = entrants.Select(x => new { x.PlayerId, x.PlayoffRank, x.AwardedQualificationRank, x.QualifiedAtRank }) });
            await db.SaveChangesAsync(ct);
            return Result<bool>.Success(true);
        }, token);
        return result.Succeeded && !result.Value ? Result<bool>.Failure(result.Message!) : result;
    }

    private async Task<bool> IsSupersededDisputeAsync(LeagueQualificationDispute dispute, CancellationToken token)
    {
        while (true)
        {
            if (dispute.SupersededAtUtc.HasValue) return true;
            if (dispute.ParentRoundId is not { } parent) return false;
            dispute = await (from round in db.LeagueQualificationPlayoffRounds
                join scope in db.LeagueQualificationDisputes on round.DisputeId equals scope.Id
                where round.Id == parent select scope).SingleAsync(token);
        }
    }

    private async Task<(Guid[] Players, int First, int Places)?> ReadUnresolvedGroupAsync(LeagueQualificationPlayoffRound round, CancellationToken token)
    {
        var entrants = await db.LeagueQualificationPlayoffEntrants.Where(x => x.PlayoffRoundId == round.Id && x.PlayoffRank.HasValue)
            .ToListAsync(token);
        var dispute = await db.LeagueQualificationDisputes.SingleAsync(x => x.Id == round.DisputeId, token);
        var skip = round.Sequence == 1 ? Math.Max(0, round.FirstAwardRank - dispute.FirstAffectedRank) : 0;
        foreach (var group in entrants.GroupBy(x => x.PlayoffRank!.Value).OrderBy(x => x.Key))
        {
            var first = Math.Max(group.Key, skip + 1);
            var places = Math.Min(group.Key + group.Count() - 1, skip + round.PlacesAvailable) - first + 1;
            if (places > 0 && places < group.Count() && group.All(x => x.AwardedQualificationRank is null))
                return (group.Select(x => x.PlayerId).Order().ToArray(), round.FirstAwardRank + first - skip - 1, places);
        }
        return null;
    }

    private async Task<Result<bool>> InPlayoffAsync(Guid roundId,
        Func<LeagueQualificationPlayoffRound, PlayoffRoute, CancellationToken, Task<Result<bool>>> command, CancellationToken token)
    {
        var target = await db.LeagueQualificationPlayoffRounds.AsNoTracking().SingleOrDefaultAsync(x => x.Id == roundId, token);
        var route = target is null ? null : await FindPlayoffRouteAsync(target.DisputeId, token);
        if (target is null || route is null) return Result<bool>.Failure("Playoff not found.");
        var ids = await LeagueRosterQueries.GetTournamentIdsAsync(db, route.SeasonId, token);
        return await transaction.ExecuteSerializableAsync(route.SeasonId, ids.Concat([route.SourceId, target.TournamentId]).ToArray(), async ct =>
        {
            if (!(await LeagueRosterQueries.GetTournamentIdsAsync(db, route.SeasonId, ct)).ToHashSet().SetEquals(ids))
                return Result<bool>.Failure("League linkage changed. Reload and retry.");
            var current = await db.LeagueQualificationPlayoffRounds.SingleAsync(x => x.Id == roundId, ct);
            return await command(current, route, ct);
        }, token);
    }

    private Task<PlayoffRoute?> FindPlayoffRouteAsync(Guid id, CancellationToken token) =>
        (from dispute in db.LeagueQualificationDisputes.AsNoTracking()
         join run in db.LeagueQualificationRuns on dispute.LeagueQualificationRunId equals run.Id
         join rule in db.QualificationRules on run.QualificationRuleId equals rule.Id
         join season in db.LeagueSeasons on rule.LeagueSeasonId equals season.Id
         where dispute.Id == id
         select new PlayoffRoute(season.Id, season.GameId, rule.SourceTournamentId, run.Id, rule.LeagueTierId)).SingleOrDefaultAsync(token);

    private async Task<bool> VerifySourceAsync(LeagueQualificationRun run, PlayoffRoute route, string actor, CancellationToken token)
    {
        if (!run.IsCurrent || run.State != LeagueQualificationRunState.Captured) return false;
        var source = await ReadSourceAsync(route.SourceId, route.GameId, token);
        if (source is not null && run.FingerprintVersion == FingerprintVersion && run.SourceFingerprint == source.Fingerprint)
            return true;
        run.State = LeagueQualificationRunState.ReviewRequired;
        Audit(actor, nameof(LeagueQualificationRun), run.Id, "LeagueQualificationSourceChanged",
            new { Previous = run.SourceFingerprint, Current = source?.Fingerprint });
        await db.SaveChangesAsync(token);
        return false;
    }
}
