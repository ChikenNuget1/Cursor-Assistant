using CursorAssistant.Core;
using CursorAssistant.Core.Actions;
using CursorAssistant.Security;
using CursorAssistant.Security.Audit;
using CursorAssistant.Security.Gateway;
using CursorAssistant.Tests.TestSupport;
using static CursorAssistant.Tests.TestSupport.TestEnvironment;

namespace CursorAssistant.Tests.Security;

public sealed class ActionGatewayTests : IDisposable
{
    private readonly TestEnvironment _env = new();
    private readonly ModeController _modes;
    private readonly EmergencyStop _stop = new();
    private readonly FakeConfirmation _confirmation = new();
    private readonly AuditLog _audit;
    private readonly ActionGateway _gateway;
    private readonly RecordingExecutor _say = new("companion.say");
    private readonly RecordingExecutor _open = new("browser.open_url");
    private readonly RecordingExecutor _launch = new("app.launch");
    private readonly RecordingExecutor _create = new("file.create_text");

    public ActionGatewayTests()
    {
        _modes = new ModeController(OperatingMode.Operator, OperatingMode.Companion, processIsElevated: false);
        _audit = new AuditLog(Path.Combine(_env.Locations.AuditDirectory, "audit.jsonl"));
        _gateway = new ActionGateway(_env.CreateController(), _modes, _stop, _confirmation, _audit, () => true);
        _gateway.Register(_say);
        _gateway.Register(_open);
        _gateway.Register(_launch);
        _gateway.Register(_create);
        _gateway.Seal();
    }

    public void Dispose() => _env.Dispose();

    [Fact]
    public async Task Denied_requests_never_reach_an_executor()
    {
        ActionResult result = await _gateway.RequestAsync(Request("browser.open_url", ("url", "https://example.com")));

        Assert.Equal(ActionStatus.Denied, result.Status);
        Assert.Empty(_open.Calls);
    }

    [Fact]
    public async Task Allowed_requests_run_with_canonical_arguments()
    {
        _modes.SetByUser(OperatingMode.CoPilot);

        ActionResult result = await _gateway.RequestAsync(Request("browser.open_url", ("url", "HTTPS://EXAMPLE.com")));

        Assert.Equal(ActionStatus.Succeeded, result.Status);
        Assert.Equal("https://example.com/", Assert.Single(_open.Calls).Argument("url"));
    }

    [Fact]
    public async Task Declined_confirmations_do_not_execute()
    {
        _modes.SetByUser(OperatingMode.CoPilot);
        _confirmation.Answer = false;

        ActionResult result = await _gateway.RequestAsync(Request("app.launch", ("application", "notepad")));

        Assert.Equal(ActionStatus.DeclinedByUser, result.Status);
        Assert.Single(_confirmation.Requests);
        Assert.Empty(_launch.Calls);
    }

    [Fact]
    public async Task Approved_confirmations_execute_and_the_prompt_shows_canonical_values()
    {
        _modes.SetByUser(OperatingMode.CoPilot);

        ActionResult result = await _gateway.RequestAsync(Request("app.launch", ("application", "NotePad")) with { Rationale = "User asked for it" });

        Assert.Equal(ActionStatus.Succeeded, result.Status);
        ConfirmationRequest prompt = Assert.Single(_confirmation.Requests);
        Assert.Equal("Launch notepad", prompt.Summary);
        Assert.Equal("User asked for it", prompt.Rationale);
        Assert.Single(_launch.Calls);
    }

    [Fact]
    public async Task Lowering_the_mode_while_the_dialog_is_open_cancels_the_action()
    {
        _modes.SetByUser(OperatingMode.CoPilot);
        _confirmation.WhileOpen = () => _modes.SetByUser(OperatingMode.Companion);

        ActionResult result = await _gateway.RequestAsync(Request("app.launch", ("application", "notepad")));

        Assert.Equal(ActionStatus.Denied, result.Status);
        Assert.Empty(_launch.Calls);
    }

    [Fact]
    public async Task Emergency_stop_cancels_an_action_in_progress_and_blocks_new_ones()
    {
        _say.Delay = Timeout.InfiniteTimeSpan;
        Task<ActionResult> running = _gateway.RequestAsync(Request("companion.say", ("text", "long task")));
        await _say.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _stop.Engage("test");
        ActionResult cancelled = await running.WaitAsync(TimeSpan.FromSeconds(5));
        ActionResult afterwards = await _gateway.RequestAsync(Request("companion.say", ("text", "again")));

        Assert.Equal(ActionStatus.Cancelled, cancelled.Status);
        Assert.Contains("emergency stop", cancelled.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ActionStatus.Denied, afterwards.Status);

        _stop.ResumeByUser();
        _say.Delay = TimeSpan.Zero;
        Assert.Equal(ActionStatus.Succeeded, (await _gateway.RequestAsync(Request("companion.say", ("text", "resumed")))).Status);
    }

    [Fact]
    public async Task Emergency_stop_closes_a_pending_confirmation()
    {
        _modes.SetByUser(OperatingMode.CoPilot);
        _confirmation.WaitForever = true;
        Task<ActionResult> pending = _gateway.RequestAsync(Request("app.launch", ("application", "notepad")));
        await _confirmation.Opened.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _stop.Engage("test");

        Assert.Equal(ActionStatus.Cancelled, (await pending.WaitAsync(TimeSpan.FromSeconds(5))).Status);
        Assert.Empty(_launch.Calls);
    }

    [Fact]
    public async Task Tools_without_an_executor_are_reported_unavailable()
    {
        _modes.SetByUser(OperatingMode.CoPilot);

        ActionResult result = await _gateway.RequestAsync(Request("file.read_text", ("path", _env.Combine(@"read\notes.txt"))));

        Assert.Equal(ActionStatus.Unavailable, result.Status);
    }

    [Fact]
    public void No_executor_can_be_added_after_sealing()
    {
        Assert.Throws<InvalidOperationException>(() => _gateway.Register(new RecordingExecutor("file.read_text")));
    }

    [Fact]
    public void Executors_for_tools_outside_the_catalog_are_rejected()
    {
        var gateway = new ActionGateway(_env.CreateController(), _modes, _stop, _confirmation, _audit, () => true);

        Assert.Throws<ArgumentException>(() => gateway.Register(new RecordingExecutor("policy.grant")));
    }

    [Fact]
    public async Task An_unsealed_gateway_refuses_requests()
    {
        var gateway = new ActionGateway(_env.CreateController(), _modes, _stop, _confirmation, _audit, () => true);

        await Assert.ThrowsAsync<InvalidOperationException>(() => gateway.RequestAsync(Request("companion.say", ("text", "hi"))));
    }

    [Fact]
    public void Available_tools_follow_the_mode_and_the_registered_executors()
    {
        Assert.Equal(["companion.say"], _gateway.GetAvailableTools().Select(t => t.Name));

        _modes.SetByUser(OperatingMode.CoPilot);

        Assert.Equal(
            ["companion.say", "browser.open_url", "app.launch", "file.create_text"],
            _gateway.GetAvailableTools().Select(t => t.Name));
    }

    [Fact]
    public async Task Every_decision_is_audited_and_sensitive_content_is_not_written_to_the_log()
    {
        _modes.SetByUser(OperatingMode.CoPilot);
        const string secret = "my-very-secret-document-body";

        await _gateway.RequestAsync(Request("file.create_text", ("path", _env.Combine(@"write\note.txt")), ("content", secret)));
        await _gateway.RequestAsync(Request("file.create_text", ("path", _env.Locations.PolicyFile), ("content", secret)));

        string log = File.ReadAllText(_audit.FilePath);
        Assert.DoesNotContain(secret, log, StringComparison.Ordinal);
        Assert.Contains("SelfProtection", log, StringComparison.Ordinal);
        Assert.True(AuditLog.Verify(_audit.FilePath).IsIntact);
    }

    [Fact]
    public async Task A_preview_refusal_denies_the_action_before_anyone_is_asked()
    {
        _modes.SetByUser(OperatingMode.CoPilot);
        var click = new PreviewingExecutor("ui.click") { Preview = ActionPreview.Refuse("Explorer isn't on the list of apps I may operate.", DenialKind.BlockedApplication) };
        ActionGateway gateway = CreateGateway(click);

        ActionResult result = await gateway.RequestAsync(Request("ui.click", ("element", "#4")));

        Assert.Equal(ActionStatus.Denied, result.Status);
        Assert.Contains("Explorer", result.Message, StringComparison.Ordinal);
        Assert.Empty(_confirmation.Requests);
        Assert.Empty(click.Calls);
    }

    [Fact]
    public async Task A_preview_can_raise_the_risk_so_operator_auto_approval_still_asks()
    {
        _modes.SetByUser(OperatingMode.Operator);
        var click = new PreviewingExecutor("ui.click") { Preview = new ActionPreview("Click \"Delete\" in File Explorer", RiskLevel.Destructive) };
        ActionGateway gateway = CreateGateway(click, doc => doc.AutoApproveSensitiveInOperatorMode = true);

        ActionResult result = await gateway.RequestAsync(Request("ui.click", ("element", "#4")));

        Assert.Equal(ActionStatus.Succeeded, result.Status);
        ConfirmationRequest prompt = Assert.Single(_confirmation.Requests);
        Assert.Equal(RiskLevel.Destructive, prompt.Risk);
        Assert.Equal("Click \"Delete\" in File Explorer", prompt.Summary);
        Assert.Single(click.Calls);
    }

    [Fact]
    public async Task Sensitive_previews_run_without_asking_when_operator_auto_approval_is_on()
    {
        _modes.SetByUser(OperatingMode.Operator);
        var click = new PreviewingExecutor("ui.click") { Preview = new ActionPreview("Click \"Bold\" in Notepad", RiskLevel.Sensitive) };
        ActionGateway gateway = CreateGateway(click, doc => doc.AutoApproveSensitiveInOperatorMode = true);

        Assert.Equal(ActionStatus.Succeeded, (await gateway.RequestAsync(Request("ui.click", ("element", "#4")))).Status);
        Assert.Empty(_confirmation.Requests);
    }

    [Fact]
    public async Task A_preview_can_insist_on_asking_even_when_operator_auto_approval_is_on()
    {
        _modes.SetByUser(OperatingMode.Operator);
        var click = new PreviewingExecutor("ui.click") { Preview = new ActionPreview("Click \"Bold\" in WINWORD", RiskLevel.Sensitive) { AlwaysAsk = true } };
        ActionGateway gateway = CreateGateway(click, doc => doc.AutoApproveSensitiveInOperatorMode = true);

        Assert.Equal(ActionStatus.Succeeded, (await gateway.RequestAsync(Request("ui.click", ("element", "#4")))).Status);
        Assert.Single(_confirmation.Requests);
    }

    [Fact]
    public async Task Requests_run_one_at_a_time_so_nothing_acts_while_approval_is_pending()
    {
        _modes.SetByUser(OperatingMode.CoPilot);
        _confirmation.WaitForever = true;
        Task<ActionResult> pending = _gateway.RequestAsync(Request("app.launch", ("application", "notepad")));
        await _confirmation.Opened.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Task<ActionResult> second = _gateway.RequestAsync(Request("companion.say", ("text", "meanwhile")));
        await Task.Delay(200);
        Assert.False(second.IsCompleted);
        Assert.Empty(_say.Calls);

        _stop.Engage("test");
        Assert.Equal(ActionStatus.Cancelled, (await pending.WaitAsync(TimeSpan.FromSeconds(5))).Status);
        Assert.Equal(ActionStatus.Denied, (await second.WaitAsync(TimeSpan.FromSeconds(5))).Status);
        Assert.Empty(_say.Calls);
    }

    private ActionGateway CreateGateway(IToolExecutor executor, Action<CursorAssistant.Security.Policy.PolicyDocument>? configure = null)
    {
        var gateway = new ActionGateway(_env.CreateController(configure), _modes, _stop, _confirmation, _audit, () => true);
        gateway.Register(executor);
        gateway.Seal();
        return gateway;
    }

    private sealed class PreviewingExecutor(string toolName) : IToolExecutor, IActionPreviewer
    {
        public string ToolName { get; } = toolName;

        public required ActionPreview Preview { get; init; }

        public List<ValidatedAction> Calls { get; } = [];

        public Task<ActionPreview> PreviewAsync(ValidatedAction action, CancellationToken cancellationToken) => Task.FromResult(Preview);

        public Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
        {
            Calls.Add(action);
            return Task.FromResult(ActionResult.Success(action.RequestId, "clicked"));
        }
    }

    private sealed class RecordingExecutor(string toolName) : IToolExecutor
    {
        public string ToolName { get; } = toolName;

        public List<ValidatedAction> Calls { get; } = [];

        public TimeSpan Delay { get; set; } = TimeSpan.Zero;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            if (Delay != TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken);
            }

            Calls.Add(action);
            return ActionResult.Success(action.RequestId, "done");
        }
    }

    private sealed class FakeConfirmation : IConfirmationPrompt
    {
        public bool Answer { get; set; } = true;

        public bool WaitForever { get; set; }

        public Action? WhileOpen { get; set; }

        public List<ConfirmationRequest> Requests { get; } = [];

        public TaskCompletionSource Opened { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<bool> ConfirmAsync(ConfirmationRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Opened.TrySetResult();
            WhileOpen?.Invoke();
            if (WaitForever)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return Answer;
        }
    }
}
