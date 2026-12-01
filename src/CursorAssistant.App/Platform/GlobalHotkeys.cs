using System.Runtime.InteropServices;
using System.Windows.Interop;
using CursorAssistant.Core.Input;

namespace CursorAssistant.App.Platform;

/// <summary>System-wide hotkeys delivered to a message-only window owned by the broker.</summary>
internal sealed class GlobalHotkeys : IDisposable
{
    private readonly HwndSource _source;
    private readonly Dictionary<int, Action> _handlers = [];
    private int _nextId = 0x4341;

    public GlobalHotkeys()
    {
        var parameters = new HwndSourceParameters("CursorAssistant.Hotkeys")
        {
            ParentWindow = NativeMethods.HwndMessage,
            WindowStyle = 0,
            Width = 0,
            Height = 0,
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
    }

    public bool TryRegister(HotkeyGesture gesture, Action handler, out string? error)
    {
        int id = _nextId++;
        if (!NativeMethods.RegisterHotKey(_source.Handle, id, (uint)gesture.Modifiers | NativeMethods.ModNoRepeat, gesture.VirtualKey))
        {
            int code = Marshal.GetLastPInvokeError();
            error = code == 1409
                ? $"{gesture} is already used by another application"
                : $"{gesture} could not be registered (Win32 error {code})";
            return false;
        }

        _handlers[id] = handler;
        error = null;
        return true;
    }

    public void Dispose()
    {
        foreach (int id in _handlers.Keys)
        {
            NativeMethods.UnregisterHotKey(_source.Handle, id);
        }

        _handlers.Clear();
        _source.Dispose();
    }

    private nint WndProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == NativeMethods.WmHotkey && _handlers.TryGetValue((int)wParam, out Action? handler))
        {
            handled = true;
            handler();
        }

        return 0;
    }
}
