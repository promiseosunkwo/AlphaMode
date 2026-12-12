using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Leagues.Interfaces;
using AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Payments.Services;

public sealed record ManualPaymentExpiryBatchResult(int Processed, int Deferred, int Failed, int RequestsExamined,
    int RequestsExpired, int DueRequests, bool DueRequestsCapped);

public sealed class ManualPaymentExpiryBatch(IApplicationDbContext db, ITournamentRegistrationLock tournamentLock,
    ILeagueTransaction leagueLock, TimeProvider clock)
{
    public async Task<ManualPaymentExpiryBatchResult> RunAsync(int size, CancellationToken token = default)
    {
        var limit = Math.Clamp(size, 1, 100);
        var now = clock.GetUtcNow();
        var leagueTournaments = from seat in ManualPaymentExpiry.DueLeagueSeats(db, now)
                                join tier in db.LeagueTiers on seat.LeagueTierId equals tier.Id
                                select tier.TournamentId;
        var candidates = await ManualPaymentExpiry.DueOrdinaryHolds(db, now).Select(x => x.TournamentId)
            .Union(leagueTournaments).Union(ManualPaymentExpiry.DueOrphanRequests(db, now).Select(x => x.TournamentId))
            .OrderBy(x => x).Take(limit).ToListAsync(token);

        var processed = 0;
        var deferred = 0;
        var failed = 0;
        var examined = 0;
        var expired = 0;
        foreach (var tournament in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (processed >= limit) break;
            var entered = false;
            var finished = false;
            var scopeExamined = 0;
            try
            {
                var result = await ManualPaymentTransactions.ExecuteAsync(db, tournamentLock, leagueLock, tournament,
                    async (tier, ct) =>
                    {
                        entered = true;
                        var count = await ManualPaymentExpiry.ReleaseExpiredAsync(db, tournament, tier, clock.GetUtcNow(), ct,
                            limit - processed, count => scopeExamined += count);
                        finished = true;
                        return Result<int>.Success(count);
                    }, token);
                if (result.Succeeded)
                {
                    processed += result.Value;
                    expired += scopeExamined;
                }
                else if (entered && !finished) failed++;
                else deferred++;
            }
            catch (DbUpdateException)
            {
                failed++;
            }
            finally
            {
                examined += scopeExamined;
            }
        }

        const int backlogLimit = 500;
        var backlog = 0;
        if (candidates.Count != 0)
        {
            var observedAt = clock.GetUtcNow();
            var due = ManualPaymentExpiry.Due(db.ManualPaymentRequests, observedAt);
            var ordinary = ManualPaymentExpiry.DueOrdinaryHolds(db, observedAt);
            var league = ManualPaymentExpiry.DueLeagueSeats(db, observedAt);
            backlog = await ManualPaymentExpiry.Current(db.ManualPaymentRequests)
                .Where(r => due.Any(d => d.Id == r.Id) ||
                    ordinary.Any(h => h.Id == r.TournamentEntryHoldId) ||
                    league.Any(s => s.Id == r.LeagueSeatReservationId && s.PlayerId == r.PlayerId &&
                        db.LeagueTiers.Any(t => t.Id == s.LeagueTierId && t.TournamentId == r.TournamentId)))
                .Take(backlogLimit + 1).CountAsync(token);
        }
        return new(processed, deferred, failed, examined, expired, Math.Min(backlog, backlogLimit), backlog > backlogLimit);
    }
}
