using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using CursorAssistant.App.Platform;
using CursorAssistant.Core.Desktop;

namespace CursorAssistant.App.Companion;

/// <summary>How the assistant cursor looks: its colour, glow, breathing and pose.</summary>
internal enum CursorLook
{
    Normal,
    Busy,
    Sleepy,
    Stopped,
}

/// <summary>
/// The assistant's own pointer: a click-through overlay that shows where the assistant is looking
/// or acting. It never moves the user's mouse pointer. <see cref="LivingCursor"/> decides where it
/// goes; this window only draws and moves it.
/// </summary>
public partial class AssistantCursorWindow : Window
{
    private const int FrameRate = 30;
    private static readonly TimeSpan MinFrameGap = TimeSpan.FromMilliseconds(14);

    private nint _hwnd;
    private EventHandler? _frameHandler;
    private TaskCompletionSource? _motion;
    private bool _hiding;
    private CursorLook? _look;
    private bool _bobbing;

    public AssistantCursorWindow()
    {
        InitializeComponent();
    }

    /// <summary>Where the arrow tip is, in physical screen pixels.</summary>
    public ScreenPoint Position { get; private set; }

    /// <summary>Shown and not fading out.</summary>
    public bool IsShowing => IsVisible && !_hiding;

    public void Initialize() => _hwnd = OverlayWindow.Prepare(this, clickThrough: true);

    /// <summary>Fades in with the arrow tip at <paramref name="point"/>.</summary>
    public void Appear(ScreenPoint point, double opacity)
    {
        StopMotion(cancelled: true);
        Place(point);
        _hiding = false;
        if (!IsVisible)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = 0;
            Show();
        }

        OverlayWindow.BringToTop(_hwnd);
        FadeTo(opacity);
    }

    public void FadeTo(double opacity)
    {
        if (!_hiding)
        {
            BeginAnimation(OpacityProperty, Animation(opacity, TimeSpan.FromMilliseconds(250)));
        }
    }

    public void HideCursor()
    {
        StopMotion(cancelled: true);
        if (!IsVisible || _hiding)
        {
            return;
        }

        _hiding = true;
        DoubleAnimation fade = Animation(0, TimeSpan.FromMilliseconds(200));
        fade.Completed += (_, _) =>
        {
            if (_hiding)
            {
                Hide();
                StopLoops();
            }
        };
        BeginAnimation(OpacityProperty, fade);
    }

    public void JumpTo(ScreenPoint point)
    {
        StopMotion(cancelled: true);
        Place(point);
    }

    public void KeepOnTop()
    {
        if (IsVisible)
        {
            OverlayWindow.BringToTop(_hwnd);
        }
    }

    /// <summary>Moves to a point in physical screen coordinates, curving through <paramref name="via"/> if given.</summary>
    public Task GlideToAsync(ScreenPoint target, TimeSpan duration, CancellationToken cancellationToken, ScreenPoint? via = null, bool easeInOut = false)
    {
        ScreenPoint start = Position;
        ScreenPoint control = via ?? new ScreenPoint((start.X + target.X) / 2, (start.Y + target.Y) / 2);
        return FollowAsync(t => CursorChoreography.Bezier(start, control, target, easeInOut ? EaseInOut(t) : EaseOut(t)), duration, cancellationToken);
    }

    /// <summary>One full turn around <paramref name="center"/>, ending where it started.</summary>
    public Task LoopAsync(ScreenPoint center, TimeSpan duration, bool clockwise, CancellationToken cancellationToken)
    {
        ScreenPoint start = Position;
        return FollowAsync(t => CursorChoreography.OnLoop(start, center, clockwise, EaseInOut(t)), duration, cancellationToken);
    }

    /// <summary>A ripple at the hotspot, shown whenever the assistant interacts with something.</summary>
    public void PulseClick() => RunRipple(0.4, 1.8, 1, TimeSpan.FromMilliseconds(450));

    /// <summary>A soft ring, like a sound wave, while the microphone is open.</summary>
    public void ListenPulse() => RunRipple(0.6, 1.5, 0.6, TimeSpan.FromMilliseconds(900));

    internal void SetLook(CursorLook look)
    {
        if (_look == look)
        {
            return;
        }

        _look = look;
        (int light, int dark, uint tag, double glowLow, double glowHigh, double breath, double seconds, double tilt) = look switch
        {
            CursorLook.Busy => (0xC084FC, 0x8B5CF6, 0xF08B5CF6u, 0.75, 1.0, 1.07, 0.6, 0.0),
            CursorLook.Sleepy => (0xA78BFA, 0x6D28D9, 0xC06D28D9u, 0.2, 0.45, 1.03, 2.4, 18.0),
            CursorLook.Stopped => (0x9CA3AF, 0x6B7280, 0xE06B7280u, 0.12, 0.12, 1.0, 0.0, 0.0),
            _ => (0xA855F7, 0x7C3AED, 0xF07C3AEDu, 0.55, 0.95, 1.05, 1.6, 0.0),
        };

        AnimateColor(ArrowLight, GradientStop.ColorProperty, Rgb(light));
        AnimateColor(ArrowDark, GradientStop.ColorProperty, Rgb(dark));
        AnimateColor(Glow, DropShadowEffect.ColorProperty, Rgb(dark));
        AnimateColor(TagFill, SolidColorBrush.ColorProperty, Color.FromArgb((byte)(tag >> 24), (byte)(tag >> 16), (byte)(tag >> 8), (byte)tag));
        PoseTilt.BeginAnimation(RotateTransform.AngleProperty, Animation(tilt, TimeSpan.FromMilliseconds(600)));

        if (seconds > 0)
        {
            Loop(BreathScale, ScaleTransform.ScaleXProperty, 1, breath, seconds);
            Loop(BreathScale, ScaleTransform.ScaleYProperty, 1, breath, seconds);
            Loop(Glow, DropShadowEffect.OpacityProperty, glowLow, glowHigh, seconds);
        }
        else
        {
            BreathScale.BeginAnimation(ScaleTransform.ScaleXProperty, Animation(1, TimeSpan.FromMilliseconds(300)));
            BreathScale.BeginAnimation(ScaleTransform.ScaleYProperty, Animation(1, TimeSpan.FromMilliseconds(300)));
            Glow.BeginAnimation(DropShadowEffect.OpacityProperty, Animation(glowLow, TimeSpan.FromMilliseconds(300)));
        }

        if (look == CursorLook.Sleepy)
        {
            Loop(SnoozeShift, TranslateTransform.YProperty, 9, -3, 2.2, autoReverse: false);
            var drift = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(2.2), RepeatBehavior = RepeatBehavior.Forever };
            drift.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
            drift.KeyFrames.Add(new LinearDoubleKeyFrame(0.9, KeyTime.FromPercent(0.35)));
            drift.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
            Timeline.SetDesiredFrameRate(drift, FrameRate);
            Snooze.BeginAnimation(OpacityProperty, drift);
        }
        else
        {
            SnoozeShift.BeginAnimation(TranslateTransform.YProperty, null);
            Snooze.BeginAnimation(OpacityProperty, Animation(0, TimeSpan.FromMilliseconds(200)));
        }
    }

    /// <summary>A gentle bob while the assistant is talking.</summary>
    public void SetBob(bool on)
    {
        if (on == _bobbing)
        {
            return;
        }

        _bobbing = on;
        if (on)
        {
            Loop(BodyShift, TranslateTransform.YProperty, 0, -2.5, 0.32);
        }
        else
        {
            BodyShift.BeginAnimation(TranslateTransform.YProperty, Animation(0, TimeSpan.FromMilliseconds(200)));
        }
    }

    /// <summary>Plays a gesture in place and completes when it has finished.</summary>
    internal Task PlayAsync(CursorGesture gesture, CancellationToken cancellationToken) =>
        Task.Delay(Play(gesture), cancellationToken);

    internal TimeSpan Play(CursorGesture gesture)
    {
        switch (gesture)
        {
            case CursorGesture.Hop:
                Keys(GestureScale, ScaleTransform.ScaleXProperty, 420, (0, 1), (80, 1.12), (200, 0.92), (320, 1.03), (420, 1));
                Keys(GestureScale, ScaleTransform.ScaleYProperty, 420, (0, 1), (80, 0.82), (200, 1.15), (320, 0.96), (420, 1));
                Keys(HopShift, TranslateTransform.YProperty, 420, (0, 0), (80, 1.5), (200, -6), (320, 0), (420, 0));
                return TimeSpan.FromMilliseconds(420);
            case CursorGesture.Stretch:
                Keys(GestureScale, ScaleTransform.ScaleXProperty, 950, (0, 1), (450, 0.9), (700, 1.04), (950, 1));
                Keys(GestureScale, ScaleTransform.ScaleYProperty, 950, (0, 1), (450, 1.2), (700, 0.95), (950, 1));
                Keys(GestureTilt, RotateTransform.AngleProperty, 950, (0, 0), (450, -7), (700, 2), (950, 0));
                return TimeSpan.FromMilliseconds(950);
            default:
                Keys(GestureTilt, RotateTransform.AngleProperty, 620, (0, 0), (100, -14), (220, 12), (340, -9), (460, 6), (620, 0));
                return TimeSpan.FromMilliseconds(620);
        }
    }

    private Task FollowAsync(Func<double, ScreenPoint> path, TimeSpan duration, CancellationToken cancellationToken)
    {
        StopMotion(cancelled: true);

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _motion = completion;
        var clock = Stopwatch.StartNew();
        double scale = DisplayService.ForPoint(Position).Scale;
        TimeSpan lastFrame = TimeSpan.Zero;
        ScreenPoint previous = Position;

        double lean = LeanTilt.Angle;
        LeanTilt.BeginAnimation(RotateTransform.AngleProperty, null);
        LeanTilt.Angle = lean;

        _frameHandler = (_, _) =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                StopMotion(cancelled: true);
                return;
            }

            TimeSpan now = clock.Elapsed;
            double t = duration <= TimeSpan.Zero ? 1 : Math.Min(1, now / duration);
            double seconds = (now - lastFrame).TotalSeconds;
            if (t < 1 && now - lastFrame < MinFrameGap)
            {
                return; // Some monitors refresh at 144 Hz or more; 60 moves a second look just as smooth.
            }

            lastFrame = now;
            ScreenPoint point = path(t);

            // Lean into the motion: the tip leads and the body trails, a little.
            if (seconds > 0)
            {
                double dipsPerSecond = (point.X - previous.X) / seconds / scale;
                LeanTilt.Angle = (LeanTilt.Angle * 0.7) + (Math.Clamp(dipsPerSecond / 30, -10, 10) * 0.3);
            }

            previous = point;
            Place(point);

            if (t >= 1)
            {
                StopMotion(cancelled: false);
            }
        };

        CompositionTarget.Rendering += _frameHandler;
        return completion.Task;
    }

    private void Place(ScreenPoint point)
    {
        Position = point;
        double scale = DisplayService.ForPoint(point).Scale;
        int offset = (int)Math.Round(CursorChoreography.HotspotDip * scale);
        OverlayWindow.MoveTo(_hwnd, point.X - offset, point.Y - offset);
    }

    private void StopMotion(bool cancelled)
    {
        if (_frameHandler is not null)
        {
            CompositionTarget.Rendering -= _frameHandler;
            _frameHandler = null;
            LeanTilt.BeginAnimation(RotateTransform.AngleProperty, Animation(0, TimeSpan.FromMilliseconds(300)));
        }

        TaskCompletionSource? motion = _motion;
        _motion = null;
        if (cancelled)
        {
            motion?.TrySetCanceled();
        }
        else
        {
            motion?.TrySetResult();
        }
    }

    /// <summary>Endless animations keep WPF's clock ticking; stop them while hidden.</summary>
    private void StopLoops()
    {
        _look = null;
        _bobbing = false;
        BreathScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        BreathScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        Glow.BeginAnimation(DropShadowEffect.OpacityProperty, null);
        BodyShift.BeginAnimation(TranslateTransform.YProperty, null);
        SnoozeShift.BeginAnimation(TranslateTransform.YProperty, null);
        Snooze.BeginAnimation(OpacityProperty, null);
    }

    private void RunRipple(double from, double to, double opacity, TimeSpan duration)
    {
        var grow = new DoubleAnimation(from, to, duration) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        RippleScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        RippleScale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        Ripple.BeginAnimation(OpacityProperty, new DoubleAnimation(opacity, 0, duration));
    }

    private static double EaseOut(double t) => 1 - Math.Pow(1 - t, 3);

    private static double EaseInOut(double t) => t < 0.5 ? 4 * t * t * t : 1 - (Math.Pow((-2 * t) + 2, 3) / 2);

    private static DoubleAnimation Animation(double to, TimeSpan duration)
    {
        var animation = new DoubleAnimation(to, duration) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        Timeline.SetDesiredFrameRate(animation, FrameRate);
        return animation;
    }

    private static void Loop(IAnimatable target, DependencyProperty property, double from, double to, double seconds, bool autoReverse = true)
    {
        var animation = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
        {
            AutoReverse = autoReverse,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Timeline.SetDesiredFrameRate(animation, FrameRate);
        target.BeginAnimation(property, animation);
    }

    private static void Keys(IAnimatable target, DependencyProperty property, int milliseconds, params (int At, double Value)[] frames)
    {
        var animation = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(milliseconds), FillBehavior = FillBehavior.Stop };
        foreach ((int at, double value) in frames)
        {
            animation.KeyFrames.Add(new SplineDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(at)), new KeySpline(0.4, 0, 0.6, 1)));
        }

        target.BeginAnimation(property, animation);
    }

    private static void AnimateColor(IAnimatable target, DependencyProperty property, Color to)
    {
        var animation = new ColorAnimation(to, TimeSpan.FromMilliseconds(400));
        Timeline.SetDesiredFrameRate(animation, FrameRate);
        target.BeginAnimation(property, animation);
    }

    private static Color Rgb(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
