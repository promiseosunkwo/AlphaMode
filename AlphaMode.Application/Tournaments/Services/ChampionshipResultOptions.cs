namespace AlphaMode.Application.Tournaments.Services;

public sealed record ChampionshipResultOptions(bool Enabled)
{
    public const string ConfigurationKey = "Championship:ResultsEnabled";
}
