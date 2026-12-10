using AlphaMode.Application.Tests.Support;
using AlphaMode.Application.TournamentFixtures.Services;
using AlphaMode.Application.TournamentStandings.Services;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Application.Tests.TournamentMatches;

public sealed class TournamentFixturePagingTests
{
    [Fact]
    public async Task LeagueFixturePages_PreserveMatchweeksAndFilterBeforePaging()
    {
        await using var db = new TestApplicationDbContext();
        var game = TestData.Game();
        var one = TestData.Player("One");
        var two = TestData.Player("Two");
        var league = TestData.Tournament(game);
        league.Format = TournamentFormat.League;
        var matches = Enumerable.Range(0, 245).Select(index =>
        {
            var match = TestData.Match(game, one, two, league, MatchStatus.Scheduled);
            match.RoundNumber = (index / 55) + 1;
            match.MatchWeek = match.RoundNumber + 10;
            match.CreatedDate = new DateTime(2026, 12, 1);
            return match;
        }).ToArray();
        db.AddRange(matches);
        await db.SaveChangesAsync();
        var service = new TournamentFixtureService(db, new TournamentStandingsQueryService(db), actor: TestActor.Admin);

        var first = (await service.GetPageAsync(league.Id, 1, 20, publicOnly: true)).Value!;
        var last = (await service.GetPageAsync(league.Id, 99, 20, publicOnly: true)).Value!;
        var week = (await service.GetPageAsync(league.Id, 2, 50, round: 13, publicOnly: true)).Value!;
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, first.RoundNumbers);
        Assert.Equal(new[] { 11, 12, 13, 14, 15 }, first.Matchweeks);
        Assert.Equal(245, first.MatchCount);
        Assert.Equal(20, Assert.Single(first.Rounds).Matches.Count);
        Assert.Equal(13, last.Page);
        Assert.Equal(5, Assert.Single(last.Rounds).Matches.Count);
        Assert.Equal(55, week.MatchCount);
        Assert.Equal(2, week.Page);
        var round = Assert.Single(week.Rounds);
        Assert.Equal(3, round.RoundNumber);
        Assert.Equal(matches.Where(x => x.RoundNumber == 3).OrderBy(x => x.Id).Skip(50).Select(x => (Guid?)x.Id),
            round.Matches.Select(x => x.MatchId));

        league.Status = TournamentStatus.Draft;
        await db.SaveChangesAsync();
        Assert.False((await service.GetPageAsync(league.Id, 1, 20, publicOnly: true)).Succeeded);
        Assert.Equal(245, (await service.GetPageAsync(league.Id, 1, 20)).Value!.MatchCount);
    }
}
