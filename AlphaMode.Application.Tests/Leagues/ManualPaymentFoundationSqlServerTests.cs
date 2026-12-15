using AlphaMode.Application.Payments;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infastructure.Persistence;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AlphaMode.Application.Tests.Leagues;

public sealed partial class LeagueSchemaSqlServerTests
{
    [Fact]
    public async Task OneAdministratorCanVerifyApproveAndReconcileWithoutGrants()
    {
        var admin = new ManualPaymentAuthorization(TestActor.Admin);
        Assert.Equal("test-admin", await admin.GetAuthorizedActorIdAsync(ManualPaymentPermission.VerifyTransfers));
        Assert.Equal("test-admin", await admin.GetAuthorizedActorIdAsync(ManualPaymentPermission.ApprovePaidLeagueTransfers));
        Assert.Equal("test-admin", await admin.GetAuthorizedActorIdAsync(ManualPaymentPermission.ReconcileReceipts));
        Assert.Null(await admin.GetAuthorizedActorIdAsync(ManualPaymentPermission.ManageAccounts));
        Assert.Null(await admin.GetAuthorizedActorIdAsync(ManualPaymentPermission.VerifyOperatingEntityOwnership));
    }

    [Fact]
    public async Task ManualPaymentPoliciesRequireAnAdminAndUseApprovedDefaultWindows()
    {
        foreach (var permission in Enum.GetValues<ManualPaymentPermission>())
        {
            Assert.Equal("test-admin", await new ManualPaymentAuthorization(TestActor.Admin, TestAdministrativeGrants.AllFixtureGrants).GetAuthorizedActorIdAsync(permission));
            Assert.Null(await new ManualPaymentAuthorization(new TestActor("player")).GetAuthorizedActorIdAsync(permission));
            Assert.Null(await new ManualPaymentAuthorization(new TestActor(null)).GetAuthorizedActorIdAsync(permission));
        }
        Assert.Null(await new ManualPaymentAuthorization(TestActor.Admin, TestAdministrativeGrants.AllFixtureGrants).GetAuthorizedActorIdAsync((ManualPaymentPermission)999));
        var defaults = new TournamentManualPaymentSettings();
        Assert.Equal(24, defaults.PaymentWindowHours);
        Assert.Equal(24, defaults.VerificationGraceHours);
    }

    [LeagueSqlFact]
    public Task BankSettingsRequireTheCurrentVerifiedRevisionAndPreserveAuditHistory() =>
        WithDatabaseAsync(async (db, _) =>
        {
            var service = Foundation(db, TestActor.Admin);
            var denied = Foundation(db, new TestActor("player"));
            var details = new BankAccountDetails("Primary", "Test Bank", "000101", "Fixture Holder", "ngn");
            Assert.False((await denied.AddAccountAsync(new(details, "1234567890"), "Test")).Succeeded);
            Assert.False((await denied.GetAccountsAsync()).Succeeded);

            var game = TestData.Game("Bank settings fixture");
            var paid = TestData.Tournament(game);
            paid.Slug = "bank-settings-paid";
            paid.EntryFee = 250;
            var other = TestData.Tournament(game);
            other.Slug = "bank-settings-other";
            other.EntryFee = 400;
            var free = TestData.Tournament(game);
            free.Slug = "bank-settings-free";
            db.AddRange(game, paid, other, free);
            await db.SaveChangesAsync();

            Assert.True((await service.AddAccountAsync(new(details, "1234 567890"), "Initial receiving account")).Succeeded);
            Assert.False((await service.AddAccountAsync(new(details, "1234567890"), "Duplicate account")).Succeeded);
            Assert.False((await service.AddAccountAsync(new(details with { BankCode = null, BankName = "Bank Alias" }, "1234567890"), "Same number with another label")).Succeeded);
            Assert.False((await service.AddAccountAsync(new(details with { BankName = "Alias" }, "1234567890"), "Same institution alias")).Succeeded);
            Assert.False((await service.AddAccountAsync(new(details with { BankCode = "101" }, "1234567890"), "Wrong code namespace")).Succeeded);
            Assert.True((await service.AddAccountAsync(new(details with { Nickname = "Other bank", BankCode = "000102" }, "1234567890"), "Same number at another bank")).Succeeded);
            Assert.True((await service.AddAccountAsync(new(details with { Nickname = "Second" }, "2234567891"), "Second account")).Succeeded);
            var accounts = (await service.GetAccountsAsync()).Value!;
            var first = accounts.Single(x => x.Details.Nickname == "Primary");
            var second = accounts.Single(x => x.Details.Nickname == "Second");
            Assert.Equal("•••• 7890", first.MaskedAccount);
            var settings = new ManualTournamentSettingsInput(first.RevisionId, 24, 24, "Use the checkout reference.");
            var unused = accounts.Single(x => x.Details.Nickname == "Other bank");
            Assert.False((await denied.DeleteUnusedAccountAsync(unused.Id, unused.RevisionId, "Unauthorized")).Succeeded);
            Assert.False((await service.DeleteUnusedAccountAsync(unused.Id, unused.RevisionId, "")).Succeeded);
            Assert.True((await service.DeleteUnusedAccountAsync(unused.Id, unused.RevisionId, "Unused")).Succeeded);
            Assert.False(await db.ReceivingBankAccounts.AnyAsync(x => x.Id == unused.Id));
            Assert.False(await db.ReceivingBankAccountRevisions.AnyAsync(x => x.ReceivingBankAccountId == unused.Id));
            Assert.True(await db.AuditLogs.AnyAsync(x => x.EntityId == unused.Id.ToString() && x.Action == "ReceivingAccountDeleted"));

            Assert.False((await service.SaveTournamentAsync(paid.Id, settings)).Succeeded);
            Assert.False((await service.SetStatusAsync(first.Id, first.RevisionId, ReceivingBankAccountStatus.Active, "Activate")).Succeeded);
            Assert.False((await service.VerifyAsync(first.Id, first.RevisionId, "1234567800", "000101", "Bank statement", null, "Wrong account")).Succeeded);
            Assert.False((await service.VerifyAsync(first.Id, first.RevisionId, "1234567890", "000102", "Bank statement", null, "Wrong institution")).Succeeded);
            Assert.True((await service.VerifyAsync(first.Id, first.RevisionId, "1234567890", "000101", "Bank statement", "case-1", "Verified")).Succeeded);
            Assert.True((await service.SetStatusAsync(first.Id, first.RevisionId, ReceivingBankAccountStatus.Active, "Enable for selection")).Succeeded);
            Assert.True((await service.VerifyAsync(second.Id, second.RevisionId, "2234567891", "000101", "Bank statement", null, "Verified")).Succeeded);
            Assert.True((await service.SetStatusAsync(second.Id, second.RevisionId, ReceivingBankAccountStatus.Active, "Enable second")).Succeeded);
            Assert.False((await service.SaveTournamentAsync(free.Id, settings)).Succeeded);
            Assert.True((await service.SaveTournamentAsync(paid.Id, settings)).Succeeded);
            Assert.True((await service.SaveTournamentAsync(other.Id, settings with { AccountRevisionId = second.RevisionId })).Succeeded);
            Assert.True((await service.SetStatusAsync(first.Id, first.RevisionId, ReceivingBankAccountStatus.Disabled, "Temporarily disable")).Succeeded);
            Assert.False((await service.DeleteUnusedAccountAsync(first.Id, first.RevisionId, "Previously used")).Succeeded);
            Assert.DoesNotContain((await service.GetTournamentAsync(paid.Id)).Value!.EligibleAccounts, x => x.Id == first.Id);
            Assert.True((await service.SetStatusAsync(first.Id, first.RevisionId, ReceivingBankAccountStatus.Active, "Reactivate verified account")).Succeeded);
            Assert.Contains((await service.GetTournamentAsync(paid.Id)).Value!.EligibleAccounts, x => x.Id == first.Id);
            Assert.False((await service.SetStatusAsync(first.Id, first.RevisionId, ReceivingBankAccountStatus.Archived, "Still assigned")).Succeeded);
            Assert.Equal(first.RevisionId, (await service.GetTournamentAsync(paid.Id)).Value!.Settings!.AccountRevisionId);
            Assert.Equal(second.RevisionId, (await service.GetTournamentAsync(other.Id)).Value!.Settings!.AccountRevisionId);

            Assert.True((await service.EditAccountAsync(first.Id, first.RevisionId, details with { AccountHolder = "Updated Holder" },
                "Holder changed")).Succeeded);
            var updated = (await service.GetAccountsAsync()).Value!.Single(x => x.Id == first.Id);
            Assert.Equal(ReceivingBankAccountStatus.Disabled, updated.Status);
            Assert.Null(updated.VerifiedAtUtc);
            Assert.False((await service.SetStatusAsync(first.Id, first.RevisionId, ReceivingBankAccountStatus.Active, "Old revision")).Succeeded);
            Assert.False((await service.SaveTournamentAsync(paid.Id, settings with { AccountRevisionId = updated.RevisionId })).Succeeded);
            Assert.Equal(first.RevisionId, (await service.GetTournamentAsync(paid.Id)).Value!.Settings!.AccountRevisionId);
            var history = (await service.GetAccountHistoryAsync(first.Id)).Value!;
            Assert.Equal(2, history.Revisions.Count);
            Assert.Contains(history.Revisions, row => row.Revision == 1 && row.Holder == "Fixture Holder" && row.VerifiedBy == "test-admin");
            Assert.Contains(history.Events, row => row.Action == "ReceivingAccountEdited" && row.ActorId == "test-admin");
            Assert.All(await db.AuditLogs.ToListAsync(), row => Assert.DoesNotContain("1234567890", row.Changes ?? ""));
            Assert.True((await service.SaveTournamentAsync(paid.Id, null)).Succeeded);
            Assert.True((await service.SetStatusAsync(first.Id, updated.RevisionId, ReceivingBankAccountStatus.Archived, "Unused account")).Succeeded);
        });

    [LeagueSqlFact]
    public Task RequestsProtectSnapshotsAndDeduplicateReceiptsAcrossTournamentsAndRevisions()
        => WithDatabaseAsync(async (db, _) =>
        {
            var service = Foundation(db, TestActor.Admin);
            var bank = new BankAccountDetails("Primary", "Fixture Bank", "000103", "Original Holder", "NGN");
            Assert.True((await service.AddAccountAsync(new(bank, "6333467761"), "Create account")).Succeeded);
            var first = Assert.Single((await service.GetAccountsAsync()).Value!);
            Assert.True((await service.EditAccountAsync(first.Id, first.RevisionId, bank with { AccountHolder = "Updated Holder" },
                "New holder details")).Succeeded);
            var second = Assert.Single((await service.GetAccountsAsync()).Value!);
            var game = TestData.Game("Bank claim fixture");
            var player = TestData.Player("Bank claim player");
            var one = TestData.Tournament(game); one.Slug = "claim-one";
            var two = TestData.Tournament(game); two.Slug = "claim-two";
            var issue = DateTimeOffset.UtcNow;
            var holdOne = new TournamentEntryHold { TournamentId = one.Id, PlayerId = player.Id, HeldAtUtc = issue, ExpiresAtUtc = issue.AddDays(1) };
            var holdTwo = new TournamentEntryHold { TournamentId = two.Id, PlayerId = player.Id, HeldAtUtc = issue, ExpiresAtUtc = issue.AddDays(1) };
            ManualPaymentRequest Request(Tournament eventItem, TournamentEntryHold hold, BankAccountSummary account, string reference) =>
                new() { TournamentId = eventItem.Id, PlayerId = player.Id, TournamentEntryHoldId = hold.Id,
                    ReceivingBankAccountId = account.Id, ReceivingBankAccountRevisionId = account.RevisionId, Reference = reference,
                    BankName = account.Details.BankName, AccountNumber = "6333467761", AccountHolder = account.Details.AccountHolder, Currency = "NGN",
                    ExpectedAmount = 200, IssuedAtUtc = issue, PaymentDeadlineUtc = issue.AddDays(1),
                    Status = ManualTransferStatus.Verified, FulfilmentStatus = ManualPaymentFulfilmentStatus.ReconciliationRequired };
            var requestOne = Request(one, holdOne, first, "AM-TEST-ONE");
            var requestTwo = Request(two, holdTwo, second, "AM-TEST-TWO");
            var paymentOne = new Payment { PlayerId = player.Id, TournamentId = one.Id, Amount = 200, Method = PaymentMethod.BankTransfer,
                Status = PaymentStatus.Completed, TransactionReference = "LEDGER-ONE" };
            var paymentTwo = new Payment { PlayerId = player.Id, TournamentId = two.Id, Amount = 200, Method = PaymentMethod.BankTransfer,
                Status = PaymentStatus.Completed, TransactionReference = "LEDGER-TWO" };
            db.AddRange(game, player, one, two, holdOne, holdTwo, requestOne, requestTwo, paymentOne, paymentTwo);
            await db.SaveChangesAsync();

            BankReceiptClaim Claim(Guid requestId, Guid paymentId, string transactionId) => new()
            {
                ReceivingBankAccountId = first.Id, ManualPaymentRequestId = requestId, PaymentId = paymentId,
                NormalizedBankTransactionId = transactionId, BankPostedAt = issue.AddMinutes(-1), VerifiedAtUtc = issue,
                VerifiedByAdminId = "test-admin", CreditedAmount = 200, Currency = "NGN"
            };
            db.Add(Claim(requestOne.Id, paymentOne.Id, "BANK-REF-123"));
            await db.SaveChangesAsync();
            db.Add(Claim(requestTwo.Id, paymentTwo.Id, "bank-ref-123"));
            await AssertRejectedAsync(db, 2601, 2627);
            db.TournamentEntryHolds.Add(new TournamentEntryHold { TournamentId = one.Id, PlayerId = player.Id,
                HeldAtUtc = issue, ExpiresAtUtc = issue.AddDays(1) });
            await AssertRejectedAsync(db, 2601, 2627);
            var missingHold = Request(one, holdOne, first, "AM-TEST-NO-HOLD");
            missingHold.TournamentEntryHoldId = null;
            db.ManualPaymentRequests.Add(missingHold);
            await AssertRejectedAsync(db, 547);
            var old = await db.ManualPaymentRequests.SingleAsync(x => x.Id == requestOne.Id);
            Assert.Equal("Original Holder", old.AccountHolder);
            Assert.Null(old.TournamentRegistrationId);
            Assert.Empty(await db.TournamentRegistrations.ToListAsync());
            Assert.All(db.Model.FindEntityType(typeof(ReceivingBankAccountRevision))!.GetProperties(),
                property => Assert.Equal(PropertySaveBehavior.Throw, property.GetAfterSaveBehavior()));
            Assert.Equal(PropertySaveBehavior.Throw, db.Model.FindEntityType(typeof(ManualPaymentRequest))!
                .FindProperty(nameof(ManualPaymentRequest.ExpectedAmount))!.GetAfterSaveBehavior());
        });

    private static ManualPaymentFoundationService Foundation(ApplicationDbContext db, TestActor actor) =>
        new(db, new ManualPaymentAuthorization(actor, TestAdministrativeGrants.AllFixtureGrants), new SqlServerTournamentRegistrationLock(db),
            new SqlServerLeagueTransaction(db), TimeProvider.System);
}
