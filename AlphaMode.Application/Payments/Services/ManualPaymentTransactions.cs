using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Leagues;
using AlphaMode.Application.Leagues.Interfaces;
using AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;
using AlphaMode.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Payments.Services;

internal static class ManualPaymentTransactions
{
    internal static async Task<Result<T>> ExecuteAsync<T>(IApplicationDbContext db,
        ITournamentRegistrationLock tournamentLock, ILeagueTransaction leagueLock, Guid tournamentId,
        Func<LeagueTier?, CancellationToken, Task<Result<T>>> operation, CancellationToken token)
    {
        var tier = await db.LeagueTiers.AsNoTracking().SingleOrDefaultAsync(x => x.TournamentId == tournamentId, token);
        if (tier is null)
            return await tournamentLock.ExecuteAsync(tournamentId, async ct =>
                await db.LeagueTiers.AnyAsync(x => x.TournamentId == tournamentId, ct)
                    ? Result<T>.Failure("League configuration changed. Please retry.") : await operation(null, ct), token);

        var ids = await LeagueRosterQueries.GetTournamentIdsAsync(db, tier.LeagueSeasonId, token);
        return await leagueLock.ExecuteAsync(tier.LeagueSeasonId, ids, async ct =>
        {
            var current = await db.LeagueTiers.SingleOrDefaultAsync(x => x.Id == tier.Id &&
                x.TournamentId == tournamentId && x.LeagueSeasonId == tier.LeagueSeasonId, ct);
            return current is null || await db.LeagueTiers.AnyAsync(x => x.LeagueSeasonId == tier.LeagueSeasonId &&
                !ids.Contains(x.TournamentId), ct)
                ? Result<T>.Failure("League configuration changed. Please retry.") : await operation(current, ct);
        }, token);
    }

    internal static async Task<bool> HasFixturesOrLockedStageAsync(IApplicationDbContext db, Guid tournamentId, CancellationToken token) =>
        await db.Matches.AnyAsync(x => x.TournamentId == tournamentId, token) ||
        await db.TournamentStages.AnyAsync(x => x.TournamentId == tournamentId && x.RosterLockedAtUtc != null, token);
}
