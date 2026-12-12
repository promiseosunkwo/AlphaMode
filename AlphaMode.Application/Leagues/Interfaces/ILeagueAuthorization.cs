namespace AlphaMode.Application.Leagues.Interfaces;

public interface ILeagueAuthorization
{
    // The actor ID comes from the authenticated principal. Null means the operation is denied.
    Task<string?> GetAuthorizedActorIdAsync(LeaguePermission permission);
}
