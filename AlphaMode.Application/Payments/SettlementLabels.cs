using AlphaMode.Domain.Enums;

namespace AlphaMode.Application.Payments;

public static class SettlementLabels
{
    public static string Text(SettlementProvenance value) => value switch
    {
        SettlementProvenance.IndependentlyVerifiedBank => "Independently verified bank",
        SettlementProvenance.PilotSimulated => "Simulated — no funds moved",
        _ => "Historical provenance unresolved"
    };
}
