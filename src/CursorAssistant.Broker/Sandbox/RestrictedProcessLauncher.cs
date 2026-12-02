using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CursorAssistant.Broker.Sandbox;

public interface IAgentProcess : IDisposable
{
    int ProcessId { get; }

    bool HasExited { get; }

    void Kill();
}

public interface IAgentLauncher
{
    IAgentProcess Launch(string executablePath, string arguments);
}

/// <summary>
/// Starts the agent with the least authority Windows can give a process running as the user:
/// <list type="bullet">
/// <item>every privilege removed (<c>DISABLE_MAX_PRIVILEGE</c>);</item>
/// <item>Low mandatory integrity, so it cannot write to the user's files or registry, send input to
/// the user's windows, or open the user's processes;</item>
/// <item>inside a job object that allows exactly one process (no children), caps memory, blocks the
/// clipboard, global atoms, and window handles outside the job, and kills the agent if the broker
/// goes away.</item>
/// </list>
/// </summary>
public sealed unsafe partial class RestrictedProcessLauncher : IAgentLauncher
{
    private const uint TokenDuplicate = 0x0002;
    private const uint TokenQuery = 0x0008;
    private const uint TokenAssignPrimary = 0x0001;
    private const uint TokenAdjustDefault = 0x0080;
    private const uint DisableMaxPrivilege = 0x1;
    private const int TokenIntegrityLevel = 25;
    private const uint SeGroupIntegrity = 0x20;
    private const string LowIntegritySid = "S-1-16-4096";

    private const uint CreateSuspended = 0x4;
    private const uint CreateNoWindow = 0x08000000;

    private const int JobObjectBasicUiRestrictions = 4;
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobLimitActiveProcess = 0x8;
    private const uint JobLimitJobMemory = 0x200;
    private const uint JobLimitKillOnJobClose = 0x2000;
    private const uint UiLimitAll = 0xFF;

    private const ulong JobMemoryLimitBytes = 1UL * 1024 * 1024 * 1024;

    public IAgentProcess Launch(string executablePath, string arguments)
    {
        if (!File.Exists(executablePath))
        {
            throw new FileNotFoundException("The agent executable is missing.", executablePath);
        }

        nint processToken = 0;
        nint restricted = 0;
        nint lowSid = 0;
        nint job = 0;
        try
        {
            Check(OpenProcessToken(GetCurrentProcess(), TokenDuplicate | TokenQuery | TokenAssignPrimary | TokenAdjustDefault, out processToken), "OpenProcessToken");
            Check(CreateRestrictedToken(processToken, DisableMaxPrivilege, 0, 0, 0, 0, 0, 0, out restricted), "CreateRestrictedToken");
            Check(ConvertStringSidToSid(LowIntegritySid, out lowSid), "ConvertStringSidToSid");

            var label = new TokenMandatoryLabel { Sid = lowSid, Attributes = SeGroupIntegrity };
            Check(SetTokenInformation(restricted, TokenIntegrityLevel, &label, (uint)sizeof(TokenMandatoryLabel) + GetLengthSid(lowSid)), "SetTokenInformation");

            job = CreateJob();

            string commandLine = $"\"{executablePath}\" {arguments}";
            char[] commandBuffer = new char[commandLine.Length + 1];
            commandLine.CopyTo(commandBuffer);
            var startup = new StartupInfo { Cb = (uint)sizeof(StartupInfo) };
            ProcessInformation info;
            fixed (char* command = commandBuffer)
            {
                Check(
                    CreateProcessAsUser(restricted, executablePath, command, 0, 0, false, CreateSuspended | CreateNoWindow, 0, Path.GetDirectoryName(executablePath), ref startup, out info),
                    "CreateProcessAsUser");
            }

            if (!AssignProcessToJobObject(job, info.Process))
            {
                int error = Marshal.GetLastPInvokeError();
                TerminateProcess(info.Process, 1);
                CloseHandle(info.Thread);
                CloseHandle(info.Process);
                throw new Win32Exception(error, "AssignProcessToJobObject failed.");
            }

            ResumeThread(info.Thread);
            CloseHandle(info.Thread);

            var process = new AgentProcess(info.Process, (int)info.ProcessId, job);
            job = 0; // Owned by the AgentProcess now.
            return process;
        }
        finally
        {
            if (job != 0)
            {
                CloseHandle(job);
            }

            if (lowSid != 0)
            {
                LocalFree(lowSid);
            }

            if (restricted != 0)
            {
                CloseHandle(restricted);
            }

            if (processToken != 0)
            {
                CloseHandle(processToken);
            }
        }
    }

    private static nint CreateJob()
    {
        nint job = CreateJobObject(0, null);
        Check(job != 0, "CreateJobObject");

        var limits = new ExtendedLimitInformation
        {
            Basic = new BasicLimitInformation
            {
                LimitFlags = JobLimitKillOnJobClose | JobLimitActiveProcess | JobLimitJobMemory,
                ActiveProcessLimit = 1,
            },
            JobMemoryLimit = (nuint)JobMemoryLimitBytes,
        };
        Check(SetInformationJobObject(job, JobObjectExtendedLimitInformation, &limits, (uint)sizeof(ExtendedLimitInformation)), "SetInformationJobObject(limits)");

        uint ui = UiLimitAll;
        Check(SetInformationJobObject(job, JobObjectBasicUiRestrictions, &ui, sizeof(uint)), "SetInformationJobObject(ui)");
        return job;
    }

    private static void Check(bool ok, string what)
    {
        if (!ok)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"{what} failed.");
        }
    }

    private sealed class AgentProcess : IAgentProcess
    {
        private readonly nint _process;
        private nint _job;

        public AgentProcess(nint process, int processId, nint job)
        {
            _process = process;
            _job = job;
            ProcessId = processId;
        }

        public int ProcessId { get; }

        public bool HasExited => WaitForSingleObject(_process, 0) == 0;

        public void Kill()
        {
            if (_job != 0)
            {
                TerminateJobObject(_job, 1);
            }
        }

        public void Dispose()
        {
            Kill();
            if (_job != 0)
            {
                CloseHandle(_job);
                _job = 0;
            }

            CloseHandle(_process);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenMandatoryLabel
    {
        public nint Sid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public uint Cb;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public uint X;
        public uint Y;
        public uint XSize;
        public uint YSize;
        public uint XCountChars;
        public uint YCountChars;
        public uint FillAttribute;
        public uint Flags;
        public ushort ShowWindow;
        public ushort Reserved2Count;
        public nint Reserved2;
        public nint StdInput;
        public nint StdOutput;
        public nint StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public uint ProcessId;
        public uint ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public BasicLimitInformation Basic;
        public IoCounters Io;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateRestrictedToken(
        nint existing, uint flags, uint disableSidCount, nint sidsToDisable, uint deletePrivilegeCount,
        nint privilegesToDelete, uint restrictedSidCount, nint sidsToRestrict, out nint newToken);

    [LibraryImport("advapi32.dll", EntryPoint = "ConvertStringSidToSidW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertStringSidToSid(string sid, out nint result);

    [LibraryImport("advapi32.dll")]
    private static partial uint GetLengthSid(nint sid);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetTokenInformation(nint token, int infoClass, void* info, uint length);

    [LibraryImport("advapi32.dll", EntryPoint = "CreateProcessAsUserW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessAsUser(
        nint token, string applicationName, char* commandLine, nint processAttributes, nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint creationFlags, nint environment, string? currentDirectory,
        ref StartupInfo startupInfo, out ProcessInformation processInformation);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateJobObject(nint attributes, string? name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(nint job, int infoClass, void* info, uint length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(nint job, nint process);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateJobObject(nint job, uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(nint process, uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint ResumeThread(nint thread);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}
