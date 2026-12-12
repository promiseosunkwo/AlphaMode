using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class LeagueSeatReservation : BaseEntity
{
    public Guid LeagueSeasonId { get; set; }
    public Guid LeagueTierId { get; set; }
    public Guid PlayerId { get; set; }
    public Guid? QualificationCandidateId { get; set; }
    public Guid? TransferLegId { get; set; }
    public LeagueAdmissionSource AdmissionSource { get; set; }
    public DateTimeOffset ReservedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public DateTimeOffset? ReleasedAtUtc { get; set; }
    public byte[] Version { get; set; } = [];
}
