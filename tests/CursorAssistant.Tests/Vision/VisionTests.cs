using System.Drawing;
using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using CursorAssistant.Core.Desktop;
using CursorAssistant.Vision;
using Xunit.Abstractions;

namespace CursorAssistant.Tests.Vision;

[Collection(DesktopUiCollection.Name)]
public sealed class ScreenImageTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(2560, 1440, 1429, 804)]
    [InlineData(1000, 800, 1000, 800)]
    [InlineData(4000, 500, 1568, 196)]
    [InlineData(1200, 1200, 1072, 1072)]
    public void Fits_images_within_the_vision_model_limits(int w, int h, int expectedW, int expectedH)
    {
        (int width, int height) = ScreenImages.FitWithin(w, h);

        Assert.Equal((expectedW, expectedH), (width, height));
        Assert.True(width <= ScreenImages.MaxLongEdge && height <= ScreenImages.MaxLongEdge);
        Assert.True((long)width * height <= ScreenImages.MaxPixels);
    }

    [Fact]
    public void Black_and_flat_frames_are_recognized_as_blank()
    {
        using Bitmap black = Solid(Color.Black);
        using Bitmap gray = Solid(Color.FromArgb(128, 128, 128));

        Assert.True(ScreenImages.Analyze(black).IsBlank);
        Assert.True(ScreenImages.Analyze(gray).IsBlank);
    }

    [Fact]
    public void Frames_with_content_are_not_blank_even_in_dark_mode()
    {
        using var bitmap = new Bitmap(400, 300);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.FromArgb(30, 30, 30));
            g.DrawString("SyntaxError: invalid syntax", new Font("Segoe UI", 18), Brushes.LightGray, 10, 120);
            g.FillRectangle(Brushes.SteelBlue, 0, 0, 400, 28);
        }

        Assert.False(ScreenImages.Analyze(bitmap).IsBlank);
    }

    [Fact]
    public void Encoding_produces_a_downscaled_jpeg()
    {
        using var bitmap = new Bitmap(2560, 1440);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.White);
            g.DrawString("Hello", new Font("Segoe UI", 72), Brushes.Black, 100, 100);
        }

        CapturedImage image = ScreenImages.Encode(bitmap);

        Assert.Equal((0xFF, 0xD8), (image.Jpeg[0], image.Jpeg[1]));
        using var decoded = new Bitmap(new MemoryStream(image.Jpeg));
        Assert.Equal((image.Width, image.Height), (decoded.Width, decoded.Height));
        Assert.Equal((2560, 1440), (image.SourceWidth, image.SourceHeight));
        Assert.Equal("image/jpeg", image.ToAttachment().MediaType);
    }

    [Fact]
    public void Captures_the_real_screen_into_memory()
    {
        var region = new ScreenRect(0, 0, 320, 200);

        using Bitmap bitmap = ScreenCapture.Capture(region);
        FrameAnalysis analysis = ScreenImages.Analyze(bitmap);

        Assert.Equal((320, 200), (bitmap.Width, bitmap.Height));
        output.WriteLine($"near-black {analysis.NearBlackFraction:P0}, luminance stddev {analysis.LuminanceStdDev:0.0}, blank {analysis.IsBlank}");
    }

    [Fact]
    public async Task Windows_marked_exclude_from_capture_do_not_appear_in_screenshots()
    {
        var region = new ScreenRect(40, 40, 120, 120);
        var ready = new TaskCompletionSource<(nint Handle, Dispatcher Dispatcher)>();
        var thread = new Thread(() =>
        {
            var window = new Window
            {
                Left = 0, Top = 0, Width = 1, Height = 1,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                Topmost = true, ShowInTaskbar = false, ShowActivated = false,
                Background = System.Windows.Media.Brushes.Magenta,
            };
            window.Show();
            nint hwnd = new WindowInteropHelper(window).Handle;
            SetWindowPos(hwnd, -1, region.X, region.Y, region.Width, region.Height, 0x10 | 0x40);
            ready.SetResult((hwnd, Dispatcher.CurrentDispatcher));
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        (nint handle, Dispatcher dispatcher) = await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));

        try
        {
            await Task.Delay(250);
            double visible = MagentaFraction(region);

            await dispatcher.InvokeAsync(() => SetWindowDisplayAffinity(handle, 0x11));
            await Task.Delay(150);
            double excluded = MagentaFraction(region);

            output.WriteLine($"magenta visible: {visible:P0}, after exclusion: {excluded:P0}");
            Assert.True(visible > 0.9, "The test window should appear in a normal capture.");
            Assert.True(excluded < 0.05, "An excluded window must not appear in captures.");
        }
        finally
        {
            dispatcher.InvokeShutdown();
            thread.Join(TimeSpan.FromSeconds(5));
        }
    }

    private static double MagentaFraction(ScreenRect region)
    {
        using Bitmap bitmap = ScreenCapture.Capture(region);
        int magenta = 0;
        int total = 0;
        for (int y = 10; y < bitmap.Height - 10; y += 5)
        {
            for (int x = 10; x < bitmap.Width - 10; x += 5)
            {
                Color c = bitmap.GetPixel(x, y);
                magenta += c.R > 240 && c.G < 20 && c.B > 240 ? 1 : 0;
                total++;
            }
        }

        return magenta / (double)total;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(nint hWnd, uint affinity);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hWnd, nint after, int x, int y, int cx, int cy, uint flags);

    private static Bitmap Solid(Color color)
    {
        var bitmap = new Bitmap(200, 120, PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(bitmap);
        g.Clear(color);
        return bitmap;
    }
}

[Collection(DesktopUiCollection.Name)]
public sealed class WindowTextReaderTests
{
    [Fact]
    public void Reads_names_values_and_never_passwords_from_a_real_window()
    {
        using var window = new TestWindow();

        WindowReading reading = WindowTextReader.Read(window.Handle, new WindowTextOptions(IncludeOffscreen: true));
        string text = WindowTextReader.Format(reading);

        Assert.True(reading.HasContent, text);
        Assert.Equal("Reader test window", reading.Title);
        Assert.Contains("Run diagnostics", text, StringComparison.Ordinal);
        Assert.Contains("Hello UIA 12345", text, StringComparison.Ordinal);
        Assert.Contains("SyntaxError: invalid syntax", text, StringComparison.Ordinal);
        Assert.Contains("password field, not read", text, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2-secret", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Formatting_puts_focus_and_document_text_first_and_notes_truncation()
    {
        var reading = new WindowReading(
            "main.py - Code",
            [new WindowTextLine("button", "Run", false), new WindowTextLine("edit", "print(x)", true)],
            "Traceback (most recent call last):\nNameError: name 'x' is not defined",
            Truncated: true,
            Problem: null);

        string text = WindowTextReader.Format(reading);

        Assert.StartsWith("Window: main.py - Code", text, StringComparison.Ordinal);
        Assert.True(text.IndexOf("Focused: [edit] print(x)", StringComparison.Ordinal) < text.IndexOf("NameError", StringComparison.Ordinal));
        Assert.Contains("- [button] Run", text, StringComparison.Ordinal);
        Assert.Contains("more content than was read", text, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unreadable_handle_reports_a_problem_instead_of_throwing()
    {
        WindowReading reading = WindowTextReader.Read(new nint(0x7FFF0001));

        Assert.False(reading.HasContent);
        Assert.NotNull(reading.Problem);
    }

    /// <summary>A WPF window on its own STA thread, placed off-screen so it never appears to the user.</summary>
    private sealed class TestWindow : IDisposable
    {
        private readonly Thread _thread;
        private readonly TaskCompletionSource<nint> _ready = new();
        private Dispatcher? _dispatcher;

        public TestWindow()
        {
            _thread = new Thread(Run) { IsBackground = true };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            Handle = _ready.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        }

        public nint Handle { get; }

        public void Dispose()
        {
            _dispatcher?.InvokeShutdown();
            _thread.Join(TimeSpan.FromSeconds(5));
        }

        private void Run()
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = "SyntaxError: invalid syntax" });
            panel.Children.Add(new TextBox { Text = "Hello UIA 12345" });
            panel.Children.Add(new Button { Content = "Run diagnostics" });
            panel.Children.Add(new PasswordBox { Password = "hunter2-secret" });

            var window = new Window
            {
                Title = "Reader test window",
                Content = panel,
                Width = 400,
                Height = 300,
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
