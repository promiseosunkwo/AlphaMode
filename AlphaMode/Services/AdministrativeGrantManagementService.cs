using System.Data;
using System.Text.Json;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Payments;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;

namespace AlphaMode.Services;

public sealed class AdministrativeGrantManagementService(ApplicationDbContext db, IQualificationAdministrator identity,
    IConfiguration configuration, IWebHostEnvironment? environment = null)
{
    public static IReadOnlyList<string> AvailableGrants { get; } =
        [DatabaseAdministrativeGrantReader.Qualification, DatabaseAdministrativeGrantReader.TestLab,
            DatabaseAdministrativeGrantReader.PilotAdminProvision,
            .. Enum.GetValues<ManualPaymentPermission>().Where(permission => !ManualPaymentAuthorization.UsesAdminRole(permission))
                .Select(DatabaseAdministrativeGrantReader.Financial)];

    public async Task<Result<bool>> SetAsync(string targetId, string grant, bool assign, string reason,
        CancellationToken token = default)
    {
        var administrator = await identity.GetAdministratorIdAsync();
        if (string.IsNullOrWhiteSpace(administrator) ||
            !configuration.GetSection("AdministrativeGrants:Managers").GetChildren().Any(x =>
                string.Equals(x.Value, administrator, StringComparison.Ordinal)))
            return Result<bool>.Failure("Administrative grant management is restricted.");
        if (string.IsNullOrWhiteSpace(targetId) || targetId == administrator ||
            !AvailableGrants.Contains(grant, StringComparer.Ordinal) || string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500)
            return Result<bool>.Failure("Select a different administrator, an approved permission, and a reason.");
        if (grant == DatabaseAdministrativeGrantReader.TestLab &&
            (environment?.IsDevelopment() != true || !configuration.GetValue<bool>("DevelopmentPilot:Enabled") ||
             db.Database.GetDbConnection() is not SqlConnection sql || sql.Database != "AlphaModePilotDb"))
            return Result<bool>.Failure("Test Lab grants are restricted to the Development Pilot.");
        if (grant == DatabaseAdministrativeGrantReader.PilotAdminProvision &&
            (!configuration.GetSection("DevelopmentPilot:AdminProvisioningGrantIssuers").GetChildren()
                .Any(x => string.Equals(x.Value, administrator, StringComparison.Ordinal)) ||
             !await PilotAdminProvisioning.IsPilotAsync(db, environment, configuration, token)))
            return Result<bool>.Failure("Pilot Admin provisioning grants require a designated pilot grant issuer.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        var targetIsAdministrator = await (from member in db.UserRoles
            join role in db.Roles on member.RoleId equals role.Id
            where member.UserId == targetId && role.NormalizedName == "ADMIN"
            select member).AnyAsync(token);
        if (assign && !targetIsAdministrator)
            return Result<bool>.Failure("Only current administrators may receive grants.");
        if (assign && grant == DatabaseAdministrativeGrantReader.PilotAdminProvision &&
            (!await db.Users.AnyAsync(x => x.Id == targetId && x.Email != null &&
                x.Email.EndsWith("@pilot.alphamode.invalid"), token) ||
             !await db.AuditLogs.AnyAsync(x => x.EntityId == targetId && x.EntityName == "ApplicationUser" &&
                x.Action == "PilotAdministratorProvisioned", token)))
            return Result<bool>.Failure("Only audited pilot Admins may receive the provisioning permission.");
        var current = await db.UserClaims.Where(x => x.UserId == targetId && x.ClaimType == DatabaseAdministrativeGrantReader.ClaimType &&
            x.ClaimValue == grant).ToListAsync(token);
        if (assign && current.Count == 0)
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = targetId, ClaimType = DatabaseAdministrativeGrantReader.ClaimType, ClaimValue = grant });
        else if (!assign && current.Count > 0)
            db.UserClaims.RemoveRange(current);
        else
            return Result<bool>.Success(false);
        db.AuditLogs.Add(new AuditLog
        {
            Action = assign ? "AdministrativeGrantAssigned" : "AdministrativeGrantRevoked",
            EntityName = nameof(IdentityUserClaim<string>), EntityId = targetId, UserId = administrator,
            Changes = JsonSerializer.Serialize(new { Grant = grant, Reason = reason.Trim() })
        });
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return Result<bool>.Success(true);
    }
}
