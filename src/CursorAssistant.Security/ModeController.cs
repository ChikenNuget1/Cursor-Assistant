using CursorAssistant.Core;

namespace CursorAssistant.Security;

/// <summary>
/// Holds the operating mode. Only trusted UI code receives a reference to this object; the agent's
/// interfaces have no way to reach it. The ceiling is the policy maximum, lowered to Companion when
/// the process is elevated.
/// </summary>
public sealed class ModeController
{
    private readonly object _gate = new();
    private OperatingMode _current;

    public ModeController(OperatingMode policyMaximum, OperatingMode startupMode, bool processIsElevated)
    {
        Ceiling = processIsElevated ? OperatingMode.Companion : policyMaximum;
        _current = OperatingModeExtensions.Min(startupMode, Ceiling);
    }

    public event EventHandler<OperatingMode>? ModeChanged;

    public OperatingMode Ceiling { get; }

    public OperatingMode Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>Applies a mode the user chose in trusted UI. Returns the mode actually in effect.</summary>
    public OperatingMode SetByUser(OperatingMode requested)
    {
        OperatingMode applied = OperatingModeExtensions.Min(requested, Ceiling);
        bool changed;
        lock (_gate)
        {
            changed = _current != applied;
            _current = applied;
        }

        if (changed)
        {
            ModeChanged?.Invoke(this, applied);
        }

        return applied;
    }
}
