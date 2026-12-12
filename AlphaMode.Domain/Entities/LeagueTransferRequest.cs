using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class LeagueTransferRequest : BaseEntity
{
    public Guid LeagueSeasonId { get; set; }
    public Guid OperationId { get; set; }
    public string AdministratorId { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public LeagueTransferState State { get; set; }
    public bool IsSwap { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? ResolvedAtUtc { get; set; }
    public byte[] Version { get; set; } = [];
}
