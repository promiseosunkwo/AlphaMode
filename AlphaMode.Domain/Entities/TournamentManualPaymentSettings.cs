using AlphaMode.Domain.Common;

namespace AlphaMode.Domain.Entities;

public sealed class TournamentManualPaymentSettings : BaseEntity
{
    public Guid TournamentId { get; set; }
    public Guid ReceivingBankAccountId { get; set; }
    public Guid ReceivingBankAccountRevisionId { get; set; }
    public string Currency { get; set; } = string.Empty;
    public int PaymentWindowHours { get; set; } = ManualPaymentDefaults.PaymentWindowHours;
    public int VerificationGraceHours { get; set; } = ManualPaymentDefaults.VerificationGraceHours;
    public string Instructions { get; set; } = string.Empty;
    public byte[] Version { get; set; } = [];
}
