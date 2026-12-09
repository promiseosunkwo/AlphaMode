using AlphaMode.Application.Dashboards.DTOs;
using AlphaMode.Components.Sections.UserSectionComponents;
using AlphaMode.Domain.Enums;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlphaMode.Application.Tests.TournamentMatches;

public sealed class PlayerFixturePathTests
{
    [Fact]
    public async Task KnockoutPath_RendersRoundAndDistinguishesByeFromPendingSlot()
    {
        var player = Guid.NewGuid();
        var qualifier = new UserMatchDto
        {
            Id = Guid.NewGuid(), RoundNumber = 1, PlayerOneId = player, PlayerOneName = "Long_Unbroken_Gamer_Tag",
            WinnerId = player, Status = MatchStatus.Completed
        };
        var nextRound = new UserMatchDto
        {
            Id = Guid.NewGuid(), RoundNumber = 2, PlayerOneId = player, PlayerOneName = qualifier.PlayerOneName,
            Status = MatchStatus.Pending
        };

        var html = await RenderAsync(TournamentFormat.SingleElimination, qualifier, nextRound);
        Assert.Contains("Round 1", html);
        Assert.Contains("Round 2", html);
        Assert.DoesNotContain("R@fixture", html);
        Assert.Contains("advanced by bye", html);
        Assert.Contains("Awaiting player", html);
        Assert.Contains("Pending", html);
    }

    [Fact]
    public async Task LeaguePath_ShowsPersistedMatchweekAndScores()
    {
        var winner = Guid.NewGuid();
        var html = await RenderAsync(TournamentFormat.League, new UserMatchDto
        {
            Id = Guid.NewGuid(), RoundNumber = 2, MatchWeek = 7, PlayerOneId = winner, PlayerOneName = "One",
            PlayerTwoId = Guid.NewGuid(), PlayerTwoName = "Two", WinnerId = winner, Status = MatchStatus.Completed,
            PlayerOneScore = 4, PlayerTwoScore = 2
        });

        Assert.Contains("Matchweek 7", html);
        Assert.Contains("4 – 2", System.Net.WebUtility.HtmlDecode(html));
        Assert.Contains("Winner: One", html);
    }

    private static async Task<string> RenderAsync(TournamentFormat format, params UserMatchDto[] matches)
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<PlayerFixturePath>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { [nameof(PlayerFixturePath.Format)] = format, [nameof(PlayerFixturePath.Matches)] = matches }));
            return component.ToHtmlString();
        });
    }
}
