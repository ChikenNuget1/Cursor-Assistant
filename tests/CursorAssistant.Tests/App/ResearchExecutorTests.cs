using CursorAssistant.App.Executors;
using CursorAssistant.App.Research;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Desktop;
using CursorAssistant.Research;
using CursorAssistant.Security.Gateway;
using CursorAssistant.Security.Tools;
using CursorAssistant.Security.Urls;

namespace CursorAssistant.Tests.App;

public sealed class ResearchExecutorTests
{
    private readonly ResearchSession _session = new(new UrlGuard(["https", "http"], allowPrivateNetwork: false));
    private readonly FakeResearch _web = new();
    private readonly FakePresenter _panel = new();

    private static ValidatedAction Action(ToolDescriptor tool, params (string Name, string Value)[] arguments) =>
        new(Guid.NewGuid(), tool, arguments.ToDictionary(a => a.Name, a => a.Value));

    [Fact]
    public async Task Search_numbers_the_results_and_drops_private_addresses()
    {
        _web.Hits = [new("Guide", "https://game8.co/raiden", "Use the polearm.", null, 1), new("Router", "http://192.168.0.1/", "admin", null, 1)];

        ActionResult result = await new WebSearchExecutor(_session, _web).ExecuteAsync(Action(ToolCatalog.WebSearch, ("query", "raiden build"), ("recency", "month")), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("Found 1 sources with Fake.", result.Message);
        Assert.Contains("[1] Guide", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("192.168", result.Output, StringComparison.Ordinal);
        Assert.Equal(SearchRecency.Month, _web.LastQuery!.Recency);
    }

    [Fact]
    public async Task Without_a_key_the_tools_say_how_to_set_it_up()
    {
        _web.Configured = false;

        ActionResult search = await new WebSearchExecutor(_session, _web).ExecuteAsync(Action(ToolCatalog.WebSearch, ("query", "x")), CancellationToken.None);

        Assert.Equal(ActionStatus.Unavailable, search.Status);
        Assert.Contains("Settings", search.Message, StringComparison.Ordinal);
        Assert.Null(_web.LastQuery);
    }

    [Fact]
    public async Task Reading_a_page_goes_by_number_and_is_cached_for_follow_ups()
    {
        _web.Hits = [new("Guide", "https://game8.co/raiden", "s", null, 1)];
        await new WebSearchExecutor(_session, _web).ExecuteAsync(Action(ToolCatalog.WebSearch, ("query", "x")), CancellationToken.None);
        var read = new ReadPageExecutor(_session, _web);

        ActionResult first = await read.ExecuteAsync(Action(ToolCatalog.ReadPage, ("source", "1")), CancellationToken.None);
        ActionResult again = await read.ExecuteAsync(Action(ToolCatalog.ReadPage, ("source", "#1")), CancellationToken.None);
        ActionResult unknown = await read.ExecuteAsync(Action(ToolCatalog.ReadPage, ("source", "2")), CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.Contains("Page text of https://game8.co/raiden", first.Output, StringComparison.Ordinal);
        Assert.Equal(first.Output, again.Output);
        Assert.Equal(["https://game8.co/raiden"], _web.PagesRead);
        Assert.Equal(ActionStatus.Failed, unknown.Status);
    }

    [Fact]
    public async Task Showing_research_passes_only_known_sources_to_the_panel()
    {
        _web.Hits = [new("A", "https://a.example/", "s", null, 1), new("B", "https://b.example/", "s", null, 1)];
        await new WebSearchExecutor(_session, _web).ExecuteAsync(Action(ToolCatalog.WebSearch, ("query", "x")), CancellationToken.None);
        var show = new ShowResearchExecutor(_session, _panel);

        ActionResult bad = await show.ExecuteAsync(Action(ToolCatalog.ShowResearch, ("topic", "t"), ("summary", "s"), ("sources", "2, 7")), CancellationToken.None);
        ActionResult good = await show.ExecuteAsync(Action(ToolCatalog.ShowResearch, ("topic", "Raiden"), ("summary", "Polearm."), ("sources", "2, 1")), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, bad.Status);
        Assert.True(good.IsSuccess);
        ResearchView view = Assert.Single(_panel.Shown);
        Assert.Equal(["https://b.example/", "https://a.example/"], view.Sources.Select(s => s.Url));
        Assert.Contains("display 2", good.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_panel_goes_on_a_monitor_the_user_is_not_using()
    {
        MonitorDescriptor one = Monitor(1, 0, primary: true);
        MonitorDescriptor two = Monitor(2, 1920);
        MonitorDescriptor three = Monitor(3, 3840);

        Assert.Equal(two, ResearchPanelPlacement.ChooseMonitor([one, two], null, one.DeviceName, null));
        Assert.Equal(one, ResearchPanelPlacement.ChooseMonitor([one, two], null, two.DeviceName, null));
        Assert.Equal(three, ResearchPanelPlacement.ChooseMonitor([one, two, three], null, one.DeviceName, three.DeviceName));
        Assert.Equal(one, ResearchPanelPlacement.ChooseMonitor([one], null, one.DeviceName, null));

        // The monitor chosen in settings wins, even if the user is working on it; a missing one is ignored.
        Assert.Equal(one, ResearchPanelPlacement.ChooseMonitor([one, two], one.DeviceName, one.DeviceName, null));
        Assert.Equal(two, ResearchPanelPlacement.ChooseMonitor([one, two], @"\\.\DISPLAY9", one.DeviceName, null));
    }

    [Fact]
    public void The_panel_sits_on_the_side_away_from_the_companion()
    {
        MonitorDescriptor monitor = Monitor(2, 1920);

        ScreenRect right = ResearchPanelPlacement.Bounds(monitor, companion: null);
        ScreenRect left = ResearchPanelPlacement.Bounds(monitor, new ScreenRect(1920 + 1700, 900, 120, 120));

        Assert.Equal(1920 + 1920 - 12, right.Right);
        Assert.Equal(1920 + 12, left.X);
        Assert.Equal(864, right.Width);
        Assert.Equal(1040 - 24, right.Height);

        var portrait = new MonitorDescriptor(@"\\.\DISPLAY3", new ScreenRect(-1080, 0, 1080, 1920), new ScreenRect(-1080, 0, 1080, 1920), false, 1.0);
        Assert.Equal(810, ResearchPanelPlacement.Bounds(portrait, companion: null).Width);
    }

    private static MonitorDescriptor Monitor(int number, int x, bool primary = false) =>
        new($@"\\.\DISPLAY{number}", new ScreenRect(x, 0, 1920, 1080), new ScreenRect(x, 0, 1920, 1040), primary, 1.0);

    private sealed class FakeResearch : ISearchProvider, IPageReader
    {
        public IReadOnlyList<SearchHit> Hits { get; set; } = [];

        public bool Configured { get; set; } = true;

        public SearchQuery? LastQuery { get; private set; }

        public List<string> PagesRead { get; } = [];

        public string Name => "Fake";

        public bool IsConfigured => Configured;

        public Task<IReadOnlyList<SearchHit>> SearchAsync(SearchQuery query, CancellationToken cancellationToken)
        {
            LastQuery = query;
            return Task.FromResult(Hits);
        }

        public Task<PageText> ReadAsync(string url, string? focus, CancellationToken cancellationToken)
        {
            PagesRead.Add(url);
            return Task.FromResult(new PageText(url, "Page text of " + url, false, null));
        }
    }

    private sealed class FakePresenter : IResearchPresenter
    {
        public List<ResearchView> Shown { get; } = [];

        public Task<string> ShowAsync(ResearchView view, CancellationToken cancellationToken)
        {
            Shown.Add(view);
            return Task.FromResult("display 2, which isn't the monitor the user is working on");
        }
    }
}
