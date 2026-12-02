using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Threading;
using CursorAssistant.App.Platform;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Desktop;
using CursorAssistant.Core.Input;
using CursorAssistant.Security;
using CursorAssistant.Security.Applications;
using CursorAssistant.Security.Gateway;
using CursorAssistant.Security.Interaction;
using CursorAssistant.Security.Tools;
using CursorAssistant.Vision;

namespace CursorAssistant.App.Executors;

/// <summary>The assistant's on-screen pointer, used to show where it is about to act.</summary>
internal interface IAssistantPointer
{
    Task PointAtAsync(ScreenPoint point, CancellationToken cancellationToken);

    Task PulseAsync();
}

internal sealed record InteractionServices(
    Dispatcher Dispatcher,
    ScreenObservation Observation,
    InteractionSession Session,
    PermissionController Controller,
    IAssistantPointer Pointer);

/// <summary>
/// Shared flow for tools that operate the active window: resolve the live target during the preview
/// (so the approval dialog names the real control and the risk reflects it), point at it, and check
/// again just before acting.
/// </summary>
internal abstract class WindowActionExecutor : IToolExecutor, IActionPreviewer
{
    private static readonly TimeSpan UiaTimeout = TimeSpan.FromSeconds(5);
    private readonly ConcurrentDictionary<Guid, Prepared> _prepared = new();

    protected WindowActionExecutor(InteractionServices services)
    {
        Services = services;
    }

    public abstract string ToolName { get; }

    protected InteractionServices Services { get; }

    /// <summary>Whether the target application must be on the interaction allowlist.</summary>
    protected virtual bool RequiresInteractiveApplication => true;

    protected virtual bool RequiresElement => true;

    public async Task<ActionPreview> PreviewAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        ObservationTarget target = await Services.Observation.ResolveTargetAsync(cancellationToken);
        if (target.Window is null)
        {
            return ActionPreview.Refuse(target.Refusal!, DenialKind.BlockedApplication);
        }

        WindowSnapshot window = target.Window.Snapshot;
        if (RequiresInteractiveApplication)
        {
            ApplicationCheck check = Services.Controller.Applications.CheckInteraction(window.ProcessName);
            if (!check.IsAllowed)
            {
                return ActionPreview.Refuse(check.Reason, DenialKind.BlockedApplication);
            }

            // Games run fullscreen without a title bar; the assistant never sends them input. (A
            // maximized window with an auto-hidden taskbar also covers the screen but keeps its title bar.)
            if (window.IsFullscreen && !WindowInspector.HasTitleBar(target.Window.Handle))
            {
                return ActionPreview.Refuse(
                    $"{window.ProcessName} is fullscreen, probably a game or a video. I don't operate fullscreen apps.",
                    DenialKind.BlockedApplication);
            }

            TextCheck place = InteractionSafety.CheckWindowTitle(window.Title, Services.Controller.Paths);
            if (!place.IsAllowed)
            {
                return ActionPreview.Refuse(place.Reason, place.Denial);
            }
        }

        UiElementRef? element = null;
        if (RequiresElement || action.Arguments.ContainsKey("element"))
        {
            (element, string? problem) = Services.Session.ResolveElement(action.Arguments.GetValueOrDefault("element"), target.Window);
            if (element is null)
            {
                return ActionPreview.Refuse(problem!);
            }

            string? stale = await Task.Run(() => UiActions.CheckStillValid(element), cancellationToken);
            if (stale is not null)
            {
                return ActionPreview.Refuse(stale);
            }
        }

        var prepared = new Prepared(target.Window, element, DateTime.UtcNow);
        ActionPreview preview = await DescribeAsync(action, prepared, cancellationToken);
        if (preview.Refusal is null && preview.Risk == RiskLevel.Destructive)
        {
            preview = await NameSelectionAsync(preview, prepared, cancellationToken);
        }

        if (preview.Refusal is null && RequiresInteractiveApplication
            && (Services.Controller.Applications.MustAlwaysAsk(window.ProcessName) || InteractionSafety.IsCodeEditorWindow(window.Title)))
        {
            // Apps that can run commands ask even when Operator mode skips approvals elsewhere.
            preview = preview with { AlwaysAsk = true };
        }

        if (preview.Refusal is null)
        {
            // Previews the user declined are never executed; drop them once they are old.
            foreach ((Guid id, Prepared old) in _prepared)
            {
                if (DateTime.UtcNow - old.At > TimeSpan.FromMinutes(5))
                {
                    _prepared.TryRemove(id, out _);
                }
            }

            _prepared[action.RequestId] = prepared;
            if (element is not null && element.Bounds.Width > 0)
            {
                await Services.Pointer.PointAtAsync(element.Bounds.Center, cancellationToken);
            }
        }

        return preview;
    }

    public async Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        if (!_prepared.TryRemove(action.RequestId, out Prepared? prepared))
        {
            return ActionResult.Failure(action.RequestId, "The action was not prepared. Try again.");
        }

        ObservationTarget now = await Services.Observation.ResolveTargetAsync(cancellationToken);
        if (now.Window is null || now.Window.Handle != prepared.Window.Handle)
        {
            return ActionResult.Failure(action.RequestId, "The active window changed before I could act. Nothing was done.");
        }

        if (prepared.Element is not null)
        {
            string? stale = await Task.Run(() => UiActions.CheckStillValid(prepared.Element), cancellationToken);
            if (stale is not null)
            {
                return ActionResult.Failure(action.RequestId, stale + " Nothing was done.");
            }

            await Services.Pointer.PulseAsync();
        }

        return await ActAsync(action, prepared, cancellationToken);
    }

    protected abstract Task<ActionPreview> DescribeAsync(ValidatedAction action, Prepared prepared, CancellationToken cancellationToken);

    protected abstract Task<ActionResult> ActAsync(ValidatedAction action, Prepared prepared, CancellationToken cancellationToken);

    /// <summary>Runs a UI Automation call off the UI thread with a timeout (some apps block until a dialog closes).</summary>
    protected static async Task<UiActionResult?> RunUiaAsync(Func<UiActionResult> call, CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(call, cancellationToken).WaitAsync(UiaTimeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <summary>Brings the target to the front after the user has been idle. Returns a failure message, or null.</summary>
    protected async Task<string?> TakeOverAsync(Prepared prepared, CancellationToken cancellationToken)
    {
        if (!await InputInjector.WaitForIdleAsync(TimeSpan.FromSeconds(4), cancellationToken))
        {
            return "You were using the keyboard or mouse, so I didn't take over. Ask me again when you're ready.";
        }

        bool active = await Services.Dispatcher.InvokeAsync(() => WindowActivator.Activate(prepared.Window.Handle), DispatcherPriority.Send, cancellationToken);
        return active ? null : "Windows wouldn't let me bring that window to the front. Click it once, then ask again.";
    }

    protected static string Describe(Prepared prepared)
    {
        string title = prepared.Window.Snapshot.Title;
        title = title.Length <= 60 ? title : title[..60] + "...";
        return title.Length == 0 ? prepared.Window.Snapshot.ProcessName : $"{prepared.Window.Snapshot.ProcessName} (\"{title}\")";
    }

    /// <summary>
    /// A destructive action usually acts on whatever is selected (a file in Explorer, say). Name it in
    /// the dialog, and refuse if it is one of the assistant's own files or a protected folder.
    /// </summary>
    private async Task<ActionPreview> NameSelectionAsync(ActionPreview preview, Prepared prepared, CancellationToken cancellationToken)
    {
        string? selected = await Task.Run(() => UiActions.FocusedItemName(prepared.Window.ProcessId), cancellationToken);
        if (string.IsNullOrWhiteSpace(selected) || selected == prepared.Element?.Name)
        {
            return preview;
        }

        if (InteractionSafety.IsProtectedName(selected, Services.Controller.Paths))
        {
            return ActionPreview.Refuse($"The selected item, '{selected}', is one of the assistant's own files or a protected folder.", DenialKind.SelfProtection);
        }

        string shown = selected.Length <= 80 ? selected : selected[..80] + "...";
        return preview with { Summary = $"{preview.Summary} (selected: '{shown}')" };
    }

    internal sealed record Prepared(WindowInfo Window, UiElementRef? Element, DateTime At);
}

internal sealed partial class ClickExecutor(InteractionServices services, bool allowPointerFallback) : WindowActionExecutor(services)
{
    public override string ToolName => ToolCatalog.Click.Name;

    protected override Task<ActionPreview> DescribeAsync(ValidatedAction action, Prepared prepared, CancellationToken cancellationToken)
    {
        UiElementRef element = prepared.Element!;
        bool needsPointer = (element.Capabilities & (UiCapabilities.Invoke | UiCapabilities.Toggle | UiCapabilities.Select | UiCapabilities.ExpandCollapse)) == 0;
        if (needsPointer && !allowPointerFallback)
        {
            return Task.FromResult(ActionPreview.Refuse($"{element.Describe()} can only be clicked with the mouse, and borrowing the mouse is turned off."));
        }

        string how = needsPointer ? " (borrows your mouse for a moment)" : string.Empty;
        return Task.FromResult(new ActionPreview($"Click {element.Describe()} in {Describe(prepared)}{how}", InteractionSafety.ClickRisk(element.Name)));
    }

    protected override async Task<ActionResult> ActAsync(ValidatedAction action, Prepared prepared, CancellationToken cancellationToken)
    {
        UiElementRef element = prepared.Element!;
        UiActionResult? result = await RunUiaAsync(() => UiActions.Click(element), cancellationToken);
        if (result is null)
        {
            return ActionResult.Success(action.RequestId, $"Pressed {element.Describe()}; {Describe(prepared)} is still busy, probably showing a dialog. Read the window to see.");
        }

        if (result.Done)
        {
            return ActionResult.Success(action.RequestId, result.Detail);
        }

        if (result.Method != UiActionMethod.NeedsPointer)
        {
            return ActionResult.Failure(action.RequestId, result.Detail);
        }

        if (!allowPointerFallback)
        {
            return ActionResult.Failure(action.RequestId, $"{element.Describe()} can only be clicked with the mouse, and borrowing the mouse is turned off.");
        }

        ScreenPoint? point = await Task.Run(() => UiActions.ClickPoint(element), cancellationToken);
        if (point is null)
        {
            return ActionResult.Failure(action.RequestId, $"{element.Describe()} has no visible place to click.");
        }

        string? problem = await TakeOverAsync(prepared, cancellationToken);
        if (problem is not null)
        {
            return ActionResult.Failure(action.RequestId, problem);
        }

        // The click must land on the intended window, never on something covering it (including this app).
        nint hit = GetAncestor(WindowFromPoint(new POINT { X = point.Value.X, Y = point.Value.Y }), 2);
        if (hit != prepared.Window.Handle)
        {
            return ActionResult.Failure(action.RequestId, "Something is covering that spot, so I didn't click.");
        }

        await Task.Run(() => InputInjector.Click(point.Value), cancellationToken);
        return ActionResult.Success(action.RequestId, $"Clicked {element.Describe()} with the mouse and put your pointer back.");
    }

    [LibraryImport("user32.dll")]
    private static partial nint WindowFromPoint(POINT point);

    [LibraryImport("user32.dll")]
    private static partial nint GetAncestor(nint hwnd, uint flags);
}

internal sealed class SetTextExecutor(InteractionServices services) : WindowActionExecutor(services)
{
    public override string ToolName => ToolCatalog.SetText.Name;

    protected override async Task<ActionPreview> DescribeAsync(ValidatedAction action, Prepared prepared, CancellationToken cancellationToken)
    {
        UiElementRef element = prepared.Element!;
        string text = action.Argument("text");
        if (element.IsPassword)
        {
            return ActionPreview.Refuse("I never type into password fields. Please type it yourself.");
        }

        TextCheck check = InteractionSafety.CheckTypedText(text, Services.Controller.Paths);
        if (!check.IsAllowed)
        {
            return ActionPreview.Refuse(check.Reason, check.Denial);
        }

        // Replacing a document that already has content loses work: always ask.
        bool replacesDocument = element.Kind == "document" && await Task.Run(() => UiTextProbe.HasText(element), cancellationToken);
        RiskLevel risk = replacesDocument ? RiskLevel.Destructive : RiskLevel.Sensitive;
        string preview = text.Length > 140 ? text[..140] + "..." : text;
        string verb = replacesDocument ? "Replace everything in" : "Type into";
        return new ActionPreview($"{verb} {element.Describe()} in {Describe(prepared)}: \"{preview}\"", risk);
    }

    protected override async Task<ActionResult> ActAsync(ValidatedAction action, Prepared prepared, CancellationToken cancellationToken)
    {
        UiElementRef element = prepared.Element!;
        string text = action.Argument("text");
        UiActionResult? result = await RunUiaAsync(() => UiActions.SetText(element, text), cancellationToken);
        if (result is { Done: true })
        {
            return ActionResult.Success(action.RequestId, result.Detail);
        }

        if (result is not null && result.Method != UiActionMethod.NeedsKeyboard)
        {
            return ActionResult.Failure(action.RequestId, result.Detail);
        }

        // Keyboard fallback: only after the user is idle, and it stops the moment they type or click.
        string? problem = await TakeOverAsync(prepared, cancellationToken);
        if (problem is not null)
        {
            return ActionResult.Failure(action.RequestId, problem);
        }

        using IDisposable watch = InputWatch.Acquire();
        if (!await Task.Run(() => UiActions.TryFocus(element), cancellationToken))
        {
            // Select-all and typing anywhere else could replace the wrong text.
            return ActionResult.Failure(action.RequestId, $"I couldn't put the cursor in {element.Describe()}, so I didn't type anything.");
        }

        long baseline = InputWatch.LastPhysicalActivity;
        int typed = await Task.Run(
            () =>
            {
                HotkeyGesture.TryParse("Ctrl+A", out HotkeyGesture selectAll);
                InputInjector.Press(selectAll);
                Thread.Sleep(40);
                return InputInjector.Type(text, baseline, cancellationToken);
            },
            cancellationToken);

        if (typed < text.Length)
        {
            return ActionResult.Failure(action.RequestId, $"I stopped typing because you used the keyboard or mouse; {typed} of {text.Length} characters were typed.");
        }

        bool confirmed = await Task.Run(() => UiTextProbe.Contains(element, text), cancellationToken);
        return ActionResult.Success(
            action.RequestId,
            confirmed
                ? $"Typed the text into {element.Describe()} and checked it."
                : $"Typed the text into {element.Describe()}; I couldn't read it back to check.");
    }
}

internal sealed class PressKeysExecutor(InteractionServices services) : WindowActionExecutor(services)
{
    public override string ToolName => ToolCatalog.PressKeys.Name;

    protected override bool RequiresElement => false;

    protected override Task<ActionPreview> DescribeAsync(ValidatedAction action, Prepared prepared, CancellationToken cancellationToken) =>
        Task.FromResult(new ActionPreview($"Press {action.Argument("keys")} in {Describe(prepared)}", InteractionSafety.KeyRisk(action.Argument("keys"))));

    protected override async Task<ActionResult> ActAsync(ValidatedAction action, Prepared prepared, CancellationToken cancellationToken)
    {
        string keys = action.Argument("keys");
        if (!HotkeyGesture.TryParse(keys, out HotkeyGesture gesture))
        {
            return ActionResult.Failure(action.RequestId, $"'{keys}' is not a key I can press.");
        }

        string? problem = await TakeOverAsync(prepared, cancellationToken);
        if (problem is not null)
        {
            return ActionResult.Failure(action.RequestId, problem);
        }

        await Task.Run(() => InputInjector.Press(gesture), cancellationToken);
        return ActionResult.Success(action.RequestId, $"Pressed {keys} in {Describe(prepared)}.");
    }
}

internal sealed class ScrollExecutor(InteractionServices services) : WindowActionExecutor(services)
{
    public override string ToolName => ToolCatalog.Scroll.Name;

    // Scrolling changes nothing, so it works in any window the assistant may look at.
    protected override bool RequiresInteractiveApplication => false;

    protected override bool RequiresElement => false;

    protected override Task<ActionPreview> DescribeAsync(ValidatedAction action, Prepared prepared, CancellationToken cancellationToken) =>
        Task.FromResult(new ActionPreview($"Scroll {action.Argument("direction")} in {Describe(prepared)}", RiskLevel.Reversible));

    protected override async Task<ActionResult> ActAsync(ValidatedAction action, Prepared prepared, CancellationToken cancellationToken)
    {
        string direction = action.Argument("direction");
        UiActionResult? result = await RunUiaAsync(
            () =>
            {
                AutomationElement scope = prepared.Element?.Element ?? AutomationElement.FromHandle(prepared.Window.Handle);
                return UiActions.Scroll(scope, direction);
            },
            cancellationToken);

        return result switch
        {
            null => ActionResult.Failure(action.RequestId, "The window didn't respond in time."),
            { Done: true } => ActionResult.Success(action.RequestId, result.Detail),
            _ => ActionResult.Failure(action.RequestId, result.Detail),
        };
    }
}

internal sealed class ListWindowsExecutor(InteractionServices services) : IToolExecutor
{
    public string ToolName => ToolCatalog.ListWindows.Name;

    public async Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        IReadOnlyList<WindowInfo> windows = await Task.Run(WindowInspector.ListTopLevel, cancellationToken);
        var visible = windows.Where(w => !services.Controller.Applications.IsPrivate(w.Snapshot.ProcessName)).Take(40).ToList();
        services.Session.SetWindows(visible);
        await services.Observation.IndicateAsync();

        var text = new StringBuilder();
        for (int i = 0; i < visible.Count; i++)
        {
            WindowInfo w = visible[i];
            string state = NativeMethods.IsIconic(w.Handle) ? "minimized" : WindowInspector.IsMaximized(w.Handle) ? "maximized" : "normal";
            text.Append(i + 1).Append(". ").Append(w.Snapshot.Describe()).Append(", ").AppendLine(state);
        }

        int hidden = windows.Count - visible.Count;
        if (hidden > 0)
        {
            text.AppendLine($"({hidden} private window(s) not listed.)");
        }

        string monitors = string.Join(", ", DisplayService.GetMonitors().Select(m => DisplayService.FriendlyName(m)));
        text.Append("Monitors: ").AppendLine(monitors);
        return ActionResult.Success(action.RequestId, $"Listed {visible.Count} windows.", text.ToString());
    }
}

internal sealed partial class WindowExecutor(InteractionServices services, ToolDescriptor tool) : IToolExecutor, IActionPreviewer
{
    private const int SwMinimize = 6;
    private const int SwMaximize = 3;
    private const int SwRestore = 9;

    public string ToolName => tool.Name;

    public Task<ActionPreview> PreviewAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        (WindowInfo? window, string? problem) = services.Session.ResolveWindow(action.Argument("window"));
        if (window is null)
        {
            return Task.FromResult(ActionPreview.Refuse(problem!));
        }

        if (services.Controller.Applications.IsPrivate(window.Snapshot.ProcessName))
        {
            return Task.FromResult(ActionPreview.Refuse("That window is private.", DenialKind.BlockedApplication));
        }

        string verb = tool == ToolCatalog.FocusWindow
            ? "Bring to the front"
            : action.Argument("action").Replace('_', ' ');
        return Task.FromResult(new ActionPreview($"{verb}: {window.Snapshot.Describe()}", RiskLevel.Reversible));
    }

    public async Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        (WindowInfo? window, string? problem) = services.Session.ResolveWindow(action.Argument("window"));
        if (window is null)
        {
            return ActionResult.Failure(action.RequestId, problem!);
        }

        nint hwnd = window.Handle;
        if (tool == ToolCatalog.FocusWindow)
        {
            bool ok = await services.Dispatcher.InvokeAsync(() => WindowActivator.Activate(hwnd), DispatcherPriority.Send, cancellationToken);
            return ok
                ? ActionResult.Success(action.RequestId, $"Brought {window.Snapshot.Describe()} to the front.")
                : ActionResult.Failure(action.RequestId, "Windows wouldn't let me bring that window to the front.");
        }

        string verb = action.Argument("action");
        switch (verb)
        {
            case "minimize":
                ShowWindow(hwnd, SwMinimize);
                return Verify(action, NativeMethods.IsIconic(hwnd), "Minimized", window);
            case "maximize":
                ShowWindow(hwnd, SwMaximize);
                return Verify(action, WindowInspector.IsMaximized(hwnd), "Maximized", window);
            case "restore":
                ShowWindow(hwnd, SwRestore);
                return Verify(action, !NativeMethods.IsIconic(hwnd) && !WindowInspector.IsMaximized(hwnd), "Restored", window);
            default:
                return MoveToMonitor(action, window);
        }
    }

    private static ActionResult MoveToMonitor(ValidatedAction action, WindowInfo window)
    {
        IReadOnlyList<MonitorDescriptor> monitors = DisplayService.GetMonitors();
        string wanted = action.Arguments.GetValueOrDefault("monitor") ?? string.Empty;
        MonitorDescriptor? target = monitors.FirstOrDefault(m => MonitorNames.Friendly(m.DeviceName) == $"display {wanted}")
            ?? (int.TryParse(wanted, out int index) && index >= 1 && index <= monitors.Count ? monitors[index - 1] : null);
        if (target is null)
        {
            return ActionResult.Failure(action.RequestId, $"There is no monitor {wanted}. Monitors: {string.Join(", ", monitors.Select(DisplayService.FriendlyName))}.");
        }

        nint hwnd = window.Handle;
        bool wasMaximized = WindowInspector.IsMaximized(hwnd);
        if (wasMaximized || NativeMethods.IsIconic(hwnd))
        {
            ShowWindow(hwnd, SwRestore);
        }

        MonitorDescriptor source = DisplayService.ForWindow(hwnd);
        ScreenRect bounds = OverlayWindow.GetBounds(hwnd);
        int width = Math.Min(bounds.Width, target.WorkArea.Width);
        int height = Math.Min(bounds.Height, target.WorkArea.Height);
        int x = target.WorkArea.X + (int)((bounds.X - source.WorkArea.X) / (double)Math.Max(1, source.WorkArea.Width) * target.WorkArea.Width);
        int y = target.WorkArea.Y + (int)((bounds.Y - source.WorkArea.Y) / (double)Math.Max(1, source.WorkArea.Height) * target.WorkArea.Height);
        ScreenPoint p = Placement.ClampIntoWorkArea(new ScreenRect(x, y, width, height), target.WorkArea);
        SetWindowPos(hwnd, 0, p.X, p.Y, width, height, 0x0004 | 0x0010);
        if (wasMaximized)
        {
            ShowWindow(hwnd, SwMaximize);
        }

        bool moved = DisplayService.ForWindow(hwnd).DeviceName == target.DeviceName;
        return Verify(action, moved, $"Moved to {DisplayService.FriendlyName(target)}", window);
    }

    private static ActionResult Verify(ValidatedAction action, bool ok, string what, WindowInfo window) =>
        ok
            ? ActionResult.Success(action.RequestId, $"{what}: {window.Snapshot.Describe()}.")
            : ActionResult.Failure(action.RequestId, $"That didn't take effect on {window.Snapshot.Describe()} (it may be running as administrator).");

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hwnd, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
}

/// <summary>Reads back what an element contains, to confirm typing and to spot documents with content.</summary>
internal static class UiTextProbe
{
    public static bool HasText(UiElementRef element) => Read(element)?.Trim().Length > 0;

    public static bool Contains(UiElementRef element, string text)
    {
        string? current = Read(element);
        return current is not null && Normalize(current).Contains(Normalize(text), StringComparison.Ordinal);
    }

    private static string? Read(UiElementRef element)
    {
        try
        {
            if (element.Element.TryGetCurrentPattern(ValuePattern.Pattern, out object value))
            {
                return ((ValuePattern)value).Current.Value;
            }

            if (element.Element.TryGetCurrentPattern(TextPattern.Pattern, out object text))
            {
                return ((TextPattern)text).DocumentRange.GetText(20_000);
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException)
        {
        }

        return null;
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();
}
