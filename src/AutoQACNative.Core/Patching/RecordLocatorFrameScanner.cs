using System.Buffers.Binary;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Analysis;
using Mutagen.Bethesda.Plugins.Binary.Headers;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Binary.Translations;
using Mutagen.Bethesda.Plugins.Exceptions;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;

namespace AutoQACNative.Core.Patching;

/// <summary>
/// Scans a Plugin binary stream via Mutagen's <c>RecordLocator.GetLocations(..., interest: null)</c>,
/// capturing pre-existing empty GRUPs, explicit parent-container linkage, duplicate FormKey rejection,
/// structural bounds checks, ESL FormID bounds validation, and 1,024-record cooperative cancellation.
/// </summary>
internal sealed class RecordLocatorFrameScanner : IPluginFrameScanner
{
    public const int CancellationCheckRecordInterval = 1024;
    private const int CancellationCheckBitmask = CancellationCheckRecordInterval - 1;

    private static readonly RecordType Tes4Type = new("TES4");
    private static readonly RecordType GrupType = new("GRUP");
    private static readonly RecordType HedrType = new("HEDR");
    private static readonly RecordType MastType = new("MAST");
    private static readonly RecordType InccType = new("INCC");
    private static readonly RecordType OnamType = new("ONAM");

    private readonly IGameAdapterRegistry _adapterRegistry;

    public RecordLocatorFrameScanner(IGameAdapterRegistry adapterRegistry)
    {
        _adapterRegistry = adapterRegistry ?? throw new ArgumentNullException(nameof(adapterRegistry));
    }

    public PluginFrameIndex ScanFile(
        string filePath,
        PluginKey pluginKey,
        TargetGame targetGame,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 65_536,
            FileOptions.SequentialScan);

        return Scan(stream, pluginKey, targetGame, cancellationToken);
    }

    public PluginFrameIndex Scan(
        Stream source,
        PluginKey pluginKey,
        TargetGame targetGame,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException("Source stream must be readable and seekable.", nameof(source));
        }

        if (pluginKey.IsNull)
        {
            throw new ArgumentException("PluginKey must not be null.", nameof(pluginKey));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var adapter = _adapterRegistry.GetAdapter(targetGame);
        var constants = GameConstants.Get(adapter.DefaultGameRelease);
        var descriptor = adapter.Descriptor;
        var modKey = pluginKey.ToModKey();
        var sourceLength = source.Length;

        var (headerSnapshot, masters) = ReadAndValidateTes4(source, sourceLength, pluginKey, modKey, constants);

        var capturedHeaders = new List<CapturedRecordHeader>();
        RecordLocatorResults locatorResults;

        try
        {
            source.Seek(0, SeekOrigin.Begin);
            using var mutagenStream = new MutagenBinaryReadStream(
                source,
                new ParsingMeta(constants, modKey, masters),
                dispose: false);

            var scannedRecordCount = 0;
            locatorResults = RecordLocator.GetLocations(
                mutagenStream,
                interest: null,
                additionalCriteria: (reader, majorHeader) =>
                {
                    if ((++scannedRecordCount & CancellationCheckBitmask) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    var pos = reader.Position;
                    if (majorHeader.RecordType == GrupType)
                    {
                        throw new PluginStructuralCorruptionException(
                            pluginKey,
                            $"Plugin '{pluginKey.FileName}' contains an unexpected GRUP header at offset 0x{pos:X} where a major record was expected.",
                            pos);
                    }

                    if (majorHeader.TotalLength < constants.MajorConstants.HeaderLength
                        || pos + majorHeader.TotalLength > sourceLength)
                    {
                        throw new PluginStructuralCorruptionException(
                            pluginKey,
                            $"Major record '{majorHeader.RecordType.Type}' at offset 0x{pos:X} declares length {majorHeader.TotalLength}, exceeding stream length {sourceLength}.",
                            pos);
                    }

                    capturedHeaders.Add(new CapturedRecordHeader(
                        StartOffset: pos,
                        RawFormId: majorHeader.FormID.Raw,
                        RawFlags: unchecked((uint)majorHeader.MajorRecordFlags)));
                    return true;
                });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PluginStructuralCorruptionException)
        {
            throw;
        }
        catch (Exception ex) when (ex is MalformedDataException
            or ArgumentOutOfRangeException
            or ArgumentException
            or OverflowException
            or EndOfStreamException
            or InvalidDataException)
        {
            throw new PluginStructuralCorruptionException(
                pluginKey,
                $"Structural framing corruption detected while scanning '{pluginKey.FileName}': {ex.Message}",
                offset: null,
                innerException: ex);
        }

        cancellationToken.ThrowIfCancellationRequested();

        return BuildVerifiedFrameIndex(
            pluginKey,
            targetGame,
            sourceLength,
            constants,
            descriptor,
            headerSnapshot,
            masters,
            locatorResults,
            capturedHeaders);
    }

    private static (Tes4HeaderSnapshot Snapshot, IReadOnlySeparatedMasterPackage Masters) ReadAndValidateTes4(
        Stream source,
        long sourceLength,
        PluginKey pluginKey,
        ModKey modKey,
        GameConstants constants)
    {
        var headerLength = constants.ModHeaderLength;
        if (sourceLength < headerLength)
        {
            throw new PluginStructuralCorruptionException(
                pluginKey,
                $"Plugin '{pluginKey.FileName}' is truncated ({sourceLength} bytes; expected at least {headerLength} bytes for TES4 header).",
                offset: 0);
        }

        source.Seek(0, SeekOrigin.Begin);
        Span<byte> prefix = stackalloc byte[headerLength];
        source.ReadExactly(prefix);

        var signature = new RecordType(BinaryPrimitives.ReadInt32LittleEndian(prefix[0..4]));
        if (signature != Tes4Type)
        {
            throw new PluginStructuralCorruptionException(
                pluginKey,
                $"Plugin '{pluginKey.FileName}' does not start with a TES4 header (found '{signature.Type}').",
                offset: 0);
        }

        var contentLength = BinaryPrimitives.ReadUInt32LittleEndian(prefix[4..8]);
        var totalLengthLong = headerLength + (long)contentLength;
        if (contentLength > int.MaxValue - headerLength || totalLengthLong > sourceLength)
        {
            throw new PluginStructuralCorruptionException(
                pluginKey,
                $"TES4 header in '{pluginKey.FileName}' declares {contentLength} content bytes (total {totalLengthLong}), exceeding stream length {sourceLength}.",
                offset: 0);
        }

        var totalLength = checked((int)totalLengthLong);
        var buffer = new byte[totalLength];
        prefix.CopyTo(buffer);
        if (contentLength > 0)
        {
            source.ReadExactly(buffer, headerLength, checked((int)contentLength));
        }

        ModHeaderFrame frame;
        try
        {
            frame = new ModHeaderFrame(constants, buffer);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or ArgumentException or OverflowException)
        {
            throw new PluginStructuralCorruptionException(
                pluginKey,
                $"Failed to frame TES4 header in '{pluginKey.FileName}': {ex.Message}",
                offset: 0,
                innerException: ex);
        }

        var rawFlags = unchecked((uint)frame.Flags);
        var hasEslFlag = constants.SmallMasterFlag is { } eslMask
            && (rawFlags & unchecked((uint)eslMask)) != 0;
        var formVersion = constants.MajorConstants.FormVersionLocationOffset is { } fvOffset && fvOffset + 2 <= headerLength
            ? BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(fvOffset, 2))
            : (ushort)0;
        var version2 = constants.MajorConstants.FormVersionLocationOffset is { } v2Offset && v2Offset + 4 <= headerLength
            ? BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(v2Offset + 2, 2))
            : (ushort)0;

        var hasHedr = false;
        var headerVersion = 0f;
        var originalNumRecords = 0u;
        var originalNextFormId = 0u;
        var hasIncc = false;
        var hasOnam = false;
        var declaredMasters = new List<PluginKey>();

        try
        {
            foreach (var sub in frame.EnumerateSubrecords())
            {
                if (sub.RecordType == HedrType)
                {
                    if (sub.ContentLength < 12)
                    {
                        throw new PluginStructuralCorruptionException(
                            pluginKey,
                            $"TES4 HEDR subrecord in '{pluginKey.FileName}' is truncated ({sub.ContentLength} bytes; expected at least 12).",
                            sub.Location);
                    }

                    hasHedr = true;
                    headerVersion = BinaryPrimitives.ReadSingleLittleEndian(sub.Content.Slice(0, 4));
                    originalNumRecords = BinaryPrimitives.ReadUInt32LittleEndian(sub.Content.Slice(4, 4));
                    originalNextFormId = BinaryPrimitives.ReadUInt32LittleEndian(sub.Content.Slice(8, 4));
                }
                else if (sub.RecordType == MastType)
                {
                    var masterName = BinaryStringUtility.ProcessWholeToZString(
                        sub.Content,
                        constants.Encodings.NonTranslated);
                    if (!PluginKey.TryParse(masterName, out var masterKey))
                    {
                        throw new PluginStructuralCorruptionException(
                            pluginKey,
                            $"TES4 header in '{pluginKey.FileName}' contains an invalid MAST entry '{masterName}'.",
                            sub.Location);
                    }

                    declaredMasters.Add(masterKey);
                }
                else if (sub.RecordType == InccType)
                {
                    hasIncc = true;
                }
                else if (sub.RecordType == OnamType)
                {
                    hasOnam = true;
                }
            }
        }
        catch (PluginStructuralCorruptionException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or ArgumentException or OverflowException or EndOfStreamException)
        {
            throw new PluginStructuralCorruptionException(
                pluginKey,
                $"TES4 subrecords in '{pluginKey.FileName}' are truncated or malformed: {ex.Message}",
                offset: 0,
                innerException: ex);
        }

        if (!hasHedr)
        {
            throw new PluginStructuralCorruptionException(
                pluginKey,
                $"TES4 header in '{pluginKey.FileName}' is missing its required HEDR subrecord.",
                offset: 0);
        }

        var masterRefs = frame.ToMasterReferenceCollection(modKey);
        var separatedMasters = SeparatedMasterPackage.Factory(
            constants.Release,
            modKey,
            frame.MasterStyle,
            masterRefs,
            masterFlagLookup: null);

        var snapshot = new Tes4HeaderSnapshot(
            RawFlags: rawFlags,
            HasEslFlag: hasEslFlag,
            HeaderVersion: headerVersion,
            FormVersion: formVersion,
            Version2: version2,
            DeclaredMasters: declaredMasters,
            Tes4Length: frame.TotalLength,
            OriginalHedrNumRecords: originalNumRecords,
            OriginalNextFormId: originalNextFormId,
            HasIncc: hasIncc,
            HasOnam: hasOnam);

        return (snapshot, separatedMasters);
    }

    private static PluginFrameIndex BuildVerifiedFrameIndex(
        PluginKey pluginKey,
        TargetGame targetGame,
        long sourceLength,
        GameConstants constants,
        ITargetGameDescriptor descriptor,
        Tes4HeaderSnapshot headerSnapshot,
        IReadOnlySeparatedMasterPackage masters,
        RecordLocatorResults locatorResults,
        List<CapturedRecordHeader> capturedHeaders)
    {
        var groupCount = locatorResults.GrupLocations.Count;
        var recordCount = locatorResults.ListedRecords.Count;

        if (capturedHeaders.Count != recordCount)
        {
            throw new PluginStructuralCorruptionException(
                pluginKey,
                $"Internal framing mismatch in '{pluginKey.FileName}': captured {capturedHeaders.Count} headers vs. {recordCount} located records.");
        }

        var groupHeaderLength = constants.GroupConstants.HeaderLength;
        var groupIndexByOffset = new Dictionary<long, int>(groupCount);
        var groupBuilders = new MutableGroupNode[groupCount];

        var groupIndex = 0;
        foreach (var marker in locatorResults.GrupLocations.Values)
        {
            var i = groupIndex++;
            var start = marker.Location.Min;
            var endExcl = checked(marker.Location.Max + 1);
            var length = endExcl - start;

            if (start < headerSnapshot.Tes4Length || endExcl > sourceLength || length < groupHeaderLength)
            {
                throw new PluginStructuralCorruptionException(
                    pluginKey,
                    $"GRUP at offset 0x{start:X} has invalid bounds [{start}, {endExcl}) for stream length {sourceLength}.",
                    start);
            }

            var groupType = (PluginGroupType)marker.GroupType;
            if (groupType == PluginGroupType.QuestChildren && !descriptor.SupportsOrphanedQuestChildrenGroups)
            {
                throw new PluginStructuralCorruptionException(
                    pluginKey,
                    $"GRUP at offset 0x{start:X} uses Fallout 4 QuestChildren GroupType 10, which is unsupported for {descriptor.DisplayName}.",
                    start);
            }

            var parentGroupIndex = -1;
            if (!marker.Parents.IsEmpty)
            {
                var parentStart = marker.Parents.Peek().Location.Min;
                if (!groupIndexByOffset.TryGetValue(parentStart, out parentGroupIndex))
                {
                    throw new PluginStructuralCorruptionException(
                        pluginKey,
                        $"GRUP at offset 0x{start:X} references missing parent GRUP at offset 0x{parentStart:X}.",
                        start);
                }

                var parentNode = groupBuilders[parentGroupIndex];
                if (start < parentNode.StartOffset + groupHeaderLength || endExcl > parentNode.EndOffsetExclusive)
                {
                    throw new PluginStructuralCorruptionException(
                        pluginKey,
                        $"GRUP at offset 0x{start:X} [{start}, {endExcl}) escapes parent GRUP [{parentNode.StartOffset}, {parentNode.EndOffsetExclusive}).",
                        start);
                }

                parentNode.DirectChildGroups.Add(i);
            }

            var topLevelGroupIndex = parentGroupIndex == -1
                ? i
                : groupBuilders[parentGroupIndex].TopLevelGroupIndex;

            var rawLabel = unchecked((uint)marker.ContainedRecordType.TypeInt);
            string? topLevelSignature = groupType == PluginGroupType.TopLevel ? marker.ContainedRecordType.Type : null;

            PluginFormKey? parentFormKey = null;
            if (GroupHasParentFormId(groupType))
            {
                var decoded = masters.GetFormKey(new FormID(rawLabel), reference: false);
                parentFormKey = new PluginFormKey(decoded.ModKey.ToPluginKey(), decoded.ID);
            }

            groupBuilders[i] = new MutableGroupNode(
                Index: i,
                StartOffset: start,
                EndOffsetExclusive: endExcl,
                GroupType: groupType,
                RawLabel: rawLabel,
                TopLevelSignature: topLevelSignature,
                ParentGroupIndex: parentGroupIndex,
                TopLevelGroupIndex: topLevelGroupIndex,
                ParentFormKey: parentFormKey);

            groupIndexByOffset[start] = i;
        }

        // Assign each major record to its immediate containing GRUP in a single O(G + R) stack pass,
        // simultaneously enforcing fail-closed duplicate FormKey and Light FormID bounds checks.
        var recordBuilders = new MutableRecordNode[recordCount];
        var seenFormKeys = new Dictionary<PluginFormKey, long>(recordCount);
        var recordIndexByParentAndEnd = new Dictionary<(int ParentGroupIndex, long EndOffsetExclusive), int>(recordCount);
        var openGroupStack = new Stack<int>();
        var nextGroupCursor = 0;
        var isLightPlugin = pluginKey.Type == PluginType.Light || headerSnapshot.HasEslFlag;
        var declaredMasterCount = headerSnapshot.DeclaredMasters.Count;

        for (var i = 0; i < recordCount; i++)
        {
            var marker = locatorResults.ListedRecords.Values[i];
            var headerInfo = capturedHeaders[i];
            var start = marker.Location.Min;
            var endExcl = checked(marker.Location.Max + 1);

            if (start != headerInfo.StartOffset)
            {
                throw new PluginStructuralCorruptionException(
                    pluginKey,
                    $"Record offset mismatch at index {i}: located 0x{start:X} vs. header 0x{headerInfo.StartOffset:X}.",
                    start);
            }

            while (nextGroupCursor < groupCount && groupBuilders[nextGroupCursor].StartOffset < start)
            {
                var g = groupBuilders[nextGroupCursor];
                while (openGroupStack.Count > 0 && groupBuilders[openGroupStack.Peek()].EndOffsetExclusive <= g.StartOffset)
                {
                    openGroupStack.Pop();
                }

                openGroupStack.Push(nextGroupCursor);
                nextGroupCursor++;
            }

            while (openGroupStack.Count > 0 && groupBuilders[openGroupStack.Peek()].EndOffsetExclusive <= start)
            {
                openGroupStack.Pop();
            }

            if (openGroupStack.Count == 0)
            {
                throw new PluginStructuralCorruptionException(
                    pluginKey,
                    $"Major record '{marker.Record.Type}' at offset 0x{start:X} is outside all GRUP containers.",
                    start);
            }

            var parentGroupIndex = openGroupStack.Peek();
            var parentGroup = groupBuilders[parentGroupIndex];
            if (start < parentGroup.StartOffset + groupHeaderLength || endExcl > parentGroup.EndOffsetExclusive)
            {
                throw new PluginStructuralCorruptionException(
                    pluginKey,
                    $"Major record '{marker.Record.Type}' at [{start}, {endExcl}) escapes containing GRUP [{parentGroup.StartOffset}, {parentGroup.EndOffsetExclusive}).",
                    start);
            }

            var originatingPlugin = marker.FormKey.ModKey.ToPluginKey();
            var identity = new RecordIdentity(originatingPlugin, marker.FormKey.ID, marker.Record.Type);
            var key = new PluginFormKey(originatingPlugin, marker.FormKey.ID);
            if (!seenFormKeys.TryAdd(key, start))
            {
                throw new DuplicateFormKeyException(pluginKey, identity, seenFormKeys[key], start);
            }

            if (isLightPlugin)
            {
                LightFormIdBoundsValidator.ValidateNewRecordFormId(
                    pluginKey,
                    constants,
                    headerSnapshot.HeaderVersion,
                    declaredMasterCount,
                    headerInfo.RawFormId,
                    identity.Signature,
                    start);
            }

            var isOverride = (byte)(headerInfo.RawFormId >> 24) < declaredMasterCount;
            recordBuilders[i] = new MutableRecordNode(
                Index: i,
                StartOffset: start,
                EndOffsetExclusive: endExcl,
                Identity: identity,
                RawFormId: headerInfo.RawFormId,
                RawFlags: headerInfo.RawFlags,
                IsOverride: isOverride,
                ParentGroupIndex: parentGroupIndex,
                TopLevelGroupIndex: parentGroup.TopLevelGroupIndex);

            parentGroup.DirectChildRecords.Add(i);
            recordIndexByParentAndEnd[(parentGroupIndex, endExcl)] = i;
        }

        // Explicit parent-container linkage (WRLD->1, CELL->6, DIAL->7, FO4 QUST->10) via adjacent offset + FormKey.
        for (var i = 0; i < groupCount; i++)
        {
            var group = groupBuilders[i];
            var expectedParentSignature = GetContainerParentRecordSignature(group.GroupType);
            if (expectedParentSignature is null)
            {
                continue;
            }

            if (recordIndexByParentAndEnd.TryGetValue((group.ParentGroupIndex, group.StartOffset), out var prevRecordIndex))
            {
                var prevRecord = recordBuilders[prevRecordIndex];
                if (prevRecord.Identity.Signature.Equals(expectedParentSignature, StringComparison.Ordinal)
                    && group.ParentFormKey is { } labelFormKey
                    && prevRecord.FormKey == labelFormKey)
                {
                    group.ParentRecordIndex = prevRecordIndex;
                    prevRecord.ChildGroupIndex = i;
                    continue;
                }
            }

            if (group.GroupType == PluginGroupType.QuestChildren)
            {
                group.IsOrphanedQuestChildren = true;
            }
        }

        // Verify exact byte accounting across every GRUP and across top-level stream coverage.
        long topLevelBytes = headerSnapshot.Tes4Length;
        for (var i = 0; i < groupCount; i++)
        {
            var group = groupBuilders[i];
            if (group.ParentGroupIndex == -1)
            {
                topLevelBytes += group.Length;
            }

            long accountedChildrenBytes = groupHeaderLength;
            foreach (var childRecIndex in group.DirectChildRecords)
            {
                accountedChildrenBytes += recordBuilders[childRecIndex].Length;
            }

            foreach (var childGroupIndex in group.DirectChildGroups)
            {
                accountedChildrenBytes += groupBuilders[childGroupIndex].Length;
            }

            if (accountedChildrenBytes != group.Length)
            {
                throw new PluginStructuralCorruptionException(
                    pluginKey,
                    $"GRUP at offset 0x{group.StartOffset:X} declares length {group.Length} bytes, but indexed children account for {accountedChildrenBytes} bytes.",
                    group.StartOffset);
            }
        }

        if (topLevelBytes != sourceLength)
        {
            throw new PluginStructuralCorruptionException(
                pluginKey,
                $"Plugin '{pluginKey.FileName}' top-level TES4 + GRUP coverage ({topLevelBytes} bytes) does not match stream length ({sourceLength} bytes).",
                topLevelBytes);
        }

        var framedGroups = new FramedGroup[groupCount];
        for (var i = 0; i < groupCount; i++)
        {
            framedGroups[i] = groupBuilders[i].ToImmutable();
        }

        var framedRecords = new FramedRecord[recordCount];
        for (var i = 0; i < recordCount; i++)
        {
            framedRecords[i] = recordBuilders[i].ToImmutable();
        }

        return new PluginFrameIndex(
            pluginKey,
            targetGame,
            sourceLength,
            headerSnapshot,
            framedGroups,
            framedRecords);
    }

    private static bool GroupHasParentFormId(PluginGroupType groupType)
        => groupType is PluginGroupType.WorldChildren
            or PluginGroupType.CellChildren
            or PluginGroupType.TopicChildren
            or PluginGroupType.CellPersistentChildren
            or PluginGroupType.CellTemporaryChildren
            or PluginGroupType.QuestChildren;

    private static string? GetContainerParentRecordSignature(PluginGroupType groupType)
        => groupType switch
        {
            PluginGroupType.WorldChildren => "WRLD",
            PluginGroupType.CellChildren => "CELL",
            PluginGroupType.TopicChildren => "DIAL",
            PluginGroupType.QuestChildren => "QUST",
            _ => null
        };

    private readonly record struct CapturedRecordHeader(
        long StartOffset,
        uint RawFormId,
        uint RawFlags);

    private sealed class MutableGroupNode(
        int Index,
        long StartOffset,
        long EndOffsetExclusive,
        PluginGroupType GroupType,
        uint RawLabel,
        string? TopLevelSignature,
        int ParentGroupIndex,
        int TopLevelGroupIndex,
        PluginFormKey? ParentFormKey)
    {
        public int Index { get; } = Index;
        public long StartOffset { get; } = StartOffset;
        public long EndOffsetExclusive { get; } = EndOffsetExclusive;
        public long Length => EndOffsetExclusive - StartOffset;
        public PluginGroupType GroupType { get; } = GroupType;
        public uint RawLabel { get; } = RawLabel;
        public string? TopLevelSignature { get; } = TopLevelSignature;
        public int ParentGroupIndex { get; } = ParentGroupIndex;
        public int TopLevelGroupIndex { get; } = TopLevelGroupIndex;
        public PluginFormKey? ParentFormKey { get; } = ParentFormKey;
        public int? ParentRecordIndex { get; set; }
        public bool IsOrphanedQuestChildren { get; set; }
        public List<int> DirectChildGroups { get; } = [];
        public List<int> DirectChildRecords { get; } = [];

        public FramedGroup ToImmutable()
            => new(
                Index: Index,
                StartOffset: StartOffset,
                EndOffsetExclusive: EndOffsetExclusive,
                GroupType: GroupType,
                RawLabel: RawLabel,
                TopLevelSignature: TopLevelSignature,
                ParentGroupIndex: ParentGroupIndex,
                TopLevelGroupIndex: TopLevelGroupIndex,
                ParentRecordIndex: ParentRecordIndex,
                ParentFormKey: ParentFormKey,
                IsOrphanedQuestChildren: IsOrphanedQuestChildren,
                DirectChildGroupIndices: DirectChildGroups.Count == 0 ? Array.Empty<int>() : DirectChildGroups.ToArray(),
                DirectChildRecordIndices: DirectChildRecords.Count == 0 ? Array.Empty<int>() : DirectChildRecords.ToArray());
    }

    private sealed class MutableRecordNode(
        int Index,
        long StartOffset,
        long EndOffsetExclusive,
        RecordIdentity Identity,
        uint RawFormId,
        uint RawFlags,
        bool IsOverride,
        int ParentGroupIndex,
        int TopLevelGroupIndex)
    {
        public int Index { get; } = Index;
        public long StartOffset { get; } = StartOffset;
        public long EndOffsetExclusive { get; } = EndOffsetExclusive;
        public long Length => EndOffsetExclusive - StartOffset;
        public RecordIdentity Identity { get; } = Identity;
        public PluginFormKey FormKey => new(Identity.OriginatingPlugin, Identity.FormId);
        public uint RawFormId { get; } = RawFormId;
        public uint RawFlags { get; } = RawFlags;
        public bool IsOverride { get; } = IsOverride;
        public int ParentGroupIndex { get; } = ParentGroupIndex;
        public int TopLevelGroupIndex { get; } = TopLevelGroupIndex;
        public int? ChildGroupIndex { get; set; }

        public FramedRecord ToImmutable()
            => new(
                Index: Index,
                StartOffset: StartOffset,
                EndOffsetExclusive: EndOffsetExclusive,
                Identity: Identity,
                RawFormId: RawFormId,
                RawFlags: RawFlags,
                IsOverride: IsOverride,
                ParentGroupIndex: ParentGroupIndex,
                TopLevelGroupIndex: TopLevelGroupIndex,
                ChildGroupIndex: ChildGroupIndex);
    }
}
