using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using AlphaMode.Application;
using AlphaMode.Application.Games.Interfaces;
using AlphaMode.Application.Tournaments.Interfaces;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Components;
using AlphaMode.Domain.Enums;
using AlphaMode.Domain.Identity;
using AlphaMode.Infrastructure;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AlphaMode.Application.Tests.Tournaments;

public sealed class GateC1Provisioning
{
    [GateC1Fact]
    public async Task PrepareDraftAndTestIdentities()
    {
        var manifest = Path.GetFullPath(Environment.GetEnvironmentVariable("ALPHAMODE_GATE_C1_MANIFEST")!);
        var root = Path.GetDirectoryName(manifest)!;
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(manifest));
        var input = json.RootElement;
        var run = input.GetProperty("RunId").GetString()!;
        var database = input.GetProperty("Database").GetString()!;
        const string server = @"DESKTOP-A8BADGT\MSSQLSERVER02";
        const string sha = "637F1EBC1C259465143E6A78EC0A7B97B4497E93DEE71214F78E752D3F3F5E8F";
        Assert.Matches(@"^\d{8}T\d{6}Z$", run);
        Assert.Equal("AlphaModeGateC_" + run, database);
        Assert.Equal(server, input.GetProperty("Server").GetString());
        Assert.Equal("AlphaModeDb", input.GetProperty("Source").GetString());
        Assert.Equal(sha, input.GetProperty("HistoricalSha256").GetString());
        Assert.Equal($"AlphaMode-GateC1-{run}", Path.GetFileName(root));
        Assert.Equal(sha, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(root, "CloneBefore.psv")))));
        Assert.False(File.Exists(Path.Combine(root, "Provisioned.json")));

        var connection = new SqlConnectionStringBuilder
        {
            DataSource = server, InitialCatalog = database, IntegratedSecurity = true, TrustServerCertificate = true
        };
        await using (var live = new SqlConnection(connection.ConnectionString))
        {
            await live.OpenAsync();
            await using var check = live.CreateCommand();
            check.CommandText = """
                SELECT CONCAT(DB_NAME(), '|', CONVERT(nvarchar(128), SERVERPROPERTY('ServerName')), '|',
                    (SELECT COUNT(*) FROM dbo.__EFMigrationsHistory), '|',
                    (SELECT MAX(MigrationId) FROM dbo.__EFMigrationsHistory))
                """;
            Assert.Equal($"{database}|{server}|19|20261210145410_AddChampionshipPersistenceFoundation",
                (string?)await check.ExecuteScalarAsync());
        }

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connection.ConnectionString
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddSingleton(new QualificationOptions(true));
        services.AddSingleton(new ChampionshipResultOptions(false));
        services.AddApplication();
        services.AddInfrastructure(config);
        services.AddIdentityCore<ApplicationUser>(options => options.Password.RequireNonAlphanumeric = false)
            .AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        var authentication = new ProvisioningAuthentication();
        services.AddSingleton<AuthenticationStateProvider>(authentication);
        services.AddScoped<IQualificationAdministrator, QualificationAdministrator>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var administrator = new ApplicationUser
        {
            UserName = $"c1-{run}-admin@example.test", Email = $"c1-{run}-admin@example.test",
            FirstName = "Gate C", LastName = "Administrator", GamerTag = $"C1{run}Admin"
        };
        var adminPassword = Password();
        Assert.True((await users.CreateAsync(administrator, adminPassword)).Succeeded);
        Assert.True((await users.AddToRoleAsync(administrator, "Admin")).Succeeded);
        Assert.True(await users.CheckPasswordAsync(administrator, adminPassword));
        var principalFactory = scope.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>();
        authentication.State = new AuthenticationState(await principalFactory.CreateAsync(administrator));

        var start = DateTime.UtcNow.Date.AddDays(2).AddHours(18);
        var open = start.AddHours(-4);
        var close = start.AddHours(-2);
        var checkInOpen = close.AddMinutes(10);
        var checkInClose = start.AddMinutes(-15);
        var gameName = $"AlphaMode Gate C {run}";
        var game = await scope.ServiceProvider.GetRequiredService<IGameService>().CreateAsync(new()
        {
            Name = gameName, Version = "Acceptance", Platform = "PC"
        });
        Assert.True(game.Succeeded, game.Error);
        var tournament = await scope.ServiceProvider.GetRequiredService<ITournamentService>().CreateAsync(new()
        {
            Name = "AlphaMode Test Championship", Description = $"Disposable acceptance run {run}",
            GameId = game.Value, EntryMode = TournamentEntryMode.TournamentWithQualifiers,
            Format = TournamentFormat.SingleElimination, FinalistCount = 32, EntryFee = 0,
            RegistrationOpenDate = open, RegistrationDeadline = close, CheckInOpensUtc = checkInOpen,
            CheckInClosesUtc = checkInClose, StartDate = start, EndDate = start.AddDays(1)
        });
        Assert.True(tournament.Succeeded, tournament.Error);

        var appDirectory = FindAppDirectory();
        var port = FindPort();
        var address = new Uri($"http://127.0.0.1:{port}");
        var command = new ProcessStartInfo("dotnet") { WorkingDirectory = appDirectory, UseShellExecute = false };
        command.ArgumentList.Add(typeof(App).Assembly.Location);
        command.ArgumentList.Add("--urls");
        command.ArgumentList.Add(address.ToString());
        command.Environment["DOTNET_ENVIRONMENT"] = "Development";
        command.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        command.Environment["ConnectionStrings__DefaultConnection"] = connection.ConnectionString;
        command.Environment["Features__TournamentWithQualifiers"] = "true";
        command.Environment["Championship__ResultsEnabled"] = "false";
        command.Environment["Logging__LogLevel__Default"] = "Warning";
        command.Environment["HTTP_PROXY"] = "http://127.0.0.1:1";
        command.Environment["HTTPS_PROXY"] = "http://127.0.0.1:1";

        var accounts = new List<Credential> { new(administrator.Email!, adminPassword) };
        var players = new List<object>();
        using var process = Process.Start(command)!;
        try
        {
            using var anonymous = Client(address);
            await WaitForStartupAsync(process, anonymous);
            using var admin = Client(address);
            await SignInAsync(admin, accounts[0]);
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/admin/tournaments")).StatusCode);
            Assert.Equal(HttpStatusCode.Redirect, (await anonymous.GetAsync("/admin/tournaments")).StatusCode);

            for (var i = 1; i <= 40; i++)
            {
                var email = $"c1-{run}-p{i:D2}@example.test";
                var tag = $"C1{run}P{i:D2}";
                var credential = new Credential(email, Password());
                using var client = Client(address);
                var html = await client.GetStringAsync("/register");
                using var fields = Form(html, "register", new()
                {
                    ["Input.FirstName"] = "Gate C", ["Input.LastName"] = $"Player {i:D2}",
                    ["Input.GamerTag"] = tag, ["Input.Email"] = email,
                    ["Input.Password"] = credential.Password, ["Input.ConfirmPassword"] = credential.Password,
                    ["Input.AcceptTerms"] = "true"
                });
                using var response = await client.PostAsync("/register", fields);
                Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
                var user = await users.FindByEmailAsync(email);
                Assert.NotNull(user);
                Assert.Equal("Player", Assert.Single(await users.GetRolesAsync(user)));
                var profile = await db.Players.AsNoTracking().SingleAsync(p => p.UserId == user.Id);
                Assert.True(profile.IsActive);
                Assert.Equal(tag, profile.GamerTag);
                if (i == 1)
                {
                    using var returningPlayer = Client(address);
                    await SignInAsync(returningPlayer, credential);
                    using var denied = await returningPlayer.GetAsync("/admin/tournaments");
                    Assert.Equal("/Account/AccessDenied", new Uri(address, denied.Headers.Location!).AbsolutePath);
                    Assert.Equal(HttpStatusCode.OK, (await returningPlayer.GetAsync("/dashboard")).StatusCode);
                }
                accounts.Add(credential);
                players.Add(new { user.Id, ProfileId = profile.Id, GamerTag = tag, Email = email });
            }

            var draft = await db.Tournaments.AsNoTracking().Include(t => t.Stages).SingleAsync(t => t.Id == tournament.Value);
            Assert.Equal(TournamentStatus.Draft, draft.Status);
            Assert.Equal(32, draft.Stages.Single(s => s.Kind == TournamentStageKind.Championship).RequiredEntrants);
            Assert.False(await db.TournamentRegistrations.AnyAsync(r => r.TournamentId == draft.Id));
            Assert.False(await db.Matches.AnyAsync(m => m.TournamentId == draft.Id));
            Assert.False(await db.Rankings.AnyAsync(r => r.GameId == game.Value));

            await SaveCredentialsAsync(root, accounts);
            await File.WriteAllTextAsync(Path.Combine(root, "Provisioned.json"), JsonSerializer.Serialize(new
            {
                RunId = run, Database = database, GameId = game.Value, GameName = gameName,
                TournamentId = draft.Id, draft.Slug, AdminId = administrator.Id, Players = players,
                RegistrationOpenUtc = open, RegistrationCloseUtc = close, CheckInOpenUtc = checkInOpen,
                CheckInCloseUtc = checkInClose, StartUtc = start, EndUtc = draft.EndDate,
                ResultsEnabled = false, Status = "Draft", Browser = "HTTP login verified"
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
    }

    private static async Task SaveCredentialsAsync(string path, List<Credential> accounts)
    {
        var command = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true };
        command.ArgumentList.Add("-NoProfile");
        command.ArgumentList.Add("-Command");
        command.ArgumentList.Add("$ErrorActionPreference='Stop'; $data=[Console]::In.ReadToEnd() | ConvertTo-Json -Compress; " +
            "$secure=ConvertTo-SecureString $data -AsPlainText -Force; $secure | ConvertFrom-SecureString | " +
            "Set-Content -LiteralPath (Join-Path $env:ALPHAMODE_C1_ARTIFACT 'Credentials.dpapi') -Encoding ASCII");
        command.Environment["ALPHAMODE_C1_ARTIFACT"] = path;
        using var process = Process.Start(command)!;
        await process.StandardInput.WriteAsync(JsonSerializer.Serialize(accounts));
        process.StandardInput.Close();
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
    }

    private static async Task SignInAsync(HttpClient client, Credential credential)
    {
        var html = await client.GetStringAsync("/login");
        using var fields = Form(html, "login", new()
        {
            ["Input.Email"] = credential.Email, ["Input.Password"] = credential.Password
        });
        using var response = await client.PostAsync("/login", fields);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("Set-Cookie", out var cookies) &&
            cookies.Any(cookie => cookie.StartsWith(".AspNetCore.Identity.Application=", StringComparison.Ordinal)));
    }

    private static FormUrlEncodedContent Form(string html, string handler, Dictionary<string, string> values)
    {
        values["_handler"] = handler;
        values["__RequestVerificationToken"] = WebUtility.HtmlDecode(
            Regex.Match(html, """name="__RequestVerificationToken"\s+value="([^"]+)" """.TrimEnd()).Groups[1].Value);
        Assert.NotEmpty(values["__RequestVerificationToken"]);
        return new FormUrlEncodedContent(values);
    }

    private static HttpClient Client(Uri address) =>
        new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }) { BaseAddress = address };

    private static string Password() => "Aa9" + Convert.ToHexString(RandomNumberGenerator.GetBytes(15));

    private static async Task WaitForStartupAsync(Process process, HttpClient client)
    {
        for (var attempt = 0; attempt < 80 && !process.HasExited; attempt++)
        {
            try
            {
                using var result = await client.GetAsync("/login");
                if (result.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { }
            await Task.Delay(250);
        }
        throw new InvalidOperationException("Isolated C1 application did not start.");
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
            var path = Path.Combine(directory.FullName, "AlphaMode");
            if (File.Exists(Path.Combine(path, "AlphaMode.Web.csproj"))) return path;
        }
        throw new DirectoryNotFoundException("Could not find AlphaMode web content root.");
    }

    private sealed class ProvisioningAuthentication : AuthenticationStateProvider
    {
        public AuthenticationState State { get; set; } = new(new());
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(State);
    }

    private sealed record Credential(string Email, string Password);

    internal sealed class GateC1FactAttribute : FactAttribute
    {
        public GateC1FactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ALPHAMODE_GATE_C1_MANIFEST")))
                Skip = "Requires an explicitly prepared and verified disposable Gate C clone.";
        }
    }
}
