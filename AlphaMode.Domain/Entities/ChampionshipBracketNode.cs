namespace AlphaMode.Domain.Entities;

public sealed class ChampionshipBracketNode
{
    public Guid Id { get; set; }
    public Guid TournamentId { get; set; }
    public Guid StageId { get; set; }
    public int RoundNumber { get; set; }
    public int Position { get; set; }
    public Guid? FirstRegistrationId { get; set; }
    public Guid? SecondRegistrationId { get; set; }
    public Guid? FirstPredecessorId { get; set; }
    public Guid? SecondPredecessorId { get; set; }
    public byte[] Version { get; set; } = null!;
}
