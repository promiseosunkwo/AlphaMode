using AlphaMode.Application.Leagues;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.BackgroundServices;

public sealed class LeagueInvitationWorker(IServiceScopeFactory scopes, IConfiguration configuration,
    ILogger<LeagueInvitationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue<bool>("LeagueInvitations:Enabled")) return;
        var allowed = configuration["LeagueInvitations:AllowedCatalog"];
        if (string.IsNullOrWhiteSpace(allowed)) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                if (db.Database.GetDbConnection() is not SqlConnection connection ||
                    !string.Equals(new SqlConnectionStringBuilder(connection.ConnectionString).InitialCatalog, allowed, StringComparison.Ordinal))
                {
                    logger.LogWarning("League invitation worker requires an exact authorized database catalog.");
                    return;
                }
                var result = await scope.ServiceProvider.GetRequiredService<LeagueQualificationService>().ProcessInvitationBatchAsync(stoppingToken);
                if (result != new LeagueQualificationService.InvitationBatchOutcome(0, 0, 0, 0, 0))
                    logger.LogInformation("Qualification invitation processing expired {Expired}, issued {Issued}, deferred {Deferred}, blocked {Blocked}, failed {Failed}.",
                        result.Expired, result.Issued, result.Deferred, result.Blocked, result.Failed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception)
            {
                logger.LogWarning("League invitation processing failed with {ErrorType}. Pending work will be retried.", exception.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
