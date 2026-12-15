using System.Security.Cryptography;
using System.Text.Json;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Leagues.Interfaces;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Leagues;

public sealed record QualificationRuleInput(Guid SeasonId, Guid TierId, Guid SourceTournamentId,
    int FirstRank, int LastRank, int ExpectedRevision);
public sealed record QualificationCaptureInput(Guid SeasonId, Guid TierId, int RuleRevision, Guid OperationId);

public sealed partial class LeagueQualificationService(IApplicationDbContext db, ILeagueTransaction transaction,
    ILeagueAuthorization authorization, TimeProvider clock)
{
    private const int FingerprintVersion = 1;

    public async Task<Result<int>> ConfigureAsync(QualificationRuleInput input, CancellationToken token = default)
    {
        var actor = await authorization.GetAuthorizedActorIdAsync(LeaguePermission.RunQualification);
        if (actor is null) return Result<int>.Failure("Access denied.");
        var ids = await LeagueRosterQueries.GetTournamentIdsAsync(db, input.SeasonId, token);
        return await transaction.ExecuteSerializableAsync(input.SeasonId, ids.Append(input.SourceTournamentId).ToArray(), async ct =>
        {
            var tier = await db.LeagueTiers.SingleOrDefaultAsync(x => x.Id == input.TierId && x.LeagueSeasonId == input.SeasonId, ct);
            var season = await db.LeagueSeasons.SingleOrDefaultAsync(x => x.Id == input.SeasonId, ct);
            if (tier is null || season?.State != LeagueSeasonState.Draft || !ids.Contains(tier.TournamentId) ||
                !(await LeagueRosterQueries.GetTournamentIdsAsync(db, input.SeasonId, ct)).ToHashSet().SetEquals(ids))
                return Result<int>.Failure("A current Draft tier is required.");
            if (tier.AdmissionMode is not (LeagueAdmissionMode.QualificationBased or LeagueAdmissionMode.Hybrid) ||
                input.FirstRank < 1 || input.LastRank < input.FirstRank ||
                (long)input.LastRank - input.FirstRank + 1 != tier.QualificationPlaces)
                return Result<int>.Failure("The qualifying rank interval must match the tier's qualification allocation.");
            var latest = await FindRuleAsync(tier.Id, ct);
            if ((latest?.Revision ?? 0) != input.ExpectedRevision)
                return Result<int>.Failure("The qualification rule changed. Reload before saving.");
            var source = await ReadSourceAsync(input.SourceTournamentId, season.GameId, ct);
            if (source is null || ids.Contains(input.SourceTournamentId) || source.Ranks.Count < input.LastRank)
                return Result<int>.Failure("Choose a completed same-game league with finalized standings covering the qualifying positions.");
            var rule = new QualificationRule
            {
                LeagueSeasonId = season.Id, LeagueTierId = tier.Id, SourceTournamentId = input.SourceTournamentId,
                FirstRank = input.FirstRank, LastRank = input.LastRank, Revision = input.ExpectedRevision + 1
            };
            db.QualificationRules.Add(rule);
            Audit(actor, nameof(QualificationRule), rule.Id, "LeagueQualificationRuleConfigured",
                new { tier.Id, rule.SourceTournamentId, rule.Revision, rule.FirstRank, rule.LastRank });
            await db.SaveChangesAsync(ct);
            return Result<int>.Success(rule.Revision);
        }, token);
    }

    public async Task<Result<Guid>> CaptureAsync(QualificationCaptureInput input, CancellationToken token = default)
    {
        var actor = await authorization.GetAuthorizedActorIdAsync(LeaguePermission.RunQualification);
        if (actor is null) return Result<Guid>.Failure("Access denied.");
        if (input.OperationId == Guid.Empty) return Result<Guid>.Failure("A qualification operation identifier is required.");
        var rule = await FindRuleAsync(input.TierId, token);
        if (rule is null || rule.LeagueSeasonId != input.SeasonId || rule.Revision != input.RuleRevision)
            return Result<Guid>.Failure("The qualification rule changed. Reload before capturing.");
        var ids = await LeagueRosterQueries.GetTournamentIdsAsync(db, input.SeasonId, token);
        return await transaction.ExecuteSerializableAsync(input.SeasonId, ids.Append(rule.SourceTournamentId).ToArray(), async ct =>
        {
            var currentRule = await FindRuleAsync(input.TierId, ct);
            var season = await db.LeagueSeasons.SingleOrDefaultAsync(x => x.Id == input.SeasonId, ct);
            if (currentRule?.Id != rule.Id || season is null || season.State == LeagueSeasonState.Completed ||
                !(await LeagueRosterQueries.GetTournamentIdsAsync(db, season.Id, ct)).ToHashSet().SetEquals(ids))
                return Result<Guid>.Failure("Qualification configuration changed. Reload before capturing.");
            var existingOperation = await db.LeagueQualificationRuns.SingleOrDefaultAsync(x => x.OperationId == input.OperationId, ct);
            if (existingOperation is not null)
                return existingOperation.QualificationRuleId == rule.Id
                    ? Result<Guid>.Success(existingOperation.Id) : Result<Guid>.Failure("The operation belongs to another rule.");
            var current = await db.LeagueQualificationRuns.SingleOrDefaultAsync(x => x.QualificationRuleId == rule.Id && x.IsCurrent, ct);
            if (current is not null)
                return Result<Guid>.Failure("This rule has a current run. Review it before recapturing.");
            var source = await ReadSourceAsync(rule.SourceTournamentId, season.GameId, ct);
            if (source is null || source.Ranks.Count < rule.LastRank)
                return Result<Guid>.Failure("The source results cannot be reliably ranked.");
            var now = clock.GetUtcNow();
            var run = new LeagueQualificationRun
            {
                QualificationRuleId = rule.Id, OperationId = input.OperationId, CapturedAtUtc = now, SourceFinalizedAtUtc = now,
                IsCurrent = true, State = LeagueQualificationRunState.Captured, FingerprintVersion = FingerprintVersion,
                SourceFingerprint = source.Fingerprint,
                RunRevision = 1 + (await db.LeagueQualificationRuns.Where(x => x.QualificationRuleId == rule.Id)
                    .MaxAsync(x => (int?)x.RunRevision, ct) ?? 0)
            };
            db.LeagueQualificationRuns.Add(run);
            var sequence = 0;
            foreach (var group in source.Ranks.GroupBy(x => x.Rank))
            {
                var last = group.Key + group.Count() - 1;
                if (last < rule.FirstRank) continue;
                foreach (var player in group)
                    db.LeagueQualificationCandidates.Add(new()
                    {
                        LeagueQualificationRunId = run.Id, PlayerId = player.PlayerId, Rank = player.Rank, Sequence = ++sequence
                    });
                var places = Math.Min(last, rule.LastRank) - Math.Max(group.Key, rule.FirstRank) + 1;
                if (places > 0 && places < group.Count())
                    StageDispute(run.Id, group.Key, last, Math.Max(group.Key, rule.FirstRank), places,
                        group.Select(x => x.PlayerId), now);
            }
            Audit(actor, nameof(LeagueQualificationRun), run.Id, "LeagueQualificationCaptured",
                new { RuleId = rule.Id, rule.Revision, run.RunRevision, run.SourceFingerprint, Candidates = sequence });
            await db.SaveChangesAsync(ct);
            return Result<Guid>.Success(run.Id);
        }, token);
    }

    internal sealed record CompetitiveScore(Guid PlayerId, int Points, int GoalsFor, int GoalsAgainst, int Wins);
    internal sealed record CompetitiveRank(Guid PlayerId, int Rank);
    private sealed record SourceSnapshot(string Fingerprint, IReadOnlyList<CompetitiveRank> Ranks);

    internal static IReadOnlyList<CompetitiveRank> Rank(IEnumerable<CompetitiveScore> source)
    {
        var position = 0;
        var ranked = new List<CompetitiveRank>();
        foreach (var group in source.GroupBy(x => (x.Points, Difference: (long)x.GoalsFor - x.GoalsAgainst, x.GoalsFor, x.Wins))
            .OrderByDescending(x => x.Key.Points).ThenByDescending(x => x.Key.Difference)
            .ThenByDescending(x => x.Key.GoalsFor).ThenByDescending(x => x.Key.Wins))
        {
            // Player identifiers canonicalize the snapshot only. All tied players retain the same competitive rank.
            var rank = position + 1;
            foreach (var player in group.OrderBy(x => x.PlayerId))
            {
                ranked.Add(new(player.PlayerId, rank));
                position++;
            }
        }
        return ranked;
    }

    internal async Task<bool> HasRankableSourceAsync(Guid tournament, Guid game, int lastRank, CancellationToken token) =>
        await ReadSourceAsync(tournament, game, token) is { } source && source.Ranks.Count >= lastRank;

    private async Task<SourceSnapshot?> ReadSourceAsync(Guid tournamentId, Guid gameId, CancellationToken token)
    {
        var tournament = await db.Tournaments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tournamentId &&
            x.GameId == gameId && x.Format == TournamentFormat.League && x.Status == TournamentStatus.Completed, token);
        if (tournament is null || await db.LeagueQualificationPlayoffRounds.AnyAsync(x => x.TournamentId == tournamentId, token))
            return null;
        var matches = await db.Matches.AsNoTracking().Where(x => x.TournamentId == tournamentId && x.Status != MatchStatus.Cancelled)
            .OrderBy(x => x.Id).Select(x => new
            {
                x.Id, x.PlayerOneId, x.PlayerTwoId, x.Status, x.ResultType, x.WinnerId, x.ForfeitReason,
                Home = x.Score == null ? (int?)null : x.Score.PlayerOneScore,
                Away = x.Score == null ? (int?)null : x.Score.PlayerTwoScore
            }).ToListAsync(token);
        if (matches.Count == 0 || matches.Any(x => x.Status != MatchStatus.Completed || !x.PlayerOneId.HasValue ||
            !x.PlayerTwoId.HasValue || (x.ResultType == MatchResultType.Played && (!x.Home.HasValue || !x.Away.HasValue))))
            return null;
        var participants = matches.SelectMany(x => new[] { x.PlayerOneId!.Value, x.PlayerTwoId!.Value }).ToHashSet();
        var standings = await db.TournamentStandings.AsNoTracking().Where(x => x.TournamentId == tournamentId && x.Played > 0)
            .OrderBy(x => x.PlayerId).Select(x => new CompetitiveScore(x.PlayerId, x.Points, x.ScoreFor, x.ScoreAgainst, x.Wins))
            .ToArrayAsync(token);
        if (!participants.SetEquals(standings.Select(x => x.PlayerId))) return null;
        var fingerprint = Hash(new
        {
            Version = FingerprintVersion, tournament.Id, tournament.GameId, tournament.Legs, tournament.PointsForWin,
            tournament.PointsForDraw, tournament.PointsForLoss, Matches = matches, Standings = standings
        });
        return new(fingerprint, Rank(standings));
    }

    private void StageDispute(Guid run, int first, int last, int firstAward, int places, IEnumerable<Guid> players,
        DateTimeOffset now, Guid? parentRound = null, Guid? vacancyReservation = null)
    {
        var dispute = new LeagueQualificationDispute
        {
            LeagueQualificationRunId = run, FirstAffectedRank = first, LastAffectedRank = last, FirstAwardRank = firstAward,
            PlacesAvailable = places, CreatedAtUtc = now, ParentRoundId = parentRound, VacancyReservationId = vacancyReservation
        };
        db.LeagueQualificationDisputes.Add(dispute);
        db.LeagueQualificationDisputePlayers.AddRange(players.Select(id => new LeagueQualificationDisputePlayer
            { DisputeId = dispute.Id, PlayerId = id }));
    }

    private Task<QualificationRule?> FindRuleAsync(Guid tierId, CancellationToken token) =>
        db.QualificationRules.AsNoTracking().Where(x => x.LeagueTierId == tierId)
            .OrderByDescending(x => x.Revision).FirstOrDefaultAsync(token);

    private static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private void Audit(string actor, string entity, Guid id, string action, object details) =>
        db.AuditLogs.Add(new AuditLog
        {
            UserId = actor, EntityName = entity, EntityId = id.ToString(), Action = action,
            Changes = JsonSerializer.Serialize(details)
        });
}
