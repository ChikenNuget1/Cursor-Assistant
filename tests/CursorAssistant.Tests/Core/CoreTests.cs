using CursorAssistant.Core.Desktop;
using CursorAssistant.Core.Input;

namespace CursorAssistant.Tests.Core;

public sealed class PlacementTests
{
    private static readonly MonitorDescriptor Left = new(@"\\.\DISPLAY1", new ScreenRect(0, 0, 1920, 1080), new ScreenRect(0, 0, 1920, 1040), true, 1.0);
    private static readonly MonitorDescriptor Right = new(@"\\.\DISPLAY2", new ScreenRect(1920, -200, 2560, 1440), new ScreenRect(1920, -200, 2560, 1400), false, 1.5);
    private static readonly MonitorDescriptor[] Both = [Left, Right];

    [Fact]
    public void Finds_the_monitor_under_a_point_or_the_nearest_one()
    {
        Assert.Same(Right, Placement.MonitorFor(Both, new ScreenPoint(2500, 100)));
        Assert.Same(Left, Placement.MonitorFor(Both, new ScreenPoint(-500, 500)));
        Assert.Same(Right, Placement.MonitorFor(Both, new ScreenPoint(5000, 0)));
    }

    [Fact]
    public void A_window_belongs_to_the_monitor_holding_most_of_it()
    {
        Assert.Same(Right, Placement.MonitorFor(Both, new ScreenRect(1800, 0, 800, 600)));
    }

    [Fact]
    public void Clamps_a_window_fully_into_the_work_area()
    {
        ScreenPoint p = Placement.ClampIntoWorkArea(new ScreenRect(1900, 1030, 100, 100), Left.WorkArea);

        Assert.Equal(new ScreenPoint(1820, 940), p);
    }

    [Fact]
    public void Research_goes_to_a_monitor_the_user_is_not_using()
    {
        ScreenRect gameOnLeft = new(0, 0, 1920, 1080);
        ScreenRect editorOnRight = new(2000, 0, 1200, 800);

        Assert.Same(Right, Placement.ChooseResearchMonitor(Both, gameOnLeft));
        Assert.Same(Left, Placement.ChooseResearchMonitor(Both, editorOnRight));
    }

    [Fact]
    public void Research_honours_the_users_preferred_monitor_and_copes_with_one_screen()
    {
        Assert.Same(Left, Placement.ChooseResearchMonitor(Both, new ScreenRect(0, 0, 10, 10), @"\\.\display1"));
        Assert.Same(Left, Placement.ChooseResearchMonitor([Left], new ScreenRect(0, 0, 1920, 1080)));
    }

    [Fact]
    public void Bubbles_open_towards_the_side_with_more_room()
    {
        ScreenRect orbNearRightEdge = new(1800, 500, 100, 100);
        ScreenRect orbNearLeftEdge = new(20, 500, 100, 100);

        ScreenPoint leftward = Placement.PlaceBubble(orbNearRightEdge, 300, 80, Left.WorkArea, 8);
        ScreenPoint rightward = Placement.PlaceBubble(orbNearLeftEdge, 300, 80, Left.WorkArea, 8);

        Assert.Equal(new ScreenPoint(1492, 510), leftward);
        Assert.Equal(new ScreenPoint(128, 510), rightward);
    }
}

public sealed class HotkeyGestureTests
{
    [Theory]
    [InlineData("Ctrl+Alt+Backspace", HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x08u, "Ctrl+Alt+Backspace")]
    [InlineData("ctrl + shift + f12", HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x7Bu, "Ctrl+Shift+F12")]
    [InlineData("Win+Alt+q", HotkeyModifiers.Windows | HotkeyModifiers.Alt, 0x51u, "Alt+Win+Q")]
    [InlineData("Pause", HotkeyModifiers.None, 0x13u, "Pause")]
    [InlineData("Control+Esc", HotkeyModifiers.Control, 0x1Bu, "Ctrl+Escape")]
    public void Parses_common_gestures(string text, HotkeyModifiers modifiers, uint vk, string display)
    {
        Assert.True(HotkeyGesture.TryParse(text, out HotkeyGesture gesture));
        Assert.Equal(modifiers, gesture.Modifiers);
        Assert.Equal(vk, gesture.VirtualKey);
        Assert.Equal(display, gesture.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Ctrl+A")]
    [InlineData("Hyper+A")]
    [InlineData("Ctrl+F25")]
    [InlineData("Ctrl+NotAKey")]
    public void Rejects_invalid_gestures(string text)
    {
        Assert.False(HotkeyGesture.TryParse(text, out _));
    }
}
