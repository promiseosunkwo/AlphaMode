using System.Data;
using System.Security.Cryptography;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.PlayerTournamentRegistrations.DTOs;
using AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;
using AlphaMode.Application.TournamentFixtures.Interfaces;
using AlphaMode.Application.TournamentMatches.Interfaces;
using AlphaMode.Application.TournamentMatches.Requests;
using AlphaMode.Application.Tournaments.DTOs;
using AlphaMode.Application.Tournaments.Interfaces;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Domain.Identity;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Services;

public sealed class DevelopmentTestLab(ApplicationDbContext db, IWebHostEnvironment environment, IConfiguration config,
    IQualificationAdministrator actor, IAdministrativeGrantReader grants, UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIn, ITournamentService tournaments, ITournamentLifecycleService lifecycle,
    TournamentLifecycleService status, ITournamentPlayerRegistrationService registrations,
    ITournamentFixtureService fixtures, ITournamentMatchService matches, ILogger<DevelopmentTestLab> logger)
{
    private const string AuditEntity = "DevelopmentTestLab";
    private const string PlayerMarker = "alphamode.pilot.generated-player";
    private const string PlayerDomain = "@pilot.alphamode.invalid";
    private static readonly SemaphoreSlim Operations = new(1);
    public const int PlayerCount = 32;

    public enum Scenario { Championship, QualificationSource, CutoffTies }
    public enum Operation { GeneratePlayers, Create, Register, CheckIn, Fixtures, Start, Results, Complete, SignInAsPlayer }
    public sealed record Progress(int Players, Tournament? Tournament, int Registered, int CheckedIn, int CompletedMatches,
        int TotalMatches, IReadOnlyList<TournamentStanding> Standings, IReadOnlyList<AuditLog> History);

    public async Task<bool> CanAccessAsync() => await AuthorizedAdminAsync() is not null;

    private async Task<string?> AuthorizedAdminAsync()
    {
        if (!environment.IsDevelopment() || !config.GetValue<bool>("DevelopmentPilot:Enabled") ||
            !config.GetValue<bool>("DevelopmentTestLab:Enabled") ||
            db.Database.GetDbConnection() is not SqlConnection sql || sql.Database != "AlphaModePilotDb" ||
            new SqlConnectionStringBuilder(sql.ConnectionString).DataSource != @"DESKTOP-A8BADGT\MSSQLSERVER02")
            return null;

        var admin = await actor.GetAdministratorIdAsync();
        return admin is not null && await grants.HasGrantAsync(admin, DatabaseAdministrativeGrantReader.TestLab) ? admin : null;
    }

    public async Task<Progress?> GetAsync(Scenario scenario, CancellationToken token)
    {
        if (!Enum.IsDefined(scenario) || await AuthorizedAdminAsync() is null) return null;
        var tournament = await FindTournamentAsync(scenario, token);
        var participants = await PilotPlayers().CountAsync(token);
        var entries = db.TournamentRegistrations.AsNoTracking().Where(x => x.TournamentId == tournament!.Id);
        var games = db.Matches.AsNoTracking().Where(x => x.TournamentId == tournament!.Id);
        var standings = tournament is null ? [] : await db.TournamentStandings.AsNoTracking().Include(x => x.Player)
            .Where(x => x.TournamentId == tournament.Id).OrderByDescending(x => x.Points)
            .ThenByDescending(x => x.ScoreFor - x.ScoreAgainst).ThenByDescending(x => x.ScoreFor)
            .ThenByDescending(x => x.Wins).ToListAsync(token);
        var history = await db.AuditLogs.AsNoTracking().Where(x => x.EntityName == AuditEntity)
            .OrderByDescending(x => x.CreatedDate).ThenByDescending(x => x.Id).Take(20).ToListAsync(token);
        return new(participants, tournament, tournament is null ? 0 : await entries.CountAsync(token),
            tournament is null ? 0 : await entries.CountAsync(x => x.Status == TournamentRegistrationStatus.CheckedIn, token),
            tournament is null ? 0 : await games.CountAsync(x => x.Status == MatchStatus.Completed, token),
            tournament is null ? 0 : await games.CountAsync(token), standings, history);
    }

    public async Task<Result> RunAsync(Scenario scenario, Operation operation, bool confirmed, int playerSlot,
        int registrationMinutes, CancellationToken token)
    {
        if (!confirmed || !Enum.IsDefined(scenario) || !Enum.IsDefined(operation))
            return Result.Failure("Choose a valid operation and confirm it.");
        await Operations.WaitAsync(token);
        try
        {
            var admin = await AuthorizedAdminAsync();
            if (admin is null) return Result.Failure("Test Lab access denied.");
            await JournalAsync(admin, scenario, operation, "Started", token);
            Result result;
            try
            {
                result = await ExecuteAsync(admin, scenario, operation, playerSlot, registrationMinutes, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Pilot Test Lab operation {Operation} failed with {ErrorType}.", operation, ex.GetType().Name);
                db.ChangeTracker.Clear();
                result = Result.Failure("The operation failed. Review progress before retrying.");
            }
            if (!result.Succeeded) db.ChangeTracker.Clear();
            await JournalAsync(admin, scenario, operation, result.Succeeded ? "Succeeded" : "Failed", token);
            return result;
        }
        finally { Operations.Release(); }
    }

    private async Task<Result> ExecuteAsync(string admin, Scenario scenario, Operation operation, int playerSlot, int minutes, CancellationToken token)
    {
        if (operation == Operation.GeneratePlayers) return await GenerateAsync(token);
        if (operation == Operation.SignInAsPlayer) return await SignInAsync(playerSlot, token);
        var tournament = await FindTournamentAsync(scenario, token);
        if (operation == Operation.Create)
            return tournament is null ? await CreateAsync(admin, scenario, minutes, token) : Result.Success("This scenario already exists.");
        if (tournament is null) return Result.Failure("Create the scenario tournament first.");
        if (tournament.EntryFee != 0 || tournament.EntryMode != TournamentEntryMode.DirectEntry ||
            tournament.MaxPlayers != PlayerCount ||
            await db.LeagueTiers.AnyAsync(x => x.TournamentId == tournament.Id, token))
            return Result.Failure("The scenario no longer matches the free pilot tournament rules.");

        var entries = await db.TournamentRegistrations.AsNoTracking().Where(x => x.TournamentId == tournament.Id).ToListAsync(token);
        var players = await PilotPlayers().Select(x => x.Id).ToListAsync(token);
        if (entries.Any(x => !players.Contains(x.PlayerId))) return Result.Failure("The tournament contains a non-pilot participant.");
        switch (operation)
        {
            case Operation.Register:
                if (players.Count != PlayerCount) return Result.Failure("Generate all 32 pilot players first.");
                if (tournament.Status == TournamentStatus.Draft)
                {
                    var publish = await lifecycle.PublishAsync(tournament.Id, token);
                    if (!publish.Succeeded) return publish;
                }
                foreach (var id in players.Except(entries.Select(x => x.PlayerId)))
                {
                    var entry = await registrations.RegisterAsync(new() { TournamentId = tournament.Id, PlayerId = id }, token);
                    if (!entry.Succeeded) return Result.Failure(entry.Error!);
                }
                return Result.Success("All pilot players are registered.");
            case Operation.CheckIn:
                if (entries.Count != PlayerCount) return Result.Failure("All 32 players must register before check-in.");
                if (entries.All(x => x.Status == TournamentRegistrationStatus.CheckedIn)) return Result.Success("All players are checked in.");
                var sync = await status.SynchroniseStatusAsync(tournament.Id, token);
                if (!sync.Succeeded || sync.Value != TournamentStatus.Upcoming)
                    return Result.Failure("Wait until the registration window closes before checking in.");
                foreach (var entry in entries.Where(x => x.Status != TournamentRegistrationStatus.CheckedIn))
                {
                    var checkedIn = await registrations.CheckInAsync(entry.Id, token);
                    if (!checkedIn.Succeeded) return checkedIn;
                }
                return Result.Success("All pilot players are checked in.");
            case Operation.Fixtures:
                if (await db.Matches.AnyAsync(x => x.TournamentId == tournament.Id && x.Status != MatchStatus.Cancelled, token))
                    return Result.Success("Fixtures already exist.");
                if (entries.Count != PlayerCount || entries.Any(x => x.Status != TournamentRegistrationStatus.CheckedIn))
                    return Result.Failure("Check in all 32 pilot players first.");
                var generated = await fixtures.GenerateAsync(tournament.Id, token);
                return generated.Succeeded ? Result.Success(generated.Message) : Result.Failure(generated.Error!);
            case Operation.Start:
                return tournament.Status is TournamentStatus.Live or TournamentStatus.Completed
                    ? Result.Success("This tournament already started.") : await lifecycle.StartAsync(tournament.Id, token);
            case Operation.Results:
                return await SimulateAsync(scenario, tournament, players, token);
            case Operation.Complete:
                return tournament.Status == TournamentStatus.Completed ? Result.Success("This tournament is complete.")
                    : await lifecycle.CompleteAsync(tournament.Id, token);
            default:
                return Result.Failure("Unsupported operation.");
        }
    }

    private IQueryable<Player> PilotPlayers() => db.Players.AsNoTracking().Where(x => x.IsActive &&
        db.UserClaims.Any(c => c.UserId == x.UserId && c.ClaimType == PlayerMarker && c.ClaimValue == "1"));

    private async Task<Result> GenerateAsync(CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        for (var slot = 1; slot <= PlayerCount; slot++)
        {
            var tag = $"LabPilotFC{slot:00}";
            var login = tag.ToLowerInvariant() + PlayerDomain;
            var existing = await users.FindByNameAsync(login);
            if (existing is not null)
            {
                if (!await IsGeneratedPlayerAsync(existing) ||
                    !await PilotPlayers().AnyAsync(x => x.UserId == existing.Id && x.GamerTag == tag, token))
                    return Result.Failure("A reserved pilot player identifier is already in use.");
                continue;
            }
            if (await db.Players.AnyAsync(x => x.GamerTag == tag, token) ||
                await db.Users.AnyAsync(x => x.GamerTag == tag, token))
                return Result.Failure("A reserved pilot GamerTag is already in use.");
            var user = new ApplicationUser
            {
                UserName = login, Email = login, EmailConfirmed = true, GamerTag = tag, FirstName = "Pilot", LastName = $"Player {slot:00}"
            };
            if (!(await users.CreateAsync(user, "Aa1!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)))).Succeeded ||
                !(await users.AddToRoleAsync(user, "Player")).Succeeded ||
                !(await users.AddClaimAsync(user, new(PlayerMarker, "1"))).Succeeded)
                return Result.Failure("Identity rejected a generated player. The batch was rolled back.");
            db.Players.Add(new Player { UserId = user.Id, GamerTag = tag });
            await db.SaveChangesAsync(token);
        }
        await transaction.CommitAsync(token);
        return Result.Success("32 dedicated pilot players are ready.");
    }

    private async Task<bool> IsGeneratedPlayerAsync(ApplicationUser user) =>
        (await users.GetClaimsAsync(user)).Any(x => x.Type == PlayerMarker && x.Value == "1") &&
        (await users.GetRolesAsync(user)).SequenceEqual(["Player"]);

    private async Task<Result> SignInAsync(int slot, CancellationToken token)
    {
        if (slot is < 1 or > PlayerCount) return Result.Failure("Choose a pilot player from 1 through 32.");
        var user = await users.FindByNameAsync($"labpilotfc{slot:00}{PlayerDomain}");
        if (user is null || !await IsGeneratedPlayerAsync(user) || !await signIn.CanSignInAsync(user) ||
            await users.IsLockedOutAsync(user) || await users.GetTwoFactorEnabledAsync(user) ||
            !await PilotPlayers().AnyAsync(x => x.UserId == user.Id, token))
            return Result.Failure("This account is unavailable for pilot sign-in.");
        await signIn.SignInAsync(user, isPersistent: false);
        return Result.Success("Signed in as the generated pilot player.");
    }

    private static string Marker(Scenario scenario) => $"AlphaMode Development Pilot / Test Lab / {scenario}";
    private Task<Tournament?> FindTournamentAsync(Scenario scenario, CancellationToken token)
    {
        var marker = Marker(scenario);
        return db.Tournaments.AsNoTracking().SingleOrDefaultAsync(x => x.Description == marker &&
            db.AuditLogs.Any(a => a.EntityName == AuditEntity && a.Action == "TournamentCreated" && a.EntityId == x.Id.ToString()), token);
    }

    private async Task<Result> CreateAsync(string admin, Scenario scenario, int minutes, CancellationToken token)
    {
        if (minutes is < 2 or > 120) return Result.Failure("Choose a registration window from 2 through 120 minutes.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        if (await FindTournamentAsync(scenario, token) is not null) return Result.Success("This scenario already exists.");
        var games = await db.Games.AsNoTracking().Where(x => x.IsActive && x.Name == "EA Sports FC 27").Select(x => x.Id).Take(2).ToListAsync(token);
        if (games.Count != 1) return Result.Failure("The Game Catalogue needs exactly one active EA Sports FC 27 entry.");
        var now = DateTime.UtcNow;
        var deadline = now.AddMinutes(minutes);
        var result = await tournaments.CreateAsync(new CreateTournamentRequest
        {
            Name = scenario switch
            {
                Scenario.Championship => "AlphaMode Test Championship",
                Scenario.QualificationSource => "AlphaMode Test Qualification Source",
                _ => "AlphaMode Test Qualification Cutoff Ties"
            },
            Description = Marker(scenario), GameId = games[0], MaxPlayers = PlayerCount,
            Format = scenario == Scenario.Championship ? TournamentFormat.SingleElimination : TournamentFormat.League,
            RegistrationOpenDate = now.AddMinutes(-1), RegistrationDeadline = deadline, StartDate = deadline.AddMinutes(1),
            EndDate = deadline.AddDays(3)
        }, token);
        if (!result.Succeeded) return Result.Failure(result.Error!);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = admin, EntityName = AuditEntity, EntityId = result.Value.ToString(),
            Action = "TournamentCreated", Changes = scenario.ToString()
        });
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return Result.Success(result.Message);
    }

    private async Task<Result> SimulateAsync(Scenario scenario, Tournament tournament, List<Guid> players, CancellationToken token)
    {
        if (tournament.Status != TournamentStatus.Live) return Result.Failure("Start the tournament before simulating results.");
        var ready = await db.Matches.AsNoTracking().Where(x => x.TournamentId == tournament.Id &&
            x.Status != MatchStatus.Completed && x.Status != MatchStatus.Cancelled && x.PlayerOneId != null && x.PlayerTwoId != null)
            .OrderBy(x => x.RoundNumber).ThenBy(x => x.Id).Take(32).ToListAsync(token);
        var seedOrder = await PilotPlayers().OrderBy(x => x.GamerTag).Select(x => x.Id).ToListAsync(token);
        foreach (var match in ready)
        {
            if (!players.Contains(match.PlayerOneId!.Value) || !players.Contains(match.PlayerTwoId!.Value))
                return Result.Failure("A fixture contains a non-pilot participant.");
            var marker = match.Id.ToByteArray()[0];
            var scores = scenario switch
            {
                Scenario.CutoffTies => CutoffScores(seedOrder.IndexOf(match.PlayerOneId.Value) + 1,
                    seedOrder.IndexOf(match.PlayerTwoId.Value) + 1),
                Scenario.QualificationSource when marker % 5 == 0 => (2, 2),
                _ when marker % 2 == 0 => (2 + marker % 3, 1),
                _ => (0, 1 + marker % 4)
            };
            var result = await matches.SubmitResultAsync(new SubmitMatchResultRequest
            {
                MatchId = match.Id, PlayerOneScore = scores.Item1, PlayerTwoScore = scores.Item2
            }, token);
            if (!result.Succeeded) return result;
        }
        return Result.Success($"Submitted {ready.Count} eligible results. Run again when the next fixtures are ready.");
    }

    private static (int, int) CutoffScores(int firstSlot, int secondSlot)
    {
        // Equal-strength groups straddle both boundaries of a 4–7 qualification range.
        static int strength(int slot) => slot switch { 4 => 3, 8 => 7, _ => slot };
        var first = strength(firstSlot);
        var second = strength(secondSlot);
        return first == second ? (1, 1) : first < second ? (2, 0) : (0, 2);
    }

    private async Task JournalAsync(string admin, Scenario scenario, Operation operation, string outcome, CancellationToken token)
    {
        db.AuditLogs.Add(new AuditLog
        {
            UserId = admin, EntityName = AuditEntity, EntityId = scenario.ToString(), Action = operation.ToString(), Changes = outcome
        });
        await db.SaveChangesAsync(token);
    }
}
