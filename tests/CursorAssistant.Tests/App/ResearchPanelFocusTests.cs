using System.Diagnostics;
using System.Windows.Threading;
using CursorAssistant.App.Platform;
using CursorAssistant.App.Research;
using CursorAssistant.Core.Desktop;
using CursorAssistant.Research;
using CursorAssistant.Security.Urls;
using CursorAssistant.Tests.TestSupport;
using CursorAssistant.Tests.Vision;
using Xunit.Abstractions;

namespace CursorAssistant.Tests.App;

/// <summary>
/// Milestone 5's promise against the real desktop: the research panel appears, loads real pages in
/// its preview, and switches between sources without ever coming to the front, and Character Map
/// (standing in for the user's game) keeps focus. Needs the network (example.com, iana.org).
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class ResearchPanelFocusTests : IDisposable
{
    private readonly TestEnvironment _env = new();
    private readonly ITestOutputHelper _output;
    private readonly Thread _uiThread;
    private readonly Dispatcher _dispatcher;
    private readonly List<(string Line, bool Ours)> _focus = [];

    public ResearchPanelFocusTests(ITestOutputHelper output)
    {
        _output = output;
        using var ready = new ManualResetEventSlim();
        Dispatcher? dispatcher = null;
        _uiThread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        });
        _uiThread.SetApartmentState(ApartmentState.STA);
        _uiThread.IsBackground = true;
        _uiThread.Start();
        ready.Wait();
        _dispatcher = dispatcher!;
    }

    public void Dispose()
    {
        _dispatcher.InvokeShutdown();
        _uiThread.Join(TimeSpan.FromSeconds(10));
        _env.Dispose();
    }

    [EndToEndFact]
    public async Task The_panel_shows_pages_without_ever_taking_focus()
    {
        Assert.True(Process.GetProcessesByName("charmap").Length == 0, "Close Character Map before running this test.");
        var urls = new UrlGuard(["https", "http"], allowPrivateNetwork: false);
        var session = new ResearchSession(urls);
        session.AddResults(new SearchQuery("example domains"),
        [
            new SearchHit("Example Domain", "https://example.com/", "This domain is for use in illustrative examples.", null, 1),
            new SearchHit("Example domains", "https://www.iana.org/help/example-domains", "Reserved example domains.", null, 1),
        ]);
        ResearchView view = session.Compose("Example domains", "These names are reserved for documentation.", "1, 2").View!;

        using IDisposable inputWatch = InputWatch.Acquire();
        Process.Start(new ProcessStartInfo("charmap.exe") { UseShellExecute = true })?.Dispose();
        ResearchPanelPresenter? presenter = null;
        using var watching = new CancellationTokenSource();
        Task recorder = Task.CompletedTask;
        try
        {
            WindowInfo user = await WaitForWindowAsync("charmap");
            await Task.Delay(500);

            // Activate from a throwaway thread so the panel's UI thread never shares input state with another app.
            var activator = new Thread(() => WindowActivator.Activate(user.Handle));
            activator.Start();
            activator.Join();
            Assert.True(WindowFocus.IsInFront(user.Handle), "Character Map could not take focus.");

            long started = Environment.TickCount64;
            recorder = RecordFocusAsync(watching.Token);
            presenter = new ResearchPanelPresenter(
                _dispatcher,
                urls,
                Path.Combine(_env.Root, "webview"),
                () => null,
                () => WindowInspector.Describe(user.Handle)?.Snapshot.MonitorDevice,
                () => null);

            var loads = new List<bool>();
            var loaded = new SemaphoreSlim(0);
            string where = await presenter.ShowAsync(view, CancellationToken.None);
            await _dispatcher.InvokeAsync(() => presenter.Window!.PreviewLoaded += ok =>
            {
                lock (loads)
                {
                    loads.Add(ok);
                }

                loaded.Release();
            });

            Assert.True(await loaded.WaitAsync(TimeSpan.FromSeconds(40)), "example.com didn't finish loading.");
            nint panel = await _dispatcher.InvokeAsync(() => presenter.Window!.Handle);
            Assert.True(CursorAssistant.App.Platform.NativeMethods.IsWindowVisible(panel), "The panel isn't visible.");
            Assert.Equal("https://example.com/", await _dispatcher.InvokeAsync(() => presenter.Window!.PageUrl));
            if (DisplayService.GetMonitors().Count > 1)
            {
                Assert.NotEqual(user.Snapshot.MonitorDevice, DisplayService.ForWindow(panel).DeviceName);
                Assert.Contains("isn't the monitor the user is working on", where, StringComparison.Ordinal);
            }

            await _dispatcher.InvokeAsync(() => presenter.Window!.SourceList.SelectedIndex = 1);
            Assert.True(await loaded.WaitAsync(TimeSpan.FromSeconds(40)), "iana.org didn't finish loading.");
            await Task.Delay(1000);
            watching.Cancel();
            await recorder;

            lock (loads)
            {
                Assert.Equal(new[] { true, true }, loads);
            }

            string history = string.Join(Environment.NewLine, _focus.Select(f => f.Line));
            bool userActed = InputWatch.LastPhysicalActivity >= started;
            _output.WriteLine($"Physical input during the test: {userActed}. Foreground changes:{Environment.NewLine}{history}");
            Assert.False(_focus.Any(f => f.Ours), "The panel or its page preview came to the front:" + Environment.NewLine + history);

            // Clicking or typing elsewhere moves focus legitimately; only without that must Character Map keep it.
            if (!userActed)
            {
                Assert.True(_focus.Count == 1 && WindowFocus.IsInFront(user.Handle), "Character Map lost focus:" + Environment.NewLine + history);
            }
        }
        finally
        {
            watching.Cancel();
            await recorder;
            if (presenter is not null)
            {
                await _dispatcher.InvokeAsync(presenter.Close);
            }

            foreach (Process process in Process.GetProcessesByName("charmap"))
            {
                process.Kill();
                process.WaitForExit(5000);
                process.Dispose();
            }
        }
    }

    /// <summary>Samples the foreground window every few milliseconds and notes whether it was ours or WebView2's.</summary>
    private async Task RecordFocusAsync(CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        nint last = -1;
        while (!cancellationToken.IsCancellationRequested)
        {
            nint now = WindowFocus.Foreground();
            if (now != last)
            {
                last = now;
                WindowInfo? info = WindowInspector.Describe(now);
                bool ours = info is not null
                    && (info.ProcessId == Environment.ProcessId || string.Equals(info.Snapshot.ProcessName, "msedgewebview2", StringComparison.OrdinalIgnoreCase));
                _focus.Add(($"{clock.ElapsedMilliseconds} ms: {info?.Snapshot.Describe() ?? $"window {now}"}", ours));
            }

            await Task.Delay(3, CancellationToken.None);
        }
    }

    private static async Task<WindowInfo> WaitForWindowAsync(string processName)
    {
        for (int attempt = 0; attempt < 60; attempt++)
        {
            WindowInfo? window = WindowInspector.ListTopLevel().FirstOrDefault(w => string.Equals(w.Snapshot.ProcessName, processName, StringComparison.OrdinalIgnoreCase));
            if (window is not null)
            {
                return window;
            }

            await Task.Delay(250);
        }

        throw new TimeoutException($"{processName} did not open a window.");
    }
}
