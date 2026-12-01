using System.Windows.Threading;
using CursorAssistant.Core.Desktop;
using CursorAssistant.Security.Gateway;

namespace CursorAssistant.App.Confirmation;

/// <summary>
/// Shows <see cref="ConfirmationWindow"/> next to the companion and waits for the user. A timeout
/// counts as a refusal; the emergency stop closes the dialog and cancels the request.
/// </summary>
internal sealed class DialogConfirmationPrompt : IConfirmationPrompt
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly Dispatcher _dispatcher;
    private readonly Func<(ScreenRect Anchor, MonitorDescriptor Monitor)> _placement;
    private readonly Action<bool> _openChanged;

    public DialogConfirmationPrompt(
        Dispatcher dispatcher,
        Func<(ScreenRect Anchor, MonitorDescriptor Monitor)> placement,
        Action<bool> openChanged)
    {
        _dispatcher = dispatcher;
        _placement = placement;
        _openChanged = openChanged;
    }

    public async Task<bool> ConfirmAsync(ConfirmationRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ConfirmationWindow? window = null;

        await _dispatcher.InvokeAsync(() =>
        {
            window = new ConfirmationWindow(request, Timeout);
            window.Decided += (_, approved) =>
            {
                decision.TrySetResult(approved);
                _openChanged(false);
            };
            (ScreenRect anchor, MonitorDescriptor monitor) = _placement();
            _openChanged(true);
            window.ShowNear(anchor, monitor);
        });

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Timeout);
        using (deadline.Token.Register(() => _dispatcher.InvokeAsync(() => window?.Decide(false))))
        {
            bool approved = await decision.Task.ConfigureAwait(false);

            // If the emergency stop (or caller) closed the dialog, report cancellation, not a refusal.
            cancellationToken.ThrowIfCancellationRequested();
            return approved;
        }
    }
}
