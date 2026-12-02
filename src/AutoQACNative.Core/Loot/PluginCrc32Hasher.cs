using System.Collections.Concurrent;
using System.IO.Hashing;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Runtime;

namespace AutoQACNative.Core.Loot;

/// <summary>
/// IEEE 802.3 CRC-32 raw-file hasher using <see cref="Crc32.GetCurrentHashAsUInt32"/>
/// (avoiding Little-Endian byte-order reversal) with (Path, FileSize, LastWriteTimeUtc) caching.
/// </summary>
public sealed class PluginCrc32Hasher : IPluginCrc32Hasher
{
    private const int StreamBufferSize = 65_536;

    private readonly ConcurrentDictionary<string, CachedFileCrc> _cache = new(PathNormalization.PathComparer);

    public async Task<uint> ComputeCrc32Async(
        string filePath,
        bool bypassCache = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var fullPath = Path.GetFullPath(filePath);
        var fileInfo = new FileInfo(fullPath);
        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException($"Plugin file not found for CRC-32 calculation: '{fullPath}'.", fullPath);
        }

        var fileSize = fileInfo.Length;
        var lastWriteTicks = fileInfo.LastWriteTimeUtc.Ticks;

        if (!bypassCache
            && _cache.TryGetValue(fullPath, out var cached)
            && cached.FileSize == fileSize
            && cached.LastWriteTimeUtcTicks == lastWriteTicks)
        {
            return cached.Crc32;
        }

        var crc32 = new Crc32();
        await using (var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: StreamBufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            await crc32.AppendAsync(stream, cancellationToken).ConfigureAwait(false);
        }

        var hash = crc32.GetCurrentHashAsUInt32();
        _cache[fullPath] = new CachedFileCrc(fileSize, lastWriteTicks, hash);
        return hash;
    }

    public uint ComputeCrc32(ReadOnlySpan<byte> data)
        => Crc32.HashToUInt32(data);

    public void ClearCache()
        => _cache.Clear();

    private readonly record struct CachedFileCrc(long FileSize, long LastWriteTimeUtcTicks, uint Crc32);
}
