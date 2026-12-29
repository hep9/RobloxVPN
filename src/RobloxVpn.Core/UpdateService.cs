using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RobloxVpn.Core;

/// <summary>JSON description of one published Roblox VPN update.</summary>
public sealed class UpdateManifest
{
    public int Schema { get; set; } = 1;
    public string Product { get; set; } = AppInfo.ManifestProduct;
    public string Channel { get; set; } = AppInfo.StableChannel;
    public string Version { get; set; } = "";
    /// <summary>Absolute URL, a path relative to the manifest, or a local file path.</summary>
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
    public string? Notes { get; set; }
    public string? PublishedUtc { get; set; }
    public string? MinVersion { get; set; }
}

public sealed class UpdateCheckResult
{
    public bool Ok { get; set; }
    public bool UpdateAvailable { get; set; }
    public string Message { get; set; } = "";
    public string CurrentVersion { get; set; } = AppInfo.Version;
    public string Channel { get; set; } = AppInfo.Channel;
    public string Source { get; set; } = "";
    public UpdateManifest? Manifest { get; set; }
    public string? DownloadUrl { get; set; }
}

public sealed class UpdateDownloadResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public string? FilePath { get; set; }
}

public sealed class UpdateStartResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public int HelperPid { get; set; }
}

public sealed class InstallerPackageInfo
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public string Version { get; set; } = "";
}

/// <summary>An update that is ready to install (local installer) or ready to download (feed).</summary>
public sealed class UpdateCandidate
{
    public string Version { get; set; } = "";
    public string? FilePath { get; set; }
    public string? DownloadUrl { get; set; }
    public string? Sha256 { get; set; }
    public string? Notes { get; set; }
    public string Source { get; set; } = "";
    public UpdateManifest? Manifest { get; set; }
    public UpdateCheckResult? Check { get; set; }

    public bool NeedsDownload => string.IsNullOrWhiteSpace(FilePath) && !string.IsNullOrWhiteSpace(DownloadUrl);
}

/// <summary>
/// Universal update support. A release publishes the normal Inno installer plus a small
/// manifest next to it (update-stable.json / update-dev.json). Any installed copy can check a
/// manifest URL or directory, verify the installer SHA-256, then run the installer silently in
/// place. The installer keeps ProgramData, the VPN config, the RobloxEnv account and Roblox.
///
/// A user can also pick a manifest or installer file that was sent to them directly; this works
/// without any hosted service. The helper script waits for the launcher to exit, installs the
/// package and opens the new launcher again.
/// </summary>
public static class UpdateService
{
    private const int MaxManifestBytes = 256 * 1024;
    private const long MaxInstallerBytes = 2L * 1024 * 1024 * 1024;

    private static readonly HttpClient Http = CreateClient();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("RobloxVPN-Updater/" + AppInfo.Version);
        return client;
    }

    public static Task<UpdateCheckResult> CheckAsync(AppSettings settings, CancellationToken ct = default)
        => CheckAsync(ResolveFeedSource(settings), ct);

    /// <summary>
    /// Picks the update feed for this installation: an explicit settings override wins
    /// (useful for testing or self-hosting), then the built-in public GitHub channel, and
    /// finally the legacy OneDrive folder when present. Null means no source at all.
    /// </summary>
    public static string? ResolveFeedSource(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.UpdateFeedUrl))
            return settings.UpdateFeedUrl.Trim();
        if (!string.IsNullOrWhiteSpace(AppInfo.DefaultUpdateFeedBaseUrl))
            return AppInfo.DefaultUpdateFeedBaseUrl;
        return GetDefaultFeedFile();
    }

    /// <summary>
    /// Reads a manifest from a URL or local path. If the source looks like a directory/base URL,
    /// the manifest name for this build's channel is appended.
    /// </summary>
    public static async Task<UpdateCheckResult> CheckAsync(string? source, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return Fail("لم يُضبط مصدر تحديث. استخدم ملف manifest صالحاً أو updateFeedUrl في settings.json.", source ?? "");
        }

        string location = "";
        try
        {
            location = ResolveManifestLocation(source.Trim());
            string json = await ReadManifestTextAsync(location, ct).ConfigureAwait(false);
            var manifest = JsonSerializer.Deserialize<UpdateManifest>(json, JsonOptions);
            if (manifest == null)
                return Fail("ملف التحديث فارغ أو غير صالح.", location);

            var validation = ValidateManifest(manifest, location);
            if (!validation.Ok) return validation;
            return validation;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail("تعذر قراءة ملف التحديث: " + ex.Message, location.Length > 0 ? location : source);
        }
    }

    /// <summary>
    /// Finds a published update from the configured feed, or (when no feed URL is configured)
    /// from the shared release channel at OneDrive\RobloxVPN Updates\update-&lt;channel&gt;.json.
    /// This is a controlled release channel: end users do not choose arbitrary files.
    /// </summary>
    public static async Task<UpdateCandidate?> FindAvailableAsync(AppSettings settings,
        CancellationToken ct = default)
    {
        string? source = ResolveFeedSource(settings);

        if (string.IsNullOrWhiteSpace(source))
            return null;

        try
        {
            var check = await CheckAsync(source, ct).ConfigureAwait(false);
            if (check.Ok && check.UpdateAvailable && check.Manifest != null)
            {
                return new UpdateCandidate
                {
                    Version = check.Manifest.Version,
                    DownloadUrl = check.DownloadUrl,
                    Sha256 = check.Manifest.Sha256,
                    Notes = check.Manifest.Notes,
                    Source = check.Source,
                    Manifest = check.Manifest,
                    Check = check
                };
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Offline temporary feed failures must not break the app or spam notifications.
        }

        return null;
    }

    /// <summary>
    /// Default release channel without a hosted URL: a shared OneDrive folder synced on every
    /// PC. The developer publishes the installer + manifest there; the app checks for the
    /// manifest that matches its channel.
    /// </summary>
    private static string? GetDefaultFeedFile()
    {
        foreach (string root in GetOneDriveRoots())
        {
            try
            {
                string path = Path.Combine(root, "RobloxVPN Updates", AppInfo.FeedFileName);
                if (File.Exists(path)) return path;
            }
            catch
            {
                // Ignore malformed/removed OneDrive paths.
            }
        }
        return null;
    }

    private static List<string> GetOneDriveRoots()
    {
        var roots = new List<string>();
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                string full = Path.GetFullPath(path);
                if (Directory.Exists(full) &&
                    !roots.Contains(full, StringComparer.OrdinalIgnoreCase))
                    roots.Add(full);
            }
            catch
            {
                // Ignore malformed paths.
            }
        }

        Add(Environment.GetEnvironmentVariable("OneDrive"));
        Add(Environment.GetEnvironmentVariable("OneDriveConsumer"));
        Add(Environment.GetEnvironmentVariable("OneDriveCommercial"));
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile))
            Add(Path.Combine(profile, "OneDrive"));
        return roots;
    }

    /// <summary>
    /// Scans the common inbox folders for a RobloxVPN-Setup-*.exe newer than this build.
    /// Only top-level files are inspected, and a file is ignored until its write finished a
    /// few seconds ago so a browser's partial download is not offered.
    /// </summary>
    public static UpdateCandidate? FindLocalInstaller(AppSettings settings)
    {
        if (!SemanticVersion.TryParse(AppInfo.Version, out var current)) return null;

        UpdateCandidate? best = null;
        SemanticVersion bestVersion = current;

        foreach (string directory in GetUpdateDirectories(settings))
        {
            try
            {
                if (!Directory.Exists(directory)) continue;
                foreach (string file in Directory.EnumerateFiles(directory, "RobloxVPN-Setup-*.exe",
                             SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if (info.Length < 1_000_000 || info.Length > MaxInstallerBytes) continue;
                        if (DateTime.UtcNow - info.LastWriteTimeUtc < TimeSpan.FromSeconds(3)) continue;

                        var package = InspectInstaller(file);
                        if (!package.Ok || !SemanticVersion.TryParse(package.Version, out var version)) continue;
                        if (version <= current) continue;
                        // Automatic local discovery keeps channels separate: a stable
                        // installation is not auto-offered a -dev package (or vice versa).
                        bool packageIsDevelopment = package.Version.Contains('-', StringComparison.Ordinal);
                        if (packageIsDevelopment != AppInfo.IsDevelopment) continue;

                        if (best == null || version > bestVersion)
                        {
                            best = new UpdateCandidate
                            {
                                Version = package.Version.Trim(),
                                FilePath = file,
                                Source = directory,
                                Notes = "ملف تحديث موجود في: " + directory
                            };
                            bestVersion = version;
                        }
                    }
                    catch
                    {
                        // Ignore files that are being written or have invalid metadata.
                    }
                }
            }
            catch
            {
                // A missing/unreadable inbox folder must not break the scan.
            }
        }

        return best;
    }

    private static List<string> GetUpdateDirectories(AppSettings settings)
    {
        var directories = new List<string>();

        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                string full = Path.GetFullPath(path);
                if (!directories.Contains(full, StringComparer.OrdinalIgnoreCase))
                    directories.Add(full);
            }
            catch
            {
                // Ignore malformed paths.
            }
        }

        Add(AppPaths.UpdatesDir);
        // Downloads can be redirected (for example to D:\Downloads or OneDrive),
        // so resolve the real Known Folder instead of assuming %USERPROFILE%\Downloads.
        Add(GetKnownDownloadsFolder());
        Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile))
        {
            Add(Path.Combine(profile, "Downloads"));
            Add(Path.Combine(profile, "Desktop"));
            string oneDrive = Path.Combine(profile, "OneDrive");
            Add(oneDrive);
            Add(Path.Combine(oneDrive, "Desktop"));
            Add(Path.Combine(oneDrive, "Documents", "RobloxVPN Updates"));
            Add(Path.Combine(oneDrive, "RobloxVPN Updates"));
        }
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrWhiteSpace(documents))
            Add(Path.Combine(documents, "RobloxVPN Updates"));

        // Optional advanced source: a local feed directory (or the directory of a local
        // manifest). This keeps a synced OneDrive folder usable without any hosted link.
        string? feed = settings.UpdateFeedUrl;
        if (!string.IsNullOrWhiteSpace(feed))
        {
            feed = Environment.ExpandEnvironmentVariables(feed.Trim());
            if (!TryGetHttpUri(feed, out _))
            {
                try
                {
                    if (Uri.TryCreate(feed, UriKind.Absolute, out var uri) && uri.IsFile)
                        feed = uri.LocalPath;
                    else if (feed.StartsWith("file:", StringComparison.OrdinalIgnoreCase) &&
                             Uri.TryCreate(feed, UriKind.Absolute, out var fileUri))
                        feed = fileUri.LocalPath;

                    if (Directory.Exists(feed))
                        Add(feed);
                    else if (File.Exists(feed))
                        Add(Path.GetDirectoryName(Path.GetFullPath(feed)));
                }
                catch
                {
                    // Ignore malformed local feed paths.
                }
            }
        }

        return directories;
    }

    private static string? GetKnownDownloadsFolder()
    {
        try
        {
            // FOLDERID_Downloads
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr path) == 0 && path != IntPtr.Zero)
            {
                try
                {
                    return Marshal.PtrToStringUni(path);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(path);
                }
            }
        }
        catch
        {
            // Fall back to %USERPROFILE%\Downloads.
        }
        return null;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    private static UpdateCheckResult ValidateManifest(UpdateManifest manifest, string location)
    {
        if (manifest.Schema != 1)
            return Fail("إصدار ملف التحديث غير مدعوم.", location);

        if (!string.Equals(manifest.Product, AppInfo.ManifestProduct, StringComparison.OrdinalIgnoreCase))
            return Fail("هذا الملف ليس تحديثاً لبرنامج Roblox VPN.", location);

        string channel = (manifest.Channel ?? "").Trim().ToLowerInvariant();
        if (channel != AppInfo.StableChannel && channel != AppInfo.DevelopmentChannel)
            return Fail("قناة التحديث في الملف غير معروفة.", location);
        if (!string.Equals(channel, AppInfo.Channel, StringComparison.Ordinal))
        {
            return Fail(
                $"هذا التحديث لقناة «{channel}» بينما التطبيق الحالي على قناة «{AppInfo.Channel}». " +
                "استخدم تحديث القناة الصحيحة.", location);
        }

        if (!SemanticVersion.TryParse(manifest.Version, out var remoteVersion))
            return Fail("رقم إصدار التحديث غير صالح.", location);
        if (!SemanticVersion.TryParse(AppInfo.Version, out var currentVersion))
            return Fail("تعذر قراءة إصدار التطبيق الحالي.", location);

        if (manifest.Size < 0 || manifest.Size > MaxInstallerBytes)
            return Fail("حجم ملف التحديث غير صالح.", location);
        if (manifest.Sha256.Length != 64 || !IsHex(manifest.Sha256))
            return Fail("بصمة SHA-256 في ملف التحديث غير صالحة.", location);
        if (string.IsNullOrWhiteSpace(manifest.Url))
            return Fail("رابط ملف التحديث مفقود.", location);

        string downloadUrl;
        try
        {
            downloadUrl = ResolveDownloadUrl(location, manifest.Url);
        }
        catch (Exception ex)
        {
            return Fail("رابط التحديث غير صالح: " + ex.Message, location);
        }

        string pathForExtension = Uri.TryCreate(downloadUrl, UriKind.Absolute, out var downloadUri) &&
                                  (downloadUri.Scheme == Uri.UriSchemeHttp || downloadUri.Scheme == Uri.UriSchemeHttps)
            ? downloadUri.AbsolutePath
            : downloadUrl;
        if (!pathForExtension.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return Fail("ملف التحديث يجب أن يكون مثبّت RobloxVPN-Setup بصيغة exe.", location);

        if (!string.IsNullOrWhiteSpace(manifest.MinVersion) &&
            !SemanticVersion.TryParse(manifest.MinVersion, out _))
            return Fail("أقل إصدار مسموح (minVersion) في ملف التحديث غير صالح.", location);

        bool available = remoteVersion > currentVersion;
        return new UpdateCheckResult
        {
            Ok = true,
            UpdateAvailable = available,
            Message = available
                ? $"يتوفر إصدار جديد: {manifest.Version} (المثبّت حالياً {AppInfo.Version})."
                : $"أنت على أحدث إصدار متاح: {AppInfo.Version}.",
            Source = location,
            Manifest = manifest,
            DownloadUrl = downloadUrl
        };
    }

    private static UpdateCheckResult Fail(string message, string source)
        => new() { Ok = false, Message = message, Source = source };

    private static string ResolveManifestLocation(string source)
    {
        source = Environment.ExpandEnvironmentVariables(source.Trim());

        if (TryGetHttpUri(source, out var http))
        {
            if (http.AbsolutePath.EndsWith("/", StringComparison.Ordinal) ||
                !http.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                var builder = new UriBuilder(http)
                {
                    Path = http.AbsolutePath.TrimEnd('/') + "/" + AppInfo.FeedFileName
                };
                return builder.Uri.ToString();
            }
            return http.ToString();
        }

        if (Uri.TryCreate(source, UriKind.Absolute, out var any) && any.IsFile)
            source = any.LocalPath;
        else if (source.StartsWith("file:", StringComparison.OrdinalIgnoreCase) &&
                 Uri.TryCreate(source, UriKind.Absolute, out var fileUri))
            source = fileUri.LocalPath;

        bool looksLikeDirectory =
            source.EndsWith(Path.DirectorySeparatorChar) ||
            source.EndsWith(Path.AltDirectorySeparatorChar) ||
            string.IsNullOrEmpty(Path.GetExtension(source));
        if (looksLikeDirectory)
            source = Path.Combine(source, AppInfo.FeedFileName);
        return source;
    }

    private static async Task<string> ReadManifestTextAsync(string location, CancellationToken ct)
    {
        if (TryGetHttpUri(location, out var uri))
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > MaxManifestBytes)
                throw new InvalidDataException("Manifest is too large.");
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            if (text.Length > MaxManifestBytes)
                throw new InvalidDataException("Manifest is too large.");
            return text;
        }

        if (!File.Exists(location))
            throw new FileNotFoundException("ملف التحديث غير موجود.", location);
        var info = new FileInfo(location);
        if (info.Length > MaxManifestBytes)
            throw new InvalidDataException("Manifest is too large.");
        return await File.ReadAllTextAsync(location, ct).ConfigureAwait(false);
    }

    private static string ResolveDownloadUrl(string manifestLocation, string url)
    {
        url = Environment.ExpandEnvironmentVariables(url.Trim());

        if (TryGetHttpUri(url, out var absoluteHttp))
            return absoluteHttp.ToString();

        if (TryGetHttpUri(manifestLocation, out var manifestHttp))
        {
            if (!Uri.TryCreate(manifestHttp, url, out var combined) ||
                (combined.Scheme != Uri.UriSchemeHttp && combined.Scheme != Uri.UriSchemeHttps))
                throw new InvalidDataException("A remote manifest must reference an http(s) package.");
            return combined.ToString();
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var file) && file.IsFile)
            return file.LocalPath;
        if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(url, UriKind.Absolute, out var fileUri))
            return fileUri.LocalPath;

        string baseDir = Path.GetDirectoryName(Path.GetFullPath(manifestLocation))
                         ?? Environment.CurrentDirectory;
        return Path.GetFullPath(Path.Combine(baseDir, url));
    }

    private static bool TryGetHttpUri(string text, out Uri uri)
    {
        if (Uri.TryCreate(text, UriKind.Absolute, out var parsed) &&
            (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps))
        {
            uri = parsed;
            return true;
        }
        uri = null!;
        return false;
    }

    private static bool IsHex(string text)
    {
        foreach (char c in text)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }
        return true;
    }

    /// <summary>Downloads and verifies the installer referenced by a successful check.</summary>
    public static async Task<UpdateDownloadResult> DownloadAsync(
        UpdateCheckResult check, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!check.Ok || !check.UpdateAvailable || check.Manifest == null || string.IsNullOrWhiteSpace(check.DownloadUrl))
            return new UpdateDownloadResult { Ok = false, Message = "لا يوجد تحديث جاهز للتنزيل." };

        string targetName = GetInstallerFileName(check.DownloadUrl, check.Manifest.Version);
        Directory.CreateDirectory(AppPaths.UpdatesDir);
        string destination = Path.Combine(AppPaths.UpdatesDir, targetName);

        try
        {
            if (File.Exists(destination))
            {
                var existing = VerifyFile(destination, check.Manifest);
                if (existing.Ok)
                {
                    progress?.Report(1);
                    return new UpdateDownloadResult { Ok = true, Message = "التحديث موجود ومطابق للبصمة.", FilePath = destination };
                }
            }

            string temporary = destination + ".part";
            if (File.Exists(temporary)) File.Delete(temporary);

            if (TryGetHttpUri(check.DownloadUrl, out var uri))
            {
                using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                long? contentLength = response.Content.Headers.ContentLength;
                if (contentLength is > MaxInstallerBytes)
                    throw new InvalidDataException("Package is too large.");
                await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var target = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None,
                    bufferSize: 81920, useAsync: true);
                await CopyWithProgressAsync(source, target, contentLength ?? check.Manifest.Size, progress, ct)
                    .ConfigureAwait(false);
            }
            else
            {
                string localPath = check.DownloadUrl;
                if (!File.Exists(localPath))
                    throw new FileNotFoundException("ملف التحديث غير موجود.", localPath);
                var info = new FileInfo(localPath);
                if (info.Length > MaxInstallerBytes)
                    throw new InvalidDataException("Package is too large.");
                await using var source = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    bufferSize: 81920, useAsync: true);
                await using var target = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None,
                    bufferSize: 81920, useAsync: true);
                await CopyWithProgressAsync(source, target, info.Length, progress, ct).ConfigureAwait(false);
            }

            var verification = VerifyFile(temporary, check.Manifest);
            if (!verification.Ok)
            {
                TryDelete(temporary);
                return new UpdateDownloadResult { Ok = false, Message = verification.Message };
            }

            File.Move(temporary, destination, true);
            progress?.Report(1);
            return new UpdateDownloadResult
            {
                Ok = true,
                Message = "تم تنزيل التحديث والتحقق من بصمته.",
                FilePath = destination
            };
        }
        catch (OperationCanceledException)
        {
            TryDelete(destination + ".part");
            throw;
        }
        catch (Exception ex)
        {
            TryDelete(destination + ".part");
            return new UpdateDownloadResult { Ok = false, Message = "تعذر تنزيل التحديث: " + ex.Message };
        }
    }

    private static string GetInstallerFileName(string downloadUrl, string version)
    {
        string name = "";
        if (TryGetHttpUri(downloadUrl, out var uri))
            name = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
        else
            name = Path.GetFileName(downloadUrl);

        if (string.IsNullOrWhiteSpace(name) ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = $"RobloxVPN-Setup-{version}.exe";
        }
        return name;
    }

    private static async Task CopyWithProgressAsync(Stream source, Stream target, long total,
        IProgress<double>? progress, CancellationToken ct)
    {
        byte[] buffer = new byte[81920];
        long copied = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            copied += read;
            if (total > 0) progress?.Report(Math.Clamp((double)copied / total, 0, 1));
        }
    }

    private static (bool Ok, string Message) VerifyFile(string path, UpdateManifest manifest)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return (false, "ملف التحديث غير موجود.");
            if (manifest.Size > 0 && info.Length != manifest.Size)
                return (false, $"حجم ملف التحديث غير مطابق ({info.Length} بدلاً من {manifest.Size}).");
            string hash;
            using (var stream = File.OpenRead(path))
            {
                hash = Convert.ToHexString(SHA256.HashData(stream));
            }
            if (!string.Equals(hash, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
                return (false, "بصمة SHA-256 لملف التحديث غير مطابقة. لم يُثبَّت أي شيء.");
            return (true, "بصمة الملف مطابقة.");
        }
        catch (Exception ex)
        {
            return (false, "تعذر التحقق من ملف التحديث: " + ex.Message);
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    /// <summary>
    /// Confirms the guard is idle and no protected session is active. An update stops the
    /// services for a moment; it must never interrupt a Roblox session the user is using.
    /// </summary>
    public static async Task<(bool Ok, string Message)> EnsureIdleForUpdateAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await GuardClient.StatusAsync(ct).ConfigureAwait(false);
            if (response.Ok && response.Status != null &&
                !string.Equals(response.Status.Phase, "Idle", StringComparison.OrdinalIgnoreCase))
            {
                return (false, "لا يمكن التحديث أثناء جلسة حماية نشطة. أوقف البيئة ثم أعد المحاولة.");
            }

            if (File.Exists(AppPaths.SessionStateFile))
            {
                if (response.Ok)
                    await GuardClient.DeactivateAsync("app-update", ct).ConfigureAwait(false);
                await Task.Delay(400, ct).ConfigureAwait(false);
                if (File.Exists(AppPaths.SessionStateFile))
                    return (false, "توجد جلسة نشطة. أوقف البيئة ثم أعد المحاولة.");
            }

            return (true, "جاهز للتحديث.");
        }
        catch (Exception ex)
        {
            return (false, "تعذر التحقق من حالة الجلسة: " + ex.Message);
        }
    }

    /// <summary>
    /// Extra safety gate used by the launcher: in addition to the guard being Idle, there must
    /// be no Roblox/browser process and the isolated account must be disabled. This prevents
    /// the installer from stopping services while an environment app is still open.
    /// </summary>
    public static async Task<(bool Ok, string Message)> EnsureIdleForUpdateAsync(
        AppSettings settings, CancellationToken ct = default)
    {
        var idle = await EnsureIdleForUpdateAsync(ct).ConfigureAwait(false);
        if (!idle.Ok) return idle;

        try
        {
            var processes = EnvironmentProcessManager.GetManagedProcesses(settings);
            if (processes.Count > 0)
                return (false, "أغلق Roblox والمتصفح أولاً، ثم أعد التحديث.");
            if (await EnvironmentAccount.IsEnabledAsync(settings, ct).ConfigureAwait(false))
                return (false, "انتظر حتى تُغلق الحماية أولاً، ثم أعد التحديث.");
        }
        catch (Exception ex)
        {
            return (false, "تعذر التحقق من حالة البيئة: " + ex.Message);
        }

        return (true, "جاهز للتحديث.");
    }

    /// <summary>Validates an installer selected manually by the user.</summary>
    public static InstallerPackageInfo InspectInstaller(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return new InstallerPackageInfo { Ok = false, Message = "ملف التحديث غير موجود." };
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return new InstallerPackageInfo { Ok = false, Message = "اختر ملف المثبّت RobloxVPN-Setup بصيغة exe." };

            var info = FileVersionInfo.GetVersionInfo(path);
            bool productMatches =
                !string.IsNullOrWhiteSpace(info.ProductName) &&
                info.ProductName.Contains("Roblox VPN", StringComparison.OrdinalIgnoreCase);
            if (!productMatches)
                return new InstallerPackageInfo { Ok = false, Message = "هذا الملف ليس مثبّت Roblox VPN." };

            return new InstallerPackageInfo
            {
                Ok = true,
                Message = "ملف التحديث صالح.",
                Version = (info.ProductVersion ?? info.FileVersion ?? "").Trim()
            };
        }
        catch (Exception ex)
        {
            return new InstallerPackageInfo { Ok = false, Message = "تعذر فحص ملف التحديث: " + ex.Message };
        }
    }

    /// <summary>
    /// Starts a detached helper that waits for the current UI/CLI process to exit, runs the
    /// installer silently in place, then opens the new launcher. The caller should exit after
    /// this returns true.
    /// </summary>
    public static UpdateStartResult StartUpdateHelper(string installerPath, int parentPid,
        string? expectedSha256 = null)
    {
        try
        {
            if (!File.Exists(installerPath))
                return new UpdateStartResult { Ok = false, Message = "ملف التحديث غير موجود." };

            string script = Path.Combine(AppPaths.InstallRoot, "scripts", "Update-RobloxVpn.ps1");
            if (!File.Exists(script))
                return new UpdateStartResult { Ok = false, Message = "أداة التحديث غير موجودة: " + script };

            string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            if (!File.Exists(powershell))
                return new UpdateStartResult { Ok = false, Message = "تعذر العثور على Windows PowerShell." };

            var psi = new ProcessStartInfo
            {
                FileName = powershell,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetDirectoryName(script) ?? AppPaths.InstallRoot
            };
            psi.ArgumentList.Add("-NoLogo");
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(script);
            psi.ArgumentList.Add("-InstallerPath");
            psi.ArgumentList.Add(installerPath);
            psi.ArgumentList.Add("-ParentPid");
            psi.ArgumentList.Add(parentPid.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(expectedSha256))
            {
                psi.ArgumentList.Add("-ExpectedSha256");
                psi.ArgumentList.Add(expectedSha256.Trim());
            }

            using var process = Process.Start(psi);
            if (process == null)
                return new UpdateStartResult { Ok = false, Message = "تعذر تشغيل أداة التحديث." };

            return new UpdateStartResult
            {
                Ok = true,
                HelperPid = process.Id,
                Message = "ستُغلق الواجهة الآن، ثم يُثبَّت التحديث ويُفتح التطبيق من جديد."
            };
        }
        catch (Exception ex)
        {
            return new UpdateStartResult { Ok = false, Message = "تعذر بدء التحديث: " + ex.Message };
        }
    }
}
