using System.Buffers.Binary;
using System.Text;
using Mutagen.Bethesda.Strings;

namespace AutoQACNative.Parity.Tests.Fixtures;

/// <summary>
/// Byte-deterministic builders for Bethesda localization tables (<c>.STRINGS</c>, <c>.DLSTRINGS</c>,
/// <c>.ILSTRINGS</c>) and minimal uncompressed archives: Skyrim SE BSA v105 and Fallout 4 BA2
/// (<c>GNRL</c> v1). All outputs contain zero timestamps and canonical sort order.
/// </summary>
public static class SyntheticArchiveAndStringsBuilder
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Returns the canonical relative path inside <c>Data/</c> for a plugin's localized strings file
    /// (e.g. <c>"Strings/MyMod_English.STRINGS"</c>).
    /// </summary>
    public static string GetStringsRelativePath(string pluginStem, string language, StringsSource source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginStem);
        ArgumentException.ThrowIfNullOrWhiteSpace(language);

        var extension = source switch
        {
            StringsSource.Normal => "STRINGS",
            StringsSource.DL => "DLSTRINGS",
            StringsSource.IL => "ILSTRINGS",
            _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Unsupported StringsSource.")
        };

        return $"Strings/{pluginStem}_{language}.{extension}";
    }

    /// <summary>
    /// Builds a byte-deterministic <c>.STRINGS</c>, <c>.DLSTRINGS</c>, or <c>.ILSTRINGS</c> table
    /// with explicit string IDs, ordered canonically by ascending <c>Id</c>.
    /// </summary>
    public static byte[] BuildStringsTable(
        IReadOnlyList<(uint Id, string Text)> entries,
        StringsSource source,
        Encoding? encoding = null)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var enc = encoding ?? Utf8NoBom;
        var sorted = entries.OrderBy(static e => e.Id).ToArray();
        var includeLengthPrefix = source is StringsSource.DL or StringsSource.IL;

        using var dataBlob = new MemoryStream();
        var directory = new (uint Id, uint Offset)[sorted.Length];
        Span<byte> lenBytes = stackalloc byte[4];

        for (var i = 0; i < sorted.Length; i++)
        {
            var (id, text) = sorted[i];
            directory[i] = (id, checked((uint)dataBlob.Position));

            var textBytes = enc.GetBytes(text);
            if (includeLengthPrefix)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(lenBytes, checked((uint)(textBytes.Length + 1)));
                dataBlob.Write(lenBytes);
            }

            dataBlob.Write(textBytes);
            dataBlob.WriteByte(0); // NUL terminator
        }

        var blobBytes = dataBlob.ToArray();
        var totalSize = 8 + (sorted.Length * 8) + blobBytes.Length;
        var output = new byte[totalSize];

        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(0, 4), checked((uint)sorted.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4, 4), checked((uint)blobBytes.Length));

        var offset = 8;
        foreach (var (id, relOffset) in directory)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset, 4), id);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset + 4, 4), relOffset);
            offset += 8;
        }

        Buffer.BlockCopy(blobBytes, 0, output, offset, blobBytes.Length);
        return output;
    }

    /// <summary>
    /// Builds a minimal, uncompressed, byte-deterministic Skyrim SE BSA v105 archive containing
    /// the supplied files (e.g. <c>"Strings/MyMod_English.STRINGS"</c>).
    /// </summary>
    public static byte[] BuildSkyrimSeBsa(IReadOnlyList<(string ArchivePath, byte[] Content)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0)
        {
            throw new ArgumentException("BSA archive must contain at least one file.", nameof(files));
        }

        // Group files by lowercase backslash folder path, sorted by Bethesda BSA folder hash.
        var folderGroups = files
            .Select(static f =>
            {
                var normalized = f.ArchivePath.Replace('/', '\\').TrimStart('\\').ToLowerInvariant();
                var lastSlash = normalized.LastIndexOf('\\');
                var folder = lastSlash >= 0 ? normalized[..lastSlash] : ".";
                var fileName = lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized;
                return (
                    Folder: folder,
                    FolderHash: ComputeBsaFolderHash(folder),
                    FileName: fileName,
                    FileHash: ComputeBsaFileHash(fileName),
                    f.Content);
            })
            .GroupBy(static x => (x.Folder, x.FolderHash))
            .OrderBy(static g => g.Key.FolderHash)
            .ThenBy(static g => g.Key.Folder, StringComparer.Ordinal)
            .Select(static g => (
                g.Key.Folder,
                g.Key.FolderHash,
                Files: g.OrderBy(static f => f.FileHash)
                    .ThenBy(static f => f.FileName, StringComparer.Ordinal)
                    .ToArray()))
            .ToArray();

        const uint headerSize = 36;
        const uint bsaVersionSse = 105;
        const uint archiveFlags = 0x0000_0001u | 0x0000_0002u; // IncludeDirectoryNames | IncludeFileNames
        const ushort fileFlags = 0x0100; // Misc

        var folderCount = folderGroups.Length;
        var totalFileCount = folderGroups.Sum(static g => g.Files.Length);
        var totalFolderNameLength = folderGroups.Sum(static g => Encoding.ASCII.GetByteCount(g.Folder) + 1);
        var totalFileNameLength = folderGroups.Sum(static g => g.Files.Sum(static f => Encoding.ASCII.GetByteCount(f.FileName) + 1));

        // Layout:
        // [0..35]                   36-byte Header
        // [36..36+24*F-1]           Folder records (24 bytes each in BSA v105)
        // [fileRecordBlocksStart..] For each folder: [1 byte len + ascii folder + \0] + [16 bytes * filesInFolder]
        // [fileNameBlockStart..]    NUL-terminated ASCII filenames
        // [dataStart..]             Raw uncompressed file bytes
        var folderRecordsSize = folderCount * 24;
        var fileRecordBlocksStart = (int)headerSize + folderRecordsSize;

        var folderFileBlockOffsets = new int[folderCount];
        var cursor = fileRecordBlocksStart;
        for (var i = 0; i < folderCount; i++)
        {
            folderFileBlockOffsets[i] = cursor;
            var folderNameLenWithNull = Encoding.ASCII.GetByteCount(folderGroups[i].Folder) + 1;
            cursor += 1 + folderNameLenWithNull + (folderGroups[i].Files.Length * 16);
        }

        var fileNameBlockStart = cursor;
        var dataStart = fileNameBlockStart + totalFileNameLength;
        var totalDataSize = folderGroups.Sum(static g => g.Files.Sum(static f => f.Content.Length));
        var output = new byte[dataStart + totalDataSize];

        // 1. Write Header (36 bytes)
        Encoding.ASCII.GetBytes("BSA\0", output.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4, 4), bsaVersionSse);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8, 4), headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(12, 4), archiveFlags);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(16, 4), checked((uint)folderCount));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(20, 4), checked((uint)totalFileCount));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(24, 4), checked((uint)totalFolderNameLength));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(28, 4), checked((uint)totalFileNameLength));
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(32, 2), fileFlags);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(34, 2), 0);

        // 2. Write Folder Records (24 bytes each in v105)
        // Per Bethesda BSA spec, folder.offset stores (actualFileRecordBlockOffset + totalFileNameLength).
        var folderRecOffset = (int)headerSize;
        for (var i = 0; i < folderCount; i++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(folderRecOffset, 8), folderGroups[i].FolderHash);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(folderRecOffset + 8, 4), checked((uint)folderGroups[i].Files.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(folderRecOffset + 12, 4), 0u);
            BinaryPrimitives.WriteUInt64LittleEndian(
                output.AsSpan(folderRecOffset + 16, 8),
                checked((ulong)(folderFileBlockOffsets[i] + totalFileNameLength)));
            folderRecOffset += 24;
        }

        // 3. Write File Record Blocks, File Name Block, and Raw File Data
        var fileNameCursor = fileNameBlockStart;
        var dataCursor = dataStart;

        for (var i = 0; i < folderCount; i++)
        {
            var blockCursor = folderFileBlockOffsets[i];
            var folderAscii = Encoding.ASCII.GetBytes(folderGroups[i].Folder);
            output[blockCursor++] = checked((byte)(folderAscii.Length + 1));
            Buffer.BlockCopy(folderAscii, 0, output, blockCursor, folderAscii.Length);
            blockCursor += folderAscii.Length;
            output[blockCursor++] = 0;

            foreach (var file in folderGroups[i].Files)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(blockCursor, 8), file.FileHash);
                BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(blockCursor + 8, 4), checked((uint)file.Content.Length));
                BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(blockCursor + 12, 4), checked((uint)dataCursor));
                blockCursor += 16;

                var fileNameAscii = Encoding.ASCII.GetBytes(file.FileName);
                Buffer.BlockCopy(fileNameAscii, 0, output, fileNameCursor, fileNameAscii.Length);
                fileNameCursor += fileNameAscii.Length;
                output[fileNameCursor++] = 0;

                Buffer.BlockCopy(file.Content, 0, output, dataCursor, file.Content.Length);
                dataCursor += file.Content.Length;
            }
        }

        return output;
    }

    /// <summary>
    /// Builds a minimal, uncompressed, byte-deterministic Fallout 4 BA2 (<c>GNRL</c> v1) archive
    /// containing the supplied files (e.g. <c>"Strings/MyMod_en.STRINGS"</c>).
    /// </summary>
    public static byte[] BuildFallout4GnrlBa2(IReadOnlyList<(string ArchivePath, byte[] Content)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0)
        {
            throw new ArgumentException("BA2 archive must contain at least one file.", nameof(files));
        }

        var normalized = files
            .Select(static f =>
            {
                var path = f.ArchivePath.Replace('/', '\\').TrimStart('\\');
                var lower = path.ToLowerInvariant();
                var lastSlash = lower.LastIndexOf('\\');
                var dir = lastSlash >= 0 ? lower[..lastSlash] : string.Empty;
                var fileName = lastSlash >= 0 ? lower[(lastSlash + 1)..] : lower;
                var dotIndex = fileName.LastIndexOf('.');
                var stem = dotIndex >= 0 ? fileName[..dotIndex] : fileName;
                var ext = dotIndex >= 0 ? fileName[(dotIndex + 1)..] : string.Empty;
                return (
                    ArchivePath: path,
                    Dir: dir,
                    Stem: stem,
                    Ext: ext,
                    f.Content);
            })
            .OrderBy(static x => x.ArchivePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static x => x.ArchivePath, StringComparer.Ordinal)
            .ToArray();

        const int headerSize = 24;
        const int entrySize = 36;
        var fileCount = normalized.Length;
        var dataStart = headerSize + (fileCount * entrySize);
        var totalDataSize = normalized.Sum(static f => f.Content.Length);
        var nameTableOffset = dataStart + totalDataSize;
        var nameTableSize = normalized.Sum(static f => 2 + Encoding.ASCII.GetByteCount(f.ArchivePath));

        var output = new byte[nameTableOffset + nameTableSize];

        // 1. Header (24 bytes): "BTDX", version=1, "GNRL", fileCount, nameTableOffset
        Encoding.ASCII.GetBytes("BTDX", output.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4, 4), 1u);
        Encoding.ASCII.GetBytes("GNRL", output.AsSpan(8, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(12, 4), checked((uint)fileCount));
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(16, 8), checked((ulong)nameTableOffset));

        // 2. Entries (36 bytes each) + Data + Name Table
        var entryCursor = headerSize;
        var dataCursor = dataStart;
        var nameCursor = nameTableOffset;

        foreach (var file in normalized)
        {
            var nameHash = ComputeFallout4Ba2Hash(file.Stem);
            var dirHash = ComputeFallout4Ba2Hash(file.Dir);

            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(entryCursor, 4), nameHash);

            // 4-byte null-padded extension (truncated to 4 bytes if longer, e.g. "stri" for ".strings")
            Span<byte> extBytes = output.AsSpan(entryCursor + 4, 4);
            extBytes.Clear();
            var rawExt = Encoding.ASCII.GetBytes(file.Ext);
            rawExt.AsSpan(0, Math.Min(4, rawExt.Length)).CopyTo(extBytes);

            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(entryCursor + 8, 4), dirHash);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(entryCursor + 12, 4), 0x0010_0100u);
            BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(entryCursor + 16, 8), checked((ulong)dataCursor));
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(entryCursor + 24, 4), 0u); // packedSize == 0 -> uncompressed
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(entryCursor + 28, 4), checked((uint)file.Content.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(entryCursor + 32, 4), 0xBAADF00Du);
            entryCursor += entrySize;

            Buffer.BlockCopy(file.Content, 0, output, dataCursor, file.Content.Length);
            dataCursor += file.Content.Length;

            var pathAscii = Encoding.ASCII.GetBytes(file.ArchivePath);
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(nameCursor, 2), checked((ushort)pathAscii.Length));
            Buffer.BlockCopy(pathAscii, 0, output, nameCursor + 2, pathAscii.Length);
            nameCursor += 2 + pathAscii.Length;
        }

        return output;
    }

    /// <summary>
    /// Standard Bethesda TES4/Skyrim BSA hash algorithm for directory paths (empty extension).
    /// </summary>
    public static ulong ComputeBsaFolderHash(string folderPath)
        => ComputeBsaHash(folderPath.ToLowerInvariant().Replace('/', '\\'), string.Empty);

    /// <summary>
    /// Standard Bethesda TES4/Skyrim BSA hash algorithm for file names (splitting stem and dot-extension).
    /// </summary>
    public static ulong ComputeBsaFileHash(string fileName)
    {
        var lower = fileName.ToLowerInvariant();
        var dot = lower.LastIndexOf('.');
        return dot >= 0
            ? ComputeBsaHash(lower[..dot], lower[dot..])
            : ComputeBsaHash(lower, string.Empty);
    }

    private static ulong ComputeBsaHash(string stem, string ext)
    {
        var chars = Encoding.ASCII.GetBytes(stem);
        ulong hash1 = 0;
        if (chars.Length > 0)
        {
            hash1 = chars[^1]
                | ((chars.Length > 2 ? (ulong)chars[^2] : 0UL) << 8)
                | ((ulong)chars.Length << 16)
                | ((ulong)chars[0] << 24);

            hash1 |= ext switch
            {
                ".kf" => 0x80UL,
                ".nif" => 0x8000UL,
                ".dds" => 0x8080UL,
                ".wav" => 0x80000000UL,
                _ => 0UL
            };
        }

        uint hash2 = 0;
        for (var i = 1; i < chars.Length - 2; i++)
        {
            hash2 = unchecked((hash2 * 0x1003Fu) + chars[i]);
        }

        uint hash3 = 0;
        var extBytes = Encoding.ASCII.GetBytes(ext);
        for (var i = 0; i < extBytes.Length; i++)
        {
            hash3 = unchecked((hash3 * 0x1003Fu) + extBytes[i]);
        }

        var high = unchecked(hash2 + hash3);
        return ((ulong)high << 32) | hash1;
    }

    /// <summary>
    /// Fallout 4 BA2 hash (standard reflected IEEE CRC-32 with 0 initial state and no final XOR,
    /// matching Bethesda's BSArchive2 hash).
    /// </summary>
    public static uint ComputeFallout4Ba2Hash(string text)
    {
        uint crc = 0;
        foreach (var ch in text)
        {
            var b = (byte)char.ToLowerInvariant(ch);
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB88320u : (crc >> 1);
            }
        }

        return crc;
    }
}
