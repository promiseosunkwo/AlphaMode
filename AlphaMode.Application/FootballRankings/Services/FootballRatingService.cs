using System.Diagnostics;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.FootballRankings.Interfaces;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AlphaMode.Application.FootballRankings.Services;

public sealed class FootballRatingService(
    IApplicationDbContext context, IResultTransaction? transaction = null,
    ChampionshipResultOptions? championship = null, ILogger<FootballRatingService>? logger = null) : IFootballRatingService
{
    public async Task<Result> ApplyMatchAsync(Match match, CancellationToken cancellationToken = default)
    {
        var eligibility = RankedMatchEligibilityPolicy.Validate(match);
        if (!eligibility.Succeeded) return Result.Success(eligibility.Error);
        var persisted = await context.Matches.AsNoTracking().Where(m => m.Id == match.Id)
            .Select(m => new { m.QualificationStageId, m.ChampionshipStageId, m.GameId, m.TournamentId }).SingleOrDefaultAsync(cancellationToken);
        if (persisted?.QualificationStageId is not null) return Result.Success("Qualification matches are unranked.");
        if (persisted?.ChampionshipStageId is not null || match.ChampionshipStageId.HasValue)
        {
            if (championship?.Enabled != true || !context.HasRatingLock(match.GameId) ||
                persisted?.ChampionshipStageId != match.ChampionshipStageId || persisted?.GameId != match.GameId ||
                persisted.TournamentId != match.TournamentId)
                return Result.Failure("Championship ratings require the enabled championship result transaction.");
        }
        if (transaction is not null && !context.HasRatingLock(match.GameId))
            return Result.Failure("The game rating lock is required.");

        var existing = await HistoryForMatchAsync(match.Id, cancellationToken);
        if (existing.Count > 0)
            return await ValidatePairAndSequenceAsync(match, existing, cancellationToken);

        var sequence = await context.GetNextFootballRatingSequenceAsync(cancellationToken);
        if (sequence <= 0 || await context.FootballRatingHistories.AnyAsync(
            h => h.GameId == match.GameId && h.ProcessingSequence == sequence, cancellationToken))
            return Result.Failure("The allocated Elo sequence conflicts with the stored game history.");

        var rankings = await LoadRankingsAsync(match.GameId, new[] { match.PlayerOneId!.Value, match.PlayerTwoId!.Value }, cancellationToken);
        var at = DateTime.UtcNow;
        var first = CreateHistory(match, match.PlayerOneId.Value, match.PlayerTwoId.Value, sequence, at);
        var second = CreateHistory(match, match.PlayerTwoId.Value, match.PlayerOneId.Value, sequence, at);
        ApplyCore(match, first, second, rankings);
        context.FootballRatingHistories.AddRange(first, second);
        return Result.Success("Elo ratings updated.");
    }

    public async Task<Result> VerifyMatchHistoryAsync(Match match, CancellationToken token = default)
    {
        var rows = await HistoryForMatchAsync(match.Id, token);
        if (!RankedMatchEligibilityPolicy.Validate(match).Succeeded)
            return rows.Count == 0 ? Result.Success() : Result.Failure("An ineligible match has Elo history.");
        return await ValidatePairAndSequenceAsync(match, rows, token);
    }

    public async Task<Result> RebuildGameAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        if (gameId == Guid.Empty) return Result.Failure("Game is required for an Elo rebuild.");
        if (transaction is not null && !context.HasRatingLock(gameId))
            return await transaction.ExecuteGameAsync(gameId, async (scope, ct) =>
            {
                var result = await scope.GetRequiredService<IFootballRatingService>().RebuildGameAsync(gameId, ct);
                if (result.Succeeded) await scope.GetRequiredService<IApplicationDbContext>().SaveChangesAsync(ct);
                return result;
            }, cancellationToken);

        var started = Stopwatch.GetTimestamp();
        try
        {
            var history = await context.FootballRatingHistories.Include(h => h.Match).ThenInclude(m => m.Score)
                .Where(h => h.GameId == gameId || h.Match.GameId == gameId).ToListAsync(cancellationToken);
            var ledger = new List<(Match Match, FootballRatingHistory One, FootballRatingHistory Two)>();
            var sequences = new HashSet<long>();
            foreach (var group in history.GroupBy(h => h.MatchId))
            {
                var rows = group.ToArray();
                var match = rows[0].Match;
                if (match is null || match.GameId != gameId || !PairIsValid(match, rows) ||
                    !sequences.Add(rows[0].ProcessingSequence))
                    return Result.Failure($"Elo ledger integrity check failed for match {group.Key}.");

                var one = rows.Single(h => h.PlayerId == match.PlayerOneId);
                var two = rows.Single(h => h.PlayerId == match.PlayerTwoId);
                ledger.Add((match, one, two));
            }

            var rankings = await LoadRankingsAsync(gameId, null, cancellationToken);
            var ledgerCounts = history.GroupBy(h => h.PlayerId).ToDictionary(group => group.Key, group => group.Count());
            if (rankings.Values.Any(r => r.MatchesPlayed != ledgerCounts.GetValueOrDefault(r.PlayerId) ||
                (r.MatchesPlayed == 0 && r.EloRating != EloCalculator.InitialRating)))
                return Result.Failure("Stored rankings disagree with the game Elo ledger.");
            foreach (var ranking in rankings.Values)
            {
                ranking.EloRating = EloCalculator.InitialRating;
                ranking.MatchesPlayed = 0;
                ranking.Wins = 0;
                ranking.Draws = 0;
                ranking.Losses = 0;
                ranking.GoalsFor = 0;
                ranking.GoalsAgainst = 0;
                ranking.LastRankedMatchAt = null;
            }

            foreach (var (match, one, two) in ledger.OrderBy(x => x.One.ProcessingSequence))
                ApplyCore(match, one, two, rankings);
            return Result.Success("Game Elo ratings rebuilt successfully.");
        }
        finally
        {
            logger?.LogInformation("Elo replay elapsed {ElapsedMs:F1} ms.", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private Task<List<FootballRatingHistory>> HistoryForMatchAsync(Guid matchId, CancellationToken token) =>
        context.FootballRatingHistories.AsNoTracking().Where(h => h.MatchId == matchId).ToListAsync(token);

    private async Task<Result> ValidatePairAndSequenceAsync(Match match, IReadOnlyList<FootballRatingHistory> rows, CancellationToken token)
    {
        if (!PairIsValid(match, rows) || await context.FootballRatingHistories.AnyAsync(h =>
            h.GameId == match.GameId && h.ProcessingSequence == rows[0].ProcessingSequence && h.MatchId != match.Id, token))
            return Result.Failure("The match has invalid or incomplete Elo history.");
        return Result.Success("Elo was already processed for this match.");
    }

    private static bool PairIsValid(Match match, IReadOnlyList<FootballRatingHistory> rows) =>
        RankedMatchEligibilityPolicy.Validate(match).Succeeded && rows.Count == 2 &&
        rows[0].PlayerId != rows[1].PlayerId && rows[0].ProcessingSequence > 0 &&
        rows[0].ProcessingSequence == rows[1].ProcessingSequence &&
        rows.All(h => h.MatchId == match.Id && h.GameId == match.GameId &&
            ((h.PlayerId == match.PlayerOneId && h.OpponentPlayerId == match.PlayerTwoId) ||
             (h.PlayerId == match.PlayerTwoId && h.OpponentPlayerId == match.PlayerOneId)));

    private async Task<Dictionary<Guid, Ranking>> LoadRankingsAsync(Guid gameId, Guid[]? players, CancellationToken token)
    {
        var query = context.Rankings.Where(x => x.GameId == gameId);
        if (players is not null) query = query.Where(x => players.Contains(x.PlayerId));
        return await query.ToDictionaryAsync(x => x.PlayerId, token);
    }

    private void ApplyCore(Match match, FootballRatingHistory first, FootballRatingHistory second, Dictionary<Guid, Ranking> rankings)
    {
        var one = GetOrCreate(first.PlayerId, match.GameId, rankings);
        var two = GetOrCreate(second.PlayerId, match.GameId, rankings);
        var score = match.Score!;
        var result = match.WinnerId == first.PlayerId ? 1m : match.WinnerId == second.PlayerId ? 0m : 0.5m;
        var calculation = EloCalculator.Calculate(one.EloRating, two.EloRating, result);
        ApplyRankingResult(one, first, calculation.PlayerOneRatingBefore, calculation.PlayerOneChange,
            calculation.PlayerOneRatingAfter, result, score.PlayerOneScore, score.PlayerTwoScore, match.ScheduledAt);
        ApplyRankingResult(two, second, calculation.PlayerTwoRatingBefore, calculation.PlayerTwoChange,
            calculation.PlayerTwoRatingAfter, calculation.PlayerTwoResult, score.PlayerTwoScore, score.PlayerOneScore, match.ScheduledAt);
    }

    private Ranking GetOrCreate(Guid playerId, Guid gameId, Dictionary<Guid, Ranking> rankings)
    {
        if (rankings.TryGetValue(playerId, out var ranking)) return ranking;
        ranking = new Ranking { Id = Guid.NewGuid(), PlayerId = playerId, GameId = gameId, EloRating = EloCalculator.InitialRating };
        rankings.Add(playerId, ranking);
        context.Rankings.Add(ranking);
        return ranking;
    }

    private static void ApplyRankingResult(Ranking ranking, FootballRatingHistory history, decimal before,
        decimal change, decimal after, decimal result, int goalsFor, int goalsAgainst, DateTime? playedAt)
    {
        ranking.EloRating = after;
        ranking.MatchesPlayed++;
        if (result == 1m) ranking.Wins++;
        else if (result == 0.5m) ranking.Draws++;
        else ranking.Losses++;
        ranking.GoalsFor += goalsFor;
        ranking.GoalsAgainst += goalsAgainst;
        ranking.LastRankedMatchAt = playedAt ?? history.ProcessedAt;

        history.RatingBefore = before;
        history.RatingChange = change;
        history.RatingAfter = after;
        history.GoalsFor = goalsFor;
        history.GoalsAgainst = goalsAgainst;
        history.ResultScore = result;
    }

    private static FootballRatingHistory CreateHistory(Match match, Guid playerId, Guid opponentId, long sequence, DateTime processedAt) =>
        new() { Id = Guid.NewGuid(), MatchId = match.Id, PlayerId = playerId, OpponentPlayerId = opponentId,
            GameId = match.GameId, ProcessingSequence = sequence, ProcessedAt = processedAt };
}
