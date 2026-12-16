using System.Net;
using System.Security.Claims;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Components.Shared;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Registration = AlphaMode.Domain.Entities.TournamentRegistration;

namespace AlphaMode.Application.Tests.Tournaments;

public sealed class QualificationScoreRenderingTests
{
    [Theory]
    [InlineData(false, true, "3–1", "Advanced")]
    [InlineData(false, false, "1–3", "Did not advance")]
    [InlineData(true, false, "3–1", "Advanced")]
    [InlineData(true, true, "1–3", "Did not advance")]
    public async Task PersonalScoreAndAdvancementFollowTheNamedPlayer(bool away, bool homeWins, string score, string outcome)
    {
        await using var scenario = await Scenario.CreateAsync(homeWins: homeWins);
        var player = away ? scenario.Away : scenario.Home;

        var html = await scenario.RenderAsync(player, personal: true);

        Assert.Contains("qualification-panel-player", html);
        Assert.Contains("Knockout qualification", html);
        Assert.Contains("0 of 2 championship places confirmed", html);
        Assert.Contains($"{player.GamerTag} (you)", html);
        Assert.Contains(outcome, html);
        Assert.Contains($">{score}</span>", html);
        Assert.DoesNotContain(away ? "qa-home (you)" : "qa-away (you)", html);
    }

    [Theory]
    [InlineData(false, true, "3–1")]
    [InlineData(false, false, "1–3")]
    [InlineData(true, true, "3–1")]
    public async Task PublicAndAdminScoresStayInHomeAwayOrder(bool management, bool homeWins, string score)
    {
        await using var scenario = await Scenario.CreateAsync(homeWins: homeWins);

        var html = await scenario.RenderAsync(scenario.Away, management: management);

        Assert.DoesNotContain("qualification-panel-player", html);
        Assert.Contains("qa-home", html);
        Assert.Contains("qa-away", html);
        Assert.Equal(management ? 2 : 1, html.Split($">{score}</span>").Length - 1);
        Assert.DoesNotContain(homeWins ? ">1–3</span>" : ">3–1</span>", html);
        if (!management)
        {
            Assert.Contains(homeWins ? "Winner: qa-home" : "Winner: qa-away", html);
            Assert.Contains(homeWins ? "qa-away eliminated." : "qa-home eliminated.", html);
        }
    }

    [Theory]
    [InlineData(MatchStatus.Pending, MatchResultType.Played, false, false, false, "Pending")]
    [InlineData(MatchStatus.Live, MatchResultType.Played, true, false, false, "Live")]
    [InlineData(MatchStatus.Completed, MatchResultType.Played, false, false, false, "Did not advance")]
    [InlineData(MatchStatus.Completed, MatchResultType.Played, false, true, false, "Bye · advances")]
    [InlineData(MatchStatus.Completed, MatchResultType.Walkover, true, false, false, "Did not advance")]
    [InlineData(MatchStatus.Completed, MatchResultType.Walkover, true, false, true, "Removed from qualification")]
    [InlineData(MatchStatus.Completed, MatchResultType.DoubleForfeit, false, false, false, "Did not advance")]
    public async Task UnplayedAndUnscoredAssignmentsDoNotShowScores(
        MatchStatus status, MatchResultType type, bool hasScore, bool bye, bool excluded, string outcome)
    {
        await using var scenario = await Scenario.CreateAsync(status, type, hasScore, bye, excluded);

        var html = await scenario.RenderAsync(scenario.Away, personal: true);

        Assert.Contains("qa-away (you)", html);
        Assert.Contains(outcome, html);
        Assert.DoesNotContain(">3–1</span>", html);
        Assert.DoesNotContain(">1–3</span>", html);
    }

    private sealed class Scenario(DbContextOptions<ApplicationDbContext> options, Player home, Player away, Guid tournamentId)
        : IAsyncDisposable
    {
        private readonly ApplicationDbContext fixtureDb = new(options);
        public Player Home => home;
        public Player Away => away;

        public static async Task<Scenario> CreateAsync(MatchStatus status = MatchStatus.Completed,
            MatchResultType type = MatchResultType.Played, bool hasScore = true, bool bye = false,
            bool excluded = false, bool homeWins = true)
        {
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
            var game = TestData.Game();
            var tournament = TestData.Tournament(game, TournamentStatus.Upcoming);
            tournament.EntryMode = TournamentEntryMode.TournamentWithQualifiers;
            var home = TestData.Player("qa-home");
            var away = TestData.Player("qa-away");
            var setup = new Scenario(options, home, away, tournament.Id);
            var db = setup.fixtureDb;
            var qualifying = new TournamentStage
            {
                Tournament = tournament, Ordinal = 1, Kind = TournamentStageKind.Qualification,
                Format = TournamentFormat.SingleElimination, RosterLockedAtUtc = DateTime.UtcNow
            };
            var championship = new TournamentStage
            {
                Tournament = tournament, Ordinal = 2, Kind = TournamentStageKind.Championship,
                Format = TournamentFormat.SingleElimination, RequiredEntrants = 2
            };
            var round = new QualificationRound
            {
                TournamentId = tournament.Id, Stage = qualifying, Number = 1, PublishedAtUtc = DateTime.UtcNow
            };
            db.AddRange(qualifying, championship, round);
            Match? match = null;
            if (!bye)
            {
                match = TestData.Match(game, home, away, tournament, status, ranked: false);
                match.ResultType = type;
                match.WinnerId = status == MatchStatus.Completed && type != MatchResultType.DoubleForfeit
                    ? (homeWins ? home.Id : away.Id) : null;
                match.QualificationRound = round;
                match.QualificationSlot = 1;
                match.Score = hasScore
                    ? new MatchScore { PlayerOneScore = homeWins ? 3 : 1, PlayerTwoScore = homeWins ? 1 : 3 }
                    : null;
                db.Add(match);
                AddAssignment(home, 1);
            }
            var awayRegistration = AddAssignment(away, 2);
            if (excluded)
                db.Add(new QualificationExclusion { Participant = awayRegistration, Disqualified = true });
            await db.SaveChangesAsync();
            return setup;

            TournamentStageParticipant AddAssignment(Player player, int side)
            {
                var participant = new TournamentStageParticipant
                {
                    TournamentId = tournament.Id,
                    Stage = qualifying,
                    Registration = new Registration { Tournament = tournament, Player = player }
                };
                db.Add(new QualificationAssignment
                {
                    Round = round, Participant = participant, Position = side,
                    Match = match, MatchSide = match is null ? null : side
                });
                return participant;
            }
        }

        public async Task<string> RenderAsync(Player player, bool personal = false, bool management = false)
        {
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, player.UserId) };
            if (management)
                claims.Add(new Claim(ClaimTypes.Role, "Admin"));
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
            using var gate = new TournamentQualificationTests.TestRegistrationLock();
            await using var services = new ServiceCollection().AddLogging()
                .AddSingleton<AuthenticationStateProvider>(new Authentication(principal))
                .AddSingleton(new QualificationOptions(true))
                .AddSingleton(TimeProvider.System)
                .AddSingleton<ITournamentRegistrationLock>(gate)
                .AddScoped(_ => new ApplicationDbContext(options))
                .AddScoped<IApplicationDbContext>(s => s.GetRequiredService<ApplicationDbContext>())
                .AddHttpContextAccessor().AddScoped<IQualificationAdministrator, QualificationAdministrator>()
                .AddScoped<QualificationCompetition>()
                .BuildServiceProvider();
            await using var scope = services.CreateAsyncScope();
            await using var renderer = new HtmlRenderer(scope.ServiceProvider, NullLoggerFactory.Instance);
            return await renderer.Dispatcher.InvokeAsync(async () =>
            {
                var panel = await renderer.RenderComponentAsync<QualificationPanel>(ParameterView.FromDictionary(
                    new Dictionary<string, object?>
                    {
                        [nameof(QualificationPanel.TournamentId)] = tournamentId,
                        [nameof(QualificationPanel.Personal)] = personal,
                        [nameof(QualificationPanel.Management)] = management
                    }));
                return WebUtility.HtmlDecode(panel.ToHtmlString());
            });
        }

        public ValueTask DisposeAsync() => fixtureDb.DisposeAsync();
    }

    private sealed class Authentication(ClaimsPrincipal principal) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(principal));
    }
}
