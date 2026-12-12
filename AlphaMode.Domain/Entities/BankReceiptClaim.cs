using AlphaMode.Domain.Common;

namespace AlphaMode.Domain.Entities;

public sealed class BankReceiptClaim : BaseEntity
{
    public Guid ReceivingBankAccountId { get; set; }
    public Guid ManualPaymentRequestId { get; set; }
    public Guid PaymentId { get; set; }
    public string NormalizedBankTransactionId { get; set; } = string.Empty;
    public decimal CreditedAmount { get; set; }
    public string Currency { get; set; } = string.Empty;
    public DateTimeOffset BankPostedAt { get; set; }
    public string VerifiedByAdminId { get; set; } = string.Empty;
    public DateTimeOffset VerifiedAtUtc { get; set; }
}
