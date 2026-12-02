using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace CursorAssistant.Security.Applications;

/// <summary>
/// One entry of the Start menu's application list, as Windows reports it. The agent never supplies
/// any of these values; it only names the application.
/// </summary>
/// <param name="Name">The name shown in the Start menu.</param>
/// <param name="AppId">The Start-menu ID (an app user model ID, or a path relative to a known folder).</param>
public sealed record InstalledApplication(string Name, string AppId)
{
    /// <summary>What a desktop app's shortcut points at: a program, document, link, or shell folder.</summary>
    public string? Target { get; init; }

    /// <summary>The arguments the installed shortcut passes, which the agent cannot change.</summary>
    public string? Arguments { get; init; }

    /// <summary>For Store apps, the package folder that holds the app's manifest and program.</summary>
    public string? PackageInstallPath { get; init; }
}

public sealed record ApplicationMatch(InstalledApplication? Application, string? Problem);

/// <summary>Finds the installed application a spoken or typed name refers to, refusing to guess between several.</summary>
public static partial class InstalledApplicationMatcher
{
    /// <param name="installed">The Start menu's applications.</param>
    /// <param name="requested">The name the agent asked for.</param>
    /// <param name="startable">
    /// Breaks ties between equally good matches: if exactly one of them may be started, it wins
    /// (two "Get Help" entries, one of them a web link). Never used to look past a refused best match.
    /// </param>
    public static ApplicationMatch Find(IReadOnlyList<InstalledApplication> installed, string requested, Func<InstalledApplication, bool>? startable = null)
    {
        string[] wanted = Words(requested);
        if (wanted.Length == 0)
        {
            return new ApplicationMatch(null, "Ask for an application by the name it has in the Start menu.");
        }

        string key = string.Join(' ', wanted);
        List<InstalledApplication> exact = [.. installed
            .Where(a => string.Join(' ', Words(a.Name)) == key)
            .DistinctBy(a => a.AppId, StringComparer.OrdinalIgnoreCase)];
        if (exact.Count == 1)
        {
            return new ApplicationMatch(exact[0], null);
        }

        if (exact.Count > 1)
        {
            return Single(exact, startable)
                ?? new ApplicationMatch(null, $"Several installed applications are called '{exact[0].Name}', so I can't tell which one to open.");
        }

        // "chrome" means "Google Chrome": every word asked for, as a whole word, in the fewest-word name.
        var containing = installed
            .Select(a => (App: a, Words: Words(a.Name)))
            .Where(c => wanted.All(w => c.Words.Contains(w)))
            .ToList();
        if (containing.Count > 0)
        {
            int fewest = containing.Min(c => c.Words.Length);
            List<InstalledApplication> best = [.. containing
                .Where(c => c.Words.Length == fewest)
                .Select(c => c.App)
                .DistinctBy(a => a.AppId, StringComparer.OrdinalIgnoreCase)];
            return best.Count == 1
                ? new ApplicationMatch(best[0], null)
                : Single(best, startable)
                    ?? new ApplicationMatch(null, $"More than one installed application matches '{requested}': {Names(best)}. Ask for one by its full name.");
        }

        List<InstalledApplication> similar = [.. installed.Where(a => wanted.Any(w => w.Length >= 3 && a.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))];
        return new ApplicationMatch(
            null,
            similar.Count == 0
                ? $"No installed application is called '{requested}'."
                : $"No installed application is called '{requested}'. Similar names: {Names(similar)}.");
    }

    private static ApplicationMatch? Single(List<InstalledApplication> tied, Func<InstalledApplication, bool>? startable)
    {
        if (startable is null)
        {
            return null;
        }

        List<InstalledApplication> usable = [.. tied.Where(startable)];
        return usable.Count == 1 ? new ApplicationMatch(usable[0], null) : null;
    }

    private static string Names(IEnumerable<InstalledApplication> apps) =>
        string.Join(", ", apps.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(8));

    private static string[] Words(string text) =>
        [.. NonWord().Split(text.ToLowerInvariant()).Where(w => w.Length > 0)];

    [GeneratedRegex(@"[^\p{L}\p{Nd}]+")]
    private static partial Regex NonWord();
}

public enum ProgramKind
{
    Unknown,
    Windowed,
    Console,
    Missing,
}

/// <summary>Reads a program's header to tell windowed programs from command-line ones.</summary>
public static class ProgramFile
{
    public static ProgramKind Inspect(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return ProgramKind.Missing;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var headers = new PEHeaders(stream);
            return headers.PEHeader?.Subsystem switch
            {
                Subsystem.WindowsGui => ProgramKind.Windowed,
                Subsystem.WindowsCui => ProgramKind.Console,
                _ => ProgramKind.Unknown,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            return ProgramKind.Unknown;
        }
    }
}

/// <summary>Finds the program a Store app runs, from the <c>Executable</c> attribute of its package manifest.</summary>
public static class StoreAppManifest
{
    private static readonly XmlReaderSettings ReaderSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = 8_000_000,
    };

    /// <returns>The program's full path inside the package folder, or null if it can't be determined.</returns>
    public static string? FindExecutable(string installPath, string appId)
    {
        int bang = appId.IndexOf('!', StringComparison.Ordinal);
        if (bang < 0 || !Path.IsPathFullyQualified(installPath) || installPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return null;
        }

        string applicationId = appId[(bang + 1)..];
        try
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installPath));
            using XmlReader reader = XmlReader.Create(Path.Combine(root, "AppxManifest.xml"), ReaderSettings);
            XElement? application = XDocument.Load(reader).Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "Application"
                    && string.Equals((string?)e.Attribute("Id"), applicationId, StringComparison.OrdinalIgnoreCase));
            string? executable = (string?)application?.Attribute("Executable");
            if (string.IsNullOrWhiteSpace(executable) || Path.IsPathRooted(executable) || executable.Contains('$'))
            {
                return null;
            }

            string full = Path.GetFullPath(Path.Combine(root, executable));
            return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
