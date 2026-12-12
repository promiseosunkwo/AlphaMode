using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class ManualPaymentDecision : BaseEntity
{
    public Guid ManualPaymentRequestId { get; set; }
    public string AdministratorId { get; set; } = string.Empty;
    public ManualPaymentDecisionKind Kind { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string? PlayerMessage { get; set; }
    public DateTimeOffset DecidedAtUtc { get; set; }
}
