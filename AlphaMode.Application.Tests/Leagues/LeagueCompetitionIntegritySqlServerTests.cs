using AlphaMode.Application.FootballRankings.Services;
using AlphaMode.Application.TournamentMatches.Requests;
using AlphaMode.Application.TournamentMatches.Services;
using AlphaMode.Application.Leagues;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Application.Tests.Tournaments;
using AlphaMode.Application.TournamentFixtures.Services;
using AlphaMode.Application.TournamentStandings.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Services;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Tests.Leagues;

public sealed partial class LeagueSchemaSqlServerTests
{
    [LeagueSqlFact]
    public Task RecoveryPreservesFixtureHistoryAndRequiresFreshApprovalAndLock() => WithDatabaseAsync(async (db, _) =>
    {
        var seeded = await SeedIneligibleFixtureAsync(db);
        var service = Integrity(db, TestActor.Admin);
        var report = (await service.GetAsync(seeded.SeasonId, seeded.TierId)).Value!;
        Assert.Equal(TournamentStatus.Upcoming, report.TournamentStatus);
        Assert.Equal("Player suspended", Assert.Single(report.Issues).Reason);
        Assert.Null(report.RecoveryBlock);
        var request = Request(seeded, report);
        Assert.False((await Integrity(db, new TestActor("player")).RecoverAsync(request)).Succeeded);
        Assert.False((await service.RecoverAsync(request with { Confirmed = false })).Succeeded);
        var before = await db.Matches.Where(x => x.TournamentId == seeded.TournamentId).Select(x => x.Id).ToArrayAsync();
        var recovered = await service.RecoverAsync(request);
        Assert.True(recovered.Succeeded, recovered.Error);
        Assert.False((await service.RecoverAsync(request)).Succeeded);
        Assert.Equal(before.Order(), (await db.Matches.Where(x => x.Status == MatchStatus.Cancelled)
            .Select(x => x.Id).ToArrayAsync()).Order());
        var standings = new AlphaModeStandingService(db);
        var matchService = new TournamentMatchService(db, new MatchResultProcessor(db, standings),
            new ApplicationTransaction(db), standings, new FootballRatingService(db), actor: TestActor.Admin);
        var staleResult = await matchService.SubmitResultAsync(new SubmitMatchResultRequest
        {
            MatchId = before[0], PlayerOneScore = 1, PlayerTwoScore = 0
        });
        Assert.False(staleResult.Succeeded);
        Assert.Contains("superseded", staleResult.Error);
        Assert.Empty(await db.MatchScores.ToListAsync());
        var tier = await db.LeagueTiers.SingleAsync(x => x.Id == seeded.TierId);
        Assert.Null(tier.RosterLockedAtUtc);
        Assert.Null(tier.ReconciledRosterRevision);
        Assert.Equal(seeded.Revision + 1, tier.RosterRevision);
        Assert.Equal(LeagueMembershipState.Ended, (await db.LeagueMemberships
            .SingleAsync(x => x.LeagueTierId == tier.Id && x.PlayerId == seeded.PlayerId)).State);
        Assert.Equal(TournamentRegistrationStatus.Disqualified, (await db.TournamentRegistrations
            .SingleAsync(x => x.TournamentId == seeded.TournamentId && x.PlayerId == seeded.PlayerId)).Status);
        Assert.False((await db.Players.FindAsync(seeded.PlayerId))!.IsActive);
        Assert.True(await db.AuditLogs.AnyAsync(x => x.Action == "LeagueFixturesSuperseded" && x.UserId == "test-admin"));
        var fixtures = IntegrityFixtures(db);
        Assert.False((await fixtures.GenerateAsync(seeded.TournamentId)).Succeeded);
        var manager = SeasonManagement(db, TestActor.Admin);
        Assert.False((await manager.LockAsync(seeded.SeasonId, seeded.TierId, tier.RosterRevision)).Succeeded);
        Assert.True((await manager.ApproveUnderfilledAsync(seeded.SeasonId, seeded.TierId, tier.RosterRevision, "Revised roster reviewed")).Succeeded);
        Assert.True((await manager.LockAsync(seeded.SeasonId, seeded.TierId, tier.RosterRevision)).Succeeded);
        var regenerated = await fixtures.GenerateAsync(seeded.TournamentId);
        Assert.True(regenerated.Succeeded, regenerated.Error);
        var active = Assert.Single(await db.Matches.Where(x => x.TournamentId == seeded.TournamentId && x.Status != MatchStatus.Cancelled).ToListAsync());
        Assert.DoesNotContain(active.Id, before);
        Assert.NotEqual(seeded.PlayerId, active.PlayerOneId);
        Assert.NotEqual(seeded.PlayerId, active.PlayerTwoId);
        Assert.Equal(before.Length, (await service.GetAsync(seeded.SeasonId, seeded.TierId)).Value!.CancelledFixtures.Count);
        Assert.Equal(2, (await new TournamentStandingsQueryService(db).GetAsync(seeded.TournamentId)).Value!.Standings.Count);
    });

    [LeagueSqlFact]
    public Task RecoveryRejectsStartedMatchesAndPersistedResults() => WithDatabaseAsync(async (db, _) =>
    {
        var seeded = await SeedIneligibleFixtureAsync(db);
        var service = Integrity(db, TestActor.Admin);
        var input = Request(seeded, (await service.GetAsync(seeded.SeasonId, seeded.TierId)).Value!);
        var match = await db.Matches.FirstAsync(x => x.TournamentId == seeded.TournamentId);
        match.Status = MatchStatus.Live;
        await db.SaveChangesAsync();
        Assert.Contains("started", (await service.RecoverAsync(input)).Error);
        match = await db.Matches.SingleAsync(x => x.Id == match.Id);
        match.Status = MatchStatus.Pending;
        db.MatchScores.Add(new MatchScore { MatchId = match.Id, PlayerOneScore = 1, PlayerTwoScore = 0 });
        await db.SaveChangesAsync();
        Assert.Contains("Scores", (await service.RecoverAsync(input)).Error);
        Assert.Equal(2, await db.AuditLogs.CountAsync(x => x.Action == "LeagueFixtureRecoveryBlocked"));
        Assert.Equal(1, await db.MatchScores.CountAsync());
        Assert.False(await db.Matches.AnyAsync(x => x.Status == MatchStatus.Cancelled));
    });

    [LeagueSqlFact]
    public Task RecoveryRevalidatesEligibilityChangedByConcurrentDatabaseTransaction() => WithDatabaseAsync(async (db, options) =>
    {
        var seeded = await SeedIneligibleFixtureAsync(db);
        var service = Integrity(db, TestActor.Admin);
        var input = Request(seeded, (await service.GetAsync(seeded.SeasonId, seeded.TierId)).Value!);
        await using var eligibilityDb = new ApplicationDbContext(options);
        await using var change = await eligibilityDb.Database.BeginTransactionAsync();
        await eligibilityDb.Players.Where(x => x.Id == seeded.PlayerId)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.IsActive, true));
        var recovery = service.RecoverAsync(input);
        await change.CommitAsync();
        var result = await recovery;
        Assert.False(result.Succeeded);
        Assert.Contains("eligibility changed", result.Error);
        Assert.False(await db.Matches.AnyAsync(x => x.Status == MatchStatus.Cancelled));
    });

    [LeagueSeasonBrowserFact]
    public Task AdminBrowserRecoversLeagueFixturesAfterSuspension() => WithDatabaseAsync(async (db, _) =>
    {
        var seeded = await SeedIneligibleFixtureAsync(db);
        await AdminRoutesHttpTests.VerifyPagingBrowserAsync(db, db.Database.GetConnectionString()!,
            Environment.GetEnvironmentVariable("ALPHAMODE_LEAGUE_SEASON_TEST_BROWSER")!, leagueRecoverySeason: seeded.SeasonId);
        Assert.Equal(3, await db.Matches.CountAsync(x => x.Status == MatchStatus.Cancelled));
        Assert.Equal(1, await db.Matches.CountAsync(x => x.Status == MatchStatus.Pending));
    }, useMigrations: true);

    private static LeagueCompetitionIntegrityService Integrity(ApplicationDbContext db, TestActor actor) =>
        new(db, new SqlServerLeagueTransaction(db), new LeagueAuthorization(actor, TestAdministrativeGrants.AllFixtureGrants), TimeProvider.System);

    private static TournamentFixtureService IntegrityFixtures(ApplicationDbContext db) =>
        new(db, new TournamentStandingsQueryService(db), actor: TestActor.Admin,
            leagueTransaction: new SqlServerLeagueTransaction(db));

    private static LeagueRecoveryRequest Request(RecoverySeed seeded, LeagueIntegrityReport report) =>
        new(seeded.SeasonId, seeded.TierId, seeded.Revision, true, "Confirmed post-fixture suspension",
            report.Issues.Select(x => x.PlayerId).ToArray(), report.AffectedFixtures.Select(x => x.Id).ToArray());

    private static async Task<RecoverySeed> SeedIneligibleFixtureAsync(ApplicationDbContext db)
    {
        var (season, tier, _, registrations) = await SeedRosterAsync(db);
        var manager = SeasonManagement(db, TestActor.Admin);
        Assert.True((await manager.ApproveUnderfilledAsync(season.Id, tier.Id, 0, "Three eligible players")).Succeeded);
        Assert.True((await manager.LockAsync(season.Id, tier.Id, 0)).Succeeded);
        var generated = await IntegrityFixtures(db).GenerateAsync(tier.TournamentId);
        Assert.True(generated.Succeeded, generated.Error);
        var playerId = registrations[^1].PlayerId;
        await db.Players.Where(x => x.Id == playerId).ExecuteUpdateAsync(x => x.SetProperty(p => p.IsActive, false));
        return new(season.Id, tier.Id, tier.TournamentId, playerId, 0);
    }

    private sealed record RecoverySeed(Guid SeasonId, Guid TierId, Guid TournamentId, Guid PlayerId, int Revision);
}
