using System.Runtime.InteropServices;
using CursorAssistant.Core.Desktop;
using CursorAssistant.Core.Input;

namespace CursorAssistant.App.Platform;

/// <summary>
/// Low-level keyboard and mouse hooks that tell physical input from injected input. They are
/// installed only while something needs them (typing, approval dialogs) and removed afterwards.
/// The hooks observe only: they never block or alter input, and nothing is recorded but timestamps.
/// </summary>
internal static unsafe partial class InputWatch
{
    /// <summary>Marks input this app injects, so it is never mistaken for the user.</summary>
    public const nint InjectionMarker = 0x43415354;

    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const int WmQuit = 0x0012;
    private const int WmKeyDown = 0x0100;
    private const int WmSysKeyDown = 0x0104;
    private const int WmLButtonDown = 0x0201;
    private const int WmRButtonDown = 0x0204;
    private const int WmMouseWheel = 0x020A;
    private const uint LlkhfInjected = 0x10;
    private const uint LlmhfInjected = 0x01;

    private static readonly object Gate = new();
    private static int s_leases;
    private static Thread? s_thread;
    private static uint s_threadId;
    private static long s_lastPhysicalActivity;

    // Tick count of the latest button or key press, shifted left one bit; the low bit is set when
    // software produced it. One field, so the hook never takes a lock.
    private static long s_lastPress;

    /// <summary>Tick count of the user's last key press, click, or wheel turn (not mouse moves).</summary>
    public static long LastPhysicalActivity => Interlocked.Read(ref s_lastPhysicalActivity);

    /// <summary>The most recent mouse button or key press and whether software produced it.</summary>
    public static (long Ticks, bool Injected) LastPress
    {
        get
        {
            long value = Interlocked.Read(ref s_lastPress);
            return (value >> 1, (value & 1) != 0);
        }
    }

    public static bool IsActive
    {
        get
        {
            lock (Gate)
            {
                return s_leases > 0;
            }
        }
    }

    public static IDisposable Acquire()
    {
        lock (Gate)
        {
            if (s_leases++ == 0)
            {
                using var ready = new ManualResetEventSlim();
                s_thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "CursorAssistant input watch" };
                s_thread.Start();
                ready.Wait(TimeSpan.FromSeconds(2));
            }
        }

        return new Lease();
    }

    private static void Release()
    {
        Thread? thread = null;
        lock (Gate)
        {
            if (--s_leases == 0)
            {
                PostThreadMessage(s_threadId, WmQuit, 0, 0);
                thread = s_thread;
                s_thread = null;
            }
        }

        thread?.Join(TimeSpan.FromSeconds(2));
    }

    private static void Run(ManualResetEventSlim ready)
    {
        s_threadId = GetCurrentThreadId();
        nint module = GetModuleHandle(null);
        nint keyboard = SetWindowsHookEx(WhKeyboardLl, &KeyboardProc, module, 0);
        nint mouse = SetWindowsHookEx(WhMouseLl, &MouseProc, module, 0);
        ready.Set();

        Msg message;
        while (GetMessage(&message, 0, 0, 0) > 0)
        {
        }

        if (keyboard != 0)
        {
            UnhookWindowsHookEx(keyboard);
        }

        if (mouse != 0)
        {
            UnhookWindowsHookEx(mouse);
        }
    }

    [UnmanagedCallersOnly]
    private static nint KeyboardProc(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var info = (KbdLlHookStruct*)lParam;
            bool injected = (info->Flags & LlkhfInjected) != 0;
            if ((int)wParam is WmKeyDown or WmSysKeyDown)
            {
                RecordPress(injected);
            }

            if (!injected)
            {
                Interlocked.Exchange(ref s_lastPhysicalActivity, Environment.TickCount64);
            }
        }

        return CallNextHookEx(0, code, wParam, lParam);
    }

    [UnmanagedCallersOnly]
    private static nint MouseProc(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var info = (MsLlHookStruct*)lParam;
            bool injected = (info->Flags & LlmhfInjected) != 0;
            int message = (int)wParam;
            if (!injected && message is WmLButtonDown or WmRButtonDown or WmMouseWheel)
            {
                Interlocked.Exchange(ref s_lastPhysicalActivity, Environment.TickCount64);
            }

            if (message is WmLButtonDown or WmRButtonDown)
            {
                RecordPress(injected);
            }
        }

        return CallNextHookEx(0, code, wParam, lParam);
    }

    private static void RecordPress(bool injected) =>
        Interlocked.Exchange(ref s_lastPress, (Environment.TickCount64 << 1) | (injected ? 1L : 0L));

    private sealed class Lease : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Release();
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint VkCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsLlHookStruct
    {
        public POINT Point;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Hwnd;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public POINT Point;
        public uint Private;
    }

    [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static partial nint SetWindowsHookEx(int hook, delegate* unmanaged<int, nint, nint, nint> proc, nint module, uint threadId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "GetMessageW")]
    private static partial int GetMessage(Msg* message, nint hwnd, uint min, uint max);

    [LibraryImport("user32.dll", EntryPoint = "PostThreadMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessage(uint threadId, int message, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandle(string? name);
}

/// <summary>
/// Borrows the real pointer or keyboard, only when accessibility cannot do the job and only after the
/// user has been idle. The pointer is put back where it was, and typing stops the moment the user
/// presses a key or clicks. Everything injected is marked so the input watch never mistakes it for
/// the user.
/// </summary>
internal static partial class InputInjector
{
    public static readonly TimeSpan RequiredIdle = TimeSpan.FromMilliseconds(900);

    /// <summary>Waits until the user has not pressed a key or clicked for a moment. False if they keep going.</summary>
    public static async Task<bool> WaitForIdleAsync(TimeSpan maxWait, CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + maxWait;
        while (true)
        {
            if (IdleFor() >= RequiredIdle)
            {
                return true;
            }

            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            await Task.Delay(150, cancellationToken);
        }
    }
}

internal static unsafe partial class InputInjector
{

    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseMove = 0x0001;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseVirtualDesk = 0x4000;
    private const uint MouseAbsolute = 0x8000;
    private const uint KeyExtended = 0x0001;
    private const uint KeyUp = 0x0002;
    private const uint KeyUnicode = 0x0004;

    private static readonly HashSet<uint> ExtendedKeys = [0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E];

    public static void Click(ScreenPoint point)
    {
        NativeMethods.GetCursorPos(out POINT original);
        int left = GetSystemMetrics(76);
        int top = GetSystemMetrics(77);
        int width = Math.Max(2, GetSystemMetrics(78));
        int height = Math.Max(2, GetSystemMetrics(79));
        int x = (int)Math.Round((point.X - left) * 65535.0 / (width - 1));
        int y = (int)Math.Round((point.Y - top) * 65535.0 / (height - 1));

        Input* inputs = stackalloc Input[3];
        inputs[0] = MouseInput(x, y, MouseMove | MouseAbsolute | MouseVirtualDesk);
        inputs[1] = MouseInput(x, y, MouseLeftDown | MouseAbsolute | MouseVirtualDesk);
        inputs[2] = MouseInput(x, y, MouseLeftUp | MouseAbsolute | MouseVirtualDesk);
        SendInput(3, inputs, sizeof(Input));
        Thread.Sleep(40);
        SetCursorPos(original.X, original.Y);
    }

    /// <summary>
    /// Types text into the focused control. Stops as soon as the user types or clicks, or the target
    /// window loses the keyboard (<paramref name="stillOnTarget"/>). Returns how many characters were typed.
    /// </summary>
    public static int Type(string text, long startedAfterActivity, Func<bool> stillOnTarget, CancellationToken cancellationToken)
    {
        int typed = 0;
        Input* pair = stackalloc Input[2];
        foreach (char c in text)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (InputWatch.LastPhysicalActivity > startedAfterActivity || !stillOnTarget())
            {
                break;
            }

            if (c == '\n')
            {
                pair[0] = KeyInput(0x0D, 0, 0);
                pair[1] = KeyInput(0x0D, 0, KeyUp);
            }
            else if (c == '\r')
            {
                typed++;
                continue;
            }
            else
            {
                pair[0] = KeyInput(0, c, KeyUnicode);
                pair[1] = KeyInput(0, c, KeyUnicode | KeyUp);
            }

            SendInput(2, pair, sizeof(Input));
            typed++;
            Thread.Sleep(6);
        }

        return typed;
    }

    /// <summary>
    /// Holds Alt down while <paramref name="action"/> runs. Windows lets a program take the foreground
    /// while Alt is down (that is how Alt+Tab works); the key down and key up land in different
    /// windows, so neither sees an Alt press of its own.
    /// </summary>
    public static T WithAltHeld<T>(Func<T> action)
    {
        Input* key = stackalloc Input[1];
        key[0] = KeyInput(0x12, 0, 0);
        SendInput(1, key, sizeof(Input));
        try
        {
            return action();
        }
        finally
        {
            key[0] = KeyInput(0x12, 0, KeyUp);
            SendInput(1, key, sizeof(Input));
        }
    }

    /// <summary>Presses a shortcut such as Ctrl+S (modifiers down, key, modifiers up in reverse).</summary>
    public static void Press(HotkeyGesture gesture)
    {
        var keys = new List<uint>();
        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Control))
        {
            keys.Add(0x11);
        }

        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            keys.Add(0x10);
        }

        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            keys.Add(0x12);
        }

        Input* inputs = stackalloc Input[(keys.Count * 2) + 2];
        int n = 0;
        foreach (uint key in keys)
        {
            inputs[n++] = KeyInput((ushort)key, 0, 0);
        }

        uint flags = ExtendedKeys.Contains(gesture.VirtualKey) ? KeyExtended : 0;
        inputs[n++] = KeyInput((ushort)gesture.VirtualKey, 0, flags);
        inputs[n++] = KeyInput((ushort)gesture.VirtualKey, 0, flags | KeyUp);
        for (int i = keys.Count - 1; i >= 0; i--)
        {
            inputs[n++] = KeyInput((ushort)keys[i], 0, KeyUp);
        }

        SendInput((uint)n, inputs, sizeof(Input));
    }

    /// <summary>How long since the last keyboard or mouse input, from anyone.</summary>
    internal static TimeSpan IdleFor()
    {
        var info = new LastInputInfo { Size = (uint)sizeof(LastInputInfo) };
        if (!GetLastInputInfo(ref info))
        {
            return TimeSpan.Zero;
        }

        uint now = (uint)Environment.TickCount;
        return TimeSpan.FromMilliseconds(unchecked(now - info.Time));
    }

    private static Input MouseInput(int x, int y, uint flags) => new()
    {
        Type = InputMouse,
        Union = new InputUnion { Mouse = new MouseInputData { X = x, Y = y, Flags = flags, ExtraInfo = InputWatch.InjectionMarker } },
    };

    private static Input KeyInput(ushort virtualKey, ushort scan, uint flags) => new()
    {
        Type = InputKeyboard,
        Union = new InputUnion { Keyboard = new KeyboardInputData { VirtualKey = virtualKey, Scan = scan, Flags = flags, ExtraInfo = InputWatch.InjectionMarker } },
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MouseInputData Mouse;

        [FieldOffset(0)]
        public KeyboardInputData Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInputData
    {
        public int X;
        public int Y;
        public uint Data;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInputData
    {
        public ushort VirtualKey;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial uint SendInput(uint count, Input* inputs, int size);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCursorPos(int x, int y);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInputInfo info);
}

/// <summary>Which top-level window has the keyboard, and which one is visible at a point on screen.</summary>
internal static partial class WindowFocus
{
    private const uint RootAncestor = 2;

    /// <summary>The top-level window that has the keyboard, or 0.</summary>
    public static nint Foreground()
    {
        nint foreground = NativeMethods.GetForegroundWindow();
        if (foreground == 0)
        {
            return 0;
        }

        nint root = GetAncestor(foreground, RootAncestor);
        return root == 0 ? foreground : root;
    }

    /// <summary>Whether keys sent now would go to this top-level window.</summary>
    public static bool IsInFront(nint window) => window != 0 && Foreground() == window;

    /// <summary>Whether a click at this point would land on this top-level window, rather than on something covering it.</summary>
    public static bool IsVisibleAt(nint window, ScreenPoint point) =>
        window != 0 && GetAncestor(WindowFromPoint(new POINT { X = point.X, Y = point.Y }), RootAncestor) == window;

    [LibraryImport("user32.dll")]
    private static partial nint WindowFromPoint(POINT point);

    [LibraryImport("user32.dll")]
    private static partial nint GetAncestor(nint hwnd, uint flags);
}

/// <summary>Brings a window to the front, working within Windows' foreground rules. Call on the UI thread.</summary>
internal static partial class WindowActivator
{
    private const int SwRestore = 9;

    public static bool Activate(nint hwnd)
    {
        if (NativeMethods.IsIconic(hwnd))
        {
            ShowWindow(hwnd, SwRestore);
        }

        nint foreground = NativeMethods.GetForegroundWindow();
        if (foreground == hwnd)
        {
            return true;
        }

        uint foregroundThread = NativeMethods.GetWindowThreadProcessId(foreground, out _);
        uint ourThread = GetCurrentThreadId();
        bool attached = foregroundThread != 0 && foregroundThread != ourThread && AttachThreadInput(ourThread, foregroundThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(ourThread, foregroundThread, false);
            }
        }

        return SpinWait.SpinUntil(() => NativeMethods.GetForegroundWindow() == hwnd, TimeSpan.FromMilliseconds(400));
    }

    /// <summary>
    /// Gives the foreground back to the window the user was in after an app took it while the
    /// assistant worked. Windows often refuses an ordinary hand-over right after an app activates
    /// itself, so this falls back to holding Alt for the moment of the switch. Call on the UI thread,
    /// and only for the user's own window.
    /// </summary>
    public static bool GiveBack(nint hwnd)
    {
        if (Activate(hwnd))
        {
            return true;
        }

        InputInjector.WithAltHeld(() => SetForegroundWindow(hwnd));
        return SpinWait.SpinUntil(() => NativeMethods.GetForegroundWindow() == hwnd, TimeSpan.FromMilliseconds(400));
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hwnd, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BringWindowToTop(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachThreadInput(uint attach, uint attachTo, [MarshalAs(UnmanagedType.Bool)] bool doAttach);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();
}
