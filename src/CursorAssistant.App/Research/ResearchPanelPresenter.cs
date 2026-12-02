using System.Windows.Threading;
using CursorAssistant.App.Executors;
using CursorAssistant.App.Platform;
using CursorAssistant.Core.Desktop;
using CursorAssistant.Research;
using CursorAssistant.Security.Urls;

namespace CursorAssistant.App.Research;

/// <summary>
/// Owns the research panel: picks its monitor (the one in settings, else one the user isn't working
/// on), and shows it there without taking focus. Runs on the UI thread.
/// </summary>
internal sealed class ResearchPanelPresenter : IResearchPresenter
{
    private readonly Dispatcher _dispatcher;
    private readonly UrlGuard _urls;
    private readonly string _dataFolder;
    private readonly Func<string?> _preferredMonitor;
    private readonly Func<string?> _userMonitor;
    private readonly Func<ScreenRect?> _companion;
    private ResearchPanelWindow? _window;

    /// <param name="dataFolder">WebView2's working folder. Pages open in private mode, so it keeps no history or sign-ins.</param>
    /// <param name="preferredMonitor">The device chosen in settings, or empty for automatic.</param>
    /// <param name="userMonitor">The device of the window the user is working in.</param>
    /// <param name="companion">The companion's bounds while it is visible.</param>
    public ResearchPanelPresenter(
        Dispatcher dispatcher,
        UrlGuard urls,
        string dataFolder,
        Func<string?> preferredMonitor,
        Func<string?> userMonitor,
        Func<ScreenRect?> companion)
    {
        _dispatcher = dispatcher;
        _urls = urls;
        _dataFolder = dataFolder;
        _preferredMonitor = preferredMonitor;
        _userMonitor = userMonitor;
        _companion = companion;
    }

    public bool IsShowing => _window is { IsVisible: true };

    /// <summary>The open panel, if any. For tests.</summary>
    internal ResearchPanelWindow? Window => _window;

    public Task<string> ShowAsync(ResearchView view, CancellationToken cancellationToken) =>
        _dispatcher.InvokeAsync(() => Show(view), DispatcherPriority.Normal, cancellationToken).Task;

    /// <returns>Where the panel went, in words the model can repeat to the user.</returns>
    public string Show(ResearchView view)
    {
        IReadOnlyList<MonitorDescriptor> monitors = DisplayService.GetMonitors();
        string? user = _userMonitor();
        ScreenRect? companion = _companion();
        string? companionDevice = companion is { } c ? Placement.MonitorFor(monitors, c).DeviceName : null;
        MonitorDescriptor monitor = ResearchPanelPlacement.ChooseMonitor(monitors, _preferredMonitor(), user, companionDevice);

        if (_window is null)
        {
            var window = new ResearchPanelWindow(_urls, _dataFolder);
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_window, window))
                {
                    _window = null;
                }
            };
            _window = window;
        }

        _window.ShowResearch(view);
        _window.PlaceAndShow(ResearchPanelPlacement.Bounds(monitor, companion));

        string name = DisplayService.FriendlyName(monitor);
        return string.Equals(monitor.DeviceName, user, StringComparison.OrdinalIgnoreCase)
            ? $"{name}, beside the user's window (it's the monitor they're using)"
            : $"{name}, which isn't the monitor the user is working on";
    }

    public void Close() => _window?.Close();
}
