using CursorAssistant.Core.Actions;

namespace CursorAssistant.Security.Paths;

public enum PathDenial
{
    None,
    Malformed,
    SelfProtection,
    Sensitive,
    OutsideScope,
}

public sealed record PathCheck(bool IsAllowed, string? CanonicalPath, PathDenial Denial, string Reason)
{
    internal static PathCheck Deny(PathDenial denial, string reason, string? canonical = null) =>
        new(false, canonical, denial, reason);
}

/// <summary>
/// Decides whether a path may be read or written. Input that has more than one possible meaning
/// (device paths, UNC, alternate data streams, wildcards, reserved names, relative paths) is refused
/// before resolution; everything else is canonicalized and compared against canonical roots.
/// </summary>
public sealed class PathGuard
{
    private const int MaxPathLength = 1024;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    private readonly IPathResolver _resolver;
    private readonly string[] _readRoots;
    private readonly string[] _writeRoots;
    private readonly string[] _deniedRoots;
    private readonly string[] _protectedRoots;

    public PathGuard(
        IPathResolver resolver,
        IEnumerable<string> readRoots,
        IEnumerable<string> writeRoots,
        IEnumerable<string> deniedRoots,
        IEnumerable<string> protectedRoots)
    {
        _resolver = resolver;
        _readRoots = CanonicalizeAllowRoots(readRoots);
        _writeRoots = CanonicalizeAllowRoots(writeRoots);
        _deniedRoots = CanonicalizeDenyRoots(deniedRoots);
        _protectedRoots = CanonicalizeDenyRoots(protectedRoots);
    }

    public IReadOnlyList<string> ProtectedRoots => _protectedRoots;

    /// <summary>
    /// The last folder name of each protected and sensitive root, for spotting relative references in
    /// typed text (for example <c>..\CursorAssistant</c> or <c>Chrome\User Data</c>).
    /// </summary>
    public IReadOnlyList<string> ProtectedFolderNames =>
    [
        .. _protectedRoots.Concat(_deniedRoots)
            .Select(r => Path.GetFileName(Path.TrimEndingDirectorySeparator(r)))
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase),
    ];

    public PathCheck Check(string? rawPath, AccessKind access)
    {
        if (!TryValidateShape(rawPath, out string? shapeError))
        {
            return PathCheck.Deny(PathDenial.Malformed, shapeError);
        }

        if (!_resolver.TryCanonicalize(rawPath!, out string? canonical, out string? resolveError))
        {
            return PathCheck.Deny(PathDenial.Malformed, resolveError);
        }

        if (canonical.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return PathCheck.Deny(PathDenial.Malformed, "Network locations are not permitted.", canonical);
        }

        if (IsUnderAny(canonical, _protectedRoots))
        {
            return PathCheck.Deny(
                PathDenial.SelfProtection,
                "This location belongs to the assistant's own protected files. The assistant can never read or change it; the user manages it directly.",
                canonical);
        }

        if (IsUnderAny(canonical, _deniedRoots))
        {
            return PathCheck.Deny(PathDenial.Sensitive, "This location holds credentials or other sensitive data and is excluded by policy.", canonical);
        }

        bool inScope = access == AccessKind.Write
            ? IsUnderAny(canonical, _writeRoots)
            : IsUnderAny(canonical, _readRoots) || IsUnderAny(canonical, _writeRoots);

        return inScope
            ? new PathCheck(true, canonical, PathDenial.None, "Allowed.")
            : PathCheck.Deny(
                PathDenial.OutsideScope,
                access == AccessKind.Write
                    ? "Writing here is outside the folders the user has allowed."
                    : "Reading here is outside the folders the user has allowed.",
                canonical);
    }

    internal static bool IsUnder(string path, string root)
    {
        if (root.EndsWith('\\'))
        {
            return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }

        return path.Length == root.Length
            ? path.Equals(root, StringComparison.OrdinalIgnoreCase)
            : path.Length > root.Length
              && path[root.Length] == '\\'
              && path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUnderAny(string path, string[] roots)
    {
        foreach (string root in roots)
        {
            if (IsUnder(path, root))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryValidateShape(string? raw, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "The path is empty.";
            return false;
        }

        if (raw.Length > MaxPathLength)
        {
            error = "The path is too long.";
            return false;
        }

        foreach (char c in raw)
        {
            if (char.IsControl(c) || c is '*' or '?' or '"' or '<' or '>' or '|')
            {
                error = "The path contains characters that are not permitted.";
                return false;
            }
        }

        string normalized = raw.Replace('/', '\\');
        if (normalized.StartsWith(@"\\", StringComparison.Ordinal))
        {
            error = "Device, extended-length, and network paths are not permitted.";
            return false;
        }

        if (!Path.IsPathFullyQualified(normalized))
        {
            error = "The path must be absolute, starting with a drive letter.";
            return false;
        }

        if (normalized.IndexOf(':', 2) >= 0)
        {
            error = "Alternate data streams are not permitted.";
            return false;
        }

        foreach (string segment in normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            string stem = segment.TrimEnd(' ', '.');
            int dot = stem.IndexOf('.', StringComparison.Ordinal);
            if (dot >= 0)
            {
                stem = stem[..dot];
            }

            if (ReservedNames.Contains(stem.TrimEnd(' ')))
            {
                error = "The path uses a reserved device name.";
                return false;
            }
        }

        return true;
    }

    private string[] CanonicalizeAllowRoots(IEnumerable<string> roots)
    {
        var result = new List<string>();
        foreach (string root in roots)
        {
            // An allow root that cannot be resolved is dropped: losing access is the safe failure.
            if (Path.IsPathFullyQualified(root) && _resolver.TryCanonicalize(root, out string? canonical, out _))
            {
                result.Add(canonical);
            }
        }

        return [.. result.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private string[] CanonicalizeDenyRoots(IEnumerable<string> roots)
    {
        var result = new List<string>();
        foreach (string root in roots)
        {
            if (!Path.IsPathFullyQualified(root))
            {
                continue;
            }

            // Keep both the literal and the resolved form so that a deny root is never weakened by a
            // resolution failure or by the root itself being a link.
            string literal = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            result.Add(literal.Length == 2 ? literal + "\\" : literal);
            if (_resolver.TryCanonicalize(root, out string? canonical, out _))
            {
                result.Add(canonical);
            }
        }

        return [.. result.Distinct(StringComparer.OrdinalIgnoreCase)];
    }
}
