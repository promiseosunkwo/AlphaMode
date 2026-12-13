using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Leagues;

internal static class LeagueRosterPolicy
{
    internal sealed record Roster(LeagueRosterMember[] Members, LeagueRosterHold[] Holds, Guid[] Eligible, string[] Blockers);

    internal static async Task<Roster> ReadAsync(IApplicationDbContext db, LeagueTier tier, DateTimeOffset now, CancellationToken token)
    {
        var members = await (from member in db.LeagueMemberships.AsNoTracking()
            join player in db.Players.AsNoTracking() on member.PlayerId equals player.Id
            join registration in db.TournamentRegistrations.AsNoTracking()
                on member.TournamentRegistrationId equals (Guid?)registration.Id into registrations
            from registration in registrations.DefaultIfEmpty()
            where member.LeagueTierId == tier.Id
            orderby player.GamerTag, member.Id
            select new
            {
                member.PlayerId, player.GamerTag, member.State, player.IsActive,
                Status = registration == null ? (TournamentRegistrationStatus?)null : registration.Status,
                TournamentId = registration == null ? (Guid?)null : registration.TournamentId,
                RegistrationPlayer = registration == null ? (Guid?)null : registration.PlayerId,
                member.TournamentRegistrationId
            }).ToListAsync(token);

        var reservations = await db.LeagueSeatReservations.AsNoTracking().Where(x => x.LeagueTierId == tier.Id)
            .Select(x => new LeagueRosterHold(x.PlayerId, x.ExpiresAtUtc, x.ReleasedAtUtc)).ToArrayAsync(token);
        var due = ManualPaymentExpiry.DueLeagueSeats(db, now);
        var liveHolds = await db.LeagueSeatReservations.AnyAsync(x => x.LeagueTierId == tier.Id &&
            x.ReleasedAtUtc == null && !due.Any(d => d.Id == x.Id), token);
        var pending = await db.LeagueMemberships.AnyAsync(x => x.LeagueTierId == tier.Id &&
            x.State == LeagueMembershipState.PendingAdmission && !due.Any(s => s.LeagueTierId == tier.Id &&
                s.PlayerId == x.PlayerId && s.AdmissionSource == x.AdmissionSource), token);
        var active = members.Where(x => x.State == LeagueMembershipState.Active).ToArray();
        var eligible = active.Where(x => x.IsActive && x.TournamentId == tier.TournamentId &&
            x.RegistrationPlayer == x.PlayerId && x.Status == TournamentRegistrationStatus.CheckedIn).ToArray();
        var eligibleIds = eligible.Select(x => x.PlayerId).ToArray();
        var registrationIds = active.Select(x => x.TournamentRegistrationId).OfType<Guid>().ToArray();
        var blockers = new List<string>();
        foreach (var member in active.Except(eligible))
            blockers.Add($"{member.GamerTag} needs an active profile and a matching checked-in registration.");
        if (await LeagueRosterQueries.CurrentRegistrations(db).AnyAsync(x => x.TournamentId == tier.TournamentId &&
            !registrationIds.Contains(x.Id), token))
            blockers.Add("A tournament registration has no matching active tier membership.");
        if (liveHolds || pending) blockers.Add("Resolve pending admission claims and live reservations.");
        if (active.Length > tier.Capacity) blockers.Add("The tier is over capacity.");
        if (eligibleIds.Length < 2) blockers.Add("At least two eligible checked-in players are required.");
        var otherRegistration = await (from otherTier in db.LeagueTiers
            join registration in LeagueRosterQueries.CurrentRegistrations(db) on otherTier.TournamentId equals registration.TournamentId
            where otherTier.LeagueSeasonId == tier.LeagueSeasonId && otherTier.Id != tier.Id
                && eligibleIds.Contains(registration.PlayerId)
            select registration.Id).AnyAsync(token);
        var otherHold = await db.LeagueSeatReservations.AnyAsync(x => x.LeagueSeasonId == tier.LeagueSeasonId &&
            x.LeagueTierId != tier.Id && x.ReleasedAtUtc == null && eligibleIds.Contains(x.PlayerId) &&
            !due.Any(d => d.Id == x.Id), token);
        if (otherRegistration || otherHold) blockers.Add("An eligible player also has a registration or live reservation in another tier.");
        return new(members.Select(x => new LeagueRosterMember(x.PlayerId, x.GamerTag, x.State, x.Status)).ToArray(),
            reservations, eligibleIds, blockers.ToArray());
    }

    internal static Task<bool> IsActiveAsync(IApplicationDbContext db, Guid seasonId, CancellationToken token) =>
        db.LeagueSeasons.AnyAsync(x => x.Id == seasonId && x.State == LeagueSeasonState.Active, token);

    internal static Task<bool> IsApprovedAsync(IApplicationDbContext db, LeagueTier tier, int entrants, CancellationToken token) =>
        db.LeagueUnderfilledApprovals.AnyAsync(x => x.LeagueTierId == tier.Id && x.RosterRevision == tier.RosterRevision &&
            x.EntrantCount == entrants, token);

    internal static async Task<string?> FixtureBlockAsync(IApplicationDbContext db, LeagueTier tier, Roster roster, CancellationToken token)
    {
        if (!await IsActiveAsync(db, tier.LeagueSeasonId, token)) return "The league season must be Active.";
        if (tier.RosterLockedAtUtc is null || tier.ReconciledRosterRevision != tier.RosterRevision)
            return "Reconcile and lock the tier roster before generating fixtures.";
        if (roster.Blockers.Length != 0) return roster.Blockers[0];
        if (roster.Eligible.Length < tier.Capacity && !await IsApprovedAsync(db, tier, roster.Eligible.Length, token))
            return "An underfilled approval is required for this roster revision.";
        return null;
    }
}
