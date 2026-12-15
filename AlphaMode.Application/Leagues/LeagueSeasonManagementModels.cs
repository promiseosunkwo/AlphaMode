using AlphaMode.Application.Tournaments.DTOs;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Application.Leagues;

public sealed record LeagueTierSetup(Guid TournamentId, CreateTournamentRequest? NewTournament,
    int Capacity, LeagueAdmissionMode Mode, int DirectPlaces, int QualificationPlaces, DateTimeOffset LockAtUtc);
public sealed record LeagueSeasonSetup(Guid GameId, string Code, string Name, LeagueTierSetup TierOne, LeagueTierSetup TierTwo);
public sealed record LeagueSeasonListItem(Guid Id, Guid GameId, string Code, string Name, LeagueSeasonState State);
public sealed record LeagueRosterMember(Guid PlayerId, string GamerTag, LeagueMembershipState State, TournamentRegistrationStatus? Registration);
public sealed record LeagueRosterHold(Guid PlayerId, DateTimeOffset ExpiresAtUtc, DateTimeOffset? ReleasedAtUtc);
public sealed record LeagueTierRoster(Guid TierId, Guid TournamentId, string Tournament, int Ordinal, int Capacity,
    LeagueAdmissionMode Mode, int DirectPlaces, int QualificationPlaces, DateTimeOffset ScheduledLock,
    DateTimeOffset? LockedAt, int Revision, int? ReconciledRevision, bool Approved, bool HasFixtures,
    IReadOnlyList<LeagueRosterMember> Members, IReadOnlyList<LeagueRosterHold> Holds, IReadOnlyList<string> Blockers, int EligibleCount);
public sealed record LeagueSeasonDetails(LeagueSeasonListItem Season, IReadOnlyList<LeagueTierRoster> Tiers,
    string? CompletionBlock = null, bool CanComplete = false);
