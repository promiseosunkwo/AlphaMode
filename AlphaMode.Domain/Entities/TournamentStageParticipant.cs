namespace AlphaMode.Domain.Entities;

public sealed class TournamentStageParticipant
{
    public Guid TournamentId { get; set; }
    public Guid StageId { get; set; }
    public TournamentStage Stage { get; set; } = null!;
    public Guid RegistrationId { get; set; }
    public TournamentRegistration Registration { get; set; } = null!;
    public int? ChampionshipSeed { get; set; }
    public Guid? QualifiedFromStageId { get; set; }
    public TournamentStageParticipant? QualifiedFrom { get; set; }
    public Guid? QualifiedInRoundId { get; set; }
    public QualificationAssignment? QualifiedInAssignment { get; set; }
}
