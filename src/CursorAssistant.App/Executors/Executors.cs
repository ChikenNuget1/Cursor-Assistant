using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows.Threading;
using CursorAssistant.App.Platform;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Desktop;
using CursorAssistant.Security;
using CursorAssistant.Security.Applications;
using CursorAssistant.Security.Gateway;
using CursorAssistant.Security.Tools;
using CursorAssistant.Vision;

namespace CursorAssistant.App.Executors;

/// <summary>Shows text in the speech bubble.</summary>
internal sealed class SayExecutor(Dispatcher dispatcher, Action<string> show) : IToolExecutor
{
    public string ToolName => ToolCatalog.Say.Name;

    public async Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        await dispatcher.InvokeAsync(() => show(action.Argument("text")), DispatcherPriority.Normal, cancellationToken);
        return ActionResult.Success(action.RequestId, "The message was shown to the user.");
    }
}

/// <summary>Describes the window the user is working in. Lights the screen indicator each time.</summary>
internal sealed class ActiveWindowExecutor(ScreenObservation observation) : IToolExecutor
{
    public string ToolName => ToolCatalog.ActiveWindow.Name;

    public async Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        ObservationTarget target = await observation.ResolveTargetAsync(cancellationToken);
        if (target.Window is null)
        {
            return ScreenResults.Refused(action, target.Refusal!);
        }

        await observation.IndicateAsync();
        return ActionResult.Success(action.RequestId, "Looked at the active window.", target.Window.Snapshot.Describe());
    }
}

/// <summary>
/// Reads a window's text and controls through UI Automation, off the UI thread, and remembers the
/// window and its numbered elements so the ui tools act on that window, wherever the user goes next.
/// The window is the active one, or one from window.list, which is read where it is, without
/// bringing it to the front.
/// </summary>
internal sealed class ReadWindowExecutor(ScreenObservation observation, InteractionSession session) : IToolExecutor
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);

    public string ToolName => ToolCatalog.ReadWindow.Name;

    public async Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        ObservationTarget target;
        if (action.Arguments.TryGetValue("window", out string? id) && !string.IsNullOrWhiteSpace(id))
        {
            (WindowInfo? listed, string? problem) = session.ResolveWindow(id);
            if (listed is null)
            {
                return ActionResult.Failure(action.RequestId, problem!);
            }

            target = observation.Recheck(listed);
            if (target.Window is null && target.Denial != DenialKind.BlockedApplication)
            {
                return ActionResult.Failure(action.RequestId, target.Refusal!);
            }
        }
        else
        {
            target = await observation.ResolveTargetAsync(cancellationToken);
        }

        if (target.Window is null)
        {
            return ScreenResults.Refused(action, target.Refusal!);
        }

        await observation.IndicateAsync();
        WindowReading reading;
        try
        {
            reading = await Task.Run(() => WindowTextReader.Read(target.Window.Handle), cancellationToken).WaitAsync(Timeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            return ActionResult.Failure(action.RequestId, "The window didn't answer accessibility requests in time. Try screen.capture instead.");
        }

        if (!reading.HasContent)
        {
            string hint = NativeMethods.IsIconic(target.Window.Handle)
                ? " The window is minimized; restore it with window.arrange and read it again."
                : " Try screen.capture instead.";
            return ActionResult.Failure(action.RequestId, (reading.Problem ?? "Nothing readable was found.") + hint);
        }

        session.SetReading(target.Window, reading);
        string source = target.Window.Snapshot.Describe();
        return ActionResult.Success(
            action.RequestId,
            $"Read {reading.Lines.Count} items{(reading.VisibleText is null ? string.Empty : " and the visible document text")} from {source}.",
            WindowTextReader.Format(reading));
    }
}

/// <summary>Takes a screenshot of the active window or its monitor, with the assistant's own windows hidden.</summary>
internal sealed class CaptureScreenExecutor(ScreenObservation observation) : IToolExecutor
{
    public string ToolName => ToolCatalog.CaptureScreen.Name;

    public async Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        bool wholeScreen = action.Arguments.TryGetValue("area", out string? area) && area == "screen";
        ObservationTarget target = await observation.ResolveTargetAsync(cancellationToken);
        if (target.Window is null)
        {
            return ScreenResults.Refused(action, target.Refusal!);
        }

        WindowSnapshot window = target.Window.Snapshot;
        if (!wholeScreen && NativeMethods.IsIconic(target.Window.Handle))
        {
            return ActionResult.Failure(action.RequestId, "The active window is minimized, so there's nothing to see.");
        }

        MonitorDescriptor monitor = DisplayService.ForWindow(target.Window.Handle);
        ScreenRect region = wholeScreen ? monitor.Bounds : Clip(window.Bounds, monitor.Bounds);
        if (region.Width < 8 || region.Height < 8)
        {
            return ActionResult.Failure(action.RequestId, "The active window isn't visible on screen.");
        }

        await observation.IndicateAsync();
        (CapturedImage image, FrameAnalysis analysis) = await observation.CaptureAsync(region, cancellationToken);
        if (analysis.IsBlank)
        {
            return ActionResult.Failure(
                action.RequestId,
                "The screenshot came back blank. This window probably blocks screen capture (protected content or exclusive fullscreen). " +
                "Don't guess; ask the user to describe what they see.");
        }

        string what = wholeScreen ? $"the whole {MonitorNames.Friendly(monitor.DeviceName)}" : "the active window";
        return ActionResult.Success(action.RequestId, $"Captured {what} ({image.Width}x{image.Height}): {window.Describe()}.")
            with { Images = [image.ToAttachment()] };
    }

    private static ScreenRect Clip(ScreenRect window, ScreenRect monitor)
    {
        int left = Math.Max(window.X, monitor.X);
        int top = Math.Max(window.Y, monitor.Y);
        int right = Math.Min(window.Right, monitor.Right);
        int bottom = Math.Min(window.Bottom, monitor.Bottom);
        return right > left && bottom > top ? ScreenRect.FromEdges(left, top, right, bottom) : default;
    }
}

internal static class ScreenResults
{
    public static ActionResult Refused(ValidatedAction action, string reason) =>
        new(action.RequestId, ActionStatus.Denied, reason);
}

/// <summary>Hands an already-validated http(s) URL to the default browser.</summary>
internal sealed class OpenUrlExecutor : IToolExecutor
{
    public string ToolName => ToolCatalog.OpenUrl.Name;

    public Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string url = action.Argument("url");
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();

        // Windows accepted the request; whether the page loaded is up to the browser.
        return Task.FromResult(ActionResult.Success(action.RequestId, $"Asked Windows to open {url} in the default browser."));
    }
}

/// <summary>
/// Opens an application by name. An allowlisted name runs its policy command; any other name is
/// matched against the Start menu, and the match is checked for what it really runs before anything
/// else (asking, or Operator mode's auto-approval). The agent's text is only ever used to find the
/// entry: no paths or arguments.
/// </summary>
internal sealed class LaunchApplicationExecutor(ApplicationGuard guard, InstalledApps installed) : IToolExecutor, IActionPreviewer
{
    private static readonly TimeSpan PreparedLifetime = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<Guid, Prepared> _prepared = new();

    public string ToolName => ToolCatalog.LaunchApplication.Name;

    public async Task<ActionPreview> PreviewAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        foreach ((Guid id, Prepared old) in _prepared)
        {
            if (DateTime.UtcNow - old.At > PreparedLifetime)
            {
                _prepared.TryRemove(id, out _);
            }
        }

        string requested = action.Argument("application");
        ApplicationCheck check = guard.CheckLaunch(requested);
        if (!check.IsAllowed)
        {
            return ActionPreview.Refuse(check.Reason, DenialKind.BlockedApplication);
        }

        if (check.Command is not null)
        {
            _prepared[action.RequestId] = new Prepared(check, null, DateTime.UtcNow);
            return new ActionPreview($"Open {requested}", RiskLevel.Sensitive);
        }

        Func<InstalledApplication, bool> startable = a => guard.CheckInstalled(a).IsAllowed;
        ApplicationMatch match = InstalledApplicationMatcher.Find(await installed.GetAsync(refresh: false, cancellationToken), requested, startable);
        if (match.Application is null)
        {
            // It may have been installed since the list was read.
            match = InstalledApplicationMatcher.Find(await installed.GetAsync(refresh: true, cancellationToken), requested, startable);
        }

        if (match.Application is not { } app)
        {
            return ActionPreview.Refuse(match.Problem!);
        }

        check = guard.CheckInstalled(app);
        if (!check.IsAllowed)
        {
            return ActionPreview.Refuse(check.Reason, DenialKind.BlockedApplication);
        }

        _prepared[action.RequestId] = new Prepared(check, app, DateTime.UtcNow);
        return new ActionPreview($"Open {app.Name}", RiskLevel.Sensitive);
    }

    public Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_prepared.TryRemove(action.RequestId, out Prepared? prepared))
        {
            return Task.FromResult(ActionResult.Failure(action.RequestId, "This launch wasn't prepared. Ask again."));
        }

        // The approval may have taken a while: check the installed entry again right before starting it.
        ApplicationCheck check = prepared.App is { } app ? guard.CheckInstalled(app) : prepared.Check;
        if (!check.IsAllowed || check.Command is null)
        {
            return Task.FromResult(new ActionResult(action.RequestId, ActionStatus.Denied, check.Reason));
        }

        Process.Start(new ProcessStartInfo(check.Command) { UseShellExecute = true })?.Dispose();
        return Task.FromResult(ActionResult.Success(
            action.RequestId,
            $"Asked Windows to open {check.Name}. It can take a few seconds to appear; use window.list or screen.read_window to continue."));
    }

    private sealed record Prepared(ApplicationCheck Check, InstalledApplication? App, DateTime At);
}
