using System.Security.Cryptography;
using System.Text.Json;
using AlphaMode.Application.FootballRankings.Services;
using AlphaMode.Application.FootballRankings.Interfaces;
using AlphaMode.Application.Tests.Support;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AlphaMode.Application;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;
using Xunit.Abstractions;
using static AlphaMode.Application.Tests.Tournaments.TournamentQualificationSqlServerTests;

namespace AlphaMode.Application.Tests.Tournaments;

public sealed class ChampionshipCompetitionSqlServerTests(ITestOutputHelper output) : IAsyncLifetime
{
    [QualificationSqlServerFact]
    public async Task DrawsAndRounds_PreserveQualificationAndRatingDataAcrossSupportedSizes()
    {
        var settings = CreateOptions();
        await using var db = new ApplicationDbContext(settings);
        var clock = new TournamentQualificationTests.TestClock();
        try
        {
            await db.Database.MigrateAsync();
            var game = TestData.Game();
            var players = Enumerable.Range(1, 128).Select(i => TestData.Player($"Finalist-{i}")).ToArray();
            db.Add(game);
            db.AddRange(players);
            var historicalGame = TestData.Game();
            historicalGame.Slug = "historical-rating-game";
            db.Add(historicalGame);
            var direct = TestData.Tournament(historicalGame, TournamentStatus.Live);
            var directMatch = TestData.Match(historicalGame, players[0], players[1], direct, MatchStatus.Live);
            directMatch.Score = null;
            directMatch.WinnerId = null;
            db.Matches.Add(directMatch);
            await db.SaveChangesAsync();
            await using (var directContext = new ApplicationDbContext(settings))
                Success(await MatchService(directContext).SubmitResultAsync(new SubmitMatchResultRequest
                {
                    MatchId = directMatch.Id, PlayerOneScore = 2, PlayerTwoScore = 0
                }));

            var published = new ChampionshipQueryService(db, new QualificationOptions(true));
            var dashboard = new AlphaMode.Application.Dashboards.Services.DashboardQueryService(db, new RankingQueryService(db));
            foreach (var (count, target) in new[] { (2, 2), (16, 16), (24, 24), (32, 32), (128, 128), (40, 32), (64, 16) })
            {
                var tournament = await SeedAndQualifyAsync(db, clock, game.Id, players.Take(count).ToArray(), target);
                var id = tournament.Id;
                var phaseTwo = Open(db, clock);
                var historicalBefore = await HistoricalAsync(db, id, directMatch.Id, historicalGame.Id);
                await using var a = new ApplicationDbContext(settings);
                await using var b = new ApplicationDbContext(settings);
                var one = Open(a, clock);
                var two = Open(b, clock);
                if (count == target)
                    Assert.Equal(TournamentStatus.Upcoming, await db.Tournaments.AsNoTracking().Where(t => t.Id == id).Select(t => t.Status).SingleAsync());
                Assert.All(await Task.WhenAll(one.DrawAsync(id), two.DrawAsync(id)), Success);

                var capacity = 2;
                while (capacity < target) capacity *= 2;
                var overview = (await phaseTwo.GetAdminAsync(id)).Value!;
                Assert.Equal(capacity - 1, overview.Rounds.Sum(r => r.Nodes.Count));
                Assert.Equal(capacity - target, overview.Rounds[0].Nodes.Count(n => n.Bye));
                Assert.All(overview.Rounds.SelectMany(r => r.Nodes).Where(n => n.Bye), n => Assert.Null(n.MatchId));
                Assert.Equal(Enumerable.Range(1, target), overview.Finalists.Select(x => x.Seed!.Value).Order());
                if (overview.Rounds.Count > 1)
                    Assert.False((await phaseTwo.PublishAsync(id, 2)).Succeeded);
                Assert.All(overview.Rounds, r => Assert.Null(r.PublishedAtUtc));
                var draftMatch = overview.Rounds[0].Nodes.First(x => x.MatchId.HasValue).MatchId!.Value;
                Assert.False((await MatchService(db).GetByIdAsync(draftMatch)).Succeeded);
                var anonymousDraft = (await published.GetAsync(id))!;
                Assert.Empty(anonymousDraft.Rounds);
                Assert.Null(anonymousDraft.ViewerFinalistId);
                var member = overview.Finalists[0];
                var finalist = await db.TournamentRegistrations.AsNoTracking().Where(r => r.Id == member.RegistrationId)
                    .Select(r => new { r.PlayerId, r.Player.UserId }).SingleAsync();
                var personalDraft = (await published.GetAsync(id, finalist.UserId))!;
                Assert.Equal(finalist.PlayerId, personalDraft.ViewerFinalistId);
                Assert.Empty(personalDraft.Rounds);
                Assert.Empty((await dashboard.GetUserFixturePageAsync(finalist.UserId, id, 1, 100)).Items
                    .Where(m => m.IsChampionship));
                Assert.DoesNotContain((await dashboard.GetPublicTournamentMatchesAsync()).Items, m => m.Id == draftMatch);
                if (count > target)
                {
                    var eliminated = await db.TournamentRegistrations.AsNoTracking().Where(r => r.TournamentId == id &&
                        !db.TournamentStageParticipants.Any(p => p.RegistrationId == r.Id && p.Stage.Kind == TournamentStageKind.Championship))
                        .Select(r => r.Player.UserId).FirstAsync();
                    Assert.Null((await published.GetAsync(id, eliminated))!.ViewerFinalistId);
                    var qualificationHistory = await dashboard.GetUserFixturePageAsync(eliminated, id, 1, 50);
                    Assert.Contains(qualificationHistory.Items, m => !m.IsChampionship);
                }
                var fixtures = new AlphaMode.Application.TournamentFixtures.Services.TournamentFixtureService(db,
                    new AlphaMode.Application.TournamentStandings.Services.TournamentStandingsQueryService(db),
                    new QualificationOptions(true));
                var publicFixtures = await fixtures.GetPageAsync(id, 1, 100, publicOnly: true);
                Assert.Equal(count - target, publicFixtures.Value!.MatchCount);
                Assert.False((await phaseTwo.StartAsync(id, draftMatch)).Succeeded);
                Assert.False((await Open(a, clock, false).GetAdminAsync(id)).Succeeded);
                Success(await one.DrawAsync(id));
                Assert.Equal(overview.Finalists.Select(f => (f.RegistrationId, f.Seed)).OrderBy(x => x.RegistrationId),
                    (await two.GetAdminAsync(id)).Value!.Finalists.Select(f => (f.RegistrationId, f.Seed)).OrderBy(x => x.RegistrationId));

                for (var roundNumber = 1; roundNumber <= overview.Rounds.Count; roundNumber++)
                {
                    var roundId = roundNumber;
                    Assert.All(await Task.WhenAll(one.PublishAsync(id, roundId), two.PublishAsync(id, roundId)), Success);
                    var publishedRound = (await phaseTwo.GetAdminAsync(id)).Value!.Rounds[roundId - 1];
                    var publicBracket = (await published.GetAsync(id))!;
                    Assert.Equal(Enumerable.Range(1, roundId), publicBracket.Rounds.Select(r => r.Number));
                    Assert.Equal(publishedRound.Nodes.Select(n => n.Position), publicBracket.Rounds[^1].Nodes.Select(n => n.Position));
                    if (roundId == 1)
                    {
                        var firstPublished = (await MatchService(db).GetByIdAsync(draftMatch)).Value!;
                        Assert.True(firstPublished.IsChampionship);
                        var upcoming = await dashboard.GetPublicTournamentMatchesAsync(
                            AlphaMode.Application.Dashboards.DTOs.MatchListFilter.Upcoming, pageSize: 50);
                        while (!upcoming.Items.Any(m => m.Id == draftMatch) && upcoming.HasNextPage)
                            upcoming = await dashboard.GetPublicTournamentMatchesAsync(
                                AlphaMode.Application.Dashboards.DTOs.MatchListFilter.Upcoming, upcoming.Page + 1, 50);
                        Assert.Contains(upcoming.Items, m => m.Id == draftMatch);
                        var matchupUser = await db.Players.AsNoTracking().Where(p => p.Id == firstPublished.PlayerOneId)
                            .Select(p => p.UserId).SingleAsync();
                        Assert.Contains((await dashboard.GetUserFixturePageAsync(matchupUser, id, 1, 100)).Items, m => m.Id == draftMatch);
                    }
                    foreach (var node in publishedRound.Nodes.Where(n => !n.Bye))
                    {
                        var matchId = node.MatchId!.Value;
                        Success(await phaseTwo.StartAsync(id, matchId));
                        if (matchId == draftMatch)
                        {
                            var live = await dashboard.GetPublicTournamentMatchesAsync(
                                AlphaMode.Application.Dashboards.DTOs.MatchListFilter.LiveAndCompleted, pageSize: 100);
                            Assert.Contains(live.Items, m => m.Id == matchId && m.Status == MatchStatus.Live);
                        }
                        if (roundId == 1 && node == publishedRound.Nodes.First(n => !n.Bye))
                        {
                            var race = await Task.WhenAll(ScoreAsync(one, id, matchId, 2, 0),
                                ScoreAsync(two, id, matchId, 0, 2));
                            Assert.True(race.Count(x => x.Succeeded) == 1, string.Join(" | ", race.Select(x => x.Error ?? "Succeeded")));
                        }
                        else Success(await ScoreAsync(phaseTwo, id, matchId, 2, 0));
                    }
                    if (roundId < overview.Rounds.Count)
                    {
                        var nextRound = (await phaseTwo.GetAdminAsync(id)).Value!.Rounds[roundId];
                        Assert.Null(nextRound.PublishedAtUtc);
                        var hidden = nextRound.Nodes.First(n => n.MatchId.HasValue).MatchId!.Value;
                        Assert.False((await MatchService(db).GetByIdAsync(hidden)).Succeeded);
                        Assert.DoesNotContain((await published.GetAsync(id))!.Rounds, r => r.Number == nextRound.Number);
                    }
                }

                var complete = (await phaseTwo.GetAdminAsync(id)).Value!;
                Assert.NotNull(complete.ProvisionalChampion);
                var finalRead = (await published.GetAsync(id))!;
                Assert.Equal(complete.ProvisionalChampion, finalRead.Champion);
                Assert.False(finalRead.ChampionConfirmed);
                Assert.Equal(capacity - target, finalRead.Rounds[0].Nodes.Count(n => n.IsBye && n.MatchId is null));
                var countQueries = new ReadCounter();
                var measured = new DbContextOptionsBuilder<ApplicationDbContext>(settings).AddInterceptors(countQueries).Options;
                await using (var readDb = new ApplicationDbContext(measured))
                {
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    Assert.NotNull(await new ChampionshipQueryService(readDb, new QualificationOptions(true)).GetAsync(id, finalist.UserId));
                    Assert.Equal(5, countQueries.Count);
                    output.WriteLine($"{target} finalists: published player projection {countQueries.Count} queries, {timer.Elapsed.TotalMilliseconds:F1} ms");
                }
                if (count == target)
                {
                    var markup = await RenderChampionshipAsync(db, clock, finalist.UserId, id);
                    Assert.Contains("You qualified for the championship.", markup);
                    Assert.Contains("Bracket rounds, scroll horizontally", markup);
                    Assert.Contains("Provisional winner", markup);
                    Assert.DoesNotContain("Confirmed champion", markup);
                    Assert.Equal(capacity - 1, System.Text.RegularExpressions.Regex.Matches(markup, "se-match-slot").Count);
                    var preview = Environment.GetEnvironmentVariable("ALPHAMODE_PHASE4_PREVIEW_PATH");
                    if (target == 128 && !string.IsNullOrWhiteSpace(preview))
                        await File.WriteAllTextAsync(preview, markup);
                }
                Assert.Equal(2 * (target - 1), await db.FootballRatingHistories.CountAsync(h => h.Match.TournamentId == id));
                Assert.Equal(TournamentStatus.Live, await db.Tournaments.AsNoTracking().Where(t => t.Id == id).Select(t => t.Status).SingleAsync());
                Assert.Equal(target - 1, await db.Matches.CountAsync(m => m.TournamentId == id && m.ChampionshipNodeId != null));
                Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == "ChampionshipDrawPrepared" &&
                    a.EntityId == db.TournamentStages.Where(s => s.TournamentId == id && s.Kind == TournamentStageKind.Championship)
                        .Select(s => s.Id.ToString()).Single()));
                var historicalAfter = await HistoricalAsync(db, id, directMatch.Id, historicalGame.Id);
                Assert.Equal(historicalBefore, historicalAfter);
                output.WriteLine($"{count} to {target}: historical row count {historicalBefore.Rows}, pre/post SHA-256 {historicalBefore.Hash}");
            }
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    [QualificationSqlServerFact]
    public async Task CorrectionsDisputesForfeitsAndRollback_HonorPublicationAndWinnerBoundaries()
    {
        var settings = CreateOptions();
        await using var db = new ApplicationDbContext(settings);
        var clock = new TournamentQualificationTests.TestClock();
        try
        {
            await db.Database.MigrateAsync();
            var game = TestData.Game();
            var players = Enumerable.Range(1, 4).Select(i => TestData.Player($"Entrant-{i}")).ToArray();
            db.Add(game);
            db.AddRange(players);
            await db.SaveChangesAsync();
            var tournament = await SeedAndQualifyAsync(db, clock, game.Id, players, 4);
            var id = tournament.Id;
            var engine = Open(db, clock);
            clock.UtcNow = tournament.StartDate.AddTicks(-1);
            Success(await engine.DrawAsync(id));
            Assert.False((await engine.PublishAsync(id, 1)).Succeeded);
            clock.UtcNow = tournament.StartDate;
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER dbo.FailChampionshipPublication ON dbo.AuditLogs AFTER INSERT AS
                IF EXISTS (SELECT 1 FROM inserted WHERE [Action] = 'ChampionshipRoundPublished')
                    THROW 51004, 'Injected championship publication failure.', 1;
                """);
            try
            {
                Assert.False((await engine.PublishAsync(id, 1)).Succeeded);
                Assert.Null((await engine.GetAdminAsync(id)).Value!.Rounds[0].PublishedAtUtc);
                Assert.Equal(TournamentStatus.Upcoming, await db.Tournaments.AsNoTracking().Where(x => x.Id == id).Select(x => x.Status).SingleAsync());
            }
            finally
            {
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER dbo.FailChampionshipPublication");
            }

            Success(await engine.PublishAsync(id, 1));
            var semifinals = (await engine.GetAdminAsync(id)).Value!.Rounds[0].Nodes;
            var semifinal = semifinals[0].MatchId!.Value;
            Success(await engine.StartAsync(id, semifinal));
            Assert.False((await MatchService(db).SubmitResultAsync(new SubmitMatchResultRequest
            {
                MatchId = semifinal, PlayerOneScore = 2, PlayerTwoScore = 1
            })).Succeeded);
            Success(await ScoreAsync(engine, id, semifinal, 2, 1));

            var other = semifinals[1];
            Success(await engine.ForfeitAsync(id, new ForfeitMatchRequest
            {
                MatchId = other.MatchId!.Value, ForfeitingPlayerId = other.PlayerTwoId,
                ResultType = MatchResultType.Walkover, Reason = MatchForfeitReason.NoShow, Notes = "Opponent did not arrive."
            }));
            Assert.False(await db.MatchScores.AsNoTracking().AnyAsync(s => s.MatchId == other.MatchId));

            Success(await engine.SetDisputeAsync(id, semifinal, "Review match evidence.", false));
            var safeRead = new ChampionshipQueryService(db, new QualificationOptions(true));
            var underReview = (await safeRead.GetAsync(id))!.Rounds[0].Nodes.Single(n => n.MatchId == semifinal);
            Assert.True(underReview.UnderReview);
            Assert.Equal(2, underReview.OneScore);
            Assert.Null(underReview.WinnerId);
            Assert.DoesNotContain("Review match evidence", JsonSerializer.Serialize(underReview));
            var publicForfeit = (await MatchService(db).GetByIdAsync(other.MatchId!.Value)).Value!;
            Assert.True(publicForfeit.IsWalkover);
            Assert.Null(publicForfeit.ForfeitNotes);
            Assert.Null(publicForfeit.ForfeitReason);
            Assert.False((await engine.PublishAsync(id, 2)).Succeeded);
            Assert.Equal(2, (await engine.GetAdminAsync(id)).Value!.Rounds[0].Nodes[0].HomeScore);
            Success(await engine.SetDisputeAsync(id, semifinal, "Score evidence accepted.", true));
            var final = (await engine.GetAdminAsync(id)).Value!.Rounds[1].Nodes.Single().MatchId!.Value;
            Success(await ScoreAsync(engine, id, semifinal, 1, 2, correctionReason: "Reverse draft advancement."));
            Success(await engine.PublishAsync(id, 2));
            Success(await engine.ScheduleAsync(id, new ScheduleMatchRequest { MatchId = final, ScheduledAt = clock.UtcNow.AddHours(1) }));
            Success(await ScoreAsync(engine, id, semifinal, 2, 1, correctionReason: "Correct published assignment."));
            var after = (await engine.GetAdminAsync(id)).Value!.Rounds[1].Nodes.Single();
            Assert.Null(after.ScheduledAt);
            Assert.Equal(semifinals[0].PlayerOneId, after.PlayerOneId);
            Success(await engine.StartAsync(id, final));
            Assert.False((await ScoreAsync(engine, id, semifinal, 0, 2, correctionReason: "Dependent match has started.")).Succeeded);
            Success(await ScoreAsync(engine, id, semifinal, 3, 1, correctionReason: "Correct aggregate score only."));
            Success(await ScoreAsync(engine, id, final, 2, 1));
            Assert.NotNull((await engine.GetAdminAsync(id)).Value!.ProvisionalChampion);
            Success(await engine.SetDisputeAsync(id, final, "Review final evidence.", false));
            Assert.Null((await engine.GetAdminAsync(id)).Value!.ProvisionalChampion);
            Success(await engine.SetDisputeAsync(id, final, "Uphold the final result.", true));
            var winnerId = after.PlayerOneId;
            var winnerRegistration = await db.TournamentRegistrations.Where(r => r.PlayerId == winnerId && r.TournamentId == id)
                .Select(r => r.Id).SingleAsync();
            Success(await engine.ExcludeAsync(id, winnerRegistration, "Finalist ruled ineligible after play."));
            Assert.Null((await engine.GetAdminAsync(id)).Value!.ProvisionalChampion);
            Assert.Equal(2, await db.MatchScores.AsNoTracking().Where(s => s.MatchId == final).Select(s => s.PlayerOneScore).SingleAsync());

            var secondCup = await SeedAndQualifyAsync(db, clock, game.Id, players.Take(2).ToArray(), 2);
            Success(await engine.DrawAsync(secondCup.Id));
            Success(await engine.PublishAsync(secondCup.Id, 1));
            var secondFinal = (await engine.GetAdminAsync(secondCup.Id)).Value!.Rounds[0].Nodes.Single().MatchId!.Value;
            Success(await engine.ForfeitAsync(secondCup.Id, new ForfeitMatchRequest
            {
                MatchId = secondFinal, ResultType = MatchResultType.DoubleForfeit,
                Reason = MatchForfeitReason.NoShow, Notes = "Neither player attended."
            }));
            Assert.Null((await engine.GetAdminAsync(secondCup.Id)).Value!.ProvisionalChampion);
            var heldFinal = (await engine.GetAdminAsync(secondCup.Id)).Value!;
            Assert.True(heldFinal.ChampionOnHold);
            Assert.False((await engine.ConfirmChampionAsync(secondCup.Id, heldFinal.Finalists[0].RegistrationId, heldFinal.FinalVersion!)).Succeeded);
            Assert.False(await db.MatchScores.AnyAsync(s => s.MatchId == secondFinal));
            var thirdCup = await SeedAndQualifyAsync(db, clock, game.Id, players.Take(2).ToArray(), 2);
            Assert.False((await Open(db, clock, false).DrawAsync(thirdCup.Id)).Succeeded);
            var stages = await db.TournamentStages.AsNoTracking().Where(s => s.TournamentId == thirdCup.Id).ToListAsync();
            var cupStage = stages.Single(s => s.Kind == TournamentStageKind.Championship).Id;
            var sourceStage = stages.Single(s => s.Kind == TournamentStageKind.Qualification).Id;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.TournamentStageParticipants SET QualifiedFromStageId = NULL WHERE StageId = {cupStage};
                """);
            Assert.False((await engine.DrawAsync(thirdCup.Id)).Succeeded);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.TournamentStageParticipants SET QualifiedFromStageId = {sourceStage} WHERE StageId = {cupStage};
                """);
            Success(await engine.DrawAsync(thirdCup.Id));
            var draft = (await engine.GetAdminAsync(thirdCup.Id)).Value!;
            var withdrawn = draft.Finalists.OrderBy(x => x.Seed).First();
            Success(await engine.ExcludeAsync(thirdCup.Id, withdrawn.RegistrationId, "Audited withdrawal after the draw."));
            Success(await engine.PublishAsync(thirdCup.Id, 1));
            var thirdFinal = (await engine.GetAdminAsync(thirdCup.Id)).Value!;
            Assert.NotNull(thirdFinal.ProvisionalChampion);
            Assert.NotEqual(withdrawn.Name, thirdFinal.ProvisionalChampion);
            Assert.False(await db.MatchScores.AnyAsync(s => s.MatchId == thirdFinal.Rounds[0].Nodes[0].MatchId));
            Assert.Equal(draft.Finalists.Select(f => (f.RegistrationId, f.Seed)).OrderBy(f => f.RegistrationId),
                thirdFinal.Finalists.Select(f => (f.RegistrationId, f.Seed)).OrderBy(f => f.RegistrationId));
            Assert.Equal(4, await db.FootballRatingHistories.AsNoTracking().CountAsync());
            Assert.Equal(3, await db.Rankings.AsNoTracking().CountAsync());
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    [QualificationSqlServerFact]
    public async Task MixedResults_RetryRollbackReplayAndConfirmationAreAtomic()
    {
        var settings = CreateOptions();
        await using var db = new ApplicationDbContext(settings);
        var clock = new TournamentQualificationTests.TestClock();
        try
        {
            await db.Database.MigrateAsync();
            var game = TestData.Game();
            var otherGame = TestData.Game();
            otherGame.Slug = "second-game";
            var players = Enumerable.Range(1, 3).Select(i => TestData.Player($"Shared-{i}")).ToArray();
            db.AddRange(game, otherGame);
            db.AddRange(players);
            await db.SaveChangesAsync();

            var tournament = await SeedAndQualifyAsync(db, clock, game.Id, players.Take(2).ToArray(), 2);
            var championship = Open(db, clock);
            Success(await championship.DrawAsync(tournament.Id));
            Success(await championship.PublishAsync(tournament.Id, 1));
            var final = (await championship.GetAdminAsync(tournament.Id)).Value!.Rounds[0].Nodes.Single();
            var finalId = final.MatchId!.Value;
            Success(await championship.StartAsync(tournament.Id, finalId));
            var version = (await championship.GetAdminAsync(tournament.Id)).Value!.Rounds[0].Nodes.Single().Version;
            var request = new ChampionshipScoreRequest(finalId, version, 1, 1, true, 4, 3);
            Assert.False((await Open(db, clock, enabled: false).SubmitResultAsync(tournament.Id, request)).Succeeded);
            Assert.False((await Open(db, clock, admin: false).SubmitResultAsync(tournament.Id, request)).Succeeded);
            Assert.False((await Open(db, clock, admin: false).CorrectResultAsync(tournament.Id, request)).Succeeded);
            Assert.False((await MatchService(db).SubmitResultAsync(new SubmitMatchResultRequest
            { MatchId = finalId, PlayerOneScore = 4, PlayerTwoScore = 0 })).Succeeded);

            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER dbo.FailChampionshipElo ON dbo.FootballRatingHistories AFTER INSERT AS
                THROW 51016, 'Injected Elo write failure.', 1;
                """);
            try
            {
                await Assert.ThrowsAsync<DbUpdateException>(() => championship.SubmitResultAsync(tournament.Id, request));
                Assert.False(await db.MatchScores.AsNoTracking().AnyAsync(s => s.MatchId == finalId));
                Assert.Empty(await db.FootballRatingHistories.AsNoTracking().ToListAsync());
                Assert.Empty(await db.Rankings.AsNoTracking().ToListAsync());
                Assert.Equal(0, await db.Players.SumAsync(p => p.Wins + p.Draws + p.Losses));
                Assert.False(await db.AuditLogs.AnyAsync(a => a.EntityId == finalId.ToString() && a.Action == "ChampionshipResultRecorded"));
            }
            finally
            {
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER dbo.FailChampionshipElo");
            }

            var directSame = AddDirect(game.Id, players[0].Id, players[2].Id, TournamentFormat.SingleElimination);
            var directOther = AddDirect(otherGame.Id, players[0].Id, players[1].Id, TournamentFormat.League);
            await db.SaveChangesAsync();
            var provider = TestServices(db, clock, true, true);
            await using var firstScope = provider.CreateAsyncScope();
            await using var secondScope = provider.CreateAsyncScope();
            var directOne = firstScope.ServiceProvider.GetRequiredService<TournamentMatchService>();
            var directTwo = secondScope.ServiceProvider.GetRequiredService<TournamentMatchService>();
            await using var duplicateDb = new ApplicationDbContext(settings);
            var duplicate = Open(duplicateDb, clock);
            var results = await Task.WhenAll(championship.SubmitResultAsync(tournament.Id, request),
                duplicate.SubmitResultAsync(tournament.Id, request),
                directOne.SubmitResultAsync(new SubmitMatchResultRequest { MatchId = directSame, PlayerOneScore = 2, PlayerTwoScore = 0 }),
                directTwo.SubmitResultAsync(new SubmitMatchResultRequest { MatchId = directOther, PlayerOneScore = 1, PlayerTwoScore = 0 }));
            Assert.All(results, Success);
            Assert.False((await duplicate.SubmitResultAsync(tournament.Id, request with { Home = 2, ExtraTime = false,
                HomePenalties = null, AwayPenalties = null })).Succeeded);
            var sequence = await SequenceAsync(db);
            Success(await duplicate.SubmitResultAsync(tournament.Id, request));
            Assert.Equal(sequence, await SequenceAsync(db));
            var shared = await db.Players.AsNoTracking().SingleAsync(p => p.Id == players[0].Id);
            Assert.Equal((2, 1, 0), (shared.Wins, shared.Draws, shared.Losses));
            var otherBefore = await GameChecksumAsync(db, otherGame.Id);
            var pairs = await db.FootballRatingHistories.AsNoTracking().Where(h => h.GameId == game.Id)
                .OrderBy(h => h.ProcessingSequence).ThenBy(h => h.PlayerId).ToListAsync();
            Assert.Equal(4, pairs.Count);
            Assert.All(pairs.GroupBy(h => h.MatchId), pair => Assert.Single(pair.Select(h => h.ProcessingSequence).Distinct()));
            var older = pairs[0].MatchId;
            if (older == finalId)
            {
                var pending = (await championship.GetAdminAsync(tournament.Id)).Value!;
                Success(await championship.CorrectResultAsync(tournament.Id, request with
                { ExpectedVersion = pending.FinalVersion!, HomePenalties = 3, AwayPenalties = 4, Reason = "Correct shootout evidence." }));
            }
            else
            {
                Success(await directOne.CorrectResultAsync(new CorrectMatchResultRequest
                { MatchId = older, PlayerOneScore = 0, PlayerTwoScore = 2, Reason = "Correct the recorded result." }));
            }

            var replayed = await db.FootballRatingHistories.AsNoTracking().Where(h => h.GameId == game.Id)
                .OrderBy(h => h.ProcessingSequence).ThenBy(h => h.PlayerId).ToListAsync();
            Assert.Equal(pairs.Select(h => (h.Id, h.MatchId, h.ProcessingSequence, h.ProcessedAt)),
                replayed.Select(h => (h.Id, h.MatchId, h.ProcessingSequence, h.ProcessedAt)));
            var independent = players.ToDictionary(p => p.Id, _ => EloCalculator.InitialRating);
            foreach (var group in replayed.GroupBy(h => h.ProcessingSequence))
            {
                var rows = group.ToArray();
                var match = await db.Matches.AsNoTracking().SingleAsync(m => m.Id == rows[0].MatchId);
                var expected = EloCalculator.Calculate(independent[rows[0].PlayerId], independent[rows[1].PlayerId],
                    match.WinnerId == rows[0].PlayerId ? 1m : match.WinnerId == rows[1].PlayerId ? 0m : 0.5m);
                independent[rows[0].PlayerId] = expected.PlayerOneRatingAfter;
                independent[rows[1].PlayerId] = expected.PlayerTwoRatingAfter;
                Assert.Equal(expected.PlayerOneRatingAfter, rows[0].RatingAfter);
                Assert.Equal(expected.PlayerTwoRatingAfter, rows[1].RatingAfter);
            }
            Assert.Equal(sequence, await SequenceAsync(db));
            Assert.Equal(otherBefore, await GameChecksumAsync(db, otherGame.Id));
            output.WriteLine($"Unrelated game rating/history SHA-256 before/after: {otherBefore}");

            // Make one pair malformed, then verify an explicit replay rejects it without resetting ratings or history.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.FootballRatingHistories SET OpponentPlayerId = PlayerId WHERE Id = {replayed[0].Id};
                """);
            var malformed = await GameChecksumAsync(db, game.Id);
            var replay = await firstScope.ServiceProvider.GetRequiredService<IFootballRatingService>().RebuildGameAsync(game.Id);
            Assert.False(replay.Succeeded);
            Assert.Equal(malformed, await GameChecksumAsync(db, game.Id));
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.FootballRatingHistories SET OpponentPlayerId = {replayed[0].OpponentPlayerId} WHERE Id = {replayed[0].Id};
                """);

            var provisional = (await championship.GetAdminAsync(tournament.Id)).Value!;
            var finalist = provisional.ProvisionalRegistrationId!.Value;
            Assert.Equal(TournamentStatus.Live, await db.Tournaments.Where(t => t.Id == tournament.Id).Select(t => t.Status).SingleAsync());
            Success(await championship.SetDisputeAsync(tournament.Id, finalId, "Review the final video.", false));
            Assert.False((await championship.ConfirmChampionAsync(tournament.Id, finalist, provisional.FinalVersion!)).Succeeded);
            Success(await championship.SetDisputeAsync(tournament.Id, finalId, "Uphold the final score.", true));
            var current = (await championship.GetAdminAsync(tournament.Id)).Value!;
            Assert.False((await Open(db, clock, admin: false).ConfirmChampionAsync(tournament.Id, finalist, current.FinalVersion!)).Succeeded);
            Assert.All(await Task.WhenAll(championship.ConfirmChampionAsync(tournament.Id, finalist, current.FinalVersion!),
                duplicate.ConfirmChampionAsync(tournament.Id, finalist, current.FinalVersion!)), Success);
            Assert.False((await duplicate.ConfirmChampionAsync(tournament.Id, Guid.NewGuid(), current.FinalVersion!)).Succeeded);
            Assert.False((await duplicate.CorrectResultAsync(tournament.Id, request with
            { ExpectedVersion = current.FinalVersion!, Reason = "Try changing a confirmed final." })).Succeeded);
            Assert.Equal(TournamentStatus.Completed, await db.Tournaments.Where(t => t.Id == tournament.Id).Select(t => t.Status).SingleAsync());
            Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == "ChampionshipChampionConfirmed"));
            var publicChampion = (await new ChampionshipQueryService(db, new QualificationOptions(true)).GetAsync(tournament.Id))!;
            Assert.True(publicChampion.ChampionConfirmed);
            Assert.Equal(TournamentStatus.Completed, publicChampion.Status);
            Assert.NotNull(publicChampion.Champion);
            var disabledDashboard = new AlphaMode.Application.Dashboards.Services.DashboardQueryService(db, new RankingQueryService(db));
            var resultList = await disabledDashboard.GetUserMatchesAsync(players[0].UserId);
            Assert.Contains(resultList.Value!.Items, m => m.Id == finalId);
            var profile = await disabledDashboard.GetUserDashboardAsync(players[0].UserId);
            Assert.Equal(3, profile.Value!.MatchesPlayed);
            var finalCareer = await db.Players.AsNoTracking().SingleAsync(p => p.Id == players[0].Id);
            Assert.Equal(finalCareer.Wins, profile.Value.Wins);
            Assert.Equal(finalCareer.Draws, profile.Value.Draws);

            var unranked = await SeedAndQualifyAsync(db, clock, game.Id, players.Take(2).ToArray(), 2);
            Success(await championship.DrawAsync(unranked.Id));
            Success(await championship.PublishAsync(unranked.Id, 1));
            var unrankedId = (await championship.GetAdminAsync(unranked.Id)).Value!.Rounds[0].Nodes.Single().MatchId!.Value;
            await db.Matches.Where(m => m.Id == unrankedId).ExecuteUpdateAsync(updates => updates.SetProperty(m => m.IsRanked, false));
            Success(await championship.StartAsync(unranked.Id, unrankedId));
            var fresh = (await championship.GetAdminAsync(unranked.Id)).Value!.FinalVersion!;
            var original = new ChampionshipScoreRequest(unrankedId, fresh, 2, 0);
            Success(await championship.SetDisputeAsync(unranked.Id, unrankedId, "Hold until evidence is reviewed.", false));
            var disputeRace = await Task.WhenAll(championship.SubmitResultAsync(unranked.Id, original),
                duplicate.SetDisputeAsync(unranked.Id, unrankedId, "Evidence accepted. Resume the match.", true));
            Assert.False(disputeRace[0].Succeeded);
            Success(disputeRace[1]);

            var afterDispute = (await championship.GetAdminAsync(unranked.Id)).Value!.FinalVersion!;
            original = original with { ExpectedVersion = afterDispute };
            var beforeUnranked = await SequenceAsync(db);
            // An independent connection holds the game lock long enough to force a retry.
            await using var holder = new ApplicationDbContext(settings);
            await using var heldTransaction = await holder.Database.BeginTransactionAsync();
            await holder.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock @Resource = {$"AlphaMode:EloGame:{game.Id:N}"},
                    @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 3000;
                IF @result < 0 THROW 51017, 'Unable to hold the game lock.', 1;
                """);
            var blockedSubmission = championship.SubmitResultAsync(unranked.Id, original);
            await Task.Delay(TimeSpan.FromMilliseconds(3500));
            await heldTransaction.CommitAsync();
            Success(await blockedSubmission);
            Assert.Contains(_metrics.Values, x => x.Name == "Retry" && x.Milliseconds >= 2);
            var completedVersion = (await championship.GetAdminAsync(unranked.Id)).Value!.FinalVersion!;
            var correctionRace = await Task.WhenAll(championship.SubmitResultAsync(unranked.Id, original),
                duplicate.CorrectResultAsync(unranked.Id, original with
                { ExpectedVersion = completedVersion, Home = 3, Reason = "Correct the final score." }));
            Success(correctionRace[1]);
            Assert.Equal(3, await db.MatchScores.Where(x => x.MatchId == unrankedId).Select(x => x.PlayerOneScore).SingleAsync());
            Assert.False(await db.FootballRatingHistories.AnyAsync(h => h.MatchId == unrankedId));
            Assert.Equal(beforeUnranked, await SequenceAsync(db));

            Guid AddDirect(Guid gameId, Guid one, Guid two, TournamentFormat format)
            {
                var parent = new Tournament
                {
                    Id = Guid.NewGuid(), GameId = gameId, Name = "DirectEntry control", Slug = $"direct-{Guid.NewGuid():N}",
                    Format = format, Status = TournamentStatus.Live, StartDate = clock.UtcNow, EndDate = clock.UtcNow.AddDays(1)
                };
                db.Tournaments.Add(parent);
                var match = new Match
                {
                    Id = Guid.NewGuid(), TournamentId = parent.Id, GameId = gameId, PlayerOneId = one, PlayerTwoId = two,
                    IsRanked = true, Type = AlphaMode.Domain.Enums.MatchType.Tournament, RoundNumber = 1, Status = MatchStatus.Live
                };
                db.Matches.Add(match);
                return match.Id;
            }
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static async Task<long> SequenceAsync(ApplicationDbContext db) =>
        (await db.Database.SqlQueryRaw<long>("SELECT CONVERT(bigint, current_value) AS [Value] FROM sys.sequences WHERE name = 'FootballRatingSequence'")
            .ToListAsync()).Single();

    private static async Task<string> GameChecksumAsync(ApplicationDbContext db, Guid game)
    {
        var rankings = await db.Rankings.AsNoTracking().Where(x => x.GameId == game).OrderBy(x => x.Id).ToListAsync();
        var history = await db.FootballRatingHistories.AsNoTracking().Where(x => x.GameId == game).OrderBy(x => x.Id).ToListAsync();
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { rankings, history })));
    }

    private async Task<string> RenderChampionshipAsync(ApplicationDbContext db, TimeProvider clock, string userId, Guid id)
    {
        var settings = (DbContextOptions<ApplicationDbContext>)db.GetService<IDbContextOptions>();
        var collection = new ServiceCollection().AddLogging();
        collection.AddSingleton<Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider>(new RenderIdentity(userId));
        collection.AddScoped(_ => new ApplicationDbContext(settings));
        collection.AddScoped<IApplicationDbContext>(p => p.GetRequiredService<ApplicationDbContext>());
        collection.AddSingleton(new QualificationOptions(true));
        collection.AddScoped<ChampionshipQueryService>();
        await using var provider = collection.BuildServiceProvider();
        await using var renderer = new Microsoft.AspNetCore.Components.Web.HtmlRenderer(provider,
            provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<AlphaMode.Components.Shared.ChampionshipSection>(
                Microsoft.AspNetCore.Components.ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    ["TournamentId"] = id, ["Personal"] = true
                }));
            return component.ToHtmlString();
        });
    }

    private sealed class RenderIdentity(string userId) : Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider
    {
        public override Task<Microsoft.AspNetCore.Components.Authorization.AuthenticationState> GetAuthenticationStateAsync()
        {
            var identity = new System.Security.Claims.ClaimsIdentity(
                [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, userId)], "test");
            return Task.FromResult(new Microsoft.AspNetCore.Components.Authorization.AuthenticationState(
                new System.Security.Claims.ClaimsPrincipal(identity)));
        }
    }

    private sealed class ReadCounter : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>>
            ReaderExecutingAsync(System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
                Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }

    private static DbContextOptions<ApplicationDbContext> CreateOptions()
    {
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = Environment.GetEnvironmentVariable(ServerVariable),
            InitialCatalog = $"AlphaModeChampionshipTest_{Guid.NewGuid():N}",
            IntegratedSecurity = true, TrustServerCertificate = true, ConnectTimeout = 10
        };
        return new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection.ConnectionString).Options;
    }

    private readonly List<ServiceProvider> _providers = [];
    private readonly ResultMetrics _metrics = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var provider in _providers) await provider.DisposeAsync();
        foreach (var metric in _metrics.Values.Where(x => x.Name != "Retry").GroupBy(x => x.Name))
            output.WriteLine($"{metric.Key}: {metric.Count()} samples, mean {metric.Average(x => x.Milliseconds):F2} ms, max {metric.Max(x => x.Milliseconds):F2} ms");
    }

    private ChampionshipCompetition Open(ApplicationDbContext db, TimeProvider clock, bool admin = true, bool enabled = true)
    {
        var provider = TestServices(db, clock, admin, enabled);
        return new ChampionshipCompetition(db, new SqlServerTournamentRegistrationLock(db), new QualificationOptions(true),
            clock, new Administrator(admin), new ChampionshipResultOptions(enabled), provider.GetRequiredService<IResultTransaction>());
    }

    private ServiceProvider TestServices(ApplicationDbContext db, TimeProvider clock, bool admin, bool enabled)
    {
        var settings = (DbContextOptions<ApplicationDbContext>)db.GetService<IDbContextOptions>();
        var services = new ServiceCollection();
        services.AddLogging(x => x.AddProvider(_metrics));
        services.AddSingleton(new QualificationOptions(true));
        services.AddSingleton(new ChampionshipResultOptions(enabled));
        services.AddSingleton(clock);
        services.AddSingleton<IQualificationAdministrator>(new Administrator(admin));
        services.AddApplication();
        services.AddScoped(_ => new ApplicationDbContext(settings));
        services.AddScoped<IApplicationDbContext>(p => p.GetRequiredService<ApplicationDbContext>());
        services.AddScoped<ITournamentRegistrationLock, SqlServerTournamentRegistrationLock>();
        services.AddScoped<IApplicationTransaction, ApplicationTransaction>();
        services.AddSingleton<IResultTransaction, SqlServerResultTransaction>();
        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return provider;
    }

    private static async Task<AlphaMode.Application.Common.Models.Result> ScoreAsync(ChampionshipCompetition service,
        Guid tournamentId, Guid matchId, int home, int away, string? correctionReason = null)
    {
        var overview = (await service.GetAdminAsync(tournamentId)).Value!;
        var version = overview.Rounds.SelectMany(r => r.Nodes).Single(n => n.MatchId == matchId).Version;
        var request = new ChampionshipScoreRequest(matchId, version, home, away, Reason: correctionReason);
        return correctionReason is null ? await service.SubmitResultAsync(tournamentId, request) :
            await service.CorrectResultAsync(tournamentId, request);
    }

    private sealed class ResultMetrics : ILoggerProvider, ILogger
    {
        public System.Collections.Concurrent.ConcurrentBag<(string Name, double Milliseconds)> Values { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Information;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (state is not IEnumerable<KeyValuePair<string, object?>> entries) return;
            var values = entries.ToDictionary(x => x.Key, x => x.Value);
            if (!values.TryGetValue("{OriginalFormat}", out var format) || format is not string message) return;
            if (message.StartsWith("Result transaction", StringComparison.Ordinal))
            {
                Values.Add(("Transaction duration", (double)values["ElapsedMs"]!));
                Values.Add(("Game lock wait", (double)values["WaitMs"]!));
                if ((int)values["Attempt"]! > 1) Values.Add(("Retry", (int)values["Attempt"]!));
            }
            else if (message.StartsWith("Elo replay", StringComparison.Ordinal))
                Values.Add(("Elo replay", (double)values["ElapsedMs"]!));
        }
        public void Dispose() { }
    }

    private static TournamentMatchService MatchService(ApplicationDbContext db)
    {
        var standings = new AlphaModeStandingService(db);
        return new TournamentMatchService(db, new MatchResultProcessor(db, standings), new ApplicationTransaction(db),
            standings, new FootballRatingService(db), actor: TestActor.Admin);
    }

    internal static async Task<Tournament> SeedAndQualifyAsync(ApplicationDbContext db, TournamentQualificationTests.TestClock clock,
        Guid gameId, Player[] entrants, int target)
    {
        var now = clock.UtcNow;
        var tournament = new Tournament
        {
            Id = Guid.NewGuid(), Name = "Championship integration", Slug = $"cup-{Guid.NewGuid():N}",
            GameId = gameId, Format = TournamentFormat.SingleElimination, EntryMode = TournamentEntryMode.TournamentWithQualifiers,
            Status = TournamentStatus.Upcoming, RegistrationOpenDate = now.AddDays(-3), RegistrationDeadline = now.AddDays(-2),
            CheckInOpensUtc = now.AddDays(-1), CheckInClosesUtc = now, StartDate = now.AddHours(1), EndDate = now.AddDays(1)
        };
        tournament.Stages.Add(new TournamentStage
        {
            Ordinal = 1, Kind = TournamentStageKind.Qualification, Format = TournamentFormat.SingleElimination
        });
        tournament.Stages.Add(new TournamentStage
        {
            Ordinal = 2, Kind = TournamentStageKind.Championship, Format = TournamentFormat.SingleElimination, RequiredEntrants = target
        });
        db.Tournaments.Add(tournament);
        db.TournamentRegistrations.AddRange(entrants.Select(player => new AlphaMode.Domain.Entities.TournamentRegistration
        {
            TournamentId = tournament.Id, PlayerId = player.Id, Status = TournamentRegistrationStatus.CheckedIn,
            CheckedInAt = now.AddMinutes(-1)
        }));
        await db.SaveChangesAsync();
        var gate = new SqlServerTournamentRegistrationLock(db);
        var options = new QualificationOptions(true);
        Assert.True((await new QualificationRosterService(db, gate, options, clock, TestActor.Admin).LockAsync(tournament.Id)).Succeeded);
        var qualification = new QualificationCompetition(db, gate, options, clock, new Administrator(true));
        Success(await qualification.PrepareAsync(tournament.Id));
        clock.UtcNow = tournament.StartDate;

        while (await db.QualificationRounds.AsNoTracking().Where(r => r.TournamentId == tournament.Id && r.PublishedAtUtc == null)
            .OrderBy(r => r.Number).FirstOrDefaultAsync() is { } round)
        {
            Success(await qualification.PublishAsync(tournament.Id, round.Id));
            var fixtures = await db.Matches.AsNoTracking().Where(m => m.QualificationRoundId == round.Id).Select(m => m.Id).ToListAsync();
            foreach (var matchId in fixtures)
                Success((await qualification.SubmitAsync(new SubmitMatchResultRequest
                {
                    MatchId = matchId, PlayerOneScore = 2, PlayerTwoScore = 0
                }, default))!);
        }
        return tournament;
    }

    private static async Task<(int Rows, string Hash)> HistoricalAsync(ApplicationDbContext db, Guid tournamentId, Guid directMatchId, Guid historicalGameId)
    {
        var matches = await db.Matches.AsNoTracking().Where(m => m.Id == directMatchId ||
            (m.TournamentId == tournamentId && m.QualificationStageId != null)).OrderBy(m => m.Id)
            .Select(m => new { m.Id, m.PlayerOneId, m.PlayerTwoId, m.WinnerId, m.IsRanked, m.Status, m.ResultType,
                Home = m.Score == null ? (int?)null : m.Score.PlayerOneScore, Away = m.Score == null ? (int?)null : m.Score.PlayerTwoScore }).ToListAsync();
        var finalists = await db.TournamentStageParticipants.AsNoTracking().Where(p => p.TournamentId == tournamentId)
            .OrderBy(p => p.StageId).ThenBy(p => p.RegistrationId)
            .Select(p => new { p.StageId, p.RegistrationId, p.QualifiedFromStageId, p.QualifiedInRoundId }).ToListAsync();
        var assignments = await db.QualificationAssignments.AsNoTracking().Where(a => a.Round.TournamentId == tournamentId)
            .OrderBy(a => a.RoundId).ThenBy(a => a.Position)
            .Select(a => new { a.RoundId, a.Position, a.RegistrationId, a.MatchId, a.MatchSide }).ToListAsync();
        var history = await db.FootballRatingHistories.AsNoTracking().Where(h => h.GameId == historicalGameId).OrderBy(h => h.Id).ToListAsync();
        var rankings = await db.Rankings.AsNoTracking().Where(r => r.GameId == historicalGameId).OrderBy(r => r.Id).ToListAsync();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { matches, finalists, assignments, history, rankings });
        return (matches.Count + finalists.Count + assignments.Count + history.Count + rankings.Count,
            Convert.ToHexString(SHA256.HashData(bytes)));
    }

    private static void Success(AlphaMode.Application.Common.Models.Result result) => Assert.True(result.Succeeded, result.Error);

    private sealed class Administrator(bool allowed) : IQualificationAdministrator
    {
        public Task<string?> GetAdministratorIdAsync() => Task.FromResult(allowed ? "championship-test-admin" : null);
    }
}
