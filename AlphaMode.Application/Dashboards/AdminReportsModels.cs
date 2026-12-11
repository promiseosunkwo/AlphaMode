using AlphaMode.Application.Common.Models;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Application.Dashboards;

public sealed record AuditFilter(DateTime? From, DateTime? Through, string? Actor, string? Action, Guid? TournamentId);
public sealed class AuditRow
{
    public Guid Id { get; init; }
    public DateTime Timestamp { get; init; }
    public string Action { get; init; } = string.Empty;
    public string Entity { get; init; } = string.Empty;
    public string? EntityId { get; init; }
    public string? ActorId { get; init; }
    public Guid? TournamentId { get; init; }
}
public sealed record AuditDetail(AuditRow Entry, IReadOnlyDictionary<string, string> Fields);
public sealed record OperationsFilter(Guid? TournamentId, Guid? GameId, TournamentStatus? Status);
public sealed record OperationsRow(Guid Id, string Tournament, string Game, TournamentStatus Status,
    int Registrations, int CheckIns, int QualificationMatches, int QualificationCompleted, int ChampionshipMatches, int ChampionshipCompleted);
public sealed record GameParticipation(Guid Id, string Name, int Players);
public sealed record PrizeTotals(string Currency, decimal Configured, decimal Allocated);
public sealed record OperationsReport(PagedResult<OperationsRow> Tournaments, PagedResult<GameParticipation> Games,
    int CompletedTournaments, int RegistrationCount, int CheckInCount, IReadOnlyList<PrizeTotals> Prizes);
