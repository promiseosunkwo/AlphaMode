using System.Text.Json;
using AlphaMode.Application.Leagues;
using AlphaMode.Application.PlayerTournamentRegistrations.DTOs;
using AlphaMode.Application.PlayerTournamentRegistrations.Services;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Application.TournamentFixtures.Services;
using AlphaMode.Application.TournamentStandings.Services;
using AlphaMode.Application.Tournaments.Services;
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
    public Task DirectAdmissionValidatesWholeBatchAndAuditsSuccessfulAllocations() =>
        WithDatabaseAsync(async (db, _) =>
        {
            var data = await SeedAdmissionAsync(db);
            var service = CreateAdmission(db, TestActor.Admin);
            var closedToPlayers = await AdmissionRegistration(db, new TestActor(data.Players[0].UserId)).RegisterAsync(
                new() { TournamentId = data.Free.TournamentId, PlayerId = data.Players[0].Id });
            Assert.False(closedToPlayers.Succeeded);
            Assert.Contains("managed admission", closedToPlayers.Error);

            var unauth = CreateAdmission(db, new TestActor(null));
            var nonAdmin = CreateAdmission(db, new TestActor(data.Players[0].UserId));
            foreach (var denied in new[] { unauth, nonAdmin })
            {
                Assert.False((await denied.GetContextAsync(data.Free.TournamentId)).Succeeded);
                Assert.False((await denied.SearchPlayersAsync(data.Free.TournamentId, "League")).Succeeded);
                Assert.False((await denied.PreviewAsync(data.Free.TournamentId, [data.Players[0].Id])).Succeeded);
                Assert.False((await denied.AdmitAsync(data.Free.TournamentId, [data.Players[0].Id], "Test")).Succeeded);
            }

            var byTag = await service.SearchPlayersAsync(data.Free.TournamentId, data.Players[0].GamerTag);
            var byIdentity = await service.SearchPlayersAsync(data.Free.TournamentId, data.Players[0].User.UserName);
            Assert.Equal(data.Players[0].Id, Assert.Single(byTag.Value!).Id);
            Assert.Equal(data.Players[0].Id, Assert.Single(byIdentity.Value!).Id);
            Assert.False((await service.AdmitAsync(data.Free.TournamentId, [data.Players[0].Id], "  ")).Succeeded);
            var rejected = await service.AdmitAsync(data.Free.TournamentId, [data.Players[0].Id, data.Inactive.Id], "Mixed batch");
            Assert.False(rejected.Succeeded);
            Assert.Contains(rejected.Value!.Preview.Players, x => x.PlayerId == data.Inactive.Id && x.Error is not null);
            Assert.Empty(await db.LeagueMemberships.ToListAsync());
            Assert.Empty(await db.TournamentRegistrations.ToListAsync());
            Assert.Empty(await db.AuditLogs.ToListAsync());
            Assert.Empty(await db.LeagueNotificationOutbox.ToListAsync());

            var one = await service.AdmitAsync(data.Free.TournamentId, [data.Players[0].Id], "Opening roster selection");
            Assert.True(one.Succeeded, one.Error);
            Assert.Equal(1, one.Value!.Registered);
            Assert.Equal(LeagueMembershipState.Active, (await db.LeagueMemberships.SingleAsync()).State);

            var duplicate = await service.AdmitAsync(data.Free.TournamentId, [data.Players[0].Id], "Try duplicate");
            var conflict = await service.AdmitAsync(data.Paid.TournamentId, [data.Players[0].Id], "Try cross tier");
            Assert.False(duplicate.Succeeded);
            Assert.False(conflict.Succeeded);
            Assert.Contains("season", Assert.Single(conflict.Value!.Preview.Players).Error);

            var overflow = await service.AdmitAsync(data.Free.TournamentId, data.Players.Skip(1).Take(3).Select(x => x.Id).ToArray(), "Too many");
            Assert.False(overflow.Succeeded);
            Assert.Equal(2, overflow.Value!.Preview.AvailablePlaces);
            var fullBatch = data.Players.Skip(1).Take(2).Select(x => x.Id).ToArray();
            var exact = await service.AdmitAsync(data.Free.TournamentId, fullBatch, "Fill remaining direct places");
            Assert.True(exact.Succeeded, exact.Error);
            Assert.Equal(2, exact.Value!.Registered);
            Assert.Equal(0, (await service.GetContextAsync(data.Free.TournamentId)).Value!.AvailablePlaces);
            var hybridFull = await service.AdmitAsync(data.Free.TournamentId, [data.Players[4].Id], "Try a qualification place");
            Assert.False(hybridFull.Succeeded);

            var registrations = await db.TournamentRegistrations.ToListAsync();
            Assert.Equal(3, registrations.Count);
            Assert.All(registrations, row =>
            {
                Assert.Equal(TournamentRegistrationStatus.Registered, row.Status);
                Assert.Null(row.CheckedInAt);
            });
            Assert.Equal(3, await db.LeagueMemberships.CountAsync(x => x.State == LeagueMembershipState.Active));
            Assert.Empty(await db.Payments.ToListAsync());
            Assert.Empty(await db.Matches.ToListAsync());
            Assert.Empty(await db.FootballRatingHistories.ToListAsync());
            var audits = await db.AuditLogs.OrderBy(x => x.CreatedDate).ToListAsync();
            Assert.Equal(2, audits.Count);
            Assert.All(audits, entry =>
            {
                Assert.Equal("LeagueDirectAdmission", entry.Action);
                Assert.Equal("test-admin", entry.UserId);
            });
            var bulkAudit = Assert.Single(audits.Where(x => x.Changes!.Contains("Fill remaining")));
            using var details = JsonDocument.Parse(bulkAudit.Changes!);
            Assert.Equal(fullBatch, details.RootElement.GetProperty("PlayerIds").EnumerateArray().Select(x => x.GetGuid()));
            Assert.Equal(fullBatch.Select(id => data.Players.Single(x => x.Id == id).UserId).Order(),
                (await db.LeagueNotificationOutbox.Where(x => x.EventId == bulkAudit.Id).Select(x => x.RecipientUserId).ToListAsync()).Order());
            Assert.Equal(3, await db.LeagueNotificationOutbox.CountAsync());
            Assert.Equal(2, await db.LeagueTiers.Where(x => x.Id == data.Free.Id).Select(x => x.RosterRevision).SingleAsync());
            if (Environment.GetEnvironmentVariable("ALPHAMODE_LEAGUE_ADMISSION_TEST_BROWSER") is { Length: > 0 } browser)
            {
                await Tournaments.AdminRoutesHttpTests.VerifyPagingBrowserAsync(db, db.Database.GetConnectionString()!,
                    browser, data.Race.TournamentId);
                var browserMember = await db.LeagueMemberships.SingleAsync(x => x.LeagueTierId == data.Race.Id);
                Assert.Equal(data.Players[3].Id, browserMember.PlayerId);
            }
        });

    [LeagueSqlFact]
    public Task PendingPaymentConsumesOnePlaceAndRosterOrFixturesBlockAdmission() =>
        WithDatabaseAsync(async (db, _) =>
        {
            var data = await SeedAdmissionAsync(db);
            var service = CreateAdmission(db, TestActor.Admin);
            var target = data.Paid.TournamentId;
            var pending = await service.AdmitAsync(target, [data.Players[0].Id], "Paid place");
            Assert.True(pending.Succeeded, pending.Error);
            Assert.Equal(0, pending.Value!.Registered);
            Assert.Equal(1, pending.Value.AwaitingPayment);
            var member = await db.LeagueMemberships.SingleAsync();
            Assert.Equal(LeagueMembershipState.PendingAdmission, member.State);
            Assert.Null(member.TournamentRegistrationId);
            var seat = await db.LeagueSeatReservations.SingleAsync();
            Assert.Equal(data.Paid.Id, seat.LeagueTierId);
            Assert.True(seat.ReservedAtUtc < seat.ExpiresAtUtc && seat.ExpiresAtUtc <= data.Paid.ScheduledRosterLockAtUtc);
            Assert.Equal(1, (await service.GetContextAsync(target)).Value!.AvailablePlaces);
            Assert.Empty(await db.TournamentRegistrations.ToListAsync());
            Assert.Empty(await db.Payments.ToListAsync());
            Assert.Equal("LeagueDirectAdmissionReserved", (await db.AuditLogs.SingleAsync()).Action);
            Assert.Contains("pending payment", (await db.LeagueNotificationOutbox.SingleAsync()).Message);
            var fixtures = new TournamentFixtureService(db, new TournamentStandingsQueryService(db),
                actor: TestActor.Admin, leagueTransaction: new SqlServerLeagueTransaction(db));
            var ineligible = await fixtures.GenerateAsync(target);
            Assert.False(ineligible.Succeeded);
            Assert.Contains("linked tournament", ineligible.Error);

            await db.LeagueTiers.Where(x => x.Id == data.Free.Id).ExecuteUpdateAsync(
                setters => setters.SetProperty(x => x.RosterLockedAtUtc, DateTimeOffset.UtcNow));
            var locked = await service.AdmitAsync(data.Free.TournamentId, [data.Players[1].Id], "Locked");
            Assert.False(locked.Succeeded);
            Assert.Contains("locked", locked.Error);

            db.Matches.Add(new Match { TournamentId = data.Race.TournamentId, GameId = data.Game.Id,
                PlayerOneId = data.Players[2].Id, PlayerTwoId = data.Players[3].Id, RoundNumber = 1,
                Status = MatchStatus.Scheduled, Type = AlphaMode.Domain.Enums.MatchType.Tournament });
            await db.SaveChangesAsync();
            var generated = await service.AdmitAsync(data.Race.TournamentId, [data.Players[1].Id], "Fixtures already exist");
            Assert.False(generated.Succeeded);
            Assert.Contains("fixtures", generated.Error);
            Assert.Single(await db.LeagueMemberships.ToListAsync());
        });

    [LeagueSqlFact]
    public Task ConcurrentAdmissionsAndOpenRegistrationUseSeasonExclusivity() =>
        WithDatabaseAsync(async (db, options) =>
        {
            var data = await SeedAdmissionAsync(db);
            await using var first = new ApplicationDbContext(options);
            await using var second = new ApplicationDbContext(options);
            var competing = await Task.WhenAll(
                CreateAdmission(first, TestActor.Admin).AdmitAsync(data.Race.TournamentId, [data.Players[0].Id], "First"),
                CreateAdmission(second, TestActor.Admin).AdmitAsync(data.Race.TournamentId, [data.Players[1].Id], "Second"));
            Assert.Single(competing.Where(x => x.Succeeded));
            Assert.Single(competing.Where(x => !x.Succeeded));
            Assert.Equal(1, await db.LeagueMemberships.CountAsync(x => x.LeagueTierId == data.Race.Id));
            Assert.Equal(1, await db.LeagueNotificationOutbox.CountAsync());
            var player = data.Players[2];
            var open = AdmissionRegistration(db, new TestActor(player.UserId));
            var entered = await open.RegisterAsync(new RegisterPlayerForTournamentRequest
            { TournamentId = data.Open.TournamentId, PlayerId = player.Id });
            Assert.True(entered.Succeeded, entered.Error);
            Assert.Equal(LeagueAdmissionSource.OpenRegistration, (await db.LeagueMemberships.SingleAsync(x => x.PlayerId == player.Id)).AdmissionSource);
            var crossTier = await CreateAdmission(db, TestActor.Admin).AdmitAsync(data.Free.TournamentId, [player.Id], "Conflicting allocation");
            Assert.False(crossTier.Succeeded);
            Assert.Contains("season", Assert.Single(crossTier.Value!.Preview.Players).Error);
        });

    [LeagueSqlFact]
    public Task FixturesAndAdmissionSerializeAgainstTheSameSeason()
        => WithDatabaseAsync(async (db, options) =>
        {
            var data = await SeedAdmissionAsync(db);
            var tournamentId = data.Free.TournamentId;
            var tournament = await db.Tournaments.SingleAsync(x => x.Id == tournamentId);
            tournament.Status = TournamentStatus.Upcoming;
            var tier = data.Free;
            tier.Capacity = 2;
            tier.DirectPlaces = 2;
            tier.QualificationPlaces = 0;
            tier.AdmissionMode = LeagueAdmissionMode.AdminManaged;
            tier.RosterLockedAtUtc = DateTimeOffset.UtcNow;
            tier.ReconciledRosterRevision = tier.RosterRevision;
            foreach (var player in data.Players.Take(2))
            {
                var registration = new AlphaMode.Domain.Entities.TournamentRegistration
                {
                    TournamentId = tournamentId, PlayerId = player.Id,
                    Status = TournamentRegistrationStatus.CheckedIn, CheckedInAt = DateTime.UtcNow
                };
                db.TournamentRegistrations.Add(registration);
                db.LeagueMemberships.Add(new LeagueMembership
                {
                    LeagueSeasonId = tier.LeagueSeasonId, LeagueTierId = tier.Id, PlayerId = player.Id,
                    TournamentRegistrationId = registration.Id, State = LeagueMembershipState.Active,
                    EffectiveFromUtc = DateTimeOffset.UtcNow
                });
            }
            await db.SaveChangesAsync();
            await using var fixtureDb = new ApplicationDbContext(options);
            await using var admissionDb = new ApplicationDbContext(options);
            var fixtures = new TournamentFixtureService(fixtureDb, new TournamentStandingsQueryService(fixtureDb),
                actor: TestActor.Admin, leagueTransaction: new SqlServerLeagueTransaction(fixtureDb));
            var generate = fixtures.GenerateAsync(tournamentId);
            var admit = CreateAdmission(admissionDb, TestActor.Admin).AdmitAsync(tournamentId, [data.Players[2].Id], "Concurrent request");
            await Task.WhenAll(generate, admit);
            var fixtureResult = await generate;
            var admissionResult = await admit;
            Assert.True(fixtureResult.Succeeded, fixtureResult.Error);
            if (!admissionResult.Succeeded)
                Assert.Contains("locked", admissionResult.Error);
            Assert.All(await db.Matches.Where(x => x.TournamentId == tournamentId).ToListAsync(), match =>
            {
                Assert.NotEqual(data.Players[2].Id, match.PlayerOneId);
                Assert.NotEqual(data.Players[2].Id, match.PlayerTwoId);
            });
            var after = await CreateAdmission(db, TestActor.Admin).AdmitAsync(tournamentId, [data.Players[3].Id], "After fixture generation");
            Assert.False(after.Succeeded);
            Assert.Contains("locked", after.Error);
        });

    private static LeagueDirectAdmissionService CreateAdmission(ApplicationDbContext db, TestActor actor) =>
        new(db, new LeagueAuthorization(actor, TestAdministrativeGrants.AllFixtureGrants), new SqlServerLeagueTransaction(db), AdmissionRegistration(db, actor), TimeProvider.System);

    private static TournamentPlayerRegistrationService AdmissionRegistration(ApplicationDbContext db, TestActor actor)
    {
        var gate = new SqlServerTournamentRegistrationLock(db);
        var qualification = new QualificationOptions(false);
        return new(db, gate, new QualificationRosterService(db, gate, qualification, TimeProvider.System, actor),
            qualification, TimeProvider.System, actor, new SqlServerLeagueTransaction(db));
    }

    private static async Task<AdmissionData> SeedAdmissionAsync(ApplicationDbContext db)
    {
        var game = TestData.Game("Direct Admission");
        var players = Enumerable.Range(0, 7).Select(i => TestData.Player($"DirectPlayer{i:D2}")).ToArray();
        var inactive = TestData.Player("DirectInactive", false);
        var season = new LeagueSeason { GameId = game.Id, Code = "A", Name = "Admission test season", State = LeagueSeasonState.Active };
        db.AddRange(game, inactive, season);
        db.AddRange(players);

        LeagueTier AddTier(int ordinal, int capacity, LeagueAdmissionMode mode, decimal fee = 0)
        {
            var tournament = TestData.Tournament(game, TournamentStatus.RegistrationOpen);
            tournament.Name = $"Admission League {ordinal}";
            tournament.Slug = $"admission-league-{ordinal}";
            tournament.Format = TournamentFormat.League;
            tournament.EntryFee = fee;
            var tier = NewTier(season.Id, tournament.Id, ordinal);
            tier.AdmissionMode = mode;
            tier.Capacity = capacity;
            tier.DirectPlaces = mode == LeagueAdmissionMode.Hybrid ? 3 : 0;
            tier.QualificationPlaces = mode == LeagueAdmissionMode.Hybrid ? capacity - tier.DirectPlaces : 0;
            tier.ScheduledRosterLockAtUtc = DateTimeOffset.UtcNow.AddHours(12);
            db.AddRange(tournament, tier);
            return tier;
        }

        var data = new AdmissionData(game, players, inactive, AddTier(1, 4, LeagueAdmissionMode.Hybrid),
            AddTier(2, 2, LeagueAdmissionMode.AdminManaged, 25), AddTier(3, 1, LeagueAdmissionMode.AdminManaged),
            AddTier(4, 4, LeagueAdmissionMode.OpenRegistration));
        await db.SaveChangesAsync();
        return data;
    }

    private sealed record AdmissionData(Game Game, Player[] Players, Player Inactive,
        LeagueTier Free, LeagueTier Paid, LeagueTier Race, LeagueTier Open);
}
