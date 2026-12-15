using AlphaMode.Application.Payments;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Application.Tests.Support;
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
    public Task ReconciliationProtectsBalancesAndReportsCurrencyTotals() => WithDatabaseAsync(async (db, options) =>
    {
        var game = TestData.Game("Reconciliation fixtures");
        var player = TestData.Player("ReconPlayer");
        var other = TestData.Player("ReconOther");
        var primary = PaidCup(game, "recon-primary");
        var alternate = PaidCup(game, "recon-replacement");
        var usd = PaidCup(game, "recon-usd");
        db.AddRange(game, player, other, primary, alternate, usd);
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, [primary.Id, alternate.Id, usd.Id]);
        var clock = new CheckoutClock(DateTimeOffset.UtcNow);
        var claim = await ReconciliationCreditAsync(db, player, primary.Id, clock);
        var candidate = await ReconciliationCreditAsync(db, other, alternate.Id, clock);
        await ReconciliationCreditAsync(db, player, usd.Id, clock, "USD");

        var admin = Reconciliation(db, TestActor.Admin, clock);
        var denied = Reconciliation(db, new TestActor(player.UserId), clock);
        Assert.False((await denied.ListAsync(null, 1, 10)).Succeeded);
        Assert.False((await denied.GetAsync(claim.Id)).Succeeded);
        Assert.False((await denied.TotalsAsync()).Succeeded);
        Assert.False((await denied.DecideAsync(claim.Id, ManualPaymentReconciliationAction.OpenCase, "Denied")).Succeeded);

        var rows = await admin.ListAsync(ManualPaymentReconciliationState.Open, 1, 10);
        Assert.True(rows.Succeeded, rows.Error);
        Assert.Equal(3, rows.Value!.TotalCount);
        Assert.All(rows.Value.Items, x => Assert.Null(x.CaseId));

        await OpenAndMarkAsync(admin, claim.Id);
        var initial = (await admin.GetAsync(claim.Id)).Value!;
        var refund = new RecordedBankRefund("000102", null, "external-refund", 10m, "NGN",
            clock.Now.AddSeconds(-1), true, "0098765432");
        Assert.False((await admin.DecideAsync(claim.Id, ManualPaymentReconciliationAction.RecordRefund, "Too much",
            initial.Version, refund with { Amount = 26m })).Succeeded);
        Assert.False((await admin.DecideAsync(claim.Id, ManualPaymentReconciliationAction.RecordRefund, "Wrong currency",
            initial.Version, refund with { Currency = "USD" })).Succeeded);
        Assert.False((await admin.DecideAsync(claim.Id, ManualPaymentReconciliationAction.RecordRefund, "Unconfirmed",
            initial.Version, refund with { IndependentlyConfirmed = false })).Succeeded);
        var partial = await admin.DecideAsync(claim.Id, ManualPaymentReconciliationAction.RecordRefund, "Independent bank debit", initial.Version, refund);
        Assert.True(partial.Succeeded, partial.Error);
        var updated = (await admin.GetAsync(claim.Id)).Value!;
        Assert.Equal(15m, updated.Remaining);
        Assert.Equal(10m, updated.Refunded);
        Assert.Equal(ManualPaymentReconciliationState.PartiallyRefunded, updated.Credit.State);
        Assert.Equal(new ReconciliationCurrencyTotals("NGN", 50m, 0m, 40m, 10m, 15m, SettlementProvenance.IndependentlyVerifiedBank),
            (await admin.TotalsAsync()).Value!.Single(x => x.Currency == "NGN"));
        Assert.False((await admin.DecideAsync(claim.Id, ManualPaymentReconciliationAction.ResolveByRegistration,
            "Prior refund blocks registration", updated.Version)).Succeeded);

        await using var one = new ApplicationDbContext(options);
        await using var two = new ApplicationDbContext(options);
        var attempts = await Task.WhenAll(
            Reconciliation(one, new TestActor("refund-admin-a", true), clock).DecideAsync(claim.Id,
                ManualPaymentReconciliationAction.RecordRefund, "Independent debit", updated.Version, refund with { TransactionReference = "COMPETING-DEBIT-A", Amount = 15m }),
            Reconciliation(two, new TestActor("refund-admin-b", true), clock).DecideAsync(claim.Id,
                ManualPaymentReconciliationAction.RecordRefund, "Independent debit", updated.Version, refund with { TransactionReference = "COMPETING-DEBIT-B", Amount = 15m }));
        Assert.Single(attempts.Where(x => x.Succeeded));
        var closed = (await admin.GetAsync(claim.Id)).Value!;
        Assert.Equal(ManualPaymentReconciliationState.Refunded, closed.Credit.State);
        Assert.Equal(0m, closed.Remaining);
        Assert.False((await admin.DecideAsync(claim.Id, ManualPaymentReconciliationAction.ResolveByRegistration,
            "Refunded credit is closed", closed.Version)).Succeeded);

        await OpenAndMarkAsync(admin, candidate.Id);
        var alternative = (await admin.GetAsync(candidate.Id)).Value!;
        Assert.False((await admin.DecideAsync(candidate.Id, ManualPaymentReconciliationAction.RecordRefund, "Duplicate debit",
            alternative.Version, refund)).Succeeded);
        var resolved = await admin.DecideAsync(candidate.Id, ManualPaymentReconciliationAction.ResolveByRegistration,
            "A valid seat is available", alternative.Version);
        Assert.True(resolved.Succeeded, resolved.Error);
        var resolution = (await admin.GetAsync(candidate.Id)).Value!;
        Assert.Equal(ManualPaymentReconciliationState.ResolvedByRegistration, resolution.Credit.State);
        Assert.False((await admin.DecideAsync(candidate.Id, ManualPaymentReconciliationAction.RecordRefund,
            "Registration is active", resolution.Version, refund with { TransactionReference = "UNUSED-DEBIT" })).Succeeded);
        Assert.Single(await db.TournamentRegistrations.ToListAsync());
        Assert.Equal(3, await db.Payments.CountAsync());
        Assert.Equal(2, await db.ManualPaymentReconciliationEvents.CountAsync(x => x.Action == ManualPaymentReconciliationAction.RecordRefund));
        Assert.Equal(7, await db.LeagueNotificationOutbox.CountAsync(x => x.NotificationKind == "ManualPaymentReconciliation"));
        Assert.Equal(25m, (await new PaymentService(db, TestActor.Admin).GetSummaryAsync()).Value!.CompletedRevenue);

        var totals = await admin.TotalsAsync();
        Assert.True(totals.Succeeded, totals.Error);
        Assert.Equal(new ReconciliationCurrencyTotals("NGN", 50m, 25m, 0m, 25m, 0m, SettlementProvenance.IndependentlyVerifiedBank), totals.Value!.Single(x => x.Currency == "NGN"));
        Assert.Equal(new ReconciliationCurrencyTotals("USD", 25m, 0m, 25m, 0m, 0m, SettlementProvenance.IndependentlyVerifiedBank), totals.Value!.Single(x => x.Currency == "USD"));
    });

    [LeagueSqlFact]
    public Task ReconciliationRollbackAndConcurrentRegistrationVersusRefundStayAtomic() => WithDatabaseAsync(async (db, options) =>
    {
        var game = TestData.Game("Recon concurrency");
        var player = TestData.Player("ReconRacePlayer");
        var cup = PaidCup(game, "recon-race");
        db.AddRange(game, player, cup);
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, [cup.Id]);
        var clock = new CheckoutClock(DateTimeOffset.UtcNow);
        var claim = await ReconciliationCreditAsync(db, player, cup.Id, clock);
        var admin = Reconciliation(db, TestActor.Admin, clock);
        await OpenAndMarkAsync(admin, claim.Id);
        var version = (await admin.GetAsync(claim.Id)).Value!.Version;
        var before = await db.Notifications.CountAsync();
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE Notifications WITH NOCHECK ADD CONSTRAINT CK_ReconciliationFixtureReject CHECK (1 = 0)");
        var refund = new RecordedBankRefund("000102", null, "race-debit", 25m, "NGN", clock.Now.AddSeconds(-1), true, "0098765432");
        Assert.False((await admin.DecideAsync(claim.Id, ManualPaymentReconciliationAction.RecordRefund, "Bank debit", version, refund)).Succeeded);
        Assert.Equal(2, await db.ManualPaymentReconciliationEvents.CountAsync());
        Assert.Equal(before, await db.Notifications.CountAsync());
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE Notifications DROP CONSTRAINT CK_ReconciliationFixtureReject");

        await using var first = new ApplicationDbContext(options);
        await using var second = new ApplicationDbContext(options);
        var race = await Task.WhenAll(
            Reconciliation(first, TestActor.Admin, clock).DecideAsync(claim.Id, ManualPaymentReconciliationAction.RecordRefund,
                "Bank debit", version, refund),
            Reconciliation(second, new TestActor("other-admin", true), clock).DecideAsync(claim.Id,
                ManualPaymentReconciliationAction.ResolveByRegistration, "Eligible seat", version));
        Assert.Single(race.Where(x => x.Succeeded));
        Assert.Equal(race[0].Succeeded ? 0 : 1, await db.TournamentRegistrations.CountAsync());
        Assert.Equal(race[0].Succeeded ? 1 : 0, await db.ManualPaymentReconciliationEvents.CountAsync(x => x.RefundAmount != null));
        Assert.Equal(before + 1, await db.Notifications.CountAsync());
    });

    [LeagueSqlFact]
    public Task ReconciliationAllocatesANewEligibleLeagueSeatAndRejectsGeneratedFixtures() => WithDatabaseAsync(async (db, _) =>
    {
        var data = await SeedAdmissionAsync(db);
        var secondTournament = await db.Tournaments.SingleAsync(x => x.Id == data.Race.TournamentId);
        secondTournament.EntryFee = 25;
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, [data.Paid.TournamentId, data.Race.TournamentId]);
        var actor = TestActor.Admin;
        var admitted = await CreateAdmission(db, actor).AdmitAsync(data.Paid.TournamentId, [data.Players[0].Id], "Paid selection");
        Assert.True(admitted.Succeeded, admitted.Error);
        var secondAdmission = await CreateAdmission(db, actor).AdmitAsync(data.Race.TournamentId, [data.Players[1].Id], "Other paid selection");
        Assert.True(secondAdmission.Succeeded, secondAdmission.Error);

        var clock = new CheckoutClock(DateTimeOffset.UtcNow);
        var claim = await ReconciliationCreditAsync(db, data.Players[0], data.Paid.TournamentId, clock);
        var fixtureClaim = await ReconciliationCreditAsync(db, data.Players[1], data.Race.TournamentId, clock);
        var admin = Reconciliation(db, actor, clock);
        await OpenAndMarkAsync(admin, claim.Id);
        await OpenAndMarkAsync(admin, fixtureClaim.Id);
        var match = TestData.Match(data.Game, data.Players[2], data.Players[3], secondTournament);
        db.Entry(match).State = EntityState.Added;
        db.Entry(match.Score!).State = EntityState.Added;
        await db.SaveChangesAsync();

        var denied = await admin.DecideAsync(fixtureClaim.Id, ManualPaymentReconciliationAction.ResolveByRegistration,
            "Existing fixture", (await admin.GetAsync(fixtureClaim.Id)).Value!.Version);
        Assert.False(denied.Succeeded);
        Assert.Contains("fixtures", denied.Error);
        var allowed = await admin.DecideAsync(claim.Id, ManualPaymentReconciliationAction.ResolveByRegistration,
            "Fresh eligible league place", (await admin.GetAsync(claim.Id)).Value!.Version);
        Assert.True(allowed.Succeeded, allowed.Error);
        var members = await db.LeagueMemberships.Where(x => x.PlayerId == data.Players[0].Id).ToListAsync();
        Assert.Equal(2, members.Count);
        Assert.Single(members.Where(x => x.State == LeagueMembershipState.Ended));
        var active = Assert.Single(members.Where(x => x.State == LeagueMembershipState.Active));
        Assert.NotNull(active.TournamentRegistrationId);
        Assert.Equal(LeagueAdmissionSource.DirectSelection, active.AdmissionSource);
        Assert.Single(await db.TournamentRegistrations.ToListAsync());
        clock.Now = clock.Now.AddDays(3);
        await Expiry(db, clock).RunAsync(100);
        Assert.Equal(LeagueMembershipState.Active, (await db.LeagueMemberships.AsNoTracking().SingleAsync(x => x.Id == active.Id)).State);
        Assert.Equal(TournamentRegistrationStatus.Registered, (await db.TournamentRegistrations.SingleAsync()).Status);
    });

    [ReconciliationBrowserFact]
    public Task AdminBrowserRecordsRefundsAndPlayerSeesFinancialOutcome() => WithDatabaseAsync(async (db, _) =>
    {
        var game = TestData.Game("Recon Browser");
        var cup = PaidCup(game, "reconciliation-browser");
        db.AddRange(game, cup);
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, [cup.Id]);
        var clock = new CheckoutClock(DateTimeOffset.UtcNow.AddMinutes(-20));
        Guid claimId = default;
        await AdminRoutesHttpTests.VerifyPagingBrowserAsync(db, db.Database.GetConnectionString()!,
            Environment.GetEnvironmentVariable("ALPHAMODE_RECONCILIATION_TEST_BROWSER")!, verifyReconciliation: true,
            prepareCheckoutPlayer: async email =>
            {
                var user = await db.Users.SingleAsync(x => x.Email == email);
                var player = new Player { UserId = user.Id, GamerTag = "RefundBrowserPlayer", IsActive = true };
                db.Players.Add(player);
                await db.SaveChangesAsync();
                claimId = (await ReconciliationCreditAsync(db, player, cup.Id, clock)).Id;
            });
        var details = (await Reconciliation(db, TestActor.Admin, TimeProvider.System).GetAsync(claimId)).Value!;
        Assert.Equal(25m, details.Refunded);
        Assert.Equal(0m, details.Remaining);
        Assert.Equal(ManualPaymentReconciliationState.Refunded, details.Credit.State);
        Assert.Empty(await db.TournamentRegistrations.ToListAsync());
    }, useMigrations: true);

    private sealed class ReconciliationBrowserFactAttribute : FactAttribute
    {
        public ReconciliationBrowserFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ServerVariable)) ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ALPHAMODE_RECONCILIATION_TEST_BROWSER")))
                Skip = "Requires approved disposable SQL Server and authenticated Edge test infrastructure.";
        }
    }

    private static ManualReconciliationService Reconciliation(ApplicationDbContext db, TestActor actor, TimeProvider clock) =>
        new(db, new ManualPaymentAuthorization(actor, TestAdministrativeGrants.AllFixtureGrants), new SqlServerTournamentRegistrationLock(db),
            new SqlServerLeagueTransaction(db), AdmissionRegistration(db, actor), clock);

    private static async Task<BankReceiptClaim> ReconciliationCreditAsync(ApplicationDbContext db, Player player, Guid tournament,
        CheckoutClock clock, string currency = "NGN")
    {
        var request = await SubmitVerificationFixtureAsync(db, player, tournament, clock);
        var decision = await Verification(db, TestActor.Admin, clock).DecideAsync(request, ManualPaymentDecisionKind.Approve,
            "Bank statement confirmed", Settlement(clock, "RECON-CREDIT-" + request) with
            {
                Currency = currency,
                PostedAt = clock.Now.AddMinutes(-3)
            });
        Assert.True(decision.Succeeded, decision.Error);
        Assert.Equal(ManualPaymentFulfilmentStatus.ReconciliationRequired, decision.Value!.Fulfilment);
        return await db.BankReceiptClaims.SingleAsync(x => x.ManualPaymentRequestId == request);
    }

    private static async Task OpenAndMarkAsync(ManualReconciliationService admin, Guid claim)
    {
        var open = await admin.DecideAsync(claim, ManualPaymentReconciliationAction.OpenCase, "Review verified credit");
        Assert.True(open.Succeeded, open.Error);
        var details = (await admin.GetAsync(claim)).Value!;
        var mark = await admin.DecideAsync(claim, ManualPaymentReconciliationAction.MarkRefundRequired,
            "Refund required", details.Version);
        Assert.True(mark.Succeeded, mark.Error);
    }
}
