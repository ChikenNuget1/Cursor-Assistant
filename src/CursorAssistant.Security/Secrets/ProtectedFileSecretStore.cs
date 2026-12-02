using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace CursorAssistant.Security.Secrets;

/// <summary>
/// Secrets encrypted with DPAPI for the current Windows user (the same protection Credential Manager
/// uses) and stored as files in the assistant's data folder, which is a self-protected root that the
/// agent's tools can never read. Used when Credential Manager refuses to store anything.
/// </summary>
public sealed unsafe partial class ProtectedFileSecretStore : ISecretStore
{
    private const uint CryptProtectUiForbidden = 0x1;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("CursorAssistant.Secrets.v1");

    private readonly string _directory;

    public ProtectedFileSecretStore(string directory)
    {
        _directory = directory;
    }

    public string? Read(string name)
    {
        string path = PathFor(name);
        if (!File.Exists(path))
        {
            return null;
        }

        byte[] plain = Unprotect(File.ReadAllBytes(path));
        try
        {
            return Encoding.UTF8.GetString(plain);
        }
        finally
        {
            Array.Clear(plain);
        }
    }

    public void Write(string name, string secret)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);
        Directory.CreateDirectory(_directory);
        byte[] plain = Encoding.UTF8.GetBytes(secret);
        try
        {
            string path = PathFor(name);
            string temp = path + ".tmp";
            File.WriteAllBytes(temp, Protect(plain));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            Array.Clear(plain);
        }
    }

    public bool Delete(string name)
    {
        string path = PathFor(name);
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    public bool Exists(string name) => File.Exists(PathFor(name));

    private string PathFor(string name)
    {
        if (name.Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            throw new ArgumentException("Secret names may contain only letters, digits, and dashes.", nameof(name));
        }

        return Path.Combine(_directory, name + ".dpapi");
    }

    private static byte[] Protect(byte[] plain)
    {
        fixed (byte* input = plain)
        fixed (byte* entropy = Entropy)
        {
            var inBlob = new DataBlob { Size = (uint)plain.Length, Data = input };
            var entropyBlob = new DataBlob { Size = (uint)Entropy.Length, Data = entropy };
            if (!CryptProtectData(&inBlob, null, &entropyBlob, 0, 0, CryptProtectUiForbidden, out DataBlob output))
            {
                throw new InvalidOperationException($"Windows could not encrypt the secret (Win32 error {Marshal.GetLastPInvokeError()}).");
            }

            return TakeBlob(output);
        }
    }

    private static byte[] Unprotect(byte[] protectedData)
    {
        fixed (byte* input = protectedData)
        fixed (byte* entropy = Entropy)
        {
            var inBlob = new DataBlob { Size = (uint)protectedData.Length, Data = input };
            var entropyBlob = new DataBlob { Size = (uint)Entropy.Length, Data = entropy };
            if (!CryptUnprotectData(&inBlob, 0, &entropyBlob, 0, 0, CryptProtectUiForbidden, out DataBlob output))
            {
                throw new InvalidOperationException("The stored secret could not be decrypted for this Windows account.", new Win32Exception(Marshal.GetLastPInvokeError()));
            }

            return TakeBlob(output);
        }
    }

    private static byte[] TakeBlob(DataBlob blob)
    {
        try
        {
            return new ReadOnlySpan<byte>(blob.Data, (int)blob.Size).ToArray();
        }
        finally
        {
            new Span<byte>(blob.Data, (int)blob.Size).Clear();
            LocalFree((nint)blob.Data);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public uint Size;
        public byte* Data;
    }

    [LibraryImport("crypt32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(DataBlob* dataIn, string? description, DataBlob* entropy, nint reserved, nint prompt, uint flags, out DataBlob dataOut);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(DataBlob* dataIn, nint description, DataBlob* entropy, nint reserved, nint prompt, uint flags, out DataBlob dataOut);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}

/// <summary>
/// Prefers Windows Credential Manager and falls back to <see cref="ProtectedFileSecretStore"/> when it
/// refuses writes (for example when other software has filled it). Reads check the fallback first,
/// because a fallback copy is only ever written when the primary write failed, so it is the newest.
/// </summary>
public sealed class FallbackSecretStore : ISecretStore
{
    private readonly ISecretStore _primary;
    private readonly ISecretStore _fallback;

    public FallbackSecretStore(ISecretStore primary, ISecretStore fallback)
    {
        _primary = primary;
        _fallback = fallback;
    }

    /// <summary>True if the most recent write had to use the fallback store.</summary>
    public bool LastWriteUsedFallback { get; private set; }

    public string? Read(string name)
    {
        string? value = SafeRead(_fallback, name);
        return value ?? SafeRead(_primary, name);
    }

    public void Write(string name, string secret)
    {
        try
        {
            _primary.Write(name, secret);
            LastWriteUsedFallback = false;
            _fallback.Delete(name);
        }
        catch (InvalidOperationException)
        {
            _fallback.Write(name, secret);
            LastWriteUsedFallback = true;
            SafeDelete(_primary, name);
        }
    }

    public bool Delete(string name)
    {
        bool removed = SafeDelete(_fallback, name);
        return SafeDelete(_primary, name) || removed;
    }

    public bool Exists(string name) => Read(name) is not null;

    private static string? SafeRead(ISecretStore store, string name)
    {
        try
        {
            return store.Read(name);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static bool SafeDelete(ISecretStore store, string name)
    {
        try
        {
            return store.Delete(name);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
