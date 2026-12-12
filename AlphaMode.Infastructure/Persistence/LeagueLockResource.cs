namespace AlphaMode.Infrastructure.Persistence;

internal static class LeagueLockResource
{
    internal static string TournamentRegistration(Guid tournamentId) => $"AlphaMode:TournamentRegistration:{tournamentId:N}";
    internal static string Season(Guid seasonId) => $"AlphaMode:LeagueSeason:{seasonId:N}";
}
