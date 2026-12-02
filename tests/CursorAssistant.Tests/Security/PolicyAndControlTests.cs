using CursorAssistant.Core;
using CursorAssistant.Security;
using CursorAssistant.Security.Policy;
using CursorAssistant.Tests.TestSupport;

namespace CursorAssistant.Tests.Security;

public sealed class PolicyLoaderTests : IDisposable
{
    private readonly TestEnvironment _env = new();

    public void Dispose() => _env.Dispose();

    [Fact]
    public void Without_a_policy_file_the_built_in_defaults_apply()
    {
        SecurityPolicy policy = new PolicyLoader(new FileTrustInspector()).Load(_env.Locations);

        Assert.Equal(PolicySource.BuiltInDefaults, policy.Source);
        Assert.Equal(OperatingMode.Operator, policy.MaximumMode);
        Assert.Equal(OperatingMode.Companion, policy.StartupMode);
        Assert.Empty(policy.Warnings);
    }

    [Fact]
    public void A_policy_file_the_user_can_edit_puts_the_assistant_in_safe_mode()
    {
        // A temp directory is user-writable, exactly like a policy planted by something the assistant drove.
        File.WriteAllText(_env.Locations.PolicyFile, """{ "schemaVersion": 1, "maximumMode": "Operator", "autoApproveSensitiveInOperatorMode": true }""");

        SecurityPolicy policy = new PolicyLoader(new FileTrustInspector()).Load(_env.Locations);

        Assert.Equal(PolicySource.SafeMode, policy.Source);
        Assert.Equal(OperatingMode.Companion, policy.MaximumMode);
        Assert.False(policy.AutoApproveSensitiveInOperatorMode);
        Assert.Single(policy.Warnings);
    }

    [Fact]
    public void A_protected_valid_policy_file_is_used()
    {
        File.WriteAllText(_env.Locations.PolicyFile, """
            {
              // Comments are allowed.
              "schemaVersion": 1,
              "maximumMode": "CoPilot",
              "startupMode": "Operator",
              "enabledTools": ["companion.say", "browser.open_url"],
              "readRoots": ["%TEMP%"],
              "allowedApplications": { "Notepad": "notepad.exe" },
              "allowedUrlSchemes": ["https"],
              "emergencyStopHotkey": "Ctrl+Shift+F12"
            }
            """);

        SecurityPolicy policy = new PolicyLoader(new TrustAll()).Load(_env.Locations);

        Assert.Equal(PolicySource.TrustedFile, policy.Source);
        Assert.Equal(OperatingMode.CoPilot, policy.MaximumMode);
        Assert.Equal(OperatingMode.CoPilot, policy.StartupMode);
        Assert.Equal(["browser.open_url", "companion.say"], policy.EnabledTools.Order());
        Assert.True(policy.AllowedApplications.ContainsKey("notepad"));
        Assert.False(policy.LaunchInstalledApplications);
        Assert.False(policy.AutoApproveSensitiveInOperatorMode);
        Assert.Equal("Ctrl+Shift+F12", policy.EmergencyStopHotkey.ToString());
        Assert.DoesNotContain("%", policy.ReadRoots[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 1, "maximumMode": "Godmode" }""")]
    [InlineData("""{ "schemaVersion": 2 }""")]
    [InlineData("""{ "schemaVersion": 1, "enabledTools": ["policy.edit"] }""")]
    [InlineData("""{ "schemaVersion": 1, "deniedRoot": ["C:\\"] }""")]
    [InlineData("""{ "schemaVersion": 1, "writeRoots": ["relative\\path"] }""")]
    [InlineData("""{ "schemaVersion": 1, "writeRoots": ["\\\\server\\share"] }""")]
    [InlineData("""{ "schemaVersion": 1, "emergencyStopHotkey": "Ctrl+Ctrl" }""")]
    [InlineData("""{ "schemaVersion": 1, "maximumMode": 2 }""")]
    [InlineData("not json")]
    public void An_invalid_policy_file_puts_the_assistant_in_safe_mode(string json)
    {
        File.WriteAllText(_env.Locations.PolicyFile, json);

        SecurityPolicy policy = new PolicyLoader(new TrustAll()).Load(_env.Locations);

        Assert.Equal(PolicySource.SafeMode, policy.Source);
        Assert.Equal(OperatingMode.Companion, policy.MaximumMode);
    }

    [Fact]
    public void Built_in_protections_cannot_be_removed_by_a_policy()
    {
        File.WriteAllText(_env.Locations.PolicyFile, """
            {
              "schemaVersion": 1,
              "blockedApplications": [],
              "allowedApplications": { "consent": "consent.exe" },
              "allowedUrlSchemes": ["file", "javascript", "https"]
            }
            """);

        SecurityPolicy policy = new PolicyLoader(new TrustAll()).Load(_env.Locations);

        Assert.Equal(PolicySource.TrustedFile, policy.Source);
        Assert.Contains("consent", policy.BlockedApplications);
        Assert.Contains("cursorassistant", policy.BlockedApplications);
        Assert.Equal(["https"], policy.AllowedUrlSchemes);
        Assert.Equal(_env.Locations.SelfProtectedRoots, policy.ProtectedRoots);
    }

    [Fact]
    public void The_documented_sample_policy_is_valid_and_matches_the_defaults()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, TrustedLocations.SolutionFileName)))
        {
            dir = Path.GetDirectoryName(dir);
        }

        Assert.NotNull(dir);
        string json = File.ReadAllText(Path.Combine(dir, "docs", "policy.sample.json"));

        Assert.True(PolicyLoader.TryParse(json, out PolicyDocument? sample, out string? error), error);
        PolicyDocument defaults = DefaultPolicy.Create();
        Assert.Equal(defaults.EnabledTools, sample.EnabledTools);
        Assert.Equal(defaults.BlockedApplications, sample.BlockedApplications);
        Assert.Equal(defaults.AllowedApplications.OrderBy(p => p.Key), sample.AllowedApplications.OrderBy(p => p.Key));
        Assert.Equal(defaults.LaunchInstalledApplications, sample.LaunchInstalledApplications);
        Assert.Equal(defaults.DeniedRoots.Count, sample.DeniedRoots.Count);
        Assert.Equal(defaults.InteractiveApplications, sample.InteractiveApplications);
        Assert.Equal(defaults.AlwaysAskApplications, sample.AlwaysAskApplications);
        Assert.Equal(defaults.AutoApproveSensitiveInOperatorMode, sample.AutoApproveSensitiveInOperatorMode);
        Assert.Equal(defaults.AllowPointerFallback, sample.AllowPointerFallback);
        Assert.Equal(defaults.EmergencyStopHotkey, sample.EmergencyStopHotkey);
    }

    private sealed class TrustAll : IFileTrustInspector
    {
        public bool CanCurrentUserWriteFile(string path) => false;

        public bool CanCurrentUserCreateFilesIn(string directory) => false;
    }
}

public sealed class ModeControllerTests
{
    [Fact]
    public void Starts_in_the_startup_mode_clamped_to_the_ceiling()
    {
        Assert.Equal(OperatingMode.CoPilot, new ModeController(OperatingMode.CoPilot, OperatingMode.Operator, false).Current);
    }

    [Fact]
    public void Requests_above_the_ceiling_are_clamped()
    {
        var modes = new ModeController(OperatingMode.CoPilot, OperatingMode.Companion, false);

        Assert.Equal(OperatingMode.CoPilot, modes.SetByUser(OperatingMode.Operator));
    }

    [Fact]
    public void An_elevated_process_is_limited_to_companion_mode()
    {
        var modes = new ModeController(OperatingMode.Operator, OperatingMode.Operator, processIsElevated: true);

        Assert.Equal(OperatingMode.Companion, modes.Current);
        Assert.Equal(OperatingMode.Companion, modes.SetByUser(OperatingMode.Operator));
    }

    [Fact]
    public void Raises_an_event_only_when_the_mode_changes()
    {
        var modes = new ModeController(OperatingMode.Operator, OperatingMode.Companion, false);
        var seen = new List<OperatingMode>();
        modes.ModeChanged += (_, m) => seen.Add(m);

        modes.SetByUser(OperatingMode.Companion);
        modes.SetByUser(OperatingMode.Operator);
        modes.SetByUser(OperatingMode.Operator);

        Assert.Equal([OperatingMode.Operator], seen);
    }
}

public sealed class EmergencyStopTests
{
    [Fact]
    public void Engaging_cancels_tokens_already_handed_out()
    {
        var stop = new EmergencyStop();
        CancellationToken token = stop.Token;

        stop.Engage("test");

        Assert.True(token.IsCancellationRequested);
        Assert.True(stop.IsEngaged);
    }

    [Fact]
    public void Resuming_issues_a_fresh_token_and_raises_events_once()
    {
        var stop = new EmergencyStop();
        int engaged = 0;
        int resumed = 0;
        stop.Engaged += (_, _) => engaged++;
        stop.Resumed += (_, _) => resumed++;

        stop.Engage("a");
        stop.Engage("b");
        stop.ResumeByUser();
        stop.ResumeByUser();

        Assert.Equal(1, engaged);
        Assert.Equal(1, resumed);
        Assert.False(stop.IsEngaged);
        Assert.False(stop.Token.IsCancellationRequested);
    }
}
