using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class LeagueQualificationRun : BaseEntity
{
    public Guid QualificationRuleId { get; set; }
    public Guid OperationId { get; set; }
    public DateTimeOffset SourceFinalizedAtUtc { get; set; }
    public DateTimeOffset CapturedAtUtc { get; set; }
    // Existing runs lack verified source evidence and are held for review by default.
    public string? SourceFingerprint { get; set; }
    public int FingerprintVersion { get; set; }
    public int RunRevision { get; set; } = 1;
    public bool IsCurrent { get; set; } = true;
    public LeagueQualificationRunState State { get; set; }
    public byte[] Version { get; set; } = [];
}
