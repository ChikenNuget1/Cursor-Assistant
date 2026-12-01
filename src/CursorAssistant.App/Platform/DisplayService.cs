using System.Runtime.InteropServices;
using CursorAssistant.Core.Desktop;

namespace CursorAssistant.App.Platform;

/// <summary>Monitor enumeration in physical pixels with per-monitor DPI.</summary>
internal static unsafe class DisplayService
{
    public static IReadOnlyList<MonitorDescriptor> GetMonitors()
    {
        var handles = new List<nint>();
        GCHandle list = GCHandle.Alloc(handles);
        try
        {
            NativeMethods.EnumDisplayMonitors(0, 0, &Collect, GCHandle.ToIntPtr(list));
        }
        finally
        {
            list.Free();
        }

        var monitors = new List<MonitorDescriptor>(handles.Count);
        foreach (nint handle in handles)
        {
            if (Describe(handle) is { } monitor)
            {
                monitors.Add(monitor);
            }
        }

        return monitors;
    }

    public static MonitorDescriptor ForPoint(ScreenPoint point) =>
        Describe(NativeMethods.MonitorFromPoint(new POINT { X = point.X, Y = point.Y }, NativeMethods.MonitorDefaultToNearest))
        ?? GetMonitors()[0];

    public static MonitorDescriptor ForWindow(nint hwnd) =>
        Describe(NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MonitorDefaultToNearest))
        ?? GetMonitors()[0];

    public static MonitorDescriptor? Describe(nint monitor)
    {
        if (monitor == 0)
        {
            return null;
        }

        var info = new MONITORINFOEXW { CbSize = (uint)sizeof(MONITORINFOEXW) };
        if (!NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            return null;
        }

        string device = new((char*)info.Device);
        double scale = NativeMethods.GetDpiForMonitor(monitor, NativeMethods.MdtEffectiveDpi, out uint dpiX, out _) == 0
            ? dpiX / 96.0
            : 1.0;

        return new MonitorDescriptor(
            device,
            ToRect(info.Monitor),
            ToRect(info.Work),
            (info.Flags & NativeMethods.MonitorInfoPrimary) != 0,
            scale);
    }

    public static string FriendlyName(MonitorDescriptor monitor)
    {
        string name = MonitorNames.Friendly(monitor.DeviceName);
        return monitor.IsPrimary ? name + " (primary)" : name;
    }

    public static ScreenRect ToRect(RECT r) => ScreenRect.FromEdges(r.Left, r.Top, r.Right, r.Bottom);

    [UnmanagedCallersOnly]
    private static int Collect(nint monitor, nint hdc, RECT* clip, nint data)
    {
        if (GCHandle.FromIntPtr(data).Target is List<nint> list)
        {
            list.Add(monitor);
        }

        return 1;
    }
}
