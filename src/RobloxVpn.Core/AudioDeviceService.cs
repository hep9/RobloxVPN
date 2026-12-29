using System.Diagnostics;
using System.Text.Json;

namespace RobloxVpn.Core;

public sealed class AudioDeviceInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Default { get; set; }
    public int Index { get; set; }
}

public sealed class AudioDeviceList
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public List<AudioDeviceInfo> Playback { get; set; } = new();
    public List<AudioDeviceInfo> Recording { get; set; } = new();
    public string? CurrentPlaybackId { get; set; }
    public string? CurrentRecordingId { get; set; }
}

public sealed class AudioApplyResult
{
    public bool Ok { get; set; }
    public string? Message { get; set; }
    public string? Playback { get; set; }
    public string? Recording { get; set; }
}

/// <summary>
/// Lists audio endpoints for the host user and applies selected endpoints to the isolated
/// environment account. Roblox runs as RobloxEnv, so its "Default" audio device is that
/// account's default rather than the host user's. The environment helper is invoked through
/// EnvProcessLauncher only after the guard has activated the VPN and enabled RobloxEnv.
/// </summary>
public static class AudioDeviceService
{
    private const string ApplyResultFileName = "robloxvpn-audio-apply.json";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static string PowerShellExe =>
        Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    public static string ApplyResultFile(AppSettings settings) =>
        Path.Combine(settings.EnvironmentProfile, "AppData", "Local", "Temp", ApplyResultFileName);

    public static Task<AudioDeviceList> ListAsync(CancellationToken ct = default) =>
        Task.Run(List, ct);

    public static AudioDeviceList List()
    {
        if (!File.Exists(AppPaths.AudioScript))
        {
            return new AudioDeviceList
            {
                Ok = false,
                Error = "Audio helper script not found: " + AppPaths.AudioScript
            };
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = PowerShellExe,
                Arguments = "-NoProfile -ExecutionPolicy Bypass -File " +
                            QuoteArgument(AppPaths.AudioScript) + " -List",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = AppPaths.InstallRoot
            };
            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("Could not start powershell.exe.");
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(30000))
            {
                try { process.Kill(); } catch { }
                return new AudioDeviceList { Ok = false, Error = "Timed out listing audio devices." };
            }
            if (string.IsNullOrWhiteSpace(stdout))
            {
                return new AudioDeviceList
                {
                    Ok = false,
                    Error = string.IsNullOrWhiteSpace(stderr)
                        ? "Audio helper returned no output."
                        : stderr.Trim()
                };
            }

            var list = JsonSerializer.Deserialize<AudioDeviceList>(stdout, JsonOptions);
            if (list == null)
                return new AudioDeviceList { Ok = false, Error = "Audio helper returned invalid JSON." };
            if (!list.Ok && string.IsNullOrWhiteSpace(list.Error))
                list.Error = string.IsNullOrWhiteSpace(stderr) ? "Audio helper failed." : stderr.Trim();
            list.Playback ??= new List<AudioDeviceInfo>();
            list.Recording ??= new List<AudioDeviceInfo>();
            return list;
        }
        catch (Exception ex)
        {
            return new AudioDeviceList { Ok = false, Error = ex.Message };
        }
    }

    /// <summary>
    /// Applies the selected audio endpoints to the environment account. Must be called while
    /// the guard session is Active (VPN up and RobloxEnv enabled). An empty id leaves that
    /// endpoint unchanged, allowing either microphone or speaker to be omitted.
    /// </summary>
    public static AudioApplyResult ApplyForEnvironment(
        AppSettings settings,
        string password,
        string? playbackId,
        string? recordingId,
        int timeoutMs = 30000)
    {
        if (string.IsNullOrWhiteSpace(playbackId) && string.IsNullOrWhiteSpace(recordingId))
            return new AudioApplyResult { Ok = true, Message = null, Playback = playbackId, Recording = recordingId };

        if (!File.Exists(AppPaths.AudioScript))
            return new AudioApplyResult
            {
                Ok = false,
                Message = "Audio helper script not found: " + AppPaths.AudioScript
            };

        string resultFile = ApplyResultFile(settings);
        try { if (File.Exists(resultFile)) File.Delete(resultFile); } catch { }

        var args = "-NoProfile -ExecutionPolicy Bypass -File " +
                   QuoteArgument(AppPaths.AudioScript) + " -Apply";
        if (!string.IsNullOrWhiteSpace(playbackId))
            args += " -PlaybackId " + QuoteArgument(playbackId);
        if (!string.IsNullOrWhiteSpace(recordingId))
            args += " -RecordingId " + QuoteArgument(recordingId);

        try
        {
            var launch = EnvProcessLauncher.Launch(settings, password, PowerShellExe, args,
                hidden: true, wait: true, timeoutMs: timeoutMs);
            if (!launch.Exited)
            {
                return new AudioApplyResult
                {
                    Ok = false,
                    Message = "Audio helper timed out while applying the environment defaults."
                };
            }

            AudioApplyResult? result = null;
            if (File.Exists(resultFile))
            {
                try
                {
                    result = JsonSerializer.Deserialize<AudioApplyResult>(
                        File.ReadAllText(resultFile), JsonOptions);
                }
                catch
                {
                    // Fall back to the exit code below.
                }
            }

            if (result == null)
            {
                return new AudioApplyResult
                {
                    Ok = launch.ExitCode == 0,
                    Message = launch.ExitCode == 0
                        ? "Environment audio defaults applied."
                        : "Audio helper failed with exit code " + launch.ExitCode + "."
                };
            }

            if (!result.Ok && string.IsNullOrWhiteSpace(result.Message))
                result.Message = "Audio helper failed with exit code " + launch.ExitCode + ".";
            return result;
        }
        catch (Exception ex)
        {
            return new AudioApplyResult { Ok = false, Message = ex.Message };
        }
    }

    private static string QuoteArgument(string value) =>
        "\"" + value.Replace("\"", "\\\"") + "\"";
}
