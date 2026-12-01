using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using CursorAssistant.App.Platform;
using CursorAssistant.Core.Desktop;

namespace CursorAssistant.App.Companion;

/// <summary>
/// The assistant's own pointer: a click-through overlay that shows where the assistant is looking
/// or acting. It never moves the user's mouse pointer.
/// </summary>
public partial class AssistantCursorWindow : Window
{
    private const double HotspotDip = 14;

    private nint _hwnd;
    private EventHandler? _frameHandler;
    private TaskCompletionSource? _glide;

    public AssistantCursorWindow()
    {
        InitializeComponent();
    }

    public ScreenPoint Position { get; private set; }

    public void Initialize() => _hwnd = OverlayWindow.Prepare(this, clickThrough: true);

    public void ShowAt(ScreenPoint point)
    {
        Place(point);
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        if (!IsVisible)
        {
            Show();
        }

        OverlayWindow.BringToTop(_hwnd);
    }

    /// <summary>Moves smoothly (ease-out) to a point in physical screen coordinates.</summary>
    public Task GlideToAsync(ScreenPoint target, TimeSpan duration, CancellationToken cancellationToken)
    {
        StopGlide(cancelled: true);

        ScreenPoint start = Position;
        var clock = Stopwatch.StartNew();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _glide = completion;

        _frameHandler = (_, _) =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                StopGlide(cancelled: true);
                return;
            }

            double t = Math.Min(1, clock.Elapsed / duration);
            double eased = 1 - Math.Pow(1 - t, 3);
            Place(new ScreenPoint(
                (int)Math.Round(start.X + ((target.X - start.X) * eased)),
                (int)Math.Round(start.Y + ((target.Y - start.Y) * eased))));

            if (t >= 1)
            {
                StopGlide(cancelled: false);
            }
        };

        CompositionTarget.Rendering += _frameHandler;
        return completion.Task;
    }

    /// <summary>A ripple at the hotspot, shown whenever the assistant interacts with something.</summary>
    public void PulseClick()
    {
        var duration = TimeSpan.FromMilliseconds(450);
        var grow = new DoubleAnimation(0.4, 1.8, duration) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        RippleScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        RippleScale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        Ripple.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, duration));
    }

    public void HideCursor()
    {
        StopGlide(cancelled: true);
        if (!IsVisible)
        {
            return;
        }

        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
        fade.Completed += (_, _) =>
        {
            if (Opacity == 0)
            {
                Hide();
            }
        };
        BeginAnimation(OpacityProperty, fade);
    }

    private void Place(ScreenPoint point)
    {
        Position = point;
        double scale = DisplayService.ForPoint(point).Scale;
        int offset = (int)Math.Round(HotspotDip * scale);
        OverlayWindow.MoveTo(_hwnd, point.X - offset, point.Y - offset);
    }

    private void StopGlide(bool cancelled)
    {
        if (_frameHandler is not null)
        {
            CompositionTarget.Rendering -= _frameHandler;
            _frameHandler = null;
        }

        TaskCompletionSource? glide = _glide;
        _glide = null;
        if (cancelled)
        {
            glide?.TrySetCanceled();
        }
        else
        {
            glide?.TrySetResult();
        }
    }
}
