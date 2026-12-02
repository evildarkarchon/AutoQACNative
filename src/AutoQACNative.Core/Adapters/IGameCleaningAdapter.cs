using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;

namespace AutoQACNative.Core.Adapters;

/// <summary>
/// Outcome of attempting to repair and serialize a deleted placed reference (UDR).
/// </summary>
public enum UdrRepairStatus
{
    Repaired = 0,
    NotApplicable = 1,
    SkippedWithWarning = 2
}

/// <summary>
/// Structured result returned by IGameCleaningAdapter.TryRepairUdr.
/// </summary>
public sealed record UdrRepairOutcome(
    UdrRepairStatus Status,
    CleaningWarning? Warning = null);

/// <summary>
/// Mutagen-typed per-game Service Provider Interface (SPI) encapsulated inside
/// AutoQACNative.Core.Adapters so UI and consumer code never depend on Mutagen types.
/// </summary>
public interface IGameCleaningAdapter
{
    TargetGame Game { get; }
    ITargetGameDescriptor Descriptor { get; }
    GameRelease DefaultGameRelease { get; }

    void Warmup();

    IModDisposeGetter OpenMasterOverlay(
        ModPath modPath,
        BinaryReadParameters? parameters = null);

    ILinkCache CreateLinkCache(IModGetter mod);

    bool IsSemanticItm(
        IMajorRecordGetter targetRecord,
        IReadOnlyList<IMajorRecordGetter> masterOverrideChain,
        ILinkCache scopedLinkCache);

    UdrRepairOutcome TryRepairUdr(
        IMajorRecordGetter deletedRecord,
        IMajorRecordGetter winningMasterRecord,
        ILinkCache scopedLinkCache,
        out ReadOnlyMemory<byte> serializedRecordBytes);
}
