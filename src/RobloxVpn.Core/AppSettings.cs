using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;

namespace RobloxVpn.Core;

/// <summary>Persistent configuration for the installed environment.</summary>
public sealed class AppSettings
{
    public string EnvironmentUser { get; set; } = "RobloxEnv";
    public string EnvironmentSid { get; set; } = "";
    public string EnvironmentProfile { get; set; } = @"C:\Users\RobloxEnv";
    public string TunnelName { get; set; } = "RobloxVPN";
    public string TunnelService { get; set; } = "WireGuardTunnel$RobloxVPN";
    public string TunnelInterface { get; set; } = "RobloxVPN";
    public string TunnelInterfaceGuid { get; set; } = "";
    public string WireGuardExe { get; set; } = AppPaths.WireGuardExe;
    public string WgExe { get; set; } = AppPaths.WgExe;
    public string BrowserExe { get; set; } = AppPaths.BrowserExe;
    public string BrowserProgId { get; set; } = "RobloxIsoBrowser";
    public string KillSwitchScript { get; set; } = AppPaths.KillSwitchScript;
    public bool RequireWarpTrace { get; set; } = false;
    /// <summary>
    /// ISO country codes that must never appear as the VPN egress country. The probe reads
    /// the country from Cloudflare's trace endpoint (the "loc" field) and refuses to call
    /// the VPN ready while the egress sits in a blocked country (for example the Gulf).
    /// </summary>
    public List<string> ForbiddenEgressCountries { get; set; } = new()
    {
        "SA", "AE", "KW", "QA", "BH", "OM", "YE", "IQ", "IR"
    };
    public string VpnProvider { get; set; } = "WireGuard VPN";
    public string? HostRealIpAtInstall { get; set; }
    public string? RobloxExe { get; set; }
    public bool AssociationsConfigured { get; set; }
    /// <summary>
    /// Audio endpoints that the launcher sets as the RobloxEnv user's defaults before
    /// starting Roblox. Roblox's own menu uses the environment account's "Default" device, so
    /// these let the host user choose a specific microphone/speaker without changing the
    /// main Windows account's defaults. Empty means "leave the environment default alone".
    /// </summary>
    public string? AudioPlaybackDeviceId { get; set; }
    public string? AudioPlaybackDeviceName { get; set; }
    public string? AudioRecordingDeviceId { get; set; }
    public string? AudioRecordingDeviceName { get; set; }
    /// <summary>
    /// Optional donation page (for example https://ko-fi.com/name) shown by the
    /// launcher's voluntary "support the project" button. Empty means the built-in default
    /// from the launcher is used (and the button explains that the link is not configured).
    /// </summary>
    public string? DonationUrl { get; set; }
    /// <summary>
    /// Optional update feed: a manifest JSON URL/path, or a directory/base URL that contains
    /// update-stable.json / update-dev.json. Empty means the launcher can still install an
    /// update selected from a local file, but it will not check online.
    /// </summary>
    public string? UpdateFeedUrl { get; set; }
    /// <summary>Update version the user chose to postpone; it is not auto-prompted again.</summary>
    public string? IgnoredUpdateVersion { get; set; }
    public string Version { get; set; } = "1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static AppSettings Load()
    {
        if (!File.Exists(AppPaths.SettingsFile))
        {
            throw new FileNotFoundException(
                $"Settings file not found: {AppPaths.SettingsFile}. Run the installer first.");
        }

        string json;
        using (var stream = SecureFileSystem.OpenReadExact(AppPaths.SettingsFile))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            json = reader.ReadToEnd();
        var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)
                       ?? throw new InvalidDataException("settings.json is empty or invalid.");
        settings.Normalize();
        return settings;
    }

    public void Save()
    {
        Normalize();
        SecureFileSystem.EnsureSecureDirectory(AppPaths.ConfigDir, recursive: false);
        SecureFileSystem.WriteAllTextAtomic(AppPaths.SettingsFile,
            JsonSerializer.Serialize(this, JsonOptions), new UTF8Encoding(false));
    }

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(EnvironmentUser)) EnvironmentUser = "RobloxEnv";
        if (string.IsNullOrWhiteSpace(EnvironmentProfile))
            EnvironmentProfile = Path.Combine(@"C:\Users", EnvironmentUser);
        if (string.IsNullOrWhiteSpace(TunnelName)) TunnelName = "RobloxVPN";
        if (string.IsNullOrWhiteSpace(TunnelService)) TunnelService = $"WireGuardTunnel${TunnelName}";
        if (string.IsNullOrWhiteSpace(TunnelInterface)) TunnelInterface = TunnelName;
        if (string.IsNullOrWhiteSpace(WireGuardExe)) WireGuardExe = AppPaths.WireGuardExe;
        if (string.IsNullOrWhiteSpace(WgExe)) WgExe = AppPaths.WgExe;
        if (string.IsNullOrWhiteSpace(BrowserExe)) BrowserExe = AppPaths.BrowserExe;
        if (string.IsNullOrWhiteSpace(BrowserProgId)) BrowserProgId = "RobloxIsoBrowser";
        if (string.IsNullOrWhiteSpace(KillSwitchScript)) KillSwitchScript = AppPaths.KillSwitchScript;
        if (string.IsNullOrWhiteSpace(VpnProvider)) VpnProvider = "WireGuard VPN";
        AudioPlaybackDeviceId = string.IsNullOrWhiteSpace(AudioPlaybackDeviceId) ? null : AudioPlaybackDeviceId.Trim();
        AudioPlaybackDeviceName = string.IsNullOrWhiteSpace(AudioPlaybackDeviceName) ? null : AudioPlaybackDeviceName.Trim();
        AudioRecordingDeviceId = string.IsNullOrWhiteSpace(AudioRecordingDeviceId) ? null : AudioRecordingDeviceId.Trim();
        AudioRecordingDeviceName = string.IsNullOrWhiteSpace(AudioRecordingDeviceName) ? null : AudioRecordingDeviceName.Trim();
        DonationUrl = string.IsNullOrWhiteSpace(DonationUrl) ? null : DonationUrl.Trim();
        UpdateFeedUrl = string.IsNullOrWhiteSpace(UpdateFeedUrl) ? null : UpdateFeedUrl.Trim();
        IgnoredUpdateVersion = string.IsNullOrWhiteSpace(IgnoredUpdateVersion) ? null : IgnoredUpdateVersion.Trim();
        ForbiddenEgressCountries ??= new List<string>();
        ForbiddenEgressCountries = ForbiddenEgressCountries
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim().ToUpperInvariant())
            .Distinct()
            .ToList();
    }

    public bool IsEgressCountryForbidden(string? countryCode)
    {
        if (string.IsNullOrWhiteSpace(countryCode)) return false;
        string normalized = countryCode.Trim().ToUpperInvariant();
        return ForbiddenEgressCountries.Any(c =>
            string.Equals(c, normalized, StringComparison.OrdinalIgnoreCase));
    }
}
