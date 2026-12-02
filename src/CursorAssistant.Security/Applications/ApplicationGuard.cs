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

    public ApplicationGuard(IReadOnlyDictionary<string, string> allowed, IReadOnlySet<string> blocked, IReadOnlySet<string>? privateApplications = null)
    {
        _allowed = allowed;
        _blocked = blocked;
        _private = privateApplications ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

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
