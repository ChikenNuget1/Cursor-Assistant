using CursorAssistant.Security.Applications;
using CursorAssistant.Security.Policy;
using CursorAssistant.Security.Urls;

namespace CursorAssistant.Tests.Security;

public sealed class UrlGuardTests
{
    private readonly UrlGuard _guard = new(["https", "http"], allowPrivateNetwork: false);

    [Theory]
    [InlineData("https://example.com", "https://example.com/")]
    [InlineData("http://example.com/path?q=1#frag", "http://example.com/path?q=1#frag")]
    [InlineData("HTTPS://EXAMPLE.COM/Docs", "https://example.com/Docs")]
    [InlineData("https://learn.microsoft.com/en-us/dotnet/", "https://learn.microsoft.com/en-us/dotnet/")]
    public void Allows_public_web_addresses(string url, string normalized)
    {
        UrlCheck check = _guard.Check(url);

        Assert.True(check.IsAllowed, check.Reason);
        Assert.Equal(normalized, check.NormalizedUrl);
    }

    [Theory]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("ms-settings:privacy")]
    [InlineData("search-ms:query=secret")]
    [InlineData("ftp://example.com/file")]
    [InlineData("\\\\server\\share")]
    public void Refuses_schemes_other_than_http_and_https(string url)
    {
        Assert.False(_guard.Check(url).IsAllowed);
    }

    [Theory]
    [InlineData("http://localhost:8080/")]
    [InlineData("http://app.localhost/")]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://127.1/")]
    [InlineData("http://0.0.0.0/")]
    [InlineData("http://[::1]/")]
    [InlineData("http://[::ffff:127.0.0.1]/")]
    [InlineData("http://[fd00::1]/")]
    [InlineData("http://[fe80::1]/")]
    [InlineData("http://10.1.2.3/")]
    [InlineData("http://172.16.0.1/")]
    [InlineData("http://172.31.255.255/")]
    [InlineData("http://192.168.1.1/admin")]
    [InlineData("http://169.254.169.254/latest/meta-data")]
    [InlineData("http://100.64.0.1/")]
    [InlineData("http://0x7f000001/")]
    [InlineData("http://2130706433/")]
    [InlineData("http://017700000001/")]
    [InlineData("http://0x7f.0x0.0x0.0x1/")]
    [InlineData("http://router/")]
    [InlineData("http://printer.local/")]
    [InlineData("http://nas.lan/")]
    public void Refuses_local_and_private_network_addresses_by_default(string url)
    {
        Assert.False(_guard.Check(url).IsAllowed, url);
    }

    [Fact]
    public void Allows_private_addresses_when_the_policy_says_so()
    {
        var guard = new UrlGuard(["http"], allowPrivateNetwork: true);

        Assert.True(guard.Check("http://localhost:3000/").IsAllowed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("example.com")]
    [InlineData("/relative/path")]
    [InlineData("https://example.com/with space")]
    [InlineData("https://example.com/\nnewline")]
    [InlineData("https://user:password@example.com/")]
    [InlineData("https://user@example.com/")]
    public void Refuses_malformed_or_credential_bearing_urls(string url)
    {
        Assert.False(_guard.Check(url).IsAllowed);
    }

    [Fact]
    public void Refuses_overlong_urls()
    {
        Assert.False(_guard.Check("https://example.com/" + new string('a', UrlGuard.MaxUrlLength)).IsAllowed);
    }

    [Fact]
    public void Policy_can_narrow_schemes_but_never_add_dangerous_ones()
    {
        var guard = new UrlGuard(["https", "file", "javascript"], allowPrivateNetwork: false);

        Assert.True(guard.Check("https://example.com").IsAllowed);
        Assert.False(guard.Check("http://example.com").IsAllowed);
        Assert.False(guard.Check("file:///C:/Windows/win.ini").IsAllowed);
        Assert.False(guard.Check("javascript:alert(1)").IsAllowed);
    }
}

public sealed class ApplicationGuardTests
{
    private static ApplicationGuard CreateGuard(Dictionary<string, string>? allowed = null, params string[] extraBlocked)
    {
        var blocked = new HashSet<string>(DefaultPolicy.BlockedApplications, StringComparer.OrdinalIgnoreCase);
        blocked.UnionWith(DefaultPolicy.HardBlockedApplications);
        blocked.UnionWith(extraBlocked);
        return new ApplicationGuard(
            allowed ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["notepad"] = "notepad.exe", ["paint"] = "mspaint.exe" },
            blocked);
    }

    [Theory]
    [InlineData("notepad")]
    [InlineData("Notepad")]
    [InlineData("  notepad ")]
    public void Allows_allowlisted_names(string name)
    {
        ApplicationCheck check = CreateGuard().CheckLaunch(name);

        Assert.True(check.IsAllowed, check.Reason);
        Assert.Equal("notepad.exe", check.Command);
    }

    [Theory]
    [InlineData("calculator")]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    [InlineData("notepad.exe /c calc")]
    [InlineData("notepad & calc")]
    [InlineData("")]
    public void Refuses_names_that_are_not_plain_allowlist_entries(string name)
    {
        Assert.False(CreateGuard().CheckLaunch(name).IsAllowed);
    }

    [Fact]
    public void Blocklist_wins_over_allowlist()
    {
        var allowed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["powershell"] = "powershell.exe" };

        Assert.False(CreateGuard(allowed).CheckLaunch("powershell").IsAllowed);
    }

    [Fact]
    public void An_innocent_name_that_points_at_a_blocked_program_is_refused()
    {
        var allowed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["editor"] = @"C:\Windows\System32\cmd.exe" };

        Assert.False(CreateGuard(allowed).CheckLaunch("editor").IsAllowed);
    }

    [Theory]
    [InlineData("CursorAssistant")]
    [InlineData("cursorassistant.agent")]
    [InlineData("consent")]
    public void The_assistant_and_elevation_components_are_always_blocked(string name)
    {
        var allowed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [name.ToLowerInvariant()] = name + ".exe" };

        Assert.False(CreateGuard(allowed).CheckLaunch(name).IsAllowed);
    }
}
