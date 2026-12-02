using CursorAssistant.Core;
using CursorAssistant.Security.Tools;

namespace CursorAssistant.Security.Policy;

/// <summary>Built-in defaults, used when no trusted policy file is installed.</summary>
public static class DefaultPolicy
{
    public const string EmergencyStopHotkey = "Ctrl+Alt+Backspace";

    /// <summary>
    /// Programs that can never be launched or targeted, whatever the policy says: the assistant's own
    /// processes and the Windows components that grant elevation or handle credentials.
    /// </summary>
    public static IReadOnlySet<string> HardBlockedApplications { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "cursorassistant", "cursorassistant.app", "cursorassistant.agent",
        "consent", "credentialuibroker", "lsass", "winlogon", "logonui", "userinit", "secpol", "gpedit",
    };

    /// <summary>
    /// Programs the assistant can never observe, whatever the policy says: its own windows and the
    /// Windows prompts that handle elevation and credentials.
    /// </summary>
    public static IReadOnlySet<string> HardPrivateApplications { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "cursorassistant", "cursorassistant.app", "cursorassistant.agent",
        "consent", "credentialuibroker", "logonui", "lockapp",
    };

    /// <summary>Password managers and authenticators, never observed by default. Removable only by an administrator's policy.</summary>
    public static IReadOnlyList<string> PrivateApplications { get; } =
    [
        "keepass", "keepassxc", "1password", "bitwarden", "lastpass", "dashlane", "enpass",
        "nordpass", "proton pass", "protonpass", "roboform", "keeper", "authy", "winauth",
    ];

    /// <summary>
    /// Programs that are never launched or operated: shells and consoles, script hosts, interpreters
    /// and automation tools, launchers that can start anything (the Start menu, search, Command Palette,
    /// PowerToys Run), system configuration and security tools, process managers, and remote-control
    /// clients. Removable only by an administrator's policy.
    /// </summary>
    public static IReadOnlyList<string> BlockedApplications { get; } =
    [
        "cmd", "powershell", "pwsh", "powershell_ise", "wt", "windowsterminal", "openconsole", "conhost",
        "bash", "wsl", "mintty", "wscript", "cscript", "mshta", "rundll32", "regsvr32", "regedit", "reg",
        "mmc", "msiexec", "schtasks", "taskschd", "sc", "netsh", "bcdedit", "wmic", "msconfig", "control",
        "certmgr", "systemsettings", "taskmgr", "resmon", "perfmon", "procexp", "procexp64", "eventvwr",
        "sechealthui", "useraccountcontrolsettings", "systempropertiesadvanced",
        "systempropertiescomputername", "systempropertiesprotection", "systempropertiesremote",
        "systempropertiesperformance", "searchhost", "searchapp", "startmenuexperiencehost",
        "mstsc", "msra", "quickassist", "python", "pythonw", "py", "pyw", "node",
        "microsoft.cmdpal.ui", "powertoys.powerlauncher", "pad.console.host", "msys2", "mingw32",
        "mingw64", "ucrt64", "clang32", "clang64", "clangarm64", "smartscreen",
    ];

    /// <summary>
    /// Applications that can run commands: File Explorer (its address bar and the Run box run
    /// programs) and code editors and IDEs with built-in terminals or run commands. Every action in
    /// them asks, even in Operator mode. Removable only by an administrator's policy.
    /// </summary>
    public static IReadOnlyList<string> AlwaysAskApplications { get; } =
    [
        "explorer", "code", "code - insiders", "cursor", "windsurf", "devenv", "idea", "idea64",
        "pycharm", "pycharm64", "rider64", "webstorm64", "clion64", "goland64", "phpstorm64",
        "rubymine64", "datagrip64", "rustrover64", "studio64", "fleet", "zed", "sublime_text",
        "notepad++",
    ];

    public static PolicyDocument Create()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        return new PolicyDocument
        {
            SchemaVersion = 1,
            MaximumMode = OperatingMode.Operator,
            StartupMode = OperatingMode.Companion,
            EnabledTools = [.. ToolCatalog.All.Where(t => t != ToolCatalog.DeleteFile).Select(t => t.Name)],
            ReadRoots = [profile],
            WriteRoots =
            [
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Path.Combine(profile, "Downloads"),
            ],
            DeniedRoots =
            [
                Path.Combine(profile, ".ssh"),
                Path.Combine(profile, ".aws"),
                Path.Combine(profile, ".azure"),
                Path.Combine(profile, ".gnupg"),
                Path.Combine(profile, ".kube"),
                Path.Combine(profile, ".docker"),
                Path.Combine(profile, ".config"),
                Path.Combine(roaming, "Microsoft", "Credentials"),
                Path.Combine(local, "Microsoft", "Credentials"),
                Path.Combine(roaming, "Microsoft", "Protect"),
                Path.Combine(local, "Microsoft", "Vault"),
                Path.Combine(roaming, "Microsoft", "Windows", "Start Menu", "Programs", "Startup"),
                Path.Combine(local, "Google", "Chrome", "User Data"),
                Path.Combine(local, "Microsoft", "Edge", "User Data"),
                Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data"),
                Path.Combine(roaming, "Mozilla", "Firefox", "Profiles"),
            ],
            AllowedApplications = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["notepad"] = "notepad.exe",
                ["calculator"] = "calc.exe",
                ["paint"] = "mspaint.exe",
            },
            LaunchInstalledApplications = true,
            BlockedApplications = [.. BlockedApplications],
            PrivateApplications = [.. PrivateApplications],
            InteractiveApplications = [],
            AlwaysAskApplications = [.. AlwaysAskApplications],
            AllowPointerFallback = true,
            AllowedUrlSchemes = ["https", "http"],
            AllowPrivateNetworkUrls = false,
            AutoApproveSensitiveInOperatorMode = true,
            EmergencyStopHotkey = EmergencyStopHotkey,
        };
    }
}
