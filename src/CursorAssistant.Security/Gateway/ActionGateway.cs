using System.Security.Cryptography;
using System.Text;
using CursorAssistant.Core;
using CursorAssistant.Core.Actions;
using CursorAssistant.Security.Audit;
using CursorAssistant.Security.Tools;

namespace CursorAssistant.Security.Gateway;

/// <summary>
/// The single entry point for agent actions: decide, confirm if needed, re-check, execute, audit.
/// Executors are registered during startup and the gateway is then sealed; nothing can add a tool
/// afterwards. Requests run one at a time, so nothing the agent asks for can act while another
/// request is waiting for the user's approval.
/// </summary>
public sealed class ActionGateway : IActionGateway
{
    private readonly PermissionController _controller;
    private readonly ModeController _modes;
    private readonly EmergencyStop _stop;
    private readonly IConfirmationPrompt _confirmation;
    private readonly AuditLog _audit;
    private readonly Func<bool> _observationEnabled;
    private readonly Dictionary<string, IToolExecutor> _executors = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private volatile bool _sealed;

    public ActionGateway(
        PermissionController controller,
        ModeController modes,
        EmergencyStop stop,
        IConfirmationPrompt confirmation,
        AuditLog audit,
        Func<bool> observationEnabled)
    {
        _controller = controller;
        _modes = modes;
        _stop = stop;
        _confirmation = confirmation;
        _audit = audit;
        _observationEnabled = observationEnabled;
    }

    public bool IsSealed => _sealed;

    public void Register(IToolExecutor executor)
    {
        ArgumentNullException.ThrowIfNull(executor);
        if (_sealed)
        {
            throw new InvalidOperationException("The action gateway is sealed; executors can only be registered during startup.");
        }

        if (!ToolCatalog.TryGet(executor.ToolName, out _))
        {
            throw new ArgumentException($"'{executor.ToolName}' is not in the tool catalog.", nameof(executor));
        }

        if (!_executors.TryAdd(executor.ToolName, executor))
        {
            throw new ArgumentException($"An executor for '{executor.ToolName}' is already registered.", nameof(executor));
        }
    }

    public void Seal() => _sealed = true;

    public IReadOnlyList<ToolDescriptor> GetAvailableTools()
    {
        OperatingMode mode = OperatingModeExtensions.Min(_modes.Current, _controller.Policy.MaximumMode);
        return
        [
            .. ToolCatalog.All.Where(t =>
                _executors.ContainsKey(t.Name)
                && _controller.Policy.EnabledTools.Contains(t.Name)
                && t.MinimumMode <= mode),
        ];
    }

    public async Task<ActionResult> RequestAsync(ActionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_sealed)
        {
            throw new InvalidOperationException("The action gateway must be sealed before it accepts requests.");
        }

        CancellationToken stopToken = _stop.Token;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopToken);
        try
        {
            // Only the caller's token: if the emergency stop engages while this waits, the request
            // still reaches the permission check below, which denies it and records why.
            await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new ActionResult(request.RequestId, ActionStatus.Cancelled, "Cancelled.");
        }

        try
        {
            return await RunAsync(request, linked, stopToken).ConfigureAwait(false);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private async Task<ActionResult> RunAsync(ActionRequest request, CancellationTokenSource linked, CancellationToken stopToken)
    {
        PermissionDecision decision = _controller.Evaluate(request, CurrentContext());
        Audit("decision", request, decision, decision.Outcome.ToString(), decision.Reason);

        if (decision.Outcome == DecisionOutcome.Denied)
        {
            return new ActionResult(request.RequestId, ActionStatus.Denied, decision.Reason);
        }

        ToolDescriptor tool = decision.Tool!;
        if (!_executors.TryGetValue(tool.Name, out IToolExecutor? executor))
        {
            const string unavailable = "This tool is not available in this version of the assistant.";
            Audit("unavailable", request, decision, "Unavailable", unavailable);
            return new ActionResult(request.RequestId, ActionStatus.Unavailable, unavailable);
        }

        // Work out what the action will really touch before asking anyone, and raise the risk if the
        // live target warrants it (for example a button labelled "Delete").
        bool needsConfirmation = decision.Outcome == DecisionOutcome.RequiresConfirmation;
        string summary = decision.Summary ?? tool.Name;
        RiskLevel risk = tool.Risk;
        if (executor is IActionPreviewer previewer)
        {
            ActionPreview preview;
            try
            {
                preview = await previewer.PreviewAsync(new ValidatedAction(request.RequestId, tool, decision.NormalizedArguments), linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return Cancelled(request, decision, stopToken);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                string message = $"The action could not be prepared: {ex.Message}";
                Audit("result", request, decision, ActionStatus.Failed.ToString(), message);
                return ActionResult.Failure(request.RequestId, message);
            }

            if (preview.Refusal is not null)
            {
                PermissionDecision refused = PermissionDecision.Deny(preview.RefusalKind, preview.Refusal, tool);
                Audit("decision", request, refused, "Denied", preview.Refusal);
                return new ActionResult(request.RequestId, ActionStatus.Denied, preview.Refusal);
            }

            risk = preview.Risk > risk ? preview.Risk : risk;
            summary = preview.Summary;
            needsConfirmation |= preview.AlwaysAsk || _controller.RequiresConfirmation(risk, _modes.Current);
        }

        if (needsConfirmation)
        {
            bool approved;
            try
            {
                approved = await _confirmation.ConfirmAsync(
                    new ConfirmationRequest(request.RequestId, tool.Name, summary, risk, decision.NormalizedArguments, request.Rationale),
                    linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return Cancelled(request, decision, stopToken);
            }

            Audit("confirmation", request, decision, approved ? "Approved" : "Declined", approved ? "The user approved the action." : "The user declined the action.");
            if (!approved)
            {
                return new ActionResult(request.RequestId, ActionStatus.DeclinedByUser, "The user declined this action.");
            }

            // The mode, the stop, or the file system may have changed while the dialog was open.
            PermissionDecision recheck = _controller.Evaluate(request, CurrentContext());
            if (recheck.Outcome == DecisionOutcome.Denied)
            {
                Audit("decision", request, recheck, "Denied", recheck.Reason);
                return new ActionResult(request.RequestId, ActionStatus.Denied, recheck.Reason);
            }

            decision = recheck;
        }

        try
        {
            linked.Token.ThrowIfCancellationRequested();
            var action = new ValidatedAction(request.RequestId, tool, decision.NormalizedArguments);
            ActionResult result = await executor.ExecuteAsync(action, linked.Token).ConfigureAwait(false);
            result = result with { RequestId = request.RequestId };
            Audit("result", request, decision, result.Status.ToString(), result.Message, result.Images.Count);
            return result;
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            return Cancelled(request, decision, stopToken);
        }
        catch (Exception ex)
        {
            string message = $"The action failed: {ex.Message}";
            Audit("result", request, decision, ActionStatus.Failed.ToString(), message);
            return ActionResult.Failure(request.RequestId, message);
        }
    }

    private PermissionContext CurrentContext() => new(_modes.Current, _stop.IsEngaged, _observationEnabled());

    private ActionResult Cancelled(ActionRequest request, PermissionDecision decision, CancellationToken stopToken)
    {
        string message = stopToken.IsCancellationRequested ? "Cancelled by the emergency stop." : "Cancelled.";
        Audit("result", request, decision, ActionStatus.Cancelled.ToString(), message);
        return new ActionResult(request.RequestId, ActionStatus.Cancelled, message);
    }

    private void Audit(string eventType, ActionRequest request, PermissionDecision decision, string outcome, string reason, int images = 0)
    {
        _audit.Record(eventType, new Dictionary<string, string?>
        {
            ["request"] = request.RequestId.ToString("N"),
            ["tool"] = Truncate(request.ToolName, 64),
            ["mode"] = _modes.Current.ToString(),
            ["outcome"] = outcome,
            ["denial"] = decision.Denial == DenialKind.None ? null : decision.Denial.ToString(),
            ["reason"] = Truncate(reason, 512),
            ["arguments"] = DescribeArguments(request, decision.Tool),
            ["images"] = images > 0 ? images.ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
        });
    }

    /// <summary>Argument values for the log; values marked sensitive are reduced to a length and hash.</summary>
    internal static string DescribeArguments(ActionRequest request, ToolDescriptor? tool)
    {
        var parts = new List<string>();
        foreach ((string name, string value) in request.Arguments.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            ArgumentSpec? spec = tool?.FindArgument(name);
            if (spec is null)
            {
                // Unknown argument: record only that it was present.
                parts.Add($"{Truncate(name, 64)}=<unrecognized>");
            }
            else if (spec.Sensitive)
            {
                string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];
                parts.Add($"{name}=<redacted length={value.Length} sha256={digest}>");
            }
            else
            {
                parts.Add($"{name}={Truncate(value, 256)}");
            }
        }

        return string.Join("; ", parts);
    }

    private static string Truncate(string? value, int max) =>
        value is null ? string.Empty : value.Length <= max ? value : value[..max] + "...";
}
