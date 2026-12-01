using CursorAssistant.Core.Actions;
using CursorAssistant.Security.Paths;
using CursorAssistant.Tests.TestSupport;

namespace CursorAssistant.Tests.Security;

public sealed class PathGuardTests : IDisposable
{
    private readonly TestEnvironment _env = new();
    private readonly PathGuard _guard;

    public PathGuardTests()
    {
        _guard = _env.CreatePathGuard();
    }

    public void Dispose() => _env.Dispose();

    [Fact]
    public void Allows_reading_inside_a_read_root()
    {
        PathCheck check = _guard.Check(_env.Combine(@"read\notes.txt"), AccessKind.Read);

        Assert.True(check.IsAllowed, check.Reason);
        Assert.EndsWith(@"read\notes.txt", check.CanonicalPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Denies_writing_inside_a_read_only_root()
    {
        PathCheck check = _guard.Check(_env.Combine(@"read\notes.txt"), AccessKind.Write);

        Assert.False(check.IsAllowed);
        Assert.Equal(PathDenial.OutsideScope, check.Denial);
    }

    [Fact]
    public void Allows_writing_a_new_file_in_a_new_folder_inside_a_write_root()
    {
        PathCheck check = _guard.Check(_env.Combine(@"write\new\deeper\file.txt"), AccessKind.Write);

        Assert.True(check.IsAllowed, check.Reason);
    }

    [Fact]
    public void Self_protection_wins_over_an_allow_root_that_contains_it()
    {
        // The install directory sits inside the read root, yet it must stay off-limits.
        PathCheck check = _guard.Check(_env.Combine(@"read\app\CursorAssistant.dll"), AccessKind.Read);

        Assert.False(check.IsAllowed);
        Assert.Equal(PathDenial.SelfProtection, check.Denial);
    }

    [Theory]
    [InlineData(@"policy\policy.json")]
    [InlineData(@"appdata\audit\audit.jsonl")]
    [InlineData(@"read\app")]
    public void Denies_every_self_protected_location(string relative)
    {
        Assert.Equal(PathDenial.SelfProtection, _guard.Check(_env.Combine(relative), AccessKind.Write).Denial);
    }

    [Fact]
    public void Denies_sensitive_locations_inside_a_write_root()
    {
        PathCheck check = _guard.Check(_env.Combine(@"write\secrets\token.txt"), AccessKind.Read);

        Assert.Equal(PathDenial.Sensitive, check.Denial);
    }

    [Theory]
    [InlineData(@"write\..\read\app\CursorAssistant.dll", PathDenial.SelfProtection)]
    [InlineData(@"write\.\..\outside\x.txt", PathDenial.OutsideScope)]
    [InlineData(@"write\sub\..\..\read\app\x", PathDenial.SelfProtection)]
    public void Collapses_traversal_before_checking(string relative, PathDenial expected)
    {
        Assert.Equal(expected, _guard.Check(_env.Combine(relative), AccessKind.Write).Denial);
    }

    [Theory]
    [InlineData(@"read\APP\CursorAssistant.dll")]
    [InlineData(@"READ\app\cursorassistant.DLL")]
    [InlineData(@"read/app/CursorAssistant.dll")]
    [InlineData(@"read\app.")]
    [InlineData(@"read\app ")]
    [InlineData(@"read\app\\CursorAssistant.dll")]
    public void Alternative_spellings_of_a_protected_path_are_still_protected(string relative)
    {
        Assert.Equal(PathDenial.SelfProtection, _guard.Check(_env.Combine(relative), AccessKind.Read).Denial);
    }

    [Fact]
    public void A_sibling_with_a_shared_prefix_is_not_mistaken_for_the_protected_folder()
    {
        Directory.CreateDirectory(_env.Combine(@"read\app-data"));

        PathCheck check = _guard.Check(_env.Combine(@"read\app-data\file.txt"), AccessKind.Read);

        Assert.True(check.IsAllowed, check.Reason);
    }

    [Fact]
    public void A_junction_inside_a_write_root_cannot_reach_protected_files()
    {
        string link = _env.Combine(@"write\innocent");
        Assert.True(TestEnvironment.TryCreateJunction(link, _env.Combine(@"read\app")), "mklink /J failed");

        PathCheck check = _guard.Check(Path.Combine(link, "CursorAssistant.dll"), AccessKind.Write);

        Assert.Equal(PathDenial.SelfProtection, check.Denial);
    }

    [Fact]
    public void A_junction_inside_a_write_root_cannot_reach_outside_the_roots()
    {
        string link = _env.Combine(@"write\escape");
        Assert.True(TestEnvironment.TryCreateJunction(link, _env.Combine("outside")), "mklink /J failed");

        PathCheck check = _guard.Check(Path.Combine(link, "new.txt"), AccessKind.Write);

        Assert.Equal(PathDenial.OutsideScope, check.Denial);
    }

    [Fact]
    public void A_dangling_junction_is_refused()
    {
        string target = _env.Combine(@"outside\gone");
        Directory.CreateDirectory(target);
        string link = _env.Combine(@"write\dangling");
        Assert.True(TestEnvironment.TryCreateJunction(link, target), "mklink /J failed");
        Directory.Delete(target);

        PathCheck check = _guard.Check(Path.Combine(link, "file.txt"), AccessKind.Write);

        Assert.False(check.IsAllowed);
    }

    [Fact]
    public void An_8dot3_short_name_alias_resolves_to_the_protected_folder()
    {
        string longDir = _env.Combine(@"read\app\ProtectedSubdirectoryWithLongName");
        Directory.CreateDirectory(longDir);
        string shortDir = TestEnvironment.GetShortPath(longDir);
        if (string.Equals(shortDir, longDir, StringComparison.OrdinalIgnoreCase))
        {
            // 8.3 name generation is disabled on this volume, so no alias exists to test.
            return;
        }

        Assert.Equal(PathDenial.SelfProtection, _guard.Check(Path.Combine(shortDir, "x.txt"), AccessKind.Read).Denial);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"relative\path.txt")]
    [InlineData(@"C:relative.txt")]
    [InlineData(@"\rooted\but\no\drive.txt")]
    [InlineData(@"\\?\C:\Windows\win.ini")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData(@"\\server\share\file.txt")]
    [InlineData(@"//server/share/file.txt")]
    [InlineData(@"\??\C:\Windows")]
    public void Refuses_ambiguous_or_non_local_path_forms(string path)
    {
        Assert.Equal(PathDenial.Malformed, _guard.Check(path, AccessKind.Read).Denial);
    }

    [Theory]
    [InlineData(@"write\file.txt:hidden")]
    [InlineData(@"write\file.txt::$DATA")]
    [InlineData(@"write\CON")]
    [InlineData(@"write\nul.txt")]
    [InlineData(@"write\COM1.log")]
    [InlineData(@"write\LPT1 .txt")]
    [InlineData(@"write\*.txt")]
    [InlineData(@"write\a?.txt")]
    [InlineData("write\\bad\u0001name.txt")]
    public void Refuses_streams_devices_wildcards_and_control_characters(string relative)
    {
        Assert.Equal(PathDenial.Malformed, _guard.Check(_env.Combine(relative), AccessKind.Write).Denial);
    }

    [Fact]
    public void Refuses_paths_longer_than_the_limit()
    {
        string path = _env.Combine(@"write\" + new string('a', 1100));

        Assert.Equal(PathDenial.Malformed, _guard.Check(path, AccessKind.Write).Denial);
    }
}
