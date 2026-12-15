using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Payments;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Services;

public sealed class PilotSettlementSimulation(ApplicationDbContext db, IWebHostEnvironment environment,
    IConfiguration config, IAdministrativeGrantReader grants, IManualPaymentAuthorization finance,
    IManualVerificationService verification, IManualReconciliationService reconciliation,
    ReceivingAccountOwnershipService ownership, TimeProvider clock)
{
    private const string Evidence = "PilotSettlementEvidence";
    private const string EntityCode = "SIM:ALPHAMODE-PILOT";
    private const string EntityName = "AlphaMode Pilot Fixture Entity";
    private const string SyntheticBank = "AlphaMode Pilot Fixture";
    private const string Institution = "000000";

    private sealed record Prepared(Guid Subject, Guid Fixture, decimal Amount, string Currency,
        bool Refund, DateTimeOffset PostedAt);

    private async Task<string?> AuthorizeAsync(ManualPaymentPermission permission, CancellationToken token)
    {
        if (!environment.IsDevelopment() || !config.GetValue<bool>("DevelopmentPilot:Enabled") ||
            !config.GetValue<bool>("DevelopmentTestLab:Enabled") ||
            db.Database.GetDbConnection() is not SqlConnection sql)
            return null;
        var settings = new SqlConnectionStringBuilder(sql.ConnectionString);
        if (settings.InitialCatalog != "AlphaModePilotDb" || settings.DataSource != @"DESKTOP-A8BADGT\MSSQLSERVER02")
            return null;
        var wasClosed = sql.State == ConnectionState.Closed;
        if (wasClosed) await db.Database.OpenConnectionAsync(token);
        try
        {
            await using var command = sql.CreateCommand();
            command.CommandText = """
                SELECT CASE WHEN DB_NAME() COLLATE Latin1_General_100_BIN2 = N'AlphaModePilotDb'
                    AND CONVERT(nvarchar(128), SERVERPROPERTY('ServerName')) COLLATE Latin1_General_100_BIN2 =
                        N'DESKTOP-A8BADGT\MSSQLSERVER02' THEN 1 ELSE 0 END
                """;
            if (!Equals(await command.ExecuteScalarAsync(token), 1)) return null;
        }
        finally
        {
            if (wasClosed) await db.Database.CloseConnectionAsync();
        }
        var actor = await finance.GetAuthorizedActorIdAsync(permission);
        return actor is not null && await grants.HasGrantAsync(actor, DatabaseAdministrativeGrantReader.TestLab) &&
            await db.Users.AnyAsync(x => x.Id == actor && x.Email != null &&
                x.Email.EndsWith("@pilot.alphamode.invalid"), token) &&
            await db.AuditLogs.AnyAsync(x => x.Action == "PilotAdministratorProvisioned" &&
                x.EntityName == "ApplicationUser" && x.EntityId == actor, token) ? actor : null;
    }

    public async Task<Result> ProvisionAsync(Guid fixtureId, CancellationToken token)
    {
        var actor = await AuthorizeAsync(ManualPaymentPermission.ManageAccounts, token);
        if (actor is null || fixtureId == Guid.Empty ||
            await finance.GetAuthorizedActorIdAsync(ManualPaymentPermission.VerifyOperatingEntityOwnership) != actor)
            return Result.Failure("Pilot fixture provisioning is not authorized.");

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        if (await db.PilotReceivingAccountFixtures.AnyAsync(x => x.FixtureId == fixtureId, token))
            return Result.Success("The pilot fixture is already provisioned.");
        var entity = await db.PaymentOperatingEntities.SingleOrDefaultAsync(x => x.RegistryCode == EntityCode, token);
        if (entity is not null && entity.LegalName != EntityName)
            return Result.Failure("The reserved pilot operating entity is already in use.");
        if (entity is null)
            db.PaymentOperatingEntities.Add(new PaymentOperatingEntity { RegistryCode = EntityCode, LegalName = EntityName });
        var now = clock.GetUtcNow();
        var number = "SIM:" + fixtureId.ToString("N")[..30].ToUpperInvariant();
        var account = new ReceivingBankAccount
        {
            Nickname = $"Pilot fixture {fixtureId:N}", BankInstitutionCode = Institution,
            AccountNumberFingerprint = Hash(number), Status = ReceivingBankAccountStatus.Disabled, CurrentRevision = 1
        };
        var revision = new ReceivingBankAccountRevision
        {
            ReceivingBankAccountId = account.Id, BankCode = Institution, BankName = SyntheticBank,
            AccountNumber = number, AccountHolder = EntityName, Currency = "NGN", RevisionNumber = 1,
            CreatedAtUtc = now, CreatedByAdminId = actor
        };
        db.ReceivingBankAccounts.Add(account);
        db.ReceivingBankAccountRevisions.Add(revision);
        await db.SaveChangesAsync(token);
        db.PilotReceivingAccountFixtures.Add(new PilotReceivingAccountFixture
        {
            FixtureId = fixtureId, ReceivingBankAccountRevisionId = revision.Id,
            ProvisionedAtUtc = now, ProvisionedByAdminId = actor
        });
        db.AuditLogs.Add(new AuditLog { Action = "PilotReceivingFixtureProvisioned", EntityName = Evidence,
            EntityId = fixtureId.ToString(), UserId = actor });
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return Result.Success("Synthetic receiving fixture provisioned. Verify it before use.");
    }

    public async Task<Result> VerifyFixtureAsync(Guid fixtureId, CancellationToken token)
    {
        var actor = await AuthorizeAsync(ManualPaymentPermission.VerifyAccounts, token);
        if (actor is null || await finance.GetAuthorizedActorIdAsync(ManualPaymentPermission.VerifyOperatingEntityOwnership) != actor)
            return Result.Failure("Pilot fixture verification is not authorized.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        var fixture = await db.PilotReceivingAccountFixtures.SingleOrDefaultAsync(x => x.FixtureId == fixtureId, token);
        if (fixture is null)
            return Result.Failure("The synthetic receiving fixture was not found.");
        var revision = await db.ReceivingBankAccountRevisions.SingleAsync(x => x.Id == fixture.ReceivingBankAccountRevisionId, token);
        var account = await db.ReceivingBankAccounts.SingleAsync(x => x.Id == revision.ReceivingBankAccountId, token);
        var entity = await db.PaymentOperatingEntities.SingleAsync(x => x.RegistryCode == EntityCode && x.LegalName == EntityName, token);
        if (!await db.ReceivingBankAccountVerifications.AnyAsync(x => x.ReceivingBankAccountRevisionId == revision.Id, token))
        {
            db.ReceivingBankAccountVerifications.Add(new ReceivingBankAccountVerification
            {
                ReceivingBankAccountRevisionId = revision.Id, VerifiedByAdminId = actor, VerifiedAtUtc = clock.GetUtcNow(),
                Method = "Synthetic routing fixture review", EvidenceReference = $"SIM:{fixtureId:N}"
            });
            await db.SaveChangesAsync(token);
        }
        var reviewed = await ownership.VerifyPilotAsync(revision.Id, entity.Id, fixtureId, token);
        if (!reviewed.Succeeded) return Result.Failure(reviewed.Error!);
        account.Status = ReceivingBankAccountStatus.Active;
        account.CoordinationToken = Guid.NewGuid();
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return Result.Success("Synthetic routing and ownership verified. No bank was contacted.");
    }

    public async Task<Result> PrepareAsync(Guid operationId, Guid subject, bool refund, decimal? refundAmount, CancellationToken token)
    {
        var actor = await AuthorizeAsync(Permission(refund), token);
        if (actor is null || operationId == Guid.Empty || subject == Guid.Empty)
            return Result.Failure("Pilot evidence preparation is not authorized or the operation identifier is invalid.");
        var target = await TargetAsync(subject, refund, token);
        var amount = refund ? refundAmount.GetValueOrDefault() : target?.Amount ?? 0m;
        if (target is null || amount <= 0m || amount > target.Amount || decimal.Round(amount, 2) != amount)
            return Result.Failure("Select a registered synthetic fixture and valid pilot amount.");

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        var previous = await db.AuditLogs.SingleOrDefaultAsync(x => x.Id == operationId, token);
        var prepared = target with { Amount = amount, PostedAt = clock.GetUtcNow() };
        if (previous is not null)
        {
            var existing = previous.Action == "PilotSettlementPrepared" && previous.EntityName == Evidence &&
                previous.UserId == actor && previous.Changes is { } json ? JsonSerializer.Deserialize<Prepared>(json) : null;
            return existing is not null && (existing with { PostedAt = prepared.PostedAt }) == prepared
                ? Result.Success("Identical pilot evidence was already prepared.")
                : Result.Failure("This operation identifier has different evidence.");
        }
        db.AuditLogs.Add(new AuditLog
        {
            Id = operationId, Action = "PilotSettlementPrepared", EntityName = Evidence, EntityId = subject.ToString(),
            UserId = actor, Changes = JsonSerializer.Serialize(prepared)
        });
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return Result.Success("Synthetic evidence prepared. Verify it before recording the simulated settlement.");
    }

    public async Task<Result> VerifyAsync(Guid operationId, bool refund, CancellationToken token)
    {
        var actor = await AuthorizeAsync(Permission(refund), token);
        if (actor is null || operationId == Guid.Empty) return Result.Failure("Pilot verification is not authorized.");
        var row = await db.AuditLogs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == operationId &&
            x.EntityName == Evidence && x.Action == "PilotSettlementPrepared", token);
        if (row?.Changes is not { } json)
            return Result.Failure("Prepare pilot evidence before verifying it.");
        var evidence = JsonSerializer.Deserialize<Prepared>(json);
        if (evidence is null || evidence.Refund != refund) return Result.Failure("The operation type does not match.");
        var target = await TargetAsync(evidence.Subject, refund, token);
        if (target is null || target.Fixture != evidence.Fixture || target.Currency != evidence.Currency ||
            (refund ? target.Amount < evidence.Amount : target.Amount != evidence.Amount))
            return Result.Failure("The prepared evidence no longer matches the pilot request or refund case.");
        var reference = "SIM:" + Hash(FormattableString.Invariant(
            $"{operationId:N}|{evidence.Subject:N}|{evidence.Fixture:N}|{evidence.Amount:F2}|{evidence.Currency}|{refund}"));
        return refund ? await ApplyRefundAsync(evidence, reference, token) : await ApplyCreditAsync(evidence, reference, token);
    }

    public async Task<Result> UpdateCaseAsync(Guid receiptId, bool markRefundRequired, CancellationToken token)
    {
        if (await AuthorizeAsync(ManualPaymentPermission.ReconcileReceipts, token) is null || receiptId == Guid.Empty)
            return Result.Failure("Pilot reconciliation is not authorized.");
        var requestId = await db.BankReceiptClaims.AsNoTracking()
            .Where(x => x.Id == receiptId && x.SettlementProvenance == SettlementProvenance.PilotSimulated)
            .Select(x => (Guid?)x.ManualPaymentRequestId).SingleOrDefaultAsync(token);
        if (requestId is not { } request || await TargetAsync(request, false, token) is null)
            return Result.Failure("This receipt does not belong to a generated pilot player and fixture.");
        var item = await db.ManualPaymentReconciliationCases.AsNoTracking()
            .SingleOrDefaultAsync(x => x.BankReceiptClaimId == receiptId, token);
        if (!markRefundRequired && item is not null || markRefundRequired && item?.State == ManualPaymentReconciliationState.RefundRequired)
            return Result.Success("The pilot case is already in the requested state.");
        var action = markRefundRequired ? ManualPaymentReconciliationAction.MarkRefundRequired : ManualPaymentReconciliationAction.OpenCase;
        var result = await ((ManualReconciliationService)reconciliation).UpdatePilotCaseAsync(receiptId, action, item?.Version, token);
        return result.Succeeded ? Result.Success("Pilot reconciliation updated. No funds moved.") : result;
    }

    private async Task<Result> ApplyCreditAsync(Prepared evidence, string reference, CancellationToken token)
    {
        async Task<bool> ExistsAsync() => await db.BankReceiptClaims.AnyAsync(x => x.ManualPaymentRequestId == evidence.Subject &&
            x.SettlementProvenance == SettlementProvenance.PilotSimulated && x.NormalizedBankTransactionId == reference, token);
        if (await ExistsAsync()) return Result.Success("Identical simulated credit was already verified.");
        var result = await ((ManualVerificationService)verification).VerifyPilotCreditAsync(evidence.Subject,
            new(reference, evidence.Amount, evidence.Currency, evidence.PostedAt, true), token);
        return result.Succeeded || await ExistsAsync() ? Result.Success("Simulated credit recorded. No funds moved.")
            : Result.Failure(result.Error!);
    }

    private async Task<Result> ApplyRefundAsync(Prepared evidence, string reference, CancellationToken token)
    {
        async Task<bool> ExistsAsync() => await db.ManualPaymentReconciliationEvents.AnyAsync(x =>
            x.ReconciliationCaseId == evidence.Subject && x.NormalizedRefundTransactionReference == reference, token);
        if (await ExistsAsync()) return Result.Success("Identical simulated refund was already recorded.");
        var item = await db.ManualPaymentReconciliationCases.AsNoTracking().SingleAsync(x => x.Id == evidence.Subject, token);
        var result = await ((ManualReconciliationService)reconciliation).RecordPilotRefundAsync(item.BankReceiptClaimId, item.Version,
            new(Institution, Hash(evidence.Fixture.ToString("N")), reference, evidence.Amount, evidence.Currency, evidence.PostedAt, true), token);
        return result.Succeeded || await ExistsAsync() ? Result.Success("Simulated refund recorded. No funds moved.") : result;
    }

    private Task<Prepared?> TargetAsync(Guid subject, bool refund, CancellationToken token)
    {
        var requests = from request in db.ManualPaymentRequests.AsNoTracking()
            join player in db.Players on request.PlayerId equals player.Id
            join fixture in db.PilotReceivingAccountFixtures on request.ReceivingBankAccountRevisionId equals fixture.ReceivingBankAccountRevisionId
            where request.SettlementIntent == SettlementIntent.PilotSimulation &&
                db.UserClaims.Any(x => x.UserId == player.UserId && x.ClaimType == "alphamode.pilot.generated-player" && x.ClaimValue == "1")
            select new { request, fixture };
        if (!refund)
            return requests.Where(x => x.request.Id == subject)
                .Select(x => new Prepared(subject, x.fixture.FixtureId, x.request.ExpectedAmount, x.request.Currency, false, default))
                .SingleOrDefaultAsync(token);
        return (from item in db.ManualPaymentReconciliationCases.AsNoTracking()
                join claim in db.BankReceiptClaims on item.BankReceiptClaimId equals claim.Id
                join request in requests on claim.ManualPaymentRequestId equals request.request.Id
                where item.Id == subject && claim.SettlementProvenance == SettlementProvenance.PilotSimulated
                select new Prepared(subject, request.fixture.FixtureId, claim.CreditedAmount, claim.Currency, true, default))
            .SingleOrDefaultAsync(token);
    }

    private static ManualPaymentPermission Permission(bool refund) =>
        refund ? ManualPaymentPermission.ReconcileReceipts : ManualPaymentPermission.VerifyTransfers;

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
