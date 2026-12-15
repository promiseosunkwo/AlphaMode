using AlphaMode.Application.Common.Models;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Application.Payments;

public sealed record ManualCheckout(Guid Id, string Tournament, decimal Amount, string Currency, string Bank,
    string AccountHolder, string AccountNumber, string Reference, string Instructions,
    DateTimeOffset PaymentDeadline, DateTimeOffset? VerificationDeadline, ManualTransferStatus Status,
    string? PlayerMessage = null, ManualPaymentFulfilmentStatus Fulfilment = ManualPaymentFulfilmentStatus.Pending,
    PlayerManualFinancialStatus? Financial = null, TournamentRegistrationStatus? RegistrationStatus = null, bool RequiresReview = false, SettlementIntent Intent = SettlementIntent.ExternalBank);
public sealed record ManualTransferEvidence(string SenderName, string SenderBank, DateTimeOffset TransferTime);
public sealed record PlayerManualPayment(Guid? RequestId, Guid TournamentId, string Tournament, string? Reference,
    ManualTransferStatus? Status, DateTimeOffset? Deadline, PlayerManualFinancialStatus? Financial = null);

public interface IManualCheckoutService
{
    Task<Result<Guid>> IssueAsync(Guid tournamentId, Guid? reservationId = null, CancellationToken token = default);
    Task<Result<ManualCheckout>> GetAsync(Guid requestId, CancellationToken token = default);
    Task<Result> SubmitAsync(Guid requestId, ManualTransferEvidence evidence, CancellationToken token = default);
    Task<Result<PagedResult<PlayerManualPayment>>> ListAsync(int page = 1, int pageSize = 10, CancellationToken token = default);
}
