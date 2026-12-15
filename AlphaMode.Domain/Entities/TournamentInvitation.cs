using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class TournamentInvitation : BaseEntity
{
    public Guid LeagueSeatReservationId { get; set; }
    public Guid? ReplacesReservationId { get; set; }
    public Guid? PaidSourceMembershipId { get; set; }
    public Guid OperationId { get; set; }
    public LeagueInvitationState State { get; set; }
    public bool IsReplacement { get; set; }
    public DateTimeOffset IssuedAtUtc { get; set; }
    public DateTimeOffset DeadlineAtUtc { get; set; }
    public DateTimeOffset? RespondedAtUtc { get; set; }
    public byte[] Version { get; set; } = [];
}
