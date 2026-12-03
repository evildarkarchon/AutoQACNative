using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Plugins.Utility;
using Mutagen.Bethesda.Strings;

namespace AutoQACNative.Core.Adapters.SemanticComparison;

/// <summary>
/// Role of a binary record slice within a candidate-ITM Master override chain.
/// </summary>
public enum ValidationSliceRole
{
    Target = 0,
    OriginatingMaster = 1,
    IntermediateMaster = 2
}

/// <summary>
/// Isolated raw binary slice of a single major record (un-decompressed on-disk bytes)
/// used for dual-side candidate-ITM <c>ThrowOnUnknown = true</c> validation.
/// </summary>
public sealed record RawRecordValidationSlice(
    ModKey SourceModKey,
    ReadOnlyMemory<byte> RawRecordBytes,
    GameRelease Release,
    IReadOnlySeparatedMasterPackage MasterReferences,
    ILinkCache? ScopedLinkCache = null,
    IStringsFolderLookup? StringsLookup = null,
    RecordTypeInfoCacheReader? RecordInfoCache = null,
    float? ModHeaderVersion = null,
    bool InWorldspace = false,
    ValidationSliceRole SliceRole = ValidationSliceRole.Target);

/// <summary>
/// Outcome of dual-side candidate-ITM <c>ThrowOnUnknown = true</c> binary slice validation.
/// </summary>
public sealed record CandidateItmValidationResult(
    bool IsSafeToRemove,
    CleaningWarning? Warning = null)
{
    public static CandidateItmValidationResult Safe { get; } = new(true);
}

/// <summary>
/// Validates candidate-ITM records on both target and Master slices using isolated
/// single-record <c>T.CreateFromBinary(MutagenFrame)</c> with <c>ThrowOnUnknown = true</c>.
/// </summary>
public interface ICandidateItmUnknownSubrecordValidator
{
    CandidateItmValidationResult Validate(
        IMajorRecordGetter candidateRecord,
        IReadOnlyList<RawRecordValidationSlice> slices);
}
