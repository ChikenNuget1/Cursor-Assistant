namespace CursorAssistant.Security.Policy;

/// <summary>Where the assistant's own components live. All of them are off-limits to its tools.</summary>
/// <param name="InstallDirectory">Directory holding the running binaries.</param>
/// <param name="PolicyDirectory">Directory holding <c>policy.json</c>; admin-writable only when installed.</param>
/// <param name="AppDataDirectory">Per-user data: audit log, preferences, logs, memory.</param>
/// <param name="SourceRoot">The source repository when running from a development build.</param>
public sealed record TrustedLocations(
    string InstallDirectory,
    string PolicyDirectory,
    string AppDataDirectory,
    string? SourceRoot)
{
    public const string ProductFolderName = "CursorAssistant";
    public const string SolutionFileName = "CursorAssistant.slnx";

    public string PolicyFile => Path.Combine(PolicyDirectory, "policy.json");

    public string AuditDirectory => Path.Combine(AppDataDirectory, "audit");

    public IReadOnlyList<string> SelfProtectedRoots =>
        SourceRoot is null
            ? [InstallDirectory, PolicyDirectory, AppDataDirectory]
            : [InstallDirectory, PolicyDirectory, AppDataDirectory, SourceRoot];

    public static TrustedLocations Discover()
    {
        string install = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string policy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ProductFolderName);
        string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ProductFolderName);
        return new TrustedLocations(install, policy, appData, FindSourceRoot(install));
    }

    private static string? FindSourceRoot(string start)
    {
        DirectoryInfo? dir = new(start);
        for (int depth = 0; dir is not null && depth < 8; depth++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, SolutionFileName)))
            {
                return dir.FullName;
            }
        }

        return null;
    }
}
