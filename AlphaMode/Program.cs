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
using Microsoft.AspNetCore.Identity;


var builder = WebApplication.CreateBuilder(args);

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
builder.Services.AddHostedService<TournamentLifecycleBackgroundService>();
builder.Services.AddHostedService<ManualPaymentExpiryWorker>();



// Dependency Injection for Application
builder.Services.AddSingleton(new QualificationOptions(builder.Configuration.GetValue<bool>(QualificationOptions.ConfigurationKey)));
builder.Services.AddSingleton(new ChampionshipResultOptions(builder.Configuration.GetValue<bool>(ChampionshipResultOptions.ConfigurationKey)));
builder.Services.AddApplication();
builder.Services.AddScoped<AlphaMode.Application.Payments.IManualPaymentAuthorization, ManualPaymentAuthorization>();
builder.Services.AddScoped<AlphaMode.Application.Leagues.Interfaces.ILeagueAuthorization, LeagueAuthorization>();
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
builder.Services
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

builder.Services.ConfigureApplicationCookie(options =>
{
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

// -------------------------
// PIPELINE ORDER (IMPORTANT)
// -------------------------
if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();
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
using (var scope = app.Services.CreateScope())
{
    await IdentitySeeder.SeedAsync(scope.ServiceProvider);
}

app.Run();

