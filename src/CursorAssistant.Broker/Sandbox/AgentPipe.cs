using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace CursorAssistant.Broker.Sandbox;

/// <summary>
/// The broker end of the agent pipe: a single-instance, local-only pipe with an unguessable name,
/// usable only by the current user and SYSTEM, and labelled Low integrity so the sandboxed agent may
/// connect. After the connection the broker checks that the client is the exact process it launched.
/// </summary>
public static unsafe partial class AgentPipe
{
    private const uint PipeAccessDuplex = 0x3;
    private const uint FileFlagFirstPipeInstance = 0x00080000;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint PipeRejectRemoteClients = 0x8;
    private const uint SddlRevision1 = 1;

    public static NamedPipeServerStream CreateServer(string name)
    {
        string user = WindowsIdentity.GetCurrent().User?.Value
            ?? throw new InvalidOperationException("The current user's SID is unavailable.");

        // Built with the Win32 SDDL parser: .NET's PipeSecurity does not carry the mandatory label.
        string sddl = $"D:P(A;;GA;;;{user})(A;;GA;;;SY)S:(ML;;NW;;;LW)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, SddlRevision1, out nint descriptor, out _))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not build the agent pipe's security descriptor.");
        }

        try
        {
            var attributes = new SecurityAttributes
            {
                Length = (uint)sizeof(SecurityAttributes),
                SecurityDescriptor = descriptor,
                InheritHandle = 0,
            };

            SafePipeHandle handle = CreateNamedPipe(
                $@"\\.\pipe\{name}",
                PipeAccessDuplex | FileFlagOverlapped | FileFlagFirstPipeInstance,
                PipeRejectRemoteClients,
                1,
                64 * 1024,
                64 * 1024,
                0,
                ref attributes);

            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError();
                handle.Dispose();
                throw new Win32Exception(error, "Could not create the agent pipe.");
            }

            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    public static bool ClientIs(NamedPipeServerStream pipe, int processId) =>
        GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint client) && client == processId;

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public uint Length;
        public nint SecurityDescriptor;
        public int InheritHandle;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint revision, out nint descriptor, out uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateNamedPipeW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafePipeHandle CreateNamedPipe(
        string name, uint openMode, uint pipeMode, uint maxInstances, uint outBuffer, uint inBuffer, uint defaultTimeout, ref SecurityAttributes attributes);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(nint pipe, out uint clientProcessId);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}
