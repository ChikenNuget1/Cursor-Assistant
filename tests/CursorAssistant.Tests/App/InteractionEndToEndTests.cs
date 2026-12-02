using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using CursorAssistant.App.Executors;
using CursorAssistant.App.Platform;
using CursorAssistant.Core;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Desktop;
using CursorAssistant.Security;
using CursorAssistant.Security.Audit;
using CursorAssistant.Security.Gateway;
using CursorAssistant.Security.Tools;
using CursorAssistant.Tests.TestSupport;
using CursorAssistant.Tests.Vision;
using static CursorAssistant.Tests.TestSupport.TestEnvironment;

namespace CursorAssistant.Tests.App;

/// <summary>Runs only when <c>CURSOR_ASSISTANT_E2E=1</c>: these tests open real applications on the desktop.</summary>
public sealed class EndToEndFactAttribute : FactAttribute
{
    public EndToEndFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("CURSOR_ASSISTANT_E2E") != "1")
        {
            Skip = "Opens real applications; set CURSOR_ASSISTANT_E2E=1 to run.";
        }
    }
}

/// <summary>
/// The whole Phase 4 path against a real app: gateway, permission check, preview, confirmation,
/// executor, UI Automation. Uses Windows Calculator, which is on the default interaction allowlist and
/// keeps no documents. Never borrows the pointer or keyboard.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed partial class InteractionEndToEndTests : IDisposable
{
    private readonly TestEnvironment _env = new();
    private readonly Thread _uiThread;
    private readonly Dispatcher _dispatcher;
    private readonly ModeController _modes = new(OperatingMode.Operator, OperatingMode.CoPilot, processIsElevated: false);
    private readonly ApprovingPrompt _prompt = new();
    private readonly ActionGateway _gateway;

    public InteractionEndToEndTests()
    {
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

        PermissionController controller = _env.CreateController();
        var observation = new ScreenObservation(_dispatcher, new ForegroundWindowTracker(), controller.Applications, () => { });
        var session = new InteractionSession();
        var services = new InteractionServices(_dispatcher, observation, session, controller, new NoPointer());
        var audit = new AuditLog(Path.Combine(_env.Locations.AuditDirectory, "audit.jsonl"));
        _gateway = new ActionGateway(controller, _modes, new EmergencyStop(), _prompt, audit, () => true);
        _gateway.Register(new ReadWindowExecutor(observation, session));
        _gateway.Register(new ClickExecutor(services, allowPointerFallback: false));
        _gateway.Register(new ScrollExecutor(services));
        _gateway.Seal();
    }

    public void Dispose()
    {
        _dispatcher.InvokeShutdown();
        _env.Dispose();
    }

    [EndToEndFact]
    public async Task The_assistant_can_operate_calculator_through_the_gateway()
    {
        await OperateCalculatorAsync();

        // Co-pilot asks before every click, and the dialog names the real control in the real app.
        Assert.Equal(5, _prompt.Requests.Count);
        Assert.Contains(_prompt.Requests, r => r.Summary.StartsWith("Click 'Seven' (button) in CalculatorApp", StringComparison.Ordinal));
        Assert.All(_prompt.Requests, r => Assert.Equal(RiskLevel.Sensitive, r.Risk));
    }

    [EndToEndFact]
    public async Task In_operator_mode_it_operates_calculator_without_asking()
    {
        _modes.SetByUser(OperatingMode.Operator);

        await OperateCalculatorAsync();

        Assert.Empty(_prompt.Requests);
    }

    /// <summary>Opens Calculator, works out 7 + 2 through the gateway, checks the display, and closes it.</summary>
    private async Task OperateCalculatorAsync()
    {
        Assert.True(Process.GetProcessesByName("CalculatorApp").Length == 0, "Close Calculator before running this test; it must not touch your own window.");

        Process.Start(new ProcessStartInfo("calc.exe") { UseShellExecute = true })?.Dispose();
        try
        {
            WindowInfo calculator = await WaitForWindowAsync("CalculatorApp");
            Assert.True(await _dispatcher.InvokeAsync(() => WindowActivator.Activate(calculator.Handle)), "Calculator could not be brought to the front.");

            Dictionary<string, int> buttons = await ReadButtonsAsync();
            foreach (string name in new[] { "Clear", "Seven", "Plus", "Two", "Equals" })
            {
                Assert.True(buttons.TryGetValue(name, out int id), $"No '{name}' button in the reading.");
                ActionResult click = await _gateway.RequestAsync(Request("ui.click", ("element", $"#{id}")));
                Assert.True(click.Status == ActionStatus.Succeeded, $"{name}: {click.Status} {click.Message}");
                await Task.Delay(150);
            }

            ActionResult reading = await _gateway.RequestAsync(Request("screen.read_window"));
            Assert.Contains("Display is 9", reading.Output, StringComparison.Ordinal);
        }
        finally
        {
            foreach (Process process in Process.GetProcessesByName("CalculatorApp"))
            {
                process.Kill();
                process.WaitForExit(5000);
                process.Dispose();
            }
        }
    }

    private async Task<Dictionary<string, int>> ReadButtonsAsync()
    {
        ActionResult result = await _gateway.RequestAsync(Request("screen.read_window"));
        Assert.True(result.Status == ActionStatus.Succeeded, result.Message);
        Assert.Contains("CalculatorApp", result.Message, StringComparison.Ordinal);

        var buttons = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Match match in ElementLine().Matches(result.Output ?? string.Empty))
        {
            buttons.TryAdd(match.Groups["name"].Value.Trim(), int.Parse(match.Groups["id"].Value, System.Globalization.CultureInfo.InvariantCulture));
        }

        return buttons;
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

    [GeneratedRegex(@"\[button #(?<id>\d+)\] (?<name>[^\r\n]+)")]
    private static partial Regex ElementLine();

    private sealed class NoPointer : IAssistantPointer
    {
        public Task PointAtAsync(ScreenPoint point, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task PulseAsync() => Task.CompletedTask;
    }

    private sealed class ApprovingPrompt : IConfirmationPrompt
    {
        public List<ConfirmationRequest> Requests { get; } = [];

        public Task<bool> ConfirmAsync(ConfirmationRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(true);
        }
    }
}
