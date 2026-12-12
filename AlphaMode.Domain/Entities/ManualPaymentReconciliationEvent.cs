using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class ManualPaymentReconciliationEvent : BaseEntity
{
    public Guid ReconciliationCaseId { get; set; }
    public string AdministratorId { get; set; } = string.Empty;
    public ManualPaymentReconciliationAction Action { get; set; }
    public string Reason { get; set; } = string.Empty;
    public DateTimeOffset RecordedAtUtc { get; set; }
    public ManualPaymentReconciliationState? PreviousState { get; set; }
    public ManualPaymentReconciliationState ResultingState { get; set; }

    public decimal? RefundAmount { get; set; }
    public string? RefundCurrency { get; set; }
    public DateTimeOffset? RefundBankPostedAtUtc { get; set; }
    public string? NormalizedRefundTransactionReference { get; set; }
    public string? DebitBankInstitutionCode { get; set; }
    public string? DebitAccountNumberFingerprint { get; set; }
}
