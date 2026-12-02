using CursorAssistant.App.Platform;
using CursorAssistant.Vision;

namespace CursorAssistant.App.Executors;

/// <summary>
/// The broker's memory of what the assistant last read: the window it read with its numbered
/// elements, and the numbered window list. The ui tools act on the window read last, not on whatever
/// has focus, so the user can switch windows while the assistant works. Numbers are only honoured for
/// a short time, so the assistant can never act on something it did not just see.
/// </summary>
internal sealed class InteractionSession
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(3);

    private readonly object _gate = new();
    private WindowInfo? _readWindow;
    private WindowReading? _reading;
    private DateTime _readAt;
    private IReadOnlyList<WindowInfo> _windows = [];
    private DateTime _listedAt;

    public void SetReading(WindowInfo window, WindowReading reading)
    {
        lock (_gate)
        {
            _readWindow = window;
            _reading = reading;
            _readAt = DateTime.UtcNow;
        }
    }

    public void SetWindows(IReadOnlyList<WindowInfo> windows)
    {
        lock (_gate)
        {
            _windows = windows;
            _listedAt = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// The window the ui tools act on: the one read last, as long as the reading is recent. It does
    /// not have to be in front; callers check it is still open before acting.
    /// </summary>
    public (WindowInfo? Window, string? Problem) ResolveTarget()
    {
        lock (_gate)
        {
            if (_reading is null || _readWindow is null)
            {
                return (null, "Read the window to act on with screen.read_window first (for a window in the background, pass its number from window.list).");
            }

            if (DateTime.UtcNow - _readAt > MaxAge)
            {
                return (null, "That reading is out of date. Read the window again.");
            }

            return (_readWindow, null);
        }
    }

    /// <summary>Finds a numbered element of the last reading, together with the window it belongs to.</summary>
    public (WindowInfo? Window, UiElementRef? Element, string? Problem) ResolveElement(string? id)
    {
        lock (_gate)
        {
            (WindowInfo? window, string? problem) = ResolveTarget();
            if (window is null)
            {
                return (null, null, problem);
            }

            if (!TryParseNumber(id, out int number) || !_reading!.Elements.TryGetValue(number, out UiElementRef? element))
            {
                return (null, null, $"There is no element #{id} in the last reading. Use a number shown in screen.read_window.");
            }

            return (window, element, null);
        }
    }

    public (WindowInfo? Window, string? Problem) ResolveWindow(string? id)
    {
        lock (_gate)
        {
            if (_windows.Count == 0)
            {
                return (null, "List the windows with window.list first, then use the numbers it shows.");
            }

            if (DateTime.UtcNow - _listedAt > MaxAge)
            {
                return (null, "That window list is out of date. List the windows again.");
            }

            return TryParseNumber(id, out int number) && number >= 1 && number <= _windows.Count
                ? (_windows[number - 1], null)
                : (null, $"There is no window {id} in the last list.");
        }
    }

    private static bool TryParseNumber(string? id, out int number)
    {
        string text = (id ?? string.Empty).Trim().TrimStart('#', 'W', 'w');
        return int.TryParse(text, out number);
    }
}
