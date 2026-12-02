using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace AutoQACNative.Core.Tests.Patching;

/// <summary>
/// Composable builder for spec-conformant synthetic Skyrim SE/AE and Fallout 4 Plugin binaries
/// (TES4 headers, nested GRUP hierarchies, compressed/uncompressed records, XXXX overflow subrecords).
/// </summary>
internal static class BinaryPluginTestBuilder
{
    public const uint EsmFlag = 0x0000_0001u;
    public const uint LocalizedFlag = 0x0000_0080u;
    public const uint EslFlag = 0x0000_0200u;

    public const uint DeletedFlag = 0x0000_0020u;
    public const uint PersistentFlag = 0x0000_0400u;
    public const uint PartialFormFlag = 0x0000_4000u;
    public const uint CompressedFlag = 0x0004_0000u;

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
        float headerVersion = 1.71f,
        ushort formVersion = 44,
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
        ushort formVersion = 44,
        ushort version2 = 0,
        uint versionControl = 0,
        bool compress = false,
        params byte[][] subrecords)
    {
        if (signature.Length != 4)
        {
            throw new ArgumentException("Record signature must be 4 ASCII characters.", nameof(signature));
        }

        var uncompressedLength = subrecords.Sum(static s => s.Length);
        var uncompressedContent = new byte[uncompressedLength];
        var offset = 0;
        foreach (var sub in subrecords)
        {
            Buffer.BlockCopy(sub, 0, uncompressedContent, offset, sub.Length);
            offset += sub.Length;
        }

        byte[] payload;
        var effectiveFlags = flags;
        if (compress)
        {
            effectiveFlags |= CompressedFlag;
            using var ms = new MemoryStream();
            Span<byte> lenPrefix = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(lenPrefix, checked((uint)uncompressedContent.Length));
            ms.Write(lenPrefix);
            using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(uncompressedContent);
            }

            payload = ms.ToArray();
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
        var contentLength = children.Sum(static c => c.Length);
        var totalLength = 24 + contentLength;
        var result = new byte[totalLength];
        Encoding.ASCII.GetBytes("GRUP", result.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), checked((uint)totalLength));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), rawLabel);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(12, 4), groupType);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16, 4), 0x2026_0101u); // timestamp/VC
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
        var totalLength = parts.Sum(static p => p.Length);
        var result = new byte[totalLength];
        var offset = 0;
        foreach (var part in parts)
        {
            Buffer.BlockCopy(part, 0, result, offset, part.Length);
            offset += part.Length;
        }

        return result;
    }
}
