using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Binary.Translations;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Plugins.Records.Mapping;
using Noggog;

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
/// Target-Plugin and Master validation context supplied to single-record UDR repair &amp; serialization.
/// </summary>
public sealed record UdrRepairContext(
    ModKey TargetModKey,
    IReadOnlySeparatedMasterPackage TargetMasterReferences,
    bool IsTargetLocalized,
    bool IsDeletedRecordPersistent,
    RawRecordValidationSlice? WinningMasterValidationSlice = null,
    float? TargetModHeaderVersion = null,
    ushort? TargetFormVersion = null,
    int PassNumber = 1);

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

    UdrRepairOutcome TryRepairUdr(
        IMajorRecordGetter deletedRecord,
        IMajorRecordGetter? winningMasterRecord,
        ILinkCache scopedLinkCache,
        UdrRepairContext context,
        out ReadOnlyMemory<byte> serializedRecordBytes)
    {
        ArgumentNullException.ThrowIfNull(deletedRecord);
        ArgumentNullException.ThrowIfNull(scopedLinkCache);
        ArgumentNullException.ThrowIfNull(context);

        if (winningMasterRecord is null)
        {
            serializedRecordBytes = ReadOnlyMemory<byte>.Empty;
            var identity = deletedRecord.FormKey.ToRecordIdentity(
                deletedRecord.Registration.Name,
                deletedRecord.EditorID);
            return new UdrRepairOutcome(
                UdrRepairStatus.SkippedWithWarning,
                new CleaningWarning(
                    CleaningWarningCategory.UnundeletableUdr,
                    $"Deleted reference {identity.DisplayLabel} has no non-deleted, non-partial Master override and cannot be undeleted.",
                    identity,
                    context.PassNumber));
        }

        return TryRepairUdr(deletedRecord, winningMasterRecord, scopedLinkCache, out serializedRecordBytes);
    }

    SemanticItmEvaluationResult EvaluateSemanticItm(
        SemanticChainEntry target,
        IReadOnlyList<SemanticChainEntry> masterOverrideChain,
        ILinkCache scopedLinkCache,
        bool? isInjectedOverride = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(masterOverrideChain);
        ArgumentNullException.ThrowIfNull(scopedLinkCache);

        if (masterOverrideChain.Count == 0)
        {
            return new SemanticItmEvaluationResult(
                IsItm: false,
                ConflictAll: SemanticConflictAll.OnlyOne,
                ConflictThis: SemanticConflictThis.OnlyOne,
                Reason: SemanticItmDecisionReason.SingleRecordOnly);
        }

        if (isInjectedOverride == true)
        {
            return new SemanticItmEvaluationResult(
                IsItm: false,
                ConflictAll: SemanticConflictAll.ConflictCritical,
                ConflictThis: SemanticConflictThis.ConflictWins,
                Reason: SemanticItmDecisionReason.InjectedRecord);
        }

        var masterRecords = new IMajorRecordGetter[masterOverrideChain.Count];
        for (var i = 0; i < masterOverrideChain.Count; i++)
        {
            masterRecords[i] = masterOverrideChain[i].Record;
        }

        var isItm = IsSemanticItm(target.Record, masterRecords, scopedLinkCache);
        return isItm
            ? new SemanticItmEvaluationResult(
                IsItm: true,
                ConflictAll: SemanticConflictAll.NoConflict,
                ConflictThis: SemanticConflictThis.IdenticalToMaster,
                Reason: SemanticItmDecisionReason.IdenticalToOriginatingMaster)
            : new SemanticItmEvaluationResult(
                IsItm: false,
                ConflictAll: SemanticConflictAll.Override,
                ConflictThis: SemanticConflictThis.Override,
                Reason: SemanticItmDecisionReason.ConflictPreserved);
    }

    bool TryReportDeletedNavmesh(
        RecordIdentity record,
        bool isDeleted,
        int passNumber,
        [NotNullWhen(true)] out CleaningFinding? finding,
        [NotNullWhen(true)] out CleaningWarning? warning)
    {
        ArgumentNullException.ThrowIfNull(record);

        if (isDeleted && record.Signature.Equals("NAVM", StringComparison.Ordinal))
        {
            finding = new CleaningFinding(
                CleaningFindingCategory.DeletedNavmesh,
                passNumber,
                record,
                CleaningFindingAction.Reported,
                "Deleted navigation mesh reported without modification.");
            warning = new CleaningWarning(
                CleaningWarningCategory.DeletedNavmesh,
                $"Deleted navigation mesh {record.DisplayLabel} requires manual repair and was not modified.",
                record,
                passNumber);
            return true;
        }

        finding = null;
        warning = null;
        return false;
    }

    bool IsUdrEligibleSignature(string signature)
        => GameCleaningAdapterDefaults.IsUdrEligibleSignature(signature);

    bool UsesEditorIdChaining(string signature)
        => GameCleaningAdapterDefaults.UsesEditorIdChaining(Game, signature);

    bool TryGetMajorRecordGetterType(
        string signature,
        [NotNullWhen(true)] out Type? getterType)
        => GameCleaningAdapterDefaults.TryGetMajorRecordGetterType(
            DefaultGameRelease.ToCategory(),
            signature,
            out getterType);

    IEnumerable<IMajorRecordGetter> EnumerateTopLevelGroupRecords(
        IModGetter modOverlay,
        string topLevelSignature)
        => GameCleaningAdapterDefaults.EnumerateTopLevelGroupRecords(
            this,
            modOverlay,
            topLevelSignature);

    bool TryMaterializeRecordFromSlice(
        string signature,
        RawRecordValidationSlice slice,
        [NotNullWhen(true)] out IMajorRecordGetter? record,
        bool throwOnUnknown = false)
        => GameCleaningAdapterDefaults.TryMaterializeRecordFromSlice(
            DefaultGameRelease.ToCategory(),
            signature,
            slice,
            out record,
            throwOnUnknown);
}

internal static class GameCleaningAdapterDefaults
{
    private static readonly HashSet<string> UdrPlacedReferenceSignatures = new(StringComparer.Ordinal)
    {
        "REFR",
        "ACHR",
        "ACRE",
        "PGRE",
        "PMIS",
        "PARW",
        "PBAR",
        "PBEA",
        "PCON",
        "PFLA",
        "PHZD"
    };

    private static readonly ConcurrentDictionary<GameCategory, IReadOnlyDictionary<string, Mutagen.Bethesda.Plugins.Records.Mapping.RecordTypes>> RegistrationsByCategory = new();
    private static readonly ConcurrentDictionary<Type, Func<MutagenFrame, IMajorRecordGetter>?> BinaryFactories = new();

    public static bool IsUdrEligibleSignature(string signature)
        => !string.IsNullOrEmpty(signature) && UdrPlacedReferenceSignatures.Contains(signature);

    public static bool UsesEditorIdChaining(TargetGame game, string signature)
    {
        if (string.IsNullOrEmpty(signature))
        {
            return false;
        }

        if (signature.Equals("GMST", StringComparison.Ordinal))
        {
            return true;
        }

        return game == TargetGame.Fallout4 && signature.Equals("DFOB", StringComparison.Ordinal);
    }

    public static bool TryGetMajorRecordGetterType(
        GameCategory category,
        string signature,
        [NotNullWhen(true)] out Type? getterType)
    {
        if (TryGetRegistration(category, signature, out var registration))
        {
            getterType = registration.GetterType;
            return true;
        }

        getterType = null;
        return false;
    }

    public static IEnumerable<IMajorRecordGetter> EnumerateTopLevelGroupRecords(
        IGameCleaningAdapter adapter,
        IModGetter modOverlay,
        string topLevelSignature)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        ArgumentNullException.ThrowIfNull(modOverlay);
        ArgumentException.ThrowIfNullOrWhiteSpace(topLevelSignature);

        if (topLevelSignature.Equals("CELL", StringComparison.Ordinal))
        {
            var cellsProperty = modOverlay.GetType().GetProperty("Cells", BindingFlags.Public | BindingFlags.Instance);
            if (cellsProperty?.GetValue(modOverlay) is IMajorRecordGetterEnumerable cellsEnumerable)
            {
                return cellsEnumerable.EnumerateMajorRecords();
            }
        }

        if (adapter.TryGetMajorRecordGetterType(topLevelSignature, out var getterType))
        {
            var topGroup = modOverlay.TryGetTopLevelGroup(getterType);
            if (topGroup is IMajorRecordGetterEnumerable enumerable)
            {
                return enumerable.EnumerateMajorRecords();
            }

            if (topGroup is not null)
            {
                return topGroup.Records;
            }
        }

        return Array.Empty<IMajorRecordGetter>();
    }

    public static bool TryMaterializeRecordFromSlice(
        GameCategory category,
        string signature,
        RawRecordValidationSlice slice,
        [NotNullWhen(true)] out IMajorRecordGetter? record,
        bool throwOnUnknown)
    {
        ArgumentNullException.ThrowIfNull(slice);

        if (!TryGetRegistration(category, signature, out var registration))
        {
            record = null;
            return false;
        }

        var factory = BinaryFactories.GetOrAdd(registration.ClassType, CompileCreateFromBinaryFactory);
        if (factory is null)
        {
            record = null;
            return false;
        }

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
        record = factory(frame);
        return record is not null;
    }

    private static bool TryGetRegistration(
        GameCategory category,
        string signature,
        [NotNullWhen(true)] out Mutagen.Bethesda.Plugins.Records.Mapping.RecordTypes? registration)
    {
        if (string.IsNullOrWhiteSpace(signature))
        {
            registration = null;
            return false;
        }

        var map = RegistrationsByCategory.GetOrAdd(category, BuildRegistrationMap);
        return map.TryGetValue(signature, out registration);
    }

    private static IReadOnlyDictionary<string, Mutagen.Bethesda.Plugins.Records.Mapping.RecordTypes> BuildRegistrationMap(GameCategory category)
    {
        Mutagen.Bethesda.Plugins.Warmup.Init();

        var map = new Dictionary<string, Mutagen.Bethesda.Plugins.Records.Mapping.RecordTypes>(StringComparer.Ordinal);
        foreach (var reg in MajorRecordTypeEnumerator.GetMajorRecordTypesFor(category))
        {
            var foundAny = false;
            var attrs = reg.ClassType.GetCustomAttributes<AssociatedRecordTypesAttribute>(inherit: false);
            foreach (var attr in attrs)
            {
                foreach (var recordType in attr.Types)
                {
                    foundAny = true;
                    AddRegistration(map, recordType.Type, reg);
                }
            }

            if (!foundAny)
            {
                var grupField = reg.ClassType.GetField("GrupRecordType", BindingFlags.Public | BindingFlags.Static);
                if (grupField?.GetValue(null) is RecordType grupRecordType)
                {
                    AddRegistration(map, grupRecordType.Type, reg);
                }
            }
        }

        return map;
    }

    private static void AddRegistration(
        Dictionary<string, Mutagen.Bethesda.Plugins.Records.Mapping.RecordTypes> map,
        string signature,
        Mutagen.Bethesda.Plugins.Records.Mapping.RecordTypes reg)
    {
        if (!map.TryGetValue(signature, out var existing)
            || reg.ClassType.IsAssignableFrom(existing.ClassType)
            || (reg.ClassType.IsAbstract && !existing.ClassType.IsAbstract))
        {
            map[signature] = reg;
        }
    }

    private static Func<MutagenFrame, IMajorRecordGetter>? CompileCreateFromBinaryFactory(Type classType)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy;
        var methods = classType.GetMethods(flags);

        MethodInfo? twoParamMethod = null;
        MethodInfo? oneParamMethod = null;

        for (var i = 0; i < methods.Length; i++)
        {
            var m = methods[i];
            if (!m.Name.Equals("CreateFromBinary", StringComparison.Ordinal)
                || m.IsGenericMethod
                || !typeof(IMajorRecordGetter).IsAssignableFrom(m.ReturnType))
            {
                continue;
            }

            var parameters = m.GetParameters();
            if (parameters.Length == 2
                && parameters[0].ParameterType == typeof(MutagenFrame)
                && parameters[1].ParameterType == typeof(TypedParseParams))
            {
                if (twoParamMethod is null || m.DeclaringType == classType)
                {
                    twoParamMethod = m;
                }
            }
            else if (parameters.Length == 1 && parameters[0].ParameterType == typeof(MutagenFrame))
            {
                if (oneParamMethod is null || m.DeclaringType == classType)
                {
                    oneParamMethod = m;
                }
            }
        }

        var frameParam = Expression.Parameter(typeof(MutagenFrame), "frame");
        if (twoParamMethod is not null)
        {
            var call = Expression.Call(twoParamMethod, frameParam, Expression.Default(typeof(TypedParseParams)));
            var cast = Expression.Convert(call, typeof(IMajorRecordGetter));
            return Expression.Lambda<Func<MutagenFrame, IMajorRecordGetter>>(cast, frameParam).Compile();
        }

        if (oneParamMethod is not null)
        {
            var call = Expression.Call(oneParamMethod, frameParam);
            var cast = Expression.Convert(call, typeof(IMajorRecordGetter));
            return Expression.Lambda<Func<MutagenFrame, IMajorRecordGetter>>(cast, frameParam).Compile();
        }

        return null;
    }
}
