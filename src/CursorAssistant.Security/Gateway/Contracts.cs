using CursorAssistant.Core.Actions;

namespace CursorAssistant.Security.Gateway;

/// <summary>
/// An action that has passed every check. Only <see cref="ActionGateway"/> can create one, so an
/// executor can rely on its arguments being canonical and permitted.
/// </summary>
public sealed class ValidatedAction
{
    internal ValidatedAction(Guid requestId, ToolDescriptor tool, IReadOnlyDictionary<string, string> arguments)
    {
        RequestId = requestId;
        Tool = tool;
        Arguments = arguments;
    }

    public Guid RequestId { get; }

    public ToolDescriptor Tool { get; }

    public IReadOnlyDictionary<string, string> Arguments { get; }

    public string Argument(string name) => Arguments[name];
}

/// <summary>
/// What an action will actually do, worked out from the live screen before anything happens: a
/// description for the approval dialog, the real risk (which may be higher than the tool's), or a
/// refusal.
/// </summary>
public sealed record ActionPreview(string Summary, RiskLevel Risk)
{
    public string? Refusal { get; init; }

    public DenialKind RefusalKind { get; init; } = DenialKind.InvalidArguments;

    /// <summary>Ask the user even where the mode and policy would otherwise skip the approval.</summary>
    public bool AlwaysAsk { get; init; }

    public static ActionPreview Refuse(string reason, DenialKind kind = DenialKind.InvalidArguments) =>
        new(string.Empty, RiskLevel.ReadOnly) { Refusal = reason, RefusalKind = kind };
}

/// <summary>Executors whose target is only known at run time implement this; the gateway calls it before asking the user.</summary>
public interface IActionPreviewer
{
    Task<ActionPreview> PreviewAsync(ValidatedAction action, CancellationToken cancellationToken);
}

/// <summary>Carries out one tool. Implementations are registered at startup by trusted code.</summary>
public interface IToolExecutor
{
    string ToolName { get; }

    Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken);
}

public sealed record ConfirmationRequest(
    Guid RequestId,
    string ToolName,
    string Summary,
    RiskLevel Risk,
    IReadOnlyDictionary<string, string> Arguments,
    string? Rationale);

/// <summary>
/// Asks the user, through the broker's own UI, whether an action may proceed. The agent only ever
/// learns the answer.
/// </summary>
public interface IConfirmationPrompt
{
    Task<bool> ConfirmAsync(ConfirmationRequest request, CancellationToken cancellationToken);
}
