namespace CursorAssistant.Security.Applications;

public sealed record ApplicationCheck(bool IsAllowed, string? Name, string? Command, string Reason);

/// <summary>
/// The agent names applications by short allowlisted names only. It never supplies a path, a command
/// line, or arguments, so it cannot start arbitrary programs.
/// </summary>
public sealed class ApplicationGuard
{
    private readonly IReadOnlyDictionary<string, string> _allowed;
    private readonly IReadOnlySet<string> _blocked;
    private readonly IReadOnlySet<string> _private;
    private readonly IReadOnlySet<string> _interactive;

    public ApplicationGuard(
        IReadOnlyDictionary<string, string> allowed,
        IReadOnlySet<string> blocked,
        IReadOnlySet<string>? privateApplications = null,
        IReadOnlySet<string>? interactiveApplications = null)
    {
        _allowed = allowed;
        _blocked = blocked;
        _private = privateApplications ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _interactive = interactiveApplications ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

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
    /// True only for applications the policy lists by name. Only those may have approvals skipped in
    /// Operator mode; operating any other application always asks.
    /// </summary>
    public bool IsExplicitlyInteractive(string processName) => _interactive.Contains(ExecutableStem(processName));

    /// <summary>
    /// Whether the assistant must never observe a window of this process: no screenshots, no
    /// accessibility reads, no titles. Password managers and Windows credential prompts, for example.
    /// </summary>
    public bool IsPrivate(string processNameOrStem) => _private.Contains(ExecutableStem(processNameOrStem));

    public ApplicationCheck CheckLaunch(string? requestedName)
    {
        string name = (requestedName ?? string.Empty).Trim().ToLowerInvariant();
        if (name.Length is 0 or > 64 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_' or '.'))
        {
            return new ApplicationCheck(false, null, null, "Applications are requested by their short allowlisted name, such as 'notepad'.");
        }

        if (IsBlocked(name))
        {
            return new ApplicationCheck(false, name, null, $"'{name}' is blocked by policy.");
        }

        if (!_allowed.TryGetValue(name, out string? command))
        {
            string known = _allowed.Count == 0 ? "none" : string.Join(", ", _allowed.Keys.Order());
            return new ApplicationCheck(false, name, null, $"'{name}' is not on the user's application allowlist (allowed: {known}).");
        }

        if (IsBlocked(ExecutableStem(command)))
        {
            return new ApplicationCheck(false, name, null, $"'{name}' resolves to a blocked program.");
        }

        return new ApplicationCheck(true, name, command, "Allowed.");
    }

    /// <summary>Whether input or automation may target a process with this image name (Phase 4).</summary>
    public bool IsBlocked(string processNameOrStem) => _blocked.Contains(ExecutableStem(processNameOrStem));

    private static string ExecutableStem(string commandOrName)
    {
        string trimmed = commandOrName.Trim().Trim('"');
        string file = Path.GetFileName(trimmed);
        return (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file).ToLowerInvariant();
    }
}
