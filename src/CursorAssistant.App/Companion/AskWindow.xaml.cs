using System.Windows;
using System.Windows.Input;
using CursorAssistant.App.Platform;
using CursorAssistant.Core.Desktop;

namespace CursorAssistant.App.Companion;

/// <summary>A small text box beside the companion for typing instead of talking. It takes focus only while open.</summary>
public partial class AskWindow : Window
{
    private bool _closing;

    public AskWindow(string pushToTalkLabel)
    {
        InitializeComponent();
        HintText.Text = $"Enter to send   ·   Esc to close   ·   or hold {pushToTalkLabel} and talk";
        Input.KeyDown += OnKeyDown;
        Deactivated += (_, _) => CloseOnce();
    }

    public event EventHandler<string>? Submitted;

    public void ShowNear(ScreenRect anchor, MonitorDescriptor monitor)
    {
        nint hwnd = OverlayWindow.Prepare(this, clickThrough: false, toolWindow: true);

        // This window must take keyboard focus, so undo the overlay's no-activate style.
        nint style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle) & ~NativeMethods.WsExNoActivate;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlExStyle, style);

        Show();
        UpdateLayout();
        int width = (int)Math.Ceiling(ActualWidth * monitor.Scale);
        int height = (int)Math.Ceiling(ActualHeight * monitor.Scale);
        ScreenPoint p = Placement.PlaceBubble(anchor, width, height, monitor.WorkArea, (int)(2 * monitor.Scale));
        OverlayWindow.MoveTo(hwnd, p.X, p.Y);
        Activate();
        Input.Focus();
        Keyboard.Focus(Input);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseOnce();
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            string text = Input.Text.Trim();
            if (text.Length > 0)
            {
                Submitted?.Invoke(this, text);
            }

            CloseOnce();
        }
    }

    private void CloseOnce()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        Close();
    }
}
