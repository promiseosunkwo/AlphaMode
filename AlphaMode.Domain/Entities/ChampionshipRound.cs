namespace AlphaMode.Domain.Entities;

public sealed class ChampionshipRound
{
    public Guid TournamentId { get; set; }
    public Guid StageId { get; set; }
    public int Number { get; set; }
    public DateTime? PublishedAtUtc { get; set; }
}
