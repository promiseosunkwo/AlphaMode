using System.Data;
using System.Net;
using System.Text.Json;
using AlphaMode.Application.Common.Models;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Identity;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Services;

public sealed class PilotAdminOnboarding(ApplicationDbContext db, UserManager<ApplicationUser> users,
    PilotAdminProvisioning provisioning, IAdministrativeGrantReader grants, IWebHostEnvironment environment,
    IConfiguration configuration, IHttpContextAccessor http)
{
    public const string RatePolicy = "PilotAdminOnboarding";
    public const string ManagerPath = "/admin/pilot-admin-onboarding";
    public const string RedeemPath = "/pilot-admin-onboarding";
    private const string Issued = "PilotAdminOnboardingIssued";
    private const string Revoked = "PilotAdminOnboardingRevoked";
    private const string Activated = "PilotAdminOnboardingActivated";
    private const string InvalidCode = "The onboarding code is invalid, expired, or unavailable.";

    private bool IsPrivateHttps => http.HttpContext is { Request.IsHttps: true, Connection.RemoteIpAddress: { } address } &&
        IPAddress.IsLoopback(address);

    public async Task<bool> CanManageAsync(CancellationToken token = default) =>
        IsPrivateHttps && await provisioning.AuthorizedActorAsync(token) is not null;

    public async Task<bool> CanRedeemAsync(CancellationToken token = default) =>
        IsPrivateHttps && await PilotAdminProvisioning.IsPilotAsync(db, environment, configuration, token);

    public async Task<Result<string>> IssueAsync(string? targetId, bool privateHandoffConfirmed, CancellationToken token = default) =>
        await ChangeInvitationAsync(targetId, issue: true, privateHandoffConfirmed, token);

    public async Task<Result<string>> RevokeAsync(string? targetId, CancellationToken token = default) =>
        await ChangeInvitationAsync(targetId, issue: false, privateHandoffConfirmed: false, token);

    private async Task<Result<string>> ChangeInvitationAsync(string? targetId, bool issue, bool privateHandoffConfirmed,
        CancellationToken token)
    {
        var actor = IsPrivateHttps ? await provisioning.AuthorizedActorAsync(token) : null;
        if (actor is null)
            return Result<string>.Failure("Pilot onboarding management is not authorized.");
        if (string.IsNullOrWhiteSpace(targetId) || targetId.Length > 450 || targetId == actor)
            return Result<string>.Failure("Select a different eligible pilot Admin.");
        if (issue && !privateHandoffConfirmed)
            return Result<string>.Failure("Confirm the approved private handoff before issuing a code.");

        return await UpdateInvitationAsync(actor, targetId, issue, token);
    }

    internal Task<Result<string>> UpdateInvitationAsync(string actor, string targetId, bool issue, CancellationToken token) =>
        InTransactionAsync(async () =>
        {
            if (!await grants.HasGrantAsync(actor, DatabaseAdministrativeGrantReader.PilotAdminProvision))
                return Result<string>.Failure("Pilot onboarding management is not authorized.");
            var account = await GetPendingAccountAsync(targetId, token);
            if (account is null)
                return Result<string>.Failure("Select a different eligible pilot Admin.");

            // A new stamp invalidates every previously issued code for this account, including on revocation.
            if (!(await users.UpdateSecurityStampAsync(account)).Succeeded)
                return Result<string>.Failure("The onboarding invitation could not be updated.");
            var entry = NewAudit(issue ? Issued : Revoked, account.Id, actor);
            var code = issue
                ? await users.GenerateUserTokenAsync(account, PilotAdminOnboardingTokenProvider.ProviderName, Purpose(entry.Id))
                : null;
            db.AuditLogs.Add(entry);
            return Result<string>.Success(code is null ? "" : $"{entry.Id:N}.{code}");
        }, token);

    public async Task<Result<string>> RedeemAsync(string? targetId, string? code, string? password,
        CancellationToken token = default)
    {
        if (!await CanRedeemAsync(token) || string.IsNullOrWhiteSpace(targetId) || targetId.Length > 450 ||
            string.IsNullOrEmpty(password) || password.Length > 100 || code is not { Length: > 33 and <= 4096 } ||
            code[32] != '.' || !Guid.TryParseExact(code[..32], "N", out var issueId))
            return Result<string>.Failure(InvalidCode);

        return await RedeemInvitationAsync(targetId, issueId, code[33..], password, token);
    }

    internal Task<Result<string>> RedeemInvitationAsync(string targetId, Guid issueId, string secret, string password,
        CancellationToken token) => InTransactionAsync(async () =>
    {
        var account = await GetPendingAccountAsync(targetId, token);
        var invitation = await db.AuditLogs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == issueId &&
            x.Action == Issued && x.EntityName == nameof(ApplicationUser) && x.EntityId == targetId, token);
        if (account is null || invitation?.UserId is not { } issuer ||
            !await grants.HasGrantAsync(issuer, DatabaseAdministrativeGrantReader.PilotAdminProvision) ||
            !await users.VerifyUserTokenAsync(account, PilotAdminOnboardingTokenProvider.ProviderName, Purpose(issueId), secret))
            return Result<string>.Failure(InvalidCode);

        var added = await users.AddPasswordAsync(account, password);
        if (!added.Succeeded)
            return Result<string>.Failure("The password was not accepted. Check the pilot password requirements and try again.");
        if (!(await users.UpdateSecurityStampAsync(account)).Succeeded ||
            !(await users.SetLockoutEndDateAsync(account, null)).Succeeded)
            return Result<string>.Failure("The onboarding operation could not be completed.");

        db.AuditLogs.Add(NewAudit(Activated, account.Id, account.Id, issueId));
        return Result<string>.Success(account.Id);
    }, token);

    private async Task<ApplicationUser?> GetPendingAccountAsync(string id, CancellationToken token)
    {
        var account = await users.FindByIdAsync(id);
        return account is { LockoutEnabled: true, LockoutEnd: { } end } && end == DateTimeOffset.MaxValue &&
            account.Email?.EndsWith("@pilot.alphamode.invalid", StringComparison.Ordinal) == true &&
            await users.IsInRoleAsync(account, "Admin") && !await users.HasPasswordAsync(account) &&
            await db.AuditLogs.AnyAsync(x => x.Action == PilotAdminProvisioning.Provisioned &&
                x.EntityName == nameof(ApplicationUser) && x.EntityId == id, token) &&
            !await db.AuditLogs.AnyAsync(x => x.Action == Activated &&
                x.EntityName == nameof(ApplicationUser) && x.EntityId == id, token) ? account : null;
    }

    private async Task<Result<string>> InTransactionAsync(Func<Task<Result<string>>> operation, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        try
        {
            await db.Database.ExecuteSqlRawAsync("""
                DECLARE @result int;
                EXEC @result = sp_getapplock @Resource = N'AlphaMode.PilotAdminProvisioning',
                    @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 10000;
                IF @result < 0 THROW 51000, 'Pilot onboarding lock unavailable.', 1;
                """, token);
            db.ChangeTracker.Clear();
            var result = await operation();
            if (result.Succeeded)
            {
                await db.SaveChangesAsync(token);
                await transaction.CommitAsync(token);
            }
            else
                await transaction.RollbackAsync(token);
            return result;
        }
        catch (Exception ex) when (ex is SqlException or DbUpdateException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Result<string>.Failure("The onboarding operation could not be completed.");
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    private static string Purpose(Guid issueId) => $"PilotAdminActivation:{issueId:N}";

    private static AuditLog NewAudit(string action, string accountId, string actor, Guid? issueId = null) => new()
    {
        Action = action, EntityName = nameof(ApplicationUser), EntityId = accountId, UserId = actor,
        Changes = JsonSerializer.Serialize(new { Environment = "Development", Catalog = PilotAdminProvisioning.Catalog, IssueId = issueId })
    };
}
