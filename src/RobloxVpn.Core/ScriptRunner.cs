using System.Diagnostics;
using System.Text;

namespace RobloxVpn.Core;

public sealed record ScriptResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Ok => ExitCode == 0;
    public string Summary
    {
        get
        {
            var text = (StdOut + Environment.NewLine + StdErr).Trim();
            if (text.Length == 0) return $"exit code {ExitCode}";
            var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            return lines.Length == 0 ? $"exit code {ExitCode}" : string.Join(" | ", lines.TakeLast(5));
        }
    }
}

/// <summary>Runs the installed PowerShell helper scripts and captures their output.</summary>
public static class ScriptRunner
{
    public static async Task<ScriptResult> RunPowerShellAsync(
        string scriptPath,
        string arguments = "",
        int timeoutMs = 90000,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(scriptPath))
            return new ScriptResult(127, "", $"Script not found: {scriptPath}");

        var ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            @"WindowsPowerShell\v1.0\powershell.exe");
        if (!File.Exists(ps)) ps = "powershell.exe";

        var psi = new ProcessStartInfo
        {
            FileName = ps,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(scriptPath) ?? Environment.CurrentDirectory
        };
        psi.ArgumentList.Add("-NoLogo");
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(scriptPath);
        if (!string.IsNullOrWhiteSpace(arguments))
        {
            foreach (var arg in SplitArguments(arguments))
                psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
                return new ScriptResult(1, "", "Failed to start PowerShell.");
        }
        catch (Exception ex)
        {
            return new ScriptResult(1, "", ex.Message);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMs);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            if (cancellationToken.IsCancellationRequested)
                return new ScriptResult(130, "", "Cancelled.");
            return new ScriptResult(124, "", $"Timed out after {timeoutMs} ms: {scriptPath}");
        }

        string stdout = "";
        string stderr = "";
        try { stdout = await stdoutTask.ConfigureAwait(false); } catch { }
        try { stderr = await stderrTask.ConfigureAwait(false); } catch { }
        return new ScriptResult(process.ExitCode, stdout, stderr);
    }

    private static IEnumerable<string> SplitArguments(string arguments)
    {
        // The helper scripts only take simple tokens. Keep quoted paths together.
        var current = new StringBuilder();
        bool inQuotes = false;
        foreach (char c in arguments)
        {
            if (c == '"') { inQuotes = !inQuotes; continue; }
            if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (current.Length > 0) { yield return current.ToString(); current.Clear(); }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0) yield return current.ToString();
    }
}
