using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class LeagueMembership : BaseEntity
{
    public Guid LeagueSeasonId { get; set; }
    public Guid LeagueTierId { get; set; }
    public Guid PlayerId { get; set; }
    public Guid? TournamentRegistrationId { get; set; }
    public LeagueAdmissionSource AdmissionSource { get; set; }
    public LeagueMembershipState State { get; set; }
    public DateTimeOffset EffectiveFromUtc { get; set; }
    public DateTimeOffset? EndedAtUtc { get; set; }
    public byte[] Version { get; set; } = [];
}
