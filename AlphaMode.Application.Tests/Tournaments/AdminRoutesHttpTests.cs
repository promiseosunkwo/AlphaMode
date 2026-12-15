using AlphaMode.Infastructure.Persistence;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Enums;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Components;
using AlphaMode.Domain.Identity;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using static AlphaMode.Application.Tests.Tournaments.TournamentQualificationSqlServerTests;

namespace AlphaMode.Application.Tests.Tournaments;

public sealed partial class AdminRoutesHttpTests
{
    private const string Password = "TemporaryVerification9";

    [QualificationSqlServerFact]
    public async Task ActualApplicationChallengesAnonymousAndPlayerAndAllowsAdminAcrossAllRoutes()
    {
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = Environment.GetEnvironmentVariable(ServerVariable),
            InitialCatalog = $"AlphaModeAdminAuthorization_{Guid.NewGuid():N}",
            IntegratedSecurity = true,
            TrustServerCertificate = true
        };
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(connection.ConnectionString).Options);

        try
        {
            Assert.False(db.Database.HasPendingModelChanges());
            await db.Database.MigrateAsync();
            var game = TestData.Game();
            var tournament = TestData.Tournament(game);
            tournament.Slug = "authorization-fixture";
            var draft = TestData.Tournament(game, TournamentStatus.Draft);
            var completed = TestData.Tournament(game, TournamentStatus.Completed);
            var qualifying = TestData.Tournament(game, TournamentStatus.Upcoming);
            qualifying.EntryMode = TournamentEntryMode.TournamentWithQualifiers;
            qualifying.Format = TournamentFormat.SingleElimination;
            qualifying.RegistrationOpenDate = DateTime.UtcNow.AddDays(1);
            qualifying.RegistrationDeadline = DateTime.UtcNow.AddDays(2);
            qualifying.CheckInOpensUtc = DateTime.UtcNow.AddDays(3);
            qualifying.CheckInClosesUtc = DateTime.UtcNow.AddDays(4);
            qualifying.StartDate = DateTime.UtcNow.AddDays(5);
            qualifying.EndDate = DateTime.UtcNow.AddDays(6);
            qualifying.Stages.Add(new() { Ordinal = 1, Kind = TournamentStageKind.Qualification, Format = qualifying.Format });
            qualifying.Stages.Add(new() { Ordinal = 2, Kind = TournamentStageKind.Championship, Format = qualifying.Format, RequiredEntrants = 32 });
            draft.Slug = "authorization-draft";
            completed.Slug = "authorization-completed";
            qualifying.Slug = "authorization-qualification";
            db.AddRange(tournament, draft, completed, qualifying);
            db.Roles.AddRange(new IdentityRole("Admin") { NormalizedName = "ADMIN" },
                new IdentityRole("Player") { NormalizedName = "PLAYER" });
            await db.SaveChangesAsync();
            var entrants = new[] { TestData.Player("A-very-long-qualification-gamer-tag"), TestData.Player("B-qualification-player"),
                TestData.Player("C-qualification-player"), TestData.Player("D-qualification-player") };
            db.AddRange(entrants);
            var directMatch = TestData.Match(game, entrants[0], entrants[1], tournament);
            directMatch.RoundNumber = 1;
            db.Add(directMatch);
            await db.SaveChangesAsync();
            var clock = new TournamentQualificationTests.TestClock { UtcNow = DateTime.UtcNow.AddHours(-2) };
            var published = await ChampionshipCompetitionSqlServerTests.SeedAndQualifyAsync(db, clock, game.Id, entrants, 2);
            var competition = new ChampionshipCompetition(db, new SqlServerTournamentRegistrationLock(db),
                new QualificationOptions(true), clock, TestActor.Admin);
            Assert.True((await competition.DrawAsync(published.Id)).Succeeded);
            Assert.True((await competition.PublishAsync(published.Id, 1)).Succeeded);
            var matchId = await db.Matches.Where(m => m.TournamentId == published.Id && m.ChampionshipStageId != null)
                .Select(m => m.Id).SingleAsync();
            Assert.True((await competition.StartAsync(published.Id, matchId)).Succeeded);
            var privateRound = await ChampionshipCompetitionSqlServerTests.SeedAndQualifyAsync(db, clock, game.Id, entrants, 2);
            Assert.True((await competition.DrawAsync(privateRound.Id)).Succeeded);
            var scoringEnabled = Environment.GetEnvironmentVariable("ALPHAMODE_ADMIN_UI_RESULTS") == "true";
            var admin = await AddUserAsync(db, "admin-authorization@example.test", "ADMIN");
            var player = await AddUserAsync(db, "player-authorization@example.test", "PLAYER");

            var appDirectory = FindAppDirectory();
            var port = FindPort();
            var address = new Uri($"http://127.0.0.1:{port}");
            var start = new ProcessStartInfo("dotnet") { WorkingDirectory = appDirectory, UseShellExecute = false };
            start.ArgumentList.Add(typeof(App).Assembly.Location);
            start.ArgumentList.Add("--urls");
            start.ArgumentList.Add(address.ToString());
            start.Environment["DOTNET_ENVIRONMENT"] = "Development";
            start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
            start.Environment["ConnectionStrings__DefaultConnection"] = connection.ConnectionString;
            start.Environment["Features__TournamentWithQualifiers"] = "true";
            start.Environment["Championship__ResultsEnabled"] = scoringEnabled ? "true" : "false";
            start.Environment["Logging__LogLevel__Default"] = "Warning";
            start.Environment["HTTP_PROXY"] = "http://127.0.0.1:1";
            start.Environment["HTTPS_PROXY"] = "http://127.0.0.1:1";

            using var process = Process.Start(start)!;
            try
            {
                using var anonymous = Client(address);
                using var playerClient = Client(address);
                using var adminClient = Client(address);
                await WaitForStartupAsync(process, anonymous);
                await SignInAsync(playerClient, player);
                await SignInAsync(adminClient, admin);

                string[] routes =
                [
                    "/admin/dashboard", "/admin/games", "/admin/matches", "/admin/notifications",
                    "/admin/payments", "/admin/players", "/admin/prize-pools", "/admin/registrations",
                    "/admin/reports", "/admin/settings", "/admin/tournaments", "/admin/bank-accounts/ownership",
                    $"/admin/tournaments/{tournament.Id}/fixtures",
                    $"/admin/tournaments/{tournament.Id}/participants"
                ];
                foreach (var path in routes)
                {
                    await AssertDeniedAsync(anonymous, path, "/login");
                    await AssertDeniedAsync(playerClient, path, "/Account/AccessDenied");
                    using var response = await adminClient.GetAsync(path);
                    Assert.True(response.IsSuccessStatusCode, $"{path}: {response.StatusCode}");
                    var html = await response.Content.ReadAsStringAsync();
                    Assert.Contains("adm-shell", html);
                    if (path == "/admin/dashboard")
                        Assert.Contains("Command centre", html);
                }

                Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/tournaments")).StatusCode);
                Assert.Equal(HttpStatusCode.Redirect, (await anonymous.GetAsync("/dashboard")).StatusCode);
                Assert.Equal(HttpStatusCode.OK, (await playerClient.GetAsync("/dashboard")).StatusCode);
                if (Environment.GetEnvironmentVariable("ALPHAMODE_AUTH_TEST_BROWSER") is { Length: > 0 } browser)
                    await VerifyInteractiveDashboardAsync(browser, appDirectory, address, player, admin, [tournament.Id, draft.Id, completed.Id, qualifying.Id, privateRound.Id, published.Id]);
            }
            finally
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static async Task VerifyInteractiveDashboardAsync(string browser, string appDirectory, Uri address,
        string player, string admin, Guid[] tournaments, bool verifyPaging = false, bool verifyPlayerPortal = false,
        Guid? directAdmissionTournament = null, bool verifyManualCheckout = false, bool verifyManualPayment = false, bool verifyReconciliation = false, Guid? leagueSeason = null, Guid? leagueRecoverySeason = null, string? qualificationPath = null, bool verifyPaidTransfer = false,
        Guid[]? seasonCompletionCases = null)
    {
        var command = new ProcessStartInfo("node") { WorkingDirectory = appDirectory, UseShellExecute = false };
        command.ArgumentList.Add("--experimental-websocket");
        command.ArgumentList.Add(Path.Combine(appDirectory, "Tests", "AdminDashboard.browser.cjs"));
        command.ArgumentList.Add(browser);
        command.ArgumentList.Add(address.ToString());
        command.ArgumentList.Add(player);
        command.ArgumentList.Add(admin);
        foreach (var tournament in tournaments) command.ArgumentList.Add(tournament.ToString());
        command.Environment["ALPHAMODE_BROWSER_TEST_PASSWORD"] = Password;
        if (verifyPaging) command.Environment["ALPHAMODE_ADMIN_PAGING_BROWSER"] = "true";
        if (verifyPlayerPortal) command.Environment["ALPHAMODE_PLAYER_PORTAL_BROWSER"] = "true";
        if (verifyManualCheckout) command.Environment["ALPHAMODE_MANUAL_CHECKOUT_BROWSER"] = "true";
        if (verifyManualPayment) command.Environment["ALPHAMODE_MANUAL_VERIFICATION_BROWSER"] = "true";
        if (verifyReconciliation) command.Environment["ALPHAMODE_RECONCILIATION_BROWSER"] = "true";
        if (directAdmissionTournament.HasValue) command.Environment["ALPHAMODE_LEAGUE_ADMISSION_BROWSER_TOURNAMENT"] = directAdmissionTournament.Value.ToString();
        if (leagueSeason.HasValue) command.Environment["ALPHAMODE_LEAGUE_SEASON_BROWSER"] = leagueSeason.Value.ToString();
        if (seasonCompletionCases is not null)
            command.Environment["ALPHAMODE_LEAGUE_COMPLETION_BROWSER"] = string.Join(",", seasonCompletionCases);
        if (leagueRecoverySeason.HasValue) command.Environment["ALPHAMODE_LEAGUE_RECOVERY_BROWSER"] = leagueRecoverySeason.Value.ToString();
        if (verifyPaidTransfer) command.Environment["ALPHAMODE_PAID_LEAGUE_TRANSFER_BROWSER"] = "true";
        if (qualificationPath is not null) command.Environment["ALPHAMODE_QUALIFICATION_PLAYOFF_BROWSER"] = qualificationPath;
        using var browserTest = Process.Start(command)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        try
        {
            await browserTest.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, browserTest.ExitCode);
        }
        finally
        {
            if (!browserTest.HasExited)
                browserTest.Kill(entireProcessTree: true);
        }
    }

    private static async Task AssertDeniedAsync(HttpClient client, string path, string expectedPath)
    {
        using var response = await client.GetAsync(path);
        Assert.True(response.StatusCode == HttpStatusCode.Redirect, $"{path}: {response.StatusCode}");
        Assert.Equal(expectedPath, new Uri(client.BaseAddress!, response.Headers.Location!).AbsolutePath);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("adm-shell", body);
        Assert.DoesNotContain("Command centre", body);
    }

    private static async Task<string> AddUserAsync(ApplicationDbContext db, string email, string roleName)
    {
        var user = new ApplicationUser
        {
            UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email,
            NormalizedEmail = email.ToUpperInvariant(), SecurityStamp = Guid.NewGuid().ToString()
        };
        user.PasswordHash = new PasswordHasher<ApplicationUser>().HashPassword(user, Password);
        var role = await db.Roles.SingleAsync(item => item.NormalizedName == roleName);
        db.Users.Add(user);
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = user.Id, RoleId = role.Id });
        if (roleName == "ADMIN")
            db.UserClaims.AddRange(AlphaMode.Services.AdministrativeGrantManagementService.AvailableGrants.Select(grant =>
                new IdentityUserClaim<string> { UserId = user.Id, ClaimType = AlphaMode.Services.DatabaseAdministrativeGrantReader.ClaimType, ClaimValue = grant }));
        await db.SaveChangesAsync();
        return email;
    }

    private static async Task SignInAsync(HttpClient client, string email)
    {
        var html = await client.GetStringAsync("/login");
        var token = Regex.Match(html, """name="__RequestVerificationToken"\s+value="([^"]+)" """.TrimEnd()).Groups[1].Value;
        Assert.NotEmpty(token);
        using var payload = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login", ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token),
            ["Input.Email"] = email, ["Input.Password"] = Password
        });
        using var response = await client.PostAsync("/login", payload);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("Set-Cookie", out var cookies) &&
            cookies.Any(cookie => cookie.StartsWith(".AspNetCore.Identity.Application=", StringComparison.Ordinal)));
    }

    private static HttpClient Client(Uri address) =>
        new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }) { BaseAddress = address };

    private static async Task WaitForStartupAsync(Process process, HttpClient client)
    {
        for (var attempt = 0; attempt < 80 && !process.HasExited; attempt++)
        {
            try
            {
                using var response = await client.GetAsync("/login");
                if (response.IsSuccessStatusCode)
                    return;
            }
            catch (HttpRequestException)
            {
                // Kestrel has not started listening yet.
            }
            await Task.Delay(250);
        }
        throw new InvalidOperationException("The isolated authorization test application did not start.");
    }

    private static int FindPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string FindAppDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "AlphaMode");
            if (File.Exists(Path.Combine(candidate, "AlphaMode.Web.csproj")))
                return candidate;
        }
        throw new DirectoryNotFoundException("Could not locate the AlphaMode web content root.");
    }
}
