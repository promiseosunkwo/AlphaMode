using AlphaMode.Application.Common.Models;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Application.Payments;

public sealed record ManualVerificationFilter(string? Tournament = null, Guid? ReceivingAccount = null,
    string? Player = null, string? Reference = null, ManualTransferStatus? Status = ManualTransferStatus.Submitted,
    DateOnly? From = null, DateOnly? Through = null, ManualPaymentFulfilmentStatus? Fulfilment = null);

public sealed record ManualVerificationRow(Guid Id, string Tournament, string GamerTag, string Bank, string AccountEnding,
    decimal Amount, string Currency, string Reference, DateTimeOffset IssuedAt, DateTimeOffset HoldDeadline,
    ManualTransferStatus Status, ManualPaymentFulfilmentStatus Fulfilment, SettlementIntent Intent = SettlementIntent.ExternalBank);

public sealed record VerificationAccount(Guid Id, string Label);
public sealed record VerificationEvidence(string Name, string Bank, DateTimeOffset TransferTime, DateTimeOffset SubmittedAt);
public sealed record VerificationDecision(ManualPaymentDecisionKind Kind, string Actor, string Reason, string? PlayerMessage, DateTimeOffset At);
public sealed record VerifiedBankCredit(string TransactionId, decimal Amount, string Currency, DateTimeOffset PostedAt, DateTimeOffset VerifiedAt, Guid ReceiptId, SettlementProvenance Provenance = SettlementProvenance.HistoricalUnresolved);
public sealed record ManualVerificationDetail(ManualVerificationRow Request, IReadOnlyList<VerificationEvidence> Evidence,
    IReadOnlyList<VerificationDecision> Decisions, VerifiedBankCredit? Credit, string? ReconciliationReason);

public sealed record BankCreditVerification(string? TransactionId, decimal Amount, string? Currency,
    DateTimeOffset PostedAt, bool IndependentlyConfirmed);

public sealed record ManualVerificationOutcome(ManualTransferStatus Status, ManualPaymentFulfilmentStatus Fulfilment, string? ReconciliationReason);

public interface IManualVerificationService
{
    Task<Result<PagedResult<ManualVerificationRow>>> ListAsync(ManualVerificationFilter filters, int page, int size, CancellationToken token = default);
    Task<Result<IReadOnlyList<VerificationAccount>>> AccountsAsync(CancellationToken token = default);
    Task<Result<ManualVerificationDetail>> GetAsync(Guid requestId, CancellationToken token = default);
    Task<Result<ManualVerificationOutcome>> DecideAsync(Guid requestId, ManualPaymentDecisionKind decision, string? reason,
        BankCreditVerification? credit = null, string? playerMessage = null, CancellationToken token = default);
}
