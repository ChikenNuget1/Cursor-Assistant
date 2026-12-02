using CursorAssistant.App.Executors;
using CursorAssistant.App.Platform;
using CursorAssistant.Core.Desktop;
using CursorAssistant.Vision;

namespace CursorAssistant.Tests.App;

public sealed class InteractionSessionTests
{
    private static readonly WindowInfo Notepad = Window(0x1001, 40, "notepad");
    private static readonly WindowInfo Paint = Window(0x2002, 41, "mspaint");

    [Fact]
    public void Elements_need_a_reading_first()
    {
        (UiElementRef? element, string? problem) = new InteractionSession().ResolveElement("#1", Notepad);

        Assert.Null(element);
        Assert.Contains("read_window", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("#7")]
    [InlineData("7")]
    [InlineData(" #7 ")]
    public void Element_numbers_resolve_in_the_window_that_was_read(string id)
    {
        var session = new InteractionSession();
        session.SetReading(Notepad, Reading(7, "Save"));

        (UiElementRef? element, _) = session.ResolveElement(id, Notepad);

        Assert.Equal("Save", element?.Name);
    }

    [Fact]
    public void Numbers_from_one_window_never_act_on_another()
    {
        var session = new InteractionSession();
        session.SetReading(Notepad, Reading(7, "Save"));

        (UiElementRef? element, string? problem) = session.ResolveElement("#7", Paint);

        Assert.Null(element);
        Assert.Contains("changed", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reused_window_handle_in_another_process_is_not_the_same_window()
    {
        var session = new InteractionSession();
        session.SetReading(Notepad, Reading(7, "Save"));

        Assert.Null(session.ResolveElement("#7", Notepad with { ProcessId = 99 }).Element);
    }

    [Theory]
    [InlineData("#8")]
    [InlineData("seven")]
    [InlineData("")]
    [InlineData(null)]
    public void Unknown_numbers_are_refused(string? id)
    {
        var session = new InteractionSession();
        session.SetReading(Notepad, Reading(7, "Save"));

        Assert.Null(session.ResolveElement(id, Notepad).Element);
    }

    [Fact]
    public void Window_numbers_come_from_the_last_list()
    {
        var session = new InteractionSession();
        Assert.Null(session.ResolveWindow("W1").Window);

        session.SetWindows([Notepad, Paint]);

        Assert.Equal(Paint, session.ResolveWindow("W2").Window);
        Assert.Equal(Notepad, session.ResolveWindow("1").Window);
        Assert.Null(session.ResolveWindow("W3").Window);
        Assert.Null(session.ResolveWindow("W0").Window);
    }

    private static WindowInfo Window(nint handle, uint pid, string process) =>
        new(handle, pid, "Window", new WindowSnapshot(process, process, new ScreenRect(0, 0, 800, 600), @"\\.\DISPLAY1", false));

    private static WindowReading Reading(int id, string name) =>
        new("title", [new WindowTextLine("button", name, false, id)], null, false, null)
        {
            Elements = new Dictionary<int, UiElementRef>
            {
                [id] = new(id, null!, "button", name, UiCapabilities.Invoke, new ScreenRect(10, 10, 80, 24), false, true),
            },
        };
}
