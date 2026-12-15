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
using Registration = AlphaMode.Domain.Entities.TournamentRegistration;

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
    }, useMigrations: true);

    [LeagueSeasonBrowserFact]
    public Task AdminBrowserCompletesSeasonAndPreservesTournamentHistory() => WithDatabaseAsync(async (db, _) =>
    {
        var ready = await SeedCompletedTierTournamentsAsync(db);
        var tierOneIncomplete = await SeedRosterAsync(db, "ONE");
        var tierTwoIncomplete = await SeedRosterAsync(db, "TWO");
        await CompleteFixtureAsync(db, tierOneIncomplete.Season, tierOneIncomplete.Other, tierOneIncomplete.Registrations);
        await CompleteFixtureAsync(db, tierTwoIncomplete.Season, tierTwoIncomplete.Tier, tierTwoIncomplete.Registrations);

        var registration = ready.Registrations[0];
        var matches = await db.Matches.Where(x => x.TournamentId == ready.Tier.TournamentId ||
            x.TournamentId == ready.Other.TournamentId).ToListAsync();
        foreach (var match in matches)
        {
            match.WinnerId = match.PlayerOneId;
            db.MatchScores.Add(new MatchScore { MatchId = match.Id, PlayerOneScore = 2, PlayerTwoScore = 1 });
            db.TournamentStandings.Add(new TournamentStanding
            {
                TournamentId = match.TournamentId!.Value, PlayerId = registration.PlayerId,
                Played = 1, Wins = 1, Points = 3, ScoreFor = 2, ScoreAgainst = 1
            });
        }
        db.Payments.Add(new Payment
        {
            PlayerId = registration.PlayerId, TournamentId = registration.TournamentId,
            TournamentRegistrationId = registration.Id, Amount = 5000m, Currency = "NGN",
            Status = PaymentStatus.Completed, Type = PaymentType.TournamentEntry, Method = PaymentMethod.BankTransfer,
            TransactionReference = "season-browser-existing-payment"
        });
        await db.SaveChangesAsync();
        var standings = await ReadStandingsAsync();
        var results = await ReadResultsAsync();
        var payments = await ReadPaymentsAsync();

        await AdminRoutesHttpTests.VerifyPagingBrowserAsync(db, db.Database.GetConnectionString()!,
            Environment.GetEnvironmentVariable("ALPHAMODE_LEAGUE_SEASON_TEST_BROWSER")!,
            seasonCompletionCases: [ready.Season.Id, tierOneIncomplete.Season.Id, tierTwoIncomplete.Season.Id]);

        var actor = await db.Users.Where(x => x.UserName == "paging-admin@example.test").Select(x => x.Id).SingleAsync();
        Assert.Equal(LeagueSeasonState.Completed,
            await db.LeagueSeasons.Where(x => x.Id == ready.Season.Id).Select(x => x.State).SingleAsync());
        Assert.Equal(2, await db.LeagueSeasons.CountAsync(x => x.State == LeagueSeasonState.Active));
        var audit = Assert.Single(await ReadAuditAsync());
        Assert.Equal(actor, audit.UserId);
        Assert.Equal(ready.Season.Id.ToString(), audit.EntityId);
        Assert.Contains("CompletedAtUtc", audit.Changes);

        // The completed page has no action to replay. Retry through the same application service with the browser Admin's ID.
        Assert.True((await SeasonManagement(db, new TestActor(actor, admin: true)).CompleteAsync(ready.Season.Id)).Succeeded);
        Assert.Equal(audit.Id, Assert.Single(await ReadAuditAsync()).Id);
        Assert.Equal(standings, await ReadStandingsAsync());
        Assert.Equal(results, await ReadResultsAsync());
        Assert.Equal(payments, await ReadPaymentsAsync());

        Task<List<AuditLog>> ReadAuditAsync() =>
            db.AuditLogs.AsNoTracking().Where(x => x.Action == "LeagueSeasonCompleted").ToListAsync();

        async Task<string> ReadStandingsAsync() => System.Text.Json.JsonSerializer.Serialize(
            await db.TournamentStandings.AsNoTracking().OrderBy(x => x.Id).ToListAsync());

        async Task<string> ReadResultsAsync() => System.Text.Json.JsonSerializer.Serialize(await db.Matches
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.TournamentId, x.Status, x.ResultType, x.WinnerId,
                Score = x.Score == null ? null : new { x.Score.Id, x.Score.PlayerOneScore, x.Score.PlayerTwoScore } })
            .ToListAsync());

        async Task<string> ReadPaymentsAsync() => System.Text.Json.JsonSerializer.Serialize(
            await db.Payments.AsNoTracking().OrderBy(x => x.Id).ToListAsync());
    }, useMigrations: true);

    [LeagueSqlFact]
    public Task ConcurrentSeasonCompletionIsAuditedOnceAndPreservesTournamentHistory() => WithDatabaseAsync(async (db, options) =>
    {
        var seed = await SeedCompletedTierTournamentsAsync(db);
        var registration = seed.Registrations[0];
        var standing = new TournamentStanding
        {
            TournamentId = seed.Tier.TournamentId, PlayerId = registration.PlayerId, Points = 3
        };
        var payment = new Payment
        {
            PlayerId = registration.PlayerId, TournamentId = seed.Tier.TournamentId,
            TournamentRegistrationId = registration.Id, Amount = 5000m, TransactionReference = "season-completion-test"
        };
        db.AddRange(standing, payment);
        await db.SaveChangesAsync();

        await using var second = new ApplicationDbContext(options);
        var completions = await Task.WhenAll(SeasonManagement(db, TestActor.Admin).CompleteAsync(seed.Season.Id),
            SeasonManagement(second, TestActor.Admin).CompleteAsync(seed.Season.Id));
        Assert.All(completions, result => Assert.True(result.Succeeded, result.Error));
        Assert.True((await SeasonManagement(db, TestActor.Admin).CompleteAsync(seed.Season.Id)).Succeeded);
        Assert.False((await SeasonManagement(db, TestActor.Admin).ActivateAsync(seed.Season.Id)).Succeeded);
        Assert.Equal(LeagueSeasonState.Completed, (await db.LeagueSeasons.AsNoTracking().SingleAsync()).State);
        var audit = Assert.Single(await db.AuditLogs.Where(x => x.Action == "LeagueSeasonCompleted").ToListAsync());
        Assert.Equal("test-admin", audit.UserId);
        Assert.Equal(seed.Season.Id.ToString(), audit.EntityId);
        Assert.Contains("CompletedAtUtc", audit.Changes);
        Assert.Equal(3, (await db.TournamentStandings.AsNoTracking().SingleAsync(x => x.Id == standing.Id)).Points);
        Assert.Equal(5000m, (await db.Payments.AsNoTracking().SingleAsync(x => x.Id == payment.Id)).Amount);
        Assert.Equal(2, await db.Matches.CountAsync(x => x.Status == MatchStatus.Completed));
        Assert.Equal(3, await db.TournamentRegistrations.CountAsync());
    });

    [LeagueSqlFact]
    public Task SeasonCompletionRejectsUnauthorizedMissingDraftAndIncompleteCompetitions() => WithDatabaseAsync(async (db, _) =>
    {
        var seed = await SeedRosterAsync(db);
        var admin = SeasonManagement(db, TestActor.Admin);
        Assert.False((await SeasonManagement(db, new TestActor(null)).CompleteAsync(seed.Season.Id)).Succeeded);
        Assert.False((await SeasonManagement(db, new TestActor("player")).CompleteAsync(seed.Season.Id)).Succeeded);
        Assert.False((await admin.CompleteAsync(Guid.NewGuid())).Succeeded);

        seed.Season.State = LeagueSeasonState.Draft;
        await db.SaveChangesAsync();
        Assert.False((await admin.CompleteAsync(seed.Season.Id)).Succeeded);
        var season = await db.LeagueSeasons.SingleAsync();
        season.State = LeagueSeasonState.Active;
        await db.SaveChangesAsync();
        Assert.Contains("Tier 1", (await admin.CompleteAsync(season.Id)).Error);
        await CompleteFixtureAsync(db, seed.Season, seed.Tier, seed.Registrations);
        Assert.Contains("Tier 2", (await admin.CompleteAsync(season.Id)).Error);
        await db.LeagueMemberships.ExecuteDeleteAsync();
        await db.LeagueTiers.Where(x => x.Id == seed.Tier.Id).ExecuteDeleteAsync();
        Assert.False((await admin.CompleteAsync(season.Id)).Succeeded);
        db.LeagueTiers.Add(seed.Tier);
        await db.SaveChangesAsync();
        await db.LeagueTiers.Where(x => x.Id == seed.Other.Id).ExecuteDeleteAsync();
        Assert.False((await admin.CompleteAsync(season.Id)).Succeeded);
        Assert.Equal(LeagueSeasonState.Active, (await db.LeagueSeasons.AsNoTracking().SingleAsync()).State);
        Assert.False(await db.AuditLogs.AnyAsync(x => x.Action == "LeagueSeasonCompleted"));
    });

    [LeagueSqlFact]
    public Task SeasonCompletionRollsBackWhenAuditWriteFails() => WithDatabaseAsync(async (db, _) =>
    {
        var seed = await SeedCompletedTierTournamentsAsync(db);
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE AuditLogs WITH NOCHECK ADD CONSTRAINT CK_TestRejectSeasonCompletion
                CHECK (Action <> 'LeagueSeasonCompleted')
            """);
        Assert.False((await SeasonManagement(db, TestActor.Admin).CompleteAsync(seed.Season.Id)).Succeeded);
        Assert.Equal(LeagueSeasonState.Active, (await db.LeagueSeasons.AsNoTracking().SingleAsync()).State);
        Assert.False(await db.AuditLogs.AnyAsync(x => x.Action == "LeagueSeasonCompleted"));
    });

    private static async Task<(LeagueSeason Season, LeagueTier Tier, LeagueTier Other, Registration[] Registrations)>
        SeedCompletedTierTournamentsAsync(ApplicationDbContext db)
    {
        var seed = await SeedRosterAsync(db);
        await CompleteFixtureAsync(db, seed.Season, seed.Tier, seed.Registrations);
        await CompleteFixtureAsync(db, seed.Season, seed.Other, seed.Registrations);
        return seed;
    }

    private static async Task CompleteFixtureAsync(ApplicationDbContext db, LeagueSeason season, LeagueTier tier,
        Registration[] registrations)
    {
        var tournament = await db.Tournaments.SingleAsync(x => x.Id == tier.TournamentId);
        tournament.Status = TournamentStatus.Completed;
        db.Matches.Add(new Match
        {
            TournamentId = tournament.Id, GameId = season.GameId, PlayerOneId = registrations[0].PlayerId,
            PlayerTwoId = registrations[1].PlayerId, Status = MatchStatus.Completed
        });
        await db.SaveChangesAsync();
    }

    private static LeagueSeasonManagementService SeasonManagement(ApplicationDbContext db, TestActor actor) =>
        new(db, new SqlServerLeagueTransaction(db), new LeagueAuthorization(actor, TestAdministrativeGrants.AllFixtureGrants),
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
        SeedRosterAsync(ApplicationDbContext db, string suffix = "")
    {
        var game = TestData.Game("Phase One Browser Game" + suffix);
        var first = TestData.Tournament(game, TournamentStatus.Upcoming);
        first.Name = "Phase One Ready Tier";
        first.Slug = "phase-one-ready-tier" + suffix;
        first.Format = TournamentFormat.League;
        first.StartDate = DateTime.UtcNow.AddMinutes(20);
        first.RegistrationDeadline = DateTime.UtcNow.AddHours(-1);
        var second = TestData.Tournament(game, TournamentStatus.Upcoming);
        second.Name = "Phase One Waiting Tier";
        second.Slug = "phase-one-waiting-tier" + suffix;
        second.Format = TournamentFormat.League;
        var season = new LeagueSeason { GameId = game.Id, Code = "READY" + suffix, Name = "Phase One Roster Fixture" + suffix, State = LeagueSeasonState.Active };
        var tier = NewTier(season.Id, first.Id, 1);
        var other = NewTier(season.Id, second.Id, 2);
        tier.Capacity = 4;
        tier.AdmissionMode = LeagueAdmissionMode.OpenRegistration;
        tier.DirectPlaces = tier.QualificationPlaces = 0;
        db.AddRange(game, first, second, season, tier, other);
        var players = Enumerable.Range(1, 3).Select(x => TestData.Player($"PhaseOnePlayer{suffix}{x}")).ToArray();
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
