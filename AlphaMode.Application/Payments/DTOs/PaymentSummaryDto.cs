
using AlphaMode.Domain.Enums;

namespace AlphaMode.Application.Payments.DTOs;

public sealed record CompletedSettlementTotal(string Currency, SettlementProvenance Provenance, decimal Amount);

public class PaymentSummaryDto
{
    public decimal CompletedRevenue { get; set; }

    public IReadOnlyList<CompletedSettlementTotal> SettlementTotals { get; init; } = [];

    public decimal PendingAmount { get; set; }

    public int CompletedCount { get; set; }

    public int PendingCount { get; set; }

    public int FailedCount { get; set; }

    public int RefundedCount { get; set; }
}
