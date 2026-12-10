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
using Microsoft.Extensions.DependencyInjection;
using AlphaMode.Application.FootballRankings.Interfaces;

namespace AlphaMode.Application.Tournaments.Services;

public sealed class ChampionshipCompetition(
    IApplicationDbContext db, ITournamentRegistrationLock gate, QualificationOptions options,
    TimeProvider clock, IQualificationAdministrator administrator,
    ChampionshipResultOptions? resultOptions = null, IResultTransaction? resultTransaction = null,
    MatchResultProcessor? processor = null, IFootballRatingService? rating = null)
{
    private const int DrawVersion = 1;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public Task<Result> DrawAsync(Guid tournamentId, CancellationToken token = default) =>
        WriteAsync(tournamentId, async (state, actor, ct) =>
        {
            var target = state.Stage.RequiredEntrants.GetValueOrDefault();
            if (target is < 2 or > 128)
                return Result.Failure("The championship requires 2 to 128 finalists.");
            if (!await HasConfirmedRosterAsync(state, target, ct))
                return Result.Failure("The championship requires the exact, undisputed qualification finalist roster.");

            var size = 2;
            while (size < target)
                size *= 2;
            var seeds = TournamentFixtures.Services.TournamentFixtureService.GenerateSeedOrder(size);
            if (state.Stage.ChampionshipDrawPreparedAtUtc.HasValue)
                return IsValidDraw(state, size, seeds)
                    ? Result.Success("The championship draw already exists.")
                    : Result.Failure("The existing championship draw conflicts with the confirmed roster.");
            if (state.Nodes.Count != 0 || state.Rounds.Count != 0 || state.Members.Any(x => x.ChampionshipSeed.HasValue) ||
                !state.Members.All(x => state.Eligible(x.Registration.PlayerId)))
                return Result.Failure("Resolve the existing championship data or finalist eligibility hold before drawing.");

            var entrants = state.Members.OrderBy(x => x.RegistrationId).ToArray();
            for (var i = entrants.Length - 1; i > 0; i--)
            {
                var j = RandomNumberGenerator.GetInt32(i + 1);
                (entrants[i], entrants[j]) = (entrants[j], entrants[i]);
            }

            for (var i = 0; i < entrants.Length; i++)
                entrants[i].ChampionshipSeed = i + 1;

            var previous = new List<ChampionshipBracketNode>();
            for (var round = 1; size >> round > 0; round++)
            {
                var current = new List<ChampionshipBracketNode>();
                state.Rounds.Add(new ChampionshipRound { TournamentId = tournamentId, StageId = state.Stage.Id, Number = round });
                for (var i = 0; i < size >> round; i++)
                {
                    var node = new ChampionshipBracketNode
                    {
                        Id = Guid.NewGuid(), TournamentId = tournamentId, StageId = state.Stage.Id,
                        RoundNumber = round, Position = i + 1
                    };
                    if (round == 1)
                    {
                        node.FirstRegistrationId = RegistrationAt(seeds[i * 2]);
                        node.SecondRegistrationId = RegistrationAt(seeds[i * 2 + 1]);
                    }
                    else
                    {
                        node.FirstPredecessorId = previous[i * 2].Id;
                        node.SecondPredecessorId = previous[i * 2 + 1].Id;
                    }
                    current.Add(node);
                }
                state.Nodes.AddRange(current);
                previous = current;
            }

            state.Stage.ChampionshipDrawVersion = DrawVersion;
            state.Stage.ChampionshipDrawPreparedAtUtc = Now;
            if (!IsValidDraw(state, size, seeds))
                return Result.Failure("The generated bracket topology is invalid.");
            db.ChampionshipRounds.AddRange(state.Rounds);
            db.ChampionshipBracketNodes.AddRange(state.Nodes);
            Audit(state.Stage.Id, "ChampionshipDrawPrepared", actor, new { target, size, version = DrawVersion });
            PrepareMatches(state, actor);
            return Result.Success("Championship draw prepared.");

            Guid? RegistrationAt(int seed) => seed <= entrants.Length ? entrants[seed - 1].RegistrationId : null;
        }, token);

    public Task<Result> PublishAsync(Guid tournamentId, int number, CancellationToken token = default) =>
        WriteAsync(tournamentId, (state, actor, _) =>
        {
            var round = state.Rounds.SingleOrDefault(x => x.Number == number);
            if (round is null || state.Stage.ChampionshipDrawVersion != DrawVersion || state.Qualification.QualificationFinalizedAtUtc is null)
                return Failed("A confirmed championship draw is required to publish a round.");
            if (round.PublishedAtUtc.HasValue) return Succeeded("Round already published.");
            if (Now < state.Stage.Tournament.StartDate) return Failed("The tournament has not reached its start date.");
            if (state.Rounds.Any(x => x.Number < number && x.PublishedAtUtc == null) ||
                state.Nodes.Where(x => x.RoundNumber == number).Any(x => !state.Ready(x)))
                return Failed("Resolve the preceding round and eligibility holds before publishing.");

            round.PublishedAtUtc = Now;
            state.Stage.Tournament.Status = TournamentStatus.Live;
            PrepareMatches(state, actor);
            Audit(state.Stage.Id, "ChampionshipRoundPublished", actor, new { number });
            return Succeeded("Championship round published.");
        }, token);

    public Task<Result> ScheduleAsync(Guid tournamentId, ScheduleMatchRequest request, CancellationToken token = default) =>
        WithMatchAsync(tournamentId, request.MatchId, (state, node, match, actor) =>
        {
            var publishedAt = state.Rounds.Single(x => x.Number == node.RoundNumber).PublishedAtUtc;
            if (!CanPlay(state, node, match) || match.Status is not (MatchStatus.Pending or MatchStatus.Scheduled) ||
                request.ScheduledAt is not DateTime scheduled || scheduled.Kind == DateTimeKind.Local || scheduled < publishedAt)
                return Result.Failure("Schedule a published, ready match at or after round publication.");
            match.ScheduledAt = scheduled;
            match.Status = MatchStatus.Scheduled;
            Audit(match.Id, "ChampionshipMatchScheduled", actor, new { scheduled });
            return Result.Success();
        }, token);

    public Task<Result> StartAsync(Guid tournamentId, Guid matchId, CancellationToken token = default) =>
        WithMatchAsync(tournamentId, matchId, (state, node, match, actor) =>
        {
            if (!CanPlay(state, node, match)) return Result.Failure("The match is not ready to start.");
            if (match.Status == MatchStatus.Live) return Result.Success("Match already started.");
            if (match.Status is not (MatchStatus.Pending or MatchStatus.Scheduled))
                return Result.Failure("The match cannot be started.");
            match.Status = MatchStatus.Live;
            Audit(match.Id, "ChampionshipMatchStarted", actor, new { });
            return Result.Success();
        }, token);

    public Task<Result> ForfeitAsync(Guid tournamentId, ForfeitMatchRequest request, CancellationToken token = default) =>
        WithMatchAsync(tournamentId, request.MatchId, (state, node, match, actor) =>
        {
            if (!state.Ready(node) || match.Status == MatchStatus.Completed || match.Score is not null ||
                match.ChampionshipDispute is not null || !ValidReason(request.Notes) || !Enum.IsDefined(request.Reason))
                return Result.Failure("The match cannot accept this administrative result.");

            var loser = request.ForfeitingPlayerId;
            if (request.ResultType == MatchResultType.DoubleForfeit && loser is null)
            {
                AdministrativeResult(match, null, null, request.Reason, request.Notes!, actor);
            }
            else if (request.ResultType == MatchResultType.Walkover &&
                loser.HasValue && (loser == match.PlayerOneId || loser == match.PlayerTwoId))
            {
                var winner = loser == match.PlayerOneId ? match.PlayerTwoId : match.PlayerOneId;
                if (!state.Eligible(winner)) return Result.Failure("The opponent is ineligible to advance.");
                AdministrativeResult(match, winner, loser, request.Reason, request.Notes!, actor);
            }
            else return Result.Failure("Choose a valid forfeiting entrant or record a double default.");

            PrepareMatches(state, actor);
            return Result.Success();
        }, token);

    public Task<Result> SetDisputeAsync(Guid tournamentId, Guid matchId, string reason, bool resolve, CancellationToken token = default) =>
        WithMatchAsync(tournamentId, matchId, (state, node, match, actor) =>
        {
            if (!ValidReason(reason)) return Result.Failure("Give a reason of 5 to 500 characters.");
            if (resolve == (match.ChampionshipDispute is null)) return Result.Success();
            match.ChampionshipDispute = resolve ? null : reason.Trim();
            Audit(match.Id, resolve ? "ChampionshipDisputeResolved" : "ChampionshipDisputeOpened", actor, new { reason });
            if (resolve) PrepareMatches(state, actor);
            return Result.Success();
        }, token);

    public Task<Result> ExcludeAsync(Guid tournamentId, Guid registrationId, string reason, CancellationToken token = default) =>
        WriteAsync(tournamentId, (state, actor, _) =>
        {
            if (state.Qualification.QualificationFinalizedAtUtc is null || !ValidReason(reason) ||
                state.Members.All(x => x.RegistrationId != registrationId))
                return Failed("A confirmed finalist and an exclusion reason are required.");
            if (!state.Exclusions.Add(registrationId)) return Succeeded("Exclusion already recorded.");
            db.ChampionshipExclusions.Add(new ChampionshipExclusion
            {
                StageId = state.Stage.Id, RegistrationId = registrationId, RecordedAtUtc = Now, Reason = reason.Trim()
            });
            Audit(state.Stage.Id, "ChampionshipFinalistExcluded", actor, new { registrationId, reason });
            PrepareMatches(state, actor);
            return Succeeded("Finalist exclusion recorded.");
        }, token);

    public Task<Result> SubmitResultAsync(Guid tournamentId, ChampionshipScoreRequest request, CancellationToken token = default) =>
        ExecuteScoreAsync(tournamentId, request, false, token);

    public Task<Result> CorrectResultAsync(Guid tournamentId, ChampionshipScoreRequest request, CancellationToken token = default) =>
        ExecuteScoreAsync(tournamentId, request, true, token);

    private async Task<Result> ExecuteScoreAsync(Guid tournamentId, ChampionshipScoreRequest request, bool correcting, CancellationToken token)
    {
        var actor = await administrator.GetAdministratorIdAsync();
        if (resultOptions?.Enabled != true || resultTransaction is null || !options.Enabled || string.IsNullOrWhiteSpace(actor))
            return Result.Failure("Championship score entry is disabled or unavailable.");
        return await resultTransaction.ExecuteMatchAsync(request.MatchId, true,
            (scope, ct) => scope.GetRequiredService<ChampionshipCompetition>().SaveResultAsync(tournamentId, request, correcting, actor, ct), token);
    }

    private async Task<Result> SaveResultAsync(Guid tournamentId, ChampionshipScoreRequest request, bool correcting, string actor, CancellationToken token)
    {
        if (resultOptions?.Enabled != true || !options.Enabled || processor is null || rating is null)
            return Result.Failure("Championship score entry is disabled or unavailable.");

        var state = await LoadAsync(tournamentId, token);
        var match = state?.Matches.Values.SingleOrDefault(x => x.Id == request.MatchId);
        if (state is null || state.Stage.ChampionConfirmedAtUtc.HasValue || state.Stage.Tournament.Status != TournamentStatus.Live ||
            match?.ChampionshipNodeId is not Guid nodeId || match.GameId != state.Stage.Tournament.GameId || !db.HasRatingLock(match.GameId) ||
            state.Rounds.Single(x => x.Number == match.RoundNumber).PublishedAtUtc is null ||
            match.PlayerOneId is not Guid one || match.PlayerTwoId is not Guid two || one == two ||
            match.ResultType != MatchResultType.Played)
            return Result.Failure("The published championship match is unavailable for results.");

        var node = state.Nodes.Single(x => x.Id == nodeId);
        var score = match.Score;
        if (match.Status == MatchStatus.Completed && score is not null &&
            score.PlayerOneScore == request.Home && score.PlayerTwoScore == request.Away &&
            score.WentToExtraTime == request.ExtraTime && score.PlayerOnePenaltyScore == request.HomePenalties &&
            score.PlayerTwoPenaltyScore == request.AwayPenalties)
            return await rating.VerifyMatchHistoryAsync(match, token);

        if (!MatchesVersion(node, request.ExpectedVersion) || !state.Ready(node) ||
            state.Inputs(node) != (one, two) || match.ChampionshipDispute is not null ||
            (correcting
                ? match.Status != MatchStatus.Completed || score is null || !ValidReason(request.Reason)
                : match.Status != MatchStatus.Live || !CanPlay(state, node, match)))
            return Result.Failure("The match changed or is unavailable for this result. Refresh and check its status.");

        var validation = MatchScoreValidator.Validate(TournamentFormat.SingleElimination, request.Home, request.Away,
            request.ExtraTime, request.HomePenalties, request.AwayPenalties);
        if (!validation.Succeeded) return validation;
        var winner = request.Home > request.Away ||
            (request.Home == request.Away && request.HomePenalties > request.AwayPenalties) ? one : two;
        if (correcting && winner != match.WinnerId)
        {
            var dependent = state.Nodes.FirstOrDefault(x => x.FirstPredecessorId == node.Id || x.SecondPredecessorId == node.Id);
            if (!state.Eligible(winner) || (dependent is not null && state.Matches.TryGetValue(dependent.Id, out var next) &&
                (next.Status is MatchStatus.Live or MatchStatus.Completed || next.ChampionshipDispute is not null)))
                return Result.Failure("The affected next match is under review or has begun, or the corrected winner is ineligible.");
        }

        Audit(match.Id, correcting ? "ChampionshipResultCorrected" : "ChampionshipResultRecorded", actor, new
        {
            request, oldWinner = match.WinnerId, oldHome = score?.PlayerOneScore, oldAway = score?.PlayerTwoScore,
            oldExtraTime = score?.WentToExtraTime, oldHomePenalties = score?.PlayerOnePenaltyScore,
            oldAwayPenalties = score?.PlayerTwoPenaltyScore, winner
        });
        if (correcting)
        {
            var history = await rating.VerifyMatchHistoryAsync(match, token);
            if (!history.Succeeded) return history;
            var reversed = await processor.ReverseChampionshipAsync(match, token);
            if (!reversed.Succeeded) return reversed;
        }
        var processed = await processor.ProcessChampionshipAsync(match, request.Home, request.Away, request.ExtraTime,
            request.HomePenalties, request.AwayPenalties, token);
        if (!processed.Succeeded) return processed;

        var rated = correcting
            ? (match.IsRanked ? await rating.RebuildGameAsync(match.GameId, token) : Result.Success())
            : await rating.ApplyMatchAsync(match, token);
        if (!rated.Succeeded) return rated;
        db.AdvanceChampionshipVersion(node);
        PrepareMatches(state, actor);
        await db.SaveChangesAsync(token);
        return Result.Success();
    }

    public async Task<Result> ConfirmChampionAsync(Guid tournamentId, Guid expectedRegistration, string expectedVersion,
        CancellationToken token = default)
    {
        var actor = await administrator.GetAdministratorIdAsync();
        if (resultOptions?.Enabled != true || !options.Enabled || resultTransaction is null || string.IsNullOrWhiteSpace(actor))
            return Result.Failure("Championship confirmation is disabled or unavailable.");
        return await resultTransaction.ExecuteTournamentAsync(tournamentId,
            (scope, ct) => scope.GetRequiredService<ChampionshipCompetition>()
                .SaveConfirmationAsync(tournamentId, expectedRegistration, expectedVersion, actor, ct), token);
    }

    private async Task<Result> SaveConfirmationAsync(Guid tournamentId, Guid expectedRegistration, string expectedVersion,
        string actor, CancellationToken token)
    {
        var state = await LoadAsync(tournamentId, token);
        var final = state?.Nodes.LastOrDefault();
        if (state is null || final is null || !MatchesVersion(final, expectedVersion))
            return Result.Failure("The final changed. Refresh before confirming.");
        if (state.Stage.ChampionConfirmedAtUtc.HasValue)
            return state.Stage.ChampionRegistrationId == expectedRegistration && state.Stage.Tournament.Status == TournamentStatus.Completed
                ? Result.Success("Champion already confirmed.")
                : Result.Failure("A conflicting champion confirmation exists.");

        var winner = state.Winner(final);
        var member = state.Members.SingleOrDefault(m => m.Registration.PlayerId == winner);
        if (state.Stage.Tournament.Status != TournamentStatus.Live || !state.AllDecided(final) ||
            !state.Eligible(winner) || member is null || member.RegistrationId != expectedRegistration)
            return Result.Failure("The final does not have the expected eligible, undisputed winner.");
        state.Stage.ChampionRegistrationId = member.RegistrationId;
        state.Stage.ChampionConfirmedAtUtc = Now;
        state.Stage.Tournament.Status = TournamentStatus.Completed;
        Audit(state.Stage.Id, "ChampionshipChampionConfirmed", actor, new { registrationId = member.RegistrationId, final.Id });
        await db.SaveChangesAsync(token);
        return Result.Success("Champion confirmed and tournament completed.");
    }

    private static bool MatchesVersion(ChampionshipBracketNode node, string expected) =>
        !string.IsNullOrWhiteSpace(expected) && expected == Convert.ToBase64String(node.Version);

    public async Task<Result<ChampionshipOverview>> GetAdminAsync(Guid tournamentId, CancellationToken token = default)
    {
        if (!options.Enabled || string.IsNullOrWhiteSpace(await administrator.GetAdministratorIdAsync()))
            return Result<ChampionshipOverview>.Failure("Championship administration is unavailable.");
        var state = await LoadAsync(tournamentId, token, QueryTrackingBehavior.NoTracking);
        if (state is null) return Result<ChampionshipOverview>.Failure("Championship stage not found.");
        var final = state.Nodes.LastOrDefault();
        var winner = state.Stage.ChampionRegistrationId is Guid confirmed
            ? state.Members.SingleOrDefault(x => x.RegistrationId == confirmed)?.Registration.PlayerId
            : final is null || !state.AllDecided(final) || !state.Eligible(state.Winner(final)) ? null : state.Winner(final);
        return Result<ChampionshipOverview>.Success(new(
            state.Stage.ChampionshipDrawPreparedAtUtc.HasValue, state.Qualification.QualificationFinalizedAtUtc.HasValue,
            state.Stage.RequiredEntrants.GetValueOrDefault(), state.Name(winner),
            resultOptions?.Enabled == true, state.Stage.ChampionConfirmedAtUtc.HasValue,
            state.Members.SingleOrDefault(m => m.Registration.PlayerId == winner)?.RegistrationId,
            final is null ? null : Convert.ToBase64String(final.Version),
            winner is null && final is not null && state.Matches.TryGetValue(final.Id, out var finalMatch) &&
                (finalMatch.Status == MatchStatus.Completed || finalMatch.ChampionshipDispute is not null),
            state.Rounds.Select(r => new ChampionshipRoundView(r.Number, r.PublishedAtUtc,
                state.Nodes.Where(n => n.RoundNumber == r.Number).Select(n =>
                {
                    state.Matches.TryGetValue(n.Id, out var match);
                    var (one, two) = state.Inputs(n);
                    return new ChampionshipNodeView(n.Position, match?.Id, state.Name(match?.PlayerOneId ?? one),
                        state.Name(match?.PlayerTwoId ?? two), match?.PlayerOneId, match?.PlayerTwoId,
                        match?.Status, match?.ScheduledAt, state.IsBye(n), state.Name(state.Winner(n)),
                        match?.ChampionshipDispute, match?.Score?.PlayerOneScore, match?.Score?.PlayerTwoScore,
                        match?.ResultType == MatchResultType.DoubleForfeit, Convert.ToBase64String(n.Version),
                        match?.Score?.WentToExtraTime ?? false, match?.Score?.PlayerOnePenaltyScore, match?.Score?.PlayerTwoPenaltyScore);
                }).ToArray(), r.PublishedAtUtc.HasValue ? null : PublicationBlock(state, r.Number))).ToArray(),
            state.Members.Select(x => new ChampionshipFinalistView(x.RegistrationId, x.Registration.Player.GamerTag,
                x.ChampionshipSeed, state.Exclusions.Contains(x.RegistrationId))).ToArray(),
            DrawBlock(state)));
    }

    private string? PublicationBlock(State state, int number)
    {
        if (Now < state.Stage.Tournament.StartDate) return "Publication is available at the tournament start time.";
        if (state.Rounds.Any(r => r.Number < number && !r.PublishedAtUtc.HasValue))
            return "Publish the previous round first.";
        if (state.Nodes.Where(n => n.RoundNumber == number).Any(n => !state.Ready(n)))
            return "Resolve the preceding matches and eligibility holds before publishing.";
        return null;
    }

    private static string? DrawBlock(State state)
    {
        if (state.Stage.ChampionshipDrawPreparedAtUtc.HasValue) return null;
        if (state.Qualification.QualificationShortfall is int shortfall)
            return $"Qualification is short by {shortfall} finalist(s).";
        if (state.Qualification.QualificationFinalizedAtUtc is null)
            return "Qualification must be finalized before generating the draw.";
        if (state.Members.Count != state.Stage.RequiredEntrants || state.Members.Any(m => !state.Eligible(m.Registration.PlayerId)))
            return "Resolve the finalist roster or eligibility hold before drawing.";
        return null;
    }

    private async Task<bool> HasConfirmedRosterAsync(State state, int target, CancellationToken token)
    {
        var qualification = state.Qualification;
        if (qualification.QualificationFinalizedAtUtc is null || qualification.QualificationShortfall is not null ||
            state.Members.Count != target || state.Members.Select(x => x.Registration.PlayerId).Distinct().Count() != target ||
            state.Members.Any(x => x.QualifiedFromStageId != qualification.Id) ||
            await db.Matches.AnyAsync(x => x.QualificationStageId == qualification.Id && x.QualificationDispute != null, token))
            return false;

        var source = await db.QualificationRounds.Where(x => x.StageId == qualification.Id)
            .OrderByDescending(x => x.Number).FirstOrDefaultAsync(token);
        if (state.Members.Any(x => x.QualifiedInRoundId != source?.Id) ||
            (source is not null && (source.PublishedAtUtc is null ||
                await db.Matches.AnyAsync(x => x.QualificationRoundId == source.Id && x.Status != MatchStatus.Completed, token))))
            return false;

        var eligible = db.TournamentStageParticipants.Where(x => x.StageId == qualification.Id &&
            !db.QualificationExclusions.Any(e => e.StageId == qualification.Id && e.RegistrationId == x.RegistrationId));
        var expected = source is null
            ? await eligible.Select(x => x.RegistrationId).ToListAsync(token)
            : await db.QualificationAssignments.Where(x => x.StageId == qualification.Id && x.RoundId == source.Id &&
                eligible.Any(e => e.RegistrationId == x.RegistrationId) &&
                (x.MatchId == null || (x.Match!.Status == MatchStatus.Completed && x.Match.WinnerId == x.Participant.Registration.PlayerId)))
                .Select(x => x.RegistrationId).ToListAsync(token);
        return expected.Count == target && expected.ToHashSet().SetEquals(state.Members.Select(x => x.RegistrationId));
    }

    private static bool IsValidDraw(State state, int size, List<int> order)
    {
        var seeds = state.Members.Select(x => x.ChampionshipSeed.GetValueOrDefault()).Order().ToArray();
        if (state.Stage.ChampionshipDrawVersion != DrawVersion || !seeds.SequenceEqual(Enumerable.Range(1, state.Members.Count)) ||
            state.Nodes.Count != size - 1 || !state.Rounds.Select(x => x.Number).SequenceEqual(Enumerable.Range(1, System.Numerics.BitOperations.Log2((uint)size))))
            return false;
        var assignments = state.Members.ToDictionary(x => x.ChampionshipSeed!.Value, x => x.RegistrationId);
        var prior = Array.Empty<ChampionshipBracketNode>();
        foreach (var round in state.Rounds)
        {
            var nodes = state.Nodes.Where(x => x.RoundNumber == round.Number).OrderBy(x => x.Position).ToArray();
            if (nodes.Length != size >> round.Number) return false;
            for (var i = 0; i < nodes.Length; i++)
            {
                var n = nodes[i];
                if (n.Position != i + 1) return false;
                if (round.Number == 1)
                {
                    if (n.FirstRegistrationId != RegistrationAt(order[2 * i]) ||
                        n.SecondRegistrationId != RegistrationAt(order[2 * i + 1])) return false;
                }
                else if (n.FirstPredecessorId != prior[2 * i].Id || n.SecondPredecessorId != prior[2 * i + 1].Id) return false;
            }
            prior = nodes;
        }
        return true;

        Guid? RegistrationAt(int seed) => assignments.TryGetValue(seed, out var registration) ? registration : null;
    }

    private void PrepareMatches(State state, string actor)
    {
        foreach (var node in state.Nodes)
        {
            if (state.IsBye(node) || !state.Ready(node)) continue;
            var (one, two) = state.Inputs(node);
            if (!state.Matches.TryGetValue(node.Id, out var match))
            {
                match = new Match
                {
                    Id = Guid.NewGuid(), GameId = state.Stage.Tournament.GameId, TournamentId = state.Stage.TournamentId,
                    ChampionshipStageId = state.Stage.Id, ChampionshipNodeId = node.Id, RoundNumber = node.RoundNumber,
                    PlayerOneId = one, PlayerTwoId = two, Status = MatchStatus.Pending, Type = AlphaMode.Domain.Enums.MatchType.Tournament,
                    IsRanked = true
                };
                state.Matches.Add(node.Id, match);
                db.Matches.Add(match);
            }
            if (match.Status == MatchStatus.Completed) continue;
            if (match.Status == MatchStatus.Live)
            {
                if ((!state.Eligible(one) || !state.Eligible(two)) && match.ChampionshipDispute is null)
                {
                    match.ChampionshipDispute = "Finalist eligibility requires adjudication.";
                    Audit(match.Id, "ChampionshipEligibilityHold", actor, new { one, two });
                }
                continue;
            }
            if (match.PlayerOneId != one || match.PlayerTwoId != two)
            {
                db.AdvanceChampionshipVersion(node);
                Audit(match.Id, "ChampionshipParticipantsChanged", actor, new
                {
                    oldOne = match.PlayerOneId, oldTwo = match.PlayerTwoId, oldSchedule = match.ScheduledAt, one, two
                });
                match.PlayerOneId = one;
                match.PlayerTwoId = two;
                match.ScheduledAt = null;
                match.Status = MatchStatus.Pending;
            }
            if (match.ChampionshipDispute is not null ||
                state.Rounds.Single(x => x.Number == node.RoundNumber).PublishedAtUtc is null) continue;
            var oneEligible = state.Eligible(one);
            var twoEligible = state.Eligible(two);
            if (oneEligible && twoEligible) continue;
            if ((!oneEligible && !state.Excluded(one)) || (!twoEligible && !state.Excluded(two)))
            {
                match.ChampionshipDispute = "Finalist eligibility requires adjudication.";
                Audit(match.Id, "ChampionshipEligibilityHold", actor, new { one, two });
                continue;
            }
            db.AdvanceChampionshipVersion(node);
            AdministrativeResult(match, oneEligible ? one : twoEligible ? two : null,
                oneEligible ? two : twoEligible ? one : null, MatchForfeitReason.Other, "Finalist eligibility decision.", actor);
        }
    }

    private void AdministrativeResult(Match match, Guid? winner, Guid? loser, MatchForfeitReason reason, string notes, string actor)
    {
        match.WinnerId = winner;
        match.ForfeitingPlayerId = loser;
        match.ResultType = winner.HasValue ? MatchResultType.Walkover : MatchResultType.DoubleForfeit;
        match.ForfeitReason = reason;
        match.ForfeitNotes = notes.Trim();
        match.ForfeitedAt = Now;
        match.Status = MatchStatus.Completed;
        Audit(match.Id, "ChampionshipAdministrativeResult", actor, new { winner, loser, reason, notes });
    }

    private Task<Result> WithMatchAsync(Guid tournamentId, Guid matchId,
        Func<State, ChampionshipBracketNode, Match, string, Result> command, CancellationToken token) =>
        WriteAsync(tournamentId, (state, actor, _) =>
        {
            var match = state.Matches.Values.SingleOrDefault(x => x.Id == matchId);
            if (match?.ChampionshipNodeId is not Guid nodeId || state.Stage.Tournament.Status != TournamentStatus.Live ||
                state.Rounds.Single(x => x.Number == match.RoundNumber).PublishedAtUtc is null)
                return Failed("The championship match is not published.");
            var node = state.Nodes.Single(x => x.Id == nodeId);
            var result = command(state, node, match, actor);
            if (result.Succeeded) db.AdvanceChampionshipVersion(node);
            return Task.FromResult(result);
        }, token);

    private async Task<Result> WriteAsync(Guid tournamentId, Func<State, string, CancellationToken, Task<Result>> command, CancellationToken token)
    {
        var actor = await administrator.GetAdministratorIdAsync();
        if (!options.Enabled || string.IsNullOrWhiteSpace(actor)) return Result.Failure("Championship administration is unavailable.");
        var result = await gate.ExecuteAsync<bool>(tournamentId, async ct =>
        {
            var state = await LoadAsync(tournamentId, ct);
            if (state is null || state.Stage.ChampionConfirmedAtUtc.HasValue ||
                state.Stage.Tournament.Status is not (TournamentStatus.Upcoming or TournamentStatus.Live))
                return Result<bool>.Failure("The championship is unavailable for changes.");
            var outcome = await command(state, actor, ct);
            if (!outcome.Succeeded) return Result<bool>.Failure(outcome.Error!);
            await db.SaveChangesAsync(ct);
            return Result<bool>.Success(true, outcome.Message);
        }, token);
        return result.Succeeded ? Result.Success(result.Message) : Result.Failure(result.Error!);
    }

    private async Task<State?> LoadAsync(Guid tournamentId, CancellationToken token, QueryTrackingBehavior tracking = QueryTrackingBehavior.TrackAll)
    {
        var stages = await db.TournamentStages.AsTracking(tracking).Include(x => x.Tournament).Where(x => x.TournamentId == tournamentId &&
            x.Tournament.EntryMode == TournamentEntryMode.TournamentWithQualifiers).ToListAsync(token);
        var stage = stages.SingleOrDefault(x => x.Kind == TournamentStageKind.Championship);
        var qualification = stages.SingleOrDefault(x => x.Kind == TournamentStageKind.Qualification);
        if (stage is null || qualification is null) return null;

        var members = await db.TournamentStageParticipants.AsTracking(tracking).Include(x => x.Registration).ThenInclude(x => x.Player)
            .Where(x => x.StageId == stage.Id).ToListAsync(token);
        var rounds = await db.ChampionshipRounds.AsTracking(tracking).Where(x => x.StageId == stage.Id).OrderBy(x => x.Number).ToListAsync(token);
        var nodes = await db.ChampionshipBracketNodes.AsTracking(tracking).Where(x => x.StageId == stage.Id)
            .OrderBy(x => x.RoundNumber).ThenBy(x => x.Position).ToListAsync(token);
        var matches = await db.Matches.AsTracking(tracking).Include(x => x.Score).Include(x => x.Tournament)
            .Include(x => x.PlayerOne).Include(x => x.PlayerTwo).Where(x => x.ChampionshipStageId == stage.Id)
            .ToDictionaryAsync(x => x.ChampionshipNodeId!.Value, token);
        var exclusions = await db.ChampionshipExclusions.Where(x => x.StageId == stage.Id).Select(x => x.RegistrationId).ToListAsync(token);
        return new State(stage, qualification, members, rounds, nodes, matches, exclusions.ToHashSet());
    }

    private static bool CanPlay(State state, ChampionshipBracketNode node, Match match) =>
        state.Ready(node) && match.ChampionshipDispute is null &&
        state.Eligible(match.PlayerOneId) && state.Eligible(match.PlayerTwoId);

    private static bool ValidReason(string? reason) => reason?.Trim().Length is >= 5 and <= 500;
    private static Task<Result> Failed(string reason) => Task.FromResult(Result.Failure(reason));
    private static Task<Result> Succeeded(string message) => Task.FromResult(Result.Success(message));

    private void Audit(Guid id, string action, string actor, object changes) => db.AuditLogs.Add(new AuditLog
    {
        EntityName = "Championship", EntityId = id.ToString(), Action = action, UserId = actor,
        CreatedDate = Now, Changes = JsonSerializer.Serialize(changes)
    });

    private sealed record State(TournamentStage Stage, TournamentStage Qualification,
        List<TournamentStageParticipant> Members, List<ChampionshipRound> Rounds, List<ChampionshipBracketNode> Nodes,
        Dictionary<Guid, Match> Matches, HashSet<Guid> Exclusions)
    {
        public bool Eligible(Guid? player) => player.HasValue && Members.Any(x => x.Registration.PlayerId == player &&
            x.Registration.Player.IsActive && x.Registration.Status == TournamentRegistrationStatus.CheckedIn &&
            !Exclusions.Contains(x.RegistrationId));
        public bool Excluded(Guid? player) => Members.Any(x => x.Registration.PlayerId == player && Exclusions.Contains(x.RegistrationId));
        public string? Name(Guid? player) => Members.FirstOrDefault(x => x.Registration.PlayerId == player)?.Registration.Player.GamerTag;
        public bool IsBye(ChampionshipBracketNode node) =>
            node.RoundNumber == 1 && (node.FirstRegistrationId is null || node.SecondRegistrationId is null);
        public bool Ready(ChampionshipBracketNode node)
        {
            var (one, two) = Inputs(node);
            return IsBye(node) ? one.HasValue || two.HasValue : one.HasValue && two.HasValue && one != two;
        }

        public (Guid? One, Guid? Two) Inputs(ChampionshipBracketNode node) => node.RoundNumber == 1
            ? (Player(node.FirstRegistrationId), Player(node.SecondRegistrationId))
            : (Predecessor(node.FirstPredecessorId), Predecessor(node.SecondPredecessorId));

        public Guid? Winner(ChampionshipBracketNode node)
        {
            if (!Ready(node)) return null;
            if (IsBye(node))
            {
                var (one, two) = Inputs(node);
                return one ?? two;
            }
            return Matches.TryGetValue(node.Id, out var match) && match.Status == MatchStatus.Completed &&
                match.ChampionshipDispute is null ? match.WinnerId : null;
        }

        public bool AllDecided(ChampionshipBracketNode final) =>
            Rounds.All(x => x.PublishedAtUtc.HasValue) && Winner(final).HasValue && Nodes.All(n => Winner(n).HasValue);
        private Guid? Player(Guid? registration) => Members.FirstOrDefault(x => x.RegistrationId == registration)?.Registration.PlayerId;
        private Guid? Predecessor(Guid? id) => id is Guid value ? Winner(Nodes.Single(x => x.Id == value)) : null;
    }
}

public sealed record ChampionshipOverview(bool HasDraw, bool FinalistsConfirmed, int Target, string? ProvisionalChampion, bool ResultsEnabled, bool Confirmed, Guid? ProvisionalRegistrationId, string? FinalVersion, bool ChampionOnHold,
    IReadOnlyList<ChampionshipRoundView> Rounds, IReadOnlyList<ChampionshipFinalistView> Finalists, string? DrawBlockedReason);
public sealed record ChampionshipRoundView(int Number, DateTime? PublishedAtUtc, IReadOnlyList<ChampionshipNodeView> Nodes, string? PublicationBlockedReason);
public sealed record ChampionshipNodeView(int Position, Guid? MatchId, string? One, string? Two, Guid? PlayerOneId,
    Guid? PlayerTwoId, MatchStatus? Status, DateTime? ScheduledAt, bool Bye, string? Winner,
    string? Dispute, int? HomeScore, int? AwayScore, bool DoubleDefault, string Version, bool ExtraTime, int? HomePenalties, int? AwayPenalties);
public sealed record ChampionshipScoreRequest(Guid MatchId, string ExpectedVersion, int Home, int Away,
    bool ExtraTime = false, int? HomePenalties = null, int? AwayPenalties = null, string? Reason = null);
public sealed record ChampionshipFinalistView(Guid RegistrationId, string Name, int? Seed, bool Excluded);
