using System.IO.Pipes;
using System.Runtime.InteropServices;
using CursorAssistant.Agent;
using CursorAssistant.Core.Agent;

// The agent process. It is started by the broker under a low-integrity, privilege-stripped token
// inside a job object, and its only connection to anything is the broker's pipe.
string? pipeName = null;
int brokerPid = 0;
for (int i = 0; i < args.Length - 1; i++)
{
    switch (args[i])
    {
        case "--pipe":
            pipeName = args[i + 1];
            break;
        case "--broker":
            _ = int.TryParse(args[i + 1], out brokerPid);
            break;
    }
}

if (pipeName is null || brokerPid <= 0)
{
    return 64;
}

using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
try
{
    await pipe.ConnectAsync(10_000);
}
catch (TimeoutException)
{
    return 65;
}

// Refuse to talk to anything except the broker that started us (no pipe squatting).
if (!NativeMethods.GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint serverPid) || serverPid != brokerPid)
{
    return 66;
}

using var channel = new JsonLineChannel(pipe);
var session = new AgentSession(channel, IntegrityLevel.Describe());
try
{
    await session.RunAsync(CancellationToken.None);
}
catch (IOException)
{
    // The broker closed the pipe.
}

return 0;

internal static partial class NativeMethods
{
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetNamedPipeServerProcessId(nint pipe, out uint serverProcessId);
}
