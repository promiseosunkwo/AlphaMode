namespace AlphaMode.Application.Tournaments.Services;

internal static class ActorAuthorization
{
    public static async Task<bool> IsAdministratorAsync(this IQualificationAdministrator? actor) =>
        actor is not null && !string.IsNullOrWhiteSpace(await actor.GetAdministratorIdAsync());

    public static async Task<bool> IsUserAsync(this IQualificationAdministrator? actor, string userId) =>
        actor is not null && !string.IsNullOrWhiteSpace(userId) &&
        string.Equals(await actor.GetUserIdAsync(), userId, StringComparison.Ordinal);
}