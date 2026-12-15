using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Leagues;

// Issuance, submission and future fulfilment must call this inside the season-first transaction.
// A checkout read can use the same check to withhold banking instructions for an invalid seat.
internal static class LeaguePaymentReservationPolicy
{
    internal static async Task<Result<LeagueSeatReservation>> ValidateAsync(IApplicationDbContext db, LeagueTier tier,
        Tournament tournament, Guid playerId, Guid reservationId, DateTimeOffset now, CancellationToken token)
    {
        var seat = await db.LeagueSeatReservations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == reservationId &&
            x.PlayerId == playerId && x.LeagueTierId == tier.Id && x.LeagueSeasonId == tier.LeagueSeasonId, token);
        if (seat is null || tournament.Id != tier.TournamentId || tournament.Format != TournamentFormat.League ||
            !await db.LeagueSeasons.AnyAsync(x => x.Id == tier.LeagueSeasonId && x.GameId == tournament.GameId &&
                x.State != LeagueSeasonState.Completed, token))
            return Result<LeagueSeatReservation>.Failure("The reservation does not belong to this player and league tournament.");

        var qualified = seat.AdmissionSource == LeagueAdmissionSource.Qualification && seat.QualificationCandidateId != null &&
            tier.AdmissionMode is LeagueAdmissionMode.QualificationBased or LeagueAdmissionMode.Hybrid &&
            await (from candidate in db.LeagueQualificationCandidates
                   join run in db.LeagueQualificationRuns on candidate.LeagueQualificationRunId equals run.Id
                   join rule in db.QualificationRules on run.QualificationRuleId equals rule.Id
                   join offer in db.TournamentInvitations on seat.Id equals offer.LeagueSeatReservationId
                   where candidate.Id == seat.QualificationCandidateId && candidate.PlayerId == playerId &&
                       rule.LeagueTierId == tier.Id && rule.LeagueSeasonId == tier.LeagueSeasonId &&
                       offer.State == LeagueInvitationState.Accepted
                   select offer.Id).AnyAsync(token);

        if (seat.ReleasedAtUtc.HasValue || seat.ReservedAtUtc > now || seat.ExpiresAtUtc <= now ||
            seat.TransferLegId.HasValue ||
            !(qualified || seat.AdmissionSource == LeagueAdmissionSource.DirectSelection &&
                tier.AdmissionMode is LeagueAdmissionMode.AdminManaged or LeagueAdmissionMode.Hybrid ||
              seat.AdmissionSource == LeagueAdmissionSource.OpenRegistration && tier.AdmissionMode == LeagueAdmissionMode.OpenRegistration))
            return Result<LeagueSeatReservation>.Failure("The reservation cannot be used for payment.");

        var claim = await db.LeagueMemberships.AsNoTracking().AnyAsync(x => x.LeagueSeasonId == tier.LeagueSeasonId &&
            x.LeagueTierId == tier.Id && x.PlayerId == playerId && x.AdmissionSource == seat.AdmissionSource &&
            x.State == LeagueMembershipState.PendingAdmission && x.TournamentRegistrationId == null &&
            x.EndedAtUtc == null && x.EffectiveFromUtc <= now, token);
        if (!claim) return Result<LeagueSeatReservation>.Failure("The pending admission is no longer valid.");

        var otherTier = await (from other in db.LeagueTiers.AsNoTracking()
                               join registration in LeagueRosterQueries.CurrentRegistrations(db)
                                   on other.TournamentId equals registration.TournamentId
                               where other.LeagueSeasonId == tier.LeagueSeasonId &&
                                   registration.PlayerId == playerId
                               select other.Id).AnyAsync(token);
        if (otherTier || await db.LeagueSeatReservations.AnyAsync(x => x.Id != seat.Id && x.LeagueSeasonId == tier.LeagueSeasonId &&
            x.PlayerId == playerId && x.ReleasedAtUtc == null && x.ExpiresAtUtc > now, token))
            return Result<LeagueSeatReservation>.Failure("The player already has a registration or another reservation in this league season.");
        var blocked = await LeagueRosterQueries.GetRosterBlockAsync(db, tier, now, token);
        return blocked is null ? Result<LeagueSeatReservation>.Success(seat) : Result<LeagueSeatReservation>.Failure(blocked);
    }
}
