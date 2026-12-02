using System.Runtime.InteropServices;

namespace CursorAssistant.Agent;

/// <summary>Reports this process's mandatory integrity level, so the broker can confirm the sandbox took effect.</summary>
internal static unsafe partial class IntegrityLevel
{
    private const uint TokenQuery = 0x0008;
    private const int TokenIntegrityLevelClass = 25;

    public static string Describe()
    {
        nint token = 0;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out token))
            {
                return "unknown";
            }

            GetTokenInformation(token, TokenIntegrityLevelClass, null, 0, out uint needed);
            byte[] buffer = new byte[needed];
            fixed (byte* p = buffer)
            {
                if (!GetTokenInformation(token, TokenIntegrityLevelClass, p, needed, out _))
                {
                    return "unknown";
                }

                nint sid = *(nint*)p;
                byte subAuthorityCount = *GetSidSubAuthorityCount(sid);
                uint rid = *GetSidSubAuthority(sid, (uint)(subAuthorityCount - 1));
                return rid switch
                {
                    < 0x1000 => "Untrusted",
                    < 0x2000 => "Low",
                    < 0x3000 => "Medium",
                    < 0x4000 => "High",
                    _ => "System",
                };
            }
        }
        finally
        {
            if (token != 0)
            {
                CloseHandle(token);
            }
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(nint token, int infoClass, void* info, uint length, out uint returnLength);

    [LibraryImport("advapi32.dll")]
    private static partial byte* GetSidSubAuthorityCount(nint sid);

    [LibraryImport("advapi32.dll")]
    private static partial uint* GetSidSubAuthority(nint sid, uint index);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
