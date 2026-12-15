using AlphaMode.Application.Payments;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Tests.Leagues;

public sealed partial class LeagueSchemaSqlServerTests
{
    private sealed class OwnershipActor : IManualPaymentAuthorization
    {
        public string? Id { get; set; }

        public Task<string?> GetAuthorizedActorIdAsync(ManualPaymentPermission permission) =>
            Task.FromResult(permission == ManualPaymentPermission.VerifyOperatingEntityOwnership ? Id : null);
    }

    [LeagueSqlFact]
    public Task OwnershipRequiresIndependentEvidenceForEachExactRevision() => WithDatabaseAsync(async (db, _) =>
    {
        var now = DateTimeOffset.UtcNow;
        async Task<Guid> SeedRevisionAsync(string code, string number)
        {
            var account = new ReceivingBankAccount
            {
                Nickname = code, BankInstitutionCode = code, AccountNumberFingerprint = new string(number[0], 64),
                Status = ReceivingBankAccountStatus.Active, CurrentRevision = 1
            };
            var revision = new ReceivingBankAccountRevision
            {
                ReceivingBankAccountId = account.Id, RevisionNumber = 1, BankName = code, BankCode = code,
                AccountNumber = number, AccountHolder = "Identical display name", Currency = "NGN",
                CreatedByAdminId = "creator", CreatedAtUtc = now
            };
            db.ReceivingBankAccounts.Add(account);
            db.ReceivingBankAccountRevisions.Add(revision);
            db.ReceivingBankAccountVerifications.Add(new()
            {
                ReceivingBankAccountRevisionId = revision.Id, VerifiedByAdminId = "bank-reviewer", VerifiedAtUtc = now,
                Method = "Independently checked"
            });
            await db.SaveChangesAsync();
            return revision.Id;
        }

        var source = await SeedRevisionAsync("000001", "1234567890");
        var destination = await SeedRevisionAsync("000002", "2234567890");
        var actor = new OwnershipActor();
        var service = new ReceivingAccountOwnershipService(db, actor, TimeProvider.System);
        Assert.False((await service.ReadAsync()).Succeeded);
        actor.Id = "creator";
        var owner = await service.AddEntityAsync("AlphaMode Operations", "RC-123");
        var other = await service.AddEntityAsync("Other Operations", "RC-456");
        Assert.True(owner.Succeeded, owner.Error);
        Assert.True(other.Succeeded, other.Error);
        Assert.False((await service.VerifyAsync(source, owner.Value, "Registry", "")).Succeeded);
        Assert.Null(await ReceivingAccountOwnershipService.FindCompatibleEntityAsync(db, source, null, default));

        var first = await service.VerifyAsync(source, owner.Value, "Registry", "review-001");
        Assert.True(first.Succeeded, first.Error);
        Assert.Equal(owner.Value, await ReceivingAccountOwnershipService.FindCompatibleEntityAsync(db, source, null, default));
        Assert.Null(await ReceivingAccountOwnershipService.FindCompatibleEntityAsync(db, source, destination, default));
        var different = await service.VerifyAsync(destination, other.Value, "Registry", "review-002");
        Assert.True(different.Succeeded, different.Error);
        Assert.Null(await ReceivingAccountOwnershipService.FindCompatibleEntityAsync(db, source, destination, default));

        Assert.True((await service.RevokeAsync(different.Value, "Ownership evidence was superseded.")).Succeeded);
        Assert.True((await service.VerifyAsync(destination, owner.Value, "Registry", "review-003")).Succeeded);
        Assert.Equal(owner.Value, await ReceivingAccountOwnershipService.FindCompatibleEntityAsync(db, source, destination, default));
        Assert.True((await service.RevokeAsync(first.Value, "Source authorization withdrawn.")).Succeeded);
        Assert.Null(await ReceivingAccountOwnershipService.FindCompatibleEntityAsync(db, source, destination, default));

        var view = await service.ReadAsync();
        Assert.True(view.Succeeded, view.Error);
        Assert.All(view.Value!.Revisions, x => Assert.Equal("7890", x.AccountEnding));
        Assert.Equal(3, view.Value.History.Count);
        Assert.Equal(2, view.Value.History.Count(x => x.RevokedAt.HasValue));
        Assert.Equal(2, await db.ReceivingBankAccountVerifications.CountAsync());
    });
}
