using AlphaMode.Domain.Common;

namespace AlphaMode.Domain.Entities;

public sealed class ReceivingBankAccountRevision : BaseEntity
{
    public Guid ReceivingBankAccountId { get; set; }
    public int RevisionNumber { get; set; }
    public string BankName { get; set; } = string.Empty;
    public string BankCode { get; set; } = string.Empty;
    public string AccountNumber { get; set; } = string.Empty;
    public string AccountHolder { get; set; } = string.Empty;
    public string Currency { get; set; } = string.Empty;
    public string CreatedByAdminId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
}
