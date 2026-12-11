using System.Text.RegularExpressions;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Tournaments.DTOs;
using AlphaMode.Application.Tournaments.Interfaces;
using AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Tournaments.Services;

public class TournamentService : ITournamentService
{
    private readonly IApplicationDbContext _context;
    private readonly IQualificationAdministrator? _actor;

    private readonly QualificationOptions _qualification;
    private readonly ITournamentRegistrationLock _registrationLock;

    public TournamentService(IApplicationDbContext context, QualificationOptions qualification, ITournamentRegistrationLock registrationLock, IQualificationAdministrator? actor = null)
    {
        _context = context;
        _actor = actor;
        _qualification = qualification;
        _registrationLock = registrationLock;
    }

    public async Task<Result<IReadOnlyList<AdminLookupOption>>> GetAdminOptionsAsync(bool includeHidden = false, CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsAdministratorAsync())
            return Result<IReadOnlyList<AdminLookupOption>>.Failure("Access denied.");

        var query = includeHidden ? _context.Tournaments.AsNoTracking() : VisibleTournaments();
        var options = await query.OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new AdminLookupOption(x.Id, x.Name)).ToListAsync(cancellationToken);
        return Result<IReadOnlyList<AdminLookupOption>>.Success(options);
    }

    public async Task<Result<PagedResult<TournamentDto>>> GetAdminPageAsync(AdminPageRequest request, TournamentStatus? status, Guid? gameId, TournamentFormat? format, CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsAdministratorAsync())
            return Result<PagedResult<TournamentDto>>.Failure("Access denied.");
        var query = VisibleTournaments();
        var term = request.Term;
        if (term.Length > 0) query = query.Where(x => x.Name.ToUpper().Contains(term) || x.Game.Name.ToUpper().Contains(term));
        if (status.HasValue) query = query.Where(x => x.Status == status);
        if (gameId.HasValue) query = query.Where(x => x.GameId == gameId);
        if (format.HasValue) query = query.Where(x => x.Format == format);
        var ordered = request.Sort switch
        {
            AdminListSort.DateAscending => query.OrderBy(x => x.StartDate).ThenBy(x => x.Id),
            AdminListSort.DateDescending => query.OrderByDescending(x => x.StartDate).ThenByDescending(x => x.Id),
            _ => OrderNewest(query)
        };
        var rows = ProjectList(ordered);
        return Result<PagedResult<TournamentDto>>.Success(await AdminPaging.ReadAsync(rows, request.Page, request.Size, cancellationToken));
    }

    public async Task<Result<IReadOnlyList<TournamentDto>>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsAdministratorAsync())
            return Result<IReadOnlyList<TournamentDto>>.Failure("Access denied.");

        var items = await ProjectList(OrderNewest(VisibleTournaments())).ToListAsync(cancellationToken);
        return Result<IReadOnlyList<TournamentDto>>.Success(items);
    }

    public async Task<Result<PagedResult<TournamentDto>>> GetPageAsync(int page, int pageSize, bool publicOnly,
        TournamentStatus? status = null, string? search = null, CancellationToken cancellationToken = default)
    {
        var query = VisibleTournaments();
        if (publicOnly || !await _actor.IsAdministratorAsync())
            query = query.Where(t => t.Status != TournamentStatus.Draft && t.Status != TournamentStatus.Cancelled);

        if (status.HasValue)
            query = query.Where(t => t.Status == status.Value);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.ToUpperInvariant();
            query = query.Where(t => t.Name.ToUpper().Contains(term) || t.Game.Name.ToUpper().Contains(term));
        }

        pageSize = Math.Clamp(pageSize, 1, 50);
        var count = await query.CountAsync(cancellationToken);
        page = Math.Clamp(page, 1, Math.Max(1, (int)Math.Ceiling(count / (double)pageSize)));
        var items = await ProjectList(OrderNewest(query).Skip((page - 1) * pageSize).Take(pageSize))
            .ToListAsync(cancellationToken);
        return Result<PagedResult<TournamentDto>>.Success(PagedResult<TournamentDto>.Create(items, page, pageSize, count));
    }

    private IQueryable<Tournament> VisibleTournaments() => _context.Tournaments.AsNoTracking()
        .Where(t => _qualification.Enabled || t.EntryMode == TournamentEntryMode.DirectEntry);

    private static IOrderedQueryable<Tournament> OrderNewest(IQueryable<Tournament> query) =>
        query.OrderByDescending(t => t.CreatedDate).ThenByDescending(t => t.Id);

    private static IQueryable<TournamentDto> ProjectList(IQueryable<Tournament> query) =>
        query
            .Select(t => new TournamentDto
            {
                Id = t.Id,
                Name = t.Name,
                Description = t.Description,
                GameId = t.GameId,
                GameName = t.Game.Name,
                Format = t.Format,
                StartDate = t.StartDate,
                EndDate = t.EndDate,
                Legs = t.Legs,
                PointsForWin = t.PointsForWin,
                PointsForDraw = t.PointsForDraw,
                PointsForLoss = t.PointsForLoss,
                RegistrationOpenDate = t.RegistrationOpenDate,
                RegistrationDeadline = t.RegistrationDeadline,
                EntryFee = t.EntryFee,
                MaxPlayers = t.MaxPlayers,
                EntryMode = t.EntryMode,
                CheckInOpensUtc = t.CheckInOpensUtc,
                CheckInClosesUtc = t.CheckInClosesUtc,
                FinalistCount = t.Stages.Where(s => s.Kind == TournamentStageKind.Championship).Select(s => s.RequiredEntrants).FirstOrDefault(),
                RegisteredPlayers = t.Registrations.Count(r =>
                    r.Status != TournamentRegistrationStatus.Cancelled &&
                    r.Status != TournamentRegistrationStatus.Withdrawn &&
                    r.Status != TournamentRegistrationStatus.Disqualified),
                Slug = t.Slug,
                ImageUrl = t.ImageUrl,
                Status = t.Status
            });

    public async Task<Result<TournamentDto>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var admin = await _actor.IsAdministratorAsync();
        var tournament = await _context.Tournaments
            .AsNoTracking()
            .Where(t => t.Id == id && (admin || (t.Status != TournamentStatus.Draft && t.Status != TournamentStatus.Cancelled)))
            .Select(t => new TournamentDto
            {
                Id = t.Id,
                Name = t.Name,
                Description = t.Description,
                GameId = t.GameId,
                GameName = t.Game.Name,
                Format = t.Format,
                StartDate = t.StartDate,
                EndDate = t.EndDate,
                Legs = t.Legs,
                PointsForWin = t.PointsForWin,
                PointsForDraw = t.PointsForDraw,
                PointsForLoss = t.PointsForLoss,
                RegistrationOpenDate = t.RegistrationOpenDate,
                RegistrationDeadline = t.RegistrationDeadline,
                EntryFee = t.EntryFee,
                MaxPlayers = t.MaxPlayers,
                EntryMode = t.EntryMode,
                CheckInOpensUtc = t.CheckInOpensUtc,
                CheckInClosesUtc = t.CheckInClosesUtc,
                FinalistCount = t.Stages.Where(s => s.Kind == TournamentStageKind.Championship).Select(s => s.RequiredEntrants).FirstOrDefault(),
                RegisteredPlayers = t.Registrations.Count(r =>
                    r.Status != TournamentRegistrationStatus.Cancelled &&
                    r.Status != TournamentRegistrationStatus.Withdrawn &&
                    r.Status != TournamentRegistrationStatus.Disqualified),
                Slug = t.Slug,
                ImageUrl = t.ImageUrl,
                Status = t.Status
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (tournament is null)
        {
            return Result<TournamentDto>.Failure(
                "The tournament could not be found.");
        }

        return Result<TournamentDto>.Success(tournament);
    }

    public async Task<Result<TournamentDto>> GetBySlugAsync(string slug, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            return Result<TournamentDto>.Failure(
                "The tournament could not be found.");
        }

        var tournament = await _context.Tournaments
            .AsNoTracking()
            .Where(t => t.Slug == slug && t.Status != TournamentStatus.Draft && t.Status != TournamentStatus.Cancelled && (_qualification.Enabled || t.EntryMode == TournamentEntryMode.DirectEntry))
            .Select(t => new TournamentDto
            {
                Id = t.Id,
                Name = t.Name,
                Description = t.Description,
                GameId = t.GameId,
                GameName = t.Game.Name,
                Format = t.Format,
                StartDate = t.StartDate,
                EndDate = t.EndDate,
                Legs = t.Legs,
                PointsForWin = t.PointsForWin,
                PointsForDraw = t.PointsForDraw,
                PointsForLoss = t.PointsForLoss,
                RegistrationOpenDate = t.RegistrationOpenDate,
                RegistrationDeadline = t.RegistrationDeadline,
                EntryFee = t.EntryFee,
                MaxPlayers = t.MaxPlayers,
                EntryMode = t.EntryMode,
                CheckInOpensUtc = t.CheckInOpensUtc,
                CheckInClosesUtc = t.CheckInClosesUtc,
                FinalistCount = t.Stages.Where(s => s.Kind == TournamentStageKind.Championship).Select(s => s.RequiredEntrants).FirstOrDefault(),
                RegisteredPlayers = t.Registrations.Count(r =>
                    r.Status != TournamentRegistrationStatus.Cancelled &&
                    r.Status != TournamentRegistrationStatus.Withdrawn &&
                    r.Status != TournamentRegistrationStatus.Disqualified),
                Slug = t.Slug,
                ImageUrl = t.ImageUrl,
                Status = t.Status
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (tournament is null)
        {
            return Result<TournamentDto>.Failure(
                "The tournament could not be found.");
        }

        return Result<TournamentDto>.Success(tournament);
    }

    public async Task<Result<Guid>> CreateAsync(CreateTournamentRequest request, CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsAdministratorAsync())
            return Result<Guid>.Failure("Access denied.");

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return Result<Guid>.Failure("Tournament name is required.");
        }

        var gameExists = await _context.Games.AnyAsync(
                game => game.Id == request.GameId && game.IsActive,
                cancellationToken);

        if (!gameExists)
        {
            return Result<Guid>.Failure("The selected game does not exist or is currently inactive.");
        }

        var dateValidation = TournamentDateValidator.Validate(
            request.RegistrationOpenDate,
            request.RegistrationDeadline,
            request.StartDate,
            request.EndDate);

        if (!dateValidation.Succeeded)
        {
            return Result<Guid>.Failure(dateValidation.Error!);
        }

        if (request.EntryFee < 0)
        {
            return Result<Guid>.Failure(
                "The tournament entry fee cannot be negative.");
        }

        if (!Enum.IsDefined(request.EntryMode))
            return Result<Guid>.Failure("Choose a supported tournament entry mode.");
        var qualifying = request.EntryMode == TournamentEntryMode.TournamentWithQualifiers;
        if (qualifying)
        {
            if (!_qualification.Enabled) return Result<Guid>.Failure("Tournament qualification is unavailable.");
            var qualification = QualificationPolicy.ValidateConfiguration(request.Format, request.FinalistCount,
                request.RegistrationOpenDate, request.RegistrationDeadline, request.CheckInOpensUtc, request.CheckInClosesUtc, request.StartDate);
            if (!qualification.Succeeded) return Result<Guid>.Failure(qualification.Error!);
        }

        if (!qualifying && request.MaxPlayers < 2)
        {
            return Result<Guid>.Failure(
                "A tournament must allow at least two players.");
        }

        var slug = await GenerateUniqueSlugAsync(
            request.Name,
            cancellationToken);

        var tournament = new Tournament
        {
            Name = request.Name.Trim(),
            Description = request.Description?.Trim() ?? string.Empty,
            GameId = request.GameId,
            Format = request.Format,
            StartDate = request.StartDate,
            EndDate = request.EndDate,
            RegistrationOpenDate = request.RegistrationOpenDate,
            RegistrationDeadline = request.RegistrationDeadline,
            EntryFee = request.EntryFee,
            MaxPlayers = request.MaxPlayers,
            EntryMode = request.EntryMode,
            CheckInOpensUtc = qualifying ? request.CheckInOpensUtc : null,
            CheckInClosesUtc = qualifying ? request.CheckInClosesUtc : null,
            ImageUrl = request.ImageUrl,
            Legs = request.Legs,
            PointsForWin = request.PointsForWin,
            PointsForDraw = request.PointsForDraw,
            PointsForLoss = request.PointsForLoss,
            Slug = slug,
            Status = TournamentStatus.Draft
        };

        if (qualifying)
        {
            tournament.Stages.Add(new TournamentStage
            {
                Ordinal = 1, Kind = TournamentStageKind.Qualification, Format = TournamentFormat.SingleElimination
            });
            tournament.Stages.Add(new TournamentStage
            {
                Ordinal = 2, Kind = TournamentStageKind.Championship, Format = TournamentFormat.SingleElimination,
                RequiredEntrants = request.FinalistCount
            });
        }
        _context.Tournaments.Add(tournament);

        await _context.SaveChangesAsync(cancellationToken);

        return Result<Guid>.Success(
            tournament.Id,
            "Tournament created successfully.");
    }

    private async Task<string> GenerateUniqueSlugAsync(string name, CancellationToken cancellationToken)
    {
        var slug = name
            .Trim()
            .ToLowerInvariant();

        slug = Regex.Replace(slug, @"[^a-z0-9\s-]", "");
        slug = Regex.Replace(slug, @"\s+", "-");
        slug = Regex.Replace(slug, @"-+", "-");
        slug = slug.Trim('-');

        if (string.IsNullOrWhiteSpace(slug))
            slug = "tournament";

        var originalSlug = slug;
        var counter = 2;

        while (await _context.Tournaments
                   .AnyAsync(
                       t => t.Slug == slug,
                       cancellationToken))
        {
            slug = $"{originalSlug}-{counter}";
            counter++;
        }

        return slug;
    }


    public async Task<Result> UpdateAsync(UpdateTournamentRequest request, CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsAdministratorAsync())
            return Result.Failure("Access denied.");

        var qualifying = await _context.Tournaments.AnyAsync(t => t.Id == request.Id &&
            t.EntryMode == TournamentEntryMode.TournamentWithQualifiers, cancellationToken);
        return qualifying
            ? await _registrationLock.ExecuteAsync(request.Id, token => UpdateInternalAsync(request, token), cancellationToken)
            : await UpdateInternalAsync(request, cancellationToken);
    }

    private async Task<Result> UpdateInternalAsync(UpdateTournamentRequest request, CancellationToken cancellationToken)
    {
        var tournament = await _context.Tournaments.FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken);


        if (tournament is null)
        {
            return Result.Failure(
                "The tournament could not be found.");
        }


        var gameExists =
            await _context.Games
                .AnyAsync(
                    x =>
                        x.Id == request.GameId
                        && x.IsActive,
                    cancellationToken);


        if (!gameExists)
        {
            return Result.Failure(
                "The selected game is not available.");
        }


        var dateValidation = TournamentDateValidator.Validate(
             request.RegistrationOpenDate,
             request.RegistrationDeadline,
             request.TournamentStartDate,
             request.TournamentEndDate);

        if (!dateValidation.Succeeded)
        {
            return Result.Failure(dateValidation.Error!);
        }

        if (tournament.EntryMode != request.EntryMode)
            return Result.Failure("The tournament entry mode is fixed when the tournament is created.");

        if (tournament.EntryMode == TournamentEntryMode.TournamentWithQualifiers)
        {
            if (!_qualification.Enabled || tournament.Status != TournamentStatus.Draft)
                return Result.Failure("Qualifying tournament configuration can only be edited in draft.");
            var qualification = QualificationPolicy.ValidateConfiguration(request.Format, request.FinalistCount,
                request.RegistrationOpenDate, request.RegistrationDeadline, request.CheckInOpensUtc, request.CheckInClosesUtc, request.TournamentStartDate);
            if (!qualification.Succeeded) return qualification;
            var championship = await _context.TournamentStages.SingleOrDefaultAsync(s => s.TournamentId == tournament.Id &&
                s.Kind == TournamentStageKind.Championship, cancellationToken);
            if (championship is null) return Result.Failure("The championship stage is missing.");
            championship.RequiredEntrants = request.FinalistCount;
            tournament.CheckInOpensUtc = request.CheckInOpensUtc;
            tournament.CheckInClosesUtc = request.CheckInClosesUtc;
        }

        tournament.Name = request.Name.Trim();

        tournament.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();

        tournament.GameId = request.GameId;

        tournament.Format = request.Format;

        tournament.StartDate = request.TournamentStartDate;

        tournament.EndDate = request.TournamentEndDate;

        tournament.RegistrationOpenDate = request.RegistrationOpenDate;

        tournament.RegistrationDeadline = request.RegistrationDeadline;

        if (tournament.EntryMode == TournamentEntryMode.DirectEntry)
            tournament.MaxPlayers = request.MaxPlayers;

        tournament.EntryFee = request.EntryFee;

        tournament.Legs = request.Legs;

        tournament.PointsForWin = request.PointsForWin;

        tournament.PointsForDraw = request.PointsForDraw;

        tournament.PointsForLoss = request.PointsForLoss;

        tournament.ImageUrl = string.IsNullOrWhiteSpace(request.ImageUrl) ? null : request.ImageUrl.Trim();

        //tournament.Status = request.Status;


        await _context.SaveChangesAsync(
            cancellationToken);


        return Result.Success(
            "Tournament updated successfully.");
    }



    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (!await _actor.IsAdministratorAsync())
            return Result.Failure("Access denied.");

        var tournament = await _context.Tournaments
            .FirstOrDefaultAsync(
                t => t.Id == id,
                cancellationToken);

        if (tournament is null)
        {
            return Result.Failure(
                "Tournament not found.");
        }

        var hasRegistrations = await _context.TournamentRegistrations
            .AnyAsync(
                r => r.TournamentId == id,
                cancellationToken);

        if (hasRegistrations)
        {
            return Result.Failure(
                "This tournament cannot be deleted because players have already registered. Cancel the tournament instead.");
        }

        var hasMatches = await _context.Matches
            .AnyAsync(
                m => m.TournamentId == id,
                cancellationToken);

        if (hasMatches)
        {
            return Result.Failure(
                "This tournament cannot be deleted because matches have already been created.");
        }

        if (tournament.EntryMode == TournamentEntryMode.TournamentWithQualifiers)
            return Result.Failure("Qualifying tournaments cannot be deleted through the direct-entry workflow.");
        _context.Tournaments.Remove(tournament);

        await _context.SaveChangesAsync(cancellationToken);

        return Result.Success(
            "Tournament deleted successfully.");
    }
}