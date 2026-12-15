using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class LeagueQualificationPlayoffRound : BaseEntity
{
    public Guid DisputeId { get; set; }
    public Guid TournamentId { get; set; }
    public Guid OperationId { get; set; }
    public int Sequence { get; set; }
    public TournamentFormat Format { get; set; }
    public int FirstAwardRank { get; set; }
    public int PlacesAvailable { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? FinalizedAtUtc { get; set; }
    public string? ResultFingerprint { get; set; }
    public byte[] Version { get; set; } = [];
}
