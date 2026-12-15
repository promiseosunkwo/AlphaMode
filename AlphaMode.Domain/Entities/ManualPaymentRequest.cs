using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class ManualPaymentRequest : BaseEntity
{
    public SettlementIntent SettlementIntent { get; init; }
    public Guid TournamentId { get; set; }
    public Guid PlayerId { get; set; }
    public Guid ReceivingBankAccountId { get; set; }
    public Guid ReceivingBankAccountRevisionId { get; set; }
    public Guid? TournamentEntryHoldId { get; set; }
    public Guid? LeagueSeatReservationId { get; set; }
    public Guid? TournamentRegistrationId { get; set; }
    public string Reference { get; set; } = string.Empty;
    public decimal ExpectedAmount { get; set; }
    public string Currency { get; set; } = string.Empty;
    public string BankName { get; set; } = string.Empty;
    public string? BankCode { get; set; }
    public string AccountNumber { get; set; } = string.Empty;
    public string AccountHolder { get; set; } = string.Empty;
    public string Instructions { get; set; } = string.Empty;
    public ManualTransferStatus Status { get; set; }
    public ManualPaymentFulfilmentStatus FulfilmentStatus { get; set; }
    public DateTimeOffset IssuedAtUtc { get; set; }
    public DateTimeOffset PaymentDeadlineUtc { get; set; }
    public DateTimeOffset? VerificationHoldUntilUtc { get; set; }
    public byte[] Version { get; set; } = [];
}
