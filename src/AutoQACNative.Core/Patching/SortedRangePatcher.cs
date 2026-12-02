using System.Buffers;
using AutoQACNative.Core.Abstractions;

namespace AutoQACNative.Core.Patching;

/// <summary>
/// Streaming sorted non-overlapping range-patcher replacing Mutagen's BinaryFileProcessor (ADR-0001).
/// Copies untouched source spans verbatim in O(1) deletion memory, handles short reads,
/// and enforces 4 MiB cooperative cancellation checkpoints.
/// </summary>
public sealed class SortedRangePatcher : IBinaryRangePatcher
{
    public const int CancellationCheckIntervalBytes = 4 * 1024 * 1024;
    private const int CopyBufferSize = 65_536;

    public long ValidateAndComputeOutputLength(long sourceLength, IReadOnlyList<BinaryRangePatch> sortedPatches)
    {
        ArgumentNullException.ThrowIfNull(sortedPatches);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceLength);

        long previousEnd = 0;
        long totalDelta = 0;

        for (var i = 0; i < sortedPatches.Count; i++)
        {
            var patch = sortedPatches[i];
            if (patch.StartOffset < 0 || patch.EndOffsetExclusive < patch.StartOffset)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(sortedPatches),
                    $"Patch at index {i} has invalid range [{patch.StartOffset}, {patch.EndOffsetExclusive}).");
            }

            if (patch.EndOffsetExclusive > sourceLength)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(sortedPatches),
                    $"Patch at index {i} range [{patch.StartOffset}, {patch.EndOffsetExclusive}) exceeds source length {sourceLength}.");
            }

            if (patch.StartOffset < previousEnd)
            {
                throw new ArgumentException(
                    $"Patch at index {i} range [{patch.StartOffset}, {patch.EndOffsetExclusive}) overlaps or is out of order with previous patch ending at {previousEnd}.",
                    nameof(sortedPatches));
            }

            previousEnd = patch.EndOffsetExclusive;
            checked
            {
                totalDelta += patch.DeltaLength;
            }
        }

        return checked(sourceLength + totalDelta);
    }

    public IReadOnlyList<BinaryRangePatch> SortAndValidate(long sourceLength, IEnumerable<BinaryRangePatch> patches)
    {
        ArgumentNullException.ThrowIfNull(patches);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceLength);

        var list = patches as BinaryRangePatch[] ?? patches.ToArray();
        Array.Sort(list, static (a, b) =>
        {
            var startComparison = a.StartOffset.CompareTo(b.StartOffset);
            return startComparison != 0
                ? startComparison
                : a.EndOffsetExclusive.CompareTo(b.EndOffsetExclusive);
        });

        _ = ValidateAndComputeOutputLength(sourceLength, list);
        return list;
    }

    public BinaryRangePatchResult Apply(
        Stream source,
        Stream destination,
        IReadOnlyList<BinaryRangePatch> sortedPatches,
        long? sourceLength = null,
        CancellationToken cancellationToken = default)
    {
        ValidateStreams(source, destination);
        ArgumentNullException.ThrowIfNull(sortedPatches);

        var effectiveSourceLength = ResolveSourceLength(source, sourceLength);
        var expectedOutputLength = ValidateAndComputeOutputLength(effectiveSourceLength, sortedPatches);
        cancellationToken.ThrowIfCancellationRequested();

        if (source.CanSeek && source.Position != 0)
        {
            source.Seek(0, SeekOrigin.Begin);
        }

        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            long sourceOffset = 0;
            long bytesSinceCancelCheck = 0;
            long bytesCopiedUntouched = 0;
            long bytesWrittenFromPatches = 0;
            long bytesRemoved = 0;

            for (var i = 0; i < sortedPatches.Count; i++)
            {
                var patch = sortedPatches[i];
                var gapLength = patch.StartOffset - sourceOffset;
                if (gapLength > 0)
                {
                    CopyExact(source, destination, gapLength, buffer, ref bytesSinceCancelCheck, cancellationToken);
                    bytesCopiedUntouched += gapLength;
                }

                var removedLength = patch.RemovedLength;
                if (removedLength > 0)
                {
                    SkipExact(source, patch.EndOffsetExclusive, removedLength, buffer, ref bytesSinceCancelCheck, cancellationToken);
                    bytesRemoved += removedLength;
                }

                if (!patch.ReplacementBytes.IsEmpty)
                {
                    WriteReplacementChunked(destination, patch.ReplacementBytes.Span, ref bytesSinceCancelCheck, cancellationToken);
                    bytesWrittenFromPatches += patch.ReplacementBytes.Length;
                }

                sourceOffset = patch.EndOffsetExclusive;
            }

            var tailLength = effectiveSourceLength - sourceOffset;
            if (tailLength > 0)
            {
                CopyExact(source, destination, tailLength, buffer, ref bytesSinceCancelCheck, cancellationToken);
                bytesCopiedUntouched += tailLength;
            }

            var totalWritten = bytesCopiedUntouched + bytesWrittenFromPatches;
            if (totalWritten != expectedOutputLength)
            {
                throw new InvalidDataException(
                    $"Patched output length mismatch: expected {expectedOutputLength} bytes, wrote {totalWritten} bytes.");
            }

            return new BinaryRangePatchResult(
                SourceLength: effectiveSourceLength,
                OutputLength: totalWritten,
                PatchCount: sortedPatches.Count,
                BytesCopiedUntouched: bytesCopiedUntouched,
                BytesWrittenFromPatches: bytesWrittenFromPatches,
                BytesRemoved: bytesRemoved);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public async Task<BinaryRangePatchResult> ApplyAsync(
        Stream source,
        Stream destination,
        IReadOnlyList<BinaryRangePatch> sortedPatches,
        long? sourceLength = null,
        CancellationToken cancellationToken = default)
    {
        ValidateStreams(source, destination);
        ArgumentNullException.ThrowIfNull(sortedPatches);

        var effectiveSourceLength = ResolveSourceLength(source, sourceLength);
        var expectedOutputLength = ValidateAndComputeOutputLength(effectiveSourceLength, sortedPatches);
        cancellationToken.ThrowIfCancellationRequested();

        if (source.CanSeek && source.Position != 0)
        {
            source.Seek(0, SeekOrigin.Begin);
        }

        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            long sourceOffset = 0;
            long bytesSinceCancelCheck = 0;
            long bytesCopiedUntouched = 0;
            long bytesWrittenFromPatches = 0;
            long bytesRemoved = 0;

            for (var i = 0; i < sortedPatches.Count; i++)
            {
                var patch = sortedPatches[i];
                var gapLength = patch.StartOffset - sourceOffset;
                if (gapLength > 0)
                {
                    bytesSinceCancelCheck = await CopyExactAsync(
                        source,
                        destination,
                        gapLength,
                        buffer,
                        bytesSinceCancelCheck,
                        cancellationToken).ConfigureAwait(false);
                    bytesCopiedUntouched += gapLength;
                }

                var removedLength = patch.RemovedLength;
                if (removedLength > 0)
                {
                    bytesSinceCancelCheck = await SkipExactAsync(
                        source,
                        patch.EndOffsetExclusive,
                        removedLength,
                        buffer,
                        bytesSinceCancelCheck,
                        cancellationToken).ConfigureAwait(false);
                    bytesRemoved += removedLength;
                }

                if (!patch.ReplacementBytes.IsEmpty)
                {
                    bytesSinceCancelCheck = await WriteReplacementChunkedAsync(
                        destination,
                        patch.ReplacementBytes,
                        bytesSinceCancelCheck,
                        cancellationToken).ConfigureAwait(false);
                    bytesWrittenFromPatches += patch.ReplacementBytes.Length;
                }

                sourceOffset = patch.EndOffsetExclusive;
            }

            var tailLength = effectiveSourceLength - sourceOffset;
            if (tailLength > 0)
            {
                _ = await CopyExactAsync(
                    source,
                    destination,
                    tailLength,
                    buffer,
                    bytesSinceCancelCheck,
                    cancellationToken).ConfigureAwait(false);
                bytesCopiedUntouched += tailLength;
            }

            var totalWritten = bytesCopiedUntouched + bytesWrittenFromPatches;
            if (totalWritten != expectedOutputLength)
            {
                throw new InvalidDataException(
                    $"Patched output length mismatch: expected {expectedOutputLength} bytes, wrote {totalWritten} bytes.");
            }

            return new BinaryRangePatchResult(
                SourceLength: effectiveSourceLength,
                OutputLength: totalWritten,
                PatchCount: sortedPatches.Count,
                BytesCopiedUntouched: bytesCopiedUntouched,
                BytesWrittenFromPatches: bytesWrittenFromPatches,
                BytesRemoved: bytesRemoved);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void ValidateStreams(Stream source, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);

        if (!source.CanRead)
        {
            throw new ArgumentException("Source stream must be readable.", nameof(source));
        }

        if (!destination.CanWrite)
        {
            throw new ArgumentException("Destination stream must be writable.", nameof(destination));
        }
    }

    private static long ResolveSourceLength(Stream source, long? explicitSourceLength)
    {
        if (explicitSourceLength is { } explicitLength)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(explicitLength, nameof(explicitSourceLength));
            if (source.CanSeek && explicitLength > source.Length)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(explicitSourceLength),
                    explicitLength,
                    $"Explicit source length ({explicitLength}) exceeds seekable stream length ({source.Length}).");
            }

            return explicitLength;
        }

        if (!source.CanSeek)
        {
            throw new ArgumentException(
                "An explicit sourceLength must be provided when patching from a non-seekable stream.",
                nameof(explicitSourceLength));
        }

        return source.Length;
    }

    private static void CopyExact(
        Stream source,
        Stream destination,
        long byteCount,
        byte[] buffer,
        ref long bytesSinceCancelCheck,
        CancellationToken cancellationToken)
    {
        var remaining = byteCount;
        while (remaining > 0)
        {
            var toRead = (int)Math.Min(remaining, buffer.Length);
            var read = source.Read(buffer, 0, toRead);
            if (read == 0)
            {
                throw new EndOfStreamException(
                    $"Unexpected end of source stream while copying untouched span ({remaining} bytes remaining).");
            }

            destination.Write(buffer, 0, read);
            remaining -= read;
            AdvanceCancellationCheckpoint(ref bytesSinceCancelCheck, read, cancellationToken);
        }
    }

    private static async Task<long> CopyExactAsync(
        Stream source,
        Stream destination,
        long byteCount,
        byte[] buffer,
        long bytesSinceCancelCheck,
        CancellationToken cancellationToken)
    {
        var remaining = byteCount;
        while (remaining > 0)
        {
            var toRead = (int)Math.Min(remaining, buffer.Length);
            var read = await source.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException(
                    $"Unexpected end of source stream while copying untouched span ({remaining} bytes remaining).");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            remaining -= read;
            AdvanceCancellationCheckpoint(ref bytesSinceCancelCheck, read, cancellationToken);
        }

        return bytesSinceCancelCheck;
    }

    private static void SkipExact(
        Stream source,
        long targetEndOffset,
        long bytesToSkip,
        byte[] buffer,
        ref long bytesSinceCancelCheck,
        CancellationToken cancellationToken)
    {
        if (source.CanSeek)
        {
            source.Seek(targetEndOffset, SeekOrigin.Begin);
            return;
        }

        var remaining = bytesToSkip;
        while (remaining > 0)
        {
            var toRead = (int)Math.Min(remaining, buffer.Length);
            var read = source.Read(buffer, 0, toRead);
            if (read == 0)
            {
                throw new EndOfStreamException(
                    $"Unexpected end of source stream while skipping removed span ({remaining} bytes remaining).");
            }

            remaining -= read;
            AdvanceCancellationCheckpoint(ref bytesSinceCancelCheck, read, cancellationToken);
        }
    }

    private static async Task<long> SkipExactAsync(
        Stream source,
        long targetEndOffset,
        long bytesToSkip,
        byte[] buffer,
        long bytesSinceCancelCheck,
        CancellationToken cancellationToken)
    {
        if (source.CanSeek)
        {
            source.Seek(targetEndOffset, SeekOrigin.Begin);
            return bytesSinceCancelCheck;
        }

        var remaining = bytesToSkip;
        while (remaining > 0)
        {
            var toRead = (int)Math.Min(remaining, buffer.Length);
            var read = await source.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException(
                    $"Unexpected end of source stream while skipping removed span ({remaining} bytes remaining).");
            }

            remaining -= read;
            AdvanceCancellationCheckpoint(ref bytesSinceCancelCheck, read, cancellationToken);
        }

        return bytesSinceCancelCheck;
    }

    private static void WriteReplacementChunked(
        Stream destination,
        ReadOnlySpan<byte> bytes,
        ref long bytesSinceCancelCheck,
        CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < bytes.Length)
        {
            var chunkLength = Math.Min(bytes.Length - offset, CopyBufferSize);
            destination.Write(bytes.Slice(offset, chunkLength));
            offset += chunkLength;
            AdvanceCancellationCheckpoint(ref bytesSinceCancelCheck, chunkLength, cancellationToken);
        }
    }

    private static async Task<long> WriteReplacementChunkedAsync(
        Stream destination,
        ReadOnlyMemory<byte> bytes,
        long bytesSinceCancelCheck,
        CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < bytes.Length)
        {
            var chunkLength = Math.Min(bytes.Length - offset, CopyBufferSize);
            await destination.WriteAsync(bytes.Slice(offset, chunkLength), cancellationToken).ConfigureAwait(false);
            offset += chunkLength;
            AdvanceCancellationCheckpoint(ref bytesSinceCancelCheck, chunkLength, cancellationToken);
        }

        return bytesSinceCancelCheck;
    }

    private static void AdvanceCancellationCheckpoint(
        ref long bytesSinceCancelCheck,
        int bytesProcessed,
        CancellationToken cancellationToken)
    {
        bytesSinceCancelCheck += bytesProcessed;
        if (bytesSinceCancelCheck >= CancellationCheckIntervalBytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bytesSinceCancelCheck %= CancellationCheckIntervalBytes;
        }
    }
}
