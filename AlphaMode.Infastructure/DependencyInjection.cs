using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Leagues.Interfaces;
using AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;
using AlphaMode.Infastructure.Persistence;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AlphaMode.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure( this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' was not found.");

        services.AddDbContext<ApplicationDbContext>(options => options.UseSqlServer(connectionString));

        services.AddScoped<IApplicationDbContext>(provider => provider.GetRequiredService<ApplicationDbContext>());

        services.AddScoped<ITournamentRegistrationLock, SqlServerTournamentRegistrationLock>();
        services.AddScoped<ILeagueTransaction, SqlServerLeagueTransaction>();

        services.AddScoped<IApplicationTransaction, ApplicationTransaction>();
        services.AddScoped<IResultTransaction, SqlServerResultTransaction>();

        return services;
    }
}