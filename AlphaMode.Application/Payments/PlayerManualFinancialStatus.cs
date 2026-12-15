using AlphaMode.Domain.Enums;

namespace AlphaMode.Application.Payments;

public sealed record PlayerManualFinancialStatus(string Label, string Currency, decimal? VerifiedAmount = null,
    decimal RefundedAmount = 0m, decimal? ReconciliationBalance = null, SettlementProvenance? Provenance = null);
