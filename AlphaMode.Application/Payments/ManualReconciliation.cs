using AlphaMode.Application.Common.Models;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Application.Payments;

public sealed record ReconciliationRow(Guid ReceiptId, Guid RequestId, string Reference, string Tournament, string Player,
    decimal Credit, string Currency, DateTimeOffset VerifiedAt, Guid? CaseId, ManualPaymentReconciliationState? State,
    SettlementProvenance Provenance = SettlementProvenance.HistoricalUnresolved);

public sealed record ReconciliationHistory(ManualPaymentReconciliationAction Action, string Administrator, string Reason,
    DateTimeOffset At, ManualPaymentReconciliationState? Previous, ManualPaymentReconciliationState Result,
    decimal? RefundAmount, string? Currency, DateTimeOffset? BankPostedAt, string? RefundReference, string? DebitBank);

public sealed record ReconciliationDetail(ReconciliationRow Credit, string OriginalReason, string BankCreditReference, DateTimeOffset BankPostedAt,
    string Bank, string AccountEnding, decimal Refunded, decimal Remaining, byte[]? Version, IReadOnlyList<ReconciliationHistory> History);

public sealed record RecordedBankRefund(string? DebitInstitution, string? DebitFingerprint, string? TransactionReference,
    decimal Amount, string? Currency, DateTimeOffset BankPostedAt, bool IndependentlyConfirmed, string? DebitAccountNumber = null);

public sealed record ReconciliationCurrencyTotals(string Currency, decimal Verified, decimal Fulfilled,
    decimal AwaitingReconciliation, decimal Refunded, decimal OutstandingRefunds,
    SettlementProvenance Provenance = SettlementProvenance.HistoricalUnresolved);

public interface IManualReconciliationService
{
    Task<Result<PagedResult<ReconciliationRow>>> ListAsync(ManualPaymentReconciliationState? state, int page, int size, CancellationToken token = default);
    Task<Result<ReconciliationDetail>> GetAsync(Guid receiptId, CancellationToken token = default);
    Task<Result<IReadOnlyList<ReconciliationCurrencyTotals>>> TotalsAsync(CancellationToken token = default);
    Task<Result> DecideAsync(Guid receiptId, ManualPaymentReconciliationAction action, string? reason, byte[]? version = null,
        RecordedBankRefund? refund = null, CancellationToken token = default);
}
