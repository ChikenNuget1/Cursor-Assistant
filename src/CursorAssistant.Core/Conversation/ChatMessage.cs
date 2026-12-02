namespace CursorAssistant.Core.Conversation;

public enum ChatRole
{
    User,
    Assistant,
    Tool,
}

/// <summary>A tool call the model made. <see cref="Name"/> is the catalog name, e.g. <c>browser.open_url</c>.</summary>
public sealed record ToolCall(string Id, string Name, string ArgumentsJson);

/// <summary>An image sent to the model (screen context, Phase 3).</summary>
public sealed record ImageAttachment(string MediaType, string Base64Data);

/// <summary>
/// The provider-native form of an assistant message, replayed unchanged when the same provider
/// serves the next request. This preserves data the neutral form cannot express, such as signed
/// thinking blocks or reasoning content that the provider requires back in tool loops.
/// </summary>
public sealed record ProviderPayload(string Provider, string Model, string Json);

public sealed record ModelUsage(long InputTokens, long OutputTokens);

/// <summary>A provider-neutral conversation message.</summary>
public sealed record ChatMessage
{
    public required ChatRole Role { get; init; }

    public string Text { get; init; } = string.Empty;

    public IReadOnlyList<ToolCall> ToolCalls { get; init; } = [];

    /// <summary>For <see cref="ChatRole.Tool"/> messages: the call this result answers.</summary>
    public string? ToolCallId { get; init; }

    public bool IsError { get; init; }

    public IReadOnlyList<ImageAttachment> Images { get; init; } = [];

    public ProviderPayload? Payload { get; init; }

    public static ChatMessage User(string text) => new() { Role = ChatRole.User, Text = text };

    public static ChatMessage ToolResult(string toolCallId, string text, bool isError, IReadOnlyList<ImageAttachment>? images = null) =>
        new() { Role = ChatRole.Tool, ToolCallId = toolCallId, Text = text, IsError = isError, Images = images ?? [] };
}

/// <summary>Normalized reasons a model stopped generating.</summary>
public static class StopReasons
{
    public const string EndTurn = "end_turn";
    public const string ToolUse = "tool_use";
    public const string MaxTokens = "max_tokens";
    public const string Refusal = "refusal";
    public const string Other = "other";
}
