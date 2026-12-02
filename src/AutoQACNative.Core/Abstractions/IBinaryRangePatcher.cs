namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// A half-open source-coordinate byte range edit <c>[StartOffset, EndOffsetExclusive)</c>
/// replaced verbatim by <see cref="ReplacementBytes"/>.
/// Empty <see cref="ReplacementBytes"/> represents an excision; equal start/end offsets represent an insertion.
/// </summary>
public readonly record struct BinaryRangePatch
{
    public long StartOffset { get; }
    public long EndOffsetExclusive { get; }
    public ReadOnlyMemory<byte> ReplacementBytes { get; }

    public BinaryRangePatch(long startOffset, long endOffsetExclusive, ReadOnlyMemory<byte> replacementBytes)
    {
        if (startOffset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(startOffset), startOffset, "Patch start offset must be non-negative.");
        }

        if (endOffsetExclusive < startOffset)
        {
            throw new ArgumentOutOfRangeException(
                nameof(endOffsetExclusive),
                endOffsetExclusive,
                $"Patch end offset ({endOffsetExclusive}) must be greater than or equal to start offset ({startOffset}).");
        }

        StartOffset = startOffset;
        EndOffsetExclusive = endOffsetExclusive;
        ReplacementBytes = replacementBytes;
    }

    public long RemovedLength => EndOffsetExclusive - StartOffset;
    public long DeltaLength => ReplacementBytes.Length - RemovedLength;
    public bool IsDeletion => RemovedLength > 0 && ReplacementBytes.IsEmpty;
    public bool IsInsertion => RemovedLength == 0 && !ReplacementBytes.IsEmpty;
    public bool IsNoOp => RemovedLength == 0 && ReplacementBytes.IsEmpty;

    public static BinaryRangePatch Delete(long startOffset, long endOffsetExclusive)
        => new(startOffset, endOffsetExclusive, ReadOnlyMemory<byte>.Empty);

    public static BinaryRangePatch Insert(long offset, ReadOnlyMemory<byte> bytes)
        => new(offset, offset, bytes);

    public static BinaryRangePatch Replace(long startOffset, long endOffsetExclusive, ReadOnlyMemory<byte> replacementBytes)
        => new(startOffset, endOffsetExclusive, replacementBytes);
}

/// <summary>
/// Accounting summary returned after streaming a sorted non-overlapping patch plan.
/// </summary>
public readonly record struct BinaryRangePatchResult(
    long SourceLength,
    long OutputLength,
    int PatchCount,
    long BytesCopiedUntouched,
    long BytesWrittenFromPatches,
    long BytesRemoved);

/// <summary>
/// Streaming sorted non-overlapping range-patcher replacing Mutagen's BinaryFileProcessor (ADR-0001).
/// Copies untouched source byte spans verbatim in O(1) deletion memory.
/// </summary>
public interface IBinaryRangePatcher
{
    /// <summary>
    /// Validates that <paramref name="sortedPatches"/> are sorted, disjoint, and within <c>[0, sourceLength]</c>,
    /// returning the exact resulting output byte length.
    /// </summary>
    long ValidateAndComputeOutputLength(long sourceLength, IReadOnlyList<BinaryRangePatch> sortedPatches);

    /// <summary>
    /// Sorts <paramref name="patches"/> by <c>(StartOffset, EndOffsetExclusive)</c> and validates bounds and disjointness.
    /// </summary>
    IReadOnlyList<BinaryRangePatch> SortAndValidate(long sourceLength, IEnumerable<BinaryRangePatch> patches);

    /// <summary>
    /// Synchronously streams untouched spans from <paramref name="source"/> interspersed with
    /// <paramref name="sortedPatches"/> into <paramref name="destination"/>.
    /// </summary>
    BinaryRangePatchResult Apply(
        Stream source,
        Stream destination,
        IReadOnlyList<BinaryRangePatch> sortedPatches,
        long? sourceLength = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Asynchronously streams untouched spans from <paramref name="source"/> interspersed with
    /// <paramref name="sortedPatches"/> into <paramref name="destination"/>.
    /// </summary>
    Task<BinaryRangePatchResult> ApplyAsync(
        Stream source,
        Stream destination,
        IReadOnlyList<BinaryRangePatch> sortedPatches,
        long? sourceLength = null,
        CancellationToken cancellationToken = default);
}
