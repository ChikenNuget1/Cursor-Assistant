using System.Runtime.CompilerServices;
using System.Text;
using CursorAssistant.Broker;
using CursorAssistant.Broker.Sandbox;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Conversation;
using CursorAssistant.Models;

namespace CursorAssistant.Tests.Agent;

/// <summary>Launches the real agent executable in the real sandbox and drives a full tool turn over the pipe.</summary>
public sealed class AgentSandboxTests
{
    private static string AgentPath => Path.Combine(AppContext.BaseDirectory, "CursorAssistant.Agent.exe");

    [Fact]
    public async Task The_agent_runs_at_low_integrity_and_completes_a_tool_turn_through_the_broker()
    {
        Assert.True(File.Exists(AgentPath), $"Agent executable not found at {AgentPath}");
        var actions = new RecordingActions();
        var models = new ScriptedModels(
            new ModelCompleted(
                new ChatMessage { Role = ChatRole.Assistant, Text = "Saying hi.", ToolCalls = [new ToolCall("call_1", "companion.say", """{"text":"hi"}""")] },
                StopReasons.ToolUse,
                null),
            new ModelCompleted(new ChatMessage { Role = ChatRole.Assistant, Text = "Done." }, StopReasons.EndTurn, null));

        await using var host = new AgentHost(AgentPath, actions, models, new RestrictedProcessLauncher());
        var spoken = new StringBuilder();
        var finished = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Speak += (_, text, _) =>
        {
            lock (spoken)
            {
                spoken.Append(text);
            }
        };
        host.TurnEnded += (_, outcome) => finished.TrySetResult(outcome);

        await host.StartAsync(CancellationToken.None);
        Assert.Equal("Low", host.IntegrityLevel);

        await host.SendUserTurnAsync("please say hi", "text");
        Assert.Equal("completed", await finished.Task.WaitAsync(TimeSpan.FromSeconds(30)));

        ActionRequest request = Assert.Single(actions.Requests);
        Assert.Equal("companion.say", request.ToolName);
        Assert.Equal("hi", request.Arguments["text"]);
        Assert.Equal("Saying hi.", request.Rationale);
        Assert.Contains("Done.", spoken.ToString(), StringComparison.Ordinal);

        // The second model call carried the tool result back in the history.
        ChatMessage toolResult = Assert.Single(models.Calls[1], m => m.Role == ChatRole.Tool);
        Assert.Equal("call_1", toolResult.ToolCallId);
        Assert.Contains("Succeeded", toolResult.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Killing_the_agent_stops_it_and_it_can_be_started_again()
    {
        var models = new ScriptedModels(new ModelCompleted(new ChatMessage { Role = ChatRole.Assistant, Text = "Hello." }, StopReasons.EndTurn, null));
        await using var host = new AgentHost(AgentPath, new RecordingActions(), models, new RestrictedProcessLauncher());

        await host.StartAsync(CancellationToken.None);
        host.Kill("test");
        Assert.False(host.IsConnected);

        await host.StartAsync(CancellationToken.None);
        Assert.True(host.IsConnected);
        Assert.Equal("Low", host.IntegrityLevel);
    }

    private sealed class RecordingActions : IActionGateway
    {
        public List<ActionRequest> Requests { get; } = [];

        public IReadOnlyList<ToolDescriptor> GetAvailableTools() => [];

        public Task<ActionResult> RequestAsync(ActionRequest request, CancellationToken cancellationToken = default)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            return Task.FromResult(ActionResult.Success(request.RequestId, "Shown."));
        }
    }

    private sealed class ScriptedModels(params ModelCompleted[] replies) : IModelGateway
    {
        private int _next;

        public List<IReadOnlyList<ChatMessage>> Calls { get; } = [];

        public async IAsyncEnumerable<ModelStreamEvent> StreamAsync(IReadOnlyList<ChatMessage> messages, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Calls.Add(messages);
            ModelCompleted reply = replies[Math.Min(_next++, replies.Length - 1)];
            await Task.Yield();
            if (reply.Message.Text.Length > 0)
            {
                yield return new ModelTextDelta(reply.Message.Text);
            }

            yield return reply;
        }
    }
}
