using AlphaMode.Application.Leagues;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Application.TournamentFixtures.Services;
using AlphaMode.Application.TournamentStandings.Services;
using AlphaMode.Application.Tournaments.DTOs;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Application.Tests.Tournaments;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infastructure.Persistence;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Services;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Tests.Leagues;

public sealed partial class LeagueSchemaSqlServerTests
{
    [LeagueSqlFact]
    public Task SeasonSetupRollsBackBothTiersAndFreezesActiveConfiguration() => WithDatabaseAsync(async (db, _) =>
    {
        var game = TestData.Game("Phase 1 setup");
        db.Games.Add(game);
        await db.SaveChangesAsync();
        var service = SeasonManagement(db, TestActor.Admin);
        var one = SeasonTournament(game.Id, "Phase 1 first");
        var two = SeasonTournament(game.Id, "Phase 1 second");
        var invalid = await service.SaveDraftAsync(null, new(game.Id, "P1", "Phase 1",
            Tier(one), Tier(SeasonTournament(game.Id, ""))));
        Assert.False(invalid.Succeeded);
        Assert.Empty(await db.LeagueSeasons.ToListAsync());
        Assert.Empty(await db.LeagueTiers.ToListAsync());
        Assert.Empty(await db.Tournaments.ToListAsync());

        var hybrid = Tier(two) with { Mode = LeagueAdmissionMode.Hybrid, DirectPlaces = 1, QualificationPlaces = 2 };
        var draft = await service.SaveDraftAsync(null, new(game.Id, "P1", "Phase 1", Tier(one), hybrid));
        Assert.True(draft.Succeeded, draft.Error);
        Assert.False((await service.ActivateAsync(draft.Value)).Succeeded);
        Assert.False((await SeasonManagement(db, new TestActor("player")).GetAsync(draft.Value)).Succeeded);
        var details = (await service.GetAsync(draft.Value)).Value!;
        var first = Tier(one) with { NewTournament = null, TournamentId = details.Tiers[0].TournamentId };
        var second = Tier(two) with { NewTournament = null, TournamentId = details.Tiers[1].TournamentId };
        var revised = await service.SaveDraftAsync(draft.Value, new(game.Id, "P1", "Phase 1", first, second));
        Assert.True(revised.Succeeded, revised.Error);
        var active = await service.ActivateAsync(draft.Value);
        Assert.True(active.Succeeded, active.Error);
        Assert.False((await service.SaveDraftAsync(draft.Value, new(game.Id, "P1", "Frozen", first, second))).Succeeded);
        Assert.False((await service.SaveDraftAsync(null, new(game.Id, "P2", "Duplicate links", first, second))).Succeeded);
        Assert.Equal(2, await db.Tournaments.CountAsync());
    });

    [LeagueSqlFact]
    public Task RosterRevisionInvalidatesApprovalAndOnlyLockedTierCanGenerate() => WithDatabaseAsync(async (db, _) =>
    {
        var (season, tier, other, registrations) = await SeedRosterAsync(db);
        var service = SeasonManagement(db, TestActor.Admin);
        var fixtures = new TournamentFixtureService(db, new TournamentStandingsQueryService(db), actor: TestActor.Admin,
            leagueTransaction: new SqlServerLeagueTransaction(db));
        Assert.False((await fixtures.GenerateAsync(tier.TournamentId)).Succeeded);
        Assert.False((await service.LockAsync(season.Id, tier.Id, 0)).Succeeded);
        Assert.True((await service.ApproveUnderfilledAsync(season.Id, tier.Id, 0, "Three eligible players")).Succeeded);
        Assert.True((await service.LockAsync(season.Id, tier.Id, 0)).Succeeded);
        var withdrawn = await AdmissionRegistration(db, TestActor.Admin).WithdrawAsync(registrations[2].Id);
        Assert.True(withdrawn.Succeeded, withdrawn.Error);
        Assert.False((await fixtures.GenerateAsync(tier.TournamentId)).Succeeded);
        Assert.False((await service.LockAsync(season.Id, tier.Id, 0)).Succeeded);
        var updated = (await service.GetAsync(season.Id)).Value!.Tiers[0];
        Assert.False(updated.Approved);
        Assert.Equal(2, updated.EligibleCount);
        Assert.True((await service.ApproveUnderfilledAsync(season.Id, tier.Id, updated.Revision, "Two remaining eligible players")).Succeeded);
        Assert.True((await service.LockAsync(season.Id, tier.Id, updated.Revision)).Succeeded);
        var generated = await fixtures.GenerateAsync(tier.TournamentId);
        Assert.True(generated.Succeeded, generated.Error);
        Assert.False((await fixtures.GenerateAsync(other.TournamentId)).Succeeded);
        Assert.False((await AdmissionRegistration(db, TestActor.Admin).DisqualifyAsync(registrations[0].Id, "After fixtures")).Succeeded);
        Assert.Equal(LeagueMembershipState.Ended, (await db.LeagueMemberships.SingleAsync(x => x.TournamentRegistrationId == registrations[2].Id)).State);
        Assert.Equal(TournamentRegistrationStatus.Withdrawn, (await db.TournamentRegistrations.FindAsync(registrations[2].Id))!.Status);
    });

    [LeagueSeasonBrowserFact]
    public Task AdminBrowserSetsUpAndLocksIndependentLeagueTiers() => WithDatabaseAsync(async (db, _) =>
    {
        var (season, _, _, _) = await SeedRosterAsync(db);
        var game = await db.Games.SingleAsync(x => x.Id == season.GameId);
        for (var i = 1; i <= 3; i++)
        {
            var existing = TestData.Tournament(game, TournamentStatus.Draft);
            existing.Name = $"Phase One Existing {i}";
            existing.Slug = $"phase-one-existing-{i}";
            existing.Format = TournamentFormat.League;
            existing.MaxPlayers = 8;
            existing.StartDate = DateTime.UtcNow.Date.AddDays(10);
            existing.EndDate = existing.StartDate.AddDays(3);
            existing.RegistrationOpenDate = DateTime.UtcNow.Date.AddDays(1);
            existing.RegistrationDeadline = DateTime.UtcNow.Date.AddDays(6);
            db.Tournaments.Add(existing);
        }
        await db.SaveChangesAsync();
        await AdminRoutesHttpTests.VerifyPagingBrowserAsync(db, db.Database.GetConnectionString()!,
            Environment.GetEnvironmentVariable("ALPHAMODE_LEAGUE_SEASON_TEST_BROWSER")!, leagueSeason: season.Id);
    });

    private static LeagueSeasonManagementService SeasonManagement(ApplicationDbContext db, TestActor actor) =>
        new(db, new SqlServerLeagueTransaction(db), new LeagueAuthorization(actor),
            new TournamentService(db, new QualificationOptions(false), new SqlServerTournamentRegistrationLock(db), actor),
            TimeProvider.System);

    private static CreateTournamentRequest SeasonTournament(Guid gameId, string name) => new()
    {
        GameId = gameId, Name = name, Format = TournamentFormat.League, MaxPlayers = 4,
        StartDate = DateTime.UtcNow.Date.AddDays(10), EndDate = DateTime.UtcNow.Date.AddDays(14),
        RegistrationOpenDate = DateTime.UtcNow.Date.AddDays(1), RegistrationDeadline = DateTime.UtcNow.Date.AddDays(6)
    };

    private static LeagueTierSetup Tier(CreateTournamentRequest request) =>
        new(Guid.Empty, request, 3, LeagueAdmissionMode.OpenRegistration, 0, 0,
            DateTimeOffset.UtcNow.Date.AddDays(8));

    private static async Task<(LeagueSeason Season, LeagueTier Tier, LeagueTier Other, AlphaMode.Domain.Entities.TournamentRegistration[] Registrations)>
        SeedRosterAsync(ApplicationDbContext db)
    {
        var game = TestData.Game("Phase One Browser Game");
        var first = TestData.Tournament(game, TournamentStatus.Upcoming);
        first.Name = "Phase One Ready Tier";
        first.Slug = "phase-one-ready-tier";
        first.Format = TournamentFormat.League;
        first.StartDate = DateTime.UtcNow.AddMinutes(20);
        first.RegistrationDeadline = DateTime.UtcNow.AddHours(-1);
        var second = TestData.Tournament(game, TournamentStatus.Upcoming);
        second.Name = "Phase One Waiting Tier";
        second.Slug = "phase-one-waiting-tier";
        second.Format = TournamentFormat.League;
        var season = new LeagueSeason { GameId = game.Id, Code = "READY", Name = "Phase One Roster Fixture", State = LeagueSeasonState.Active };
        var tier = NewTier(season.Id, first.Id, 1);
        var other = NewTier(season.Id, second.Id, 2);
        tier.Capacity = 4;
        tier.AdmissionMode = LeagueAdmissionMode.OpenRegistration;
        tier.DirectPlaces = tier.QualificationPlaces = 0;
        db.AddRange(game, first, second, season, tier, other);
        var players = Enumerable.Range(1, 3).Select(x => TestData.Player($"PhaseOnePlayer{x}")).ToArray();
        db.AddRange(players);
        var registrations = players.Select(player => new AlphaMode.Domain.Entities.TournamentRegistration
        {
            TournamentId = first.Id, PlayerId = player.Id, Status = TournamentRegistrationStatus.CheckedIn,
            CheckedInAt = DateTime.UtcNow
        }).ToArray();
        db.AddRange(registrations);
        db.LeagueMemberships.AddRange(registrations.Select(registration => new LeagueMembership
        {
            LeagueSeasonId = season.Id, LeagueTierId = tier.Id, PlayerId = registration.PlayerId,
            TournamentRegistrationId = registration.Id, State = LeagueMembershipState.Active,
            EffectiveFromUtc = DateTimeOffset.UtcNow.AddHours(-1)
        }));
        await db.SaveChangesAsync();
        return (season, tier, other, registrations);
    }

    private sealed class LeagueSeasonBrowserFactAttribute : FactAttribute
    {
        public LeagueSeasonBrowserFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ServerVariable)) ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ALPHAMODE_LEAGUE_SEASON_TEST_BROWSER")))
                Skip = "Requires a disposable SQL Server catalog and authenticated Edge.";
        }
    }
}
