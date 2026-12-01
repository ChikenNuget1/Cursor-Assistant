namespace CursorAssistant.Core.Input;

/// <summary>Modifier flags. Values match the Win32 <c>RegisterHotKey</c> MOD_* constants.</summary>
[Flags]
public enum HotkeyModifiers : uint
{
    None = 0,
    Alt = 0x1,
    Control = 0x2,
    Shift = 0x4,
    Windows = 0x8,
}

/// <summary>A global hotkey such as <c>Ctrl+Alt+Backspace</c>.</summary>
/// <param name="Modifiers">Modifier keys.</param>
/// <param name="VirtualKey">Win32 virtual-key code of the main key.</param>
/// <param name="KeyName">Canonical name of the main key, for display.</param>
public sealed record HotkeyGesture(HotkeyModifiers Modifiers, uint VirtualKey, string KeyName)
{
    private static readonly Dictionary<string, uint> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Backspace"] = 0x08,
        ["Tab"] = 0x09,
        ["Enter"] = 0x0D,
        ["Pause"] = 0x13,
        ["Escape"] = 0x1B,
        ["Esc"] = 0x1B,
        ["Space"] = 0x20,
        ["PageUp"] = 0x21,
        ["PageDown"] = 0x22,
        ["End"] = 0x23,
        ["Home"] = 0x24,
        ["Left"] = 0x25,
        ["Up"] = 0x26,
        ["Right"] = 0x27,
        ["Down"] = 0x28,
        ["Insert"] = 0x2D,
        ["Delete"] = 0x2E,
        ["ScrollLock"] = 0x91,
    };

    public override string ToString()
    {
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(HotkeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Windows))
        {
            parts.Add("Win");
        }

        parts.Add(KeyName);
        return string.Join('+', parts);
    }

    /// <summary>Parses text like <c>Ctrl+Alt+Backspace</c>, <c>Ctrl+Shift+F12</c> or <c>Pause</c>.</summary>
    public static bool TryParse(string? text, out HotkeyGesture gesture)
    {
        gesture = null!;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string[] parts = text.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Any(p => p.Length == 0))
        {
            return false;
        }

        HotkeyModifiers modifiers = HotkeyModifiers.None;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            HotkeyModifiers m = parts[i].ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => HotkeyModifiers.Control,
                "ALT" => HotkeyModifiers.Alt,
                "SHIFT" => HotkeyModifiers.Shift,
                "WIN" or "WINDOWS" => HotkeyModifiers.Windows,
                _ => HotkeyModifiers.None,
            };

            if (m == HotkeyModifiers.None || modifiers.HasFlag(m))
            {
                return false;
            }

            modifiers |= m;
        }

        string key = parts[^1];
        if (!TryGetVirtualKey(key, out uint vk, out string canonical))
        {
            return false;
        }

        gesture = new HotkeyGesture(modifiers, vk, canonical);
        return true;
    }

    private static bool TryGetVirtualKey(string key, out uint vk, out string canonical)
    {
        vk = 0;
        canonical = key;

        if (key.Length == 1)
        {
            char c = char.ToUpperInvariant(key[0]);
            if (c is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
            {
                vk = c;
                canonical = c.ToString();
                return true;
            }

            return false;
        }

        if ((key[0] is 'F' or 'f') && int.TryParse(key.AsSpan(1), out int f) && f is >= 1 and <= 24)
        {
            vk = (uint)(0x70 + f - 1);
            canonical = "F" + f;
            return true;
        }

        foreach ((string name, uint code) in NamedKeys)
        {
            if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
            {
                vk = code;
                canonical = name == "Esc" ? "Escape" : name;
                return true;
            }
        }

        return false;
    }
}
