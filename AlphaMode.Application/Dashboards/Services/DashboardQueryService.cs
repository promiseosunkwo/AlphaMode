using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Dashboards.DTOs;
using AlphaMode.Application.Dashboards.Interfaces;
using AlphaMode.Application.FootballRankings.Services;
using AlphaMode.Application.FootballRankings.Interfaces;
using AlphaMode.Domain.Identity;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using AlphaMode.Application.Tournaments.Services;
using System.Linq.Expressions;

namespace AlphaMode.Application.Dashboards.Services;

public sealed class DashboardQueryService : IDashboardQueryService
{
    private readonly IApplicationDbContext _context;
    private readonly IQualificationAdministrator? _actor;
    private readonly IRankingQueryService _rankings;

    public DashboardQueryService(IApplicationDbContext context, IRankingQueryService rankings, IQualificationAdministrator? actor = null)
    {
        _context = context;
        _actor = actor;
        _rankings = rankings;
    }

    public async Task<Result<UserDashboardDto>> GetUserDashboardAsync(string userId, CancellationToken cancellationToken = default)
    {
        var player = await _context.Players.AsNoTracking().Where(x => x.UserId == userId)
            .Select(x => new { x.Id, x.GamerTag, x.User.FirstName, x.User.LastName, x.User.AvatarUrl })
            .FirstOrDefaultAsync(cancellationToken);
        if (player is null) return Result<UserDashboardDto>.Failure("A player profile is required to view the dashboard.");

        var matches = PlayerMatches(player.Id);
        var completed = PlayedResults(matches);
        var played = await completed.CountAsync(cancellationToken);
        var wins = await completed.CountAsync(x => x.ChampionshipStageId == null ? x.WinnerId == player.Id :
            (x.PlayerOneId == player.Id ? x.Score!.PlayerOneScore > x.Score.PlayerTwoScore : x.Score!.PlayerTwoScore > x.Score.PlayerOneScore),
            cancellationToken);
        var draws = await completed.CountAsync(x => x.ChampionshipStageId == null
            ? !x.WinnerId.HasValue && (x.Score == null || x.Score.PlayerOneScore == x.Score.PlayerTwoScore)
            : x.Score!.PlayerOneScore == x.Score.PlayerTwoScore, cancellationToken);
        var upcoming = await FilterMatches(matches, MatchListFilter.Upcoming, includeLive: true)
            .OrderBy(x => x.ScheduledAt).ThenBy(x => x.Id).Take(3)
            .Select(MatchProjection).ToListAsync(cancellationToken);
        var primaryRanking = await _context.Rankings.AsNoTracking().Where(x => x.PlayerId == player.Id)
            .OrderByDescending(x => x.MatchesPlayed).ThenByDescending(x => x.EloRating).FirstOrDefaultAsync(cancellationToken);
        int? rank = primaryRanking is null ? null : await _context.Rankings.AsNoTracking()
            .CountAsync(x => x.GameId == primaryRanking.GameId && x.EloRating > primaryRanking.EloRating, cancellationToken) + 1;

        var tournaments = await LoadTournamentsAsync(player.Id, cancellationToken);
        var notifications = await _context.Notifications.AsNoTracking().Where(x => x.UserId == userId)
            .OrderByDescending(x => x.CreatedDate).Take(5)
            .Select(x => new UserNotificationDto { Id = x.Id, Title = x.Title, Message = x.Message, IsRead = x.IsRead, CreatedAt = x.CreatedDate })
            .ToListAsync(cancellationToken);

        return Result<UserDashboardDto>.Success(new UserDashboardDto
        {
            GamerTag = player.GamerTag, DisplayName = $"{player.FirstName} {player.LastName}".Trim(), AvatarUrl = player.AvatarUrl,
            MatchesPlayed = played, Wins = wins, Draws = draws, Losses = Math.Max(0, played - wins - draws),
            EloRating = primaryRanking?.EloRating ?? EloCalculator.InitialRating, Rank = rank,
            UpcomingMatches = upcoming,
            Tournaments = tournaments.Take(3).ToList(), Notifications = notifications
        });
    }

    public async Task<Result<PagedResult<UserMatchDto>>> GetUserMatchesAsync(string userId,
        MatchListFilter filter = MatchListFilter.All, int page = 1, int pageSize = MatchPaging.DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        var playerId = await FindPlayerIdAsync(userId, cancellationToken);
        if (!playerId.HasValue) return Result<PagedResult<UserMatchDto>>.Failure("A player profile could not be found.");

        var query = FilterMatches(PlayerMatches(playerId.Value), filter, includeLive: true)
            .OrderByDescending(x => x.Status == MatchStatus.Live)
            .ThenByDescending(x => x.ScheduledAt).ThenBy(x => x.Id);
        return Result<PagedResult<UserMatchDto>>.Success(
            await MatchPaging.ReadAsync(query.Select(MatchProjection), page, pageSize, cancellationToken));
    }

    public async Task<Result<IReadOnlyList<UserTournamentSummaryDto>>> GetUserTournamentsAsync(
        string userId, CancellationToken cancellationToken = default)
    {
        var playerId = await FindPlayerIdAsync(userId, cancellationToken);
        if (!playerId.HasValue) return Result<IReadOnlyList<UserTournamentSummaryDto>>.Failure("A player profile could not be found.");
        return Result<IReadOnlyList<UserTournamentSummaryDto>>.Success(await LoadTournamentsAsync(playerId.Value, cancellationToken));
    }

    public Task<PagedResult<UserMatchDto>> GetUserFixturePageAsync(string userId, Guid tournamentId,
        int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var authorizedPlayers = _context.TournamentRegistrations.AsNoTracking()
            .Where(x => x.TournamentId == tournamentId && x.Player.UserId == userId &&
                x.Status != TournamentRegistrationStatus.Withdrawn && x.Status != TournamentRegistrationStatus.Cancelled &&
                x.Status != TournamentRegistrationStatus.Disqualified)
            .Select(x => x.PlayerId);
        var query = _context.Matches.AsNoTracking().WithPublishedChampionship(_context).Where(x => x.TournamentId == tournamentId && x.Status != MatchStatus.Cancelled && (x.QualificationRoundId == null || x.QualificationRound!.PublishedAtUtc != null) &&
            ((x.PlayerOneId.HasValue && authorizedPlayers.Contains(x.PlayerOneId.Value)) ||
             (x.PlayerTwoId.HasValue && authorizedPlayers.Contains(x.PlayerTwoId.Value))) &&
            (x.ChampionshipStageId == null || x.Status == MatchStatus.Completed ||
                _context.TournamentStageParticipants.Any(p => p.StageId == x.ChampionshipStageId &&
                    p.Registration.Player.UserId == userId && p.Registration.Player.IsActive &&
                    p.Registration.Status == TournamentRegistrationStatus.CheckedIn &&
                    !_context.ChampionshipExclusions.Any(e => e.StageId == p.StageId && e.RegistrationId == p.RegistrationId))))
            .OrderBy(x => x.ChampionshipStageId != null).ThenBy(x => x.RoundNumber).ThenBy(x => x.ScheduledAt).ThenBy(x => x.Id);
        return MatchPaging.ReadAsync(query.Select(MatchProjection), page, pageSize, cancellationToken);
    }

    public async Task<PlayerProfileDto> GetPlayerProfileAsync(ApplicationUser user, CancellationToken cancellationToken = default)
    {
        var displayName = $"{user.FirstName} {user.LastName}".Trim();
        var player = await _context.Players.AsNoTracking().Where(x => x.UserId == user.Id)
            .Select(x => new { x.Id, x.GamerTag }).FirstOrDefaultAsync(cancellationToken);
        if (player is null) return new(displayName, user.GamerTag, user.Email, false, 0, 0, 0, []);

        var completed = PlayedResults(PlayerMatches(player.Id)).Where(x =>
            x.PlayerOneId.HasValue && x.PlayerTwoId.HasValue);
        var played = await completed.CountAsync(cancellationToken);
        var wins = await completed.CountAsync(x => x.ChampionshipStageId == null ? x.WinnerId == player.Id :
            (x.PlayerOneId == player.Id ? x.Score!.PlayerOneScore > x.Score.PlayerTwoScore : x.Score!.PlayerTwoScore > x.Score.PlayerOneScore),
            cancellationToken);
        var registrations = await ActiveRegistrations(player.Id)
            .Where(x => x.Status == TournamentRegistrationStatus.Registered || x.Status == TournamentRegistrationStatus.CheckedIn)
            .Select(x => x.TournamentId)
            .Distinct().CountAsync(cancellationToken);
        var ratings = await _rankings.GetProfileRatingsAsync(user.Id, cancellationToken);
        return new(displayName, string.IsNullOrWhiteSpace(player.GamerTag) ? user.GamerTag : player.GamerTag,
            user.Email, true, played, wins, registrations, ratings);
    }

    public async Task<Result<AdminDashboardDto>> GetAdminDashboardAsync(CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsAdministratorAsync())
            return Result<AdminDashboardDto>.Failure("Access denied.");

        var today = DateTime.UtcNow.Date;
        var tomorrow = today.AddDays(1);
        var live = await _context.Matches.AsNoTracking().WithPublishedChampionship(_context).Where(x => x.QualificationStageId == null && x.Status == MatchStatus.Live)
            .OrderBy(x => x.ScheduledAt).Take(5).Select(MatchProjection).ToListAsync(cancellationToken);
        var dto = new AdminDashboardDto
        {
            ActivePlayers = await _context.Players.CountAsync(x => x.IsActive, cancellationToken),
            ActiveTournaments = await _context.Tournaments.CountAsync(x => x.Status == TournamentStatus.Live, cancellationToken),
            DraftTournaments = await _context.Tournaments.CountAsync(x => x.Status == TournamentStatus.Draft, cancellationToken),
            MatchesToday = await _context.Matches.WithPublishedChampionship(_context).CountAsync(x => x.QualificationStageId == null && x.ScheduledAt >= today && x.ScheduledAt < tomorrow, cancellationToken),
            LiveMatches = live.Count, LiveMatchItems = live
        };
        return Result<AdminDashboardDto>.Success(dto);
    }

    public Task<PagedResult<UserMatchDto>> GetPublicTournamentMatchesAsync(MatchListFilter filter = MatchListFilter.All,
        int page = 1, int pageSize = MatchPaging.DefaultPageSize, CancellationToken cancellationToken = default)
    {
        var visible = _context.Matches.AsNoTracking().WithPublishedChampionship(_context).Where(x => x.TournamentId.HasValue && x.QualificationStageId == null &&
            x.Tournament!.Status != TournamentStatus.Draft && x.Tournament.Status != TournamentStatus.Cancelled);
        var filtered = FilterMatches(visible, filter, includeLive: false);
        var ordered = filter == MatchListFilter.Upcoming
            ? filtered.OrderBy(x => x.ScheduledAt).ThenBy(x => x.Id)
            : filtered.OrderByDescending(x => x.Status == MatchStatus.Live)
                .ThenByDescending(x => x.ScheduledAt).ThenBy(x => x.Id);
        return MatchPaging.ReadAsync(ordered.Select(MatchProjection), page, pageSize, cancellationToken);
    }

    public async Task<Result<PublicHomeStatsDto>> GetPublicHomeStatsAsync(CancellationToken cancellationToken = default)
    {
        // Each figure is computed from persisted records; draft/cancelled competitions are not advertised publicly.
        var stats = new PublicHomeStatsDto
        {
            ActivePlayers = await _context.Players.AsNoTracking().CountAsync(x => x.IsActive, cancellationToken),
            PublishedTournaments = await _context.Tournaments.AsNoTracking().CountAsync(
                x => x.Status != TournamentStatus.Draft && x.Status != TournamentStatus.Cancelled, cancellationToken),
            CompletedMatches = await PlayedResults(_context.Matches.AsNoTracking().WithPublishedChampionship(_context))
                .CountAsync(x => x.TournamentId.HasValue && x.QualificationStageId == null, cancellationToken),
            PrizesPaid = await _context.Payments.AsNoTracking()
                .Where(x => x.Type == PaymentType.PrizePayout && x.Status == PaymentStatus.Completed)
                .SumAsync(x => (decimal?)x.Amount, cancellationToken) ?? 0m
        };

        return Result<PublicHomeStatsDto>.Success(stats);
    }

    private Task<Guid?> FindPlayerIdAsync(string userId, CancellationToken cancellationToken) =>
        _context.Players.AsNoTracking().Where(x => x.UserId == userId)
            .Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken);

    private IQueryable<AlphaMode.Domain.Entities.Match> PlayerMatches(Guid playerId) =>
        _context.Matches.AsNoTracking().WithPublishedChampionship(_context).Where(x => x.QualificationStageId == null &&
            (x.PlayerOneId == playerId || x.PlayerTwoId == playerId) &&
            (x.ChampionshipStageId == null || x.Status == MatchStatus.Completed ||
                _context.TournamentStageParticipants.Any(p => p.StageId == x.ChampionshipStageId &&
                    p.Registration.PlayerId == playerId && p.Registration.Player.IsActive &&
                    p.Registration.Status == TournamentRegistrationStatus.CheckedIn &&
                    !_context.ChampionshipExclusions.Any(e => e.StageId == p.StageId && e.RegistrationId == p.RegistrationId))));

    private IQueryable<AlphaMode.Domain.Entities.Match> PlayedResults(IQueryable<AlphaMode.Domain.Entities.Match> matches) =>
        matches.Where(x => x.Status == MatchStatus.Completed &&
            !_context.LeagueQualificationPlayoffRounds.Any(p => p.TournamentId == x.TournamentId) &&
            (x.ChampionshipStageId == null || (x.ResultType == MatchResultType.Played && x.Score != null)));

    private static IQueryable<AlphaMode.Domain.Entities.Match> FilterMatches(
        IQueryable<AlphaMode.Domain.Entities.Match> query, MatchListFilter filter, bool includeLive) => filter switch
    {
        MatchListFilter.Upcoming => query.Where(x => x.Status == MatchStatus.Pending ||
            x.Status == MatchStatus.Scheduled || (includeLive && x.Status == MatchStatus.Live)),
        MatchListFilter.Completed => query.Where(x => x.Status == MatchStatus.Completed),
        MatchListFilter.LiveAndCompleted => query.Where(x => x.Status == MatchStatus.Live || x.Status == MatchStatus.Completed),
        _ => query
    };

    private IQueryable<AlphaMode.Domain.Entities.TournamentRegistration> ActiveRegistrations(Guid playerId) =>
        _context.TournamentRegistrations.AsNoTracking().Where(x => x.PlayerId == playerId &&
            x.Status != TournamentRegistrationStatus.Withdrawn && x.Status != TournamentRegistrationStatus.Cancelled &&
            x.Status != TournamentRegistrationStatus.Disqualified);

    private async Task<IReadOnlyList<UserTournamentSummaryDto>> LoadTournamentsAsync(Guid playerId, CancellationToken cancellationToken) =>
        await ActiveRegistrations(playerId).OrderBy(x => x.Tournament.StartDate).ThenBy(x => x.TournamentId)
            .Select(x => new UserTournamentSummaryDto { TournamentId = x.TournamentId, Name = x.Tournament.Name, GameName = x.Tournament.Game.Name, Format = x.Tournament.Format, Status = x.Tournament.Status, StartDate = x.Tournament.StartDate, PrizePool = x.Tournament.EntryFee * x.Tournament.Registrations.Count })
            .ToListAsync(cancellationToken);

    // Keeping this as an expression allows EF Core to translate the shared match projection to SQL.
    private static readonly Expression<Func<AlphaMode.Domain.Entities.Match, UserMatchDto>> MatchProjection = x => new()
    {
        Id = x.Id, TournamentId = x.TournamentId, CompetitionName = x.Tournament != null ? x.Tournament.Name : x.Type.ToString(),
        GameName = x.Game.Name, PlayerOneId = x.PlayerOneId, PlayerOneName = x.PlayerOne != null ? x.PlayerOne.GamerTag : "TBD", PlayerTwoId = x.PlayerTwoId, PlayerTwoName = x.PlayerTwo != null ? x.PlayerTwo.GamerTag : "TBD", WinnerId = x.WinnerId,
        RoundNumber = x.RoundNumber, MatchWeek = x.MatchWeek, ResultType = x.ResultType,
        IsChampionship = x.ChampionshipStageId != null, UnderReview = x.ChampionshipStageId != null && x.ChampionshipDispute != null,
        PlayerOnePenaltyScore = x.Score != null ? x.Score.PlayerOnePenaltyScore : null,
        PlayerTwoPenaltyScore = x.Score != null ? x.Score.PlayerTwoPenaltyScore : null,
        Status = x.Status, ScheduledAt = x.ScheduledAt, PlayerOneScore = x.Score != null ? x.Score.PlayerOneScore : null,
        PlayerTwoScore = x.Score != null ? x.Score.PlayerTwoScore : null, IsRanked = x.IsRanked
    };
}
