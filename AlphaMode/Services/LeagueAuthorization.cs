using AlphaMode.Application.Leagues;
using AlphaMode.Application.Leagues.Interfaces;
using AlphaMode.Application.Tournaments.Services;

namespace AlphaMode.Services;

public sealed class LeagueAuthorization(IQualificationAdministrator actor) : ILeagueAuthorization
{
    public async Task<string?> GetAuthorizedActorIdAsync(LeaguePermission permission)
    {
        if (!Enum.IsDefined(permission))
            return null;

        var adminId = await actor.GetAdministratorIdAsync();
        return string.IsNullOrWhiteSpace(adminId) ? null : adminId;
    }
}
