using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RobloxVpn.Core;

/// <summary>
/// Filesystem hardening for the trusted ProgramData tree and its files.
///
/// * Rejects reparse points (junctions / symlinks) before use and while walking the tree.
/// * Takes ownership (Administrators) and replaces the DACL with only SYSTEM and
///   Administrators FullControl, before any sensitive file is written.
/// * Validates the identity of an opened file through its HANDLE (final path), so a swap to
///   a symlink/junction between the textual path check and the open is detected.
/// </summary>
public static class SecureFileSystem
{
    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier AdministratorsSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    public static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Throws when the path exists and is a reparse point (junction or symlink).</summary>
    public static void RejectReparsePoint(string path)
    {
        if (IsReparsePoint(path))
            throw new IOException("Refusing to use a reparse point or symbolic link: " + path);
    }

    /// <summary>
    /// Rejects reparse points at any depth of an existing tree. Does not follow reparse
    /// points: a link encountered at any level causes the whole operation to fail.
    /// </summary>
    public static void RejectReparsePointsInTree(string root)
    {
        if (!Directory.Exists(root) && !File.Exists(root)) return;
        RejectReparsePoint(root);
        if (!Directory.Exists(root)) return;

        foreach (string entry in Directory.EnumerateFileSystemEntries(root))
        {
            RejectReparsePoint(entry);
            if (Directory.Exists(entry))
                RejectReparsePointsInTree(entry);
        }
    }

    /// <summary>
    /// Creates the directory if needed, refuses reparse points, takes ownership to
    /// Administrators and replaces the DACL (on the whole existing tree when
    /// <paramref name="recursive"/>) with SYSTEM + Administrators FullControl only.
    /// Requires an elevated administrator or SYSTEM.
    /// </summary>
    public static void EnsureSecureDirectory(string path, bool recursive = true)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("path is required", nameof(path));
        string full = Path.GetFullPath(path);

        // Refuse a pre-existing junction/symlink at the target or any existing ancestor
        // below the drive root's ProgramData directory.
        CheckParentsForReparsePoints(full);
        RejectReparsePoint(full);

        Directory.CreateDirectory(full);
        RejectReparsePoint(full);
        RejectReparsePointsInTree(full);

        // Take ownership first: an unprivileged user who pre-created the directory would
        // otherwise remain the owner and could rewrite the DACL later.
        var takeArgs = new List<string> { "/F", full, "/A" };
        if (recursive) { takeArgs.Add("/R"); takeArgs.Add("/D"); takeArgs.Add("Y"); }
        var take = RunSystemTool("takeown.exe", takeArgs.ToArray());
        if (take.ExitCode != 0)
            throw new IOException("takeown failed for " + full + ": " + take.Output);
        RejectReparsePointsInTree(full);

        ApplyDirectoryAcl(full);
        if (recursive && Directory.Exists(full))
        {
            foreach (string dir in Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories))
            {
                RejectReparsePoint(dir);
                ApplyDirectoryAcl(dir);
            }
            foreach (string file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
            {
                RejectReparsePoint(file);
                ApplyFileAcl(file);
            }
        }
        RejectReparsePointsInTree(full);
    }

    private static void CheckParentsForReparsePoints(string fullPath)
    {
        // Only enforce the chain inside ProgramData (the fixed trusted root); checking the
        // whole drive could reject legitimate OS mounts.
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrEmpty(programData)) return;
        string pd = Path.GetFullPath(programData).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(pd, StringComparison.OrdinalIgnoreCase)) return;

        string? current = Path.GetDirectoryName(fullPath);
        while (current != null &&
               current.StartsWith(pd, StringComparison.OrdinalIgnoreCase))
        {
            RejectReparsePoint(current);
            if (string.Equals(current.TrimEnd(Path.DirectorySeparatorChar), pd.TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
                break;
            current = Path.GetDirectoryName(current);
        }
    }

    private static void ApplyDirectoryAcl(string path)
    {
        var info = new DirectoryInfo(path);
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, inherit,
            PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(AdministratorsSid, FileSystemRights.FullControl, inherit,
            PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    private static void ApplyFileAcl(string path)
    {
        var info = new FileInfo(path);
        var security = new FileSecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(AdministratorsSid, FileSystemRights.FullControl,
            AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    private static (int ExitCode, string Output) RunSystemTool(string exe, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, exe),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (string arg in args) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi);
            if (process == null) return (127, "Could not start " + exe);
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(60000))
            {
                try { process.Kill(true); } catch { }
                return (124, exe + " timed out");
            }
            return (process.ExitCode, (stdout + " " + stderr).Trim());
        }
        catch (Exception ex)
        {
            return (1, ex.Message);
        }
    }

    /// <summary>
    /// Writes a file atomically inside a trusted directory: rejects reparse points, writes
    /// with CreateNew to a random sibling temp file, locks the temp file ACL, then replaces
    /// the target.
    /// </summary>
    public static void WriteAllTextAtomic(string path, string content, Encoding encoding, bool restrictAcl = true)
    {
        string full = Path.GetFullPath(path);
        string? dir = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(dir)) throw new InvalidOperationException("Invalid target path: " + full);
        RejectReparsePoint(dir);
        if (File.Exists(full)) RejectReparsePoint(full);

        Directory.CreateDirectory(dir);
        RejectReparsePoint(dir);

        string temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, encoding))
            {
                writer.Write(content);
                writer.Flush();
                stream.Flush(true);
            }
            if (restrictAcl) ApplyFileAcl(temp);
            RejectReparsePoint(full);
            File.Move(temp, full, true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    /// <summary>
    /// Opens a trusted file for reading and verifies that the handle's final path is exactly
    /// the requested path (not a symlink target) and that the opened file is not a reparse
    /// point. The returned stream is positioned at the beginning.
    /// </summary>
    public static FileStream OpenReadExact(string path)
    {
        string full = Path.GetFullPath(path);
        RejectReparsePoint(full);
        var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
            FileOptions.SequentialScan);
        try
        {
            ValidateHandlePath(stream.SafeFileHandle, full);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Verifies that an opened handle refers to the expected path. Throws IOException when the
    /// handle resolves to a different path (for example after a symlink swap).
    /// </summary>
    public static void ValidateHandlePath(SafeFileHandle handle, string expectedPath)
    {
        if (handle.IsInvalid || handle.IsClosed)
            throw new IOException("Invalid file handle.");
        string? finalPath = GetFinalPath(handle);
        if (string.IsNullOrEmpty(finalPath))
            throw new IOException("Could not resolve the opened file path (Win32 " + Marshal.GetLastWin32Error() + ").");
        string actual = NormalizeDevicePath(finalPath!);
        string expected = Path.GetFullPath(expectedPath);
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new IOException(
                "Opened file identity mismatch: expected '" + expected + "' but handle resolves to '" + actual + "'.");
    }

    private static string NormalizeDevicePath(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return @"\\" + path.Substring(8);
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path.Substring(4);
        return path;
    }

    private static string? GetFinalPath(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(1024);
        uint size = (uint)buffer.Capacity;
        uint result = GetFinalPathNameByHandleW(handle, buffer, size, 0);
        if (result == 0) return null;
        if (result >= size)
        {
            buffer = new StringBuilder((int)result + 1);
            size = (uint)buffer.Capacity;
            result = GetFinalPathNameByHandleW(handle, buffer, size, 0);
            if (result == 0) return null;
        }
        return buffer.ToString();
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle hFile, StringBuilder lpszFilePath,
        uint cchFilePath, uint dwFlags);
}
