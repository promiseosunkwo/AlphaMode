using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class MembershipTransferHistory : BaseEntity
{
    public Guid LeagueTransferLegId { get; set; }
    public string AdministratorId { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public DateTimeOffset EffectiveAtUtc { get; set; }
}
