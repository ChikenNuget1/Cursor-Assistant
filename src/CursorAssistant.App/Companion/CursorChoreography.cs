using CursorAssistant.Core;
using CursorAssistant.Core.Desktop;

namespace CursorAssistant.App.Companion;

/// <summary>What the assistant cursor is doing, derived from the companion's state.</summary>
internal enum CursorMood
{
    /// <summary>Rests beside the orb and plays now and then.</summary>
    Idle,

    /// <summary>Comes back to the orb and pulses while the microphone is open.</summary>
    Listening,

    /// <summary>Circles slowly beside the orb.</summary>
    Thinking,

    /// <summary>Bobs beside the orb while the assistant talks.</summary>
    Speaking,

    /// <summary>Scans from side to side while the assistant searches the web.</summary>
    Searching,

    /// <summary>Stays where a task pointed it.</summary>
    Working,

    /// <summary>Stays still while the user decides on an approval.</summary>
    Waiting,

    /// <summary>Grey and motionless beside the orb (emergency stop or error).</summary>
    Stopped,
}

/// <summary>Short animations the cursor plays in place, without moving its window.</summary>
internal enum CursorGesture
{
    Hop,
    Stretch,
    Wiggle,
}

internal abstract record CursorStep;

/// <summary>Glide to <paramref name="To"/>, curving through <paramref name="Via"/> when it is set.</summary>
internal sealed record GlideStep(ScreenPoint To, TimeSpan Duration, ScreenPoint? Via = null) : CursorStep;

internal sealed record PauseStep(TimeSpan Duration) : CursorStep;

/// <summary>One full turn around <paramref name="Center"/>, starting and ending where the cursor is.</summary>
internal sealed record LoopStep(ScreenPoint Center, TimeSpan Duration, bool Clockwise) : CursorStep;

internal sealed record GestureStep(CursorGesture Gesture) : CursorStep;

internal sealed record CursorMove(string Name, IReadOnlyList<CursorStep> Steps);

/// <summary>
/// Where the cursor lives: the companion's bounds, the work area of its monitor, and the speech
/// bubble while one is showing, in physical pixels.
/// </summary>
internal sealed record CursorStage(ScreenRect Companion, ScreenRect WorkArea, double Scale, ScreenRect? Bubble = null)
{
    /// <summary>The spot beside the orb where the cursor rests.</summary>
    public ScreenPoint Home => CursorChoreography.Home(this);

    /// <summary>Where the arrow tip may go so the whole cursor stays inside the work area.</summary>
    public ScreenRect Area => CursorChoreography.HotspotArea(WorkArea, Scale);
}

/// <summary>
/// Plans what the assistant cursor does on its own. Every move stays on the companion's monitor,
/// inside its work area, and ends back beside the orb. Nothing here moves the user's pointer: the
/// user's pointer position is only read, and only when screen awareness is on.
/// </summary>
internal static class CursorChoreography
{
    /// <summary>The cursor window is 64 x 56 DIPs with the arrow tip at (14, 14).</summary>
    public const double WindowWidthDip = 64;

    public const double WindowHeightDip = 56;

    public const double HotspotDip = 14;

    public static CursorMood MoodFor(CompanionState shown, bool stopped) => stopped ? CursorMood.Stopped : shown switch
    {
        CompanionState.Listening => CursorMood.Listening,
        CompanionState.Thinking => CursorMood.Thinking,
        CompanionState.Speaking => CursorMood.Speaking,
        CompanionState.Browsing => CursorMood.Searching,
        CompanionState.Acting => CursorMood.Working,
        CompanionState.AwaitingConfirmation => CursorMood.Waiting,
        CompanionState.Error => CursorMood.Stopped,
        _ => CursorMood.Idle,
    };

    /// <summary>
    /// Moods during which the cursor keeps pointing where a task sent it (between steps of a task and
    /// while an approval is open), instead of going straight back to the orb.
    /// </summary>
    public static bool HoldsTaskPosition(CursorMood mood) =>
        mood is CursorMood.Thinking or CursorMood.Searching or CursorMood.Working or CursorMood.Waiting;

    public static ScreenRect HotspotArea(ScreenRect workArea, double scale)
    {
        int left = workArea.X + Px(HotspotDip, scale);
        int top = workArea.Y + Px(HotspotDip, scale);
        int right = workArea.Right - Px(WindowWidthDip - HotspotDip, scale);
        int bottom = workArea.Bottom - Px(WindowHeightDip - HotspotDip, scale);
        return ScreenRect.FromEdges(left, top, Math.Max(left + 1, right), Math.Max(top + 1, bottom));
    }

    public static ScreenPoint Clamp(ScreenPoint point, ScreenRect area) =>
        new(Math.Clamp(point.X, area.X, area.Right - 1), Math.Clamp(point.Y, area.Y, area.Bottom - 1));

    /// <summary>
    /// Beside the orb, level with its upper half, on the side facing the middle of the screen (where
    /// there is room to play). The arrow and its tag sit just clear of the orb's face. The speech
    /// bubble opens on that same side, so while one is showing there the cursor perches on top of
    /// the orb instead, out of the way of the text.
    /// </summary>
    public static ScreenPoint Home(CursorStage stage)
    {
        ScreenPoint beside = Home(stage, OpenSide(stage));
        return stage.Bubble is { } bubble && Footprint(beside, stage.Scale).IntersectionArea(bubble) > 0
            ? Clamp(new ScreenPoint(stage.Companion.Center.X - Px(16, stage.Scale), stage.Companion.Y - Px(8, stage.Scale)), stage.Area)
            : beside;
    }

    /// <summary>What the arrow and its "AI" tag cover when the arrow tip is at <paramref name="tip"/>.</summary>
    public static ScreenRect Footprint(ScreenPoint tip, double scale) =>
        new(tip.X - Px(1, scale), tip.Y - Px(1, scale), Px(34, scale), Px(33, scale));

    /// <summary>+1 when there is more room to the right of the orb, -1 when there is more to the left.</summary>
    public static int OpenSide(CursorStage stage) =>
        stage.Companion.Center.X > stage.WorkArea.Center.X ? -1 : 1;

    /// <summary>+1 when there is more room below the orb, -1 when there is more above.</summary>
    public static int OpenVertical(CursorStage stage) =>
        stage.Companion.Center.Y > stage.WorkArea.Center.Y ? -1 : 1;

    public static TimeSpan TravelTime(ScreenPoint from, ScreenPoint to, double scale)
    {
        double dips = Distance(from, to) / Math.Max(0.5, scale);
        return TimeSpan.FromMilliseconds(Math.Clamp(260 + (dips * 4.5), 300, 1400));
    }

    /// <summary>Picks the next thing to do while idle.</summary>
    /// <param name="userPointer">The user's pointer, or null when the cursor may not look at it.</param>
    public static CursorMove NextIdleMove(CursorStage stage, ScreenPoint? userPointer, Random random)
    {
        var options = new List<(int Weight, Func<CursorMove?> Plan)>
        {
            (34, () => Wander(stage, random)),
            (16, () => Twirl(stage, random)),
            (12, () => HopOver(stage, random)),
            (12, () => InPlace("stretch", CursorGesture.Stretch, random)),
            (8, () => InPlace("wiggle", CursorGesture.Wiggle, random)),
        };

        if (userPointer is { } pointer && CanGlanceAt(stage, pointer))
        {
            options.Add((24, () => Glance(stage, pointer, random)));
        }

        int pick = random.Next(options.Sum(o => o.Weight));
        foreach ((int weight, Func<CursorMove?> plan) in options)
        {
            if (pick < weight)
            {
                return plan() ?? Wander(stage, random);
            }

            pick -= weight;
        }

        return Wander(stage, random);
    }

    /// <summary>Short trips away from the orb, into the open part of the screen, and back.</summary>
    public static CursorMove Wander(CursorStage stage, Random random)
    {
        ScreenPoint home = stage.Home;
        ScreenRect area = stage.Area;
        double inward = Math.Atan2(stage.WorkArea.Center.Y - home.Y, stage.WorkArea.Center.X - home.X);
        var steps = new List<CursorStep>();
        ScreenPoint from = home;
        int hops = random.NextDouble() < 0.4 ? 2 : 1;
        for (int i = 0; i < hops; i++)
        {
            double angle = inward + Between(random, -1.2, 1.2);
            double reach = Between(random, 50, 130) * stage.Scale;
            ScreenPoint to = Clamp(Offset(home, angle, reach), area);
            steps.Add(new GlideStep(to, TravelTime(from, to, stage.Scale) * 1.3, Bend(from, to, Between(random, 0.12, 0.3) * Sign(random), area)));
            steps.Add(new PauseStep(Seconds(random, 0.5, 1.5)));
            from = to;
        }

        steps.Add(new GlideStep(home, TravelTime(from, home, stage.Scale) * 1.3, Bend(from, home, Between(random, 0.1, 0.25) * Sign(random), area)));
        return new CursorMove("wander", steps);
    }

    /// <summary>A little loop-the-loop next to the orb.</summary>
    public static CursorMove? Twirl(CursorStage stage, Random random)
    {
        ScreenPoint home = stage.Home;
        int radius = Px(Between(random, 14, 24), stage.Scale);
        int side = OpenSide(stage);
        int vertical = OpenVertical(stage);
        ScreenPoint[] centers =
        [
            new(home.X, home.Y + (vertical * radius)),
            new(home.X + (side * radius), home.Y),
            new(home.X, home.Y - (vertical * radius)),
        ];

        foreach (ScreenPoint center in centers)
        {
            if (CircleFits(center, radius, stage.Area))
            {
                return new CursorMove("twirl",
                [
                    new LoopStep(center, Seconds(random, 1.1, 1.7), random.NextDouble() < 0.5),
                    new GestureStep(CursorGesture.Hop),
                ]);
            }
        }

        return null;
    }

    /// <summary>Jumps over the top of the orb to its other side, looks around, and jumps back.</summary>
    public static CursorMove? HopOver(CursorStage stage, Random random)
    {
        ScreenPoint home = stage.Home;
        ScreenPoint other = BesideOrb(stage, -OpenSide(stage));
        ScreenRect area = stage.Area;
        if (Clamp(other, area) != other)
        {
            return null; // The orb is against the edge of the screen; there is no room on that side.
        }

        int lift = Px(60, stage.Scale);
        int topY = stage.Companion.Y - lift;
        if (topY < area.Y)
        {
            topY = stage.Companion.Bottom + lift; // Room only below the orb: go under it instead.
        }

        var via = Clamp(new ScreenPoint((home.X + other.X) / 2, topY), area);
        TimeSpan jump = TimeSpan.FromMilliseconds(Between(random, 850, 1150));
        return new CursorMove("hop over",
        [
            new GlideStep(other, jump, via),
            new GestureStep(CursorGesture.Hop),
            new PauseStep(Seconds(random, 1.2, 2.6)),
            new GlideStep(home, jump, via),
        ]);
    }

    /// <summary>Drifts part of the way towards the user's pointer, as if to see what they are doing.</summary>
    public static CursorMove Glance(CursorStage stage, ScreenPoint pointer, Random random)
    {
        ScreenPoint home = stage.Home;
        double distance = Distance(home, pointer);
        double reach = Math.Min(distance * 0.35, 180 * stage.Scale);
        double angle = Math.Atan2(pointer.Y - home.Y, pointer.X - home.X);
        ScreenPoint to = Clamp(Offset(home, angle, reach), stage.Area);

        var steps = new List<CursorStep>
        {
            new GlideStep(to, TravelTime(home, to, stage.Scale) * 1.2, Bend(home, to, 0.15 * Sign(random), stage.Area)),
            new PauseStep(Seconds(random, 0.9, 1.8)),
        };
        if (random.NextDouble() < 0.35)
        {
            steps.Add(new GestureStep(CursorGesture.Wiggle));
        }

        steps.Add(new GlideStep(home, TravelTime(to, home, stage.Scale) * 1.4, Bend(to, home, 0.12 * Sign(random), stage.Area)));
        return new CursorMove("glance", steps);
    }

    /// <summary>Only pointers on the companion's monitor and not right next to the orb are worth a look.</summary>
    public static bool CanGlanceAt(CursorStage stage, ScreenPoint pointer) =>
        stage.WorkArea.Contains(pointer) && Distance(stage.Home, pointer) > 140 * stage.Scale;

    /// <summary>A slow circle above the orb while the assistant thinks.</summary>
    public static CursorMove Ponder(CursorStage stage)
    {
        ScreenPoint home = stage.Home;
        int radius = Px(9, stage.Scale);
        int vertical = OpenVertical(stage);
        var center = new ScreenPoint(home.X, home.Y + (vertical * radius));
        if (!CircleFits(center, radius, stage.Area))
        {
            center = new ScreenPoint(home.X, home.Y - (vertical * radius));
        }

        return new CursorMove("ponder", [new LoopStep(center, TimeSpan.FromSeconds(1.8), Clockwise: true)]);
    }

    /// <summary>Side to side beside the orb, like eyes reading lines, while the assistant searches the web.</summary>
    public static CursorMove Scan(CursorStage stage)
    {
        ScreenPoint home = stage.Home;
        int reach = Px(16, stage.Scale);
        int side = OpenSide(stage);
        ScreenPoint far = Clamp(new ScreenPoint(home.X + (side * reach * 2), home.Y), stage.Area);
        ScreenPoint lower = Clamp(new ScreenPoint(home.X, home.Y + Px(5, stage.Scale)), stage.Area);
        return new CursorMove("scan",
        [
            new GlideStep(far, TimeSpan.FromMilliseconds(650)),
            new PauseStep(TimeSpan.FromMilliseconds(180)),
            new GlideStep(lower, TimeSpan.FromMilliseconds(380)),
            new PauseStep(TimeSpan.FromMilliseconds(120)),
            new GlideStep(home, TimeSpan.FromMilliseconds(200)),
        ]);
    }

    /// <summary>Every point the cursor's arrow tip passes through on a move, sampled; used by tests.</summary>
    public static IEnumerable<ScreenPoint> Trace(ScreenPoint start, CursorMove move, int samplesPerStep = 24)
    {
        ScreenPoint at = start;
        foreach (CursorStep step in move.Steps)
        {
            switch (step)
            {
                case GlideStep glide:
                    for (int i = 1; i <= samplesPerStep; i++)
                    {
                        yield return Bezier(at, glide.Via ?? Mid(at, glide.To), glide.To, i / (double)samplesPerStep);
                    }

                    at = glide.To;
                    break;
                case LoopStep loop:
                    for (int i = 1; i <= samplesPerStep; i++)
                    {
                        yield return OnLoop(at, loop.Center, loop.Clockwise, i / (double)samplesPerStep);
                    }

                    break;
            }
        }
    }

    /// <summary>A point on a quadratic Bézier curve.</summary>
    public static ScreenPoint Bezier(ScreenPoint from, ScreenPoint via, ScreenPoint to, double t)
    {
        double u = 1 - t;
        return new ScreenPoint(
            (int)Math.Round((u * u * from.X) + (2 * u * t * via.X) + (t * t * to.X)),
            (int)Math.Round((u * u * from.Y) + (2 * u * t * via.Y) + (t * t * to.Y)));
    }

    /// <summary>The point a fraction <paramref name="t"/> of a full turn around <paramref name="center"/>.</summary>
    public static ScreenPoint OnLoop(ScreenPoint start, ScreenPoint center, bool clockwise, double t)
    {
        double radius = Distance(start, center);
        double angle = Math.Atan2(start.Y - center.Y, start.X - center.X) + ((clockwise ? 1 : -1) * t * 2 * Math.PI);
        return Offset(center, angle, radius);
    }

    public static double Distance(ScreenPoint a, ScreenPoint b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    private static ScreenPoint Home(CursorStage stage, int side) => Clamp(BesideOrb(stage, side), stage.Area);

    /// <summary>Level with the orb's upper half, the arrow and its tag just clear of the orb's face.</summary>
    private static ScreenPoint BesideOrb(CursorStage stage, int side)
    {
        ScreenRect orb = stage.Companion;
        int x = side < 0
            ? orb.X + (int)Math.Round(orb.Width * 0.2) - Px(32, stage.Scale)
            : orb.X + (int)Math.Round(orb.Width * 0.8);
        int y = orb.Y + (int)Math.Round(orb.Height * 0.28);
        return new ScreenPoint(x, y);
    }

    /// <summary>A control point that bends the path from <paramref name="from"/> to <paramref name="to"/> sideways.</summary>
    private static ScreenPoint Bend(ScreenPoint from, ScreenPoint to, double amount, ScreenRect area)
    {
        ScreenPoint mid = Mid(from, to);
        double dx = to.X - from.X;
        double dy = to.Y - from.Y;
        return Clamp(new ScreenPoint((int)Math.Round(mid.X - (dy * amount)), (int)Math.Round(mid.Y + (dx * amount))), area);
    }

    private static bool CircleFits(ScreenPoint center, int radius, ScreenRect area) =>
        center.X - radius >= area.X && center.X + radius < area.Right && center.Y - radius >= area.Y && center.Y + radius < area.Bottom;

    private static CursorMove InPlace(string name, CursorGesture gesture, Random random) =>
        new(name, [new GestureStep(gesture), new PauseStep(Seconds(random, 0.3, 0.8))]);

    private static ScreenPoint Offset(ScreenPoint from, double angle, double distance) =>
        new((int)Math.Round(from.X + (Math.Cos(angle) * distance)), (int)Math.Round(from.Y + (Math.Sin(angle) * distance)));

    private static ScreenPoint Mid(ScreenPoint a, ScreenPoint b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    private static int Px(double dips, double scale) => (int)Math.Round(dips * scale);

    private static double Between(Random random, double min, double max) => min + (random.NextDouble() * (max - min));

    private static TimeSpan Seconds(Random random, double min, double max) => TimeSpan.FromSeconds(Between(random, min, max));

    private static int Sign(Random random) => random.NextDouble() < 0.5 ? -1 : 1;
}
