using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace RobloxVpn.Core;

/// <summary>
/// Enables, disables, creates and repairs the isolated local account. A disabled account
/// cannot be used while protection is off; the guard enables it only during an Active session.
/// </summary>
public static class EnvironmentAccount
{
    private const uint UF_ACCOUNTDISABLE = 0x0002;
    private const uint UF_SCRIPT = 0x0001;
    private const uint UF_PASSWD_CANT_CHANGE = 0x0040;
    private const uint UF_DONT_EXPIRE_PASSWD = 0x10000;
    private const uint USER_PRIV_USER = 1;
    private const int MAX_PREFERRED_LENGTH = -1;
    private const uint NERR_UserExists = 2224;

    public static async Task<(bool Ok, string Message)> SetEnabledAsync(AppSettings settings, bool enabled,
        CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "net.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("user");
        psi.ArgumentList.Add(settings.EnvironmentUser);
        psi.ArgumentList.Add("/active:" + (enabled ? "yes" : "no"));

        try
        {
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start net.exe.");
            var stdout = p.StandardOutput.ReadToEndAsync(ct);
            var stderr = p.StandardError.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            string output = ((await stdout.ConfigureAwait(false)) + (await stderr.ConfigureAwait(false))).Trim();
            if (p.ExitCode != 0)
                return (false, $"net user /active failed ({p.ExitCode}): {output}");
            return (true, enabled ? "Environment account enabled." : "Environment account disabled.");
        }
        catch (Exception ex)
        {
            return (false, "Could not update environment account state: " + ex.Message);
        }
    }

    /// <summary>Reads the account's current enabled state without changing anything.</summary>
    public static async Task<bool> IsEnabledAsync(AppSettings settings, CancellationToken ct = default)
    {
        await Task.CompletedTask;
        // NetUserGetInfo is synchronous and fast; it avoids locale-dependent parsing of net.exe output.
        int status = NetUserGetInfo(null, settings.EnvironmentUser, 1, out IntPtr buffer);
        if (status != 0 || buffer == IntPtr.Zero) return false;
        try
        {
            var info = Marshal.PtrToStructure<USER_INFO_1>(buffer);
            return (info.flags & UF_ACCOUNTDISABLE) == 0;
        }
        finally
        {
            NetApiBufferFree(buffer);
        }
    }

    /// <summary>Returns true when the local user exists.</summary>
    public static bool Exists(string userName)
    {
        int status = NetUserGetInfo(null, userName, 1, out IntPtr buffer);
        if (status == 0 && buffer != IntPtr.Zero) NetApiBufferFree(buffer);
        return status == 0;
    }

    /// <summary>Resolves the SID of a local account, or null when it does not exist.</summary>
    public static string? TryGetSid(string userName)
    {
        try
        {
            var sid = (SecurityIdentifier)new NTAccount(userName).Translate(typeof(SecurityIdentifier));
            return sid.Value;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Creates the local environment account when it does not exist. The account is a standard
    /// member of the built-in Users group, has password-change disabled, and is immediately
    /// disabled after creation (it is enabled only while a protected session is Active).
    /// </summary>
    public static (bool Ok, string Message) EnsureCreated(string userName, string password)
    {
        if (Exists(userName))
            return (true, $"Local account '{userName}' already exists.");

        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
            return (false, "The environment password must be at least 8 characters.");

        var info = new USER_INFO_1
        {
            name = userName,
            password = password,
            passwordAge = 0,
            privilege = USER_PRIV_USER,
            homeDir = null,
            comment = "Isolated Roblox environment (managed by Roblox VPN)",
            flags = UF_SCRIPT | UF_DONT_EXPIRE_PASSWD | UF_PASSWD_CANT_CHANGE,
            scriptPath = null,
            reserved = 0
        };

        int status = NetUserAdd(null, 1, ref info, out _);
        if (status != 0 && status != NERR_UserExists)
            return (false, $"Could not create local account '{userName}' (error {status}: {new Win32Exception(status).Message}).");

        var group = EnsureInUsersGroup(userName);
        // Keep the account disabled while idle, even before the guard starts.
        var disable = RunNetAsync(new[] { "user", userName, "/active:no" }).GetAwaiter().GetResult();
        if (!group.Ok) return group;
        if (disable.ExitCode != 0)
            return (false, $"The account '{userName}' was created but could not be disabled: {disable.Output}");
        return (true, $"Local account '{userName}' created and disabled.");
    }

    /// <summary>Sets a new password for the local account.</summary>
    public static (bool Ok, string Message) SetPassword(string userName, string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
            return (false, "The password must be at least 8 characters.");
        var info = new USER_INFO_1003 { password = password };
        int status = NetUserSetInfo(null, userName, 1003, ref info, out _);
        return status == 0
            ? (true, "Environment account password updated.")
            : (false, $"Could not set the environment password (error {status}: {new Win32Exception(status).Message}).");
    }

    /// <summary>Adds the account to the built-in local Users group (needed for sign-in).</summary>
    public static (bool Ok, string Message) EnsureInUsersGroup(string userName)
    {
        try
        {
            string group = ResolveUsersGroupName();
            string member = Environment.MachineName + "\\" + userName;
            if (IsMemberOfGroup(group, member)) return (true, $"'{userName}' is already in the Users group.");

            var info = new LOCALGROUP_MEMBERS_INFO_3 { domainandname = member };
            int status = NetLocalGroupAddMembers(null, group, 3, ref info, 1);
            if (status != 0 && status != 1378 && status != 2236)
                return (false, $"Could not add '{userName}' to the local Users group (error {status}: {new Win32Exception(status).Message}).");
            return (true, $"'{userName}' added to the local Users group.");
        }
        catch (Exception ex)
        {
            return (false, "Could not add the environment account to the Users group: " + ex.Message);
        }
    }

    /// <summary>
    /// Ensures the account's Windows profile directory/hive exists. CreateProfile expects the
    /// bare user NAME as its second argument (it derives the profile directory itself); passing
    /// the profile path there fails with HRESULT 0x8007007B (ERROR_INVALID_NAME), which broke
    /// automatic setup on machines that did not already have the environment profile.
    /// </summary>
    public static (bool Ok, string Message) EnsureProfile(string userName, string sid, string profilePath)
    {
        try
        {
            if (Directory.Exists(profilePath) && File.Exists(Path.Combine(profilePath, "NTUSER.DAT")))
                return (true, "Environment profile already exists.");

            if (string.IsNullOrWhiteSpace(userName))
                return (false, "The environment user name is missing.");
            if (string.IsNullOrWhiteSpace(sid))
                return (false, "The environment account SID is missing.");

            Directory.CreateDirectory(Path.GetDirectoryName(profilePath) ?? @"C:\Users");
            var buffer = new StringBuilder(260);
            int hr = CreateProfile(sid, userName, buffer, (uint)buffer.Capacity);
            // 0x800700B7 = ERROR_ALREADY_EXISTS (profile already registered)
            if (hr != 0 && unchecked((uint)hr) != 0x800700B7)
            {
                string detail;
                try { detail = new Win32Exception(unchecked((int)hr)).Message; }
                catch { detail = "unknown error"; }
                return (false, $"Could not create the environment profile for '{userName}' " +
                               $"(HRESULT 0x{hr:X8}: {detail}).");
            }

            string actualPath = buffer.Length > 0 ? buffer.ToString() : profilePath;
            if (!Directory.Exists(actualPath) || !File.Exists(Path.Combine(actualPath, "NTUSER.DAT")))
                return (false, "The environment profile could not be created: " + actualPath);
            if (!string.Equals(Path.GetFullPath(actualPath).TrimEnd('\\'),
                    Path.GetFullPath(profilePath).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return (false, $"The environment profile was created at '{actualPath}', which does not match the configured path '{profilePath}'.");
            return (true, "Environment profile created.");
        }
        catch (Exception ex)
        {
            return (false, "Could not create the environment profile: " + ex.Message);
        }
    }

    private static string ResolveUsersGroupName()
    {
        try
        {
            var sid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            string name = sid.Translate(typeof(NTAccount)).Value;
            int slash = name.LastIndexOf('\\');
            return slash >= 0 ? name[(slash + 1)..] : name;
        }
        catch
        {
            return "Users";
        }
    }

    private static bool IsMemberOfGroup(string groupName, string member)
    {
        int status = NetLocalGroupGetMembers(null, groupName, 3, out IntPtr buffer, MAX_PREFERRED_LENGTH,
            out int entriesRead, out _, out _);
        if (status != 0 || buffer == IntPtr.Zero) return false;
        try
        {
            int stride = IntPtr.Size;
            for (int i = 0; i < entriesRead; i++)
            {
                IntPtr stringPtr = Marshal.ReadIntPtr(buffer, i * stride);
                string? value = stringPtr == IntPtr.Zero ? null : Marshal.PtrToStringUni(stringPtr);
                if (string.IsNullOrEmpty(value)) continue;
                if (value.Equals(member, StringComparison.OrdinalIgnoreCase) ||
                    value.EndsWith("\\" + member, StringComparison.OrdinalIgnoreCase) ||
                    value.EndsWith("\\" + member.Split('\\').Last(), StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
        finally
        {
            NetApiBufferFree(buffer);
        }
    }

    private static async Task<(int ExitCode, string Output)> RunNetAsync(string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "net.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var arg in args) psi.ArgumentList.Add(arg);
            using var p = Process.Start(psi);
            if (p == null) return (1, "Could not start net.exe.");
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync().ConfigureAwait(false);
            return (p.ExitCode, ((await stdout.ConfigureAwait(false)) + (await stderr.ConfigureAwait(false))).Trim());
        }
        catch (Exception ex)
        {
            return (1, ex.Message);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct USER_INFO_1
    {
        public string name;
        public string password;
        public uint passwordAge;
        public uint privilege;
        public string? homeDir;
        public string? comment;
        public uint flags;
        public string? scriptPath;
        public uint reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct USER_INFO_1003
    {
        public string password;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LOCALGROUP_MEMBERS_INFO_3
    {
        public string domainandname;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetUserGetInfo(string? servername, string username, int level, out IntPtr buffer);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetUserAdd(string? servername, int level, ref USER_INFO_1 buffer, out uint parmErr);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetUserSetInfo(string? servername, string username, int level,
        ref USER_INFO_1003 buffer, out uint parmErr);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetLocalGroupAddMembers(string? servername, string groupname, int level,
        ref LOCALGROUP_MEMBERS_INFO_3 buffer, int totalentries);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetLocalGroupGetMembers(string? servername, string groupname, int level,
        out IntPtr buffer, int prefmaxlen, out int entriesRead, out int totalEntries, out IntPtr resumeHandle);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetApiBufferFree(IntPtr buffer);

    [DllImport("userenv.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int CreateProfile(string pszUserSid, string pszUserName, StringBuilder pszProfilePath,
        uint cchProfilePath);
}
