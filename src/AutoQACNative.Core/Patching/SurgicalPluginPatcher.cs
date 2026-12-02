using System.Buffers.Binary;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using Mutagen.Bethesda.Plugins.Meta;

namespace AutoQACNative.Core.Patching;

/// <summary>
/// Builds and materializes surgical binary patch plans combining bottom-up empty-GRUP pruning,
/// ancestor GRUP length recalculation, finalization-only TES4/ONAM/INCC maintenance,
/// and WRLD\OFST stripping over <see cref="IBinaryRangePatcher"/>.
/// </summary>
internal sealed class SurgicalPluginPatcher : ISurgicalPluginPatcher
{
    private readonly IGameAdapterRegistry _adapterRegistry;
    private readonly IBinaryRangePatcher _rangePatcher;

    public SurgicalPluginPatcher(
        IGameAdapterRegistry adapterRegistry,
        IBinaryRangePatcher rangePatcher)
    {
        _adapterRegistry = adapterRegistry ?? throw new ArgumentNullException(nameof(adapterRegistry));
        _rangePatcher = rangePatcher ?? throw new ArgumentNullException(nameof(rangePatcher));
    }

    public SurgicalPatchPlan BuildPlan(
        Stream source,
        PluginFrameIndex frameIndex,
        SurgicalPatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(frameIndex);
        ArgumentNullException.ThrowIfNull(request);

        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException("Source stream must be readable and seekable.", nameof(source));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var adapter = _adapterRegistry.GetAdapter(frameIndex.TargetGame);
        var constants = GameConstants.Get(adapter.DefaultGameRelease);
        var descriptor = adapter.Descriptor;
        var majorHeaderLength = constants.MajorConstants.HeaderLength;
        var groupHeaderLength = constants.GroupConstants.HeaderLength;

        var recordCount = frameIndex.Records.Count;
        var groupCount = frameIndex.Groups.Count;

        // Validate deleted and replaced record indices and replacement framing.
        var recordDeleted = new bool[recordCount];
        foreach (var recIndex in request.DeletedRecordIndices)
        {
            if ((uint)recIndex >= (uint)recordCount)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(request),
                    $"Deleted record index {recIndex} is outside valid range [0, {recordCount}).");
            }

            recordDeleted[recIndex] = true;
        }

        var recordNewLength = new long[recordCount];
        for (var i = 0; i < recordCount; i++)
        {
            recordNewLength[i] = recordDeleted[i] ? 0 : frameIndex.Records[i].Length;
        }

        foreach (var (recIndex, replacementBytes) in request.ReplacedRecords)
        {
            if ((uint)recIndex >= (uint)recordCount)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(request),
                    $"Replaced record index {recIndex} is outside valid range [0, {recordCount}).");
            }

            if (recordDeleted[recIndex])
            {
                throw new ArgumentException(
                    $"Record index {recIndex} cannot be both deleted and replaced in the same surgical patch request.",
                    nameof(request));
            }

            ValidateReplacementMajorRecordBytes(
                replacementBytes,
                majorHeaderLength,
                recIndex,
                frameIndex.Records[recIndex].Identity.Signature);
            recordNewLength[recIndex] = replacementBytes.Length;
        }

        // Step 1: Bottom-up empty-GRUP pruning and group modification propagation.
        // Groups are ordered by ascending StartOffset (pre-order DFS), so every child has index > parent.
        var groupPruned = new bool[groupCount];
        var groupModified = new bool[groupCount];
        var emptyGroupsRemoved = 0;

        for (var i = groupCount - 1; i >= 0; i--)
        {
            var group = frameIndex.Groups[i];
            var hasSurvivingChildRecord = false;
            var hasSurvivingChildGroup = false;
            var modified = false;

            foreach (var childRecIndex in group.DirectChildRecordIndices)
            {
                if (recordDeleted[childRecIndex])
                {
                    modified = true;
                }
                else
                {
                    hasSurvivingChildRecord = true;
                    if (request.ReplacedRecords.ContainsKey(childRecIndex))
                    {
                        modified = true;
                    }
                }
            }

            foreach (var childGroupIndex in group.DirectChildGroupIndices)
            {
                if (groupPruned[childGroupIndex])
                {
                    modified = true;
                }
                else
                {
                    hasSurvivingChildGroup = true;
                    if (groupModified[childGroupIndex])
                    {
                        modified = true;
                    }
                }
            }

            if (request.PruneEmptyGroups && !hasSurvivingChildRecord && !hasSurvivingChildGroup)
            {
                groupPruned[i] = true;
                groupModified[i] = true;
                emptyGroupsRemoved++;
            }
            else
            {
                groupModified[i] = modified;
            }
        }

        // Step 2: Fail-fast guard — never delete a container major record whose child GRUP still has surviving children.
        for (var i = 0; i < recordCount; i++)
        {
            if (!recordDeleted[i])
            {
                continue;
            }

            var rec = frameIndex.Records[i];
            if (rec.ChildGroupIndex is { } childGroupIdx && !groupPruned[childGroupIdx])
            {
                throw new InvalidOperationException(
                    $"Cannot delete container record {rec.Identity.DisplayLabel} while its child GRUP at offset 0x{frameIndex.Groups[childGroupIdx].StartOffset:X} still has surviving children.");
            }
        }

        var deletedCount = request.DeletedRecordIndices.Count;
        var replacedCount = request.ReplacedRecords.Count;
        var hasEffectiveChanges = request.HasPriorPassChanges
            || deletedCount > 0
            || replacedCount > 0
            || emptyGroupsRemoved > 0;

        var survivingRecordCount = recordCount - deletedCount;
        var survivingGroupCount = groupCount - emptyGroupsRemoved;
        var resultingHedrNumRecords = checked((uint)(survivingRecordCount + survivingGroupCount));

        // Compute surviving INCC (interior CELL count under top-level GRUP(CELL)) and canonical ONAM.
        var effectiveFlags = Tes4HeaderPatcher.ComputeEnforcedFlags(frameIndex.Plugin, frameIndex.Header.RawFlags, constants);
        var shouldEmitOnam = Tes4HeaderPatcher.ShouldEmitOnam(frameIndex.Plugin, effectiveFlags, descriptor.OnamPolicy);
        var isLightPlugin = frameIndex.Plugin.Type == Domain.PluginType.Light
            || Tes4HeaderPatcher.HasLightFlag(effectiveFlags, constants);
        var declaredMasterCount = frameIndex.Header.DeclaredMasters.Count;
        var onamEligibleSignatures = descriptor.OnamEligibleSignatures;

        uint interiorCellCount = 0;
        var onamList = shouldEmitOnam ? new List<uint>() : null;

        for (var i = 0; i < recordCount; i++)
        {
            if (recordDeleted[i])
            {
                continue;
            }

            var rec = frameIndex.Records[i];
            var rawFormId = rec.RawFormId;
            var rawFlags = rec.RawFlags;

            if (request.ReplacedRecords.TryGetValue(i, out var replacementBytes))
            {
                rawFlags = BinaryPrimitives.ReadUInt32LittleEndian(replacementBytes.Span.Slice(8, 4));
                rawFormId = BinaryPrimitives.ReadUInt32LittleEndian(replacementBytes.Span.Slice(12, 4));
            }

            if (isLightPlugin && request.FinalizeHeaders && hasEffectiveChanges)
            {
                LightFormIdBoundsValidator.ValidateNewRecordFormId(
                    frameIndex.Plugin,
                    constants,
                    frameIndex.Header.HeaderVersion,
                    declaredMasterCount,
                    rawFormId,
                    rec.Identity.Signature,
                    rec.StartOffset);
            }

            if (rec.Identity.Signature.Equals("CELL", StringComparison.Ordinal)
                && string.Equals(frameIndex.Groups[rec.TopLevelGroupIndex].TopLevelSignature, "CELL", StringComparison.Ordinal))
            {
                interiorCellCount++;
            }

            if (onamList is not null)
            {
                var masterIndex = (byte)(rawFormId >> 24);
                var isPersistent = (rawFlags & FramedRecord.PersistentFlagMask) != 0;
                if (masterIndex < declaredMasterCount
                    && !isPersistent
                    && onamEligibleSignatures.Contains(rec.Identity.Signature))
                {
                    onamList.Add(rawFormId);
                }
            }
        }

        IReadOnlyList<uint> resultingOnam;
        if (onamList is { Count: > 0 })
        {
            onamList.Sort();
            resultingOnam = onamList;
        }
        else
        {
            resultingOnam = Array.Empty<uint>();
        }

        // xEdit esUnsaved gate: never touch an already-clean Plugin solely for stale TES4/WRLD\OFST fields.
        if (!hasEffectiveChanges)
        {
            return new SurgicalPatchPlan(
                HasEffectiveChanges: false,
                DeletedRecordCount: 0,
                ReplacedRecordCount: 0,
                EmptyGroupsRemoved: 0,
                SurvivingRecordCount: survivingRecordCount,
                SurvivingGroupCount: survivingGroupCount,
                ResultingHedrNumRecords: resultingHedrNumRecords,
                ResultingInteriorCellCount: interiorCellCount,
                ResultingOnamFormIds: resultingOnam,
                WorldspaceOfstStrippedCount: 0,
                SourceLength: frameIndex.SourceLength,
                ExpectedOutputLength: frameIndex.SourceLength,
                Patches: Array.Empty<BinaryRangePatch>());
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Step 3: Finalization-only WRLD\OFST stripping on modified worldspaces (before computing final GRUP lengths!).
        Dictionary<int, IReadOnlyList<BinaryRangePatch>>? wrldOfstPatchesByRecord = null;
        var worldspaceOfstStrippedCount = 0;

        if (request.FinalizeHeaders)
        {
            for (var i = 0; i < recordCount; i++)
            {
                if (recordDeleted[i])
                {
                    continue;
                }

                var rec = frameIndex.Records[i];
                if (!rec.Identity.Signature.Equals("WRLD", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!IsWorldspaceMarkedModified(rec, groupModified, request))
                {
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();

                var hasReplacement = request.ReplacedRecords.TryGetValue(i, out var replacementSlice);
                ReadOnlyMemory<byte> rawWrldBytes;
                if (hasReplacement)
                {
                    rawWrldBytes = replacementSlice;
                }
                else
                {
                    rawWrldBytes = ReadExactSlice(source, rec.StartOffset, checked((int)rec.Length));
                }

                var stripResult = WorldspaceOfstStripper.TryStripOfst(
                    rawWrldBytes,
                    rec.StartOffset,
                    rec.EndOffsetExclusive,
                    isFromReplacementBuffer: hasReplacement,
                    constants);

                if (stripResult is { } stripped)
                {
                    wrldOfstPatchesByRecord ??= new Dictionary<int, IReadOnlyList<BinaryRangePatch>>();
                    wrldOfstPatchesByRecord[i] = stripped.Patches;
                    recordNewLength[i] = stripped.NewTotalLength;
                    worldspaceOfstStrippedCount++;
                }
            }
        }

        // Step 4: Bottom-up recalculation of exact surviving GRUP byte lengths with uint32 bounds check.
        var newGroupLength = new long[groupCount];
        for (var i = groupCount - 1; i >= 0; i--)
        {
            if (groupPruned[i])
            {
                newGroupLength[i] = 0;
                continue;
            }

            var group = frameIndex.Groups[i];
            long total = groupHeaderLength;

            foreach (var childRecIndex in group.DirectChildRecordIndices)
            {
                if (!recordDeleted[childRecIndex])
                {
                    total += recordNewLength[childRecIndex];
                }
            }

            foreach (var childGroupIndex in group.DirectChildGroupIndices)
            {
                if (!groupPruned[childGroupIndex])
                {
                    total += newGroupLength[childGroupIndex];
                }
            }

            if (total > uint.MaxValue)
            {
                throw new OverflowException(
                    $"Recalculated GRUP length ({total} bytes) at offset 0x{group.StartOffset:X} exceeds uint32 maximum.");
            }

            newGroupLength[i] = total;
        }

        // Step 5: Assemble strictly disjoint binary range patches.
        var patches = new List<BinaryRangePatch>();

        if (request.FinalizeHeaders)
        {
            var originalTes4Bytes = ReadExactSlice(source, 0, checked((int)frameIndex.Header.Tes4Length));
            var patchedTes4Bytes = Tes4HeaderPatcher.BuildPatchedTes4(
                originalTes4Bytes,
                constants,
                frameIndex.Plugin,
                effectiveFlags,
                resultingHedrNumRecords,
                interiorCellCount,
                resultingOnam);

            if (!patchedTes4Bytes.AsSpan().SequenceEqual(originalTes4Bytes))
            {
                patches.Add(BinaryRangePatch.Replace(0, frameIndex.Header.Tes4Length, patchedTes4Bytes));
            }
        }

        for (var i = 0; i < groupCount; i++)
        {
            var group = frameIndex.Groups[i];
            if (groupPruned[i])
            {
                // Emit a single excision for the outermost pruned ancestor GRUP; inner pruned nodes are already covered.
                if (group.ParentGroupIndex == -1 || !groupPruned[group.ParentGroupIndex])
                {
                    patches.Add(BinaryRangePatch.Delete(group.StartOffset, group.EndOffsetExclusive));
                }
            }
            else if (newGroupLength[i] != group.Length)
            {
                var sizeBytes = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(sizeBytes, (uint)newGroupLength[i]);
                patches.Add(BinaryRangePatch.Replace(group.StartOffset + 4, group.StartOffset + 8, sizeBytes));
            }
        }

        for (var i = 0; i < recordCount; i++)
        {
            var rec = frameIndex.Records[i];
            if (groupPruned[rec.ParentGroupIndex])
            {
                // Covered by outermost pruned ancestor GRUP deletion.
                continue;
            }

            if (recordDeleted[i])
            {
                patches.Add(BinaryRangePatch.Delete(rec.StartOffset, rec.EndOffsetExclusive));
            }
            else if (wrldOfstPatchesByRecord is not null && wrldOfstPatchesByRecord.TryGetValue(i, out var wrldPatches))
            {
                patches.AddRange(wrldPatches);
            }
            else if (request.ReplacedRecords.TryGetValue(i, out var replacementBytes))
            {
                patches.Add(BinaryRangePatch.Replace(rec.StartOffset, rec.EndOffsetExclusive, replacementBytes));
            }
        }

        var sortedPatches = _rangePatcher.SortAndValidate(frameIndex.SourceLength, patches);
        var expectedOutputLength = _rangePatcher.ValidateAndComputeOutputLength(frameIndex.SourceLength, sortedPatches);

        return new SurgicalPatchPlan(
            HasEffectiveChanges: true,
            DeletedRecordCount: deletedCount,
            ReplacedRecordCount: replacedCount,
            EmptyGroupsRemoved: emptyGroupsRemoved,
            SurvivingRecordCount: survivingRecordCount,
            SurvivingGroupCount: survivingGroupCount,
            ResultingHedrNumRecords: resultingHedrNumRecords,
            ResultingInteriorCellCount: interiorCellCount,
            ResultingOnamFormIds: resultingOnam,
            WorldspaceOfstStrippedCount: worldspaceOfstStrippedCount,
            SourceLength: frameIndex.SourceLength,
            ExpectedOutputLength: expectedOutputLength,
            Patches: sortedPatches);
    }

    public Task<BinaryRangePatchResult> ApplyPlanAsync(
        Stream source,
        Stream destination,
        SurgicalPatchPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return _rangePatcher.ApplyAsync(source, destination, plan.Patches, plan.SourceLength, cancellationToken);
    }

    public Task<SpillableBuffer> MaterializePlanAsync(
        Stream source,
        SurgicalPatchPlan plan,
        IRunSpillBufferManager spillManager,
        SpillBufferCategory category,
        string label,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(spillManager);

        return spillManager.WriteBufferAsync(
            plan.ExpectedOutputLength,
            category,
            label,
            async (destination, ct) =>
            {
                _ = await ApplyPlanAsync(source, destination, plan, ct).ConfigureAwait(false);
            },
            cancellationToken);
    }

    private static bool IsWorldspaceMarkedModified(
        FramedRecord wrldRecord,
        bool[] groupModified,
        SurgicalPatchRequest request)
    {
        if (wrldRecord.ChildGroupIndex is { } childGroupIndex && groupModified[childGroupIndex])
        {
            return true;
        }

        if (request.AdditionalModifiedWorldspaceIdentities?.Contains(wrldRecord.Identity) == true)
        {
            return true;
        }

        return false;
    }

    private static void ValidateReplacementMajorRecordBytes(
        ReadOnlyMemory<byte> replacementBytes,
        int majorHeaderLength,
        int recordIndex,
        string expectedSignature)
    {
        if (replacementBytes.Length < majorHeaderLength)
        {
            throw new ArgumentException(
                $"Replacement bytes for record index {recordIndex} are truncated ({replacementBytes.Length} bytes; minimum {majorHeaderLength}).",
                nameof(replacementBytes));
        }

        var actualSignature = System.Text.Encoding.ASCII.GetString(replacementBytes.Span.Slice(0, 4));
        if (!actualSignature.Equals(expectedSignature, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Replacement bytes for record index {recordIndex} have signature '{actualSignature}', expected '{expectedSignature}'.",
                nameof(replacementBytes));
        }

        var declaredContentLength = BinaryPrimitives.ReadUInt32LittleEndian(replacementBytes.Span.Slice(4, 4));
        var declaredTotalLength = majorHeaderLength + (long)declaredContentLength;
        if (declaredTotalLength != replacementBytes.Length)
        {
            throw new ArgumentException(
                $"Replacement bytes for record index {recordIndex} declare total length {declaredTotalLength}, but buffer length is {replacementBytes.Length}.",
                nameof(replacementBytes));
        }
    }

    private static byte[] ReadExactSlice(Stream source, long offset, int length)
    {
        var buffer = new byte[length];
        source.Seek(offset, SeekOrigin.Begin);
        source.ReadExactly(buffer, 0, length);
        return buffer;
    }
}
