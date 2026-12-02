using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Patching;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Patching;

public sealed class SortedRangePatcherTests
{
    private readonly SortedRangePatcher _patcher = new();

    [Fact]
    public void Apply_EmptyPatchList_CopiesSourceVerbatimByteForByte()
    {
        var sourceBytes = CreateDeterministicBytes(4096);
        using var source = new MemoryStream(sourceBytes, writable: false);
        using var destination = new MemoryStream();

        var result = _patcher.Apply(source, destination, Array.Empty<BinaryRangePatch>(), cancellationToken: TestContext.Current.CancellationToken);

        result.SourceLength.ShouldBe(sourceBytes.Length);
        result.OutputLength.ShouldBe(sourceBytes.Length);
        result.PatchCount.ShouldBe(0);
        result.BytesCopiedUntouched.ShouldBe(sourceBytes.Length);
        result.BytesWrittenFromPatches.ShouldBe(0);
        result.BytesRemoved.ShouldBe(0);
        destination.ToArray().ShouldBe(sourceBytes);
    }

    [Fact]
    public async Task ApplyAsync_SupportsInsertionDeletionReplacementAndPreservesUntouchedSpans()
    {
        // "0123456789ABCDEFGHIJ" (20 bytes)
        var sourceBytes = Encoding.ASCII.GetBytes("0123456789ABCDEFGHIJ");
        var patches = new[]
        {
            BinaryRangePatch.Insert(0, Encoding.ASCII.GetBytes("<<")),                  // insert at offset 0
            BinaryRangePatch.Delete(2, 5),                                              // delete "234"
            BinaryRangePatch.Replace(8, 12, Encoding.ASCII.GetBytes("[REPLACED]")),     // replace "89AB"
            BinaryRangePatch.Delete(16, 18),                                            // delete "GH"
            BinaryRangePatch.Insert(20, Encoding.ASCII.GetBytes(">>"))                  // insert at EOF
        };

        var expected = Encoding.ASCII.GetBytes("<<01567[REPLACED]CDEFIJ>>");

        _patcher.ValidateAndComputeOutputLength(sourceBytes.Length, patches).ShouldBe(expected.Length);

        using var source = new MemoryStream(sourceBytes, writable: false);
        using var destination = new MemoryStream();

        var result = await _patcher.ApplyAsync(source, destination, patches, cancellationToken: TestContext.Current.CancellationToken);

        result.SourceLength.ShouldBe(20);
        result.OutputLength.ShouldBe(expected.Length);
        result.PatchCount.ShouldBe(5);
        result.BytesRemoved.ShouldBe(9); // 3 + 4 + 2
        result.BytesWrittenFromPatches.ShouldBe(14); // 2 + 10 + 2
        result.BytesCopiedUntouched.ShouldBe(11); // 20 - 9
        destination.ToArray().ShouldBe(expected);
    }

    [Fact]
    public void Apply_HandlesOffsetZeroFullDeletionAndEofOnlyInsertion()
    {
        var sourceBytes = CreateDeterministicBytes(10_000);

        // Full deletion from offset 0 -> 0-byte output (regression against BinaryFileProcessor offset-0 freeze)
        using (var source = new MemoryStream(sourceBytes, writable: false))
        using (var dest = new MemoryStream())
        {
            var res = _patcher.Apply(source, dest, [BinaryRangePatch.Delete(0, sourceBytes.Length)], cancellationToken: TestContext.Current.CancellationToken);
            res.OutputLength.ShouldBe(0);
            res.BytesRemoved.ShouldBe(sourceBytes.Length);
            dest.Length.ShouldBe(0);
        }

        // EOF insertion only (regression against BinaryFileProcessor HasProcessing/EOF drop)
        var tail = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF };
        using (var source = new MemoryStream(sourceBytes, writable: false))
        using (var dest = new MemoryStream())
        {
            var res = _patcher.Apply(source, dest, [BinaryRangePatch.Insert(sourceBytes.Length, tail)], cancellationToken: TestContext.Current.CancellationToken);
            res.OutputLength.ShouldBe(sourceBytes.Length + 4);
            var output = dest.ToArray();
            output.AsSpan(0, sourceBytes.Length).SequenceEqual(sourceBytes).ShouldBeTrue();
            output.AsSpan(sourceBytes.Length).SequenceEqual(tail).ShouldBeTrue();
        }
    }

    [Fact]
    public void Apply_HandlesAdjacentEditsAndShortReadNonSeekableSourceStreams()
    {
        var sourceBytes = Encoding.ASCII.GetBytes("AAAABBBBCCCCDDDD");
        var patches = new[]
        {
            BinaryRangePatch.Replace(0, 4, Encoding.ASCII.GetBytes("11")),
            BinaryRangePatch.Delete(4, 8),
            BinaryRangePatch.Replace(8, 12, Encoding.ASCII.GetBytes("333333")),
            BinaryRangePatch.Insert(12, Encoding.ASCII.GetBytes("!"))
        };

        using var source = new ShortReadNonSeekableStream(sourceBytes, maxBytesPerRead: 3);
        using var dest = new MemoryStream();

        var result = _patcher.Apply(source, dest, patches, sourceLength: sourceBytes.Length, cancellationToken: TestContext.Current.CancellationToken);

        var expected = Encoding.ASCII.GetBytes("11333333!DDDD");
        result.OutputLength.ShouldBe(expected.Length);
        dest.ToArray().ShouldBe(expected);
    }

    [Fact]
    public void ValidateAndComputeOutputLength_RejectsOverlappingUnsortedAndOutOfBoundsRanges()
    {
        // Overlapping ranges: [10, 20) and [19, 25)
        Should.Throw<ArgumentException>(() => _patcher.ValidateAndComputeOutputLength(
            100,
            [BinaryRangePatch.Delete(10, 20), BinaryRangePatch.Delete(19, 25)]));

        // Insertion strictly inside a deletion range: [10, 20) and insert at 15
        Should.Throw<ArgumentException>(() => _patcher.ValidateAndComputeOutputLength(
            100,
            [BinaryRangePatch.Delete(10, 20), BinaryRangePatch.Insert(15, new byte[] { 1 })]));

        // Unsorted ranges: [30, 40) before [10, 20)
        Should.Throw<ArgumentException>(() => _patcher.ValidateAndComputeOutputLength(
            100,
            [BinaryRangePatch.Delete(30, 40), BinaryRangePatch.Delete(10, 20)]));

        // End offset exceeds sourceLength
        Should.Throw<ArgumentOutOfRangeException>(() => _patcher.ValidateAndComputeOutputLength(
            50,
            [BinaryRangePatch.Delete(40, 51)]));

        // Negative sourceLength
        Should.Throw<ArgumentOutOfRangeException>(() => _patcher.ValidateAndComputeOutputLength(
            -1,
            Array.Empty<BinaryRangePatch>()));
    }

    [Fact]
    public void SortAndValidate_SortsDisjointEditsAndStillRejectsOverlaps()
    {
        var unsorted = new[]
        {
            BinaryRangePatch.Delete(30, 40),
            BinaryRangePatch.Insert(10, new byte[] { 0xAA }),
            BinaryRangePatch.Replace(10, 20, new byte[] { 0xBB })
        };

        var sorted = _patcher.SortAndValidate(50, unsorted);
        sorted.Count.ShouldBe(3);
        sorted[0].StartOffset.ShouldBe(10);
        sorted[0].EndOffsetExclusive.ShouldBe(10);
        sorted[1].StartOffset.ShouldBe(10);
        sorted[1].EndOffsetExclusive.ShouldBe(20);
        sorted[2].StartOffset.ShouldBe(30);
        sorted[2].EndOffsetExclusive.ShouldBe(40);

        // Unsorted overlapping ranges must still be rejected after sorting
        Should.Throw<ArgumentException>(() => _patcher.SortAndValidate(
            50,
            [BinaryRangePatch.Delete(15, 25), BinaryRangePatch.Delete(10, 20)]));
    }

    [Fact]
    public void Apply_ChecksCancellationWithinFourMiBStreamingChunks()
    {
        const int totalLength = 10 * 1024 * 1024; // 10 MiB (> 2 x 4 MiB checkpoints)
        using var cts = new CancellationTokenSource();
        long bytesReadBeforeCancel = 0;

        using var source = new ThresholdCancellingStream(
            virtualZeroFilledLength: totalLength,
            cancelAfterBytes: 1024, // cancel during the first 4 MiB window so checkpoint triggers at 4 MiB
            cts,
            onPosition: read => bytesReadBeforeCancel = read);
        using var dest = new MemoryStream();

        Should.Throw<OperationCanceledException>(() =>
            _patcher.Apply(source, dest, Array.Empty<BinaryRangePatch>(), sourceLength: totalLength, cancellationToken: cts.Token));

        // Must cancel promptly at or before the 4 MiB checkpoint (plus at most one copy buffer chunk), never reading all 10 MiB
        bytesReadBeforeCancel.ShouldBeLessThanOrEqualTo(SortedRangePatcher.CancellationCheckIntervalBytes + 128 * 1024);
    }

    private static byte[] CreateDeterministicBytes(int length)
    {
        var data = new byte[length];
        for (var i = 0; i < length; i++)
        {
            data[i] = unchecked((byte)((i * 31 + 17) & 0xFF));
        }

        return data;
    }

    private sealed class ShortReadNonSeekableStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _maxBytesPerRead;
        private int _position;

        public ShortReadNonSeekableStream(byte[] data, int maxBytesPerRead)
        {
            _data = data;
            _maxBytesPerRead = maxBytesPerRead;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = _data.Length - _position;
            if (remaining <= 0)
            {
                return 0;
            }

            var toCopy = Math.Min(Math.Min(count, _maxBytesPerRead), remaining);
            Buffer.BlockCopy(_data, _position, buffer, offset, toCopy);
            _position += toCopy;
            return toCopy;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
