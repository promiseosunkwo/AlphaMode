using AlphaMode.Domain.Common;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Domain.Entities;

public sealed class TournamentStage : AuditableEntity
{
    public const int DefaultFinalistCount = 32;

    public Guid TournamentId { get; set; }
    public Tournament Tournament { get; set; } = null!;
    public int Ordinal { get; set; }
    public TournamentStageKind Kind { get; set; }
    public TournamentFormat Format { get; set; }
    public int? RequiredEntrants { get; set; }
    public DateTime? RosterLockedAtUtc { get; set; }
    public DateTime? QualificationFinalizedAtUtc { get; set; }
    public int? QualificationShortfall { get; set; }
    public DateTime? ChampionshipDrawPreparedAtUtc { get; set; }
    public int? ChampionshipDrawVersion { get; set; }
    public DateTime? ChampionConfirmedAtUtc { get; set; }
    public Guid? ChampionRegistrationId { get; set; }
    public ICollection<TournamentStageParticipant> Participants { get; set; } = new List<TournamentStageParticipant>();
}
