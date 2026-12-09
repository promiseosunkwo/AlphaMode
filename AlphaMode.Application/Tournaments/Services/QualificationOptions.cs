namespace AlphaMode.Application.Tournaments.Services;

public sealed record QualificationOptions(bool Enabled)
{
    public const string ConfigurationKey = "Features:TournamentWithQualifiers";
}
