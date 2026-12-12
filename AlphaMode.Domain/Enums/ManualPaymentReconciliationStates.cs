namespace AlphaMode.Domain.Enums;

public enum ManualPaymentReconciliationState
{
    Open = 0,
    RefundRequired = 1,
    PartiallyRefunded = 2,
    Refunded = 3,
    ResolvedByRegistration = 4
}

public enum ManualPaymentReconciliationAction
{
    OpenCase = 0,
    MarkRefundRequired = 1,
    RecordRefund = 2,
    ResolveByRegistration = 3
}
