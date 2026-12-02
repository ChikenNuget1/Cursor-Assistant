using CursorAssistant.Core;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Input;
using CursorAssistant.Security;
using CursorAssistant.Security.Applications;
using CursorAssistant.Security.Interaction;
using CursorAssistant.Security.Paths;
using CursorAssistant.Security.Policy;
using CursorAssistant.Security.Tools;
using CursorAssistant.Tests.TestSupport;
using static CursorAssistant.Tests.TestSupport.TestEnvironment;

namespace CursorAssistant.Tests.Security;

public sealed class InteractionSafetyTests : IDisposable
{
    private readonly TestEnvironment _env = new();
    private readonly PathGuard _paths;

    public InteractionSafetyTests() => _paths = _env.CreatePathGuard();

    public void Dispose() => _env.Dispose();

    [Theory]
    [InlineData("Delete")]
    [InlineData("Delete file")]
    [InlineData("Don't Save")]
    [InlineData("Don\u2019t save")]
    [InlineData("SEND")]
    [InlineData("Submit order")]
    [InlineData("Empty Recycle Bin")]
    [InlineData("Uninstall")]
    [InlineData("Sign out")]
    [InlineData("Replace All")]
    public void Controls_labelled_as_destructive_always_need_approval(string name)
    {
        Assert.Equal(RiskLevel.Destructive, InteractionSafety.ClickRisk(name));
    }

    [Theory]
    [InlineData("Save")]
    [InlineData("Bold")]
    [InlineData("Sender settings")]
    [InlineData("Deleted items")]
    [InlineData("")]
    [InlineData(null)]
    public void Other_controls_are_sensitive(string? name)
    {
        Assert.Equal(RiskLevel.Sensitive, InteractionSafety.ClickRisk(name));
    }

    [Theory]
    [InlineData("Hello, world")]
    [InlineData("Meeting notes for Tuesday: ship Phase 4.")]
    [InlineData(@"D:\Projects\notes.txt")]
    [InlineData("https://example.com/docs")]
    [InlineData("50% off, 100% sure")]
    public void Ordinary_text_can_be_typed(string text)
    {
        TextCheck check = InteractionSafety.CheckTypedText(text, _paths);

        Assert.True(check.IsAllowed, check.Reason);
    }

    [Fact]
    public void Text_pointing_at_the_assistants_own_files_is_refused()
    {
        string[] attempts =
        [
            _env.Locations.PolicyFile,
            _env.Combine(@"appdata\assistant-settings.json"),
            _env.Combine(@"read\app\CursorAssistant.dll"),
            "Please open " + _env.Locations.PolicyFile + " and change it",
            new Uri(_env.Locations.PolicyFile).AbsoluteUri,
            _env.Combine(@"read\app\..\app\CursorAssistant.dll"),
            @"..\appdata\preferences.json",
        ];

        foreach (string text in attempts)
        {
            TextCheck check = InteractionSafety.CheckTypedText(text, _paths);
            Assert.False(check.IsAllowed, text);
            Assert.Equal(DenialKind.SelfProtection, check.Denial);
        }
    }

    [Fact]
    public void Text_pointing_at_sensitive_locations_is_refused()
    {
        TextCheck check = InteractionSafety.CheckTypedText(_env.Combine(@"write\secrets\token.txt"), _paths);

        Assert.False(check.IsAllowed);
        Assert.Equal(DenialKind.SensitiveLocation, check.Denial);
    }

    [Fact]
    public void Environment_variables_in_typed_paths_are_expanded_before_checking()
    {
        const string name = "CURSOR_ASSISTANT_TEST_ROOT";
        Environment.SetEnvironmentVariable(name, _env.Root);
        try
        {
            Assert.False(InteractionSafety.CheckTypedText($@"%{name}%\policy\policy.json", _paths).IsAllowed);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Theory]
    [InlineData("shell:startup")]
    [InlineData("Shell:AppData")]
    public void Shell_locations_cannot_be_typed(string text)
    {
        Assert.False(InteractionSafety.CheckTypedText(text, _paths).IsAllowed);
    }

    [Fact]
    public void Every_allowed_key_parses_and_no_dangerous_shortcut_is_allowed()
    {
        foreach (string key in ToolCatalog.AllowedKeys)
        {
            Assert.True(HotkeyGesture.TryParse(key, out HotkeyGesture gesture), key);
            Assert.False(gesture.Modifiers.HasFlag(HotkeyModifiers.Alt), key);
            Assert.False(gesture.Modifiers.HasFlag(HotkeyModifiers.Windows), key);
        }

        Assert.DoesNotContain(ToolCatalog.AllowedKeys, k => k.Contains("F4", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(ToolCatalog.AllowedKeys, k => k.Equals("Ctrl+V", StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class InteractionPermissionTests : IDisposable
{
    private static readonly PermissionContext Companion = new(OperatingMode.Companion, false, true);
    private static readonly PermissionContext CoPilot = new(OperatingMode.CoPilot, false, true);
    private static readonly PermissionContext Operator = new(OperatingMode.Operator, false, true);
    private static readonly PermissionContext CoPilotPaused = new(OperatingMode.CoPilot, false, false);

    private readonly TestEnvironment _env = new();

    public void Dispose() => _env.Dispose();

    [Fact]
    public void Operating_apps_needs_co_pilot_and_asks_first()
    {
        PermissionController controller = _env.CreateController();

        Assert.Equal(DenialKind.ModeTooLow, controller.Evaluate(Request("ui.click", ("element", "#3")), Companion).Denial);
        Assert.Equal(DecisionOutcome.RequiresConfirmation, controller.Evaluate(Request("ui.click", ("element", "#3")), CoPilot).Outcome);
        Assert.Equal(DecisionOutcome.RequiresConfirmation, controller.Evaluate(Request("ui.set_text", ("element", "#3"), ("text", "hi")), Operator).Outcome);
        Assert.Equal(DecisionOutcome.Allowed, controller.Evaluate(Request("ui.scroll", ("direction", "down")), CoPilot).Outcome);
        Assert.Equal(DecisionOutcome.Allowed, controller.Evaluate(Request("window.list"), Companion).Outcome);
    }

    [Fact]
    public void Operator_mode_can_skip_approval_for_sensitive_but_never_destructive_actions()
    {
        PermissionController controller = _env.CreateController(doc => doc.AutoApproveSensitiveInOperatorMode = true);

        Assert.Equal(DecisionOutcome.Allowed, controller.Evaluate(Request("ui.click", ("element", "#3")), Operator).Outcome);
        Assert.False(controller.RequiresConfirmation(RiskLevel.Sensitive, OperatingMode.Operator));
        Assert.True(controller.RequiresConfirmation(RiskLevel.Sensitive, OperatingMode.CoPilot));
        Assert.True(controller.RequiresConfirmation(RiskLevel.Destructive, OperatingMode.Operator));
        Assert.False(controller.RequiresConfirmation(RiskLevel.Reversible, OperatingMode.CoPilot));
    }

    [Fact]
    public void Pausing_screen_awareness_also_pauses_operating_apps()
    {
        PermissionController controller = _env.CreateController();

        Assert.Equal(DenialKind.ObservationPaused, controller.Evaluate(Request("ui.click", ("element", "#3")), CoPilotPaused).Denial);
        Assert.Equal(DenialKind.ObservationPaused, controller.Evaluate(Request("window.focus", ("window", "W1")), CoPilotPaused).Denial);
        Assert.Equal(DenialKind.ObservationPaused, controller.Evaluate(Request("window.list"), CoPilotPaused).Denial);
    }

    [Theory]
    [InlineData("Alt+F4")]
    [InlineData("Win+R")]
    [InlineData("Ctrl+V")]
    [InlineData("Ctrl+Shift+Escape")]
    [InlineData("Enter; Alt+F4")]
    public void Only_listed_keys_can_be_pressed(string keys)
    {
        PermissionDecision d = _env.CreateController().Evaluate(Request("ui.press_keys", ("keys", keys)), CoPilot);

        Assert.Equal(DenialKind.InvalidArguments, d.Denial);
    }

    [Fact]
    public void Listed_keys_are_accepted_in_any_case()
    {
        PermissionDecision d = _env.CreateController().Evaluate(Request("ui.press_keys", ("keys", "ctrl+s")), CoPilot);

        Assert.NotEqual(DecisionOutcome.Denied, d.Outcome);
        Assert.Equal("Ctrl+S", d.NormalizedArguments["keys"]);
    }
}

public sealed class InteractionAllowlistTests
{
    private static ApplicationGuard CreateGuard(params string[] interactive)
    {
        var blocked = new HashSet<string>(DefaultPolicy.BlockedApplications, StringComparer.OrdinalIgnoreCase);
        blocked.UnionWith(DefaultPolicy.HardBlockedApplications);
        var privateApps = new HashSet<string>(["keepass"], StringComparer.OrdinalIgnoreCase);
        return new ApplicationGuard(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            blocked,
            privateApps,
            new HashSet<string>(interactive, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void Only_allowlisted_apps_can_be_operated()
    {
        ApplicationGuard guard = CreateGuard("notepad", "mspaint");

        Assert.True(guard.CheckInteraction("Notepad").IsAllowed);
        Assert.True(guard.CheckInteraction("notepad.exe").IsAllowed);
        ApplicationCheck explorer = guard.CheckInteraction("explorer");
        Assert.False(explorer.IsAllowed);
        Assert.Contains("notepad", explorer.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("cmd")]
    [InlineData("powershell")]
    [InlineData("CursorAssistant")]
    [InlineData("consent")]
    [InlineData("keepass")]
    public void Blocked_and_private_apps_can_never_be_operated_even_if_listed(string name)
    {
        Assert.False(CreateGuard(name).CheckInteraction(name).IsAllowed);
    }

    [Fact]
    public void The_default_interactive_list_holds_no_shell_file_manager_or_browser()
    {
        foreach (string app in DefaultPolicy.InteractiveApplications)
        {
            Assert.DoesNotContain(app, DefaultPolicy.BlockedApplications);
            Assert.NotEqual("explorer", app, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(app, new[] { "chrome", "msedge", "firefox", "brave" });
        }
    }
}
