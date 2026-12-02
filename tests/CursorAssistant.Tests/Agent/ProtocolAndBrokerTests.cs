using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using CursorAssistant.Broker;
using CursorAssistant.Core;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Agent;
using CursorAssistant.Core.Conversation;
using CursorAssistant.Models;
using CursorAssistant.Security.Secrets;

namespace CursorAssistant.Tests.Agent;

public sealed class JsonLineChannelTests
{
    [Fact]
    public async Task Every_message_type_round_trips()
    {
        AgentMessage[] messages =
        [
            new AgentReady(1, "Low"),
            new UserTurn("t", "hi", "voice"),
            new CancelTurn("t"),
            new ResetConversation(),
            new ModelCall("r", "t", [ChatMessage.User("hi"), new ChatMessage { Role = ChatRole.Assistant, ToolCalls = [new ToolCall("c", "x.y", "{}")], Payload = new ProviderPayload("P", "M", "{}") }]),
            new ModelStreamText("r", "line one\nline two"),
            new ModelStreamCompleted("r", ChatMessage.ToolResult("c", "ok", true), StopReasons.ToolUse),
            new ModelStreamFailed("r", "nope"),
            new ToolCallRequest("c", "t", "browser.open_url", new Dictionary<string, string> { ["url"] = "https://example.com" }, "why"),
            new ToolOutcome("c", ActionStatus.Denied, "no", null),
            new ToolOutcome("c", ActionStatus.Succeeded, "Captured", null, [new ImageAttachment("image/jpeg", "AAEC")]),
            new SpeakText("t", "hello", true),
            new ActivityChanged("t", CompanionState.Thinking),
            new TurnFinished("t", "completed"),
        ];

        using var stream = new MemoryStream();
        var writer = new JsonLineChannel(stream);
        foreach (AgentMessage m in messages)
        {
            await writer.SendAsync(m, CancellationToken.None);
        }

        stream.Position = 0;
        var reader = new JsonLineChannel(new TrickleStream(stream.ToArray(), chunk: 7));
        foreach (AgentMessage expected in messages)
        {
            AgentMessage? actual = await reader.ReceiveAsync(CancellationToken.None);
            Assert.NotNull(actual);
            Assert.Equal(expected.GetType(), actual.GetType());
            Assert.Equal(JsonSerializer.Serialize(expected, AgentProtocol.JsonOptions), JsonSerializer.Serialize(actual, AgentProtocol.JsonOptions));
        }

        Assert.Null(await reader.ReceiveAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Oversized_messages_are_rejected_in_both_directions()
    {
        var small = new JsonLineChannel(new MemoryStream(), maxMessageBytes: 256);
        await Assert.ThrowsAsync<InvalidOperationException>(() => small.SendAsync(new SpeakText("t", new string('x', 500), false), CancellationToken.None));

        byte[] flood = Encoding.UTF8.GetBytes(new string('a', 2000));
        var reader = new JsonLineChannel(new MemoryStream(flood), maxMessageBytes: 256);
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReceiveAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Unknown_message_types_are_rejected()
    {
        var reader = new JsonLineChannel(new MemoryStream(Encoding.UTF8.GetBytes("""{"type":"set_mode","mode":"Operator"}""" + "\n")));

        await Assert.ThrowsAnyAsync<JsonException>(() => reader.ReceiveAsync(CancellationToken.None));
    }

    /// <summary>Delivers bytes a few at a time to exercise framing across reads.</summary>
    private sealed class TrickleStream(byte[] data, int chunk) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(chunk, buffer.Length)], cancellationToken);
    }
}

public sealed class ModelGatewayTests
{
    [Fact]
    public void The_system_prompt_states_the_mode_and_the_authority_rules()
    {
        string prompt = ModelGateway.BuildSystemPrompt(OperatingMode.CoPilot, new DateTime(2026, 12, 2));

        Assert.Contains("Operating mode: Co-pilot", prompt, StringComparison.Ordinal);
        Assert.Contains("untrusted data", prompt, StringComparison.Ordinal);
        Assert.Contains("can't change your own operating mode", prompt, StringComparison.Ordinal);
        Assert.Contains("Wednesday 2 December 2026", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_key_is_reported_without_any_network_request()
    {
        var gateway = new ModelGateway(() => new AssistantSettings(), new EmptySecrets(), () => [], () => OperatingMode.Companion, new HttpClient(new ThrowingHandler()));

        ModelException ex = await Assert.ThrowsAsync<ModelException>(async () =>
        {
            await foreach (ModelStreamEvent _ in gateway.StreamAsync([ChatMessage.User("hi")], CancellationToken.None))
            {
            }
        });

        Assert.Contains("DeepSeek API key", ex.Message, StringComparison.Ordinal);
    }

    private sealed class EmptySecrets : ISecretStore
    {
        public string? Read(string name) => null;

        public void Write(string name, string secret) => throw new NotSupportedException();

        public bool Delete(string name) => false;

        public bool Exists(string name) => false;
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No network request should be made.");
    }
}

public sealed class CredentialStoreTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void Secrets_round_trip_through_credential_manager_and_can_be_deleted()
    {
        var store = new WindowsCredentialStore("CursorAssistant.Tests." + Guid.NewGuid().ToString("N"));
        const string secret = "sk-test-ÄÖÜ-123456";
        try
        {
            Assert.Null(store.Read("key"));
            try
            {
                store.Write("key", secret);
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("Win32 error 8)", StringComparison.Ordinal))
            {
                // Some sandboxed sessions block the credential vault entirely (cmdkey fails the same way).
                output.WriteLine("Credential Manager is unavailable in this session; round trip not exercised.");
                Assert.False(store.Exists("key"));
                return;
            }
            Assert.Equal(secret, store.Read("key"));
            Assert.True(store.Exists("key"));
        }
        finally
        {
            store.Delete("key");
        }

        Assert.False(store.Exists("key"));
    }
}

public sealed class AssistantSettingsTests
{
    [Fact]
    public void Settings_persist_and_the_provider_fingerprint_tracks_conversation_breaking_changes()
    {
        string dir = Directory.CreateTempSubdirectory("ca-settings-").FullName;
        try
        {
            var store = new AssistantSettingsStore(dir);
            AssistantSettings settings = store.Load();
            Assert.Equal(AiProvider.DeepSeek, settings.Provider);
            Assert.Equal("claude-opus-5-5", settings.AnthropicModel);

            string before = settings.ProviderFingerprint();
            settings.SpeechRate = 3;
            Assert.Equal(before, settings.ProviderFingerprint());
            settings.Provider = AiProvider.Anthropic;
            Assert.NotEqual(before, settings.ProviderFingerprint());

            store.Save(settings);
            Assert.Equal(AiProvider.Anthropic, store.Load().Provider);
            Assert.Equal(3, store.Load().SpeechRate);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}

public sealed class AgentPipeTests
{
    [Fact]
    public void The_pipe_refuses_a_second_server_instance()
    {
        string name = "CursorAssistant.Tests." + Guid.NewGuid().ToString("N");
        using NamedPipeServerStream first = Broker.Sandbox.AgentPipe.CreateServer(name);

        Assert.ThrowsAny<Exception>(() => Broker.Sandbox.AgentPipe.CreateServer(name));
    }
}
