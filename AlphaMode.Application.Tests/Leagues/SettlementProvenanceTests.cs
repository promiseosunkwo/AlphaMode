using AlphaMode.Application.Payments;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;

namespace AlphaMode.Application.Tests.Leagues;

public sealed partial class LeagueSchemaSqlServerTests
{
    [Fact]
    public void SettlementModelUsesImmutableClassificationsAndTriggerCompatibleMappings()
    {
        using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=127.0.0.1,1;Database=OfflineSettlementModelOnly;Integrated Security=True").Options);
        var model = db.GetService<IDesignTimeModel>().Model;
        var request = model.FindEntityType(typeof(ManualPaymentRequest))!;
        var receipt = model.FindEntityType(typeof(BankReceiptClaim))!;
        Assert.Equal(PropertySaveBehavior.Throw, request.FindProperty(nameof(ManualPaymentRequest.SettlementIntent))!.GetAfterSaveBehavior());
        Assert.Equal(PropertySaveBehavior.Throw, receipt.FindProperty(nameof(BankReceiptClaim.SettlementProvenance))!.GetAfterSaveBehavior());
        Assert.True(request.GetDeclaredTriggers().Any());
        Assert.True(receipt.GetDeclaredTriggers().Any());
        var fixture = model.FindEntityType(typeof(PilotReceivingAccountFixture))!;
        Assert.Equal(DeleteBehavior.Restrict, Assert.Single(fixture.GetForeignKeys()).DeleteBehavior);
        Assert.True(Assert.Single(fixture.GetIndexes()).IsUnique);
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Theory]
    [InlineData("Production", "AlphaModePilotDb")]
    [InlineData("Development", "AlphaModeSettlementDisposable")]
    public async Task PilotAdapterRejectsProductionOrWrongCatalogBeforeOpeningSql(string environment, string catalog)
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer($"Server=DESKTOP-A8BADGT\\MSSQLSERVER02;Database={catalog};Integrated Security=True").Options);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DevelopmentPilot:Enabled"] = "true", ["DevelopmentTestLab:Enabled"] = "true"
        }).Build();
        // Rejection occurs before any SQL connection, authentication, or verification dependency is used.
        var adapter = new PilotSettlementSimulation(db, new SettlementEnvironment { EnvironmentName = environment },
            config, null!, null!, null!, null!, null!, TimeProvider.System);
        Assert.False((await adapter.ProvisionAsync(Guid.NewGuid(), default)).Succeeded);
        Assert.Equal(System.Data.ConnectionState.Closed, db.Database.GetDbConnection().State);
    }

    [LeagueSqlFact]
    public Task SettlementMigrationPreservesHistoricalAmountsAndRejectsDirectSqlBypasses() => WithDatabaseAsync(async (db, options) =>
    {
        var data = await SeedAdmissionAsync(db);
        var cup = PaidCup(data.Game, "settlement-provenance-disposable", 3);
        db.Add(cup);
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, [cup.Id]);
        var now = new CheckoutClock(DateTimeOffset.UtcNow);
        var historicalId = await SubmitVerificationFixtureAsync(db, data.Players[0], cup.Id, now);
        var historical = await db.ManualPaymentRequests.SingleAsync(x => x.Id == historicalId);
        var payment = new Payment
        {
            PlayerId = historical.PlayerId, TournamentId = cup.Id, Amount = 25m, Currency = "NGN",
            Type = PaymentType.TournamentEntry, Method = PaymentMethod.BankTransfer, Status = PaymentStatus.Completed,
            TransactionReference = historical.Reference, PaidAt = now.Now.UtcDateTime
        };
        var claim = new BankReceiptClaim
        {
            ReceivingBankAccountId = historical.ReceivingBankAccountId, ManualPaymentRequestId = historical.Id,
            PaymentId = payment.Id, NormalizedBankTransactionId = "LEGACY-RECEIPT", CreditedAmount = 25m, Currency = "NGN",
            BankPostedAt = now.Now, VerifiedAtUtc = now.Now, VerifiedByAdminId = "historical-fixture"
        };
        historical.Status = ManualTransferStatus.Verified;
        historical.FulfilmentStatus = ManualPaymentFulfilmentStatus.ReconciliationRequired;
        db.Add(payment);
        db.Add(claim);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261214173132_AddLeagueVacancyRecovery");
        await migrator.MigrateAsync();
        await using var upgraded = new ApplicationDbContext(options);
        Assert.Empty(await upgraded.Database.GetPendingMigrationsAsync());
        Assert.False(upgraded.Database.HasPendingModelChanges());
        var preserved = await upgraded.BankReceiptClaims.SingleAsync(x => x.Id == claim.Id);
        Assert.Equal("LEGACY-RECEIPT", preserved.NormalizedBankTransactionId);
        Assert.Equal(25m, preserved.CreditedAmount);
        Assert.Equal(SettlementProvenance.HistoricalUnresolved, preserved.SettlementProvenance);
        Assert.Equal(payment.Amount, (await upgraded.Payments.SingleAsync(x => x.Id == payment.Id)).Amount);

        var requestEdit = await Assert.ThrowsAsync<SqlException>(() => upgraded.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.ManualPaymentRequests SET SettlementIntent = 1 WHERE Id = {historicalId}"));
        Assert.Equal(51045, requestEdit.Number);
        var reclassify = await Assert.ThrowsAsync<SqlException>(() => upgraded.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.BankReceiptClaims SET SettlementProvenance = 1 WHERE Id = {claim.Id}"));
        Assert.Equal(51047, reclassify.Number);
        var fixture = await Assert.ThrowsAsync<SqlException>(() => upgraded.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT dbo.PilotReceivingAccountFixtures (ReceivingBankAccountRevisionId, FixtureId, ProvisionedByAdminId, ProvisionedAtUtc) VALUES ({historical.ReceivingBankAccountRevisionId}, NEWID(), 'fixture', SYSUTCDATETIME())"));
        Assert.Equal(51042, fixture.Number);
        var reconciliation = new ManualPaymentReconciliationCase { BankReceiptClaimId = claim.Id,
            OriginalReason = "Historical fixture", CreatedAtUtc = now.Now, UpdatedAtUtc = now.Now,
            State = ManualPaymentReconciliationState.RefundRequired };
        upgraded.Add(reconciliation);
        await upgraded.SaveChangesAsync();
        Assert.NotEmpty(reconciliation.Version);
        var fingerprint = new string('A', 64);
        var invalidRefund = await Assert.ThrowsAsync<SqlException>(() => upgraded.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ManualPaymentReconciliationEvents
                (Id, ReconciliationCaseId, AdministratorId, Action, Reason, RecordedAtUtc, PreviousState, ResultingState,
                 RefundAmount, RefundCurrency, RefundBankPostedAtUtc, NormalizedRefundTransactionReference,
                 DebitBankInstitutionCode, DebitAccountNumberFingerprint)
            VALUES (NEWID(), {reconciliation.Id}, 'fixture', 2, 'wrong evidence', {now.Now}, 1, 2,
                1.00, 'NGN', {now.Now}, 'SIM:INVALID', '000000', {fingerprint})
            """));
        Assert.Equal(51054, invalidRefund.Number);

        var requestId = await SubmitVerificationFixtureAsync(upgraded, data.Players[1], cup.Id, now);
        var admin = Verification(upgraded, TestActor.Admin, now);
        Assert.False((await admin.DecideAsync(requestId, ManualPaymentDecisionKind.Approve, "Reserved prefix",
            Settlement(now, "SIM:DIRECT"))).Succeeded);
        var result = await admin.DecideAsync(requestId, ManualPaymentDecisionKind.Approve, "Independent bank fixture",
            Settlement(now, "BANK-AFTER-UPGRADE"));
        Assert.True(result.Succeeded, result.Error);
        var newClaim = await upgraded.BankReceiptClaims.SingleAsync(x => x.ManualPaymentRequestId == requestId);
        Assert.Equal(SettlementProvenance.IndependentlyVerifiedBank, newClaim.SettlementProvenance);
        var summary = (await new PaymentService(upgraded, TestActor.Admin).GetSummaryAsync()).Value!;
        Assert.Equal(25m, summary.CompletedRevenue);
        Assert.DoesNotContain(summary.SettlementTotals, x => x.Provenance == SettlementProvenance.HistoricalUnresolved);
        var reconciliationTotals = (await Reconciliation(upgraded, TestActor.Admin, now).TotalsAsync()).Value!;
        Assert.Equal(25m, Assert.Single(reconciliationTotals.Where(x =>
            x.Provenance == SettlementProvenance.HistoricalUnresolved)).Verified);
    }, useMigrations: true);

    private sealed class SettlementEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "";
        public string ApplicationName { get; set; } = "";
        public string WebRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
        public string ContentRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}

