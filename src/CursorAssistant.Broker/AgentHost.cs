using System.IO.Pipes;
using System.Security;
using CursorAssistant.Broker.Sandbox;
using CursorAssistant.Core;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Agent;
using CursorAssistant.Models;

namespace CursorAssistant.Broker;

/// <summary>
/// Runs the sandboxed agent process and answers its requests. Model calls go to the model gateway,
/// tool calls go to the action gateway, and everything is bound to the current turn: work for a
/// cancelled or stale turn is refused. Events are raised on thread-pool threads.
/// </summary>
public sealed class AgentHost : IAsyncDisposable
{
    /// <summary>
    /// Hard cap on AI requests per turn, whatever the agent does. It sits above the agent's own limit
    /// (<c>AgentSession.MaxModelCallsPerTurn</c>), so a well-behaved agent pauses politely first.
    /// </summary>
    public const int MaxModelCallsPerTurn = 50;
    public const int MaxMessagesPerModelCall = 1000;
    public const int MaxSpokenChunk = 4000;

    private static readonly HashSet<CompanionState> AgentStates =
    [
        CompanionState.Idle, CompanionState.Thinking, CompanionState.Speaking, CompanionState.Browsing, CompanionState.Acting,
    ];

    private readonly string _agentPath;
    private readonly IActionGateway _actions;
    private readonly IModelGateway _models;
    private readonly IAgentLauncher _launcher;
    private readonly object _gate = new();
    private readonly List<DateTime> _restarts = [];

    private IAgentProcess? _process;
    private NamedPipeServerStream? _pipe;
    private JsonLineChannel? _channel;
    private CancellationTokenSource _lifetime = new();
    private string? _turnId;
    private bool _turnCancelled;
    private CancellationTokenSource? _turnCts;
    private int _modelCalls;
    private bool _stopping;

    public AgentHost(string agentPath, IActionGateway actions, IModelGateway models, IAgentLauncher launcher)
    {
        _agentPath = agentPath;
        _actions = actions;
        _models = models;
        _launcher = launcher;
    }

    public event Action<string>? Log;

    /// <summary>Connected, restarting, or failed, with a user-readable description.</summary>
    public event Action<AgentStatus, string>? StatusChanged;

    public event Action<string, string, bool>? Speak;

    public event Action<CompanionState>? AgentActivity;

    public event Action<string, string>? TurnEnded;

    public string? IntegrityLevel { get; private set; }

    public bool IsConnected
    {
        get
        {
            lock (_gate)
            {
                return _channel is not null;
            }
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _stopping = false;
            if (_lifetime.IsCancellationRequested)
            {
                _lifetime.Dispose();
                _lifetime = new CancellationTokenSource();
            }
        }

        string pipeName = "CursorAssistant.Agent." + Guid.NewGuid().ToString("N");
        NamedPipeServerStream pipe = AgentPipe.CreateServer(pipeName);
        IAgentProcess process;
        try
        {
            process = _launcher.Launch(_agentPath, $"--pipe {pipeName} --broker {Environment.ProcessId}");
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        JsonLineChannel? channel = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);

            if (!AgentPipe.ClientIs(pipe, process.ProcessId))
            {
                throw new SecurityException("A process other than the agent connected to the agent pipe.");
            }

            channel = new JsonLineChannel(pipe);
            if (await channel.ReceiveAsync(timeout.Token).ConfigureAwait(false) is not AgentReady ready
                || ready.ProtocolVersion != AgentProtocol.Version)
            {
                throw new InvalidOperationException("The agent process did not complete the handshake.");
            }

            IntegrityLevel = ready.IntegrityLevel;
        }
        catch (Exception ex)
        {
            process.Dispose();
            channel?.Dispose();
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw ex is OperationCanceledException
                ? new InvalidOperationException("The agent process did not connect in time.", ex)
                : ex;
        }

        CancellationToken lifetime;
        lock (_gate)
        {
            _process = process;
            _pipe = pipe;
            _channel = channel;
            lifetime = _lifetime.Token;
        }

        Log?.Invoke($"Agent process {process.ProcessId} connected (integrity: {IntegrityLevel}).");
        StatusChanged?.Invoke(AgentStatus.Connected, $"Connected (integrity: {IntegrityLevel}).");
        _ = Task.Run(() => ReadLoopAsync(channel, process, lifetime), CancellationToken.None);
    }

    /// <summary>Starts a new turn, cancelling any turn in progress. Returns the turn id.</summary>
    public async Task<string> SendUserTurnAsync(string text, string source)
    {
        string turnId = Guid.NewGuid().ToString("N");
        JsonLineChannel channel;
        lock (_gate)
        {
            channel = _channel ?? throw new InvalidOperationException("The assistant is not running.");
            _turnCts?.Cancel();
            _turnCts?.Dispose();
            _turnCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _turnId = turnId;
            _turnCancelled = false;
            _modelCalls = 0;
        }

        await channel.SendAsync(new UserTurn(turnId, text, source), CancellationToken.None).ConfigureAwait(false);
        return turnId;
    }

    /// <summary>Interrupts the current turn: in-flight model and tool calls are cancelled and further output is ignored.</summary>
    public async Task CancelTurnAsync()
    {
        JsonLineChannel? channel;
        string? turnId;
        lock (_gate)
        {
            if (_turnId is null || _turnCancelled)
            {
                return;
            }

            _turnCancelled = true;
            _turnCts?.Cancel();
            channel = _channel;
            turnId = _turnId;
        }

        if (channel is not null)
        {
            await SendQuietlyAsync(channel, new CancelTurn(turnId)).ConfigureAwait(false);
        }
    }

    public async Task ResetConversationAsync()
    {
        JsonLineChannel? channel;
        lock (_gate)
        {
            _turnCts?.Cancel();
            _turnCancelled = true;
            channel = _channel;
        }

        if (channel is not null)
        {
            await SendQuietlyAsync(channel, new ResetConversation()).ConfigureAwait(false);
        }
    }

    /// <summary>Terminates the agent immediately (emergency stop). Call <see cref="StartAsync"/> to run it again.</summary>
    public void Kill(string reason)
    {
        IAgentProcess? process;
        lock (_gate)
        {
            _stopping = true;
            _lifetime.Cancel();
            _turnCts?.Cancel();
            _turnCancelled = true;
            process = _process;
            _process = null;
            _channel?.Dispose();
            _channel = null;
            _pipe?.Dispose();
            _pipe = null;
        }

        if (process is not null)
        {
            process.Dispose();
            Log?.Invoke($"Agent process {process.ProcessId} terminated ({reason}).");
        }
    }

    public ValueTask DisposeAsync()
    {
        Kill("shutdown");
        _lifetime.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task ReadLoopAsync(JsonLineChannel channel, IAgentProcess process, CancellationToken lifetime)
    {
        string reason = "the agent closed the connection";
        try
        {
            while (await channel.ReceiveAsync(lifetime).ConfigureAwait(false) is { } message)
            {
                Dispatch(channel, message);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidDataException or System.Text.Json.JsonException)
        {
            reason = ex.Message;
        }

        await OnDisconnectedAsync(process, reason).ConfigureAwait(false);
    }

    private void Dispatch(JsonLineChannel channel, AgentMessage message)
    {
        switch (message)
        {
            case ModelCall call:
                _ = HandleModelCallAsync(channel, call);
                break;

            case ToolCallRequest request:
                _ = HandleToolAsync(channel, request);
                break;

            case SpeakText speak when IsLiveTurn(speak.TurnId):
                string text = speak.Text.Length > MaxSpokenChunk ? speak.Text[..MaxSpokenChunk] : speak.Text;
                Speak?.Invoke(speak.TurnId, text, speak.Final);
                break;

            case ActivityChanged activity when IsCurrentTurn(activity.TurnId) && AgentStates.Contains(activity.State):
                AgentActivity?.Invoke(activity.State);
                break;

            case TurnFinished finished when IsCurrentTurn(finished.TurnId):
                lock (_gate)
                {
                    _turnId = null;
                }

                TurnEnded?.Invoke(finished.TurnId, finished.Outcome);
                break;

            case SpeakText or ActivityChanged or TurnFinished:
                break;

            default:
                Log?.Invoke($"Ignored unexpected message from the agent: {message.GetType().Name}.");
                break;
        }
    }

    private async Task HandleModelCallAsync(JsonLineChannel channel, ModelCall call)
    {
        CancellationToken ct;
        string? refusal = null;
        lock (_gate)
        {
            ct = _turnCts?.Token ?? new CancellationToken(canceled: true);
            if (call.TurnId != _turnId || _turnCancelled)
            {
                refusal = "This request is no longer active.";
            }
            else if (++_modelCalls > MaxModelCallsPerTurn)
            {
                refusal = "Too many AI requests for one turn; stopping.";
            }
            else if (call.Messages is null || call.Messages.Count == 0 || call.Messages.Count > MaxMessagesPerModelCall)
            {
                refusal = "The conversation sent by the agent was not valid.";
            }
        }

        if (refusal is not null)
        {
            await SendQuietlyAsync(channel, new ModelStreamFailed(call.RequestId, refusal)).ConfigureAwait(false);
            return;
        }

        try
        {
            await foreach (ModelStreamEvent streamEvent in _models.StreamAsync(call.Messages!, ct).ConfigureAwait(false))
            {
                switch (streamEvent)
                {
                    case ModelTextDelta delta:
                        await channel.SendAsync(new ModelStreamText(call.RequestId, delta.Text), ct).ConfigureAwait(false);
                        break;
                    case ModelCompleted completed:
                        await channel.SendAsync(new ModelStreamCompleted(call.RequestId, completed.Message, completed.StopReason), ct).ConfigureAwait(false);
                        break;
                }
            }
        }
        catch (ModelException ex)
        {
            await SendQuietlyAsync(channel, new ModelStreamFailed(call.RequestId, ex.Message)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await SendQuietlyAsync(channel, new ModelStreamFailed(call.RequestId, "Cancelled.")).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log?.Invoke($"Model call failed: {ex.GetType().Name}: {ex.Message}");
            await SendQuietlyAsync(channel, new ModelStreamFailed(call.RequestId, "The AI request failed unexpectedly.")).ConfigureAwait(false);
        }
    }

    private async Task HandleToolAsync(JsonLineChannel channel, ToolCallRequest request)
    {
        CancellationToken ct;
        bool live;
        lock (_gate)
        {
            live = request.TurnId == _turnId && !_turnCancelled;
            ct = _turnCts?.Token ?? new CancellationToken(canceled: true);
        }

        ToolOutcome outcome;
        if (!live)
        {
            outcome = new ToolOutcome(request.CallId, ActionStatus.Cancelled, "This request is no longer active.", null);
        }
        else
        {
            try
            {
                var action = new ActionRequest(request.Tool ?? string.Empty, request.Arguments ?? new Dictionary<string, string>(), request.Rationale);
                ActionResult result = await _actions.RequestAsync(action, ct).ConfigureAwait(false);
                outcome = new ToolOutcome(request.CallId, result.Status, result.Message, result.Output, result.Images.Count > 0 ? result.Images : null);
            }
            catch (OperationCanceledException)
            {
                outcome = new ToolOutcome(request.CallId, ActionStatus.Cancelled, "Cancelled.", null);
            }
        }

        await SendQuietlyAsync(channel, outcome).ConfigureAwait(false);
    }

    private bool IsCurrentTurn(string turnId)
    {
        lock (_gate)
        {
            return turnId == _turnId;
        }
    }

    private bool IsLiveTurn(string turnId)
    {
        lock (_gate)
        {
            return turnId == _turnId && !_turnCancelled;
        }
    }

    private async Task OnDisconnectedAsync(IAgentProcess process, string reason)
    {
        bool restart;
        lock (_gate)
        {
            if (!ReferenceEquals(_process, process) || _stopping)
            {
                return;
            }

            _channel?.Dispose();
            _channel = null;
            _pipe?.Dispose();
            _pipe = null;
            _process = null;
            _turnId = null;

            DateTime now = DateTime.UtcNow;
            _restarts.RemoveAll(t => now - t > TimeSpan.FromMinutes(1));
            restart = _restarts.Count < 3;
            if (restart)
            {
                _restarts.Add(now);
            }
        }

        process.Dispose();
        Log?.Invoke($"Agent process disconnected: {reason}.");

        if (!restart)
        {
            StatusChanged?.Invoke(AgentStatus.Failed, "The assistant stopped working repeatedly, so I've left it off. Restart the app to try again.");
            return;
        }

        StatusChanged?.Invoke(AgentStatus.Restarting, "The assistant process restarted; it has forgotten the current conversation.");
        try
        {
            await StartAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log?.Invoke($"Agent restart failed: {ex.Message}");
            StatusChanged?.Invoke(AgentStatus.Failed, $"The assistant could not restart: {ex.Message}");
        }
    }

    private static async Task SendQuietlyAsync(JsonLineChannel channel, AgentMessage message)
    {
        try
        {
            await channel.SendAsync(message, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }
}

public enum AgentStatus
{
    Connected,
    Restarting,
    Failed,
}
