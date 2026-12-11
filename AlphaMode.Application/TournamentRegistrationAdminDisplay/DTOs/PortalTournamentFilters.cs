using AlphaMode.Domain.Enums;

namespace AlphaMode.Application.TournamentRegistrationAdminDisplay.DTOs;

public sealed record AvailableTournamentFilter(string? Search, Guid? GameId, TournamentStatus? Status, TournamentFormat? Format);

public enum MyTournamentFilter { All, Upcoming, PaymentPending, CheckedIn, Completed }
