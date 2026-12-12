using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Leagues;
using AlphaMode.Application.PlayerTournamentRegistrations.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Payments.Services;

internal static class ManualRegistrationFulfilment
{
    // Call after expiry has been processed inside the tournament or season-first transaction.
    internal static async Task<string?> TryRegisterReleasedAsync(IApplicationDbContext db,
        TournamentPlayerRegistrationService registration, ManualPaymentRequest request, Tournament tournament,
        LeagueTier? tier, decimal amount, string currency, DateTimeOffset now, CancellationToken token)
    {
        if (amount != request.ExpectedAmount || currency != request.Currency || tournament.EntryFee != amount ||
            !await db.TournamentManualPaymentSettings.AnyAsync(x => x.TournamentId == tournament.Id && x.Currency == currency, token))
            return "The verified credit must match the original and current registration fee and currency.";
        if (await ManualPaymentTransactions.HasFixturesOrLockedStageAsync(db, tournament.Id, token))
            return "The tournament roster is locked or fixtures have been generated.";
        if (await db.ManualPaymentRequests.AnyAsync(x => x.Id != request.Id && x.TournamentId == tournament.Id &&
            x.PlayerId == request.PlayerId && (x.Status == ManualTransferStatus.AwaitingTransfer ||
                x.Status == ManualTransferStatus.Submitted || x.Status == ManualTransferStatus.NeedsInformation ||
                x.FulfilmentStatus == ManualPaymentFulfilmentStatus.ReconciliationRequired), token))
            return "The player has another current payment or unresolved verified credit for this tournament.";

        var check = await registration.ValidateNewRegistrationAsync(new() { TournamentId = tournament.Id, PlayerId = request.PlayerId },
            now, token, enforceCapacity: true);
        if (!check.Succeeded) return check.Error;

        LeagueSeatReservation? historicalSeat = null;
        if (tier is null)
        {
            var hold = await db.TournamentEntryHolds.SingleOrDefaultAsync(x => x.Id == request.TournamentEntryHoldId &&
                x.TournamentId == tournament.Id && x.PlayerId == request.PlayerId, token);
            if (hold is null || hold.ReleasedAtUtc is null) return "The previous tournament hold is unavailable for reconciliation.";
        }
        else
        {
            historicalSeat = await db.LeagueSeatReservations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.LeagueSeatReservationId &&
                x.LeagueTierId == tier.Id && x.LeagueSeasonId == tier.LeagueSeasonId && x.PlayerId == request.PlayerId &&
                x.TransferLegId == null && x.QualificationCandidateId == null && x.ReleasedAtUtc != null, token);
            if (historicalSeat is null || tournament.Format != TournamentFormat.League ||
                !await db.LeagueSeasons.AnyAsync(x => x.Id == tier.LeagueSeasonId && x.GameId == tournament.GameId &&
                    x.State != LeagueSeasonState.Completed, token))
                return "The prior league admission does not match this tournament and season.";
            var block = await LeagueRosterQueries.GetRosterBlockAsync(db, tier, now, token);
            if (block is not null) return block;
            var source = historicalSeat.AdmissionSource;
            if (!(source == LeagueAdmissionSource.OpenRegistration && tier.AdmissionMode == LeagueAdmissionMode.OpenRegistration ||
                  source == LeagueAdmissionSource.DirectSelection && tier.AdmissionMode is LeagueAdmissionMode.AdminManaged or LeagueAdmissionMode.Hybrid))
                return "The original admission route is no longer eligible.";
            if (await LeagueRosterQueries.ClaimedPlayers(db, tier.LeagueSeasonId, now).ContainsAsync(request.PlayerId, token))
                return "The player already has a place in this league season.";
            if (await LeagueRosterQueries.CountOccupiedAsync(db, tier, now, token) >= Math.Min(tier.Capacity, tournament.MaxPlayers) ||
                source == LeagueAdmissionSource.DirectSelection && tier.AdmissionMode == LeagueAdmissionMode.Hybrid &&
                await LeagueRosterQueries.CountDirectPlacesAsync(db, tier, now, token) >= tier.DirectPlaces)
                return "The league has no eligible place available.";
        }

        var registered = registration.StageRegistration(tournament.Id, request.PlayerId);
        request.TournamentRegistrationId = registered.Id;
        request.FulfilmentStatus = ManualPaymentFulfilmentStatus.Registered;
        if (tier is not null)
        {
            db.LeagueMemberships.Add(new LeagueMembership { LeagueSeasonId = tier.LeagueSeasonId, LeagueTierId = tier.Id,
                PlayerId = request.PlayerId, TournamentRegistrationId = registered.Id,
                AdmissionSource = historicalSeat!.AdmissionSource, State = LeagueMembershipState.Active, EffectiveFromUtc = now });
            tier.RosterRevision++;
        }
        return null;
    }
}
