using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace CursorAssistant.App.Platform;

/// <summary>A key that can be held to talk.</summary>
/// <param name="RequiresExtended">True for right-hand Ctrl/Alt and navigation keys, which Windows marks with the E0 prefix.</param>
public sealed record PushToTalkKey(string Name, string Label, ushort VirtualKey, bool RequiresExtended)
{
    public static readonly IReadOnlyList<PushToTalkKey> Choices =
    [
        new("RightCtrl", "Right Ctrl", 0x11, true),
        new("RightAlt", "Right Alt", 0x12, true),
        new("Insert", "Insert", 0x2D, true),
        new("Pause", "Pause/Break", 0x13, false),
        new("ScrollLock", "Scroll Lock", 0x91, false),
        new("F13", "F13", 0x7C, false),
        new("F14", "F14", 0x7D, false),
        new("F15", "F15", 0x7E, false),
        new("F16", "F16", 0x7F, false),
    ];

    public static PushToTalkKey FromName(string? name) =>
        Choices.FirstOrDefault(k => string.Equals(k.Name, name, StringComparison.OrdinalIgnoreCase)) ?? Choices[0];

    public bool Matches(ushort virtualKey, bool extended) => virtualKey == VirtualKey && (!RequiresExtended || extended);
}

/// <summary>
/// Watches the push-to-talk key with Raw Input (<c>RIDEV_INPUTSINK</c>), so it works while a game
/// or editor has focus. Nothing is hooked or injected, and the key still reaches the focused app.
/// </summary>
internal sealed unsafe partial class RawInputListener : IDisposable
{
    private const int WmInput = 0x00FF;
    private const uint RideVInputSink = 0x00000100;
    private const uint RidInput = 0x10000003;
    private const uint RimTypeKeyboard = 1;
    private const ushort RiKeyBreak = 0x1;
    private const ushort RiKeyE0 = 0x2;

    private readonly HwndSource _source;
    private PushToTalkKey _key;
    private bool _down;

    public RawInputListener(PushToTalkKey key)
    {
        _key = key;
        _source = new HwndSource(new HwndSourceParameters("CursorAssistant.Input") { WindowStyle = 0, Width = 0, Height = 0 });
        _source.AddHook(WndProc);

        var device = new RawInputDevice { UsagePage = 0x01, Usage = 0x06, Flags = RideVInputSink, Target = _source.Handle };
        if (!RegisterRawInputDevices(&device, 1, (uint)sizeof(RawInputDevice)))
        {
            int error = Marshal.GetLastPInvokeError();
            _source.Dispose();
            throw new Win32Exception(error, "Could not register for keyboard input.");
        }
    }

    /// <summary>True when the key goes down, false when it comes back up. Raised on the UI thread.</summary>
    public event Action<bool>? KeyStateChanged;

    public PushToTalkKey Key => _key;

    public void SetKey(PushToTalkKey key)
    {
        _key = key;
        if (_down)
        {
            _down = false;
            KeyStateChanged?.Invoke(false);
        }
    }

    public void Dispose() => _source.Dispose();

    private nint WndProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != WmInput)
        {
            return 0;
        }

        uint headerSize = (uint)sizeof(RawInputHeader);
        uint size = 0;
        GetRawInputData(lParam, RidInput, null, &size, headerSize);
        if (size == 0 || size > 1024)
        {
            return 0;
        }

        byte* buffer = stackalloc byte[(int)size];
        if (GetRawInputData(lParam, RidInput, buffer, &size, headerSize) == uint.MaxValue)
        {
            return 0;
        }

        var header = (RawInputHeader*)buffer;
        if (header->Type != RimTypeKeyboard)
        {
            return 0;
        }

        var keyboard = (RawKeyboard*)(buffer + headerSize);
        if (!_key.Matches(keyboard->VKey, (keyboard->Flags & RiKeyE0) != 0))
        {
            return 0;
        }

        bool released = (keyboard->Flags & RiKeyBreak) != 0;
        if (!released && !_down)
        {
            _down = true;
            KeyStateChanged?.Invoke(true);
        }
        else if (released && _down)
        {
            _down = false;
            KeyStateChanged?.Invoke(false);
        }

        // Not marked handled: DefWindowProc must still clean up the raw input.
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type;
        public uint Size;
        public nint Device;
        public nint WParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboard
    {
        public ushort MakeCode;
        public ushort Flags;
        public ushort Reserved;
        public ushort VKey;
        public uint Message;
        public uint ExtraInformation;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterRawInputDevices(RawInputDevice* devices, uint count, uint size);

    [LibraryImport("user32.dll")]
    private static partial uint GetRawInputData(nint rawInput, uint command, void* data, uint* size, uint headerSize);
}
