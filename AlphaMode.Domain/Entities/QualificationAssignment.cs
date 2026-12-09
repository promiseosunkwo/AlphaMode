namespace AlphaMode.Domain.Entities;

public sealed class QualificationAssignment
{
    public Guid RoundId { get; set; }
    public QualificationRound Round { get; set; } = null!;
    public Guid StageId { get; set; }
    public Guid RegistrationId { get; set; }
    public TournamentStageParticipant Participant { get; set; } = null!;
    public int Position { get; set; }
    public Guid? MatchId { get; set; }
    public Match? Match { get; set; }
    public int? MatchSide { get; set; }
}