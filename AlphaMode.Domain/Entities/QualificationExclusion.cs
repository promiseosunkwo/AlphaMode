namespace AlphaMode.Domain.Entities;

public sealed class QualificationExclusion
{
    public Guid StageId { get; set; }
    public Guid RegistrationId { get; set; }
    public TournamentStageParticipant Participant { get; set; } = null!;
    public string Reason { get; set; } = string.Empty;
    public bool Disqualified { get; set; }
    public string RecordedBy { get; set; } = string.Empty;
    public DateTime RecordedAtUtc { get; set; }
}