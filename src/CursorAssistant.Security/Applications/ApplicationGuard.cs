using System.Text.RegularExpressions;

namespace CursorAssistant.Security.Applications;

/// <summary>
/// The outcome of an application check. <see cref="Command"/> is what may be started: a policy
/// command for allowlisted names, or the Start-menu entry for an installed application. It is null
/// when the name still has to be looked up among the installed applications.
/// </summary>
public sealed record ApplicationCheck(bool IsAllowed, string? Name, string? Command, string Reason);

/// <summary>
/// The agent names applications by name only. It never supplies a path, a command line, or
/// arguments, so it cannot start arbitrary programs: a name either matches the policy's allowlist or
/// an application installed in the Start menu, which is then checked for what it really runs.
/// </summary>
public sealed partial class ApplicationGuard
{
    /// <summary>File Explorer's Start-menu entry, the one shell folder that may be opened.</summary>
    public const string FileExplorerAppId = "Microsoft.Windows.Explorer";

    private const string LaunchNameHint =
        "Ask for an application by the name it has in the Start menu, such as 'Google Chrome'. Paths, web addresses and command-line options aren't accepted.";

    private static readonly string[] InstallerWords = ["uninstall", "uninstaller", "installer", "setup", "remove", "removeonly", "removal", "repair"];

    private static readonly string[] PowerPhrases = ["restart", "reboot", "shutdown", "shut down", "log off", "logoff", "sign out"];

    private readonly IReadOnlyDictionary<string, string> _allowed;
    private readonly IReadOnlySet<string> _blocked;
    private readonly IReadOnlySet<string> _private;
    private readonly IReadOnlySet<string> _interactive;
    private readonly IReadOnlySet<string> _alwaysAsk;
    private readonly bool _launchInstalled;

    public ApplicationGuard(
        IReadOnlyDictionary<string, string> allowed,
        IReadOnlySet<string> blocked,
        IReadOnlySet<string>? privateApplications = null,
        IReadOnlySet<string>? interactiveApplications = null,
        bool launchInstalledApplications = false,
        IReadOnlySet<string>? alwaysAskApplications = null)
    {
        _allowed = allowed;
        _blocked = blocked;
        _private = privateApplications ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _interactive = interactiveApplications ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _launchInstalled = launchInstalledApplications;
        _alwaysAsk = alwaysAskApplications ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether names that aren't on the allowlist may be looked up among the installed applications.</summary>
    public bool LaunchesInstalledApplications => _launchInstalled;

    /// <summary>
    /// Whether the assistant may click, type into, or press keys in windows of this process: any
    /// application that is not blocked or private, or, if the policy lists interactive applications,
    /// only those. Blocked and private applications are refused whatever the list says.
    /// </summary>
    public ApplicationCheck CheckInteraction(string processName)
    {
        string stem = ExecutableStem(processName);
        if (IsPrivate(stem))
        {
            return new ApplicationCheck(false, stem, null, $"{processName} is private; I never look at or operate it.");
        }

        if (IsBlocked(stem))
        {
            return new ApplicationCheck(false, stem, null, $"{processName} is blocked by policy, so I can't operate it.");
        }

        if (_interactive.Count > 0 && !_interactive.Contains(stem))
        {
            return new ApplicationCheck(false, stem, null, $"I'm not allowed to operate {processName}. Applications I may operate: {string.Join(", ", _interactive.Order())}.");
        }

        return new ApplicationCheck(true, stem, null, "Allowed.");
    }

    /// <summary>
    /// Applications that can run commands (File Explorer's address bar, code editors' terminals).
    /// Every action in them asks, even in Operator mode.
    /// </summary>
    public bool MustAlwaysAsk(string processName) => _alwaysAsk.Contains(ExecutableStem(processName));

    /// <summary>
    /// Whether the assistant must never observe a window of this process: no screenshots, no
    /// accessibility reads, no titles. Password managers and Windows credential prompts, for example.
    /// </summary>
    public bool IsPrivate(string processNameOrStem) => _private.Contains(ExecutableStem(processNameOrStem));

    /// <summary>
    /// Checks the name the agent asked for. An allowlisted name comes back with its policy command; any
    /// other acceptable name comes back without a command, to be matched against the installed
    /// applications and checked again with <see cref="CheckInstalled"/>.
    /// </summary>
    public ApplicationCheck CheckLaunch(string? requestedName)
    {
        string name = Whitespace().Replace((requestedName ?? string.Empty).Trim(), " ").ToLowerInvariant();
        if (name.Length is 0 or > 64 || !name.All(IsNameCharacter))
        {
            return new ApplicationCheck(false, null, null, LaunchNameHint);
        }

        if (IsBlocked(name) || IsBlocked(name.Replace(" ", string.Empty, StringComparison.Ordinal)))
        {
            return new ApplicationCheck(false, name, null, $"'{name}' is blocked by policy.");
        }

        if (IsPrivate(name) || IsPrivate(name.Replace(" ", string.Empty, StringComparison.Ordinal)))
        {
            return new ApplicationCheck(false, name, null, $"'{name}' is private; I never open or look at it.");
        }

        if (_allowed.TryGetValue(name, out string? command))
        {
            return IsBlocked(ExecutableStem(command))
                ? new ApplicationCheck(false, name, null, $"'{name}' resolves to a blocked program.")
                : new ApplicationCheck(true, name, command, "Allowed.");
        }

        if (!_launchInstalled)
        {
            string known = _allowed.Count == 0 ? "none" : string.Join(", ", _allowed.Keys.Order());
            return new ApplicationCheck(false, name, null, $"'{name}' is not on the user's application allowlist (allowed: {known}).");
        }

        return new ApplicationCheck(true, name, null, "Allowed if an installed application by that name passes the checks.");
    }

    /// <summary>
    /// Decides whether an installed Start-menu application may be started, by what it really runs:
    /// a program (not a command-line program, interpreter, installer, or anything blocked or
    /// private), a Store app whose program passes the same checks, File Explorer, or a Steam game.
    /// Shortcuts to documents, scripts, web pages, and system folders are refused.
    /// </summary>
    public ApplicationCheck CheckInstalled(InstalledApplication app)
    {
        string name = app.Name;
        ApplicationCheck Refuse(string reason) => new(false, name, null, reason);

        if (app.AppId.Length is 0 or > 512 || app.AppId.Any(c => char.IsControl(c) || c is '"'))
        {
            return Refuse($"I can't start '{name}': its Start-menu entry looks malformed.");
        }

        if (IsInstaller(app))
        {
            return Refuse($"'{name}' installs, repairs, or removes software, so I won't start it. You can run it yourself.");
        }

        string phrase = " " + string.Join(' ', Words(name)) + " ";
        if (PowerPhrases.Any(p => phrase.Contains(" " + p + " ", StringComparison.Ordinal)))
        {
            return Refuse($"'{name}' restarts the computer or signs you out, so I won't start it. You can run it yourself.");
        }

        // Store apps and apps with their own ID: the ID names the app ("Microsoft.WindowsTerminal_...").
        // Path-style IDs ("{folder}\Git\cmd\git-gui.exe") are judged by their program instead.
        if (!app.AppId.Contains('\\') && MatchesListed(Words(app.AppId)) is { } listed)
        {
            return Refuse(Denied(name, listed));
        }

        string program;
        if (app.PackageInstallPath is { Length: > 0 } installPath)
        {
            string? executable = StoreAppManifest.FindExecutable(installPath, app.AppId);
            if (executable is null)
            {
                return Refuse($"I couldn't tell which program '{name}' runs, so I won't start it.");
            }

            program = executable;
        }
        else if (app.Target is { } target && SteamGame().IsMatch(target))
        {
            return new ApplicationCheck(true, name, target, "Allowed: a Steam game.");
        }
        else if (string.Equals(app.AppId, FileExplorerAppId, StringComparison.OrdinalIgnoreCase))
        {
            return new ApplicationCheck(true, name, AppsFolderCommand(app), "Allowed: File Explorer.");
        }
        else if (app.Target is { } path && IsLocalProgramPath(path))
        {
            program = path;
        }
        else
        {
            return Refuse($"'{name}' isn't a program I can start (it opens {DescribeTarget(app.Target)}).");
        }

        string stem = ExecutableStem(program);
        if (MatchesListed([stem, .. Words(stem)]) is { } blockedProgram)
        {
            return Refuse(Denied(name, blockedProgram));
        }

        return ProgramFile.Inspect(program) switch
        {
            ProgramKind.Windowed => new ApplicationCheck(true, name, AppsFolderCommand(app), "Allowed."),
            ProgramKind.Console => Refuse($"'{name}' is a command-line program, and I don't start those."),
            ProgramKind.Missing => Refuse($"'{name}' seems to be missing its program ({Path.GetFileName(program)}); it may need reinstalling."),
            _ => Refuse($"I couldn't verify the program '{name}' runs, so I won't start it."),
        };
    }

    /// <summary>Whether input or automation may target a process with this image name (Phase 4).</summary>
    public bool IsBlocked(string processNameOrStem) => _blocked.Contains(ExecutableStem(processNameOrStem));

    /// <summary>The Windows command that opens a Start-menu entry exactly as clicking it would.</summary>
    private static string AppsFolderCommand(InstalledApplication app) => @"shell:AppsFolder\" + app.AppId;

    private static bool IsNameCharacter(char c) =>
        char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' or '+' or '&' or '\'' or '(' or ')' or ',' or '#' or '!' or '[' or ']';

    private static bool IsInstaller(InstalledApplication app)
    {
        IEnumerable<string> words = Words(app.Name);
        if (app.Target is { } target && IsLocalProgramPath(target))
        {
            string stem = ExecutableStem(target);
            words = words.Concat(Words(stem));
            if (stem.StartsWith("unins", StringComparison.Ordinal) || stem is "install" or "msiexec")
            {
                return true;
            }
        }

        if (app.Arguments is { } arguments)
        {
            words = words.Concat(Words(arguments));
        }

        return words.Any(w => InstallerWords.Contains(w));
    }

    private string? MatchesListed(IEnumerable<string> words)
    {
        foreach (string word in words)
        {
            if (_private.Contains(word))
            {
                return "private:" + word;
            }

            if (_blocked.Contains(word))
            {
                return word;
            }
        }

        return null;
    }

    private static string Denied(string name, string listed) =>
        listed.StartsWith("private:", StringComparison.Ordinal)
            ? $"'{name}' is private; I never open or look at it."
            : $"'{name}' runs {listed}, which is blocked by policy.";

    private static bool IsLocalProgramPath(string path) =>
        Path.IsPathFullyQualified(path)
        && !path.StartsWith(@"\\", StringComparison.Ordinal)
        && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    private static string DescribeTarget(string? target) => target switch
    {
        null or "" => "nothing I can identify",
        _ when target.StartsWith("::", StringComparison.Ordinal) => "a Windows system folder",
        _ when target.Contains("://", StringComparison.Ordinal) => "a web or app link",
        _ => $"a {Path.GetExtension(target).TrimStart('.').ToLowerInvariant()} file, not a program",
    };

    /// <summary>Lower-case words of a name, ID, or command line: letters and digits only.</summary>
    private static IEnumerable<string> Words(string text) =>
        NonWord().Split(text.ToLowerInvariant()).Where(w => w.Length > 0);

    private static string ExecutableStem(string commandOrName)
    {
        string trimmed = commandOrName.Trim().Trim('"');
        string file = Path.GetFileName(trimmed);
        return (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file).ToLowerInvariant();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"[^\p{L}\p{Nd}]+")]
    private static partial Regex NonWord();

    [GeneratedRegex(@"^steam://rungameid/\d{1,12}$", RegexOptions.IgnoreCase)]
    private static partial Regex SteamGame();
}
