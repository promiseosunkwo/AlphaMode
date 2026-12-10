namespace AlphaMode.Domain.Entities;

public sealed class ChampionshipExclusion
{
    public Guid StageId { get; set; }
    public Guid RegistrationId { get; set; }
    public DateTime RecordedAtUtc { get; set; }
    public string Reason { get; set; } = string.Empty;
}
