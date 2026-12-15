using AlphaMode.Domain.Common;

namespace AlphaMode.Domain.Entities;

public sealed class LeagueQualificationDispute : BaseEntity
{
    public Guid LeagueQualificationRunId { get; set; }
    public int FirstAffectedRank { get; set; }
    public int LastAffectedRank { get; set; }
    public Guid? ParentRoundId { get; set; }
    public DateTimeOffset? SupersededAtUtc { get; set; }
    public Guid? VacancyReservationId { get; set; }
    public int? FirstAwardRank { get; set; }
    public int PlacesAvailable { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? ResolvedAtUtc { get; set; }
    public byte[] Version { get; set; } = [];
}
