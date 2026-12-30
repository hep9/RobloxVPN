using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace RobloxVpn.Core;

internal static class NativeMethods
{
    public const int LOGON32_LOGON_INTERACTIVE = 2;
    public const int LOGON32_PROVIDER_DEFAULT = 0;
    public const uint LOGON_WITH_PROFILE = 0x00000001;
    public const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    public const uint CREATE_NO_WINDOW = 0x08000000;
    public const uint WAIT_OBJECT_0 = 0x00000000;
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    public const uint TOKEN_QUERY = 0x0008;
    public const int ProcessCommandLineInformation = 60;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct STARTUPINFO
    {
        public int cb;
        public IntPtr lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool LogonUser(
        string lpszUsername, string? lpszDomain, string lpszPassword,
        int dwLogonType, int dwLogonProvider, out IntPtr phToken);

    [DllImport("userenv.dll", SetLastError = true)]
    public static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, bool bInherit);

    [DllImport("userenv.dll", SetLastError = true)]
    public static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool CreateProcessWithTokenW(
        IntPtr hToken, uint dwLogonFlags, string? lpApplicationName,
        StringBuilder lpCommandLine, uint dwCreationFlags, IntPtr lpEnvironment,
        string? lpCurrentDirectory, ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool CreateProcessWithLogonW(
        string lpUsername, string? lpDomain, string lpPassword, uint dwLogonFlags,
        string? lpApplicationName, StringBuilder lpCommandLine, uint dwCreationFlags,
        IntPtr lpEnvironment, string? lpCurrentDirectory, ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("ntdll.dll")]
    public static extern int NtQueryInformationProcess(IntPtr processHandle, int processInformationClass,
        IntPtr processInformation, int processInformationLength, out int returnLength);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    /// <summary>
    /// True when the process owns any visible top-level window of a usable size, including
    /// owned popup/splash windows. Roblox's loading splash is typically an owned window, so
    /// Process.MainWindowHandle can stay zero while the user is already looking at it.
    /// </summary>
    public static bool HasVisibleTopLevelWindow(int processId, int minWidth, int minHeight)
    {
        if (processId <= 0) return false;
        bool found = false;
        EnumWindowsProc callback = (hWnd, _) =>
        {
            try
            {
                GetWindowThreadProcessId(hWnd, out uint pid);
                if (pid != (uint)processId) return true;
                if (!IsWindowVisible(hWnd)) return true;
                if (!GetWindowRect(hWnd, out RECT rect)) return true;
                int width = rect.Right - rect.Left;
                int height = rect.Bottom - rect.Top;
                if (width >= minWidth && height >= minHeight)
                {
                    found = true;
                    return false;
                }
                return true;
            }
            catch
            {
                return true;
            }
        };
        try { EnumWindows(callback, IntPtr.Zero); } catch { }
        GC.KeepAlive(callback);
        return found;
    }
}

public sealed record LaunchResult(int ProcessId, bool Exited, int ExitCode);

public sealed class EnvironmentLaunchException : Exception
{
    public EnvironmentLaunchException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Launches a program as the isolated environment account, with that account's
/// profile, environment block, and standard-user token, on the current interactive desktop.
/// </summary>
public static class EnvProcessLauncher
{
    public static LaunchResult Launch(
        AppSettings settings,
        string password,
        string executablePath,
        string arguments = "",
        bool hidden = false,
        bool wait = false,
        int timeoutMs = 60000)
    {
        if (!File.Exists(executablePath))
            throw new EnvironmentLaunchException($"Executable not found: {executablePath}");

        IntPtr envBlock = IntPtr.Zero;
        NativeMethods.PROCESS_INFORMATION pi = default;

        try
        {
            envBlock = BuildCleanEnvironmentBlock(settings);
            var commandLine = new StringBuilder();
            commandLine.Append('"').Append(executablePath).Append('"');
            if (!string.IsNullOrWhiteSpace(arguments))
            {
                commandLine.Append(' ').Append(arguments);
            }

            // Leave lpDesktop NULL: CreateProcessWithLogonW then uses the caller's
            // interactive desktop (the same behavior as PowerShell Start-Process -Credential).
            // Specifying "winsta0\\default" explicitly here resulted in 0xc0000142 for GUI
            // programs started under the separate account.
            var si = new NativeMethods.STARTUPINFO
            {
                cb = Marshal.SizeOf<NativeMethods.STARTUPINFO>()
            };
            uint flags = NativeMethods.CREATE_UNICODE_ENVIRONMENT |
                         (hidden ? NativeMethods.CREATE_NO_WINDOW : 0u);

            // CreateProcessWithLogonW goes through the Secondary Logon service. Besides
            // loading the target profile correctly, processes launched this way are not
            // tied to the caller's job object (important for long-lived GUI apps).
            bool created = NativeMethods.CreateProcessWithLogonW(
                settings.EnvironmentUser,
                ".",
                password,
                NativeMethods.LOGON_WITH_PROFILE,
                null,
                commandLine,
                flags,
                envBlock,
                settings.EnvironmentProfile,
                ref si,
                out pi);

            if (!created)
            {
                int error = Marshal.GetLastWin32Error();
                throw new EnvironmentLaunchException(
                    $"CreateProcessWithLogonW failed for {Path.GetFileName(executablePath)}: " +
                    $"{new Win32Exception(error).Message} ({error})");
            }

            int pid = pi.dwProcessId;
            bool exited = false;
            int exitCode = 0;

            if (wait)
            {
                uint waitResult = NativeMethods.WaitForSingleObject(pi.hProcess, (uint)Math.Max(0, timeoutMs));
                if (waitResult == NativeMethods.WAIT_OBJECT_0)
                {
                    NativeMethods.GetExitCodeProcess(pi.hProcess, out uint code);
                    exited = true;
                    exitCode = unchecked((int)code);
                }
            }

            return new LaunchResult(pid, exited, exitCode);
        }
        finally
        {
            if (pi.hThread != IntPtr.Zero) NativeMethods.CloseHandle(pi.hThread);
            if (pi.hProcess != IntPtr.Zero) NativeMethods.CloseHandle(pi.hProcess);
            if (envBlock != IntPtr.Zero) Marshal.FreeHGlobal(envBlock);
        }
    }

    /// <summary>
    /// Builds a deliberately small environment block for the isolated account. Using the
    /// administrator's full environment would leak host paths and any DSH/agent variables
    /// into Roblox and the browser, and a partially loaded token environment can confuse
    /// Chromium/WebView2 initialization.
    /// </summary>
    private static IntPtr BuildCleanEnvironmentBlock(AppSettings settings)
    {
        string profile = settings.EnvironmentProfile;
        string appData = Path.Combine(profile, "AppData", "Roaming");
        string localAppData = Path.Combine(profile, "AppData", "Local");
        string temp = Path.Combine(localAppData, "Temp");
        Directory.CreateDirectory(temp);
        string systemRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        string systemDrive = Path.GetPathRoot(systemRoot)?.TrimEnd('\\') ?? "C:";
        string host = Environment.MachineName;

        string path = string.Join(";", new[]
        {
            Path.Combine(systemRoot, "System32"),
            systemRoot,
            Path.Combine(systemRoot, "System32", "Wbem"),
            Path.Combine(systemRoot, "System32", "WindowsPowerShell", "v1.0"),
            Path.Combine(systemRoot, "System32", "OpenSSH"),
            Path.Combine(localAppData, "Microsoft", "WindowsApps")
        });

        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ALLUSERSPROFILE"] = Environment.GetEnvironmentVariable("ALLUSERSPROFILE") ?? @"C:\ProgramData",
            ["APPDATA"] = appData,
            ["CommonProgramFiles"] = Environment.GetEnvironmentVariable("CommonProgramFiles") ?? @"C:\Program Files\Common Files",
            ["CommonProgramFiles(x86)"] = Environment.GetEnvironmentVariable("CommonProgramFiles(x86)") ?? @"C:\Program Files (x86)\Common Files",
            ["CommonProgramW6432"] = Environment.GetEnvironmentVariable("CommonProgramW6432") ?? @"C:\Program Files\Common Files",
            ["ComSpec"] = Path.Combine(systemRoot, "System32", "cmd.exe"),
            ["HOMEDRIVE"] = systemDrive,
            ["HOMEPATH"] = profile.Length > 2 ? profile[2..] : "\\",
            ["HOME"] = profile,
            ["LOCALAPPDATA"] = localAppData,
            ["LOGONSERVER"] = Environment.GetEnvironmentVariable("LOGONSERVER") ?? "\\\\" + host,
            ["NUMBER_OF_PROCESSORS"] = Environment.ProcessorCount.ToString(),
            ["OS"] = "Windows_NT",
            ["PATHEXT"] = ".COM;.EXE;.BAT;.CMD;.VBS;.VBE;.JS;.JSE;.WSF;.WSH;.MSC",
            ["PATH"] = path,
            ["ProgramData"] = Environment.GetEnvironmentVariable("ProgramData") ?? @"C:\ProgramData",
            ["ProgramFiles"] = Environment.GetEnvironmentVariable("ProgramFiles") ?? @"C:\Program Files",
            ["ProgramFiles(x86)"] = Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? @"C:\Program Files (x86)",
            ["ProgramW6432"] = Environment.GetEnvironmentVariable("ProgramW6432") ?? @"C:\Program Files",
            ["PROCESSOR_ARCHITECTURE"] = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "AMD64",
            ["PROCESSOR_IDENTIFIER"] = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "x64",
            ["PROCESSOR_LEVEL"] = Environment.GetEnvironmentVariable("PROCESSOR_LEVEL") ?? "6",
            ["PROCESSOR_REVISION"] = Environment.GetEnvironmentVariable("PROCESSOR_REVISION") ?? "0000",
            ["PUBLIC"] = Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public",
            ["SystemDrive"] = systemDrive,
            ["SystemRoot"] = systemRoot,
            ["TEMP"] = temp,
            ["TMP"] = temp,
            ["USERDOMAIN"] = host,
            ["USERNAME"] = settings.EnvironmentUser,
            ["USERPROFILE"] = profile,
            ["windir"] = systemRoot
        };

        var block = new StringBuilder();
        foreach (var kv in vars.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            block.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        }
        block.Append('\0');
        return Marshal.StringToHGlobalUni(block.ToString());
    }
}

public sealed record EnvProcessInfo(int Id, string Name, string? WindowTitle, int SessionId);

/// <summary>Finds and stops Roblox/browser processes running as the environment account.</summary>
public static class EnvironmentProcessManager
{
    private static readonly string[] ManagedNames =
    {
        "robloxplayerbeta", "robloxcrashhandler", "robloxplayerinstaller",
        "robloxplayerlauncher", "robloxisobrowser", "msedgewebview2"
    };

    public static List<EnvProcessInfo> GetManagedProcesses(AppSettings settings)
    {
        var result = new List<EnvProcessInfo>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var name = process.ProcessName.ToLowerInvariant();
                if (!ManagedNames.Contains(name)) continue;
                var sid = GetOwnerSid(process.Id);
                if (!string.Equals(sid, settings.EnvironmentSid, StringComparison.OrdinalIgnoreCase)) continue;
                result.Add(new EnvProcessInfo(process.Id, process.ProcessName, SafeTitle(process), process.SessionId));
            }
            catch
            {
                // Access-denied processes are not ours.
            }
            finally
            {
                process.Dispose();
            }
        }
        return result;
    }

    /// <summary>
    /// Every running process owned by the environment account, regardless of image name.
    /// Teardown must use this list: if any arbitrary process from RobloxEnv survives while WFP
    /// filters are removed, it would gain direct internet access.
    /// </summary>
    public static List<EnvProcessInfo> GetAllEnvironmentProcesses(AppSettings settings)
    {
        var result = new List<EnvProcessInfo>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (process.Id <= 4) continue;
                var sid = GetOwnerSid(process.Id);
                if (!string.Equals(sid, settings.EnvironmentSid, StringComparison.OrdinalIgnoreCase)) continue;
                result.Add(new EnvProcessInfo(process.Id, process.ProcessName, SafeTitle(process), process.SessionId));
            }
            catch
            {
                // Access-denied processes are not ours.
            }
            finally
            {
                process.Dispose();
            }
        }
        return result;
    }

    public static int StopAllEnvironmentProcesses(AppSettings settings)
    {
        int killed = 0;
        foreach (var info in GetAllEnvironmentProcesses(settings))
        {
            try
            {
                using var process = Process.GetProcessById(info.Id);
                process.Kill(entireProcessTree: true);
                killed++;
            }
            catch
            {
                // Process may already be gone.
            }
        }
        if (killed > 0) AppLogger.Info($"Stopped {killed} process(es) owned by the environment account.");
        return killed;
    }

    /// <summary>
    /// Repeatedly kills every process owned by RobloxEnv until none remain or the deadline
    /// passes. Returns true only if the environment account has zero remaining processes.
    /// </summary>
    public static bool SweepAllEnvironmentProcesses(AppSettings settings, TimeSpan? maxDuration = null,
        int quietMillis = 250)
    {
        var duration = maxDuration ?? TimeSpan.FromSeconds(8);
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        DateTime deadline = DateTime.UtcNow + duration;
        try
        {
            while (true)
            {
                StopAllEnvironmentProcesses(settings);
                int remaining = GetAllEnvironmentProcesses(settings).Count;
                if (remaining == 0) return true;
                if (DateTime.UtcNow >= deadline)
                {
                    AppLogger.Warn(
                        $"FAIL-CLOSED: {remaining} environment-account process(es) still running after " +
                        $"{duration.TotalSeconds:0.#}s; protective filters will be kept.");
                    return false;
                }
                Thread.Sleep(Math.Max(50, quietMillis));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Environment account sweep failed; assuming processes remain: " + ex.Message);
            return false;
        }
    }

    public static int StopManagedProcesses(AppSettings settings)
    {
        int killed = 0;
        foreach (var info in GetManagedProcesses(settings))
        {
            try
            {
                using var process = Process.GetProcessById(info.Id);
                process.Kill(entireProcessTree: true);
                killed++;
            }
            catch
            {
                // Process may already be gone.
            }
        }
        if (killed > 0) AppLogger.Info($"Stopped {killed} environment process(es).");
        return killed;
    }

    /// <summary>
    /// Keeps killing environment processes until a pass finds none (or the deadline passes).
    /// A single pass is not enough during teardown: Roblox's bootstrapper/updater can spawn a
    /// replacement client while the stop routine is running, and a process created after the
    /// kill pass would outlive the isolation. Repeating the sweep closes that race.
    /// </summary>
    public static int SweepManagedProcesses(AppSettings settings, TimeSpan? maxDuration = null, int quietMillis = 250)
    {
        var duration = maxDuration ?? TimeSpan.FromSeconds(8);
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        DateTime deadline = DateTime.UtcNow + duration;
        int totalKilled = 0;
        while (true)
        {
            int killed = StopManagedProcesses(settings);
            totalKilled += killed;
            if (killed == 0) break;
            if (DateTime.UtcNow >= deadline)
            {
                try
                {
                    int remaining = GetManagedProcesses(settings).Count;
                    if (remaining > 0)
                        AppLogger.Warn($"Environment sweep: {remaining} process(es) are still running after {duration.TotalSeconds:0.#}s.");
                }
                catch { }
                break;
            }
            Thread.Sleep(Math.Max(50, quietMillis));
        }
        if (totalKilled > 0)
            AppLogger.Info($"Environment sweep stopped {totalKilled} process(es) in total.");
        return totalKilled;
    }

    /// <summary>
    /// Roblox 0.751+ keeps a windowless background client alive (started with
    /// <c>--launch-to-tray</c>) so the next start is faster. A stale/hung tray client can
    /// make a new launch hand off to a dead window (SingleInstanceGuard error 1400/1460)
    /// and exit without ever showing the Roblox window. Close only those idle tray
    /// clients — never a running game client — before starting Roblox again.
    /// </summary>
    public static int StopIdleTrayProcesses(AppSettings settings)
    {
        int killed = 0;
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (!string.Equals(process.ProcessName, "RobloxPlayerBeta", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.Equals(GetOwnerSid(process.Id), settings.EnvironmentSid,
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                string? commandLine = GetCommandLine(process.Id);
                if (string.IsNullOrEmpty(commandLine) ||
                    commandLine.IndexOf("--launch-to-tray", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                process.Kill(entireProcessTree: true);
                killed++;
            }
            catch
            {
                // Process may already be gone.
            }
            finally
            {
                process.Dispose();
            }
        }
        if (killed > 0) AppLogger.Info($"Stopped {killed} idle Roblox tray process(es).");
        return killed;
    }

    /// <summary>
    /// True when a Roblox client owned by the environment account has a visible window.
    /// Alongside Process.MainWindowHandle this enumerates the process's top-level windows so
    /// Roblox's owned loading-splash window counts: MainWindowHandle ignores owned windows,
    /// which made a perfectly healthy (but still loading) Roblox look like "no window" and
    /// got it closed by the launcher.
    /// </summary>
    public static bool HasRobloxWindow(AppSettings settings)
    {
        foreach (var info in GetManagedProcesses(settings))
        {
            if (!string.Equals(info.Name, "RobloxPlayerBeta", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var process = Process.GetProcessById(info.Id);
                if (process.MainWindowHandle != IntPtr.Zero) return true;
            }
            catch
            {
                // Process may already be gone.
            }
            try
            {
                if (NativeMethods.HasVisibleTopLevelWindow(info.Id, 60, 40)) return true;
            }
            catch
            {
                // Window enumeration is best-effort; keep checking other processes.
            }
        }
        return false;
    }

    /// <summary>Number of RobloxPlayerBeta processes owned by the environment account.</summary>
    public static int CountRobloxProcesses(AppSettings settings)
    {
        int count = 0;
        foreach (var info in GetManagedProcesses(settings))
        {
            if (string.Equals(info.Name, "RobloxPlayerBeta", StringComparison.OrdinalIgnoreCase)) count++;
        }
        return count;
    }

    /// <summary>
    /// Every Roblox client-side process that means "Roblox is still starting or updating"
    /// (the game client, its bootstrapper/launcher/installer and the crash handler). The
    /// launcher-wait logic must not treat "no RobloxPlayerBeta yet" as failure while one of
    /// these is running — a Roblox self-update can take a while and then start the real
    /// client by itself.
    /// </summary>
    public static int CountRobloxActivityProcesses(AppSettings settings)
    {
        int count = 0;
        foreach (var info in GetManagedProcesses(settings))
        {
            if (info.Name.Equals("RobloxPlayerBeta", StringComparison.OrdinalIgnoreCase) ||
                info.Name.Equals("RobloxPlayerLauncher", StringComparison.OrdinalIgnoreCase) ||
                info.Name.Equals("RobloxPlayerInstaller", StringComparison.OrdinalIgnoreCase) ||
                info.Name.Equals("RobloxCrashHandler", StringComparison.OrdinalIgnoreCase))
                count++;
        }
        return count;
    }

    /// <summary>
    /// Kills RobloxPlayerBeta / RobloxCrashHandler processes owned by the environment account
    /// that have no visible window. A previous failed launch can leave such a zombie behind;
    /// the next launch then hands off to it (or fails SingleInstanceGuard) and never opens a
    /// window. Only windowless processes are touched, so a real game window is never closed.
    /// </summary>
    public static int StopWindowlessRobloxProcesses(AppSettings settings)
    {
        int killed = 0;
        foreach (var info in GetManagedProcesses(settings))
        {
            bool isClient = info.Name.Equals("RobloxPlayerBeta", StringComparison.OrdinalIgnoreCase);
            bool isCrash = info.Name.Equals("RobloxCrashHandler", StringComparison.OrdinalIgnoreCase);
            if (!isClient && !isCrash) continue;
            try
            {
                bool windowed = false;
                if (isClient)
                {
                    using var process = Process.GetProcessById(info.Id);
                    windowed = process.MainWindowHandle != IntPtr.Zero;
                    if (!windowed)
                        windowed = NativeMethods.HasVisibleTopLevelWindow(info.Id, 60, 40);
                }
                if (windowed) continue;
                using var victim = Process.GetProcessById(info.Id);
                victim.Kill(entireProcessTree: isCrash);
                killed++;
            }
            catch
            {
                // Process may already be gone.
            }
        }
        if (killed > 0)
            AppLogger.Info($"Stopped {killed} windowless Roblox process(es) before retry.");
        return killed;
    }

    /// <summary>
    /// Kills Roblox client processes owned by the environment account. Used while the setup's
    /// Roblox installer runs (the guard is stopped there, so a client the installer launches
    /// would otherwise run without the VPN isolation).
    /// </summary>
    public static int StopRobloxPlayerProcesses(AppSettings settings)
    {
        int killed = 0;
        foreach (var info in GetManagedProcesses(settings))
        {
            if (!string.Equals(info.Name, "RobloxPlayerBeta", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var process = Process.GetProcessById(info.Id);
                process.Kill(entireProcessTree: true);
                killed++;
            }
            catch
            {
                // Process may already be gone.
            }
        }
        if (killed > 0) AppLogger.Info($"Stopped {killed} Roblox process(es) during setup (no protected session).");
        return killed;
    }

    /// <summary>True while the Roblox installer (or its launcher) is still running for the environment account.</summary>
    public static bool AnyInstallerRunning(AppSettings settings)
    {
        foreach (var info in GetManagedProcesses(settings))
        {
            if (info.Name.Equals("RobloxPlayerInstaller", StringComparison.OrdinalIgnoreCase) ||
                info.Name.Equals("RobloxPlayerLauncher", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>True when the given PID still exists and has not exited.</summary>
    public static bool IsProcessAlive(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Opens (and keeps open) a handle for the process so its exit code can be read later.</summary>
    public static Process? TryGetProcess(int processId)
    {
        try
        {
            var process = Process.GetProcessById(processId);
            try { _ = process.HasExited; } catch { }
            return process;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Human-readable exit state for diagnostics.</summary>
    public static string DescribeProcessExit(Process? process)
    {
        if (process == null) return "process handle not available";
        try
        {
            if (!process.HasExited) return "process still running (no window)";
            // Process.ExitCode only works for processes started via Process.Start; for a
            // process opened by PID read the exit code through its native handle instead.
            IntPtr handle = process.Handle;
            if (handle != IntPtr.Zero && NativeMethods.GetExitCodeProcess(handle, out uint code))
                return $"exit code 0x{code:X8}";
            return "exit code unavailable";
        }
        catch (Exception ex)
        {
            return "exit state unavailable: " + ex.Message;
        }
    }

    private static string? GetCommandLine(int processId)
    {
        IntPtr handle = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            int length = 0;
            int status = NativeMethods.NtQueryInformationProcess(handle,
                NativeMethods.ProcessCommandLineInformation, IntPtr.Zero, 0, out length);
            if (length <= 0) return null;
            IntPtr buffer = Marshal.AllocHGlobal(length);
            try
            {
                status = NativeMethods.NtQueryInformationProcess(handle,
                    NativeMethods.ProcessCommandLineInformation, buffer, length, out _);
                if (status != 0) return null;
                ushort chars = unchecked((ushort)Marshal.ReadInt16(buffer));
                IntPtr text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                if (text == IntPtr.Zero || chars == 0) return null;
                return Marshal.PtrToStringUni(text, chars / 2);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }

    public static string? GetOwnerSid(int processId)
    {
        IntPtr processHandle = IntPtr.Zero;
        IntPtr tokenHandle = IntPtr.Zero;
        try
        {
            processHandle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (processHandle == IntPtr.Zero) return null;
            if (!NativeMethods.OpenProcessToken(processHandle, NativeMethods.TOKEN_QUERY, out tokenHandle)) return null;
            using var identity = new System.Security.Principal.WindowsIdentity(tokenHandle);
            return identity.User?.Value;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (tokenHandle != IntPtr.Zero) NativeMethods.CloseHandle(tokenHandle);
            if (processHandle != IntPtr.Zero) NativeMethods.CloseHandle(processHandle);
        }
    }

    private static string? SafeTitle(Process p)
    {
        try { return p.MainWindowTitle; } catch { return null; }
    }
}
