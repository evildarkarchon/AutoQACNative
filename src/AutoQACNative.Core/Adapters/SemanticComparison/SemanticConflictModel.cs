using AutoQACNative.Core.Domain;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Records;

namespace AutoQACNative.Core.Adapters.SemanticComparison;

/// <summary>
/// TES5Edit-aligned conflict priority (<c>TwbConflictPriority</c>) governing how field
/// differences affect record-level ITM classification.
/// </summary>
public enum SemanticConflictPriority
{
    Ignore = 0,
    Benign = 1,
    BenignIfAdded = 2,
    Override = 3,
    NormalIgnoreEmpty = 4,
    Normal = 5,
    Translate = 6,
    Critical = 7
}

/// <summary>
/// TES5Edit-aligned aggregate conflict state across all Plugins in a record's Master chain
/// (<c>TConflictAll</c>). Enum ordering strictly mirrors <c>TES5Edit/Core/wbInterface.pas</c>.
/// </summary>
public enum SemanticConflictAll
{
    Unknown = 0,
    OnlyOne = 1,
    NoConflict = 2,
    ConflictBenign = 3,
    Override = 4,
    Conflict = 5,
    ConflictCritical = 6
}

/// <summary>
/// TES5Edit-aligned conflict state for a specific Plugin slot in a record's Master chain
/// (<c>TConflictThis</c>). Enum ordering strictly mirrors <c>TES5Edit/Core/wbInterface.pas</c>.
/// </summary>
public enum SemanticConflictThis
{
    Unknown = 0,
    Ignored = 1,
    NotDefined = 2,
    IdenticalToMaster = 3,
    OnlyOne = 4,
    HiddenByModGroup = 5,
    Master = 6,
    ConflictBenign = 7,
    Override = 8,
    IdenticalToMasterWinsConflict = 9,
    ConflictWins = 10,
    ConflictLoses = 11
}

/// <summary>
/// Structured explanation for why a record was classified as ITM or preserved.
/// </summary>
public enum SemanticItmDecisionReason
{
    IdenticalToOriginatingMaster = 0,
    BenignConflictRemovable = 1,
    SingleRecordOnly = 2,
    InjectedRecord = 3,
    ProtectedRecordType = 4,
    ItpoPreserved = 5,
    RevertingOverridePreserved = 6,
    ConflictPreserved = 7,
    DifferentFormIdBenignPreserved = 8,
    UnknownSubrecordPreserved = 9,
    RecordParseErrorPreserved = 10,
    MismatchedRecordType = 11
}

/// <summary>
/// Per-slot context carried through semantic property evaluation and custom sort-key extraction.
/// </summary>
public sealed class SemanticEvaluationContext
{
    public SemanticEvaluationContext(
        ModKey sourceModKey,
        IReadOnlySeparatedMasterPackage? masterReferences = null,
        ILinkCache? scopedLinkCache = null,
        IMajorRecordGetter? containingRecord = null,
        RawRecordValidationSlice? validationSlice = null,
        IMajorRecordGetter? parentRecord = null)
    {
        SourceModKey = sourceModKey;
        MasterReferences = masterReferences;
        ScopedLinkCache = scopedLinkCache;
        ContainingRecord = containingRecord;
        ValidationSlice = validationSlice;
        ParentRecord = parentRecord;
    }

    public ModKey SourceModKey { get; }
    public IReadOnlySeparatedMasterPackage? MasterReferences { get; }
    public ILinkCache? ScopedLinkCache { get; }
    public IMajorRecordGetter? ContainingRecord { get; }
    public RawRecordValidationSlice? ValidationSlice { get; }
    public IMajorRecordGetter? ParentRecord { get; }

    public static SemanticEvaluationContext Empty { get; } = new(ModKey.Null);
}

/// <summary>
/// Outcome of evaluating a target record against its full transitive Master override chain
/// (including optional dual-side candidate-ITM <c>ThrowOnUnknown</c> safety validation).
/// </summary>
public sealed record SemanticItmEvaluationResult(
    bool IsItm,
    SemanticConflictAll ConflictAll,
    SemanticConflictThis ConflictThis,
    SemanticItmDecisionReason Reason,
    CleaningWarning? Warning = null);

/// <summary>
/// One record entry in an evaluated Master override chain (<c>[OriginatingMaster, ..., Target]</c>),
/// optionally carrying its Master references (for <c>&lt;ByteArray&gt;</c> FormID remapping) and
/// raw binary slice (for dual-side candidate-ITM <c>ThrowOnUnknown</c> validation).
/// </summary>
public sealed record SemanticChainEntry(
    IMajorRecordGetter Record,
    ModKey SourceModKey = default,
    IReadOnlySeparatedMasterPackage? MasterReferences = null,
    RawRecordValidationSlice? ValidationSlice = null,
    IMajorRecordGetter? ParentRecord = null);
