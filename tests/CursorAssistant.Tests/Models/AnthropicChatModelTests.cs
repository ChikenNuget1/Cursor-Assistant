using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CursorAssistant.Core.Conversation;
using CursorAssistant.Models;
using CursorAssistant.Security.Tools;
using CursorAssistant.Tests.TestSupport;

namespace CursorAssistant.Tests.Models;

/// <summary>Drives the real Anthropic SDK against a recorded event stream, with no network access.</summary>
public sealed class AnthropicChatModelTests
{
    private const string Usage = """{"input_tokens":12,"output_tokens":1,"cache_creation_input_tokens":0,"cache_read_input_tokens":0}""";

    private static readonly string ToolTurnStream = Sse.Events(
        ("message_start", """{"type":"message_start","message":{"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5","content":[],"stop_reason":null,"stop_sequence":null,"usage":""" + Usage + "}}"),
        ("content_block_start", """{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"","signature":""}}"""),
        ("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"User wants a page."}}"""),
        ("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"sig-abc"}}"""),
        ("content_block_stop", """{"type":"content_block_stop","index":0}"""),
        ("content_block_start", """{"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}"""),
        ("content_block_delta", """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"Opening it."}}"""),
        ("content_block_stop", """{"type":"content_block_stop","index":1}"""),
        ("content_block_start", """{"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"toolu_1","name":"browser_open_url","input":{}}}"""),
        ("content_block_delta", """{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{\"url\": \"https://exa"}}"""),
        ("content_block_delta", """{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"mple.com\"}"}}"""),
        ("content_block_stop", """{"type":"content_block_stop","index":2}"""),
        ("message_delta", """{"type":"message_delta","delta":{"stop_reason":"tool_use","stop_sequence":null},"usage":{"output_tokens":40}}"""),
        ("message_stop", """{"type":"message_stop"}"""));

    private static AnthropicChatModel Create(FakeHttpHandler handler) =>
        new(new AnthropicOptions("claude-opus-5-5", "test-key", "low"), new HttpClient(handler));

    private static async Task<List<ModelStreamEvent>> Collect(IChatModel model, ModelRequest request)
    {
        var events = new List<ModelStreamEvent>();
        await foreach (ModelStreamEvent e in model.StreamAsync(request, CancellationToken.None))
        {
            events.Add(e);
        }

        return events;
    }

    [Fact]
    public async Task Streams_text_and_returns_tool_calls_with_catalog_names()
    {
        var handler = new FakeHttpHandler().Respond(HttpStatusCode.OK, ToolTurnStream);

        List<ModelStreamEvent> events = await Collect(Create(handler), new ModelRequest("SYSTEM", [ChatMessage.User("open example.com")], [ToolCatalog.OpenUrl]));

        Assert.Equal(["Opening it."], events.OfType<ModelTextDelta>().Select(d => d.Text));
        ModelCompleted done = Assert.IsType<ModelCompleted>(events[^1]);
        Assert.Equal(StopReasons.ToolUse, done.StopReason);
        ToolCall call = Assert.Single(done.Message.ToolCalls);
        Assert.Equal(("toolu_1", "browser.open_url"), (call.Id, call.Name));
        Assert.Equal("https://example.com", JsonDocument.Parse(call.ArgumentsJson).RootElement.GetProperty("url").GetString());
    }

    [Fact]
    public async Task Requests_use_adaptive_thinking_effort_fallbacks_and_wire_tool_names()
    {
        var handler = new FakeHttpHandler().Respond(HttpStatusCode.OK, ToolTurnStream);

        await Collect(Create(handler), new ModelRequest("SYSTEM", [ChatMessage.User("hi")], [ToolCatalog.OpenUrl]));

        (HttpRequestMessage request, string body) = Assert.Single(handler.Requests);
        JsonNode json = JsonNode.Parse(body)!;
        Assert.Equal("claude-opus-5-5", (string?)json["model"]);
        Assert.Equal("adaptive", (string?)json["thinking"]!["type"]);
        Assert.Equal("low", (string?)json["output_config"]!["effort"]);
        Assert.Equal("default", (string?)json["fallbacks"]);
        Assert.Equal("browser_open_url", (string?)json["tools"]![0]!["name"]);
        Assert.True((bool)json["stream"]!);
        Assert.Contains(request.Headers.GetValues("anthropic-beta"), v => v.Contains("server-side-fallback-2026-07-01", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Signed_thinking_blocks_and_tool_results_are_replayed_correctly()
    {
        var handler = new FakeHttpHandler()
            .Respond(HttpStatusCode.OK, ToolTurnStream)
            .Respond(HttpStatusCode.OK, ToolTurnStream);
        AnthropicChatModel model = Create(handler);

        ModelCompleted first = (ModelCompleted)(await Collect(model, new ModelRequest("SYSTEM", [ChatMessage.User("open it")], [ToolCatalog.OpenUrl])))[^1];
        ChatMessage[] history = [ChatMessage.User("open it"), first.Message, ChatMessage.ToolResult("toolu_1", "status: Succeeded", false)];
        await Collect(model, new ModelRequest("SYSTEM", history, [ToolCatalog.OpenUrl]));

        JsonArray messages = JsonNode.Parse(handler.Requests[1].Body)!["messages"]!.AsArray();
        Assert.Equal(["user", "assistant", "user"], messages.Select(m => (string?)m!["role"]));

        JsonArray assistant = messages[1]!["content"]!.AsArray();
        Assert.Equal(["thinking", "text", "tool_use"], assistant.Select(b => (string?)b!["type"]));
        Assert.Equal("sig-abc", (string?)assistant[0]!["signature"]);
        Assert.Equal("toolu_1", (string?)assistant[2]!["id"]);

        JsonNode result = messages[2]!["content"]![0]!;
        Assert.Equal("tool_result", (string?)result["type"]);
        Assert.Equal("toolu_1", (string?)result["tool_use_id"]);
    }
}
