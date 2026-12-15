using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class ManualPaymentReconciliationCase : BaseEntity
{
    public Guid? PaidLeagueTransferTermsId { get; set; }
    public Guid BankReceiptClaimId { get; set; }
    public ManualPaymentReconciliationState State { get; set; }
    public string OriginalReason { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public byte[] Version { get; set; } = [];
}
