using System.Net.Http;
using System.IO;
using System.Text;
using System.Windows.Threading;
using CursorAssistant.App.Diagnostics;
using CursorAssistant.App.Platform;
using CursorAssistant.App.Settings;
using CursorAssistant.Broker;
using CursorAssistant.Broker.Sandbox;
using CursorAssistant.Core;
using CursorAssistant.Core.Actions;
using CursorAssistant.Security;
using CursorAssistant.Security.Audit;
using CursorAssistant.Security.Policy;
using CursorAssistant.Security.Secrets;
using CursorAssistant.Voice;

namespace CursorAssistant.App.Assistant;

/// <summary>What the runtime needs from the companion UI.</summary>
internal interface IAssistantPresenter
{
    void ShowReply(string title, string text, bool streaming);

    void Say(string text, string? title, TimeSpan? duration = null);

    void SetVoiceActivity(bool listening, bool transcribing, bool speaking);

    void SetAgentActivity(CompanionState state);
}

/// <summary>
/// The conversational side of the broker: runs the sandboxed agent, hosts the model gateway, and
/// handles voice in and out. All authority stays here and in the security layer; the agent only
/// ever sees the conversation.
/// </summary>
internal sealed class AssistantRuntime : ISettingsHost, IAsyncDisposable
{
    private const string VoiceSource = "voice";
    private const string TextSource = "text";
    private const int MaxBubbleChars = 900;

    private readonly IActionGateway _actions;
    private readonly ModeController _modes;
    private readonly EmergencyStop _stop;
    private readonly AuditLog _audit;
    private readonly Dispatcher _dispatcher;
    private readonly IAssistantPresenter _ui;
    private readonly AssistantSettingsStore _settingsStore;
    private readonly FallbackSecretStore _secrets;
    private readonly HttpClient _apiHttp = new() { Timeout = TimeSpan.FromMinutes(5) };
    private readonly HttpClient _downloadHttp = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly string _modelPath;
    private readonly AgentHost _agent;
    private readonly AudioRecorder _recorder = new();
    private readonly WhisperTranscriber _whisper;
    private readonly SpeechOutput _speech = new();
    private readonly SentenceChunker _chunker = new();
    private readonly StringBuilder _reply = new();

    private AssistantSettings _settings;
    private RawInputListener? _pushToTalk;
    private string? _turnId;
    private string _replyTitle = string.Empty;
    private bool _replySpoken;
    private bool _listening;
    private bool _transcribing;
    private bool _speaking;

    public AssistantRuntime(
        TrustedLocations locations,
        FallbackSecretStore secrets,
        SettingsSeal seal,
        IActionGateway actions,
        ModeController modes,
        EmergencyStop stop,
        AuditLog audit,
        Dispatcher dispatcher,
        IAssistantPresenter ui)
    {
        _actions = actions;
        _modes = modes;
        _stop = stop;
        _audit = audit;
        _dispatcher = dispatcher;
        _ui = ui;
        _secrets = secrets;
        _settingsStore = new AssistantSettingsStore(locations.AppDataDirectory, seal);
        _settings = _settingsStore.Load();
        if (_settingsStore.LastLoadStatus == SealedFileStatus.Tampered)
        {
            AppLog.Warn("Assistant settings were changed outside the settings window and were ignored; using defaults.");
        }

        _modelPath = Path.Combine(locations.AppDataDirectory, "models", SpeechModels.Small.FileName);
        _whisper = new WhisperTranscriber(_modelPath, _settings.SpeechLanguage);
        _speech.Configure(_settings.VoiceName, _settings.SpeechRate);

        var models = new ModelGateway(() => _settings, _secrets, _actions.GetAvailableTools, () => _modes.Current, _apiHttp);
        string agentPath = Path.Combine(AppContext.BaseDirectory, "CursorAssistant.Agent.exe");
        _agent = new AgentHost(agentPath, _actions, models, new RestrictedProcessLauncher());
        _agent.Log += message => AppLog.Info(message);
        _agent.Speak += (turnId, text, final) => _dispatcher.InvokeAsync(() => OnSpeak(turnId, text, final));
        _agent.AgentActivity += state => _dispatcher.InvokeAsync(() => _ui.SetAgentActivity(state));
        _agent.TurnEnded += (turnId, outcome) => _dispatcher.InvokeAsync(() => OnTurnEnded(turnId, outcome));
        _agent.StatusChanged += (status, message) => _dispatcher.InvokeAsync(() => OnAgentStatus(status, message));

        _recorder.MaxDurationReached += (_, _) => _dispatcher.InvokeAsync(() => _ = FinishListeningAsync());
        _speech.SpeakingChanged += (_, speaking) => _dispatcher.InvokeAsync(() =>
        {
            _speaking = speaking;
            UpdateVoice();
        });
    }

    /// <summary>Raised when the conversation starts over, so per-conversation state (research sources) is forgotten too.</summary>
    public event Action? ConversationReset;

    public PushToTalkKey PushToTalk => PushToTalkKey.FromName(_settings.PushToTalkKey);

    public bool HasApiKeyForCurrentProvider => _secrets.Exists(CurrentKeyName);

    public string ProviderName => ModelGateway.ProviderDisplayName(_settings.Provider);

    public bool IsBusy => _turnId is not null || _speaking;

    /// <summary>True if the settings file had been edited outside the settings window and was ignored.</summary>
    public bool SettingsTamperDetected => _settingsStore.LastLoadStatus == SealedFileStatus.Tampered;

    // ---- ISettingsHost ------------------------------------------------------------------------

    public AssistantSettings CurrentSettings => _settings.Clone();

    public ISecretStore Secrets => _secrets;

    public bool SpeechModelInstalled => _whisper.IsModelInstalled;

    public string SpeechModelStatus => _whisper.IsModelInstalled
        ? $"Whisper small installed ({SpeechModels.Small.SizeDescription}); runs on {(_whisper.Runtime == "not loaded" ? "the GPU when available" : _whisper.Runtime)}."
        : "Not installed. Voice input needs it.";

    private string CurrentKeyName => _settings.Provider == AiProvider.Anthropic ? SecretNames.AnthropicApiKey : SecretNames.DeepSeekApiKey;

    public void ApplySettings(AssistantSettings settings)
    {
        bool providerChanged = settings.ProviderFingerprint() != _settings.ProviderFingerprint();
        _settings = settings;
        _settingsStore.Save(settings);
        _pushToTalk?.SetKey(PushToTalk);
        _speech.Configure(settings.VoiceName, settings.SpeechRate);
        _whisper.SetLanguage(settings.SpeechLanguage);

        if (providerChanged)
        {
            _audit.Record("model_settings_changed", new Dictionary<string, string?>
            {
                ["provider"] = settings.Provider.ToString(),
                ["model"] = settings.Provider == AiProvider.Anthropic ? settings.AnthropicModel : settings.DeepSeekModel,
                ["by"] = "user",
            });
            _ = _agent.ResetConversationAsync();
            ConversationReset?.Invoke();
        }
    }

    public void OnApiKeyChanged() =>
        _audit.Record("credential_changed", new Dictionary<string, string?> { ["by"] = "user" });

    public void TestVoice(string voiceName, int rate)
    {
        _speech.Stop();
        _speech.Configure(voiceName, rate);
        _speech.Enqueue("Hi! This is how I'll sound when I answer you.");
    }

    public async Task DownloadSpeechModelAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        await new SpeechModelDownloader(_downloadHttp).DownloadAsync(SpeechModels.Small, _modelPath, progress, cancellationToken);
        _audit.Record("speech_model_installed", new Dictionary<string, string?> { ["model"] = SpeechModels.Small.Id, ["sha256"] = SpeechModels.Small.Sha256 });
        _ = WarmUpAsync();
    }

    // ---- Lifecycle ----------------------------------------------------------------------------

    public async Task StartAsync()
    {
        try
        {
            _pushToTalk = new RawInputListener(PushToTalk);
            _pushToTalk.KeyStateChanged += pressed => _ = OnPushToTalkAsync(pressed);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            AppLog.Warn($"Push-to-talk unavailable: {ex.Message}");
        }

        if (_whisper.IsModelInstalled)
        {
            _ = WarmUpAsync();
        }

        await StartAgentAsync();
    }

    public async Task SubmitAsync(string text, string source)
    {
        if (_stop.IsEngaged)
        {
            _ui.Say("I'm stopped. Resume me from my menu first.", "Emergency stop");
            return;
        }

        if (!_agent.IsConnected)
        {
            _ui.Say("The assistant process isn't running. Restart the app if this keeps happening.", "Assistant");
            return;
        }

        _speech.Stop();
        _chunker.Reset();
        _reply.Clear();
        _replyTitle = "You: " + Truncate(text, 90);
        _replySpoken = source == VoiceSource && _settings.SpokenReplies;
        _ui.ShowReply(_replyTitle, "...", streaming: true);
        _turnId = await _agent.SendUserTurnAsync(text, source);
    }

    public Task SubmitTypedAsync(string text) => SubmitAsync(text, TextSource);

    /// <summary>Stops talking and cancels the current request (barge-in, "stop", or the Interrupt menu item).</summary>
    public void Interrupt()
    {
        _speech.Stop();
        _chunker.Reset();
        _ = _agent.CancelTurnAsync();
    }

    public async Task NewConversationAsync()
    {
        Interrupt();
        await _agent.ResetConversationAsync();
        ConversationReset?.Invoke();
        _ui.Say("Okay, starting a fresh conversation.", "Assistant", TimeSpan.FromSeconds(3));
    }

    public void OnEmergencyStop()
    {
        _listening = false;
        _transcribing = false;
        _ = _recorder.StopAsync();
        _speech.Stop();
        _chunker.Reset();
        _turnId = null;
        _agent.Kill("emergency stop");
        UpdateVoice();
    }

    public async Task OnResumedAsync()
    {
        _audit.Record("agent_restart", new Dictionary<string, string?> { ["by"] = "user" });
        ConversationReset?.Invoke();
        await StartAgentAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _pushToTalk?.Dispose();
        _recorder.Dispose();
        _speech.Dispose();
        await _agent.DisposeAsync();
        _whisper.Dispose();
        _apiHttp.Dispose();
        _downloadHttp.Dispose();
    }

    private async Task StartAgentAsync()
    {
        try
        {
            await _agent.StartAsync(CancellationToken.None);
            _audit.Record("agent_started", new Dictionary<string, string?> { ["integrity"] = _agent.IntegrityLevel });
            if (_agent.IntegrityLevel != "Low")
            {
                AppLog.Warn($"The agent reported integrity level {_agent.IntegrityLevel}, not Low.");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("The agent process could not start", ex);
            _audit.Record("agent_start_failed", new Dictionary<string, string?> { ["error"] = ex.Message });
            _ui.Say($"The assistant process couldn't start in its sandbox, so conversation is unavailable: {ex.Message}", "Assistant", TimeSpan.FromSeconds(12));
        }
    }

    private async Task WarmUpAsync()
    {
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await _whisper.WarmUpAsync(CancellationToken.None);
            AppLog.Info($"Speech model ready on {_whisper.Runtime} in {clock.ElapsedMilliseconds} ms.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("Speech model warm-up failed", ex);
        }
    }

    // ---- Voice --------------------------------------------------------------------------------

    private async Task OnPushToTalkAsync(bool pressed)
    {
        try
        {
            if (pressed)
            {
                StartListening();
            }
            else
            {
                await FinishListeningAsync();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("Voice input failed", ex);
            _listening = false;
            _transcribing = false;
            UpdateVoice();
            _ui.Say($"Voice input failed: {ex.Message}", "Voice");
        }
    }

    private void StartListening()
    {
        if (_listening)
        {
            return;
        }

        if (_stop.IsEngaged)
        {
            _ui.Say("I'm stopped. Resume me from my menu first.", "Emergency stop", TimeSpan.FromSeconds(3));
            return;
        }

        if (!_whisper.IsModelInstalled)
        {
            _ui.Say($"Voice needs the speech model ({SpeechModels.Small.SizeDescription}). Right-click me, open Settings, and download it under Speech recognition.", "Voice", TimeSpan.FromSeconds(8));
            return;
        }

        if (!AudioRecorder.HasMicrophone)
        {
            _ui.Say("I can't find a microphone.", "Voice", TimeSpan.FromSeconds(4));
            return;
        }

        Interrupt();
        _recorder.Start();
        _listening = true;
        UpdateVoice();
        _ui.Say($"Listening... release {PushToTalk.Label} when you're done.", null, TimeSpan.FromSeconds(31));
    }

    private async Task FinishListeningAsync()
    {
        if (!_listening)
        {
            return;
        }

        _listening = false;
        Recording recording = await _recorder.StopAsync();
        UpdateVoice();
        if (recording.IsProbablySilence)
        {
            _ui.Say($"I didn't hear anything. Hold {PushToTalk.Label} while you talk.", "Voice", TimeSpan.FromSeconds(3));
            return;
        }

        _transcribing = true;
        UpdateVoice();
        Transcript transcript;
        try
        {
            transcript = await _whisper.TranscribeAsync(recording.Samples, _stop.Token);
        }
        finally
        {
            _transcribing = false;
            UpdateVoice();
        }

        AppLog.Info($"Transcribed {recording.Duration.TotalSeconds:0.0} s of audio in {transcript.Elapsed.TotalMilliseconds:0} ms on {transcript.Runtime}.");
        if (transcript.Text.Length == 0)
        {
            _ui.Say("I didn't catch that. Try again?", "Voice", TimeSpan.FromSeconds(3));
            return;
        }

        if (VoiceCommands.IsStop(transcript.Text))
        {
            Interrupt();
            _ui.Say("Okay, stopped.", null, TimeSpan.FromSeconds(2));
            return;
        }

        await SubmitAsync(transcript.Text, VoiceSource);
    }

    private void UpdateVoice() => _ui.SetVoiceActivity(_listening, _transcribing, _speaking);

    // ---- Replies ------------------------------------------------------------------------------

    private void OnSpeak(string turnId, string text, bool final)
    {
        if (turnId != _turnId)
        {
            return;
        }

        _reply.Append(text);
        string shown = _reply.Length > MaxBubbleChars ? "..." + _reply.ToString(_reply.Length - MaxBubbleChars, MaxBubbleChars) : _reply.ToString();
        _ui.ShowReply(_replyTitle, shown.Length > 0 ? shown : "...", streaming: !final);

        if (_replySpoken)
        {
            foreach (string sentence in _chunker.Add(text))
            {
                _speech.Enqueue(sentence);
            }

            if (final && _chunker.Flush() is { } rest)
            {
                _speech.Enqueue(rest);
            }
        }
    }

    private void OnTurnEnded(string turnId, string outcome)
    {
        _ui.SetAgentActivity(CompanionState.Idle);
        if (turnId != _turnId)
        {
            return;
        }

        _turnId = null;
        if (_reply.Length == 0)
        {
            _ui.ShowReply(_replyTitle, outcome == "cancelled" ? "Stopped." : "Done.", streaming: false);
        }
    }

    private void OnAgentStatus(AgentStatus status, string message)
    {
        _audit.Record("agent_status", new Dictionary<string, string?> { ["status"] = status.ToString(), ["integrity"] = _agent.IntegrityLevel });
        if (status != AgentStatus.Connected)
        {
            if (status == AgentStatus.Restarting)
            {
                ConversationReset?.Invoke();
            }

            _turnId = null;
            _ui.SetAgentActivity(CompanionState.Idle);
            _ui.Say(message, "Assistant", TimeSpan.FromSeconds(8));
        }
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "...";
}
