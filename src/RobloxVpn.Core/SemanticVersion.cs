using System.Globalization;
using System.Text.RegularExpressions;

namespace RobloxVpn.Core;

/// <summary>
/// Small SemVer-compatible version value used by the update check. It accepts the two- to
/// four-part versions produced by MSBuild/Windows (2.3.3, 2.4.0.0) and pre-release suffixes
/// such as 2.4.0-dev and 2.4.0-rc.1.
/// </summary>
public readonly struct SemanticVersion : IComparable<SemanticVersion>, IEquatable<SemanticVersion>
{
    private static readonly Regex Pattern = new(
        @"^[vV]?(?<core>\d+(?:\.\d+){0,3})(?:-(?<pre>[0-9A-Za-z\-]+(?:\.[0-9A-Za-z\-]+)*))?(?:\+[0-9A-Za-z\-.]+)?$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string PreRelease { get; }

    public bool IsPreRelease => !string.IsNullOrEmpty(PreRelease);

    private SemanticVersion(int major, int minor, int patch, string preRelease)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        PreRelease = preRelease ?? "";
    }

    public static bool TryParse(string? text, out SemanticVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var match = Pattern.Match(text.Trim());
        if (!match.Success) return false;

        string[] parts = match.Groups["core"].Value.Split('.');
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major) ||
            !int.TryParse(parts.Length > 1 ? parts[1] : "0", NumberStyles.None, CultureInfo.InvariantCulture, out int minor) ||
            !int.TryParse(parts.Length > 2 ? parts[2] : "0", NumberStyles.None, CultureInfo.InvariantCulture, out int patch))
        {
            return false;
        }

        // A fourth component (revision) is accepted but ignored for ordering; builds such as
        // Windows file versions use it for revision metadata.
        version = new SemanticVersion(major, minor, patch,
            match.Groups["pre"].Success ? match.Groups["pre"].Value : "");
        return true;
    }

    public static SemanticVersion Parse(string text)
    {
        if (!TryParse(text, out var version))
            throw new FormatException("Invalid version: " + text);
        return version;
    }

    public int CompareTo(SemanticVersion other)
    {
        int result = Major.CompareTo(other.Major);
        if (result != 0) return result;
        result = Minor.CompareTo(other.Minor);
        if (result != 0) return result;
        result = Patch.CompareTo(other.Patch);
        if (result != 0) return result;

        // A release is newer than any pre-release of the same core version.
        if (!IsPreRelease && !other.IsPreRelease) return 0;
        if (!IsPreRelease) return 1;
        if (!other.IsPreRelease) return -1;

        string[] left = PreRelease.Split('.');
        string[] right = other.PreRelease.Split('.');
        for (int i = 0; i < Math.Max(left.Length, right.Length); i++)
        {
            if (i >= left.Length) return -1;
            if (i >= right.Length) return 1;

            bool leftNumeric = int.TryParse(left[i], NumberStyles.None, CultureInfo.InvariantCulture, out int leftNumber);
            bool rightNumeric = int.TryParse(right[i], NumberStyles.None, CultureInfo.InvariantCulture, out int rightNumber);
            if (leftNumeric && rightNumeric)
            {
                result = leftNumber.CompareTo(rightNumber);
                if (result != 0) return result;
            }
            else if (leftNumeric != rightNumeric)
            {
                // Numeric identifiers have lower precedence than non-numeric identifiers.
                return leftNumeric ? -1 : 1;
            }
            else
            {
                result = string.Compare(left[i], right[i], StringComparison.OrdinalIgnoreCase);
                if (result != 0) return result;
            }
        }
        return 0;
    }

    public bool Equals(SemanticVersion other) => CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is SemanticVersion other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, PreRelease.ToLowerInvariant());

    public override string ToString()
        => IsPreRelease ? $"{Major}.{Minor}.{Patch}-{PreRelease}" : $"{Major}.{Minor}.{Patch}";

    public static bool operator <(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) < 0;
    public static bool operator >(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) > 0;
    public static bool operator <=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) >= 0;
}
