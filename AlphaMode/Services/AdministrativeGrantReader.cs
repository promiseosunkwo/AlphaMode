using AlphaMode.Application.Leagues;
using AlphaMode.Application.Payments;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Services;

public interface IAdministrativeGrantReader
{
    Task<bool> HasGrantAsync(string administratorId, string grant);
}

public sealed class DatabaseAdministrativeGrantReader(ApplicationDbContext db) : IAdministrativeGrantReader
{
    public const string ClaimType = "alphamode.administrative-grant";
    public const string Qualification = "League.Qualification";
    public const string TestLab = "Development.TestLab";
    public const string PilotAdminProvision = "Development.PilotAdminProvision";
    public static string Financial(ManualPaymentPermission permission) => "Payments." + permission;
    public static bool RequiresQualificationGrant(LeaguePermission permission) =>
        permission is LeaguePermission.RunQualification or LeaguePermission.ReviewQualification;

    public Task<bool> HasGrantAsync(string administratorId, string grant) =>
        db.UserClaims.AsNoTracking().AnyAsync(x => x.UserId == administratorId && x.ClaimType == ClaimType && x.ClaimValue == grant);
}
