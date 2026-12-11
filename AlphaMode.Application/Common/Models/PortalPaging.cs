namespace AlphaMode.Application.Common.Models;

public static class PortalPaging
{
    public const int DefaultSize = 10;

    public static Task<PagedResult<T>> ReadAsync<T>(IQueryable<T> query, int page, int size, CancellationToken cancellationToken) =>
        AdminPaging.ReadAsync(query, page, size, cancellationToken);
}
