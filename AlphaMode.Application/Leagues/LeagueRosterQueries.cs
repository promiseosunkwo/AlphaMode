using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Registration = AlphaMode.Domain.Entities.TournamentRegistration;

namespace AlphaMode.Application.Leagues;

internal static class LeagueRosterQueries
{
    internal static IQueryable<Registration> CurrentRegistrations(IApplicationDbContext db) =>
        db.TournamentRegistrations.AsNoTracking().Where(r => r.Status != TournamentRegistrationStatus.Withdrawn &&
            r.Status != TournamentRegistrationStatus.Cancelled && r.Status != TournamentRegistrationStatus.Disqualified);

    private static IQueryable<LeagueMembership> CurrentMembers(IApplicationDbContext db, DateTimeOffset now)
    {
        var due = ManualPaymentExpiry.DueLeagueSeats(db, now);
        return db.LeagueMemberships.AsNoTracking().Where(x => x.State == LeagueMembershipState.Active ||
            x.State == LeagueMembershipState.PendingAdmission && !due.Any(s => s.LeagueSeasonId == x.LeagueSeasonId &&
                s.LeagueTierId == x.LeagueTierId && s.PlayerId == x.PlayerId && s.AdmissionSource == x.AdmissionSource));
    }

    private static IQueryable<LeagueSeatReservation> HeldReservations(IApplicationDbContext db, DateTimeOffset now)
    {
        var due = ManualPaymentExpiry.DueLeagueSeats(db, now);
        return db.LeagueSeatReservations.AsNoTracking().Where(x => x.ReleasedAtUtc == null && !due.Any(s => s.Id == x.Id));
    }

    internal static async Task<string?> GetRosterBlockAsync(IApplicationDbContext db, LeagueTier tier, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!await LeagueRosterPolicy.IsActiveAsync(db, tier.LeagueSeasonId, cancellationToken))
            return "The league season must be Active.";
        if (tier.RosterLockedAtUtc.HasValue || tier.ScheduledRosterLockAtUtc <= now)
            return "The league roster is locked.";
        if (await db.Matches.AnyAsync(x => x.TournamentId == tier.TournamentId, cancellationToken) ||
            await db.TournamentStages.AnyAsync(x => x.TournamentId == tier.TournamentId && x.RosterLockedAtUtc != null, cancellationToken))
            return "The tournament roster is locked or fixtures have already been generated.";
        return null;
    }

    internal static Task<int> CountOccupiedAsync(IApplicationDbContext db, LeagueTier tier, DateTimeOffset now, CancellationToken token) =>
        CurrentMembers(db, now).Where(x => x.LeagueTierId == tier.Id).Select(x => x.PlayerId)
            .Union(HeldReservations(db, now).Where(x => x.LeagueTierId == tier.Id).Select(x => x.PlayerId))
            .Union(CurrentRegistrations(db).Where(x => x.TournamentId == tier.TournamentId).Select(x => x.PlayerId))
            .CountAsync(token);

    internal static Task<int> CountDirectPlacesAsync(IApplicationDbContext db, LeagueTier tier, DateTimeOffset now, CancellationToken token) =>
        CurrentMembers(db, now).Where(x => x.LeagueTierId == tier.Id && x.AdmissionSource == LeagueAdmissionSource.DirectSelection)
            .Select(x => x.PlayerId)
            .Union(HeldReservations(db, now).Where(x => x.LeagueTierId == tier.Id && x.AdmissionSource == LeagueAdmissionSource.DirectSelection)
                .Select(x => x.PlayerId)).CountAsync(token);

    internal static IQueryable<Guid> ClaimedPlayers(IApplicationDbContext db, Guid seasonId, DateTimeOffset now) =>
        CurrentMembers(db, now).Where(x => x.LeagueSeasonId == seasonId).Select(x => x.PlayerId)
            .Union(HeldReservations(db, now).Where(x => x.LeagueSeasonId == seasonId).Select(x => x.PlayerId))
            .Union(from tier in db.LeagueTiers.AsNoTracking()
                join registration in CurrentRegistrations(db) on tier.TournamentId equals registration.TournamentId
                where tier.LeagueSeasonId == seasonId
                select registration.PlayerId);

    internal static Task<Guid[]> GetTournamentIdsAsync(IApplicationDbContext db, Guid seasonId, CancellationToken token) =>
        db.LeagueTiers.AsNoTracking().Where(x => x.LeagueSeasonId == seasonId).Select(x => x.TournamentId).ToArrayAsync(token);
}
