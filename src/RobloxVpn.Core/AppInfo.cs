using System.Reflection;

namespace RobloxVpn.Core;

/// <summary>
/// Build identity shared by the Launcher, CLI, Guard and Browser. The version comes from the
/// assembly informational version (set by build\package.ps1), so the installed application
/// always knows which package it is running.
/// </summary>
public static class AppInfo
{
    public const string ProductName = "ROshield";
    /// <summary>
    /// Update-protocol product id. It intentionally keeps the original value: installed
    /// copies of 2.5.18 only accept a signed manifest whose product is "RobloxVPN", so the
    /// wire identifier must not change when the display brand does.
    /// </summary>
    public const string ManifestProduct = "RobloxVPN";
    public const string StableChannel = "stable";
    public const string DevelopmentChannel = "dev";

    public static string Version { get; } = ReadVersion();

    /// <summary>A build with a pre-release suffix (for example 2.4.0-dev) is a development build.</summary>
    public static bool IsDevelopment { get; } = Version.Contains('-', StringComparison.Ordinal);

    public static string Channel => IsDevelopment ? DevelopmentChannel : StableChannel;

    public static string ChannelDisplayName => IsDevelopment ? "تطوير" : "نشر";

    /// <summary>File name used when the configured update feed is a directory/base URL.</summary>
    public static string FeedFileName => IsDevelopment ? "update-dev.json" : "update-stable.json";

    /// <summary>
    /// Built-in public update channel (GitHub). Users do not configure anything: unless
    /// settings.updateFeedUrl overrides it, every installed copy checks this base URL and
    /// fetches the manifest matching its own channel (update-stable.json / update-dev.json).
    /// The publishing script (build\publish-github.ps1) keeps the feed files in sync.
    /// </summary>
    public const string DefaultUpdateFeedBaseUrl =
        "https://raw.githubusercontent.com/hep9/RobloxVPN/main/feed/";

    private static string ReadVersion()
    {
        try
        {
            var assembly = typeof(AppInfo).Assembly;
            string? informational = assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                .InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational))
            {
                // Drop source-revision metadata if a build adds it.
                int plus = informational.IndexOf('+');
                if (plus >= 0) informational = informational[..plus];
                return informational.Trim();
            }

            var version = assembly.GetName().Version;
            return version == null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
        }
        catch
        {
            return "0.0.0";
        }
    }
}
