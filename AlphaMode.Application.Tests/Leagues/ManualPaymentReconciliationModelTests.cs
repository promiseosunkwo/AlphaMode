using AlphaMode.Domain.Entities;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AlphaMode.Application.Tests.Leagues;

public sealed class ManualPaymentReconciliationModelTests
{
    [Fact]
    public void ModelProtectsReceiptUniquenessStateAndRefundHistory()
    {
        using var context = OfflineContext();
        var model = context.GetService<IDesignTimeModel>().Model;
        var reconciliation = model.FindEntityType(typeof(ManualPaymentReconciliationCase))!;
        var history = model.FindEntityType(typeof(ManualPaymentReconciliationEvent))!;

        Assert.Equal(2, reconciliation.GetForeignKeys().Count());
        var receipt = Assert.Single(reconciliation.GetForeignKeys().Where(x => x.PrincipalEntityType.ClrType == typeof(BankReceiptClaim)));
        var transfer = Assert.Single(reconciliation.GetForeignKeys().Where(x => x.PrincipalEntityType.ClrType == typeof(PaidLeagueTransferTerms)));
        Assert.False(transfer.IsRequired);
        Assert.Equal(DeleteBehavior.Restrict, transfer.DeleteBehavior);
        Assert.Contains(reconciliation.GetIndexes(), x => x.IsUnique &&
            x.Properties.SingleOrDefault()?.Name == nameof(ManualPaymentReconciliationCase.PaidLeagueTransferTermsId));
        Assert.Equal(typeof(BankReceiptClaim), receipt.PrincipalEntityType.ClrType);
        Assert.True(receipt.IsRequired && receipt.IsUnique);
        Assert.Equal(DeleteBehavior.Restrict, receipt.DeleteBehavior);
        Assert.Equal(DeleteBehavior.Restrict, Assert.Single(history.GetForeignKeys()).DeleteBehavior);
        var version = reconciliation.FindProperty(nameof(ManualPaymentReconciliationCase.Version))!;
        Assert.True(version.IsConcurrencyToken);
        Assert.Equal(ValueGenerated.OnAddOrUpdate, version.ValueGenerated);
        Assert.Equal(3, reconciliation.GetCheckConstraints().Count());
        Assert.Equal(3, history.GetCheckConstraints().Count());

        var refund = Assert.Single(history.GetIndexes().Where(x => x.IsUnique));
        Assert.Equal("[Action] = 2", refund.GetFilter());
        Assert.Equal(new[] { "DebitBankInstitutionCode", "DebitAccountNumberFingerprint", "NormalizedRefundTransactionReference" },
            refund.Properties.Select(x => x.Name));
        var amount = history.FindProperty(nameof(ManualPaymentReconciliationEvent.RefundAmount))!;
        Assert.Equal(18, amount.GetPrecision());
        Assert.Equal(2, amount.GetScale());
        Assert.All(history.GetProperties(), x => Assert.Equal(PropertySaveBehavior.Throw, x.GetAfterSaveBehavior()));
    }

    [Fact]
    public async Task TrackedAuditHistoryCannotBeUpdatedOrDeleted()
    {
        await using var context = OfflineContext();
        var decision = new ManualPaymentReconciliationEvent { Reason = "Original note" };
        context.Attach(decision);
        decision.Reason = "Replacement note";
        Assert.Throws<InvalidOperationException>(() => context.SaveChanges());
        context.Remove(decision);
        await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public void MigrationOnlyCreatesAndDropsReconciliationTables()
    {
        using var context = OfflineContext();
        var assembly = context.GetService<IMigrationsAssembly>();
        var entry = Assert.Single(assembly.Migrations.Where(x => x.Key.EndsWith("_AddManualPaymentReconciliation", StringComparison.Ordinal)));
        var migration = assembly.CreateMigration(entry.Value, context.Database.ProviderName!);
        Assert.False(context.Database.HasPendingModelChanges());

        var tables = migration.UpOperations.OfType<CreateTableOperation>().ToArray();
        Assert.Equal(new[] { "ManualPaymentReconciliationCases", "ManualPaymentReconciliationEvents" }, tables.Select(x => x.Name));
        Assert.Equal(4, migration.UpOperations.OfType<CreateIndexOperation>().Count());
        Assert.All(migration.UpOperations, x => Assert.True(x is CreateTableOperation or CreateIndexOperation));
        Assert.All(migration.DownOperations, x => Assert.IsType<DropTableOperation>(x));
        Assert.Equal(tables.Select(x => x.Name).Reverse(),
            migration.DownOperations.Cast<DropTableOperation>().Select(x => x.Name));
    }

    private static ApplicationDbContext OfflineContext() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseSqlServer("Server=127.0.0.1,1;Database=OfflineReconciliationModelOnly;Integrated Security=True")
        .Options);
}
