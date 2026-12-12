using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class ReceivingBankAccount : BaseEntity
{
    public string Nickname { get; set; } = string.Empty;
    public string BankInstitutionCode { get; set; } = string.Empty;
    public string AccountNumberFingerprint { get; set; } = string.Empty;
    public ReceivingBankAccountStatus Status { get; set; }
    public Guid CoordinationToken { get; set; } = Guid.NewGuid();
    public int CurrentRevision { get; set; }
    public byte[] Version { get; set; } = [];
}
