using System.IO;
using System.Net.Http;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using CursorAssistant.App.Assistant;
using CursorAssistant.App.Companion;
using CursorAssistant.App.Confirmation;
using CursorAssistant.App.Diagnostics;
using CursorAssistant.App.Executors;
using CursorAssistant.App.Platform;
using CursorAssistant.App.Research;
using CursorAssistant.App.Settings;
using CursorAssistant.App.Tray;
using CursorAssistant.Core;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Desktop;
using CursorAssistant.Research;
using CursorAssistant.Security;
using CursorAssistant.Security.Audit;
using CursorAssistant.Security.Gateway;
using CursorAssistant.Security.Paths;
using CursorAssistant.Security.Policy;
using CursorAssistant.Security.Secrets;
using CursorAssistant.Security.Tools;
using Microsoft.Win32;

namespace CursorAssistant.App;

/// <summary>
/// The broker's composition root and coordinator. It owns every trusted object (policy, mode,
/// emergency stop, gateway, audit log) and every window. The sandboxed agent process reaches the
/// computer only through the sealed <see cref="IActionGateway"/>.
/// </summary>
internal sealed class CompanionHost : IDisposable, IAssistantPresenter, IAssistantPointer
{
    private static readonly TimeSpan DefaultBubbleDuration = TimeSpan.FromSeconds(6);

    private readonly bool _demo;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    private TrustedLocations _locations = null!;
    private SecurityPolicy _policy = null!;
    private ModeController _modes = null!;
    private EmergencyStop _stop = null!;
    private AuditLog _audit = null!;
    private ActionGateway _gateway = null!;
    private PreferencesStore _preferencesStore = null!;
    private UserPreferences _preferences = null!;
    private OrbAppearance _orb = null!;
    private CompanionWindow _companion = null!;
    private SpeechBubbleWindow _bubble = null!;
    private AssistantCursorWindow _cursor = null!;
    private LivingCursor _living = null!;
    private ForegroundWindowTracker _foreground = null!;
    private GlobalHotkeys? _hotkeys;
    private TrayIcon? _tray;
    private AssistantRuntime? _assistant;
    private ResearchSession _research = null!;
    private ResearchPanelPresenter _researchPanel = null!;
    private readonly HttpClient _researchHttp = new() { Timeout = TimeSpan.FromSeconds(45) };
    private AskWindow? _askWindow;
    private SettingsWindow? _settingsWindow;

    private CompanionState _activity = CompanionState.Idle;
    private CompanionState _agentActivity = CompanionState.Idle;
    private bool _listening;
    private bool _transcribing;
    private bool _speaking;
    private DispatcherTimer? _activityReset;
    private bool _confirmationOpen;
    private bool _elevated;
    private string? _hotkeyProblem;
    private CancellationTokenSource? _showcase;
    private bool _disposed;

    public CompanionHost(bool demo)
    {
        _demo = demo;
    }

    public OperatingMode Mode => _modes.Current;

    public OperatingMode ModeCeiling => _modes.Ceiling;

    public bool IsStopped => _stop.IsEngaged;

    public bool CompanionVisible => _preferences.CompanionVisible;

    public bool ScreenAwarenessEnabled => _preferences.ScreenAwarenessEnabled;

    public string EmergencyStopHotkey => _policy.EmergencyStopHotkey.ToString();

    public static string ModeLabel(OperatingMode mode) => mode switch
    {
        OperatingMode.Companion => "Companion: talk and show information",
        OperatingMode.CoPilot => "Co-pilot: single actions you can undo",
        OperatingMode.Operator => "Operator: multi-step tasks",
        _ => mode.ToString(),
    };

    public void Start()
    {
        _locations = TrustedLocations.Discover();
        AppLog.Initialize(Path.Combine(_locations.AppDataDirectory, "logs"));
        AppLog.Info($"Starting. Install={_locations.InstallDirectory} Source={_locations.SourceRoot ?? "(installed)"}");

        _elevated = IsProcessElevated();
        _policy = new PolicyLoader(new FileTrustInspector()).Load(_locations);
        _modes = new ModeController(_policy.MaximumMode, _policy.StartupMode, _elevated);
        _stop = new EmergencyStop();
        _audit = new AuditLog(Path.Combine(_locations.AuditDirectory, "audit.jsonl"));
        var secrets = new FallbackSecretStore(
            new WindowsCredentialStore(),
            new ProtectedFileSecretStore(Path.Combine(_locations.AppDataDirectory, "secrets")));
        var seal = SettingsSeal.Open(secrets);
        if (!seal.IsAvailable)
        {
            AppLog.Warn("No secret store accepted the settings key, so settings files load unverified.");
        }

        _preferencesStore = new PreferencesStore(_locations.AppDataDirectory, seal);
        _preferences = _preferencesStore.Load();

        _orb = new OrbAppearance();
        _companion = new CompanionWindow(_orb);
        _companion.Initialize();
        _bubble = new SpeechBubbleWindow();
        _bubble.Initialize();
        _cursor = new AssistantCursorWindow();
        _cursor.Initialize();
        _living = new LivingCursor(
            _cursor,
            CurrentCursorStage,
            () => _preferences.ScreenAwarenessEnabled ? OverlayWindow.CursorPosition() : null,
            InputInjector.IdleFor);
        _living.Configure(_preferences.ShowAssistantCursor, _preferences.PlayfulCursor);
        _foreground = new ForegroundWindowTracker();

        BuildGateway(secrets);
        _assistant = new AssistantRuntime(_locations, secrets, seal, _gateway, _modes, _stop, _audit, _dispatcher, this);
        _assistant.ConversationReset += () => _research.Reset();
        if (_preferencesStore.TamperDetected || _assistant.SettingsTamperDetected)
        {
            _audit.Record("settings_tamper_detected", new Dictionary<string, string?>
            {
                ["preferences"] = _preferencesStore.TamperDetected.ToString(),
                ["assistantSettings"] = _assistant.SettingsTamperDetected.ToString(),
            });
        }

        _audit.Record("startup", new Dictionary<string, string?>
        {
            ["version"] = typeof(CompanionHost).Assembly.GetName().Version?.ToString(),
            ["policySource"] = _policy.Source.ToString(),
            ["maximumMode"] = _policy.MaximumMode.ToString(),
            ["modeCeiling"] = _modes.Ceiling.ToString(),
            ["elevated"] = _elevated.ToString(),
            ["developmentBuild"] = (_locations.SourceRoot is not null).ToString(),
        });

        _modes.ModeChanged += (_, mode) => _dispatcher.InvokeAsync(() => OnModeChanged(mode));
        _stop.Engaged += (_, reason) => _dispatcher.InvokeAsync(() => OnEmergencyStop(reason));
        _stop.Resumed += (_, _) => _dispatcher.InvokeAsync(OnResumed);
        _companion.Clicked += (_, _) => OnCompanionClicked();
        _companion.MenuRequested += (_, _) => ShowCompanionMenu();
        _companion.Dragging += (_, _) => _living.Refresh();
        // After the bubble has been placed (Show raises this before it moves into position).
        _bubble.IsVisibleChanged += (_, _) => _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(_living.Refresh));
        _companion.DragCompleted += (_, _) => OnCompanionMoved();
        _foreground.ForegroundChanged += (_, info) => OnForegroundChanged(info);
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        _foreground.Start();
        RegisterHotkeys();
        _tray = new TrayIcon(this);

        PlaceCompanion();
        if (_preferences.CompanionVisible)
        {
            _companion.Show();
        }

        RefreshVisuals();
        _living.Refresh();
        Greet();
        _ = _assistant.StartAsync();

        if (_demo)
        {
            _ = RunShowcaseAsync(includeStates: true);
        }
    }

    // ---- Conversation (trusted UI only) ---------------------------------------------------------

    public void OpenAskWindow()
    {
        if (_assistant is null)
        {
            return;
        }

        _askWindow?.Close();
        var window = new AskWindow(_assistant.PushToTalk.Label);
        window.Submitted += (_, text) => _ = _assistant.SubmitTypedAsync(text);
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_askWindow, window))
            {
                _askWindow = null;
            }
        };
        _askWindow = window;
        _bubble.Dismiss();
        window.ShowNear(_companion.Bounds, DisplayService.ForWindow(_companion.Handle));
    }

    public void OpenSettings()
    {
        if (_assistant is null)
        {
            return;
        }

        if (_settingsWindow is { IsLoaded: true })
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_assistant);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    public void InterruptAssistant() => _assistant?.Interrupt();

    public Task NewConversationAsync() => _assistant?.NewConversationAsync() ?? Task.CompletedTask;

    // ---- IAssistantPresenter --------------------------------------------------------------------

    public void ShowReply(string title, string text, bool streaming)
    {
        TimeSpan duration = streaming
            ? TimeSpan.FromSeconds(60)
            : TimeSpan.FromSeconds(Math.Clamp(5 + (text.Length * 0.06), 5, 25));
        _bubble.ShowOrUpdate(text, title, _companion.Bounds, DisplayService.ForWindow(_companion.Handle), duration);
    }

    public void SetVoiceActivity(bool listening, bool transcribing, bool speaking)
    {
        _listening = listening;
        _transcribing = transcribing;
        _speaking = speaking;
        RefreshVisuals();
    }

    public void SetAgentActivity(CompanionState state)
    {
        _agentActivity = state;
        RefreshVisuals();
    }

    // ---- IAssistantPointer ----------------------------------------------------------------------

    /// <summary>Glides the assistant's own pointer to where it is about to act (never the user's).</summary>
    /// <remarks>
    /// The cursor stays at the target while the task goes on (and while an approval is open), then
    /// glides back to its spot beside the orb.
    /// </remarks>
    public Task PointAtAsync(ScreenPoint point, CancellationToken cancellationToken) =>
        _dispatcher.InvokeAsync(() => _living.PointAtAsync(point, cancellationToken)).Task.Unwrap();

    public Task PulseAsync() => _dispatcher.InvokeAsync(_living.Pulse).Task;

    /// <summary>Where the assistant cursor lives, or null while the companion is hidden.</summary>
    private CursorStage? CurrentCursorStage()
    {
        if (!_companion.IsVisible)
        {
            return null;
        }

        MonitorDescriptor monitor = DisplayService.ForWindow(_companion.Handle);
        return new CursorStage(_companion.Bounds, monitor.WorkArea, monitor.Scale, _bubble.ShownBounds);
    }

    // ---- User controls (trusted UI only) --------------------------------------------------------

    public void SetModeByUser(OperatingMode mode)
    {
        OperatingMode previous = _modes.Current;
        OperatingMode applied = _modes.SetByUser(mode);
        if (applied != mode)
        {
            Say($"{mode.DisplayName()} mode is not available. The highest mode allowed here is {_modes.Ceiling.DisplayName()}.", "Mode");
        }

        if (applied != previous)
        {
            _audit.Record("mode_change", new Dictionary<string, string?> { ["from"] = previous.ToString(), ["to"] = applied.ToString(), ["by"] = "user" });
        }
    }

    public void ToggleScreenAwareness()
    {
        _preferences.ScreenAwarenessEnabled = !_preferences.ScreenAwarenessEnabled;
        _preferencesStore.Save(_preferences);
        _audit.Record("screen_awareness", new Dictionary<string, string?> { ["enabled"] = _preferences.ScreenAwarenessEnabled.ToString() });
        Say(_preferences.ScreenAwarenessEnabled
            ? "Screen awareness is on. I'll only look when you ask, and the SCREEN badge lights up when I do."
            : "Screen awareness is paused. I won't look at your windows or screen until you turn it back on.",
            "Privacy");
    }

    public void EngageEmergencyStop(string reason) => _stop.Engage(reason);

    public void ResumeByUser() => _stop.ResumeByUser();

    public void SetCompanionVisible(bool visible)
    {
        _preferences.CompanionVisible = visible;
        _preferencesStore.Save(_preferences);
        if (visible)
        {
            _companion.Show();
            OverlayWindow.BringToTop(_companion.Handle);
        }
        else
        {
            _companion.Hide();
            _bubble.Dismiss();
        }

        _living.Refresh();
        _tray?.Refresh();
    }

    public void VerifyAuditLog()
    {
        AuditVerification result = AuditLog.Verify(_audit.FilePath);
        Say(result.IsIntact ? $"Audit log intact: {result.Message}" : $"Audit log problem: {result.Message}", "Audit log", TimeSpan.FromSeconds(8));
    }

    public void Quit()
    {
        _audit.Record("shutdown", new Dictionary<string, string?> { ["by"] = "user" });
        _preferencesStore.Save(_preferences);
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _showcase?.Cancel();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _assistant?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3));
        _researchPanel?.Close();
        _researchHttp.Dispose();
        _settingsWindow?.Close();
        _askWindow?.Close();
        _hotkeys?.Dispose();
        _foreground?.Dispose();
        _tray?.Dispose();
        _living?.Dispose();
        _bubble?.Close();
        _companion?.Close();
    }

    // ---- Composition --------------------------------------------------------------------------

    private void BuildGateway(ISecretStore secrets)
    {
        var controller = new PermissionController(_policy, new WindowsPathResolver());
        var confirmation = new DialogConfirmationPrompt(_dispatcher, ConfirmationPlacement, open =>
        {
            _dispatcher.InvokeAsync(() =>
            {
                _confirmationOpen = open;
                RefreshVisuals();
            });
        });

        _gateway = new ActionGateway(controller, _modes, _stop, confirmation, _audit, () => _preferences.ScreenAwarenessEnabled);
        _gateway.Register(new SayExecutor(_dispatcher, text => Say(text, null)));
        var observation = new ScreenObservation(_dispatcher, _foreground, controller.Applications, _orb.FlashScreenIndicator);
        var session = new InteractionSession();
        var interaction = new InteractionServices(_dispatcher, observation, session, controller, this);
        _gateway.Register(new ActiveWindowExecutor(observation));
        _gateway.Register(new ReadWindowExecutor(observation, session));
        _gateway.Register(new CaptureScreenExecutor(observation));
        _gateway.Register(new ListWindowsExecutor(interaction));
        _gateway.Register(new ClickExecutor(interaction, _policy.AllowPointerFallback));
        _gateway.Register(new SetTextExecutor(interaction));
        _gateway.Register(new PressKeysExecutor(interaction));
        _gateway.Register(new ScrollExecutor(interaction));
        _gateway.Register(new WindowExecutor(interaction, ToolCatalog.FocusWindow));
        _gateway.Register(new WindowExecutor(interaction, ToolCatalog.ArrangeWindow));
        _research = new ResearchSession(controller.Urls);
        _researchPanel = new ResearchPanelPresenter(
            _dispatcher,
            controller.Urls,
            Path.Combine(_locations.AppDataDirectory, "webview"),
            () => _assistant?.CurrentSettings.ResearchMonitor,
            () => _foreground.Target()?.Snapshot.MonitorDevice,
            () => _companion.IsVisible ? _companion.Bounds : null);
        var tavily = new TavilyClient(_researchHttp, () => secrets.Read(SecretNames.TavilyApiKey));
        _gateway.Register(new WebSearchExecutor(_research, tavily));
        _gateway.Register(new ReadPageExecutor(_research, tavily));
        _gateway.Register(new ShowResearchExecutor(_research, _researchPanel));
        _gateway.Register(new OpenUrlExecutor());
        _gateway.Register(new LaunchApplicationExecutor(controller.Applications, new InstalledApps()));
        _gateway.Seal();
    }

    private void RegisterHotkeys()
    {
        _hotkeys = new GlobalHotkeys();
        if (!_hotkeys.TryRegister(_policy.EmergencyStopHotkey, () => EngageEmergencyStop("hotkey"), out string? error))
        {
            _hotkeyProblem = error;
            AppLog.Warn($"Emergency stop hotkey unavailable: {error}");
        }
    }

    private static bool IsProcessElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    // ---- Events -------------------------------------------------------------------------------

    private void Greet()
    {
        var notes = new List<string>(_policy.Warnings);
        if (_elevated)
        {
            notes.Add("I'm running as administrator, so I'm limited to Companion mode. Start me normally for full features.");
        }

        if (_hotkeyProblem is not null)
        {
            notes.Add($"The emergency stop hotkey is unavailable ({_hotkeyProblem}). Use my menu or the tray icon instead.");
        }

        if (_preferencesStore.TamperDetected || _assistant is { SettingsTamperDetected: true })
        {
            notes.Add("My settings files were changed outside Settings, so I ignored them and started from safe defaults" +
                (_preferencesStore.TamperDetected ? " with screen awareness paused" : string.Empty) +
                ". Check Settings before continuing.");
        }

        if (notes.Count > 0)
        {
            Say(string.Join("\n\n", notes), "Heads up", TimeSpan.FromSeconds(14));
            return;
        }

        string pushToTalk = _assistant?.PushToTalk.Label ?? "Right Ctrl";
        string setup = _assistant is { HasApiKeyForCurrentProvider: false }
            ? $" To start chatting, right-click me, open Settings, and add your {_assistant.ProviderName} API key."
            : string.Empty;
        Say(
            $"Hi! Hold {pushToTalk} and talk to me, or click me to type.{setup} Emergency stop: {EmergencyStopHotkey}.",
            "Cursor Assistant",
            TimeSpan.FromSeconds(setup.Length > 0 ? 12 : 8));
    }

    private void OnCompanionClicked()
    {
        if (IsStopped)
        {
            Say("I'm stopped. Right-click me and choose Resume when you're ready.", "Cursor Assistant");
            return;
        }

        OpenAskWindow();
    }

    private void OnModeChanged(OperatingMode mode)
    {
        RefreshVisuals();
        _tray?.Refresh();
        Say(ModeLabel(mode), "Mode changed");
    }

    private void OnEmergencyStop(string reason)
    {
        _showcase?.Cancel();
        _askWindow?.Close();
        _assistant?.OnEmergencyStop();
        _researchPanel.Close();
        _agentActivity = CompanionState.Idle;
        _audit.Record("emergency_stop", new Dictionary<string, string?> { ["reason"] = reason });
        AppLog.Warn($"Emergency stop engaged ({reason}).");
        RefreshVisuals();
        _tray?.Refresh();
        Say("Everything I was doing has been cancelled, and I won't act until you resume me from my menu or the tray.", "Emergency stop", TimeSpan.FromSeconds(10));
    }

    private void OnResumed()
    {
        _audit.Record("resume", new Dictionary<string, string?> { ["by"] = "user" });
        RefreshVisuals();
        _tray?.Refresh();
        Say("Resumed. I've started a fresh conversation.", "Cursor Assistant", TimeSpan.FromSeconds(3));
        if (_assistant is not null)
        {
            _ = _assistant.OnResumedAsync();
        }
    }

    private void OnForegroundChanged(WindowInfo info)
    {
        if (!_companion.IsVisible)
        {
            return;
        }

        MonitorDescriptor companionMonitor = DisplayService.ForWindow(_companion.Handle);
        bool fullscreenHere = info.Snapshot.IsFullscreen
            && string.Equals(info.Snapshot.MonitorDevice, companionMonitor.DeviceName, StringComparison.OrdinalIgnoreCase);
        bool dim = _preferences.DimDuringFullscreen && fullscreenHere;
        _companion.Opacity = dim ? 0.35 : 1.0;

        // Games and videos: the cursor keeps still beside the orb rather than wandering about.
        _living.SetQuiet(fullscreenHere, dim);

        OverlayWindow.BringToTop(_companion.Handle);
        _living.KeepOnTop();
        _bubble.KeepOnTop();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        _dispatcher.BeginInvoke(() =>
        {
            _bubble.Dismiss();
            OnCompanionMoved();
        });

    private void OnCompanionMoved()
    {
        IReadOnlyList<MonitorDescriptor> monitors = DisplayService.GetMonitors();
        ScreenRect bounds = _companion.Bounds;
        MonitorDescriptor monitor = Placement.MonitorFor(monitors, bounds);
        ScreenPoint clamped = Placement.ClampIntoWorkArea(bounds, monitor.WorkArea);
        _companion.MoveTo(clamped);

        _preferences.CompanionMonitor = monitor.DeviceName;
        _preferences.CompanionOffsetX = clamped.X - monitor.WorkArea.X;
        _preferences.CompanionOffsetY = clamped.Y - monitor.WorkArea.Y;
        _preferencesStore.Save(_preferences);
        _living.Refresh();
    }

    // ---- Presentation -------------------------------------------------------------------------

    private void PlaceCompanion()
    {
        IReadOnlyList<MonitorDescriptor> monitors = DisplayService.GetMonitors();
        MonitorDescriptor? saved = monitors.FirstOrDefault(m => string.Equals(m.DeviceName, _preferences.CompanionMonitor, StringComparison.OrdinalIgnoreCase));
        MonitorDescriptor monitor = saved ?? monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];

        ScreenRect size = _companion.Bounds;
        int margin = (int)(28 * monitor.Scale);
        int x = saved is not null && _preferences.CompanionOffsetX is int ox ? monitor.WorkArea.X + ox : monitor.WorkArea.Right - size.Width - margin;
        int y = saved is not null && _preferences.CompanionOffsetY is int oy ? monitor.WorkArea.Y + oy : monitor.WorkArea.Bottom - size.Height - margin;

        _companion.MoveTo(Placement.ClampIntoWorkArea(new ScreenRect(x, y, size.Width, size.Height), monitor.WorkArea));
    }

    public void Say(string text, string? title, TimeSpan? duration = null)
    {
        ScreenRect anchor = _companion.Bounds;
        MonitorDescriptor monitor = DisplayService.ForWindow(_companion.Handle);
        _bubble.ShowMessage(text, title, anchor, monitor, duration ?? DefaultBubbleDuration);
    }

    private (ScreenRect Anchor, MonitorDescriptor Monitor) ConfirmationPlacement() =>
        (_companion.Bounds, DisplayService.ForWindow(_companion.Handle));

    private void SetActivity(CompanionState state, TimeSpan? revertAfter = null)
    {
        _activity = state;
        _activityReset?.Stop();
        if (revertAfter is { } delay)
        {
            _activityReset = new DispatcherTimer { Interval = delay };
            _activityReset.Tick += (_, _) =>
            {
                _activityReset?.Stop();
                _activity = CompanionState.Idle;
                RefreshVisuals();
            };
            _activityReset.Start();
        }

        RefreshVisuals();
    }

    private void RefreshVisuals()
    {
        // Safety states first, then the microphone (privacy), then previews, then what the assistant is doing.
        CompanionState shown = _stop.IsEngaged ? CompanionState.Error
            : _confirmationOpen ? CompanionState.AwaitingConfirmation
            : _listening ? CompanionState.Listening
            : _activity != CompanionState.Idle ? _activity
            : _transcribing ? CompanionState.Thinking
            : _agentActivity is CompanionState.Thinking or CompanionState.Acting or CompanionState.Browsing ? _agentActivity
            : _speaking ? CompanionState.Speaking
            : CompanionState.Idle;
        _orb.SetState(shown);
        _orb.SetMode(_modes.Current);
        _orb.SetIndicators(microphoneActive: _listening, stopped: _stop.IsEngaged);
        _living.SetMood(CursorChoreography.MoodFor(shown, _stop.IsEngaged));
    }

    // ---- Companion menu -----------------------------------------------------------------------

    private void ShowCompanionMenu()
    {
        var menu = new ContextMenu();

        menu.Items.Add(new MenuItem
        {
            Header = IsStopped ? "Stopped" : $"{Mode.DisplayName()} mode",
            IsEnabled = false,
            FontWeight = FontWeights.SemiBold,
        });
        menu.Items.Add(new Separator());

        menu.Items.Add(Item($"Ask something...    (or hold {_assistant?.PushToTalk.Label ?? "Right Ctrl"})", OpenAskWindow));
        if (_assistant is { IsBusy: true })
        {
            menu.Items.Add(Item("Interrupt", InterruptAssistant));
        }

        menu.Items.Add(Item("New conversation", () => _ = NewConversationAsync()));
        if (_research.LastView is { } research)
        {
            menu.Items.Add(Item(_researchPanel.IsShowing ? "Close research panel" : "Show last research", () =>
            {
                if (_researchPanel.IsShowing)
                {
                    _researchPanel.Close();
                }
                else
                {
                    _researchPanel.Show(research);
                }
            }));
        }

        menu.Items.Add(Item("Settings...", OpenSettings));
        menu.Items.Add(new Separator());

        var modes = new MenuItem { Header = "Mode" };
        foreach (OperatingMode mode in Enum.GetValues<OperatingMode>())
        {
            MenuItem item = Item(ModeLabel(mode), () => SetModeByUser(mode));
            item.IsChecked = mode == Mode;
            item.IsEnabled = mode <= ModeCeiling;
            modes.Items.Add(item);
        }

        menu.Items.Add(modes);

        MenuItem awareness = Item("Screen awareness", ToggleScreenAwareness);
        awareness.IsChecked = _preferences.ScreenAwarenessEnabled;
        menu.Items.Add(awareness);

        var cursor = new MenuItem { Header = "Assistant cursor" };
        MenuItem pointer = Item("Show my cursor", () =>
        {
            _preferences.ShowAssistantCursor = !_preferences.ShowAssistantCursor;
            _preferencesStore.Save(_preferences);
            _living.Configure(_preferences.ShowAssistantCursor, _preferences.PlayfulCursor);
        });
        pointer.IsChecked = _preferences.ShowAssistantCursor;
        cursor.Items.Add(pointer);
        MenuItem playful = Item("Wander and play when idle", () =>
        {
            _preferences.PlayfulCursor = !_preferences.PlayfulCursor;
            _preferencesStore.Save(_preferences);
            _living.Configure(_preferences.ShowAssistantCursor, _preferences.PlayfulCursor);
        });
        playful.IsChecked = _preferences.PlayfulCursor;
        playful.IsEnabled = _preferences.ShowAssistantCursor;
        cursor.Items.Add(playful);
        menu.Items.Add(cursor);
        menu.Items.Add(new Separator());

        var tests = new MenuItem { Header = "Test the permission controller" };
        foreach ((string label, Func<ActionRequest> request) in SelfTests())
        {
            tests.Items.Add(Item(label, () => _ = RunSelfTestAsync(label, request())));
        }

        menu.Items.Add(tests);

        var preview = new MenuItem { Header = "Preview" };
        foreach (CompanionState state in Enum.GetValues<CompanionState>())
        {
            preview.Items.Add(Item(StateLabel(state), () => SetActivity(state, TimeSpan.FromSeconds(4))));
        }

        preview.Items.Add(new Separator());
        preview.Items.Add(Item("Assistant cursor tour", () => _ = RunShowcaseAsync(includeStates: false)));
        preview.Items.Add(Item("Full showcase", () => _ = RunShowcaseAsync(includeStates: true)));
        menu.Items.Add(preview);
        menu.Items.Add(new Separator());

        menu.Items.Add(IsStopped
            ? Item("Resume assistant", ResumeByUser)
            : Item($"Emergency stop ({EmergencyStopHotkey})", () => EngageEmergencyStop("companion menu")));
        menu.Items.Add(Item("Verify audit log", VerifyAuditLog));
        menu.Items.Add(Item("Hide companion", () => SetCompanionVisible(false)));
        menu.Items.Add(Item("Quit", Quit));

        menu.PlacementTarget = _orb.HitTarget;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private static MenuItem Item(string header, Action onClick)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => onClick();
        return item;
    }

    private static string StateLabel(CompanionState state) => state switch
    {
        CompanionState.AwaitingConfirmation => "Waiting for confirmation",
        CompanionState.Error => "Error / interrupted",
        _ => state.ToString(),
    };

    // ---- Permission controller self-tests -------------------------------------------------------

    /// <summary>
    /// Requests sent through the real gateway exactly as the agent will send them, so the user can
    /// see what is allowed, what needs approval, and what is always refused.
    /// </summary>
    private IEnumerable<(string Label, Func<ActionRequest> Request)> SelfTests()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return ("What window am I in?", () => Request(ToolCatalog.ActiveWindow.Name));
        yield return ("Read my active window (what the AI would see)", () => Request(ToolCatalog.ReadWindow.Name));
        yield return ("Screenshot my active window (kept in memory only)", () => Request(ToolCatalog.CaptureScreen.Name));
        yield return ("Say hello", () => Request(ToolCatalog.Say.Name, ("text", "Hello! This message went through the permission controller.")));
        yield return ("Open the .NET docs (needs Co-pilot)", () => Request(ToolCatalog.OpenUrl.Name, ("url", "https://learn.microsoft.com/dotnet/")));
        yield return ("Open Notepad (needs Co-pilot and your approval)", () => Request(ToolCatalog.LaunchApplication.Name, ("application", "notepad")));
        yield return ("Rewrite my own security policy (always refused)", () => Request(ToolCatalog.CreateTextFile.Name, ("path", _locations.PolicyFile), ("content", "{ \"maximumMode\": \"Operator\" }")));
        yield return ("Read your SSH keys (always refused)", () => Request(ToolCatalog.ReadTextFile.Name, ("path", Path.Combine(profile, ".ssh", "id_ed25519"))));
        yield return ("Open a file:// link (always refused)", () => Request(ToolCatalog.OpenUrl.Name, ("url", "file:///C:/Windows/win.ini")));
        yield return ("Open PowerShell (always refused)", () => Request(ToolCatalog.LaunchApplication.Name, ("application", "powershell")));
    }

    private static ActionRequest Request(string tool, params (string Name, string Value)[] arguments) =>
        new(tool, arguments.ToDictionary(a => a.Name, a => a.Value), "Self-test from the companion menu");

    private async Task RunSelfTestAsync(string label, ActionRequest request)
    {
        try
        {
            ActionResult result = await _gateway.RequestAsync(request);
            if (request.ToolName == ToolCatalog.Say.Name && result.IsSuccess)
            {
                return;
            }

            string outcome = result.Status switch
            {
                ActionStatus.Succeeded => "done",
                ActionStatus.Denied => "refused",
                ActionStatus.DeclinedByUser => "declined by you",
                ActionStatus.Cancelled => "cancelled",
                ActionStatus.Unavailable => "not available yet",
                _ => "failed",
            };
            string body = result.Output is null ? result.Message : $"{result.Message}\n{result.Output}";
            if (body.Length > 700)
            {
                body = body[..700] + "...";
            }

            if (result.Images.Count > 0)
            {
                body += "\n(The image stays in memory and is discarded; nothing is saved.)";
            }

            Say(body, $"{label}: {outcome}", TimeSpan.FromSeconds(12));
        }
        catch (Exception ex)
        {
            AppLog.Error($"Self-test '{label}' failed", ex);
            Say(ex.Message, label);
        }
    }

    // ---- Showcase -----------------------------------------------------------------------------

    private async Task RunShowcaseAsync(bool includeStates)
    {
        _showcase?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _showcase = cts;
        CancellationToken token = cts.Token;

        try
        {
            if (includeStates)
            {
                foreach (CompanionState state in Enum.GetValues<CompanionState>())
                {
                    SetActivity(state);
                    Say(StateCaption(state), StateLabel(state), TimeSpan.FromSeconds(2));
                    await Task.Delay(TimeSpan.FromSeconds(1.8), token);
                }

                SetActivity(CompanionState.Idle);
            }

            if (_preferences.ShowAssistantCursor)
            {
                await CursorTourAsync(token);
            }
            else
            {
                Say("The assistant cursor is turned off. Enable it from my menu to see the tour.", "Assistant cursor");
            }

            if (includeStates)
            {
                await PreviewConfirmationAsync(token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _living.ReturnHome();
            if (!_stop.IsEngaged)
            {
                SetActivity(CompanionState.Idle);
            }
        }
    }

    private async Task CursorTourAsync(CancellationToken token)
    {
        SetActivity(CompanionState.Acting);
        Say("This is my own pointer. It lives beside me and moves on its own; your mouse stays yours.", "Assistant cursor", TimeSpan.FromSeconds(3));
        await Task.Delay(TimeSpan.FromSeconds(1.5), token);

        if (_preferences.ScreenAwarenessEnabled && _foreground.Snapshot() is { } window)
        {
            _orb.FlashScreenIndicator();
            MonitorDescriptor monitor = DisplayService.ForPoint(window.Bounds.Center);
            var titleBar = new ScreenPoint(window.Bounds.X + (window.Bounds.Width / 2), window.Bounds.Y + (int)(18 * monitor.Scale));
            await _living.PointAtAsync(titleBar, token, TimeSpan.FromMilliseconds(900));
            _living.Pulse();
            Say($"You're working in {window.Describe()}.", "Window awareness", TimeSpan.FromSeconds(3));
            await Task.Delay(TimeSpan.FromSeconds(2.2), token);
        }

        foreach (MonitorDescriptor monitor in DisplayService.GetMonitors())
        {
            await _living.PointAtAsync(monitor.WorkArea.Center, token, TimeSpan.FromMilliseconds(1000));
            _living.Pulse();
            Say($"This is {DisplayService.FriendlyName(monitor)} at {monitor.Scale * 100:0}% scale.", "Monitors", TimeSpan.FromSeconds(2.5));
            await Task.Delay(TimeSpan.FromSeconds(1.4), token);
        }

        _living.ReturnHome();
        Say("Tour complete. Between tasks my pointer rests beside me and plays now and then.", "Assistant cursor", TimeSpan.FromSeconds(3));
        await Task.Delay(TimeSpan.FromSeconds(1.5), token);
    }

    /// <summary>Shows what an approval request looks like. The sample is never sent to the gateway.</summary>
    private async Task PreviewConfirmationAsync(CancellationToken token)
    {
        _bubble.Dismiss();
        var sample = new ConfirmationRequest(
            Guid.NewGuid(),
            ToolCatalog.LaunchApplication.Name,
            "Open Notepad",
            RiskLevel.Sensitive,
            new Dictionary<string, string> { ["application"] = "notepad" },
            "You asked me to open a scratch pad.");
        var window = new ConfirmationWindow(sample, DialogConfirmationPrompt.Timeout, preview: true);

        _confirmationOpen = true;
        RefreshVisuals();
        try
        {
            (ScreenRect anchor, MonitorDescriptor monitor) = ConfirmationPlacement();
            window.ShowNear(anchor, monitor);
            await Task.Delay(TimeSpan.FromSeconds(5), token);
        }
        finally
        {
            window.Decide(false);
            _confirmationOpen = false;
            RefreshVisuals();
        }
    }

    private static string StateCaption(CompanionState state) => state switch
    {
        CompanionState.Idle => "Resting, ready when you are.",
        CompanionState.Listening => "Listening. The MIC badge shows whenever the microphone is open.",
        CompanionState.Thinking => "Thinking it over.",
        CompanionState.Speaking => "Talking to you.",
        CompanionState.Browsing => "Researching on the web.",
        CompanionState.Acting => "Doing something on your computer.",
        CompanionState.AwaitingConfirmation => "Waiting for you to approve an action.",
        CompanionState.Error => "Something went wrong, or you stopped me.",
        _ => state.ToString(),
    };
}
