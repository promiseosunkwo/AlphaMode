using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Application.TournamentFixtures.Services;
using AlphaMode.Application.TournamentStandings.Services;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Enums;
using AlphaMode.Infastructure.Persistence;
using AlphaMode.Application.Leagues;
using AlphaMode.Application.Payments;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Domain.Identity;
using AlphaMode.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;

namespace AlphaMode.Application.Tests.Leagues;

public sealed partial class LeagueSchemaSqlServerTests
{
    private sealed class ActivationEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "AlphaMode";
        public string ContentRootPath { get; set; } = "";
        public string WebRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    [LeagueSqlFact]
    public Task QualificationActivationRequiresDevelopmentFlagCatalogAndMigrations() => WithDatabaseAsync(async (db, _) =>
    {
        var host = new ActivationEnvironment();
        var values = new Dictionary<string, string?>
        {
            ["LeagueQualificationActivation:Enabled"] = "false",
            ["LeagueQualificationActivation:AllowedCatalog"] = db.Database.GetDbConnection().Database
        };
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var gate = new DevelopmentLeagueQualificationActivationGate(host, config, db);
        Assert.Contains("disabled", await gate.GetBlockAsync(default));
        config["LeagueQualificationActivation:Enabled"] = "true";
        host.EnvironmentName = "Production";
        Assert.Contains("Development", await gate.GetBlockAsync(default));
        host.EnvironmentName = "Development";
        config["LeagueQualificationActivation:AllowedCatalog"] = "DifferentDisposableCatalog";
        Assert.Contains("exact", await gate.GetBlockAsync(default));
        config["LeagueQualificationActivation:AllowedCatalog"] = db.Database.GetDbConnection().Database;
        Assert.Contains("pending migrations", await gate.GetBlockAsync(default));
    });

    [LeagueSqlFact]
    public Task AdministrativeGrantRevocationIsEffectiveOnNextServiceCall() => WithDatabaseAsync(async (db, _) =>
    {
        var manager = new TestActor("fixture-grant-manager", true);
        var target = new ApplicationUser { UserName = "fixture-finance-admin" };
        var role = new IdentityRole("Admin") { NormalizedName = "ADMIN" };
        db.AddRange(target, role);
        db.UserRoles.Add(new() { UserId = target.Id, RoleId = role.Id });
        await db.SaveChangesAsync();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AdministrativeGrants:Managers:0"] = "fixture-grant-manager"
        }).Build();
        var grants = new AdministrativeGrantManagementService(db, manager, config);
        var verify = DatabaseAdministrativeGrantReader.Financial(ManualPaymentPermission.VerifyAccounts);
        var authorization = new ManualPaymentAuthorization(new TestActor(target.Id, true), new DatabaseAdministrativeGrantReader(db));
        Assert.Null(await authorization.GetAuthorizedActorIdAsync(ManualPaymentPermission.VerifyAccounts));
        Assert.False((await grants.SetAsync("fixture-grant-manager", verify, true, "Self-grant")).Succeeded);
        var assignment = await grants.SetAsync(target.Id, verify, true, "Independent bank verification");
        Assert.True(assignment.Succeeded, assignment.Error);
        Assert.Equal(target.Id, await authorization.GetAuthorizedActorIdAsync(ManualPaymentPermission.VerifyAccounts));
        Assert.Equal(target.Id, await authorization.GetAuthorizedActorIdAsync(ManualPaymentPermission.ApprovePaidLeagueTransfers));
        Assert.Equal(target.Id, await authorization.GetAuthorizedActorIdAsync(ManualPaymentPermission.ReconcileReceipts));
        Assert.True((await grants.SetAsync(target.Id, verify, false, "Access no longer required")).Succeeded);
        Assert.Null(await authorization.GetAuthorizedActorIdAsync(ManualPaymentPermission.VerifyAccounts));
        Assert.Single(await db.AuditLogs.Where(x => x.Action == "AdministrativeGrantAssigned").ToListAsync());
        Assert.Single(await db.AuditLogs.Where(x => x.Action == "AdministrativeGrantRevoked").ToListAsync());
    });
    [LeagueSqlFact]
    public Task MigratedQualificationSeasonUsesActivationThroughFixtures() => VerifyActivatedQualificationThroughFixturesAsync(false);

    [LeagueSqlFact]
    public Task ContestedCutoffsAndReplacementPlayoffUseActivatedRosterThroughFixtures() => VerifyActivatedQualificationThroughFixturesAsync(true);

    private Task VerifyActivatedQualificationThroughFixturesAsync(bool contested) => WithDatabaseAsync(async (db, _) =>
    {
        var seed = await SeedQualificationSourceAsync(db, true, contested ? 6 : null);
        if (contested)
        {
            var table = await db.TournamentStandings.Where(x => x.TournamentId == seed.SourceId)
                .OrderBy(x => x.Id).ToArrayAsync();
            for (var i = 0; i < table.Length; i++) table[i].Points = 9 - i / 2 * 3;
            await db.SaveChangesAsync();
        }
        var legacy = await db.LeagueSeasons.SingleAsync(x => x.Id == seed.SeasonId);
        var transactions = new SqlServerLeagueTransaction(db);
        var traditional = new SqlServerTournamentRegistrationLock(db);
        var options = new QualificationOptions(false);
        var tournamentService = new TournamentService(db, options, traditional, TestActor.Admin);
        var qualification = Qualification(db);
        var grants = new LeagueAuthorization(TestActor.Admin, TestAdministrativeGrants.AllFixtureGrants);
        var setting = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["LeagueQualificationActivation:Enabled"] = "true",
            ["LeagueQualificationActivation:AllowedCatalog"] = db.Database.GetDbConnection().Database
        }).Build();
        var gate = new DevelopmentLeagueQualificationActivationGate(new ActivationEnvironment(), setting, db);
        var service = new LeagueSeasonManagementService(db, transactions, grants, tournamentService, TimeProvider.System, gate, qualification);
        var dates = SeasonTournament(legacy.GameId, "Activation acceptance Tier 1");
        dates.RegistrationOpenDate = DateTime.UtcNow.AddHours(-1);
        dates.RegistrationDeadline = DateTime.UtcNow.AddDays(6);
        var tierOne = Tier(dates) with { Capacity = 2, QualificationPlaces = 2, Mode = LeagueAdmissionMode.QualificationBased };
        var tierTwo = Tier(SeasonTournament(legacy.GameId, "Activation acceptance Tier 2"));
        var draft = await service.SaveDraftAsync(null, new(legacy.GameId, "ACT-A", "Activation acceptance", tierOne, tierTwo));
        Assert.True(draft.Succeeded, draft.Error);
        var setup = (await service.GetAsync(draft.Value)).Value!;
        var destination = setup.Tiers[0];
        Assert.False((await service.ActivateAsync(draft.Value)).Succeeded);
        Assert.False((await qualification.ConfigureAsync(new(draft.Value, destination.TierId, destination.TournamentId, 1, 2, 0))).Succeeded);
        var rule = await qualification.ConfigureAsync(new(draft.Value, destination.TierId, seed.SourceId, contested ? 2 : 1, contested ? 3 : 2, 0));
        Assert.True(rule.Succeeded, rule.Error);
        var activated = await service.ActivateAsync(draft.Value);
        Assert.True(activated.Succeeded, activated.Error);
        var lifecycle = new TournamentLifecycleService(db, new TournamentReadinessService(db), options, traditional, TestActor.Admin, transactions);
        Assert.True((await lifecycle.PublishAsync(destination.TournamentId)).Succeeded);
        var captured = await qualification.CaptureAsync(new(draft.Value, destination.TierId, 1, Guid.NewGuid()));
        Assert.True(captured.Succeeded, captured.Error);
        async Task ResolveAsync(Guid dispute)
        {
            var created = await CreatePlayoffAsync(qualification, db, new(dispute, Guid.NewGuid()));
            Assert.True(created.Succeeded, created.Error);
            var round = await db.LeagueQualificationPlayoffRounds.SingleAsync(x => x.Id == created.Value);
            var fixtures = await db.Matches.AsNoTracking().Where(x => x.TournamentId == round.TournamentId).ToArrayAsync();
            foreach (var fixture in fixtures)
            {
                var homeWins = fixture.PlayerOneId!.Value.CompareTo(fixture.PlayerTwoId!.Value) < 0;
                var score = await qualification.RecordPlayoffScoreAsync(new(round.Id, fixture.Id, homeWins ? 1 : 0, homeWins ? 0 : 1,
                    false, null, null), PlayoffProcessor(db));
                Assert.True(score.Succeeded, score.Error);
            }
            Assert.True((await qualification.FinalizePlayoffAsync(round.Id)).Succeeded);
        }

        async Task RespondAsync(Guid invitationId, bool accept)
        {
            var owner = await (from invitation in db.TournamentInvitations
                join seat in db.LeagueSeatReservations on invitation.LeagueSeatReservationId equals seat.Id
                join player in db.Players on seat.PlayerId equals player.Id
                where invitation.Id == invitationId select player.UserId).SingleAsync();
            var actor = new TestActor(owner);
            var response = await qualification.RespondAsync(invitationId, accept, actor, AdmissionRegistration(db, actor));
            Assert.True(response.Succeeded, response.Error);
        }

        var disputes = await db.LeagueQualificationDisputes.Where(x => x.LeagueQualificationRunId == captured.Value).ToArrayAsync();
        Assert.Equal(contested ? 2 : 1, disputes.Length);
        foreach (var dispute in disputes) await ResolveAsync(dispute.Id);
        if (contested)
        {
            // Make both losing boundary entrants unavailable, leaving a tied replacement pool.
            var scopeIds = disputes.Select(x => x.Id).ToArray();
            var losing = await (from entrant in db.LeagueQualificationPlayoffEntrants
                join round in db.LeagueQualificationPlayoffRounds on entrant.PlayoffRoundId equals round.Id
                where scopeIds.Contains(round.DisputeId) && entrant.AwardedQualificationRank == null && entrant.QualifiedAtRank == null
                select entrant.PlayerId).ToArrayAsync();
            foreach (var player in await db.Players.Where(x => losing.Contains(x.Id)).ToListAsync()) player.IsActive = false;
            await db.SaveChangesAsync();
        }
        for (var i = 0; i < 2; i++)
        {
            var offer = await qualification.IssueNextAsync(captured.Value, Guid.NewGuid(), false);
            Assert.True(offer.Succeeded, offer.Error);
            await RespondAsync(offer.Value, !contested || i != 0);
        }
        if (contested)
        {
            var operation = Guid.NewGuid();
            Assert.False((await qualification.IssueNextAsync(captured.Value, operation, true)).Succeeded);
            var vacancy = await db.LeagueQualificationDisputes.SingleAsync(x => x.LeagueQualificationRunId == captured.Value &&
                x.VacancyReservationId != null);
            await ResolveAsync(vacancy.Id);
            var replacement = await qualification.IssueNextAsync(captured.Value, operation, true);
            Assert.True(replacement.Succeeded, replacement.Error);
            await RespondAsync(replacement.Value, true);
        }

        // Bring the isolated fixture's scheduled timestamps into the real lifecycle clock's check-in window.
        var tournament = await db.Tournaments.SingleAsync(x => x.Id == destination.TournamentId);
        tournament.RegistrationDeadline = DateTime.UtcNow.AddMinutes(-5);
        tournament.StartDate = DateTime.UtcNow.AddMinutes(15);
        await db.SaveChangesAsync();
        Assert.Equal(TournamentStatus.Upcoming, (await lifecycle.SynchroniseStatusAsync(tournament.Id)).Value);
        var registrations = await db.TournamentRegistrations.AsNoTracking().Where(x => x.TournamentId == tournament.Id).ToArrayAsync();
        Assert.Equal(2, registrations.Length);
        foreach (var entry in registrations)
        {
            var owner = await db.Players.Where(x => x.Id == entry.PlayerId).Select(x => x.UserId).SingleAsync();
            var checkIn = await AdmissionRegistration(db, new TestActor(owner)).PlayerCheckInAsync(entry.Id, owner);
            Assert.True(checkIn.Succeeded, checkIn.Error);
        }
        var active = (await service.GetAsync(draft.Value)).Value!;
        var locked = await service.LockAsync(draft.Value, destination.TierId, active.Tiers[0].Revision);
        Assert.True(locked.Succeeded, locked.Error);
        var generator = new TournamentFixtureService(db, new TournamentStandingsQueryService(db), actor: TestActor.Admin,
            leagueTransaction: transactions);
        var generated = await generator.GenerateAsync(destination.TournamentId);
        Assert.True(generated.Succeeded, generated.Error);
        Assert.Single(await db.Matches.Where(x => x.TournamentId == destination.TournamentId).ToListAsync());
    }, useMigrations: true);
}
