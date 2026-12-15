using System.Text.Json;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Leagues.Interfaces;
using AlphaMode.Application.Tournaments.Interfaces;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Leagues;

public sealed class LeagueSeasonManagementService(IApplicationDbContext db, ILeagueTransaction transaction,
    ILeagueAuthorization authorization, ITournamentService tournaments, TimeProvider clock, ILeagueQualificationActivationGate? qualificationGate = null, LeagueQualificationService? qualification = null) : ILeagueSeasonManagementService
{
    public async Task<Result<IReadOnlyList<LeagueSeasonListItem>>> ListAsync(CancellationToken token = default)
    {
        if (await Actor(LeaguePermission.ViewSeasons) is null)
            return Result<IReadOnlyList<LeagueSeasonListItem>>.Failure("Access denied.");
        return Result<IReadOnlyList<LeagueSeasonListItem>>.Success(await db.LeagueSeasons.AsNoTracking()
            .OrderBy(x => x.State).ThenBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new LeagueSeasonListItem(x.Id, x.GameId, x.Code, x.Name, x.State)).ToListAsync(token));
    }

    public async Task<Result<LeagueSeasonDetails>> GetAsync(Guid id, CancellationToken token = default)
    {
        if (await Actor(LeaguePermission.ViewSeasons) is null) return Result<LeagueSeasonDetails>.Failure("Access denied.");
        var season = await db.LeagueSeasons.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
        if (season is null) return Result<LeagueSeasonDetails>.Failure("Season not found.");
        var tiers = await (from tier in db.LeagueTiers.AsNoTracking()
            join tournament in db.Tournaments.AsNoTracking() on tier.TournamentId equals tournament.Id
            where tier.LeagueSeasonId == id orderby tier.Ordinal
            select new { Tier = tier, tournament.Name }).ToListAsync(token);
        var result = new List<LeagueTierRoster>();
        foreach (var item in tiers)
        {
            var tier = item.Tier;
            var roster = await LeagueRosterPolicy.ReadAsync(db, tier, clock.GetUtcNow(), token);
            result.Add(new(tier.Id, tier.TournamentId, item.Name, tier.Ordinal, tier.Capacity, tier.AdmissionMode,
                tier.DirectPlaces, tier.QualificationPlaces, tier.ScheduledRosterLockAtUtc, tier.RosterLockedAtUtc,
                tier.RosterRevision, tier.ReconciledRosterRevision,
                await LeagueRosterPolicy.IsApprovedAsync(db, tier, roster.Eligible.Length, token),
                await db.Matches.AnyAsync(x => x.TournamentId == tier.TournamentId && x.Status != MatchStatus.Cancelled, token),
                roster.Members, roster.Holds, roster.Blockers, roster.Eligible.Length));
        }
        var completionBlock = season.State == LeagueSeasonState.Active ? await CompletionBlockAsync(season, token) : null;
        return Result<LeagueSeasonDetails>.Success(new(new(id, season.GameId, season.Code, season.Name, season.State),
            result, completionBlock, season.State == LeagueSeasonState.Active && completionBlock is null &&
            await Actor(LeaguePermission.CompleteSeasons) is not null));
    }

    public async Task<Result<Guid>> SaveDraftAsync(Guid? id, LeagueSeasonSetup input, CancellationToken token = default)
    {
        var actor = await Actor(LeaguePermission.ConfigureSeasons);
        if (actor is null) return Result<Guid>.Failure("Access denied.");
        var code = input.Code.Trim().ToUpperInvariant();
        var name = input.Name.Trim();
        if (code.Length is < 1 or > 40 || name.Length is < 1 or > 150)
            return Result<Guid>.Failure("Enter a season code of up to 40 characters and a name of up to 150.");
        var seasonId = id ?? Guid.NewGuid();
        LeagueTierSetup[] settings = [input.TierOne, input.TierTwo];
        if (settings.Any(x => (x.NewTournament is null) == (x.TournamentId == Guid.Empty)))
            return Result<Guid>.Failure("Choose exactly one tournament setup option per tier.");
        var ids = settings.Select(x => x.NewTournament is null ? x.TournamentId : Guid.NewGuid()).ToArray();
        if (ids[0] == ids[1]) return Result<Guid>.Failure("The two tiers need distinct tournaments.");
        var oldIds = await LeagueRosterQueries.GetTournamentIdsAsync(db, seasonId, token);
        try
        {
            return await transaction.ExecuteAsync(seasonId, ids.Concat(oldIds).ToArray(), async ct =>
            {
                var season = await db.LeagueSeasons.SingleOrDefaultAsync(x => x.Id == seasonId, ct);
                if (id.HasValue && (season is null || season.State != LeagueSeasonState.Draft || season.GameId != input.GameId))
                    return Result<Guid>.Failure("Only a Draft season can be changed, and its game is fixed.");
                if (!await db.Games.AnyAsync(x => x.Id == input.GameId && x.IsActive, ct) ||
                    await db.LeagueSeasons.AnyAsync(x => x.GameId == input.GameId && x.Code == code && x.Id != seasonId, ct))
                    return Result<Guid>.Failure("Choose an active game and a unique season code.");
                var tiers = await db.LeagueTiers.Where(x => x.LeagueSeasonId == seasonId).ToListAsync(ct);
                if (!tiers.Select(x => x.TournamentId).ToHashSet().SetEquals(oldIds))
                    return Result<Guid>.Failure("Tier links changed. Reload the season and try again.");
                foreach (var tier in tiers)
                    if (await HasCommitmentsAsync(tier.TournamentId, ct) || tier.RosterRevision != 0 || tier.RosterLockedAtUtc != null)
                        return Result<Guid>.Failure("Draft configuration is frozen because a tier already has commitments.");
                if (season is null)
                {
                    season = new LeagueSeason { Id = seasonId, GameId = input.GameId };
                    db.LeagueSeasons.Add(season);
                }
                season.Code = code;
                season.Name = name;
                for (var index = 0; index < settings.Length; index++)
                {
                    var setup = settings[index];
                    var tournamentId = ids[index];
                    if (setup.NewTournament is { } request)
                    {
                        if (request.GameId != input.GameId || request.Format != TournamentFormat.League ||
                            request.EntryMode != TournamentEntryMode.DirectEntry)
                            return Result<Guid>.Failure($"Tier {index + 1} requires a same-game direct-entry League tournament.");
                        if (tournaments is not TournamentService creator)
                            return Result<Guid>.Failure("Tournament creation is unavailable.");
                        var created = await creator.CreateCoreAsync(request, tournamentId, ct);
                        if (!created.Succeeded) return Result<Guid>.Failure($"Tier {index + 1}: {created.Error}");
                    }
                    var tournament = await db.Tournaments.SingleOrDefaultAsync(x => x.Id == tournamentId, ct);
                    if (tournament is null || await HasCommitmentsAsync(tournamentId, ct) ||
                        await db.LeagueTiers.AnyAsync(x => x.TournamentId == tournamentId &&
                            (x.LeagueSeasonId != seasonId || x.Ordinal != index + 1), ct))
                        return Result<Guid>.Failure($"Tier {index + 1}: Tournament is unavailable, already linked, or has commitments.");
                    var error = ValidateTier(season, tournament, setup);
                    if (error is not null) return Result<Guid>.Failure($"Tier {index + 1}: {error}");
                    var tier = tiers.SingleOrDefault(x => x.Ordinal == index + 1);
                    if (tier is null)
                    {
                        tier = new LeagueTier { LeagueSeasonId = seasonId, Ordinal = index + 1 };
                        db.LeagueTiers.Add(tier);
                    }
                    tier.TournamentId = tournamentId;
                    tier.Capacity = setup.Capacity;
                    tier.AdmissionMode = setup.Mode;
                    tier.DirectPlaces = setup.DirectPlaces;
                    tier.QualificationPlaces = setup.QualificationPlaces;
                    tier.ScheduledRosterLockAtUtc = setup.LockAtUtc;
                }
                Audit(seasonId, actor, id.HasValue ? "LeagueDraftUpdated" : "LeagueDraftCreated", new { TournamentIds = ids });
                await db.SaveChangesAsync(ct);
                return Result<Guid>.Success(seasonId);
            }, token);
        }
        catch (DbUpdateException)
        {
            return Result<Guid>.Failure("Season or tournament settings conflict with an existing record. Reload and try again.");
        }
    }

    public async Task<Result<bool>> ActivateAsync(Guid id, CancellationToken token = default)
    {
        var actor = await Actor(LeaguePermission.ActivateSeasons);
        if (actor is null) return Result<bool>.Failure("Access denied.");
        var ids = await LeagueRosterQueries.GetTournamentIdsAsync(db, id, token);
        var sourceIds = await db.QualificationRules.Where(x => x.LeagueSeasonId == id).Select(x => x.SourceTournamentId)
            .Distinct().ToArrayAsync(token);
        return await transaction.ExecuteSerializableAsync(id, ids.Concat(sourceIds).ToArray(), async ct =>
        {
            var season = await db.LeagueSeasons.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (season is null || season.State != LeagueSeasonState.Draft)
                return Result<bool>.Failure("Only a Draft season can be activated.");
            var tiers = await db.LeagueTiers.Where(x => x.LeagueSeasonId == id).OrderBy(x => x.Ordinal).ToListAsync(ct);
            if (!tiers.Select(x => x.Ordinal).SequenceEqual([1, 2]) || !tiers.Select(x => x.TournamentId).ToHashSet().SetEquals(ids))
                return Result<bool>.Failure("Configure Tier 1 and Tier 2 before activating.");
            if (tiers.Any(x => x.AdmissionMode is LeagueAdmissionMode.QualificationBased or LeagueAdmissionMode.Hybrid))
            {
                if (await Actor(LeaguePermission.RunQualification) is null) return Result<bool>.Failure("Qualification administration permission is required.");
                if (qualificationGate is null)
                    return Result<bool>.Failure("Qualification activation is disabled.");
                if (await qualificationGate.GetBlockAsync(ct) is { } activationBlock)
                    return Result<bool>.Failure(activationBlock);
            }
            foreach (var tier in tiers)
            {

                var tournament = await db.Tournaments.SingleAsync(x => x.Id == tier.TournamentId, ct);
                var error = ValidateTier(season, tournament, new(tier.TournamentId, null, tier.Capacity,
                    tier.AdmissionMode, tier.DirectPlaces, tier.QualificationPlaces, tier.ScheduledRosterLockAtUtc));
                if (error is not null) return Result<bool>.Failure($"Tier {tier.Ordinal}: {error}");
                if (tier.AdmissionMode is LeagueAdmissionMode.QualificationBased or LeagueAdmissionMode.Hybrid &&
                    await QualificationConfigurationBlockAsync(season, tier, tournament, ids, sourceIds, ct) is { } qualificationBlock)
                    return Result<bool>.Failure($"Tier {tier.Ordinal}: {qualificationBlock}");
                if (await HasCommitmentsAsync(tournament.Id, ct))
                    return Result<bool>.Failure($"Tier {tier.Ordinal} has existing commitments.");
            }
            season.State = LeagueSeasonState.Active;
            Audit(id, actor, "LeagueSeasonActivated", new { TournamentIds = ids });
            await db.SaveChangesAsync(ct);
            return Result<bool>.Success(true);
        }, token);
    }

    public async Task<Result<bool>> CompleteAsync(Guid id, CancellationToken token = default)
    {
        var actor = await Actor(LeaguePermission.CompleteSeasons);
        if (actor is null) return Result<bool>.Failure("Access denied.");
        var tournamentIds = await LeagueRosterQueries.GetTournamentIdsAsync(db, id, token);
        try
        {
            return await transaction.ExecuteSerializableAsync(id, tournamentIds, async ct =>
            {
                var season = await db.LeagueSeasons.SingleOrDefaultAsync(x => x.Id == id, ct);
                if (season is null) return Result<bool>.Failure("Season not found.");
                if (season.State == LeagueSeasonState.Completed) return Result<bool>.Success(true);
                if (season.State != LeagueSeasonState.Active)
                    return Result<bool>.Failure("Only an Active season can be completed.");
                var currentIds = await LeagueRosterQueries.GetTournamentIdsAsync(db, id, ct);
                if (!currentIds.ToHashSet().SetEquals(tournamentIds))
                    return Result<bool>.Failure("Tier tournament links changed. Reload and try again.");
                if (await CompletionBlockAsync(season, ct) is { } block)
                    return Result<bool>.Failure(block);

                season.State = LeagueSeasonState.Completed;
                Audit(id, actor, "LeagueSeasonCompleted", new { TournamentIds = currentIds, CompletedAtUtc = clock.GetUtcNow() });
                await db.SaveChangesAsync(ct);
                return Result<bool>.Success(true);
            }, token);
        }
        catch (DbUpdateException)
        {
            return Result<bool>.Failure("Season completion could not be saved. Reload and try again.");
        }
    }

    private async Task<string?> CompletionBlockAsync(LeagueSeason season, CancellationToken token)
    {
        var tiers = await db.LeagueTiers.AsNoTracking().Where(x => x.LeagueSeasonId == season.Id)
            .OrderBy(x => x.Ordinal).Select(x => new { x.Ordinal, x.TournamentId }).ToListAsync(token);
        if (!tiers.Select(x => x.Ordinal).SequenceEqual([1, 2]) ||
            tiers.Select(x => x.TournamentId).Distinct().Count() != 2)
            return "The season requires distinct Tier 1 and Tier 2 tournaments.";

        foreach (var tier in tiers)
        {
            var tournament = await db.Tournaments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tier.TournamentId, token);
            if (tournament is null || tournament.GameId != season.GameId || tournament.Format != TournamentFormat.League)
                return $"Tier {tier.Ordinal} must link to a League tournament for the season's game.";
            if (tournament.Status != TournamentStatus.Completed)
                return $"Complete the Tier {tier.Ordinal} tournament before completing the season.";
            var matches = db.Matches.Where(x => x.TournamentId == tournament.Id && x.Status != MatchStatus.Cancelled);
            if (!await matches.AnyAsync(x => x.Status == MatchStatus.Completed, token) ||
                await matches.AnyAsync(x => x.Status != MatchStatus.Completed, token))
                return $"Tier {tier.Ordinal} has missing or unfinished match results.";
        }

        return null;
    }

    private async Task<string?> QualificationConfigurationBlockAsync(LeagueSeason season, LeagueTier tier,
        Tournament destination, IReadOnlyCollection<Guid> tournamentIds, IReadOnlyCollection<Guid> sourceIds, CancellationToken token)
    {
        var rule = await db.QualificationRules.AsNoTracking().Where(x => x.LeagueTierId == tier.Id &&
            x.LeagueSeasonId == season.Id).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(token);
        if (rule is null || rule.FirstRank < 1 || (long)rule.LastRank - rule.FirstRank + 1 != tier.QualificationPlaces)
            return "A qualification rule covering the configured allocation is required.";
        if (!sourceIds.Contains(rule.SourceTournamentId) || tournamentIds.Contains(rule.SourceTournamentId) ||
            !await db.Tournaments.AnyAsync(x => x.Id == rule.SourceTournamentId && x.GameId == season.GameId &&
                x.Format == TournamentFormat.League && x.Status == TournamentStatus.Completed, token) ||
            await db.LeagueQualificationPlayoffRounds.AnyAsync(x => x.TournamentId == rule.SourceTournamentId, token))
            return "Select a completed same-game league competition as the qualification source.";
        if (qualification is null || !await qualification.HasRankableSourceAsync(rule.SourceTournamentId, season.GameId, rule.LastRank, token))
            return "The source requires complete results and standings covering the qualifying places.";
        if (await db.LeagueQualificationRuns.AnyAsync(x => x.QualificationRuleId == rule.Id && x.IsCurrent &&
            x.State == LeagueQualificationRunState.ReviewRequired, token))
            return "The current qualification run requires review.";
        if (destination.RegistrationOpenDate is not { } opens || destination.RegistrationDeadline is not { } closes)
            return "Registration opening and closing dates are required for invitations.";
        var start = new DateTimeOffset(DateTime.SpecifyKind(opens, DateTimeKind.Utc));
        if (start < clock.GetUtcNow()) start = clock.GetUtcNow();
        var cutoff = tier.ScheduledRosterLockAtUtc.AddHours(-tier.ReplacementCutoffHours);
        var firstDeadline = start.AddHours(tier.InitialInvitationHours);
        var replacementDeadline = firstDeadline.AddHours(tier.ReplacementInvitationHours);
        if (firstDeadline >= cutoff || replacementDeadline > tier.ScheduledRosterLockAtUtc ||
            replacementDeadline.UtcDateTime > closes)
            return "The calendar must allow a complete initial invitation and replacement window before registration and roster lock.";
        if (destination.EntryFee > 0 && !await (
            from settings in db.TournamentManualPaymentSettings
            join revision in db.ReceivingBankAccountRevisions on settings.ReceivingBankAccountRevisionId equals revision.Id
            join account in db.ReceivingBankAccounts on revision.ReceivingBankAccountId equals account.Id
            where settings.TournamentId == destination.Id && settings.ReceivingBankAccountId == account.Id &&
                settings.Currency == "NGN" && revision.Currency == "NGN" && account.CurrentRevision == revision.RevisionNumber &&
                account.Status == ReceivingBankAccountStatus.Active &&
                db.ReceivingBankAccountVerifications.Any(x => x.ReceivingBankAccountRevisionId == revision.Id)
            select settings.Id).AnyAsync(token))
            return "Paid qualification requires an active verified NGN receiving account.";
        return null;
    }

    public Task<Result<bool>> ApproveUnderfilledAsync(Guid seasonId, Guid tierId, int revision, string reason, CancellationToken token = default) =>
        ChangeRosterAsync(seasonId, tierId, revision, reason, true, token);

    public Task<Result<bool>> LockAsync(Guid seasonId, Guid tierId, int revision, CancellationToken token = default) =>
        ChangeRosterAsync(seasonId, tierId, revision, null, false, token);

    private async Task<Result<bool>> ChangeRosterAsync(Guid seasonId, Guid tierId, int revision, string? reason,
        bool approve, CancellationToken token)
    {
        var actor = await Actor(approve ? LeaguePermission.ApproveUnderfilledRoster : LeaguePermission.LockRoster);
        if (actor is null) return Result<bool>.Failure("Access denied.");
        if (approve && (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500))
            return Result<bool>.Failure("Enter an approval reason of up to 500 characters.");
        var ids = await LeagueRosterQueries.GetTournamentIdsAsync(db, seasonId, token);
        return await transaction.ExecuteAsync(seasonId, ids, async ct =>
        {
            var tier = await db.LeagueTiers.SingleOrDefaultAsync(x => x.Id == tierId && x.LeagueSeasonId == seasonId, ct);
            if (tier is null || !ids.Contains(tier.TournamentId) || tier.RosterRevision != revision ||
                !await LeagueRosterPolicy.IsActiveAsync(db, seasonId, ct))
                return Result<bool>.Failure("An Active season and the current tier roster revision are required.");
            if (await db.Matches.AnyAsync(x => x.TournamentId == tier.TournamentId && x.Status != MatchStatus.Cancelled, ct))
                return Result<bool>.Failure("Fixtures have already been generated.");
            var now = clock.GetUtcNow();
            var tournament = await db.Tournaments.SingleAsync(x => x.Id == tier.TournamentId, ct);
            if (tournament.Status != TournamentStatus.Upcoming || tournament.RegistrationDeadline is not { } deadline ||
                now.UtcDateTime < deadline)
                return Result<bool>.Failure("Publish the tournament and wait for registration to close before locking its roster.");
            var roster = await LeagueRosterPolicy.ReadAsync(db, tier, now, ct);
            if (roster.Blockers.Length > 0) return Result<bool>.Failure(string.Join(" ", roster.Blockers));
            var count = roster.Eligible.Length;
            var approved = await LeagueRosterPolicy.IsApprovedAsync(db, tier, count, ct);
            if (approve)
            {
                if (count >= tier.Capacity) return Result<bool>.Failure("This roster does not need underfilled approval.");
                if (approved) return Result<bool>.Success(true);
                db.LeagueUnderfilledApprovals.Add(new()
                {
                    LeagueTierId = tierId, RosterRevision = revision, EntrantCount = count, Reason = reason!.Trim(),
                    AdministratorId = actor, ApprovedAtUtc = now
                });
                Audit(seasonId, actor, "LeagueUnderfilledRosterApproved", new { tierId, revision, count, Reason = reason.Trim() });
            }
            else
            {
                if (count < tier.Capacity && !approved) return Result<bool>.Failure("Approve this underfilled roster before locking.");
                if (tier.RosterLockedAtUtc is not null && tier.ReconciledRosterRevision == revision) return Result<bool>.Success(true);
                tier.RosterLockedAtUtc ??= now;
                tier.ReconciledRosterRevision = revision;
                Audit(seasonId, actor, "LeagueRosterLocked", new { tierId, revision, count });
            }
            await db.SaveChangesAsync(ct);
            return Result<bool>.Success(true);
        }, token);
    }

    private async Task<bool> HasCommitmentsAsync(Guid id, CancellationToken token) =>
        await db.TournamentRegistrations.AnyAsync(x => x.TournamentId == id, token) ||
        await db.Matches.AnyAsync(x => x.TournamentId == id, token) ||
        await db.TournamentStages.AnyAsync(x => x.TournamentId == id, token) ||
        await db.TournamentEntryHolds.AnyAsync(x => x.TournamentId == id, token) ||
        await db.ManualPaymentRequests.AnyAsync(x => x.TournamentId == id, token) ||
        await db.Payments.AnyAsync(x => x.TournamentId == id, token);

    private string? ValidateTier(LeagueSeason season, Tournament tournament, LeagueTierSetup setup)
    {
        if (tournament.GameId != season.GameId || tournament.Format != TournamentFormat.League ||
            tournament.EntryMode != TournamentEntryMode.DirectEntry ||
            tournament.Status is not (TournamentStatus.Draft or TournamentStatus.Upcoming))
            return "Choose a same-game direct-entry League tournament in Draft or Upcoming status.";
        if (tournament.StartDate <= clock.GetUtcNow().UtcDateTime || tournament.Legs is < 1 or > 2 ||
            tournament.RegistrationOpenDate is not { } opens || tournament.RegistrationDeadline is not { } closes ||
            opens >= closes || closes >= tournament.StartDate ||
            setup.LockAtUtc.UtcDateTime < closes || setup.LockAtUtc.UtcDateTime > tournament.StartDate)
            return "Supply future competition dates, one or two legs, a registration window, and a roster cutoff between registration close and start.";
        if (setup.Capacity < 2 || setup.Capacity > tournament.MaxPlayers || setup.DirectPlaces < 0 || setup.QualificationPlaces < 0 ||
            (long)setup.DirectPlaces + setup.QualificationPlaces > setup.Capacity)
            return "Tier capacity or place allocation is invalid.";
        var valid = setup.Mode switch
        {
            LeagueAdmissionMode.OpenRegistration => setup.DirectPlaces == 0 && setup.QualificationPlaces == 0,
            LeagueAdmissionMode.AdminManaged => setup.QualificationPlaces == 0 && setup.DirectPlaces == setup.Capacity,
            LeagueAdmissionMode.QualificationBased => setup.DirectPlaces == 0 && setup.QualificationPlaces == setup.Capacity,
            LeagueAdmissionMode.Hybrid => setup.DirectPlaces > 0 && setup.QualificationPlaces > 0 &&
                setup.DirectPlaces + setup.QualificationPlaces == setup.Capacity,
            _ => false
        };
        return valid ? null : "Place allocations do not match the chosen admission mode.";
    }

    private Task<string?> Actor(LeaguePermission permission) => authorization.GetAuthorizedActorIdAsync(permission);

    private void Audit(Guid id, string actor, string action, object details) => db.AuditLogs.Add(new()
    {
        EntityName = nameof(LeagueSeason), EntityId = id.ToString(), UserId = actor, Action = action,
        Changes = JsonSerializer.Serialize(details)
    });
}
