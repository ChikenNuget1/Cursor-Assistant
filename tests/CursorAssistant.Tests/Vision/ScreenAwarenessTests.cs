using System.Net;
using System.Text.Json.Nodes;
using CursorAssistant.Broker;
using CursorAssistant.Core;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Conversation;
using CursorAssistant.Models;
using CursorAssistant.Security;
using CursorAssistant.Security.Applications;
using CursorAssistant.Security.Policy;
using CursorAssistant.Security.Tools;
using CursorAssistant.Tests.TestSupport;
using static CursorAssistant.Tests.TestSupport.TestEnvironment;

namespace CursorAssistant.Tests.Vision;

public sealed class ScreenToolPolicyTests : IDisposable
{
    private static readonly PermissionContext Companion = new(OperatingMode.Companion, false, true);
    private readonly TestEnvironment _env = new();

    public void Dispose() => _env.Dispose();

    [Theory]
    [InlineData(null, null)]
    [InlineData("window", "window")]
    [InlineData("Screen", "screen")]
    public void Capture_accepts_only_the_listed_areas_and_normalizes_them(string? area, string? normalized)
    {
        ActionRequest request = area is null ? Request("screen.capture") : Request("screen.capture", ("area", area));

        PermissionDecision decision = _env.CreateController().Evaluate(request, Companion);

        Assert.Equal(DecisionOutcome.Allowed, decision.Outcome);
        Assert.Equal(normalized, decision.NormalizedArguments.GetValueOrDefault("area"));
    }

    [Fact]
    public void Capture_refuses_unknown_areas()
    {
        PermissionDecision decision = _env.CreateController().Evaluate(Request("screen.capture", ("area", "desktop; all monitors")), Companion);

        Assert.Equal(DenialKind.InvalidArguments, decision.Denial);
    }

    [Theory]
    [InlineData("screen.read_window")]
    [InlineData("screen.capture")]
    public void Screen_tools_stop_when_screen_awareness_is_paused(string tool)
    {
        PermissionDecision decision = _env.CreateController().Evaluate(Request(tool), Companion with { ObservationEnabled = false });

        Assert.Equal(DenialKind.ObservationPaused, decision.Denial);
    }

    [Fact]
    public void Screen_tools_need_no_confirmation_and_work_in_companion_mode()
    {
        Assert.All(
            [ToolCatalog.ReadWindow, ToolCatalog.CaptureScreen],
            t => Assert.Equal((ToolCategory.Observation, OperatingMode.Companion, RiskLevel.ReadOnly), (t.Category, t.MinimumMode, t.Risk)));
    }

    [Theory]
    [InlineData("KeePassXC", true)]
    [InlineData("keepass.exe", true)]
    [InlineData("1Password", true)]
    [InlineData("CredentialUIBroker", true)]
    [InlineData("CursorAssistant", true)]
    [InlineData("Code", false)]
    [InlineData("WindowsTerminal", false)]
    public void Private_applications_are_recognized(string process, bool isPrivate)
    {
        Assert.Equal(isPrivate, _env.CreateController().Applications.IsPrivate(process));
    }

    [Fact]
    public void Built_in_private_applications_survive_an_empty_policy_list()
    {
        SecurityPolicy policy = _env.CreatePolicy(doc => doc.PrivateApplications = []);
        var guard = new ApplicationGuard(policy.AllowedApplications, policy.BlockedApplications, policy.PrivateApplications);

        Assert.True(guard.IsPrivate("consent"));
        Assert.True(guard.IsPrivate("cursorassistant"));
        Assert.False(guard.IsPrivate("keepass"));
    }
}

public sealed class ScreenshotTransportTests
{
    private static readonly ImageAttachment Shot = new("image/jpeg", "AAEC");

    [Fact]
    public async Task DeepSeek_receives_screenshots_as_image_parts_of_the_tool_message()
    {
        var handler = new FakeHttpHandler().Respond(HttpStatusCode.OK, Sse.Data("""{"choices":[{"index":0,"delta":{"content":"ok"},"finish_reason":"stop"}]}""", "[DONE]"));
        var model = new OpenAiCompatibleChatModel(new HttpClient(handler), new OpenAiCompatibleOptions("DeepSeek", "https://api.deepseek.com", "deepseek-flash", "k"));

        await Drain(model, History());

        JsonNode tool = JsonNode.Parse(handler.Requests[0].Body)!["messages"]![3]!;
        Assert.Equal("tool", (string?)tool["role"]);
        Assert.Equal("text", (string?)tool["content"]![0]!["type"]);
        Assert.Equal("data:image/jpeg;base64,AAEC", (string?)tool["content"]![1]!["image_url"]!["url"]);
    }

    [Fact]
    public async Task Models_without_vision_get_a_note_instead_of_the_image()
    {
        var handler = new FakeHttpHandler().Respond(HttpStatusCode.OK, Sse.Data("""{"choices":[{"index":0,"delta":{"content":"ok"},"finish_reason":"stop"}]}""", "[DONE]"));
        var model = new OpenAiCompatibleChatModel(new HttpClient(handler), new OpenAiCompatibleOptions("DeepSeek", "https://api.deepseek.com", "deepseek-v4-pro", "k", SupportsImages: false));

        await Drain(model, History());

        string content = (string)JsonNode.Parse(handler.Requests[0].Body)!["messages"]![3]!["content"]!;
        Assert.Contains("cannot see images", content, StringComparison.Ordinal);
        Assert.DoesNotContain("AAEC", handler.Requests[0].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Claude_receives_screenshots_as_image_blocks_in_the_tool_result()
    {
        string stream = Sse.Events(
            ("message_start", """{"type":"message_start","message":{"id":"m","type":"message","role":"assistant","model":"claude-opus-5-5","content":[],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":1,"output_tokens":1,"cache_creation_input_tokens":0,"cache_read_input_tokens":0}}}"""),
            ("message_delta", """{"type":"message_delta","delta":{"stop_reason":"end_turn","stop_sequence":null},"usage":{"output_tokens":1}}"""),
            ("message_stop", """{"type":"message_stop"}"""));
        var handler = new FakeHttpHandler().Respond(HttpStatusCode.OK, stream);
        var model = new AnthropicChatModel(new AnthropicOptions("claude-opus-5-5", "k"), new HttpClient(handler));

        await Drain(model, History());

        JsonNode result = JsonNode.Parse(handler.Requests[0].Body)!["messages"]![2]!["content"]![0]!;
        Assert.Equal("tool_result", (string?)result["type"]);
        JsonNode image = result["content"]![1]!;
        Assert.Equal("image", (string?)image["type"]);
        Assert.Equal("base64", (string?)image["source"]!["type"]);
        Assert.Equal("image/jpeg", (string?)image["source"]!["media_type"]);
        Assert.Equal("AAEC", (string?)image["source"]!["data"]);
    }

    [Fact]
    public void The_capture_tool_is_only_offered_to_models_that_can_see()
    {
        IReadOnlyList<ToolDescriptor> all = [ToolCatalog.ReadWindow, ToolCatalog.CaptureScreen];

        Assert.Contains(ToolCatalog.CaptureScreen, ModelGateway.ToolsFor(new AssistantSettings { DeepSeekModel = "deepseek-flash" }, all));
        Assert.DoesNotContain(ToolCatalog.CaptureScreen, ModelGateway.ToolsFor(new AssistantSettings { DeepSeekModel = "deepseek-v4-pro" }, all));
        Assert.Contains(ToolCatalog.CaptureScreen, ModelGateway.ToolsFor(new AssistantSettings { Provider = AiProvider.Anthropic, DeepSeekModel = "deepseek-v4-pro" }, all));
    }

    private static ChatMessage[] History() =>
    [
        ChatMessage.User("what's this error?"),
        new() { Role = ChatRole.Assistant, ToolCalls = [new ToolCall("c1", "screen.capture", "{}")] },
        ChatMessage.ToolResult("c1", "status: Succeeded", false, [Shot]),
    ];

    private static async Task Drain(IChatModel model, ChatMessage[] history)
    {
        await foreach (ModelStreamEvent _ in model.StreamAsync(new ModelRequest("SYSTEM", history, [ToolCatalog.CaptureScreen]), CancellationToken.None))
        {
        }
    }
}
