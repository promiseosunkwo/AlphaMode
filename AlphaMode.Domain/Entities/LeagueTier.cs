using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class LeagueTier : BaseEntity
{
    public Guid LeagueSeasonId { get; set; }
    public Guid TournamentId { get; set; }
    public int Ordinal { get; set; }
    public LeagueAdmissionMode AdmissionMode { get; set; }
    public int Capacity { get; set; }
    public int DirectPlaces { get; set; }
    public int QualificationPlaces { get; set; }
    public int InitialInvitationHours { get; set; } = LeaguePolicyDefaults.InitialInvitationHours;
    public int ReplacementInvitationHours { get; set; } = LeaguePolicyDefaults.ReplacementInvitationHours;
    public int ReplacementCutoffHours { get; set; } = LeaguePolicyDefaults.ReplacementCutoffHours;
    public DateTimeOffset ScheduledRosterLockAtUtc { get; set; }
    public DateTimeOffset? RosterLockedAtUtc { get; set; }
    public int RosterRevision { get; set; }
    // A roster change advances RosterRevision and invalidates reconciliation and prior approval.
    public int? ReconciledRosterRevision { get; set; }
    public byte[] Version { get; set; } = [];
}
