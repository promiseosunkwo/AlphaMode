using AlphaMode.Application.Leagues;
using AlphaMode.Application.Leagues.Interfaces;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.PlayerTournamentRegistrations.DTOs;
using AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;
using AlphaMode.Application.TournamentRegistration.DTOs;
using AlphaMode.Application.TournamentRegistration.Requests;
using AlphaMode.Application.TournamentRegistrationAdminDisplay.DTOs;
using AlphaMode.Application.TournamentRegistrations.DTOs;
using AlphaMode.Application.TournamentRegistrations.Interfaces;
using AlphaMode.Application.TournamentRegistrations.Requests;
using AlphaMode.Components.Pages.UserPages;
using AlphaMode.Domain.Enums;
using AlphaMode.Application.Tournaments.Services;
using Microsoft.EntityFrameworkCore;
using RegistrationEntity = AlphaMode.Domain.Entities.TournamentRegistration; 

namespace AlphaMode.Application.TournamentRegistrations.Services;

public class TournamentRegistrationsService : ITournamentRegistrationService
{
    private const int DefaultPageSize = 25;
    private const int MaximumPageSize = 100;

    private const int CheckInWindowMinutes = 30;

    private readonly IApplicationDbContext _context;
    private readonly ITournamentPlayerRegistrationService _playerRegistrationService;

    private readonly QualificationRosterService _rosters;
    private readonly QualificationOptions _qualification;
    private readonly IQualificationAdministrator? _actor;
    private readonly ILeagueTransaction? _leagueTransaction;
    private readonly TimeProvider _clock;

    public TournamentRegistrationsService(IApplicationDbContext context, ITournamentPlayerRegistrationService playerRegistrationService,
        QualificationRosterService rosters, QualificationOptions qualification, IQualificationAdministrator? actor = null, ILeagueTransaction? leagueTransaction = null, TimeProvider? clock = null)
    {
        _context = context;
        _playerRegistrationService = playerRegistrationService;
        _rosters = rosters;
        _qualification = qualification;
        _actor = actor;
        _leagueTransaction = leagueTransaction;
        _clock = clock ?? TimeProvider.System;
    }


    // =====================================================
    // PAGED REGISTRATIONS
    // =====================================================

    public async Task<Result<PagedResult<TournamentRegistrationDto>>>GetPagedAsync(
            int page = 1,
            int pageSize = DefaultPageSize,
            string? search = null,
            Guid? tournamentId = null,
            TournamentRegistrationStatus? status = null,
            CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsAdministratorAsync()) return Result<PagedResult<TournamentRegistrationDto>>.Failure("Access denied.");

        page = Math.Max(page, 1);

        pageSize = pageSize <= 0
            ? DefaultPageSize
            : Math.Min(pageSize, MaximumPageSize);


        var query = _context.TournamentRegistrations
            .AsNoTracking()
            .AsQueryable();


        if (tournamentId.HasValue)
        {
            query = query.Where(x =>
                x.TournamentId == tournamentId.Value);
        }


        if (status.HasValue)
        {
            query = query.Where(x =>
                x.Status == status.Value);
        }


        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();

            query = query.Where(x =>
                x.Player.GamerTag.Contains(term) ||
                x.Player.User.FirstName.Contains(term) ||
                x.Player.User.LastName.Contains(term) ||
                (x.Player.User.Email != null &&
                 x.Player.User.Email.Contains(term)) ||
                x.Tournament.Name.Contains(term) ||
                x.Tournament.Game.Name.Contains(term));
        }


        var totalCount = await query.CountAsync(
            cancellationToken);


        var totalPages = totalCount == 0
            ? 0
            : (int)Math.Ceiling(
                totalCount / (double)pageSize);


        if (totalPages > 0 &&
            page > totalPages)
        {
            page = totalPages;
        }


        var items = await query
            .OrderByDescending(x => x.CreatedDate)
            .ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x =>
                new TournamentRegistrationDto
                {
                    Id = x.Id,

                    TournamentId = x.TournamentId,

                    TournamentName = x.Tournament.Name,

                    TournamentSlug = x.Tournament.Slug,

                    GameName = x.Tournament.Game.Name,

                    PlayerId = x.PlayerId,

                    GamerTag = x.Player.GamerTag,

                    PlayerName = (x.Player.User.FirstName + " " + x.Player.User.LastName).Trim(),

                    Email = x.Player.User.Email ?? string.Empty,

                    AvatarUrl = x.Player.User.AvatarUrl,

                    RankingPoints = x.Player.RankingPoints,

                    PlayerIsActive = x.Player.IsActive,

                    Status = x.Status,

                    RegisteredAt = x.CreatedDate,

                    CheckedInAt = x.CheckedInAt,

                    DisqualifiedAt = x.DisqualifiedAt,

                    DisqualificationReason = x.DisqualificationReason,

                    EntryFee = x.Tournament.EntryFee,

                    TournamentStartDate = x.Tournament.StartDate
                })
            .ToListAsync(cancellationToken);


        return Result<PagedResult<TournamentRegistrationDto>>
            .Success(
                PagedResult<TournamentRegistrationDto>
                    .Create(
                        items,
                        page,
                        pageSize,
                        totalCount));
    }


    // =====================================================
    // DETAILS
    // =====================================================

    public async Task<Result<TournamentRegistrationDetailsDto>>
        GetByIdAsync(
            Guid id,
            CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsAdministratorAsync()) return Result<TournamentRegistrationDetailsDto>.Failure("Access denied.");

        var registration =
            await _context.TournamentRegistrations
                .AsNoTracking()
                .Where(x => x.Id == id)
                .Select(x =>
                    new TournamentRegistrationDetailsDto
                    {
                        Id = x.Id,

                        TournamentId =
                            x.TournamentId,

                        TournamentName =
                            x.Tournament.Name,

                        TournamentSlug =
                            x.Tournament.Slug,

                        GameName =
                            x.Tournament.Game.Name,

                        TournamentStartDate =
                            x.Tournament.StartDate,

                        TournamentEndDate =
                            x.Tournament.EndDate,

                        EntryFee =
                            x.Tournament.EntryFee,

                        PlayerId =
                            x.PlayerId,

                        GamerTag =
                            x.Player.GamerTag,

                        FirstName =
                            x.Player.User.FirstName,

                        LastName =
                            x.Player.User.LastName,

                        Email =
                            x.Player.User.Email
                            ?? string.Empty,

                        AvatarUrl =
                            x.Player.User.AvatarUrl,

                        RankingPoints =
                            x.Player.RankingPoints,

                        PlayerIsActive =
                            x.Player.IsActive,

                        Status =
                            x.Status,

                        RegisteredAt =
                            x.CreatedDate,

                        CheckedInAt =
                            x.CheckedInAt,

                        DisqualifiedAt =
                            x.DisqualifiedAt,

                        DisqualificationReason =
                            x.DisqualificationReason
                    })
                .FirstOrDefaultAsync(
                    cancellationToken);


        if (registration is null)
        {
            return Result<TournamentRegistrationDetailsDto>
                .Failure(
                    "Tournament registration was not found.");
        }


        return Result<TournamentRegistrationDetailsDto>
            .Success(registration);
    }


    // =====================================================
    // TOURNAMENT FILTER OPTIONS
    // =====================================================

    public async Task<Result<IReadOnlyList<TournamentRegistrationTournamentDto>>>
        GetTournamentOptionsAsync(
            CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsAdministratorAsync()) return Result<IReadOnlyList<TournamentRegistrationTournamentDto>>.Failure("Access denied.");

        var tournaments =
            await _context.Tournaments
                .AsNoTracking()
                .OrderByDescending(x => x.StartDate)
                .Select(x =>
                    new TournamentRegistrationTournamentDto
                    {
                        Id = x.Id,

                        Name = x.Name,

                        GameName =
                            x.Game.Name
                    })
                .ToListAsync(
                    cancellationToken);


        return Result<
            IReadOnlyList<TournamentRegistrationTournamentDto>>
            .Success(tournaments);
    }


    // =====================================================
    // MARK REGISTERED
    // =====================================================

    public async Task<Result> MarkRegisteredAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsAdministratorAsync()) return Result.Failure("Access denied.");

        var leagueResult = await LeagueRegistrationMutation.TryChangeAsync(_context, _leagueTransaction, id, QualifyingRegistrationAction.Confirm, null, await _actor!.GetAdministratorIdAsync(), null, _clock, cancellationToken);
        if (leagueResult is not null) return leagueResult;
        var stagedResult = await _rosters.TryChangeAsync(id, QualifyingRegistrationAction.Confirm, null, null, cancellationToken);
        if (stagedResult is not null) return stagedResult;

        var registration = await FindRegistrationAsync(id, cancellationToken);


        if (registration is null)
        {
            return Result.Failure(
                "Tournament registration was not found.");
        }


        if (!registration.Player.IsActive)
        {
            return Result.Failure(
                "This player is currently suspended and cannot be registered.");
        }


        if (registration.Status != TournamentRegistrationStatus.PendingPayment)
        {
            return Result.Failure("Only registrations awaiting payment can be marked as registered.");
        }


        registration.Status = TournamentRegistrationStatus.Registered;


        await _context.SaveChangesAsync(cancellationToken);


        return Result.Success("Player registration confirmed.");
    }


    // =====================================================
    // CHECK IN
    // =====================================================

    public async Task<Result> CheckInAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsAdministratorAsync()) return Result.Failure("Access denied.");

        var leagueResult = await LeagueRegistrationMutation.TryChangeAsync(_context, _leagueTransaction, id, QualifyingRegistrationAction.CheckIn, null, await _actor!.GetAdministratorIdAsync(), null, _clock, cancellationToken);
        if (leagueResult is not null) return leagueResult;
        var stagedResult = await _rosters.TryChangeAsync(id, QualifyingRegistrationAction.CheckIn, null, null, cancellationToken);
        if (stagedResult is not null) return stagedResult;

        var registration =
            await FindRegistrationAsync(
                id,
                cancellationToken);


        if (registration is null)
        {
            return Result.Failure(
                "Tournament registration was not found.");
        }


        if (!registration.Player.IsActive)
        {
            return Result.Failure(
                "Suspended players cannot check in.");
        }


        if (registration.Status !=
            TournamentRegistrationStatus.Registered)
        {
            return Result.Failure(
                "Only registered players can check in.");
        }


        registration.Status =
            TournamentRegistrationStatus.CheckedIn;

        registration.CheckedInAt =
            DateTime.UtcNow;


        await _context.SaveChangesAsync(
            cancellationToken);


        return Result.Success(
            "Player checked in successfully.");
    }


    // =====================================================
    // WITHDRAW
    // =====================================================

    public async Task<Result> WithdrawAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsAdministratorAsync()) return Result.Failure("Access denied.");

        var leagueResult = await LeagueRegistrationMutation.TryChangeAsync(_context, _leagueTransaction, id, QualifyingRegistrationAction.Withdraw, null, await _actor!.GetAdministratorIdAsync(), null, _clock, cancellationToken);
        if (leagueResult is not null) return leagueResult;
        var stagedResult = await _rosters.TryChangeAsync(id, QualifyingRegistrationAction.Withdraw, null, null, cancellationToken);
        if (stagedResult is not null) return stagedResult;

        var registration =
            await _context.TournamentRegistrations
                .FirstOrDefaultAsync(
                    x => x.Id == id,
                    cancellationToken);


        if (registration is null)
        {
            return Result.Failure(
                "Tournament registration was not found.");
        }


        if (IsTerminal(registration.Status))
        {
            return Result.Failure(
                "This registration can no longer be withdrawn.");
        }


        registration.Status =
            TournamentRegistrationStatus.Withdrawn;


        await _context.SaveChangesAsync(
            cancellationToken);


        return Result.Success(
            "Player withdrawn from the tournament.");
    }


    // =====================================================
    // CANCEL
    // =====================================================

    public async Task<Result> CancelAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsAdministratorAsync()) return Result.Failure("Access denied.");

        var leagueResult = await LeagueRegistrationMutation.TryChangeAsync(_context, _leagueTransaction, id, QualifyingRegistrationAction.Cancel, null, await _actor!.GetAdministratorIdAsync(), null, _clock, cancellationToken);
        if (leagueResult is not null) return leagueResult;
        var stagedResult = await _rosters.TryChangeAsync(id, QualifyingRegistrationAction.Cancel, null, null, cancellationToken);
        if (stagedResult is not null) return stagedResult;

        var registration =
            await _context.TournamentRegistrations
                .FirstOrDefaultAsync(
                    x => x.Id == id,
                    cancellationToken);


        if (registration is null)
        {
            return Result.Failure("Tournament registration was not found.");
        }


        if (IsTerminal(registration.Status))
        {
            return Result.Failure("This registration is already closed.");
        }


        registration.Status = TournamentRegistrationStatus.Cancelled;


        await _context.SaveChangesAsync(cancellationToken);


        return Result.Success("Tournament registration cancelled.");
    }


    // =====================================================
    // DISQUALIFY
    // =====================================================

    public async Task<Result> DisqualifyAsync(
        DisqualifyRegistrationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsAdministratorAsync()) return Result.Failure("Access denied.");

        var leagueResult = await LeagueRegistrationMutation.TryChangeAsync(_context, _leagueTransaction, request.RegistrationId, QualifyingRegistrationAction.Disqualify, null, await _actor!.GetAdministratorIdAsync(), request.Reason, _clock, cancellationToken);
        if (leagueResult is not null) return leagueResult;
        var stagedResult = await _rosters.TryChangeAsync(request.RegistrationId, QualifyingRegistrationAction.Disqualify, null, request.Reason, cancellationToken);
        if (stagedResult is not null) return stagedResult;

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return Result.Failure(
                "A disqualification reason is required.");
        }


        var reason = request.Reason.Trim();


        if (reason.Length < 5)
        {
            return Result.Failure(
                "Please provide a meaningful disqualification reason.");
        }


        if (reason.Length > 500)
        {
            return Result.Failure(
                "The disqualification reason cannot exceed 500 characters.");
        }


        var registration =
            await _context.TournamentRegistrations
                .FirstOrDefaultAsync(
                    x => x.Id == request.RegistrationId,
                    cancellationToken);


        if (registration is null)
        {
            return Result.Failure(
                "Tournament registration was not found.");
        }


        if (IsTerminal(registration.Status))
        {
            return Result.Failure(
                "This registration is already closed.");
        }


        registration.Status = TournamentRegistrationStatus.Disqualified;

        registration.DisqualifiedAt = DateTime.UtcNow;

        registration.DisqualificationReason = reason;


        await _context.SaveChangesAsync(cancellationToken);


        return Result.Success("Player disqualified from the tournament.");
    }


    public async Task<Result<PagedResult<UserTournamentDto>>> GetAvailablePageAsync(
        string userId, int page, int pageSize, AvailableTournamentFilter filter, CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsUserAsync(userId)) return Result<PagedResult<UserTournamentDto>>.Failure("Access denied.");
        var playerId = await _context.Players.AsNoTracking().Where(x => x.UserId == userId)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(cancellationToken);
        if (!playerId.HasValue) return Result<PagedResult<UserTournamentDto>>.Failure("Player profile was not found.");

        var query = AvailableTournaments(DateTime.UtcNow);
        var term = filter.Search?.Trim() ?? string.Empty;
        term = term[..Math.Min(term.Length, 150)].ToUpperInvariant();
        if (term.Length > 0) query = query.Where(x => x.Name.ToUpper().Contains(term));
        if (filter.GameId.HasValue) query = query.Where(x => x.GameId == filter.GameId);
        if (filter.Status.HasValue) query = query.Where(x => x.Status == filter.Status);
        if (filter.Format.HasValue) query = query.Where(x => x.Format == filter.Format);
        var rows = ProjectAvailable(query.OrderBy(x => x.StartDate).ThenBy(x => x.Id), playerId.Value);
        return Result<PagedResult<UserTournamentDto>>.Success(await PortalPaging.ReadAsync(rows, page, pageSize, cancellationToken));
    }

    public async Task<Result<IReadOnlyList<AdminLookupOption>>> GetAvailableGameOptionsAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsUserAsync(userId)) return Result<IReadOnlyList<AdminLookupOption>>.Failure("Access denied.");
        var options = await AvailableTournaments(DateTime.UtcNow).Select(x => new { x.GameId, x.Game.Name })
            .Distinct().OrderBy(x => x.Name).ThenBy(x => x.GameId)
            .Select(x => new AdminLookupOption(x.GameId, x.Name)).ToListAsync(cancellationToken);
        return Result<IReadOnlyList<AdminLookupOption>>.Success(options);
    }

    public async Task<Result<PagedResult<MyTournamentDto>>> GetMyTournamentPageAsync(
        string userId, int page, int pageSize, MyTournamentFilter filter, CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsUserAsync(userId)) return Result<PagedResult<MyTournamentDto>>.Failure("Access denied.");
        if (!await _context.Players.AsNoTracking().AnyAsync(x => x.UserId == userId, cancellationToken))
            return Result<PagedResult<MyTournamentDto>>.Failure("Player profile was not found.");

        var now = DateTime.UtcNow;
        var query = _context.TournamentRegistrations.AsNoTracking().Where(x => x.Player.UserId == userId);
        query = filter switch
        {
            MyTournamentFilter.Upcoming => query.Where(x => x.Tournament.StartDate > now &&
                x.Status != TournamentRegistrationStatus.Cancelled && x.Status != TournamentRegistrationStatus.Withdrawn &&
                x.Status != TournamentRegistrationStatus.Disqualified),
            MyTournamentFilter.PaymentPending => query.Where(x => x.Status == TournamentRegistrationStatus.PendingPayment),
            MyTournamentFilter.CheckedIn => query.Where(x => x.Status == TournamentRegistrationStatus.CheckedIn),
            MyTournamentFilter.Completed => query.Where(x => x.Tournament.EndDate <= now),
            _ => query
        };
        var rows = ProjectMyTournaments(query.OrderBy(x => x.Tournament.StartDate).ThenBy(x => x.Id));
        return Result<PagedResult<MyTournamentDto>>.Success(await PortalPaging.ReadAsync(rows, page, pageSize, cancellationToken));
    }

    private IQueryable<AlphaMode.Domain.Entities.Tournament> AvailableTournaments(DateTime now) =>
        _context.Tournaments.AsNoTracking().Where(x => (_qualification.Enabled || x.EntryMode == TournamentEntryMode.DirectEntry) &&
            x.EndDate > now && x.Status != TournamentStatus.Draft && x.Status != TournamentStatus.Completed &&
            x.Status != TournamentStatus.Cancelled);

    private IQueryable<UserTournamentDto> ProjectAvailable(IQueryable<AlphaMode.Domain.Entities.Tournament> query, Guid playerId) =>
        query.Select(x => new UserTournamentDto
            {
                HasManualPaymentSettings = x.EntryFee > 0 && _context.TournamentManualPaymentSettings.Any(s => s.TournamentId == x.Id),
                Id = x.Id,

                Name = x.Name,

                Slug = x.Slug,

                Description = x.Description,

                GameId = x.GameId,

                Game = x.Game.Name,

                ImageUrl = x.ImageUrl,

                Format = x.Format,

                Status = x.Status,

                StartsAt = x.StartDate,

                EndsAt = x.EndDate,

                RegistrationOpenDate =
                    x.RegistrationOpenDate,

                RegistrationDeadline =
                    x.RegistrationDeadline,

                EntryFee =
                    x.EntryFee,

                Capacity =
                    x.MaxPlayers,
                EntryMode = x.EntryMode,

                RegisteredPlayers =
                    x.Registrations.Count(r =>
                        r.Status ==
                            TournamentRegistrationStatus.Registered ||
                        r.Status ==
                            TournamentRegistrationStatus.CheckedIn),

                RegistrationId =
                    x.Registrations
                        .Where(r =>
                            r.PlayerId == playerId)
                        .Select(r => (Guid?)r.Id)
                        .FirstOrDefault(),

                RegistrationStatus =
                    x.Registrations
                        .Where(r =>
                            r.PlayerId == playerId)
                        .Select(r =>
                            (TournamentRegistrationStatus?)r.Status)
                        .FirstOrDefault(),

                PendingPaymentId =
                    x.Registrations
                        .Where(r =>
                            r.PlayerId == playerId)
                        .SelectMany(r => r.Payments)
                        .Where(p =>
                            p.Status == PaymentStatus.Pending &&
                            p.Type == PaymentType.TournamentEntry)
                        .Select(p => (Guid?)p.Id)
                        .FirstOrDefault(),

                PrizePool =
                    _context.PrizePools
                        .Where(p =>
                            p.TournamentId == x.Id)
                        .Select(p =>
                            (decimal?)p.TotalPrize)
                        .FirstOrDefault() ?? 0,

                Currency =
                    _context.PrizePools
                        .Where(p =>
                            p.TournamentId == x.Id)
                        .Select(p => p.Currency)
                        .FirstOrDefault() ?? "NGN"
            });

    private IQueryable<MyTournamentDto> ProjectMyTournaments(IQueryable<RegistrationEntity> query) =>
        query.Select(x => new MyTournamentDto
                {
                    RegistrationId = x.Id,

                    TournamentId = x.TournamentId,

                    TournamentName = x.Tournament.Name,

                    TournamentSlug = x.Tournament.Slug,

                    Description = x.Tournament.Description,

                    GameId = x.Tournament.GameId,

                    GameName = x.Tournament.Game.Name,

                    ImageUrl = x.Tournament.ImageUrl,

                    Format = x.Tournament.Format,

                    TournamentStatus = x.Tournament.Status,

                    RegistrationStatus = x.Status,

                    StartDate = x.Tournament.StartDate,

                    EndDate = x.Tournament.EndDate,

                    RegisteredAt = x.CreatedDate,

                    CheckedInAt = x.CheckedInAt,

                    EntryFee = x.Tournament.EntryFee,

                    MaxPlayers = x.Tournament.MaxPlayers,
                    EntryMode = x.Tournament.EntryMode,
                    CheckInOpensUtc = x.Tournament.CheckInOpensUtc,
                    CheckInClosesUtc = x.Tournament.CheckInClosesUtc,
                    QualificationEnabled = _qualification.Enabled,

                    RegisteredPlayers = x.Tournament.Registrations.Count(r => r.Status == TournamentRegistrationStatus.Registered || r.Status == TournamentRegistrationStatus.CheckedIn),

                    PrizePool = _context.PrizePools
                            .Where(p =>
                                p.TournamentId ==
                                x.TournamentId)
                            .Select(p =>
                                (decimal?)p.TotalPrize)
                            .FirstOrDefault() ?? 0,

                    Currency = _context.PrizePools
                            .Where(p =>
                                p.TournamentId ==
                                x.TournamentId)
                            .Select(p =>
                                p.Currency)
                            .FirstOrDefault() ?? "NGN",

                    PendingPaymentId = x.Payments
                            .Where(p =>
                                p.Status ==
                                    PaymentStatus.Pending &&
                                p.Type ==
                                    PaymentType.TournamentEntry)
                            .OrderByDescending(p =>
                                p.CreatedDate)
                            .Select(p =>
                                (Guid?)p.Id)
                            .FirstOrDefault()
                });

    public async Task<Result<IReadOnlyList<UserTournamentDto>>>GetAvailableForUserAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsUserAsync(userId) && !await _actor.IsAdministratorAsync()) return Result<IReadOnlyList<UserTournamentDto>>.Failure("Access denied.");

        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<IReadOnlyList<UserTournamentDto>>
                .Failure("User account could not be identified.");
        }

        var player = await _context.Players
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.UserId == userId,
                cancellationToken);

        if (player is null)
        {
            return Result<IReadOnlyList<UserTournamentDto>>
                .Failure("Player profile was not found.");
        }

        var tournaments = await ProjectAvailable(AvailableTournaments(DateTime.UtcNow)
                .OrderBy(x => x.StartDate).ThenBy(x => x.Id), player.Id)
            .ToListAsync(cancellationToken);

        return Result<IReadOnlyList<UserTournamentDto>>
            .Success(tournaments);
    }

    public async Task<Result<TournamentRegistrationResultDto>>RegisterForTournamentAsync(RegisterForTournamentRequest request, CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsUserAsync(request.UserId) && !await _actor.IsAdministratorAsync()) return Result<TournamentRegistrationResultDto>.Failure("Access denied.");

        if (string.IsNullOrWhiteSpace(request.UserId))
        {
            return Result<TournamentRegistrationResultDto>.Failure(
                "User account could not be identified.");
        }

        if (request.TournamentId == Guid.Empty)
        {
            return Result<TournamentRegistrationResultDto>.Failure(
                "Tournament is required.");
        }

        var player = await _context.Players
            .AsNoTracking()
            .FirstOrDefaultAsync(
                p => p.UserId == request.UserId,
                cancellationToken);

        if (player is null)
        {
            return Result<TournamentRegistrationResultDto>.Failure(
                "Player profile was not found.");
        }

        if (!player.IsActive)
        {
            return Result<TournamentRegistrationResultDto>.Failure(
                "Your player account is currently unable to enter tournaments.");
        }

        var result = await _playerRegistrationService.RegisterAsync(
            new RegisterPlayerForTournamentRequest
            {
                TournamentId = request.TournamentId,
                PlayerId = player.Id
            },
            cancellationToken);

        if (!result.Succeeded || result.Value is null)
        {
            return Result<TournamentRegistrationResultDto>.Failure(
                result.Error ?? "Unable to register for this tournament.");
        }

            return Result<TournamentRegistrationResultDto>.Success(
             new TournamentRegistrationResultDto
             {
                 RegistrationId = result.Value.Id,
                 TournamentId = result.Value.TournamentId,
                 Status = result.Value.Status,
                 PaymentId = null,
                 PaymentRequired = false,
                 AmountDue = 0,
                 Currency = "NGN"
             },
             result.Message ?? "You have successfully registered for the tournament.");
    }


    public async Task<Result<IReadOnlyList<MyTournamentDto>>>GetMyTournamentsAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsUserAsync(userId) && !await _actor.IsAdministratorAsync()) return Result<IReadOnlyList<MyTournamentDto>>.Failure("Access denied.");

        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<IReadOnlyList<MyTournamentDto>>
                .Failure("User account could not be identified.");
        }

        var playerExists = await _context.Players
                .AsNoTracking()
                .AnyAsync(
                    x => x.UserId == userId,
                    cancellationToken);

        if (!playerExists)
        {
            return Result<IReadOnlyList<MyTournamentDto>>
                .Failure("Player profile was not found.");
        }

        var registrations = await ProjectMyTournaments(_context.TournamentRegistrations.AsNoTracking()
                .Where(x => x.Player.UserId == userId).OrderBy(x => x.Tournament.StartDate).ThenBy(x => x.Id))
                .ToListAsync(cancellationToken);

        return Result<IReadOnlyList<MyTournamentDto>>
            .Success(registrations);
    }


    public async Task<Result<MyTournamentDto>>GetMyTournamentAsync(
        Guid tournamentId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsUserAsync(userId) && !await _actor.IsAdministratorAsync()) return Result<MyTournamentDto>.Failure("Access denied.");

        if (tournamentId == Guid.Empty)
        {
            return Result<MyTournamentDto>
                .Failure("Tournament is required.");
        }

        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<MyTournamentDto>
                .Failure("User account could not be identified.");
        }

        var tournament =
            await _context.TournamentRegistrations
                .AsNoTracking()
                .Where(x =>
                    x.TournamentId == tournamentId &&
                    x.Player.UserId == userId)
                .Select(x => new MyTournamentDto
                {
                    RegistrationId = x.Id,

                    TournamentId = x.TournamentId,

                    TournamentName = x.Tournament.Name,

                    TournamentSlug = x.Tournament.Slug,

                    Description = x.Tournament.Description,

                    GameId = x.Tournament.GameId,

                    GameName = x.Tournament.Game.Name,

                    ImageUrl = x.Tournament.ImageUrl,

                    Format = x.Tournament.Format,

                    TournamentStatus = x.Tournament.Status,

                    RegistrationStatus = x.Status,

                    StartDate = x.Tournament.StartDate,

                    EndDate = x.Tournament.EndDate,

                    RegisteredAt = x.CreatedDate,

                    CheckedInAt = x.CheckedInAt,

                    EntryFee = x.Tournament.EntryFee,

                    MaxPlayers = x.Tournament.MaxPlayers,
                    EntryMode = x.Tournament.EntryMode,
                    CheckInOpensUtc = x.Tournament.CheckInOpensUtc,
                    CheckInClosesUtc = x.Tournament.CheckInClosesUtc,
                    QualificationEnabled = _qualification.Enabled,

                    RegisteredPlayers = x.Tournament.Registrations.Count(r => r.Status == TournamentRegistrationStatus.Registered || r.Status == TournamentRegistrationStatus.CheckedIn),

                    PrizePool = _context.PrizePools.Where(p => p.TournamentId == x.TournamentId).Select(p => (decimal?)p.TotalPrize).FirstOrDefault() ?? 0,

                    Currency = _context.PrizePools.Where(p => p.TournamentId == x.TournamentId).Select(p => p.Currency).FirstOrDefault() ?? "NGN",

                    PendingPaymentId = x.Payments.Where(p => p.Status == PaymentStatus.Pending && p.Type == PaymentType.TournamentEntry)
                            .OrderByDescending(p => p.CreatedDate)
                            .Select(p => (Guid?)p.Id)
                            .FirstOrDefault()
                })
                .FirstOrDefaultAsync(
                    cancellationToken);

        if (tournament is null)
        {
            return Result<MyTournamentDto>.Failure("Tournament registration was not found.");
        }

        return Result<MyTournamentDto>.Success(tournament);
    }


    public async Task<Result> PlayerCheckInAsync(Guid registrationId, string userId, CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsUserAsync(userId) && !await _actor.IsAdministratorAsync()) return Result.Failure("Access denied.");

        if (string.IsNullOrWhiteSpace(userId)) return Result.Failure("User account could not be identified.");
        var leagueResult = await LeagueRegistrationMutation.TryChangeAsync(_context, _leagueTransaction, registrationId, QualifyingRegistrationAction.CheckIn, userId, userId, null, _clock, cancellationToken);
        if (leagueResult is not null) return leagueResult;
        var stagedResult = await _rosters.TryChangeAsync(registrationId, QualifyingRegistrationAction.CheckIn, userId, null, cancellationToken);
        if (stagedResult is not null) return stagedResult;

        if (registrationId == Guid.Empty)
        {
            return Result.Failure("Tournament registration is required.");
        }

        var registration = await _context.TournamentRegistrations
                .Include(x => x.Player)
                .Include(x => x.Tournament)
                .FirstOrDefaultAsync(
                    x => x.Id == registrationId,
                    cancellationToken);

        if (registration is null)
        {
            return Result.Failure("Tournament registration was not found.");
        }

        // The authenticated user must own this registration.
        if (registration.Player.UserId != userId)
        {
            return Result.Failure("You cannot check in this registration.");
        }

        if (!registration.Player.IsActive)
        {
            return Result.Failure("Your player account is currently inactive.");
        }

        if (registration.Status == TournamentRegistrationStatus.CheckedIn)
        {
            return Result.Failure("You have already checked in.");
        }

        if (registration.Status == TournamentRegistrationStatus.PendingPayment)
        {
            return Result.Failure("Your tournament entry payment must be completed before check-in.");
        }

        if (registration.Status != TournamentRegistrationStatus.Registered)
        {
            return Result.Failure("This registration is not eligible for check-in.");
        }

        var now = DateTime.UtcNow;

        var checkInOpens = registration.Tournament.StartDate.AddMinutes(-CheckInWindowMinutes);

        if (now < checkInOpens)
        {
            return Result.Failure($"Check-in opens {CheckInWindowMinutes} minutes before the tournament.");
        }

        if (now >= registration.Tournament.StartDate)
        {
            return Result.Failure(
                "Check-in has closed because the tournament has started.");
        }

        registration.Status =
            TournamentRegistrationStatus.CheckedIn;

        registration.CheckedInAt =
            now;

        await _context.SaveChangesAsync(
            cancellationToken);

        return Result.Success(
            "You have successfully checked in.");
    }


    public async Task<Result<MyTournamentDetailsDto>>GetPlayerTournamentDetailsAsync(Guid tournamentId, string userId, CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsUserAsync(userId) && !await _actor.IsAdministratorAsync()) return Result<MyTournamentDetailsDto>.Failure("Access denied.");

        if (tournamentId == Guid.Empty)
        {
            return Result<MyTournamentDetailsDto>
                .Failure("Tournament is required.");
        }

        if (string.IsNullOrWhiteSpace(userId))
        {
            return Result<MyTournamentDetailsDto>
                .Failure("User account could not be identified.");
        }

        // First establish that the authenticated player
        // actually has a registration for this tournament.
        var registration =
            await _context.TournamentRegistrations
                .AsNoTracking()
                .Where(x =>
                    x.TournamentId == tournamentId &&
                    x.Player.UserId == userId)
                .Select(x => new
                {
                    x.Id,
                    x.Status,
                    x.CheckedInAt
                })
                .FirstOrDefaultAsync(cancellationToken);

        if (registration is null)
        {
            return Result<MyTournamentDetailsDto>
                .Failure(
                    "You are not registered for this tournament.");
        }

        // Keep this sequential because the scoped DbContext
        // must not run concurrent EF operations.
        var tournament =
            await _context.Tournaments
                .AsNoTracking()
                .Where(x => x.Id == tournamentId)
                .Select(x => new MyTournamentDetailsDto
                {
                    RegistrationId = registration.Id,

                    TournamentId = x.Id,

                    TournamentName = x.Name,

                    TournamentSlug = x.Slug,

                    Description = x.Description,

                    GameName = x.Game.Name,

                    ImageUrl = x.ImageUrl,

                    Format = x.Format,

                    TournamentStatus = x.Status,

                    RegistrationStatus = registration.Status,

                    StartDate = x.StartDate,

                    EndDate = x.EndDate,

                    RegistrationDeadline = x.RegistrationDeadline,

                    CheckedInAt = registration.CheckedInAt,

                    EntryFee = x.EntryFee,

                    MaxPlayers = x.MaxPlayers,
                    EntryMode = x.EntryMode,
                    CheckInOpensUtc = x.CheckInOpensUtc,
                    CheckInClosesUtc = x.CheckInClosesUtc,
                    QualificationEnabled = _qualification.Enabled,

                    RegisteredPlayers = x.Registrations.Count(r =>
                            r.Status == TournamentRegistrationStatus.Registered ||
                            r.Status == TournamentRegistrationStatus.CheckedIn),

                    FinalistCount = x.Stages.Where(s => s.Kind == TournamentStageKind.Championship).Select(s => s.RequiredEntrants).FirstOrDefault(),
                    CheckedInPlayers = x.Registrations.Count(r => r.Status == TournamentRegistrationStatus.CheckedIn),

                    Legs = x.Legs,

                    PointsForWin = x.PointsForWin,

                    PointsForDraw = x.PointsForDraw,

                    PointsForLoss = x.PointsForLoss,

                    PrizePool = _context.PrizePools
                            .Where(p =>
                                p.TournamentId == x.Id)
                            .Select(p =>
                                (decimal?)p.TotalPrize)
                            .FirstOrDefault() ?? 0,

                    Currency = _context.PrizePools
                            .Where(p =>
                                p.TournamentId == x.Id)
                            .Select(p =>
                                p.Currency)
                            .FirstOrDefault() ?? "NGN"
                })
                .FirstOrDefaultAsync(cancellationToken);

        if (tournament is null)
        {
            return Result<MyTournamentDetailsDto>.Failure("Tournament was not found.");
        }

        if (tournament.EntryMode == TournamentEntryMode.TournamentWithQualifiers)
            return Result<MyTournamentDetailsDto>.Success(tournament);

        var participants = await _context.TournamentRegistrations.AsNoTracking()
                .Where(x =>
                    x.TournamentId == tournamentId &&
                    (
                        x.Status == TournamentRegistrationStatus.Registered ||
                        x.Status == TournamentRegistrationStatus.CheckedIn
                    ))
                .OrderByDescending(x => x.Player.RankingPoints)
                .ThenBy(x => x.Player.GamerTag)
                .Select(x => new TournamentParticipantDto
                {
                    PlayerId = x.PlayerId,

                    GamerTag = x.Player.GamerTag,

                    AvatarUrl = x.Player.User.AvatarUrl,

                    RankingPoints = x.Player.RankingPoints,

                    Status = x.Status,

                    CheckedInAt = x.CheckedInAt
                })
                .ToListAsync(cancellationToken);

        tournament.Participants = participants;

        return Result<MyTournamentDetailsDto>.Success(tournament);
    }



    public async Task<Result<AdminTournamentRegisteredParticipantsDto>>GetAdminTournamentParticipantsAsync(Guid tournamentId, int page = 1,
        int pageSize = MatchPaging.DefaultPageSize, string? search = null, TournamentRegistrationStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsAdministratorAsync()) return Result<AdminTournamentRegisteredParticipantsDto>.Failure("Access denied.");

        if (tournamentId == Guid.Empty)
        {
            return Result<AdminTournamentRegisteredParticipantsDto>.Failure("Tournament is required.");
        }

        var tournament = await _context.Tournaments.AsNoTracking().Where(x => x.Id == tournamentId)
                .Select(x => new AdminTournamentReadinessDto
                {
                    TournamentId = x.Id,

                    TournamentName = x.Name,

                    GameName = x.Game.Name,

                    Format = x.Format,

                    TournamentStatus = x.Status,

                    StartDate = x.StartDate,

                    EndDate = x.EndDate,

                    MaxPlayers = x.MaxPlayers,
                    EntryMode = x.EntryMode,
                    CheckInOpensUtc = x.CheckInOpensUtc,
                    CheckInClosesUtc = x.CheckInClosesUtc,
                    QualificationEnabled = _qualification.Enabled,

                    FinalistCount = x.Stages.Where(s => s.Kind == TournamentStageKind.Championship).Select(s => s.RequiredEntrants).FirstOrDefault(),
                    RosterLockedAtUtc = x.Stages.Where(s => s.Ordinal == 1 && s.Kind == TournamentStageKind.Qualification)
                        .Select(s => s.RosterLockedAtUtc).FirstOrDefault(),
                    RosterCount = x.Stages.Where(s => s.Ordinal == 1 && s.Kind == TournamentStageKind.Qualification)
                        .SelectMany(s => s.Participants).Count(),
                    EligibleCheckIns = x.Registrations.Count(r => r.Status == TournamentRegistrationStatus.CheckedIn &&
                        r.CheckedInAt.HasValue && r.Player.IsActive),
                    TotalRegistrations = x.Registrations.Count(),

                    PendingPayment = x.Registrations.Count(r => r.Status == TournamentRegistrationStatus.PendingPayment),

                    Registered = x.Registrations.Count(r => r.Status == TournamentRegistrationStatus.Registered),

                    CheckedIn = x.Registrations.Count(r => r.Status == TournamentRegistrationStatus.CheckedIn),

                    Withdrawn = x.Registrations.Count(r => r.Status == TournamentRegistrationStatus.Withdrawn),

                    Disqualified = x.Registrations.Count(r => r.Status == TournamentRegistrationStatus.Disqualified),

                    Cancelled = x.Registrations.Count(r => r.Status == TournamentRegistrationStatus.Cancelled)
                })
                .FirstOrDefaultAsync(cancellationToken);

        if (tournament is null)
        {
            return Result<AdminTournamentRegisteredParticipantsDto>.Failure("Tournament was not found.");
        }

        var query = _context.TournamentRegistrations.AsNoTracking().Where(x => x.TournamentId == tournamentId);
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.Player.GamerTag.Contains(term) ||
                (x.Player.User.FirstName + " " + x.Player.User.LastName).Contains(term) ||
                (x.Player.User.Email != null && x.Player.User.Email.Contains(term)));
        }
        var rows = query.OrderBy(x => x.Status).ThenByDescending(x => x.Player.RankingPoints)
            .ThenBy(x => x.Player.GamerTag).ThenBy(x => x.Id)
            .Select(x =>
                    new AdminTournamentRegisteredParticipantDto
                    {
                        RegistrationId = x.Id,

                        PlayerId = x.PlayerId,

                        GamerTag = x.Player.GamerTag,

                        Email = x.Player.User.Email ?? string.Empty,

                        FullName = ( x.Player.User.FirstName + " " + x.Player.User.LastName).Trim(),

                        AvatarUrl = x.Player.User.AvatarUrl,

                        RankingPoints = x.Player.RankingPoints,

                        IsPlayerActive = x.Player.IsActive,

                        Status = x.Status,

                        RegisteredAt = x.CreatedDate,

                        CheckedInAt = x.CheckedInAt,

                        DisqualifiedAt = x.DisqualifiedAt,

                        DisqualificationReason = x.DisqualificationReason
                    });
        var participants = await MatchPaging.ReadAsync(rows, page, pageSize, cancellationToken);
        return Result<AdminTournamentRegisteredParticipantsDto>.Success(new AdminTournamentRegisteredParticipantsDto
                {
                    Tournament = tournament,
                    ParticipantPage = participants
                });
    }

    // =====================================================
    // HELPERS
    // =====================================================

    private async Task<RegistrationEntity?>FindRegistrationAsync( Guid id, CancellationToken cancellationToken)
    {
        return await _context.TournamentRegistrations
            .Include(x => x.Player)
            .FirstOrDefaultAsync(
                x => x.Id == id,
                cancellationToken);
    }


    private static bool IsTerminal(TournamentRegistrationStatus status)
    {
        return status is
            TournamentRegistrationStatus.Withdrawn or
            TournamentRegistrationStatus.Disqualified or
            TournamentRegistrationStatus.Cancelled;
    }

    private async Task<string> GeneratePaymentReferenceAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var reference = $"AM-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}".ToUpperInvariant();

            reference = reference[..Math.Min(reference.Length,35)];

            var exists = await _context.Payments.AnyAsync(x => x.TransactionReference == reference, cancellationToken);

            if (!exists)
            return reference;
        }
    }
}