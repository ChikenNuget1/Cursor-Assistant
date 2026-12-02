namespace CursorAssistant.Core.Actions;

/// <summary>A request from the agent to perform one tool action.</summary>
/// <param name="ToolName">Name of a tool in the trusted catalog.</param>
/// <param name="Arguments">Raw argument values exactly as the model produced them.</param>
/// <param name="Rationale">The agent's stated reason. Shown to the user as unverified.</param>
public sealed record ActionRequest(
    string ToolName,
    IReadOnlyDictionary<string, string> Arguments,
    string? Rationale = null)
{
    public Guid RequestId { get; init; } = Guid.NewGuid();
}

public enum ActionStatus
{
    Succeeded,
    Failed,
    Denied,
    DeclinedByUser,
    Cancelled,
    Unavailable,
}

/// <summary>The outcome of an action request, reported back to the agent.</summary>
public sealed record ActionResult(Guid RequestId, ActionStatus Status, string Message, string? Output = null)
{
    public bool IsSuccess => Status == ActionStatus.Succeeded;

    /// <summary>Images produced by the action (for example a screenshot), passed to the model with the result.</summary>
    public IReadOnlyList<Conversation.ImageAttachment> Images { get; init; } = [];

    public static ActionResult Success(Guid requestId, string message, string? output = null) =>
        new(requestId, ActionStatus.Succeeded, message, output);

    public static ActionResult Failure(Guid requestId, string message) =>
        new(requestId, ActionStatus.Failed, message);
}

/// <summary>
/// The only surface through which the agent may affect the computer. The implementation lives on
/// the trusted side and decides every request.
/// </summary>
public interface IActionGateway
{
    /// <summary>Tools the agent can currently use: enabled by policy, implemented, and allowed in the current mode.</summary>
    IReadOnlyList<ToolDescriptor> GetAvailableTools();

    Task<ActionResult> RequestAsync(ActionRequest request, CancellationToken cancellationToken = default);
}
