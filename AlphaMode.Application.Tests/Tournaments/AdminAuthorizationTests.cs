using AlphaMode.Application.Dashboards.Services;
using AlphaMode.Application.FootballRankings.Services;
using AlphaMode.Application.Notifications.Services;
using AlphaMode.Application.Players.Services;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Application.Tournaments.Interfaces;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Application.Tests.Tournaments;

public sealed class AdminAuthorizationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("player")]
    public async Task PrivilegedOperationsRejectMissingActorAndPlayer(string? userId)
    {
        await using var db = new TestApplicationDbContext();
        using var gate = new TournamentQualificationTests.TestRegistrationLock();
        var actor = userId is null ? null : new TestActor(userId);

        var dashboard = new DashboardQueryService(db, new RankingQueryService(db), actor);
        Assert.Equal("Access denied.", (await dashboard.GetAdminDashboardAsync()).Error);
        Assert.True((await dashboard.GetPublicHomeStatsAsync()).Succeeded);
        Assert.Equal("Access denied.", (await new PlayerService(db, actor).SuspendAsync(Guid.NewGuid())).Error);
        Assert.Equal("Access denied.", (await new NotificationService(db, actor).MarkAllReadAsync("forged-owner")).Error);
        Assert.Equal("Access denied.", (await new TournamentService(db, new(true), gate, actor).DeleteAsync(Guid.NewGuid())).Error);
        Assert.Equal("Access denied.", (await new QualificationRosterService(db, gate, new(true), TimeProvider.System, actor)
            .LockAsync(Guid.NewGuid())).Error);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task PlayerMayEditOwnAllowlistedFieldsButNotAnotherAccount()
    {
        await using var db = new TestApplicationDbContext();
        var first = TestData.Player("First");
        var second = TestData.Player("Second");
        db.AddRange(first, second);
        await db.SaveChangesAsync();

        var service = new PlayerService(db, new TestActor(first.UserId));
        var request = new AlphaMode.Application.Players.Requests.UpdatePlayerRequest
        {
            Id = second.Id, FirstName = "Updated", LastName = "Player", GamerTag = "NewTag"
        };
        Assert.Equal("Access denied.", (await service.UpdateAsync(request)).Error);
        Assert.Equal("Second", second.GamerTag);

        request.Id = first.Id;
        Assert.True((await service.UpdateAsync(request)).Succeeded);
        Assert.Equal("NewTag", first.GamerTag);
        Assert.Equal(first.User.Id, first.UserId);
        Assert.True(first.IsActive);
    }

    [Fact]
    public async Task AdminCanReadDashboardAndWorkerSynchronizesWithoutInteractiveIdentity()
    {
        await using var db = new TestApplicationDbContext();
        using var gate = new TournamentQualificationTests.TestRegistrationLock();
        var tournament = TestData.Tournament(TestData.Game());
        tournament.Status = TournamentStatus.Upcoming;
        tournament.RegistrationOpenDate = DateTime.UtcNow.AddHours(-2);
        tournament.RegistrationDeadline = DateTime.UtcNow.AddHours(2);
        tournament.StartDate = DateTime.UtcNow.AddHours(3);
        db.Add(tournament);
        await db.SaveChangesAsync();

        var dashboard = new DashboardQueryService(db, new RankingQueryService(db), TestActor.Admin);
        Assert.True((await dashboard.GetAdminDashboardAsync()).Succeeded);
        var lifecycle = new TournamentLifecycleService(db, new TournamentReadinessService(db), new(true), gate);
        Assert.Equal("Access denied.", (await ((ITournamentLifecycleService)lifecycle).CancelAsync(tournament.Id)).Error);
        Assert.Equal(TournamentStatus.RegistrationOpen, (await lifecycle.SynchroniseStatusAsync(tournament.Id)).Value);
    }
}