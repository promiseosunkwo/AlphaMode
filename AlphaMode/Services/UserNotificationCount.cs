using AlphaMode.Application.Notifications.Interfaces;

namespace AlphaMode.Services;

public sealed class UserNotificationCount(IServiceScopeFactory scopeFactory, ILogger<UserNotificationCount> logger)
{
    public event Action<string, int>? CountChanged;
    public void Publish(string userId, int count) => CountChanged?.Invoke(userId, count);

    private readonly Dictionary<string, Task<int?>> reads = new(StringComparer.Ordinal);

    public async Task<int?> GetAsync(string userId)
    {
        Task<int?> read;
        lock (reads)
        {
            if (!reads.TryGetValue(userId, out read!))
                reads[userId] = read = ReadAsync(userId);
        }

        try
        {
            return await read;
        }
        finally
        {
            lock (reads)
            {
                if (reads.TryGetValue(userId, out var current) && current == read)
                    reads.Remove(userId);
            }
        }
    }

    private async Task<int?> ReadAsync(string userId)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var notifications = scope.ServiceProvider.GetRequiredService<INotificationService>();
            var result = await notifications.GetUnreadCountAsync(userId);
            return result.Succeeded ? result.Value : null;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not load the unread notification count.");
            return null;
        }
    }
}
