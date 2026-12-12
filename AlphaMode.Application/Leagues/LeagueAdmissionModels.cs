using AlphaMode.Domain.Enums;

namespace AlphaMode.Application.Leagues;

public sealed record LeagueAdmissionContext(Guid TierId, LeagueAdmissionMode Mode, int AvailablePlaces,
    bool RequiresPayment, string? BlockedReason);
public sealed record LeagueAdmissionPlayer(Guid Id, string GamerTag, string AccountName);
public sealed record LeagueAdmissionRow(Guid PlayerId, string? GamerTag, string? Error, bool RequiresPayment);
public sealed record LeagueAdmissionPreview(int AvailablePlaces, IReadOnlyList<LeagueAdmissionRow> Players, string? BatchError)
{
    public bool CanAdmit => BatchError is null && Players.Count > 0 && Players.All(x => x.Error is null);
}
public sealed record LeagueAdmissionOutcome(LeagueAdmissionPreview Preview, int Registered, int AwaitingPayment);
