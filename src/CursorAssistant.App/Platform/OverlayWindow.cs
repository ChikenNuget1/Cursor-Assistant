using System.Windows;
using System.Windows.Interop;
using CursorAssistant.Core.Desktop;

namespace CursorAssistant.App.Platform;

/// <summary>
/// Window-style helpers for overlays. Overlays never take focus (<c>WS_EX_NOACTIVATE</c>), stay out
/// of Alt-Tab (<c>WS_EX_TOOLWINDOW</c>), and are positioned in physical pixels so they behave on
/// monitors with different DPI.
/// </summary>
internal static class OverlayWindow
{
    public static nint Prepare(Window window, bool clickThrough, bool toolWindow = true)
    {
        nint hwnd = new WindowInteropHelper(window).EnsureHandle();
        nint style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle) | NativeMethods.WsExNoActivate;
        if (toolWindow)
        {
            style |= NativeMethods.WsExToolWindow;
        }

        if (clickThrough)
        {
            style |= NativeMethods.WsExTransparent | NativeMethods.WsExLayered;
        }

        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlExStyle, style);
        return hwnd;
    }

    public static void MoveTo(nint hwnd, int x, int y) =>
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HwndTopmost, x, y, 0, 0, NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);

    public static void BringToTop(nint hwnd) =>
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HwndTopmost, 0, 0, 0, 0, NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);

    public static ScreenRect GetBounds(nint hwnd)
    {
        NativeMethods.GetWindowRect(hwnd, out RECT rect);
        return DisplayService.ToRect(rect);
    }

    public static ScreenPoint CursorPosition()
    {
        NativeMethods.GetCursorPos(out POINT p);
        return new ScreenPoint(p.X, p.Y);
    }
}
