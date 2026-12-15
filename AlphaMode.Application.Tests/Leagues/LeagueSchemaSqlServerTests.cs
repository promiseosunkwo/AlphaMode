using System.Data.Common;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Infastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Registration = AlphaMode.Domain.Entities.TournamentRegistration;

namespace AlphaMode.Application.Tests.Leagues;

public sealed partial class LeagueSchemaSqlServerTests
{
    private const string ServerVariable = "ALPHAMODE_LEAGUE_TEST_SQL_SERVER";

    [LeagueSqlFact]
    public Task ConstraintsProtectCurrentMembershipAndSeparateDestinationHolds() =>
        WithDatabaseAsync(async (db, _) =>
        {
            var game = TestData.Game("League fixture");
            var player = TestData.Player("LeaguePlayer");
            var one = TestData.Tournament(game);
            one.Format = TournamentFormat.League;
            one.Slug = "league-one";
            var two = TestData.Tournament(game);
            two.Format = TournamentFormat.League;
            two.Slug = "league-two";
            var season = new LeagueSeason { GameId = game.Id, Code = "S1", Name = "Season one" };
            var source = NewTier(season.Id, one.Id, 1);
            var destination = NewTier(season.Id, two.Id, 2);
            var registration = new Registration { Player = player, Tournament = one, Status = TournamentRegistrationStatus.Registered };
            var membership = new LeagueMembership
            {
                LeagueSeasonId = season.Id, LeagueTierId = source.Id, PlayerId = player.Id,
                TournamentRegistrationId = registration.Id, State = LeagueMembershipState.Active,
                EffectiveFromUtc = DateTimeOffset.UtcNow
            };
            db.AddRange(game, player, one, two, season, source, destination, registration, membership);
            await db.SaveChangesAsync();
            Assert.NotEmpty(source.Version);

            db.LeagueMemberships.Add(new LeagueMembership
            {
                LeagueSeasonId = season.Id, LeagueTierId = destination.Id, PlayerId = player.Id,
                State = LeagueMembershipState.PendingAdmission, EffectiveFromUtc = DateTimeOffset.UtcNow
            });
            await AssertRejectedAsync(db, 2601, 2627);

            var move = new LeagueTransferRequest
            {
                LeagueSeasonId = season.Id, OperationId = Guid.NewGuid(),
                AdministratorId = "test-admin", Reason = "Promotion", CreatedAtUtc = DateTimeOffset.UtcNow
            };
            var leg = new LeagueTransferLeg
            {
                LeagueSeasonId = season.Id, LeagueTransferRequestId = move.Id, PlayerId = player.Id,
                SourceMembershipId = membership.Id, SourceTierId = source.Id, DestinationTierId = destination.Id, IsOpen = true
            };
            var hold = new LeagueSeatReservation
            {
                LeagueSeasonId = season.Id, LeagueTierId = destination.Id, PlayerId = player.Id,
                TransferLegId = leg.Id, AdmissionSource = LeagueAdmissionSource.Transfer,
                ReservedAtUtc = DateTimeOffset.UtcNow, ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(1)
            };
            db.AddRange(move, leg, hold);
            await db.SaveChangesAsync();
            Assert.Equal(source.Id, (await db.LeagueMemberships.SingleAsync()).LeagueTierId);
            Assert.Equal(destination.Id, (await db.LeagueSeatReservations.SingleAsync()).LeagueTierId);

            var offer = new TournamentInvitation
            {
                LeagueSeatReservationId = hold.Id, OperationId = Guid.NewGuid(),
                IssuedAtUtc = hold.ReservedAtUtc, DeadlineAtUtc = hold.ExpiresAtUtc
            };
            db.Add(offer);
            await db.SaveChangesAsync();
            db.Add(new TournamentInvitation
            {
                LeagueSeatReservationId = hold.Id, OperationId = Guid.NewGuid(),
                IssuedAtUtc = offer.IssuedAtUtc, DeadlineAtUtc = offer.DeadlineAtUtc
            });
            await AssertRejectedAsync(db, 2601, 2627);

            db.Add(new TournamentInvitation
            {
                LeagueSeatReservationId = hold.Id, OperationId = Guid.NewGuid(), State = LeagueInvitationState.Expired,
                IssuedAtUtc = offer.IssuedAtUtc, DeadlineAtUtc = offer.IssuedAtUtc, RespondedAtUtc = offer.IssuedAtUtc
            });
            await AssertRejectedAsync(db, 547);

            var otherSeason = new LeagueSeason { GameId = game.Id, Code = "S2", Name = "Season two" };
            db.Add(otherSeason);
            await db.SaveChangesAsync();
            db.Add(NewTier(otherSeason.Id, one.Id, 1));
            await AssertRejectedAsync(db, 2601, 2627);
            db.Add(new LeagueMembership
            {
                LeagueSeasonId = otherSeason.Id, LeagueTierId = destination.Id, PlayerId = player.Id,
                EffectiveFromUtc = DateTimeOffset.UtcNow
            });
            await AssertRejectedAsync(db, 547);

            var third = TestData.Tournament(game);
            third.Slug = "league-invalid-capacity";
            third.Game = null!;
            db.Add(third);
            await db.SaveChangesAsync();
            var overAllocated = NewTier(season.Id, third.Id, 3);
            overAllocated.DirectPlaces = overAllocated.Capacity;
            overAllocated.QualificationPlaces = 1;
            db.Add(overAllocated);
            await AssertRejectedAsync(db, 547);
        });

    [LeagueSqlFact]
    public Task LeagueLocksAreSeasonFirstShareLegacyKeysAndRollBackFailedCommands() =>
        WithDatabaseAsync(async (db, options) =>
        {
            var recorded = new LockCommands();
            await using var recordingContext = new ApplicationDbContext(
                new DbContextOptionsBuilder<ApplicationDbContext>(options).AddInterceptors(recorded).Options);
            var seasonId = Guid.NewGuid();
            var tournamentIds = new[] { Guid.NewGuid(), Guid.NewGuid() }.Order().ToArray();
            var transaction = new SqlServerLeagueTransaction(recordingContext);

            var result = await transaction.ExecuteAsync(seasonId,
                [tournamentIds[1], tournamentIds[0], tournamentIds[1]], async token =>
                {
                    var nested = await transaction.ExecuteAsync<bool>(seasonId, tournamentIds,
                        _ => throw new InvalidOperationException("Nested league operations must be rejected."), token);
                    Assert.False(nested.Succeeded);
                    var legacyNested = await new SqlServerTournamentRegistrationLock(db).ExecuteAsync<bool>(tournamentIds[0],
                        _ => throw new InvalidOperationException("League work must reuse its tournament locks."), token);
                    Assert.False(legacyNested.Succeeded);
                    recordingContext.Games.Add(TestData.Game("Rolled back league fixture"));
                    await recordingContext.SaveChangesAsync(token);
                    return Result<bool>.Failure("Reject the whole command.");
                });
            Assert.False(result.Succeeded);
            Assert.Equal(new[] { $"AlphaMode:LeagueSeason:{seasonId:N}",
                $"AlphaMode:TournamentRegistration:{tournamentIds[0]:N}",
                $"AlphaMode:TournamentRegistration:{tournamentIds[1]:N}" }, recorded.Resources);
            Assert.False(await db.Games.AnyAsync(x => x.Name == "Rolled back league fixture"));

            var legacyFirst = await new SqlServerTournamentRegistrationLock(db).ExecuteAsync<bool>(tournamentIds[0], async token =>
            {
                var reverse = await transaction.ExecuteAsync<bool>(seasonId, tournamentIds,
                    _ => throw new InvalidOperationException("A season lock cannot follow a tournament lock."), token);
                Assert.False(reverse.Succeeded);
                return Result<bool>.Success(true);
            });
            Assert.True(legacyFirst.Succeeded);

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var legacyEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var league = transaction.ExecuteAsync(seasonId, tournamentIds, async token =>
            {
                held.SetResult();
                await release.Task.WaitAsync(token);
                return Result<bool>.Success(true);
            }, deadline.Token);
            await held.Task.WaitAsync(deadline.Token);
            var legacy = new SqlServerTournamentRegistrationLock(db).ExecuteAsync(tournamentIds[0], _ =>
            {
                legacyEntered.SetResult();
                return Task.FromResult(Result<bool>.Success(true));
            }, deadline.Token);
            try
            {
                Assert.NotSame(legacyEntered.Task, await Task.WhenAny(legacyEntered.Task, Task.Delay(150, deadline.Token)));
            }
            finally
            {
                release.TrySetResult();
                var results = await Task.WhenAll(league, legacy);
                Assert.All(results, item => Assert.True(item.Succeeded, item.Error));
            }
        });

    private static LeagueTier NewTier(Guid seasonId, Guid tournamentId, int ordinal) => new()
    {
        LeagueSeasonId = seasonId, TournamentId = tournamentId, Ordinal = ordinal,
        Capacity = 10, AdmissionMode = LeagueAdmissionMode.Hybrid, DirectPlaces = 2, QualificationPlaces = 8,
        ScheduledRosterLockAtUtc = DateTimeOffset.UtcNow.AddDays(7)
    };

    private static async Task AssertRejectedAsync(ApplicationDbContext db, params int[] numbers)
    {
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains(Assert.IsType<SqlException>(error.InnerException).Number, numbers);
        db.ChangeTracker.Clear();
    }

    private static async Task WithDatabaseAsync(Func<ApplicationDbContext, DbContextOptions<ApplicationDbContext>, Task> run, bool useMigrations = false)
    {
        var server = Environment.GetEnvironmentVariable(ServerVariable);
        Assert.True(server is not null && server.StartsWith(@".\", StringComparison.Ordinal),
            "Select a local named SQL Server instance for this disposable test.");
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = server,
            InitialCatalog = $"AlphaModeLeagueFoundationTest_{Guid.NewGuid():N}",
            IntegratedSecurity = true,
            TrustServerCertificate = true,
            ConnectTimeout = 10
        };
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection.ConnectionString).Options;
        await using var db = new ApplicationDbContext(options);
        var created = false;
        try
        {
            if (useMigrations)
            {
                created = true;
                await db.Database.MigrateAsync();
                Assert.Equal(db.Database.GetMigrations(), await db.Database.GetAppliedMigrationsAsync());
                Assert.False(db.Database.HasPendingModelChanges());
            }
            else
            {
                created = await db.Database.EnsureCreatedAsync();
                Assert.True(created);
            }
            await run(db, options);
        }
        finally
        {
            SqlConnection.ClearPool((SqlConnection)db.Database.GetDbConnection());
            if (created) await db.Database.EnsureDeletedAsync();
        }
    }

    private sealed class LeagueSqlFactAttribute : FactAttribute
    {
        public LeagueSqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ServerVariable)))
                Skip = $"Set {ServerVariable} to an approved disposable local SQL Server instance.";
        }
    }

    private sealed class LockCommands : DbCommandInterceptor
    {
        public List<string> Resources { get; } = [];

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("sp_getapplock", StringComparison.Ordinal))
                Resources.Add(Assert.IsType<string>(command.Parameters[0].Value));
            return ValueTask.FromResult(result);
        }
    }
}
