using System.Buffers.Binary;
using System.Text;

namespace AutoQACNative.Core.Tests.LoadOrder;

/// <summary>
/// Writes minimal, spec-conformant synthetic TES4 Bethesda plugin binaries for header and Load Order tests.
/// </summary>
internal static class SyntheticPluginBuilder
{
    public const uint EsmFlag = 0x0000_0001u;
    public const uint LocalizedFlag = 0x0000_0080u;
    public const uint EslFlag = 0x0000_0200u;

    public static string WritePlugin(
        string dataDirectory,
        string fileName,
        uint flags = 0,
        float headerVersion = 1.71f,
        ushort formVersion = 44,
        IReadOnlyList<string>? masters = null,
        DateTimeOffset? lastWriteTimeUtc = null,
        byte[]? trailingBodyBytes = null,
        bool includeHedr = true,
        bool useOverflowForFirstMaster = false)
    {
        Directory.CreateDirectory(dataDirectory);
        var fullPath = Path.Combine(dataDirectory, fileName);

        var bytes = BuildTes4Bytes(
            flags,
            headerVersion,
            formVersion,
            masters ?? Array.Empty<string>(),
            trailingBodyBytes,
            includeHedr,
            useOverflowForFirstMaster);

        File.WriteAllBytes(fullPath, bytes);
        if (lastWriteTimeUtc is { } timestamp)
        {
            File.SetLastWriteTimeUtc(fullPath, timestamp.UtcDateTime);
        }

        return fullPath;
    }

    public static byte[] BuildTes4Bytes(
        uint flags,
        float headerVersion,
        ushort formVersion,
        IReadOnlyList<string> masters,
        byte[]? trailingBodyBytes = null,
        bool includeHedr = true,
        bool useOverflowForFirstMaster = false)
    {
        using var subrecords = new MemoryStream();

        if (includeHedr)
        {
            Span<byte> hedrPayload = stackalloc byte[12];
            BinaryPrimitives.WriteSingleLittleEndian(hedrPayload[0..4], headerVersion);
            BinaryPrimitives.WriteUInt32LittleEndian(hedrPayload[4..8], 0u);
            BinaryPrimitives.WriteUInt32LittleEndian(hedrPayload[8..12], 0x800u);
            WriteSubrecord(subrecords, "HEDR", hedrPayload);
        }

        Span<byte> overflowSize = stackalloc byte[4];
        Span<byte> dataPayload = stackalloc byte[8];
        dataPayload.Clear();

        for (var i = 0; i < masters.Count; i++)
        {
            var master = masters[i];
            var encoded = Encoding.Latin1.GetBytes(master + '\0');
            if (useOverflowForFirstMaster && i == 0)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(overflowSize, (uint)encoded.Length);
                WriteSubrecord(subrecords, "XXXX", overflowSize);
                WriteSubrecordHeader(subrecords, "MAST", 0);
                subrecords.Write(encoded);
            }
            else
            {
                WriteSubrecord(subrecords, "MAST", encoded);
            }

            WriteSubrecord(subrecords, "DATA", dataPayload);
        }

        var contentBytes = subrecords.ToArray();
        var bodyLength = trailingBodyBytes?.Length ?? 0;
        var result = new byte[24 + contentBytes.Length + bodyLength];

        Encoding.ASCII.GetBytes("TES4", result.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), (uint)contentBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12, 4), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16, 4), 0u);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(20, 2), formVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(22, 2), 0);

        Buffer.BlockCopy(contentBytes, 0, result, 24, contentBytes.Length);
        if (trailingBodyBytes is { Length: > 0 })
        {
            Buffer.BlockCopy(trailingBodyBytes, 0, result, 24 + contentBytes.Length, trailingBodyBytes.Length);
        }

        return result;
    }

    private static void WriteSubrecord(Stream stream, string signature, ReadOnlySpan<byte> payload)
    {
        WriteSubrecordHeader(stream, signature, checked((ushort)payload.Length));
        stream.Write(payload);
    }

    private static void WriteSubrecordHeader(Stream stream, string signature, ushort size)
    {
        Span<byte> header = stackalloc byte[6];
        Encoding.ASCII.GetBytes(signature, header[0..4]);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..6], size);
        stream.Write(header);
    }
}
