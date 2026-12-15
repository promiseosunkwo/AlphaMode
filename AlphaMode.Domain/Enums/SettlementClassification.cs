namespace AlphaMode.Domain.Enums;

public enum SettlementIntent : byte
{
    ExternalBank,
    PilotSimulation
}

public enum SettlementProvenance : byte
{
    HistoricalUnresolved,
    IndependentlyVerifiedBank,
    PilotSimulated
}
