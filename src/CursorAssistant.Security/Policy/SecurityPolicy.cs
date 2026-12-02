using CursorAssistant.Core;
using CursorAssistant.Core.Input;
using CursorAssistant.Security.Tools;

namespace CursorAssistant.Security.Policy;

public enum PolicySource
{
    /// <summary>No policy file is installed; compiled-in defaults apply.</summary>
    BuiltInDefaults,

    /// <summary>Loaded from an administrator-protected policy file.</summary>
    TrustedFile,

    /// <summary>A policy file exists but is untrusted or invalid; only Companion mode is allowed.</summary>
    SafeMode,
}

/// <summary>
/// The effective, immutable security policy. Built-in protections are merged in here and cannot be
/// removed by any policy file.
/// </summary>
public sealed class SecurityPolicy
{
    private SecurityPolicy()
    {
    }

    public required PolicySource Source { get; init; }

    public required OperatingMode MaximumMode { get; init; }

    public required OperatingMode StartupMode { get; init; }

    public required IReadOnlySet<string> EnabledTools { get; init; }

    public required IReadOnlyList<string> ReadRoots { get; init; }

    public required IReadOnlyList<string> WriteRoots { get; init; }

    public required IReadOnlyList<string> DeniedRoots { get; init; }

    /// <summary>The assistant's own files. Always denied, whatever the policy says.</summary>
    public required IReadOnlyList<string> ProtectedRoots { get; init; }

    public required IReadOnlyDictionary<string, string> AllowedApplications { get; init; }

    /// <summary>Whether any installed Start-menu application that passes the launch checks may be opened.</summary>
    public required bool LaunchInstalledApplications { get; init; }

    public required IReadOnlySet<string> BlockedApplications { get; init; }

    /// <summary>Applications whose windows are never observed. Built-in entries cannot be removed.</summary>
    public required IReadOnlySet<string> PrivateApplications { get; init; }

    /// <summary>If not empty, the only applications the assistant may operate (click, type, press keys).</summary>
    public required IReadOnlySet<string> InteractiveApplications { get; init; }

    /// <summary>Applications where every action asks, even in Operator mode.</summary>
    public required IReadOnlySet<string> AlwaysAskApplications { get; init; }

    public required bool AllowPointerFallback { get; init; }

    public required IReadOnlySet<string> AllowedUrlSchemes { get; init; }

    public required bool AllowPrivateNetworkUrls { get; init; }

    public required bool AutoApproveSensitiveInOperatorMode { get; init; }

    public required HotkeyGesture EmergencyStopHotkey { get; init; }

    public required IReadOnlyList<string> Warnings { get; init; }

    /// <summary>
    /// Builds the effective policy from a validated document. Call <see cref="Validate"/> first;
    /// this method assumes the document is well-formed.
    /// </summary>
    public static SecurityPolicy Build(PolicyDocument document, TrustedLocations locations, PolicySource source, IReadOnlyList<string> warnings)
    {
        OperatingMode maximum = source == PolicySource.SafeMode ? OperatingMode.Companion : document.MaximumMode;

        HotkeyGesture.TryParse(document.EmergencyStopHotkey, out HotkeyGesture? hotkey);
        if (hotkey is null)
        {
            HotkeyGesture.TryParse(DefaultPolicy.EmergencyStopHotkey, out hotkey);
        }

        var blocked = new HashSet<string>(document.BlockedApplications.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        blocked.UnionWith(DefaultPolicy.HardBlockedApplications);

        var privateApps = new HashSet<string>(document.PrivateApplications.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        privateApps.UnionWith(DefaultPolicy.HardPrivateApplications);

        return new SecurityPolicy
        {
            Source = source,
            MaximumMode = maximum,
            StartupMode = OperatingModeExtensions.Min(document.StartupMode, maximum),
            EnabledTools = new HashSet<string>(document.EnabledTools, StringComparer.Ordinal),
            ReadRoots = [.. document.ReadRoots.Select(ExpandPath)],
            WriteRoots = [.. document.WriteRoots.Select(ExpandPath)],
            DeniedRoots = [.. document.DeniedRoots.Select(ExpandPath)],
            ProtectedRoots = [.. locations.SelfProtectedRoots],
            AllowedApplications = document.AllowedApplications.ToDictionary(p => Normalize(p.Key), p => p.Value.Trim(), StringComparer.OrdinalIgnoreCase),
            LaunchInstalledApplications = document.LaunchInstalledApplications,
            BlockedApplications = blocked,
            PrivateApplications = privateApps,
            InteractiveApplications = new HashSet<string>(document.InteractiveApplications.Select(Normalize), StringComparer.OrdinalIgnoreCase),
            AlwaysAskApplications = new HashSet<string>(document.AlwaysAskApplications.Select(Normalize), StringComparer.OrdinalIgnoreCase),
            AllowPointerFallback = document.AllowPointerFallback,
            AllowedUrlSchemes = new HashSet<string>(
                document.AllowedUrlSchemes.Where(s => s.Equals("http", StringComparison.OrdinalIgnoreCase) || s.Equals("https", StringComparison.OrdinalIgnoreCase)),
                StringComparer.OrdinalIgnoreCase),
            AllowPrivateNetworkUrls = document.AllowPrivateNetworkUrls,
            AutoApproveSensitiveInOperatorMode = source != PolicySource.SafeMode && document.AutoApproveSensitiveInOperatorMode,
            EmergencyStopHotkey = hotkey!,
            Warnings = warnings,
        };
    }

    /// <summary>Returns the problems in a document; an empty list means it is acceptable.</summary>
    public static IReadOnlyList<string> Validate(PolicyDocument document)
    {
        var errors = new List<string>();
        if (document.SchemaVersion != 1)
        {
            errors.Add($"unsupported schemaVersion {document.SchemaVersion}");
        }

        if (!Enum.IsDefined(document.MaximumMode) || !Enum.IsDefined(document.StartupMode))
        {
            errors.Add("unknown operating mode");
        }

        foreach (string tool in document.EnabledTools)
        {
            if (!ToolCatalog.TryGet(tool, out _))
            {
                errors.Add($"unknown tool '{tool}' in enabledTools");
            }
        }

        foreach ((string list, List<string> roots) in new[]
                 {
                     ("readRoots", document.ReadRoots),
                     ("writeRoots", document.WriteRoots),
                     ("deniedRoots", document.DeniedRoots),
                 })
        {
            foreach (string root in roots)
            {
                string expanded = ExpandPath(root);
                if (!Path.IsPathFullyQualified(expanded) || expanded.StartsWith(@"\\", StringComparison.Ordinal))
                {
                    errors.Add($"{list} entry '{root}' must be an absolute local path");
                }
            }
        }

        foreach ((string name, string command) in document.AllowedApplications)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(command))
            {
                errors.Add("allowedApplications entries need a name and a command");
            }
        }

        if (!HotkeyGesture.TryParse(document.EmergencyStopHotkey, out _))
        {
            errors.Add($"emergencyStopHotkey '{document.EmergencyStopHotkey}' is not a valid hotkey");
        }

        return errors;
    }

    private static string ExpandPath(string path) => Environment.ExpandEnvironmentVariables(path.Trim());

    private static string Normalize(string name) => name.Trim().ToLowerInvariant();
}
