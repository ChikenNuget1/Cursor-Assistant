using CursorAssistant.App.Platform;
using CursorAssistant.Vision;

namespace CursorAssistant.App.Executors;

/// <summary>
/// The broker's memory of what the assistant last read: the numbered elements of the active window
/// and the numbered window list. Numbers are only honoured for the same window and for a short time,
/// so the assistant can never act on something it did not just see.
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

    /// <summary>Finds a numbered element, checking it belongs to the window the user is in now.</summary>
    public (UiElementRef? Element, string? Problem) ResolveElement(string? id, WindowInfo current)
    {
        lock (_gate)
        {
            if (_reading is null || _readWindow is null)
            {
                return (null, "Read the window with screen.read_window first, then use the element numbers it shows.");
            }

            if (_readWindow.Handle != current.Handle || _readWindow.ProcessId != current.ProcessId)
            {
                return (null, "The active window has changed since it was read. Read it again.");
            }

            if (DateTime.UtcNow - _readAt > MaxAge)
            {
                return (null, "That reading is out of date. Read the window again.");
            }

            if (!TryParseNumber(id, out int number) || !_reading.Elements.TryGetValue(number, out UiElementRef? element))
            {
                return (null, $"There is no element #{id} in the last reading. Use a number shown in screen.read_window.");
            }

            return (element, null);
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
