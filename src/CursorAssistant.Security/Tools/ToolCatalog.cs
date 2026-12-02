using CursorAssistant.Core;
using CursorAssistant.Core.Actions;

namespace CursorAssistant.Security.Tools;

/// <summary>
/// Every tool that can ever exist, compiled into the trusted side. The agent cannot add, remove, or
/// alter entries; the policy can only disable them. There is deliberately no tool that touches modes,
/// permissions, policy, the tool list, models, updates, logs, or the emergency stop.
/// </summary>
public static class ToolCatalog
{
    public static readonly ToolDescriptor Say = new(
        "companion.say",
        "Show a short message in the companion's speech bubble.",
        ToolCategory.Presentation,
        OperatingMode.Companion,
        RiskLevel.ReadOnly,
        [new ArgumentSpec("text", "Message to show, at most 500 characters.", MaxLength: 500)],
        "Say \"{text}\"");

    public static readonly ToolDescriptor ActiveWindow = new(
        "screen.active_window",
        "Describe the window the user is working in: its title, application, and monitor.",
        ToolCategory.Observation,
        OperatingMode.Companion,
        RiskLevel.ReadOnly,
        [],
        "Look at the active window");

    public static readonly ToolDescriptor ReadWindow = new(
        "screen.read_window",
        "Read the text and controls of the window the user is working in, or of another window by its number " +
        "from window.list, through Windows accessibility, without bringing it to the front. The ui tools then act " +
        "on the window read last, even if the user switches to another one. Precise and cheap for editors, " +
        "terminals, browsers, documents, and dialogs. Games and custom-drawn apps expose little; use screen.capture for those.",
        ToolCategory.Observation,
        OperatingMode.Companion,
        RiskLevel.ReadOnly,
        [new ArgumentSpec("window", "Optional window number from the latest window.list. Default: the window the user is working in.", Required: false, MaxLength: 8)],
        "Read a window");

    public static readonly ToolDescriptor CaptureScreen = new(
        "screen.capture",
        "Take a screenshot of the window the user is working in, or of the whole monitor, and see it. " +
        "Use it when the answer depends on what something looks like, or when screen.read_window found too little.",
        ToolCategory.Observation,
        OperatingMode.Companion,
        RiskLevel.ReadOnly,
        [new ArgumentSpec("area", "'window' (default) for the active window, or 'screen' for its whole monitor.", Required: false, MaxLength: 16, AllowedValues: ["window", "screen"])],
        "Take a screenshot");

    public static readonly ToolDescriptor OpenUrl = new(
        "browser.open_url",
        "Open a web page in the user's default browser. Only http and https addresses are accepted.",
        ToolCategory.Browser,
        OperatingMode.CoPilot,
        RiskLevel.Reversible,
        [new ArgumentSpec("url", "Absolute http or https URL.", Resource: ResourceKind.Url)],
        "Open {url}");

    public static readonly ToolDescriptor WebSearch = new(
        "web.search",
        "Search the web. Returns numbered sources, each graded by who publishes it (Official, Reputable, Community, or Unverified, " +
        "and possibly outdated), with a snippet. The numbers stay valid for the whole conversation. Read a source with web.read_page " +
        "and show the best ones to the user with research.show. Queries go to the user's search provider: never put passwords, " +
        "personal details, or private text from the screen in them.",
        ToolCategory.Research,
        OperatingMode.Companion,
        RiskLevel.ReadOnly,
        [
            new ArgumentSpec("query", "What to search for, with specific names and terms, at most 300 characters.", MaxLength: 300, Sensitive: true),
            new ArgumentSpec("recency", "Optional: only pages from the last day, week, month, or year.", Required: false, MaxLength: 8, AllowedValues: ["day", "week", "month", "year"]),
            new ArgumentSpec("topic", "Optional: 'news' for current events, otherwise 'general' (the default).", Required: false, MaxLength: 8, AllowedValues: ["general", "news"]),
        ],
        "Search the web for {query}");

    public static readonly ToolDescriptor ReadPage = new(
        "web.read_page",
        "Read the text of a source from web.search, by its number. The search provider fetches the page, not this PC. " +
        "On a long page, give a focus to get only the passages about something specific.",
        ToolCategory.Research,
        OperatingMode.Companion,
        RiskLevel.ReadOnly,
        [
            new ArgumentSpec("source", "Source number from web.search, for example '3'.", MaxLength: 12),
            new ArgumentSpec("focus", "Optional: what to look for on the page, at most 200 characters.", Required: false, MaxLength: 200, Sensitive: true),
        ],
        "Read source {source}");

    public static readonly ToolDescriptor ShowResearch = new(
        "research.show",
        "Show the user a research panel with a short summary and the sources it is based on, by their numbers from web.search. " +
        "It opens on another monitor than the one the user is working on when there is one (or the monitor chosen in settings), " +
        "shows the best source's page, and never takes focus from what the user is doing.",
        ToolCategory.Presentation,
        OperatingMode.Companion,
        RiskLevel.ReadOnly,
        [
            new ArgumentSpec("topic", "A few words naming what was researched, at most 120 characters.", MaxLength: 120),
            new ArgumentSpec("summary", "The answer as short plain-text lines or paragraphs, at most 1500 characters.", MaxLength: 1500),
            new ArgumentSpec("sources", $"Source numbers to list, best first, separated by commas, for example '4, 1, 6'. At most {MaxShownSources}.", MaxLength: 40),
        ],
        "Show research about {topic}");

    /// <summary>The most sources one research panel lists.</summary>
    public const int MaxShownSources = 8;

    public static readonly ToolDescriptor LaunchApplication = new(
        "app.launch",
        "Open an installed application by the name it has in the Start menu, for example 'Google Chrome' or 'Calculator'. " +
        "It can't open files or web addresses or pass options; terminals, system tools, installers, and command-line programs are refused.",
        ToolCategory.Application,
        OperatingMode.CoPilot,
        RiskLevel.Sensitive,
        [new ArgumentSpec("application", "The application's name as shown in the Start menu.", Resource: ResourceKind.Application, MaxLength: 64)],
        "Open {application}");

    /// <summary>Keys and shortcuts the assistant may press. Clipboard shortcuts are excluded on purpose.</summary>
    public static readonly IReadOnlyList<string> AllowedKeys =
    [
        "Enter", "Tab", "Shift+Tab", "Escape", "Space", "Backspace", "Delete",
        "Up", "Down", "Left", "Right", "Home", "End", "PageUp", "PageDown",
        "Ctrl+Home", "Ctrl+End", "Ctrl+A", "Ctrl+Z", "Ctrl+Y", "Ctrl+S", "Ctrl+F", "Ctrl+N", "Ctrl+T", "F5",
    ];

    private static readonly ArgumentSpec ElementArgument =
        new("element", "Element number from the latest screen.read_window, for example '7'.", MaxLength: 8);

    private static readonly ArgumentSpec WindowArgument =
        new("window", "Window number from the latest window.list, for example '2'.", MaxLength: 8);

    public static readonly ToolDescriptor Click = new(
        "ui.click",
        "Click, press, toggle, select, or expand an element, by its number from the latest screen.read_window, in the window that was read. " +
        "Works through accessibility, even with that window in the background; the user's mouse is only borrowed when nothing else works.",
        ToolCategory.Input,
        OperatingMode.CoPilot,
        RiskLevel.Sensitive,
        [ElementArgument],
        "Click element {element}");

    public static readonly ToolDescriptor SetText = new(
        "ui.set_text",
        "Replace the text in an edit box or document, by its number from the latest screen.read_window, in the window that was read.",
        ToolCategory.Input,
        OperatingMode.CoPilot,
        RiskLevel.Sensitive,
        [ElementArgument, new ArgumentSpec("text", "The text to enter.", MaxLength: 10_000)],
        "Type into element {element}: {text}");

    public static readonly ToolDescriptor PressKeys = new(
        "ui.press_keys",
        "Press a key or shortcut in the window read last with screen.read_window. If it is in the background it comes to the front for a moment, " +
        "so prefer ui.click when a button does the same. Allowed: " + string.Join(", ", AllowedKeys) + ".",
        ToolCategory.Input,
        OperatingMode.CoPilot,
        RiskLevel.Sensitive,
        [new ArgumentSpec("keys", "The key or shortcut.", MaxLength: 32, AllowedValues: AllowedKeys)],
        "Press {keys}");

    public static readonly ToolDescriptor Scroll = new(
        "ui.scroll",
        "Scroll the window read last with screen.read_window, or a scrollable element in it (by its number from that reading).",
        ToolCategory.Input,
        OperatingMode.CoPilot,
        RiskLevel.Reversible,
        [
            new ArgumentSpec("direction", "up, down, left, or right.", MaxLength: 8, AllowedValues: ["up", "down", "left", "right"]),
            ElementArgument with { Required = false },
        ],
        "Scroll {direction}");

    public static readonly ToolDescriptor ListWindows = new(
        "window.list",
        "List the open windows (title, application, monitor, state), numbered for the window tools.",
        ToolCategory.Observation,
        OperatingMode.Companion,
        RiskLevel.ReadOnly,
        [],
        "List open windows");

    public static readonly ToolDescriptor FocusWindow = new(
        "window.focus",
        "Bring a window to the front, by its number from window.list.",
        ToolCategory.WindowManagement,
        OperatingMode.CoPilot,
        RiskLevel.Reversible,
        [WindowArgument],
        "Bring window {window} to the front");

    public static readonly ToolDescriptor ArrangeWindow = new(
        "window.arrange",
        "Minimize, restore, or maximize a window, or move it to another monitor, by its number from window.list.",
        ToolCategory.WindowManagement,
        OperatingMode.CoPilot,
        RiskLevel.Reversible,
        [
            WindowArgument,
            new ArgumentSpec("action", "minimize, restore, maximize, or move_to_monitor.", MaxLength: 16, AllowedValues: ["minimize", "restore", "maximize", "move_to_monitor"]),
            new ArgumentSpec("monitor", "For move_to_monitor: the monitor number, 1 being the first.", Required: false, MaxLength: 2),
        ],
        "{action} window {window}");

    public static readonly ToolDescriptor ReadTextFile = new(
        "file.read_text",
        "Read a text file inside the folders the user has allowed.",
        ToolCategory.FileSystem,
        OperatingMode.CoPilot,
        RiskLevel.ReadOnly,
        [new ArgumentSpec("path", "Absolute file path.", Resource: ResourceKind.FilePath, Access: AccessKind.Read, MaxLength: 1024)],
        "Read {path}");

    public static readonly ToolDescriptor CreateTextFile = new(
        "file.create_text",
        "Create a new text file inside the folders the user has allowed. Never overwrites an existing file.",
        ToolCategory.FileSystem,
        OperatingMode.CoPilot,
        RiskLevel.Sensitive,
        [
            new ArgumentSpec("path", "Absolute path of the new file.", Resource: ResourceKind.FilePath, Access: AccessKind.Write, MaxLength: 1024),
            new ArgumentSpec("content", "Text to write.", MaxLength: 1_000_000, Sensitive: true),
        ],
        "Create {path} containing {content}");

    public static readonly ToolDescriptor DeleteFile = new(
        "file.delete",
        "Move a file inside the folders the user has allowed to the Recycle Bin.",
        ToolCategory.FileSystem,
        OperatingMode.Operator,
        RiskLevel.Destructive,
        [new ArgumentSpec("path", "Absolute file path.", Resource: ResourceKind.FilePath, Access: AccessKind.Write, MaxLength: 1024)],
        "Delete {path}");

    public static IReadOnlyList<ToolDescriptor> All { get; } =
        [
            Say, ActiveWindow, ReadWindow, CaptureScreen, ListWindows,
            Click, SetText, PressKeys, Scroll, FocusWindow, ArrangeWindow,
            WebSearch, ReadPage, ShowResearch,
            OpenUrl, LaunchApplication, ReadTextFile, CreateTextFile, DeleteFile,
        ];

    public static bool TryGet(string? name, out ToolDescriptor tool)
    {
        foreach (ToolDescriptor candidate in All)
        {
            if (string.Equals(candidate.Name, name, StringComparison.Ordinal))
            {
                tool = candidate;
                return true;
            }
        }

        tool = null!;
        return false;
    }
}
