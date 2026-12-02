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
        "Read the text and controls of the window the user is working in through Windows accessibility. " +
        "Precise and cheap for editors, terminals, browsers, documents, and dialogs. Games and custom-drawn " +
        "apps expose little; use screen.capture for those.",
        ToolCategory.Observation,
        OperatingMode.Companion,
        RiskLevel.ReadOnly,
        [],
        "Read the active window");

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

    public static readonly ToolDescriptor LaunchApplication = new(
        "app.launch",
        "Start an application from the user's allowlist by its short name, for example 'notepad'.",
        ToolCategory.Application,
        OperatingMode.CoPilot,
        RiskLevel.Sensitive,
        [new ArgumentSpec("application", "Allowlisted application name.", Resource: ResourceKind.Application, MaxLength: 64)],
        "Launch {application}");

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
        [Say, ActiveWindow, ReadWindow, CaptureScreen, OpenUrl, LaunchApplication, ReadTextFile, CreateTextFile, DeleteFile];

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
