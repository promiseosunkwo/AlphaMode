using System.Security.Claims;
using System.Text.Json;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Dashboards.Services;
using AlphaMode.Application.FootballRankings.Services;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Application.TournamentFixtures.Services;
using AlphaMode.Application.TournamentStandings.Services;
using AlphaMode.Application.TournamentMatches.Requests;
using AlphaMode.Application.TournamentMatches.Services;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Infastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static AlphaMode.Application.Tests.Tournaments.TournamentQualificationSqlServerTests;

namespace AlphaMode.Application.Tests.Tournaments;

public sealed class QualificationCompetitionTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Theory]
    [InlineData(32, 32, 0, 0, 0)]
    [InlineData(33, 32, 1, 31, 1)]
    [InlineData(40, 32, 1, 24, 8)]
    [InlineData(920, 32, 5, 104, 888)]
    [InlineData(1000, 32, 5, 24, 968)]
    [InlineData(10000, 64, 8, 6384, 9936)]
    [InlineData(81, 30, 3, 47, 51)]
    public void RoundSizingReachesTarget(int size, int target, int rounds, int openingByes, int matches)
    {
        var countedRounds = 0;
        var countedMatches = 0;
        while (size > target)
        {
            var advancing = QualificationCompetition.NextEntrantCount(size, target);
            var played = size - advancing;
            var byes = size - 2 * played;
            Assert.InRange(byes, 0, size - 2);
            if (countedRounds == 0)
                Assert.Equal(openingByes, byes);
            countedRounds++;
            countedMatches += played;
            size = advancing;
        }
        Assert.Equal(target, size);
        Assert.Equal(rounds, countedRounds);
        Assert.Equal(matches, countedMatches);
    }

    [QualificationSqlServerFact]
    public async Task DrawResultsAndCorrectionsAreSerializedAndPreserveGlobalStatistics()
    {
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = Environment.GetEnvironmentVariable(ServerVariable),
            InitialCatalog = $"AlphaModeKnockoutTest_{Guid.NewGuid():N}",
            IntegratedSecurity = true,
            TrustServerCertificate = true,
            ConnectTimeout = 10
        };
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection.ConnectionString).Options;
        await using var db = new ApplicationDbContext(options);
        var clock = new TournamentQualificationTests.TestClock();

        try
        {
            await db.Database.MigrateAsync();
            var game = TestData.Game();
            var players = Enumerable.Range(0, 7).Select(i => TestData.Player($"Entrant{i}")).ToArray();
            db.Add(game);
            db.AddRange(players);
            var tournament = SeedTournament(db, game, players, 2, clock.UtcNow, "qualification");
            var shortfall = SeedTournament(db, game, players.Take(2).ToArray(), 2, clock.UtcNow, "shortfall");
            var directTournament = TestData.Tournament(game);
            directTournament.Format = TournamentFormat.League;
            var direct = TestData.Match(game, players[0], players[1], directTournament, MatchStatus.Live);
            direct.Score = null;
            direct.WinnerId = null;
            db.Add(direct);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            Success(await Command((_, matches) => matches.SubmitResultAsync(Score(direct.Id, 2, 0))));
            var directHome = await db.Rankings.AsNoTracking().SingleAsync(r => r.PlayerId == players[0].Id);
            Assert.True(directHome.EloRating > EloCalculator.InitialRating);
            Success(await Command((_, matches) => matches.CorrectResultAsync(Correction(direct.Id, 0, 2))));
            Assert.True((await db.Rankings.AsNoTracking().SingleAsync(r => r.PlayerId == players[0].Id)).EloRating < directHome.EloRating);
            var baseline = await SnapshotAsync(db);
            var sequence = await SequenceAsync(db);

            Assert.False((await Command((qualifiers, _) => qualifiers.PrepareAsync(tournament.Id), admin: false)).Succeeded);
            Assert.All(await Task.WhenAll(
                Command((q, _) => q.PrepareAsync(tournament.Id)),
                Command((q, _) => q.PrepareAsync(tournament.Id))), Success);
            var first = await db.QualificationRounds.AsNoTracking().SingleAsync();
            var opening = await Fixtures(first.Id);
            Assert.Equal(3, opening.Count);
            Assert.All(opening, m => Assert.False(m.IsRanked));
            var assignments = await db.QualificationAssignments.AsNoTracking().Where(a => a.RoundId == first.Id).ToListAsync();
            var bye = Assert.Single(assignments.Where(a => a.MatchId is null));
            Assert.Equal(7, assignments.Select(a => a.RegistrationId).Distinct().Count());
            Assert.Empty(await db.MatchScores.AsNoTracking().Where(s => s.Match.TournamentId == tournament.Id).ToListAsync());
            Assert.False((await Command((_, m) => m.SubmitResultAsync(Score(opening[0].Id, 2, 0)))).Succeeded);
            await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE dbo.Matches SET IsRanked = 1 WHERE Id = {opening[0].Id}"));

            Assert.False((await Command((q, _) => q.PublishAsync(tournament.Id, first.Id))).Succeeded);
            Assert.Equal(TournamentStatus.Upcoming, (await db.Tournaments.AsNoTracking().SingleAsync(t => t.Id == tournament.Id)).Status);
            Assert.Null((await db.QualificationRounds.AsNoTracking().SingleAsync(r => r.Id == first.Id)).PublishedAtUtc);
            clock.UtcNow = tournament.StartDate;
            Assert.All(await Task.WhenAll(
                Command((q, _) => q.PublishAsync(tournament.Id, first.Id)),
                Command((q, _) => q.PublishAsync(tournament.Id, first.Id))), Success);
            Assert.Equal(TournamentStatus.Live, (await db.Tournaments.AsNoTracking().SingleAsync(t => t.Id == tournament.Id)).Status);
            clock.UtcNow = tournament.EndDate.AddDays(1);
            var scores = await Task.WhenAll(
                Command((_, m) => m.SubmitResultAsync(Score(opening[0].Id, 1, 0))),
                Command((_, m) => m.SubmitResultAsync(Score(opening[0].Id, 1, 0))));
            Assert.Single(scores.Where(s => s.Succeeded));
            Success(await Command((_, m) => m.CorrectResultAsync(Correction(opening[0].Id, 3, 1))));
            Success(await Command((q, _) => q.SetDisputeAsync(opening[0].Id, "Verify the video evidence.", false)));
            Success(await Command((_, m) => m.ForfeitMatchAsync(new ForfeitMatchRequest
            {
                MatchId = opening[1].Id, ResultType = MatchResultType.Walkover, Reason = MatchForfeitReason.NoShow,
                ForfeitingPlayerId = opening[1].PlayerOneId, Notes = "Entrant did not arrive."
            })));
            var excluded = assignments.Single(a => a.MatchId == opening[2].Id && a.MatchSide == 1);
            Success(await Command((q, _) => q.ExcludeAsync(tournament.Id, excluded.RegistrationId, true, "Eligibility decision recorded.")));
            Assert.Single(await db.QualificationRounds.AsNoTracking().ToListAsync());
            Success(await Command((q, _) => q.SetDisputeAsync(opening[0].Id, "The video confirms the result.", true)));
            var prepared = await db.QualificationRounds.AsNoTracking().SingleAsync(r => r.Number == 2);
            Success(await Command((_, m) => m.CorrectResultAsync(Correction(opening[0].Id, 1, 3))));
            var second = await db.QualificationRounds.AsNoTracking().SingleAsync(r => r.Number == 2);
            Assert.NotEqual(prepared.Id, second.Id);
            var advancing = await db.QualificationAssignments.AsNoTracking().Where(a => a.RoundId == second.Id)
                .Select(a => a.RegistrationId).ToListAsync();
            Assert.Contains(bye.RegistrationId, advancing);
            Assert.DoesNotContain(excluded.RegistrationId, advancing);
            Assert.Contains(assignments.Single(a => a.MatchId == opening[0].Id && a.MatchSide == 2).RegistrationId, advancing);

            Success(await Command((q, _) => q.PublishAsync(tournament.Id, second.Id)));
            Assert.False((await Command((_, m) => m.CorrectResultAsync(Correction(opening[0].Id, 4, 0)))).Succeeded);
            foreach (var match in await Fixtures(second.Id))
                Success(await Command((_, m) => m.SubmitResultAsync(Score(match.Id, 2, 0))));
            Success(await Command((q, _) => q.PrepareAsync(tournament.Id)));
            var finalists = await db.TournamentStageParticipants.AsNoTracking()
                .Where(p => p.Stage.TournamentId == tournament.Id && p.Stage.Kind == TournamentStageKind.Championship).ToListAsync();
            Assert.Equal(2, finalists.Count);
            Assert.All(finalists, f =>
            {
                Assert.Equal(first.StageId, f.QualifiedFromStageId);
                Assert.Equal(second.Id, f.QualifiedInRoundId);
            });
            Assert.Equal(5, await db.Matches.CountAsync(m => m.TournamentId == tournament.Id));
            Assert.Equal(3, await db.MatchScores.CountAsync(s => s.Match.TournamentId == tournament.Id));
            Assert.Contains(await db.AuditLogs.Select(x => x.Action).ToListAsync(), a => a == "QualificationPreparedRoundSuperseded");

            var shortRegistration = await db.TournamentRegistrations.Where(r => r.TournamentId == shortfall.Id).Select(r => r.Id).FirstAsync();
            Success(await Command((q, _) => q.ExcludeAsync(shortfall.Id, shortRegistration, false, "Registered entrant withdrew.")));
            Success(await Command((q, _) => q.PrepareAsync(shortfall.Id)));
            Assert.Equal(1, await db.TournamentStages.Where(s => s.TournamentId == shortfall.Id &&
                s.Kind == TournamentStageKind.Qualification).Select(s => s.QualificationShortfall).SingleAsync());

            var played = await db.Matches.AsNoTracking().Include(m => m.Score).SingleAsync(m => m.Id == opening[0].Id);
            Assert.Equal(1, played.Score!.PlayerOneScore);
            // A caller cannot bypass legacy protection by detaching and changing classification fields.
            played.IsRanked = true;
            played.QualificationStageId = null;
            var processor = new MatchResultProcessor(db, new AlphaModeStandingService(db));
            Assert.False((await processor.ProcessAsync(played, 2, 0)).Succeeded);
            Assert.False((await processor.ReverseAsync(played)).Succeeded);
            var standingService = new AlphaModeStandingService(db);
            Assert.False((await standingService.ApplyResultAsync(played, 2, 0)).Succeeded);
            Assert.False((await standingService.ApplyForfeitAsync(played)).Succeeded);
            Success(await new FootballRatingService(db).ApplyMatchAsync(played));
            await db.SaveChangesAsync();
            Assert.Equal(sequence, await SequenceAsync(db));
            Assert.Equal(baseline, await SnapshotAsync(db));
            Assert.Equal(TournamentStatus.Live, (await db.Tournaments.AsNoTracking().SingleAsync(t => t.Id == tournament.Id)).Status);

            const string qualificationMigration = "20261209202820_AddKnockoutQualification";
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(qualificationMigration);
            var before = await HistoricalSnapshotAsync(db);
            await migrator.MigrateAsync();
            var after = await HistoricalSnapshotAsync(db);
            Assert.Equal(before, after);
            foreach (var entry in after)
                output.WriteLine($"Historical pre/post {entry}");

            var championship = await db.TournamentStages.SingleAsync(s => s.Id == finalists[0].StageId);
            var firstRegistration = finalists[0].RegistrationId;
            var secondRegistration = finalists[1].RegistrationId;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.TournamentStageParticipants SET ChampionshipSeed = 1
                WHERE StageId = {championship.Id} AND RegistrationId = {firstRegistration};
                """);
            await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.TournamentStageParticipants SET ChampionshipSeed = 1
                WHERE StageId = {championship.Id} AND RegistrationId = {secondRegistration};
                """));

            db.ChampionshipRounds.Add(new ChampionshipRound
            {
                StageId = championship.Id, TournamentId = tournament.Id, Number = 1
            });
            await db.SaveChangesAsync();
            var node = new ChampionshipBracketNode
            {
                Id = Guid.NewGuid(), StageId = championship.Id, TournamentId = tournament.Id,
                RoundNumber = 1, Position = 1, FirstRegistrationId = firstRegistration, SecondRegistrationId = secondRegistration
            };
            db.ChampionshipBracketNodes.Add(node);
            await db.SaveChangesAsync();
            Assert.NotEmpty(node.Version);
            var otherVersion = node.Version.ToArray();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.ChampionshipBracketNodes SET Position = 2 WHERE Id = {node.Id}");
            node.Position = 3;
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
            db.ChangeTracker.Clear();
            Assert.NotEqual(otherVersion, (await db.ChampionshipBracketNodes.AsNoTracking().SingleAsync()).Version);
            await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.ChampionshipBracketNodes (Id, TournamentId, StageId, RoundNumber, Position, FirstRegistrationId)
                VALUES ({Guid.NewGuid()}, {tournament.Id}, {championship.Id}, 1, 2, {firstRegistration});
                """));
            await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.Matches SET ChampionshipStageId = {championship.Id}, ChampionshipNodeId = {node.Id}
                WHERE Id = {opening[0].Id};
                """));

            var otherStage = await db.TournamentStages.AsNoTracking()
                .SingleAsync(s => s.TournamentId == shortfall.Id && s.Kind == TournamentStageKind.Championship);
            await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.ChampionshipRounds (TournamentId, StageId, Number)
                VALUES ({tournament.Id}, {otherStage.Id}, 2);
                """));
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.ChampionshipRounds (TournamentId, StageId, Number)
                VALUES ({tournament.Id}, {championship.Id}, 2);
                """);
            await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.ChampionshipBracketNodes
                    (Id, TournamentId, StageId, RoundNumber, Position, FirstPredecessorId, SecondPredecessorId)
                VALUES ({Guid.NewGuid()}, {tournament.Id}, {championship.Id}, 2, 1, {node.Id}, {Guid.NewGuid()});
                """));

            var ownedMatch = new Match
            {
                Id = Guid.NewGuid(), TournamentId = tournament.Id, GameId = game.Id,
                Type = AlphaMode.Domain.Enums.MatchType.Tournament, Status = MatchStatus.Pending,
                ChampionshipStageId = championship.Id, ChampionshipNodeId = node.Id, RoundNumber = 1
            };
            db.Matches.Add(ownedMatch);
            await db.SaveChangesAsync();
            await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.Matches
                    (Id, TournamentId, GameId, [Type], IsRanked, RoundNumber, [Status], ResultType, CreatedDate,
                    ChampionshipStageId, ChampionshipNodeId)
                VALUES ({Guid.NewGuid()}, {tournament.Id}, {game.Id}, 1, 0, 1, {(int)MatchStatus.Pending}, 0, {clock.UtcNow},
                    {championship.Id}, {node.Id});
                """));


            var raceTournament = SeedTournament(db, game, players.Take(3).ToArray(), 2, clock.UtcNow, "publication-race");
            await db.SaveChangesAsync();
            Success(await Command((q, _) => q.PrepareAsync(raceTournament.Id)));
            var raceRound = await db.QualificationRounds.AsNoTracking().SingleAsync(r => r.TournamentId == raceTournament.Id);
            clock.UtcNow = raceTournament.EndDate.AddMinutes(1);

            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER dbo.RejectQualificationPublication ON dbo.AuditLogs AFTER INSERT AS
                IF EXISTS (SELECT 1 FROM inserted WHERE [Action] = 'QualificationRoundPublished')
                    THROW 51002, 'Injected publication failure.', 1;
                """);
            try
            {
                Assert.False((await Command((q, _) => q.PublishAsync(raceTournament.Id, raceRound.Id))).Succeeded);
                Assert.Null((await db.QualificationRounds.AsNoTracking().SingleAsync(r => r.Id == raceRound.Id)).PublishedAtUtc);
                Assert.Equal(TournamentStatus.Upcoming, (await db.Tournaments.AsNoTracking().SingleAsync(t => t.Id == raceTournament.Id)).Status);
            }
            finally
            {
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER dbo.RejectQualificationPublication");
            }

            await using var cancellationDb = new ApplicationDbContext(options);
            var lifecycle = new TournamentLifecycleService(cancellationDb, new TournamentReadinessService(cancellationDb),
                new QualificationOptions(true), new SqlServerTournamentRegistrationLock(cancellationDb), TestActor.Admin);
            var outcomes = await Task.WhenAll(
                Command((q, _) => q.PublishAsync(raceTournament.Id, raceRound.Id)),
                lifecycle.CancelAsync(raceTournament.Id));
            Assert.Single(outcomes.Where(r => r.Succeeded));
            var raceParent = await db.Tournaments.AsNoTracking().SingleAsync(t => t.Id == raceTournament.Id);
            var published = (await db.QualificationRounds.AsNoTracking().SingleAsync(r => r.Id == raceRound.Id)).PublishedAtUtc;
            Assert.Equal(outcomes[0].Succeeded ? TournamentStatus.Live : TournamentStatus.Cancelled, raceParent.Status);
            Assert.Equal(outcomes[0].Succeeded, published.HasValue);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }

        async Task<Result> Command(Func<QualificationCompetition, TournamentMatchService, Task<Result>> run, bool admin = true)
        {
            await using var context = new ApplicationDbContext(options);
            var qualification = new QualificationCompetition(context, new SqlServerTournamentRegistrationLock(context),
                new QualificationOptions(true), clock, new Actor(admin));
            var standings = new AlphaModeStandingService(context);
            return await run(qualification, new TournamentMatchService(context, new MatchResultProcessor(context, standings),
                new ApplicationTransaction(context), standings, new FootballRatingService(context), qualification, actor: TestActor.Admin));
        }

        Task<List<Match>> Fixtures(Guid roundId) => db.Matches.AsNoTracking()
            .Where(m => m.QualificationRoundId == roundId).OrderBy(m => m.QualificationSlot).ToListAsync();
    }

    [QualificationSqlServerFact]
    public async Task OpeningDrawsUsePersistedByesAndPagePublishedFixturesAtScale()
    {
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = Environment.GetEnvironmentVariable(ServerVariable),
            InitialCatalog = $"AlphaModeKnockoutVolumeTest_{Guid.NewGuid():N}",
            IntegratedSecurity = true, TrustServerCertificate = true, ConnectTimeout = 10
        };
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection.ConnectionString).Options;
        await using var db = new ApplicationDbContext(options);
        var clock = new TournamentQualificationTests.TestClock();
        try
        {
            await db.Database.MigrateAsync();
            var game = TestData.Game();
            var players = Enumerable.Range(0, 10000).Select(i => TestData.Player($"Volume{i}")).ToArray();
            db.Add(game);
            db.AddRange(players);
            await db.SaveChangesAsync();

            foreach (var (size, target, matches, byes) in new[]
            {
                (32, 32, 0, 0), (33, 32, 1, 31), (40, 32, 8, 24), (920, 32, 408, 104),
                (1000, 32, 488, 24), (10000, 64, 1808, 6384)
            })
            {
                var tournament = SeedTournament(db, game, players.Take(size).ToArray(), target, clock.UtcNow, $"volume-{size}");
                await db.SaveChangesAsync();
                var qualificationOptions = new QualificationOptions(true);
                var engine = new QualificationCompetition(db, new SqlServerTournamentRegistrationLock(db),
                    qualificationOptions, clock, new Actor(true));
                Success(await engine.PrepareAsync(tournament.Id));
                if (matches == 0)
                {
                    Assert.Equal(target, await db.TournamentStageParticipants.CountAsync(p => p.Stage.TournamentId == tournament.Id &&
                        p.Stage.Kind == TournamentStageKind.Championship && p.QualifiedFromStageId != null && p.QualifiedInRoundId == null));
                    Assert.False(await db.QualificationRounds.AnyAsync(r => r.TournamentId == tournament.Id));
                    Assert.Equal(TournamentStatus.Upcoming, await db.Tournaments.Where(t => t.Id == tournament.Id).Select(t => t.Status).SingleAsync());
                    continue;
                }

                var draw = await db.QualificationRounds.AsNoTracking().SingleAsync(r => r.TournamentId == tournament.Id);
                var assignments = db.QualificationAssignments.AsNoTracking().Where(a => a.RoundId == draw.Id);
                Assert.Equal(size, await assignments.CountAsync());
                Assert.Equal(size, await assignments.Select(a => a.Position).Distinct().CountAsync());
                Assert.Equal(byes, await assignments.CountAsync(a => a.MatchId == null));
                Assert.False(await db.MatchScores.AnyAsync(s => s.Match.TournamentId == tournament.Id));

                var reader = new TournamentFixtureService(db, new TournamentStandingsQueryService(db), qualificationOptions);
                Assert.Equal(0, (await reader.GetPageAsync(tournament.Id, 1, 20, publicOnly: true)).Value!.MatchCount);
                if (size == 40)
                {
                    var admin = await RenderPanel(tournament.Id, new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.Role, "Admin")], "test")), management: true);
                    Assert.Contains("Publish round", admin);
                    Assert.Contains("(prepared)", admin);
                    var withheld = await RenderPanel(tournament.Id, new ClaimsPrincipal(new ClaimsIdentity()), management: true);
                    Assert.Contains("No qualification rounds are available yet.", withheld);
                    Assert.DoesNotContain("Publish round", withheld);
                }
                clock.UtcNow = tournament.StartDate;
                Success(await engine.PublishAsync(tournament.Id, draw.Id));
                if (size == 40)
                {
                    var personal = await RenderPanel(tournament.Id, new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, players[0].UserId)], "test")), personal: true);
                    Assert.Contains(players[0].GamerTag, personal);
                    Assert.Contains("(you)", personal);
                    Assert.DoesNotContain("Disqualify", personal);
                }
                var visible = (await reader.GetPageAsync(tournament.Id, 1, 20, publicOnly: true)).Value!;
                Assert.Equal(matches, visible.MatchCount);
                Assert.Equal(Math.Min(20, matches), visible.Rounds.Sum(r => r.Matches.Count));
                Assert.False((await new TournamentFixtureService(db, new TournamentStandingsQueryService(db))
                    .GetPageAsync(tournament.Id, 1, 20, publicOnly: true)).Succeeded);

                if (size > 40)
                    continue;
                var fixtures = await db.Matches.AsNoTracking().Where(m => m.QualificationRoundId == draw.Id).ToListAsync();
                foreach (var fixture in fixtures)
                {
                    if (size == 33)
                    {
                        Success((await engine.ForfeitAsync(new ForfeitMatchRequest
                        {
                            MatchId = fixture.Id, ResultType = MatchResultType.DoubleForfeit,
                            Reason = MatchForfeitReason.NoShow, Notes = "Neither scheduled entrant attended."
                        }, default))!);
                    }
                    else
                    {
                        Success((await engine.SubmitAsync(Score(fixture.Id, 2, 0), default))!);
                    }
                }

                var finalistCount = await db.TournamentStageParticipants.CountAsync(p => p.Stage.TournamentId == tournament.Id &&
                    p.Stage.Kind == TournamentStageKind.Championship);
                if (size == 33)
                {
                    Assert.Equal(0, finalistCount);
                    Assert.Null(await db.Matches.Where(m => m.QualificationRoundId == draw.Id).Select(m => m.WinnerId).SingleAsync());
                    Assert.Equal(1, await db.TournamentStages.Where(s => s.Id == draw.StageId)
                        .Select(s => s.QualificationShortfall).SingleAsync());
                }
                else
                {
                    Assert.Equal(target, finalistCount);
                }
            }
            Assert.Empty(await db.FootballRatingHistories.ToListAsync());
            Assert.Empty(await db.Rankings.ToListAsync());
            Assert.Empty(await db.TournamentStandings.ToListAsync());
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }

        async Task<string> RenderPanel(Guid tournamentId, ClaimsPrincipal principal, bool management = false, bool personal = false)
        {
            await using var provider = new ServiceCollection().AddLogging()
                .AddSingleton<AuthenticationStateProvider>(new Authentication(principal))
                .AddSingleton(new QualificationOptions(true))
                .AddSingleton<IQualificationAdministrator>(new Actor(false))
                .AddSingleton<TimeProvider>(clock)
                .AddScoped(_ => new ApplicationDbContext(options))
                .AddScoped<IApplicationDbContext>(s => s.GetRequiredService<ApplicationDbContext>())
                .AddScoped<AlphaMode.Application.PlayerTournamentRegistrations.Interfaces.ITournamentRegistrationLock,
                    SqlServerTournamentRegistrationLock>()
                .AddScoped<QualificationCompetition>()
                .BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            await using var renderer = new HtmlRenderer(scope.ServiceProvider, NullLoggerFactory.Instance);
            return await renderer.Dispatcher.InvokeAsync(async () =>
            {
                var panel = await renderer.RenderComponentAsync<QualificationPanel>(ParameterView.FromDictionary(
                    new Dictionary<string, object?>
                    {
                        [nameof(QualificationPanel.TournamentId)] = tournamentId,
                        [nameof(QualificationPanel.Management)] = management,
                        [nameof(QualificationPanel.Personal)] = personal
                    }));
                return panel.ToHtmlString();
            });
        }
    }

    private static async Task<string[]> HistoricalSnapshotAsync(ApplicationDbContext db)
    {
        var tables = new[] { "Tournaments", "TournamentRegistrations", "Players", "Matches", "MatchScores", "TournamentStages", "TournamentStageParticipants",
            "QualificationRounds", "QualificationAssignments", "QualificationExclusions", "Rankings", "FootballRatingHistories" };
        var snapshot = new List<string>();
        foreach (var table in tables)
        {
            var rows = await db.Database.SqlQuery<string>($"""
                DECLARE @table nvarchar(257) = N'dbo.' + QUOTENAME({table});
                DECLARE @columns nvarchar(max), @order nvarchar(max), @sql nvarchar(max);
                SELECT @columns = STRING_AGG(QUOTENAME(name), ',') WITHIN GROUP (ORDER BY column_id)
                FROM sys.columns WHERE object_id = OBJECT_ID(@table)
                AND name NOT IN ('ChampionshipStageId','ChampionshipNodeId','ChampionshipDispute','ChampionshipDrawPreparedAtUtc',
                    'ChampionshipDrawVersion','ChampionConfirmedAtUtc','ChampionRegistrationId','ChampionshipSeed');
                SELECT @order = STRING_AGG(QUOTENAME(c.name), ',') WITHIN GROUP (ORDER BY ic.key_ordinal)
                FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                WHERE i.object_id = OBJECT_ID(@table) AND i.is_primary_key = 1;
                SET @sql = N'SELECT CONCAT(COUNT_BIG(*), '':'', CONVERT(varchar(64), HASHBYTES(''SHA2_256'',
                    (SELECT ' + @columns + ' FROM ' + @table + ' ORDER BY ' + @order + ' FOR JSON PATH, INCLUDE_NULL_VALUES)), 2)) AS [Value]
                    FROM ' + @table + ';';
                EXEC sp_executesql @sql;
                """).ToListAsync();
            snapshot.Add($"{table} {Assert.Single(rows)}");
        }
        return snapshot.ToArray();
    }


    private sealed class Authentication(ClaimsPrincipal principal) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(principal));
    }

    private static Tournament SeedTournament(ApplicationDbContext db, Game game, Player[] players, int target,
        DateTime now, string slug)
    {
        var tournament = TestData.Tournament(game, TournamentStatus.Upcoming);
        tournament.Slug = slug;
        tournament.Game = null!;
        tournament.EntryMode = TournamentEntryMode.TournamentWithQualifiers;
        tournament.RegistrationOpenDate = now.AddDays(-4);
        tournament.RegistrationDeadline = now.AddDays(-2);
        tournament.CheckInOpensUtc = now.AddDays(-1);
        tournament.CheckInClosesUtc = now;
        tournament.StartDate = now.AddDays(1);
        tournament.EndDate = now.AddDays(2);
        var stage = new TournamentStage
        {
            Ordinal = 1, TournamentId = tournament.Id, Kind = TournamentStageKind.Qualification,
            Format = TournamentFormat.SingleElimination, RosterLockedAtUtc = now
        };
        tournament.Stages.Add(stage);
        tournament.Stages.Add(new TournamentStage
        {
            Ordinal = 2, Kind = TournamentStageKind.Championship, Format = TournamentFormat.SingleElimination, RequiredEntrants = target
        });
        foreach (var player in players)
        {
            var registration = new AlphaMode.Domain.Entities.TournamentRegistration
            {
                TournamentId = tournament.Id, PlayerId = player.Id, Status = TournamentRegistrationStatus.CheckedIn, CheckedInAt = now.AddHours(-1)
            };
            db.TournamentRegistrations.Add(registration);
            stage.Participants.Add(new TournamentStageParticipant
            {
                TournamentId = tournament.Id, Registration = registration
            });
        }
        db.Tournaments.Add(tournament);
        return tournament;
    }

    private static SubmitMatchResultRequest Score(Guid match, int one, int two) => new()
        { MatchId = match, PlayerOneScore = one, PlayerTwoScore = two };
    private static CorrectMatchResultRequest Correction(Guid match, int one, int two) => new()
        { MatchId = match, PlayerOneScore = one, PlayerTwoScore = two, Reason = "Verified match recording." };
    private static void Success(Result result) => Assert.True(result.Succeeded, result.Error);
    private static Task<long> SequenceAsync(ApplicationDbContext db) =>
        db.Database.SqlQueryRaw<long>("SELECT CAST(current_value AS bigint) AS Value FROM sys.sequences WHERE name = 'FootballRatingSequence'").SingleAsync();

    private static async Task<string> SnapshotAsync(ApplicationDbContext db)
    {
        var dashboard = new DashboardQueryService(db, new RankingQueryService(db));
        var users = await db.Players.OrderBy(p => p.Id).Select(p => p.UserId).ToListAsync();
        var aggregates = new List<object>();
        foreach (var user in users)
        {
            var result = (await dashboard.GetUserDashboardAsync(user)).Value!;
            aggregates.Add(new { result.MatchesPlayed, result.Wins, result.Draws, result.Losses });
        }
        return JsonSerializer.Serialize(new
        {
            Rankings = await db.Rankings.AsNoTracking().OrderBy(r => r.Id).ToListAsync(),
            History = await db.FootballRatingHistories.AsNoTracking().OrderBy(h => h.Id).ToListAsync(),
            Standings = await db.TournamentStandings.AsNoTracking().OrderBy(s => s.Id).ToListAsync(),
            Career = await db.Players.OrderBy(p => p.Id).Select(p => new { p.Wins, p.Draws, p.Losses }).ToListAsync(),
            Dashboards = aggregates
        });
    }

    private sealed class Actor(bool admin) : IQualificationAdministrator
    {
        public Task<string?> GetAdministratorIdAsync() => Task.FromResult(admin ? "integration-admin" : null);
    }
}
