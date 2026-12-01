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
