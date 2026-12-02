using System.Drawing;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using CursorAssistant.App.Platform;
using CursorAssistant.Core.Desktop;
using CursorAssistant.Security.Applications;
using CursorAssistant.Vision;

namespace CursorAssistant.App.Executors;

/// <summary>What an observation tool may look at, or why it may not.</summary>
internal sealed record ObservationTarget(WindowInfo? Window, string? Refusal);

/// <summary>
/// Shared rules for every tool that looks at the screen: it targets the window the user is working
/// in (never the assistant's own), refuses private applications, lights the SCREEN badge every time,
/// and hides the assistant's own windows from screenshots. Nothing captured is written to disk.
/// </summary>
internal sealed class ScreenObservation
{
    private static readonly TimeSpan CompositionDelay = TimeSpan.FromMilliseconds(80);

    private readonly Dispatcher _dispatcher;
    private readonly ForegroundWindowTracker _foreground;
    private readonly ApplicationGuard _applications;
    private readonly Action _indicate;

    public ScreenObservation(Dispatcher dispatcher, ForegroundWindowTracker foreground, ApplicationGuard applications, Action indicate)
    {
        _dispatcher = dispatcher;
        _foreground = foreground;
        _applications = applications;
        _indicate = indicate;
    }

    /// <summary>Resolves the target window on the UI thread and applies the privacy rules.</summary>
    public async Task<ObservationTarget> ResolveTargetAsync(CancellationToken cancellationToken)
    {
        WindowInfo? window = await _dispatcher.InvokeAsync(_foreground.Target, DispatcherPriority.Normal, cancellationToken);
        if (window is null)
        {
            return new ObservationTarget(null, "There's no active window to look at.");
        }

        if (_applications.IsPrivate(window.Snapshot.ProcessName))
        {
            return new ObservationTarget(null, $"The active window belongs to {window.Snapshot.ProcessName}, which is private: I never look at it. Ask the user to describe what they need.");
        }

        return new ObservationTarget(window, null);
    }

    public Task IndicateAsync() => _dispatcher.InvokeAsync(_indicate).Task;

    /// <summary>
    /// Captures a screen region with the assistant's own windows (companion, bubble, cursor, dialogs)
    /// excluded, then restores them. Returns the encoded image and its pixel analysis.
    /// </summary>
    public async Task<(CapturedImage Image, FrameAnalysis Analysis)> CaptureAsync(ScreenRect region, CancellationToken cancellationToken)
    {
        List<nint> hidden = await _dispatcher.InvokeAsync(ExcludeOwnWindows, DispatcherPriority.Send, CancellationToken.None);
        try
        {
            // Give the compositor a frame to drop our windows before reading the screen.
            await Task.Delay(CompositionDelay, cancellationToken);
            return await Task.Run(
                () =>
                {
                    using Bitmap bitmap = ScreenCapture.Capture(region);
                    FrameAnalysis analysis = ScreenImages.Analyze(bitmap);
                    return (ScreenImages.Encode(bitmap), analysis);
                },
                cancellationToken);
        }
        finally
        {
            await _dispatcher.InvokeAsync(() => Restore(hidden), DispatcherPriority.Send, CancellationToken.None);
        }
    }

    private static List<nint> ExcludeOwnWindows()
    {
        var hidden = new List<nint>();
        foreach (Window window in Application.Current.Windows)
        {
            nint hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != 0 && window.IsVisible && NativeMethods.SetWindowDisplayAffinity(hwnd, NativeMethods.WdaExcludeFromCapture))
            {
                hidden.Add(hwnd);
            }
        }

        return hidden;
    }

    private static void Restore(List<nint> hidden)
    {
        foreach (nint hwnd in hidden)
        {
            NativeMethods.SetWindowDisplayAffinity(hwnd, NativeMethods.WdaNone);
        }
    }
}
