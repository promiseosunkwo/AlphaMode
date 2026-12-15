using AlphaMode.Domain.Common;

namespace AlphaMode.Domain.Entities;

public sealed class LeagueQualificationPlayoffEntrant
{
    public Guid PlayoffRoundId { get; set; }
    public Guid PlayerId { get; set; }
    public int? PlayoffRank { get; set; }
    public int? QualifiedAtRank { get; set; }
    public int? AwardedQualificationRank { get; set; }
}
