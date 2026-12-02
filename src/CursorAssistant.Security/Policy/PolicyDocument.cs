using System.Text.Json;
using System.Text.Json.Serialization;
using CursorAssistant.Core;

namespace CursorAssistant.Security.Policy;

/// <summary>The on-disk shape of <c>policy.json</c>. Paths may contain environment variables.</summary>
public sealed class PolicyDocument
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    public int SchemaVersion { get; set; } = 1;

    public OperatingMode MaximumMode { get; set; } = OperatingMode.Operator;

    public OperatingMode StartupMode { get; set; } = OperatingMode.Companion;

    public List<string> EnabledTools { get; set; } = [];

    public List<string> ReadRoots { get; set; } = [];

    public List<string> WriteRoots { get; set; } = [];

    public List<string> DeniedRoots { get; set; } = [];

    public Dictionary<string, string> AllowedApplications { get; set; } = [];

    /// <summary>
    /// Whether the assistant may also open any application in the Start menu that is not blocked,
    /// private, a command-line program, or an installer, asking every time. Missing from a policy file
    /// means false, so an existing policy keeps its meaning; the built-in defaults turn it on.
    /// </summary>
    public bool LaunchInstalledApplications { get; set; }

    public List<string> BlockedApplications { get; set; } = [];

    /// <summary>Applications whose windows the assistant never reads or captures.</summary>
    public List<string> PrivateApplications { get; set; } = [];

    /// <summary>
    /// Empty: the assistant may operate any application that is not blocked or private. Listed: only
    /// these.
    /// </summary>
    public List<string> InteractiveApplications { get; set; } = [];

    /// <summary>
    /// Applications that can run commands (File Explorer's address bar, code editors' terminals).
    /// Every action in them asks, even when Operator mode skips approvals elsewhere.
    /// </summary>
    public List<string> AlwaysAskApplications { get; set; } = [];

    /// <summary>Whether the assistant may briefly borrow the mouse when an element has no accessible action.</summary>
    public bool AllowPointerFallback { get; set; } = true;

    public List<string> AllowedUrlSchemes { get; set; } = [];

    public bool AllowPrivateNetworkUrls { get; set; }

    public bool AutoApproveSensitiveInOperatorMode { get; set; }

    public string EmergencyStopHotkey { get; set; } = DefaultPolicy.EmergencyStopHotkey;
}
