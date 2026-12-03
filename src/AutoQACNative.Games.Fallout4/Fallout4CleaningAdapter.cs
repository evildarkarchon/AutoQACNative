using System.Diagnostics.CodeAnalysis;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Adapters.Udr;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;

namespace AutoQACNative.Games.Fallout4;

/// <summary>
/// Fallout 4 Mutagen-typed cleaning adapter providing 12-signature QAC UDR repair,
/// uncompressed single-record serialization, orthogonal deleted <c>NAVM</c> reporting,
/// and per-GRUP overlay streaming. Full semantic ITM rules and GroupType 10 rules are
/// implemented in #29.
/// </summary>
internal sealed class Fallout4CleaningAdapter : IGameCleaningAdapter
{
    private readonly Fallout4TargetGameDescriptor _descriptor;
    private readonly Fallout4UdrRepairer _udrRepairer;

    public Fallout4CleaningAdapter(
        Fallout4TargetGameDescriptor descriptor,
        ICandidateItmUnknownSubrecordValidator? unknownSubrecordValidator = null)
    {
        _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        _udrRepairer = new Fallout4UdrRepairer(new SingleRecordUdrSerializer(unknownSubrecordValidator));
    }

    public TargetGame Game => TargetGame.Fallout4;
    public ITargetGameDescriptor Descriptor => _descriptor;
    public GameRelease DefaultGameRelease => GameRelease.Fallout4;

    public void Warmup() => Mutagen.Bethesda.Plugins.Warmup.Init();

    public IModDisposeGetter OpenMasterOverlay(
        ModPath modPath,
        BinaryReadParameters? parameters = null)
        => Fallout4Mod.CreateFromBinaryOverlay(modPath, Fallout4Release.Fallout4, parameters);

    public ILinkCache CreateLinkCache(IModGetter mod)
    {
        ArgumentNullException.ThrowIfNull(mod);

        if (mod is not IFallout4ModGetter fallout4Mod)
        {
            throw new ArgumentException(
                $"Expected an {nameof(IFallout4ModGetter)} instance but received '{mod.GetType().FullName}'.",
                nameof(mod));
        }

        return fallout4Mod.ToImmutableLinkCache();
    }

    public bool IsSemanticItm(
        IMajorRecordGetter targetRecord,
        IReadOnlyList<IMajorRecordGetter> masterOverrideChain,
        ILinkCache scopedLinkCache)
        => throw new NotSupportedException("Fallout 4 semantic ITM comparison is implemented in #29.");

    public UdrRepairOutcome TryRepairUdr(
        IMajorRecordGetter deletedRecord,
        IMajorRecordGetter winningMasterRecord,
        ILinkCache scopedLinkCache,
        out ReadOnlyMemory<byte> serializedRecordBytes)
    {
        serializedRecordBytes = ReadOnlyMemory<byte>.Empty;
        throw new NotSupportedException(
            "Fallout 4 UDR repair requires UdrRepairContext; call the TryRepairUdr overload accepting UdrRepairContext.");
    }

    public UdrRepairOutcome TryRepairUdr(
        IMajorRecordGetter deletedRecord,
        IMajorRecordGetter? winningMasterRecord,
        ILinkCache scopedLinkCache,
        UdrRepairContext context,
        out ReadOnlyMemory<byte> serializedRecordBytes)
        => _udrRepairer.TryRepairUdr(
            deletedRecord,
            winningMasterRecord,
            scopedLinkCache,
            context,
            out serializedRecordBytes);

    public bool TryReportDeletedNavmesh(
        RecordIdentity record,
        bool isDeleted,
        int passNumber,
        [NotNullWhen(true)] out CleaningFinding? finding,
        [NotNullWhen(true)] out CleaningWarning? warning)
    {
        if (DeletedNavmeshReporter.Instance.TryReportDeletedNavmesh(record, isDeleted, passNumber, out var report)
            && report is not null)
        {
            finding = report.Finding;
            warning = report.Warning;
            return true;
        }

        finding = null;
        warning = null;
        return false;
    }

    public bool IsUdrEligibleSignature(string signature)
        => QacUdrSignatures.IsRepairablePlacedRefSignature(signature);

    public bool UsesEditorIdChaining(string signature)
        => string.Equals(signature, "GMST", StringComparison.Ordinal)
            || string.Equals(signature, "DFOB", StringComparison.Ordinal);

    public bool TryGetMajorRecordGetterType(
        string signature,
        [NotNullWhen(true)] out Type? getterType)
        => GameRecordMetadataHelper.TryGetMajorRecordGetterType(GameCategory.Fallout4, signature, out getterType);

    public IEnumerable<IMajorRecordGetter> EnumerateTopLevelGroupRecords(
        IModGetter modOverlay,
        string topLevelSignature)
    {
        ArgumentNullException.ThrowIfNull(modOverlay);

        var cellsGroup = modOverlay is IFallout4ModGetter fallout4Mod ? fallout4Mod.Cells : null;
        return GameRecordMetadataHelper.EnumerateTopLevelGroupRecords(
            GameCategory.Fallout4,
            modOverlay,
            cellsGroup,
            topLevelSignature);
    }

    public bool TryMaterializeRecordFromSlice(
        string signature,
        RawRecordValidationSlice slice,
        [NotNullWhen(true)] out IMajorRecordGetter? record,
        bool throwOnUnknown = false)
        => GameRecordMetadataHelper.TryMaterializeRecordFromSlice(
            GameCategory.Fallout4,
            signature,
            slice,
            out record,
            throwOnUnknown);
}
