namespace AutoQACNative.Core.Runtime;

/// <summary>
/// Shared platform-aware path canonicalization and directory-containment helpers.
/// </summary>
internal static class PathNormalization
{
    public static StringComparison PathComparison { get; } = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    public static StringComparer PathComparer { get; } = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    public static string NormalizeDirectoryPath(string path)
        => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    public static string? TryNormalizeDirectoryPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        try
        {
            return NormalizeDirectoryPath(rawPath.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    public static string EnsureTrailingSeparator(string normalizedDirectoryPath)
        => Path.EndsInDirectorySeparator(normalizedDirectoryPath)
            ? normalizedDirectoryPath
            : normalizedDirectoryPath + Path.DirectorySeparatorChar;

    public static bool IsEqualOrSubdirectory(string candidatePath, string baseDirectoryPath)
    {
        var normalizedCandidate = TryNormalizeDirectoryPath(candidatePath);
        var normalizedBase = TryNormalizeDirectoryPath(baseDirectoryPath);
        if (normalizedCandidate is null || normalizedBase is null)
        {
            return false;
        }

        if (normalizedCandidate.Equals(normalizedBase, PathComparison))
        {
            return true;
        }

        return normalizedCandidate.StartsWith(EnsureTrailingSeparator(normalizedBase), PathComparison);
    }
}
