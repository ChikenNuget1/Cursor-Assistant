using System.Diagnostics;
using CursorAssistant.App.Executors;
using CursorAssistant.App.Platform;
using CursorAssistant.Core;
using CursorAssistant.Core.Actions;
using CursorAssistant.Security;
using CursorAssistant.Security.Applications;
using CursorAssistant.Security.Audit;
using CursorAssistant.Security.Gateway;
using CursorAssistant.Tests.TestSupport;
using CursorAssistant.Tests.Vision;
using static CursorAssistant.Tests.TestSupport.TestEnvironment;

namespace CursorAssistant.Tests.App;

/// <summary>
/// Reads this PC's real Start menu and asks the real gateway to open things. Nothing here opens an
/// application except the opt-in end-to-end test, which opens and closes Calculator.
/// </summary>
[Collection(DesktopUiCollection.Name)]
public sealed class LaunchApplicationTests : IDisposable
{
    private readonly TestEnvironment _env = new();
    private readonly RecordingPrompt _prompt = new();
    private readonly ActionGateway _gateway;
    private readonly ApplicationGuard _guard;

    public LaunchApplicationTests()
    {
        // No allowlist: every name goes through the Start menu.
        PermissionController controller = _env.CreateController(doc => doc.AllowedApplications.Clear());
        _guard = controller.Applications;
        var modes = new ModeController(OperatingMode.Operator, OperatingMode.Operator, processIsElevated: false);
        var audit = new AuditLog(Path.Combine(_env.Locations.AuditDirectory, "audit.jsonl"));
        _gateway = new ActionGateway(controller, modes, new EmergencyStop(), _prompt, audit, () => true);
        _gateway.Register(new LaunchApplicationExecutor(_guard, new InstalledApps()));
        _gateway.Seal();
    }

    public void Dispose() => _env.Dispose();

    [Fact]
    public async Task Reads_the_start_menu()
    {
        IReadOnlyList<InstalledApplication> apps = await new InstalledApps().GetAsync(refresh: true, CancellationToken.None);

        InstalledApplication calculator = Assert.Single(apps, a => a.AppId.StartsWith("Microsoft.WindowsCalculator_", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(calculator.PackageInstallPath);
        ApplicationCheck check = _guard.CheckInstalled(calculator);
        Assert.True(check.IsAllowed, check.Reason);
        Assert.Equal(@"shell:AppsFolder\" + calculator.AppId, check.Command);
    }

    [Fact]
    public async Task Windows_tools_in_the_start_menu_are_refused()
    {
        IReadOnlyList<InstalledApplication> apps = await new InstalledApps().GetAsync(refresh: true, CancellationToken.None);
        string[] refused = ["Command Prompt", "Windows PowerShell", "Terminal", "Settings", "Registry Editor", "Run", "Control Panel", "Task Manager", "Windows Security"];

        int found = 0;
        foreach (InstalledApplication app in apps.Where(a => refused.Contains(a.Name, StringComparer.OrdinalIgnoreCase)))
        {
            found++;
            Assert.False(_guard.CheckInstalled(app).IsAllowed, $"{app.Name} ({app.AppId}) should be refused.");
        }

        Assert.True(found >= 5, $"Only {found} of the usual Windows tools were found in the Start menu.");
    }

    [Theory]
    [InlineData("Windows PowerShell")]
    [InlineData("Command Prompt")]
    [InlineData("Registry Editor")]
    [InlineData("Settings")]
    public async Task The_gateway_refuses_blocked_start_menu_apps_without_asking(string name)
    {
        ActionResult result = await _gateway.RequestAsync(Request("app.launch", ("application", name)));

        Assert.Equal(ActionStatus.Denied, result.Status);
        Assert.Empty(_prompt.Requests);
    }

    [Fact]
    public async Task An_app_that_is_not_installed_is_refused_with_a_reason()
    {
        ActionResult result = await _gateway.RequestAsync(Request("app.launch", ("application", "Definitely Not Installed 7f3a")));

        Assert.Equal(ActionStatus.Denied, result.Status);
        Assert.Contains("No installed application", result.Message, StringComparison.Ordinal);
        Assert.Empty(_prompt.Requests);
    }

    [Fact]
    public async Task Declining_the_approval_opens_nothing()
    {
        _prompt.Approve = false;
        int before = Process.GetProcessesByName("CalculatorApp").Length;

        ActionResult result = await _gateway.RequestAsync(Request("app.launch", ("application", "Calculator")));

        Assert.Equal(ActionStatus.DeclinedByUser, result.Status);
        ConfirmationRequest asked = Assert.Single(_prompt.Requests);
        Assert.Equal("Open Calculator", asked.Summary);
        await Task.Delay(500);
        Assert.Equal(before, Process.GetProcessesByName("CalculatorApp").Length);
    }

    [EndToEndFact]
    public async Task Opens_an_installed_app_from_the_start_menu_after_approval()
    {
        Assert.True(Process.GetProcessesByName("CalculatorApp").Length == 0, "Close Calculator before running this test; it must not touch your own window.");
        try
        {
            ActionResult result = await _gateway.RequestAsync(Request("app.launch", ("application", "calculator")));

            Assert.True(result.Status == ActionStatus.Succeeded, $"{result.Status} {result.Message}");
            ConfirmationRequest asked = Assert.Single(_prompt.Requests);
            Assert.Equal("Open Calculator", asked.Summary);
            Assert.Equal(RiskLevel.Sensitive, asked.Risk);

            // Operator mode with auto-approval off still asked; the window appears from the Start-menu entry.
            Assert.True(await WaitForWindowAsync("CalculatorApp"), "Calculator did not open.");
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

    private static async Task<bool> WaitForWindowAsync(string processName)
    {
        for (int attempt = 0; attempt < 60; attempt++)
        {
            if (WindowInspector.ListTopLevel().Any(w => string.Equals(w.Snapshot.ProcessName, processName, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            await Task.Delay(250);
        }

        return false;
    }

    private sealed class RecordingPrompt : IConfirmationPrompt
    {
        public bool Approve { get; set; } = true;

        public List<ConfirmationRequest> Requests { get; } = [];

        public Task<bool> ConfirmAsync(ConfirmationRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Approve);
        }
    }
}
