using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using AutoQACNative.Core.Adapters.Udr;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Analysis;
using Mutagen.Bethesda.Plugins.Binary.Headers;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace AutoQACNative.Parity.Tests.Fixtures;

/// <summary>
/// Byte-deterministic raw binary and Mutagen serialization helpers for constructing spec-conformant
/// (and intentionally corrupted) Skyrim SE/AE and Fallout 4 synthetic plugins.
/// </summary>
public static class RawBinaryFixtureHelpers
{
    public const uint EsmFlag = 0x0000_0001u;
    public const uint LocalizedFlag = 0x0000_0080u;
    public const uint EslFlag = 0x0000_0200u;

    public const uint DeletedFlag = UdrConstants.DeletedFlag;
    public const uint PersistentFlag = UdrConstants.PersistentFlag;
    public const uint InitiallyDisabledFlag = UdrConstants.InitiallyDisabledFlag;
    public const uint PartialFormFlag = UdrConstants.PartialFormFlag;
    public const uint CompressedFlag = UdrConstants.CompressedFlag;

    public const ushort SkyrimSeFormVersion = 44;
    public const float SkyrimSeHeaderVersion = 1.71f;

    public const ushort Fallout4FormVersion = 131;
    public const float Fallout4HeaderVersion = 1.0f;

    public static byte[] BuildSubrecord(string signature, ReadOnlySpan<byte> payload, bool forceOverflow = false)
    {
        if (signature.Length != 4)
        {
            throw new ArgumentException("Subrecord signature must be 4 ASCII characters.", nameof(signature));
        }

        var needsOverflow = forceOverflow || payload.Length > ushort.MaxValue;
        var totalLength = (needsOverflow ? 10 : 0) + 6 + payload.Length;
        var result = new byte[totalLength];
        var offset = 0;

        if (needsOverflow)
        {
            Encoding.ASCII.GetBytes("XXXX", result.AsSpan(offset, 4));
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 4, 2), 4);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 6, 4), checked((uint)payload.Length));
            offset += 10;
        }

        Encoding.ASCII.GetBytes(signature, result.AsSpan(offset, 4));
        BinaryPrimitives.WriteUInt16LittleEndian(
            result.AsSpan(offset + 4, 2),
            needsOverflow ? (ushort)0 : checked((ushort)payload.Length));
        payload.CopyTo(result.AsSpan(offset + 6));
        return result;
    }

    public static byte[] BuildZStringSubrecord(string signature, string text)
        => BuildSubrecord(signature, Encoding.Latin1.GetBytes(text + '\0'));

    public static byte[] BuildUInt32Subrecord(string signature, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return BuildSubrecord(signature, bytes);
    }

    public static byte[] BuildInt32Subrecord(string signature, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        return BuildSubrecord(signature, bytes);
    }

    public static byte[] BuildFloatSubrecord(string signature, float value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
        return BuildSubrecord(signature, bytes);
    }

    public static byte[] BuildHedrSubrecord(float version, uint numRecords, uint nextFormId = 0x800u)
    {
        Span<byte> payload = stackalloc byte[12];
        BinaryPrimitives.WriteSingleLittleEndian(payload[0..4], version);
        BinaryPrimitives.WriteUInt32LittleEndian(payload[4..8], numRecords);
        BinaryPrimitives.WriteUInt32LittleEndian(payload[8..12], nextFormId);
        return BuildSubrecord("HEDR", payload);
    }

    public static byte[] BuildOnamSubrecord(IReadOnlyList<uint> formIds, bool forceOverflow = false)
    {
        var payload = new byte[formIds.Count * 4];
        for (var i = 0; i < formIds.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(i * 4, 4), formIds[i]);
        }

        return BuildSubrecord("ONAM", payload, forceOverflow);
    }

    public static byte[] BuildTes4(
        uint flags = 0,
        float headerVersion = SkyrimSeHeaderVersion,
        ushort formVersion = SkyrimSeFormVersion,
        ushort version2 = 0,
        uint numRecords = 0,
        uint nextFormId = 0x800u,
        IReadOnlyList<string>? masters = null,
        IReadOnlyList<byte[]>? extraSubrecordsAfterMasters = null,
        IReadOnlyList<uint>? onamFormIds = null,
        uint? incc = null,
        bool includeHedr = true)
    {
        using var content = new MemoryStream();
        if (includeHedr)
        {
            content.Write(BuildHedrSubrecord(headerVersion, numRecords, nextFormId));
        }

        if (masters is not null)
        {
            Span<byte> zeroData = stackalloc byte[8];
            zeroData.Clear();
            foreach (var master in masters)
            {
                content.Write(BuildZStringSubrecord("MAST", master));
                content.Write(BuildSubrecord("DATA", zeroData));
            }
        }

        if (onamFormIds is not null)
        {
            content.Write(BuildOnamSubrecord(onamFormIds));
        }

        if (extraSubrecordsAfterMasters is not null)
        {
            foreach (var sub in extraSubrecordsAfterMasters)
            {
                content.Write(sub);
            }
        }

        if (incc is { } inccValue)
        {
            content.Write(BuildUInt32Subrecord("INCC", inccValue));
        }

        var contentBytes = content.ToArray();
        var result = new byte[24 + contentBytes.Length];
        Encoding.ASCII.GetBytes("TES4", result.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), checked((uint)contentBytes.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12, 4), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16, 4), 0u);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(20, 2), formVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(22, 2), version2);
        Buffer.BlockCopy(contentBytes, 0, result, 24, contentBytes.Length);
        return result;
    }

    public static byte[] BuildMajorRecord(
        string signature,
        uint rawFormId,
        uint flags = 0,
        ushort formVersion = SkyrimSeFormVersion,
        ushort version2 = 0,
        uint versionControl = 0,
        bool compress = false,
        params byte[][] subrecords)
    {
        if (signature.Length != 4)
        {
            throw new ArgumentException("Record signature must be 4 ASCII characters.", nameof(signature));
        }

        var uncompressedContent = Combine(subrecords);
        byte[] payload;
        var effectiveFlags = flags;
        if (compress)
        {
            effectiveFlags |= CompressedFlag;
            payload = CompressPayload(uncompressedContent);
        }
        else
        {
            payload = uncompressedContent;
        }

        var result = new byte[24 + payload.Length];
        Encoding.ASCII.GetBytes(signature, result.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), checked((uint)payload.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), effectiveFlags);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12, 4), rawFormId);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16, 4), versionControl);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(20, 2), formVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(22, 2), version2);
        Buffer.BlockCopy(payload, 0, result, 24, payload.Length);
        return result;
    }

    public static byte[] BuildTopLevelGrup(string containedSignature, params byte[][] children)
    {
        if (containedSignature.Length != 4)
        {
            throw new ArgumentException("GRUP label signature must be 4 ASCII characters.", nameof(containedSignature));
        }

        Span<byte> label = stackalloc byte[4];
        Encoding.ASCII.GetBytes(containedSignature, label);
        return BuildGrup(groupType: 0, BinaryPrimitives.ReadUInt32LittleEndian(label), children);
    }

    public static byte[] BuildGrup(int groupType, uint rawLabel, params byte[][] children)
    {
        var contentLength = 0;
        foreach (var child in children)
        {
            contentLength += child.Length;
        }

        var totalLength = 24 + contentLength;
        var result = new byte[totalLength];
        Encoding.ASCII.GetBytes("GRUP", result.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), checked((uint)totalLength));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), rawLabel);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(12, 4), groupType);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16, 4), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(20, 4), 0u);

        var offset = 24;
        foreach (var child in children)
        {
            Buffer.BlockCopy(child, 0, result, offset, child.Length);
            offset += child.Length;
        }

        return result;
    }

    public static byte[] Combine(params byte[][] parts)
    {
        var totalLength = 0;
        foreach (var part in parts)
        {
            totalLength += part.Length;
        }

        var result = new byte[totalLength];
        var offset = 0;
        foreach (var part in parts)
        {
            Buffer.BlockCopy(part, 0, result, offset, part.Length);
            offset += part.Length;
        }

        return result;
    }

    public static IReadOnlySeparatedMasterPackage CreateMasterPackage(
        GameRelease release,
        ModKey currentMod,
        MasterStyle style = MasterStyle.Full,
        params ModKey[] masters)
    {
        var collection = new MasterReferenceCollection(
            currentMod,
            masters.Select(static m => (IMasterReferenceGetter)new MasterReference { Master = m }));
        return SeparatedMasterPackage.Factory(
            release,
            currentMod,
            style,
            collection,
            masterFlagLookup: null);
    }

    public static byte[] SerializeSingleRecord(
        MajorRecord record,
        GameRelease release,
        IReadOnlySeparatedMasterPackage masterPackage)
    {
        var bundle = new WritingBundle(GameConstants.Get(release))
        {
            MasterReferences = masterPackage.Raw
        };
        WritingBundleMasterAccessor.SetSeparatedMasterPackage(bundle, masterPackage);

        using var ms = new MemoryStream();
        using (var writer = new MutagenWriter(ms, bundle, dispose: false))
        {
            record.WriteToBinary(writer);
        }

        return ms.ToArray();
    }

    public static byte[] SerializeSkyrimMod(
        SkyrimMod mod,
        bool checkMasters = false,
        OverriddenFormsOption overriddenFormsOption = OverriddenFormsOption.NoCheck,
        IReadOnlyList<ModKey>? explicitMasterOrder = null)
    {
        var writeParams = CreateDeterministicWriteParameters(checkMasters, overriddenFormsOption, explicitMasterOrder);
        using var ms = new MemoryStream();
        mod.WriteToBinary(ms, writeParams);
        return ZeroAllGrupTimestamps(ms.ToArray());
    }

    public static byte[] SerializeFallout4Mod(
        Fallout4Mod mod,
        bool checkMasters = false,
        OverriddenFormsOption overriddenFormsOption = OverriddenFormsOption.NoCheck,
        IReadOnlyList<ModKey>? explicitMasterOrder = null)
    {
        var writeParams = CreateDeterministicWriteParameters(checkMasters, overriddenFormsOption, explicitMasterOrder);
        using var ms = new MemoryStream();
        mod.WriteToBinary(ms, writeParams);
        return ZeroAllGrupTimestamps(ms.ToArray());
    }

    private static BinaryWriteParameters CreateDeterministicWriteParameters(
        bool checkMasters,
        OverriddenFormsOption overriddenFormsOption,
        IReadOnlyList<ModKey>? explicitMasterOrder)
    {
        return new BinaryWriteParameters
        {
            MastersListContent = checkMasters ? MastersListContentOption.Iterate : MastersListContentOption.NoCheck,
            MastersListOrdering = explicitMasterOrder is not null
                ? new MastersListOrderingByLoadOrder(explicitMasterOrder)
                : MastersListOrderingOption.NoCheck,
            FormIDUniqueness = FormIDUniquenessOption.NoCheck,
            LowerRangeDisallowedHandler = new NoCheckIfLowerRangeDisallowed(),
            RecordCount = RecordCountOption.Iterate,
            NextFormID = NextFormIDOption.Iterate,
            OverriddenFormsOption = overriddenFormsOption,
            Parallel = new ParallelWriteParameters { MaxDegreeOfParallelism = 1 }
        };
    }

    public static byte[] CompressMajorRecordBytes(byte[] rawRecord)
    {
        const int headerLength = 24;
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(rawRecord.AsSpan(8, 4));
        if ((flags & CompressedFlag) != 0)
        {
            return (byte[])rawRecord.Clone();
        }

        var compressedBytes = CompressPayload(rawRecord.AsSpan(headerLength));
        var result = new byte[headerLength + compressedBytes.Length];
        Buffer.BlockCopy(rawRecord, 0, result, 0, headerLength);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), checked((uint)compressedBytes.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), flags | CompressedFlag);
        Buffer.BlockCopy(compressedBytes, 0, result, headerLength, compressedBytes.Length);
        return result;
    }

    public static byte[] DecompressMajorRecordBytes(byte[] rawRecord)
    {
        const int headerLength = 24;
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(rawRecord.AsSpan(8, 4));
        if ((flags & CompressedFlag) == 0)
        {
            return (byte[])rawRecord.Clone();
        }

        var expectedLen = BinaryPrimitives.ReadUInt32LittleEndian(rawRecord.AsSpan(headerLength, 4));
        using var compressedStream = new MemoryStream(rawRecord, headerLength + 4, rawRecord.Length - headerLength - 4);
        using var zlib = new ZLibStream(compressedStream, CompressionMode.Decompress);
        var payload = new byte[expectedLen];
        zlib.ReadExactly(payload);

        var result = new byte[headerLength + payload.Length];
        Buffer.BlockCopy(rawRecord, 0, result, 0, headerLength);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), expectedLen);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), flags & ~CompressedFlag);
        Buffer.BlockCopy(payload, 0, result, headerLength, payload.Length);
        return result;
    }

    public static byte[] AppendSubrecord(byte[] rawRecord, string signature, ReadOnlySpan<byte> content, bool forceOverflow = false)
    {
        var wasCompressed = (BinaryPrimitives.ReadUInt32LittleEndian(rawRecord.AsSpan(8, 4)) & CompressedFlag) != 0;
        var working = wasCompressed ? DecompressMajorRecordBytes(rawRecord) : rawRecord;

        var sub = BuildSubrecord(signature, content, forceOverflow);
        var existingLen = BinaryPrimitives.ReadUInt32LittleEndian(working.AsSpan(4, 4));
        var combined = new byte[working.Length + sub.Length];
        Buffer.BlockCopy(working, 0, combined, 0, working.Length);
        Buffer.BlockCopy(sub, 0, combined, working.Length, sub.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(combined.AsSpan(4, 4), existingLen + checked((uint)sub.Length));

        return wasCompressed ? CompressMajorRecordBytes(combined) : combined;
    }

    public static byte[] SetRecordHeaderFields(
        byte[] rawRecord,
        uint? flags = null,
        uint? versionControl = null,
        ushort? formVersion = null,
        ushort? version2 = null)
    {
        var result = (byte[])rawRecord.Clone();
        if (flags is { } f)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), f);
        }

        if (versionControl is { } vc)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16, 4), vc);
        }

        if (formVersion is { } fv)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(20, 2), fv);
        }

        if (version2 is { } v2)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(22, 2), v2);
        }

        return result;
    }

    public static byte[] SetTes4HeaderFlags(byte[] pluginBytes, uint newFlags)
    {
        var result = (byte[])pluginBytes.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), newFlags);
        return result;
    }

    public static byte[] ReplaceSubrecords(
        byte[] rawRecord,
        Func<IReadOnlyList<(string Signature, byte[] RawBytes)>, IEnumerable<(string Signature, byte[] RawBytes)>> transform)
    {
        var wasCompressed = (BinaryPrimitives.ReadUInt32LittleEndian(rawRecord.AsSpan(8, 4)) & CompressedFlag) != 0;
        var working = wasCompressed ? DecompressMajorRecordBytes(rawRecord) : rawRecord;

        var subs = ParseRawSubrecords(working);
        var transformed = transform(subs).Select(static s => s.RawBytes).ToArray();
        var newPayload = Combine(transformed);

        var result = new byte[24 + newPayload.Length];
        Buffer.BlockCopy(working, 0, result, 0, 24);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), checked((uint)newPayload.Length));
        Buffer.BlockCopy(newPayload, 0, result, 24, newPayload.Length);

        return wasCompressed ? CompressMajorRecordBytes(result) : result;
    }

    public static IReadOnlyList<(string Signature, byte[] RawBytes)> ParseRawSubrecords(byte[] uncompressedRecord)
    {
        const int headerLength = 24;
        var list = new List<(string Signature, byte[] RawBytes)>();
        var pos = headerLength;
        uint? pendingXxxxLength = null;
        var xxxxStart = -1;

        while (pos + 6 <= uncompressedRecord.Length)
        {
            var sig = Encoding.ASCII.GetString(uncompressedRecord, pos, 4);
            var declaredLen = BinaryPrimitives.ReadUInt16LittleEndian(uncompressedRecord.AsSpan(pos + 4, 2));

            if (sig == "XXXX" && declaredLen == 4 && pos + 10 <= uncompressedRecord.Length)
            {
                pendingXxxxLength = BinaryPrimitives.ReadUInt32LittleEndian(uncompressedRecord.AsSpan(pos + 6, 4));
                xxxxStart = pos;
                pos += 10;
                continue;
            }

            var payloadLen = pendingXxxxLength is { } bigLen ? checked((int)bigLen) : declaredLen;
            var start = xxxxStart >= 0 ? xxxxStart : pos;
            var end = pos + 6 + payloadLen;
            var raw = new byte[end - start];
            Buffer.BlockCopy(uncompressedRecord, start, raw, 0, raw.Length);
            list.Add((sig, raw));

            pendingXxxxLength = null;
            xxxxStart = -1;
            pos = end;
        }

        return list;
    }

    /// <summary>
    /// Corrupts ONLY the inner subrecord body of a single major record while keeping its 24-byte
    /// major-record framing header structurally intact, so <c>RecordLocatorFrameScanner</c> frames
    /// the plugin cleanly while Mutagen record-body parsing fails on that isolated record.
    /// </summary>
    public static byte[] CorruptIsolatedRecordBody(byte[] rawRecord, string truncatedSubrecordSig = "DATA")
    {
        // Emit a declared subrecord length (0x0040 = 64 bytes) with only 2 trailing bytes inside a
        // valid 24-byte major-record frame (8-byte total payload).
        var payload = new byte[8];
        Encoding.ASCII.GetBytes(truncatedSubrecordSig, payload.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4, 2), 64);
        payload[6] = 0xDE;
        payload[7] = 0xAD;

        var result = new byte[24 + payload.Length];
        Buffer.BlockCopy(rawRecord, 0, result, 0, 24);
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(8, 4)) & ~CompressedFlag;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), checked((uint)payload.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), flags);
        Buffer.BlockCopy(payload, 0, result, 24, payload.Length);
        return result;
    }

    /// <summary>
    /// Surgically transforms a single major record inside a serialized plugin binary and adjusts
    /// every enclosing <c>GRUP</c> length header accordingly.
    /// </summary>
    public static byte[] TransformSingleRecordInPlugin(
        byte[] pluginBytes,
        GameRelease release,
        ModKey modKey,
        FormKey targetFormKey,
        string signature,
        Func<byte[], byte[]> transformRecord)
    {
        var constants = GameConstants.Get(release);
        var headerFrame = new ModHeaderFrame(constants, pluginBytes);
        var collection = headerFrame.ToMasterReferenceCollection(modKey);
        var pkg = SeparatedMasterPackage.Factory(release, modKey, headerFrame.MasterStyle, collection, null);

        using var ms = new MemoryStream(pluginBytes, writable: false);
        using var mStream = new MutagenBinaryReadStream(ms, new ParsingMeta(constants, modKey, pkg), dispose: false);
        var locations = RecordLocator.GetLocations(mStream, interest: null);

        var targetRecordType = new RecordType(signature);
        RecordLocationMarker? match = null;
        foreach (var loc in locations.ListedRecords.Values)
        {
            if (loc.FormKey == targetFormKey && loc.Record == targetRecordType)
            {
                match = loc;
                break;
            }
        }

        if (match is null)
        {
            throw new InvalidOperationException(
                $"Could not locate {signature} {targetFormKey} in serialized plugin '{modKey.FileName}'.");
        }

        var recStart = checked((int)match.Location.Min);
        var recLength = checked((int)(match.Location.Max - match.Location.Min + 1));
        var originalSlice = new byte[recLength];
        Buffer.BlockCopy(pluginBytes, recStart, originalSlice, 0, recLength);

        var replacementSlice = transformRecord(originalSlice);
        var delta = replacementSlice.Length - recLength;

        // Collect all enclosing GRUP header offsets by walking the binary tree before modifying bytes.
        var enclosingGrupOffsets = FindEnclosingGrupOffsets(pluginBytes, recStart);

        var output = new byte[pluginBytes.Length + delta];
        Buffer.BlockCopy(pluginBytes, 0, output, 0, recStart);
        Buffer.BlockCopy(replacementSlice, 0, output, recStart, replacementSlice.Length);
        Buffer.BlockCopy(
            pluginBytes,
            recStart + recLength,
            output,
            recStart + replacementSlice.Length,
            pluginBytes.Length - (recStart + recLength));

        if (delta != 0)
        {
            foreach (var grupOffset in enclosingGrupOffsets)
            {
                var oldSize = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(grupOffset + 4, 4));
                var newSize = checked((uint)(oldSize + delta));
                BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(grupOffset + 4, 4), newSize);
            }
        }

        return output;
    }

    /// <summary>
    /// Appends a raw <c>TES4</c> subrecord or updates <c>TES4</c> flags/subrecords cleanly,
    /// preserving all following GRUPs verbatim.
    /// </summary>
    public static byte[] TransformTes4InPlugin(
        byte[] pluginBytes,
        Func<byte[], byte[]> transformTes4)
    {
        var tes4PayloadLen = BinaryPrimitives.ReadUInt32LittleEndian(pluginBytes.AsSpan(4, 4));
        var tes4TotalLen = checked((int)(24 + tes4PayloadLen));
        var originalTes4 = new byte[tes4TotalLen];
        Buffer.BlockCopy(pluginBytes, 0, originalTes4, 0, tes4TotalLen);

        var updatedTes4 = transformTes4(originalTes4);
        var tailLen = pluginBytes.Length - tes4TotalLen;
        var output = new byte[updatedTes4.Length + tailLen];
        Buffer.BlockCopy(updatedTes4, 0, output, 0, updatedTes4.Length);
        Buffer.BlockCopy(pluginBytes, tes4TotalLen, output, updatedTes4.Length, tailLen);
        return output;
    }

    /// <summary>
    /// Walks all <c>GRUP</c> headers in a serialized plugin and zeroes their 8-byte timestamp /
    /// version-control tail (offsets +16..+23) so Mutagen serialization is 100% date-independent.
    /// </summary>
    public static byte[] ZeroAllGrupTimestamps(byte[] pluginBytes)
    {
        if (pluginBytes.Length < 24 || Encoding.ASCII.GetString(pluginBytes, 0, 4) != "TES4")
        {
            return pluginBytes;
        }

        var result = (byte[])pluginBytes.Clone();
        var tes4Len = checked((int)(24 + BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(4, 4))));
        ZeroGrupRange(result, tes4Len, result.Length);
        return result;
    }

    private static void ZeroGrupRange(byte[] bytes, int start, int end)
    {
        var pos = start;
        while (pos + 24 <= end)
        {
            var isGrup = bytes[pos] == 'G' && bytes[pos + 1] == 'R' && bytes[pos + 2] == 'U' && bytes[pos + 3] == 'P';
            var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos + 4, 4));
            if (isGrup)
            {
                var grupEnd = checked(pos + (int)size);
                if (size < 24 || grupEnd > end)
                {
                    return;
                }

                // Zero timestamp/version-control bytes (+16..+23)
                BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(pos + 16, 8), 0UL);
                ZeroGrupRange(bytes, pos + 24, grupEnd);
                pos = grupEnd;
            }
            else
            {
                var recEnd = checked(pos + 24 + (int)size);
                if (recEnd > end)
                {
                    return;
                }

                pos = recEnd;
            }
        }
    }

    private static List<int> FindEnclosingGrupOffsets(byte[] bytes, int targetOffset)
    {
        var offsets = new List<int>();
        var tes4Len = checked((int)(24 + BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4, 4))));
        CollectEnclosingGrups(bytes, tes4Len, bytes.Length, targetOffset, offsets);
        return offsets;
    }

    private static void CollectEnclosingGrups(byte[] bytes, int start, int end, int targetOffset, List<int> result)
    {
        var pos = start;
        while (pos + 24 <= end)
        {
            var isGrup = bytes[pos] == 'G' && bytes[pos + 1] == 'R' && bytes[pos + 2] == 'U' && bytes[pos + 3] == 'P';
            var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos + 4, 4));
            if (isGrup)
            {
                var grupEnd = checked(pos + (int)size);
                if (targetOffset >= pos + 24 && targetOffset < grupEnd)
                {
                    result.Add(pos);
                    CollectEnclosingGrups(bytes, pos + 24, grupEnd, targetOffset, result);
                    return;
                }

                pos = grupEnd;
            }
            else
            {
                pos = checked(pos + 24 + (int)size);
            }
        }
    }

    private static byte[] CompressPayload(ReadOnlySpan<byte> uncompressed)
    {
        using var ms = new MemoryStream();
        Span<byte> lenPrefix = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(lenPrefix, checked((uint)uncompressed.Length));
        ms.Write(lenPrefix);
        using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(uncompressed);
        }

        return ms.ToArray();
    }
}
