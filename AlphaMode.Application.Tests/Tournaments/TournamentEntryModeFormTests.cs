using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Application.Games.Interfaces;
using AlphaMode.Application.Games.Services;
using AlphaMode.Application.PlayerTournamentRegistrations.Interfaces;
using AlphaMode.Application.Tournaments.Interfaces;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Components.Sections.AdminSectionComponents;
using AlphaMode.Domain.Enums;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlphaMode.Application.Tests.Tournaments;

#pragma warning disable BL0006
public sealed class TournamentEntryModeFormTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedQualificationCardsRenderApprovedCopy(bool playerView)
    {
        await using var provider = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<AlphaMode.Components.Shared.QualificationFacts>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["PlayerView"] = playerView }))).ToHtmlString());

        Assert.Equal(2, html.Split("<article").Length - 1);
        Assert.Equal(playerView, html.Contains("qualifier-facts-player", StringComparison.Ordinal));
        Assert.Contains(">ENTRY</span>", html);
        Assert.Contains(">Open Entry</h3>", html);
        Assert.Contains("No registration limit. Check in to compete.", html);
        Assert.Contains(">FORMAT</span>", html);
        Assert.Contains(">Knockout</h3>", html);
        Assert.Contains("Advance through qualifying rounds to reach the championship.", html);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreationModalShowsTheAppropriateFieldsAndPreservesDirectEntryCapacity(bool enabled)
    {
        var databaseName = Guid.NewGuid().ToString();
        await using var provider = new ServiceCollection().AddLogging()
            .AddSingleton(new QualificationOptions(enabled))
            .AddSingleton<ITournamentRegistrationLock, TournamentQualificationTests.TestRegistrationLock>()
            .AddSingleton<NavigationManager, TestNavigation>()
            .AddSingleton<ToastService>()
            .AddDbContext<ApplicationDbContext>(options => options.UseInMemoryDatabase(databaseName))
            .AddScoped<IApplicationDbContext>(services => services.GetRequiredService<ApplicationDbContext>())
            .AddScoped<ITournamentService, TournamentService>()
            .AddScoped<IGameService, GameService>()
            .BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var renderer = new FormRenderer(scope.ServiceProvider);

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderAsync();
            await renderer.DispatchEventAsync(renderer.NewTournamentClick(root), null, new MouseEventArgs());

            const string selector = "tournament-entry-mode";
            const string capacity = "tournament-max-players";
            const string places = "tournament-finalist-count";
            Assert.Equal(enabled, renderer.HasField(root, selector));
            Assert.Equal("32", renderer.FieldValue(root, capacity));
            Assert.False(renderer.HasField(root, places));
            Assert.False(renderer.HasQualificationFacts(root));

            if (!enabled)
                return;

            Assert.Equal(new[] { "DirectEntry", "TournamentWithQualifiers" }, renderer.OptionValues(root, selector));
            Assert.Equal(nameof(TournamentEntryMode.DirectEntry), renderer.FieldValue(root, selector));
            await renderer.ChangeAsync(root, capacity, "64");
            await renderer.ChangeAsync(root, selector, nameof(TournamentEntryMode.TournamentWithQualifiers));

            Assert.True(renderer.HasField(root, "tournament-check-in-opens"));
            Assert.True(renderer.HasField(root, "tournament-check-in-closes"));
            Assert.Equal("32", renderer.FieldValue(root, places));
            Assert.False(renderer.HasField(root, capacity));
            Assert.True(renderer.HasQualificationFacts(root));

            await renderer.ChangeAsync(root, selector, nameof(TournamentEntryMode.DirectEntry));

            Assert.Equal("64", renderer.FieldValue(root, capacity));
            Assert.False(renderer.HasField(root, places));
            Assert.False(renderer.HasField(root, "tournament-check-in-opens"));
            Assert.False(renderer.HasField(root, "tournament-check-in-closes"));
            Assert.False(renderer.HasQualificationFacts(root));
        });
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://alphamode.test/", "https://alphamode.test/admin/tournaments");
    }

    private sealed class FormRenderer(IServiceProvider services) : Renderer(services, NullLoggerFactory.Instance)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

        public async Task<int> RenderAsync()
        {
            var id = AssignRootComponentId(InstantiateComponent(typeof(AdminTournament)));
            await RenderRootComponentAsync(id, ParameterView.Empty);
            return id;
        }

        public ulong NewTournamentClick(int root) =>
            (from element in Elements(root, "button")
             where element.Any(frame => frame.FrameType switch
             {
                 RenderTreeFrameType.Markup => frame.MarkupContent.Contains("New tournament", StringComparison.Ordinal),
                 RenderTreeFrameType.Text => frame.TextContent.Contains("New tournament", StringComparison.Ordinal),
                 _ => false
             })
             select Attribute(element, "onclick").AttributeEventHandlerId).Single();

        public bool HasField(int root, string id) => Fields(root, id).Any();

        public bool HasQualificationFacts(int root)
        {
            var frames = GetCurrentRenderTreeFrames(root);
            for (var index = 0; index < frames.Count; index++)
            {
                var frame = frames.Array[index];
                if (frame.FrameType == RenderTreeFrameType.Component &&
                    (frame.ComponentType == typeof(AlphaMode.Components.Shared.QualificationFacts) || HasQualificationFacts(frame.ComponentId)))
                    return true;
            }
            return false;
        }

        public string[] OptionValues(int root, string id)
        {
            var field = Fields(root, id).Single();
            return field.Select((frame, index) => (frame, index))
                .Where(item => item.frame.FrameType == RenderTreeFrameType.Element && item.frame.ElementName == "option")
                .Select(item => (string)Attribute(field.Skip(item.index + 1), "value").AttributeValue)
                .ToArray();
        }

        public string? FieldValue(int root, string id) => Attribute(Fields(root, id).Single(), "value").AttributeValue?.ToString();

        public Task ChangeAsync(int root, string id, string value) =>
            DispatchEventAsync(Attribute(Fields(root, id).Single(), "onchange").AttributeEventHandlerId,
                null, new ChangeEventArgs { Value = value });

        private IEnumerable<RenderTreeFrame[]> Fields(int root, string id) =>
            Elements(root, "input").Concat(Elements(root, "select"))
                .Where(element => Equals(Attribute(element, "id").AttributeValue, id));

        private static RenderTreeFrame Attribute(IEnumerable<RenderTreeFrame> element, string name) =>
            element.TakeWhile(frame => frame.FrameType == RenderTreeFrameType.Attribute)
                .FirstOrDefault(frame => frame.AttributeName == name);

        private IEnumerable<RenderTreeFrame[]> Elements(int root, string name)
        {
            var frames = GetCurrentRenderTreeFrames(root);
            var tree = frames.Array.Take(frames.Count).ToArray();
            for (var index = 0; index < tree.Length; index++)
            {
                var frame = tree[index];
                if (frame.FrameType == RenderTreeFrameType.Element && frame.ElementName == name)
                    yield return tree.Skip(index + 1).Take(frame.ElementSubtreeLength - 1).ToArray();
                if (frame.FrameType == RenderTreeFrameType.Component)
                {
                    foreach (var child in Elements(frame.ComponentId, name))
                        yield return child;
                }
            }
        }

        protected override IComponent ResolveComponentForRenderMode(Type componentType, int? parentComponentId,
            IComponentActivator componentActivator, IComponentRenderMode renderMode) =>
            componentActivator.CreateInstance(componentType);

        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;

        protected override void HandleException(Exception exception) =>
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(exception);
    }
}
