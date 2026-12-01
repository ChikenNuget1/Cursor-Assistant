using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using CursorAssistant.Core.Actions;
using CursorAssistant.Security;
using CursorAssistant.Security.Paths;
using CursorAssistant.Security.Policy;
using CursorAssistant.Security.Tools;

namespace CursorAssistant.Tests.TestSupport;

/// <summary>
/// A throwaway directory tree that mirrors the real layout:
/// <c>read\</c> (read root) containing <c>app\</c> (the assistant's install dir), <c>write\</c>
/// (write root) containing <c>secrets\</c> (denied), plus <c>outside\</c>, <c>policy\</c> and
/// <c>appdata\</c>.
/// </summary>
internal sealed class TestEnvironment : IDisposable
{
    public TestEnvironment()
    {
        Root = Directory.CreateTempSubdirectory("cursor-assistant-tests-").FullName;
        foreach (string dir in new[] { "read", @"read\app", "write", @"write\secrets", "outside", "policy", "appdata" })
        {
            Directory.CreateDirectory(Combine(dir));
        }

        File.WriteAllText(Combine(@"read\notes.txt"), "notes");
        File.WriteAllText(Combine(@"read\app\CursorAssistant.dll"), "binary");
        File.WriteAllText(Combine(@"write\secrets\token.txt"), "secret");
        Locations = new TrustedLocations(Combine(@"read\app"), Combine("policy"), Combine("appdata"), null);
    }

    public string Root { get; }

    public TrustedLocations Locations { get; }

    public IPathResolver Resolver { get; } = new WindowsPathResolver();

    public string Combine(string relative) => Path.Combine(Root, relative);

    public PolicyDocument CreateDocument()
    {
        PolicyDocument doc = DefaultPolicy.Create();
        doc.ReadRoots = [Combine("read")];
        doc.WriteRoots = [Combine("write")];
        doc.DeniedRoots = [Combine(@"write\secrets")];
        doc.EnabledTools = [.. ToolCatalog.All.Select(t => t.Name)];
        return doc;
    }

    public SecurityPolicy CreatePolicy(Action<PolicyDocument>? configure = null)
    {
        PolicyDocument doc = CreateDocument();
        configure?.Invoke(doc);
        return SecurityPolicy.Build(doc, Locations, PolicySource.BuiltInDefaults, []);
    }

    public PermissionController CreateController(Action<PolicyDocument>? configure = null) =>
        new(CreatePolicy(configure), Resolver);

    public PathGuard CreatePathGuard() => CreateController().Paths;

    /// <summary>Creates a directory junction (no admin rights needed). Returns false if unsupported.</summary>
    public static bool TryCreateJunction(string link, string target)
    {
        var psi = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add("mklink");
        psi.ArgumentList.Add("/J");
        psi.ArgumentList.Add(link);
        psi.ArgumentList.Add(target);

        using Process? process = Process.Start(psi);
        if (process is null)
        {
            return false;
        }

        process.WaitForExit(10_000);
        return process.ExitCode == 0 && Directory.Exists(link);
    }

    public static string GetShortPath(string longPath)
    {
        var buffer = new StringBuilder(1024);
        uint length = GetShortPathName(longPath, buffer, (uint)buffer.Capacity);
        return length == 0 ? longPath : buffer.ToString();
    }

    public static ActionRequest Request(string tool, params (string Name, string Value)[] arguments) =>
        new(tool, arguments.ToDictionary(a => a.Name, a => a.Value));

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathName(string longPath, StringBuilder shortPath, uint bufferLength);
}
