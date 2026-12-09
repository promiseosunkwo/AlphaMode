using AlphaMode.Application.Common.Models;

namespace AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;

public interface ITournamentRegistrationLock
{
    Task<Result<T>> ExecuteAsync<T>(
        Guid tournamentId,
        Func<CancellationToken,
            Task<Result<T>>> operation,
        CancellationToken cancellationToken = default);

    async Task<Result> ExecuteAsync(Guid tournamentId, Func<CancellationToken, Task<Result>> operation,
        CancellationToken cancellationToken = default)
    {
        var result = await ExecuteAsync<bool>(tournamentId, async token =>
        {
            var outcome = await operation(token);
            return outcome.Succeeded
                ? Result<bool>.Success(true, outcome.Message)
                : Result<bool>.Failure(outcome.Error!);
        }, cancellationToken);
        return result.Succeeded ? Result.Success(result.Message) : Result.Failure(result.Error!);
    }
}
