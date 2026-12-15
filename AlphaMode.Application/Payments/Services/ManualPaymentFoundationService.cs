using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Leagues.Interfaces;
using AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Payments.Services;

public sealed class ManualPaymentFoundationService(IApplicationDbContext db, IManualPaymentAuthorization authorization,
    ITournamentRegistrationLock tournamentLock, ILeagueTransaction leagueLock, TimeProvider clock)
    : IManualPaymentFoundationService
{
    public async Task<Result<IReadOnlyList<BankAccountSummary>>> GetAccountsAsync(CancellationToken token = default)
    {
        if (await Actor(ManualPaymentPermission.ManageAccounts) is null)
            return Result<IReadOnlyList<BankAccountSummary>>.Failure("Access denied.");
        return Result<IReadOnlyList<BankAccountSummary>>.Success(await ReadAccountsAsync(false, token));
    }

    public async Task<Result<BankAccountHistory>> GetAccountHistoryAsync(Guid accountId, CancellationToken token = default)
    {
        if (await Actor(ManualPaymentPermission.ManageAccounts) is null) return Result<BankAccountHistory>.Failure("Access denied.");
        if (!await db.ReceivingBankAccounts.AnyAsync(x => x.Id == accountId, token))
            return Result<BankAccountHistory>.Failure("Receiving account was not found.");

        var revisions = await (from revision in db.ReceivingBankAccountRevisions.AsNoTracking()
                               where revision.ReceivingBankAccountId == accountId
                               join verification in db.ReceivingBankAccountVerifications.AsNoTracking()
                                   on revision.Id equals verification.ReceivingBankAccountRevisionId into verified
                               from verification in verified.DefaultIfEmpty()
                               orderby revision.RevisionNumber descending
                               select new BankAccountRevisionHistory(revision.RevisionNumber, revision.BankName,
                                   revision.AccountHolder, revision.Currency, revision.CreatedByAdminId, revision.CreatedAtUtc,
                                   verification == null ? null : verification.VerifiedByAdminId,
                                   verification == null ? null : verification.VerifiedAtUtc)).ToListAsync(token);
        var entityId = accountId.ToString();
        var events = await db.AuditLogs.AsNoTracking().Where(x => x.EntityName == nameof(ReceivingBankAccount) && x.EntityId == entityId)
            .OrderByDescending(x => x.CreatedDate).ThenByDescending(x => x.Id).Take(100)
            .Select(x => new { x.Action, x.UserId, x.CreatedDate, x.Changes }).ToListAsync(token);
        var history = events.Select(x => new BankAccountAuditHistory(x.Action, x.UserId, x.CreatedDate, ReadReason(x.Changes))).ToList();
        return Result<BankAccountHistory>.Success(new(revisions, history));
    }

    private static string? ReadReason(string? changes)
    {
        if (changes is null) return null;
        try
        {
            using var json = JsonDocument.Parse(changes);
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("Reason", out var reason) &&
                reason.ValueKind == JsonValueKind.String ? reason.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    public async Task<Result> AddAccountAsync(BankAccountInput input, string? reason, CancellationToken token = default)
    {
        var actor = await Actor(ManualPaymentPermission.ManageAccounts);
        if (actor is null) return Result.Failure("Access denied.");
        if (!ValidReason(reason) || !TryDetails(input.Details, out var details))
            return Result.Failure("Enter valid bank details, including a six-digit NIP institution code, and a change reason of up to 500 characters.");
        if (details.BankCode == "000000") return Result.Failure("This institution code is reserved for synthetic pilot fixtures.");
        var number = string.Concat((input.AccountNumber ?? "").Where(c => c != ' ' && c != '-'));
        if (number.Length is < 4 or > 34 || number.Any(c => !char.IsAsciiDigit(c)))
            return Result.Failure("Enter an account number containing 4–34 digits.");
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(number)));
        if (await db.ReceivingBankAccounts.AnyAsync(x => x.BankInstitutionCode == details.BankCode && x.AccountNumberFingerprint == fingerprint, token))
            return Result.Failure("This receiving account is already on file.");

        var account = new ReceivingBankAccount { Nickname = details.Nickname,
            BankInstitutionCode = details.BankCode!, AccountNumberFingerprint = fingerprint, CurrentRevision = 1 };
        var revision = MakeRevision(account, details, number, actor);
        db.ReceivingBankAccounts.Add(account);
        db.ReceivingBankAccountRevisions.Add(revision);
        Audit("ReceivingAccountAdded", account.Id, actor, reason!.Trim(), revision.Id);
        return await SaveAsync(token);
    }

    public async Task<Result> EditAccountAsync(Guid accountId, Guid expectedRevisionId, BankAccountDetails input, string? reason,
        CancellationToken token = default)
    {
        var actor = await Actor(ManualPaymentPermission.ManageAccounts);
        if (actor is null) return Result.Failure("Access denied.");
        if (!ValidReason(reason) || !TryDetails(input, out var details))
            return Result.Failure("Enter valid bank details, including a six-digit NIP institution code, and a change reason of up to 500 characters.");
        var pair = await CurrentAsync(accountId, expectedRevisionId, token);
        if (pair is null) return Stale();
        var (account, original) = pair.Value;
        if (account.Status == ReceivingBankAccountStatus.Archived) return Result.Failure("Archived accounts are read-only.");

        if (account.BankInstitutionCode == "000000") return Result.Failure("Synthetic pilot revisions are immutable.");
        if (!string.Equals(account.BankInstitutionCode, details.BankCode, StringComparison.Ordinal))
            return Result.Failure("Create a new receiving account when the routing bank changes.");
        account.Nickname = details.Nickname;
        var revisionId = original.Id;
        if (original.BankName != details.BankName || original.BankCode != details.BankCode ||
            original.AccountHolder != details.AccountHolder || original.Currency != details.Currency)
        {
            account.CurrentRevision++;
            account.Status = ReceivingBankAccountStatus.Disabled;
            var revision = MakeRevision(account, details, original.AccountNumber, actor);
            db.ReceivingBankAccountRevisions.Add(revision);
            revisionId = revision.Id;
        }
        account.CoordinationToken = Guid.NewGuid();
        Audit("ReceivingAccountEdited", account.Id, actor, reason!.Trim(), revisionId);
        return await SaveAsync(token);
    }

    public async Task<Result> VerifyAsync(Guid accountId, Guid expectedRevisionId, string? accountNumber, string? bankInstitutionCode, string? method, string? evidenceReference, string? reason,
        CancellationToken token = default)
    {
        var actor = await Actor(ManualPaymentPermission.VerifyAccounts);
        if (actor is null) return Result.Failure("Access denied.");
        if (!ValidReason(reason) || string.IsNullOrWhiteSpace(method) || method.Trim().Length > 300 ||
            evidenceReference?.Trim().Length > 200)
            return Result.Failure("Record the independent verification method and a reason. Keep the evidence reference under 201 characters.");
        var pair = await CurrentAsync(accountId, expectedRevisionId, token);
        if (pair is null) return Stale();
        var (account, revision) = pair.Value;
        if (account.Status == ReceivingBankAccountStatus.Archived) return Result.Failure("Archived accounts are read-only.");
        if (revision.BankCode == "000000") return Result.Failure("Use the pilot fixture verification workflow for a synthetic account.");
        var normalized = string.Concat((accountNumber ?? "").Where(c => c != ' ' && c != '-'));
        if (normalized != revision.AccountNumber || bankInstitutionCode?.Trim() != account.BankInstitutionCode)
            return Result.Failure("The independently checked account number or NIP institution code does not match this revision.");
        if (await db.ReceivingBankAccountVerifications.AnyAsync(x => x.ReceivingBankAccountRevisionId == revision.Id, token))
            return Result.Failure("This revision has already been verified.");
        account.CoordinationToken = Guid.NewGuid();
        db.ReceivingBankAccountVerifications.Add(new ReceivingBankAccountVerification
        {
            ReceivingBankAccountRevisionId = revision.Id, VerifiedByAdminId = actor,
            VerifiedAtUtc = clock.GetUtcNow(), Method = method.Trim(), EvidenceReference = evidenceReference?.Trim()
        });
        Audit("ReceivingAccountVerified", account.Id, actor, reason!.Trim(), revision.Id);
        return await SaveAsync(token);
    }

    public async Task<Result> DeleteUnusedAccountAsync(Guid accountId, Guid expectedRevisionId, string? reason,
        CancellationToken token = default)
    {
        var actor = await Actor(ManualPaymentPermission.ManageAccounts);
        if (actor is null) return Result.Failure("Access denied.");
        if (!ValidReason(reason)) return Result.Failure("Enter a change reason of up to 500 characters.");
        var pair = await CurrentAsync(accountId, expectedRevisionId, token);
        if (pair is null) return Stale();

        var (account, revision) = pair.Value;
        if (account.Status != ReceivingBankAccountStatus.Disabled || account.CurrentRevision != 1 ||
            await db.ReceivingBankAccountVerifications.AnyAsync(x => x.ReceivingBankAccountRevisionId == revision.Id, token) ||
            await db.TournamentManualPaymentSettings.AnyAsync(x => x.ReceivingBankAccountId == account.Id, token) ||
            await db.ManualPaymentRequests.AnyAsync(x => x.ReceivingBankAccountId == account.Id, token))
            return Result.Failure("Only unused, unverified accounts with a single revision can be deleted. Deactivate accounts with history.");

        // The account rowversion and restrictive foreign keys protect against concurrent verification or assignment.
        db.ReceivingBankAccountRevisions.Remove(revision);
        db.ReceivingBankAccounts.Remove(account);
        Audit("ReceivingAccountDeleted", account.Id, actor, reason!.Trim(), revision.Id);
        return await SaveAsync(token);
    }

    public async Task<Result> SetStatusAsync(Guid accountId, Guid expectedRevisionId, ReceivingBankAccountStatus status, string? reason,
        CancellationToken token = default)
    {
        var actor = await Actor(ManualPaymentPermission.ManageAccounts);
        if (actor is null) return Result.Failure("Access denied.");
        if (!ValidReason(reason) || !Enum.IsDefined(status)) return Result.Failure("Enter a reason and a valid account status.");
        var pair = await CurrentAsync(accountId, expectedRevisionId, token);
        if (pair is null) return Stale();
        var (account, revision) = pair.Value;
        if (account.Status == ReceivingBankAccountStatus.Archived) return Result.Failure("Archived accounts are read-only.");
        if (account.Status == status) return Result.Success();

        if (status == ReceivingBankAccountStatus.Active &&
            !await db.ReceivingBankAccountVerifications.AnyAsync(x => x.ReceivingBankAccountRevisionId == revision.Id, token))
            return Result.Failure("Verify the current revision before activating this account.");
        if (status == ReceivingBankAccountStatus.Archived &&
            (await db.TournamentManualPaymentSettings.AnyAsync(x => x.ReceivingBankAccountId == account.Id, token) ||
             await db.ManualPaymentRequests.AnyAsync(x => x.ReceivingBankAccountId == account.Id &&
                (x.Status == ManualTransferStatus.AwaitingTransfer || x.Status == ManualTransferStatus.Submitted ||
                 x.Status == ManualTransferStatus.NeedsInformation || x.FulfilmentStatus == ManualPaymentFulfilmentStatus.ReconciliationRequired), token)))
            return Result.Failure("Reassign tournaments and resolve outstanding requests before archiving this account.");

        account.Status = status;
        account.CoordinationToken = Guid.NewGuid();
        Audit("ReceivingAccountStatusChanged", account.Id, actor, reason!.Trim(), revision.Id, status.ToString());
        return await SaveAsync(token);
    }

    public async Task<Result<ManualTournamentSettingsView>> GetTournamentAsync(Guid tournamentId, CancellationToken token = default)
    {
        if (await Actor(ManualPaymentPermission.ConfigureTournamentPayments) is null)
            return Result<ManualTournamentSettingsView>.Failure("Access denied.");
        var tournament = await db.Tournaments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tournamentId, token);
        if (tournament is null) return Result<ManualTournamentSettingsView>.Failure("Tournament was not found.");
        var settings = await db.TournamentManualPaymentSettings.AsNoTracking().Where(x => x.TournamentId == tournamentId)
            .Select(x => new ManualTournamentSettingsInput(x.ReceivingBankAccountRevisionId, x.PaymentWindowHours,
                x.VerificationGraceHours, x.Instructions)).SingleOrDefaultAsync(token);
        return Result<ManualTournamentSettingsView>.Success(new(tournament.Id, tournament.Name, tournament.EntryFee, settings,
            await ReadAccountsAsync(true, token)));
    }

    public async Task<Result> SaveTournamentAsync(Guid tournamentId, ManualTournamentSettingsInput? input, CancellationToken token = default)
    {
        var actor = await Actor(ManualPaymentPermission.ConfigureTournamentPayments);
        if (actor is null) return Result.Failure("Access denied.");
        var leagueSeasonId = await db.LeagueTiers.AsNoTracking().Where(x => x.TournamentId == tournamentId)
            .Select(x => (Guid?)x.LeagueSeasonId).SingleOrDefaultAsync(token);
        if (leagueSeasonId is null)
            return await tournamentLock.ExecuteAsync(tournamentId,
                ct => SaveTournamentCoreAsync(tournamentId, input, actor, leagueSeasonId, ct), token);

        var outcome = await leagueLock.ExecuteAsync(leagueSeasonId.Value, [tournamentId], async ct =>
        {
            var result = await SaveTournamentCoreAsync(tournamentId, input, actor, leagueSeasonId, ct);
            return result.Succeeded ? Result<bool>.Success(true) : Result<bool>.Failure(result.Error!);
        }, token);
        return outcome.Succeeded ? Result.Success() : Result.Failure(outcome.Error!);
    }

    private async Task<Result> SaveTournamentCoreAsync(Guid tournamentId, ManualTournamentSettingsInput? input, string actor,
        Guid? expectedSeason, CancellationToken token)
    {
        var actualSeason = await db.LeagueTiers.AsNoTracking().Where(x => x.TournamentId == tournamentId)
            .Select(x => (Guid?)x.LeagueSeasonId).SingleOrDefaultAsync(token);
        if (actualSeason != expectedSeason) return Result.Failure("League configuration changed. Reload the tournament and try again.");
        var tournament = await db.Tournaments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tournamentId, token);
        if (tournament is null) return Result.Failure("Tournament was not found.");
        var settings = await db.TournamentManualPaymentSettings.SingleOrDefaultAsync(x => x.TournamentId == tournamentId, token);
        if (input is null)
        {
            if (settings is null) return Result.Success();
            db.TournamentManualPaymentSettings.Remove(settings);
            Audit("TournamentManualPaymentsUnassigned", tournamentId, actor, "Receiving account unassigned.", settings.ReceivingBankAccountRevisionId,
                entity: nameof(Tournament));
            return await SaveAsync(token);
        }

        if (tournament.EntryFee <= 0) return Result.Failure("Set a paid entry fee in the tournament editor first.");
        if (input.PaymentWindowHours < 1 || input.VerificationGraceHours < 0 ||
            input.Instructions?.Trim().Length > 1000)
            return Result.Failure("Check the payment window, verification grace, and instructions.");

        var pair = await (from revision in db.ReceivingBankAccountRevisions
                          join account in db.ReceivingBankAccounts on revision.ReceivingBankAccountId equals account.Id
                          where revision.Id == input.AccountRevisionId && revision.RevisionNumber == account.CurrentRevision &&
                              account.Status == ReceivingBankAccountStatus.Active &&
                              db.ReceivingBankAccountVerifications.Any(x => x.ReceivingBankAccountRevisionId == revision.Id)
                          select new { Account = account, Revision = revision }).SingleOrDefaultAsync(token);
        if (pair is null) return Result.Failure("Select an active, verified account revision.");
        // This compare-and-write on the account row makes disabling or revising it race safely with assignment.
        pair.Account.CoordinationToken = Guid.NewGuid();
        if (settings is null)
        {
            settings = new TournamentManualPaymentSettings { TournamentId = tournamentId };
            db.TournamentManualPaymentSettings.Add(settings);
        }
        settings.ReceivingBankAccountId = pair.Account.Id;
        settings.ReceivingBankAccountRevisionId = pair.Revision.Id;
        settings.Currency = pair.Revision.Currency;
        settings.PaymentWindowHours = input.PaymentWindowHours;
        settings.VerificationGraceHours = input.VerificationGraceHours;
        settings.Instructions = input.Instructions?.Trim() ?? "";
        Audit("TournamentManualPaymentsConfigured", tournamentId, actor, "Manual transfer settings saved.", pair.Revision.Id,
            entity: nameof(Tournament));
        return await SaveAsync(token);
    }

    private Task<string?> Actor(ManualPaymentPermission permission) => authorization.GetAuthorizedActorIdAsync(permission);

    private async Task<(ReceivingBankAccount, ReceivingBankAccountRevision)?> CurrentAsync(Guid id, Guid revisionId, CancellationToken token)
    {
        var query = await (from account in db.ReceivingBankAccounts
                           join revision in db.ReceivingBankAccountRevisions on account.Id equals revision.ReceivingBankAccountId
                           where account.Id == id && revision.Id == revisionId && account.CurrentRevision == revision.RevisionNumber
                           select new { Account = account, Revision = revision }).SingleOrDefaultAsync(token);
        return query is null ? null : (query.Account, query.Revision);
    }

    private async Task<IReadOnlyList<BankAccountSummary>> ReadAccountsAsync(bool eligibleOnly, CancellationToken token)
    {
        var rows = await (from account in db.ReceivingBankAccounts.AsNoTracking()
                          join revision in db.ReceivingBankAccountRevisions.AsNoTracking() on account.Id equals revision.ReceivingBankAccountId
                          where revision.RevisionNumber == account.CurrentRevision
                          join verification in db.ReceivingBankAccountVerifications.AsNoTracking()
                              on revision.Id equals verification.ReceivingBankAccountRevisionId into verified
                          from verification in verified.DefaultIfEmpty()
                          where !eligibleOnly || (account.Status == ReceivingBankAccountStatus.Active && verification != null)
                          orderby account.Nickname, account.Id
                          select new { Account = account, Revision = revision, Verification = verification }).ToListAsync(token);
        var assignments = eligibleOnly ? null : (await (
            from settings in db.TournamentManualPaymentSettings.AsNoTracking()
            join tournament in db.Tournaments.AsNoTracking() on settings.TournamentId equals tournament.Id
            orderby tournament.Name, tournament.Id
            select new { settings.ReceivingBankAccountId, tournament.Name }).ToListAsync(token))
            .ToLookup(x => x.ReceivingBankAccountId, x => x.Name);
        return rows.Select(x => new BankAccountSummary(x.Account.Id, x.Revision.Id, x.Revision.RevisionNumber,
            new(x.Account.Nickname, x.Revision.BankName, x.Revision.BankCode, x.Revision.AccountHolder, x.Revision.Currency),
            "•••• " + x.Revision.AccountNumber[^Math.Min(4, x.Revision.AccountNumber.Length)..],
            x.Account.Status, x.Verification?.VerifiedAtUtc, x.Verification?.VerifiedByAdminId,
            assignments is null ? [] : assignments[x.Account.Id].ToArray())).ToArray();
    }

    private ReceivingBankAccountRevision MakeRevision(ReceivingBankAccount account, BankAccountDetails d, string number, string actor) =>
        new() { ReceivingBankAccountId = account.Id, RevisionNumber = account.CurrentRevision, BankName = d.BankName,
            BankCode = account.BankInstitutionCode, AccountHolder = d.AccountHolder, AccountNumber = number, Currency = d.Currency,
            CreatedByAdminId = actor, CreatedAtUtc = clock.GetUtcNow() };

    private void Audit(string action, Guid id, string actor, string reason, Guid revision, string? status = null,
        string entity = nameof(ReceivingBankAccount)) =>
        db.AuditLogs.Add(new AuditLog { Action = action, EntityName = entity, EntityId = id.ToString(), UserId = actor,
            Changes = JsonSerializer.Serialize(new { Reason = reason, RevisionId = revision, Status = status }) });

    private async Task<Result> SaveAsync(CancellationToken token)
    {
        try { await db.SaveChangesAsync(token); return Result.Success(); }
        catch (DbUpdateConcurrencyException) { return Stale(); }
        catch (DbUpdateException) { return Result.Failure("The change could not be saved. Check for conflicting account or tournament settings and try again."); }
    }

    private static bool ValidReason(string? reason) => !string.IsNullOrWhiteSpace(reason) && reason.Trim().Length <= 500;
    private static Result Stale() => Result.Failure("The account or payment settings changed. Refresh and try again.");

    private static bool TryDetails(BankAccountDetails input, out BankAccountDetails value)
    {
        value = new(input.Nickname.Trim(), input.BankName.Trim(), string.IsNullOrWhiteSpace(input.BankCode) ? null : input.BankCode.Trim(),
            input.AccountHolder.Trim(), input.Currency.Trim().ToUpperInvariant());
        return value.Nickname.Length is > 0 and <= 80 && value.BankName.Length is > 0 and <= 120 &&
            value.BankCode is { Length: 6 } bankCode && bankCode.All(char.IsAsciiDigit) && value.AccountHolder.Length is > 0 and <= 150 &&
            value.Currency.Length == 3 && value.Currency.All(c => c is >= 'A' and <= 'Z');
    }
}
