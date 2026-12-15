using AlphaMode.Application.Leagues.Interfaces;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Services;

public sealed class DevelopmentLeagueQualificationActivationGate(
    IWebHostEnvironment environment, IConfiguration configuration, ApplicationDbContext db) : ILeagueQualificationActivationGate
{
    public async Task<string?> GetBlockAsync(CancellationToken token)
    {
        if (!environment.IsDevelopment())
            return "Qualification activation is available only in Development.";
        if (!configuration.GetValue<bool>("LeagueQualificationActivation:Enabled"))
            return "Qualification activation is disabled.";
        var approved = configuration["LeagueQualificationActivation:AllowedCatalog"];
        if (string.IsNullOrWhiteSpace(approved) ||
            db.Database.GetDbConnection() is not SqlConnection sql ||
            !string.Equals(sql.Database, approved, StringComparison.Ordinal) ||
            !string.Equals(new SqlConnectionStringBuilder(sql.ConnectionString).InitialCatalog, approved, StringComparison.Ordinal))
            return "Qualification activation requires the exact approved SQL Server catalog.";
        if ((await db.Database.GetPendingMigrationsAsync(token)).Any())
            return "Apply all pending migrations before activating a qualification season.";
        return null;
    }
}
