using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class LeagueQualificationRun : BaseEntity
{
    public Guid QualificationRuleId { get; set; }
    public Guid OperationId { get; set; }
    public DateTimeOffset SourceFinalizedAtUtc { get; set; }
    public DateTimeOffset CapturedAtUtc { get; set; }
}
