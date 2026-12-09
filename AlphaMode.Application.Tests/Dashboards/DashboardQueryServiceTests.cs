using AlphaMode.Application.Dashboards.Services;
using AlphaMode.Application.Dashboards.DTOs;
using AlphaMode.Application.FootballRankings.Services;
using AlphaMode.Domain.Identity;
using Registration = AlphaMode.Domain.Entities.TournamentRegistration;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Application.Tests.Dashboards;

public sealed class DashboardQueryServiceTests
{
    [Fact]
    public async Task PublicMatches_ExcludeFriendliesDraftsAndCancelledTournaments()
    {
        await using var db = new TestApplicationDbContext();
        var game = TestData.Game(); var one = TestData.Player("One"); var two = TestData.Player("Two");
        var live = TestData.Tournament(game, TournamentStatus.Live); var draft = TestData.Tournament(game, TournamentStatus.Draft); var cancelled = TestData.Tournament(game, TournamentStatus.Cancelled);
        var visible = TestData.Match(game, one, two, live); var friendly = TestData.Match(game, one, two); var draftMatch = TestData.Match(game, one, two, draft); var cancelledMatch = TestData.Match(game, one, two, cancelled);
        db.AddRange(game, one, two, live, draft, cancelled, visible, friendly, draftMatch, cancelledMatch); await db.SaveChangesAsync();
        var result = await new DashboardQueryService(db, new RankingQueryService(db)).GetPublicTournamentMatchesAsync();
        Assert.Equal(visible.Id, Assert.Single(result.Items).Id);
    }

    [Fact]
    public async Task UserMatches_ReturnTournamentAndFriendlyMatchesForOnlyThatPlayer()
    {
        await using var db = new TestApplicationDbContext();
        var game = TestData.Game(); var player = TestData.Player("Player"); var opponent = TestData.Player("Opponent"); var outsider = TestData.Player("Outsider"); var tournament = TestData.Tournament(game);
        var tournamentMatch = TestData.Match(game, player, opponent, tournament); var friendly = TestData.Match(game, opponent, player); var unrelated = TestData.Match(game, outsider, opponent, tournament);
        db.AddRange(game, player, opponent, outsider, tournament, tournamentMatch, friendly, unrelated); await db.SaveChangesAsync();
        var result = await new DashboardQueryService(db, new RankingQueryService(db)).GetUserMatchesAsync(player.UserId);
        Assert.True(result.Succeeded); Assert.Equal(2, result.Value!.TotalCount); Assert.Contains(result.Value.Items, x => x.IsFriendly); Assert.Contains(result.Value.Items, x => !x.IsFriendly);
    }

    [Fact]
    public async Task UnknownUser_ReturnsFailure()
    {
        await using var db = new TestApplicationDbContext();
        var result = await new DashboardQueryService(db, new RankingQueryService(db)).GetUserMatchesAsync("missing");
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task PublicPaging_FiltersBeforeCountingAndFindsResultsBeyondOldLimit()
    {
        await using var db = new TestApplicationDbContext();
        var game = TestData.Game();
        var one = TestData.Player("One");
        var two = TestData.Player("Two");
        var tournament = TestData.Tournament(game);
        var hidden = TestData.Tournament(game, TournamentStatus.Draft);
        var scheduledAt = new DateTime(2026, 12, 1);
        var upcoming = Enumerable.Range(0, 215).Select(_ =>
        {
            var match = TestData.Match(game, one, two, tournament, MatchStatus.Scheduled);
            match.ScheduledAt = scheduledAt;
            return match;
        }).ToArray();
        db.AddRange(upcoming);
        db.AddRange(TestData.Match(game, one, two, hidden, MatchStatus.Scheduled),
            TestData.Match(game, one, two, status: MatchStatus.Scheduled),
            TestData.Match(game, one, two, tournament));
        await db.SaveChangesAsync();

        var service = new DashboardQueryService(db, new RankingQueryService(db));
        var first = await service.GetPublicTournamentMatchesAsync(MatchListFilter.Upcoming, 0, 12);
        var second = await service.GetPublicTournamentMatchesAsync(MatchListFilter.Upcoming, 2);
        var last = await service.GetPublicTournamentMatchesAsync(MatchListFilter.Upcoming, int.MaxValue);
        Assert.Equal(1, first.Page);
        Assert.Equal(20, first.PageSize);
        Assert.Equal(215, first.TotalCount);
        Assert.Equal(upcoming.OrderBy(x => x.Id).Take(40).Select(x => x.Id),
            first.Items.Concat(second.Items).Select(x => x.Id));
        Assert.Equal(11, last.Page);
        Assert.Equal(15, last.Items.Count);
        Assert.Equal(215, last.TotalCount);
        Assert.Single((await service.GetPublicTournamentMatchesAsync(MatchListFilter.Completed)).Items);
    }

    [Fact]
    public async Task PlayerProfile_UsesOwnIdentityAndSeparatesResultsRegistrationsAndRatings()
    {
        await using var db = new TestApplicationDbContext();
        var game = TestData.Game();
        var owner = TestData.Player("LinkedTag");
        owner.User.FirstName = "Real";
        owner.User.LastName = "Name";
        owner.User.GamerTag = "IdentityTag";
        owner.User.Email = "private@example.test";
        var opponent = TestData.Player("Other");
        var registered = TestData.Tournament(game);
        var unpaid = TestData.Tournament(game);
        unpaid.Slug = "unpaid";
        var win = TestData.Match(game, owner, opponent, registered);
        var loss = TestData.Match(game, opponent, owner);
        var scheduled = TestData.Match(game, owner, opponent, registered, MatchStatus.Scheduled);
        var bye = TestData.Match(game, owner, opponent, registered);
        bye.PlayerTwo = null;
        bye.PlayerTwoId = null;

        db.AddRange(win, loss, scheduled, bye,
            new Registration { Id = Guid.NewGuid(), Player = owner, Tournament = registered, Status = TournamentRegistrationStatus.CheckedIn },
            new Registration { Id = Guid.NewGuid(), Player = owner, Tournament = unpaid, Status = TournamentRegistrationStatus.PendingPayment },
            new Ranking { Id = Guid.NewGuid(), Game = game, Player = owner, EloRating = 1150 },
            new Ranking { Id = Guid.NewGuid(), Game = game, Player = opponent, EloRating = 1200 });
        await db.SaveChangesAsync();

        var profile = await new DashboardQueryService(db, new RankingQueryService(db)).GetPlayerProfileAsync(owner.User);
        Assert.Equal("Real Name", profile.DisplayName);
        Assert.Equal("LinkedTag", profile.GamerTag);
        Assert.Equal("private@example.test", profile.Email);
        Assert.True(profile.HasPlayer);
        Assert.Equal(2, profile.CompletedMatches);
        Assert.Equal(1, profile.Wins);
        Assert.Equal(1, profile.TournamentRegistrations);
        var rating = Assert.Single(profile.Ratings);
        Assert.Equal(game.Name, rating.Game);
        Assert.Equal(2, rating.Position);
        Assert.Equal(1150m, rating.EloRating);
    }

    [Fact]
    public async Task PlayerProfile_MissingPlayerAndGameRankLeaveDataEmpty()
    {
        await using var db = new TestApplicationDbContext();
        var player = TestData.Player("Unranked");
        db.Add(player);
        await db.SaveChangesAsync();
        var service = new DashboardQueryService(db, new RankingQueryService(db));

        var missing = await service.GetPlayerProfileAsync(new ApplicationUser { Id = "identity-only", GamerTag = "AccountTag" });
        Assert.False(missing.HasPlayer);
        Assert.Equal("AccountTag", missing.GamerTag);
        Assert.Null(missing.Email);
        Assert.Empty(missing.Ratings);
        var unranked = await service.GetPlayerProfileAsync(player.User);
        Assert.True(unranked.HasPlayer);
        Assert.Equal(0, unranked.CompletedMatches);
        Assert.Empty(unranked.Ratings);
    }

    [Fact]
    public async Task PlayerFixturePage_RequiresAnEligibleRegistrationAndMatchAssignment()
    {
        await using var db = new TestApplicationDbContext();
        var game = TestData.Game();
        var player = TestData.Player("Player");
        var opponent = TestData.Player("Opponent");
        var outsider = TestData.Player("Outsider");
        var tournament = TestData.Tournament(game);
        var assigned = TestData.Match(game, player, opponent, tournament);
        db.AddRange(assigned, TestData.Match(game, opponent, outsider, tournament),
            new Registration { Id = Guid.NewGuid(), Player = player, Tournament = tournament, Status = TournamentRegistrationStatus.Registered },
            new Registration { Id = Guid.NewGuid(), Player = outsider, Tournament = tournament, Status = TournamentRegistrationStatus.Withdrawn });
        await db.SaveChangesAsync();
        var service = new DashboardQueryService(db, new RankingQueryService(db));

        var registered = await service.GetUserFixturePageAsync(player.UserId, tournament.Id, 1, 20);
        var withdrawn = await service.GetUserFixturePageAsync(outsider.UserId, tournament.Id, 1, 20);
        Assert.Equal(1, registered.TotalCount);
        Assert.Equal(assigned.Id, Assert.Single(registered.Items).Id);
        Assert.Equal(0, withdrawn.TotalCount);
    }

    [Fact]
    public async Task PublicHomeStats_AreComputedFromEligibleDatabaseRecords()
    {
        await using var db = new TestApplicationDbContext();
        var game = TestData.Game(); var active = TestData.Player("Active"); var inactive = TestData.Player("Inactive", false);
        var live = TestData.Tournament(game, TournamentStatus.Live); var draft = TestData.Tournament(game, TournamentStatus.Draft);
        var completed = TestData.Match(game, active, inactive, live);
        db.AddRange(game, active, inactive, live, draft, completed,
            new Payment { Id = Guid.NewGuid(), PlayerId = active.Id, Player = active, TournamentId = live.Id, Tournament = live, Amount = 250, Type = PaymentType.PrizePayout, Status = PaymentStatus.Completed, TransactionReference = "paid" },
            new Payment { Id = Guid.NewGuid(), PlayerId = active.Id, Player = active, TournamentId = live.Id, Tournament = live, Amount = 999, Type = PaymentType.PrizePayout, Status = PaymentStatus.Pending, TransactionReference = "pending" });
        await db.SaveChangesAsync();

        var result = await new DashboardQueryService(db, new RankingQueryService(db)).GetPublicHomeStatsAsync();

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.Value!.ActivePlayers);
        Assert.Equal(1, result.Value.PublishedTournaments);
        Assert.Equal(1, result.Value.CompletedMatches);
        Assert.Equal(250, result.Value.PrizesPaid);
    }
}
