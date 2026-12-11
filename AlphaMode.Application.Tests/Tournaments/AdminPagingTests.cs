using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Dashboards;
using AlphaMode.Application.Dashboards.Services;
using AlphaMode.Application.Games.Services;
using AlphaMode.Application.Notifications.Services;
using AlphaMode.Application.PrizePools.Services;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Tests.Tournaments;

public sealed class AdminPagingTests
{
    [Fact]
    public async Task JoinedFiltersAndTiedSortsPageTheCompleteDataset()
    {
        await using var db = new TestApplicationDbContext();
        var data = await SeedAsync(db);
        using var registrationLock = new TournamentQualificationTests.TestRegistrationLock();
        var tournaments = new TournamentService(db, new QualificationOptions(false), registrationLock, TestActor.Admin);
        var games = new GameService(db, TestActor.Admin);
        var pools = new PrizePoolService(db, TestActor.Admin);

        var expectedTournaments = data.Tournaments.Where(x => x.GameId == data.Target.GameId)
            .OrderBy(x => x.StartDate).ThenBy(x => x.Id).Select(x => x.Id).ToArray();
        var seen = new List<Guid>();
        for (var page = 1; page <= 6; page++)
        {
            var result = await tournaments.GetAdminPageAsync(new(page, 10, "cup", AdminListSort.DateAscending),
                TournamentStatus.Completed, data.Target.GameId, TournamentFormat.SingleElimination);
            Assert.True(result.Succeeded);
            Assert.Equal(55, result.Value!.TotalCount);
            Assert.Equal(page, result.Value.Page);
            Assert.Equal(page == 6 ? 5 : 10, result.Value.Items.Count);
            seen.AddRange(result.Value.Items.Select(x => x.Id));
        }
        Assert.Equal(expectedTournaments, seen);
        var empty = await tournaments.GetAdminPageAsync(new(9, 900, "unmatched"), null, null, null);
        Assert.Equal(1, empty.Value!.Page);
        Assert.Equal(10, empty.Value.PageSize);
        Assert.Empty(empty.Value.Items);

        var catalogue = await games.GetAdminPageAsync(new(2, 25, " PC ", AdminListSort.NameDescending), true);
        Assert.Equal(30, catalogue.Value!.TotalCount);
        Assert.Equal(2, catalogue.Value.Page);
        Assert.Equal(5, catalogue.Value.Items.Count);
        Assert.Equal(catalogue.Value.Items.Select(x => x.Name).OrderDescending(), catalogue.Value.Items.Select(x => x.Name));

        var last = await pools.GetAdminPageAsync(new(3, 25, "NGN", AdminListSort.AmountDescending), null, data.Target.GameId);
        Assert.Equal(52, last.Value!.TotalCount);
        Assert.Equal(2, last.Value.Items.Count);
        Assert.All(last.Value.Items, pool => Assert.Equal(1, pool.DistributionCount));
        var options = await pools.GetTournamentOptionsAsync();
        Assert.Equal(52, options.Value!.Count(x => x.HasPrizePool));
        Assert.Contains(options.Value!, x => x.Id == data.Target.Id && x.HasPrizePool);

        db.PrizePools.RemoveRange(db.PrizePools.OrderBy(x => x.TotalPrize).Take(2));
        await db.SaveChangesAsync();
        var clamped = await pools.GetAdminPageAsync(new(3, 25), null, data.Target.GameId);
        Assert.Equal(2, clamped.Value!.Page);
        Assert.Equal(25, clamped.Value.Items.Count);
    }

    [Fact]
    public async Task BroadcastReadFilterCountsWholeGroupsAndKeepsInboxesPrivate()
    {
        await using var db = new TestApplicationDbContext();
        var data = await SeedAsync(db);
        var service = new NotificationService(db, TestActor.Admin);
        await AssertBroadcastsAsync(service);
        var owner = new NotificationService(db, new TestActor(data.Player.UserId));
        var other = await db.Notifications.FirstAsync(x => x.UserId != data.Player.UserId);
        Assert.False((await owner.GetForUserAsync(other.UserId)).Succeeded);
        Assert.False((await owner.MarkReadAsync(other.Id, data.Player.UserId)).Succeeded);
        Assert.False((await owner.GetAdminPageAsync(new(), BroadcastReadFilter.All)).Succeeded);
    }

    [Fact]
    public async Task ReportFiltersKeepHistoricalRowsAndAllowlistDetailValues()
    {
        await using var db = new TestApplicationDbContext();
        var data = await SeedAsync(db);
        var query = new AdminReportsQuery(db, TestActor.Admin);
        await AssertReportsAsync(query, data);
        var denied = new AdminReportsQuery(db, new TestActor(data.Player.UserId));
        Assert.False((await denied.GetAuditAsync(new(), new(null, null, null, null, null))).Succeeded);
        Assert.False((await denied.GetAuditDetailAsync(data.Audit.Id)).Succeeded);
        Assert.False((await denied.GetOperationsAsync(new(), 1, new(null, null, null))).Succeeded);
    }

    internal static async Task AssertBroadcastsAsync(NotificationService service)
    {
        var first = (await service.GetAdminPageAsync(new(1, 25), BroadcastReadFilter.All)).Value!;
        var middle = (await service.GetAdminPageAsync(new(2, 25), BroadcastReadFilter.All)).Value!;
        var last = (await service.GetAdminPageAsync(new(3, 25), BroadcastReadFilter.All)).Value!;
        Assert.Equal(56, first.TotalCount);
        Assert.Equal(6, last.Items.Count);
        var items = first.Items.Concat(middle.Items).Concat(last.Items).ToArray();
        Assert.Equal(56, items.Select(x => (x.Title, x.SentAt)).Distinct().Count());
        Assert.Equal(items.OrderByDescending(x => x.SentAt), items);
        var read = (await service.GetAdminPageAsync(new(1, 50), BroadcastReadFilter.Read)).Value!;
        var unread = (await service.GetAdminPageAsync(new(1, 50), BroadcastReadFilter.Unread)).Value!;
        Assert.Equal(53, read.TotalCount);
        Assert.Equal(3, unread.TotalCount);
        var mixed = Assert.Single(unread.Items.Where(x => x.Title == "Broadcast 00"));
        Assert.Equal(13, mixed.RecipientCount);
        Assert.Equal(1, mixed.UnreadCount);
        Assert.Contains(unread.Items, x => x.Title == "broadcast 00");
        Assert.Contains(unread.Items, x => x.Title == "Broadcast 00 ");
    }

    internal static async Task AssertReportsAsync(AdminReportsQuery query, SeedData data)
    {
        var audits = await query.GetAuditAsync(new(2, 50), new(null, null, null, null, null));
        Assert.Equal(56, audits.Value!.TotalCount);
        Assert.Equal(6, audits.Value.Items.Count);
        Assert.Contains(audits.Value.Items, x => x.TournamentId is null && x.ActorId is null);
        var filtered = await query.GetAuditAsync(new(Search: "published"),
            new(data.Audit.CreatedDate.Date, data.Audit.CreatedDate.Date, "audit-actor", "Round", data.Target.Id));
        Assert.Equal(data.Audit.Id, Assert.Single(filtered.Value!.Items).Id);
        var noMatch = await query.GetAuditAsync(new(), new(data.Audit.CreatedDate.Date.AddDays(1), null, null, null, data.Target.Id));
        Assert.Empty(noMatch.Value!.Items);
        var invalid = await query.GetAuditAsync(new(), new(data.Audit.CreatedDate.Date.AddDays(1), data.Audit.CreatedDate.Date, null, null, null));
        Assert.False(invalid.Succeeded);
        var detail = await query.GetAuditDetailAsync(data.Audit.Id);
        Assert.Equal("1", detail.Value!.Fields["number"]);
        Assert.Single(detail.Value.Fields);
        var scoreDetail = await query.GetAuditDetailAsync(data.ScoreAudit.Id);
        Assert.Equal("2", scoreDetail.Value!.Fields["NewResult.PlayerOneScore"]);
        Assert.Single(scoreDetail.Value.Fields);
        Assert.Equal(data.Target.Id, scoreDetail.Value.Entry.TournamentId);

        var operations = await query.GetOperationsAsync(new(9, 10), 1, new(data.Target.Id, data.Target.GameId, TournamentStatus.Completed));
        var report = operations.Value!;
        var row = Assert.Single(report.Tournaments.Items);
        Assert.Equal(1, report.CompletedTournaments);
        Assert.Equal(2, report.RegistrationCount);
        Assert.Equal(1, report.CheckInCount);
        Assert.Equal((1, 1, 1, 0), (row.QualificationMatches, row.QualificationCompleted, row.ChampionshipMatches, row.ChampionshipCompleted));
        Assert.Equal(1, Assert.Single(report.Games.Items).Players);
        var prize = Assert.Single(report.Prizes);
        Assert.Equal(("NGN", 100m, 40m), (prize.Currency, prize.Configured, prize.Allocated));
    }

    internal sealed record SeedData(Tournament[] Tournaments, Tournament Target, AuditLog Audit, AuditLog ScoreAudit, Player Player);

    internal static async Task<SeedData> SeedAsync(DbContext db)
    {
        var time = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var games = Enumerable.Range(0, 56).Select(i => TestData.Game($"Admin Game {i:D2}")).ToArray();
        foreach (var game in games.Skip(30)) game.IsActive = false;
        var tournaments = Enumerable.Range(0, 56).Select(i =>
        {
            var tournament = TestData.Tournament(games[i == 55 ? 1 : 0], TournamentStatus.Completed);
            tournament.Slug = $"admin-paging-cup-{i:D2}";
            tournament.StartDate = time.AddDays(i / 2);
            tournament.EndDate = time.AddDays(i / 2 + 1);
            return tournament;
        }).ToArray();
        var target = tournaments[0];
        var stage = new TournamentStage { Id = Guid.NewGuid(), Tournament = target, TournamentId = target.Id, Kind = TournamentStageKind.Qualification, Ordinal = 1 };
        var championship = new TournamentStage { Id = Guid.NewGuid(), Tournament = target, TournamentId = target.Id, Kind = TournamentStageKind.Championship, Ordinal = 2, RequiredEntrants = 2 };
        var round = new QualificationRound { Id = Guid.NewGuid(), Stage = stage, StageId = stage.Id, TournamentId = target.Id, Number = 1 };
        var players = Enumerable.Range(0, 13).Select(i => TestData.Player($"ReportPlayer{i:D2}")).ToArray();
        foreach (var player in players) player.User.NormalizedUserName = player.User.UserName!.ToUpperInvariant();
        var qualifiedMatch = TestData.Match(games[0], players[0], players[1], target);
        qualifiedMatch.QualificationStageId = stage.Id;
        qualifiedMatch.QualificationRoundId = round.Id;
        qualifiedMatch.QualificationSlot = 1;
        qualifiedMatch.IsRanked = false;
        var championshipMatch = TestData.Match(games[0], players[0], players[1], target, MatchStatus.Scheduled);
        var checkedIn = new AlphaMode.Domain.Entities.TournamentRegistration
        {
            Id = Guid.NewGuid(), Player = players[0], Tournament = target, Status = TournamentRegistrationStatus.CheckedIn, CheckedInAt = time
        };
        var bracketRound = new ChampionshipRound { TournamentId = target.Id, StageId = championship.Id, Number = 1 };
        var node = new ChampionshipBracketNode
        {
            Id = Guid.NewGuid(), TournamentId = target.Id, StageId = championship.Id, RoundNumber = 1, Position = 1,
            FirstRegistrationId = checkedIn.Id, Version = [0]
        };
        championshipMatch.RoundNumber = 1;
        championshipMatch.ChampionshipStageId = championship.Id;
        championshipMatch.ChampionshipNodeId = node.Id;
        championshipMatch.Score = null;
        championshipMatch.WinnerId = null;
        championshipMatch.IsRanked = false;
        db.AddRange(games);
        db.AddRange(tournaments);
        db.AddRange(players);
        db.AddRange(stage, championship, round, bracketRound, node, qualifiedMatch, championshipMatch, checkedIn,
            new TournamentStageParticipant { TournamentId = target.Id, StageId = championship.Id, RegistrationId = checkedIn.Id },
            new AlphaMode.Domain.Entities.TournamentRegistration { Id = Guid.NewGuid(), Player = players[1], Tournament = target, Status = TournamentRegistrationStatus.Withdrawn });
        db.AddRange(tournaments.Take(52).Select((tournament, index) => new PrizePool
        {
            Id = Guid.NewGuid(), Tournament = tournament, TournamentId = tournament.Id, Currency = "NGN",
            TotalPrize = 100 + index, Distributions = [new PrizeDistribution { Id = Guid.NewGuid(), Position = 1, Amount = 40 }]
        }));
        var audit = new AuditLog
        {
            Id = Guid.NewGuid(), Action = "QualificationRoundPublished", EntityName = "Qualification",
            EntityId = round.Id.ToString(), UserId = "audit-actor", CreatedDate = time,
            Changes = """{"number":1,"token":"private-test-value","reason":"do not display"}"""
        };
        var scoreAudit = new AuditLog
        {
            Id = Guid.NewGuid(), Action = "MatchResultCorrected", EntityName = nameof(Match),
            EntityId = qualifiedMatch.Id.ToString(), CreatedDate = time.AddSeconds(-10),
            Changes = """{"NewResult":{"PlayerOneScore":2,"PlayerTwoScore":"opaque-data","token":"private-test-value"}}"""
        };
        db.AddRange(audit, scoreAudit);
        db.AddRange(Enumerable.Range(1, 54).Select(i => new AuditLog
        {
            Id = Guid.NewGuid(), Action = "HistoricalAudit", EntityName = "Unknown", CreatedDate = time.AddMinutes(-i)
        }));
        db.AddRange(Enumerable.Range(0, 54).SelectMany(i => players.Select((player, j) => new Notification
        {
            Id = Guid.NewGuid(), UserId = player.UserId, Title = $"Broadcast {i:D2}", Message = "Test message",
            CreatedDate = time.AddMinutes(-i).AddSeconds(j), IsRead = i != 0 || j != 0
        })));
        db.AddRange(new Notification { Id = Guid.NewGuid(), UserId = players[0].UserId, Title = "broadcast 00", Message = "Test message", CreatedDate = time },
            new Notification { Id = Guid.NewGuid(), UserId = players[0].UserId, Title = "Broadcast 00 ", Message = "Test message", CreatedDate = time });
        // Preserve the historical event timestamps in the test fixture.
        await db.SaveChangesAsync(acceptAllChangesOnSuccess: true);
        return new(tournaments, target, audit, scoreAudit, players[0]);
    }
}
