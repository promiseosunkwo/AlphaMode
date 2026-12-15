using AlphaMode.Application.Leagues;
using AlphaMode.Application.Leagues.Interfaces;
using AlphaMode.Application.Tournaments.Services;

namespace AlphaMode.Services;

public sealed class LeagueAuthorization(IQualificationAdministrator actor, IAdministrativeGrantReader? grants = null) : ILeagueAuthorization
{
    public async Task<string?> GetAuthorizedActorIdAsync(LeaguePermission permission)
    {
        if (!Enum.IsDefined(permission))
            return null;

        var adminId = await actor.GetAdministratorIdAsync();
        if (string.IsNullOrWhiteSpace(adminId)) return null;
        if (DatabaseAdministrativeGrantReader.RequiresQualificationGrant(permission) &&
            (grants is null || !await grants.HasGrantAsync(adminId, DatabaseAdministrativeGrantReader.Qualification)))
            return null;
        return adminId;
    }
}
