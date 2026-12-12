using AlphaMode.Application.Payments.Services;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.BackgroundServices;

public sealed class ManualPaymentExpiryWorker(IServiceScopeFactory scopes, IConfiguration configuration,
    ILogger<ManualPaymentExpiryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        const string prefix = "ManualPaymentExpiry:";
        if (!configuration.GetValue<bool>(prefix + "Enabled"))
        {
            logger.LogInformation("Manual payment expiry worker enabled={Enabled}.", false);
            return;
        }
        var allowed = configuration[prefix + "AllowedCatalog"];
        var size = Math.Clamp(configuration.GetValue(prefix + "BatchSize", 50), 1, 100);
        var interval = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue(prefix + "IntervalSeconds", 60), 5, 3600));
        DateTimeOffset? lastSuccess = null;
        DateTimeOffset? lastFailure = null;
        var started = false;
        try
        {
            do
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    if (db.Database.GetDbConnection() is not SqlConnection sql || string.IsNullOrWhiteSpace(allowed) ||
                        !string.Equals(new SqlConnectionStringBuilder(sql.ConnectionString).InitialCatalog, allowed, StringComparison.Ordinal))
                    {
                        logger.LogWarning("Manual payment expiry worker enabled={Enabled}. The configured catalog is not explicitly allowed.", false);
                        return;
                    }
                    if (!started)
                    {
                        logger.LogInformation("Manual payment expiry worker enabled={Enabled}, batch size {BatchSize}, interval {IntervalSeconds} seconds.",
                            true, size, interval.TotalSeconds);
                        started = true;
                    }
                    var batch = scope.ServiceProvider.GetRequiredService<ManualPaymentExpiryBatch>();
                    var result = await batch.RunAsync(size, stoppingToken);
                    var completed = DateTimeOffset.UtcNow;
                    if (result.Failed > 0) lastFailure = completed;
                    if (result.Failed == 0 && result.Deferred == 0) lastSuccess = completed;
                    var level = result.Failed > 0 || result.Deferred > 0 ? LogLevel.Warning : LogLevel.Information;
                    logger.Log(level, "Manual payment expiry cycle at {CycleAtUtc}. Last successful cycle {LastSuccessfulCycleUtc}; " +
                        "last failure {LastFailureUtc}; requests examined {RequestsExamined}; requests expired {RequestsExpired}; " +
                        "items processed {ItemsProcessed}; scopes deferred {ScopesDeferred}; scopes failed {ScopesFailed}; " +
                        "due requests {DueRequests}; backlog capped {BacklogCapped}.",
                        completed, lastSuccess, lastFailure, result.RequestsExamined, result.RequestsExpired,
                        result.Processed, result.Deferred, result.Failed, result.DueRequests, result.DueRequestsCapped);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    lastFailure = DateTimeOffset.UtcNow;
                    logger.LogWarning("Manual payment expiry batch failed with {ErrorType} at {LastFailureUtc}. Last successful cycle {LastSuccessfulCycleUtc}.",
                        ex.GetType().Name, lastFailure, lastSuccess);
                }

                await Task.Delay(interval, stoppingToken);
            } while (!stoppingToken.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
