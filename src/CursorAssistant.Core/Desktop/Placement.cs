namespace CursorAssistant.Core.Desktop;

/// <summary>Pure placement rules for overlays across monitors. All values are physical pixels.</summary>
public static class Placement
{
    /// <summary>The monitor containing the point, or the nearest one if the point is off-screen.</summary>
    public static MonitorDescriptor MonitorFor(IReadOnlyList<MonitorDescriptor> monitors, ScreenPoint point)
    {
        ArgumentOutOfRangeException.ThrowIfZero(monitors.Count);

        MonitorDescriptor best = monitors[0];
        long bestDistance = long.MaxValue;
        foreach (MonitorDescriptor m in monitors)
        {
            long d = m.Bounds.DistanceSquaredTo(point);
            if (d < bestDistance)
            {
                best = m;
                bestDistance = d;
            }
        }

        return best;
    }

    /// <summary>The monitor sharing the largest area with the rectangle (nearest by centre if none).</summary>
    public static MonitorDescriptor MonitorFor(IReadOnlyList<MonitorDescriptor> monitors, ScreenRect rect)
    {
        ArgumentOutOfRangeException.ThrowIfZero(monitors.Count);

        MonitorDescriptor? best = null;
        long bestArea = 0;
        foreach (MonitorDescriptor m in monitors)
        {
            long area = m.Bounds.IntersectionArea(rect);
            if (area > bestArea)
            {
                best = m;
                bestArea = area;
            }
        }

        return best ?? MonitorFor(monitors, rect.Center);
    }

    /// <summary>Moves a window so it lies fully inside the work area, keeping its size where possible.</summary>
    public static ScreenPoint ClampIntoWorkArea(ScreenRect window, ScreenRect workArea)
    {
        int x = Math.Clamp(window.X, workArea.X, Math.Max(workArea.X, workArea.Right - window.Width));
        int y = Math.Clamp(window.Y, workArea.Y, Math.Max(workArea.Y, workArea.Bottom - window.Height));
        return new ScreenPoint(x, y);
    }

    /// <summary>
    /// Chooses where research results should appear so they don't cover what the user is doing:
    /// the preferred monitor if it exists, otherwise a monitor other than the one holding the
    /// foreground window (primary first), otherwise the only monitor.
    /// </summary>
    public static MonitorDescriptor ChooseResearchMonitor(
        IReadOnlyList<MonitorDescriptor> monitors,
        ScreenRect? foregroundWindow,
        string? preferredDevice = null)
    {
        ArgumentOutOfRangeException.ThrowIfZero(monitors.Count);

        if (preferredDevice is not null)
        {
            foreach (MonitorDescriptor m in monitors)
            {
                if (string.Equals(m.DeviceName, preferredDevice, StringComparison.OrdinalIgnoreCase))
                {
                    return m;
                }
            }
        }

        if (monitors.Count == 1 || foregroundWindow is null)
        {
            return monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
        }

        MonitorDescriptor busy = MonitorFor(monitors, foregroundWindow.Value);
        MonitorDescriptor? free = monitors
            .Where(m => !ReferenceEquals(m, busy) && m.DeviceName != busy.DeviceName)
            .OrderByDescending(m => m.IsPrimary)
            .ThenByDescending(m => (long)m.WorkArea.Width * m.WorkArea.Height)
            .FirstOrDefault();

        return free ?? busy;
    }

    /// <summary>
    /// Places a speech bubble beside an anchor (the companion). It goes on the side with more room,
    /// vertically centred on the anchor, then clamped into the work area.
    /// </summary>
    public static ScreenPoint PlaceBubble(ScreenRect anchor, int bubbleWidth, int bubbleHeight, ScreenRect workArea, int gap)
    {
        int roomLeft = anchor.X - workArea.X;
        int roomRight = workArea.Right - anchor.Right;

        int x = roomLeft >= roomRight
            ? anchor.X - gap - bubbleWidth
            : anchor.Right + gap;
        int y = anchor.Y + (anchor.Height / 2) - (bubbleHeight / 2);

        return ClampIntoWorkArea(new ScreenRect(x, y, bubbleWidth, bubbleHeight), workArea);
    }
}
