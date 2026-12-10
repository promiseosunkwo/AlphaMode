using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Tournaments.Services;

public enum QualifyingRegistrationAction { CheckIn, Withdraw, Cancel, Disqualify, Confirm }

public sealed class QualificationRosterService(IApplicationDbContext context, ITournamentRegistrationLock registrationLock,
    QualificationOptions options, TimeProvider clock, IQualificationAdministrator? actor = null)
{
    public async Task<Result<int>> LockAsync(Guid tournamentId, CancellationToken cancellationToken = default)
    {
        if (!await actor.IsAdministratorAsync()) return Result<int>.Failure("Access denied.");
        return await
        registrationLock.ExecuteAsync<int>(tournamentId, async token =>
        {
            var tournament = await context.Tournaments.Include(t => t.Stages)
                .SingleOrDefaultAsync(t => t.Id == tournamentId, token);
            if (!options.Enabled || tournament?.EntryMode != TournamentEntryMode.TournamentWithQualifiers)
                return Result<int>.Failure("Tournament qualification is unavailable.");
            if (tournament.Status is not (TournamentStatus.Upcoming or TournamentStatus.RegistrationOpen))
                return Result<int>.Failure("Only a published qualifying tournament can lock its roster.");
            var stage = tournament.Stages.SingleOrDefault(s => s.Ordinal == 1 && s.Kind == TournamentStageKind.Qualification);
            if (stage is null || !tournament.Stages.Any(s => s.Kind == TournamentStageKind.Championship))
                return Result<int>.Failure("The tournament stage plan is incomplete.");
            if (stage.RosterLockedAtUtc.HasValue)
                return Result<int>.Success(await context.TournamentStageParticipants.CountAsync(p => p.StageId == stage.Id, token),
                    "The qualification roster is already locked.");
            var utcNow = clock.GetUtcNow().UtcDateTime;
            if (tournament.CheckInOpensUtc is not DateTime opens ||
                tournament.CheckInClosesUtc is not DateTime closes || utcNow < closes)
                return Result<int>.Failure("The qualification roster can only be locked after check-in closes.");

            var eligibleIds = await context.TournamentRegistrations.AsNoTracking()
                .Where(r => r.TournamentId == tournamentId && r.Status == TournamentRegistrationStatus.CheckedIn &&
                    r.CheckedInAt >= opens && r.CheckedInAt < closes && r.Player.IsActive)
                .Select(r => r.Id).ToListAsync(token);
            context.TournamentStageParticipants.AddRange(eligibleIds.Select(id => new TournamentStageParticipant
            {
                TournamentId = tournamentId, StageId = stage.Id, RegistrationId = id
            }));
            stage.RosterLockedAtUtc = utcNow;
            await context.SaveChangesAsync(token);
            return Result<int>.Success(eligibleIds.Count, $"Qualification roster locked with {eligibleIds.Count} eligible players.");
        }, cancellationToken);
    }

    // A null result means the registration belongs to the legacy path.
    internal async Task<Result?> TryChangeAsync(Guid registrationId, QualifyingRegistrationAction action,
        string? ownerUserId, string? reason, CancellationToken cancellationToken)
    {
        var tournamentId = await context.TournamentRegistrations.AsNoTracking()
            .Where(r => r.Id == registrationId && r.Tournament.EntryMode == TournamentEntryMode.TournamentWithQualifiers)
            .Select(r => (Guid?)r.TournamentId).SingleOrDefaultAsync(cancellationToken);
        if (tournamentId is not Guid id) return null;
        return await registrationLock.ExecuteAsync(id, async token =>
        {
            if (!options.Enabled) return Result.Failure("Tournament qualification is unavailable.");
            var registration = await context.TournamentRegistrations.Include(r => r.Tournament).Include(r => r.Player)
                .SingleOrDefaultAsync(r => r.Id == registrationId && r.TournamentId == id, token);
            if (registration is null || (ownerUserId is not null && registration.Player.UserId != ownerUserId))
                return Result.Failure("The tournament registration could not be found.");
            var utcNow = clock.GetUtcNow().UtcDateTime;
            if (action == QualifyingRegistrationAction.CheckIn)
            {
                var decision = QualificationPolicy.CheckIn(registration.Tournament, registration.Status,
                    registration.Player.IsActive, options.Enabled, utcNow);
                if (!decision.Succeeded || registration.Status == TournamentRegistrationStatus.CheckedIn) return decision;
                if (await IsLockedAsync(id, token)) return Result.Failure("The qualification roster is locked.");
                registration.Status = TournamentRegistrationStatus.CheckedIn;
                registration.CheckedInAt = utcNow;
            }
            else
            {
                if (registration.Tournament.Status is TournamentStatus.Cancelled or TournamentStatus.Completed)
                    return Result.Failure("The tournament is closed.");
                if (await IsLockedAsync(id, token)) return Result.Failure("The qualification roster is locked.");
                if (action == QualifyingRegistrationAction.Confirm)
                    return Result.Failure("Qualifying registrations must complete the existing registration workflow.");
                if (registration.Status is TournamentRegistrationStatus.Cancelled or TournamentRegistrationStatus.Withdrawn or TournamentRegistrationStatus.Disqualified)
                    return Result.Failure("This registration is already closed.");
                if (action == QualifyingRegistrationAction.Withdraw &&
                    registration.Status is not (TournamentRegistrationStatus.Registered or TournamentRegistrationStatus.CheckedIn))
                    return Result.Failure("This registration cannot be withdrawn.");
                if (action == QualifyingRegistrationAction.Disqualify)
                {
                    reason = reason?.Trim();
                    if (reason is null || reason.Length is < 5 or > 500)
                        return Result.Failure("Enter a disqualification reason of 5 to 500 characters.");
                    registration.Status = TournamentRegistrationStatus.Disqualified;
                    registration.DisqualifiedAt = utcNow;
                    registration.DisqualificationReason = reason;
                }
                else
                {
                    registration.Status = action == QualifyingRegistrationAction.Withdraw
                        ? TournamentRegistrationStatus.Withdrawn : TournamentRegistrationStatus.Cancelled;
                }
            }
            await context.SaveChangesAsync(token);
            return Result.Success(action == QualifyingRegistrationAction.CheckIn
                ? "Player checked in successfully." : "Registration updated.");
        }, cancellationToken);
    }

    private Task<bool> IsLockedAsync(Guid tournamentId, CancellationToken cancellationToken) =>
        context.TournamentStages.AnyAsync(s => s.TournamentId == tournamentId && s.RosterLockedAtUtc.HasValue, cancellationToken);
}
