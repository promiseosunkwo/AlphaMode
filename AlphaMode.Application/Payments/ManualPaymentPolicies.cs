using AlphaMode.Application.Common.Models;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Application.Payments;

public enum ManualPaymentPermission { ManageAccounts, VerifyAccounts, ConfigureTournamentPayments, VerifyTransfers, ReconcileReceipts, VerifyOperatingEntityOwnership, ApprovePaidLeagueTransfers }

public interface IManualPaymentAuthorization
{
    Task<string?> GetAuthorizedActorIdAsync(ManualPaymentPermission permission);
}

public sealed record BankAccountDetails(string Nickname, string BankName, string? BankCode, string AccountHolder, string Currency);
public sealed record BankAccountInput(BankAccountDetails Details, string AccountNumber);
public sealed record BankAccountSummary(Guid Id, Guid RevisionId, int RevisionNumber, BankAccountDetails Details, string MaskedAccount,
    ReceivingBankAccountStatus Status, DateTimeOffset? VerifiedAtUtc, string? VerifiedByAdminId, IReadOnlyList<string> Tournaments);
public sealed record BankAccountRevisionHistory(int Revision, string BankName, string Holder, string Currency,
    string CreatedBy, DateTimeOffset CreatedAtUtc, string? VerifiedBy, DateTimeOffset? VerifiedAtUtc);
public sealed record BankAccountAuditHistory(string Action, string? ActorId, DateTime DateUtc, string? Reason);
public sealed record BankAccountHistory(IReadOnlyList<BankAccountRevisionHistory> Revisions, IReadOnlyList<BankAccountAuditHistory> Events);
public sealed record ManualTournamentSettingsInput(Guid AccountRevisionId, int PaymentWindowHours, int VerificationGraceHours, string? Instructions);
public sealed record ManualTournamentSettingsView(Guid TournamentId, string TournamentName, decimal EntryFee, ManualTournamentSettingsInput? Settings,
    IReadOnlyList<BankAccountSummary> EligibleAccounts);

public interface IManualPaymentFoundationService
{
    Task<Result<IReadOnlyList<BankAccountSummary>>> GetAccountsAsync(CancellationToken token = default);
    Task<Result<BankAccountHistory>> GetAccountHistoryAsync(Guid accountId, CancellationToken token = default);
    Task<Result> AddAccountAsync(BankAccountInput input, string? reason, CancellationToken token = default);
    Task<Result> EditAccountAsync(Guid accountId, Guid expectedRevisionId, BankAccountDetails input, string? reason, CancellationToken token = default);
    Task<Result> VerifyAsync(Guid accountId, Guid expectedRevisionId, string? accountNumber, string? bankInstitutionCode, string? method, string? evidenceReference, string? reason, CancellationToken token = default);
    Task<Result> DeleteUnusedAccountAsync(Guid accountId, Guid expectedRevisionId, string? reason, CancellationToken token = default);
    Task<Result> SetStatusAsync(Guid accountId, Guid expectedRevisionId, ReceivingBankAccountStatus status, string? reason, CancellationToken token = default);
    Task<Result<ManualTournamentSettingsView>> GetTournamentAsync(Guid tournamentId, CancellationToken token = default);
    Task<Result> SaveTournamentAsync(Guid tournamentId, ManualTournamentSettingsInput? input, CancellationToken token = default);
}
