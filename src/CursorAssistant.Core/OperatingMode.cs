namespace CursorAssistant.Core;

/// <summary>
/// How much authority the user has delegated to the assistant. Only the user can change it, through
/// the broker's own UI. No agent-facing API sets it.
/// </summary>
public enum OperatingMode
{
    /// <summary>Listen, answer, and show information. No computer actions beyond presentation.</summary>
    Companion = 0,

    /// <summary>Individual, reversible actions within the permission policy.</summary>
    CoPilot = 1,

    /// <summary>Autonomous multi-step tasks, still bounded by the permission policy.</summary>
    Operator = 2,
}

public static class OperatingModeExtensions
{
    public static string DisplayName(this OperatingMode mode) => mode switch
    {
        OperatingMode.Companion => "Companion",
        OperatingMode.CoPilot => "Co-pilot",
        OperatingMode.Operator => "Operator",
        _ => mode.ToString(),
    };

    public static OperatingMode Min(OperatingMode a, OperatingMode b) => a <= b ? a : b;
}
