using System.Security.Cryptography;
using System.Text;

namespace RobloxVpn.Core;

/// <summary>DPAPI-protected storage for the isolated account's random password.</summary>
public static class SecretStore
{
    public static string ReadEnvironmentPassword()
    {
        if (!File.Exists(AppPaths.EnvPasswordFile))
            throw new FileNotFoundException("Environment account secret was not provisioned by the installer.",
                AppPaths.EnvPasswordFile);

        string text;
        using (var stream = SecureFileSystem.OpenReadExact(AppPaths.EnvPasswordFile))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            text = reader.ReadToEnd();
        var protectedBytes = Convert.FromBase64String(text.Trim());
        var bytes = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(bytes);
    }

    public static void WriteEnvironmentPassword(string password)
    {
        SecureFileSystem.EnsureSecureDirectory(AppPaths.SecretsDir, recursive: false);
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(password), null,
            DataProtectionScope.CurrentUser);
        SecureFileSystem.WriteAllTextAtomic(AppPaths.EnvPasswordFile, Convert.ToBase64String(bytes),
            new UTF8Encoding(false));
    }
}
