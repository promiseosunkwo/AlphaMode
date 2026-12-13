using System.Data;
using System.Diagnostics;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AlphaMode.Infrastructure.Persistence;

public sealed class SqlServerResultTransaction(IServiceScopeFactory scopes, ILogger<SqlServerResultTransaction> logger) : IResultTransaction
{
    private const int Attempts = 3;

    public Task<Result> ExecuteMatchAsync(Guid matchId, bool rating,
        Func<IServiceProvider, CancellationToken, Task<Result>> command, CancellationToken cancellationToken = default) =>
        ExecuteAsync(matchId, null, null, rating, command, cancellationToken);

    public Task<Result> ExecuteTournamentAsync(Guid tournamentId,
        Func<IServiceProvider, CancellationToken, Task<Result>> command, CancellationToken cancellationToken = default) =>
        tournamentId == Guid.Empty ? Task.FromResult(Result.Failure("Tournament is required.")) :
            ExecuteAsync(null, tournamentId, null, false, command, cancellationToken);

    public Task<Result> ExecuteGameAsync(Guid gameId,
        Func<IServiceProvider, CancellationToken, Task<Result>> command, CancellationToken cancellationToken = default) =>
        gameId == Guid.Empty ? Task.FromResult(Result.Failure("Game is required.")) :
            ExecuteAsync(null, null, gameId, true, command, cancellationToken);

    private async Task<Result> ExecuteAsync(Guid? matchId, Guid? standaloneTournament, Guid? standaloneGame, bool rating,
        Func<IServiceProvider, CancellationToken, Task<Result>> command, CancellationToken token)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var started = Stopwatch.GetTimestamp();
            var gameWait = TimeSpan.Zero;
            var committing = false;
            try
            {
                var route = matchId.HasValue ? await db.Matches.AsNoTracking().Where(m => m.Id == matchId)
                    .Select(m => new { m.TournamentId, m.GameId }).SingleOrDefaultAsync(token) : null;
                if (matchId.HasValue && route?.TournamentId is null)
                    return Result.Failure("Tournament match not found.");

                var tournamentId = route?.TournamentId ?? standaloneTournament;
                var seasonId = tournamentId.HasValue ? await db.LeagueTiers.AsNoTracking().Where(x => x.TournamentId == tournamentId)
                    .Select(x => (Guid?)x.LeagueSeasonId).SingleOrDefaultAsync(token) : null;
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                db.OwnsCoordinatedResultTransaction = true;
                if (seasonId is Guid season)
                    await AcquireAsync(db, LeagueLockResource.Season(season), token);
                if (tournamentId is Guid tournament)
                {
                    await AcquireAsync(db, LeagueLockResource.TournamentRegistration(tournament), token);
                    var currentSeason = await db.LeagueTiers.AsNoTracking().Where(x => x.TournamentId == tournament)
                        .Select(x => (Guid?)x.LeagueSeasonId).SingleOrDefaultAsync(token);
                    if (currentSeason != seasonId) return Result.Failure("League linkage changed. Refresh and retry.");
                }

                var gameId = standaloneGame ?? route?.GameId;
                if (rating && gameId is Guid game)
                {
                    var waiting = Stopwatch.GetTimestamp();
                    try { await AcquireAsync(db, $"AlphaMode:EloGame:{game:N}", token); }
                    finally { gameWait = Stopwatch.GetElapsedTime(waiting); }
                    db.LockedRatingGame = game;
                }

                if (matchId.HasValue)
                {
                    var match = await db.Matches.AsNoTracking().Where(m => m.Id == matchId)
                        .Select(m => new { m.TournamentId, m.GameId, m.PlayerOneId, m.PlayerTwoId }).SingleOrDefaultAsync(token);
                    if (match is null || match.TournamentId != route!.TournamentId || match.GameId != route.GameId)
                        return Result.Failure("Match ownership changed. Refresh and retry.");
                    if (rating)
                    {
                        foreach (var player in new[] { match.PlayerOneId, match.PlayerTwoId }.OfType<Guid>().Distinct().Order())
                            await db.Database.SqlQuery<Guid>($"SELECT [Id] AS [Value] FROM dbo.Players WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {player}")
                                .ToListAsync(token);
                    }
                }

                var result = await command(scope.ServiceProvider, token);
                if (!result.Succeeded) return result;
                committing = true;
                await transaction.CommitAsync(token);
                return result;
            }
            catch (Exception ex) when (!committing && IsRetryable(ex) && !token.IsCancellationRequested)
            {
                if (attempt >= Attempts) return Result.Failure("The result is busy. Refresh and try again.");
            }
            finally
            {
                logger.LogInformation("Result transaction attempt {Attempt}: elapsed {ElapsedMs:F1} ms, game lock wait {WaitMs:F1} ms.",
                    attempt, Stopwatch.GetElapsedTime(started).TotalMilliseconds, gameWait.TotalMilliseconds);
            }
            await Task.Delay(TimeSpan.FromMilliseconds(40 * attempt), token);
        }
    }

    private static async Task AcquireAsync(ApplicationDbContext db, string resource, CancellationToken token)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive',
                @LockOwner = 'Transaction', @LockTimeout = 3000;
            IF @result IN (-1, -3) THROW 51007, 'Result lock is busy.', 1;
            IF @result < 0 THROW 51008, 'Result lock could not be acquired.', 1;
            """, token);
    }

    private static bool IsRetryable(Exception exception) =>
        exception is SqlException sql ? sql.Number is 1205 or 1222 or 51007 :
        exception is DbUpdateException { InnerException: SqlException inner } && inner.Number is 1205 or 1222 or 51007;
}
