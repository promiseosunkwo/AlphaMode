using AlphaMode.Domain.Common;

namespace AlphaMode.Domain.Entities;

public sealed class LeagueQualificationVacancyRecovery : BaseEntity
{
    public Guid OperationId { get; set; }
    public Guid ReservationId { get; set; }
    public Guid ReviewedRunId { get; set; }
    public Guid? SupersededDisputeId { get; set; }
    public string AdministratorId { get; set; } = "";
    public string Reason { get; set; } = "";
    public string SourceFingerprint { get; set; } = "";
    public DateTimeOffset RecordedAtUtc { get; set; }
}
