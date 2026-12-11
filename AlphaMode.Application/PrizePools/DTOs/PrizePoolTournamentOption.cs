namespace AlphaMode.Application.PrizePools.DTOs;

public sealed record PrizePoolTournamentOption(Guid Id, string Name, Guid GameId, string GameName, bool HasPrizePool, bool IsAvailableForCreation);
