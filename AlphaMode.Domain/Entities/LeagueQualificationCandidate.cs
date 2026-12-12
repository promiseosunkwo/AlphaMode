using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class LeagueQualificationCandidate : BaseEntity
{
    public Guid LeagueQualificationRunId { get; set; }
    public Guid PlayerId { get; set; }
    public int Rank { get; set; }
    public int Sequence { get; set; }
}
