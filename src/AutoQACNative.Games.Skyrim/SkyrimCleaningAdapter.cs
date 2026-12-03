using System.Diagnostics.CodeAnalysis;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Adapters.Udr;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace AutoQACNative.Games.Skyrim;

/// <summary>
/// Skyrim SE/AE Mutagen-typed cleaning adapter providing 12-signature QAC UDR repair,
/// uncompressed single-record serialization, orthogonal deleted <c>NAVM</c> reporting,
/// and per-GRUP overlay streaming. Full semantic ITM rules are implemented in #28.
/// </summary>
internal sealed class SkyrimCleaningAdapter : IGameCleaningAdapter
{
    private readonly SkyrimTargetGameDescriptor _descriptor;
    private readonly SkyrimUdrRepairer _udrRepairer;

    public SkyrimCleaningAdapter(
        SkyrimTargetGameDescriptor descriptor,
        ICandidateItmUnknownSubrecordValidator? unknownSubrecordValidator = null)
    {
        _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        _udrRepairer = new SkyrimUdrRepairer(new SingleRecordUdrSerializer(unknownSubrecordValidator));
    }

    public TargetGame Game => TargetGame.SkyrimSE;
    public ITargetGameDescriptor Descriptor => _descriptor;
    public GameRelease DefaultGameRelease => GameRelease.SkyrimSE;

    public void Warmup() => Mutagen.Bethesda.Plugins.Warmup.Init();

    public IModDisposeGetter OpenMasterOverlay(
        ModPath modPath,
        BinaryReadParameters? parameters = null)
        => SkyrimMod.CreateFromBinaryOverlay(modPath, SkyrimRelease.SkyrimSE, parameters);

    public ILinkCache CreateLinkCache(IModGetter mod)
    {
        ArgumentNullException.ThrowIfNull(mod);

        if (mod is not ISkyrimModGetter skyrimMod)
        {
            throw new ArgumentException(
                $"Expected an {nameof(ISkyrimModGetter)} instance but received '{mod.GetType().FullName}'.",
                nameof(mod));
        }

        return skyrimMod.ToImmutableLinkCache();
    }

    public bool IsSemanticItm(
        IMajorRecordGetter targetRecord,
        IReadOnlyList<IMajorRecordGetter> masterOverrideChain,
        ILinkCache scopedLinkCache)
        => throw new NotSupportedException("Skyrim SE/AE semantic ITM comparison is implemented in #28.");

    public UdrRepairOutcome TryRepairUdr(
        IMajorRecordGetter deletedRecord,
        IMajorRecordGetter winningMasterRecord,
        ILinkCache scopedLinkCache,
        out ReadOnlyMemory<byte> serializedRecordBytes)
    {
        serializedRecordBytes = ReadOnlyMemory<byte>.Empty;
        throw new NotSupportedException(
            "Skyrim SE/AE UDR repair requires UdrRepairContext; call the TryRepairUdr overload accepting UdrRepairContext.");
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
        => string.Equals(signature, "GMST", StringComparison.Ordinal);

    public bool TryGetMajorRecordGetterType(
        string signature,
        [NotNullWhen(true)] out Type? getterType)
        => GameRecordMetadataHelper.TryGetMajorRecordGetterType(GameCategory.Skyrim, signature, out getterType);

    public IEnumerable<IMajorRecordGetter> EnumerateTopLevelGroupRecords(
        IModGetter modOverlay,
        string topLevelSignature)
    {
        ArgumentNullException.ThrowIfNull(modOverlay);

        var cellsGroup = modOverlay is ISkyrimModGetter skyrimMod ? skyrimMod.Cells : null;
        return GameRecordMetadataHelper.EnumerateTopLevelGroupRecords(
            GameCategory.Skyrim,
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
            GameCategory.Skyrim,
            signature,
            slice,
            out record,
            throwOnUnknown);
}
