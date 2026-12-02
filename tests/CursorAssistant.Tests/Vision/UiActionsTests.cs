using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using CursorAssistant.Vision;

namespace CursorAssistant.Tests.Vision;

/// <summary>Drives a real WPF window (off-screen, on its own STA thread) through UI Automation.</summary>
[Collection(DesktopUiCollection.Name)]
public sealed class UiActionsTests : IDisposable
{
    private readonly StaWindow _window = new();

    public void Dispose() => _window.Dispose();

    [Fact]
    public void Reading_numbers_only_the_elements_that_can_be_acted_on()
    {
        WindowReading reading = Read();
        string text = WindowTextReader.Format(reading);

        Assert.Contains("[button #", text, StringComparison.Ordinal);
        Assert.Contains("[check box #", text, StringComparison.Ordinal);
        Assert.Contains("[edit #", text, StringComparison.Ordinal);
        Assert.DoesNotContain("[text #", text, StringComparison.Ordinal);
        Assert.Equal(reading.Elements.Count, reading.Lines.Count(l => l.Id is not null));
    }

    [Fact]
    public void Clicking_a_button_invokes_it_without_touching_the_pointer()
    {
        UiElementRef button = Find("Save report");

        UiActionResult result = UiActions.Click(button);

        // Invoke is asynchronous in WPF (the click is queued on the window's dispatcher).
        Assert.Equal(UiActionMethod.Invoked, result.Method);
        Assert.True(SpinWait.SpinUntil(() => _window.Invoke(() => _window.Clicks) == 1, TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public void Clicking_a_check_box_toggles_it_and_reports_the_new_state()
    {
        UiActionResult result = UiActions.Click(Find("Enable autosave"));

        Assert.Equal(UiActionMethod.Toggled, result.Method);
        Assert.Contains("on", result.Detail, StringComparison.Ordinal);
        Assert.True(_window.Invoke(() => _window.Check.IsChecked == true));
    }

    [Fact]
    public void Setting_text_goes_through_the_value_pattern_and_is_read_back()
    {
        UiElementRef edit = Find("Title");

        UiActionResult result = UiActions.SetText(edit, "Meeting notes");

        Assert.Equal(UiActionMethod.ValueSet, result.Method);
        Assert.Equal("Meeting notes", _window.Invoke(() => _window.Title.Text));
    }

    [Fact]
    public void Password_fields_are_never_typed_into()
    {
        WindowReading reading = Read();
        UiElementRef? password = reading.Elements.Values.FirstOrDefault(e => e.IsPassword);
        Assert.NotNull(password);

        UiActionResult result = UiActions.SetText(password, "hunter2");

        Assert.Equal(UiActionMethod.Failed, result.Method);
        Assert.Equal(string.Empty, _window.Invoke(() => _window.Password.Password));
    }

    [Fact]
    public void Scrolling_moves_the_scrollable_area()
    {
        System.Windows.Automation.AutomationElement root = System.Windows.Automation.AutomationElement.FromHandle(_window.Handle);

        UiActionResult result = UiActions.Scroll(root, "down");

        Assert.Equal(UiActionMethod.Scrolled, result.Method);

        // WPF applies the new offset on its next layout pass.
        Assert.True(SpinWait.SpinUntil(() => _window.Invoke(() => _window.Scroller.VerticalOffset) > 0, TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public void A_renamed_element_is_detected_before_acting()
    {
        UiElementRef button = Find("Save report");
        _window.Invoke(() => _window.Button.Content = "Delete everything");

        string? problem = UiActions.CheckStillValid(button);

        Assert.NotNull(problem);
        Assert.Contains("changed", problem, StringComparison.Ordinal);
    }

    private WindowReading Read() => WindowTextReader.Read(_window.Handle, new WindowTextOptions(IncludeOffscreen: true));

    private UiElementRef Find(string name) =>
        Read().Elements.Values.First(e => e.Name.StartsWith(name, StringComparison.Ordinal));

    private sealed class StaWindow : IDisposable
    {
        private readonly Thread _thread;
        private readonly TaskCompletionSource<nint> _ready = new();
        private Dispatcher? _dispatcher;

        public StaWindow()
        {
            _thread = new Thread(Run) { IsBackground = true };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            Handle = _ready.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        }

        public nint Handle { get; }

        public int Clicks { get; private set; }

        public Button Button { get; private set; } = null!;

        public CheckBox Check { get; private set; } = null!;

        public TextBox Title { get; private set; } = null!;

        public PasswordBox Password { get; private set; } = null!;

        public ScrollViewer Scroller { get; private set; } = null!;

        public T Invoke<T>(Func<T> action) => _dispatcher!.Invoke(action);

        public void Invoke(Action action) => _dispatcher!.Invoke(action);

        public void Dispose()
        {
            _dispatcher?.InvokeShutdown();
            _thread.Join(TimeSpan.FromSeconds(5));
        }

        private void Run()
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            Button = new Button { Content = "Save report" };
            Button.Click += (_, _) => Clicks++;
            Check = new CheckBox { Content = "Enable autosave" };
            Title = new TextBox();
            System.Windows.Automation.AutomationProperties.SetName(Title, "Title");
            Password = new PasswordBox();
            System.Windows.Automation.AutomationProperties.SetName(Password, "Password");
            var tall = new StackPanel();
            for (int i = 0; i < 60; i++)
            {
                tall.Children.Add(new TextBlock { Text = $"Line {i}" });
            }

            Scroller = new ScrollViewer { Height = 80, Content = tall };
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = "Report editor" });
            panel.Children.Add(Button);
            panel.Children.Add(Check);
            panel.Children.Add(Title);
            panel.Children.Add(Password);
            panel.Children.Add(Scroller);

            var window = new Window
            {
                Title = "Actions test window",
                Content = panel,
                Width = 400,
                Height = 400,
                Left = -20000,
                Top = -20000,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
            };
            window.Show();
            _ready.SetResult(new WindowInteropHelper(window).Handle);
            Dispatcher.Run();
        }
    }
}
