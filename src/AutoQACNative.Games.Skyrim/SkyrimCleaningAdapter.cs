using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Adapters.Udr;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Skyrim.SemanticRules;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;

namespace AutoQACNative.Games.Skyrim;

/// <summary>
/// Skyrim SE/AE Mutagen-typed cleaning adapter providing compiled semantic ITM comparison via
/// <see cref="SkyrimSemanticRules"/>, direct <see cref="NavigationMesh.CreateFromBinary(MutagenFrame)"/>
/// slice materialization, 12-signature QAC UDR repair with uncompressed single-record serialization,
/// orthogonal deleted <c>NAVM</c> reporting, and per-GRUP overlay streaming.
/// </summary>
internal sealed class SkyrimCleaningAdapter : IGameCleaningAdapter
{
    private readonly SkyrimTargetGameDescriptor _descriptor;
    private readonly SkyrimUdrRepairer _udrRepairer;
    private readonly ISemanticItmComparator _semanticItmComparator;

    public SkyrimCleaningAdapter(
        SkyrimTargetGameDescriptor descriptor,
        ICandidateItmUnknownSubrecordValidator? unknownSubrecordValidator = null,
        ISemanticItmComparatorFactory? comparatorFactory = null)
    {
        _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        _udrRepairer = new SkyrimUdrRepairer(new SingleRecordUdrSerializer(unknownSubrecordValidator));
        _semanticItmComparator = comparatorFactory is not null
            ? comparatorFactory.Create(SkyrimSemanticRules.Instance, unknownSubrecordValidator)
            : new CompiledSemanticItmComparator(SkyrimSemanticRules.Instance, unknownSubrecordValidator);
    }

    internal SkyrimCleaningAdapter(
        SkyrimTargetGameDescriptor descriptor,
        ISemanticItmComparator semanticItmComparator,
        ICandidateItmUnknownSubrecordValidator? unknownSubrecordValidator = null)
    {
        _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        _semanticItmComparator = semanticItmComparator ?? throw new ArgumentNullException(nameof(semanticItmComparator));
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
    {
        ArgumentNullException.ThrowIfNull(targetRecord);
        ArgumentNullException.ThrowIfNull(masterOverrideChain);
        ArgumentNullException.ThrowIfNull(scopedLinkCache);

        return _semanticItmComparator
            .Evaluate(targetRecord, masterOverrideChain, scopedLinkCache)
            .IsItm;
    }

    public SemanticItmEvaluationResult EvaluateSemanticItm(
        SemanticChainEntry target,
        IReadOnlyList<SemanticChainEntry> masterOverrideChain,
        ILinkCache scopedLinkCache,
        bool? isInjectedOverride = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(masterOverrideChain);
        ArgumentNullException.ThrowIfNull(scopedLinkCache);

        return _semanticItmComparator.Evaluate(
            target,
            masterOverrideChain,
            scopedLinkCache,
            isInjectedOverride);
    }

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
    {
        ArgumentNullException.ThrowIfNull(slice);

        // Bypass CellBinaryOverlay.CustomEnd interleaved-NAVM overwrite bug by materializing
        // NAVM records directly from RecordLocator byte slices via NavigationMesh.CreateFromBinary.
        if (string.Equals(signature, "NAVM", StringComparison.Ordinal))
        {
            record = MaterializeNavmeshFromSlice(slice, throwOnUnknown);
            return true;
        }

        return GameRecordMetadataHelper.TryMaterializeRecordFromSlice(
            GameCategory.Skyrim,
            signature,
            slice,
            out record,
            throwOnUnknown);
    }

    private static INavigationMeshGetter MaterializeNavmeshFromSlice(
        RawRecordValidationSlice slice,
        bool throwOnUnknown)
    {
        var constants = GameConstants.Get(slice.Release);
        var meta = new ParsingMeta(constants, slice.SourceModKey, slice.MasterReferences)
        {
            ThrowOnUnknown = throwOnUnknown,
            LinkCache = slice.ScopedLinkCache,
            StringsLookup = slice.StringsLookup,
            RecordInfoCache = slice.RecordInfoCache,
            ModHeaderVersion = slice.ModHeaderVersion,
            InWorldspace = slice.InWorldspace
        };

        var memorySlice = MemoryMarshal.TryGetArray(slice.RawRecordBytes, out var segment) && segment.Array is not null
            ? new ReadOnlyMemorySlice<byte>(segment.Array, segment.Offset, segment.Count)
            : new ReadOnlyMemorySlice<byte>(slice.RawRecordBytes.ToArray());

        using var stream = new MutagenMemoryReadStream(memorySlice, meta);
        var frame = new MutagenFrame(stream);
        return NavigationMesh.CreateFromBinary(frame);
    }
}
