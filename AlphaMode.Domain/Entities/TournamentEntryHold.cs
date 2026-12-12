using AlphaMode.Domain.Common;

namespace AlphaMode.Domain.Entities;

public sealed class TournamentEntryHold : BaseEntity
{
    public Guid TournamentId { get; set; }
    public Guid PlayerId { get; set; }
    public DateTimeOffset HeldAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public DateTimeOffset? ReleasedAtUtc { get; set; }
    public byte[] Version { get; set; } = [];
}
