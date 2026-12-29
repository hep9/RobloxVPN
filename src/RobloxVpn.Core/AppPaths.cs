namespace RobloxVpn.Core;

/// <summary>Well-known locations used by the installed application.</summary>
public static class AppPaths
{
    public const string DataRoot = @"C:\ProgramData\RobloxVPN";
    public const string InstallRoot = @"C:\Program Files\RobloxVPN";

    public static string ConfigDir => Path.Combine(DataRoot, "config");
    public static string StateDir => Path.Combine(DataRoot, "state");
    public static string SecretsDir => Path.Combine(DataRoot, "secrets");
    public static string LogsDir => Path.Combine(DataRoot, "logs");
    public static string UpdatesDir => Path.Combine(DataRoot, "updates");

    public static string SettingsFile => Path.Combine(ConfigDir, "settings.json");
    public static string WireGuardConfigFile => Path.Combine(ConfigDir, "RobloxVPN.conf");
    public static string EnvironmentStateFile => Path.Combine(StateDir, "environment.json");
    public static string SessionStateFile => Path.Combine(StateDir, "session.json");
    public static string LegacyFirewallStateFile => Path.Combine(StateDir, "firewall-state.json");
    public static string EnvPasswordFile => Path.Combine(SecretsDir, "env-password.dpapi");
    public static string LogFile => Path.Combine(LogsDir, "app.log");
    /// <summary>Retired global kill-switch script; now only used to restore legacy host state.</summary>
    public static string KillSwitchScript => Path.Combine(InstallRoot, "scripts", "Set-KillSwitch.ps1");
    public static string AudioScript => Path.Combine(InstallRoot, "scripts", "EnvironmentAudio.ps1");
    public static string AudioModuleDir => Path.Combine(InstallRoot, "Audio");

    public static string BrowserExe => Path.Combine(InstallRoot, "Browser", "RobloxIsoBrowser.exe");
    public static string LauncherExe => Path.Combine(InstallRoot, "Launcher", "RobloxVpn.Launcher.exe");
    public static string CliExe => Path.Combine(InstallRoot, "Cli", "RobloxVpn.Cli.exe");
    public static string GuardExe => Path.Combine(InstallRoot, "Guard", "RobloxVpn.Guard.exe");

    public static string WireGuardDir => @"C:\Program Files\WireGuard";
    public static string WireGuardExe => Path.Combine(WireGuardDir, "wireguard.exe");
    public static string WgExe => Path.Combine(WireGuardDir, "wg.exe");
}
