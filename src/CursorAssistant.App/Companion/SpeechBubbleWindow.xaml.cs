using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CursorAssistant.App.Platform;
using CursorAssistant.Core.Desktop;

namespace CursorAssistant.App.Companion;

/// <summary>A click-through bubble that opens towards whichever side of the companion has room.</summary>
public partial class SpeechBubbleWindow : Window
{
    private readonly DispatcherTimer _hideTimer = new();
    private nint _hwnd;
    private int _generation;
    private bool _fadingOut;
    private ScreenRect _anchor;
    private MonitorDescriptor? _monitor;

    public SpeechBubbleWindow()
    {
        InitializeComponent();
        _hideTimer.Tick += (_, _) => Dismiss();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Reposition, DispatcherPriority.Loaded);
    }

    public void Initialize() => _hwnd = OverlayWindow.Prepare(this, clickThrough: true);

    /// <summary>Where the bubble is on screen, or null while it is hidden.</summary>
    public ScreenRect? ShownBounds => IsVisible ? OverlayWindow.GetBounds(_hwnd) : null;

    public void ShowMessage(string text, string? title, ScreenRect anchor, MonitorDescriptor monitor, TimeSpan duration)
    {
        _generation++;
        _fadingOut = false;
        _anchor = anchor;
        _monitor = monitor;

        TitleText.Text = title ?? string.Empty;
        TitleText.Visibility = string.IsNullOrEmpty(title) ? Visibility.Collapsed : Visibility.Visible;
        BodyText.Text = text;

        BeginAnimation(OpacityProperty, null);
        Opacity = 0;
        if (!IsVisible)
        {
            Show();
        }

        UpdateLayout();
        Reposition();
        BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));

        _hideTimer.Stop();
        _hideTimer.Interval = duration;
        _hideTimer.Start();
    }

    /// <summary>Updates a visible bubble in place (for streamed replies) or shows a new one.</summary>
    public void ShowOrUpdate(string text, string? title, ScreenRect anchor, MonitorDescriptor monitor, TimeSpan duration)
    {
        if (!IsVisible || _fadingOut || !string.Equals(TitleText.Text, title ?? string.Empty, StringComparison.Ordinal))
        {
            ShowMessage(text, title, anchor, monitor, duration);
            return;
        }

        _anchor = anchor;
        _monitor = monitor;
        BodyText.Text = text;
        UpdateLayout();
        Reposition();
        _hideTimer.Stop();
        _hideTimer.Interval = duration;
        _hideTimer.Start();
    }

    public void Dismiss()
    {
        _hideTimer.Stop();
        if (!IsVisible)
        {
            return;
        }

        int generation = _generation;
        _fadingOut = true;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(250));
        fade.Completed += (_, _) =>
        {
            if (generation == _generation)
            {
                Hide();
            }
        };
        BeginAnimation(OpacityProperty, fade);
    }

    public void KeepOnTop()
    {
        if (IsVisible)
        {
            OverlayWindow.BringToTop(_hwnd);
        }
    }

    private void Reposition()
    {
        if (_monitor is null || !IsVisible)
        {
            return;
        }

        int width = (int)Math.Ceiling(ActualWidth * _monitor.Scale);
        int height = (int)Math.Ceiling(ActualHeight * _monitor.Scale);
        ScreenPoint p = Placement.PlaceBubble(_anchor, width, height, _monitor.WorkArea, (int)(2 * _monitor.Scale));
        OverlayWindow.MoveTo(_hwnd, p.X, p.Y);
    }
}
