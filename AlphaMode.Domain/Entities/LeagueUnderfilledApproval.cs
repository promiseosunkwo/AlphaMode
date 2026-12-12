using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class LeagueUnderfilledApproval : BaseEntity
{
    public Guid LeagueTierId { get; set; }
    public int RosterRevision { get; set; }
    public int EntrantCount { get; set; }
    public string AdministratorId { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public DateTimeOffset ApprovedAtUtc { get; set; }
}
