namespace AlphaMode.Application.Notifications.DTOs;

public sealed class BroadcastNotificationRow
{
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public int TitleLength { get; init; }
    public int MessageLength { get; init; }
    public DateTime CreatedDate { get; init; }
    public bool IsRead { get; init; }
}
