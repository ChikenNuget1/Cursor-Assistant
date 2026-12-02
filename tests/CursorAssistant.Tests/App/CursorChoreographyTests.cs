using CursorAssistant.App.Companion;
using CursorAssistant.Core;
using CursorAssistant.Core.Desktop;

namespace CursorAssistant.Tests.App;

public sealed class CursorChoreographyTests
{
    private static readonly ScreenRect Landscape = new(0, 0, 2560, 1392);
    private static readonly ScreenRect Portrait = new(-1080, -487, 1080, 1872);

    /// <summary>Default placement: bottom-right corner, 28 px from the edges.</summary>
    private static readonly CursorStage BottomRight = Stage(Landscape, 2560 - 120 - 28, 1392 - 120 - 28);

    public static TheoryData<string> Stages => [.. AllStages().Keys];

    private static Dictionary<string, CursorStage> AllStages() => new()
    {
        ["bottom right"] = BottomRight,
        ["bottom left"] = Stage(Landscape, 28, 1392 - 148),
        ["top left corner"] = Stage(Landscape, 0, 0),
        ["flush right"] = Stage(Landscape, 2560 - 120, 600),
        ["middle"] = Stage(Landscape, 1220, 640),
        ["portrait at 150%"] = new CursorStage(new ScreenRect(-1080 + 1080 - 180 - 42, -487 + 1872 - 180 - 42, 180, 180), Portrait, 1.5),
        ["portrait top left"] = new CursorStage(new ScreenRect(-1080, -487, 180, 180), Portrait, 1.5),
    };

    private static CursorStage Stage(ScreenRect workArea, int x, int y, double scale = 1.0) =>
        new(new ScreenRect(x, y, (int)(120 * scale), (int)(120 * scale)), workArea, scale);

    [Theory]
    [InlineData(CompanionState.Idle, "Idle")]
    [InlineData(CompanionState.Listening, "Listening")]
    [InlineData(CompanionState.Thinking, "Thinking")]
    [InlineData(CompanionState.Speaking, "Speaking")]
    [InlineData(CompanionState.Browsing, "Searching")]
    [InlineData(CompanionState.Acting, "Working")]
    [InlineData(CompanionState.AwaitingConfirmation, "Waiting")]
    [InlineData(CompanionState.Error, "Stopped")]
    public void The_cursor_follows_what_the_companion_is_doing(CompanionState shown, string expected)
    {
        Assert.Equal(Enum.Parse<CursorMood>(expected), CursorChoreography.MoodFor(shown, stopped: false));
        Assert.Equal(CursorMood.Stopped, CursorChoreography.MoodFor(shown, stopped: true));
    }

    [Fact]
    public void It_stays_at_a_task_target_only_while_the_task_is_going_on()
    {
        CursorMood[] holding = [CursorMood.Thinking, CursorMood.Searching, CursorMood.Working, CursorMood.Waiting];

        foreach (CursorMood mood in Enum.GetValues<CursorMood>())
        {
            Assert.Equal(holding.Contains(mood), CursorChoreography.HoldsTaskPosition(mood));
        }
    }

    [Fact]
    public void It_rests_beside_the_orb_on_the_side_facing_the_middle_of_the_screen()
    {
        ScreenRect orb = BottomRight.Companion;
        ScreenPoint home = BottomRight.Home;
        Assert.True(home.X + 32 <= orb.X + 27, $"Home {home} should be left of the orb's face.");
        Assert.InRange(home.Y, orb.Y, orb.Y + (orb.Height / 2));

        CursorStage left = Stage(Landscape, 28, 1392 - 148);
        Assert.True(left.Home.X >= left.Companion.X + 93, $"Home {left.Home} should be right of the orb's face.");
    }

    [Fact]
    public void It_perches_on_top_of_the_orb_while_a_speech_bubble_is_open_on_its_side()
    {
        ScreenRect orb = BottomRight.Companion;
        var bubble = new ScreenRect(orb.X - 2 - 300, orb.Center.Y - 40, 300, 80);
        CursorStage talking = BottomRight with { Bubble = bubble };

        ScreenPoint perch = talking.Home;

        Assert.Equal(0, CursorChoreography.Footprint(perch, 1.0).IntersectionArea(bubble));
        Assert.True(CursorChoreography.Footprint(perch, 1.0).Bottom <= orb.Y + 27, "The perch should stay above the orb's face.");
        Assert.True(talking.Area.Contains(perch));

        // A bubble somewhere else does not move it.
        Assert.Equal(BottomRight.Home, (BottomRight with { Bubble = new ScreenRect(100, 100, 300, 80) }).Home);
        Assert.True(CursorChoreography.Footprint(BottomRight.Home, 1.0).IntersectionArea(bubble) > 0, "Without moving, it would cover the bubble.");
    }

    [Theory]
    [MemberData(nameof(Stages))]
    public void Its_resting_spot_is_always_on_screen(string name)
    {
        CursorStage stage = AllStages()[name];

        Assert.True(stage.Area.Contains(stage.Home), $"{name}: home {stage.Home} is outside {stage.Area}.");
        Assert.True(stage.WorkArea.Covers(stage.Area));
    }

    [Theory]
    [MemberData(nameof(Stages))]
    public void Every_idle_move_stays_on_the_companions_monitor_and_ends_back_beside_the_orb(string name)
    {
        CursorStage stage = AllStages()[name];
        var pointer = new ScreenPoint(stage.WorkArea.X + 40, stage.WorkArea.Y + 40);
        var seen = new HashSet<string>();

        for (int seed = 0; seed < 400; seed++)
        {
            CursorMove move = CursorChoreography.NextIdleMove(stage, seed % 2 == 0 ? pointer : null, new Random(seed));
            seen.Add(move.Name);

            AssertStaysInside(stage, move, $"{name}, seed {seed}");
            Assert.Equal(stage.Home, EndOf(stage.Home, move));
        }

        Assert.Contains("wander", seen);
        Assert.Contains("stretch", seen);
    }

    [Theory]
    [MemberData(nameof(Stages))]
    public void Thinking_and_searching_stay_near_the_orb(string name)
    {
        CursorStage stage = AllStages()[name];

        foreach (CursorMove move in new[] { CursorChoreography.Ponder(stage), CursorChoreography.Scan(stage) })
        {
            Assert.Equal(stage.Home, EndOf(stage.Home, move));
            Assert.All(CursorChoreography.Trace(stage.Home, move), p =>
                Assert.True(CursorChoreography.Distance(p, stage.Home) <= 40 * stage.Scale, $"{move.Name} strays to {p}."));
        }
    }

    [Fact]
    public void Wandering_stays_close_to_the_orb()
    {
        for (int seed = 0; seed < 200; seed++)
        {
            CursorMove move = CursorChoreography.Wander(BottomRight, new Random(seed));

            Assert.All(CursorChoreography.Trace(BottomRight.Home, move), p =>
                Assert.True(CursorChoreography.Distance(p, BottomRight.Home) <= 135, $"Seed {seed} wanders to {p}."));
        }
    }

    [Fact]
    public void It_glances_only_part_of_the_way_towards_the_users_pointer()
    {
        var pointer = new ScreenPoint(400, 300);
        double toPointer = CursorChoreography.Distance(BottomRight.Home, pointer);

        for (int seed = 0; seed < 100; seed++)
        {
            CursorMove glance = CursorChoreography.Glance(BottomRight, pointer, new Random(seed));

            double furthest = CursorChoreography.Trace(BottomRight.Home, glance).Max(p => CursorChoreography.Distance(p, BottomRight.Home));
            Assert.InRange(furthest, 60, Math.Min(toPointer * 0.35, 180) + 2);
        }
    }

    [Fact]
    public void It_never_looks_at_a_pointer_it_was_not_given_or_one_on_another_monitor()
    {
        var otherMonitor = new ScreenPoint(-500, 300);
        var besideTheOrb = new ScreenPoint(BottomRight.Home.X - 50, BottomRight.Home.Y);

        for (int seed = 0; seed < 300; seed++)
        {
            Assert.NotEqual("glance", CursorChoreography.NextIdleMove(BottomRight, null, new Random(seed)).Name);
            Assert.NotEqual("glance", CursorChoreography.NextIdleMove(BottomRight, otherMonitor, new Random(seed)).Name);
            Assert.NotEqual("glance", CursorChoreography.NextIdleMove(BottomRight, besideTheOrb, new Random(seed)).Name);
        }

        Assert.Contains(Enumerable.Range(0, 300), seed =>
            CursorChoreography.NextIdleMove(BottomRight, new ScreenPoint(400, 300), new Random(seed)).Name == "glance");
    }

    [Fact]
    public void It_only_hops_over_the_orb_when_there_is_room_on_the_other_side()
    {
        CursorMove? hop = CursorChoreography.HopOver(BottomRight, new Random(1));
        Assert.NotNull(hop);
        Assert.True(CursorChoreography.Trace(BottomRight.Home, hop).Min(p => p.Y) < BottomRight.Companion.Y + 27, "It should arc over the orb's face.");

        Assert.Null(CursorChoreography.HopOver(AllStages()["flush right"], new Random(1)));
    }

    [Fact]
    public void Trips_take_longer_the_further_they_go_within_limits()
    {
        var home = new ScreenPoint(100, 100);

        Assert.Equal(TimeSpan.FromMilliseconds(300), CursorChoreography.TravelTime(home, home, 1.0));
        Assert.True(CursorChoreography.TravelTime(home, new ScreenPoint(200, 100), 1.0) < CursorChoreography.TravelTime(home, new ScreenPoint(300, 100), 1.0));
        Assert.Equal(TimeSpan.FromMilliseconds(1400), CursorChoreography.TravelTime(home, new ScreenPoint(3000, 2000), 1.0));
    }

    private static void AssertStaysInside(CursorStage stage, CursorMove move, string label)
    {
        foreach (CursorStep step in move.Steps)
        {
            if (step is GlideStep { Via: { } via })
            {
                Assert.True(stage.Area.Contains(via), $"{label}: {move.Name} curves through {via}, outside {stage.Area}.");
            }
        }

        foreach (ScreenPoint point in CursorChoreography.Trace(stage.Home, move))
        {
            Assert.True(stage.Area.Contains(point), $"{label}: {move.Name} goes to {point}, outside {stage.Area}.");
        }
    }

    private static ScreenPoint EndOf(ScreenPoint start, CursorMove move) =>
        move.Steps.OfType<GlideStep>().LastOrDefault()?.To ?? start;
}
