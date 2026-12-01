namespace CursorAssistant.Core;

/// <summary>What the companion is visibly doing. Every state has a distinct appearance.</summary>
public enum CompanionState
{
    Idle,
    Listening,
    Thinking,
    Speaking,
    Browsing,
    Acting,
    AwaitingConfirmation,
    Error,
}
