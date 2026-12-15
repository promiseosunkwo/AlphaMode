using AlphaMode.Domain.Common;

namespace AlphaMode.Domain.Entities;

public sealed class LeagueQualificationDisputePlayer : BaseEntity
{
    public Guid DisputeId { get; set; }
    public Guid PlayerId { get; set; }
}
