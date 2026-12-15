using System.Text.Json;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Leagues.Interfaces;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Leagues;

public sealed record LeagueFixtureIssue(Guid PlayerId, string Player, string Reason, IReadOnlyList<Guid> FixtureIds);
public sealed record LeagueIntegrityFixture(Guid Id, string Home, string Away, int Week, MatchStatus Status);
public sealed record LeagueIntegrityReport(TournamentStatus TournamentStatus, IReadOnlyList<LeagueFixtureIssue> Issues,
    IReadOnlyList<LeagueIntegrityFixture> AffectedFixtures, IReadOnlyList<LeagueIntegrityFixture> CancelledFixtures, string? RecoveryBlock);
public sealed record LeagueRecoveryRequest(Guid SeasonId, Guid TierId, int ExpectedRevision, bool Confirmed, string Reason,
    IReadOnlyList<Guid> ExpectedAffectedPlayers, IReadOnlyList<Guid> ExpectedFixtures);

public interface ILeagueCompetitionIntegrityService
{
    Task<Result<LeagueIntegrityReport>> GetAsync(Guid seasonId, Guid tierId, CancellationToken token = default);
    Task<Result<bool>> RecoverAsync(LeagueRecoveryRequest request, CancellationToken token = default);
}

public sealed class LeagueCompetitionIntegrityService(IApplicationDbContext db, ILeagueTransaction transaction,
    ILeagueAuthorization authorization, TimeProvider clock) : ILeagueCompetitionIntegrityService
{
    public async Task<Result<LeagueIntegrityReport>> GetAsync(Guid seasonId, Guid tierId, CancellationToken token = default)
    {
        if (await authorization.GetAuthorizedActorIdAsync(LeaguePermission.ViewSeasons) is null)
            return Result<LeagueIntegrityReport>.Failure("Access denied.");
        var tier = await db.LeagueTiers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tierId && x.LeagueSeasonId == seasonId, token);
        if (tier is null) return Result<LeagueIntegrityReport>.Failure("Tier not found.");
        var tournament = await db.Tournaments.AsNoTracking().SingleAsync(x => x.Id == tier.TournamentId, token);
        var matches = await db.Matches.AsNoTracking().Include(x => x.PlayerOne).Include(x => x.PlayerTwo)
            .Where(x => x.TournamentId == tier.TournamentId).OrderBy(x => x.RoundNumber).ThenBy(x => x.Id).ToListAsync(token);
        var live = matches.Where(x => x.Status != MatchStatus.Cancelled).ToArray();
        var issues = await FindIssuesAsync(db, tier, live, token);
        var affected = issues.SelectMany(x => x.FixtureIds).ToHashSet();
        var block = issues.Count == 0 ? null : await RecoveryBlockAsync(tournament, tier, live, token);
        return Result<LeagueIntegrityReport>.Success(new(tournament.Status, issues,
            live.Where(x => affected.Contains(x.Id)).Select(Describe).ToArray(),
            matches.Where(x => x.Status == MatchStatus.Cancelled).Select(Describe).ToArray(), block));
    }

    public async Task<Result<bool>> RecoverAsync(LeagueRecoveryRequest request, CancellationToken token = default)
    {
        var actor = await authorization.GetAuthorizedActorIdAsync(LeaguePermission.RecoverFixtures);
        if (actor is null) return Result<bool>.Failure("Access denied.");
        if (!request.Confirmed || string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 500)
            return Result<bool>.Failure("Confirm recovery explicitly and enter a reason of up to 500 characters.");
        var tournamentIds = await LeagueRosterQueries.GetTournamentIdsAsync(db, request.SeasonId, token);
        var outcome = await transaction.ExecuteSerializableAsync(request.SeasonId, tournamentIds, async ct =>
        {
            var currentIds = await LeagueRosterQueries.GetTournamentIdsAsync(db, request.SeasonId, ct);
            var tier = await db.LeagueTiers.SingleOrDefaultAsync(x => x.Id == request.TierId && x.LeagueSeasonId == request.SeasonId, ct);
            if (!tournamentIds.ToHashSet().SetEquals(currentIds) || tier is null || tier.RosterRevision != request.ExpectedRevision)
                return Result<bool>.Failure("The league roster changed. Review it and confirm again.");
            var tournament = await db.Tournaments.SingleAsync(x => x.Id == tier.TournamentId, ct);
            var matches = await db.Matches.Where(x => x.TournamentId == tier.TournamentId &&
                x.Status != MatchStatus.Cancelled).ToArrayAsync(ct);
            if (matches.Length == 0) return Result<bool>.Failure("There are no current fixtures to recover.");
            var block = await RecoveryBlockAsync(tournament, tier, matches, ct);
            if (block is not null)
            {
                db.AuditLogs.Add(new AuditLog
                {
                    EntityName = nameof(LeagueTier), EntityId = tier.Id.ToString(), UserId = actor,
                    Action = "LeagueFixtureRecoveryBlocked",
                    Changes = JsonSerializer.Serialize(new
                    {
                        tier.LeagueSeasonId, tier.TournamentId, tier.RosterRevision, Reason = request.Reason.Trim(), Blocker = block
                    })
                });
                await db.SaveChangesAsync(ct);
                return Result<bool>.Success(false, block);
            }
            var issues = await FindIssuesAsync(db, tier, matches, ct);
            var affected = issues.Select(x => x.PlayerId).ToHashSet();
            if (affected.Count == 0 || !affected.SetEquals(request.ExpectedAffectedPlayers) ||
                !issues.SelectMany(x => x.FixtureIds).ToHashSet().SetEquals(request.ExpectedFixtures))
                return Result<bool>.Failure("Fixture eligibility changed. Review the affected players and fixtures again.");

            var roster = await LeagueRosterPolicy.ReadAsync(db, tier, clock.GetUtcNow(), ct);
            var members = await db.LeagueMemberships.Where(x => x.LeagueTierId == tier.Id &&
                x.State == LeagueMembershipState.Active).ToListAsync(ct);
            var registrations = await db.TournamentRegistrations.Where(x => x.TournamentId == tier.TournamentId).ToListAsync(ct);
            var remaining = members.Where(x => !affected.Contains(x.PlayerId)).Select(x => x.PlayerId).ToHashSet();
            if (remaining.Count > tier.Capacity || registrations.Any(x => affected.Contains(x.PlayerId) &&
                    x.Status == TournamentRegistrationStatus.PendingPayment) || !remaining.SetEquals(roster.Eligible.Where(x => !affected.Contains(x))) ||
                await db.LeagueSeatReservations.AnyAsync(x => x.LeagueTierId == tier.Id && x.ReleasedAtUtc == null, ct) ||
                roster.Blockers.Any(x => x.Contains("another tier", StringComparison.Ordinal)))
                return Result<bool>.Failure("Resolve the remaining roster inconsistencies before recovery.");
            var activeRegistrations = await LeagueRosterQueries.CurrentRegistrations(db)
                .Where(x => x.TournamentId == tier.TournamentId).Select(x => x.PlayerId).ToListAsync(ct);
            if (activeRegistrations.Any(x => !remaining.Contains(x) && !affected.Contains(x)))
                return Result<bool>.Failure("A registration outside the fixture roster must be reviewed before recovery.");

            var now = clock.GetUtcNow();
            foreach (var member in members.Where(x => affected.Contains(x.PlayerId)))
            {
                member.State = LeagueMembershipState.Ended;
                member.EndedAtUtc = now < member.EffectiveFromUtc ? member.EffectiveFromUtc : now;
            }
            foreach (var registration in registrations.Where(x => affected.Contains(x.PlayerId) &&
                x.Status is TournamentRegistrationStatus.Registered or TournamentRegistrationStatus.CheckedIn))
            {
                registration.Status = TournamentRegistrationStatus.Disqualified;
                registration.DisqualifiedAt = now.UtcDateTime;
                registration.DisqualificationReason = request.Reason.Trim();
            }
            foreach (var fixture in matches) fixture.Status = MatchStatus.Cancelled;
            tier.RosterLockedAtUtc = null;
            tier.ReconciledRosterRevision = null;
            tier.RosterRevision++;
            db.AuditLogs.Add(new AuditLog
            {
                EntityName = nameof(LeagueTier), EntityId = tier.Id.ToString(), UserId = actor, Action = "LeagueFixturesSuperseded",
                Changes = JsonSerializer.Serialize(new
                {
                    tier.LeagueSeasonId, tier.TournamentId, PreviousRevision = request.ExpectedRevision, tier.RosterRevision,
                    Reason = request.Reason.Trim(), AffectedPlayers = affected.Order(), CancelledFixtures = matches.Select(x => x.Id).Order()
                })
            });
            await db.SaveChangesAsync(ct);
            return Result<bool>.Success(true, "Fixtures cancelled and retained. Review and lock the revised roster before regenerating.");
        }, token);
        return outcome.Succeeded && !outcome.Value ? Result<bool>.Failure(outcome.Message!) : outcome;
    }

    private async Task<string?> RecoveryBlockAsync(Tournament tournament, LeagueTier tier, Match[] matches, CancellationToken token)
    {

        if (matches.Any(x => x.Status is not (MatchStatus.Pending or MatchStatus.Scheduled) ||
            x.WinnerId != null || x.ResultType != MatchResultType.Played || x.ForfeitedAt != null ||
            x.ForfeitReason != null || x.ForfeitingPlayerId != null || x.ForfeitNotes != null ||
            x.QualificationStageId != null || x.ChampionshipStageId != null))
            return "A match has started or has a competition commitment. An approved disciplinary decision is required.";
        if (!await LeagueRosterPolicy.IsActiveAsync(db, tier.LeagueSeasonId, token) ||
            tournament.Status != TournamentStatus.Upcoming || tournament.Format != TournamentFormat.League ||
            tournament.EntryMode != TournamentEntryMode.DirectEntry)
            return "Recovery requires an Active league season and an Upcoming tier tournament.";
        var ids = matches.Select(x => x.Id).ToArray();
        if (await db.MatchScores.AnyAsync(x => ids.Contains(x.MatchId), token) ||
            await db.FootballRatingHistories.AnyAsync(x => ids.Contains(x.MatchId), token) ||
            await db.TournamentStages.AnyAsync(x => x.TournamentId == tier.TournamentId, token) ||
            await db.TournamentStandings.AnyAsync(x => x.TournamentId == tier.TournamentId &&
                (x.Played != 0 || x.Wins != 0 || x.Draws != 0 || x.Losses != 0 || x.ScoreFor != 0 ||
                 x.ScoreAgainst != 0 || x.Points != 0), token))
            return "Scores, ratings, standings activity, or stages already exist. An approved disciplinary decision is required.";
        return null;
    }

    internal static async Task<string?> MatchBlockAsync(IApplicationDbContext db, Match match, CancellationToken token)
    {
        if (match.TournamentId is not { } tournamentId) return null;
        if (await db.LeagueQualificationPlayoffRounds.AnyAsync(x => x.TournamentId == tournamentId, token))
            return "Use the official qualification playoff workflow to manage this match.";
        var tier = await db.LeagueTiers.AsNoTracking().SingleOrDefaultAsync(x => x.TournamentId == tournamentId, token);
        if (tier is null) return null;
        if (match.Status == MatchStatus.Cancelled) return "This league fixture was superseded and cannot be used.";
        if (!await LeagueRosterPolicy.IsActiveAsync(db, tier.LeagueSeasonId, token) ||
            tier.RosterLockedAtUtc is null || tier.ReconciledRosterRevision != tier.RosterRevision)
            return "Resolve and lock the tier roster before operating its fixtures.";
        var matches = await db.Matches.AsNoTracking().Where(x => x.TournamentId == tournamentId &&
            x.Status != MatchStatus.Cancelled).ToArrayAsync(token);
        if ((await FindIssuesAsync(db, tier, matches, token)).Count != 0)
            return "League fixture eligibility is blocked. Review the tier in League Seasons.";
        return null;
    }

    private static async Task<IReadOnlyList<LeagueFixtureIssue>> FindIssuesAsync(IApplicationDbContext db, LeagueTier tier,
        IReadOnlyList<Match> matches, CancellationToken token)
    {
        var pairs = matches.SelectMany(x => new[] { (Player: x.PlayerOneId, x.Id), (Player: x.PlayerTwoId, x.Id) })
            .Where(x => x.Player.HasValue).ToLookup(x => x.Player!.Value, x => x.Id);
        var ids = pairs.Select(x => x.Key).ToArray();
        if (ids.Length == 0) return [];
        var players = await db.Players.AsNoTracking().Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.GamerTag, x.IsActive }).ToDictionaryAsync(x => x.Id, token);
        var valid = await (from member in db.LeagueMemberships.AsNoTracking()
            join registration in db.TournamentRegistrations.AsNoTracking()
                on member.TournamentRegistrationId equals (Guid?)registration.Id
            where member.LeagueTierId == tier.Id && member.LeagueSeasonId == tier.LeagueSeasonId &&
                ids.Contains(member.PlayerId) && member.State == LeagueMembershipState.Active &&
                registration.PlayerId == member.PlayerId && registration.TournamentId == tier.TournamentId &&
                registration.Status == TournamentRegistrationStatus.CheckedIn
            select member.PlayerId).ToListAsync(token);
        var statuses = await db.TournamentRegistrations.AsNoTracking()
            .Where(x => x.TournamentId == tier.TournamentId && ids.Contains(x.PlayerId))
            .Select(x => new { x.PlayerId, x.Status }).ToListAsync(token);
        var result = new List<LeagueFixtureIssue>();
        foreach (var id in ids.Order())
        {
            players.TryGetValue(id, out var player);
            var terminal = statuses.FirstOrDefault(x => x.PlayerId == id &&
                x.Status is TournamentRegistrationStatus.Disqualified or TournamentRegistrationStatus.Withdrawn or TournamentRegistrationStatus.Cancelled);
            var reason = player is null ? "Player profile missing" : !player.IsActive ? "Player suspended" :
                !valid.Contains(id) ? terminal is not null ? $"Registration {terminal.Status}" : "Active membership or checked-in registration missing" : null;
            if (reason is not null) result.Add(new(id, player?.GamerTag ?? id.ToString(), reason, pairs[id].Distinct().ToArray()));
        }
        return result;
    }

    private static LeagueIntegrityFixture Describe(Match x) =>
        new(x.Id, x.PlayerOne?.GamerTag ?? "Unassigned", x.PlayerTwo?.GamerTag ?? "Unassigned", x.MatchWeek ?? x.RoundNumber, x.Status);
}
