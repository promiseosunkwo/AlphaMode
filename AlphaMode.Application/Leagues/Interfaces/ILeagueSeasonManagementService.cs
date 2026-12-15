using AlphaMode.Application.Common.Models;

namespace AlphaMode.Application.Leagues.Interfaces;

public interface ILeagueSeasonManagementService
{
    Task<Result<IReadOnlyList<LeagueSeasonListItem>>> ListAsync(CancellationToken token = default);
    Task<Result<LeagueSeasonDetails>> GetAsync(Guid id, CancellationToken token = default);
    Task<Result<Guid>> SaveDraftAsync(Guid? id, LeagueSeasonSetup input, CancellationToken token = default);
    Task<Result<bool>> ActivateAsync(Guid id, CancellationToken token = default);
    Task<Result<bool>> CompleteAsync(Guid id, CancellationToken token = default);
    Task<Result<bool>> ApproveUnderfilledAsync(Guid seasonId, Guid tierId, int revision, string reason, CancellationToken token = default);
    Task<Result<bool>> LockAsync(Guid seasonId, Guid tierId, int revision, CancellationToken token = default);
}
