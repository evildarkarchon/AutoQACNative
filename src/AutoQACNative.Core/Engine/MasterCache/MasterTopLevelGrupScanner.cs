using System.Buffers.Binary;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Headers;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using Noggog;

namespace AutoQACNative.Core.Adapters.MasterCache;

/// <summary>
/// Lightweight streaming header walker for cached Masters (ADR-0006):
/// discovers top-level GRUP byte ranges in O(top-level GRUPs) seeks without reading payloads,
/// and lazily scans only a requested top-level GRUP into a compact FormKey offset dictionary
/// (never running full-ESM RecordLocator on Masters).
/// </summary>
public static class MasterTopLevelGrupScanner
{
    public const int CancellationCheckInterval = 1024;
    private const int CancellationCheckBitmask = CancellationCheckInterval - 1;

    private static readonly RecordType Tes4Type = new("TES4");
    private static readonly RecordType GrupType = new("GRUP");
    private static readonly RecordType HedrType = new("HEDR");
    private static readonly RecordType WrldType = new("WRLD");

    public static MasterFileHeaderInfo ScanHeaderAndTopLevelGrups(
        Stream stream,
        GameRelease release,
        ModKey modKey,
        IReadOnlyCache<IModMasterStyledGetter, ModKey>? masterFlagsLookup = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("Master stream must be readable and seekable.", nameof(stream));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var constants = GameConstants.Get(release);
        var streamLength = stream.Length;
        var modHeaderLength = constants.ModHeaderLength;
        if (streamLength < modHeaderLength)
        {
            throw new InvalidDataException(
                $"Master '{modKey.FileName}' is truncated ({streamLength} bytes; expected at least {modHeaderLength} bytes for TES4 header).");
        }

        stream.Seek(0, SeekOrigin.Begin);
        Span<byte> prefix = stackalloc byte[modHeaderLength];
        stream.ReadExactly(prefix);

        var signature = new RecordType(BinaryPrimitives.ReadInt32LittleEndian(prefix[0..4]));
        if (signature != Tes4Type)
        {
            throw new InvalidDataException(
                $"Master '{modKey.FileName}' does not begin with a TES4 header (found '{signature.Type}').");
        }

        var tes4ContentLength = BinaryPrimitives.ReadUInt32LittleEndian(prefix[4..8]);
        var tes4TotalLengthLong = modHeaderLength + (long)tes4ContentLength;
        if (tes4ContentLength > int.MaxValue - modHeaderLength || tes4TotalLengthLong > streamLength)
        {
            throw new InvalidDataException(
                $"TES4 header in Master '{modKey.FileName}' declares {tes4ContentLength} content bytes, exceeding stream length {streamLength}.");
        }

        var tes4TotalLength = checked((int)tes4TotalLengthLong);
        var tes4Buffer = new byte[tes4TotalLength];
        prefix.CopyTo(tes4Buffer);
        if (tes4ContentLength > 0)
        {
            stream.ReadExactly(tes4Buffer, modHeaderLength, checked((int)tes4ContentLength));
        }

        var modHeaderFrame = new ModHeaderFrame(constants, tes4Buffer);
        float? modHeaderVersion = null;
        foreach (var sub in modHeaderFrame.EnumerateSubrecords())
        {
            if (sub.RecordType == HedrType && sub.ContentLength >= 4)
            {
                modHeaderVersion = BinaryPrimitives.ReadSingleLittleEndian(sub.Content.Slice(0, 4));
                break;
            }
        }

        var masterRefs = modHeaderFrame.ToMasterReferenceCollection(modKey);
        var separatedMasters = SeparatedMasterPackage.Factory(
            release,
            modKey,
            modHeaderFrame.MasterStyle,
            masterRefs,
            masterFlagsLookup);

        var groupHeaderLength = constants.GroupConstants.HeaderLength;
        var topLevelGrups = new Dictionary<RecordType, List<TopLevelGrupSpan>>();
        Span<byte> groupHeader = stackalloc byte[groupHeaderLength];

        var position = (long)tes4TotalLength;
        while (position + groupHeaderLength <= streamLength)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (stream.Position != position)
            {
                stream.Seek(position, SeekOrigin.Begin);
            }

            stream.ReadExactly(groupHeader);
            var sig = new RecordType(BinaryPrimitives.ReadInt32LittleEndian(groupHeader[0..4]));
            if (sig != GrupType)
            {
                throw new InvalidDataException(
                    $"Expected top-level GRUP header at offset 0x{position:X} in Master '{modKey.FileName}', found '{sig.Type}'.");
            }

            var groupLength = BinaryPrimitives.ReadUInt32LittleEndian(groupHeader[4..8]);
            var endOffset = position + groupLength;
            if (groupLength < groupHeaderLength || endOffset > streamLength)
            {
                throw new InvalidDataException(
                    $"Top-level GRUP at offset 0x{position:X} in Master '{modKey.FileName}' has invalid length {groupLength} for stream length {streamLength}.");
            }

            var containedType = new RecordType(BinaryPrimitives.ReadInt32LittleEndian(groupHeader[8..12]));
            if (!topLevelGrups.TryGetValue(containedType, out var spans))
            {
                spans = new List<TopLevelGrupSpan>(1);
                topLevelGrups[containedType] = spans;
            }

            spans.Add(new TopLevelGrupSpan(containedType, position, endOffset));
            position = endOffset;
        }

        var readOnlyMap = new Dictionary<RecordType, IReadOnlyList<TopLevelGrupSpan>>(topLevelGrups.Count);
        foreach (var (key, list) in topLevelGrups)
        {
            readOnlyMap[key] = list;
        }

        return new MasterFileHeaderInfo(
            modKey,
            release,
            separatedMasters,
            modHeaderVersion,
            tes4TotalLength,
            readOnlyMap);
    }

    public static Dictionary<FormKey, MasterRawRecordSliceLocation> ScanTopLevelGrupRecords(
        Stream stream,
        MasterFileHeaderInfo headerInfo,
        RecordType topLevelGrupType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(headerInfo);
        cancellationToken.ThrowIfCancellationRequested();

        if (!headerInfo.TopLevelGrupsByType.TryGetValue(topLevelGrupType, out var spans)
            || spans.Count == 0)
        {
            return new Dictionary<FormKey, MasterRawRecordSliceLocation>(0);
        }

        var constants = GameConstants.Get(headerInfo.Release);
        var groupHeaderLength = constants.GroupConstants.HeaderLength;
        var majorHeaderLength = constants.MajorConstants.HeaderLength;
        var headerBufferSize = Math.Max(groupHeaderLength, majorHeaderLength);
        Span<byte> header = stackalloc byte[headerBufferSize];

        var result = new Dictionary<FormKey, MasterRawRecordSliceLocation>();
        var isWorldspaceTopGrup = topLevelGrupType == WrldType;
        var scannedHeaders = 0;

        for (var i = 0; i < spans.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var span = spans[i];
            var position = span.StartOffset + groupHeaderLength;
            var endOffset = span.EndOffsetExclusive;

            while (position < endOffset)
            {
                if ((++scannedHeaders & CancellationCheckBitmask) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (position + groupHeaderLength > endOffset)
                {
                    throw new InvalidDataException(
                        $"Truncated header at offset 0x{position:X} inside GRUP ({topLevelGrupType.Type}) of Master '{headerInfo.ModKey.FileName}'.");
                }

                if (stream.Position != position)
                {
                    stream.Seek(position, SeekOrigin.Begin);
                }

                stream.ReadExactly(header[..groupHeaderLength]);
                var sig = new RecordType(BinaryPrimitives.ReadInt32LittleEndian(header[0..4]));

                if (sig == GrupType)
                {
                    var nestedGroupLength = BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]);
                    if (nestedGroupLength < groupHeaderLength || position + nestedGroupLength > endOffset)
                    {
                        throw new InvalidDataException(
                            $"Invalid nested GRUP length {nestedGroupLength} at offset 0x{position:X} in Master '{headerInfo.ModKey.FileName}'.");
                    }

                    // Step straight into the nested GRUP contents in linear order.
                    position += groupHeaderLength;
                    continue;
                }

                if (majorHeaderLength > groupHeaderLength)
                {
                    if (position + majorHeaderLength > endOffset)
                    {
                        throw new InvalidDataException(
                            $"Truncated major record header at offset 0x{position:X} in Master '{headerInfo.ModKey.FileName}'.");
                    }

                    stream.ReadExactly(header[groupHeaderLength..majorHeaderLength]);
                }

                var contentLength = BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]);
                var totalLengthLong = majorHeaderLength + (long)contentLength;
                if (totalLengthLong > int.MaxValue || position + totalLengthLong > endOffset)
                {
                    throw new InvalidDataException(
                        $"Major record '{sig.Type}' at offset 0x{position:X} declares length {totalLengthLong}, exceeding GRUP end 0x{endOffset:X} in Master '{headerInfo.ModKey.FileName}'.");
                }

                var rawFormId = BinaryPrimitives.ReadUInt32LittleEndian(header[12..16]);
                var formKey = headerInfo.MasterReferences.GetFormKey(new FormID(rawFormId), reference: false);

                result[formKey] = new MasterRawRecordSliceLocation(
                    Offset: position,
                    Length: (int)totalLengthLong,
                    RecordType: sig,
                    InWorldspace: isWorldspaceTopGrup && sig != WrldType);

                position += totalLengthLong;
            }
        }

        return result;
    }

    /// <summary>
    /// Single-Master streaming header fallback for untyped COED/RecordTypeInfoCacheReader probes
    /// when a FormKey is not found in the IFactionGetter fast path. Scans only 24-byte headers
    /// across non-skipped top-level GRUPs, stopping immediately upon locating the target FormKey.
    /// </summary>
    public static bool TryFindRecordHeaderInSingleMaster(
        Stream stream,
        MasterFileHeaderInfo headerInfo,
        FormKey targetFormKey,
        out MasterRawRecordSliceLocation location,
        IReadOnlySet<RecordType>? skipTopLevelGrups = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(headerInfo);
        cancellationToken.ThrowIfCancellationRequested();

        var constants = GameConstants.Get(headerInfo.Release);
        var groupHeaderLength = constants.GroupConstants.HeaderLength;
        var majorHeaderLength = constants.MajorConstants.HeaderLength;
        var headerBufferSize = Math.Max(groupHeaderLength, majorHeaderLength);
        Span<byte> header = stackalloc byte[headerBufferSize];

        var scannedHeaders = 0;

        foreach (var (topLevelType, spans) in headerInfo.TopLevelGrupsByType)
        {
            if (skipTopLevelGrups is not null && skipTopLevelGrups.Contains(topLevelType))
            {
                continue;
            }

            var isWorldspaceTopGrup = topLevelType == WrldType;
            for (var i = 0; i < spans.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var span = spans[i];
                var position = span.StartOffset + groupHeaderLength;
                var endOffset = span.EndOffsetExclusive;

                while (position < endOffset)
                {
                    if ((++scannedHeaders & CancellationCheckBitmask) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    if (position + groupHeaderLength > endOffset)
                    {
                        break;
                    }

                    if (stream.Position != position)
                    {
                        stream.Seek(position, SeekOrigin.Begin);
                    }

                    stream.ReadExactly(header[..groupHeaderLength]);
                    var sig = new RecordType(BinaryPrimitives.ReadInt32LittleEndian(header[0..4]));

                    if (sig == GrupType)
                    {
                        var nestedGroupLength = BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]);
                        if (nestedGroupLength < groupHeaderLength || position + nestedGroupLength > endOffset)
                        {
                            break;
                        }

                        position += groupHeaderLength;
                        continue;
                    }

                    if (majorHeaderLength > groupHeaderLength)
                    {
                        if (position + majorHeaderLength > endOffset)
                        {
                            break;
                        }

                        stream.ReadExactly(header[groupHeaderLength..majorHeaderLength]);
                    }

                    var contentLength = BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]);
                    var totalLengthLong = majorHeaderLength + (long)contentLength;
                    if (totalLengthLong > int.MaxValue || position + totalLengthLong > endOffset)
                    {
                        break;
                    }

                    var rawFormId = BinaryPrimitives.ReadUInt32LittleEndian(header[12..16]);
                    var formKey = headerInfo.MasterReferences.GetFormKey(new FormID(rawFormId), reference: false);
                    if (formKey == targetFormKey)
                    {
                        location = new MasterRawRecordSliceLocation(
                            Offset: position,
                            Length: (int)totalLengthLong,
                            RecordType: sig,
                            InWorldspace: isWorldspaceTopGrup && sig != WrldType);
                        return true;
                    }

                    position += totalLengthLong;
                }
            }
        }

        location = default;
        return false;
    }

    public static ReadOnlyMemory<byte> ReadRawRecordBytes(
        Stream stream,
        MasterRawRecordSliceLocation location)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (location.Offset < 0 || location.Length <= 0 || location.Offset + location.Length > stream.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(location), "Raw record slice location is out of stream bounds.");
        }

        var bytes = new byte[location.Length];
        stream.Seek(location.Offset, SeekOrigin.Begin);
        stream.ReadExactly(bytes, 0, location.Length);
        return bytes;
    }
}
