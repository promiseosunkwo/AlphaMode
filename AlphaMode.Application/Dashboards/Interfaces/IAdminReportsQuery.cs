using AlphaMode.Application.Common.Models;

namespace AlphaMode.Application.Dashboards.Interfaces;

public interface IAdminReportsQuery
{
    Task<Result<PagedResult<AuditRow>>> GetAuditAsync(AdminPageRequest page, AuditFilter filter, CancellationToken cancellationToken = default);
    Task<Result<AuditDetail>> GetAuditDetailAsync(Guid id, CancellationToken cancellationToken = default);
    Task<Result<OperationsReport>> GetOperationsAsync(AdminPageRequest page, int gamePage, OperationsFilter filter, CancellationToken cancellationToken = default);
}
