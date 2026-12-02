using System.IO;
using CursorAssistant.App.Diagnostics;
using CursorAssistant.Core.Desktop;

namespace CursorAssistant.App.Platform;

/// <summary>A top-level window plus the handles only the broker keeps.</summary>
internal sealed record WindowInfo(nint Handle, uint ProcessId, string ClassName, WindowSnapshot Snapshot);

/// <summary>Reads window metadata without touching the target process beyond a limited query.</summary>
internal static unsafe class WindowInspector
{
    public static WindowInfo? Describe(nint hwnd)
    {
        if (hwnd == 0 || !NativeMethods.IsWindowVisible(hwnd))
        {
            return null;
        }

        NativeMethods.GetWindowThreadProcessId(hwnd, out uint processId);
        string className = GetClassName(hwnd);
        ScreenRect bounds = GetBounds(hwnd);
        MonitorDescriptor? monitor = DisplayService.Describe(NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MonitorDefaultToNearest));
        bool isShell = className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
        bool fullscreen = !isShell && monitor is not null && bounds.Covers(monitor.Bounds);

        var snapshot = new WindowSnapshot(
            isShell ? "Desktop" : GetTitle(hwnd),
            GetProcessName(processId),
            bounds,
            monitor?.DeviceName ?? "unknown",
            fullscreen);

        return new WindowInfo(hwnd, processId, className, snapshot);
    }

    private static string GetTitle(nint hwnd)
    {
        int length = Math.Min(NativeMethods.GetWindowTextLength(hwnd), 512);
        if (length <= 0)
        {
            return string.Empty;
        }

        char* buffer = stackalloc char[length + 1];
        int copied = NativeMethods.GetWindowText(hwnd, buffer, length + 1);
        return new string(buffer, 0, copied);
    }

    private static string GetClassName(nint hwnd)
    {
        char* buffer = stackalloc char[256];
        int copied = NativeMethods.GetClassName(hwnd, buffer, 256);
        return new string(buffer, 0, copied);
    }

    private static ScreenRect GetBounds(nint hwnd)
    {
        RECT rect = default;
        if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DwmwaExtendedFrameBounds, &rect, (uint)sizeof(RECT)) != 0)
        {
            NativeMethods.GetWindowRect(hwnd, out rect);
        }

        return DisplayService.ToRect(rect);
    }

    private static string GetProcessName(uint processId)
    {
        // Limited query rights only: no memory access, nothing an anti-cheat system would object to.
        nint process = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, processId);
        if (process == 0)
        {
            return "unknown";
        }

        try
        {
            char* buffer = stackalloc char[1024];
            uint size = 1024;
            return NativeMethods.QueryFullProcessImageName(process, 0, buffer, ref size)
                ? Path.GetFileNameWithoutExtension(new string(buffer, 0, (int)size))
                : "unknown";
        }
        finally
        {
            NativeMethods.CloseHandle(process);
        }
    }
}

/// <summary>
/// Follows the foreground window with an out-of-context WinEvent hook: no code is injected into
/// other processes, so it is safe alongside anti-cheat software. The broker's own windows are
/// ignored, so <see cref="Current"/> is always the window the user was last working in.
/// </summary>
internal sealed unsafe class ForegroundWindowTracker : IDisposable
{
    private static ForegroundWindowTracker? s_instance;
    private nint _hook;

    public event EventHandler<WindowInfo>? ForegroundChanged;

    public WindowInfo? Current { get; private set; }

    public void Start()
    {
        s_instance = this;
        _hook = NativeMethods.SetWinEventHook(
            NativeMethods.EventSystemForeground,
            NativeMethods.EventSystemForeground,
            0,
            &OnWinEvent,
            0,
            0,
            NativeMethods.WinEventOutOfContext | NativeMethods.WinEventSkipOwnProcess);

        if (_hook == 0)
        {
            AppLog.Warn("Foreground window tracking is unavailable (SetWinEventHook failed).");
        }

        Update(NativeMethods.GetForegroundWindow());
    }

    /// <summary>A fresh description of the window the user is working in, or null if none is known.</summary>
    public WindowSnapshot? Snapshot() => Target()?.Snapshot;

    /// <summary>
    /// The window the user is working in, freshly described. If the broker's own UI is in front (for
    /// example its menu), this is the last window the user used before it. Never one of our windows.
    /// </summary>
    public WindowInfo? Target()
    {
        WindowInfo? info = WindowInspector.Describe(NativeMethods.GetForegroundWindow());
        if (info is null || info.ProcessId == Environment.ProcessId)
        {
            info = Current is null ? null : WindowInspector.Describe(Current.Handle);
        }

        return info is null || info.ProcessId == Environment.ProcessId ? null : info;
    }

    public void Dispose()
    {
        if (_hook != 0)
        {
            NativeMethods.UnhookWinEvent(_hook);
            _hook = 0;
        }

        if (ReferenceEquals(s_instance, this))
        {
            s_instance = null;
        }
    }

    private void Update(nint hwnd)
    {
        WindowInfo? info = WindowInspector.Describe(hwnd);
        if (info is null || info.ProcessId == Environment.ProcessId)
        {
            return;
        }

        Current = info;
        ForegroundChanged?.Invoke(this, info);
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static void OnWinEvent(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            s_instance?.Update(hwnd);
        }
        catch (Exception ex)
        {
            AppLog.Error("Foreground tracking failed", ex);
        }
    }
}
