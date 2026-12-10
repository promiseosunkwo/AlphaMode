using AlphaMode.Application.Common.Models;
using AlphaMode.Application.PlayerTournamentRegistrations.DTOs;
using AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;
using AlphaMode.Application.PlayerTournamentRegistrations.Services;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Application.TournamentFixtures.Services;
using AlphaMode.Application.TournamentRegistrations.Services;
using AlphaMode.Application.Tournaments.DTOs;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Application.TournamentStandings.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Infastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Tests.Tournaments;

public sealed class TournamentQualificationTests
{
    [Fact]
    public async Task QualifyingRegistration_UsesExactWindowWhenParentStatusHasNotSynchronised()
    {
        using var gate = new TestRegistrationLock();
        var clock = new TestClock();
        await using var db = CreateMemoryDatabase();
        var game = TestData.Game();
        var first = TestData.Player("Opening entrant");
        var second = TestData.Player("Closing entrant");
        db.AddRange(game, first, second);
        await db.SaveChangesAsync();
        var services = new Services(db, gate, clock);
        var id = await services.CreateAsync(game.Id);
        var tournament = await db.Tournaments.SingleAsync(t => t.Id == id);
        tournament.Status = TournamentStatus.Upcoming;
        await db.SaveChangesAsync();

        clock.UtcNow = tournament.RegistrationOpenDate!.Value.AddTicks(-1);
        Assert.False((await services.RegisterAsync(id, first.Id)).Succeeded);
        clock.UtcNow = tournament.RegistrationOpenDate.Value;
        Assert.True((await services.RegisterAsync(id, first.Id)).Succeeded);

        tournament.Status = TournamentStatus.RegistrationOpen;
        await db.SaveChangesAsync();
        clock.UtcNow = tournament.RegistrationDeadline!.Value;
        Assert.False((await services.RegisterAsync(id, second.Id)).Succeeded);
        Assert.Equal(1, await db.TournamentRegistrations.CountAsync());
    }

    [Fact]
    public async Task UncappedTournament_LocksExactly920Of1000RegistrationsAndPagesTheResult()
    {
        using var gate = new TestRegistrationLock();
        var clock = new TestClock();
        await using var db = CreateMemoryDatabase();
        var game = TestData.Game();
        var entrants = Enumerable.Range(0, 1000).Select(i => TestData.Player($"Player{i:D4}")).ToArray();
        db.Add(game);
        db.AddRange(entrants);
        await db.SaveChangesAsync();
        var services = new Services(db, gate, clock);
        var id = await services.CreateAsync(game.Id);
        var tournament = await db.Tournaments.SingleAsync(t => t.Id == id);
        Assert.Equal(32, tournament.Stages.Single(s => s.Kind == TournamentStageKind.Championship).RequiredEntrants);
        Assert.Equal(new[] { 1, 2 }, tournament.Stages.OrderBy(s => s.Ordinal).Select(s => s.Ordinal));
        tournament.Status = TournamentStatus.RegistrationOpen;
        await db.SaveChangesAsync();

        var registrationIds = new List<Guid>(entrants.Length);
        foreach (var entrant in entrants)
        {
            var registration = await services.RegisterAsync(id, entrant.Id);
            Assert.True(registration.Succeeded, registration.Error);
            registrationIds.Add(registration.Value!.Id);
        }

        clock.UtcNow = tournament.CheckInOpensUtc!.Value;
        Assert.False((await services.Rosters.LockAsync(id)).Succeeded);
        for (var i = 0; i < 920; i++)
        {
            var checkIn = await services.Admin.PlayerCheckInAsync(registrationIds[i], entrants[i].UserId);
            Assert.True(checkIn.Succeeded, checkIn.Error);
        }

        clock.UtcNow = tournament.CheckInClosesUtc!.Value;
        Assert.False((await services.Admin.CheckInAsync(registrationIds[920])).Succeeded);
        Assert.Equal(920, (await services.Rosters.LockAsync(id)).Value);
        Assert.Equal(920, (await services.Rosters.LockAsync(id)).Value);
        Assert.False((await services.Registration.WithdrawAsync(registrationIds[0])).Succeeded);
        Assert.False((await services.Registration.DisqualifyAsync(registrationIds[0], "Withdrawn after lock")).Succeeded);

        var first = (await services.Admin.GetAdminTournamentParticipantsAsync(id)).Value!;
        var last = (await services.Admin.GetAdminTournamentParticipantsAsync(id, 99, 20,
            status: TournamentRegistrationStatus.CheckedIn)).Value!;
        Assert.Equal(1000, first.ParticipantPage.TotalCount);
        Assert.Equal(20, first.ParticipantPage.Items.Count);
        Assert.Equal(46, last.ParticipantPage.Page);
        Assert.Equal(920, last.ParticipantPage.TotalCount);
        Assert.Equal(20, last.ParticipantPage.Items.Count);
        Assert.Equal(920, first.Tournament.RosterCount);
        Assert.Equal(920, await db.TournamentStageParticipants.CountAsync());
        Assert.Empty(await db.TournamentStageParticipants.Where(p => p.Stage.Kind == TournamentStageKind.Championship).ToListAsync());
        Assert.Empty(await db.Matches.ToListAsync());
    }

    [Fact]
    public async Task CheckIn_EnforcesOwnershipWindowAndSingleTimestamp_AcrossBothPlayerWorkflows()
    {
        using var gate = new TestRegistrationLock();
        var clock = new TestClock();
        await using var db = CreateMemoryDatabase();
        var game = TestData.Game();
        var player = TestData.Player("Owner");
        var other = TestData.Player("Other");
        db.AddRange(game, player, other);
        await db.SaveChangesAsync();
        var services = new Services(db, gate, clock);
        var id = await services.CreateAsync(game.Id);
        var tournament = await db.Tournaments.SingleAsync(t => t.Id == id);
        tournament.Status = TournamentStatus.RegistrationOpen;
        await db.SaveChangesAsync();
        var registration = (await services.RegisterAsync(id, player.Id)).Value!;
        var late = (await services.RegisterAsync(id, other.Id)).Value!;
        clock.UtcNow = tournament.CheckInOpensUtc!.Value.AddTicks(-1);
        Assert.False((await services.Admin.CheckInAsync(registration.Id)).Succeeded);
        clock.UtcNow = tournament.CheckInOpensUtc.Value;
        Assert.False((await services.Admin.PlayerCheckInAsync(registration.Id, other.UserId)).Succeeded);
        Assert.False((await services.Admin.PlayerCheckInAsync(registration.Id, "")).Succeeded);
        Assert.False((await services.Registration.PlayerCheckInAsync(Guid.NewGuid(), player.UserId)).Succeeded);
        var first = await services.Registration.PlayerCheckInAsync(registration.Id, player.UserId);
        Assert.True(first.Succeeded, first.Error);
        clock.UtcNow = tournament.CheckInClosesUtc!.Value;
        Assert.True((await services.Admin.PlayerCheckInAsync(registration.Id, player.UserId)).Succeeded);
        Assert.False((await services.Admin.PlayerCheckInAsync(late.Id, other.UserId)).Succeeded);
        Assert.Equal(tournament.CheckInOpensUtc, (await db.TournamentRegistrations.FindAsync(registration.Id))!.CheckedInAt);
        Assert.Equal(TournamentRegistrationStatus.Registered, (await db.TournamentRegistrations.FindAsync(late.Id))!.Status);
    }

    [Fact]
    public async Task FeatureGateAndLegacyCapacity_AreIndependentOfStageConfiguration()
    {
        using var gate = new TestRegistrationLock();
        var clock = new TestClock();
        await using var db = CreateMemoryDatabase();
        var game = TestData.Game();
        var players = new[] { TestData.Player("One"), TestData.Player("Two"), TestData.Player("Three") };
        db.Add(game);
        db.AddRange(players);
        await db.SaveChangesAsync();
        var enabled = new Services(db, gate, clock);
        var disabled = new Services(db, gate, clock, enabled: false);
        var staged = await enabled.CreateAsync(game.Id);
        var invalid = enabled.Request(game.Id);
        invalid.CheckInClosesUtc = invalid.CheckInOpensUtc;
        Assert.False((await enabled.Tournaments.CreateAsync(invalid)).Succeeded);
        Assert.False((await disabled.Tournaments.CreateAsync(disabled.Request(game.Id))).Succeeded);

        var directRequest = enabled.Request(game.Id);
        directRequest.EntryMode = TournamentEntryMode.DirectEntry;
        directRequest.Name = "Legacy";
        directRequest.MaxPlayers = 2;
        var direct = (await disabled.Tournaments.CreateAsync(directRequest)).Value;
        var tournament = await db.Tournaments.SingleAsync(t => t.Id == direct);
        var qualifying = await db.Tournaments.SingleAsync(t => t.Id == staged);
        qualifying.Status = TournamentStatus.RegistrationOpen;
        tournament.Status = TournamentStatus.RegistrationOpen;
        await db.SaveChangesAsync();
        Assert.False((await disabled.RegisterAsync(staged, players[0].Id)).Succeeded);
        qualifying.EntryFee = 5;
        await db.SaveChangesAsync();
        Assert.Contains("paid", (await enabled.RegisterAsync(staged, players[0].Id)).Error);
        qualifying.EntryFee = 0;
        players[2].IsActive = false;
        await db.SaveChangesAsync();
        Assert.Contains("eligible", (await enabled.RegisterAsync(staged, players[2].Id)).Error);
        players[2].IsActive = true;
        await db.SaveChangesAsync();
        Assert.False((await disabled.Tournaments.GetBySlugAsync(qualifying.Slug)).Succeeded);
        Assert.True((await disabled.RegisterAsync(direct, players[0].Id)).Succeeded);
        Assert.True((await disabled.RegisterAsync(direct, players[1].Id)).Succeeded);
        Assert.False((await disabled.RegisterAsync(direct, players[2].Id)).Succeeded);

        var fixtures = new TournamentFixtureService(db, new TournamentStandingsQueryService(db), actor: TestActor.Admin);
        var lifecycle = new TournamentLifecycleService(db, new TournamentReadinessService(db), new(true), gate, TestActor.Admin);
        Assert.False((await fixtures.GenerateAsync(staged)).Succeeded);
        Assert.False((await fixtures.PreviewAsync(staged)).Succeeded);
        Assert.False((await lifecycle.StartAsync(staged)).Succeeded);
        Assert.False((await lifecycle.CompleteAsync(staged)).Succeeded);
        Assert.Empty(tournament.Stages);
        Assert.Empty(await db.Matches.ToListAsync());
    }

    [Fact]
    public async Task RosterShortfall_IsRecordedWithoutCreatingChampionshipEntries()
    {
        using var gate = new TestRegistrationLock();
        var clock = new TestClock();
        await using var db = CreateMemoryDatabase();
        var game = TestData.Game();
        db.Add(game);
        await db.SaveChangesAsync();
        var services = new Services(db, gate, clock);
        var id = await services.CreateAsync(game.Id);
        var tournament = await db.Tournaments.SingleAsync(t => t.Id == id);
        tournament.Status = TournamentStatus.Upcoming;
        await db.SaveChangesAsync();
        clock.UtcNow = tournament.CheckInClosesUtc!.Value;
        var lockResult = await services.Rosters.LockAsync(id);
        Assert.True(lockResult.Succeeded, lockResult.Error);
        Assert.Equal(0, lockResult.Value);
        Assert.Empty(await db.TournamentStageParticipants.ToListAsync());
    }

    [Theory]
    [InlineData(typeof(AlphaMode.Components.Pages.AdminPages.TournamentsPage))]
    [InlineData(typeof(AlphaMode.Components.Pages.AdminPages.AdminRegisterTournament))]
    [InlineData(typeof(AlphaMode.Components.Pages.AdminPages.AdminTournamentParticipants))]
    public void ManagementRoutes_RequireAdminRole(Type component)
    {
        var policy = Assert.Single(component.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true));
        Assert.Equal("Admin", ((Microsoft.AspNetCore.Authorization.AuthorizeAttribute)policy).Roles);
    }

    private static ApplicationDbContext CreateMemoryDatabase() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    internal sealed class TestClock : TimeProvider
    {
        public DateTime UtcNow { get; set; } = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        public override DateTimeOffset GetUtcNow() => new(UtcNow);
    }

    internal sealed class TestRegistrationLock : ITournamentRegistrationLock, IDisposable
    {
        private readonly SemaphoreSlim mutex = new(1);
        public async Task<Result<T>> ExecuteAsync<T>(Guid tournamentId, Func<CancellationToken, Task<Result<T>>> operation,
            CancellationToken cancellationToken = default)
        {
            await mutex.WaitAsync(cancellationToken);
            try { return await operation(cancellationToken); }
            finally { mutex.Release(); }
        }
        public void Dispose() => mutex.Dispose();
    }

    internal sealed class Services
    {
        private readonly TestClock clock;
        public QualificationRosterService Rosters { get; }
        public TournamentPlayerRegistrationService Registration { get; }
        public TournamentRegistrationsService Admin { get; }
        public TournamentService Tournaments { get; }

        public Services(ApplicationDbContext db, ITournamentRegistrationLock gate, TestClock clock, bool enabled = true)
        {
            this.clock = clock;
            var options = new QualificationOptions(enabled);
            Rosters = new QualificationRosterService(db, gate, options, clock, TestActor.Admin);
            Registration = new TournamentPlayerRegistrationService(db, gate, Rosters, options, clock, TestActor.Admin);
            Admin = new TournamentRegistrationsService(db, Registration, Rosters, options, TestActor.Admin);
            Tournaments = new TournamentService(db, options, gate, TestActor.Admin);
        }

        public CreateTournamentRequest Request(Guid gameId) => new()
        {
            Name = "Qualification Cup", Format = TournamentFormat.SingleElimination, GameId = gameId,
            EntryMode = TournamentEntryMode.TournamentWithQualifiers, MaxPlayers = 32,
            RegistrationOpenDate = clock.UtcNow.AddHours(-1), RegistrationDeadline = clock.UtcNow.AddHours(1),
            CheckInOpensUtc = clock.UtcNow.AddHours(1), CheckInClosesUtc = clock.UtcNow.AddHours(2),
            StartDate = clock.UtcNow.AddHours(3), EndDate = clock.UtcNow.AddDays(1)
        };

        public async Task<Guid> CreateAsync(Guid gameId)
        {
            var result = await Tournaments.CreateAsync(Request(gameId));
            Assert.True(result.Succeeded, result.Error);
            return result.Value;
        }

        public Task<Result<TournamentPlayerRegistrationDTO>> RegisterAsync(Guid tournamentId, Guid playerId) =>
            Registration.RegisterAsync(new RegisterPlayerForTournamentRequest { TournamentId = tournamentId, PlayerId = playerId });
    }
}
