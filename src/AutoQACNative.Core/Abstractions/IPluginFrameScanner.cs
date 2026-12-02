using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Canonical Bethesda binary <c>GRUP</c> container type identifiers.
/// </summary>
public enum PluginGroupType
{
    TopLevel = 0,
    WorldChildren = 1,
    InteriorCellBlock = 2,
    InteriorCellSubBlock = 3,
    ExteriorCellBlock = 4,
    ExteriorCellSubBlock = 5,
    CellChildren = 6,
    TopicChildren = 7,
    CellPersistentChildren = 8,
    CellTemporaryChildren = 9,
    QuestChildren = 10
}

/// <summary>
/// Mutagen-free FormKey pairing an originating Plugin with its 24-bit FormID.
/// </summary>
public readonly record struct PluginFormKey(PluginKey OriginatingPlugin, uint FormId);

/// <summary>
/// Fail-closed exception thrown when a Plugin exhibits structural or framing corruption
/// (invalid TES4/GRUP framing, truncated records, invalid ESL FormID bounds, or duplicate FormKeys).
/// </summary>
public class PluginStructuralCorruptionException : Exception
{
    public PluginKey Plugin { get; }
    public long? Offset { get; }

    public PluginStructuralCorruptionException(
        PluginKey plugin,
        string message,
        long? offset = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Plugin = plugin;
        Offset = offset;
    }
}

/// <summary>
/// Fail-closed exception thrown when two major records within the same Plugin resolve to the same FormKey.
/// </summary>
public sealed class DuplicateFormKeyException : PluginStructuralCorruptionException
{
    public RecordIdentity DuplicateRecord { get; }
    public long FirstOffset { get; }
    public long DuplicateOffset { get; }

    public DuplicateFormKeyException(
        PluginKey plugin,
        RecordIdentity duplicateRecord,
        long firstOffset,
        long duplicateOffset)
        : base(
            plugin,
            $"Plugin '{plugin.FileName}' contains duplicate FormKey {duplicateRecord.DisplayLabel} at offsets 0x{firstOffset:X} and 0x{duplicateOffset:X}. Aborting to avoid corrupting sibling records.",
            duplicateOffset)
    {
        DuplicateRecord = duplicateRecord;
        FirstOffset = firstOffset;
        DuplicateOffset = duplicateOffset;
    }
}

/// <summary>
/// Snapshot of structural TES4 header metadata captured during binary framing scan.
/// </summary>
public sealed record Tes4HeaderSnapshot(
    uint RawFlags,
    bool HasEslFlag,
    float HeaderVersion,
    ushort FormVersion,
    ushort Version2,
    IReadOnlyList<PluginKey> DeclaredMasters,
    long Tes4Length,
    uint OriginalHedrNumRecords,
    uint OriginalNextFormId,
    bool HasIncc,
    bool HasOnam)
{
    public const uint MasterFlagMask = 0x0000_0001u;
    public const uint LocalizedFlagMask = 0x0000_0080u;

    public bool HasEsmFlag => (RawFlags & MasterFlagMask) != 0;
    public bool IsLocalized => (RawFlags & LocalizedFlagMask) != 0;
}

/// <summary>
/// Indexed GRUP container node in a Plugin's binary layout, using half-open byte coordinates
/// <c>[StartOffset, EndOffsetExclusive)</c> and explicit parent-container linkage.
/// </summary>
public sealed record FramedGroup(
    int Index,
    long StartOffset,
    long EndOffsetExclusive,
    PluginGroupType GroupType,
    uint RawLabel,
    string? TopLevelSignature,
    int ParentGroupIndex,
    int TopLevelGroupIndex,
    int? ParentRecordIndex,
    PluginFormKey? ParentFormKey,
    bool IsOrphanedQuestChildren,
    IReadOnlyList<int> DirectChildGroupIndices,
    IReadOnlyList<int> DirectChildRecordIndices)
{
    public long Length => EndOffsetExclusive - StartOffset;
    public bool IsTopLevel => GroupType == PluginGroupType.TopLevel;
}

/// <summary>
/// Indexed major record node in a Plugin's binary layout, using half-open byte coordinates
/// <c>[StartOffset, EndOffsetExclusive)</c> and explicit child-GRUP linkage for containers.
/// </summary>
public sealed record FramedRecord(
    int Index,
    long StartOffset,
    long EndOffsetExclusive,
    RecordIdentity Identity,
    uint RawFormId,
    uint RawFlags,
    bool IsOverride,
    int ParentGroupIndex,
    int TopLevelGroupIndex,
    int? ChildGroupIndex)
{
    public const uint DeletedFlagMask = 0x0000_0020u;
    public const uint PersistentFlagMask = 0x0000_0400u;
    public const uint PartialFormFlagMask = 0x0000_4000u;
    public const uint CompressedFlagMask = 0x0004_0000u;

    public long Length => EndOffsetExclusive - StartOffset;
    public byte MasterIndex => (byte)(RawFormId >> 24);
    public PluginFormKey FormKey => new(Identity.OriginatingPlugin, Identity.FormId);
    public bool IsDeleted => (RawFlags & DeletedFlagMask) != 0;
    public bool IsPersistent => (RawFlags & PersistentFlagMask) != 0;
    public bool IsPartialForm => (RawFlags & PartialFormFlagMask) != 0;
    public bool IsCompressed => (RawFlags & CompressedFlagMask) != 0;
}

/// <summary>
/// Complete verified framing index of a Plugin binary, capturing every major record and every GRUP
/// (including pre-existing empty GRUPs) with explicit parent-container linkage.
/// </summary>
public sealed class PluginFrameIndex
{
    private readonly Dictionary<PluginFormKey, int> _recordIndexByFormKey;

    public PluginFrameIndex(
        PluginKey plugin,
        TargetGame targetGame,
        long sourceLength,
        Tes4HeaderSnapshot header,
        IReadOnlyList<FramedGroup> groups,
        IReadOnlyList<FramedRecord> records)
    {
        if (plugin.IsNull)
        {
            throw new ArgumentException("PluginKey must not be null.", nameof(plugin));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(sourceLength);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(records);

        Plugin = plugin;
        TargetGame = targetGame;
        SourceLength = sourceLength;
        Header = header;
        Groups = groups;
        Records = records;

        _recordIndexByFormKey = new Dictionary<PluginFormKey, int>(records.Count);
        for (var i = 0; i < records.Count; i++)
        {
            _recordIndexByFormKey[records[i].FormKey] = i;
        }
    }

    public PluginKey Plugin { get; }
    public TargetGame TargetGame { get; }
    public long SourceLength { get; }
    public Tes4HeaderSnapshot Header { get; }
    public IReadOnlyList<FramedGroup> Groups { get; }
    public IReadOnlyList<FramedRecord> Records { get; }

    /// <summary>
    /// Exact on-disk <c>HEDR.NumRecords</c> count: all major records (excluding TES4) plus all GRUP headers.
    /// </summary>
    public int TotalRecordAndGroupCount => Records.Count + Groups.Count;

    public bool TryGetRecord(PluginFormKey formKey, out FramedRecord record)
    {
        if (_recordIndexByFormKey.TryGetValue(formKey, out var index))
        {
            record = Records[index];
            return true;
        }

        record = default!;
        return false;
    }

    public bool TryGetRecord(PluginKey originatingPlugin, uint formId, out FramedRecord record)
        => TryGetRecord(new PluginFormKey(originatingPlugin, formId), out record);
}

/// <summary>
/// Scans a Bethesda Plugin stream using Mutagen's <c>RecordLocator</c> (<c>interest: null</c>),
/// capturing empty GRUPs, explicit parent-container linkage, and fail-closed structural validation.
/// </summary>
public interface IPluginFrameScanner
{
    PluginFrameIndex Scan(
        Stream source,
        PluginKey pluginKey,
        TargetGame targetGame,
        CancellationToken cancellationToken = default);

    PluginFrameIndex ScanFile(
        string filePath,
        PluginKey pluginKey,
        TargetGame targetGame,
        CancellationToken cancellationToken = default);
}
