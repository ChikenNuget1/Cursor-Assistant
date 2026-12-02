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
        "overwrite", "replace all", "empty", "clear all", "terminate", "end task", "kill",
    ];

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
}
