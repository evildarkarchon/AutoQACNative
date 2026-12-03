using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Adapters.Udr;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Fallout4.SemanticRules;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Exceptions;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Noggog;

#pragma warning disable CS0618 // Delegating obsolete untyped ILinkCache members inside Fallout4OrphanedQuestSafeLinkCache

namespace AutoQACNative.Games.Fallout4;

/// <summary>
/// Fallout 4 Mutagen-typed cleaning adapter providing compiled semantic ITM comparison via
/// <see cref="Fallout4SemanticRules"/>, direct <see cref="NavigationMesh.CreateFromBinary(MutagenFrame)"/>
/// slice materialization, Fallout 4 <c>QUST</c> GroupType 10 (<c>QuestChildren</c>) synthetic-quest
/// suppression, 12-signature QAC UDR repair with uncompressed single-record serialization,
/// orthogonal deleted <c>NAVM</c> reporting, and per-GRUP overlay streaming.
/// </summary>
internal sealed class Fallout4CleaningAdapter : IGameCleaningAdapter
{
    private readonly Fallout4TargetGameDescriptor _descriptor;
    private readonly Fallout4UdrRepairer _udrRepairer;
    private readonly ISemanticItmComparator _semanticItmComparator;

    public Fallout4CleaningAdapter(
        Fallout4TargetGameDescriptor descriptor,
        ICandidateItmUnknownSubrecordValidator? unknownSubrecordValidator = null,
        ISemanticItmComparatorFactory? comparatorFactory = null)
    {
        _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        _udrRepairer = new Fallout4UdrRepairer(new SingleRecordUdrSerializer(unknownSubrecordValidator));
        _semanticItmComparator = comparatorFactory is not null
            ? comparatorFactory.Create(Fallout4SemanticRules.Instance, unknownSubrecordValidator)
            : new CompiledSemanticItmComparator(Fallout4SemanticRules.Instance, unknownSubrecordValidator);
    }

    internal Fallout4CleaningAdapter(
        Fallout4TargetGameDescriptor descriptor,
        ISemanticItmComparator semanticItmComparator,
        ICandidateItmUnknownSubrecordValidator? unknownSubrecordValidator = null)
    {
        _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        _semanticItmComparator = semanticItmComparator ?? throw new ArgumentNullException(nameof(semanticItmComparator));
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

        // Wrap single-mod ImmutableModLinkCache so Mutagen's synthetic empty QUST overlays
        // fabricated for orphaned GroupType 10 (QuestChildren) GRUPs never pollute Master
        // override chains or LinkCache lookups while preserving all real QUSTs and child records.
        return new Fallout4OrphanedQuestSafeLinkCache(fallout4Mod.ToImmutableLinkCache());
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
        var records = GameRecordMetadataHelper.EnumerateTopLevelGroupRecords(
            GameCategory.Fallout4,
            modOverlay,
            cellsGroup,
            topLevelSignature);

        // Suppress Mutagen's synthetic empty QUST overlay fabricated for orphaned GroupType 10
        // (QuestChildren) GRUPs while preserving all genuine QUST records and child DIAL/INFO/DLBR/SCEN records.
        return string.Equals(topLevelSignature, "QUST", StringComparison.Ordinal)
            ? FilterSyntheticOrphanedQuests(records)
            : records;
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
            GameCategory.Fallout4,
            signature,
            slice,
            out record,
            throwOnUnknown);
    }

    private static IEnumerable<IMajorRecordGetter> FilterSyntheticOrphanedQuests(
        IEnumerable<IMajorRecordGetter> records)
    {
        foreach (var record in records)
        {
            if (!SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(record))
            {
                yield return record;
            }
        }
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

    /// <summary>
    /// Detects Mutagen 0.54.4's synthetic <c>QuestBinaryOverlay</c> fabricated from a zeroed 24-byte
    /// <c>MajorRecordHeaderWritable</c> when reading an orphaned Fallout 4 <c>QuestChildren</c>
    /// (GroupType 10) <c>GRUP</c> without a preceding <c>QUST</c> major record.
    /// Genuine on-disk <c>QUST</c> overlays (including empty, compressed, and <c>PartialForm</c> quests)
    /// always have the 4-byte ASCII signature <c>"QUST"</c> immediately preceding <c>_structData</c>
    /// (at <c>_startPos - 8</c>), whereas Mutagen's synthetic header has <c>0x00000000</c>.
    /// </summary>
    private static class SyntheticOrphanedQuestGuard
    {
        private const int QustRecordTypeInt = 0x54535551; // "QUST" little-endian
        private static readonly Type? QuestBinaryOverlayType =
            typeof(Quest).Assembly.GetType("Mutagen.Bethesda.Fallout4.QuestBinaryOverlay");
        private static readonly Func<object, (byte[]? Array, int StartPos)>? BackingSliceReader =
            CompileBackingSliceReader();

        public static bool IsSyntheticOrphanedQuest(IMajorRecordGetter? record)
        {
            if (record is not IQuestGetter
                || QuestBinaryOverlayType is null
                || BackingSliceReader is null
                || record.GetType() != QuestBinaryOverlayType)
            {
                return false;
            }

            var (array, startPos) = BackingSliceReader(record);
            if (array is null || startPos < 8 || startPos > array.Length)
            {
                return false;
            }

            var signatureInt = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(startPos - 8, 4));
            return signatureInt != QustRecordTypeInt;
        }

        public static bool CouldMatchQuestType(Type type)
            => typeof(IQuestGetter).IsAssignableFrom(type) || type.IsAssignableFrom(typeof(IQuestGetter));

        private static Func<object, (byte[]? Array, int StartPos)>? CompileBackingSliceReader()
        {
            var overlayBaseType = typeof(IMajorRecordGetter).Assembly
                .GetType("Mutagen.Bethesda.Plugins.Binary.Overlay.PluginBinaryOverlay");
            var structDataField = overlayBaseType?.GetField(
                "_structData",
                BindingFlags.Instance | BindingFlags.NonPublic);
            var sliceType = typeof(ReadOnlyMemorySlice<byte>);
            var arrField = sliceType.GetField("_arr", BindingFlags.Instance | BindingFlags.NonPublic);
            var startPosField = sliceType.GetField("_startPos", BindingFlags.Instance | BindingFlags.NonPublic);

            if (overlayBaseType is null || structDataField is null || arrField is null || startPosField is null)
            {
                return null;
            }

            var tupleCtor = typeof(ValueTuple<byte[]?, int>).GetConstructor([typeof(byte[]), typeof(int)])!;
            var objParam = Expression.Parameter(typeof(object), "overlay");
            var castOverlay = Expression.Convert(objParam, overlayBaseType);
            var structDataVar = Expression.Variable(sliceType, "structData");
            var assignStructData = Expression.Assign(structDataVar, Expression.Field(castOverlay, structDataField));
            var arrExpr = Expression.Field(structDataVar, arrField);
            var startPosExpr = Expression.Field(structDataVar, startPosField);
            var newTuple = Expression.New(tupleCtor, arrExpr, startPosExpr);
            var body = Expression.Block([structDataVar], assignStructData, newTuple);

            return Expression.Lambda<Func<object, (byte[]?, int)>>(body, objParam).Compile();
        }
    }

    /// <summary>
    /// Thin single-mod <see cref="ILinkCache"/> decorator that filters out Mutagen's synthetic
    /// empty <c>QUST</c> overlay for orphaned Fallout 4 <c>QuestChildren</c> (GroupType 10) groups
    /// while passing through all genuine <c>QUST</c> records and orphaned child records verbatim.
    /// </summary>
    private sealed class Fallout4OrphanedQuestSafeLinkCache : ILinkCache
    {
        private readonly ILinkCache _inner;

        public Fallout4OrphanedQuestSafeLinkCache(ILinkCache inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        public IReadOnlyList<IModGetter> ListedOrder => _inner.ListedOrder;
        public IReadOnlyList<IModGetter> PriorityOrder => _inner.PriorityOrder;
        public void Dispose() => _inner.Dispose();

        public bool TryGetLinkCacheForMod(ModKey modKey, [MaybeNullWhen(false)] out ILinkCache cache)
        {
            if (_inner.TryGetLinkCacheForMod(modKey, out var innerModCache))
            {
                cache = ReferenceEquals(innerModCache, _inner)
                    ? this
                    : new Fallout4OrphanedQuestSafeLinkCache(innerModCache);
                return true;
            }

            cache = default;
            return false;
        }

        public bool TryResolve(FormKey formKey, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, ResolveTarget target = ResolveTarget.Winner)
        {
            if (_inner.TryResolve(formKey, out var rec, target)
                && !SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(rec))
            {
                majorRec = rec;
                return true;
            }

            majorRec = default;
            return false;
        }

        public bool TryResolve(string editorId, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec)
        {
            if (_inner.TryResolve(editorId, out var rec)
                && !SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(rec))
            {
                majorRec = rec;
                return true;
            }

            majorRec = default;
            return false;
        }

        public bool TryResolve<TMajor>(FormKey formKey, [MaybeNullWhen(false)] out TMajor majorRec, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordQueryableGetter
        {
            if (_inner.TryResolve<TMajor>(formKey, out var rec, target)
                && !SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(rec as IMajorRecordGetter))
            {
                majorRec = rec;
                return true;
            }

            majorRec = default;
            return false;
        }

        public bool TryResolve<TMajor>(IFormLinkGetter<TMajor> formLink, [MaybeNullWhen(false)] out TMajor majorRec, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordGetter
            => TryResolve<TMajor>(formLink.FormKey, out majorRec, target);

        public bool TryResolve<TMajor>(TMajor record, [MaybeNullWhen(false)] out TMajor majorRec, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordGetter
            => TryResolve<TMajor>(record.FormKey, out majorRec, target);

        public bool TryResolve<TMajor>(string editorId, [MaybeNullWhen(false)] out TMajor majorRec)
            where TMajor : class, IMajorRecordQueryableGetter
        {
            if (_inner.TryResolve<TMajor>(editorId, out var rec)
                && !SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(rec as IMajorRecordGetter))
            {
                majorRec = rec;
                return true;
            }

            majorRec = default;
            return false;
        }

        public bool TryResolve(FormKey formKey, Type type, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, ResolveTarget target = ResolveTarget.Winner)
        {
            if (_inner.TryResolve(formKey, type, out var rec, target)
                && !SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(rec))
            {
                majorRec = rec;
                return true;
            }

            majorRec = default;
            return false;
        }

        public bool TryResolve(IFormLinkIdentifier formLink, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, ResolveTarget target = ResolveTarget.Winner)
            => TryResolve(formLink.FormKey, formLink.Type, out majorRec, target);

        public bool TryResolve(string editorId, Type type, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec)
        {
            if (_inner.TryResolve(editorId, type, out var rec)
                && !SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(rec))
            {
                majorRec = rec;
                return true;
            }

            majorRec = default;
            return false;
        }

        public bool TryResolve(FormKey formKey, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, params Type[] types)
            => TryResolve(formKey, (IEnumerable<Type>)types, out majorRec, out _, ResolveTarget.Winner);

        public bool TryResolve(string editorId, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, params Type[] types)
            => TryResolve(editorId, (IEnumerable<Type>)types, out majorRec, out _);

        public bool TryResolve(FormKey formKey, IEnumerable<Type> types, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, ResolveTarget target = ResolveTarget.Winner)
            => TryResolve(formKey, types, out majorRec, out _, target);

        public bool TryResolve(FormKey formKey, IEnumerable<Type> types, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, [MaybeNullWhen(false)] out Type matchedType, ResolveTarget target = ResolveTarget.Winner)
        {
            ArgumentNullException.ThrowIfNull(types);
            foreach (var type in types)
            {
                if (TryResolve(formKey, type, out majorRec, target))
                {
                    matchedType = type;
                    return true;
                }
            }

            majorRec = default;
            matchedType = default;
            return false;
        }

        public bool TryResolve(string editorId, IEnumerable<Type> types, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec)
            => TryResolve(editorId, types, out majorRec, out _);

        public bool TryResolve(string editorId, IEnumerable<Type> types, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, [MaybeNullWhen(false)] out Type matchedType)
        {
            ArgumentNullException.ThrowIfNull(types);
            foreach (var type in types)
            {
                if (TryResolve(editorId, type, out majorRec))
                {
                    matchedType = type;
                    return true;
                }
            }

            majorRec = default;
            matchedType = default;
            return false;
        }

        public IMajorRecordGetter Resolve(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
            => TryResolve(formKey, out var rec, target) ? rec : throw new MissingRecordException(formKey, typeof(IMajorRecordGetter));

        public IMajorRecordGetter Resolve(string editorId)
            => TryResolve(editorId, out var rec) ? rec : throw new MissingRecordException(editorId, typeof(IMajorRecordGetter));

        public IMajorRecordGetter Resolve(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner)
            => TryResolve(formKey, type, out var rec, target) ? rec : throw new MissingRecordException(formKey, type);

        public IMajorRecordGetter Resolve(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner)
            => TryResolve(formLink, out var rec, target) ? rec : throw new MissingRecordException(formLink);

        public IMajorRecordGetter Resolve(string editorId, Type type)
            => TryResolve(editorId, type, out var rec) ? rec : throw new MissingRecordException(editorId, type);

        public IMajorRecordGetter Resolve(FormKey formKey, params Type[] types)
            => Resolve(formKey, (IEnumerable<Type>)types, ResolveTarget.Winner);

        public IMajorRecordGetter Resolve(string editorId, params Type[] types)
            => Resolve(editorId, (IEnumerable<Type>)types);

        public IMajorRecordGetter Resolve(FormKey formKey, IEnumerable<Type> types, ResolveTarget target = ResolveTarget.Winner)
        {
            var arr = types as Type[] ?? types.ToArray();
            return TryResolve(formKey, arr, out var rec, out _, target) ? rec : throw new MissingRecordException(formKey, arr);
        }

        public IMajorRecordGetter Resolve(string editorId, IEnumerable<Type> types)
        {
            var arr = types as Type[] ?? types.ToArray();
            return TryResolve(editorId, arr, out var rec, out _) ? rec : throw new MissingRecordException(editorId, arr);
        }

        public TMajor Resolve<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordQueryableGetter
            => TryResolve<TMajor>(formKey, out var rec, target) ? rec : throw new MissingRecordException(formKey, typeof(TMajor));

        public TMajor Resolve<TMajor>(IFormLinkGetter<TMajor> formLink, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordGetter
            => TryResolve(formLink, out var rec, target) ? rec : throw new MissingRecordException(formLink.FormKey, typeof(TMajor));

        public TMajor Resolve<TMajor>(TMajor record, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordGetter
            => TryResolve(record, out var rec, target) ? rec : throw new MissingRecordException(record.FormKey, typeof(TMajor));

        public TMajor Resolve<TMajor>(string editorId)
            where TMajor : class, IMajorRecordQueryableGetter
            => TryResolve<TMajor>(editorId, out var rec) ? rec : throw new MissingRecordException(editorId, typeof(TMajor));

        public IEnumerable<TMajor> ResolveAll<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordQueryableGetter
        {
            foreach (var rec in _inner.ResolveAll<TMajor>(formKey, target))
            {
                if (!SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(rec as IMajorRecordGetter))
                {
                    yield return rec;
                }
            }
        }

        public IEnumerable<TMajor> ResolveAll<TMajor>(TMajor record, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordGetter
            => ResolveAll<TMajor>(record.FormKey, target);

        public IEnumerable<IMajorRecordGetter> ResolveAll(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner)
        {
            foreach (var rec in _inner.ResolveAll(formKey, type, target))
            {
                if (!SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(rec))
                {
                    yield return rec;
                }
            }
        }

        public IEnumerable<IMajorRecordGetter> ResolveAll(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner)
            => ResolveAll(formLink.FormKey, formLink.Type, target);

        public IEnumerable<IMajorRecordGetter> ResolveAll(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        {
            foreach (var rec in _inner.ResolveAll(formKey, target))
            {
                if (!SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(rec))
                {
                    yield return rec;
                }
            }
        }

        public bool TryResolveSimpleContext(FormKey formKey, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec, ResolveTarget target = ResolveTarget.Winner)
        {
            if (_inner.TryResolveSimpleContext(formKey, out var ctx, target)
                && !SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(ctx.Record))
            {
                majorRec = ctx;
                return true;
            }

            majorRec = default;
            return false;
        }

        public bool TryResolveSimpleContext(string editorId, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec)
        {
            if (_inner.TryResolveSimpleContext(editorId, out var ctx)
                && !SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(ctx.Record))
            {
                majorRec = ctx;
                return true;
            }

            majorRec = default;
            return false;
        }

        public bool TryResolveSimpleContext<TMajor>(FormKey formKey, [MaybeNullWhen(false)] out IModContext<TMajor> majorRec, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordQueryableGetter
        {
            if (_inner.TryResolveSimpleContext<TMajor>(formKey, out var ctx, target)
                && !SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(ctx.Record as IMajorRecordGetter))
            {
                majorRec = ctx;
                return true;
            }

            majorRec = default;
            return false;
        }

        public bool TryResolveSimpleContext<TMajor>(IFormLinkGetter<TMajor> formLink, [MaybeNullWhen(false)] out IModContext<TMajor> majorRec, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordGetter
            => TryResolveSimpleContext<TMajor>(formLink.FormKey, out majorRec, target);

        public bool TryResolveSimpleContext<TMajor>(string editorId, [MaybeNullWhen(false)] out IModContext<TMajor> majorRec)
            where TMajor : class, IMajorRecordQueryableGetter
        {
            if (_inner.TryResolveSimpleContext<TMajor>(editorId, out var ctx)
                && !SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(ctx.Record as IMajorRecordGetter))
            {
                majorRec = ctx;
                return true;
            }

            majorRec = default;
            return false;
        }

        public bool TryResolveSimpleContext(FormKey formKey, Type type, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec, ResolveTarget target = ResolveTarget.Winner)
        {
            if (_inner.TryResolveSimpleContext(formKey, type, out var ctx, target)
                && !SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(ctx.Record))
            {
                majorRec = ctx;
                return true;
            }

            majorRec = default;
            return false;
        }

        public bool TryResolveSimpleContext(IFormLinkIdentifier formLink, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec, ResolveTarget target = ResolveTarget.Winner)
            => TryResolveSimpleContext(formLink.FormKey, formLink.Type, out majorRec, target);

        public bool TryResolveSimpleContext(string editorId, Type type, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec)
        {
            if (_inner.TryResolveSimpleContext(editorId, type, out var ctx)
                && !SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(ctx.Record))
            {
                majorRec = ctx;
                return true;
            }

            majorRec = default;
            return false;
        }

        public IModContext<IMajorRecordGetter> ResolveSimpleContext(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
            => TryResolveSimpleContext(formKey, out var ctx, target) ? ctx : throw new MissingRecordException(formKey, typeof(IMajorRecordGetter));

        public IModContext<IMajorRecordGetter> ResolveSimpleContext(string editorId)
            => TryResolveSimpleContext(editorId, out var ctx) ? ctx : throw new MissingRecordException(editorId, typeof(IMajorRecordGetter));

        public IModContext<IMajorRecordGetter> ResolveSimpleContext(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner)
            => TryResolveSimpleContext(formKey, type, out var ctx, target) ? ctx : throw new MissingRecordException(formKey, type);

        public IModContext<IMajorRecordGetter> ResolveSimpleContext(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner)
            => TryResolveSimpleContext(formLink, out var ctx, target) ? ctx : throw new MissingRecordException(formLink);

        public IModContext<TMajor> ResolveSimpleContext<TMajor>(TMajor record, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordGetter
            => ResolveSimpleContext<TMajor>(record.FormKey, target);

        public IModContext<IMajorRecordGetter> ResolveSimpleContext(string editorId, Type type)
            => TryResolveSimpleContext(editorId, type, out var ctx) ? ctx : throw new MissingRecordException(editorId, type);

        public IModContext<TMajor> ResolveSimpleContext<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordQueryableGetter
            => TryResolveSimpleContext<TMajor>(formKey, out var ctx, target) ? ctx : throw new MissingRecordException(formKey, typeof(TMajor));

        public IModContext<TMajor> ResolveSimpleContext<TMajor>(IFormLinkGetter<TMajor> formLink, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordGetter
            => TryResolveSimpleContext(formLink, out var ctx, target) ? ctx : throw new MissingRecordException(formLink.FormKey, typeof(TMajor));

        public IModContext<TMajor> ResolveSimpleContext<TMajor>(string editorId)
            where TMajor : class, IMajorRecordQueryableGetter
            => TryResolveSimpleContext<TMajor>(editorId, out var ctx) ? ctx : throw new MissingRecordException(editorId, typeof(TMajor));

        public IEnumerable<IModContext<TMajor>> ResolveAllSimpleContexts<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordQueryableGetter
        {
            foreach (var ctx in _inner.ResolveAllSimpleContexts<TMajor>(formKey, target))
            {
                if (!SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(ctx.Record as IMajorRecordGetter))
                {
                    yield return ctx;
                }
            }
        }

        public IEnumerable<IModContext<IMajorRecordGetter>> ResolveAllSimpleContexts(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner)
        {
            foreach (var ctx in _inner.ResolveAllSimpleContexts(formKey, type, target))
            {
                if (!SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(ctx.Record))
                {
                    yield return ctx;
                }
            }
        }

        public IEnumerable<IModContext<IMajorRecordGetter>> ResolveAllSimpleContexts(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner)
            => ResolveAllSimpleContexts(formLink.FormKey, formLink.Type, target);

        public IEnumerable<IModContext<TMajor>> ResolveAllSimpleContexts<TMajor>(TMajor record, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordGetter
            => ResolveAllSimpleContexts<TMajor>(record.FormKey, target);

        public IEnumerable<IModContext<IMajorRecordGetter>> ResolveAllSimpleContexts(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
        {
            foreach (var ctx in _inner.ResolveAllSimpleContexts(formKey, target))
            {
                if (!SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(ctx.Record))
                {
                    yield return ctx;
                }
            }
        }

        public void Warmup(Type type) => _inner.Warmup(type);
        public void Warmup<TMajor>() => _inner.Warmup<TMajor>();
        public void Warmup(params Type[] types) => _inner.Warmup(types);
        public void Warmup(IEnumerable<Type> types) => _inner.Warmup(types);

        public bool TryResolveIdentifier(FormKey formKey, [MaybeNullWhen(false)] out string? editorId, ResolveTarget target = ResolveTarget.Winner)
        {
            if (TryResolve(formKey, out var rec, target))
            {
                editorId = rec.EditorID;
                return true;
            }

            editorId = default;
            return false;
        }

        public string? ResolveIdentifier(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
            => TryResolveIdentifier(formKey, out var edid, target) ? edid : throw new MissingRecordException(formKey, typeof(IMajorRecordGetter));

        public bool TryResolveIdentifier(string editorId, [MaybeNullWhen(false)] out FormKey formKey)
        {
            if (TryResolve(editorId, out var rec))
            {
                formKey = rec.FormKey;
                return true;
            }

            formKey = default;
            return false;
        }

        public FormKey ResolveIdentifier(string editorId)
            => TryResolveIdentifier(editorId, out var fk) ? fk : throw new MissingRecordException(editorId, typeof(IMajorRecordGetter));

        public bool TryResolveIdentifier(FormKey formKey, Type type, [MaybeNullWhen(false)] out string? editorId, ResolveTarget target = ResolveTarget.Winner)
        {
            if (!SyntheticOrphanedQuestGuard.CouldMatchQuestType(type))
            {
                return _inner.TryResolveIdentifier(formKey, type, out editorId, target);
            }

            if (TryResolve(formKey, type, out var rec, target))
            {
                editorId = rec.EditorID;
                return true;
            }

            editorId = default;
            return false;
        }

        public string? ResolveIdentifier(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner)
            => TryResolveIdentifier(formKey, type, out var edid, target) ? edid : throw new MissingRecordException(formKey, type);

        public bool TryResolveIdentifier(IFormLinkIdentifier formLink, out string? editorId, ResolveTarget target = ResolveTarget.Winner)
            => TryResolveIdentifier(formLink.FormKey, formLink.Type, out editorId, target);

        public string? ResolveIdentifier(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner)
            => TryResolveIdentifier(formLink, out var edid, target) ? edid : throw new MissingRecordException(formLink);

        public bool TryResolveIdentifier(string editorId, Type type, [MaybeNullWhen(false)] out FormKey formKey)
        {
            if (!SyntheticOrphanedQuestGuard.CouldMatchQuestType(type))
            {
                return _inner.TryResolveIdentifier(editorId, type, out formKey);
            }

            if (TryResolve(editorId, type, out var rec))
            {
                formKey = rec.FormKey;
                return true;
            }

            formKey = default;
            return false;
        }

        public FormKey ResolveIdentifier(string editorId, Type type)
            => TryResolveIdentifier(editorId, type, out var fk) ? fk : throw new MissingRecordException(editorId, type);

        public bool TryResolveIdentifier<TMajor>(FormKey formKey, [MaybeNullWhen(false)] out string? editorId, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordQueryableGetter
        {
            if (!SyntheticOrphanedQuestGuard.CouldMatchQuestType(typeof(TMajor)))
            {
                return _inner.TryResolveIdentifier<TMajor>(formKey, out editorId, target);
            }

            if (TryResolve<TMajor>(formKey, out var rec, target) && rec is IMajorRecordGetter major)
            {
                editorId = major.EditorID;
                return true;
            }

            editorId = default;
            return false;
        }

        public string? ResolveIdentifier<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordQueryableGetter
            => TryResolveIdentifier<TMajor>(formKey, out var edid, target) ? edid : throw new MissingRecordException(formKey, typeof(TMajor));

        public bool TryResolveIdentifier<TMajor>(string editorId, [MaybeNullWhen(false)] out FormKey formKey)
            where TMajor : class, IMajorRecordQueryableGetter
        {
            if (!SyntheticOrphanedQuestGuard.CouldMatchQuestType(typeof(TMajor)))
            {
                return _inner.TryResolveIdentifier<TMajor>(editorId, out formKey);
            }

            if (TryResolve<TMajor>(editorId, out var rec) && rec is IMajorRecordGetter major)
            {
                formKey = major.FormKey;
                return true;
            }

            formKey = default;
            return false;
        }

        public FormKey ResolveIdentifier<TMajor>(string editorId)
            where TMajor : class, IMajorRecordQueryableGetter
            => TryResolveIdentifier<TMajor>(editorId, out var fk) ? fk : throw new MissingRecordException(editorId, typeof(TMajor));

        public bool TryResolveIdentifier(FormKey formKey, [MaybeNullWhen(false)] out string? editorId, params Type[] types)
            => TryResolveIdentifier(formKey, (IEnumerable<Type>)types, out editorId, out _, ResolveTarget.Winner);

        public string? ResolveIdentifier(FormKey formKey, params Type[] types)
            => ResolveIdentifier(formKey, (IEnumerable<Type>)types, ResolveTarget.Winner);

        public bool TryResolveIdentifier(string editorId, [MaybeNullWhen(false)] out FormKey formKey, params Type[] types)
            => TryResolveIdentifier(editorId, (IEnumerable<Type>)types, out formKey, out _);

        public FormKey ResolveIdentifier(string editorId, params Type[] types)
            => ResolveIdentifier(editorId, (IEnumerable<Type>)types);

        public bool TryResolveIdentifier(FormKey formKey, IEnumerable<Type> types, [MaybeNullWhen(false)] out string? editorId, ResolveTarget target = ResolveTarget.Winner)
            => TryResolveIdentifier(formKey, types, out editorId, out _, target);

        public bool TryResolveIdentifier(FormKey formKey, IEnumerable<Type> types, [MaybeNullWhen(false)] out string? editorId, [MaybeNullWhen(false)] out Type matchedType, ResolveTarget target = ResolveTarget.Winner)
        {
            ArgumentNullException.ThrowIfNull(types);
            foreach (var type in types)
            {
                if (TryResolveIdentifier(formKey, type, out editorId, target))
                {
                    matchedType = type;
                    return true;
                }
            }

            editorId = default;
            matchedType = default;
            return false;
        }

        public string? ResolveIdentifier(FormKey formKey, IEnumerable<Type> types, ResolveTarget target = ResolveTarget.Winner)
        {
            var arr = types as Type[] ?? types.ToArray();
            return TryResolveIdentifier(formKey, arr, out var edid, out _, target) ? edid : throw new MissingRecordException(formKey, arr);
        }

        public bool TryResolveIdentifier(string editorId, IEnumerable<Type> types, [MaybeNullWhen(false)] out FormKey formKey)
            => TryResolveIdentifier(editorId, types, out formKey, out _);

        public bool TryResolveIdentifier(string editorId, IEnumerable<Type> types, [MaybeNullWhen(false)] out FormKey formKey, [MaybeNullWhen(false)] out Type matchedType)
        {
            ArgumentNullException.ThrowIfNull(types);
            foreach (var type in types)
            {
                if (TryResolveIdentifier(editorId, type, out formKey))
                {
                    matchedType = type;
                    return true;
                }
            }

            formKey = default;
            matchedType = default;
            return false;
        }

        public FormKey ResolveIdentifier(string editorId, IEnumerable<Type> types)
        {
            var arr = types as Type[] ?? types.ToArray();
            return TryResolveIdentifier(editorId, arr, out var fk, out _) ? fk : throw new MissingRecordException(editorId, arr);
        }

        public IEnumerable<IMajorRecordIdentifierGetter> AllIdentifiers(Type type, CancellationToken? cancel = null)
        {
            var filter = SyntheticOrphanedQuestGuard.CouldMatchQuestType(type);
            foreach (var id in _inner.AllIdentifiers(type, cancel))
            {
                if (!filter || TryResolve(id.FormKey, type, out _))
                {
                    yield return id;
                }
            }
        }

        public IEnumerable<IMajorRecordIdentifierGetter> AllIdentifiers<TMajor>(CancellationToken? cancel = null)
            where TMajor : class, IMajorRecordQueryableGetter
        {
            var filter = SyntheticOrphanedQuestGuard.CouldMatchQuestType(typeof(TMajor));
            foreach (var id in _inner.AllIdentifiers<TMajor>(cancel))
            {
                if (!filter || TryResolve<TMajor>(id.FormKey, out _))
                {
                    yield return id;
                }
            }
        }

        public IEnumerable<IMajorRecordIdentifierGetter> AllIdentifiers(IEnumerable<Type> types, CancellationToken? cancel = null)
        {
            ArgumentNullException.ThrowIfNull(types);
            var typeArr = types as Type[] ?? types.ToArray();
            var filter = typeArr.Any(SyntheticOrphanedQuestGuard.CouldMatchQuestType);
            foreach (var id in _inner.AllIdentifiers(typeArr, cancel))
            {
                if (!filter || TryResolve(id.FormKey, typeArr, out _))
                {
                    yield return id;
                }
            }
        }

        public IEnumerable<IMajorRecordIdentifierGetter> AllIdentifiers(params Type[] types)
            => AllIdentifiers((IEnumerable<Type>)types, cancel: null);

        public IEnumerable<TMajor> WinningOverrides<TMajor>(bool includeDeletedRecords = false)
            where TMajor : class, IMajorRecordQueryableGetter
        {
            foreach (var rec in _inner.WinningOverrides<TMajor>(includeDeletedRecords))
            {
                if (!SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(rec as IMajorRecordGetter))
                {
                    yield return rec;
                }
            }
        }

        public IEnumerable<IMajorRecordGetter> WinningOverrides(Type type, bool includeDeletedRecords = false)
        {
            foreach (var rec in _inner.WinningOverrides(type, includeDeletedRecords))
            {
                if (!SyntheticOrphanedQuestGuard.IsSyntheticOrphanedQuest(rec))
                {
                    yield return rec;
                }
            }
        }
    }
}
