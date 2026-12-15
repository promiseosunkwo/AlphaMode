using System.Text.Json;
using AlphaMode.Application.Common.Models;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Payments.Services;

public sealed partial class ManualVerificationService
{
    public async Task<Result<PagedResult<ManualVerificationRow>>> ListAsync(ManualVerificationFilter filters, int page, int size,
        CancellationToken token = default)
    {
        if (await AuthorizedActorAsync() is null) return Result<PagedResult<ManualVerificationRow>>.Failure("Access denied.");
        if (filters.Tournament?.Length > 120 || filters.Player?.Length > 120 || filters.Reference?.Length > 20 ||
            filters.From > filters.Through || filters.Through == DateOnly.MaxValue ||
            filters.Status.HasValue && !Enum.IsDefined(filters.Status.Value) ||
            filters.Fulfilment.HasValue && !Enum.IsDefined(filters.Fulfilment.Value))
            return Result<PagedResult<ManualVerificationRow>>.Failure("Check the selected filters and UTC date range.");

        var now = clock.GetUtcNow();
        var query = Rows(now);
        var tournament = filters.Tournament?.Trim();
        var player = filters.Player?.Trim();
        var reference = filters.Reference?.Trim();
        if (!string.IsNullOrEmpty(tournament)) query = query.Where(x => x.Tournament.Contains(tournament));
        if (!string.IsNullOrEmpty(player)) query = query.Where(x => x.GamerTag.Contains(player) || x.PlayerName.Contains(player) || x.PlayerUsername.Contains(player));
        if (!string.IsNullOrEmpty(reference)) query = query.Where(x => x.Reference.StartsWith(reference));
        if (filters.ReceivingAccount is { } account) query = query.Where(x => x.AccountId == account);
        if (filters.Status is { } status) query = query.Where(x => x.Status == status);
        if (filters.Fulfilment is { } fulfilment) query = query.Where(x => x.Fulfilment == fulfilment);
        if (filters.From is { } from)
        {
            var lower = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            query = query.Where(x => x.IssuedAt >= lower);
        }
        if (filters.Through is { } through)
        {
            var upper = new DateTimeOffset(through.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            query = query.Where(x => x.IssuedAt < upper);
        }

        var rows = await AdminPaging.ReadAsync(query.OrderByDescending(x => x.IssuedAt).ThenByDescending(x => x.Id)
            .Select(x => new ManualVerificationRow(x.Id, x.Tournament, x.GamerTag, x.Bank, x.AccountEnding,
                x.Amount, x.Currency, x.Reference, x.IssuedAt, x.Deadline, x.Status, x.Fulfilment, x.Intent)), page, size, token);
        return Result<PagedResult<ManualVerificationRow>>.Success(rows);
    }

    public async Task<Result<IReadOnlyList<VerificationAccount>>> AccountsAsync(CancellationToken token = default)
    {
        if (await AuthorizedActorAsync() is null) return Result<IReadOnlyList<VerificationAccount>>.Failure("Access denied.");
        var accounts = await db.ReceivingBankAccounts.AsNoTracking()
            .Where(x => db.ManualPaymentRequests.Any(r => r.ReceivingBankAccountId == x.Id))
            .OrderBy(x => x.Nickname).ThenBy(x => x.Id).Select(x => new VerificationAccount(x.Id, x.Nickname)).ToListAsync(token);
        return Result<IReadOnlyList<VerificationAccount>>.Success(accounts);
    }

    public async Task<Result<ManualVerificationDetail>> GetAsync(Guid requestId, CancellationToken token = default)
    {
        if (await AuthorizedActorAsync() is null) return Result<ManualVerificationDetail>.Failure("Access denied.");
        var request = await Rows(clock.GetUtcNow()).Where(x => x.Id == requestId)
            .Select(x => new ManualVerificationRow(x.Id, x.Tournament, x.GamerTag, x.Bank, x.AccountEnding,
                x.Amount, x.Currency, x.Reference, x.IssuedAt, x.Deadline, x.Status, x.Fulfilment, x.Intent))
            .SingleOrDefaultAsync(token);
        if (request is null) return Result<ManualVerificationDetail>.Failure("Payment request was not found.");

        var evidence = await db.ManualTransferSubmissions.AsNoTracking().Where(x => x.ManualPaymentRequestId == requestId)
            .OrderByDescending(x => x.SubmittedAtUtc).ThenByDescending(x => x.Id)
            .Select(x => new VerificationEvidence(x.SenderName, x.SenderBank, x.TransferTime, x.SubmittedAtUtc)).ToListAsync(token);
        var decisions = await db.ManualPaymentDecisions.AsNoTracking().Where(x => x.ManualPaymentRequestId == requestId)
            .OrderByDescending(x => x.DecidedAtUtc).ThenByDescending(x => x.Id)
            .Select(x => new VerificationDecision(x.Kind, x.AdministratorId, x.Reason, x.PlayerMessage, x.DecidedAtUtc)).ToListAsync(token);
        var credit = await db.BankReceiptClaims.AsNoTracking().Where(x => x.ManualPaymentRequestId == requestId)
            .Select(x => new VerifiedBankCredit(x.NormalizedBankTransactionId, x.CreditedAmount, x.Currency,
                x.BankPostedAt, x.VerifiedAtUtc, x.Id, x.SettlementProvenance)).SingleOrDefaultAsync(token);
        string? reconciliation = null;
        if (request.Fulfilment == ManualPaymentFulfilmentStatus.ReconciliationRequired)
        {
            var id = requestId.ToString();
            var changes = await db.AuditLogs.AsNoTracking().Where(x => x.Action == "ManualPaymentDecision" &&
                x.EntityName == nameof(ManualPaymentRequest) && x.EntityId == id)
                .OrderByDescending(x => x.CreatedDate).ThenByDescending(x => x.Id).Select(x => x.Changes).FirstOrDefaultAsync(token);
            if (changes is not null)
            {
                using var audit = JsonDocument.Parse(changes);
                if (audit.RootElement.TryGetProperty("ReconciliationReason", out var property) && property.ValueKind == JsonValueKind.String)
                    reconciliation = property.GetString();
            }
        }
        return Result<ManualVerificationDetail>.Success(new(request, evidence, decisions, credit, reconciliation));
    }

    private IQueryable<VerificationQueryRow> Rows(DateTimeOffset now) =>
        from request in db.ManualPaymentRequests.AsNoTracking()
        join tournament in db.Tournaments.AsNoTracking() on request.TournamentId equals tournament.Id
        join player in db.Players.AsNoTracking() on request.PlayerId equals player.Id
        let effective = request.Status == ManualTransferStatus.AwaitingTransfer ? request.PaymentDeadlineUtc :
            request.VerificationHoldUntilUtc ?? request.PaymentDeadlineUtc
        let ordinary = db.TournamentEntryHolds.Where(x => x.Id == request.TournamentEntryHoldId)
            .Select(x => (DateTimeOffset?)x.ExpiresAtUtc).FirstOrDefault()
        let league = db.LeagueSeatReservations.Where(x => x.Id == request.LeagueSeatReservationId &&
            x.PlayerId == request.PlayerId && db.LeagueTiers.Any(t => t.Id == x.LeagueTierId && t.TournamentId == request.TournamentId))
            .Select(x => (DateTimeOffset?)x.ExpiresAtUtc).FirstOrDefault()
        let hold = ordinary ?? league
        let deadline = hold.HasValue && hold.Value < effective ? hold.Value : effective
        let active = request.Status == ManualTransferStatus.AwaitingTransfer || request.Status == ManualTransferStatus.Submitted ||
            request.Status == ManualTransferStatus.NeedsInformation
        select new VerificationQueryRow
        {
            Id = request.Id, Intent = request.SettlementIntent, AccountId = request.ReceivingBankAccountId, Tournament = tournament.Name, GamerTag = player.GamerTag,
            PlayerName = player.User.FirstName + " " + player.User.LastName, PlayerUsername = player.User.UserName ?? "",
            Bank = request.BankName, AccountEnding = request.AccountNumber.Length >= 4
                ? request.AccountNumber.Substring(request.AccountNumber.Length - 4) : "",
            Amount = request.ExpectedAmount, Currency = request.Currency, Reference = request.Reference,
            IssuedAt = request.IssuedAtUtc, Deadline = deadline,
            Status = active && deadline <= now ? ManualTransferStatus.Expired : request.Status,
            Fulfilment = request.FulfilmentStatus
        };

    private sealed class VerificationQueryRow
    {
        public SettlementIntent Intent { get; init; }
        public Guid Id { get; init; }
        public Guid AccountId { get; init; }
        public string Tournament { get; init; } = "";
        public string GamerTag { get; init; } = "";
        public string PlayerName { get; init; } = "";
        public string PlayerUsername { get; init; } = "";
        public string Bank { get; init; } = "";
        public string AccountEnding { get; init; } = "";
        public decimal Amount { get; init; }
        public string Currency { get; init; } = "";
        public string Reference { get; init; } = "";
        public DateTimeOffset IssuedAt { get; init; }
        public DateTimeOffset Deadline { get; init; }
        public ManualTransferStatus Status { get; init; }
        public ManualPaymentFulfilmentStatus Fulfilment { get; init; }
    }
}
