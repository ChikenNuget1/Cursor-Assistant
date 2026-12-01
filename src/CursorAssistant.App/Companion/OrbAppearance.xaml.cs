using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CursorAssistant.Core;

namespace CursorAssistant.App.Companion;

/// <summary>An animated orb with eyes. Each state has its own colour and motion.</summary>
public partial class OrbAppearance : UserControl, ICompanionAppearance
{
    private const int FrameRate = 30;

    private static readonly Dictionary<CompanionState, (Color Mid, Color Edge, Color Glow)> Palette = new()
    {
        [CompanionState.Idle] = (Rgb(0x9DB2FF), Rgb(0x4256D6), Argb(0x80, 0x6C8CFF)),
        [CompanionState.Listening] = (Rgb(0x8FF5EC), Rgb(0x0E9F96), Argb(0x90, 0x34D8CC)),
        [CompanionState.Thinking] = (Rgb(0xCDA8FF), Rgb(0x6D35D6), Argb(0x80, 0xA66CFF)),
        [CompanionState.Speaking] = (Rgb(0x9BF0B8), Rgb(0x1F9D57), Argb(0x80, 0x4ADE80)),
        [CompanionState.Browsing] = (Rgb(0x9EDCFF), Rgb(0x1677C9), Argb(0x80, 0x38BDF8)),
        [CompanionState.Acting] = (Rgb(0xFFC48F), Rgb(0xD9620F), Argb(0x80, 0xFB923C)),
        [CompanionState.AwaitingConfirmation] = (Rgb(0xFFE68A), Rgb(0xC99A06), Argb(0x90, 0xFACC15)),
        [CompanionState.Error] = (Rgb(0xFFA3A3), Rgb(0xC62828), Argb(0x90, 0xF87171)),
    };

    private readonly DispatcherTimer _blinkTimer;
    private readonly DispatcherTimer _screenFlashTimer;
    private readonly Random _random = new();
    private CompanionState? _state;

    public OrbAppearance()
    {
        InitializeComponent();

        _blinkTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(4) };
        _blinkTimer.Tick += (_, _) => Blink();
        _blinkTimer.Start();

        _screenFlashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _screenFlashTimer.Tick += (_, _) =>
        {
            _screenFlashTimer.Stop();
            ScreenBadge.Visibility = Visibility.Collapsed;
        };

        SetState(CompanionState.Idle);
    }

    public FrameworkElement View => this;

    public FrameworkElement HitTarget => Core;

    public void SetState(CompanionState state)
    {
        if (_state == state)
        {
            return;
        }

        _state = state;
        (Color mid, Color edge, Color glow) = Palette[state];
        AnimateColor(CoreMid, GradientStop.ColorProperty, mid);
        AnimateColor(CoreEdge, GradientStop.ColorProperty, edge);
        AnimateColor(GlowStop, GradientStop.ColorProperty, glow);
        AnimateColor(RingBrush, SolidColorBrush.ColorProperty, edge);

        ResetMotion();
        switch (state)
        {
            case CompanionState.Idle:
                Loop(CoreScale, ScaleTransform.ScaleXProperty, 1, 1.035, 2.2);
                Loop(CoreScale, ScaleTransform.ScaleYProperty, 1, 1.035, 2.2);
                Loop(Glow, OpacityProperty, 0.6, 0.9, 2.2);
                break;

            case CompanionState.Listening:
                Loop(RingScale, ScaleTransform.ScaleXProperty, 1, 1.25, 0.9, autoReverse: false);
                Loop(RingScale, ScaleTransform.ScaleYProperty, 1, 1.25, 0.9, autoReverse: false);
                Loop(Ring, OpacityProperty, 0.95, 0, 0.9, autoReverse: false);
                Glow.Opacity = 1;
                break;

            case CompanionState.Thinking:
                Ring.StrokeDashArray = [3, 2];
                Ring.Opacity = 0.9;
                Spin(RingRotate, 1.6);
                SetEyes(0.55);
                break;

            case CompanionState.Speaking:
                Loop(CoreScale, ScaleTransform.ScaleXProperty, 1, 1.07, 0.22);
                Loop(CoreScale, ScaleTransform.ScaleYProperty, 1, 1.07, 0.22);
                Glow.Opacity = 1;
                break;

            case CompanionState.Browsing:
                Satellite.Opacity = 1;
                Spin(SatelliteRotate, 1.8);
                Ring.Opacity = 0.35;
                break;

            case CompanionState.Acting:
                Ring.StrokeDashArray = [1.5, 1.5];
                Ring.Opacity = 1;
                Spin(RingRotate, 0.9);
                Loop(CoreScale, ScaleTransform.ScaleXProperty, 1, 1.04, 0.5);
                Loop(CoreScale, ScaleTransform.ScaleYProperty, 1, 1.04, 0.5);
                break;

            case CompanionState.AwaitingConfirmation:
                Ring.Opacity = 1;
                Loop(Glow, OpacityProperty, 0.25, 1, 0.55);
                break;

            case CompanionState.Error:
                Shake();
                SetEyes(0.35);
                Glow.Opacity = 1;
                break;
        }
    }

    public void SetMode(OperatingMode mode)
    {
        ModeBadge.Visibility = mode == OperatingMode.Companion ? Visibility.Collapsed : Visibility.Visible;
        ModeText.Text = mode.DisplayName().ToUpperInvariant();
        ModeBadge.Background = new SolidColorBrush(mode == OperatingMode.Operator ? Argb(0xF0, 0xB91C1C) : Argb(0xF0, 0xB45309));
    }

    public void SetIndicators(bool microphoneActive, bool stopped)
    {
        MicBadge.Visibility = microphoneActive ? Visibility.Visible : Visibility.Collapsed;
        StopBadge.Visibility = stopped ? Visibility.Visible : Visibility.Collapsed;
    }

    public void FlashScreenIndicator()
    {
        ScreenBadge.Visibility = Visibility.Visible;
        _screenFlashTimer.Stop();
        _screenFlashTimer.Start();
    }

    private void ResetMotion()
    {
        CoreScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        CoreScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        CoreShift.BeginAnimation(TranslateTransform.XProperty, null);
        RingScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        RingScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        RingRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        SatelliteRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        Ring.BeginAnimation(OpacityProperty, null);
        Glow.BeginAnimation(OpacityProperty, null);

        CoreScale.ScaleX = CoreScale.ScaleY = 1;
        CoreShift.X = 0;
        RingScale.ScaleX = RingScale.ScaleY = 1;
        RingRotate.Angle = 0;
        Ring.Opacity = 0.55;
        Ring.StrokeDashArray = null;
        Glow.Opacity = 0.85;
        Satellite.Opacity = 0;
        SetEyes(1);
    }

    private void Blink()
    {
        _blinkTimer.Interval = TimeSpan.FromSeconds(3 + (_random.NextDouble() * 4));
        if (_state is CompanionState.Error or CompanionState.Thinking)
        {
            return;
        }

        var blink = new DoubleAnimation(1, 0.1, TimeSpan.FromMilliseconds(80)) { AutoReverse = true };
        LeftEyeScale.BeginAnimation(ScaleTransform.ScaleYProperty, blink);
        RightEyeScale.BeginAnimation(ScaleTransform.ScaleYProperty, blink);
    }

    private void SetEyes(double scaleY)
    {
        LeftEyeScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        RightEyeScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        LeftEyeScale.ScaleY = RightEyeScale.ScaleY = scaleY;
    }

    private void Shake()
    {
        var shake = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(480) };
        double[] offsets = [0, -5, 5, -4, 4, -2, 2, 0];
        for (int i = 0; i < offsets.Length; i++)
        {
            shake.KeyFrames.Add(new LinearDoubleKeyFrame(offsets[i], KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(i * 60))));
        }

        Timeline.SetDesiredFrameRate(shake, FrameRate);
        CoreShift.BeginAnimation(TranslateTransform.XProperty, shake);
    }

    private static void Loop(IAnimatable target, DependencyProperty property, double from, double to, double seconds, bool autoReverse = true)
    {
        var animation = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
        {
            AutoReverse = autoReverse,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = autoReverse ? new SineEase { EasingMode = EasingMode.EaseInOut } : new QuadraticEase { EasingMode = EasingMode.EaseOut },
        };
        Timeline.SetDesiredFrameRate(animation, FrameRate);
        target.BeginAnimation(property, animation);
    }

    private static void Spin(RotateTransform target, double secondsPerTurn)
    {
        var animation = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(secondsPerTurn)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(animation, FrameRate);
        target.BeginAnimation(RotateTransform.AngleProperty, animation);
    }

    private static void AnimateColor(IAnimatable target, DependencyProperty property, Color to)
    {
        var animation = new ColorAnimation(to, TimeSpan.FromMilliseconds(350));
        Timeline.SetDesiredFrameRate(animation, FrameRate);
        target.BeginAnimation(property, animation);
    }

    private static Color Rgb(int rgb) => Argb(0xFF, rgb);

    private static Color Argb(byte alpha, int rgb) =>
        Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
