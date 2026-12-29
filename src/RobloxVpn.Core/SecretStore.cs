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

        var protectedBytes = Convert.FromBase64String(File.ReadAllText(AppPaths.EnvPasswordFile).Trim());
        var bytes = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(bytes);
    }

    public static void WriteEnvironmentPassword(string password)
    {
        Directory.CreateDirectory(AppPaths.SecretsDir);
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(password), null,
            DataProtectionScope.CurrentUser);
        File.WriteAllText(AppPaths.EnvPasswordFile, Convert.ToBase64String(bytes));
    }
}
