using System.Diagnostics;
using System.Windows.Threading;
using CursorAssistant.Core.Actions;
using CursorAssistant.Core.Desktop;
using CursorAssistant.Security.Gateway;
using CursorAssistant.Security.Tools;

namespace CursorAssistant.App.Executors;

/// <summary>Shows text in the speech bubble.</summary>
internal sealed class SayExecutor(Dispatcher dispatcher, Action<string> show) : IToolExecutor
{
    public string ToolName => ToolCatalog.Say.Name;

    public async Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        await dispatcher.InvokeAsync(() => show(action.Argument("text")), DispatcherPriority.Normal, cancellationToken);
        return ActionResult.Success(action.RequestId, "The message was shown to the user.");
    }
}

/// <summary>Describes the window the user is working in. Lights the screen indicator each time.</summary>
internal sealed class ActiveWindowExecutor(Dispatcher dispatcher, Func<WindowSnapshot?> snapshot, Action observed) : IToolExecutor
{
    public string ToolName => ToolCatalog.ActiveWindow.Name;

    public async Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        WindowSnapshot? window = await dispatcher.InvokeAsync(
            () =>
            {
                observed();
                return snapshot();
            },
            DispatcherPriority.Normal,
            cancellationToken);

        return window is null
            ? ActionResult.Failure(action.RequestId, "No active window could be identified.")
            : ActionResult.Success(action.RequestId, "Looked at the active window.", window.Describe());
    }
}

/// <summary>Hands an already-validated http(s) URL to the default browser.</summary>
internal sealed class OpenUrlExecutor : IToolExecutor
{
    public string ToolName => ToolCatalog.OpenUrl.Name;

    public Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string url = action.Argument("url");
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();

        // Windows accepted the request; whether the page loaded is up to the browser.
        return Task.FromResult(ActionResult.Success(action.RequestId, $"Asked Windows to open {url} in the default browser."));
    }
}

/// <summary>Starts an allowlisted application by its policy-defined command. No arguments are ever passed.</summary>
internal sealed class LaunchApplicationExecutor(IReadOnlyDictionary<string, string> allowed) : IToolExecutor
{
    public string ToolName => ToolCatalog.LaunchApplication.Name;

    public Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string name = action.Argument("application");
        if (!allowed.TryGetValue(name, out string? command))
        {
            return Task.FromResult(ActionResult.Failure(action.RequestId, $"'{name}' is no longer on the allowlist."));
        }

        Process.Start(new ProcessStartInfo(command) { UseShellExecute = true })?.Dispose();
        return Task.FromResult(ActionResult.Success(action.RequestId, $"Started {name}."));
    }
}
