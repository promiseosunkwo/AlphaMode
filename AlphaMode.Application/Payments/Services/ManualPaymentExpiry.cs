using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Payments.Services;

// All writes run under the registration lock or the season lock followed by the tournament locks.
internal static class ManualPaymentExpiry
{
    internal static async Task<int> ReleaseExpiredAsync(IApplicationDbContext db, Guid tournamentId, LeagueTier? tier,
        DateTimeOffset now, CancellationToken token, int limit = int.MaxValue, Action<int>? examinedRequests = null)
    {
        var changed = 0;
        if (tier is null)
        {
            var holds = await DueOrdinaryHolds(db, now).Where(x => x.TournamentId == tournamentId)
                .OrderBy(x => x.ExpiresAtUtc).ThenBy(x => x.Id).Take(limit).ToListAsync(token);
            var ids = holds.Select(x => x.Id).ToArray();
            var requests = await Current(db.ManualPaymentRequests).Where(r => r.TournamentId == tournamentId &&
                r.TournamentEntryHoldId.HasValue && ids.Contains(r.TournamentEntryHoldId.Value)).ToListAsync(token);
            examinedRequests?.Invoke(requests.Count);
            await ExpireRequestsAsync(db, requests, now, token);
            var linked = requests.Select(x => x.TournamentEntryHoldId).ToHashSet();
            foreach (var hold in holds) hold.ReleasedAtUtc = now;
            await JournalUnlinkedAsync(db, holds.Where(x => !linked.Contains(x.Id))
                .Select(x => new ReleasedHold(x.Id, x.PlayerId, x.TournamentId, nameof(TournamentEntryHold))), now, token);
            changed = holds.Count;
        }
        else
        {
            var seats = await DueLeagueSeats(db, now).Where(x => x.LeagueSeasonId == tier.LeagueSeasonId)
                .OrderBy(x => x.ExpiresAtUtc).ThenBy(x => x.Id).Take(limit).ToListAsync(token);
            if (seats.Count > 0)
            {
                var ids = seats.Select(x => x.Id).ToArray();
                var tierIds = seats.Select(x => x.LeagueTierId).Distinct().ToArray();
                var tiers = await db.LeagueTiers.Where(x => tierIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, token);
                var requests = await (from request in Current(db.ManualPaymentRequests)
                                      join seat in db.LeagueSeatReservations on request.LeagueSeatReservationId equals (Guid?)seat.Id
                                      join affected in db.LeagueTiers on seat.LeagueTierId equals affected.Id
                                      where ids.Contains(seat.Id) && request.PlayerId == seat.PlayerId && request.TournamentId == affected.TournamentId
                                      select request).ToListAsync(token);
                var claims = await (from member in db.LeagueMemberships
                                    join seat in db.LeagueSeatReservations on
                                        new { member.LeagueSeasonId, member.LeagueTierId, member.PlayerId, member.AdmissionSource }
                                        equals new { seat.LeagueSeasonId, seat.LeagueTierId, seat.PlayerId, seat.AdmissionSource }
                                    where ids.Contains(seat.Id) && member.State == LeagueMembershipState.PendingAdmission &&
                                        member.TournamentRegistrationId == null
                                    select member).Distinct().ToListAsync(token);
                examinedRequests?.Invoke(requests.Count);
                await ExpireRequestsAsync(db, requests, now, token);
                foreach (var claim in claims) EndClaim(claim, now);
                foreach (var seat in seats)
                {
                    seat.ReleasedAtUtc = now;
                    tiers[seat.LeagueTierId].RosterRevision++;
                }
                var linked = requests.Select(x => x.LeagueSeatReservationId).ToHashSet();
                await JournalUnlinkedAsync(db, seats.Where(x => !linked.Contains(x.Id))
                    .Select(x => new ReleasedHold(x.Id, x.PlayerId, tiers[x.LeagueTierId].TournamentId, nameof(LeagueSeatReservation))), now, token);
                changed = seats.Count;
            }
        }

        if (changed < limit)
        {
            var orphaned = await DueOrphanRequests(db, now).Where(x => x.TournamentId == tournamentId)
                .OrderBy(x => x.PaymentDeadlineUtc).ThenBy(x => x.Id).Take(limit - changed).ToListAsync(token);
            examinedRequests?.Invoke(orphaned.Count);
            await ExpireRequestsAsync(db, orphaned, now, token);
            changed += orphaned.Count;
        }
        if (changed > 0) await db.SaveChangesAsync(token);
        return changed;
    }

    internal static IQueryable<TournamentEntryHold> DueOrdinaryHolds(IApplicationDbContext db, DateTimeOffset now)
    {
        var due = Due(db.ManualPaymentRequests, now);
        return db.TournamentEntryHolds.Where(h => h.ReleasedAtUtc == null && h.HeldAtUtc <= now &&
            !db.LeagueTiers.Any(t => t.TournamentId == h.TournamentId) &&
            !db.ManualPaymentRequests.Any(r => r.TournamentEntryHoldId == h.Id && r.TournamentRegistrationId != null) &&
            (h.ExpiresAtUtc <= now || due.Any(r => r.TournamentEntryHoldId == h.Id &&
                r.TournamentId == h.TournamentId && r.PlayerId == h.PlayerId)));
    }

    internal static IQueryable<LeagueSeatReservation> DueLeagueSeats(IApplicationDbContext db, DateTimeOffset now)
    {
        var due = Due(db.ManualPaymentRequests, now);
        return from seat in db.LeagueSeatReservations
               join tier in db.LeagueTiers on seat.LeagueTierId equals tier.Id
               where seat.ReleasedAtUtc == null && seat.ReservedAtUtc <= now && seat.TransferLegId == null &&

                   (seat.AdmissionSource == LeagueAdmissionSource.DirectSelection ||
                    seat.AdmissionSource == LeagueAdmissionSource.OpenRegistration ||
                    seat.AdmissionSource == LeagueAdmissionSource.Qualification && db.TournamentInvitations.Any(i =>
                        i.LeagueSeatReservationId == seat.Id && i.State == LeagueInvitationState.Accepted)) &&
                   !db.ManualPaymentRequests.Any(r => r.LeagueSeatReservationId == seat.Id &&
                       r.PlayerId == seat.PlayerId && r.TournamentId == tier.TournamentId && r.TournamentRegistrationId != null) &&
                   (seat.ExpiresAtUtc <= now || due.Any(r => r.LeagueSeatReservationId == seat.Id &&
                       r.TournamentId == tier.TournamentId && r.PlayerId == seat.PlayerId))
               select seat;
    }

    internal static IQueryable<ManualPaymentRequest> DueOrphanRequests(IApplicationDbContext db, DateTimeOffset now) =>
        Due(db.ManualPaymentRequests, now).Where(r => r.TournamentEntryHoldId != null
            ? !db.TournamentEntryHolds.Any(h => h.Id == r.TournamentEntryHoldId && h.ReleasedAtUtc == null)
            : !db.LeagueSeatReservations.Any(s => s.Id == r.LeagueSeatReservationId && s.ReleasedAtUtc == null &&
                s.PlayerId == r.PlayerId && db.LeagueTiers.Any(t => t.Id == s.LeagueTierId && t.TournamentId == r.TournamentId)));

    internal static Task<LeagueMembership?> PendingClaimAsync(IApplicationDbContext db, LeagueSeatReservation seat, CancellationToken token) =>
        db.LeagueMemberships.SingleOrDefaultAsync(m => m.LeagueSeasonId == seat.LeagueSeasonId &&
            m.LeagueTierId == seat.LeagueTierId && m.PlayerId == seat.PlayerId && m.AdmissionSource == seat.AdmissionSource &&
            m.State == LeagueMembershipState.PendingAdmission && m.TournamentRegistrationId == null, token);

    internal static async Task ReleaseLeagueSeatAsync(IApplicationDbContext db, LeagueSeatReservation seat, LeagueTier tier,
        DateTimeOffset now, CancellationToken token)
    {
        if (seat.ReleasedAtUtc.HasValue || seat.ReservedAtUtc > now) return;
        seat.ReleasedAtUtc = now;
        var claim = await PendingClaimAsync(db, seat, token);
        if (claim is not null) EndClaim(claim, now);
        tier.RosterRevision++;
    }

    private static void EndClaim(LeagueMembership claim, DateTimeOffset now)
    {
        claim.State = LeagueMembershipState.Ended;
        claim.EndedAtUtc = claim.EffectiveFromUtc > now ? claim.EffectiveFromUtc : now;
    }

    internal static DateTimeOffset Deadline(ManualPaymentRequest request) =>
        request.Status == ManualTransferStatus.AwaitingTransfer
            ? request.PaymentDeadlineUtc : request.VerificationHoldUntilUtc ?? request.PaymentDeadlineUtc;

    internal static IQueryable<ManualPaymentRequest> Current(IQueryable<ManualPaymentRequest> requests) =>
        requests.Where(r => r.TournamentRegistrationId == null &&
            (r.Status == ManualTransferStatus.AwaitingTransfer || r.Status == ManualTransferStatus.Submitted ||
            r.Status == ManualTransferStatus.NeedsInformation));

    internal static IQueryable<ManualPaymentRequest> Due(IQueryable<ManualPaymentRequest> requests, DateTimeOffset now) =>
        Current(requests).Where(r => (r.Status == ManualTransferStatus.AwaitingTransfer
            ? r.PaymentDeadlineUtc : r.VerificationHoldUntilUtc ?? r.PaymentDeadlineUtc) <= now);

    private static async Task ExpireRequestsAsync(IApplicationDbContext db, IReadOnlyCollection<ManualPaymentRequest> requests,
        DateTimeOffset now, CancellationToken token)
    {
        await JournalUnlinkedAsync(db, requests.Select(r => new ReleasedHold(r.Id, r.PlayerId, r.TournamentId,
            nameof(ManualPaymentRequest))), now, token);
        foreach (var request in requests)
        {
            request.Status = ManualTransferStatus.Expired;
            request.FulfilmentStatus = ManualPaymentFulfilmentStatus.Closed;
        }
    }

    private static async Task JournalUnlinkedAsync(IApplicationDbContext db, IEnumerable<ReleasedHold> source,
        DateTimeOffset now, CancellationToken token)
    {
        var records = source.ToArray();
        if (records.Length == 0) return;
        var players = records.Select(x => x.Player).Distinct().ToArray();
        var users = await db.Players.AsNoTracking().Where(x => players.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.UserId, token);
        foreach (var record in records)
            ManualPaymentJournal.Stage(db, "ManualPaymentExpired", record.Entity, record.Id, null,
                new { TournamentId = record.Tournament, ExpiredAtUtc = now }, users[record.Player],
                "Payment window expired", "Your tournament payment window expired. If you already transferred money, contact AlphaMode support.", now);
    }

    private sealed record ReleasedHold(Guid Id, Guid Player, Guid Tournament, string Entity);
}
