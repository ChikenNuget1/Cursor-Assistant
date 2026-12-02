using CursorAssistant.App.Research;
using CursorAssistant.Core;
using CursorAssistant.Core.Actions;
using CursorAssistant.Security;
using CursorAssistant.Security.Policy;
using CursorAssistant.Security.Tools;
using CursorAssistant.Security.Urls;
using CursorAssistant.Tests.TestSupport;
using static CursorAssistant.Tests.TestSupport.TestEnvironment;

namespace CursorAssistant.Tests.Security;

public sealed class ResearchToolSecurityTests : IDisposable
{
    private static readonly PermissionContext Companion = new(OperatingMode.Companion, false, true);

    private readonly TestEnvironment _env = new();

    public void Dispose() => _env.Dispose();

    public static TheoryData<string> ResearchTools => [ToolCatalog.WebSearch.Name, ToolCatalog.ReadPage.Name, ToolCatalog.ShowResearch.Name];

    [Theory]
    [MemberData(nameof(ResearchTools))]
    public void Research_tools_are_read_only_companion_tools_that_never_take_an_address(string name)
    {
        Assert.True(ToolCatalog.TryGet(name, out ToolDescriptor tool));

        Assert.Equal((OperatingMode.Companion, RiskLevel.ReadOnly), (tool.MinimumMode, tool.Risk));
        Assert.All(tool.Arguments, a =>
        {
            Assert.Null(a.Resource);
            Assert.DoesNotContain("url", a.Name, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void Searching_works_in_companion_mode_and_while_screen_awareness_is_paused()
    {
        PermissionController controller = _env.CreateController();
        ActionRequest search = Request("web.search", ("query", "best build for Raiden Shogun"));

        Assert.Equal(DecisionOutcome.Allowed, controller.Evaluate(search, Companion).Outcome);
        Assert.Equal(DecisionOutcome.Allowed, controller.Evaluate(search, Companion with { ObservationEnabled = false }).Outcome);
        Assert.Equal(DecisionOutcome.Allowed, controller.Evaluate(Request("research.show", ("topic", "t"), ("summary", "s"), ("sources", "1, 2")), Companion with { ObservationEnabled = false }).Outcome);
    }

    [Fact]
    public void Search_arguments_are_bounded()
    {
        PermissionController controller = _env.CreateController();

        Assert.Equal(DenialKind.InvalidArguments, controller.Evaluate(Request("web.search", ("query", new string('q', 301))), Companion).Denial);
        Assert.Equal(DenialKind.InvalidArguments, controller.Evaluate(Request("web.search", ("query", "x"), ("recency", "decade")), Companion).Denial);
        Assert.Equal(DenialKind.InvalidArguments, controller.Evaluate(Request("web.search", ("query", "x"), ("topic", "finance")), Companion).Denial);
        Assert.Equal(DenialKind.InvalidArguments, controller.Evaluate(Request("web.search", ("query", "x\u001b[2J")), Companion).Denial);
        Assert.Equal(DenialKind.InvalidArguments, controller.Evaluate(Request("web.search", ("query", "x"), ("url", "https://example.com")), Companion).Denial);
        Assert.Equal(DenialKind.InvalidArguments, controller.Evaluate(Request("web.read_page", ("url", "http://192.168.1.1/")), Companion).Denial);
        Assert.Equal(DenialKind.InvalidArguments, controller.Evaluate(Request("research.show", ("topic", "t"), ("summary", new string('s', 1501)), ("sources", "1")), Companion).Denial);
    }

    [Fact]
    public void Queries_and_focus_never_reach_the_audit_summary()
    {
        PermissionDecision d = _env.CreateController().Evaluate(Request("web.search", ("query", "my private thing")), Companion);

        Assert.Equal(DecisionOutcome.Allowed, d.Outcome);
        Assert.DoesNotContain("private", d.Summary, StringComparison.Ordinal);
        Assert.True(ToolCatalog.ReadPage.FindArgument("focus")!.Sensitive);
    }

    [Fact]
    public void The_policy_can_turn_web_research_off()
    {
        PermissionController controller = _env.CreateController(doc => doc.EnabledTools.Remove("web.search"));

        Assert.Equal(DenialKind.ToolDisabled, controller.Evaluate(Request("web.search", ("query", "x")), Companion).Denial);
    }

    [Fact]
    public void Research_tools_are_on_by_default()
    {
        PolicyDocument defaults = DefaultPolicy.Create();

        Assert.Contains("web.search", defaults.EnabledTools);
        Assert.Contains("web.read_page", defaults.EnabledTools);
        Assert.Contains("research.show", defaults.EnabledTools);
    }

    [Theory]
    [InlineData("https://game8.co/raiden", true)]
    [InlineData("about:blank", true)]
    [InlineData("http://127.0.0.1:8080/", false)]
    [InlineData("http://192.168.1.1/", false)]
    [InlineData("http://router.local/", false)]
    [InlineData("file:///C:/Users/", false)]
    [InlineData("ms-settings:privacy", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:text/html,<b>hi</b>", false)]
    public void The_page_preview_only_navigates_to_public_web_pages(string url, bool allowed)
    {
        Assert.Equal(allowed, PreviewRules.IsSafeNavigation(new UrlGuard(["https", "http"], allowPrivateNetwork: false), url));
    }

    [Theory]
    [InlineData("https://cdn.example.com/app.js", true)]
    [InlineData("data:image/png;base64,AAAA", true)]
    [InlineData("blob:https://game8.co/1234", true)]
    [InlineData("http://localhost:3000/api", false)]
    [InlineData("http://10.0.0.5/printer", false)]
    [InlineData("file:///C:/Windows/win.ini", false)]
    [InlineData("steam://run/123", false)]
    public void Pages_in_the_preview_cannot_load_from_this_pc_or_the_local_network(string url, bool allowed)
    {
        Assert.Equal(allowed, PreviewRules.IsSafeSubresource(new UrlGuard(["https", "http"], allowPrivateNetwork: false), url));
    }
}
