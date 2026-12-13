using System.Text.Json;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Leagues.Interfaces;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Leagues;

internal static class LeagueRegistrationMutation
{
    internal static async Task<Result?> TryChangeAsync(IApplicationDbContext db, ILeagueTransaction? transaction,
        Guid registrationId, QualifyingRegistrationAction action, string? owner, string? actor, string? reason,
        TimeProvider clock, CancellationToken token)
    {
        var link = await (from registration in db.TournamentRegistrations.AsNoTracking()
            join tier in db.LeagueTiers.AsNoTracking() on registration.TournamentId equals tier.TournamentId
            where registration.Id == registrationId
            select new { tier.Id, tier.LeagueSeasonId, tier.TournamentId }).SingleOrDefaultAsync(token);
        if (link is null) return null;
        if (transaction is null || string.IsNullOrWhiteSpace(actor)) return Result.Failure("League roster changes are unavailable.");
        var outcome = await transaction.ExecuteAsync(link.LeagueSeasonId, [link.TournamentId], async ct =>
        {
            var tier = await db.LeagueTiers.SingleOrDefaultAsync(x => x.Id == link.Id &&
                x.TournamentId == link.TournamentId && x.LeagueSeasonId == link.LeagueSeasonId, ct);
            var registration = await db.TournamentRegistrations.Include(x => x.Player).Include(x => x.Tournament)
                .SingleOrDefaultAsync(x => x.Id == registrationId && x.TournamentId == link.TournamentId, ct);
            if (tier is null || registration is null || (owner is not null && registration.Player.UserId != owner))
                return Result<bool>.Failure("Registration or league configuration could not be verified.");
            if (!await LeagueRosterPolicy.IsActiveAsync(db, tier.LeagueSeasonId, ct) ||
                registration.Tournament.Status is TournamentStatus.Completed or TournamentStatus.Cancelled or TournamentStatus.Live ||
                await db.Matches.AnyAsync(x => x.TournamentId == tier.TournamentId && x.Status != MatchStatus.Cancelled, ct))
                return Result<bool>.Failure("This league roster can no longer be changed.");
            if (action == QualifyingRegistrationAction.Confirm)
                return Result<bool>.Failure("Use the existing payment verification workflow for paid league admission.");
            var now = clock.GetUtcNow();
            var member = await db.LeagueMemberships.SingleOrDefaultAsync(x => x.LeagueSeasonId == tier.LeagueSeasonId &&
                x.LeagueTierId == tier.Id && x.PlayerId == registration.PlayerId &&
                x.TournamentRegistrationId == registrationId && x.State == LeagueMembershipState.Active, ct);
            if (action == QualifyingRegistrationAction.CheckIn)
            {
                if (member is null || tier.RosterLockedAtUtc is not null || !registration.Player.IsActive ||
                    registration.Status != TournamentRegistrationStatus.Registered ||
                    registration.Tournament.Status != TournamentStatus.Upcoming ||
                    registration.Tournament.RegistrationDeadline is not { } deadline ||
                    now.UtcDateTime < deadline || now.UtcDateTime < registration.Tournament.StartDate.AddMinutes(-30) ||
                    now.UtcDateTime >= registration.Tournament.StartDate)
                    return Result<bool>.Failure("Only eligible league members may check in during the tournament check-in window before roster lock.");
                registration.Status = TournamentRegistrationStatus.CheckedIn;
                registration.CheckedInAt = now.UtcDateTime;
            }
            else
            {
                if (registration.Status is not (TournamentRegistrationStatus.Registered or TournamentRegistrationStatus.CheckedIn))
                    return Result<bool>.Failure("This registration is no longer eligible for a roster change.");
                if (action == QualifyingRegistrationAction.Disqualify && (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500))
                    return Result<bool>.Failure("Enter a disqualification reason of up to 500 characters.");
                registration.Status = action switch
                {
                    QualifyingRegistrationAction.Withdraw => TournamentRegistrationStatus.Withdrawn,
                    QualifyingRegistrationAction.Disqualify => TournamentRegistrationStatus.Disqualified,
                    _ => TournamentRegistrationStatus.Cancelled
                };
                registration.CheckedInAt = null;
                if (action == QualifyingRegistrationAction.Disqualify)
                {
                    registration.DisqualifiedAt = now.UtcDateTime;
                    registration.DisqualificationReason = reason!.Trim();
                }
                if (member is not null)
                {
                    member.State = LeagueMembershipState.Ended;
                    member.EndedAtUtc = now < member.EffectiveFromUtc ? member.EffectiveFromUtc : now;
                }
                var seats = await db.LeagueSeatReservations.Where(x => x.LeagueTierId == tier.Id &&
                    x.PlayerId == registration.PlayerId && x.ReleasedAtUtc == null).ToListAsync(ct);
                foreach (var seat in seats)
                    await ManualPaymentExpiry.ReleaseLeagueSeatAsync(db, seat, tier, now, ct);
            }
            tier.RosterRevision++;
            tier.ReconciledRosterRevision = null;
            db.AuditLogs.Add(new()
            {
                EntityName = nameof(AlphaMode.Domain.Entities.LeagueTier), EntityId = tier.Id.ToString(),
                Action = "LeagueRegistration" + action, UserId = actor,
                Changes = JsonSerializer.Serialize(new { RegistrationId = registrationId, tier.RosterRevision, Reason = reason?.Trim() })
            });
            await db.SaveChangesAsync(ct);
            return Result<bool>.Success(true, "League roster updated.");
        }, token);
        return outcome.Succeeded ? Result.Success(outcome.Message) : Result.Failure(outcome.Error!);
    }
}
