using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using AutoQACNative.Core.Adapters.SemanticComparison;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Binary.Translations;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Plugins.Records.Mapping;
using Noggog;

namespace AutoQACNative.Core.Adapters.Udr;

/// <summary>
/// Shared Mutagen record-type metadata, per-GRUP enumeration, and single-record binary slice
/// materialization helpers for Skyrim SE/AE and Fallout 4 cleaning adapters.
/// </summary>
public static class GameRecordMetadataHelper
{
    private static readonly ConcurrentDictionary<GameCategory, IReadOnlyDictionary<string, Mutagen.Bethesda.Plugins.Records.Mapping.RecordTypes>> RegistrationsByCategory = new();
    private static readonly ConcurrentDictionary<Type, Func<MutagenFrame, IMajorRecordGetter>?> BinaryFactories = new();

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
        GameCategory category,
        IModGetter modOverlay,
        IMajorRecordGetterEnumerable? cellsListGroup,
        string topLevelSignature)
    {
        ArgumentNullException.ThrowIfNull(modOverlay);
        ArgumentException.ThrowIfNullOrWhiteSpace(topLevelSignature);

        if (topLevelSignature.Equals("CELL", StringComparison.Ordinal))
        {
            if (cellsListGroup is not null)
            {
                return cellsListGroup.EnumerateMajorRecords();
            }

            var cellsProperty = modOverlay.GetType().GetProperty("Cells", BindingFlags.Public | BindingFlags.Instance);
            if (cellsProperty?.GetValue(modOverlay) is IMajorRecordGetterEnumerable fallbackCells)
            {
                return fallbackCells.EnumerateMajorRecords();
            }

            return Array.Empty<IMajorRecordGetter>();
        }

        if (TryGetMajorRecordGetterType(category, topLevelSignature, out var getterType))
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
        bool throwOnUnknown = false)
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
            foreach (var recordType in GetDirectOrOwnRecordTypes(reg.ClassType))
            {
                if (!map.TryGetValue(recordType.Type, out var existing))
                {
                    map[recordType.Type] = reg;
                }
                else if (reg.ClassType.IsAssignableFrom(existing.ClassType) && reg.ClassType != existing.ClassType)
                {
                    // Prefer polymorphic base types (e.g. GameSetting for GMST, ADamageType for DMGT)
                    // over concrete leaf subclasses so LinkCache lookup and CreateFromBinary dispatch work for all variants.
                    map[recordType.Type] = reg;
                }
            }
        }

        return map;
    }

    private static IEnumerable<RecordType> GetDirectOrOwnRecordTypes(Type classType)
    {
        var direct = classType.GetCustomAttributes<AssociatedRecordTypesAttribute>(inherit: false);
        var found = false;
        foreach (var attr in direct)
        {
            foreach (var rt in attr.Types)
            {
                found = true;
                yield return rt;
            }
        }

        if (!found)
        {
            var grupField = classType.GetField(
                "GrupRecordType",
                BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
            if (grupField?.GetValue(null) is RecordType rt)
            {
                yield return rt;
            }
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
