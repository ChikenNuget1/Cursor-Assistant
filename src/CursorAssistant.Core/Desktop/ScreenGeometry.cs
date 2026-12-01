namespace CursorAssistant.Core.Desktop;

/// <summary>A point in physical (device) pixels on the virtual desktop.</summary>
public readonly record struct ScreenPoint(int X, int Y);

/// <summary>A rectangle in physical (device) pixels on the virtual desktop.</summary>
public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;

    public int Bottom => Y + Height;

    public ScreenPoint Center => new(X + (Width / 2), Y + (Height / 2));

    public static ScreenRect FromEdges(int left, int top, int right, int bottom) =>
        new(left, top, right - left, bottom - top);

    public bool Contains(ScreenPoint p) => p.X >= X && p.X < Right && p.Y >= Y && p.Y < Bottom;

    public bool Covers(ScreenRect other) =>
        X <= other.X && Y <= other.Y && Right >= other.Right && Bottom >= other.Bottom;

    public long IntersectionArea(ScreenRect other)
    {
        int w = Math.Min(Right, other.Right) - Math.Max(X, other.X);
        int h = Math.Min(Bottom, other.Bottom) - Math.Max(Y, other.Y);
        return w > 0 && h > 0 ? (long)w * h : 0;
    }

    /// <summary>Squared distance from a point to the nearest point of this rectangle (0 if inside).</summary>
    public long DistanceSquaredTo(ScreenPoint p)
    {
        long dx = p.X < X ? X - p.X : p.X >= Right ? p.X - (Right - 1) : 0;
        long dy = p.Y < Y ? Y - p.Y : p.Y >= Bottom ? p.Y - (Bottom - 1) : 0;
        return (dx * dx) + (dy * dy);
    }
}

/// <summary>A display as Windows reports it.</summary>
/// <param name="DeviceName">Stable device identifier, for example <c>\\.\DISPLAY1</c>.</param>
/// <param name="Bounds">Full monitor area.</param>
/// <param name="WorkArea">Monitor area minus taskbars and app bars.</param>
/// <param name="IsPrimary">Whether this is the primary display.</param>
/// <param name="Scale">DPI scale factor (1.0 = 96 DPI).</param>
public sealed record MonitorDescriptor(
    string DeviceName,
    ScreenRect Bounds,
    ScreenRect WorkArea,
    bool IsPrimary,
    double Scale);

/// <summary>A point-in-time description of a top-level window.</summary>
public sealed record WindowSnapshot(
    string Title,
    string ProcessName,
    ScreenRect Bounds,
    string MonitorDevice,
    bool IsFullscreen)
{
    public string Describe() =>
        $"\"{(Title.Length == 0 ? "(untitled)" : Title)}\" ({ProcessName}) on {MonitorNames.Friendly(MonitorDevice)}" +
        (IsFullscreen ? ", fullscreen" : string.Empty);
}

public static class MonitorNames
{
    /// <summary>Turns <c>\\.\DISPLAY2</c> into <c>display 2</c>.</summary>
    public static string Friendly(string deviceName)
    {
        string digits = new([.. deviceName.Where(char.IsAsciiDigit)]);
        return digits.Length > 0 ? $"display {digits}" : deviceName;
    }
}
