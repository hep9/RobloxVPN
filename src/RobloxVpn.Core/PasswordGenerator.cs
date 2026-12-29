using System.Security.Cryptography;

namespace RobloxVpn.Core;

/// <summary>Cryptographically random passwords for the environment account.</summary>
public static class PasswordGenerator
{
    /// <summary>Strong 32-character password (base64url) stored DPAPI-protected for the launcher.</summary>
    public static string Strong()
    {
        var bytes = RandomNumberGenerator.GetBytes(24);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    /// <summary>
    /// Keyboard-friendly temporary password used only during the one-time interactive
    /// browser-default step. It is rotated back to a strong secret when that step finishes.
    /// </summary>
    public static string Readable()
    {
        var bytes = RandomNumberGenerator.GetBytes(4);
        return "Roblox-" + Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
