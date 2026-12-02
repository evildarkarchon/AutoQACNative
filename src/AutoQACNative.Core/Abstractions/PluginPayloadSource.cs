namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Source of patched Plugin bytes to be committed atomically (either an in-memory buffer or a staged file).
/// </summary>
public sealed class PluginPayloadSource
{
    private const int StreamBufferSize = 65_536;

    private readonly ReadOnlyMemory<byte>? _bytes;
    private readonly string? _stagedFilePath;

    private PluginPayloadSource(ReadOnlyMemory<byte> bytes)
    {
        _bytes = bytes;
        Length = bytes.Length;
    }

    private PluginPayloadSource(string stagedFilePath, long length)
    {
        _stagedFilePath = stagedFilePath;
        Length = length;
    }

    public long Length { get; }

    public static PluginPayloadSource FromBytes(ReadOnlyMemory<byte> bytes)
        => new(bytes);

    public static PluginPayloadSource FromFile(string stagedFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagedFilePath);
        var fullPath = Path.GetFullPath(stagedFilePath);
        var info = new FileInfo(fullPath);
        if (!info.Exists)
        {
            throw new FileNotFoundException($"Staged Plugin payload file not found: '{fullPath}'.", fullPath);
        }

        return new PluginPayloadSource(fullPath, info.Length);
    }

    public Task<uint> ComputeCrc32Async(
        IPluginCrc32Hasher crc32Hasher,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(crc32Hasher);

        if (_bytes is { } memory)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(crc32Hasher.ComputeCrc32(memory.Span));
        }

        return crc32Hasher.ComputeCrc32Async(_stagedFilePath!, bypassCache: true, cancellationToken);
    }

    public async Task WriteToStreamAsync(
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);

        if (_bytes is { } memory)
        {
            await destination.WriteAsync(memory, cancellationToken).ConfigureAwait(false);
            return;
        }

        await using var source = new FileStream(
            _stagedFilePath!,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: StreamBufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        await source.CopyToAsync(destination, StreamBufferSize, cancellationToken).ConfigureAwait(false);
    }
}
