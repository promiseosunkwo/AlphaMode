using System.Data;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Leagues.Interfaces;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace AlphaMode.Infrastructure.Persistence;

public sealed class SqlServerLeagueTransaction(ApplicationDbContext context) : ILeagueTransaction
{
    private const int LockUnavailable = 51001;

    public Task<Result<T>> ExecuteAsync<T>(Guid seasonId, IReadOnlyCollection<Guid> tournamentIds,
        Func<CancellationToken, Task<Result<T>>> operation, CancellationToken cancellationToken = default) =>
        ExecuteWithIsolationAsync(seasonId, tournamentIds, operation, IsolationLevel.ReadCommitted, cancellationToken);

    public Task<Result<T>> ExecuteSerializableAsync<T>(Guid seasonId, IReadOnlyCollection<Guid> tournamentIds,
        Func<CancellationToken, Task<Result<T>>> operation, CancellationToken cancellationToken = default) =>
        ExecuteWithIsolationAsync(seasonId, tournamentIds, operation, IsolationLevel.Serializable, cancellationToken);

    private async Task<Result<T>> ExecuteWithIsolationAsync<T>(Guid seasonId, IReadOnlyCollection<Guid> tournamentIds,
        Func<CancellationToken, Task<Result<T>>> operation, IsolationLevel isolation, CancellationToken cancellationToken)
    {
        if (seasonId == Guid.Empty || tournamentIds.Any(id => id == Guid.Empty))
            return Result<T>.Failure("A league season and valid tournament identifiers are required.");

        if (MembershipLockScope.HasLock || context.Database.CurrentTransaction is not null ||
            System.Transactions.Transaction.Current is not null)
            return Result<T>.Failure("A league transaction must acquire the season lock before any tournament locks.");

        var orderedTournamentIds = tournamentIds.Distinct().Order().ToArray();
        using var lockScope = MembershipLockScope.EnterLeague();
        await using var transaction = await context.Database.BeginTransactionAsync(isolation, cancellationToken);
        try
        {
            await AcquireAsync(LeagueLockResource.Season(seasonId), cancellationToken);
            foreach (var tournamentId in orderedTournamentIds)
                await AcquireAsync(LeagueLockResource.TournamentRegistration(tournamentId), cancellationToken);

            context.ChangeTracker.Clear();
            var result = await operation(cancellationToken);
            if (result.Succeeded)
                await transaction.CommitAsync(cancellationToken);
            else
                await RollBackAsync(transaction);
            return result;
        }
        catch (SqlException exception) when (exception.Number is LockUnavailable or 1205)
        {
            await RollBackAsync(transaction);
            return Result<T>.Failure("League membership is busy. Please try again.");
        }
        catch
        {
            await RollBackAsync(transaction);
            throw;
        }
    }

    private Task AcquireAsync(string resource, CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock
                @Resource = {resource},
                @LockMode = 'Exclusive',
                @LockOwner = 'Transaction',
                @LockTimeout = 10000;
            IF @result < 0
                THROW 51001, 'League membership lock could not be acquired.', 1;
            """, cancellationToken);

    private async Task RollBackAsync(IDbContextTransaction transaction)
    {
        try
        {
            if (transaction.GetDbTransaction().Connection is not null)
                await transaction.RollbackAsync(CancellationToken.None);
        }
        finally
        {
            context.ChangeTracker.Clear();
        }
    }
}
