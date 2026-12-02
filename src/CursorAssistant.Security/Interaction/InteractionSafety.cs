using System.Text.RegularExpressions;
using CursorAssistant.Core.Actions;
using CursorAssistant.Security.Paths;

namespace CursorAssistant.Security.Interaction;

public sealed record TextCheck(bool IsAllowed, string Reason, DenialKind Denial)
{
    public static readonly TextCheck Allowed = new(true, "Allowed.", DenialKind.None);
}

/// <summary>
/// Rules for operating other applications that the static permission check cannot see, because they
/// depend on what is on screen at the time: what a button does, and what typed text points at.
/// </summary>
public static partial class InteractionSafety
{
    /// <summary>Words on a control that mark an action as destructive or outward-facing.</summary>
    private static readonly string[] DestructiveWords =
    [
        "delete", "remove", "erase", "wipe", "format", "uninstall", "discard", "don't save", "do not save",
        "dont save", "close without saving", "send", "submit", "post", "publish", "pay", "purchase", "buy",
        "order", "checkout", "check out", "transfer", "confirm", "sign out", "log out", "logout", "reset",
        "overwrite", "replace all", "empty", "clear all", "terminate", "end task", "kill", "restart",
        "reboot", "shut down", "shutdown", "run anyway", "keep anyway", "keep dangerous file",
    ];

    /// <summary>Window titles of editors that run code inside otherwise ordinary apps (Office's macro editor).</summary>
    private static readonly string[] CodeEditorTitles = ["Microsoft Visual Basic for Applications"];

    /// <summary>
    /// The risk of clicking a control with this name: destructive if its label says so (always asks,
    /// in every mode), otherwise sensitive. Unlabelled controls stay sensitive.
    /// </summary>
    public static RiskLevel ClickRisk(string? controlName)
    {
        string name = (controlName ?? string.Empty).ToLowerInvariant().Replace('’', '\'');
        foreach (string word in DestructiveWords)
        {
            if (Regex.IsMatch(name, $@"(^|\W){Regex.Escape(word)}($|\W)", RegexOptions.CultureInvariant))
            {
                return RiskLevel.Destructive;
            }
        }

        return RiskLevel.Sensitive;
    }

    /// <summary>
    /// The risk of pressing a key. Delete removes whatever is selected, which in a file manager means
    /// files, so it always asks.
    /// </summary>
    public static RiskLevel KeyRisk(string? keys) =>
        string.Equals(keys?.Trim(), "Delete", StringComparison.OrdinalIgnoreCase) ? RiskLevel.Destructive : RiskLevel.Sensitive;

    /// <summary>
    /// Refuses to operate a window that shows the assistant's own files or a credential store, judged by
    /// its title: a file manager open on such a folder, or an editor with one of those files or folders
    /// open. Any app can be operated, so this keeps the assistant's code and settings out of reach.
    /// </summary>
    /// <summary>Whether a window is a code or macro editor hosted by an app that isn't one, so every action there asks.</summary>
    public static bool IsCodeEditorWindow(string? title) =>
        title is not null && CodeEditorTitles.Any(t => title.Contains(t, StringComparison.OrdinalIgnoreCase));

    public static TextCheck CheckWindowTitle(string? title, PathGuard paths)
    {
        string text = title ?? string.Empty;
        TextCheck byPath = CheckTypedText(text, paths);
        if (!byPath.IsAllowed)
        {
            return byPath with { Reason = "That window shows the assistant's own files or a protected location, so I won't operate it." };
        }

        foreach (string segment in TitleSeparators().Split(text))
        {
            if (IsProtectedName(segment, paths))
            {
                return new TextCheck(false, "That window shows the assistant's own files or a protected location, so I won't operate it.", DenialKind.SelfProtection);
            }
        }

        return TextCheck.Allowed;
    }

    /// <summary>
    /// Whether a file or folder name (as shown in a title or a file list) is one of the assistant's own
    /// files or folders, or the last folder of a protected location.
    /// </summary>
    public static bool IsProtectedName(string? name, PathGuard paths)
    {
        string trimmed = (name ?? string.Empty).Trim().TrimStart('*', '●', '•').Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        if (trimmed.StartsWith("cursorassistant", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("cursor-assistant", StringComparison.OrdinalIgnoreCase)
            || ProtectedFileNames.Contains(trimmed)
            || trimmed.EndsWith(".seal", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith(".dpapi", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return paths.ProtectedFolderNames.Contains(trimmed, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The assistant's own data files, recognised by name wherever they appear.</summary>
    private static readonly HashSet<string> ProtectedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "policy.json", "policy.sample.json", "assistant-settings.json", "preferences.json", "audit.jsonl",
    };

    /// <summary>
    /// Refuses text that would steer an application (typically a file dialog) into the assistant's own
    /// files or into locations holding credentials. This closes the obvious route around the path
    /// rules: typing a path instead of using a file tool.
    /// </summary>
    public static TextCheck CheckTypedText(string text, PathGuard paths)
    {
        if (ShellUri().IsMatch(text))
        {
            return new TextCheck(false, "Typing shell: locations is not allowed.", DenialKind.SelfProtection);
        }

        foreach (string candidate in PathCandidates(text))
        {
            PathCheck check = paths.Check(candidate, AccessKind.Read);
            if (check.Denial is PathDenial.SelfProtection or PathDenial.Sensitive)
            {
                return new TextCheck(
                    false,
                    check.Denial == PathDenial.SelfProtection
                        ? "That text points at the assistant's own protected files, which it may never open or change."
                        : "That text points at a location holding credentials or other sensitive data.",
                    check.Denial == PathDenial.SelfProtection ? DenialKind.SelfProtection : DenialKind.SensitiveLocation);
            }
        }

        foreach (string folder in paths.ProtectedFolderNames)
        {
            if (Regex.IsMatch(text, $@"(^|[\\/]){Regex.Escape(folder)}([\\/]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                return new TextCheck(false, "That text points at a protected folder.", DenialKind.SelfProtection);
            }
        }

        return TextCheck.Allowed;
    }

    internal static IEnumerable<string> PathCandidates(string text)
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (Match match in DrivePath().Matches(text))
        {
            yield return match.Value.Trim();
        }

        foreach (Match match in EnvironmentPath().Matches(text))
        {
            yield return Environment.ExpandEnvironmentVariables(match.Value.Trim());
        }

        foreach (Match match in HomePath().Matches(text))
        {
            yield return profile + match.Value.Trim()[1..];
        }

        foreach (Match match in FileUri().Matches(text))
        {
            if (Uri.TryCreate(match.Value.Trim(), UriKind.Absolute, out Uri? uri) && uri.IsFile)
            {
                yield return uri.LocalPath;
            }
        }
    }

    [GeneratedRegex(@"[A-Za-z]:[\\/][^\r\n""<>|*?]*")]
    private static partial Regex DrivePath();

    [GeneratedRegex(@"%[A-Za-z_][A-Za-z0-9_()]*%(?:[\\/][^\r\n""<>|*?]*)?")]
    private static partial Regex EnvironmentPath();

    [GeneratedRegex(@"(?<![\w.])~[\\/][^\r\n""<>|*?]*")]
    private static partial Regex HomePath();

    [GeneratedRegex(@"file:/{2,3}[^\s""<>|]+", RegexOptions.IgnoreCase)]
    private static partial Regex FileUri();

    [GeneratedRegex(@"\bshell:", RegexOptions.IgnoreCase)]
    private static partial Regex ShellUri();

    // " - ", " — ", " | " and similar between the parts of a window title.
    [GeneratedRegex(@"\s+[-–—|]\s+")]
    private static partial Regex TitleSeparators();
}
