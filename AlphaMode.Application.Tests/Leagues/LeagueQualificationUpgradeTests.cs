using AlphaMode.Application.Leagues;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AlphaMode.Application.Tests.Leagues;

public sealed partial class LeagueSchemaSqlServerTests
{
    [LeagueSqlFact]
    public async Task QualificationUpgradePreservesLegacyRunAndSupportsRevision()
    {
        var server = Environment.GetEnvironmentVariable(ServerVariable);
        Assert.True(server is not null && server.StartsWith(@".\", StringComparison.Ordinal));
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = server, InitialCatalog = $"AlphaModeQualificationUpgradeTest_{Guid.NewGuid():N}",
            IntegratedSecurity = true, TrustServerCertificate = true
        };
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection.ConnectionString).Options;
        await using var db = new ApplicationDbContext(options);
        try
        {
            await db.GetService<IMigrator>().MigrateAsync("20261211202845_AddManualPaymentReconciliation");
            var (season, tier, _, registrations) = await SeedRosterAsync(db);
            var rule = new QualificationRule
            {
                LeagueSeasonId = season.Id, LeagueTierId = tier.Id, SourceTournamentId = tier.TournamentId,
                FirstRank = 1, LastRank = 2, Revision = 1
            };
            db.QualificationRules.Add(rule);
            await db.SaveChangesAsync();
            var runId = Guid.NewGuid();
            var operation = Guid.NewGuid();
            var timestamp = DateTimeOffset.UtcNow;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.LeagueQualificationRuns (Id, QualificationRuleId, OperationId, SourceFinalizedAtUtc, CapturedAtUtc)
                VALUES ({runId}, {rule.Id}, {operation}, {timestamp}, {timestamp})
                """);
            var candidateId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.LeagueQualificationCandidates (Id, LeagueQualificationRunId, PlayerId, Rank, Sequence)
                VALUES ({candidateId}, {runId}, {registrations[0].PlayerId}, 1, 1)
                """);
            await db.GetService<IMigrator>().MigrateAsync();
            var run = await db.LeagueQualificationRuns.SingleAsync();
            Assert.Equal(runId, run.Id);
            Assert.Equal(operation, run.OperationId);
            Assert.Equal(timestamp, run.CapturedAtUtc);
            Assert.Equal(LeagueQualificationRunState.ReviewRequired, run.State);
            Assert.Equal(1, run.RunRevision);
            Assert.True(run.IsCurrent);
            Assert.NotEmpty(run.Version);
            Assert.Equal(candidateId, (await db.LeagueQualificationCandidates.SingleAsync()).Id);
            Assert.Empty(await db.LeagueQualificationDisputes.ToListAsync());
            Assert.Empty(await db.LeagueQualificationPlayoffRounds.ToListAsync());
            Assert.Empty(await db.LeagueQualificationPlayoffEntrants.ToListAsync());

            run.IsCurrent = false;
            run.State = LeagueQualificationRunState.Superseded;
            db.LeagueQualificationRuns.Add(new()
            {
                QualificationRuleId = rule.Id, OperationId = Guid.NewGuid(), IsCurrent = true, RunRevision = 2,
                SourceFinalizedAtUtc = timestamp, CapturedAtUtc = timestamp,
                State = LeagueQualificationRunState.Captured, FingerprintVersion = 1, SourceFingerprint = new string('A', 64)
            });
            // Release filtered uniqueness before inserting the new current run.
            var replacement = db.ChangeTracker.Entries<LeagueQualificationRun>().Single(x => x.Entity.RunRevision == 2).Entity;
            db.Entry(replacement).State = EntityState.Detached;
            await db.SaveChangesAsync();
            db.LeagueQualificationRuns.Add(replacement);
            await db.SaveChangesAsync();
            Assert.Equal(2, await db.LeagueQualificationRuns.CountAsync());
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }
        finally
        {
            SqlConnection.ClearPool((SqlConnection)db.Database.GetDbConnection());
            await db.Database.EnsureDeletedAsync();
        }
    }
}
