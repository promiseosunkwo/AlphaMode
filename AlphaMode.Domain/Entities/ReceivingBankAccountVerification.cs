using AlphaMode.Domain.Common;

namespace AlphaMode.Domain.Entities;

public sealed class ReceivingBankAccountVerification : BaseEntity
{
    public Guid ReceivingBankAccountRevisionId { get; set; }
    public string VerifiedByAdminId { get; set; } = string.Empty;
    public DateTimeOffset VerifiedAtUtc { get; set; }
    public string Method { get; set; } = string.Empty;
    public string? EvidenceReference { get; set; }
}
