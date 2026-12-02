using System.Text.Json;
using System.Text.Json.Serialization;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Conversation;

namespace CursorAssistant.Core.Agent;

/// <summary>
/// The complete vocabulary between the broker and the agent process. The agent can ask for a model
/// completion, request a tool, show or speak text, and report its activity. Nothing else exists:
/// there is no message for modes, permissions, policy, settings, tools, or the emergency stop.
/// </summary>
public static class AgentProtocol
{
    public const int Version = 1;

    /// <summary>Upper bound for one serialized message in either direction.</summary>
    public const int MaxMessageBytes = 16 * 1024 * 1024;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(AgentReady), "agent_ready")]
[JsonDerivedType(typeof(UserTurn), "user_turn")]
[JsonDerivedType(typeof(CancelTurn), "cancel_turn")]
[JsonDerivedType(typeof(ResetConversation), "reset_conversation")]
[JsonDerivedType(typeof(ModelCall), "model_call")]
[JsonDerivedType(typeof(ModelStreamText), "model_text")]
[JsonDerivedType(typeof(ModelStreamCompleted), "model_completed")]
[JsonDerivedType(typeof(ModelStreamFailed), "model_failed")]
[JsonDerivedType(typeof(ToolCallRequest), "tool_request")]
[JsonDerivedType(typeof(ToolOutcome), "tool_outcome")]
[JsonDerivedType(typeof(SpeakText), "speak")]
[JsonDerivedType(typeof(ActivityChanged), "activity")]
[JsonDerivedType(typeof(TurnFinished), "turn_finished")]
public abstract record AgentMessage;

// ---- Agent -> broker ------------------------------------------------------------------------

/// <summary>Sent once after connecting. <paramref name="IntegrityLevel"/> is what the agent observed about its own token.</summary>
public sealed record AgentReady(int ProtocolVersion, string IntegrityLevel) : AgentMessage;

/// <summary>Ask the broker's model gateway for a completion. The broker adds the trusted system prompt and the tool list.</summary>
public sealed record ModelCall(string RequestId, string TurnId, IReadOnlyList<ChatMessage> Messages) : AgentMessage;

/// <summary>Ask the broker to perform a tool action. It is decided by the permission controller.</summary>
public sealed record ToolCallRequest(
    string CallId,
    string TurnId,
    string Tool,
    IReadOnlyDictionary<string, string> Arguments,
    string? Rationale) : AgentMessage;

/// <summary>Text for the user, streamed. <paramref name="Final"/> marks the end of the reply.</summary>
public sealed record SpeakText(string TurnId, string Text, bool Final) : AgentMessage;

public sealed record ActivityChanged(string TurnId, CompanionState State) : AgentMessage;

public sealed record TurnFinished(string TurnId, string Outcome) : AgentMessage;

// ---- Broker -> agent ------------------------------------------------------------------------

public sealed record UserTurn(string TurnId, string Text, string Source) : AgentMessage;

public sealed record CancelTurn(string TurnId) : AgentMessage;

public sealed record ResetConversation : AgentMessage;

public sealed record ModelStreamText(string RequestId, string Text) : AgentMessage;

public sealed record ModelStreamCompleted(string RequestId, ChatMessage Message, string StopReason) : AgentMessage;

public sealed record ModelStreamFailed(string RequestId, string Error) : AgentMessage;

public sealed record ToolOutcome(string CallId, ActionStatus Status, string Message, string? Output, IReadOnlyList<ImageAttachment>? Images = null) : AgentMessage;
