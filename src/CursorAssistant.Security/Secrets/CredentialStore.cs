using System.Runtime.InteropServices;
using System.Text;

namespace CursorAssistant.Security.Secrets;

/// <summary>Stores secrets such as API keys outside ordinary files and logs.</summary>
public interface ISecretStore
{
    string? Read(string name);

    void Write(string name, string secret);

    bool Delete(string name);

    bool Exists(string name);
}

public static class SecretNames
{
    public const string DeepSeekApiKey = "deepseek-api-key";
    public const string AnthropicApiKey = "anthropic-api-key";
    public const string TavilyApiKey = "tavily-api-key";
}

/// <summary>
/// Windows Credential Manager (DPAPI-protected, per user). Keys are written only from the trusted
/// settings window and read only by the broker's model gateway; the agent process never sees them.
/// </summary>
public sealed unsafe partial class WindowsCredentialStore : ISecretStore
{
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    private readonly string _prefix;

    public WindowsCredentialStore(string prefix = "CursorAssistant")
    {
        _prefix = prefix;
    }

    public string? Read(string name)
    {
        if (!CredRead(Target(name), CredTypeGeneric, 0, out nint pointer))
        {
            int error = Marshal.GetLastPInvokeError();
            return error == ErrorNotFound ? null : throw new InvalidOperationException($"Credential Manager read failed (Win32 error {error}).");
        }

        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            if (credential.CredentialBlobSize == 0 || credential.CredentialBlob == 0)
            {
                return null;
            }

            return Encoding.Unicode.GetString((byte*)credential.CredentialBlob, (int)credential.CredentialBlobSize);
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public void Write(string name, string secret)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);
        byte[] blob = Encoding.Unicode.GetBytes(secret);
        nint target = Marshal.StringToCoTaskMemUni(Target(name));
        nint user = Marshal.StringToCoTaskMemUni(Environment.UserName);
        try
        {
            fixed (byte* blobPointer = blob)
            {
                var credential = new Credential
                {
                    Type = CredTypeGeneric,
                    TargetName = target,
                    UserName = user,
                    CredentialBlobSize = (uint)blob.Length,
                    CredentialBlob = (nint)blobPointer,
                    Persist = CredPersistLocalMachine,
                };

                if (!CredWrite(ref credential, 0))
                {
                    throw new InvalidOperationException($"Credential Manager write failed (Win32 error {Marshal.GetLastPInvokeError()}).");
                }
            }
        }
        finally
        {
            Array.Clear(blob);
            Marshal.FreeCoTaskMem(target);
            Marshal.FreeCoTaskMem(user);
        }
    }

    public bool Delete(string name) => CredDelete(Target(name), CredTypeGeneric, 0);

    public bool Exists(string name)
    {
        try
        {
            return Read(name) is not null;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private string Target(string name) => $"{_prefix}:{name}";

    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public nint TargetName;
        public nint Comment;
        public uint LastWrittenLow;
        public uint LastWrittenHigh;
        public uint CredentialBlobSize;
        public nint CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public nint Attributes;
        public nint TargetAlias;
        public nint UserName;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredRead(string target, uint type, uint flags, out nint credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWrite(ref Credential credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDelete(string target, uint type, uint flags);

    [LibraryImport("advapi32.dll")]
    private static partial void CredFree(nint buffer);
}
