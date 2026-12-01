using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using CursorAssistant.Security.Native;
using Microsoft.Win32.SafeHandles;

namespace CursorAssistant.Security.Paths;

/// <summary>
/// Canonicalizes paths with the file system's own view: the deepest existing ancestor is opened and
/// its final path is read from the handle (<c>GetFinalPathNameByHandle</c>), which resolves
/// junctions, symbolic links, 8.3 names, and SUBST drives. Missing trailing segments are appended.
/// </summary>
public sealed class WindowsPathResolver : IPathResolver
{
    public bool TryCanonicalize(
        string fullyQualifiedPath,
        [NotNullWhen(true)] out string? canonicalPath,
        [NotNullWhen(false)] out string? error)
    {
        canonicalPath = null;

        string full;
        try
        {
            full = Path.GetFullPath(fullyQualifiedPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = "The path is not valid.";
            return false;
        }

        full = Path.TrimEndingDirectorySeparator(full);

        // Walk up to the deepest ancestor that exists (a dangling link counts as existing so that it
        // is examined rather than skipped).
        var missing = new Stack<string>();
        string? existing = full;
        while (existing is not null && !EntryExists(existing))
        {
            string name = Path.GetFileName(existing);
            if (name.Length == 0)
            {
                existing = null;
                break;
            }

            missing.Push(name);
            existing = Path.GetDirectoryName(existing);
        }

        if (existing is null)
        {
            error = "The drive or volume does not exist.";
            return false;
        }

        if (!TryGetFinalPath(existing, out string? resolved, out error))
        {
            return false;
        }

        foreach (string segment in missing)
        {
            resolved = Path.Join(resolved, segment);
        }

        canonicalPath = resolved;
        error = null;
        return true;
    }

    private static bool EntryExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It exists in some form we cannot inspect; let the handle-based step decide (and fail closed).
            return true;
        }
    }

    private static unsafe bool TryGetFinalPath(
        string path,
        [NotNullWhen(true)] out string? finalPath,
        [NotNullWhen(false)] out string? error)
    {
        finalPath = null;
        string extended = path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;
        if (extended.EndsWith(':'))
        {
            extended += @"\";
        }

        using SafeFileHandle handle = SecurityNativeMethods.CreateFile(
            extended,
            SecurityNativeMethods.FileReadAttributes,
            SecurityNativeMethods.FileShareAll,
            0,
            SecurityNativeMethods.OpenExisting,
            SecurityNativeMethods.FileFlagBackupSemantics,
            0);

        if (handle.IsInvalid)
        {
            error = $"The location could not be resolved (Win32 error {Marshal.GetLastPInvokeError()}).";
            return false;
        }

        uint capacity = 512;
        while (true)
        {
            char[] buffer = new char[capacity];
            uint length;
            fixed (char* p = buffer)
            {
                length = SecurityNativeMethods.GetFinalPathNameByHandle(handle, p, capacity, SecurityNativeMethods.FileNameNormalized);
            }

            if (length == 0)
            {
                error = $"The final path could not be read (Win32 error {Marshal.GetLastPInvokeError()}).";
                return false;
            }

            if (length < capacity)
            {
                finalPath = StripExtendedPrefix(new string(buffer, 0, (int)length));
                error = null;
                return true;
            }

            capacity = length + 1;
        }
    }

    private static string StripExtendedPrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[8..];
        }

        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            path = path[4..];
        }

        // Keep the root as "C:\" but strip trailing separators elsewhere.
        return path.Length > 3 ? Path.TrimEndingDirectorySeparator(path) : path;
    }
}
