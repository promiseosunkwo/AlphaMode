using AlphaMode.Application.Common.Models;

namespace AlphaMode.Application.Leagues.Interfaces;

public interface ILeagueDirectAdmissionService
{
    Task<Result<LeagueAdmissionContext?>> GetContextAsync(Guid tournamentId, CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<LeagueAdmissionPlayer>>> SearchPlayersAsync(Guid tournamentId, string? term, CancellationToken cancellationToken = default);
    Task<Result<LeagueAdmissionPreview>> PreviewAsync(Guid tournamentId, IReadOnlyList<Guid> playerIds, CancellationToken cancellationToken = default);
    Task<Result<LeagueAdmissionOutcome>> AdmitAsync(Guid tournamentId, IReadOnlyList<Guid> playerIds, string? reason, CancellationToken cancellationToken = default);
}
