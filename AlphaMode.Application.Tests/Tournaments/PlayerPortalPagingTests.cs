using System.Diagnostics;
using AlphaMode.Application.FootballRankings.Services;
using AlphaMode.Application.Notifications.Services;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Application.TournamentRegistrationAdminDisplay.DTOs;
using AlphaMode.Application.TournamentRegistrations.Services;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Components;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Registration = AlphaMode.Domain.Entities.TournamentRegistration;

namespace AlphaMode.Application.Tests.Tournaments;

public sealed partial class AdminRoutesHttpTests
{
    private const string PortalSqlServer = "ALPHAMODE_PLAYER_PORTAL_TEST_SQL_SERVER";

    [Fact]
    public async Task PlayerPortalPagingQueriesPreserveFiltersOrderingAndOwnership()
    {
        await using var db = new TestApplicationDbContext();
        await VerifyPlayerQueriesAsync(db, await SeedPlayerPortalAsync(db));
    }

    [PlayerPortalSqlFact]
    public async Task PlayerPortalPagingOnDisposableSqlServer()
    {
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = Environment.GetEnvironmentVariable(PortalSqlServer),
            InitialCatalog = $"AlphaModePlayerPortalTest_{Guid.NewGuid():N}",
            IntegratedSecurity = true,
            TrustServerCertificate = true,
            ConnectTimeout = 10
        };
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(connection.ConnectionString).Options);
        var created = false;
        try
        {
            created = await db.Database.EnsureCreatedAsync();
            Assert.True(created);
            var data = await SeedPlayerPortalAsync(db);
            await VerifyPlayerQueriesAsync(db, data);
            if (Environment.GetEnvironmentVariable("ALPHAMODE_PLAYER_PORTAL_TEST_BROWSER") is { Length: > 0 } browser)
                await VerifyPlayerPortalBrowserAsync(db, data, connection.ConnectionString, browser);
        }
        finally
        {
            SqlConnection.ClearAllPools();
            if (created) await db.Database.EnsureDeletedAsync();
        }
    }

    private static async Task VerifyPlayerQueriesAsync(AlphaMode.Application.Common.Interfaces.IApplicationDbContext db, PortalData data)
    {
        var ownerId = data.Owner.UserId;
        var otherId = data.Other.UserId;
        var actor = new TestActor(ownerId);
        var registrations = new TournamentRegistrationsService(db, null!, null!, new QualificationOptions(false), actor);
        var payments = new PaymentService(db, actor);
        var inbox = new NotificationService(db, actor);
        var rankings = new RankingQueryService(db);
        foreach (var size in new[] { 10, 25, 50 })
        {
            var eligible = await registrations.GetAvailablePageAsync(ownerId, 1, size,
                new("  portal CUP  ", data.Game.Id, TournamentStatus.RegistrationOpen, TournamentFormat.SingleElimination));
            Assert.Equal(56, eligible.Value!.TotalCount);
            Assert.Equal(size, eligible.Value.Items.Count);
            Assert.All(eligible.Value.Items, row => Assert.NotNull(row.RegistrationId));
            var mine = await registrations.GetMyTournamentPageAsync(ownerId, int.MaxValue, size, MyTournamentFilter.All);
            Assert.Equal(56, mine.Value!.TotalCount);
            Assert.Equal((56 + size - 1) / size, mine.Value.Page);
            var bill = await payments.GetPlayerPaymentPageAsync(ownerId, 2, size);
            Assert.Equal(56, bill.Value!.TotalCount);
            Assert.All(bill.Value.Items, row =>
            {
                Assert.StartsWith("PORTAL-", row.TransactionReference);
                Assert.Null(row.ProviderReference);
            });
            var board = await rankings.GetLeaderboardPageAsync(data.Game.Id, 2, size);
            Assert.Equal(56, board.Value!.TotalCount);
            Assert.Equal(size + 1, board.Value.Items[0].Position);
            var notes = await inbox.GetInboxPageAsync(ownerId, 2, size, null);
            Assert.Equal(106, notes.Value!.TotalCount);
        }

        var positions = new List<Guid>();
        for (var page = 1; page <= 6; page++)
        {
            var board = (await rankings.GetLeaderboardPageAsync(data.Game.Id, page, 10)).Value!;
            positions.AddRange(board.Items.Select(x => x.PlayerId));
            Assert.Equal(Enumerable.Range((page - 1) * 10 + 1, board.Items.Count), board.Items.Select(x => x.Position));
        }
        Assert.Equal(56, positions.Distinct().Count());
        Assert.Equal(56, (await registrations.GetMyTournamentPageAsync(ownerId, 1, 10, MyTournamentFilter.Upcoming)).Value!.TotalCount);
        Assert.Empty((await registrations.GetMyTournamentPageAsync(ownerId, 2, 10, MyTournamentFilter.Completed)).Value!.Items);
        Assert.Equal(53, (await inbox.GetInboxPageAsync(ownerId, 1, 50, true)).Value!.TotalCount);
        Assert.Equal(53, (await inbox.GetUnreadCountAsync(ownerId)).Value);
        Assert.False((await registrations.GetMyTournamentPageAsync(otherId, 1, 10, MyTournamentFilter.All)).Succeeded);
        Assert.False((await payments.GetPlayerPaymentPageAsync(otherId, 1, 10)).Succeeded);
        Assert.False((await inbox.GetInboxPageAsync(otherId, 1, 10, null)).Succeeded);
        Assert.False((await inbox.MarkReadAsync(data.OtherNotification, ownerId)).Succeeded);
        Assert.False((await new TournamentRegistrationsService(db, null!, null!, new QualificationOptions(false), TestActor.Admin)
            .GetMyTournamentPageAsync(ownerId, 1, 10, MyTournamentFilter.All)).Succeeded);
        Assert.False((await new PaymentService(db, TestActor.Admin).GetPlayerPaymentPageAsync(ownerId, 1, 10)).Succeeded);
        Assert.False((await new NotificationService(db).GetUnreadCountAsync(ownerId)).Succeeded);
    }

    private sealed record PortalData(Game Game, Player Owner, Player Other, Guid OtherNotification);

    private static async Task<PortalData> SeedPlayerPortalAsync(DbContext db)
    {
        var game = TestData.Game("Portal Game");
        var owner = TestData.Player("PortalOwner");
        var other = TestData.Player("PortalOther");
        var start = DateTime.UtcNow.AddDays(1);
        db.AddRange(game, owner, other);
        for (var i = 0; i < 56; i++)
        {
            var tournament = TestData.Tournament(game, TournamentStatus.RegistrationOpen);
            tournament.Name = $"Portal Cup {i:D2}";
            tournament.Slug = $"portal-cup-{i:D2}";
            tournament.StartDate = start.AddHours(i / 2);
            tournament.EndDate = tournament.StartDate.AddDays(1);
            var entry = new Registration { Id = Guid.NewGuid(), Tournament = tournament, Player = owner,
                Status = TournamentRegistrationStatus.Registered };
            db.AddRange(tournament, entry, new Payment
            {
                Id = Guid.NewGuid(), Player = owner, Tournament = tournament, TournamentRegistration = entry,
                TransactionReference = $"PORTAL-{i:D2}", ProviderReference = "private-provider-reference",
                Status = PaymentStatus.Completed, Amount = 35, CreatedDate = start.AddDays(-2)
            });
            var ranked = TestData.Player($"PortalRank{i:D2}");
            db.AddRange(ranked, new Ranking { Id = Guid.NewGuid(), Game = game, Player = ranked, EloRating = 1100, MatchesPlayed = 5 });
        }
        var draft = TestData.Tournament(game, TournamentStatus.Draft);
        draft.Name = "Portal Cup draft";
        draft.Slug = "portal-cup-draft";
        db.AddRange(draft, new Registration { Id = Guid.NewGuid(), Tournament = draft, Player = other });
        db.Add(new Payment { Id = Guid.NewGuid(), Player = other, TransactionReference = "OTHER-PRIVATE", Amount = 12 });
        var otherNote = new Notification { Id = Guid.NewGuid(), UserId = other.UserId, Title = "Other private", Message = "Other private" };
        db.Add(otherNote);
        db.AddRange(Enumerable.Range(0, 106).Select(i => new Notification
        {
            Id = Guid.NewGuid(), UserId = owner.UserId, Title = $"Portal notice {i:D3}", Message = "Test inbox item",
            IsRead = i % 2 == 1, CreatedDate = start.AddDays(-2).AddMinutes(i)
        }));
        await db.SaveChangesAsync(acceptAllChangesOnSuccess: true);
        return new(game, owner, other, otherNote.Id);
    }

    private static async Task VerifyPlayerPortalBrowserAsync(ApplicationDbContext db, PortalData data, string connection, string browser)
    {
        db.Roles.AddRange(new IdentityRole("Admin") { NormalizedName = "ADMIN" },
            new IdentityRole("Player") { NormalizedName = "PLAYER" });
        await db.SaveChangesAsync();
        var admin = await AddUserAsync(db, "portal-admin@example.test", "ADMIN");
        var player = await AddUserAsync(db, "portal-player@example.test", "PLAYER");
        var playerIdentity = await db.Users.SingleAsync(x => x.Email == player);
        await db.Players.Where(x => x.Id == data.Owner.Id).ExecuteUpdateAsync(x => x.SetProperty(p => p.UserId, playerIdentity.Id));
        await db.Notifications.Where(x => x.UserId == data.Owner.UserId).ExecuteUpdateAsync(x => x.SetProperty(p => p.UserId, playerIdentity.Id));

        var now = DateTime.UtcNow;
        var actionTournament = TestData.Tournament(data.Game, TournamentStatus.RegistrationOpen);
        actionTournament.Name = "Portal Action Cup";
        actionTournament.Slug = "portal-action-cup";
        actionTournament.StartDate = now.AddDays(4);
        actionTournament.EndDate = now.AddDays(5);
        actionTournament.RegistrationOpenDate = now.AddDays(-1);
        actionTournament.RegistrationDeadline = now.AddDays(1);
        db.Tournaments.Add(actionTournament);
        await db.SaveChangesAsync();

        await db.Tournaments.Where(x => x.Slug == "portal-cup-00").ExecuteUpdateAsync(x =>
            x.SetProperty(t => t.StartDate, now.AddMinutes(20)));
        await db.Payments.Where(x => x.TransactionReference == "PORTAL-00").ExecuteUpdateAsync(x =>
            x.SetProperty(p => p.Status, PaymentStatus.Pending).SetProperty(p => p.CreatedDate, now));

        var address = new Uri($"http://127.0.0.1:{FindPort()}");
        var appDirectory = FindAppDirectory();
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = appDirectory, UseShellExecute = false };
        start.ArgumentList.Add(typeof(App).Assembly.Location);
        start.ArgumentList.Add("--urls");
        start.ArgumentList.Add(address.ToString());
        start.Environment["DOTNET_ENVIRONMENT"] = "Development";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["ConnectionStrings__DefaultConnection"] = connection;
        start.Environment["Logging__LogLevel__Default"] = "Warning";
        using var process = Process.Start(start)!;
        try
        {
            using var anonymous = Client(address);
            await WaitForStartupAsync(process, anonymous);
            foreach (var route in new[] { "tournaments", "my-tournaments", "ranking", "payments", "notifications" })
                await AssertDeniedAsync(anonymous, "/dashboard/" + route, "/login");
            await VerifyInteractiveDashboardAsync(browser, appDirectory, address, player, admin, [], verifyPlayerPortal: true);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
    }

    private sealed class PlayerPortalSqlFactAttribute : FactAttribute
    {
        public PlayerPortalSqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PortalSqlServer)))
                Skip = $"Set {PortalSqlServer} to an approved disposable SQL Server instance.";
        }
    }
}
