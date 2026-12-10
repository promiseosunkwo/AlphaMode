using System.Net;
using System.Text.RegularExpressions;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Players.Interfaces;
using AlphaMode.Application.Players.Services;
using AlphaMode.Components;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Identity;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AlphaMode.Application.Tests.Dashboards;

public sealed class AccountSettingsTests
{
    private const string OriginalPassword = "Original8Pass";
    private const string NewPassword = "Updated9Password";
    private const string AccountRoute = "/Account/Manage";
    private const string PasswordRoute = AccountRoute + "/ChangePassword";
    private const string SetPasswordRoute = AccountRoute + "/SetPassword";

    [Fact]
    public async Task ManageAccount_ProtectsRoutesAndPersistsOnlyValidChanges()
    {
        await using var app = BuildApp();
        var (userId, passwordlessId) = await SeedAsync(app.Services);
        await app.StartAsync();
        using var client = CreateClient(app);
        using var anonymous = await client.GetAsync(AccountRoute);
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        Assert.StartsWith("/login", anonymous.Headers.Location!.OriginalString.Contains("://")
            ? anonymous.Headers.Location.PathAndQuery : anonymous.Headers.Location.OriginalString);

        using var anonymousPost = await client.PostAsync(PasswordRoute, new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.Redirect, anonymousPost.StatusCode);
        await SignInAsync(client, userId);

        var profile = await client.GetStringAsync(AccountRoute);
        Assert.Contains("OriginalTag", profile);
        using var noToken = await client.PostAsync(AccountRoute, new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);

        using var duplicate = await SubmitAsync(client, AccountRoute, "profile",
            ("Profile.FirstName", "Changed"), ("Profile.LastName", "Player"), ("Profile.GamerTag", "TakenTag"));
        Assert.Contains("already being used", await ReadPageAsync(duplicate));
        using var invalid = await SubmitAsync(client, AccountRoute, "profile",
            ("Profile.FirstName", " "), ("Profile.LastName", "Player"), ("Profile.GamerTag", "UpdatedTag"));
        Assert.Contains("First name", await ReadPageAsync(invalid));
        using var saved = await SubmitAsync(client, AccountRoute, "profile",
            ("Profile.FirstName", "Changed"), ("Profile.LastName", "Player"), ("Profile.GamerTag", "UpdatedTag"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        using var savedPhone = await SubmitAsync(client, AccountRoute, "phone",
            ("Contact.PhoneNumber", "2025550142"));
        Assert.Equal(HttpStatusCode.Redirect, savedPhone.StatusCode);

        var email = await client.GetStringAsync(AccountRoute + "/Email");
        Assert.Contains("player@example.test", email);
        Assert.Contains("Unverified", email);
        Assert.Contains("Email delivery is unavailable", email);

        using var invalidPassword = await SubmitAsync(client, PasswordRoute, "change-password",
            ("Input.CurrentPassword", OriginalPassword), ("Input.NewPassword", "short"), ("Input.ConfirmPassword", "short"));
        var invalidHtml = await ReadPageAsync(invalidPassword);
        Assert.Contains("Passwords must be at least 8 characters", invalidHtml);
        Assert.DoesNotContain(OriginalPassword, invalidHtml);
        Assert.DoesNotContain("value=\"short\"", invalidHtml);
        using var wrongPassword = await SubmitAsync(client, PasswordRoute, "change-password",
            ("Input.CurrentPassword", "Wrong9Password"), ("Input.NewPassword", NewPassword), ("Input.ConfirmPassword", NewPassword));
        Assert.Contains("Incorrect password", await ReadPageAsync(wrongPassword));

        var previousStamp = await SecurityStampAsync(app.Services, userId);
        using var changed = await SubmitAsync(client, PasswordRoute, "change-password",
            ("Input.CurrentPassword", OriginalPassword), ("Input.NewPassword", NewPassword), ("Input.ConfirmPassword", NewPassword));
        Assert.Equal(HttpStatusCode.Redirect, changed.StatusCode);
        Assert.NotEqual(previousStamp, await SecurityStampAsync(app.Services, userId));
        var security = await client.GetStringAsync(AccountRoute + "/TwoFactorAuthentication");
        Assert.Contains("Two-factor authentication is off.", security);

        using var passwordless = CreateClient(app);
        await SignInAsync(passwordless, passwordlessId);
        using var route = await passwordless.GetAsync(PasswordRoute);
        Assert.Equal(HttpStatusCode.Redirect, route.StatusCode);
        Assert.EndsWith(SetPasswordRoute, route.Headers.Location!.OriginalString);
        using var set = await SubmitAsync(passwordless, SetPasswordRoute, "set-password",
            ("Input.NewPassword", NewPassword), ("Input.ConfirmPassword", NewPassword));
        Assert.Equal(HttpStatusCode.Redirect, set.StatusCode);

        await using var scope = app.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(userId))!;
        Assert.Equal("Changed", user.FirstName);
        Assert.Equal("UpdatedTag", user.GamerTag);
        Assert.Equal("2025550142", user.PhoneNumber);
        Assert.False(user.EmailConfirmed);
        Assert.False(await users.CheckPasswordAsync(user, OriginalPassword));
        Assert.True(await users.CheckPasswordAsync(user, NewPassword));
        Assert.True(await users.CheckPasswordAsync((await users.FindByIdAsync(passwordlessId))!, NewPassword));
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal("UpdatedTag", await db.Players.Where(x => x.UserId == userId).Select(x => x.GamerTag).SingleAsync());
    }

    [Theory]
    [InlineData("", "account-first-name")]
    [InlineData("/ChangePassword", "current-password")]
    [InlineData("/SetPassword", "Set password")]
    [InlineData("/Email", "Email delivery is unavailable")]
    [InlineData("/TwoFactorAuthentication", "Two-factor authentication is off.")]
    [InlineData("/EnableAuthenticator", "manual setup")]
    [InlineData("/GenerateRecoveryCodes", "Generate Recovery Codes")]
    public async Task ManageRoutes_RenderAfterAsynchronousUserLookup(string page, string expectedMarkup)
    {
        await using var app = BuildApp();
        var (userId, passwordlessId) = await SeedAsync(app.Services);
        if (page == "/GenerateRecoveryCodes")
        {
            await using var scope = app.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(userId))!;
            Assert.True((await users.ResetAuthenticatorKeyAsync(user)).Succeeded);
            Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
        }

        await app.StartAsync();
        using var client = CreateClient(app);
        using var anonymous = await client.GetAsync(AccountRoute + page);
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        Assert.Equal("/login", new Uri(client.BaseAddress!, anonymous.Headers.Location!).AbsolutePath);

        await SignInAsync(client, page == "/SetPassword" ? passwordlessId : userId);
        using var response = await client.GetAsync(AccountRoute + page);
        var html = await ReadPageAsync(response);
        Assert.Contains(expectedMarkup, html);
        if (page.Length == 0)
        {
            Assert.Contains("account-phone", html);
            Assert.Contains("OriginalTag", html);
        }
    }

    private static WebApplication BuildApp()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = typeof(App).Assembly.GetName().Name });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        builder.Services.AddCascadingAuthenticationState();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        var databaseName = Guid.NewGuid().ToString();
        builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseInMemoryDatabase(databaseName));
        builder.Services.AddScoped<IApplicationDbContext>(services => services.GetRequiredService<ApplicationDbContext>());
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<AlphaMode.Application.Tournaments.Services.IQualificationAdministrator, AlphaMode.Services.QualificationAdministrator>();
        builder.Services.AddScoped<IPlayerService, PlayerService>();
        builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
        {
            options.Password.RequiredLength = 8;
            options.Password.RequireNonAlphanumeric = false;
        }).AddEntityFrameworkStores<ApplicationDbContext>().AddDefaultTokenProviders();
        builder.Services.AddScoped<IUserStore<ApplicationUser>, AsyncUserStore>();
        builder.Services.ConfigureApplicationCookie(options => options.LoginPath = "/login");
        var accountNamespace = "AlphaMode.Components.Account.";
        var assembly = typeof(App).Assembly;
        builder.Services.AddScoped(assembly.GetType(accountNamespace + "IdentityUserAccessor", throwOnError: true)!);
        builder.Services.AddScoped(assembly.GetType(accountNamespace + "IdentityRedirectManager", throwOnError: true)!);
        builder.Services.AddSingleton(typeof(IEmailSender<ApplicationUser>),
            assembly.GetType(accountNamespace + "IdentityNoOpEmailSender", throwOnError: true)!);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAntiforgery();
        app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
        app.MapPost("/test-session/{id}", async (string id, UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn) =>
            await signIn.SignInAsync((await users.FindByIdAsync(id))!, false));
        return app;
    }

    private static async Task<(string Player, string Passwordless)> SeedAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var player = new ApplicationUser
        {
            UserName = "player@example.test", Email = "player@example.test",
            FirstName = "Original", LastName = "Player", GamerTag = "OriginalTag"
        };
        var passwordless = new ApplicationUser { UserName = "passwordless@example.test", GamerTag = "TakenTag" };
        Assert.True((await users.CreateAsync(player, OriginalPassword)).Succeeded);
        Assert.True((await users.CreateAsync(passwordless)).Succeeded);
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Players.AddRange(new Player { Id = Guid.NewGuid(), UserId = player.Id, GamerTag = player.GamerTag },
            new Player { Id = Guid.NewGuid(), UserId = passwordless.Id, GamerTag = passwordless.GamerTag });
        await db.SaveChangesAsync();
        return (player.Id, passwordless.Id);
    }

    private static HttpClient CreateClient(WebApplication app) =>
        new(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(app.Urls.Single()) };

    private static async Task SignInAsync(HttpClient client, string id)
    {
        using var response = await client.PostAsync($"/test-session/{id}", null);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<HttpResponseMessage> SubmitAsync(HttpClient client, string path, string form, params (string Name, string Value)[] values)
    {
        var html = await client.GetStringAsync(path);
        var token = Regex.Match(html, """name="__RequestVerificationToken"\s+value="([^"]+)" """.TrimEnd()).Groups[1].Value;
        Assert.NotEmpty(token);
        using var payload = new FormUrlEncodedContent(values
            .Append(("_handler", form)).Append(("__RequestVerificationToken", WebUtility.HtmlDecode(token)))
            .Select(x => KeyValuePair.Create(x.Item1, x.Item2)));
        return await client.PostAsync(path, payload);
    }

    private static async Task<string> ReadPageAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    // InMemory queries can finish synchronously. Force the same initial-render lifecycle as an async Identity store.
    private sealed class AsyncUserStore(ApplicationDbContext db) : UserStore<ApplicationUser, IdentityRole, ApplicationDbContext>(db)
    {
        public override async Task<ApplicationUser?> FindByIdAsync(string userId, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            return await base.FindByIdAsync(userId, cancellationToken);
        }
    }

    private static async Task<string> SecurityStampAsync(IServiceProvider services, string id)
    {
        await using var scope = services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.GetSecurityStampAsync((await users.FindByIdAsync(id))!);
    }
}
