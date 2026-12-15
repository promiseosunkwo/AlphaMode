using AlphaMode.Domain.Common;

namespace AlphaMode.Domain.Entities;

public sealed class PaidLeagueTransferTerms : BaseEntity
{
    public Guid InvitationId { get; set; }
    public Guid OriginalReceiptId { get; set; }
    public Guid OperatingEntityId { get; set; }
    public Guid? DestinationAccountRevisionId { get; set; }
    public Guid? TopUpRequestId { get; set; }
    public Guid? DestinationRegistrationId { get; set; }
    public int Revision { get; set; }
    public decimal OriginalCredit { get; set; }
    public decimal DestinationFee { get; set; }
    public decimal CreditAllocation { get; set; }
    public decimal TopUp { get; set; }
    public decimal RefundObligation { get; set; }
    public string ApprovedBy { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public DateTimeOffset ApprovedAtUtc { get; set; }
    public DateTimeOffset? ConsentedAtUtc { get; set; }
    public DateTimeOffset? CommittedAtUtc { get; set; }
    public byte[] Version { get; set; } = [];
}
