using AlphaMode.Application.Games.Interfaces;
using AlphaMode.Application.Games.Services;
using AlphaMode.Application.FriendlyMatches.Interfaces;
using AlphaMode.Application.FriendlyMatches.Services;
using AlphaMode.Application.FootballRankings.Interfaces;
using AlphaMode.Application.FootballRankings.Services;
using AlphaMode.Application.Dashboards.Interfaces;
using AlphaMode.Application.Dashboards.Services;
using AlphaMode.Application.Notifications.Interfaces;
using AlphaMode.Application.Notifications.Services;
using AlphaMode.Application.Payments.Interfaces;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Application.Players.Interfaces;
using AlphaMode.Application.Players.Services;
using AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;
using AlphaMode.Application.PlayerTournamentRegistrations.Services;
using AlphaMode.Application.PrizePools.Interfaces;
using AlphaMode.Application.PrizePools.Services;
using AlphaMode.Application.TournamentFixtures.Interfaces;
using AlphaMode.Application.TournamentFixtures.Services;
using AlphaMode.Application.TournamentMatches.Interfaces;
using AlphaMode.Application.TournamentMatches.Services;
using AlphaMode.Application.TournamentRegistrations.Interfaces;
using AlphaMode.Application.TournamentRegistrations.Services;
using AlphaMode.Application.Tournaments.Interfaces;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Application.TournamentStandings.Interfaces;
using AlphaMode.Application.TournamentStandings.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AlphaMode.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(new QualificationOptions(false));
        services.TryAddSingleton(new ChampionshipResultOptions(false));
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<QualificationRosterService>();
        services.AddScoped<QualificationCompetition>();
        services.AddScoped<ChampionshipCompetition>();
        services.AddScoped<ChampionshipQueryService>();
        services.AddScoped<ITournamentService, TournamentService>();
        services.AddScoped<AlphaMode.Application.Leagues.LeagueQualificationService>();
        services.AddScoped<AlphaMode.Application.Leagues.ILeagueCompetitionIntegrityService, AlphaMode.Application.Leagues.LeagueCompetitionIntegrityService>();
        services.AddScoped<AlphaMode.Application.Leagues.Interfaces.ILeagueSeasonManagementService, AlphaMode.Application.Leagues.LeagueSeasonManagementService>();

        services.AddScoped<TournamentPlayerRegistrationService>();
        services.AddScoped<ITournamentPlayerRegistrationService>(provider => provider.GetRequiredService<TournamentPlayerRegistrationService>());
        services.AddScoped<AlphaMode.Application.Leagues.Interfaces.ILeagueDirectAdmissionService, AlphaMode.Application.Leagues.LeagueDirectAdmissionService>();

        services.AddScoped<IGameService, GameService>();

        // Friendlies use their own service so unranked results cannot enter tournament/Elo processing.
        services.AddScoped<IFriendlyMatchService, FriendlyMatchService>();

        // Elo processing is isolated from match orchestration so eligibility, history and replay stay consistent.
        services.AddScoped<IFootballRatingService, FootballRatingService>();
        services.AddScoped<IRankingQueryService, RankingQueryService>();
        // Dashboard pages share one read-only query service so their totals and match lists cannot drift apart.
        services.AddScoped<IDashboardQueryService, DashboardQueryService>();
        services.AddScoped<IAdminReportsQuery, AdminReportsQuery>();
        // Notifications are persisted per recipient so read state remains private to each player.
        services.AddScoped<INotificationService, NotificationService>();

        services.AddScoped<IPrizePoolService, PrizePoolService>();

        services.AddScoped<IPlayerService, PlayerService>();

        services.AddScoped<ITournamentRegistrationService, TournamentRegistrationsService>();

        services.AddScoped<IPaymentService, PaymentService>();
        services.AddScoped<AlphaMode.Application.Payments.IManualCheckoutService, ManualCheckoutService>();
        services.AddScoped<AlphaMode.Application.Payments.IManualVerificationService, ManualVerificationService>();
        services.AddScoped<ManualPaymentExpiryBatch>();
        services.AddScoped<ReceivingAccountOwnershipService>();
        services.AddScoped<AlphaMode.Application.Payments.IManualReconciliationService, ManualReconciliationService>();
        services.AddScoped<AlphaMode.Application.Payments.IManualPaymentFoundationService, AlphaMode.Application.Payments.Services.ManualPaymentFoundationService>();

        services.AddScoped<ITournamentFixtureService, TournamentFixtureService>();

        services.AddScoped<TournamentMatchService>();
        services.AddScoped<ITournamentMatchService>(provider => provider.GetRequiredService<TournamentMatchService>());

        services.AddScoped<MatchResultProcessor>();
        services.AddScoped<IMatchResultProcessor>(provider => provider.GetRequiredService<MatchResultProcessor>());

        services.AddScoped<ITournamentStandingService, AlphaModeStandingService>();

        services.AddScoped<ITournamentStandingsQueryService, TournamentStandingsQueryService>();

        services.AddScoped<TournamentLifecycleService>();
        services.AddScoped<ITournamentLifecycleService>(provider => provider.GetRequiredService<TournamentLifecycleService>());

        services.AddScoped<ITournamentReadinessService, TournamentReadinessService>();

        return services;
    }
}

