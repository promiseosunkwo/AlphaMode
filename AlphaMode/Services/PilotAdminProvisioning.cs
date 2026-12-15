using System.Data;
using System.Text.Json;
using System.Text.RegularExpressions;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Identity;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Services;

public sealed class PilotAdminProvisioning(ApplicationDbContext db, IWebHostEnvironment environment,
    IConfiguration configuration, IQualificationAdministrator identity, IAdministrativeGrantReader grants,
    UserManager<ApplicationUser> users)
{
    internal const string Provisioned = "PilotAdministratorProvisioned";
    private const string Failed = "PilotAdministratorProvisioningFailed";
    internal const string Catalog = "AlphaModePilotDb";
    private const string Server = @"DESKTOP-A8BADGT\MSSQLSERVER02";

    internal static async Task<bool> IsPilotAsync(ApplicationDbContext db, IWebHostEnvironment? environment,
        IConfiguration configuration, CancellationToken token)
    {
        if (environment?.IsDevelopment() != true || !configuration.GetValue<bool>("DevelopmentPilot:Enabled") ||
            configuration["LeagueQualificationActivation:AllowedCatalog"] != Catalog ||
            configuration["LeagueInvitations:AllowedCatalog"] != Catalog ||
            db.Database.GetDbConnection() is not SqlConnection sql)
            return false;

        var settings = new SqlConnectionStringBuilder(sql.ConnectionString);
        if (settings.DataSource != Server || settings.InitialCatalog != Catalog || !settings.IntegratedSecurity ||
            settings.UserInstance || settings.AttachDBFilename.Length != 0 || settings.FailoverPartner.Length != 0)
            return false;

        var openedHere = sql.State == ConnectionState.Closed;
        if (openedHere) await db.Database.OpenConnectionAsync(token);
        try
        {
            await using var command = sql.CreateCommand();
            command.CommandText = """
                SELECT CASE WHEN DB_NAME() COLLATE Latin1_General_100_BIN2 = @catalog
                    AND CONVERT(sysname, SERVERPROPERTY('ServerName')) COLLATE Latin1_General_100_BIN2 = @server
                    THEN 1 ELSE 0 END
                """;
            command.Parameters.AddWithValue("@catalog", Catalog);
            command.Parameters.AddWithValue("@server", Server);
            return Equals(await command.ExecuteScalarAsync(token), 1);
        }
        finally
        {
            if (openedHere) await db.Database.CloseConnectionAsync();
        }
    }

    public async Task<bool> CanAccessAsync(CancellationToken token = default) =>
        await AuthorizedActorAsync(token) is not null;

    internal async Task<string?> AuthorizedActorAsync(CancellationToken token)
    {
        var actor = await identity.GetAdministratorIdAsync();
        if (actor is null || !await IsPilotAsync(db, environment, configuration, token) ||
            !await grants.HasGrantAsync(actor, DatabaseAdministrativeGrantReader.PilotAdminProvision))
            return null;

        var manager = await users.FindByIdAsync(actor);
        return manager?.Email?.EndsWith("@pilot.alphamode.invalid", StringComparison.Ordinal) == true &&
            await users.IsInRoleAsync(manager, "Admin") && !await users.IsLockedOutAsync(manager) &&
            await db.AuditLogs.AnyAsync(x => x.Action == Provisioned && x.EntityName == nameof(ApplicationUser) &&
                x.EntityId == actor, token) ? actor : null;
    }

    public async Task<Result<string>> ProvisionAsync(string? accountName, string? reason, Guid operationId,
        CancellationToken token = default)
    {
        var actor = await AuthorizedActorAsync(token);
        if (actor is null)
            return Result<string>.Failure("Pilot Admin provisioning is not authorized.");

        accountName = accountName?.Trim().ToLowerInvariant();
        reason = reason?.Trim();
        if (operationId == Guid.Empty || accountName is null || accountName.Length > 48 ||
            !Regex.IsMatch(accountName, @"\Apilot-[a-z0-9]+(?:-[a-z0-9]+)*\z", RegexOptions.CultureInvariant) ||
            string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
            return Result<string>.Failure("Enter a pilot account name and a provisioning reason.");

        var email = accountName + "@pilot.alphamode.invalid";
        var details = JsonSerializer.Serialize(new
        {
            Environment = environment.EnvironmentName, Catalog, Reason = reason, Email = email,
            Outcome = "Provisioned", CorrelationId = operationId
        });
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        try
        {
            await db.Database.ExecuteSqlRawAsync("""
                DECLARE @result int;
                EXEC @result = sp_getapplock @Resource = N'AlphaMode.PilotAdminProvisioning',
                    @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 10000;
                IF @result < 0 THROW 51000, 'Pilot provisioning lock unavailable.', 1;
                """, token);

            if (!await grants.HasGrantAsync(actor, DatabaseAdministrativeGrantReader.PilotAdminProvision))
                return Result<string>.Failure("Pilot Admin provisioning is not authorized.");

            var prior = await db.AuditLogs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == operationId, token);
            if (prior is not null)
                return prior.Action == Provisioned && prior.EntityName == nameof(ApplicationUser) &&
                    prior.UserId == actor && prior.Changes == details && prior.EntityId is { } previousId
                    ? Result<string>.Success(previousId)
                    : Result<string>.Failure("This operation ID is already in use.");

            if (await users.FindByNameAsync(email) is not null || await users.FindByEmailAsync(email) is not null)
                throw new ProvisioningRejected("This pilot username or email already exists.");

            var account = new ApplicationUser
            {
                UserName = email, Email = email, GamerTag = accountName,
                FirstName = "Pilot", LastName = "Administrator", LockoutEnabled = true,
                LockoutEnd = DateTimeOffset.MaxValue
            };
            if (!(await users.CreateAsync(account)).Succeeded ||
                !(await users.AddToRoleAsync(account, "Admin")).Succeeded)
                throw new ProvisioningRejected("Identity could not create the pilot Admin.");

            db.AuditLogs.Add(NewAudit(Provisioned, account.Id, details));
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return Result<string>.Success(account.Id);
        }
        catch (ProvisioningRejected ex)
        {
            return await RejectAsync(ex.Message);
        }
        catch (Exception ex) when (ex is DbUpdateException or SqlException or InvalidOperationException)
        {
            return await RejectAsync("The provisioning operation could not be completed.");
        }

        AuditLog NewAudit(string action, string? accountId, string changes) => new()
        {
            Id = operationId, Action = action, EntityName = nameof(ApplicationUser), EntityId = accountId,
            UserId = actor, Changes = changes
        };

        async Task<Result<string>> RejectAsync(string message)
        {
            await transaction.RollbackAsync(token);
            await transaction.DisposeAsync();
            db.ChangeTracker.Clear();
            db.AuditLogs.Add(new AuditLog
            {
                Action = Failed, EntityName = nameof(ApplicationUser), UserId = actor,
                Changes = JsonSerializer.Serialize(new
                {
                    Environment = environment.EnvironmentName, Catalog, Reason = reason, Outcome = message, CorrelationId = operationId
                })
            });
            await db.SaveChangesAsync(token);
            return Result<string>.Failure(message);
        }
    }

    private sealed class ProvisioningRejected(string message) : Exception(message);
}
