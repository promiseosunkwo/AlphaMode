using AlphaMode.Application.Common.Models;

namespace AlphaMode.Application.Common.Interfaces;

public interface IResultTransaction
{
    Task<Result> ExecuteMatchAsync(Guid matchId, bool rating, Func<IServiceProvider, CancellationToken, Task<Result>> command,
        CancellationToken cancellationToken = default);

    Task<Result> ExecuteTournamentAsync(Guid tournamentId, Func<IServiceProvider, CancellationToken, Task<Result>> command,
        CancellationToken cancellationToken = default);

    Task<Result> ExecuteGameAsync(Guid gameId, Func<IServiceProvider, CancellationToken, Task<Result>> command,
        CancellationToken cancellationToken = default);
}
