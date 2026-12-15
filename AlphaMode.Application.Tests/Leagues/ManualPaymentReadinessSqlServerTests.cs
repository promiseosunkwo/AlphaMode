using AlphaMode.Application.Payments;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Application.Tests.Support;
using AlphaMode.BackgroundServices;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infastructure.Persistence;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace AlphaMode.Application.Tests.Leagues;

public sealed partial class LeagueSchemaSqlServerTests
{
    [LeagueSqlFact]
    public Task UnsubmittedLateCreditsReconcileAndPlayerViewsReflectRefunds() => WithDatabaseAsync(async (db, _) =>
    {
        var game = TestData.Game("Late Credit");
        var first = TestData.Player("LateCreditFirst");
        var other = TestData.Player("LateCreditOther");
        var cup = PaidCup(game, "no-evidence");
        var otherCup = PaidCup(game, "no-evidence-other");
        db.AddRange(game, first, other, cup, otherCup);
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, [cup.Id, otherCup.Id]);
        var clock = new CheckoutClock(DateTimeOffset.UtcNow);
        var checkout = Checkout(db, first.UserId, clock);
        var firstId = (await checkout.IssueAsync(cup.Id)).Value;
        var otherId = (await Checkout(db, other.UserId, clock).IssueAsync(otherCup.Id)).Value;
        Assert.NotEqual(Guid.Empty, firstId);
        Assert.NotEqual(Guid.Empty, otherId);
        var credit = new BankCreditVerification("LATE-CREDIT", 25m, "NGN", clock.Now.AddHours(26), true);
        clock.Now = clock.Now.AddHours(27);
        var closedCup = await db.Tournaments.SingleAsync(x => x.Id == cup.Id);
        closedCup.Status = TournamentStatus.Upcoming;
        await db.SaveChangesAsync();
        var admin = Verification(db, TestActor.Admin, clock);
        Assert.False((await Verification(db, new TestActor(other.UserId), clock).DecideAsync(firstId,
            ManualPaymentDecisionKind.Approve, "No permission", credit)).Succeeded);
        Assert.False((await admin.DecideAsync(firstId, ManualPaymentDecisionKind.Reject, "No submission")).Succeeded);
        Assert.False((await admin.DecideAsync(firstId, ManualPaymentDecisionKind.Approve, "No independent check",
            credit with { IndependentlyConfirmed = false })).Succeeded);
        var result = await admin.DecideAsync(firstId, ManualPaymentDecisionKind.Approve, "Matched independently", credit);
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(ManualPaymentFulfilmentStatus.ReconciliationRequired, result.Value!.Fulfilment);
        Assert.False((await admin.DecideAsync(firstId, ManualPaymentDecisionKind.Approve, "Duplicate retry", credit)).Succeeded);
        Assert.False((await admin.DecideAsync(otherId, ManualPaymentDecisionKind.Approve, "Duplicate bank credit", credit)).Succeeded);
        var mismatched = await admin.DecideAsync(otherId, ManualPaymentDecisionKind.Approve, "Verified mismatch",
            credit with { TransactionId = "OTHER-CREDIT", Amount = 23m, Currency = "USD" });
        Assert.True(mismatched.Succeeded, mismatched.Error);
        Assert.Equal(ManualPaymentFulfilmentStatus.ReconciliationRequired, mismatched.Value!.Fulfilment);
        Assert.Empty(await db.ManualTransferSubmissions.ToListAsync());
        Assert.Empty(await db.TournamentRegistrations.ToListAsync());
        Assert.Equal(2, await db.BankReceiptClaims.CountAsync());
        Assert.Equal(2, await db.TournamentEntryHolds.CountAsync(x => x.ReleasedAtUtc != null));
        Assert.Equal(2, await db.AuditLogs.CountAsync(x => x.Action == "ManualPaymentDecision"));

        var claim = await db.BankReceiptClaims.AsNoTracking().SingleAsync(x => x.ManualPaymentRequestId == firstId);
        var recon = Reconciliation(db, TestActor.Admin, clock);
        Assert.Equal(25m, (await recon.TotalsAsync()).Value!.Single(x => x.Currency == "NGN").AwaitingReconciliation);
        Assert.Equal(0m, (await new PaymentService(db, TestActor.Admin).GetSummaryAsync()).Value!.CompletedRevenue);
        Assert.Equal("Payment Confirmed — Registration Pending", (await checkout.GetAsync(firstId)).Value!.Financial!.Label);
        await OpenAndMarkAsync(recon, claim.Id);
        await AssertPlayerViews("Refund Required", 0m, 25m);
        var refund = new RecordedBankRefund("000102", null, "LATE-REFUND-PART", 10m, "NGN", clock.Now.AddSeconds(-1), true, "0012345678");
        var partial = await recon.DecideAsync(claim.Id, ManualPaymentReconciliationAction.RecordRefund, "Independent external debit",
            (await recon.GetAsync(claim.Id)).Value!.Version, refund);
        Assert.True(partial.Succeeded, partial.Error);
        await AssertPlayerViews("Partially Refunded", 10m, 15m);
        var full = await recon.DecideAsync(claim.Id, ManualPaymentReconciliationAction.RecordRefund, "Independent final debit",
            (await recon.GetAsync(claim.Id)).Value!.Version, refund with { Amount = 15m, TransactionReference = "LATE-REFUND-FINAL" });
        Assert.True(full.Succeeded, full.Error);
        await AssertPlayerViews("Refunded", 25m, 0m);
        Assert.Equal(PaymentStatus.Completed, (await db.Payments.AsNoTracking().SingleAsync(x => x.Id == claim.PaymentId)).Status);
        Assert.False((await new PaymentService(db, new TestActor(other.UserId)).GetPlayerPaymentAsync(claim.PaymentId, other.UserId)).Succeeded);

        async Task AssertPlayerViews(string label, decimal returned, decimal remaining)
        {
            var view = (await checkout.GetAsync(firstId)).Value!;
            Assert.Equal(ManualTransferStatus.Verified, view.Status);
            Assert.Null(view.RegistrationStatus);
            Assert.Empty(view.AccountNumber);
            Assert.Equal(new PlayerManualFinancialStatus(label, "NGN", 25m, returned, remaining, SettlementProvenance.IndependentlyVerifiedBank), view.Financial);
            var payment = Assert.Single((await new PaymentService(db, new TestActor(first.UserId))
                .GetPlayerPaymentPageAsync(first.UserId, 1, 10)).Value!.Items);
            Assert.Equal(view.Financial, payment.ManualFinancial);
            Assert.Equal(firstId, payment.ManualRequestId);
            Assert.Null(payment.RegistrationStatus);
            var transfer = Assert.Single((await checkout.ListAsync()).Value!.Items);
            Assert.Equal(view.Financial, transfer.Financial);
        }
    });

    [LeagueSqlFact]
    public Task IndependentCreditRequiresOriginalSnapshotAndCanFulfilAnActiveRequest() => WithDatabaseAsync(async (db, _) =>
    {
        var game = TestData.Game("Active independently verified");
        var player = TestData.Player("ActiveCreditPlayer");
        var other = TestData.Player("InvalidSnapshotPlayer");
        var cup = PaidCup(game, "active-credit");
        db.AddRange(game, player, other, cup);
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, [cup.Id]);
        var clock = new CheckoutClock(DateTimeOffset.UtcNow);
        var checkout = Checkout(db, player.UserId, clock);
        var first = await checkout.IssueAsync(cup.Id);
        var second = await Checkout(db, other.UserId, clock).IssueAsync(cup.Id);
        Assert.True(first.Succeeded, first.Error);
        Assert.True(second.Succeeded, second.Error);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE ManualPaymentRequests SET AccountNumber = {"0099999999"} WHERE Id = {second.Value}");
        clock.Now = clock.Now.AddMinutes(2);
        var verifier = Verification(db, TestActor.Admin, clock);
        var invalid = await verifier.DecideAsync(second.Value, ManualPaymentDecisionKind.Approve, "Wrong immutable snapshot",
            Settlement(clock, "INVALID-SNAPSHOT"));
        Assert.False(invalid.Succeeded);
        Assert.Contains("original receiving account", invalid.Error);
        var active = await verifier.DecideAsync(first.Value, ManualPaymentDecisionKind.Approve, "Independent bank statement",
            Settlement(clock, "ACTIVE-NO-SUBMISSION"));
        Assert.True(active.Succeeded, active.Error);
        Assert.Equal(ManualPaymentFulfilmentStatus.Registered, active.Value!.Fulfilment);
        var current = (await checkout.GetAsync(first.Value)).Value!;
        Assert.Equal(TournamentRegistrationStatus.Registered, current.RegistrationStatus);
        Assert.Equal("Payment Confirmed — Registered", current.Financial!.Label);
        Assert.Empty(await db.ManualTransferSubmissions.ToListAsync());
        Assert.Single(await db.BankReceiptClaims.ToListAsync());
    });

    [LeagueSqlFact]
    public Task UnsubmittedLeagueApprovalPreservesExpiredClaimAndRollsBackOnFailure() => WithDatabaseAsync(async (db, _) =>
    {
        var data = await SeedAdmissionAsync(db);
        await ConfigureCheckoutAsync(db, [data.Paid.TournamentId]);
        var admin = TestActor.Admin;
        var player = data.Players[0];
        var admission = await CreateAdmission(db, admin).AdmitAsync(data.Paid.TournamentId, [player.Id], "Paid selection");
        Assert.True(admission.Succeeded, admission.Error);
        var clock = new CheckoutClock(DateTimeOffset.UtcNow);
        var issued = await Checkout(db, player.UserId, clock).IssueAsync(data.Paid.TournamentId);
        Assert.True(issued.Succeeded, issued.Error);
        clock.Now = clock.Now.AddHours(15);
        Assert.Equal(1, (await Expiry(db, clock).RunAsync(1)).RequestsExpired);
        var tournament = await db.Tournaments.SingleAsync(x => x.Id == data.Paid.TournamentId);
        var match = TestData.Match(data.Game, data.Players[2], data.Players[3], tournament);
        db.Entry(match).State = EntityState.Added;
        db.Entry(match.Score!).State = EntityState.Added;
        await db.SaveChangesAsync();
        var credit = new BankCreditVerification("EXPIRED-LEAGUE-CREDIT", 25m, "NGN", clock.Now.AddMinutes(-1), true);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE Notifications WITH NOCHECK ADD CONSTRAINT CK_LateCreditProbe CHECK (1 = 0)");
        var verifier = Verification(db, admin, clock);
        Assert.False((await verifier.DecideAsync(issued.Value, ManualPaymentDecisionKind.Approve, "Rollback fixture", credit)).Succeeded);
        Assert.Empty(await db.BankReceiptClaims.ToListAsync());
        Assert.Empty(await db.ManualPaymentDecisions.ToListAsync());
        Assert.Equal(ManualTransferStatus.Expired, (await db.ManualPaymentRequests.AsNoTracking().SingleAsync()).Status);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE Notifications DROP CONSTRAINT CK_LateCreditProbe");
        var settled = await verifier.DecideAsync(issued.Value, ManualPaymentDecisionKind.Approve, "Confirmed after fixture generation", credit);
        Assert.True(settled.Succeeded, settled.Error);
        Assert.Equal(ManualPaymentFulfilmentStatus.ReconciliationRequired, settled.Value!.Fulfilment);
        Assert.Equal(LeagueMembershipState.Ended, (await db.LeagueMemberships.AsNoTracking().SingleAsync()).State);
        Assert.NotNull((await db.LeagueSeatReservations.AsNoTracking().SingleAsync()).ReleasedAtUtc);
        Assert.Empty(await db.TournamentRegistrations.ToListAsync());
        Assert.Empty(await db.ManualTransferSubmissions.ToListAsync());
    });

    [LeagueSqlFact]
    public Task ExpiryHeartbeatReportsRequestsAndBacklog() => WithDatabaseAsync(async (db, options) =>
    {
        var game = TestData.Game("Heartbeat fixtures");
        var cup = PaidCup(game, "heartbeat-cup");
        var players = new[] { TestData.Player("HeartbeatPlayer1"), TestData.Player("HeartbeatPlayer2") };
        db.AddRange(game, cup);
        db.AddRange(players);
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, [cup.Id]);
        var clock = new CheckoutClock(DateTimeOffset.UtcNow);
        foreach (var player in players)
            Assert.True((await Checkout(db, player.UserId, clock).IssueAsync(cup.Id)).Succeeded);
        clock.Now = clock.Now.AddHours(26);

        var first = await Expiry(db, clock).RunAsync(1);
        Assert.Equal(1, first.RequestsExamined);
        Assert.Equal(1, first.RequestsExpired);
        Assert.Equal(1, first.DueRequests);
        Assert.False(first.DueRequestsCapped);
        Assert.Equal(0, first.Failed);
        var services = new ServiceCollection();
        services.AddScoped(_ => new ApplicationDbContext(options));
        services.AddScoped(provider => Expiry(provider.GetRequiredService<ApplicationDbContext>(), clock));
        await using var provider = services.BuildServiceProvider();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ManualPaymentExpiry:Enabled"] = "true",
            ["ManualPaymentExpiry:AllowedCatalog"] = db.Database.GetDbConnection().Database,
            ["ManualPaymentExpiry:BatchSize"] = "1"
        }).Build();
        var logger = new CaptureExpiryLogger();
        using var worker = new ManualPaymentExpiryWorker(provider.GetRequiredService<IServiceScopeFactory>(), config, logger);
        await worker.StartAsync(CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!logger.Entries.Any(x => x.ContainsKey("RequestsExpired")))
            await Task.Delay(50, timeout.Token);
        await worker.StopAsync(timeout.Token);
        var pulse = Assert.Single(logger.Entries.Where(x => x.ContainsKey("RequestsExpired")));
        Assert.Equal(1, pulse["RequestsExamined"]);
        Assert.Equal(1, pulse["RequestsExpired"]);
        Assert.Equal(0, pulse["DueRequests"]);
        Assert.Equal(0, pulse["ScopesFailed"]);
        Assert.NotNull(pulse["LastSuccessfulCycleUtc"]);
        Assert.Null(pulse["LastFailureUtc"]);
        Assert.Equal(2, await db.LeagueNotificationOutbox.CountAsync(x => x.NotificationKind == "ManualPaymentExpired"));
    });

    private sealed class CaptureExpiryLogger : ILogger<ManualPaymentExpiryWorker>
    {
        public ConcurrentQueue<Dictionary<string, object?>> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (state is IEnumerable<KeyValuePair<string, object?>> values)
                Entries.Enqueue(values.ToDictionary(x => x.Key, x => x.Value));
        }
    }
}
