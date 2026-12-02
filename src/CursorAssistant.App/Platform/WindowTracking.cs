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
        string processName = GetProcessName(processId);

        // Store apps (Calculator, Settings, ...) live inside ApplicationFrameHost; policy decisions must
        // use the hosted app's own process.
        if (string.Equals(processName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            nint core = FindWindowEx(hwnd, 0, "Windows.UI.Core.CoreWindow", null);
            if (core != 0)
            {
                NativeMethods.GetWindowThreadProcessId(core, out uint hosted);
                if (hosted != 0)
                {
                    processId = hosted;
                    processName = GetProcessName(hosted);
                }
            }
        }

        var snapshot = new WindowSnapshot(
            isShell ? "Desktop" : GetTitle(hwnd),
            processName,
            bounds,
            monitor?.DeviceName ?? "unknown",
            fullscreen);

        return new WindowInfo(hwnd, processId, className, snapshot);
    }

    /// <summary>Visible, uncloaked, unowned top-level windows with titles, front to back. Excludes this process.</summary>
    public static IReadOnlyList<WindowInfo> ListTopLevel()
    {
        var handles = new List<nint>();
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(handles);
        try
        {
            EnumWindows(&Collect, System.Runtime.InteropServices.GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        var windows = new List<WindowInfo>();
        foreach (nint hwnd in handles)
        {
            if (GetWindow(hwnd, 4) != 0 || IsCloaked(hwnd) || NativeMethods.GetWindowTextLength(hwnd) == 0)
            {
                continue;
            }

            if (Describe(hwnd) is { } info && info.ProcessId != Environment.ProcessId && info.ClassName is not ("Progman" or "WorkerW" or "Shell_TrayWnd"))
            {
                windows.Add(info);
            }
        }

        return windows;
    }

    public static bool IsMaximized(nint hwnd) => IsZoomed(hwnd);

    /// <summary>Whether the window has a caption (title bar). Borderless fullscreen games do not.</summary>
    public static bool HasTitleBar(nint hwnd)
    {
        const int GwlStyle = -16;
        const long WsCaption = 0x00C00000;
        return (GetWindowLongPtr(hwnd, GwlStyle) & WsCaption) == WsCaption;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern long GetWindowLongPtr(nint hwnd, int index);

    private static bool IsCloaked(nint hwnd)
    {
        int cloaked = 0;
        return NativeMethods.DwmGetWindowAttribute(hwnd, 14, &cloaked, sizeof(int)) == 0 && cloaked != 0;
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static int Collect(nint hwnd, nint data)
    {
        if (System.Runtime.InteropServices.GCHandle.FromIntPtr(data).Target is List<nint> list && NativeMethods.IsWindowVisible(hwnd))
        {
            list.Add(hwnd);
        }

        return 1;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint childAfter, string? className, string? windowName);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint data);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetWindow(nint hwnd, uint command);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsZoomed(nint hwnd);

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
