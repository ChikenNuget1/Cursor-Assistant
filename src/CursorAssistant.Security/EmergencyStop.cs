namespace CursorAssistant.Security;

/// <summary>
/// Cancels all assistant activity at once and keeps refusing new actions until the user resumes.
/// Engaging is available to anything on the trusted side; resuming is only wired to user controls.
/// </summary>
public sealed class EmergencyStop
{
    private readonly object _gate = new();
    private CancellationTokenSource _cts = new();
    private bool _engaged;

    public event EventHandler<string>? Engaged;

    public event EventHandler? Resumed;

    public bool IsEngaged
    {
        get
        {
            lock (_gate)
            {
                return _engaged;
            }
        }
    }

    /// <summary>Cancelled when the stop is engaged. Capture it at the start of each operation.</summary>
    public CancellationToken Token
    {
        get
        {
            lock (_gate)
            {
                return _cts.Token;
            }
        }
    }

    public void Engage(string reason)
    {
        CancellationTokenSource toCancel;
        lock (_gate)
        {
            if (_engaged)
            {
                return;
            }

            _engaged = true;
            toCancel = _cts;
        }

        // Cancel outside the lock: callbacks may run synchronously.
        toCancel.Cancel();
        Engaged?.Invoke(this, reason);
    }

    /// <summary>Clears the stop. Only user-facing controls call this.</summary>
    public void ResumeByUser()
    {
        lock (_gate)
        {
            if (!_engaged)
            {
                return;
            }

            // The old source is left for the GC rather than disposed, so tokens already handed out
            // stay safe to use.
            _cts = new CancellationTokenSource();
            _engaged = false;
        }

        Resumed?.Invoke(this, EventArgs.Empty);
    }
}
