using AlphaMode.Application.Common.Models;

namespace AlphaMode.Application.Leagues.Interfaces;

public interface ILeagueTransaction
{
    // Supply all affected tournaments up front. The callback uses the same scoped context
    // and must not acquire another transaction or invoke external services.
    Task<Result<T>> ExecuteAsync<T>(Guid seasonId, IReadOnlyCollection<Guid> tournamentIds,
        Func<CancellationToken, Task<Result<T>>> operation, CancellationToken cancellationToken = default);
    Task<Result<T>> ExecuteSerializableAsync<T>(Guid seasonId, IReadOnlyCollection<Guid> tournamentIds,
        Func<CancellationToken, Task<Result<T>>> operation, CancellationToken cancellationToken = default);
}
