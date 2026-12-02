using System.Runtime.InteropServices;
using CursorAssistant.Security.Applications;

namespace CursorAssistant.App.Platform;

/// <summary>
/// The applications in the Start menu, read from the shell's Applications folder (shell:AppsFolder),
/// which lists desktop programs and Store apps alike. Cached for a few minutes; read on a private
/// STA thread because the shell's objects require one.
/// </summary>
internal sealed class InstalledApps
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(15);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<InstalledApplication>? _cached;
    private DateTime _cachedAt;

    public async Task<IReadOnlyList<InstalledApplication>> GetAsync(bool refresh, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!refresh && _cached is not null && DateTime.UtcNow - _cachedAt < CacheLifetime)
            {
                return _cached;
            }

            _cached = await RunOnStaThread(Read).WaitAsync(ReadTimeout, cancellationToken);
            _cachedAt = DateTime.UtcNow;
            return _cached;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Reads the Start menu's application list. Must run on an STA thread.</summary>
    internal static IReadOnlyList<InstalledApplication> Read()
    {
        Type shellType = Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!;
        object shellObject = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic shell = shellObject;
            dynamic? folder = shell.NameSpace("shell:AppsFolder");
            if (folder is null)
            {
                return [];
            }

            dynamic items = folder.Items();
            int count = items.Count;
            var apps = new List<InstalledApplication>(count);
            for (int i = 0; i < count; i++)
            {
                dynamic? item = items.Item(i);
                if (item is null)
                {
                    continue;
                }

                string? name = item.Name as string;
                string? appId = item.Path as string;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(appId))
                {
                    continue;
                }

                apps.Add(new InstalledApplication(name.Trim(), appId.Trim())
                {
                    Target = Property(item, "System.Link.TargetParsingPath"),
                    Arguments = Property(item, "System.Link.Arguments"),
                    PackageInstallPath = Property(item, "System.AppUserModel.PackageInstallPath"),
                });
            }

            return apps;
        }
        finally
        {
            Marshal.FinalReleaseComObject(shellObject);
        }
    }

    private static string? Property(dynamic item, string key)
    {
        try
        {
            return item.ExtendedProperty(key) is string { Length: > 0 } value ? value.Trim() : null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    private static Task<T> RunOnStaThread<T>(Func<T> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.SetResult(work());
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "Installed applications",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}
