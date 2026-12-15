using System.Text.Json;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Payments.Services;

public sealed record OwnershipRevisionOption(Guid Id, string Nickname, int Revision, string AccountEnding, string Currency);
public sealed record OwnershipEntityOption(Guid Id, string LegalName, string RegistryCode);
public sealed record OwnershipHistoryItem(Guid Id, Guid RevisionId, string Account, int Revision, string Entity, string Verifier,
    DateTimeOffset VerifiedAt, string Method, string EvidenceReference, DateTimeOffset? RevokedAt, string? RevokedBy, string? RevocationReason);
public sealed record OwnershipWorkspace(IReadOnlyList<OwnershipRevisionOption> Revisions, IReadOnlyList<OwnershipEntityOption> Entities,
    IReadOnlyList<OwnershipHistoryItem> History);

public sealed class ReceivingAccountOwnershipService(IApplicationDbContext db, IManualPaymentAuthorization authorization, TimeProvider clock)
{
    public async Task<Result<OwnershipWorkspace>> ReadAsync(CancellationToken token = default)
    {
        if (await ActorAsync() is null) return Result<OwnershipWorkspace>.Failure("Access denied.");
        var revisions = await (from revision in db.ReceivingBankAccountRevisions.AsNoTracking()
            join account in db.ReceivingBankAccounts.AsNoTracking() on revision.ReceivingBankAccountId equals account.Id
            join bankCheck in db.ReceivingBankAccountVerifications.AsNoTracking() on revision.Id equals bankCheck.ReceivingBankAccountRevisionId
            orderby account.Nickname, revision.RevisionNumber descending, revision.Id
            select new { revision.Id, account.Nickname, revision.RevisionNumber, revision.AccountNumber, revision.Currency }).ToListAsync(token);
        var entities = await db.PaymentOperatingEntities.AsNoTracking().OrderBy(x => x.LegalName).ThenBy(x => x.Id)
            .Select(x => new OwnershipEntityOption(x.Id, x.LegalName, x.RegistryCode)).ToListAsync(token);
        var history = await (from entry in db.ReceivingAccountOwnershipVerifications.AsNoTracking()
            join revision in db.ReceivingBankAccountRevisions on entry.ReceivingBankAccountRevisionId equals revision.Id
            join account in db.ReceivingBankAccounts on revision.ReceivingBankAccountId equals account.Id
            join entity in db.PaymentOperatingEntities on entry.OperatingEntityId equals entity.Id
            orderby entry.VerifiedAtUtc descending, entry.Id
            select new OwnershipHistoryItem(entry.Id, revision.Id, account.Nickname, revision.RevisionNumber, entity.LegalName,
                entry.VerifiedByAdminId, entry.VerifiedAtUtc, entry.Method, entry.EvidenceReference, entry.RevokedAtUtc,
                entry.RevokedByAdminId, entry.RevocationReason)).ToListAsync(token);
        return Result<OwnershipWorkspace>.Success(new(revisions.Select(x => new OwnershipRevisionOption(x.Id, x.Nickname,
            x.RevisionNumber, x.AccountNumber[^Math.Min(4, x.AccountNumber.Length)..], x.Currency)).ToArray(), entities, history));
    }

    public async Task<Result<Guid>> AddEntityAsync(string legalName, string registryCode, CancellationToken token = default)
    {
        var actor = await ActorAsync();
        if (actor is null) return Result<Guid>.Failure("Access denied.");
        legalName = legalName.Trim();
        registryCode = registryCode.Trim().ToUpperInvariant();
        if (legalName.Length is < 1 or > 200 || registryCode.Length is < 1 or > 100)
            return Result<Guid>.Failure("Enter the operating entity's legal name and unique registry identifier.");
        if (await db.PaymentOperatingEntities.AnyAsync(x => x.RegistryCode == registryCode, token))
            return Result<Guid>.Failure("That operating-entity identity already exists.");
        var entity = new PaymentOperatingEntity { LegalName = legalName, RegistryCode = registryCode };
        db.PaymentOperatingEntities.Add(entity);
        Audit(actor, nameof(PaymentOperatingEntity), entity.Id, "PaymentOperatingEntityCreated", new { entity.RegistryCode });
        return await SaveAsync(entity.Id, token);
    }

    public async Task<Result<Guid>> VerifyAsync(Guid revisionId, Guid entityId, string method, string evidence, CancellationToken token = default)
    {
        return await VerifyCoreAsync(revisionId, entityId, method, evidence, false, token);
    }

    internal Task<Result<Guid>> VerifyPilotAsync(Guid revisionId, Guid entityId, Guid fixtureId, CancellationToken token) =>
        VerifyCoreAsync(revisionId, entityId, "Synthetic fixture ownership review", $"SIM:{fixtureId:N}", true, token);

    private async Task<Result<Guid>> VerifyCoreAsync(Guid revisionId, Guid entityId, string method, string evidence,
        bool simulated, CancellationToken token)
    {
        var actor = await ActorAsync();
        if (actor is null) return Result<Guid>.Failure("Access denied.");
        if (await db.PilotReceivingAccountFixtures.AnyAsync(x => x.ReceivingBankAccountRevisionId == revisionId, token) != simulated)
            return Result<Guid>.Failure("Use the ownership verification workflow for this account revision.");
        method = method.Trim();
        evidence = evidence.Trim();
        if (method.Length is < 1 or > 300 || evidence.Length is < 1 or > 200)
            return Result<Guid>.Failure("Enter independent verification method and evidence reference.");
        var revision = await db.ReceivingBankAccountRevisions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == revisionId, token);
        if (revision is null || !await db.ReceivingBankAccountVerifications.AnyAsync(x => x.ReceivingBankAccountRevisionId == revisionId, token))
            return Result<Guid>.Failure("Verify the bank account revision before attesting its operating-entity ownership.");
        if (!await db.PaymentOperatingEntities.AnyAsync(x => x.Id == entityId, token))
            return Result<Guid>.Failure("Select an existing operating entity.");
        if (await db.ReceivingAccountOwnershipVerifications.AnyAsync(x => x.ReceivingBankAccountRevisionId == revisionId &&
            x.RevokedAtUtc == null, token))
            return Result<Guid>.Failure("Revoke the current ownership record before reverifying.");
        var verification = new ReceivingAccountOwnershipVerification
        {
            ReceivingBankAccountRevisionId = revisionId, OperatingEntityId = entityId, VerifiedByAdminId = actor,
            Method = method, EvidenceReference = evidence, VerifiedAtUtc = clock.GetUtcNow()
        };
        db.ReceivingAccountOwnershipVerifications.Add(verification);
        Audit(actor, nameof(ReceivingAccountOwnershipVerification), verification.Id, "ReceivingAccountOwnershipVerified", new { revisionId, entityId });
        return await SaveAsync(verification.Id, token);
    }

    public async Task<Result<Guid>> RevokeAsync(Guid id, string reason, CancellationToken token = default)
    {
        var actor = await ActorAsync();
        if (actor is null) return Result<Guid>.Failure("Access denied.");
        reason = reason.Trim();
        if (reason.Length is < 1 or > 500) return Result<Guid>.Failure("Enter a revocation reason.");
        var verification = await db.ReceivingAccountOwnershipVerifications.SingleOrDefaultAsync(x => x.Id == id, token);
        if (verification is null || verification.RevokedAtUtc != null)
            return Result<Guid>.Failure("The active verification was not found.");
        verification.RevokedAtUtc = clock.GetUtcNow();
        verification.RevokedByAdminId = actor;
        verification.RevocationReason = reason;
        Audit(actor, nameof(ReceivingAccountOwnershipVerification), verification.Id, "ReceivingAccountOwnershipRevoked", new { Reason = reason });
        return await SaveAsync(verification.Id, token);
    }

    // Financial approval and finalization must read again within their serializable transactions.
    internal static async Task<Guid?> FindCompatibleEntityAsync(IApplicationDbContext db, Guid originalRevision,
        Guid? destinationRevision, CancellationToken token)
    {
        var ids = destinationRevision.HasValue ? new[] { originalRevision, destinationRevision.Value } : [originalRevision];
        var current = await (from verification in db.ReceivingAccountOwnershipVerifications.AsNoTracking()
            join revision in db.ReceivingBankAccountRevisions on verification.ReceivingBankAccountRevisionId equals revision.Id
            where ids.Contains(revision.Id) && verification.RevokedAtUtc == null && revision.Currency == "NGN"
            select new { revision.Id, verification.OperatingEntityId }).ToListAsync(token);
        return current.Count == ids.Distinct().Count() && current.Select(x => x.OperatingEntityId).Distinct().Count() == 1
            ? current[0].OperatingEntityId : null;
    }

    private Task<string?> ActorAsync() => authorization.GetAuthorizedActorIdAsync(ManualPaymentPermission.VerifyOperatingEntityOwnership);

    private void Audit(string actor, string entity, Guid id, string action, object detail) => db.AuditLogs.Add(new AuditLog
    {
        UserId = actor, EntityName = entity, EntityId = id.ToString(), Action = action, Changes = JsonSerializer.Serialize(detail)
    });

    private async Task<Result<Guid>> SaveAsync(Guid id, CancellationToken token)
    {
        try
        {
            await db.SaveChangesAsync(token);
            return Result<Guid>.Success(id);
        }
        catch (DbUpdateException)
        {
            return Result<Guid>.Failure("The operating-entity record changed or conflicts with another verification. Reload and retry.");
        }
    }
}
