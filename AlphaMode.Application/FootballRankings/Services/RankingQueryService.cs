using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.FootballRankings.DTOs;
using AlphaMode.Application.FootballRankings.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.FootballRankings.Services;

public sealed class RankingQueryService : IRankingQueryService
{
    private readonly IApplicationDbContext _context;
    public RankingQueryService(IApplicationDbContext context) => _context = context;

    public async Task<Result<PagedResult<LeaderboardEntryDto>>> GetLeaderboardPageAsync(Guid gameId, int page, int size, CancellationToken cancellationToken = default)
    {
        if (gameId == Guid.Empty) return Result<PagedResult<LeaderboardEntryDto>>.Failure("Select a game.");
        var rows = _context.Rankings.AsNoTracking().Where(x => x.GameId == gameId)
            .OrderByDescending(x => x.EloRating).ThenByDescending(x => x.MatchesPlayed).ThenBy(x => x.Player.GamerTag)
            .ThenBy(x => x.PlayerId)
            .Select(x => new LeaderboardEntryDto
            {
                PlayerId = x.PlayerId, UserId = x.Player.UserId, GamerTag = x.Player.GamerTag,
                EloRating = x.EloRating, MatchesPlayed = x.MatchesPlayed, Wins = x.Wins, Draws = x.Draws, Losses = x.Losses
            });
        var result = await PortalPaging.ReadAsync(rows, page, size, cancellationToken);
        var position = result.FirstItemNumber;
        foreach (var entry in result.Items) entry.Position = position++;
        return Result<PagedResult<LeaderboardEntryDto>>.Success(result);
    }

    public async Task<Result<IReadOnlyList<LeaderboardEntryDto>>> GetLeaderboardAsync(Guid gameId, int take = 100, CancellationToken cancellationToken = default)
    {
        if (gameId == Guid.Empty) return Result<IReadOnlyList<LeaderboardEntryDto>>.Failure("Select a game.");
        take = Math.Clamp(take, 1, 200);
        var rows = await _context.Rankings.AsNoTracking().Where(x => x.GameId == gameId)
            .OrderByDescending(x => x.EloRating).ThenByDescending(x => x.MatchesPlayed).ThenBy(x => x.Player.GamerTag)
            .Take(take)
            .Select(x => new { x.PlayerId, x.Player.UserId, x.Player.GamerTag, x.EloRating, x.MatchesPlayed, x.Wins, x.Draws, x.Losses })
            .ToListAsync(cancellationToken);
        var result = rows.Select((x, index) => new LeaderboardEntryDto { Position = index + 1, PlayerId = x.PlayerId, UserId = x.UserId, GamerTag = x.GamerTag, EloRating = x.EloRating, MatchesPlayed = x.MatchesPlayed, Wins = x.Wins, Draws = x.Draws, Losses = x.Losses }).ToList();
        return Result<IReadOnlyList<LeaderboardEntryDto>>.Success(result);
    }

    public async Task<IReadOnlyList<ProfileRatingDto>> GetProfileRatingsAsync(string userId, CancellationToken cancellationToken = default) =>
        await _context.Rankings.AsNoTracking().Where(x => x.Player.UserId == userId)
            .OrderBy(x => x.Game.Name).ThenBy(x => x.GameId)
            .Select(x => new ProfileRatingDto(x.Game.Name, 1 + _context.Rankings.Count(other =>
                other.GameId == x.GameId && other.EloRating > x.EloRating), x.EloRating))
            .ToListAsync(cancellationToken);

    public async Task<Result<PlayerRatingSummaryDto?>> GetPlayerSummaryAsync(string userId, Guid gameId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId) || gameId == Guid.Empty) return Result<PlayerRatingSummaryDto?>.Success(null);
        var ranking = await _context.Rankings.AsNoTracking().Where(x => x.GameId == gameId && x.Player.UserId == userId)
            .Select(x => new { x.PlayerId, x.EloRating, x.MatchesPlayed, x.Wins, x.Draws, x.Losses }).FirstOrDefaultAsync(cancellationToken);
        if (ranking is null) return Result<PlayerRatingSummaryDto?>.Success(null);
        var position = await _context.Rankings.AsNoTracking().CountAsync(x => x.GameId == gameId && x.EloRating > ranking.EloRating, cancellationToken) + 1;
        var lastChange = await _context.FootballRatingHistories.AsNoTracking().Where(x => x.GameId == gameId && x.PlayerId == ranking.PlayerId)
            .OrderByDescending(x => x.ProcessingSequence).Select(x => (decimal?)x.RatingChange).FirstOrDefaultAsync(cancellationToken);
        return Result<PlayerRatingSummaryDto?>.Success(new PlayerRatingSummaryDto { Position = position, EloRating = ranking.EloRating, LastChange = lastChange, MatchesPlayed = ranking.MatchesPlayed, Wins = ranking.Wins, Draws = ranking.Draws, Losses = ranking.Losses });
    }
}

