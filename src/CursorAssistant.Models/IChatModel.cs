using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Conversation;

namespace CursorAssistant.Models;

/// <summary>Everything a provider needs for one completion. Built by the broker, never by the agent.</summary>
public sealed record ModelRequest(string SystemPrompt, IReadOnlyList<ChatMessage> Messages, IReadOnlyList<ToolDescriptor> Tools);

public abstract record ModelStreamEvent;

public sealed record ModelTextDelta(string Text) : ModelStreamEvent;

/// <summary>The finished assistant message, including tool calls and the provider-native payload.</summary>
public sealed record ModelCompleted(ChatMessage Message, string StopReason, ModelUsage? Usage) : ModelStreamEvent;

/// <summary>A provider adapter. Implementations translate the neutral conversation to one vendor's API.</summary>
public interface IChatModel
{
    string Provider { get; }

    string Model { get; }

    IAsyncEnumerable<ModelStreamEvent> StreamAsync(ModelRequest request, CancellationToken cancellationToken);
}

/// <summary>A failure with a message fit to show the user.</summary>
public sealed class ModelException : Exception
{
    public ModelException(string message, bool retryable, Exception? inner = null)
        : base(message, inner)
    {
        Retryable = retryable;
    }

    public bool Retryable { get; }
}
