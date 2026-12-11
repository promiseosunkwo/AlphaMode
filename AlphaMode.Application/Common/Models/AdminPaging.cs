namespace AlphaMode.Application.Common.Models;

public static class AdminPaging
{
    public const int DefaultPageSize = 10;

    public static Task<PagedResult<T>> ReadAsync<T>(
        IQueryable<T> orderedQuery, int page, int pageSize, CancellationToken cancellationToken)
    {
        pageSize = pageSize is 10 or 25 or 50 ? pageSize : DefaultPageSize;
        return MatchPaging.ReadPageAsync(orderedQuery, page, pageSize, cancellationToken, retryEmptyPage: true);
    }
}
