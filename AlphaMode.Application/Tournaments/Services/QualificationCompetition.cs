using System.Security.Cryptography;
using System.Text.Json;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;
using AlphaMode.Application.TournamentMatches.Requests;
using AlphaMode.Application.TournamentMatches.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Tournaments.Services;

public interface IQualificationAdministrator
{
    Task<string?> GetAdministratorIdAsync();
    Task<string?> GetUserIdAsync() => Task.FromResult<string?>(null);
}

public sealed class QualificationCompetition(
    IApplicationDbContext db, ITournamentRegistrationLock gate, QualificationOptions options,
    TimeProvider clock, IQualificationAdministrator administrator)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public static int NextEntrantCount(int entrants, int target)
    {
        if (target < 2 || entrants <= target)
            throw new ArgumentOutOfRangeException(nameof(entrants));

        var power = 1;
        while (power <= (entrants - 1) / 2)
            power *= 2;
        return Math.Max(power, target);
    }

    public Task<Result> PrepareAsync(Guid tournamentId, CancellationToken token = default) =>
        ExecuteAsync(tournamentId, async (stage, championship, actor, ct) =>
        {
            if (stage.QualificationFinalizedAtUtc.HasValue || await db.QualificationRounds.AnyAsync(r => r.StageId == stage.Id, ct))
                return Result.Success("Qualification already prepared.");

            var entrants = await EligibleAsync(stage.Id).OrderBy(p => p.RegistrationId)
                .Select(p => new Entrant(p.RegistrationId, p.Registration.PlayerId)).ToListAsync(ct);
            return await PrepareOrFinalizeAsync(stage, championship, entrants, 1, null, actor, ct);
        }, token);

    public Task<Result> PublishAsync(Guid tournamentId, Guid roundId, CancellationToken token = default) =>
        ExecuteAsync(tournamentId, async (stage, _, actor, ct) =>
        {
            var round = await db.QualificationRounds.SingleOrDefaultAsync(r => r.Id == roundId && r.StageId == stage.Id, ct);
            if (round is null)
                return Result.Failure("Qualification round was not found.");
            if (round.PublishedAtUtc.HasValue)
                return Result.Success("Round already published.");
            if (await db.Matches.AnyAsync(m => m.QualificationStageId == stage.Id && m.QualificationDispute != null, ct))
                return Result.Failure("Resolve open disputes before publishing.");
            var publishedAt = Now;
            if (publishedAt < stage.Tournament.StartDate)
                return Result.Failure("Qualification rounds can only be published at or after the tournament start.");

            round.PublishedAtUtc = publishedAt;
            stage.Tournament.Status = TournamentStatus.Live;
            round.PublishedBy = actor;
            Audit("QualificationRoundPublished", round.Id, actor, new { round.Number });
            await db.SaveChangesAsync(ct);
            return Result.Success("Qualification round published.");
        }, token);

    public Task<Result?> SubmitAsync(SubmitMatchResultRequest request, CancellationToken token) =>
        WithMatchAsync(request.MatchId, (match, stage, championship, actor, ct) =>
            SaveScoreAsync(match, stage, championship, actor, request.PlayerOneScore, request.PlayerTwoScore,
                request.WentToExtraTime, request.PlayerOnePenaltyScore, request.PlayerTwoPenaltyScore, null, ct), token);

    public Task<Result?> CorrectAsync(CorrectMatchResultRequest request, CancellationToken token) =>
        WithMatchAsync(request.MatchId, (match, stage, championship, actor, ct) =>
            SaveScoreAsync(match, stage, championship, actor, request.PlayerOneScore, request.PlayerTwoScore,
                request.WentToExtraTime, request.PlayerOnePenaltyScore, request.PlayerTwoPenaltyScore,
                request.Reason?.Trim() ?? string.Empty, ct), token);

    public Task<Result?> ScheduleAsync(ScheduleMatchRequest request, CancellationToken token) =>
        WithMatchAsync(request.MatchId, async (match, _, _, _, ct) =>
        {
            if (request.ScheduledAt is null || match.Status is not (MatchStatus.Pending or MatchStatus.Scheduled))
                return Result.Failure("Only pending or scheduled matches can be scheduled.");
            match.ScheduledAt = request.ScheduledAt;
            match.Status = MatchStatus.Scheduled;
            await db.SaveChangesAsync(ct);
            return Result.Success();
        }, token);

    public Task<Result?> StartAsync(Guid matchId, CancellationToken token) =>
        WithMatchAsync(matchId, async (match, _, _, _, ct) =>
        {
            if (match.Status == MatchStatus.Live)
                return Result.Success();
            if (match.Status is not (MatchStatus.Pending or MatchStatus.Scheduled) || match.QualificationDispute is not null)
                return Result.Failure("This qualification match cannot be started.");
            match.Status = MatchStatus.Live;
            await db.SaveChangesAsync(ct);
            return Result.Success();
        }, token);

    public Task<Result?> ForfeitAsync(ForfeitMatchRequest request, CancellationToken token) =>
        WithMatchAsync(request.MatchId, async (match, stage, championship, actor, ct) =>
        {
            if (match.Status == MatchStatus.Completed || match.QualificationDispute is not null)
                return Result.Failure("This qualification match is completed or disputed.");
            var notes = request.Notes?.Trim();
            if (notes is null || notes.Length is < 5 or > 500 || !Enum.IsDefined(request.Reason))
                return Result.Failure("Choose a forfeiture reason and supply notes of 5 to 500 characters.");
            if (request.ResultType == MatchResultType.DoubleForfeit && request.ForfeitingPlayerId is null)
            {
                match.ResultType = MatchResultType.DoubleForfeit;
                match.ForfeitReason = request.Reason;
                match.ForfeitNotes = notes;
                match.ForfeitedAt = Now;
                match.ForfeitingPlayerId = null;
                match.WinnerId = null;
                match.Status = MatchStatus.Completed;
            }
            else if (request.ResultType == MatchResultType.Walkover && request.ForfeitingPlayerId is Guid player &&
                (player == match.PlayerOneId || player == match.PlayerTwoId))
            {
                ApplyAdministrativeResult(match, player, request.Reason, notes);
            }
            else
            {
                return Result.Failure("Select a forfeiting entrant for a walkover or record a double forfeiture.");
            }
            Audit("QualificationForfeit", match.Id, actor, new { request.ResultType, request.ForfeitingPlayerId, notes, request.Reason });
            await db.SaveChangesAsync(ct);
            return await AdvanceAsync(stage, championship, match.QualificationRound!, actor, ct);
        }, token);

    public async Task<Result> SetDisputeAsync(Guid matchId, string reason, bool resolve, CancellationToken token = default) =>
        await WithMatchAsync(matchId, async (match, stage, championship, actor, ct) =>
        {
            if (reason.Trim().Length is < 5 or > 500)
                return Result.Failure("Enter a reason of 5 to 500 characters.");
            if (stage.QualificationFinalizedAtUtc.HasValue && !resolve)
                return Result.Failure("Finalists have already been confirmed. Escalate this dispute to the tournament administrator.");
            if ((resolve && match.QualificationDispute is null) || (!resolve && match.QualificationDispute is not null))
                return Result.Success();
            match.QualificationDispute = resolve ? null : reason.Trim();
            Audit(resolve ? "QualificationDisputeResolved" : "QualificationDisputeOpened", match.Id, actor, new { reason });
            await db.SaveChangesAsync(ct);
            if (!resolve)
                return Result.Success();
            var latest = await db.QualificationRounds.Where(r => r.StageId == stage.Id && r.PublishedAtUtc != null)
                .OrderByDescending(r => r.Number).FirstAsync(ct);
            return await AdvanceAsync(stage, championship, latest, actor, ct);
        }, token) ?? Result.Failure("Qualification match not found.");

    public Task<Result> ExcludeAsync(Guid tournamentId, Guid registrationId, bool disqualify, string reason,
        CancellationToken token = default) =>
        ExecuteAsync(tournamentId, async (stage, championship, actor, ct) =>
        {
            if (stage.QualificationFinalizedAtUtc.HasValue)
                return Result.Failure("Finalists have already been confirmed.");
            if (reason.Trim().Length is < 5 or > 500)
                return Result.Failure("Enter a reason of 5 to 500 characters.");
            if (await db.QualificationExclusions.AnyAsync(e => e.StageId == stage.Id && e.RegistrationId == registrationId, ct))
                return Result.Success("Exclusion already recorded.");
            if (!await EligibleAsync(stage.Id).AnyAsync(p => p.RegistrationId == registrationId, ct))
                return Result.Failure("This entrant is outside the locked roster.");

            db.QualificationExclusions.Add(new QualificationExclusion
            {
                StageId = stage.Id, RegistrationId = registrationId, Disqualified = disqualify,
                Reason = reason.Trim(), RecordedBy = actor, RecordedAtUtc = Now
            });
            Audit("QualificationEntrantExcluded", stage.Id, actor, new { registrationId, disqualify, reason });
            await db.SaveChangesAsync(ct);

            var round = await db.QualificationRounds.Where(r => r.StageId == stage.Id)
                .OrderByDescending(r => r.Number).FirstOrDefaultAsync(ct);
            if (round is null)
                return Result.Success("Exclusion recorded.");

            if (!round.PublishedAtUtc.HasValue)
            {
                var previous = await db.QualificationRounds.SingleOrDefaultAsync(r => r.StageId == stage.Id && r.Number == round.Number - 1, ct);
                await RemovePreparedRoundAsync(round, actor, ct);
                if (previous is not null)
                    return await AdvanceAsync(stage, championship, previous, actor, ct);
                var eligible = await EligibleAsync(stage.Id).OrderBy(p => p.RegistrationId)
                    .Select(p => new Entrant(p.RegistrationId, p.Registration.PlayerId)).ToListAsync(ct);
                return await PrepareOrFinalizeAsync(stage, championship, eligible, 1, null, actor, ct);
            }

            var assignment = await db.QualificationAssignments.Include(a => a.Match)
                .Include(a => a.Participant).ThenInclude(p => p.Registration)
                .SingleOrDefaultAsync(a => a.RoundId == round.Id && a.RegistrationId == registrationId, ct);
            if (assignment?.Match is Match match)
            {
                var playerId = assignment.Participant.Registration.PlayerId;
                if (match.Status != MatchStatus.Completed)
                {
                    ApplyAdministrativeResult(match, playerId, MatchForfeitReason.Other, reason.Trim());
                    await db.SaveChangesAsync(ct);
                }
                else if (match.ResultType == MatchResultType.Walkover && match.WinnerId == playerId &&
                    await db.QualificationExclusions.AnyAsync(e => e.StageId == stage.Id &&
                        e.Participant.Registration.PlayerId == match.ForfeitingPlayerId, ct))
                {
                    Audit("QualificationWalkoverVoided", match.Id, actor, new { previousWinner = match.WinnerId });
                    match.ResultType = MatchResultType.DoubleForfeit;
                    match.WinnerId = null;
                    await db.SaveChangesAsync(ct);
                }
            }
            return await AdvanceAsync(stage, championship, round, actor, ct);
        }, token);

    private async Task<Result> SaveScoreAsync(Match match, TournamentStage stage, TournamentStage championship,
        string actor, int? one, int? two, bool extraTime, int? onePenalty, int? twoPenalty, string? reason, CancellationToken ct)
    {
        var correction = reason is not null;
        if (correction && (reason!.Length is < 5 or > 500))
            return Result.Failure("Enter a correction reason of 5 to 500 characters.");
        if (correction != (match.Status == MatchStatus.Completed) || match.ResultType != MatchResultType.Played ||
            match.PlayerOneId is null || match.PlayerTwoId is null)
            return Result.Failure("This qualification match cannot accept that result.");
        if (!correction && match.QualificationDispute is not null)
            return Result.Failure("Resolve this match's dispute before submitting a result.");
        if (one is not int home || two is not int away)
            return Result.Failure("Both scores are required.");

        var validation = MatchScoreValidator.Validate(stage.Format, home, away, extraTime, onePenalty, twoPenalty);
        if (!validation.Succeeded)
            return validation;

        var winner = home != away ? (home > away ? match.PlayerOneId : match.PlayerTwoId)
            : (onePenalty > twoPenalty ? match.PlayerOneId : match.PlayerTwoId);
        var round = match.QualificationRound!;
        if (correction && match.Score is { } current && winner == match.WinnerId && current.PlayerOneScore == home &&
            current.PlayerTwoScore == away && current.WentToExtraTime == extraTime &&
            current.PlayerOnePenaltyScore == onePenalty && current.PlayerTwoPenaltyScore == twoPenalty)
            return Result.Success("The score already matches this correction.");
        if (correction && winner != match.WinnerId)
        {
            if (await db.QualificationExclusions.AnyAsync(e => e.StageId == stage.Id &&
                e.Participant.Registration.PlayerId == winner, ct))
                return Result.Failure("An excluded player cannot advance.");
            var next = await db.QualificationRounds.SingleOrDefaultAsync(r => r.StageId == stage.Id && r.Number == round.Number + 1, ct);
            if (stage.QualificationFinalizedAtUtc.HasValue || next?.PublishedAtUtc is not null)
                return Result.Failure("The dependent round is published or finalists are confirmed. Escalate this correction.");
            if (next is not null)
                await RemovePreparedRoundAsync(next, actor, ct);
        }

        var score = match.Score;
        if (score is null)
        {
            score = new MatchScore { MatchId = match.Id };
            db.MatchScores.Add(score);
            match.Score = score;
        }
        Audit(correction ? "QualificationResultCorrected" : "QualificationResultSubmitted", match.Id, actor, new
        {
            reason, previousWinner = match.WinnerId, previousOne = score.PlayerOneScore, previousTwo = score.PlayerTwoScore,
            previousExtraTime = score.WentToExtraTime, previousOnePenalty = score.PlayerOnePenaltyScore,
            previousTwoPenalty = score.PlayerTwoPenaltyScore, winner, home, away, extraTime, onePenalty, twoPenalty
        });
        score.PlayerOneScore = home;
        score.PlayerTwoScore = away;
        score.WentToExtraTime = extraTime;
        score.PlayerOnePenaltyScore = onePenalty;
        score.PlayerTwoPenaltyScore = twoPenalty;
        match.WinnerId = winner;
        match.Status = MatchStatus.Completed;
        await db.SaveChangesAsync(ct);
        return await AdvanceAsync(stage, championship, round, actor, ct);
    }

    private async Task<Result> AdvanceAsync(TournamentStage stage, TournamentStage championship, QualificationRound round,
        string actor, CancellationToken ct)
    {
        if (stage.QualificationFinalizedAtUtc.HasValue ||
            await db.Matches.AnyAsync(m => m.QualificationStageId == stage.Id &&
                (m.QualificationDispute != null || (m.QualificationRoundId == round.Id && m.Status != MatchStatus.Completed)), ct) ||
            await db.QualificationRounds.AnyAsync(r => r.StageId == stage.Id && r.Number > round.Number, ct))
            return Result.Success();

        var eligible = EligibleAsync(stage.Id);
        var entrants = await db.QualificationAssignments.Where(a => a.RoundId == round.Id &&
                eligible.Any(p => p.RegistrationId == a.RegistrationId) &&
                (a.MatchId == null || a.Match!.WinnerId == a.Participant.Registration.PlayerId))
            .OrderBy(a => a.Position)
            .Select(a => new Entrant(a.RegistrationId, a.Participant.Registration.PlayerId)).ToListAsync(ct);
        return await PrepareOrFinalizeAsync(stage, championship, entrants, round.Number + 1, round.Id, actor, ct);
    }

    private async Task<Result> PrepareOrFinalizeAsync(TournamentStage stage, TournamentStage championship,
        List<Entrant> entrants, int number, Guid? sourceRound, string actor, CancellationToken ct)
    {
        var target = championship.RequiredEntrants.GetValueOrDefault();
        if (entrants.Count < target)
        {
            if (stage.QualificationShortfall != target - entrants.Count)
            {
                stage.QualificationShortfall = target - entrants.Count;
                Audit("QualificationShortfall", stage.Id, actor, new { number, eligible = entrants.Count, target });
                await db.SaveChangesAsync(ct);
            }
            return Result.Success($"Qualification is on hold: {entrants.Count} eligible entrants for {target} places.");
        }
        stage.QualificationShortfall = null;
        if (entrants.Count == target)
        {
            db.TournamentStageParticipants.AddRange(entrants.Select(entrant => new TournamentStageParticipant
            {
                TournamentId = stage.TournamentId, StageId = championship.Id, RegistrationId = entrant.RegistrationId,
                QualifiedFromStageId = stage.Id, QualifiedInRoundId = sourceRound
            }));
            stage.QualificationFinalizedAtUtc = Now;
            Audit("QualificationFinalistsConfirmed", stage.Id, actor, new { count = target, sourceRound });
            await db.SaveChangesAsync(ct);
            return Result.Success($"{target} finalists confirmed.");
        }

        var matches = entrants.Count - NextEntrantCount(entrants.Count, target);
        if (number == 1 || entrants.Count - matches * 2 > 0)
        {
            for (var i = entrants.Count - 1; i > 0; i--)
            {
                var j = RandomNumberGenerator.GetInt32(i + 1);
                (entrants[i], entrants[j]) = (entrants[j], entrants[i]);
            }
        }

        var round = new QualificationRound
        {
            Id = Guid.NewGuid(), TournamentId = stage.TournamentId, StageId = stage.Id,
            Number = number, PreparedAtUtc = Now, PreparedBy = actor
        };
        db.QualificationRounds.Add(round);
        for (var i = 0; i < entrants.Count; i += 2)
        {
            if (i >= matches * 2)
            {
                for (var position = i; position < entrants.Count; position++)
                    AddAssignment(position, null, null);
                break;
            }
            var fixture = new Match
            {
                Id = Guid.NewGuid(), TournamentId = stage.TournamentId, GameId = stage.Tournament.GameId,
                QualificationStageId = stage.Id, QualificationRound = round, QualificationRoundId = round.Id,
                QualificationSlot = i / 2 + 1, RoundNumber = number, PlayerOneId = entrants[i].PlayerId,
                PlayerTwoId = entrants[i + 1].PlayerId, Type = AlphaMode.Domain.Enums.MatchType.Tournament, Status = MatchStatus.Pending, IsRanked = false
            };
            db.Matches.Add(fixture);
            AddAssignment(i, fixture, 1);
            AddAssignment(i + 1, fixture, 2);
        }
        Audit("QualificationRoundPrepared", round.Id, actor, new { number, matches, byes = entrants.Count - matches * 2 });
        await db.SaveChangesAsync(ct);
        return Result.Success($"Qualification round {number} is ready to publish.");

        void AddAssignment(int index, Match? match, int? side) => db.QualificationAssignments.Add(new QualificationAssignment
        {
            Round = round, StageId = stage.Id, RegistrationId = entrants[index].RegistrationId,
            Position = index + 1, Match = match, MatchSide = side
        });
    }

    private IQueryable<TournamentStageParticipant> EligibleAsync(Guid stageId) =>
        db.TournamentStageParticipants.Where(p => p.StageId == stageId &&
            !db.QualificationExclusions.Any(e => e.StageId == stageId && e.RegistrationId == p.RegistrationId));

    private async Task RemovePreparedRoundAsync(QualificationRound round, string actor, CancellationToken ct)
    {
        var assignments = await db.QualificationAssignments.Where(a => a.RoundId == round.Id).OrderBy(a => a.Position).ToListAsync(ct);
        var matches = await db.Matches.Where(m => m.QualificationRoundId == round.Id).ToListAsync(ct);
        Audit("QualificationPreparedRoundSuperseded", round.Id, actor, new
        {
            round.Number, round.PreparedAtUtc, round.PreparedBy,
            Assignments = assignments.Select(a => new { a.Position, a.RegistrationId, a.MatchId, a.MatchSide }).ToArray()
        });
        db.QualificationAssignments.RemoveRange(assignments);
        db.Matches.RemoveRange(matches);
        db.QualificationRounds.Remove(round);
        await db.SaveChangesAsync(ct);
    }

    private void ApplyAdministrativeResult(Match match, Guid player, MatchForfeitReason reason, string notes)
    {
        match.ResultType = MatchResultType.Walkover;
        match.ForfeitingPlayerId = player;
        match.ForfeitReason = reason;
        match.ForfeitNotes = notes;
        match.ForfeitedAt = Now;
        match.WinnerId = player == match.PlayerOneId ? match.PlayerTwoId : match.PlayerOneId;
        match.Status = MatchStatus.Completed;
    }

    private async Task<Result?> WithMatchAsync(Guid id,
        Func<Match, TournamentStage, TournamentStage, string, CancellationToken, Task<Result>> write, CancellationToken ct)
    {
        var owner = await db.Matches.AsNoTracking().Where(m => m.Id == id && m.QualificationStageId != null)
            .Select(m => m.TournamentId).SingleOrDefaultAsync(ct);
        if (owner is not Guid tournamentId)
            return null;
        return await ExecuteAsync(tournamentId, async (stage, championship, actor, token) =>
        {
            var match = await db.Matches.Include(m => m.QualificationRound).Include(m => m.Score)
                .SingleOrDefaultAsync(m => m.Id == id && m.TournamentId == tournamentId && m.QualificationStageId == stage.Id, token);
            if (match?.QualificationRound?.PublishedAtUtc is null)
                return Result.Failure("Publish the qualification round before managing its fixtures.");
            return await write(match, stage, championship, actor, token);
        }, ct);
    }

    private async Task<Result> ExecuteAsync(Guid tournamentId,
        Func<TournamentStage, TournamentStage, string, CancellationToken, Task<Result>> write, CancellationToken ct)
    {
        var actor = await administrator.GetAdministratorIdAsync();
        if (!options.Enabled || string.IsNullOrWhiteSpace(actor))
            return Result.Failure("Qualification administration is unavailable.");
        var result = await gate.ExecuteAsync<bool>(tournamentId, async token =>
        {
            var stages = await db.TournamentStages.Include(s => s.Tournament)
                .Where(s => s.TournamentId == tournamentId && s.Tournament.EntryMode == TournamentEntryMode.TournamentWithQualifiers &&
                    (s.Tournament.Status == TournamentStatus.Upcoming || s.Tournament.Status == TournamentStatus.RegistrationOpen || s.Tournament.Status == TournamentStatus.Live))
                .ToListAsync(token);
            var stage = stages.SingleOrDefault(s => s.Kind == TournamentStageKind.Qualification && s.RosterLockedAtUtc != null);
            var championship = stages.SingleOrDefault(s => s.Kind == TournamentStageKind.Championship);
            if (stage is null || championship?.RequiredEntrants is not >= 2)
                return Result<bool>.Failure("A published tournament, locked qualification roster and championship target are required.");
            var command = await write(stage, championship, actor, token);
            return command.Succeeded ? Result<bool>.Success(true, command.Message) : Result<bool>.Failure(command.Error!);
        }, ct);
        return result.Succeeded ? Result.Success(result.Message) : Result.Failure(result.Error!);
    }

    private void Audit(string action, Guid id, string actor, object details) => db.AuditLogs.Add(new AuditLog
    {
        Action = action, EntityName = "Qualification", EntityId = id.ToString(), UserId = actor,
        CreatedDate = Now, Changes = JsonSerializer.Serialize(details)
    });

    private sealed record Entrant(Guid RegistrationId, Guid PlayerId);
}
