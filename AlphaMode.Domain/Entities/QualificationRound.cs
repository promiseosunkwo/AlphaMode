namespace AlphaMode.Domain.Entities;

public sealed class QualificationRound
{
    public Guid Id { get; set; }
    public Guid TournamentId { get; set; }
    public Guid StageId { get; set; }
    public TournamentStage Stage { get; set; } = null!;
    public int Number { get; set; }
    public DateTime PreparedAtUtc { get; set; }
    public string PreparedBy { get; set; } = string.Empty;
    public DateTime? PublishedAtUtc { get; set; }
    public string? PublishedBy { get; set; }
    public ICollection<QualificationAssignment> Assignments { get; set; } = [];
}