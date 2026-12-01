using System.Text.Json;

namespace CursorAssistant.Security.Policy;

/// <summary>Answers whether the current user (and therefore anything the assistant drives) can change a file.</summary>
public interface IFileTrustInspector
{
    bool CanCurrentUserWriteFile(string path);

    bool CanCurrentUserCreateFilesIn(string directory);
}

/// <summary>Tests effective access by attempting to open for writing, without writing anything.</summary>
public sealed class FileTrustInspector : IFileTrustInspector
{
    public bool CanCurrentUserWriteFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            // Locked or otherwise unavailable: we cannot prove it is protected, so treat it as writable.
            return true;
        }
    }

    public bool CanCurrentUserCreateFilesIn(string directory)
    {
        string probe = Path.Combine(directory, $".write-probe-{Guid.NewGuid():N}");
        try
        {
            using var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }
}

/// <summary>
/// Loads the security policy. The rules are chosen so that tampering can only reduce what the
/// assistant may do:
/// <list type="bullet">
/// <item>No policy file: built-in defaults.</item>
/// <item>A file only an administrator can change, and valid: that file.</item>
/// <item>A file the current user can change, or an invalid one: safe mode (Companion only).</item>
/// </list>
/// </summary>
public sealed class PolicyLoader
{
    private readonly IFileTrustInspector _trust;

    public PolicyLoader(IFileTrustInspector trust)
    {
        _trust = trust;
    }

    public SecurityPolicy Load(TrustedLocations locations)
    {
        string file = locations.PolicyFile;
        if (!File.Exists(file))
        {
            return SecurityPolicy.Build(DefaultPolicy.Create(), locations, PolicySource.BuiltInDefaults, []);
        }

        if (_trust.CanCurrentUserWriteFile(file) || _trust.CanCurrentUserCreateFilesIn(locations.PolicyDirectory))
        {
            return SafeMode(locations, $"The policy file {file} can be changed without administrator rights, so it is not trusted. Only Companion mode is available until it is protected (see docs/SECURITY.md).");
        }

        string json;
        try
        {
            json = File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SafeMode(locations, $"The policy file {file} could not be read ({ex.Message}). Only Companion mode is available.");
        }

        if (!TryParse(json, out PolicyDocument? document, out string? error))
        {
            return SafeMode(locations, $"The policy file {file} is invalid: {error}. Only Companion mode is available.");
        }

        return SecurityPolicy.Build(document, locations, PolicySource.TrustedFile, []);
    }

    public static bool TryParse(
        string json,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PolicyDocument? document,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out string? error)
    {
        document = null;
        try
        {
            document = JsonSerializer.Deserialize<PolicyDocument>(json, PolicyDocument.JsonOptions);
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return false;
        }

        if (document is null)
        {
            error = "the file is empty";
            return false;
        }

        IReadOnlyList<string> problems = SecurityPolicy.Validate(document);
        if (problems.Count > 0)
        {
            error = string.Join("; ", problems);
            document = null;
            return false;
        }

        error = null;
        return true;
    }

    private static SecurityPolicy SafeMode(TrustedLocations locations, string warning) =>
        SecurityPolicy.Build(DefaultPolicy.Create(), locations, PolicySource.SafeMode, [warning]);
}
