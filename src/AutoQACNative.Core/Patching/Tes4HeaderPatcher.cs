using System.Buffers.Binary;
using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Headers;
using Mutagen.Bethesda.Plugins.Meta;

namespace AutoQACNative.Core.Patching;

/// <summary>
/// Zero-loss TES4 header patcher built directly on <see cref="ModHeaderFrame.EnumerateSubrecords"/>.
/// Preserves untouched and unknown TES4 subrecords verbatim while updating HEDR.NumRecords,
/// INCC, [XXXX+]ONAM, and extension-derived Master/Light flags.
/// </summary>
internal static class Tes4HeaderPatcher
{
    private static readonly RecordType HedrType = new("HEDR");
    private static readonly RecordType MastType = new("MAST");
    private static readonly RecordType DataType = new("DATA");
    private static readonly RecordType OnamType = new("ONAM");
    private static readonly RecordType InccType = new("INCC");

    public static uint ComputeEnforcedFlags(PluginKey pluginKey, uint originalRawFlags, GameConstants constants)
    {
        var smallMasterMask = constants.SmallMasterFlag is { } esl ? unchecked((uint)esl) : 0u;
        return pluginKey.Type switch
        {
            PluginType.Master => originalRawFlags | Tes4HeaderSnapshot.MasterFlagMask,
            PluginType.Light => originalRawFlags | Tes4HeaderSnapshot.MasterFlagMask | smallMasterMask,
            _ => originalRawFlags
        };
    }

    public static bool HasLightFlag(uint rawFlags, GameConstants constants)
        => constants.SmallMasterFlag is { } esl && (rawFlags & unchecked((uint)esl)) != 0;

    public static bool ShouldEmitOnam(PluginKey pluginKey, uint effectiveFlags, OnamPolicy policy)
        => policy switch
        {
            OnamPolicy.Always => true,
            OnamPolicy.EsmAndEslOnly => pluginKey.Type is PluginType.Master or PluginType.Light
                || (effectiveFlags & Tes4HeaderSnapshot.MasterFlagMask) != 0,
            _ => throw new ArgumentOutOfRangeException(nameof(policy), policy, "Unsupported ONAM policy.")
        };

    public static byte[] BuildPatchedTes4(
        byte[] originalTes4Bytes,
        GameConstants constants,
        PluginKey pluginKey,
        uint effectiveFlags,
        uint newHedrNumRecords,
        uint newInteriorCellCount,
        IReadOnlyList<uint> onamFormIds)
    {
        var frame = new ModHeaderFrame(constants, originalTes4Bytes);
        var headerLength = frame.HeaderLength;

        var subrecords = new List<SubrecordPinFrame>();
        foreach (var pin in frame.EnumerateSubrecords())
        {
            subrecords.Add(pin);
        }

        // Determine canonical insertion point for ONAM if none existed previously:
        // immediately after the last MAST (+ optional trailing DATA) subrecord, or after HEDR/SNAM/CNAM.
        var lastMasterPairIndex = -1;
        for (var i = 0; i < subrecords.Count; i++)
        {
            if (subrecords[i].RecordType == MastType)
            {
                lastMasterPairIndex = i;
                if (i + 1 < subrecords.Count && subrecords[i + 1].RecordType == DataType)
                {
                    lastMasterPairIndex = i + 1;
                }
            }
        }

        var existingOnamIndex = -1;
        for (var i = 0; i < subrecords.Count; i++)
        {
            if (subrecords[i].RecordType == OnamType)
            {
                existingOnamIndex = i;
                break;
            }
        }

        using var contentStream = new MemoryStream(originalTes4Bytes.Length + (onamFormIds.Count * 4) + 32);
        var wroteHedr = false;
        var wroteOnam = false;
        var wroteIncc = false;

        for (var i = 0; i < subrecords.Count; i++)
        {
            var pin = subrecords[i];
            if (pin.RecordType == HedrType)
            {
                WritePatchedHedr(contentStream, frame, pin, newHedrNumRecords);
                wroteHedr = true;
            }
            else if (pin.RecordType == OnamType)
            {
                if (!wroteOnam && onamFormIds.Count > 0)
                {
                    WriteOnam(contentStream, onamFormIds);
                    wroteOnam = true;
                }
                // Duplicate or stripped ONAM subrecords (including any XXXX prefix) are dropped.
            }
            else if (pin.RecordType == InccType)
            {
                if (!wroteIncc)
                {
                    WriteIncc(contentStream, newInteriorCellCount);
                    wroteIncc = true;
                }
            }
            else
            {
                WriteSubrecordVerbatim(contentStream, frame, pin);
            }

            if (existingOnamIndex == -1
                && !wroteOnam
                && onamFormIds.Count > 0
                && i == lastMasterPairIndex)
            {
                WriteOnam(contentStream, onamFormIds);
                wroteOnam = true;
            }
        }

        if (!wroteHedr)
        {
            throw new PluginStructuralCorruptionException(
                pluginKey,
                $"TES4 header in '{pluginKey.FileName}' is missing its required HEDR subrecord during finalization.",
                offset: 0);
        }

        if (!wroteOnam && onamFormIds.Count > 0)
        {
            WriteOnam(contentStream, onamFormIds);
        }

        if (!wroteIncc)
        {
            WriteIncc(contentStream, newInteriorCellCount);
        }

        if (contentStream.Length > uint.MaxValue)
        {
            throw new OverflowException(
                $"Patched TES4 content length ({contentStream.Length} bytes) exceeds uint32 maximum for '{pluginKey.FileName}'.");
        }

        var contentLength = (uint)contentStream.Length;
        var result = new byte[headerLength + contentStream.Length];
        Buffer.BlockCopy(originalTes4Bytes, 0, result, 0, headerLength);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), contentLength);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), effectiveFlags);

        contentStream.TryGetBuffer(out var contentSegment);
        Buffer.BlockCopy(contentSegment.Array!, contentSegment.Offset, result, headerLength, contentSegment.Count);
        return result;
    }

    private static void WriteSubrecordVerbatim(Stream destination, ModHeaderFrame frame, SubrecordPinFrame pin)
    {
        var rawStart = pin.LengthOverrideRecordLocation ?? pin.Location;
        var rawLength = pin.EndLocation - rawStart;
        destination.Write(frame.HeaderAndContentData.Slice(rawStart, rawLength).Span);
    }

    private static void WritePatchedHedr(
        Stream destination,
        ModHeaderFrame frame,
        SubrecordPinFrame pin,
        uint newHedrNumRecords)
    {
        var rawStart = pin.LengthOverrideRecordLocation ?? pin.Location;
        var rawLength = pin.EndLocation - rawStart;
        var copy = frame.HeaderAndContentData.Slice(rawStart, rawLength).ToArray();
        var numRecordsOffset = (pin.Location - rawStart) + pin.HeaderLength + 4;
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(numRecordsOffset, 4), newHedrNumRecords);
        destination.Write(copy);
    }

    private static void WriteIncc(Stream destination, uint interiorCellCount)
    {
        Span<byte> buf = stackalloc byte[10];
        Encoding.ASCII.GetBytes("INCC", buf[0..4]);
        BinaryPrimitives.WriteUInt16LittleEndian(buf[4..6], 4);
        BinaryPrimitives.WriteUInt32LittleEndian(buf[6..10], interiorCellCount);
        destination.Write(buf);
    }

    private static void WriteOnam(Stream destination, IReadOnlyList<uint> onamFormIds)
    {
        var byteLengthLong = (long)onamFormIds.Count * 4L;
        if (byteLengthLong > uint.MaxValue)
        {
            throw new OverflowException($"ONAM payload ({byteLengthLong} bytes) exceeds uint32 maximum.");
        }

        var byteLength = (uint)byteLengthLong;
        if (byteLength > ushort.MaxValue)
        {
            Span<byte> overflowHeader = stackalloc byte[10];
            Encoding.ASCII.GetBytes("XXXX", overflowHeader[0..4]);
            BinaryPrimitives.WriteUInt16LittleEndian(overflowHeader[4..6], 4);
            BinaryPrimitives.WriteUInt32LittleEndian(overflowHeader[6..10], byteLength);
            destination.Write(overflowHeader);

            Span<byte> onamHeader = stackalloc byte[6];
            Encoding.ASCII.GetBytes("ONAM", onamHeader[0..4]);
            BinaryPrimitives.WriteUInt16LittleEndian(onamHeader[4..6], 0);
            destination.Write(onamHeader);
        }
        else
        {
            Span<byte> onamHeader = stackalloc byte[6];
            Encoding.ASCII.GetBytes("ONAM", onamHeader[0..4]);
            BinaryPrimitives.WriteUInt16LittleEndian(onamHeader[4..6], (ushort)byteLength);
            destination.Write(onamHeader);
        }

        Span<byte> formIdBytes = stackalloc byte[4];
        for (var i = 0; i < onamFormIds.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(formIdBytes, onamFormIds[i]);
            destination.Write(formIdBytes);
        }
    }
}
