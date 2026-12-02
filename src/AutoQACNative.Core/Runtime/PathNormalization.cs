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

        if (IsLexicalEqualOrSubdirectory(normalizedCandidate, normalizedBase))
        {
            return true;
        }

        var resolvedCandidate = TryResolveLinkTargets(normalizedCandidate);
        var resolvedBase = TryResolveLinkTargets(normalizedBase);
        return IsLexicalEqualOrSubdirectory(resolvedCandidate, resolvedBase);
    }

    private static bool IsLexicalEqualOrSubdirectory(string normalizedCandidate, string normalizedBase)
    {
        if (normalizedCandidate.Equals(normalizedBase, PathComparison))
        {
            return true;
        }

        return normalizedCandidate.StartsWith(EnsureTrailingSeparator(normalizedBase), PathComparison);
    }

    private static string TryResolveLinkTargets(string normalizedPath)
    {
        var current = normalizedPath;
        var trailingSegments = new Stack<string>();

        while (!string.IsNullOrEmpty(current) && !Directory.Exists(current) && !File.Exists(current))
        {
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || parent.Equals(current, PathComparison))
            {
                return normalizedPath;
            }

            var segment = Path.GetFileName(current);
            if (!string.IsNullOrEmpty(segment))
            {
                trailingSegments.Push(segment);
            }

            current = parent;
        }

        var resolvedExisting = ResolveExistingPathLinks(current);
        var combined = resolvedExisting;
        while (trailingSegments.Count > 0)
        {
            combined = Path.Combine(combined, trailingSegments.Pop());
        }

        return TryNormalizeDirectoryPath(combined) ?? normalizedPath;
    }

    private static string ResolveExistingPathLinks(string existingPath)
    {
        const int maxHops = 16;
        var current = existingPath;

        for (var hop = 0; hop < maxHops; hop++)
        {
            var root = Path.GetPathRoot(current);
            if (string.IsNullOrEmpty(root))
            {
                return current;
            }

            var relative = current[root.Length..];
            if (string.IsNullOrEmpty(relative))
            {
                return current;
            }

            var segments = relative.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);

            var prefix = root;
            var redirected = false;

            for (var i = 0; i < segments.Length; i++)
            {
                prefix = Path.Combine(prefix, segments[i]);
                FileSystemInfo? resolved = null;
                try
                {
                    if (Directory.Exists(prefix))
                    {
                        resolved = new DirectoryInfo(prefix).ResolveLinkTarget(returnFinalTarget: true);
                    }
                    else if (File.Exists(prefix))
                    {
                        resolved = new FileInfo(prefix).ResolveLinkTarget(returnFinalTarget: true);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    return current;
                }

                if (resolved is null)
                {
                    continue;
                }

                var rebuilt = resolved.FullName;
                for (var j = i + 1; j < segments.Length; j++)
                {
                    rebuilt = Path.Combine(rebuilt, segments[j]);
                }

                var next = TryNormalizeDirectoryPath(rebuilt);
                if (next is null || next.Equals(current, PathComparison))
                {
                    return current;
                }

                current = next;
                redirected = true;
                break;
            }

            if (!redirected)
            {
                return current;
            }
        }

        return current;
    }
}
