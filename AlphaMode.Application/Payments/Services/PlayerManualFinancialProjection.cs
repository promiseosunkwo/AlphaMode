using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Payments.Services;

internal static class PlayerManualFinancialProjection
{
    internal static IQueryable<Credit> Credits(IApplicationDbContext db, string ownerId)
    {
        return from claim in db.BankReceiptClaims.AsNoTracking()
               join request in db.ManualPaymentRequests.AsNoTracking() on claim.ManualPaymentRequestId equals request.Id
               join player in db.Players.AsNoTracking() on request.PlayerId equals player.Id
               join item in db.ManualPaymentReconciliationCases.AsNoTracking() on claim.Id equals item.BankReceiptClaimId into cases
               from item in cases.DefaultIfEmpty()
               where player.UserId == ownerId && request.Status == ManualTransferStatus.Verified
               select new Credit
               {
                   RequestId = request.Id, PaymentId = claim.PaymentId, Currency = claim.Currency,
                   Verified = claim.CreditedAmount, Fulfilment = request.FulfilmentStatus,
                   State = item == null ? null : item.State,
                   Refunded = item == null ? 0m : db.ManualPaymentReconciliationEvents
                       .Where(e => e.ReconciliationCaseId == item.Id && e.Action == ManualPaymentReconciliationAction.RecordRefund)
                       .Sum(e => e.RefundAmount) ?? 0m
               };
    }

    internal static PlayerManualFinancialStatus Describe(ManualTransferStatus status, string currency, Credit? credit)
    {
        if (credit is not null)
        {
            var label = credit.State switch
            {
                ManualPaymentReconciliationState.Refunded => "Refunded",
                ManualPaymentReconciliationState.PartiallyRefunded => "Partially Refunded",
                ManualPaymentReconciliationState.RefundRequired => "Refund Required",
                _ when credit.Fulfilment == ManualPaymentFulfilmentStatus.Registered => "Payment Confirmed — Registered",
                _ when credit.Fulfilment == ManualPaymentFulfilmentStatus.ReconciliationRequired => "Payment Confirmed — Registration Pending",
                _ => "Payment Confirmed"
            };
            var remaining = credit.Fulfilment == ManualPaymentFulfilmentStatus.ReconciliationRequired ||
                credit.State == ManualPaymentReconciliationState.Refunded
                ? Math.Max(0m, credit.Verified - credit.Refunded) : (decimal?)null;
            return new(label, credit.Currency, credit.Verified, credit.Refunded, remaining);
        }
        return new(status switch
        {
            ManualTransferStatus.AwaitingTransfer => "Awaiting Payment",
            ManualTransferStatus.Submitted => "Awaiting Admin Confirmation",
            ManualTransferStatus.NeedsInformation => "Needs information",
            _ => status.ToString()
        }, currency);
    }

    internal sealed class Credit
    {
        public Guid RequestId { get; init; }
        public Guid PaymentId { get; init; }
        public string Currency { get; init; } = "";
        public decimal Verified { get; init; }
        public decimal Refunded { get; init; }
        public ManualPaymentFulfilmentStatus Fulfilment { get; init; }
        public ManualPaymentReconciliationState? State { get; init; }

        public PlayerManualFinancialStatus Describe() => PlayerManualFinancialProjection.Describe(ManualTransferStatus.Verified, Currency, this);
    }
}
