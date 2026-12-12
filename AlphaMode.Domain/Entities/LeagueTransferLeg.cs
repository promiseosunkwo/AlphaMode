using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class LeagueTransferLeg : BaseEntity
{
    public Guid LeagueSeasonId { get; set; }
    public Guid LeagueTransferRequestId { get; set; }
    public Guid SourceMembershipId { get; set; }
    public Guid PlayerId { get; set; }
    public Guid SourceTierId { get; set; }
    public Guid DestinationTierId { get; set; }
    public bool IsOpen { get; set; }
    public DateTimeOffset? ConfirmationSatisfiedAtUtc { get; set; }
    public DateTimeOffset? PaymentSatisfiedAtUtc { get; set; }
    public DateTimeOffset? EligibilityValidatedAtUtc { get; set; }
    public byte[] Version { get; set; } = [];
}
