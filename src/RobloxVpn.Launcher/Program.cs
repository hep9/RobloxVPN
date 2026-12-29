using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using RobloxVpn.Core;

namespace RobloxVpn.Launcher;

internal static class Program
{
    private const string SingleInstanceMutexPrefix = @"Local\RobloxVPN.Launcher_Mutex_";
    private const int SwShow = 5;
    private const int SwRestore = 9;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        // Only one launcher window per signed-in user. A second launch focuses the existing
        // window instead of opening another copy that would race over the same guard,
        // update and settings state.
        string mutexName = SingleInstanceMutexPrefix +
                           (WindowsIdentity.GetCurrent().User?.Value ?? "nouser");
        Mutex instanceMutex;
        bool createdNew;
        try
        {
            instanceMutex = new Mutex(true, mutexName, out createdNew);
        }
        catch (UnauthorizedAccessException)
        {
            // The mutex exists but belongs to another (higher-integrity) instance.
            ActivateExistingInstance();
            return;
        }

        using (instanceMutex)
        {
            if (!createdNew)
            {
                try
                {
                    if (instanceMutex.WaitOne(0)) createdNew = true;
                }
                catch (AbandonedMutexException)
                {
                    // The previous owner crashed; take over the single-instance slot.
                    createdNew = true;
                }
            }

            if (!createdNew)
            {
                ActivateExistingInstance();
                return;
            }

            RunApp(args);
        }
    }

    private static void RunApp(string[] args)
    {
        // Direct entry point for the universal updater (also useful for a "check for updates"
        // shortcut / automation). Does not need the setup wizard.
        if (args.Any(a => a.Equals("--update", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                Application.Run(new UpdateDialog(AppSettings.Load()));
            }
            catch (Exception ex)
            {
                MessageBox.Show("تعذر فتح نافذة التحديث: " + ex.Message, "Roblox VPN",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return;
        }

        bool setupMode = args.Any(a =>
            a.Equals("--setup", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--repair", StringComparison.OrdinalIgnoreCase));
        if (!setupMode)
        {
            try
            {
                setupMode = SetupService.IsSetupRequired();
            }
            catch
            {
                setupMode = true;
            }
        }

        if (setupMode)
        {
            // Run the wizard as the main form so async continuations always resume on the
            // WinForms UI thread (the app is started with Application.Run, not ShowDialog).
            bool launch;
            using (var setup = new SetupForm(standalone: true))
            {
                Application.Run(setup);
                launch = setup.LaunchApp;
            }
            if (!launch) return;
        }

        Application.Run(new MainForm());
    }

    private static void ActivateExistingInstance()
    {
        var current = Process.GetCurrentProcess();
        string? currentPath = Environment.ProcessPath;

        // The first instance may still be creating its window when the executable is
        // launched again immediately; give it a short moment to show up.
        for (int attempt = 0; attempt < 10; attempt++)
        {
            Process[] peers = Process.GetProcessesByName(current.ProcessName);
            try
            {
                foreach (var peer in peers)
                {
                    if (peer.Id == current.Id) continue;

                    // Focus only an instance of this exact executable (not another copy or
                    // a different build sharing the process name).
                    string? peerPath = null;
                    try { peerPath = peer.MainModule?.FileName; }
                    catch { /* access denied: fall back to the window search */ }
                    if (currentPath != null && peerPath != null &&
                        !string.Equals(peerPath, currentPath, StringComparison.OrdinalIgnoreCase))
                        continue;

                    IntPtr handle = peer.MainWindowHandle;
                    if (handle == IntPtr.Zero) handle = FindVisibleWindow((uint)peer.Id);
                    if (handle == IntPtr.Zero) continue;

                    ShowWindowAsync(handle, IsIconic(handle) ? SwRestore : SwShow);
                    SetForegroundWindow(handle);
                    return;
                }
            }
            finally
            {
                foreach (var peer in peers) peer.Dispose();
            }

            Thread.Sleep(150);
        }
    }

    private static IntPtr FindVisibleWindow(uint processId)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hWnd, _) =>
        {
            GetWindowThreadProcessId(hWnd, out uint owner);
            if (owner == processId && IsWindowVisible(hWnd))
            {
                found = hWnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
