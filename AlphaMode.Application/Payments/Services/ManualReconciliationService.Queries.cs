using System.Text.Json;
using AlphaMode.Application.Common.Models;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Payments.Services;

public sealed partial class ManualReconciliationService
{
    public async Task<Result<PagedResult<ReconciliationRow>>> ListAsync(ManualPaymentReconciliationState? state, int page,
        int size, CancellationToken token = default)
    {
        if (await AuthorizedActorAsync() is null) return Result<PagedResult<ReconciliationRow>>.Failure("Access denied.");
        if (state.HasValue && !Enum.IsDefined(state.Value)) return Result<PagedResult<ReconciliationRow>>.Failure("Unknown case state.");
        var query = Cases();
        if (state.HasValue)
            query = query.Where(x => x.CaseState == state || x.CaseId == null && state == ManualPaymentReconciliationState.Open);
        var items = await AdminPaging.ReadAsync(query.OrderByDescending(x => x.VerifiedAt).ThenByDescending(x => x.ReceiptId)
            .Select(x => new ReconciliationRow(x.ReceiptId, x.RequestId, x.Reference, x.Tournament, x.Player,
                x.Amount, x.Currency, x.VerifiedAt, x.CaseId, x.CaseState, x.Provenance)), page, size, token);
        return Result<PagedResult<ReconciliationRow>>.Success(items);
    }

    public async Task<Result<ReconciliationDetail>> GetAsync(Guid receiptId, CancellationToken token = default)
    {
        if (await AuthorizedActorAsync() is null) return Result<ReconciliationDetail>.Failure("Access denied.");
        var row = await Cases().SingleOrDefaultAsync(x => x.ReceiptId == receiptId, token);
        if (row is null) return Result<ReconciliationDetail>.Failure("Reconciliation credit was not found.");
        var history = row.CaseId is { } id
            ? await db.ManualPaymentReconciliationEvents.AsNoTracking().Where(e => e.ReconciliationCaseId == id)
                .OrderByDescending(e => e.RecordedAtUtc).ThenByDescending(e => e.Id)
                .Select(e => new ReconciliationHistory(e.Action, e.AdministratorId, e.Reason, e.RecordedAtUtc,
                    e.PreviousState, e.ResultingState, e.RefundAmount, e.RefundCurrency, e.RefundBankPostedAtUtc,
                    e.NormalizedRefundTransactionReference, e.DebitBankInstitutionCode)).ToListAsync(token)
            : [];
        var refunded = history.Sum(x => x.RefundAmount ?? 0m);
        return Result<ReconciliationDetail>.Success(new(
            new(row.ReceiptId, row.RequestId, row.Reference, row.Tournament, row.Player, row.Amount, row.Currency,
                row.VerifiedAt, row.CaseId, row.CaseState, row.Provenance),
            row.OriginalReason ?? await OriginalReasonAsync(row.RequestId, token), row.BankCreditReference,
            row.BankPostedAt, row.Bank, row.AccountEnding, refunded,
            row.CaseState == ManualPaymentReconciliationState.ResolvedByRegistration ? 0m : row.Amount - refunded, row.Version, history));
    }

    public async Task<Result<IReadOnlyList<ReconciliationCurrencyTotals>>> TotalsAsync(CancellationToken token = default)
    {
        if (await AuthorizedActorAsync() is null) return Result<IReadOnlyList<ReconciliationCurrencyTotals>>.Failure("Access denied.");

        var refunds = from e in db.ManualPaymentReconciliationEvents.AsNoTracking()
                      where e.Action == ManualPaymentReconciliationAction.RecordRefund
                      group e by e.ReconciliationCaseId into sameCase
                      select new { CaseId = sameCase.Key, Amount = sameCase.Sum(e => e.RefundAmount) };
        var totals = from claim in db.BankReceiptClaims.AsNoTracking()
                     join request in db.ManualPaymentRequests.AsNoTracking() on claim.ManualPaymentRequestId equals request.Id
                     join item in db.ManualPaymentReconciliationCases.AsNoTracking() on claim.Id equals item.BankReceiptClaimId into cases
                     from item in cases.DefaultIfEmpty()
                     join terms in db.PaidLeagueTransferTerms on item.PaidLeagueTransferTermsId equals terms.Id into transferTerms
                     from terms in transferTerms.DefaultIfEmpty()
                     join refund in refunds on item.Id equals refund.CaseId into refundTotals
                     from refund in refundTotals.DefaultIfEmpty()
                     where request.Status == ManualTransferStatus.Verified
                     group new { claim, request, item, terms, Returned = refund.Amount ?? 0m } by new { claim.Currency, claim.SettlementProvenance } into currency
                     orderby currency.Key.Currency, currency.Key.SettlementProvenance
                     select new ReconciliationCurrencyTotals(currency.Key.Currency,
                         currency.Sum(x => x.claim.CreditedAmount),
                         currency.Sum(x => x.request.FulfilmentStatus == ManualPaymentFulfilmentStatus.Registered ? x.claim.CreditedAmount - (x.terms == null ? 0m : x.terms.RefundObligation) : 0m),
                         currency.Sum(x => x.request.FulfilmentStatus == ManualPaymentFulfilmentStatus.ReconciliationRequired
                             ? x.claim.CreditedAmount - x.Returned : 0m),
                         currency.Sum(x => x.Returned),
                         currency.Sum(x => x.item != null && (x.item.State == ManualPaymentReconciliationState.RefundRequired ||
                             x.item.State == ManualPaymentReconciliationState.PartiallyRefunded) ? (x.terms == null ? x.claim.CreditedAmount : x.terms.RefundObligation) - x.Returned : 0m), currency.Key.SettlementProvenance);
        return Result<IReadOnlyList<ReconciliationCurrencyTotals>>.Success(await totals.ToListAsync(token));
    }

    private IQueryable<ReconciliationQuery> Cases() =>
        from claim in db.BankReceiptClaims.AsNoTracking()
        join request in db.ManualPaymentRequests.AsNoTracking() on claim.ManualPaymentRequestId equals request.Id
        join tournament in db.Tournaments.AsNoTracking() on request.TournamentId equals tournament.Id
        join player in db.Players.AsNoTracking() on request.PlayerId equals player.Id
        join item in db.ManualPaymentReconciliationCases.AsNoTracking() on claim.Id equals item.BankReceiptClaimId into cases
        from item in cases.DefaultIfEmpty()
        join terms in db.PaidLeagueTransferTerms on item.PaidLeagueTransferTermsId equals terms.Id into transferTerms
        from terms in transferTerms.DefaultIfEmpty()
        where request.Status == ManualTransferStatus.Verified &&
            (request.FulfilmentStatus == ManualPaymentFulfilmentStatus.ReconciliationRequired || item != null)
        select new ReconciliationQuery
        {
            ReceiptId = claim.Id, Provenance = claim.SettlementProvenance, RequestId = request.Id, Reference = request.Reference, Tournament = tournament.Name,
            Player = player.GamerTag, Amount = terms == null ? claim.CreditedAmount : terms.RefundObligation, Currency = claim.Currency, VerifiedAt = claim.VerifiedAtUtc,
            CaseId = item == null ? null : item.Id, CaseState = item == null ? null : item.State,
            OriginalReason = item == null ? null : item.OriginalReason, Version = item == null ? null : item.Version,
            BankCreditReference = claim.NormalizedBankTransactionId, BankPostedAt = claim.BankPostedAt, Bank = request.BankName,
            AccountEnding = request.AccountNumber.Length >= 4 ? request.AccountNumber.Substring(request.AccountNumber.Length - 4) : ""
        };

    private async Task<string> OriginalReasonAsync(Guid requestId, CancellationToken token)
    {
        var entityId = requestId.ToString();
        var json = await db.AuditLogs.AsNoTracking().Where(x => x.Action == "ManualPaymentDecision" &&
            x.EntityName == nameof(ManualPaymentRequest) && x.EntityId == entityId)
            .OrderByDescending(x => x.CreatedDate).ThenByDescending(x => x.Id).Select(x => x.Changes).FirstOrDefaultAsync(token);
        if (json is not null)
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty("ReconciliationReason", out var reason) &&
                reason.ValueKind == JsonValueKind.String && reason.GetString() is { Length: > 0 and <= 500 } text)
                return text;
        }
        return "The verified credit could not fulfil registration.";
    }

    private sealed class ReconciliationQuery
    {
        public SettlementProvenance Provenance { get; init; }
        public Guid ReceiptId { get; init; }
        public Guid RequestId { get; init; }
        public string Reference { get; init; } = "";
        public string Tournament { get; init; } = "";
        public string Player { get; init; } = "";
        public decimal Amount { get; init; }
        public string Currency { get; init; } = "";
        public DateTimeOffset VerifiedAt { get; init; }
        public Guid? CaseId { get; init; }
        public ManualPaymentReconciliationState? CaseState { get; init; }
        public string? OriginalReason { get; init; }
        public byte[]? Version { get; init; }
        public string BankCreditReference { get; init; } = "";
        public DateTimeOffset BankPostedAt { get; init; }
        public string Bank { get; init; } = "";
        public string AccountEnding { get; init; } = "";
    }
}
