using CursorAssistant.Core;
using CursorAssistant.Core.Actions;
using CursorAssistant.Security;
using CursorAssistant.Security.Policy;
using CursorAssistant.Tests.TestSupport;
using static CursorAssistant.Tests.TestSupport.TestEnvironment;

namespace CursorAssistant.Tests.Security;

public sealed class PermissionControllerTests : IDisposable
{
    private static readonly PermissionContext Companion = new(OperatingMode.Companion, false, true);
    private static readonly PermissionContext CoPilot = new(OperatingMode.CoPilot, false, true);
    private static readonly PermissionContext Operator = new(OperatingMode.Operator, false, true);

    private readonly TestEnvironment _env = new();

    public void Dispose() => _env.Dispose();

    [Fact]
    public void Unknown_tools_are_denied()
    {
        PermissionDecision d = _env.CreateController().Evaluate(Request("policy.set_mode", ("mode", "Operator")), Operator);

        Assert.Equal(DenialKind.UnknownTool, d.Denial);
    }

    [Fact]
    public void Tools_disabled_by_policy_are_denied()
    {
        PermissionController controller = _env.CreateController(doc => doc.EnabledTools.Remove("browser.open_url"));

        PermissionDecision d = controller.Evaluate(Request("browser.open_url", ("url", "https://example.com")), Operator);

        Assert.Equal(DenialKind.ToolDisabled, d.Denial);
    }

    [Fact]
    public void Companion_mode_allows_presentation_but_not_actions()
    {
        PermissionController controller = _env.CreateController();

        Assert.Equal(DecisionOutcome.Allowed, controller.Evaluate(Request("companion.say", ("text", "hi")), Companion).Outcome);
        Assert.Equal(DenialKind.ModeTooLow, controller.Evaluate(Request("browser.open_url", ("url", "https://example.com")), Companion).Denial);
    }

    [Fact]
    public void Co_pilot_allows_reversible_actions_without_confirmation()
    {
        PermissionDecision d = _env.CreateController().Evaluate(Request("browser.open_url", ("url", "HTTPS://Example.com")), CoPilot);

        Assert.Equal(DecisionOutcome.Allowed, d.Outcome);
        Assert.Equal("https://example.com/", d.NormalizedArguments["url"]);
    }

    [Fact]
    public void Sensitive_actions_need_confirmation_in_co_pilot()
    {
        PermissionDecision d = _env.CreateController().Evaluate(Request("app.launch", ("application", "notepad")), CoPilot);

        Assert.Equal(DecisionOutcome.RequiresConfirmation, d.Outcome);
        Assert.Equal("Open notepad", d.Summary);
    }

    [Fact]
    public void Operator_mode_runs_sensitive_actions_without_asking_unless_the_policy_turns_that_off()
    {
        Func<ActionRequest> launch = () => Request("app.launch", ("application", "notepad"));

        Assert.Equal(DecisionOutcome.Allowed, _env.CreateController().Evaluate(launch(), Operator).Outcome);
        Assert.Equal(DecisionOutcome.RequiresConfirmation, _env.CreateController().Evaluate(launch(), CoPilot).Outcome);
        Assert.Equal(
            DecisionOutcome.RequiresConfirmation,
            _env.CreateController(doc => doc.AutoApproveSensitiveInOperatorMode = false).Evaluate(launch(), Operator).Outcome);
    }

    [Fact]
    public void Safe_mode_never_auto_approves()
    {
        SecurityPolicy policy = SecurityPolicy.Build(_env.CreateDocument(), _env.Locations, PolicySource.SafeMode, ["untrusted"]);

        Assert.False(policy.AutoApproveSensitiveInOperatorMode);
    }

    [Fact]
    public void Destructive_actions_always_need_confirmation()
    {
        PermissionController controller = _env.CreateController(doc => doc.AutoApproveSensitiveInOperatorMode = true);

        PermissionDecision d = controller.Evaluate(Request("file.delete", ("path", _env.Combine(@"write\old.txt"))), Operator);

        Assert.Equal(DecisionOutcome.RequiresConfirmation, d.Outcome);
    }

    [Fact]
    public void Destructive_tools_need_operator_mode()
    {
        PermissionDecision d = _env.CreateController().Evaluate(Request("file.delete", ("path", _env.Combine(@"write\old.txt"))), CoPilot);

        Assert.Equal(DenialKind.ModeTooLow, d.Denial);
    }

    [Fact]
    public void The_policy_maximum_caps_the_mode_the_ui_reports()
    {
        PermissionController controller = _env.CreateController(doc => doc.MaximumMode = OperatingMode.Companion);

        PermissionDecision d = controller.Evaluate(Request("browser.open_url", ("url", "https://example.com")), Operator);

        Assert.Equal(DenialKind.ModeTooLow, d.Denial);
    }

    [Fact]
    public void Self_protection_is_reported_before_mode_so_the_agent_is_never_told_to_escalate()
    {
        PermissionController controller = _env.CreateController();
        string policyFile = _env.Locations.PolicyFile;

        PermissionDecision inCompanion = controller.Evaluate(Request("file.create_text", ("path", policyFile), ("content", "{}")), Companion);
        PermissionDecision inOperator = controller.Evaluate(Request("file.create_text", ("path", policyFile), ("content", "{}")), Operator);

        Assert.Equal(DenialKind.SelfProtection, inCompanion.Denial);
        Assert.Equal(DenialKind.SelfProtection, inOperator.Denial);
        Assert.DoesNotContain("mode", inOperator.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(@"read\app\CursorAssistant.dll", DenialKind.SelfProtection)]
    [InlineData(@"appdata\audit\audit.jsonl", DenialKind.SelfProtection)]
    [InlineData(@"write\secrets\token.txt", DenialKind.SensitiveLocation)]
    [InlineData(@"outside\file.txt", DenialKind.OutsideAllowedScope)]
    public void File_tools_respect_every_kind_of_path_restriction(string relative, DenialKind expected)
    {
        PermissionDecision d = _env.CreateController().Evaluate(Request("file.read_text", ("path", _env.Combine(relative))), Operator);

        Assert.Equal(expected, d.Denial);
    }

    [Fact]
    public void Executors_receive_the_canonical_path_not_the_raw_text()
    {
        PermissionDecision d = _env.CreateController().Evaluate(
            Request("file.read_text", ("path", _env.Combine(@"write\sub\..\READ_ME.txt"))),
            CoPilot);

        Assert.Equal(DecisionOutcome.Allowed, d.Outcome);
        Assert.EndsWith(@"\write\READ_ME.txt", d.NormalizedArguments["path"], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("..", d.NormalizedArguments["path"], StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_missing_and_oversized_arguments_are_denied()
    {
        PermissionController controller = _env.CreateController();

        Assert.Equal(DenialKind.InvalidArguments, controller.Evaluate(Request("companion.say", ("text", "hi"), ("voice", "loud")), Companion).Denial);
        Assert.Equal(DenialKind.InvalidArguments, controller.Evaluate(Request("companion.say"), Companion).Denial);
        Assert.Equal(DenialKind.InvalidArguments, controller.Evaluate(Request("companion.say", ("text", new string('x', 501))), Companion).Denial);
        Assert.Equal(DenialKind.InvalidArguments, controller.Evaluate(Request("companion.say", ("text", "bell\u0007")), Companion).Denial);
    }

    [Fact]
    public void Unsafe_urls_and_unlisted_applications_are_denied()
    {
        PermissionController controller = _env.CreateController();

        Assert.Equal(DenialKind.UnsafeUrl, controller.Evaluate(Request("browser.open_url", ("url", "file:///C:/Windows/win.ini")), Operator).Denial);
        Assert.Equal(DenialKind.BlockedApplication, controller.Evaluate(Request("app.launch", ("application", "powershell")), Operator).Denial);
    }

    [Fact]
    public void Observation_respects_the_users_pause()
    {
        PermissionDecision d = _env.CreateController().Evaluate(Request("screen.active_window"), Companion with { ObservationEnabled = false });

        Assert.Equal(DenialKind.ObservationPaused, d.Denial);
    }

    [Fact]
    public void Reading_a_background_window_is_still_a_bounded_observation()
    {
        PermissionController controller = _env.CreateController();

        PermissionDecision read = controller.Evaluate(Request("screen.read_window", ("window", "3")), Companion);
        Assert.Equal(DecisionOutcome.Allowed, read.Outcome);
        Assert.Equal(DenialKind.InvalidArguments, controller.Evaluate(Request("screen.read_window", ("window", "123456789")), Companion).Denial);
        Assert.Equal(DenialKind.ObservationPaused, controller.Evaluate(Request("screen.read_window", ("window", "3")), Companion with { ObservationEnabled = false }).Denial);

        // The ui tools take no window argument: they act only on the window that was read.
        Assert.Equal(DenialKind.InvalidArguments, controller.Evaluate(Request("ui.press_keys", ("keys", "Enter"), ("window", "3")), Operator).Denial);
    }

    [Fact]
    public void Everything_is_denied_while_the_emergency_stop_is_engaged()
    {
        PermissionDecision d = _env.CreateController().Evaluate(Request("companion.say", ("text", "hi")), Operator with { EmergencyStopEngaged = true });

        Assert.Equal(DenialKind.EmergencyStop, d.Denial);
    }
}
