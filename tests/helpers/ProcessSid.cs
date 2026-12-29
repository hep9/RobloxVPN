using System;
using System.Runtime.InteropServices;

/// <summary>
/// Fast process-owner SID lookup used by the elevated verification scripts. Calling
/// Win32_Process.GetOwnerSid through WMI for every process is very slow (tens of seconds per
/// sweep); this reads the token user SID directly with OpenProcessToken/GetTokenInformation.
/// </summary>
public static class RvpnProcessSid
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TOKEN_QUERY = 0x0008;
    private const int TokenUser = 1;

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr TokenHandle, int TokenInformationClass,
        IntPtr TokenInformation, int TokenInformationLength, out int ReturnLength);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool ConvertSidToStringSidW(IntPtr Sid, out IntPtr StringSid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint ProcessAccess, bool bInheritHandle, int ProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    /// <summary>Returns the process owner's SID string, or null when it cannot be read.</summary>
    public static string GetProcessSid(int pid)
    {
        IntPtr hProcess = IntPtr.Zero;
        IntPtr hToken = IntPtr.Zero;
        IntPtr pTokenUser = IntPtr.Zero;
        IntPtr pStringSid = IntPtr.Zero;
        try
        {
            hProcess = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProcess == IntPtr.Zero) return null;
            if (!OpenProcessToken(hProcess, TOKEN_QUERY, out hToken)) return null;
            int size;
            GetTokenInformation(hToken, TokenUser, IntPtr.Zero, 0, out size);
            if (size <= 0) return null;
            pTokenUser = Marshal.AllocHGlobal(size);
            if (!GetTokenInformation(hToken, TokenUser, pTokenUser, size, out size)) return null;
            // TOKEN_USER starts with SID_AND_ATTRIBUTES { PSID Sid; DWORD Attributes; }.
            IntPtr pSid = Marshal.ReadIntPtr(pTokenUser);
            if (pSid == IntPtr.Zero) return null;
            if (!ConvertSidToStringSidW(pSid, out pStringSid)) return null;
            return Marshal.PtrToStringUni(pStringSid);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (pStringSid != IntPtr.Zero) LocalFree(pStringSid);
            if (pTokenUser != IntPtr.Zero) Marshal.FreeHGlobal(pTokenUser);
            if (hToken != IntPtr.Zero) CloseHandle(hToken);
            if (hProcess != IntPtr.Zero) CloseHandle(hProcess);
        }
    }
}
