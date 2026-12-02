using System.Diagnostics;
using System.Windows.Threading;
using CursorAssistant.App.Platform;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Desktop;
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
/// Reads the active window's text and controls through UI Automation, off the UI thread, and
/// remembers the numbered elements so the ui tools can act on them.
/// </summary>
internal sealed class ReadWindowExecutor(ScreenObservation observation, InteractionSession session) : IToolExecutor
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);

    public string ToolName => ToolCatalog.ReadWindow.Name;

    public async Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        ObservationTarget target = await observation.ResolveTargetAsync(cancellationToken);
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
            return ActionResult.Failure(action.RequestId, (reading.Problem ?? "Nothing readable was found.") + " Try screen.capture instead.");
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

/// <summary>Starts an allowlisted application by its policy-defined command. No arguments are ever passed.</summary>
internal sealed class LaunchApplicationExecutor(IReadOnlyDictionary<string, string> allowed) : IToolExecutor
{
    public string ToolName => ToolCatalog.LaunchApplication.Name;

    public Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string name = action.Argument("application");
        if (!allowed.TryGetValue(name, out string? command))
        {
            return Task.FromResult(ActionResult.Failure(action.RequestId, $"'{name}' is no longer on the allowlist."));
        }

        Process.Start(new ProcessStartInfo(command) { UseShellExecute = true })?.Dispose();
        return Task.FromResult(ActionResult.Success(action.RequestId, $"Started {name}."));
    }
}
