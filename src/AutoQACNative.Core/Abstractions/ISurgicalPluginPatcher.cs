using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Declarative set of record deletions, record replacements, empty-GRUP pruning, and optional
/// finalization-only TES4/WRLD\OFST maintenance to plan over a scanned <see cref="PluginFrameIndex"/>.
/// </summary>
public sealed record SurgicalPatchRequest
{
    public IReadOnlySet<int> DeletedRecordIndices { get; init; } = EmptyIntSet.Instance;
    public IReadOnlyDictionary<int, ReadOnlyMemory<byte>> ReplacedRecords { get; init; } = EmptyReplacementMap.Instance;
    public bool PruneEmptyGroups { get; init; } = true;

    /// <summary>
    /// When true, rewrites TES4 (HEDR.NumRecords, INCC, [XXXX+]ONAM, extension flags) and strips
    /// stale WRLD\OFST subrecords from modified worldspaces — strictly gated on effective changes.
    /// Set to false on intermediate Passes 1–3 and true only once after convergence.
    /// </summary>
    public bool FinalizeHeaders { get; init; }

    /// <summary>
    /// Indicates that an earlier pass already performed effective changes on this Plugin,
    /// allowing finalization on a converged buffer that has zero additional record edits in the final call.
    /// </summary>
    public bool HasPriorPassChanges { get; init; }

    /// <summary>
    /// Optional identities of surviving WRLD records whose WorldChildren were modified in earlier passes.
    /// </summary>
    public IReadOnlySet<RecordIdentity>? AdditionalModifiedWorldspaceIdentities { get; init; }

    private static class EmptyIntSet
    {
        public static readonly IReadOnlySet<int> Instance = new HashSet<int>();
    }

    private static class EmptyReplacementMap
    {
        public static readonly IReadOnlyDictionary<int, ReadOnlyMemory<byte>> Instance =
            new Dictionary<int, ReadOnlyMemory<byte>>();
    }
}

/// <summary>
/// Verified, sorted, non-overlapping surgical edit plan computed over a <see cref="PluginFrameIndex"/>.
/// </summary>
public sealed record SurgicalPatchPlan(
    bool HasEffectiveChanges,
    int DeletedRecordCount,
    int ReplacedRecordCount,
    int EmptyGroupsRemoved,
    int SurvivingRecordCount,
    int SurvivingGroupCount,
    uint ResultingHedrNumRecords,
    uint ResultingInteriorCellCount,
    IReadOnlyList<uint> ResultingOnamFormIds,
    int WorldspaceOfstStrippedCount,
    long SourceLength,
    long ExpectedOutputLength,
    IReadOnlyList<BinaryRangePatch> Patches);

/// <summary>
/// Builds and executes surgical binary patch plans combining bottom-up empty-GRUP pruning,
/// ancestor GRUP length recalculation, finalization-only TES4/ONAM/INCC maintenance,
/// WRLD\OFST stripping, and spill-aware streaming materialization.
/// </summary>
public interface ISurgicalPluginPatcher
{
    SurgicalPatchPlan BuildPlan(
        Stream source,
        PluginFrameIndex frameIndex,
        SurgicalPatchRequest request,
        CancellationToken cancellationToken = default);

    Task<BinaryRangePatchResult> ApplyPlanAsync(
        Stream source,
        Stream destination,
        SurgicalPatchPlan plan,
        CancellationToken cancellationToken = default);

    Task<SpillableBuffer> MaterializePlanAsync(
        Stream source,
        SurgicalPatchPlan plan,
        IRunSpillBufferManager spillManager,
        SpillBufferCategory category,
        string label,
        CancellationToken cancellationToken = default);
}
