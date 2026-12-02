using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using AutoQACNative.Core.Abstractions;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Headers;
using Mutagen.Bethesda.Plugins.Meta;
using Noggog;

namespace AutoQACNative.Core.Patching;

/// <summary>
/// Surgically strips stale <c>[XXXX+]OFST</c> subrecords from modified <c>WRLD</c> major records
/// via <see cref="MajorRecordFrame.EnumerateSubrecords"/> (avoiding Mutagen's 3 broken <c>TryFindSubrecord</c>
/// overloads on <c>XXXX</c> subrecords), using zero-copy range excisions for uncompressed records and
/// <see cref="ZLibStream"/> (<c>leaveOpen: true</c>) recompression for compressed records.
/// </summary>
internal static class WorldspaceOfstStripper
{
    private static readonly RecordType OfstType = new("OFST");

    public readonly record struct OfstStripResult(
        long NewTotalLength,
        IReadOnlyList<BinaryRangePatch> Patches);

    public static OfstStripResult? TryStripOfst(
        ReadOnlyMemory<byte> rawWorldspaceBytes,
        long sourceStartOffset,
        long sourceEndOffsetExclusive,
        bool isFromReplacementBuffer,
        GameConstants constants)
    {
        var rawSlice = MemoryMarshal.TryGetArray(rawWorldspaceBytes, out var segment) && segment.Array is not null
            ? new ReadOnlyMemorySlice<byte>(segment.Array, segment.Offset, segment.Count)
            : new ReadOnlyMemorySlice<byte>(rawWorldspaceBytes.ToArray());

        var rawFrame = new MajorRecordFrame(constants, rawSlice);
        var wasCompressed = rawFrame.IsCompressed;

        // Note: MajorRecordFrame.Decompress() leaves CompressedFlag (0x40000) set in workFrame.HeaderData!
        var workFrame = wasCompressed
            ? rawFrame.Decompress(out _)
            : rawFrame;

        List<(int ExciseStart, int ExciseEnd)>? ofstSpans = null;
        foreach (var pin in workFrame.EnumerateSubrecords())
        {
            if (pin.RecordType == OfstType)
            {
                ofstSpans ??= [];
                var exciseStart = pin.LengthOverrideRecordLocation ?? pin.Location;
                var exciseEnd = pin.EndLocation;
                ofstSpans.Add((exciseStart, exciseEnd));
            }
        }

        if (ofstSpans is null || ofstSpans.Count == 0)
        {
            return null;
        }

        int headerLength = workFrame.HeaderLength;

        // Zero-copy surgical path for uncompressed on-disk WRLD records:
        // patch only the 4-byte ContentLength and excise each [XXXX+]OFST span directly in source coordinates.
        if (!wasCompressed && !isFromReplacementBuffer)
        {
            long totalRemoved = 0;
            foreach (var (exciseStart, exciseEnd) in ofstSpans)
            {
                totalRemoved += exciseEnd - exciseStart;
            }

            var newContentLength = checked((uint)(workFrame.ContentLength - totalRemoved));
            var lengthBytes = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(lengthBytes, newContentLength);

            var patches = new List<BinaryRangePatch>(1 + ofstSpans.Count)
            {
                BinaryRangePatch.Replace(sourceStartOffset + 4, sourceStartOffset + 8, lengthBytes)
            };

            foreach (var (exciseStart, exciseEnd) in ofstSpans)
            {
                patches.Add(BinaryRangePatch.Delete(
                    sourceStartOffset + exciseStart,
                    sourceStartOffset + exciseEnd));
            }

            var newTotalLength = headerLength + (long)newContentLength;
            return new OfstStripResult(newTotalLength, patches);
        }

        // Materialize stripped uncompressed content bytes (used for compressed WRLD recompression or replacement records).
        var strippedContent = BuildStrippedContent(workFrame, ofstSpans);

        byte[] newWorldspaceBytes;
        if (wasCompressed)
        {
            using var compressedPayload = new MemoryStream();
            Span<byte> decompressedLenBytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(decompressedLenBytes, checked((uint)strippedContent.Length));
            compressedPayload.Write(decompressedLenBytes);

            using (var zlib = new ZLibStream(compressedPayload, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(strippedContent);
            }

            if (compressedPayload.Length > uint.MaxValue)
            {
                throw new OverflowException(
                    $"Recompressed WRLD payload length ({compressedPayload.Length} bytes) exceeds uint32 maximum.");
            }

            newWorldspaceBytes = new byte[headerLength + compressedPayload.Length];
            rawFrame.HeaderData.Span.CopyTo(newWorldspaceBytes);

            var writableHeader = new MajorRecordHeaderWritable(constants, newWorldspaceBytes);
            writableHeader.ContentLength = (uint)compressedPayload.Length;
            writableHeader.IsCompressed = true;

            compressedPayload.TryGetBuffer(out var payloadSegment);
            Buffer.BlockCopy(payloadSegment.Array!, payloadSegment.Offset, newWorldspaceBytes, headerLength, payloadSegment.Count);
        }
        else
        {
            newWorldspaceBytes = new byte[headerLength + strippedContent.Length];
            rawFrame.HeaderData.Span.CopyTo(newWorldspaceBytes);

            var writableHeader = new MajorRecordHeaderWritable(constants, newWorldspaceBytes);
            writableHeader.ContentLength = checked((uint)strippedContent.Length);
            writableHeader.IsCompressed = false;

            Buffer.BlockCopy(strippedContent, 0, newWorldspaceBytes, headerLength, strippedContent.Length);
        }

        return new OfstStripResult(
            newWorldspaceBytes.Length,
            [BinaryRangePatch.Replace(sourceStartOffset, sourceEndOffsetExclusive, newWorldspaceBytes)]);
    }

    private static byte[] BuildStrippedContent(
        MajorRecordFrame workFrame,
        List<(int ExciseStart, int ExciseEnd)> ofstSpans)
    {
        int headerLength = workFrame.HeaderLength;
        var totalRemoved = 0;
        foreach (var (exciseStart, exciseEnd) in ofstSpans)
        {
            totalRemoved += exciseEnd - exciseStart;
        }

        var resultLength = checked((int)workFrame.ContentLength - totalRemoved);
        var result = new byte[resultLength];
        var sourceSpan = workFrame.HeaderAndContentData.Span;
        var writeOffset = 0;
        var cursor = headerLength;

        foreach (var (exciseStart, exciseEnd) in ofstSpans)
        {
            var chunkLength = exciseStart - cursor;
            if (chunkLength > 0)
            {
                sourceSpan.Slice(cursor, chunkLength).CopyTo(result.AsSpan(writeOffset, chunkLength));
                writeOffset += chunkLength;
            }

            cursor = exciseEnd;
        }

        var tailLength = (int)workFrame.TotalLength - cursor;
        if (tailLength > 0)
        {
            sourceSpan.Slice(cursor, tailLength).CopyTo(result.AsSpan(writeOffset, tailLength));
        }

        return result;
    }
}
