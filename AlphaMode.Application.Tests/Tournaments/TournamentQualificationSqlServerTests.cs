using AlphaMode.Application.Tests.Support;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Infastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static AlphaMode.Application.Tests.Tournaments.TournamentQualificationTests;

namespace AlphaMode.Application.Tests.Tournaments;

public sealed class TournamentQualificationSqlServerTests
{
    internal const string ServerVariable = "ALPHAMODE_QUALIFICATION_TEST_SQL_SERVER";

    [QualificationSqlServerFact]
    public async Task MigrationAndLockedWrites_EnforceOwnershipUniquenessAndConcurrentRosterConsistency()
    {
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = Environment.GetEnvironmentVariable(ServerVariable),
            InitialCatalog = $"AlphaModeQualificationTest_{Guid.NewGuid():N}",
            IntegratedSecurity = true,
            TrustServerCertificate = true,
            ConnectTimeout = 10
        };
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection.ConnectionString).Options;
        var clock = new TestClock();
        await using var database = new ApplicationDbContext(options);

        async Task<T> WithServicesAsync<T>(Func<TournamentQualificationTests.Services, Task<T>> run)
        {
            await using var scope = new ApplicationDbContext(options);
            return await run(new TournamentQualificationTests.Services(scope, new SqlServerTournamentRegistrationLock(scope), clock));
        }

        try
        {
            const string predecessor = "20261111170000_AddFootballRatingSequence";
            var migrator = database.GetService<IMigrator>();
            await migrator.MigrateAsync(predecessor);

            var legacy = Guid.NewGuid();
            var game = Guid.NewGuid();
            await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.Games (Id, Name, Slug, Version, Platform, IsActive, CreatedDate)
                VALUES ({game}, N'Test game', N'test-game', N'1', N'PC', 1, {clock.UtcNow});
                INSERT INTO dbo.Tournaments
                    (Id, Name, Description, GameId, Format, StartDate, EndDate, EntryFee, MaxPlayers, Legs,
                     PointsForWin, PointsForDraw, PointsForLoss, Slug, Status, CreatedDate)
                VALUES ({legacy}, N'Legacy tournament', N'Legacy', {game}, 1, {clock.UtcNow}, {clock.UtcNow.AddDays(1)},
                        0, 16, 1, 3, 1, 0, N'legacy-tournament', 0, {clock.UtcNow});
                """);
            var legacyMatch = new Match
            {
                Id = Guid.NewGuid(), TournamentId = legacy, GameId = game, RoundNumber = 1,
                Status = MatchStatus.Completed, Type = AlphaMode.Domain.Enums.MatchType.Tournament,
                Score = new MatchScore { Id = Guid.NewGuid(), PlayerOneScore = 2, PlayerTwoScore = 1 }
            };
            await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.Matches (Id, TournamentId, GameId, Type, IsRanked, RoundNumber, Status, ResultType, CreatedDate)
                VALUES ({legacyMatch.Id}, {legacy}, {game}, {(int)legacyMatch.Type}, 1, 1, {(int)legacyMatch.Status}, 0, {clock.UtcNow});
                INSERT INTO dbo.MatchScores (Id, MatchId, PlayerOneScore, PlayerTwoScore, WentToExtraTime, CreatedDate)
                VALUES ({Guid.NewGuid()}, {legacyMatch.Id}, 2, 1, 0, {clock.UtcNow});
                """);
            await database.Database.MigrateAsync();
            var preserved = await database.Matches.AsNoTracking().Include(m => m.Score).SingleAsync();
            Assert.Equal(legacyMatch.Id, preserved.Id);
            Assert.Equal(2, preserved.Score!.PlayerOneScore);
            Assert.Equal(1, preserved.Score.PlayerTwoScore);
            var legacyTournament = await database.Tournaments.AsNoTracking().SingleAsync(t => t.Id == legacy);
            Assert.Equal(TournamentEntryMode.DirectEntry, legacyTournament.EntryMode);
            Assert.Equal(16, legacyTournament.MaxPlayers);
            Assert.Null(legacyTournament.CheckInOpensUtc);

            var one = TestData.Player("First");
            one.User.NormalizedUserName = one.User.UserName!.ToUpperInvariant();
            var two = TestData.Player("Second");
            two.User.NormalizedUserName = two.User.UserName!.ToUpperInvariant();
            database.AddRange(one, two);
            await database.SaveChangesAsync();

            var staged = await WithServicesAsync(s => s.CreateAsync(game));
            var other = await WithServicesAsync(s => s.CreateAsync(game));
            await database.Tournaments.Where(t => t.Id == staged || t.Id == other)
                .ExecuteUpdateAsync(update => update.SetProperty(t => t.Status, TournamentStatus.RegistrationOpen));
            var race = await Task.WhenAll(
                WithServicesAsync(s => s.RegisterAsync(staged, one.Id)),
                WithServicesAsync(s => s.RegisterAsync(staged, one.Id)));
            var registrationId = Assert.Single(race.Where(r => r.Succeeded)).Value!.Id;
            Assert.Equal(1, await database.TournamentRegistrations.CountAsync(r => r.TournamentId == staged));
            var second = (await WithServicesAsync(s => s.RegisterAsync(staged, two.Id))).Value!.Id;
            var foreignRegistration = (await WithServicesAsync(s => s.RegisterAsync(other, one.Id))).Value!.Id;

            var tournament = await database.Tournaments.AsNoTracking().SingleAsync(t => t.Id == staged);
            clock.UtcNow = DateTime.SpecifyKind(tournament.CheckInOpensUtc!.Value, DateTimeKind.Utc);
            Assert.All(await Task.WhenAll(
                WithServicesAsync(s => s.Admin.PlayerCheckInAsync(registrationId, one.UserId)),
                WithServicesAsync(s => s.Registration.PlayerCheckInAsync(registrationId, one.UserId))),
                result => Assert.True(result.Succeeded, result.Error));
            Assert.Equal(clock.UtcNow, await database.TournamentRegistrations.Where(r => r.Id == registrationId).Select(r => r.CheckedInAt).SingleAsync());
            Assert.True((await WithServicesAsync(s => s.Admin.CheckInAsync(second))).Succeeded);

            clock.UtcNow = DateTime.SpecifyKind(tournament.CheckInClosesUtc!.Value, DateTimeKind.Utc);
            var late = WithServicesAsync(s => s.Admin.CheckInAsync(foreignRegistration));
            var removal = WithServicesAsync(s => s.Registration.WithdrawAsync(second));
            var lockOne = WithServicesAsync(s => s.Rosters.LockAsync(staged));
            var lockTwo = WithServicesAsync(s => s.Rosters.LockAsync(staged));
            await Task.WhenAll(late, removal, lockOne, lockTwo);
            Assert.False((await late).Succeeded);
            Assert.True((await lockOne).Succeeded, (await lockOne).Error);
            Assert.True((await lockTwo).Succeeded, (await lockTwo).Error);
            var expected = (await removal).Succeeded ? 1 : 2;
            Assert.Equal(expected, (await lockOne).Value);
            Assert.Equal(expected, (await lockTwo).Value);
            Assert.Equal(expected, await database.TournamentStageParticipants.CountAsync());
            var stage = await database.TournamentStages.AsNoTracking().SingleAsync(s => s.TournamentId == staged &&
                s.Kind == TournamentStageKind.Qualification);
            await Assert.ThrowsAsync<SqlException>(() => database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.TournamentStageParticipants (TournamentId, StageId, RegistrationId)
                VALUES ({staged}, {stage.Id}, {registrationId});
                """));
            await Assert.ThrowsAsync<SqlException>(() => database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.TournamentStageParticipants (TournamentId, StageId, RegistrationId)
                VALUES ({staged}, {stage.Id}, {foreignRegistration});
                """));
            await Assert.ThrowsAsync<SqlException>(() => database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.TournamentStages (Id,TournamentId,Ordinal,Kind,Format,CreatedDate)
                VALUES ({Guid.NewGuid()},{staged},1,1,1,{clock.UtcNow});
                """));
            var paged = (await WithServicesAsync(s => s.Admin.GetAdminTournamentParticipantsAsync(staged, 9, 10))).Value!;
            Assert.Equal(1, paged.ParticipantPage.Page);
            Assert.Equal(2, paged.ParticipantPage.TotalCount);
            Assert.Equal(expected, paged.Tournament.RosterCount);
            Assert.Equal(legacyMatch.Id, (await database.Matches.AsNoTracking().SingleAsync()).Id);
            var rollback = await Assert.ThrowsAsync<SqlException>(() => migrator.MigrateAsync(predecessor));
            Assert.Equal(51001, rollback.Number);
            Assert.Equal(expected, await database.TournamentStageParticipants.CountAsync());
            Assert.Empty(await database.FootballRatingHistories.ToListAsync());
        }
        finally
        {
            // The catalog is generated above and never supplied by configuration.
            await database.Database.EnsureDeletedAsync();
        }
    }

    internal sealed class QualificationSqlServerFactAttribute : FactAttribute
    {
        public QualificationSqlServerFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ServerVariable)))
                Skip = $"Set {ServerVariable} to run against a uniquely named disposable SQL Server catalog.";
        }
    }
}
