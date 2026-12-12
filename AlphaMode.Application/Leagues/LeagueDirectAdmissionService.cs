using System.Text.Json;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Application.Leagues.Interfaces;
using AlphaMode.Application.PlayerTournamentRegistrations.DTOs;
using AlphaMode.Application.PlayerTournamentRegistrations.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Leagues;

public sealed class LeagueDirectAdmissionService(IApplicationDbContext db, ILeagueAuthorization authorization,
    ILeagueTransaction transaction, TournamentPlayerRegistrationService registration, TimeProvider clock)
    : ILeagueDirectAdmissionService
{
    private const int MaxBatch = 50;
    private const int MaxReason = 500;
    private const int MaxSearch = 100;

    public async Task<Result<LeagueAdmissionContext?>> GetContextAsync(Guid tournamentId, CancellationToken cancellationToken = default)
    {
        if (await AuthorizedActorAsync() is null) return Result<LeagueAdmissionContext?>.Failure("Access denied.");
        var target = await FindTargetAsync(tournamentId, cancellationToken);
        if (target is null || !AllowsDirect(target.Tier.AdmissionMode)) return Result<LeagueAdmissionContext?>.Success(null);
        var now = clock.GetUtcNow();
        var blocked = await ReadBlockAsync(target, now, cancellationToken);
        return Result<LeagueAdmissionContext?>.Success(new(target.Tier.Id, target.Tier.AdmissionMode,
            await RemainingAsync(target, now, cancellationToken), target.Tournament.EntryFee > 0, blocked));
    }

    public async Task<Result<IReadOnlyList<LeagueAdmissionPlayer>>> SearchPlayersAsync(Guid tournamentId, string? term,
        CancellationToken cancellationToken = default)
    {
        if (await AuthorizedActorAsync() is null) return Result<IReadOnlyList<LeagueAdmissionPlayer>>.Failure("Access denied.");
        var target = await FindTargetAsync(tournamentId, cancellationToken);
        if (target is null || !AllowsDirect(target.Tier.AdmissionMode))
            return Result<IReadOnlyList<LeagueAdmissionPlayer>>.Failure("Direct admission is unavailable for this tournament.");
        term = term?.Trim();
        if (term is null || term.Length < 2 || term.Length > MaxSearch)
            return Result<IReadOnlyList<LeagueAdmissionPlayer>>.Failure("Enter between 2 and 100 characters.");
        var search = term.ToUpperInvariant();
        var matches = await db.Players.AsNoTracking().Where(p => p.GamerTag.ToUpper().Contains(search) ||
                (p.User.UserName != null && p.User.UserName.ToUpper().Contains(search)) ||
                p.User.FirstName.ToUpper().Contains(search) || p.User.LastName.ToUpper().Contains(search))
            .OrderBy(x => x.GamerTag).ThenBy(x => x.Id).Take(25)
            .Select(x => new LeagueAdmissionPlayer(x.Id, x.GamerTag, x.User.UserName ?? string.Empty)).ToListAsync(cancellationToken);
        return Result<IReadOnlyList<LeagueAdmissionPlayer>>.Success(matches);
    }

    public async Task<Result<LeagueAdmissionPreview>> PreviewAsync(Guid tournamentId, IReadOnlyList<Guid> playerIds,
        CancellationToken cancellationToken = default)
    {
        if (await AuthorizedActorAsync() is null) return Result<LeagueAdmissionPreview>.Failure("Access denied.");
        if (ValidateSelection(playerIds) is { } invalid) return Result<LeagueAdmissionPreview>.Failure(invalid);
        var target = await FindTargetAsync(tournamentId, cancellationToken);
        if (target is null) return Result<LeagueAdmissionPreview>.Failure("League tier was not found for this tournament.");
        return Result<LeagueAdmissionPreview>.Success(
            await ValidateBatchAsync(target, playerIds, clock.GetUtcNow(), cancellationToken));
    }

    public async Task<Result<LeagueAdmissionOutcome>> AdmitAsync(Guid tournamentId, IReadOnlyList<Guid> playerIds,
        string? reason, CancellationToken cancellationToken = default)
    {
        var actor = await AuthorizedActorAsync();
        if (actor is null) return Result<LeagueAdmissionOutcome>.Failure("Access denied.");
        if (ValidateSelection(playerIds) is { } invalid) return Result<LeagueAdmissionOutcome>.Failure(invalid);
        reason = reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > MaxReason)
            return Result<LeagueAdmissionOutcome>.Failure("Enter a reason of 1–500 characters.");
        var selection = playerIds.ToArray();
        var target = await FindTargetAsync(tournamentId, cancellationToken);
        if (target is null) return Result<LeagueAdmissionOutcome>.Failure("League tier was not found for this tournament.");

        var seasonId = target.Tier.LeagueSeasonId;
        var tournamentIds = await LeagueRosterQueries.GetTournamentIdsAsync(db, seasonId, cancellationToken);
        return await transaction.ExecuteAsync(seasonId, tournamentIds, async token =>
        {
            var currentActor = await AuthorizedActorAsync();
            if (!string.Equals(currentActor, actor, StringComparison.Ordinal))
                return Result<LeagueAdmissionOutcome>.Failure("Access denied.");
            var current = await FindTargetAsync(tournamentId, token);
            if (current is null || current.Tier.Id != target.Tier.Id || current.Tier.LeagueSeasonId != seasonId ||
                await db.LeagueTiers.AnyAsync(x => x.LeagueSeasonId == seasonId && !tournamentIds.Contains(x.TournamentId), token))
                return Result<LeagueAdmissionOutcome>.Failure("League configuration changed. Refresh and try again.");

            var now = clock.GetUtcNow();
            await ManualPaymentExpiry.ReleaseExpiredAsync(db, tournamentId, current.Tier, now, token);
            var preview = await ValidateBatchAsync(current, selection, now, token);
            if (!preview.CanAdmit)
                return new Result<LeagueAdmissionOutcome>
                {
                    Error = preview.BatchError ?? "Some players are ineligible. No players were admitted.",
                    Value = new(preview, 0, 0)
                };

            var pending = current.Tournament.EntryFee > 0;
            var tier = current.Tier;
            var users = await db.Players.AsNoTracking().Where(x => selection.Contains(x.Id))
                .Select(x => new { x.Id, x.UserId }).ToDictionaryAsync(x => x.Id, x => x.UserId, token);
            var audit = new AuditLog
            {
                Action = pending ? "LeagueDirectAdmissionReserved" : "LeagueDirectAdmission",
                EntityName = nameof(LeagueTier), EntityId = tier.Id.ToString(), UserId = actor,
                Changes = JsonSerializer.Serialize(new
                {
                    TournamentId = tournamentId, LeagueSeasonId = seasonId, PlayerIds = selection, Reason = reason,
                    Outcome = pending ? "PendingPayment" : "Registered"
                })
            };
            foreach (var playerId in selection)
            {
                var entry = pending ? null : registration.StageRegistration(tournamentId, playerId);
                db.LeagueMemberships.Add(new LeagueMembership
                {
                    LeagueSeasonId = seasonId, LeagueTierId = tier.Id, PlayerId = playerId,
                    TournamentRegistrationId = entry?.Id, AdmissionSource = LeagueAdmissionSource.DirectSelection,
                    State = pending ? LeagueMembershipState.PendingAdmission : LeagueMembershipState.Active, EffectiveFromUtc = now
                });
                if (pending)
                    db.LeagueSeatReservations.Add(new LeagueSeatReservation
                    {
                        LeagueSeasonId = seasonId, LeagueTierId = tier.Id, PlayerId = playerId,
                        AdmissionSource = LeagueAdmissionSource.DirectSelection, ReservedAtUtc = now,
                        ExpiresAtUtc = ReservationDeadline(current, now)
                    });

                db.LeagueNotificationOutbox.Add(new LeagueNotificationOutbox
                {
                    EventId = audit.Id, RecipientUserId = users[playerId],
                    NotificationKind = audit.Action, Title = pending ? "League place reserved" : "League admission confirmed",
                    Message = pending
                        ? $"A place in {current.Tournament.Name} is reserved pending payment. Registration has not been completed."
                        : $"You have been registered for {current.Tournament.Name}. Follow the tournament's check-in instructions.",
                    CreatedAtUtc = now
                });
            }

            tier.RosterRevision++;
            db.AuditLogs.Add(audit);
            await db.SaveChangesAsync(token);
            return Result<LeagueAdmissionOutcome>.Success(new(preview, pending ? 0 : selection.Length, pending ? selection.Length : 0));
        }, cancellationToken);
    }

    private async Task<LeagueAdmissionPreview> ValidateBatchAsync(Target target, IReadOnlyList<Guid> ids, DateTimeOffset now, CancellationToken token)
    {
        var blocked = await ReadBlockAsync(target, now, token);
        var available = await RemainingAsync(target, now, token);
        if (blocked is not null) return new(available, [], blocked);
        var pending = target.Tournament.EntryFee > 0;
        if (pending && ReservationDeadline(target, now) <= now)
            return new(available, [], "The payment reservation deadline has passed.");

        var claims = (await LeagueRosterQueries.ClaimedPlayers(db, target.Tier.LeagueSeasonId, now)
            .Where(id => ids.Contains(id)).ToListAsync(token)).ToHashSet();
        var players = await db.Players.AsNoTracking().Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.GamerTag }).ToDictionaryAsync(x => x.Id, x => x.GamerTag, token);
        var rows = new List<LeagueAdmissionRow>(ids.Count);
        foreach (var id in ids)
        {
            if (!players.TryGetValue(id, out var tag))
                rows.Add(new(id, null, "Player profile was not found.", pending));
            else if (claims.Contains(id))
                rows.Add(new(id, tag, "This player already has a registration or place in this league season.", pending));
            else
            {
                var validation = await registration.ValidateNewRegistrationAsync(
                    new RegisterPlayerForTournamentRequest { TournamentId = target.Tournament.Id, PlayerId = id }, now, token);
                rows.Add(new(id, tag, validation.Succeeded ? null : validation.Error, pending));
            }
        }
        return new(available, rows, ids.Count > available ? $"Selected {ids.Count} players but only {available} direct places are available." : null);
    }

    private async Task<int> RemainingAsync(Target target, DateTimeOffset now, CancellationToken token)
    {
        var tier = target.Tier;
        var overall = Math.Min(tier.Capacity, target.Tournament.MaxPlayers) - await LeagueRosterQueries.CountOccupiedAsync(db, tier, now, token);
        if (tier.AdmissionMode == LeagueAdmissionMode.Hybrid)
            overall = Math.Min(overall, tier.DirectPlaces - await LeagueRosterQueries.CountDirectPlacesAsync(db, tier, now, token));
        return Math.Max(0, overall);
    }

    private async Task<string?> ReadBlockAsync(Target target, DateTimeOffset now, CancellationToken token)
    {
        if (!AllowsDirect(target.Tier.AdmissionMode) || target.Tournament.Format != TournamentFormat.League ||
            target.Tournament.GameId != target.GameId)
            return "Direct admission is unavailable for this tournament.";
        return await LeagueRosterQueries.GetRosterBlockAsync(db, target.Tier, now, token);
    }

    private Task<Target?> FindTargetAsync(Guid tournamentId, CancellationToken token) =>
        (from tier in db.LeagueTiers
         join season in db.LeagueSeasons on tier.LeagueSeasonId equals season.Id
         join tournament in db.Tournaments on tier.TournamentId equals tournament.Id
         where tournament.Id == tournamentId
         select new Target(tier, tournament, season.GameId)).SingleOrDefaultAsync(token);

    private Task<string?> AuthorizedActorAsync() => authorization.GetAuthorizedActorIdAsync(LeaguePermission.DirectAdmission);

    private static bool AllowsDirect(LeagueAdmissionMode mode) => mode is LeagueAdmissionMode.AdminManaged or LeagueAdmissionMode.Hybrid;

    private static string? ValidateSelection(IReadOnlyList<Guid> ids) =>
        ids.Count is 0 or > MaxBatch ? "Select between 1 and 50 players." :
        ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Count
            ? "Select each valid player only once." : null;

    private static DateTimeOffset ReservationDeadline(Target target, DateTimeOffset now)
    {
        var deadline = new[] { target.Tier.ScheduledRosterLockAtUtc,
            new DateTimeOffset(DateTime.SpecifyKind(target.Tournament.StartDate, DateTimeKind.Utc)) }.Min();
        if (target.Tournament.RegistrationDeadline is { } registrationDeadline)
            deadline = new[] { deadline, new DateTimeOffset(DateTime.SpecifyKind(registrationDeadline, DateTimeKind.Utc)) }.Min();
        return (deadline - now).TotalHours <= target.Tier.InitialInvitationHours
            ? deadline
            : now.AddHours(target.Tier.InitialInvitationHours);
    }

    private sealed record Target(LeagueTier Tier, Tournament Tournament, Guid GameId);
}
