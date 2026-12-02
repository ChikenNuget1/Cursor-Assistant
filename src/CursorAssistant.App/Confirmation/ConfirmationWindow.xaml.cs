using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using CursorAssistant.App.Diagnostics;
using CursorAssistant.App.Platform;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Desktop;
using CursorAssistant.Security.Gateway;

namespace CursorAssistant.App.Confirmation;

public sealed record ConfirmationDetail(string Name, string Value);

/// <summary>
/// The broker's own approval dialog. It does not take focus (so a game keeps running), shows the
/// canonical arguments the action will actually use, and closing it any way other than "Allow once"
/// counts as a refusal.
/// </summary>
/// <remarks>
/// "Allow once" only counts when a person pressed it: the button has no UI Automation Invoke
/// pattern, presses in the first moments after the dialog appears are ignored (so a click meant for
/// something else cannot land on it), and a press that Windows reports as injected by software is
/// refused outright.
/// </remarks>
public partial class ConfirmationWindow : Window
{
    /// <summary>How long the dialog must be on screen before "Allow once" counts.</summary>
    public static readonly TimeSpan ArmingDelay = TimeSpan.FromMilliseconds(700);

    private const int MaxValueLength = 600;
    private readonly IDisposable _inputWatch;
    private long _shownAt = long.MaxValue;
    private bool _decided;

    public ConfirmationWindow(ConfirmationRequest request, TimeSpan timeout, bool preview = false)
    {
        InitializeComponent();
        _inputWatch = InputWatch.Acquire();

        SummaryText.Text = request.Summary;
        RiskText.Text = request.Risk == RiskLevel.Destructive ? "DESTRUCTIVE" : "NEEDS APPROVAL";
        RiskBadge.Background = new SolidColorBrush(request.Risk == RiskLevel.Destructive
            ? Color.FromRgb(0xB9, 0x1C, 0x1C)
            : Color.FromRgb(0xB4, 0x53, 0x09));

        DetailsList.ItemsSource = request.Arguments
            .Select(p => new ConfirmationDetail(p.Key, p.Value.Length > MaxValueLength ? p.Value[..MaxValueLength] + "..." : p.Value))
            .ToList();

        if (string.IsNullOrWhiteSpace(request.Rationale))
        {
            RationaleText.Visibility = Visibility.Collapsed;
        }
        else
        {
            RationaleText.Text = $"Assistant's stated reason (not verified): {request.Rationale}";
        }

        FooterText.Text = preview
            ? "Preview only: nothing will run, whichever button you press."
            : $"Only you can approve this. It will be refused automatically after {timeout.TotalSeconds:0} seconds.";
    }

    public event EventHandler<bool>? Decided;

    public void ShowNear(ScreenRect anchor, MonitorDescriptor monitor)
    {
        nint hwnd = OverlayWindow.Prepare(this, clickThrough: false, toolWindow: false);
        Opacity = 0;
        Show();
        UpdateLayout();

        int width = (int)Math.Ceiling(ActualWidth * monitor.Scale);
        int height = (int)Math.Ceiling(ActualHeight * monitor.Scale);
        ScreenPoint p = Placement.PlaceBubble(anchor, width, height, monitor.WorkArea, (int)(4 * monitor.Scale));
        OverlayWindow.MoveTo(hwnd, p.X, p.Y);
        BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(150)));
        _shownAt = Environment.TickCount64;
    }

    public void Decide(bool approved)
    {
        if (_decided)
        {
            return;
        }

        _decided = true;
        Decided?.Invoke(this, approved);
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (!_decided)
        {
            _decided = true;
            Decided?.Invoke(this, false);
        }

        _inputWatch.Dispose();
        base.OnClosed(e);
    }

    private void OnAllow(object sender, RoutedEventArgs e)
    {
        long now = Environment.TickCount64;
        if (now - _shownAt < ArmingDelay.TotalMilliseconds)
        {
            // Too soon to be a deliberate decision about this dialog; it may have been a click aimed
            // at whatever was here a moment ago.
            return;
        }

        (long pressedAt, bool injected) = InputWatch.LastPress;
        if (InputWatch.IsActive && injected && now - pressedAt < 2000)
        {
            AppLog.Warn("An approval arrived as software-generated input; the action was refused.");
            Decide(false);
            return;
        }

        Decide(true);
    }

    private void OnDeny(object sender, RoutedEventArgs e) => Decide(false);
}
