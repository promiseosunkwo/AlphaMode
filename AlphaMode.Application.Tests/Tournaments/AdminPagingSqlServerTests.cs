using System.Data.Common;
using System.Diagnostics;
using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Dashboards.Services;
using AlphaMode.Application.Notifications.Services;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Components;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit.Abstractions;

namespace AlphaMode.Application.Tests.Tournaments;

public sealed partial class AdminRoutesHttpTests
{
    private const string AdminPagingSqlServer = "ALPHAMODE_ADMIN_PAGING_TEST_SQL_SERVER";

    private ITestOutputHelper? PagingOutput { get; }

    public AdminRoutesHttpTests(ITestOutputHelper output) => PagingOutput = output;

    [AdminPagingSqlFact]
    public Task AdminPagingOnDisposableSqlServer() => VerifyAdminPagingAsync(PagingOutput);

    private async Task VerifyAdminPagingAsync(ITestOutputHelper? output)
    {
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = Environment.GetEnvironmentVariable(AdminPagingSqlServer),
            InitialCatalog = $"AlphaModeAdminPagingTest_{Guid.NewGuid():N}",
            IntegratedSecurity = true,
            TrustServerCertificate = true,
            ConnectTimeout = 10
        };
        var commands = new SqlReads();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(connection.ConnectionString).AddInterceptors(commands).Options;
        await using var db = new ApplicationDbContext(options);
        var created = false;
        try
        {
            // Create only the new random test catalog from the current EF model.
            created = await db.Database.EnsureCreatedAsync();
            Assert.True(created);
            var data = await AdminPagingTests.SeedAsync(db);
            commands.Enabled = true;
            var clock = Stopwatch.StartNew();
            await AdminPagingTests.AssertBroadcastsAsync(new NotificationService(db, TestActor.Admin));
            output?.WriteLine($"Broadcast queries: {commands.Reads.Count} commands, {clock.ElapsedMilliseconds} ms including assertions and first-use translation.");
            Assert.Equal(10, commands.Reads.Count);
            Assert.All(commands.Reads, sql => Assert.Contains("GROUP BY", sql));
            Assert.Contains(commands.Reads, sql => sql.Contains("OFFSET") && sql.Contains("HAVING") && sql.Contains("COLLATE"));
            foreach (var sql in commands.Reads.TakeLast(2)) output?.WriteLine(sql);
            commands.Reads.Clear();
            clock.Restart();
            await AdminPagingTests.AssertReportsAsync(new AdminReportsQuery(db, TestActor.Admin), data);
            output?.WriteLine($"Audit and operational queries: {commands.Reads.Count} commands, {clock.ElapsedMilliseconds} ms including assertions and first-use translation.");
            Assert.Contains(commands.Reads, sql => sql.Contains("DISTINCT") && sql.Contains("OFFSET"));
            Assert.Contains(commands.Reads, sql => sql.Contains("SUM(") && sql.Contains("GROUP BY"));
            foreach (var sql in commands.Reads.TakeLast(9)) output?.WriteLine(sql);
            commands.Enabled = false;

            if (Environment.GetEnvironmentVariable("ALPHAMODE_ADMIN_PAGING_TEST_BROWSER") is { Length: > 0 } browser)
                await VerifyPagingBrowserAsync(db, connection.ConnectionString, browser);
        }
        finally
        {
            SqlConnection.ClearAllPools();
            if (created) await db.Database.EnsureDeletedAsync();
        }
    }

    internal static async Task VerifyPagingBrowserAsync(ApplicationDbContext db, string connection, string browser,
        Guid? directAdmissionTournament = null, Func<string, Task>? prepareCheckoutPlayer = null, bool verifyManualPayment = false, bool verifyReconciliation = false, Guid? leagueSeason = null, Guid? leagueRecoverySeason = null, string? qualificationPath = null, bool verifyPaidTransfer = false,
        Guid[]? seasonCompletionCases = null)
    {
        db.Roles.AddRange(new IdentityRole("Admin") { NormalizedName = "ADMIN" },
            new IdentityRole("Player") { NormalizedName = "PLAYER" });
        await db.SaveChangesAsync();
        var admin = await AddUserAsync(db, "paging-admin@example.test", "ADMIN");
        var player = await AddUserAsync(db, "paging-player@example.test", "PLAYER");
        if (prepareCheckoutPlayer is not null)
            await prepareCheckoutPlayer(player);
        var appDirectory = FindAppDirectory();
        var address = new Uri($"http://127.0.0.1:{FindPort()}");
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
            using var playerClient = Client(address);
            await WaitForStartupAsync(process, anonymous);
            await SignInAsync(playerClient, player);
            foreach (var path in new[] { "tournaments", "games", "prize-pools", "notifications", "reports", "league-seasons" })
            {
                await AssertDeniedAsync(anonymous, "/admin/" + path, "/login");
                await AssertDeniedAsync(playerClient, "/admin/" + path, "/Account/AccessDenied");
            }

            if (verifyManualPayment)
            {
                await AssertDeniedAsync(anonymous, "/admin/payments/verification", "/login");
                await AssertDeniedAsync(playerClient, "/admin/payments/verification", "/Account/AccessDenied");
            }
            if (verifyReconciliation)
            {
                await AssertDeniedAsync(anonymous, "/admin/payments/reconciliation", "/login");
                await AssertDeniedAsync(playerClient, "/admin/payments/reconciliation", "/Account/AccessDenied");
            }
            await VerifyInteractiveDashboardAsync(browser, appDirectory, address, player, admin, [],
                verifyPaging: !directAdmissionTournament.HasValue && prepareCheckoutPlayer is null && !verifyManualPayment && !verifyReconciliation && leagueSeason is null && leagueRecoverySeason is null && qualificationPath is null && seasonCompletionCases is null,
                directAdmissionTournament: directAdmissionTournament, verifyManualCheckout: prepareCheckoutPlayer is not null && !verifyReconciliation && !verifyPaidTransfer,
                verifyManualPayment: verifyManualPayment, verifyReconciliation: verifyReconciliation, leagueSeason: leagueSeason, leagueRecoverySeason: leagueRecoverySeason, qualificationPath: qualificationPath, verifyPaidTransfer: verifyPaidTransfer,
                seasonCompletionCases: seasonCompletionCases);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
    }

    private sealed class AdminPagingSqlFactAttribute : FactAttribute
    {
        public AdminPagingSqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AdminPagingSqlServer)))
                Skip = $"Set {AdminPagingSqlServer} to an approved disposable SQL Server instance.";
        }
    }

    private sealed class SqlReads : DbCommandInterceptor
    {
        public bool Enabled { get; set; }
        public List<string> Reads { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Enabled) Reads.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
