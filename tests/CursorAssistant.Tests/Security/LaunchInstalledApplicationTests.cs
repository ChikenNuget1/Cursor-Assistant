using CursorAssistant.Security.Applications;
using CursorAssistant.Security.Policy;
using CursorAssistant.Tests.TestSupport;

namespace CursorAssistant.Tests.Security;

public sealed class LaunchNameTests
{
    private static ApplicationGuard CreateGuard(bool launchInstalled = true)
    {
        var blocked = new HashSet<string>(DefaultPolicy.BlockedApplications, StringComparer.OrdinalIgnoreCase);
        blocked.UnionWith(DefaultPolicy.HardBlockedApplications);
        var privateApps = new HashSet<string>(DefaultPolicy.PrivateApplications, StringComparer.OrdinalIgnoreCase);
        return new ApplicationGuard(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["notepad"] = "notepad.exe" },
            blocked,
            privateApps,
            launchInstalledApplications: launchInstalled);
    }

    [Theory]
    [InlineData("Google Chrome", "google chrome")]
    [InlineData("  Microsoft   Edge ", "microsoft edge")]
    [InlineData("PLAYERUNKNOWN'S BATTLEGROUNDS", "playerunknown's battlegrounds")]
    [InlineData("原神", "原神")]
    [InlineData("Movies & TV", "movies & tv")]
    public void Any_plain_name_may_be_looked_up_when_installed_apps_are_allowed(string requested, string normalized)
    {
        ApplicationCheck check = CreateGuard().CheckLaunch(requested);

        Assert.True(check.IsAllowed, check.Reason);
        Assert.Equal(normalized, check.Name);
        Assert.Null(check.Command);
    }

    [Fact]
    public void Allowlisted_names_keep_their_policy_command()
    {
        ApplicationCheck check = CreateGuard().CheckLaunch("Notepad");

        Assert.True(check.IsAllowed, check.Reason);
        Assert.Equal("notepad.exe", check.Command);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    [InlineData("chrome.exe /c calc")]
    [InlineData("https://example.com")]
    [InlineData(@"shell:AppsFolder\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App")]
    [InlineData("%COMSPEC%")]
    [InlineData("chrome\" --incognito")]
    [InlineData("chrome|calc")]
    [InlineData("")]
    public void Paths_links_and_command_lines_are_refused(string requested)
    {
        Assert.False(CreateGuard().CheckLaunch(requested).IsAllowed);
    }

    [Theory]
    [InlineData("PowerShell")]
    [InlineData("Windows Terminal")]
    [InlineData("cmd")]
    [InlineData("Python")]
    [InlineData("CursorAssistant")]
    public void Blocked_names_are_refused_before_any_lookup(string requested)
    {
        Assert.False(CreateGuard().CheckLaunch(requested).IsAllowed);
    }

    [Theory]
    [InlineData("Bitwarden")]
    [InlineData("Proton Pass")]
    public void Private_applications_are_never_opened(string requested)
    {
        ApplicationCheck check = CreateGuard().CheckLaunch(requested);

        Assert.False(check.IsAllowed);
        Assert.Contains("private", check.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_the_setting_only_allowlisted_names_are_accepted()
    {
        ApplicationGuard guard = CreateGuard(launchInstalled: false);

        Assert.False(guard.CheckLaunch("Google Chrome").IsAllowed);
        Assert.True(guard.CheckLaunch("notepad").IsAllowed);
    }

    [Fact]
    public void A_policy_file_without_the_setting_does_not_launch_installed_apps()
    {
        Assert.False(new PolicyDocument().LaunchInstalledApplications);
        Assert.True(DefaultPolicy.Create().LaunchInstalledApplications);
    }
}

public sealed class InstalledApplicationCheckTests : IDisposable
{
    private static readonly string WindowedProgram = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
    private static readonly string ConsoleProgram = Path.Combine(Environment.SystemDirectory, "whoami.exe");

    private readonly TestEnvironment _env = new();
    private readonly ApplicationGuard _guard;

    public InstalledApplicationCheckTests()
    {
        _guard = _env.CreateController().Applications;
    }

    public void Dispose() => _env.Dispose();

    [Fact]
    public void A_windowed_program_is_started_through_its_start_menu_entry()
    {
        var app = new InstalledApplication("Some Editor", "Vendor.SomeEditor") { Target = WindowedProgram };

        ApplicationCheck check = _guard.CheckInstalled(app);

        Assert.True(check.IsAllowed, check.Reason);
        Assert.Equal(@"shell:AppsFolder\Vendor.SomeEditor", check.Command);
        Assert.Equal("Some Editor", check.Name);
    }

    [Fact]
    public void Command_line_programs_are_refused()
    {
        var app = new InstalledApplication("Who Am I", @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\whoami.exe") { Target = ConsoleProgram };

        ApplicationCheck check = _guard.CheckInstalled(app);

        Assert.False(check.IsAllowed);
        Assert.Contains("command-line", check.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Command Prompt", @"C:\WINDOWS\system32\cmd.exe", null)]
    [InlineData("Developer PowerShell", @"C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe", "-noe -c \"&{Import-Module x}\"")]
    [InlineData("Git Bash", @"C:\Program Files\Git\git-bash.exe", "--cd-to-home")]
    [InlineData("IDLE (Python 3.13 64-bit)", @"C:\Python313\pythonw.exe", "idle.pyw")]
    [InlineData("MSYS2 MINGW64", @"C:\msys64\mingw64.exe", null)]
    [InlineData("Task Manager", @"C:\WINDOWS\system32\taskmgr.exe", "/7")]
    [InlineData("Password Safe", @"C:\Program Files\KeePass\KeePass.exe", null)]
    public void Shortcuts_to_blocked_or_private_programs_are_refused(string name, string target, string? arguments)
    {
        var app = new InstalledApplication(name, "Microsoft.AutoGenerated.{0FDD9C6B-656B-0F1F-AB08-B1CDBB7067B3}") { Target = target, Arguments = arguments };

        Assert.False(_guard.CheckInstalled(app).IsAllowed);
    }

    [Theory]
    [InlineData("Uninstall Node.js", @"C:\Windows\SysWOW64\msiexec.exe", "/x {547DD641-59E6-4B8A-8C53-4C28C54B7658}")]
    [InlineData("Remove Samsung Magician", @"C:\Program Files (x86)\Samsung\unins000.exe", null)]
    [InlineData("Omada Controller", @"C:\Program Files (x86)\InstallShield\setup.exe", "/removeonly")]
    [InlineData("Visual Studio Installer", @"C:\Program Files (x86)\Microsoft Visual Studio\Installer\setup.exe", null)]
    public void Installers_and_uninstallers_are_refused(string name, string target, string? arguments)
    {
        var app = new InstalledApplication(name, "Vendor.App") { Target = target, Arguments = arguments };

        ApplicationCheck check = _guard.CheckInstalled(app);

        Assert.False(check.IsAllowed);
        Assert.Contains("installs, repairs, or removes", check.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ASRock Restart to UEFI")]
    [InlineData("Shut Down")]
    [InlineData("Sign out of everything")]
    public void Apps_that_restart_the_computer_or_sign_out_are_refused(string name)
    {
        var app = new InstalledApplication(name, "Vendor.App") { Target = WindowedProgram };

        Assert.False(_guard.CheckInstalled(app).IsAllowed);
    }

    [Theory]
    [InlineData(@"C:\WINDOWS\system32\services.msc")]
    [InlineData(@"C:\Program Files\Git\ReleaseNotes.html")]
    [InlineData(@"C:\Tools\cleanup.bat")]
    [InlineData(@"C:\Tools\script.ps1")]
    [InlineData("https://nodejs.org/")]
    [InlineData("::{2559A1F3-21D7-11D4-BDAF-00C04F60B9F0}")]
    [InlineData(@"\\server\share\app.exe")]
    [InlineData("steam://run/578080//-console")]
    [InlineData("steam://rungameid/578080;calc")]
    [InlineData(null)]
    public void Shortcuts_to_anything_but_a_local_program_are_refused(string? target)
    {
        var app = new InstalledApplication("Something", "Microsoft.AutoGenerated.{8ABD94FB-E7D6-84A6-A997-C918EDDE0AE5}") { Target = target };

        Assert.False(_guard.CheckInstalled(app).IsAllowed);
    }

    [Fact]
    public void A_missing_program_is_refused()
    {
        var app = new InstalledApplication("Gone", "Vendor.Gone") { Target = _env.Combine(@"outside\gone.exe") };

        ApplicationCheck check = _guard.CheckInstalled(app);

        Assert.False(check.IsAllowed);
        Assert.Contains("missing", check.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Steam_games_open_through_steam()
    {
        var app = new InstalledApplication("PLAYERUNKNOWN'S BATTLEGROUNDS", "steam://rungameid/578080") { Target = "steam://rungameid/578080" };

        ApplicationCheck check = _guard.CheckInstalled(app);

        Assert.True(check.IsAllowed, check.Reason);
        Assert.Equal("steam://rungameid/578080", check.Command);
    }

    [Fact]
    public void File_explorer_is_the_one_system_folder_that_opens()
    {
        var explorer = new InstalledApplication("File Explorer", "Microsoft.Windows.Explorer") { Target = "::{52205FD8-5DFB-447D-801A-D0B52F2E83E1}" };
        var run = new InstalledApplication("Run", "Microsoft.Windows.Shell.RunDialog") { Target = "::{2559A1F3-21D7-11D4-BDAF-00C04F60B9F0}" };

        Assert.True(_guard.CheckInstalled(explorer).IsAllowed);
        Assert.False(_guard.CheckInstalled(run).IsAllowed);
    }

    [Fact]
    public void A_malformed_start_menu_id_is_refused()
    {
        var app = new InstalledApplication("Editor", "Vendor.Editor\" & calc") { Target = WindowedProgram };

        Assert.False(_guard.CheckInstalled(app).IsAllowed);
    }

    [Fact]
    public void A_store_app_is_judged_by_the_program_its_manifest_names()
    {
        string package = StorePackage("App", @"bin\Editor.exe", WindowedProgram);
        var app = new InstalledApplication("Editor", "Vendor.Editor_abc123!App") { PackageInstallPath = package };

        ApplicationCheck check = _guard.CheckInstalled(app);

        Assert.True(check.IsAllowed, check.Reason);
        Assert.Equal(@"shell:AppsFolder\Vendor.Editor_abc123!App", check.Command);
    }

    [Fact]
    public void A_store_app_that_runs_a_command_line_program_is_refused()
    {
        string package = StorePackage("Ubuntu", "ubuntu.exe", ConsoleProgram);
        var app = new InstalledApplication("Ubuntu", "CanonicalGroupLimited.Ubuntu_79rhkp1fndgsc!Ubuntu") { PackageInstallPath = package };

        Assert.False(_guard.CheckInstalled(app).IsAllowed);
    }

    [Theory]
    [InlineData("Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", "App", "Shell.exe")]
    [InlineData("windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel", "microsoft.windows.immersivecontrolpanel", "SystemSettings.exe")]
    [InlineData("Microsoft.CommandPalette_8wekyb3d8bbwe!App", "App", "Microsoft.CmdPal.UI.exe")]
    public void Store_apps_that_are_blocked_by_id_or_program_are_refused(string appId, string applicationId, string executable)
    {
        string package = StorePackage(applicationId, executable, WindowedProgram);
        var app = new InstalledApplication("Blocked", appId) { PackageInstallPath = package };

        Assert.False(_guard.CheckInstalled(app).IsAllowed);
    }

    [Theory]
    [InlineData(@"..\..\outside.exe")]
    [InlineData(@"C:\Windows\explorer.exe")]
    [InlineData("$targetnametoken$.exe")]
    [InlineData("")]
    public void A_store_app_whose_program_cant_be_pinned_down_is_refused(string executable)
    {
        string package = StorePackage("App", executable, copyFrom: null);
        var app = new InstalledApplication("Odd", "Vendor.Odd_abc123!App") { PackageInstallPath = package };

        Assert.False(_guard.CheckInstalled(app).IsAllowed);
    }

    [Fact]
    public void A_store_app_without_a_readable_manifest_is_refused()
    {
        var app = new InstalledApplication("Odd", "Vendor.Odd_abc123!App") { PackageInstallPath = _env.Combine("outside") };

        Assert.False(_guard.CheckInstalled(app).IsAllowed);
    }

    private string StorePackage(string applicationId, string executable, string? copyFrom)
    {
        string root = _env.Combine(Path.Combine("outside", "package-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "AppxManifest.xml"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10">
              <Applications>
                <Application Id="Other" Executable="Other.exe" />
                <Application Id="{applicationId}" Executable="{executable}" EntryPoint="Windows.FullTrustApplication" />
              </Applications>
            </Package>
            """);
        if (copyFrom is not null)
        {
            string destination = Path.Combine(root, executable);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(copyFrom, destination);
        }

        return root;
    }
}

public sealed class InstalledApplicationMatcherTests
{
    private static readonly InstalledApplication Chrome = new("Google Chrome", "Chrome");
    private static readonly InstalledApplication RemoteDesktop = new("Chrome Remote Desktop", "Chrome.RemoteDesktop");
    private static readonly InstalledApplication ChromeApp = new("グランブルーファンタジー[ChromeApps版]", "Chrome._crx_eabl");
    private static readonly InstalledApplication Calculator = new("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App");
    private static readonly InstalledApplication VisualStudio = new("Visual Studio 2022", "VisualStudio.0ebdca26");
    private static readonly InstalledApplication VsCode = new("Visual Studio Code", "Microsoft.VisualStudioCode");
    private static readonly InstalledApplication Genshin = new("原神", "Microsoft.AutoGenerated.{583D64ED}");

    private static readonly IReadOnlyList<InstalledApplication> Installed = [Chrome, RemoteDesktop, ChromeApp, Calculator, VisualStudio, VsCode, Genshin];

    [Theory]
    [InlineData("calculator", "Calculator")]
    [InlineData("CALCULATOR", "Calculator")]
    [InlineData("google chrome", "Google Chrome")]
    [InlineData("chrome", "Google Chrome")]
    [InlineData("visual studio code", "Visual Studio Code")]
    [InlineData("原神", "原神")]
    public void Finds_the_application_a_name_means(string requested, string expected)
    {
        ApplicationMatch match = InstalledApplicationMatcher.Find(Installed, requested);

        Assert.Equal(expected, match.Application?.Name);
    }

    [Fact]
    public void Refuses_to_guess_between_equally_good_matches()
    {
        ApplicationMatch match = InstalledApplicationMatcher.Find(Installed, "visual studio");

        Assert.Null(match.Application);
        Assert.Contains("Visual Studio 2022", match.Problem, StringComparison.Ordinal);
        Assert.Contains("Visual Studio Code", match.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Same_named_entries_are_settled_only_by_which_one_may_start()
    {
        var store = new InstalledApplication("Get Help", "Microsoft.GetHelp_8wekyb3d8bbwe!App");
        var link = new InstalledApplication("Get Help", "http://java.com/help");
        IReadOnlyList<InstalledApplication> installed = [link, store];

        Assert.Null(InstalledApplicationMatcher.Find(installed, "get help").Application);
        Assert.Same(store, InstalledApplicationMatcher.Find(installed, "get help", a => a == store).Application);
        Assert.Null(InstalledApplicationMatcher.Find(installed, "get help", _ => true).Application);
    }

    [Fact]
    public void Suggests_similar_names_when_nothing_matches()
    {
        ApplicationMatch match = InstalledApplicationMatcher.Find(Installed, "Studio One");

        Assert.Null(match.Application);
        Assert.Contains("Similar names: Visual Studio 2022, Visual Studio Code", match.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Matches_whole_words_only()
    {
        Assert.Null(InstalledApplicationMatcher.Find(Installed, "chromeapps").Application);
        Assert.Null(InstalledApplicationMatcher.Find(Installed, "calc").Application);
    }
}
