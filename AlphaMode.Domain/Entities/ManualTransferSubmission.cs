using AlphaMode.Domain.Common;

namespace AlphaMode.Domain.Entities;

public sealed class ManualTransferSubmission : BaseEntity
{
    public Guid ManualPaymentRequestId { get; set; }
    public string SenderName { get; set; } = string.Empty;
    public string SenderBank { get; set; } = string.Empty;
    public DateTimeOffset TransferTime { get; set; }
    public string? ReceiptReference { get; set; }
    public DateTimeOffset SubmittedAtUtc { get; set; }
}
