using AlphaMode.Application.Common.Models;
using AlphaMode.Application.TournamentFixtures.DTOs;
using AlphaMode.Application.TournamentFixtures.Interfaces;
using AlphaMode.Application.TournamentMatches.DTOs;
using AlphaMode.Application.TournamentMatches.Interfaces;
using AlphaMode.Application.TournamentMatches.Requests;
using FixturePage = AlphaMode.Components.Pages.AdminPages.TournamentFixtures;
using AlphaMode.Domain.Enums;
using AlphaMode.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlphaMode.Application.Tests.TournamentMatches;

// Dispatch the events from the real Blazor form without a browser or database.
#pragma warning disable BL0006
public sealed class ManageMatchModalTests
{
    [Theory]
    [InlineData(MatchStatus.Pending)]
    [InlineData(MatchStatus.Scheduled)]
    public async Task StartAndCompleteInTheSameModal(MatchStatus initialStatus)
    {
        var services = new FixtureServices(initialStatus);
        await using var provider = CreateProvider(services);
        await using var renderer = new TestRenderer(provider);

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var pageId = await renderer.RenderPageAsync(services.TournamentId);
            await renderer.ClickAsync(pageId, "Manage");
            Assert.Empty(renderer.Events(pageId, "input", "onchange", cssClass: "match-score-input"));

            await renderer.ClickAsync(pageId, "Start match");
            Assert.Equal(MatchStatus.Live, services.Status);
            Assert.Equal(services.MatchId, services.StartedMatchId);

            var inputs = renderer.Events(pageId, "input", "onchange", cssClass: "match-score-input");
            Assert.Equal(2, inputs.Length);
            await renderer.DispatchEventAsync(inputs[0], null, new ChangeEventArgs { Value = "3" });
            inputs = renderer.Events(pageId, "input", "onchange", cssClass: "match-score-input");
            await renderer.DispatchEventAsync(inputs[1], null, new ChangeEventArgs { Value = "1000" });
            await renderer.SubmitAsync(pageId);
            Assert.Empty(services.Submissions);
            Assert.Contains("Score must be between 0 and 999.", renderer.Text(pageId));

            inputs = renderer.Events(pageId, "input", "onchange", cssClass: "match-score-input");
            await renderer.DispatchEventAsync(inputs[1], null, new ChangeEventArgs { Value = "0" });
            await renderer.SubmitAsync(pageId);

            var result = Assert.Single(services.Submissions);
            Assert.Equal(services.MatchId, result.MatchId);
            Assert.Equal(3, result.PlayerOneScore);
            Assert.Equal(0, result.PlayerTwoScore);
            Assert.Equal(MatchStatus.Completed, services.Status);
            Assert.Empty(renderer.Events(pageId, "form", "onsubmit"));
        });
    }

    [Fact]
    public async Task MatchweekAndPageSizeChangesResetAdminFixturesToPageOne()
    {
        var services = new FixtureServices(MatchStatus.Pending, showLeaguePages: true);
        await using var provider = CreateProvider(services);
        await using var renderer = new TestRenderer(provider);

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var pageId = await renderer.RenderPageAsync(services.TournamentId);
            Assert.Equal((1, 20, (int?)null), services.FixtureRequest);

            await renderer.ClickAsync(pageId, "Next");
            Assert.Equal((2, 20, (int?)null), services.FixtureRequest);

            // The matchweek selector precedes the shared page-size selector.
            var selectors = renderer.Events(pageId, "select", "onchange");
            Assert.Equal(2, selectors.Length);
            await renderer.DispatchEventAsync(selectors[0], null, new ChangeEventArgs { Value = "2" });
            Assert.Equal((1, 20, (int?)2), services.FixtureRequest);

            await renderer.ClickAsync(pageId, "Next");
            Assert.Equal((2, 20, (int?)2), services.FixtureRequest);
            selectors = renderer.Events(pageId, "select", "onchange");
            await renderer.DispatchEventAsync(selectors[1], null, new ChangeEventArgs { Value = "50" });
            Assert.Equal((1, 50, (int?)2), services.FixtureRequest);
        });
    }

    private static ServiceProvider CreateProvider(FixtureServices services) => new ServiceCollection()
        .AddSingleton<ITournamentMatchService>(services)
        .AddSingleton<ITournamentFixtureService>(services)
        .AddSingleton<NavigationManager, TestNavigation>()
        .AddSingleton<ToastService>()
        .BuildServiceProvider();

    private sealed class TestRenderer(IServiceProvider services) : Renderer(services, NullLoggerFactory.Instance)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

        public async Task<int> RenderPageAsync(Guid tournamentId)
        {
            var id = AssignRootComponentId(InstantiateComponent(typeof(FixturePage)));
            await RenderRootComponentAsync(id, ParameterView.FromDictionary(
                new Dictionary<string, object?> { [nameof(FixturePage.TournamentId)] = tournamentId }));
            return id;
        }

        public Task ClickAsync(int pageId, string text) =>
            DispatchEventAsync(Assert.Single(Events(pageId, "button", "onclick", text: text)), null, new MouseEventArgs());

        public Task SubmitAsync(int pageId) =>
            DispatchEventAsync(Assert.Single(Events(pageId, "form", "onsubmit")), null, EventArgs.Empty);

        public string[] Text(int componentId) => Trees(componentId).SelectMany(tree => tree)
            .Where(frame => frame.FrameType == RenderTreeFrameType.Text)
            .Select(frame => frame.TextContent.Trim())
            .ToArray();

        public ulong[] Events(int componentId, string element, string attribute, string? text = null, string? cssClass = null) =>
            (from tree in Trees(componentId)
             from index in Enumerable.Range(0, tree.Length)
             let frame = tree[index]
             where frame.FrameType == RenderTreeFrameType.Element && frame.ElementName == element
             let content = tree.Skip(index + 1).Take(frame.ElementSubtreeLength - 1).ToArray()
             where text is null || content.Any(child => child.FrameType switch
             {
                 RenderTreeFrameType.Text => child.TextContent.Trim() == text,
                 RenderTreeFrameType.Markup => child.MarkupContent.Trim() == text,
                 _ => false
             })
             let attributes = content.TakeWhile(child => child.FrameType == RenderTreeFrameType.Attribute)
             where cssClass is null || attributes.Any(child => child.AttributeName == "class" &&
                 child.AttributeValue is string classes && classes.Split(' ').Contains(cssClass))
             from child in attributes
             where child.AttributeName == attribute
             select child.AttributeEventHandlerId).ToArray();

        private IEnumerable<RenderTreeFrame[]> Trees(int componentId)
        {
            var frames = GetCurrentRenderTreeFrames(componentId);
            var tree = frames.Array.Take(frames.Count).ToArray();
            yield return tree;
            foreach (var frame in tree.Where(frame => frame.FrameType == RenderTreeFrameType.Component))
            {
                foreach (var child in Trees(frame.ComponentId))
                    yield return child;
            }
        }

        protected override IComponent ResolveComponentForRenderMode(Type componentType, int? parentComponentId,
            IComponentActivator componentActivator, IComponentRenderMode renderMode) =>
            componentActivator.CreateInstance(componentType);

        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;

        protected override void HandleException(Exception exception) =>
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(exception);
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://alphamode.test/", "https://alphamode.test/");
    }

    private sealed class FixtureServices(MatchStatus initialStatus, bool showLeaguePages = false) : ITournamentFixtureService, ITournamentMatchService
    {
        public Guid TournamentId { get; } = Guid.NewGuid();
        public Guid MatchId { get; } = Guid.NewGuid();
        public Guid? StartedMatchId { get; private set; }
        public (int Page, int PageSize, int? Round) FixtureRequest { get; private set; }
        public MatchStatus Status { get; private set; } = initialStatus;
        public List<SubmitMatchResultRequest> Submissions { get; } = [];

        private readonly Guid playerOneId = Guid.NewGuid();
        private readonly Guid playerTwoId = Guid.NewGuid();

        public Task<Result<TournamentFixtureDto>> GetAsync(Guid tournamentId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<TournamentFixtureDto>.Success(new TournamentFixtureDto
            {
                TournamentId = tournamentId,
                FixturesGenerated = true,
                Format = TournamentFormat.SingleElimination,
                Rounds = [new FixtureRoundDto
                {
                    Matches = [new FixtureMatchDto
                    {
                        MatchId = MatchId,
                        PlayerOneId = playerOneId,
                        PlayerTwoId = playerTwoId,
                        Status = Status
                    }]
                }]
            }));

        public Task<Result<MatchDetailsDto>> GetByIdAsync(Guid matchId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<MatchDetailsDto>.Success(new MatchDetailsDto
            {
                Id = matchId,
                TournamentId = TournamentId,
                TournamentFormat = TournamentFormat.SingleElimination,
                PlayerOneId = playerOneId,
                PlayerTwoId = playerTwoId,
                Status = Status
            }));

        public Task<Result> StartAsync(Guid matchId, CancellationToken cancellationToken = default)
        {
            StartedMatchId = matchId;
            Status = MatchStatus.Live;
            return Task.FromResult(Result.Success());
        }

        public Task<Result> SubmitResultAsync(SubmitMatchResultRequest request, CancellationToken cancellationToken = default)
        {
            Submissions.Add(request);
            Status = MatchStatus.Completed;
            return Task.FromResult(Result.Success());
        }

        public async Task<Result<TournamentFixtureDto>> GetPageAsync(Guid tournamentId, int page, int pageSize,
            int? round = null, bool publicOnly = false, CancellationToken cancellationToken = default)
        {
            FixtureRequest = (page, pageSize, round);
            var result = await GetAsync(tournamentId, cancellationToken);
            if (showLeaguePages)
            {
                result.Value!.Format = TournamentFormat.League;
                result.Value.RoundNumbers = [1, 2];
                result.Value.Matchweeks = [1, 2];
                result.Value.MatchCount = 100;
                result.Value.Page = page;
            }
            return result;
        }

        public Task<Result<TournamentFixtureDto>> PreviewAsync(Guid tournamentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Result<FixtureGenerationResultDto>> GenerateAsync(Guid tournamentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Result<TournamentMatchesDto>> GetTournamentMatchesAsync(Guid tournamentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Result> ScheduleAsync(ScheduleMatchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Result> CorrectResultAsync(CorrectMatchResultRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Result> ForfeitMatchAsync(ForfeitMatchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
#pragma warning restore BL0006
