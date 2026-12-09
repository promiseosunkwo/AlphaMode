using AlphaMode.Application.Common.Models;
using AlphaMode.Application.TournamentFixtures.DTOs;

namespace AlphaMode.Application.TournamentFixtures.Interfaces;

public interface ITournamentFixtureService
{
    Task<Result<TournamentFixtureDto>> GetAsync(Guid tournamentId, CancellationToken cancellationToken = default);

    Task<Result<TournamentFixtureDto>> GetPageAsync(Guid tournamentId, int page, int pageSize,
        int? round = null, bool publicOnly = false, CancellationToken cancellationToken = default);
    Task<Result<TournamentFixtureDto>> PreviewAsync(Guid tournamentId,  CancellationToken cancellationToken = default);

    Task<Result<FixtureGenerationResultDto>> GenerateAsync(Guid tournamentId,  CancellationToken cancellationToken = default);
}
