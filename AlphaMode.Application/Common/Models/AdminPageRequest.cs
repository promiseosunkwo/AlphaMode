namespace AlphaMode.Application.Common.Models;

public enum AdminListSort { Default, NameAscending, NameDescending, DateAscending, DateDescending, AmountAscending, AmountDescending }
public enum BroadcastReadFilter { All, Read, Unread }

public sealed record AdminPageRequest(int Page = 1, int Size = 10, string? Search = null, AdminListSort Sort = AdminListSort.Default)
{
    internal string Term
    {
        get
        {
            var value = Search?.Trim() ?? string.Empty;
            return value[..Math.Min(value.Length, 150)].ToUpperInvariant();
        }
    }
}

public sealed record AdminLookupOption(Guid Id, string Name);
