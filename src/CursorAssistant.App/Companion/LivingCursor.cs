using CursorAssistant.Core.Desktop;

namespace CursorAssistant.App.Companion;

/// <summary>
/// Gives the assistant cursor a life of its own. It rests beside the orb whenever the companion is
/// shown, breathes, and now and then wanders, twirls, hops over the orb or glances towards the user's
/// pointer. It reacts to what the assistant is doing (listening, thinking, speaking, searching),
/// stays where a task points it until the task is over, dozes when the user has been away for a
/// while, keeps still during fullscreen apps, and goes grey and motionless on an emergency stop.
/// </summary>
/// <remarks>
/// Everything here is presentation in the broker's UI thread. The cursor is a click-through overlay:
/// it never moves the user's pointer and never sends input. The user's pointer position is read only
/// when the caller allows it (screen awareness on).
/// </remarks>
internal sealed class LivingCursor : IDisposable
{
    private static readonly TimeSpan Linger = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan TaskHold = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DozeAfter = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan TaskGlide = TimeSpan.FromMilliseconds(600);

    private readonly AssistantCursorWindow _window;
    private readonly Func<CursorStage?> _stage;
    private readonly Func<ScreenPoint?> _userPointer;
    private readonly Func<TimeSpan> _userIdleFor;
    private readonly Random _random = new();

    private CursorMood _mood = CursorMood.Idle;
    private bool _enabled = true;
    private bool _playful = true;
    private bool _quiet;
    private bool _dim;
    private bool _away;
    private long _lastPointedAt;
    private double _presence = -1;
    private CancellationTokenSource? _behaviour;
    private bool _disposed;

    /// <param name="window">The cursor overlay.</param>
    /// <param name="stage">Where the cursor lives, or null while the companion is hidden.</param>
    /// <param name="userPointer">The user's pointer, or null when the cursor may not look at it.</param>
    /// <param name="userIdleFor">How long since the user last pressed a key or moved the mouse.</param>
    public LivingCursor(AssistantCursorWindow window, Func<CursorStage?> stage, Func<ScreenPoint?> userPointer, Func<TimeSpan> userIdleFor)
    {
        _window = window;
        _stage = stage;
        _userPointer = userPointer;
        _userIdleFor = userIdleFor;
    }

    public CursorMood Mood => _mood;

    public bool IsShown => _enabled && !_disposed && _stage() is not null;

    private double Presence => _dim ? 0.35 : 1.0;

    /// <summary>Turns the cursor on or off, and its idle play.</summary>
    public void Configure(bool enabled, bool playful)
    {
        if (enabled == _enabled && playful == _playful)
        {
            return;
        }

        _enabled = enabled;
        _playful = playful;
        Restart();
    }

    public void SetMood(CursorMood mood)
    {
        if (mood == _mood)
        {
            return;
        }

        _mood = mood;
        Restart();
    }

    /// <summary>A fullscreen app is in front on the companion's monitor: keep still, and dim if asked.</summary>
    public void SetQuiet(bool quiet, bool dim)
    {
        if (quiet == _quiet && dim == _dim)
        {
            return;
        }

        _quiet = quiet;
        _dim = dim;
        Restart();
    }

    /// <summary>The companion moved, was shown or hidden, or the displays changed.</summary>
    public void Refresh() => Restart();

    public void KeepOnTop() => _window.KeepOnTop();

    /// <summary>Glides to where a task is about to act, and stays there until the task is over.</summary>
    public async Task PointAtAsync(ScreenPoint point, CancellationToken cancellationToken, TimeSpan? duration = null)
    {
        if (!IsShown || _mood == CursorMood.Stopped)
        {
            return;
        }

        CancelBehaviour();
        if (!_window.IsShowing)
        {
            Restart();
            CancelBehaviour();
        }

        _away = true;
        _lastPointedAt = Environment.TickCount64;
        try
        {
            await _window.GlideToAsync(point, duration ?? TaskGlide, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }

        _lastPointedAt = Environment.TickCount64;
        StartBehaviour();
    }

    /// <summary>A click ripple where the cursor is; keeps it at the task's target a little longer.</summary>
    public void Pulse()
    {
        if (IsShown && _window.IsShowing && _mood != CursorMood.Stopped)
        {
            _window.PulseClick();
            if (_away)
            {
                _lastPointedAt = Environment.TickCount64;
            }
        }
    }

    /// <summary>Ends a task's hold and glides back to the orb.</summary>
    public void ReturnHome()
    {
        _lastPointedAt = 0;
        StartBehaviour();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelBehaviour();
        _window.Close();
    }

    private void Restart()
    {
        CancelBehaviour();
        if (_disposed)
        {
            return;
        }

        if (!_enabled || _stage() is not { } stage)
        {
            _away = false;
            _presence = -1;
            _window.HideCursor();
            return;
        }

        _window.SetLook(LookFor(_mood));
        _window.SetBob(_mood == CursorMood.Speaking);
        if (_window.IsShowing)
        {
            if (_presence != Presence)
            {
                _presence = Presence;
                _window.FadeTo(Presence);
            }
        }
        else
        {
            _away = false;
            _presence = Presence;
            _window.Appear(stage.Home, Presence);
            if (_mood != CursorMood.Stopped)
            {
                _window.Play(CursorGesture.Hop);
            }
        }

        StartBehaviour();
    }

    private void StartBehaviour()
    {
        CancelBehaviour();
        if (_disposed || !_enabled || !_window.IsShowing)
        {
            return;
        }

        var behaviour = new CancellationTokenSource();
        _behaviour = behaviour;
        _ = RunAsync(_mood, behaviour.Token);
    }

    private void CancelBehaviour()
    {
        // Not disposed: the cancelled behaviour may still be finishing an await on its token.
        _behaviour?.Cancel();
        _behaviour = null;
    }

    private async Task RunAsync(CursorMood mood, CancellationToken token)
    {
        try
        {
            switch (mood)
            {
                case CursorMood.Stopped:
                    _away = false;
                    if (_stage() is { } stage)
                    {
                        _window.JumpTo(stage.Home);
                    }

                    break;

                case CursorMood.Working or CursorMood.Waiting:
                    await ReturnWhenFreeAsync(TaskHold, token);
                    break;

                case CursorMood.Thinking:
                    await ReturnWhenFreeAsync(TaskHold, token);
                    await RepeatAsync(CursorChoreography.Ponder, token);
                    break;

                case CursorMood.Searching:
                    await ReturnWhenFreeAsync(TaskHold, token);
                    await RepeatAsync(CursorChoreography.Scan, token);
                    break;

                case CursorMood.Listening:
                    await ReturnWhenFreeAsync(TimeSpan.Zero, token);
                    await _window.PlayAsync(CursorGesture.Hop, token);
                    while (true)
                    {
                        _window.ListenPulse();
                        await Task.Delay(TimeSpan.FromSeconds(1.6), token);
                    }

                case CursorMood.Speaking:
                    await ReturnWhenFreeAsync(Linger, token);
                    break;

                default:
                    await ReturnWhenFreeAsync(Linger, token);
                    await PlayWhileIdleAsync(token);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// If a task sent the cursor somewhere, waits until <paramref name="hold"/> has passed since it
    /// last pointed or clicked, then glides back to the orb.
    /// </summary>
    private async Task ReturnWhenFreeAsync(TimeSpan hold, CancellationToken token)
    {
        if (_away)
        {
            TimeSpan waited = TimeSpan.FromMilliseconds(Environment.TickCount64 - _lastPointedAt);
            if (waited < hold)
            {
                await Task.Delay(hold - waited, token);
            }
        }

        if (_stage() is not { } stage)
        {
            return;
        }

        _away = false;
        ScreenPoint home = stage.Home;
        ScreenPoint at = _window.Position;
        if (CursorChoreography.Distance(at, home) <= 2)
        {
            return;
        }

        // A short hop up and over on longer trips. Ease-out starts fast, so while the user drags the
        // orb (each move restarts this) the cursor trails just behind it.
        ScreenPoint? via = CursorChoreography.Distance(at, home) > 120 * stage.Scale
            ? CursorChoreography.Clamp(new ScreenPoint((at.X + home.X) / 2, Math.Min(at.Y, home.Y) - (int)(30 * stage.Scale)), stage.Area)
            : null;
        await _window.GlideToAsync(home, CursorChoreography.TravelTime(at, home, stage.Scale), token, via);
    }

    private async Task RepeatAsync(Func<CursorStage, CursorMove> plan, CancellationToken token)
    {
        while (_stage() is { } stage)
        {
            if (_quiet)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), token);
                continue;
            }

            await PerformAsync(plan(stage), token);
        }
    }

    private async Task PlayWhileIdleAsync(CancellationToken token)
    {
        await Task.Delay(Seconds(3, 6), token);
        while (true)
        {
            if (!_playful || _quiet)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token);
                continue;
            }

            if (_userIdleFor() >= DozeAfter)
            {
                await DozeAsync(token);
                await Task.Delay(Seconds(2, 4), token);
                continue;
            }

            if (_stage() is not { } stage)
            {
                return;
            }

            await PerformAsync(CursorChoreography.NextIdleMove(stage, _userPointer(), _random), token);
            await Task.Delay(Seconds(7, 16), token);
        }
    }

    /// <summary>Nods off until the user is back, then perks up.</summary>
    private async Task DozeAsync(CancellationToken token)
    {
        _window.SetLook(CursorLook.Sleepy);
        try
        {
            while (_userIdleFor() >= DozeAfter)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
        }
        finally
        {
            if (_window.IsShowing)
            {
                _window.SetLook(LookFor(_mood));
            }
        }

        await _window.PlayAsync(CursorGesture.Hop, token);
    }

    private async Task PerformAsync(CursorMove move, CancellationToken token)
    {
        foreach (CursorStep step in move.Steps)
        {
            switch (step)
            {
                case GlideStep glide:
                    await _window.GlideToAsync(glide.To, glide.Duration, token, glide.Via, easeInOut: true);
                    break;
                case LoopStep loop:
                    await _window.LoopAsync(loop.Center, loop.Duration, loop.Clockwise, token);
                    break;
                case GestureStep gesture:
                    await _window.PlayAsync(gesture.Gesture, token);
                    break;
                case PauseStep pause:
                    await Task.Delay(pause.Duration, token);
                    break;
            }
        }
    }

    private static CursorLook LookFor(CursorMood mood) => mood switch
    {
        CursorMood.Stopped => CursorLook.Stopped,
        CursorMood.Working or CursorMood.Searching or CursorMood.Thinking => CursorLook.Busy,
        _ => CursorLook.Normal,
    };

    private TimeSpan Seconds(double min, double max) => TimeSpan.FromSeconds(min + (_random.NextDouble() * (max - min)));
}
