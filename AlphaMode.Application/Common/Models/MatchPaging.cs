using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Common.Models;

public static class MatchPaging
{
    public const int DefaultPageSize = 20;

    public static async Task<PagedResult<T>> ReadAsync<T>(
        IQueryable<T> orderedQuery, int page, int pageSize, CancellationToken cancellationToken)
    {
        pageSize = pageSize is 10 or 20 or 50 ? pageSize : DefaultPageSize;
        return await ReadPageAsync(orderedQuery, page, pageSize, cancellationToken);
    }

    internal static async Task<PagedResult<T>> ReadPageAsync<T>(
        IQueryable<T> orderedQuery, int page, int pageSize, CancellationToken cancellationToken, bool retryEmptyPage = false)
    {
        var count = await orderedQuery.CountAsync(cancellationToken);
        var result = await ReadWithCountAsync(orderedQuery, page, pageSize, count, cancellationToken);
        if (retryEmptyPage && result.Items.Count == 0 && count > 0)
        {
            count = await orderedQuery.CountAsync(cancellationToken);
            result = await ReadWithCountAsync(orderedQuery, page, pageSize, count, cancellationToken);
        }
        return result;
    }

    private static async Task<PagedResult<T>> ReadWithCountAsync<T>(
        IQueryable<T> orderedQuery, int page, int pageSize, int count, CancellationToken cancellationToken)
    {
        var lastPage = Math.Max(1, (int)Math.Ceiling(count / (double)pageSize));
        page = Math.Clamp(page, 1, lastPage);
        var items = await orderedQuery.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return PagedResult<T>.Create(items, page, pageSize, count);
    }
}
