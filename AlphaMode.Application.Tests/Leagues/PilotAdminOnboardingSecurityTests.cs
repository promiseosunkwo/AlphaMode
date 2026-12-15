using System.Net;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Identity;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

namespace AlphaMode.Application.Tests.Leagues;

public sealed partial class LeagueSchemaSqlServerTests
{
    [Theory]
    [InlineData("Production", true, "DESKTOP-A8BADGT\\MSSQLSERVER02", "AlphaModePilotDb", true, true)]
    [InlineData("Development", false, "DESKTOP-A8BADGT\\MSSQLSERVER02", "AlphaModePilotDb", true, true)]
    [InlineData("Development", true, "wrong-server", "AlphaModePilotDb", true, true)]
    [InlineData("Development", true, "DESKTOP-A8BADGT\\MSSQLSERVER02", "AlphaModeDb", true, true)]
    [InlineData("Development", true, "DESKTOP-A8BADGT\\MSSQLSERVER02", "AlphaModePilotDb", false, true)]
    [InlineData("Development", true, "DESKTOP-A8BADGT\\MSSQLSERVER02", "AlphaModePilotDb", true, false)]
    public async Task PilotOnboardingRejectsUnsafeIssueContext(string environment, bool enabled, string server,
        string catalog, bool https, bool authenticatedAdmin)
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer($"Server={server};Database={catalog};Integrated Security=True").Options);
        var host = new OnboardingTestEnvironment { EnvironmentName = environment };
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DevelopmentPilot:Enabled"] = enabled.ToString(),
            ["LeagueQualificationActivation:AllowedCatalog"] = "AlphaModePilotDb",
            ["LeagueInvitations:AllowedCatalog"] = "AlphaModePilotDb"
        }).Build();
        var request = new DefaultHttpContext();
        request.Request.Scheme = https ? "https" : "http";
        request.Connection.RemoteIpAddress = IPAddress.Loopback;
        var provisioning = new PilotAdminProvisioning(db, host, config, new TestActor("actor", authenticatedAdmin), null!, null!);
        var service = new PilotAdminOnboarding(db, null!, provisioning, null!, host, config,
            new HttpContextAccessor { HttpContext = request });

        Assert.False(await service.CanManageAsync());
        Assert.False((await service.IssueAsync("target", true)).Succeeded);
    }

    [LeagueSqlFact]
    public Task PilotOnboardingRejectsWrongTargetStaleStampReplacementRevocationAndConcurrentReplay() =>
        WithDatabaseAsync(async (_, options) =>
        {
            using var provider = OnboardingServices(options, new EphemeralDataProtectionProvider());
            await using var scope = provider.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var db = services.GetRequiredService<ApplicationDbContext>();
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            var target = await SeedOnboardingAccountAsync(services);
            var other = await SeedOnboardingAccountAsync(services);
            var service = services.GetRequiredService<PilotAdminOnboarding>();
            Assert.False((await service.UpdateInvitationAsync("ungranted", target, true, default)).Succeeded);
            var first = await IssueTestCodeAsync(service, target);
            Assert.False((await service.RedeemInvitationAsync(other, first.Id, first.Secret, TestPassword(), default)).Succeeded);
            Assert.True((await users.UpdateSecurityStampAsync((await users.FindByIdAsync(target))!)).Succeeded);
            Assert.False((await service.RedeemInvitationAsync(target, first.Id, first.Secret, TestPassword(), default)).Succeeded);

            var replaced = await IssueTestCodeAsync(service, target);
            var current = await IssueTestCodeAsync(service, target);
            Assert.False((await service.RedeemInvitationAsync(target, replaced.Id, replaced.Secret, TestPassword(), default)).Succeeded);
            Assert.True((await service.UpdateInvitationAsync("issue-admin", target, false, default)).Succeeded);
            Assert.False((await service.RedeemInvitationAsync(target, current.Id, current.Secret, TestPassword(), default)).Succeeded);

            current = await IssueTestCodeAsync(service, target);
            Assert.False((await service.RedeemInvitationAsync(target, current.Id, current.Secret, "x", default)).Succeeded);
            await using var competitor = provider.CreateAsyncScope();
            var second = competitor.ServiceProvider.GetRequiredService<PilotAdminOnboarding>();
            var attempts = await Task.WhenAll(
                service.RedeemInvitationAsync(target, current.Id, current.Secret, TestPassword(), default),
                second.RedeemInvitationAsync(target, current.Id, current.Secret, TestPassword(), default));
            Assert.Single(attempts.Where(x => x.Succeeded));
            Assert.False((await service.RedeemInvitationAsync(target, current.Id, current.Secret, TestPassword(), default)).Succeeded);
            Assert.False((await service.UpdateInvitationAsync("issue-admin", target, true, default)).Succeeded);
            var active = Assert.IsType<ApplicationUser>(await users.FindByIdAsync(target));
            Assert.Null(active.LockoutEnd);
            Assert.True(await users.HasPasswordAsync(active));
            Assert.Empty(await users.GetClaimsAsync(active));
            Assert.Single(await db.AuditLogs.Where(x => x.EntityId == target &&
                x.Action == "PilotAdminOnboardingActivated").ToListAsync());
        }, useMigrations: true);

    [LeagueSqlFact]
    public Task PilotOnboardingExpiryAndAuditFailureLeaveAccountLockedAndPasswordless() =>
        WithDatabaseAsync(async (_, options) =>
        {
            var protection = new EphemeralDataProtectionProvider();
            using var provider = OnboardingServices(options, protection);
            await using var scope = provider.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var db = services.GetRequiredService<ApplicationDbContext>();
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            var target = await SeedOnboardingAccountAsync(services);
            var service = services.GetRequiredService<PilotAdminOnboarding>();
            var code = await IssueTestCodeAsync(service, target);

            using var expiredProvider = OnboardingServices(options, protection, TimeSpan.Zero);
            await using var expiredScope = expiredProvider.CreateAsyncScope();
            var expired = expiredScope.ServiceProvider.GetRequiredService<PilotAdminOnboarding>();
            Assert.False((await expired.RedeemInvitationAsync(target, code.Id, code.Secret, TestPassword(), default)).Succeeded);
            await db.Database.ExecuteSqlRawAsync("""
                ALTER TABLE AuditLogs WITH NOCHECK ADD CONSTRAINT CK_TestRejectPilotActivation
                    CHECK (Action <> 'PilotAdminOnboardingActivated')
                """);
            Assert.False((await service.RedeemInvitationAsync(target, code.Id, code.Secret, TestPassword(), default)).Succeeded);
            var pending = Assert.IsType<ApplicationUser>(await users.FindByIdAsync(target));
            Assert.Equal(DateTimeOffset.MaxValue, pending.LockoutEnd);
            Assert.False(await users.HasPasswordAsync(pending));
            Assert.Empty(await users.GetClaimsAsync(pending));
            Assert.False(await db.AuditLogs.AnyAsync(x => x.Action == "PilotAdminOnboardingActivated"));
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE AuditLogs DROP CONSTRAINT CK_TestRejectPilotActivation");
            Assert.True((await service.RedeemInvitationAsync(target, code.Id, code.Secret, TestPassword(), default)).Succeeded);
        }, useMigrations: true);

    private static ServiceProvider OnboardingServices(DbContextOptions<ApplicationDbContext> options,
        IDataProtectionProvider protection, TimeSpan? lifespan = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(protection);
        services.AddScoped(_ => new ApplicationDbContext(options));
        services.AddScoped<IAdministrativeGrantReader, OnboardingFixtureGrants>();
        services.AddIdentityCore<ApplicationUser>(identity =>
        {
            identity.Password.RequiredLength = 8;
            identity.User.RequireUniqueEmail = true;
        }).AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>()
            .AddTokenProvider<PilotAdminOnboardingTokenProvider>(PilotAdminOnboardingTokenProvider.ProviderName);
        if (lifespan is { } limit)
            services.Configure<PilotAdminOnboardingTokenOptions>(configuration => configuration.TokenLifespan = limit);
        services.AddScoped(sp => new PilotAdminOnboarding(sp.GetRequiredService<ApplicationDbContext>(),
            sp.GetRequiredService<UserManager<ApplicationUser>>(), null!, sp.GetRequiredService<IAdministrativeGrantReader>(),
            null!, null!, null!));
        return services.BuildServiceProvider();
    }

    private static async Task<string> SeedOnboardingAccountAsync(IServiceProvider services)
    {
        var db = services.GetRequiredService<ApplicationDbContext>();
        var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
        if (!await roles.RoleExistsAsync("Admin")) Assert.True((await roles.CreateAsync(new IdentityRole("Admin"))).Succeeded);
        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        var email = $"onboarding-fixture-{Guid.NewGuid():N}@pilot.alphamode.invalid";
        var user = new ApplicationUser { UserName = email, Email = email, LockoutEnabled = true, LockoutEnd = DateTimeOffset.MaxValue };
        Assert.True((await users.CreateAsync(user)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, "Admin")).Succeeded);
        db.AuditLogs.Add(new AuditLog
        {
            Action = PilotAdminProvisioning.Provisioned, EntityName = nameof(ApplicationUser), EntityId = user.Id
        });
        await db.SaveChangesAsync();
        return user.Id;
    }

    private static async Task<(Guid Id, string Secret)> IssueTestCodeAsync(PilotAdminOnboarding service, string target)
    {
        var issued = await service.UpdateInvitationAsync("issue-admin", target, true, default);
        Assert.True(issued.Succeeded, issued.Error);
        return (Guid.ParseExact(issued.Value![..32], "N"), issued.Value[33..]);
    }

    private static string TestPassword() => $"Aa1!{Guid.NewGuid():N}";

    private sealed class OnboardingFixtureGrants : IAdministrativeGrantReader
    {
        public Task<bool> HasGrantAsync(string administratorId, string grant) =>
            Task.FromResult(administratorId == "issue-admin" && grant == DatabaseAdministrativeGrantReader.PilotAdminProvision);
    }

    private sealed class OnboardingTestEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "";
        public string ApplicationName { get; set; } = "";
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
