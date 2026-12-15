namespace AlphaMode.Domain.Entities;

public sealed class PilotReceivingAccountFixture
{
    public Guid ReceivingBankAccountRevisionId { get; init; }
    public Guid FixtureId { get; init; }
    public string ProvisionedByAdminId { get; init; } = string.Empty;
    public DateTimeOffset ProvisionedAtUtc { get; init; }
}
