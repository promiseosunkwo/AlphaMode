using System.Security.Cryptography;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Leagues;
using AlphaMode.Application.Leagues.Interfaces;
using AlphaMode.Application.PlayerTournamentRegistrations.DTOs;
using AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;
using AlphaMode.Application.PlayerTournamentRegistrations.Services;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Payments.Services;

public sealed class ManualCheckoutService(IApplicationDbContext db, IQualificationAdministrator actor,
    ITournamentRegistrationLock tournamentLock, ILeagueTransaction leagueLock, TournamentPlayerRegistrationService registration,
    TimeProvider clock, LeagueQualificationService? transferEntitlement = null) : IManualCheckoutService
{
    public async Task<Result<Guid>> IssueAsync(Guid tournamentId, Guid? reservationId = null, CancellationToken token = default)
    {
        var player = await PlayerAsync(token);
        if (player is null || !player.Active) return Result<Guid>.Failure("An active player account is required.");
        return await WithLockAsync(tournamentId, async (tier, ct) =>
        {
            var now = clock.GetUtcNow();
            await ManualPaymentExpiry.ReleaseExpiredAsync(db, tournamentId, tier, now, ct);
            if (await HasUnresolvedCreditAsync(tournamentId, player.Id, ct))
                return Result<Guid>.Failure("A verified transfer for this tournament is awaiting reconciliation.");

            var existing = await db.ManualPaymentRequests.AsNoTracking().Where(x => x.TournamentId == tournamentId &&
                    x.PlayerId == player.Id && (x.Status == ManualTransferStatus.AwaitingTransfer ||
                    x.Status == ManualTransferStatus.Submitted || x.Status == ManualTransferStatus.NeedsInformation))
                .SingleOrDefaultAsync(ct);
            if (existing is not null)
            {
                if (reservationId.HasValue && reservationId != existing.LeagueSeatReservationId)
                    return Result<Guid>.Failure("The reservation does not match your current payment request.");
                if (CurrentStatus(existing.Status, existing.PaymentDeadlineUtc, existing.VerificationHoldUntilUtc, now) == ManualTransferStatus.Expired)
                    return Result<Guid>.Failure("Your payment request has expired and requires review.");
                if (existing.LeagueSeatReservationId is { } existingSeatId)
                {
                    var eventItem = await db.Tournaments.AsNoTracking().SingleAsync(x => x.Id == tournamentId, ct);
                    if (tier is null) return Result<Guid>.Failure("League configuration changed.");
                    var checkedSeat = await LeaguePaymentReservationPolicy.ValidateAsync(db, tier, eventItem, player.Id, existingSeatId, now, ct);
                    if (!checkedSeat.Succeeded) return Result<Guid>.Failure(checkedSeat.Error!);
                }
                else if (tier is not null || await HasFixturesOrLockedStageAsync(tournamentId, ct) ||
                    existing.TournamentEntryHoldId is not { } existingHoldId ||
                    !await db.TournamentEntryHolds.AnyAsync(x => x.Id == existingHoldId && x.PlayerId == player.Id &&
                        x.TournamentId == tournamentId && x.ReleasedAtUtc == null && x.ExpiresAtUtc > now, ct))
                {
                    return Result<Guid>.Failure("The payment request no longer has an active place.");
                }
                return Result<Guid>.Success(existing.Id);
            }

            var validation = await registration.ValidateNewRegistrationAsync(
                new RegisterPlayerForTournamentRequest { TournamentId = tournamentId, PlayerId = player.Id }, now, ct);
            if (!validation.Succeeded || validation.Value is null) return Result<Guid>.Failure(validation.Error!);
            var tournament = validation.Value.Tournament;
            if (tournament.EntryFee <= 0) return Result<Guid>.Failure("This tournament does not require payment.");

            if (tier is null)
            {
                if (reservationId.HasValue) return Result<Guid>.Failure("This tournament does not accept league reservations.");
                if (await HasFixturesOrLockedStageAsync(tournamentId, ct))
                    return Result<Guid>.Failure("The roster is locked or fixtures have already been generated.");
            }

            var configuration = await (from settings in db.TournamentManualPaymentSettings.AsNoTracking()
                join revision in db.ReceivingBankAccountRevisions.AsNoTracking() on settings.ReceivingBankAccountRevisionId equals revision.Id
                join account in db.ReceivingBankAccounts on settings.ReceivingBankAccountId equals account.Id
                where settings.TournamentId == tournamentId && revision.ReceivingBankAccountId == account.Id &&
                    account.Status == ReceivingBankAccountStatus.Active && revision.RevisionNumber == account.CurrentRevision &&
                    revision.Currency == settings.Currency &&
                    db.ReceivingBankAccountVerifications.Any(x => x.ReceivingBankAccountRevisionId == revision.Id)
                select new { Settings = settings, Revision = revision, Account = account }).SingleOrDefaultAsync(ct);
            if (configuration is null) return Result<Guid>.Failure("Manual payment is unavailable for this tournament.");

            LeagueSeatReservation? seat = null;
            var cutoff = Utc(tournament.StartDate);
            if (tournament.RegistrationDeadline is { } registrationDeadline) cutoff = Earlier(cutoff, Utc(registrationDeadline));
            if (tier is not null)
            {
                if (tournament.Format != TournamentFormat.League)
                    return Result<Guid>.Failure("League tournament configuration is invalid.");
                var block = await LeagueRosterQueries.GetRosterBlockAsync(db, tier, now, ct);
                if (block is not null) return Result<Guid>.Failure(block);
                cutoff = Earlier(cutoff, tier.ScheduledRosterLockAtUtc);
                var id = reservationId ?? await db.LeagueSeatReservations.AsNoTracking()
                    .Where(x => x.PlayerId == player.Id && x.LeagueTierId == tier.Id && x.LeagueSeasonId == tier.LeagueSeasonId &&
                        x.ReleasedAtUtc == null && x.ExpiresAtUtc > now)
                    .OrderBy(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
                if (id.HasValue)
                {
                    var check = await LeaguePaymentReservationPolicy.ValidateAsync(db, tier, tournament, player.Id, id.Value, now, ct);
                    if (!check.Succeeded || check.Value is null) return Result<Guid>.Failure(check.Error!);
                    seat = check.Value;
                    cutoff = Earlier(cutoff, seat.ExpiresAtUtc);
                }
                else
                {
                    if (tier.AdmissionMode != LeagueAdmissionMode.OpenRegistration ||
                        !await db.LeagueSeasons.AnyAsync(x => x.Id == tier.LeagueSeasonId && x.GameId == tournament.GameId &&
                            x.State != LeagueSeasonState.Completed, ct))
                        return Result<Guid>.Failure("An eligible league admission is required.");
                    if (await LeagueRosterQueries.ClaimedPlayers(db, tier.LeagueSeasonId, now).ContainsAsync(player.Id, ct))
                        return Result<Guid>.Failure("You already have a place in this league season.");
                    if (await LeagueRosterQueries.CountOccupiedAsync(db, tier, now, ct) >= Math.Min(tier.Capacity, tournament.MaxPlayers))
                        return Result<Guid>.Failure("This league is full.");
                }
            }
            else
            {
                var occupied = await LeagueRosterQueries.CurrentRegistrations(db).Where(x => x.TournamentId == tournamentId)
                    .Select(x => x.PlayerId).Union(db.TournamentEntryHolds.Where(x => x.TournamentId == tournamentId &&
                        x.ReleasedAtUtc == null && x.ExpiresAtUtc > now).Select(x => x.PlayerId)).CountAsync(ct);
                if (occupied >= tournament.MaxPlayers) return Result<Guid>.Failure("This tournament is full.");
            }

            if (cutoff <= now) return Result<Guid>.Failure("The payment window has closed.");
            var deadline = CappedHours(now, configuration.Settings.PaymentWindowHours, cutoff);
            var verificationDeadline = CappedHours(deadline, configuration.Settings.VerificationGraceHours, cutoff);
            var reference = await GenerateReferenceAsync(ct);
            if (reference is null) return Result<Guid>.Failure("A payment reference could not be issued. Please try again.");

            TournamentEntryHold? ordinary = null;
            if (tier is null)
            {
                ordinary = new TournamentEntryHold { TournamentId = tournamentId, PlayerId = player.Id,
                    HeldAtUtc = now, ExpiresAtUtc = deadline };
                db.TournamentEntryHolds.Add(ordinary);
            }
            else if (seat is null)
            {
                seat = new LeagueSeatReservation { LeagueSeasonId = tier.LeagueSeasonId, LeagueTierId = tier.Id,
                    PlayerId = player.Id, AdmissionSource = LeagueAdmissionSource.OpenRegistration, ReservedAtUtc = now,
                    ExpiresAtUtc = deadline };
                db.LeagueSeatReservations.Add(seat);
                db.LeagueMemberships.Add(new LeagueMembership { LeagueSeasonId = tier.LeagueSeasonId, LeagueTierId = tier.Id,
                    PlayerId = player.Id, AdmissionSource = LeagueAdmissionSource.OpenRegistration,
                    State = LeagueMembershipState.PendingAdmission, EffectiveFromUtc = now });
                tier.RosterRevision++;
            }

            var snapshot = configuration.Revision;
            // A concurrent disable or revision change must conflict with this issuance.
            configuration.Account.CoordinationToken = Guid.NewGuid();
            var simulation = await db.PilotReceivingAccountFixtures.AnyAsync(x => x.ReceivingBankAccountRevisionId == snapshot.Id, ct);
            var request = new ManualPaymentRequest
            {
                SettlementIntent = simulation ? SettlementIntent.PilotSimulation : SettlementIntent.ExternalBank,
                TournamentId = tournamentId, PlayerId = player.Id, TournamentEntryHoldId = ordinary?.Id, LeagueSeatReservationId = seat?.Id,
                ReceivingBankAccountId = snapshot.ReceivingBankAccountId, ReceivingBankAccountRevisionId = snapshot.Id,
                Reference = reference, ExpectedAmount = tournament.EntryFee, Currency = snapshot.Currency, BankName = snapshot.BankName,
                BankCode = snapshot.BankCode, AccountNumber = snapshot.AccountNumber, AccountHolder = snapshot.AccountHolder,
                Instructions = configuration.Settings.Instructions, IssuedAtUtc = now, PaymentDeadlineUtc = deadline,
                VerificationHoldUntilUtc = verificationDeadline
            };
            db.ManualPaymentRequests.Add(request);
            await db.SaveChangesAsync(ct);
            return Result<Guid>.Success(request.Id);
        }, token);
    }

    public async Task<Result<ManualCheckout>> GetAsync(Guid requestId, CancellationToken token = default)
    {
        var player = await PlayerAsync(token);
        if (player is null) return Result<ManualCheckout>.Failure("Payment request was not found.");
        var row = await (from request in db.ManualPaymentRequests.AsNoTracking()
            join tournament in db.Tournaments.AsNoTracking() on request.TournamentId equals tournament.Id
            where request.Id == requestId && request.PlayerId == player.Id
            select new { Request = request, tournament.Name, Registration = db.TournamentRegistrations
                .Where(x => x.Id == request.TournamentRegistrationId).Select(x => (TournamentRegistrationStatus?)x.Status).FirstOrDefault() })
            .SingleOrDefaultAsync(token);
        if (row is null) return Result<ManualCheckout>.Failure("Payment request was not found.");
        var r = row.Request;
        var status = CurrentStatus(r.Status, r.PaymentDeadlineUtc, r.VerificationHoldUntilUtc, clock.GetUtcNow());
        var now = clock.GetUtcNow();
        var unresolvedCredit = status == ManualTransferStatus.AwaitingTransfer &&
            await HasUnresolvedCreditAsync(r.TournamentId, player.Id, token);
        var expose = status == ManualTransferStatus.AwaitingTransfer && player.Active && !unresolvedCredit &&
            (r.TournamentEntryHoldId is { } ordinaryHoldId
                ? await db.TournamentEntryHolds.AnyAsync(x => x.Id == ordinaryHoldId && x.PlayerId == player.Id &&
                    x.TournamentId == r.TournamentId && x.ReleasedAtUtc == null && x.ExpiresAtUtc > now, token) &&
                    !await HasFixturesOrLockedStageAsync(r.TournamentId, token)
                : r.LeagueSeatReservationId is { } seatId && await CanShowLeagueTransferDetailsAsync(r, player.UserId, seatId, now, token));
        var reviewRequired = false;
        if (player.Active && !expose && status is (ManualTransferStatus.AwaitingTransfer or ManualTransferStatus.NeedsInformation) &&
            await IsTopUpAsync(r.Id, token))
        {
            reviewRequired = status == ManualTransferStatus.AwaitingTransfer || r.LeagueSeatReservationId is not { } followUpSeat ||
                !await CanShowLeagueTransferDetailsAsync(r, player.UserId, followUpSeat, now, token);
        }
        var message = reviewRequired ? "The top-up requires review. Do not send a payment." : status == ManualTransferStatus.NeedsInformation
            ? await db.ManualPaymentDecisions.AsNoTracking().Where(x => x.ManualPaymentRequestId == r.Id &&
                x.Kind == ManualPaymentDecisionKind.RequestInformation).OrderByDescending(x => x.DecidedAtUtc).ThenByDescending(x => x.Id)
                .Select(x => x.PlayerMessage).FirstOrDefaultAsync(token)
            : unresolvedCredit ? "A previous transfer is awaiting reconciliation. Check its status before sending another payment." : null;
        var credit = status == ManualTransferStatus.Verified
            ? await PlayerManualFinancialProjection.Credits(db, player.UserId).SingleOrDefaultAsync(x => x.RequestId == r.Id, token)
            : null;
        if (r.SettlementIntent == SettlementIntent.PilotSimulation)
        {
            expose = false;
            message = "Simulated — no funds moved. Do not send a bank transfer.";
        }
        return Result<ManualCheckout>.Success(new(r.Id, row.Name, r.ExpectedAmount, r.Currency, expose ? r.BankName : "",
            expose ? r.AccountHolder : "", expose ? r.AccountNumber : "", r.Reference, expose ? r.Instructions : "", r.PaymentDeadlineUtc,
            r.VerificationHoldUntilUtc, status, message, r.FulfilmentStatus,
            PlayerManualFinancialProjection.Describe(status, r.Currency, credit), row.Registration, reviewRequired, r.SettlementIntent));
    }

    private async Task<bool> CanShowLeagueTransferDetailsAsync(ManualPaymentRequest request, string user, Guid seatId,
        DateTimeOffset now, CancellationToken token)
    {
        var tier = await db.LeagueTiers.AsNoTracking().SingleOrDefaultAsync(x => x.TournamentId == request.TournamentId, token);
        if (tier is null) return false;
        var tournament = await db.Tournaments.AsNoTracking().SingleAsync(x => x.Id == request.TournamentId, token);
        if (await IsTopUpAsync(request.Id, token))
            return transferEntitlement is not null && (await transferEntitlement.WithTopUpEntitlementAsync(request.Id, user,
                (_, _) => Task.FromResult(Result<bool>.Success(true)), token)).Succeeded;
        return (await LeaguePaymentReservationPolicy.ValidateAsync(db, tier, tournament, request.PlayerId, seatId, now, token)).Succeeded;
    }

    private Task<bool> IsTopUpAsync(Guid requestId, CancellationToken token) =>
        db.PaidLeagueTransferTerms.AsNoTracking().AnyAsync(x => x.TopUpRequestId == requestId, token);

    public async Task<Result> SubmitAsync(Guid requestId, ManualTransferEvidence evidence, CancellationToken token = default)
    {
        var player = await PlayerAsync(token);
        if (player is null || !player.Active) return Result.Failure("Payment request was not found.");
        var request = await db.ManualPaymentRequests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == requestId && x.PlayerId == player.Id, token);
        if (request is null) return Result.Failure("Payment request was not found.");
        if (request.SettlementIntent == SettlementIntent.PilotSimulation)
            return Result.Failure("This pilot request uses synthetic evidence. Do not submit bank transfer details.");
        var name = evidence.SenderName?.Trim() ?? "";
        var bank = evidence.SenderBank?.Trim() ?? "";
        var sent = evidence.TransferTime.ToUniversalTime();
        if (name.Length is < 1 or > 150 || bank.Length is < 1 or > 120 || sent == default || sent > clock.GetUtcNow())
            return Result.Failure("Enter a sender name, bank, and a valid transfer time.");

        var isTopUp = await IsTopUpAsync(requestId, token);
        async Task<Result<bool>> SubmitUnderLockAsync(LeagueTier? tier, CancellationToken ct)
        {
            var r = await db.ManualPaymentRequests.SingleOrDefaultAsync(x => x.Id == requestId && x.PlayerId == player.Id, ct);
            if (r is null) return Result<bool>.Failure("Payment request was not found.");
            if (await db.ManualTransferSubmissions.AnyAsync(x => x.ManualPaymentRequestId == requestId &&
                x.SenderName == name && x.SenderBank == bank && x.TransferTime == sent, ct))
                return Result<bool>.Success(true);

            var now = clock.GetUtcNow();
            var status = CurrentStatus(r.Status, r.PaymentDeadlineUtc, r.VerificationHoldUntilUtc, now);
            if (status is not (ManualTransferStatus.AwaitingTransfer or ManualTransferStatus.NeedsInformation))
                return Result<bool>.Failure("This payment request is not accepting a new submission.");

            if (r.LeagueSeatReservationId is { } seatId && tier is not null)
            {
                var eventItem = await db.Tournaments.AsNoTracking().SingleAsync(x => x.Id == r.TournamentId, ct);
                var check = await LeaguePaymentReservationPolicy.ValidateAsync(db, tier, eventItem, player.Id, seatId, now, ct);
                if ((!check.Succeeded || check.Value is null) && !isTopUp) return Result<bool>.Failure(check.Error!);
                if (r.Status == ManualTransferStatus.AwaitingTransfer &&
                    check.Value?.AdmissionSource == LeagueAdmissionSource.OpenRegistration &&
                    r.VerificationHoldUntilUtc is { } until && until > check.Value.ExpiresAtUtc)
                {
                    var hold = await db.LeagueSeatReservations.SingleAsync(x => x.Id == seatId, ct);
                    hold.ExpiresAtUtc = until;
                }
            }
            else if (r.TournamentEntryHoldId is { } holdId && tier is null)
            {
                var hold = await db.TournamentEntryHolds.SingleOrDefaultAsync(x => x.Id == holdId && x.PlayerId == player.Id &&
                    x.TournamentId == r.TournamentId && x.ReleasedAtUtc == null && x.ExpiresAtUtc > now, ct);
                if (hold is null || await HasFixturesOrLockedStageAsync(r.TournamentId, ct))
                    return Result<bool>.Failure("The roster is locked or the reserved place is unavailable.");
                if (r.Status == ManualTransferStatus.AwaitingTransfer && r.VerificationHoldUntilUtc is { } until &&
                    until > hold.ExpiresAtUtc)
                    hold.ExpiresAtUtc = until;
            }
            else return Result<bool>.Failure("Payment request no longer has a valid reservation.");

            db.ManualTransferSubmissions.Add(new ManualTransferSubmission { ManualPaymentRequestId = r.Id,
                SenderName = name, SenderBank = bank, TransferTime = sent, SubmittedAtUtc = now });
            r.Status = ManualTransferStatus.Submitted;
            await db.SaveChangesAsync(ct);
            return Result<bool>.Success(true);
        }
        if (isTopUp && transferEntitlement is null)
            return Result.Failure("The top-up requires review.");
        var result = isTopUp
            ? await transferEntitlement!.WithTopUpEntitlementAsync(requestId, player.UserId, SubmitUnderLockAsync, token)
            : await WithLockAsync(request.TournamentId, SubmitUnderLockAsync, token);
        return result.Succeeded ? Result.Success() : Result.Failure(result.Error!);
    }

    public async Task<Result<PagedResult<PlayerManualPayment>>> ListAsync(int page = 1, int pageSize = 10, CancellationToken token = default)
    {
        var player = await PlayerAsync(token);
        if (player is null) return Result<PagedResult<PlayerManualPayment>>.Failure("An authenticated player account is required.");
        var now = clock.GetUtcNow();
        var requests = from r in db.ManualPaymentRequests.AsNoTracking()
                       join t in db.Tournaments.AsNoTracking() on r.TournamentId equals t.Id
                       where r.PlayerId == player.Id
                       select new { Id = (Guid?)r.Id, Key = r.Id, r.TournamentId, Tournament = t.Name, Reference = (string?)r.Reference,
                           Status = (ManualTransferStatus?)r.Status, Deadline = (DateTimeOffset?)r.PaymentDeadlineUtc,
                           Verification = r.VerificationHoldUntilUtc, Sort = r.IssuedAtUtc };
        var admissions = from m in db.LeagueMemberships.AsNoTracking()
                         join tier in db.LeagueTiers.AsNoTracking() on m.LeagueTierId equals tier.Id
                         join t in db.Tournaments.AsNoTracking() on tier.TournamentId equals t.Id
                         join seat in db.LeagueSeatReservations.AsNoTracking() on new { m.LeagueSeasonId, m.LeagueTierId, m.PlayerId }
                             equals new { seat.LeagueSeasonId, seat.LeagueTierId, seat.PlayerId }
                         where m.PlayerId == player.Id && m.State == LeagueMembershipState.PendingAdmission &&
                             m.AdmissionSource == LeagueAdmissionSource.DirectSelection && seat.AdmissionSource == m.AdmissionSource &&
                             seat.ReleasedAtUtc == null && seat.ExpiresAtUtc > now && !db.ManualPaymentRequests.Any(r =>
                                 r.PlayerId == player.Id && r.TournamentId == t.Id &&
                                 (r.Status == ManualTransferStatus.AwaitingTransfer || r.Status == ManualTransferStatus.Submitted ||
                                  r.Status == ManualTransferStatus.NeedsInformation ||
                                  r.FulfilmentStatus == ManualPaymentFulfilmentStatus.ReconciliationRequired))
                         select new { Id = (Guid?)null, Key = seat.Id, TournamentId = t.Id, Tournament = t.Name,
                             Reference = (string?)null, Status = (ManualTransferStatus?)null, Deadline = (DateTimeOffset?)seat.ExpiresAtUtc,
                             Verification = (DateTimeOffset?)null, Sort = seat.ReservedAtUtc };
        var rows = await PortalPaging.ReadAsync(requests.Concat(admissions).OrderByDescending(x => x.Sort).ThenBy(x => x.Key),
            page, pageSize, token);
        var verifiedIds = rows.Items.Where(x => x.Id.HasValue && x.Status == ManualTransferStatus.Verified)
            .Select(x => x.Id!.Value).ToArray();
        var credits = verifiedIds.Length == 0 ? new Dictionary<Guid, PlayerManualFinancialProjection.Credit>()
            : await PlayerManualFinancialProjection.Credits(db, player.UserId)
                .Where(x => verifiedIds.Contains(x.RequestId)).ToDictionaryAsync(x => x.RequestId, token);
        var items = rows.Items.Select(x => new PlayerManualPayment(x.Id, x.TournamentId, x.Tournament, x.Reference,
            x.Status is { } status ? CurrentStatus(status, x.Deadline!.Value, x.Verification, now) : null,
            x.Status is ManualTransferStatus.Submitted or ManualTransferStatus.NeedsInformation ? x.Verification ?? x.Deadline : x.Deadline,
            x.Id is { } id && credits.TryGetValue(id, out var credit) ? credit.Describe() : null)).ToList();
        return Result<PagedResult<PlayerManualPayment>>.Success(PagedResult<PlayerManualPayment>.Create(items, rows.Page, rows.PageSize, rows.TotalCount));
    }

    private async Task<Result<T>> WithLockAsync<T>(Guid tournamentId, Func<LeagueTier?, CancellationToken, Task<Result<T>>> action, CancellationToken token)
    {
        try
        {
            return await ManualPaymentTransactions.ExecuteAsync(db, tournamentLock, leagueLock, tournamentId, action, token);
        }
        catch (DbUpdateException)
        {
            return Result<T>.Failure("The payment request changed or could not be saved. Refresh and try again.");
        }
    }

    private Task<bool> HasUnresolvedCreditAsync(Guid tournamentId, Guid playerId, CancellationToken token) =>
        db.ManualPaymentRequests.AnyAsync(x => x.TournamentId == tournamentId && x.PlayerId == playerId &&
            x.FulfilmentStatus == ManualPaymentFulfilmentStatus.ReconciliationRequired, token);

    private async Task<PlayerIdentity?> PlayerAsync(CancellationToken token)
    {
        var userId = await actor.GetUserIdAsync();
        if (string.IsNullOrWhiteSpace(userId)) return null;
        return await db.Players.AsNoTracking().Where(x => x.UserId == userId)
            .Select(x => new PlayerIdentity(x.Id, x.IsActive, x.UserId)).SingleOrDefaultAsync(token);
    }

    private async Task<string?> GenerateReferenceAsync(CancellationToken token)
    {
        const string alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var reference = "AM-" + new string(Enumerable.Range(0, 12)
                .Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray());
            if (!await db.ManualPaymentRequests.AnyAsync(x => x.Reference == reference, token)) return reference;
        }
        return null;
    }

    private async Task<bool> HasFixturesOrLockedStageAsync(Guid tournamentId, CancellationToken token) =>
        await ManualPaymentTransactions.HasFixturesOrLockedStageAsync(db, tournamentId, token);

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    private static DateTimeOffset Earlier(DateTimeOffset one, DateTimeOffset two) => one < two ? one : two;
    private static DateTimeOffset CappedHours(DateTimeOffset from, int hours, DateTimeOffset until) =>
        (until - from).TotalHours <= hours ? until : from.AddHours(hours);
    private static ManualTransferStatus CurrentStatus(ManualTransferStatus status, DateTimeOffset deadline, DateTimeOffset? verification, DateTimeOffset now) =>
        status == ManualTransferStatus.AwaitingTransfer && deadline <= now ||
        status is ManualTransferStatus.Submitted or ManualTransferStatus.NeedsInformation && (verification ?? deadline) <= now
            ? ManualTransferStatus.Expired : status;

    private sealed record PlayerIdentity(Guid Id, bool Active, string UserId);
}
