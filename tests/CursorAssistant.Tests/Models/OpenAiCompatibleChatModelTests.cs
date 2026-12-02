using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CursorAssistant.Core.Conversation;
using CursorAssistant.Models;
using CursorAssistant.Security.Tools;
using CursorAssistant.Tests.TestSupport;

namespace CursorAssistant.Tests.Models;

public sealed class OpenAiCompatibleChatModelTests
{
    private static OpenAiCompatibleChatModel Create(FakeHttpHandler handler, string? reasoning = "none") =>
        new(new HttpClient(handler), new OpenAiCompatibleOptions("DeepSeek", "https://api.deepseek.com", "deepseek-flash", "test-key", 8192, reasoning));

    private static ModelRequest Request(params ChatMessage[] messages) =>
        new("SYSTEM PROMPT", messages, [ToolCatalog.Say, ToolCatalog.OpenUrl]);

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
    public async Task Sends_a_streaming_chat_completion_with_the_trusted_system_prompt_and_wire_tool_names()
    {
        var handler = new FakeHttpHandler().Respond(HttpStatusCode.OK, Sse.Data(
            """{"choices":[{"index":0,"delta":{"content":"Hi"},"finish_reason":null}]}""",
            """{"choices":[{"index":0,"delta":{"content":""},"finish_reason":"stop"}],"usage":{"prompt_tokens":10,"completion_tokens":2}}""",
            "[DONE]"));

        await Collect(Create(handler), Request(ChatMessage.User("hello")));

        (HttpRequestMessage request, string body) = Assert.Single(handler.Requests);
        Assert.Equal("https://api.deepseek.com/chat/completions", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        JsonNode json = JsonNode.Parse(body)!;
        Assert.Equal("deepseek-flash", (string?)json["model"]);
        Assert.True((bool)json["stream"]!);
        Assert.Equal("none", (string?)json["reasoning_effort"]);
        Assert.Equal("system", (string?)json["messages"]![0]!["role"]);
        Assert.Equal("SYSTEM PROMPT", (string?)json["messages"]![0]!["content"]);
        Assert.Equal(["companion_say", "browser_open_url"], json["tools"]!.AsArray().Select(t => (string?)t!["function"]!["name"]));
        Assert.False((bool)json["tools"]![1]!["function"]!["parameters"]!["additionalProperties"]!);
    }

    [Fact]
    public async Task Streams_text_and_assembles_tool_calls_split_across_chunks()
    {
        var handler = new FakeHttpHandler().Respond(HttpStatusCode.OK, Sse.Data(
            """{"choices":[{"index":0,"delta":{"role":"assistant","content":"Opening "},"finish_reason":null}]}""",
            """{"choices":[{"index":0,"delta":{"content":"it."},"finish_reason":null}]}""",
            """{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"call_9","type":"function","function":{"name":"browser_open_url","arguments":"{\"url\":"}}]},"finish_reason":null}]}""",
            """{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":" \"https://example.com\"}"}}]},"finish_reason":null}]}""",
            """{"choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}],"usage":{"prompt_tokens":20,"completion_tokens":9}}""",
            "[DONE]"));

        List<ModelStreamEvent> events = await Collect(Create(handler), Request(ChatMessage.User("open example")));

        Assert.Equal(["Opening ", "it."], events.OfType<ModelTextDelta>().Select(d => d.Text));
        ModelCompleted done = Assert.IsType<ModelCompleted>(events[^1]);
        Assert.Equal(StopReasons.ToolUse, done.StopReason);
        Assert.Equal("Opening it.", done.Message.Text);
        ToolCall call = Assert.Single(done.Message.ToolCalls);
        Assert.Equal("call_9", call.Id);
        Assert.Equal("browser.open_url", call.Name);
        Assert.Equal("https://example.com", JsonDocument.Parse(call.ArgumentsJson).RootElement.GetProperty("url").GetString());
        Assert.Equal(new ModelUsage(20, 9), done.Usage);
    }

    [Fact]
    public async Task Reasoning_content_is_kept_and_replayed_verbatim_on_the_next_request()
    {
        var handler = new FakeHttpHandler()
            .Respond(HttpStatusCode.OK, Sse.Data(
                """{"choices":[{"index":0,"delta":{"reasoning_content":"thinking..."},"finish_reason":null}]}""",
                """{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"c1","type":"function","function":{"name":"companion_say","arguments":"{\"text\":\"hi\"}"}}]},"finish_reason":"tool_calls"}]}""",
                "[DONE]"))
            .Respond(HttpStatusCode.OK, Sse.Data("""{"choices":[{"index":0,"delta":{"content":"Done"},"finish_reason":"stop"}]}""", "[DONE]"));
        OpenAiCompatibleChatModel model = Create(handler, reasoning: "high");

        ModelCompleted first = (ModelCompleted)(await Collect(model, Request(ChatMessage.User("say hi"))))[^1];
        await Collect(model, Request(ChatMessage.User("say hi"), first.Message, ChatMessage.ToolResult("c1", "ok", false)));

        JsonNode second = JsonNode.Parse(handler.Requests[1].Body)!;
        JsonNode assistant = second["messages"]![2]!;
        Assert.Equal("thinking...", (string?)assistant["reasoning_content"]);
        Assert.Equal("companion_say", (string?)assistant["tool_calls"]![0]!["function"]!["name"]);
        Assert.Equal("tool", (string?)second["messages"]![3]!["role"]);
        Assert.Equal("c1", (string?)second["messages"]![3]!["tool_call_id"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "rejected the API key")]
    [InlineData(HttpStatusCode.PaymentRequired, "run out of credit")]
    [InlineData(HttpStatusCode.BadRequest, "Bad thing")]
    public async Task Errors_become_readable_messages(HttpStatusCode status, string expected)
    {
        var handler = new FakeHttpHandler().Respond(status, """{"error":{"message":"Bad thing"}}""", "application/json");

        ModelException ex = await Assert.ThrowsAsync<ModelException>(() => Collect(Create(handler), Request(ChatMessage.User("x"))));

        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("test-key", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Overloaded_responses_are_retried()
    {
        var handler = new FakeHttpHandler()
            .Respond(HttpStatusCode.ServiceUnavailable, "{}", "application/json")
            .Respond(HttpStatusCode.OK, Sse.Data("""{"choices":[{"index":0,"delta":{"content":"ok"},"finish_reason":"stop"}]}""", "[DONE]"));

        List<ModelStreamEvent> events = await Collect(Create(handler), Request(ChatMessage.User("x")));

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("ok", ((ModelCompleted)events[^1]).Message.Text);
    }

    [Fact]
    public void Tool_names_map_both_ways_and_unknown_names_pass_through()
    {
        var map = new ToolNameMap(ToolCatalog.All);

        Assert.Equal("file_create_text", ToolNameMap.ToWire("file.create_text"));
        Assert.Equal("file.create_text", map.ToCatalog("file_create_text"));
        Assert.Equal("policy_set_mode", map.ToCatalog("policy_set_mode"));
    }
}
