using AlphaMode.Domain.Common;

namespace AlphaMode.Domain.Entities;

public sealed class PaymentOperatingEntity : BaseEntity
{
    public string LegalName { get; set; } = string.Empty;
    public string RegistryCode { get; set; } = string.Empty;
}

public sealed class ReceivingAccountOwnershipVerification : BaseEntity
{
    public Guid ReceivingBankAccountRevisionId { get; set; }
    public Guid OperatingEntityId { get; set; }
    public string VerifiedByAdminId { get; set; } = string.Empty;
    public string Method { get; set; } = string.Empty;
    public string EvidenceReference { get; set; } = string.Empty;
    public DateTimeOffset VerifiedAtUtc { get; set; }
    public DateTimeOffset? RevokedAtUtc { get; set; }
    public string? RevokedByAdminId { get; set; }
    public string? RevocationReason { get; set; }
    public byte[] Version { get; set; } = [];
}
