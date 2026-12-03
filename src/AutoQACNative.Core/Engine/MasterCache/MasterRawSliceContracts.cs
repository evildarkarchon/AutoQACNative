using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Strings;

namespace AutoQACNative.Core.Adapters.MasterCache;

/// <summary>
/// Byte span of a single top-level GRUP discovered during Master header open.
/// </summary>
public readonly record struct TopLevelGrupSpan(
    RecordType ContainedRecordType,
    long StartOffset,
    long EndOffsetExclusive)
{
    public long ByteLength => EndOffsetExclusive - StartOffset;
}

/// <summary>
/// Compact location record (~24 bytes per struct) stored in lazy per-(Master, TopLevelGrupType)
/// raw-slice dictionaries for NAVM materialization and dual-side candidate-ITM ThrowOnUnknown validation.
/// </summary>
public readonly record struct MasterRawRecordSliceLocation(
    long Offset,
    int Length,
    RecordType RecordType,
    bool InWorldspace);

/// <summary>
/// Lightweight TES4 + top-level GRUP map discovered once when a MasterCacheEntry opens.
/// </summary>
public sealed class MasterFileHeaderInfo
{
    public MasterFileHeaderInfo(
        ModKey modKey,
        GameRelease release,
        IReadOnlySeparatedMasterPackage masterReferences,
        float? modHeaderVersion,
        int tes4TotalLength,
        IReadOnlyDictionary<RecordType, IReadOnlyList<TopLevelGrupSpan>> topLevelGrupsByType)
    {
        ModKey = modKey;
        Release = release;
        MasterReferences = masterReferences ?? throw new ArgumentNullException(nameof(masterReferences));
        ModHeaderVersion = modHeaderVersion;
        Tes4TotalLength = tes4TotalLength;
        TopLevelGrupsByType = topLevelGrupsByType ?? throw new ArgumentNullException(nameof(topLevelGrupsByType));
    }

    public ModKey ModKey { get; }
    public GameRelease Release { get; }
    public IReadOnlySeparatedMasterPackage MasterReferences { get; }
    public float? ModHeaderVersion { get; }
    public int Tes4TotalLength { get; }
    public IReadOnlyDictionary<RecordType, IReadOnlyList<TopLevelGrupSpan>> TopLevelGrupsByType { get; }

    public long GetTopLevelGrupByteSize(RecordType topLevelGrupType)
    {
        if (!TopLevelGrupsByType.TryGetValue(topLevelGrupType, out var spans))
        {
            return 0;
        }

        long total = 0;
        for (var i = 0; i < spans.Count; i++)
        {
            total += spans[i].ByteLength;
        }

        return total;
    }
}

/// <summary>
/// Raw un-decompressed major record bytes sliced from a cached Master along with the
/// parsing metadata required for isolated single-record deserialization (NAVM or ThrowOnUnknown validation).
/// </summary>
public sealed record MasterRawRecordSlice(
    ModKey SourceModKey,
    FormKey FormKey,
    RecordType RecordType,
    ReadOnlyMemory<byte> RawRecordBytes,
    GameRelease Release,
    IReadOnlySeparatedMasterPackage MasterReferences,
    IStringsFolderLookup? StringsLookup,
    float? ModHeaderVersion,
    bool InWorldspace);
