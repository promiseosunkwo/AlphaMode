using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.FootballRankings.Services;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Application.TournamentMatches.Requests;
using AlphaMode.Application.TournamentMatches.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace AlphaMode.Application.Tests.TournamentMatches;

public sealed class LeagueResultSubmissionTests
{
    [Fact]
    public async Task HomeWinAndReverseDraw_UpdateTheCorrectFixtureAndRejectDuplicate()
    {
        await using var db = new LeagueContext();
        var (home, reverse) = await SeedLeagueAsync(db);
        var service = CreateService(db);

        Assert.True((await service.SubmitResultAsync(Score(home.Id, 2, 1))).Succeeded);
        Assert.True((await service.SubmitResultAsync(Score(reverse.Id, 0, 0))).Succeeded);
        var duplicate = await service.SubmitResultAsync(Score(home.Id, 9, 0));

        Assert.False(duplicate.Succeeded);
        Assert.Equal("This match has already been completed.", duplicate.Error);
        Assert.Equal(380, await db.Matches.CountAsync());
        Assert.Equal(2, await db.Matches.CountAsync(match => match.Status == MatchStatus.Completed));
        Assert.Equal(2, await db.MatchScores.CountAsync());
        var savedHome = await db.Matches.Include(match => match.Score).SingleAsync(match => match.Id == home.Id);
        var savedReverse = await db.Matches.Include(match => match.Score).SingleAsync(match => match.Id == reverse.Id);
        Assert.Equal(savedHome.PlayerOneId, savedHome.WinnerId);
        Assert.Equal(savedHome.PlayerTwoId, savedReverse.PlayerOneId);
        Assert.Equal(savedHome.PlayerOneId, savedReverse.PlayerTwoId);
        Assert.Null(savedReverse.WinnerId);
        Assert.Equal((2, 1), (savedHome.Score!.PlayerOneScore, savedHome.Score.PlayerTwoScore));
        Assert.Equal((0, 0), (savedReverse.Score!.PlayerOneScore, savedReverse.Score.PlayerTwoScore));

        var winner = await db.TournamentStandings.SingleAsync(row => row.PlayerId == home.PlayerOneId);
        var runnerUp = await db.TournamentStandings.SingleAsync(row => row.PlayerId == home.PlayerTwoId);
        Assert.Equal((2, 1, 1, 0, 4, 2, 1), (winner.Played, winner.Wins, winner.Draws, winner.Losses, winner.Points, winner.ScoreFor, winner.ScoreAgainst));
        Assert.Equal((2, 0, 1, 1, 1, 1, 2), (runnerUp.Played, runnerUp.Wins, runnerUp.Draws, runnerUp.Losses, runnerUp.Points, runnerUp.ScoreFor, runnerUp.ScoreAgainst));
        var winnerCareer = await db.Players.SingleAsync(player => player.Id == home.PlayerOneId);
        var runnerUpCareer = await db.Players.SingleAsync(player => player.Id == home.PlayerTwoId);
        Assert.Equal((1, 1, 0), (winnerCareer.Wins, winnerCareer.Draws, winnerCareer.Losses));
        Assert.Equal((0, 1, 1), (runnerUpCareer.Wins, runnerUpCareer.Draws, runnerUpCareer.Losses));
        Assert.Equal(2, await db.Rankings.CountAsync());
        Assert.All(await db.Rankings.ToListAsync(), ranking => Assert.Equal(2, ranking.MatchesPlayed));
        Assert.Equal(2, await db.FootballRatingHistories.CountAsync(row => row.MatchId == home.Id && row.ProcessingSequence == 1));
        Assert.Equal(2, await db.FootballRatingHistories.CountAsync(row => row.MatchId == reverse.Id && row.ProcessingSequence == 2));
        Assert.Equal(4, await db.FootballRatingHistories.CountAsync());
    }

    [Fact]
    public async Task SequenceFailure_DoesNotPersistResultStatsStandingsOrRatings()
    {
        await using var db = new LeagueContext { FailSequence = true };
        var (home, _) = await SeedLeagueAsync(db);

        await Assert.ThrowsAsync<SequenceFailure>(() => CreateService(db).SubmitResultAsync(Score(home.Id, 2, 1)));

        Assert.Empty(db.ChangeTracker.Entries());
        var saved = await db.Matches.AsNoTracking().SingleAsync(match => match.Id == home.Id);
        Assert.Equal(MatchStatus.Live, saved.Status);
        Assert.Null(saved.WinnerId);
        Assert.Empty(await db.MatchScores.ToListAsync());
        Assert.All(await db.TournamentStandings.ToListAsync(), row => Assert.Equal((0, 0, 0), (row.Played, row.Points, row.ScoreFor)));
        Assert.All(await db.Players.ToListAsync(), player => Assert.Equal((0, 0, 0), (player.Wins, player.Draws, player.Losses)));
        Assert.Empty(await db.Rankings.ToListAsync());
        Assert.Empty(await db.FootballRatingHistories.ToListAsync());
    }

    private static TournamentMatchService CreateService(LeagueContext db)
    {
        var standings = new AlphaModeStandingService(db);
        return new TournamentMatchService(db, new MatchResultProcessor(db, standings),
            new ApplicationTransaction(db), standings, new FootballRatingService(db), actor: TestActor.Admin);
    }

    private static SubmitMatchResultRequest Score(Guid matchId, int home, int away) =>
        new() { MatchId = matchId, PlayerOneScore = home, PlayerTwoScore = away };

    private static async Task<(Match Home, Match Reverse)> SeedLeagueAsync(LeagueContext db)
    {
        var game = TestData.Game();
        var players = Enumerable.Range(1, 20).Select(index => TestData.Player($"Player{index}")).ToArray();
        var tournament = TestData.Tournament(game);
        tournament.Format = TournamentFormat.League;
        tournament.MaxPlayers = players.Length;
        tournament.Legs = 2;
        tournament.PointsForWin = 3;
        tournament.PointsForDraw = 1;
        tournament.PointsForLoss = 0;
        var matches = (from home in players
                       from away in players
                       where home != away
                       select NewFixture(game, tournament, home, away)).ToArray();
        var firstLeg = matches.Single(match => match.PlayerOneId == players[0].Id && match.PlayerTwoId == players[1].Id);
        var secondLeg = matches.Single(match => match.PlayerOneId == players[1].Id && match.PlayerTwoId == players[0].Id);
        firstLeg.Status = secondLeg.Status = MatchStatus.Live;
        secondLeg.RoundNumber = 20;
        secondLeg.MatchWeek = 20;

        db.AddRange(players);
        db.AddRange(matches);
        db.TournamentStandings.AddRange(players.Select(player => new TournamentStanding
        {
            TournamentId = tournament.Id,
            PlayerId = player.Id
        }));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (firstLeg, secondLeg);
    }

    private static Match NewFixture(Game game, Tournament tournament, Player home, Player away) => new()
    {
        Id = Guid.NewGuid(), Game = game, GameId = game.Id, Tournament = tournament, TournamentId = tournament.Id,
        PlayerOne = home, PlayerOneId = home.Id, PlayerTwo = away, PlayerTwoId = away.Id,
        Type = AlphaMode.Domain.Enums.MatchType.Tournament, IsRanked = true, ResultType = MatchResultType.Played,
        Status = MatchStatus.Pending, RoundNumber = 1, MatchWeek = 1
    };

    // The production transaction wrapper still controls save order and tracker cleanup.
    // InMemory does not provide relational rollback, foreign keys or isolation.
    private sealed class LeagueContext() : ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
        .Options), IApplicationDbContext
    {
        private long sequence;
        public bool FailSequence { get; init; }

        Task<long> IApplicationDbContext.GetNextFootballRatingSequenceAsync(CancellationToken cancellationToken) =>
            FailSequence ? Task.FromException<long>(new SequenceFailure()) : Task.FromResult(++sequence);
    }

    private sealed class SequenceFailure : Exception;
}
