using System.Text.Json;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Dashboards.Interfaces;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Dashboards.Services;

public sealed class AdminReportsQuery(IApplicationDbContext db, IQualificationAdministrator actor) : IAdminReportsQuery
{
    private static readonly string[] QualificationRoundActions =
        ["QualificationRoundPublished", "QualificationRoundPrepared", "QualificationPreparedRoundSuperseded"];
    private static readonly string[] QualificationStageActions =
        ["QualificationEntrantExcluded", "QualificationShortfall", "QualificationFinalistsConfirmed"];
    private static readonly string[] QualificationMatchActions =
        ["QualificationForfeit", "QualificationDisputeOpened", "QualificationDisputeResolved", "QualificationWalkoverVoided",
         "QualificationResultCorrected", "QualificationResultSubmitted"];
    private static readonly string[] ChampionshipStageActions =
        ["ChampionshipDrawPrepared", "ChampionshipRoundPublished", "ChampionshipFinalistExcluded", "ChampionshipChampionConfirmed"];
    private static readonly string[] ChampionshipMatchActions =
        ["ChampionshipMatchScheduled", "ChampionshipMatchStarted", "ChampionshipDisputeResolved", "ChampionshipDisputeOpened",
         "ChampionshipResultCorrected", "ChampionshipResultRecorded", "ChampionshipEligibilityHold",
         "ChampionshipParticipantsChanged", "ChampionshipAdministrativeResult"];

    public async Task<Result<PagedResult<AuditRow>>> GetAuditAsync(AdminPageRequest page, AuditFilter filter, CancellationToken cancellationToken = default)
    {
        if (!await actor.IsAdministratorAsync())
            return Result<PagedResult<AuditRow>>.Failure("Access denied.");

        if (filter.From?.Date > filter.Through?.Date)
            return Result<PagedResult<AuditRow>>.Failure("The start date must be on or before the end date.");

        if (filter.Actor?.Length > 450 || filter.Action?.Length > 100)
            return Result<PagedResult<AuditRow>>.Failure("The actor or action filter is too long.");

        var query = db.AuditLogs.AsNoTracking();
        if (filter.From is { } from)
            query = query.Where(x => x.CreatedDate >= from.Date);
        if (filter.Through is { } through && through.Date < DateTime.MaxValue.Date)
        {
            var exclusiveEnd = through.Date.AddDays(1);
            query = query.Where(x => x.CreatedDate < exclusiveEnd);
        }
        if (!string.IsNullOrWhiteSpace(filter.Actor))
            query = query.Where(x => x.UserId == filter.Actor);
        if (!string.IsNullOrWhiteSpace(filter.Action))
        {
            var action = filter.Action.Trim().ToUpperInvariant();
            query = query.Where(x => x.Action.ToUpper().Contains(action));
        }
        var term = page.Term;
        if (term.Length != 0)
            query = query.Where(x => x.Action.ToUpper().Contains(term) || x.EntityName.ToUpper().Contains(term) ||
                (x.EntityId != null && x.EntityId.ToUpper().Contains(term)) ||
                (x.UserId != null && x.UserId.ToUpper().Contains(term)));

        var rows = ResolveTournament(query);
        if (filter.TournamentId.HasValue)
            rows = rows.Where(x => x.TournamentId == filter.TournamentId);
        return Result<PagedResult<AuditRow>>.Success(await AdminPaging.ReadAsync(
            rows.OrderByDescending(x => x.Timestamp).ThenByDescending(x => x.Id), page.Page, page.Size, cancellationToken));
    }

    public async Task<Result<AuditDetail>> GetAuditDetailAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (!await actor.IsAdministratorAsync())
            return Result<AuditDetail>.Failure("Access denied.");

        var query = db.AuditLogs.AsNoTracking().Where(x => x.Id == id);
        var entry = await ResolveTournament(query).SingleOrDefaultAsync(cancellationToken);
        if (entry is null)
            return Result<AuditDetail>.Failure("The audit record could not be found.");

        var payload = await query.Select(x => x.Changes).SingleOrDefaultAsync(cancellationToken);
        return Result<AuditDetail>.Success(new(entry, AllowedFields(entry.Action, payload)));
    }

    private IQueryable<AuditRow> ResolveTournament(IQueryable<AuditLog> query) => query.Select(log => new AuditRow
    {
        Id = log.Id, Timestamp = log.CreatedDate, Action = log.Action, Entity = log.EntityName,
        EntityId = log.EntityId, ActorId = log.UserId,
        TournamentId = log.EntityId == null ? null : log.EntityName == nameof(Match) ||
            (log.EntityName == "Qualification" && QualificationMatchActions.Contains(log.Action)) ||
            (log.EntityName == "Championship" && ChampionshipMatchActions.Contains(log.Action))
            ? db.Matches.Where(x => x.Id.ToString().ToUpper() == log.EntityId!.ToUpper()).Select(x => x.TournamentId).FirstOrDefault()
            : log.EntityName == "Qualification" && QualificationRoundActions.Contains(log.Action)
                ? db.QualificationRounds.Where(x => x.Id.ToString().ToUpper() == log.EntityId!.ToUpper()).Select(x => (Guid?)x.TournamentId).FirstOrDefault()
                : (log.EntityName == "Qualification" && QualificationStageActions.Contains(log.Action)) ||
                    (log.EntityName == "Championship" && ChampionshipStageActions.Contains(log.Action))
                    ? db.TournamentStages.Where(x => x.Id.ToString().ToUpper() == log.EntityId!.ToUpper()).Select(x => (Guid?)x.TournamentId).FirstOrDefault()
                    : null
    });

    private static IReadOnlyDictionary<string, string> AllowedFields(string action, string? payload)
    {
        string[] names = action switch
        {
            "QualificationRoundPrepared" => ["number", "matches", "byes"],
            "QualificationRoundPublished" or "ChampionshipRoundPublished" => ["number"],
            "QualificationShortfall" => ["number", "eligible", "target"],
            "QualificationFinalistsConfirmed" => ["count", "sourceRound"],
            "ChampionshipDrawPrepared" => ["target", "size"],
            "QualificationResultSubmitted" or "QualificationResultCorrected" => ["home", "away", "onePenalty", "twoPenalty"],
            "ChampionshipResultRecorded" or "ChampionshipResultCorrected" =>
                ["request.Home", "request.Away", "request.HomePenalties", "request.AwayPenalties"],
            "MatchResultCorrected" => ["OldResult.PlayerOneScore", "OldResult.PlayerTwoScore",
                "NewResult.PlayerOneScore", "NewResult.PlayerTwoScore"],
            _ => []
        };
        var fields = new Dictionary<string, string>();
        if (names.Length == 0 || string.IsNullOrEmpty(payload) || payload.Length > 16_384)
            return fields;

        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return fields;
            foreach (var name in names)
            {
                var value = document.RootElement;
                foreach (var segment in name.Split('.'))
                {
                    if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty(segment, out var property))
                        value = property;
                    else
                    {
                        value = default;
                        break;
                    }
                }
                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
                    fields.Add(name, number.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        catch (JsonException) { }
        return fields;
    }

    public async Task<Result<OperationsReport>> GetOperationsAsync(AdminPageRequest page, int gamePage,
        OperationsFilter filter, CancellationToken cancellationToken = default)
    {
        if (!await actor.IsAdministratorAsync())
            return Result<OperationsReport>.Failure("Access denied.");

        var tournaments = db.Tournaments.AsNoTracking();
        if (filter.TournamentId.HasValue) tournaments = tournaments.Where(x => x.Id == filter.TournamentId);
        if (filter.GameId.HasValue) tournaments = tournaments.Where(x => x.GameId == filter.GameId);
        if (filter.Status.HasValue) tournaments = tournaments.Where(x => x.Status == filter.Status);

        var registrations = db.TournamentRegistrations.AsNoTracking()
            .Where(x => tournaments.Any(t => t.Id == x.TournamentId));
        var completed = await tournaments.CountAsync(x => x.Status == TournamentStatus.Completed, cancellationToken);
        var registrationTotals = await registrations.GroupBy(_ => 1)
            .Select(group => new { Registered = group.Count(), CheckedIn = group.Count(x => x.CheckedInAt.HasValue) })
            .SingleOrDefaultAsync(cancellationToken);

        var rows = tournaments.OrderByDescending(x => x.StartDate).ThenBy(x => x.Id)
            .Select(x => new OperationsRow(x.Id, x.Name, x.Game.Name, x.Status,
                x.Registrations.Count(), x.Registrations.Count(r => r.CheckedInAt.HasValue),
                x.Matches.Count(m => m.QualificationStageId.HasValue),
                x.Matches.Count(m => m.QualificationStageId.HasValue && m.Status == MatchStatus.Completed),
                x.Matches.Count(m => m.ChampionshipStageId.HasValue),
                x.Matches.Count(m => m.ChampionshipStageId.HasValue && m.Status == MatchStatus.Completed)));
        var tournamentResults = await AdminPaging.ReadAsync(rows, page.Page, page.Size, cancellationToken);

        var eligible = registrations.Where(x => x.Status != TournamentRegistrationStatus.Withdrawn &&
            x.Status != TournamentRegistrationStatus.Cancelled && x.Status != TournamentRegistrationStatus.Disqualified);
        var gameRows = db.Games.AsNoTracking().Where(g => tournaments.Any(t => t.GameId == g.Id))
            .OrderBy(g => g.Name).ThenBy(g => g.Id)
            .Select(g => new GameParticipation(g.Id, g.Name,
                eligible.Where(x => x.Tournament.GameId == g.Id).Select(x => x.PlayerId).Distinct().Count()));
        var gameResults = await AdminPaging.ReadAsync(gameRows, gamePage, page.Size, cancellationToken);

        var pools = db.PrizePools.AsNoTracking().Where(x => tournaments.Any(t => t.Id == x.TournamentId));
        var configured = await pools.GroupBy(x => x.Currency)
            .Select(x => new { Currency = x.Key, Amount = x.Sum(p => p.TotalPrize) })
            .OrderBy(x => x.Currency).ToListAsync(cancellationToken);
        var allocated = await pools.SelectMany(x => x.Distributions, (pool, distribution) => new { pool.Currency, distribution.Amount })
            .GroupBy(x => x.Currency).Select(x => new { Currency = x.Key, Amount = x.Sum(p => p.Amount) })
            .ToDictionaryAsync(x => x.Currency, x => x.Amount, cancellationToken);
        var prizes = configured.Select(x => new PrizeTotals(x.Currency, x.Amount, allocated.GetValueOrDefault(x.Currency))).ToList();

        return Result<OperationsReport>.Success(new(tournamentResults, gameResults, completed,
            registrationTotals?.Registered ?? 0, registrationTotals?.CheckedIn ?? 0, prizes));
    }
}
