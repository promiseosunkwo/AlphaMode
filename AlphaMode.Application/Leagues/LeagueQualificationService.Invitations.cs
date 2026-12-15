using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Application.PlayerTournamentRegistrations.DTOs;
using AlphaMode.Application.PlayerTournamentRegistrations.Services;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Leagues;

public sealed record LeaguePlayerInvitation(Guid Id, string Season, int Tier, string Tournament, Guid TournamentId,
    Guid ReservationId, LeagueInvitationState State, DateTimeOffset Deadline, bool RequiresPayment, DateTimeOffset? PaymentDeadline, bool HasPaidTierTwoPlace);

public sealed partial class LeagueQualificationService
{
    public async Task<Result<IReadOnlyList<LeaguePlayerInvitation>>> InboxAsync(IQualificationAdministrator identity, CancellationToken token = default)
    {
        var user = await identity.GetUserIdAsync();
        if (user is null) return Result<IReadOnlyList<LeaguePlayerInvitation>>.Failure("Sign in to view your invitations.");
        var now = clock.GetUtcNow();
        var rows = await (from invite in db.TournamentInvitations.AsNoTracking()
            join seat in db.LeagueSeatReservations on invite.LeagueSeatReservationId equals seat.Id
            join player in db.Players on seat.PlayerId equals player.Id
            join tier in db.LeagueTiers on seat.LeagueTierId equals tier.Id
            join season in db.LeagueSeasons on tier.LeagueSeasonId equals season.Id
            join tournament in db.Tournaments on tier.TournamentId equals tournament.Id
            where player.UserId == user && seat.AdmissionSource == LeagueAdmissionSource.Qualification
            orderby invite.IssuedAtUtc descending, invite.Id
            select new LeaguePlayerInvitation(invite.Id, season.Name, tier.Ordinal, tournament.Name, tournament.Id, seat.Id,
                invite.State == LeagueInvitationState.Pending && invite.DeadlineAtUtc <= now ? LeagueInvitationState.Expired : invite.State,
                invite.DeadlineAtUtc, tournament.EntryFee > 0,
                invite.State == LeagueInvitationState.Accepted && tournament.EntryFee > 0 && seat.ReleasedAtUtc == null
                    ? seat.ExpiresAtUtc : null, invite.PaidSourceMembershipId.HasValue)).ToListAsync(token);
        return Result<IReadOnlyList<LeaguePlayerInvitation>>.Success(rows);
    }

    public async Task<Result<Guid>> IssueNextAsync(Guid runId, Guid operationId, bool replacement, CancellationToken token = default)
    {
        var actor = await authorization.GetAuthorizedActorIdAsync(LeaguePermission.RunQualification);
        if (actor is null) return Result<Guid>.Failure("Access denied.");
        return await IssueCoreAsync(runId, operationId, replacement, actor, token);
    }

    private async Task<Result<Guid>> IssueCoreAsync(Guid runId, Guid operationId, bool replacement, string? actor, CancellationToken token, Guid? vacancyInvitation = null)
    {
        if (operationId == Guid.Empty) return Result<Guid>.Failure("An invitation operation identifier is required.");
        var route = await FindRunRouteAsync(runId, token);
        if (route is null) return Result<Guid>.Failure("Qualification run not found.");
        var expiry = await ExpireTierInvitationsCoreAsync(route.SeasonId, route.TierId, null, token);
        if (!expiry.Succeeded) return Result<Guid>.Failure(expiry.Error!);
        var ids = await LeagueRosterQueries.GetTournamentIdsAsync(db, route.SeasonId, token);
        var result = await transaction.ExecuteSerializableAsync(route.SeasonId, ids.Append(route.SourceId).ToArray(), async ct =>
        {
            if (!(await LeagueRosterQueries.GetTournamentIdsAsync(db, route.SeasonId, ct)).ToHashSet().SetEquals(ids))
                return Result<Guid>.Failure("League links changed. Reload and retry.");
            var run = await db.LeagueQualificationRuns.SingleAsync(x => x.Id == runId, ct);
            var existing = await (from invite in db.TournamentInvitations
                join seat in db.LeagueSeatReservations on invite.LeagueSeatReservationId equals seat.Id
                join candidate in db.LeagueQualificationCandidates on seat.QualificationCandidateId equals candidate.Id
                where invite.OperationId == operationId
                select new { invite.Id, candidate.LeagueQualificationRunId }).SingleOrDefaultAsync(ct);
            if (existing is not null)
                return existing.LeagueQualificationRunId == runId ? Result<Guid>.Success(existing.Id) : Result<Guid>.Failure("Operation belongs to another run.");
            if (!await VerifySourceAsync(run, route, actor ?? "qualification-worker", ct))
                return Result<Guid>.Success(Guid.Empty, "The qualification run requires source review.");
            var rule = await db.QualificationRules.AsNoTracking().SingleAsync(x => x.Id == run.QualificationRuleId, ct);
            if ((await FindRuleAsync(route.TierId, ct))?.Id != rule.Id)
                return Result<Guid>.Failure("This rule is no longer current.");
            var tier = await db.LeagueTiers.SingleAsync(x => x.Id == route.TierId, ct);
            var tournament = await db.Tournaments.SingleAsync(x => x.Id == tier.TournamentId, ct);
            var now = clock.GetUtcNow();
            if (await LeagueRosterQueries.GetRosterBlockAsync(db, tier, now, ct) is { } block)
                return Result<Guid>.Failure(block);
            if (tournament.Status != TournamentStatus.RegistrationOpen || tournament.RegistrationDeadline is not { } closes ||
                closes <= now.UtcDateTime)
                return Result<Guid>.Failure("Tournament registration must be open.");
            if (replacement && tier.ScheduledRosterLockAtUtc.AddHours(-tier.ReplacementCutoffHours) <= now)
                return Result<Guid>.Failure("The automatic replacement cutoff has passed.");
            var deadline = now.AddHours(replacement ? tier.ReplacementInvitationHours : tier.InitialInvitationHours);
            if (deadline > tier.ScheduledRosterLockAtUtc || deadline.UtcDateTime > closes)
                return Result<Guid>.Failure("The full invitation window would extend beyond registration or roster lock.");
            var occupied = await LeagueRosterQueries.CountOccupiedAsync(db, tier, now, ct);
            var qualified = await db.LeagueMemberships.Where(x => x.LeagueTierId == tier.Id && x.AdmissionSource == LeagueAdmissionSource.Qualification &&
                    x.State == LeagueMembershipState.Active).Select(x => x.PlayerId)
                .Union(db.LeagueSeatReservations.Where(x => x.LeagueTierId == tier.Id && x.AdmissionSource == LeagueAdmissionSource.Qualification &&
                    x.ReleasedAtUtc == null).Select(x => x.PlayerId)).CountAsync(ct);
            var available = Math.Min(tier.QualificationPlaces - qualified, Math.Min(tier.Capacity, tournament.MaxPlayers) - occupied);
            if (available <= 0) return Result<Guid>.Failure("The qualification allocation or tier is full.");
            var prior = db.LeagueSeatReservations.Where(x => x.LeagueTierId == tier.Id && x.QualificationCandidateId != null);
            Guid? vacancyId = null;
            LeagueQualificationDispute? vacancyDispute = null;
            HashSet<Guid>? vacancyAwards = null;
            if (replacement)
            {
                vacancyId = await (from offer in db.TournamentInvitations
                    join seat in prior on offer.LeagueSeatReservationId equals seat.Id
                    where seat.ReleasedAtUtc != null && (vacancyInvitation == null || offer.Id == vacancyInvitation) &&
                        (!db.LeagueQualificationVacancyRecoveries.Any(r => r.ReservationId == seat.Id) ||
                         db.LeagueQualificationVacancyRecoveries.Where(r => r.ReservationId == seat.Id)
                             .OrderByDescending(r => r.RecordedAtUtc).ThenByDescending(r => r.Id).Select(r => r.ReviewedRunId).FirstOrDefault() == runId) &&
                        (offer.State == LeagueInvitationState.Declined || offer.State == LeagueInvitationState.Expired ||
                         (offer.State == LeagueInvitationState.Accepted &&
                          !db.LeagueMemberships.Any(m => m.LeagueTierId == tier.Id && m.PlayerId == seat.PlayerId &&
                              (m.State != LeagueMembershipState.Ended || m.TournamentRegistrationId != null)))) &&
                        !db.TournamentInvitations.Any(x => x.ReplacesReservationId == seat.Id)
                    orderby offer.Id == operationId descending, offer.RespondedAtUtc, offer.Id
                    select (Guid?)seat.Id).FirstOrDefaultAsync(ct);
                if (vacancyId is null) return Result<Guid>.Failure("There is no released qualification vacancy to replace.");
                available = 1;
                vacancyDispute = await db.LeagueQualificationDisputes.SingleOrDefaultAsync(x => x.VacancyReservationId == vacancyId && x.SupersededAtUtc == null, ct);
                if (vacancyDispute is not null)
                {
                    if (vacancyDispute.LeagueQualificationRunId != run.Id)
                        return Result<Guid>.Failure("The vacancy's previous run needs an audited review before it can be reoffered.");
                    if (vacancyDispute.ResolvedAtUtc == null)
                        return Result<Guid>.Failure("This vacancy requires a finalized official playoff.");
                    vacancyAwards = await ReadDisputeAwardsAsync(vacancyDispute.Id, ct);
                }
            }
            var pendingLower = from invitation in db.TournamentInvitations
                join seat in db.LeagueSeatReservations on invitation.LeagueSeatReservationId equals seat.Id
                join lower in db.LeagueTiers on seat.LeagueTierId equals lower.Id
                where tier.Ordinal == 1 && seat.LeagueSeasonId == tier.LeagueSeasonId && lower.Ordinal > tier.Ordinal &&
                    seat.AdmissionSource == LeagueAdmissionSource.Qualification && seat.ReleasedAtUtc == null &&
                    invitation.State == LeagueInvitationState.Pending
                select new { Offer = invitation, Seat = seat, Tier = lower };
            var claimed = LeagueRosterQueries.ClaimedPlayers(db, tier.LeagueSeasonId, now);
            var paidTierTwo = PaidTierTwoPlaces(tier.LeagueSeasonId);
            var candidates = await (from candidate in db.LeagueQualificationCandidates
                join player in db.Players on candidate.PlayerId equals player.Id
                where candidate.LeagueQualificationRunId == runId && player.IsActive &&
                    (!claimed.Contains(player.Id) || (tier.Ordinal == 1 && paidTierTwo.Any(x => x.PlayerId == player.Id)) || pendingLower.Any(x => x.Seat.PlayerId == player.Id) &&
                     !db.LeagueMemberships.Any(x => x.LeagueSeasonId == tier.LeagueSeasonId && x.PlayerId == player.Id &&
                         x.State != LeagueMembershipState.Ended)) &&
                    !prior.Any(x => x.PlayerId == player.Id)
                orderby candidate.Rank, candidate.Sequence
                select new { Candidate = candidate, player.UserId }).ToListAsync(ct);
            foreach (var group in candidates.Where(x => replacement || x.Candidate.Rank <= rule.LastRank).GroupBy(x => x.Candidate.Rank))
            {
                var eligible = new List<Guid>();
                foreach (var item in group)
                    if (!await HigherTierEntitlementAsync(tier, item.Candidate.PlayerId, ct)) eligible.Add(item.Candidate.PlayerId);
                if (eligible.Count == 0) continue;
                var dispute = await db.LeagueQualificationDisputes.SingleOrDefaultAsync(x => x.LeagueQualificationRunId == run.Id &&
                    x.FirstAffectedRank == group.Key && x.ParentRoundId == null && x.VacancyReservationId == null, ct);
                if (dispute is not null && dispute.ResolvedAtUtc is null)
                {
                    if (replacement) return Result<Guid>.Failure("This rank boundary requires an official finalized playoff.");
                    continue;
                }
                if (vacancyAwards is not null)
                {
                    eligible.RemoveAll(id => !vacancyAwards.Contains(id));
                    if (eligible.Count == 0) continue;
                }
                else if (!replacement && dispute is not null)
                {
                    var awards = await ReadDisputeAwardsAsync(dispute.Id, ct);
                    eligible.RemoveAll(id => !awards.Contains(id));
                    if (eligible.Count == 0) continue;
                }

                if (replacement && vacancyDispute is null && await (
                    from entrant in db.LeagueQualificationDisputePlayers
                    join scope in db.LeagueQualificationDisputes on entrant.DisputeId equals scope.Id
                    where scope.LeagueQualificationRunId == runId && scope.VacancyReservationId != null &&
                        scope.ResolvedAtUtc == null && scope.SupersededAtUtc == null && eligible.Contains(entrant.PlayerId)
                    select entrant.Id).AnyAsync(ct))
                    return Result<Guid>.Failure("An earlier replacement playoff must resolve these candidates first.");

                if (eligible.Count > available)
                {
                    if (!replacement)
                        return Result<Guid>.Failure("There are not enough places for this tied group. An official playoff is required.");
                    StageDispute(run.Id, group.Key, group.Key + eligible.Count - 1, group.Key, 1, eligible, now,
                        vacancyReservation: vacancyId);
                    Audit(actor ?? "qualification-worker", nameof(LeagueQualificationRun), run.Id, "LeagueReplacementPlayoffRequired",
                        new { Rank = group.Key, Vacancy = vacancyId, Contenders = eligible.Count });
                    await db.SaveChangesAsync(ct);
                    return Result<Guid>.Success(Guid.Empty, "The next replacement place requires an official playoff.");
                }
                var selected = group.First(x => x.Candidate.PlayerId == eligible[0]);
                var lowerOffer = await pendingLower.SingleOrDefaultAsync(x => x.Seat.PlayerId == selected.Candidate.PlayerId, ct);
                if (lowerOffer is not null)
                {
                    CloseOffer(lowerOffer.Offer, lowerOffer.Seat, lowerOffer.Tier, now, LeagueInvitationState.Superseded, selected.UserId);
                    await db.SaveChangesAsync(ct);
                }
                var paidSourceId = tier.Ordinal == 1 ? await paidTierTwo.Where(x => x.PlayerId == selected.Candidate.PlayerId)
                    .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct) : null;
                var seat = new LeagueSeatReservation
                {
                    LeagueSeasonId = tier.LeagueSeasonId, LeagueTierId = tier.Id, PlayerId = selected.Candidate.PlayerId,
                    QualificationCandidateId = selected.Candidate.Id, AdmissionSource = LeagueAdmissionSource.Qualification,
                    ReservedAtUtc = now, ExpiresAtUtc = deadline
                };
                var invite = new TournamentInvitation
                {
                    LeagueSeatReservationId = seat.Id, OperationId = operationId, IssuedAtUtc = now, DeadlineAtUtc = deadline,
                    IsReplacement = replacement, ReplacesReservationId = vacancyId, PaidSourceMembershipId = paidSourceId
                };
                db.LeagueSeatReservations.Add(seat);
                db.TournamentInvitations.Add(invite);
                tier.RosterRevision++;
                ManualPaymentJournal.Stage(db, "LeagueQualificationInvitationIssued", nameof(TournamentInvitation), invite.Id, actor,
                    new { runId, tier.Id, seat.PlayerId, replacement }, selected.UserId, "League qualification invitation",
                    $"Review your {tournament.Name} invitation in League Invitations before {deadline:u}.", now);
                await db.SaveChangesAsync(ct);
                return Result<Guid>.Success(invite.Id);
            }
            return Result<Guid>.Failure("No eligible candidate remains in this run.");
        }, token);
        return result.Succeeded && result.Value == Guid.Empty ? Result<Guid>.Failure(result.Message!) : result;
    }

    public async Task<Result<bool>> RespondAsync(Guid invitationId, bool accept, IQualificationAdministrator identity,
        TournamentPlayerRegistrationService registration, CancellationToken token = default, string? retainReason = null)
    {
        var user = await identity.GetUserIdAsync();
        if (user is null) return Result<bool>.Failure("Sign in to respond to an invitation.");
        var link = await (from invite in db.TournamentInvitations
            join seat in db.LeagueSeatReservations on invite.LeagueSeatReservationId equals seat.Id
            join candidate in db.LeagueQualificationCandidates on seat.QualificationCandidateId equals candidate.Id
            join player in db.Players on seat.PlayerId equals player.Id
            where invite.Id == invitationId && player.UserId == user
            select new { candidate.LeagueQualificationRunId, seat.LeagueSeasonId, seat.LeagueTierId }).SingleOrDefaultAsync(token);
        if (link is null) return Result<bool>.Failure("Invitation not found.");
        var route = await FindRunRouteAsync(link.LeagueQualificationRunId, token);
        if (route is null || route.SeasonId != link.LeagueSeasonId || route.TierId != link.LeagueTierId)
            return Result<bool>.Failure("The invitation does not match the qualification route.");
        var ids = await LeagueRosterQueries.GetTournamentIdsAsync(db, route.SeasonId, token);
        var result = await transaction.ExecuteSerializableAsync(route.SeasonId, ids.Append(route.SourceId).ToArray(), async ct =>
        {
            if (!(await LeagueRosterQueries.GetTournamentIdsAsync(db, route.SeasonId, ct)).ToHashSet().SetEquals(ids))
                return Result<bool>.Failure("League linkage changed. Reload and retry.");
            var invite = await db.TournamentInvitations.SingleAsync(x => x.Id == invitationId, ct);
            var seat = await db.LeagueSeatReservations.SingleAsync(x => x.Id == invite.LeagueSeatReservationId, ct);
            var player = await db.Players.AsNoTracking().SingleOrDefaultAsync(x => x.Id == seat.PlayerId && x.UserId == user, ct);
            if (player is null) return Result<bool>.Failure("Invitation not found.");
            if (invite.State == (accept ? LeagueInvitationState.Accepted : LeagueInvitationState.Declined))
                return Result<bool>.Success(true);
            var now = clock.GetUtcNow();
            var tier = await db.LeagueTiers.SingleAsync(x => x.Id == route.TierId, ct);
            if (seat.ReleasedAtUtc.HasValue || invite.State != LeagueInvitationState.Pending)
                return Result<bool>.Failure("This invitation is no longer pending.");
            if (invite.DeadlineAtUtc <= now)
            {
                await ExpirePendingAsync(tier, now, ct);
                await db.SaveChangesAsync(ct);
                return Result<bool>.Success(false, "The invitation expired.");
            }
            if (!accept)
            {
                if (invite.PaidSourceMembershipId is { } source)
                {
                    if (string.IsNullOrWhiteSpace(retainReason) || retainReason.Trim().Length > 500)
                        return Result<bool>.Failure("Confirm that you want to retain Tier 2 and enter a reason of up to 500 characters.");
                    if (!await PaidTierTwoPlaces(tier.LeagueSeasonId).AnyAsync(x => x.Id == source && x.PlayerId == player.Id, ct))
                        return Result<bool>.Failure("Your original paid Tier 2 place has changed.");
                    var transfer = await db.LeagueTransferRequests.SingleOrDefaultAsync(x => x.OperationId == invite.Id, ct);
                    if (transfer?.State == LeagueTransferState.Pending)
                    {
                        transfer.State = LeagueTransferState.Cancelled;
                        transfer.ResolvedAtUtc = now;
                        var leg = await db.LeagueTransferLegs.SingleAsync(x => x.LeagueTransferRequestId == transfer.Id, ct);
                        leg.IsOpen = false;
                    }
                    Audit(user, nameof(TournamentInvitation), invite.Id, "PaidTierTwoRetained",
                        new { SourceMembershipId = source, Reason = retainReason.Trim() });
                }
                CloseOffer(invite, seat, tier, now, LeagueInvitationState.Declined, user);
                await db.SaveChangesAsync(ct);
                return Result<bool>.Success(true);
            }
            if (invite.PaidSourceMembershipId.HasValue)
                return Result<bool>.Failure("This opportunity requires separate financial transfer approval.");
            var run = await db.LeagueQualificationRuns.SingleAsync(x => x.Id == route.RunId, ct);
            if (!await VerifySourceAsync(run, route, user, ct))
            {
                var source = await ReadSourceAsync(route.SourceId, route.GameId, ct);
                var candidate = await db.LeagueQualificationCandidates.SingleAsync(x => x.Id == seat.QualificationCandidateId, ct);
                var rule = await db.QualificationRules.SingleAsync(x => x.Id == run.QualificationRuleId, ct);
                // A current, undisputed primary place at precisely the same competitive rank is the only automatic review exception.
                if (invite.IsReplacement || !run.IsCurrent || run.FingerprintVersion != FingerprintVersion || source is null ||
                    candidate.Rank < rule.FirstRank || candidate.Rank > rule.LastRank ||
                    source.Ranks.Count(x => x.Rank == candidate.Rank) != 1 ||
                    !source.Ranks.Any(x => x.PlayerId == player.Id && x.Rank == candidate.Rank) ||
                    await db.LeagueQualificationCandidates.CountAsync(x => x.LeagueQualificationRunId == run.Id &&
                        x.Rank == candidate.Rank, ct) != 1)
                    return Result<bool>.Success(false, "Acceptance is paused until the source change is reviewed.");
            }
            if (await LeagueRosterQueries.GetRosterBlockAsync(db, tier, now, ct) is { } block)
                return Result<bool>.Failure(block);
            if (await HigherTierEntitlementAsync(tier, player.Id, ct) ||
                await db.LeagueMemberships.AnyAsync(x => x.LeagueSeasonId == tier.LeagueSeasonId && x.PlayerId == player.Id &&
                    x.State != LeagueMembershipState.Ended, ct))
                return Result<bool>.Failure("A higher-tier entitlement or another active league claim must be resolved first.");
            var validation = await registration.ValidateNewRegistrationAsync(new RegisterPlayerForTournamentRequest
                { PlayerId = player.Id, TournamentId = tier.TournamentId }, now, ct, applyingOwnedHold: true);
            if (!validation.Succeeded) return Result<bool>.Failure(validation.Error!);
            var membership = new LeagueMembership
            {
                LeagueSeasonId = tier.LeagueSeasonId, LeagueTierId = tier.Id, PlayerId = player.Id,
                AdmissionSource = LeagueAdmissionSource.Qualification, EffectiveFromUtc = now, State = LeagueMembershipState.PendingAdmission
            };
            var tournament = validation.Value!.Tournament;
            if (tournament.EntryFee == 0)
            {
                var entry = registration.StageRegistration(tournament.Id, player.Id);
                membership.State = LeagueMembershipState.Active;
                membership.TournamentRegistrationId = entry.Id;
                seat.ReleasedAtUtc = now;
            }
            else
            {
                var settings = await db.TournamentManualPaymentSettings.AsNoTracking().SingleOrDefaultAsync(x => x.TournamentId == tournament.Id, ct);
                if (settings is null || tournament.RegistrationDeadline is not { } closes)
                    return Result<bool>.Failure("Manual payment settings are required before accepting this paid offer.");
                seat.ExpiresAtUtc = Min(now.AddHours(settings.PaymentWindowHours), tier.ScheduledRosterLockAtUtc,
                    new DateTimeOffset(DateTime.SpecifyKind(closes, DateTimeKind.Utc)));
                if (seat.ExpiresAtUtc <= now) return Result<bool>.Failure("The payment window is closed.");
            }
            db.LeagueMemberships.Add(membership);
            invite.State = LeagueInvitationState.Accepted;
            invite.RespondedAtUtc = now;
            tier.RosterRevision++;
            ManualPaymentJournal.Stage(db, "LeagueQualificationInvitationAccepted", nameof(TournamentInvitation), invite.Id, user,
                new { tier.Id, seat.PlayerId, RequiresPayment = tournament.EntryFee > 0 }, user, "League invitation accepted",
                tournament.EntryFee > 0 ? "Continue to bank transfer checkout in League Invitations." : "Your league registration is confirmed.", now);
            await db.SaveChangesAsync(ct);
            return Result<bool>.Success(true);
        }, token);
        return result.Succeeded && !result.Value ? Result<bool>.Failure(result.Message!) : result;
    }

    private IQueryable<LeagueMembership> PaidTierTwoPlaces(Guid seasonId) =>
        from membership in db.LeagueMemberships.AsNoTracking()
        join tier in db.LeagueTiers on membership.LeagueTierId equals tier.Id
        join registration in LeagueRosterQueries.CurrentRegistrations(db) on membership.TournamentRegistrationId equals registration.Id
        join request in db.ManualPaymentRequests on registration.Id equals request.TournamentRegistrationId
        join receipt in db.BankReceiptClaims on request.Id equals receipt.ManualPaymentRequestId
        join payment in db.Payments on receipt.PaymentId equals payment.Id
        where membership.LeagueSeasonId == seasonId && membership.State == LeagueMembershipState.Active &&
            tier.Ordinal == 2 && tier.LeagueSeasonId == seasonId && registration.PlayerId == membership.PlayerId &&
            registration.TournamentId == tier.TournamentId && request.PlayerId == membership.PlayerId &&
            request.TournamentId == tier.TournamentId && request.Status == ManualTransferStatus.Verified &&
            request.FulfilmentStatus == ManualPaymentFulfilmentStatus.Registered && request.ExpectedAmount > 0 &&
            receipt.ReceivingBankAccountId == request.ReceivingBankAccountId && receipt.CreditedAmount == request.ExpectedAmount &&
            receipt.Currency == request.Currency && payment.TournamentRegistrationId == registration.Id &&
            payment.PlayerId == membership.PlayerId && payment.TournamentId == tier.TournamentId &&
            payment.Amount == receipt.CreditedAmount && payment.Currency == receipt.Currency &&
            payment.Method == PaymentMethod.BankTransfer && payment.Status == PaymentStatus.Completed
        select membership;

    private async Task<HashSet<Guid>> ReadDisputeAwardsAsync(Guid root, CancellationToken token)
    {
        var ids = new HashSet<Guid> { root };
        var pending = new[] { root };
        while (pending.Length > 0)
        {
            pending = await (from child in db.LeagueQualificationDisputes
                join round in db.LeagueQualificationPlayoffRounds on child.ParentRoundId equals round.Id
                where pending.Contains(round.DisputeId)
                select child.Id).ToArrayAsync(token);
            pending = pending.Where(ids.Add).ToArray();
        }
        return (await (from entrant in db.LeagueQualificationPlayoffEntrants
            join round in db.LeagueQualificationPlayoffRounds on entrant.PlayoffRoundId equals round.Id
            where ids.Contains(round.DisputeId) && (entrant.AwardedQualificationRank.HasValue || entrant.QualifiedAtRank.HasValue)
            select entrant.PlayerId).ToListAsync(token)).ToHashSet();
    }

    private async Task<bool> HigherTierEntitlementAsync(LeagueTier tier, Guid playerId, CancellationToken token)
    {
        if (tier.Ordinal == 1) return false;
        var routes = await (from candidate in db.LeagueQualificationCandidates.AsNoTracking()
            join run in db.LeagueQualificationRuns.AsNoTracking() on candidate.LeagueQualificationRunId equals run.Id
            join rule in db.QualificationRules.AsNoTracking() on run.QualificationRuleId equals rule.Id
            join higher in db.LeagueTiers.AsNoTracking() on rule.LeagueTierId equals higher.Id
            where higher.LeagueSeasonId == tier.LeagueSeasonId && higher.Ordinal < tier.Ordinal &&
                candidate.PlayerId == playerId && run.IsCurrent && candidate.Rank <= rule.LastRank
            select new { RunId = run.Id, candidate.Rank, rule.FirstRank }).ToListAsync(token);
        foreach (var route in routes)
        {
            var dispute = await db.LeagueQualificationDisputes.AsNoTracking().SingleOrDefaultAsync(d =>
                d.LeagueQualificationRunId == route.RunId && d.FirstAffectedRank == route.Rank &&
                d.ParentRoundId == null && d.VacancyReservationId == null, token);
            if (dispute is null)
            {
                if (route.Rank >= route.FirstRank) return true;
            }
            else if (dispute.ResolvedAtUtc is null || (await ReadDisputeAwardsAsync(dispute.Id, token)).Contains(playerId))
            {
                return true;
            }
        }
        return false;
    }

    private async Task<int> ExpirePendingAsync(LeagueTier tier, DateTimeOffset now, CancellationToken token)
    {
        var due = await (from invite in db.TournamentInvitations
            join seat in db.LeagueSeatReservations on invite.LeagueSeatReservationId equals seat.Id
            join player in db.Players on seat.PlayerId equals player.Id
            where seat.LeagueTierId == tier.Id && seat.AdmissionSource == LeagueAdmissionSource.Qualification &&
                invite.State == LeagueInvitationState.Pending && invite.DeadlineAtUtc <= now
            orderby invite.DeadlineAtUtc, invite.Id
            select new { Offer = invite, Seat = seat, player.UserId }).Take(50).ToListAsync(token);
        var dueIds = due.Select(x => x.Offer.Id).ToArray();
        var transfers = await (from request in db.LeagueTransferRequests
            join leg in db.LeagueTransferLegs on request.Id equals leg.LeagueTransferRequestId
            where dueIds.Contains(request.OperationId) && request.State == LeagueTransferState.Pending && leg.IsOpen
            select new { Request = request, Leg = leg }).ToListAsync(token);
        foreach (var transfer in transfers)
        {
            transfer.Request.State = LeagueTransferState.Expired;
            transfer.Request.ResolvedAtUtc = now;
            transfer.Leg.IsOpen = false;
        }
        foreach (var item in due)
            CloseOffer(item.Offer, item.Seat, tier, now, LeagueInvitationState.Expired, item.UserId);
        return due.Count;
    }

    private void CloseOffer(TournamentInvitation invite, LeagueSeatReservation seat, LeagueTier tier,
        DateTimeOffset now, LeagueInvitationState state, string user)
    {
        invite.State = state;
        invite.RespondedAtUtc = now;
        seat.ReleasedAtUtc ??= now;
        tier.RosterRevision++;
        ManualPaymentJournal.Stage(db, "LeagueQualificationInvitation" + state, nameof(TournamentInvitation),
            invite.Id, state == LeagueInvitationState.Declined ? user : null,
            new { tier.Id, seat.PlayerId }, user, "League qualification invitation", $"Your league invitation was {state.ToString().ToLowerInvariant()}.", now);
    }

    private static DateTimeOffset Min(DateTimeOffset first, DateTimeOffset second, DateTimeOffset third) =>
        first <= second ? (first <= third ? first : third) : (second <= third ? second : third);

    public async Task<Result<int>> ExpireTierInvitationsAsync(Guid seasonId, Guid tierId, string reason,
        CancellationToken token = default)
    {
        var actor = await authorization.GetAuthorizedActorIdAsync(LeaguePermission.RunQualification);
        if (actor is null) return Result<int>.Failure("Access denied.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500)
            return Result<int>.Failure("Enter an expiry reason of up to 500 characters.");
        return await ExpireTierInvitationsCoreAsync(seasonId, tierId, (actor, reason.Trim()), token);
    }

    private async Task<Result<int>> ExpireTierInvitationsCoreAsync(Guid seasonId, Guid tierId,
        (string Actor, string Reason)? decision, CancellationToken token)
    {
        var ids = await LeagueRosterQueries.GetTournamentIdsAsync(db, seasonId, token);
        return await transaction.ExecuteSerializableAsync(seasonId, ids, async ct =>
        {
            var tier = await db.LeagueTiers.SingleOrDefaultAsync(x => x.Id == tierId && x.LeagueSeasonId == seasonId, ct);
            if (tier is null || !(await LeagueRosterQueries.GetTournamentIdsAsync(db, seasonId, ct)).ToHashSet().SetEquals(ids))
                return Result<int>.Failure("Tier linkage changed.");
            var count = await ExpirePendingAsync(tier, clock.GetUtcNow(), ct);
            if (decision is { } audit)
                Audit(audit.Actor, nameof(LeagueTier), tierId, "LeagueInvitationExpiryRequested", new { audit.Reason, Expired = count });
            await db.SaveChangesAsync(ct);
            return Result<int>.Success(count);
        }, token);
    }

    public sealed record InvitationBatchOutcome(int Expired, int Issued, int Deferred, int Blocked, int Failed);

    public async Task<InvitationBatchOutcome> ProcessInvitationBatchAsync(CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var tiers = await (from invite in db.TournamentInvitations.AsNoTracking()
            join seat in db.LeagueSeatReservations on invite.LeagueSeatReservationId equals seat.Id
            where seat.AdmissionSource == LeagueAdmissionSource.Qualification &&
                invite.State == LeagueInvitationState.Pending && invite.DeadlineAtUtc <= now
            orderby invite.DeadlineAtUtc, invite.Id
            select new { seat.LeagueSeasonId, seat.LeagueTierId }).Take(50).ToListAsync(token);
        var expired = 0;
        var issued = 0;
        var failed = 0;
        var blocked = 0;
        var deferred = 0;
        foreach (var item in tiers.Distinct())
        {
            try
            {
                var outcome = await ExpireTierInvitationsCoreAsync(item.LeagueSeasonId, item.LeagueTierId, null, token);
                if (outcome.Succeeded) expired += outcome.Value;
                else failed++;
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                failed++;
            }
        }
        var retryAfter = now.AddMinutes(-15).UtcDateTime;
        var replacementWork = await (from invite in db.TournamentInvitations.AsNoTracking()
            join seat in db.LeagueSeatReservations on invite.LeagueSeatReservationId equals seat.Id
            join candidate in db.LeagueQualificationCandidates on seat.QualificationCandidateId equals candidate.Id
            let recoveredRun = db.LeagueQualificationVacancyRecoveries.Where(r => r.ReservationId == seat.Id)
                .OrderByDescending(r => r.RecordedAtUtc).ThenByDescending(r => r.Id).Select(r => (Guid?)r.ReviewedRunId).FirstOrDefault()
            join run in db.LeagueQualificationRuns on recoveredRun ?? candidate.LeagueQualificationRunId equals run.Id
            join tier in db.LeagueTiers on seat.LeagueTierId equals tier.Id
            let lastAttempt = db.AuditLogs.Where(a => a.Action == "LeagueReplacementDeferred" && a.EntityId == invite.Id.ToString())
                .Select(a => (DateTime?)a.CreatedDate).Max()
            where seat.ReleasedAtUtc != null && run.IsCurrent && run.State == LeagueQualificationRunState.Captured &&
                tier.RosterLockedAtUtc == null && tier.ScheduledRosterLockAtUtc > now.AddHours(tier.ReplacementCutoffHours) &&
                (invite.State == LeagueInvitationState.Expired || invite.State == LeagueInvitationState.Declined ||
                 (invite.State == LeagueInvitationState.Accepted && !db.LeagueMemberships.Any(m => m.LeagueTierId == tier.Id &&
                     m.PlayerId == seat.PlayerId && m.State != LeagueMembershipState.Ended))) &&
                !db.TournamentInvitations.Any(i => i.ReplacesReservationId == seat.Id) &&
                (lastAttempt == null || lastAttempt <= retryAfter)
            orderby lastAttempt, invite.RespondedAtUtc, invite.Id
            select new { invite.Id, RunId = run.Id, tier.LeagueSeasonId, TierId = tier.Id }).Take(50).ToListAsync(token);
        foreach (var item in replacementWork)
        {
            Result<Guid> outcome;
            try
            {
                outcome = await IssueCoreAsync(item.RunId, item.Id, true, actor: null, token, item.Id);
            }
            catch (Exception exception) when (!token.IsCancellationRequested)
            {
                failed++;
                outcome = Result<Guid>.Failure($"Replacement processing failed: {exception.GetType().Name}.");
            }
            if (outcome.Succeeded)
            {
                issued++;
                continue;
            }
            var reason = outcome.Error ?? "The vacancy requires review.";
            if (reason.Contains("busy", StringComparison.OrdinalIgnoreCase)) deferred++;
            else blocked++;
            var tournamentIds = await LeagueRosterQueries.GetTournamentIdsAsync(db, item.LeagueSeasonId, token);
            var logged = await transaction.ExecuteSerializableAsync(item.LeagueSeasonId, tournamentIds, async ct =>
            {
                if (!await db.AuditLogs.AnyAsync(a => a.Action == "LeagueReplacementDeferred" &&
                    a.EntityId == item.Id.ToString() && a.CreatedDate > retryAfter, ct))
                {
                    Audit("qualification-worker", nameof(TournamentInvitation), item.Id, "LeagueReplacementDeferred",
                        new { item.TierId, Reason = reason, NextAttemptAtUtc = now.AddMinutes(15) });
                    await db.SaveChangesAsync(ct);
                }
                return Result<bool>.Success(true);
            }, token);
            if (!logged.Succeeded) failed++;
        }
        return new(expired, issued, deferred, blocked, failed);
    }
}
