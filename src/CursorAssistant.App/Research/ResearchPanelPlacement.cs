using CursorAssistant.Core.Desktop;

namespace CursorAssistant.App.Research;

/// <summary>Where the research panel goes: which monitor, and where on it.</summary>
internal static class ResearchPanelPlacement
{
    /// <summary>
    /// The monitor chosen in settings if it is connected; otherwise one the user isn't working on,
    /// preferring the companion's, then the primary, then the largest. With one monitor, that one.
    /// </summary>
    public static MonitorDescriptor ChooseMonitor(
        IReadOnlyList<MonitorDescriptor> monitors,
        string? preferredDevice,
        string? userDevice,
        string? companionDevice)
    {
        if (!string.IsNullOrEmpty(preferredDevice) && Find(monitors, preferredDevice) is { } preferred)
        {
            return preferred;
        }

        List<MonitorDescriptor> others = monitors.Where(m => !Same(m.DeviceName, userDevice)).ToList();
        if (others.Count == 0)
        {
            return Find(monitors, userDevice) ?? monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
        }

        return others.FirstOrDefault(m => Same(m.DeviceName, companionDevice))
            ?? others.FirstOrDefault(m => m.IsPrimary)
            ?? others.OrderByDescending(m => (long)m.WorkArea.Width * m.WorkArea.Height).First();
    }

    /// <summary>
    /// A tall panel along one side of the work area, about 45% of its width (75% on a portrait
    /// monitor, which is narrow). It goes on the left when the companion sits in the right half of
    /// that monitor, so it doesn't cover the companion.
    /// </summary>
    public static ScreenRect Bounds(MonitorDescriptor monitor, ScreenRect? companion)
    {
        ScreenRect work = monitor.WorkArea;
        int margin = (int)(12 * monitor.Scale);
        double share = work.Height > work.Width ? 0.75 : 0.45;
        int width = (int)Math.Clamp(work.Width * share, 520 * monitor.Scale, 980 * monitor.Scale);
        width = Math.Min(width, work.Width - (2 * margin));
        int height = work.Height - (2 * margin);

        bool companionOnRight = companion is { } c
            && work.Contains(c.Center)
            && c.Center.X > work.X + (work.Width / 2);
        int x = companionOnRight ? work.X + margin : work.Right - width - margin;
        return new ScreenRect(x, work.Y + margin, width, height);
    }

    private static MonitorDescriptor? Find(IReadOnlyList<MonitorDescriptor> monitors, string? device) =>
        monitors.FirstOrDefault(m => Same(m.DeviceName, device));

    private static bool Same(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
