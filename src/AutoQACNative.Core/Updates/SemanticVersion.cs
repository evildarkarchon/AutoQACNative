using System.Globalization;

namespace AutoQACNative.Core.Updates;

/// <summary>
/// Immutable Semantic Versioning 2.0.0 version representation supporting optional leading 'v'/'V' prefixes,
/// prerelease identifiers, and build metadata.
/// </summary>
public readonly record struct SemanticVersion : IComparable<SemanticVersion>
{
    private readonly string[] _prereleaseIdentifiers;

    private SemanticVersion(
        int major,
        int minor,
        int patch,
        string? prerelease,
        string[] prereleaseIdentifiers,
        string? buildMetadata)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        Prerelease = prerelease;
        _prereleaseIdentifiers = prereleaseIdentifiers;
        BuildMetadata = buildMetadata;
    }

    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string? Prerelease { get; }
    public string? BuildMetadata { get; }

    public bool IsPrerelease => !string.IsNullOrEmpty(Prerelease);

    /// <summary>
    /// Canonical SemVer string without leading 'v' prefix and without build metadata (e.g., "1.2.3" or "1.2.3-beta.1").
    /// </summary>
    public string NormalizedString => IsPrerelease
        ? $"{Major}.{Minor}.{Patch}-{Prerelease}"
        : $"{Major}.{Minor}.{Patch}";

    public override string ToString() => string.IsNullOrEmpty(BuildMetadata)
        ? NormalizedString
        : $"{NormalizedString}+{BuildMetadata}";

    public static SemanticVersion Parse(string value)
    {
        if (!TryParse(value, out var version))
        {
            throw new FormatException($"'{value}' is not a valid Semantic Version (SemVer 2.0.0).");
        }

        return version;
    }

    public static bool TryParse(string? value, out SemanticVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var span = value.AsSpan().Trim();
        if (span.Length > 0 && (span[0] == 'v' || span[0] == 'V'))
        {
            span = span[1..];
        }

        if (span.IsEmpty)
        {
            return false;
        }

        // Split optional +buildmetadata
        string? buildMetadata = null;
        var plusIndex = span.IndexOf('+');
        if (plusIndex >= 0)
        {
            var buildSpan = span[(plusIndex + 1)..];
            if (!IsValidDotSeparatedIdentifiers(buildSpan, allowLeadingZerosInNumeric: true))
            {
                return false;
            }

            buildMetadata = buildSpan.ToString();
            span = span[..plusIndex];
        }

        // Split optional -prerelease
        string? prerelease = null;
        var prereleaseIdentifiers = Array.Empty<string>();
        var dashIndex = span.IndexOf('-');
        if (dashIndex >= 0)
        {
            var preSpan = span[(dashIndex + 1)..];
            if (!IsValidDotSeparatedIdentifiers(preSpan, allowLeadingZerosInNumeric: false))
            {
                return false;
            }

            prerelease = preSpan.ToString();
            prereleaseIdentifiers = prerelease.Split('.');
            span = span[..dashIndex];
        }

        // Parse MAJOR.MINOR.PATCH (strictly 3 dot-separated non-negative integers without leading zeros)
        var firstDot = span.IndexOf('.');
        if (firstDot <= 0)
        {
            return false;
        }

        var remainder = span[(firstDot + 1)..];
        var secondDot = remainder.IndexOf('.');
        if (secondDot <= 0)
        {
            return false;
        }

        var majorSpan = span[..firstDot];
        var minorSpan = remainder[..secondDot];
        var patchSpan = remainder[(secondDot + 1)..];

        if (patchSpan.IndexOf('.') >= 0)
        {
            return false;
        }

        if (!TryParseCoreComponent(majorSpan, out var major)
            || !TryParseCoreComponent(minorSpan, out var minor)
            || !TryParseCoreComponent(patchSpan, out var patch))
        {
            return false;
        }

        version = new SemanticVersion(
            major,
            minor,
            patch,
            prerelease,
            prereleaseIdentifiers,
            buildMetadata);
        return true;
    }

    public int CompareTo(SemanticVersion other)
    {
        var cmp = Major.CompareTo(other.Major);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0)
        {
            return cmp;
        }

        var leftIds = _prereleaseIdentifiers ?? Array.Empty<string>();
        var rightIds = other._prereleaseIdentifiers ?? Array.Empty<string>();

        if (leftIds.Length == 0 && rightIds.Length == 0)
        {
            return 0;
        }

        if (leftIds.Length == 0)
        {
            return 1; // Stable > prerelease
        }

        if (rightIds.Length == 0)
        {
            return -1; // Prerelease < stable
        }

        var minLen = Math.Min(leftIds.Length, rightIds.Length);
        for (var i = 0; i < minLen; i++)
        {
            cmp = ComparePrereleaseIdentifier(leftIds[i], rightIds[i]);
            if (cmp != 0)
            {
                return cmp;
            }
        }

        return leftIds.Length.CompareTo(rightIds.Length);
    }

    public bool Equals(SemanticVersion other) => CompareTo(other) == 0;

    public override int GetHashCode()
        => HashCode.Combine(Major, Minor, Patch, Prerelease);

    public static bool operator <(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) < 0;
    public static bool operator <=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) > 0;
    public static bool operator >=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) >= 0;

    private static bool TryParseCoreComponent(ReadOnlySpan<char> span, out int value)
    {
        value = 0;
        if (span.IsEmpty || (span.Length > 1 && span[0] == '0'))
        {
            return false;
        }

        foreach (var ch in span)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return int.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool IsValidDotSeparatedIdentifiers(ReadOnlySpan<char> span, bool allowLeadingZerosInNumeric)
    {
        if (span.IsEmpty)
        {
            return false;
        }

        var remaining = span;
        while (true)
        {
            var dotIndex = remaining.IndexOf('.');
            var segment = dotIndex >= 0 ? remaining[..dotIndex] : remaining;
            if (segment.IsEmpty)
            {
                return false;
            }

            var allDigits = true;
            foreach (var ch in segment)
            {
                var isDigit = ch is >= '0' and <= '9';
                var isValidChar = isDigit
                    || (ch is >= 'A' and <= 'Z')
                    || (ch is >= 'a' and <= 'z')
                    || ch == '-';

                if (!isValidChar)
                {
                    return false;
                }

                if (!isDigit)
                {
                    allDigits = false;
                }
            }

            if (!allowLeadingZerosInNumeric && allDigits && segment.Length > 1 && segment[0] == '0')
            {
                return false;
            }

            if (dotIndex < 0)
            {
                break;
            }

            remaining = remaining[(dotIndex + 1)..];
        }

        return true;
    }

    private static int ComparePrereleaseIdentifier(string left, string right)
    {
        var leftNumeric = IsAsciiDigitsOnly(left);
        var rightNumeric = IsAsciiDigitsOnly(right);

        if (leftNumeric && rightNumeric)
        {
            // Compare arbitrarily long non-negative decimal integers without overflow.
            if (left.Length != right.Length)
            {
                return left.Length.CompareTo(right.Length);
            }

            return string.CompareOrdinal(left, right);
        }

        if (leftNumeric != rightNumeric)
        {
            return leftNumeric ? -1 : 1; // Numeric < non-numeric per SemVer 2.0.0 §11.4.3
        }

        return string.CompareOrdinal(left, right);
    }

    private static bool IsAsciiDigitsOnly(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }
}
