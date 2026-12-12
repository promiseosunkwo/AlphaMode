using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class QualificationRule : BaseEntity
{
    public Guid LeagueSeasonId { get; set; }
    public Guid LeagueTierId { get; set; }
    public Guid SourceTournamentId { get; set; }
    public int FirstRank { get; set; }
    public int LastRank { get; set; }
    public int Revision { get; set; }
}
