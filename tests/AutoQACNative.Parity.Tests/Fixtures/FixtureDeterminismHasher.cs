using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace AutoQACNative.Parity.Tests.Fixtures;

/// <summary>
/// Computes canonical, byte-deterministic lowercase hex SHA-256 digests (<c>fixtureInputSha256</c>)
/// over all materialized fixture files in a <c>Data/</c> directory.
/// </summary>
public static class FixtureDeterminismHasher
{
    /// <summary>
    /// Computes the deterministic SHA-256 digest over all files recursively inside
    /// <paramref name="dataDirectory"/>, sorted canonically by forward-slash relative path.
    /// </summary>
    public static string ComputeSha256FromDataDirectory(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        if (!Directory.Exists(dataDirectory))
        {
            throw new DirectoryNotFoundException($"Fixture Data directory does not exist: '{dataDirectory}'.");
        }

        var normalizedRoot = Path.GetFullPath(dataDirectory);
        var entries = Directory.EnumerateFiles(normalizedRoot, "*", SearchOption.AllDirectories)
            .Select(fullPath => (
                CanonicalPath: NormalizeRelativePath(Path.GetRelativePath(normalizedRoot, fullPath)),
                FullPath: fullPath))
            .OrderBy(static e => e.CanonicalPath, StringComparer.Ordinal)
            .ToArray();

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> lengthBuffer = stackalloc byte[8];
        Span<byte> nullSeparator = [0];

        foreach (var entry in entries)
        {
            var pathBytes = Encoding.UTF8.GetBytes(entry.CanonicalPath);
            hasher.AppendData(pathBytes);
            hasher.AppendData(nullSeparator);

            var content = File.ReadAllBytes(entry.FullPath);
            BinaryPrimitives.WriteInt64LittleEndian(lengthBuffer, content.LongLength);
            hasher.AppendData(lengthBuffer);
            hasher.AppendData(content);
        }

        return Convert.ToHexStringLower(hasher.GetHashAndReset());
    }

    /// <summary>
    /// Computes the exact same deterministic SHA-256 digest directly from in-memory
    /// <see cref="MaterializedFixtureFile"/> descriptors without touching disk.
    /// </summary>
    public static string ComputeSha256FromFiles(IEnumerable<MaterializedFixtureFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);

        var ordered = files
            .Select(static f => (
                CanonicalPath: NormalizeRelativePath(f.RelativePath),
                f.Content))
            .OrderBy(static e => e.CanonicalPath, StringComparer.Ordinal)
            .ToArray();

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> lengthBuffer = stackalloc byte[8];
        Span<byte> nullSeparator = [0];

        foreach (var entry in ordered)
        {
            var pathBytes = Encoding.UTF8.GetBytes(entry.CanonicalPath);
            hasher.AppendData(pathBytes);
            hasher.AppendData(nullSeparator);

            BinaryPrimitives.WriteInt64LittleEndian(lengthBuffer, entry.Content.LongLength);
            hasher.AppendData(lengthBuffer);
            hasher.AppendData(entry.Content);
        }

        return Convert.ToHexStringLower(hasher.GetHashAndReset());
    }

    internal static string NormalizeRelativePath(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);

        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        if (normalized.Length == 0 || normalized.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Invalid fixture relative path: '{relativePath}'.", nameof(relativePath));
        }

        return normalized;
    }
}
