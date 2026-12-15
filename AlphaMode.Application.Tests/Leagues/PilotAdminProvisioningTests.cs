using AlphaMode.Application.Tests.Support;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;

namespace AlphaMode.Application.Tests.Leagues;

public sealed class PilotAdminProvisioningTests
{
    [Theory]
    [InlineData("Production", true, "AlphaModePilotDb", true)]
    [InlineData("Development", false, "AlphaModePilotDb", true)]
    [InlineData("Development", true, "AlphaModeDb", true)]
    [InlineData("Development", true, "AlphaModePilotDb", false)]
    public async Task UnsafeContextIsDeniedBeforeIdentityOrDatabaseAccess(
        string environment, bool enabled, string catalog, bool admin)
    {
        using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer($@"Server=DESKTOP-A8BADGT\MSSQLSERVER02;Database={catalog};Integrated Security=True").Options);
        var service = new PilotAdminProvisioning(db, new TestEnvironment { EnvironmentName = environment },
            Configuration(enabled), new TestActor("actor", admin), null!, null!);

        Assert.False(await service.CanAccessAsync());
        Assert.False((await service.ProvisionAsync("pilot-settlement-verifier", "Test", Guid.NewGuid())).Succeeded);
    }

    [Fact]
    public async Task OrdinaryGrantManagerCannotIssueProvisioningPermissionOrAssignItToSelf()
    {
        var config = Configuration(true, new Dictionary<string, string?> { ["AdministrativeGrants:Managers:0"] = "test-admin" });
        var service = new AdministrativeGrantManagementService(null!, TestActor.Admin, config);
        var grant = DatabaseAdministrativeGrantReader.PilotAdminProvision;

        Assert.False((await service.SetAsync("another-admin", grant, true, "Test")).Succeeded);
        Assert.False((await service.SetAsync("test-admin", grant, true, "Test")).Succeeded);
    }

    private static IConfiguration Configuration(bool enabled, Dictionary<string, string?>? values = null)
    {
        values ??= new();
        values["DevelopmentPilot:Enabled"] = enabled.ToString();
        values["LeagueQualificationActivation:AllowedCatalog"] = "AlphaModePilotDb";
        values["LeagueInvitations:AllowedCatalog"] = "AlphaModePilotDb";
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "";
        public string ApplicationName { get; set; } = "";
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
