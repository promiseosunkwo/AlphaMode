using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Tournaments.DTOs;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Application.Tournaments.Interfaces;

public interface ITournamentService
{
    Task<Result<IReadOnlyList<AdminLookupOption>>> GetAdminOptionsAsync(bool includeHidden = false, CancellationToken cancellationToken = default);
    Task<Result<PagedResult<TournamentDto>>> GetAdminPageAsync(AdminPageRequest request, TournamentStatus? status, Guid? gameId, TournamentFormat? format, CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<TournamentDto>>> GetAllAsync(CancellationToken cancellationToken = default);

    Task<Result<PagedResult<TournamentDto>>> GetPageAsync(int page, int pageSize, bool publicOnly,
        TournamentStatus? status = null, string? search = null, CancellationToken cancellationToken = default);

    Task<Result<TournamentDto>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<Result<TournamentDto>> GetBySlugAsync(string slug, CancellationToken cancellationToken = default);

    Task<Result<Guid>> CreateAsync(CreateTournamentRequest request, CancellationToken cancellationToken = default);

    Task<Result> UpdateAsync(UpdateTournamentRequest request, CancellationToken cancellationToken = default);

    Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}