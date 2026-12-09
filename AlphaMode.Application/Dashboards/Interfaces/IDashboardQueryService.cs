using AlphaMode.Application.Common.Models;
using AlphaMode.Domain.Identity;
using AlphaMode.Application.Dashboards.DTOs;

namespace AlphaMode.Application.Dashboards.Interfaces;

public interface IDashboardQueryService
{
    Task<Result<UserDashboardDto>> GetUserDashboardAsync(string userId, CancellationToken cancellationToken = default);
    Task<Result<PagedResult<UserMatchDto>>> GetUserMatchesAsync(string userId, MatchListFilter filter = MatchListFilter.All,
        int page = 1, int pageSize = MatchPaging.DefaultPageSize, CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<UserTournamentSummaryDto>>> GetUserTournamentsAsync(string userId, CancellationToken cancellationToken = default);
    Task<PagedResult<UserMatchDto>> GetUserFixturePageAsync(string userId, Guid tournamentId, int page, int pageSize, CancellationToken cancellationToken = default);
    Task<PlayerProfileDto> GetPlayerProfileAsync(ApplicationUser user, CancellationToken cancellationToken = default);
    Task<Result<AdminDashboardDto>> GetAdminDashboardAsync(CancellationToken cancellationToken = default);
    Task<PagedResult<UserMatchDto>> GetPublicTournamentMatchesAsync(MatchListFilter filter = MatchListFilter.All,
        int page = 1, int pageSize = MatchPaging.DefaultPageSize, CancellationToken cancellationToken = default);
    Task<Result<PublicHomeStatsDto>> GetPublicHomeStatsAsync(CancellationToken cancellationToken = default);
}
