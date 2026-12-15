using AlphaMode.Application;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.BackgroundServices;
using AlphaMode.Components;
using AlphaMode.Components.Account;
using AlphaMode.Domain.Identity;
using AlphaMode.Infrastructure;
using AlphaMode.Infrastructure.Identity;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Net;
using Microsoft.AspNetCore.RateLimiting;


var builder = WebApplication.CreateBuilder(args);
var pilot = builder.Configuration.GetValue<bool>("DevelopmentPilot:Enabled");

if (pilot)
{
    const string pilotCatalog = "AlphaModePilotDb";
    const string pilotServer = @"DESKTOP-A8BADGT\MSSQLSERVER02";
    var configuredConnection = builder.Configuration.GetConnectionString("DefaultConnection");
    if (!builder.Environment.IsDevelopment() || string.IsNullOrWhiteSpace(configuredConnection) ||
        builder.Configuration["LeagueQualificationActivation:AllowedCatalog"] != pilotCatalog ||
        builder.Configuration["LeagueInvitations:AllowedCatalog"] != pilotCatalog)
    {
        throw new InvalidOperationException("The pilot requires Development and the exact pilot catalog allowlists.");
    }

    var connection = new SqlConnectionStringBuilder(configuredConnection);
    if (connection.DataSource != pilotServer || connection.InitialCatalog != pilotCatalog ||
        !connection.IntegratedSecurity || !string.IsNullOrEmpty(connection.FailoverPartner) ||
        !string.IsNullOrEmpty(connection.AttachDBFilename) || connection.UserInstance)
    {
        throw new InvalidOperationException("The pilot requires the approved local SQL instance and exact pilot catalog.");
    }

    await using var sql = new SqlConnection(connection.ConnectionString);
    await sql.OpenAsync();
    await using var identity = sql.CreateCommand();
    identity.CommandText = "SELECT CASE WHEN CONVERT(sysname, SERVERPROPERTY('ServerName')) COLLATE Latin1_General_100_BIN2 = @server AND DB_NAME() COLLATE Latin1_General_100_BIN2 = @catalog THEN 1 ELSE 0 END";
    identity.Parameters.AddWithValue("@server", pilotServer);
    identity.Parameters.AddWithValue("@catalog", pilotCatalog);
    if (!Equals(await identity.ExecuteScalarAsync(), 1))
    {
        throw new InvalidOperationException("SQL Server did not confirm the approved pilot database identity.");
    }

    builder.Services.AddDataProtection().SetApplicationName("AlphaMode.DevelopmentPilot");
    builder.Services.AddScoped<DevelopmentTestLab>();
    builder.Services.AddScoped<PilotSettlementSimulation>();
    builder.Services.AddScoped<PilotAdminProvisioning>();
    builder.Services.AddScoped<PilotAdminOnboarding>();
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddFixedWindowLimiter(PilotAdminOnboarding.RatePolicy, limiter =>
        {
            limiter.PermitLimit = 8;
            limiter.Window = TimeSpan.FromMinutes(1);
            limiter.QueueLimit = 0;
        });
    });
}

// -------------------------
// BLazor
// -------------------------
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler, AlphaMode.Services.CircuitActor>();

// Keeps tournament registration UI state scoped to the signed-in user session.
builder.Services.AddScoped<UserTournamentRegistrationState>();
builder.Services.AddScoped<ToastService>();
builder.Services.AddScoped<UserNotificationCount>();

// Identity UI helpers (Blazor template)
builder.Services.AddScoped<IdentityUserAccessor>();
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();

//background services
if (!pilot)
{
    builder.Services.AddHostedService<TournamentLifecycleBackgroundService>();
    builder.Services.AddHostedService<ManualPaymentExpiryWorker>();
    builder.Services.AddHostedService<LeagueInvitationWorker>();
}



// Dependency Injection for Application
builder.Services.AddSingleton(new QualificationOptions(builder.Configuration.GetValue<bool>(QualificationOptions.ConfigurationKey)));
builder.Services.AddSingleton(new ChampionshipResultOptions(builder.Configuration.GetValue<bool>(ChampionshipResultOptions.ConfigurationKey)));
builder.Services.AddApplication();
builder.Services.AddScoped<IAdministrativeGrantReader, DatabaseAdministrativeGrantReader>();
builder.Services.AddScoped<AdministrativeGrantManagementService>();
builder.Services.AddScoped<AlphaMode.Application.Payments.IManualPaymentAuthorization, ManualPaymentAuthorization>();
builder.Services.AddScoped<AlphaMode.Application.Leagues.Interfaces.ILeagueAuthorization, LeagueAuthorization>();
builder.Services.AddScoped<AlphaMode.Application.Leagues.Interfaces.ILeagueQualificationActivationGate, DevelopmentLeagueQualificationActivationGate>();
builder.Services.AddScoped<AlphaMode.Application.Tournaments.Services.IQualificationAdministrator, AlphaMode.Services.QualificationAdministrator>();
builder.Services.AddInfrastructure(builder.Configuration);

// -------------------------
// DB CONTEXT (IMPORTANT FIX)
// -------------------------
//var connectionString =
//    builder.Configuration.GetConnectionString("DefaultConnection")
//    ?? throw new InvalidOperationException("Connection string not found.");

// REQUIRED for Identity + EF tools
//builder.Services.AddDbContext<ApplicationDbContext>(options =>
//    options.UseSqlServer(connectionString));

// OPTIONAL for Blazor services
//builder.Services.AddDbContextFactory<ApplicationDbContext>(options =>
//    options.UseSqlServer(connectionString));

builder.Services.AddDatabaseDeveloperPageExceptionFilter();

// -------------------------
// IDENTITY (CORRECT VERSION)
// -------------------------
var identityBuilder = builder.Services
    .AddIdentity<ApplicationUser, IdentityRole>(options =>
    {
        options.SignIn.RequireConfirmedAccount = false;

        options.Password.RequiredLength = 8;
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = false;

        options.User.RequireUniqueEmail = true;

        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddDefaultTokenProviders();

if (pilot)
{
    identityBuilder.AddTokenProvider<PilotAdminOnboardingTokenProvider>(PilotAdminOnboardingTokenProvider.ProviderName);
}

builder.Services.ConfigureApplicationCookie(options =>
{
    if (pilot)
    {
        options.Cookie.Name = ".AlphaMode.DevelopmentPilot.Identity";
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    }

    options.ExpireTimeSpan = TimeSpan.FromDays(30);
    options.SlidingExpiration = true;
    options.LoginPath = "/login";
    options.AccessDeniedPath = "/Account/AccessDenied";
});

// -------------------------
// AUTH
// -------------------------
builder.Services.AddAuthentication();
builder.Services.AddAuthorization();

// -------------------------
// EMAIL (fix generic issue)
// -------------------------
builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();

var app = builder.Build();

// This binary reads provenance columns. Refuse startup before workers, seeding, or requests on older schemas.
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    if (!pilot && string.Equals(db.Database.GetDbConnection().Database, "AlphaModePilotDb", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("The pilot catalog requires the explicit Development Pilot profile.");
    var migrations = db.Database.GetMigrations().ToArray();
    var applied = await db.Database.GetAppliedMigrationsAsync();
    if (migrations.Length == 0 ||
        !migrations[^1].EndsWith("_AddSettlementProvenance", StringComparison.Ordinal) ||
        !applied.SequenceEqual(migrations) || db.Database.HasPendingModelChanges())
    {
        throw new InvalidOperationException("This build requires the reviewed settlement-provenance migration and matching EF model. Startup will not migrate the database.");
    }
}

// -------------------------
// PIPELINE ORDER (IMPORTANT)
// -------------------------
if (app.Environment.IsDevelopment())
{
    if (!pilot)
        app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseHttpsRedirection();
if (pilot)
{
    app.Use(async (context, next) =>
    {
        if (context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        context.Response.Headers.ContentSecurityPolicy =
            "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; " +
            "img-src 'self' data: blob:; connect-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'self'";
        await next(context);
    });
}
app.UseStaticFiles();

app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments(PilotAdminOnboarding.ManagerPath, StringComparison.OrdinalIgnoreCase) ||
        context.Request.Path.StartsWithSegments(PilotAdminOnboarding.RedeemPath, StringComparison.OrdinalIgnoreCase))
    {
        if (!pilot || !context.Request.IsHttps)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
    }

    if (!pilot && string.Equals(context.Request.Path.Value?.TrimEnd('/'), "/admin/pilot-admin-provisioning",
            StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    if (string.Equals(context.Request.Path.Value?.TrimEnd('/'), "/admin/development-test-lab",
            StringComparison.OrdinalIgnoreCase) &&
        (!pilot || !app.Configuration.GetValue<bool>("DevelopmentTestLab:Enabled")))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    await next(context);
});

app.UseAuthentication();
app.UseAuthorization();
if (pilot) app.UseRateLimiter();
app.UseAntiforgery();

// -------------------------
// BLazor
// -------------------------
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// Identity endpoints
app.MapAdditionalIdentityEndpoints();

// -------------------------
// SEEDING
// -------------------------
if (!pilot)
{
    using var scope = app.Services.CreateScope();
    await IdentitySeeder.SeedAsync(scope.ServiceProvider);
}

app.Run();

