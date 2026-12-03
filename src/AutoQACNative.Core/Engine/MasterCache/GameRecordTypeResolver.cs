using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Loqui;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Plugins.Records.Mapping;

namespace AutoQACNative.Core.Adapters.MasterCache;

/// <summary>
/// Caches Mutagen per-GameCategory RecordType-to-GetterType and Type-to-TopLevelGrupType mappings
/// without requiring AutoQACNative.Core to take compile-time references to game-specific assemblies.
/// </summary>
public static class GameRecordTypeResolver
{
    public static readonly RecordType FactionRecordType = new("FACT");
    private static readonly RecordType CellRecordType = new("CELL");
    private static readonly RecordType WrldRecordType = new("WRLD");
    private static readonly RecordType DialRecordType = new("DIAL");
    private static readonly RecordType QustRecordType = new("QUST");
    private static readonly RecordType InfoRecordType = new("INFO");

    private static readonly RecordType[] CellAndWrldGrups = [CellRecordType, WrldRecordType];
    private static readonly RecordType[] DialGrups = [DialRecordType];
    private static readonly RecordType[] QustGrups = [QustRecordType];

    private static readonly HashSet<RecordType> CellOrWorldNestedSignatures =
    [
        new("NAVM"),
        new("LAND"),
        new("REFR"),
        new("ACHR"),
        new("ACRE"),
        new("PGRE"),
        new("PMIS"),
        new("PARW"),
        new("PBAR"),
        new("PBEA"),
        new("PCON"),
        new("PFLA"),
        new("PHZD")
    ];

    private static readonly ConcurrentDictionary<GameCategory, CategoryRecordTypeIndex> CategoryIndices = new();
    private static readonly ConcurrentDictionary<(GameCategory Category, Type QueryType), IReadOnlyList<RecordType>> TopLevelGrupCache = new();

    public static bool TryGetFactionGetterType(
        GameCategory category,
        [MaybeNullWhen(false)] out Type factionGetterType)
        => TryGetGetterTypeForRecordType(category, FactionRecordType, out factionGetterType);

    public static bool TryGetGetterTypeForRecordType(
        GameCategory category,
        RecordType recordType,
        [MaybeNullWhen(false)] out Type getterType)
    {
        var index = GetOrBuildCategoryIndex(category);
        return index.RecordTypeToGetter.TryGetValue(recordType, out getterType);
    }

    public static IReadOnlyList<RecordType> GetTopLevelGrupsForType(GameCategory category, Type queryType)
    {
        ArgumentNullException.ThrowIfNull(queryType);
        return TopLevelGrupCache.GetOrAdd((category, queryType), static key => ComputeTopLevelGrupsForType(key.Category, key.QueryType));
    }

    private static IReadOnlyList<RecordType> ComputeTopLevelGrupsForType(GameCategory category, Type queryType)
    {
        var index = GetOrBuildCategoryIndex(category);

        if (queryType == typeof(IMajorRecord) || queryType == typeof(IMajorRecordGetter))
        {
            return index.AllTopLevelRecordTypes;
        }

        if (LoquiRegistration.TryGetRegister(queryType, out var registration))
        {
            return ResolveTopLevelGrupsForRegistration(index, registration);
        }

        if (MetaInterfaceMapping.Instance.TryGetRegistrationsForInterface(category, queryType, out var mappingResult))
        {
            var grups = new HashSet<RecordType>();
            foreach (var reg in mappingResult.Registrations)
            {
                if (!typeof(IMajorRecordGetter).IsAssignableFrom(reg.GetterType))
                {
                    continue;
                }

                foreach (var grup in ResolveTopLevelGrupsForRegistration(index, reg))
                {
                    grups.Add(grup);
                }
            }

            return grups.Count == 0 ? Array.Empty<RecordType>() : grups.ToArray();
        }

        // Direct fallback via AssociatedRecordTypesAttribute on custom/mock interfaces.
        var attrs = CollectAssociatedRecordTypes(queryType);
        if (attrs.Count > 0)
        {
            var grups = new HashSet<RecordType>();
            foreach (var rt in attrs)
            {
                foreach (var grup in MapSignatureToTopLevelGrups(index, rt))
                {
                    grups.Add(grup);
                }
            }

            return grups.ToArray();
        }

        return Array.Empty<RecordType>();
    }

    private static IReadOnlyList<RecordType> ResolveTopLevelGrupsForRegistration(
        CategoryRecordTypeIndex index,
        ILoquiRegistration registration)
    {
        var recordTypes = CollectRecordTypesForRegistration(registration.ClassType, registration.GetterType);
        if (recordTypes.Count == 0)
        {
            return Array.Empty<RecordType>();
        }

        if (recordTypes.Count == 1)
        {
            return MapSignatureToTopLevelGrups(index, recordTypes[0]);
        }

        var result = new HashSet<RecordType>();
        for (var i = 0; i < recordTypes.Count; i++)
        {
            foreach (var grup in MapSignatureToTopLevelGrups(index, recordTypes[i]))
            {
                result.Add(grup);
            }
        }

        return result.Count == 0 ? Array.Empty<RecordType>() : result.ToArray();
    }

    private static IReadOnlyList<RecordType> MapSignatureToTopLevelGrups(
        CategoryRecordTypeIndex index,
        RecordType signature)
    {
        if (index.TopLevelRecordTypeSet.Contains(signature))
        {
            return [signature];
        }

        if (CellOrWorldNestedSignatures.Contains(signature))
        {
            return CellAndWrldGrups;
        }

        if (signature == InfoRecordType)
        {
            return DialGrups;
        }

        if (signature == new RecordType("SCEN"))
        {
            return QustGrups;
        }

        return [signature];
    }

    private static CategoryRecordTypeIndex GetOrBuildCategoryIndex(GameCategory category)
        => CategoryIndices.GetOrAdd(category, BuildCategoryIndex);

    private static CategoryRecordTypeIndex BuildCategoryIndex(GameCategory category)
    {
        Mutagen.Bethesda.Plugins.Warmup.Init();

        var topLevelSet = new HashSet<RecordType>();
        foreach (var rt in MajorRecordTypeEnumerator.GetTopLevelMajorRecordTypesFor(category))
        {
            foreach (var sig in CollectRecordTypesForRegistration(rt.ClassType, rt.GetterType))
            {
                topLevelSet.Add(sig);
            }
        }

        var recordTypeToGetter = new Dictionary<RecordType, Type>();
        foreach (var rt in MajorRecordTypeEnumerator.GetMajorRecordTypesFor(category))
        {
            var sigs = CollectRecordTypesForRegistration(rt.ClassType, rt.GetterType);

            foreach (var sig in sigs)
            {
                if (!recordTypeToGetter.TryGetValue(sig, out var existing))
                {
                    recordTypeToGetter[sig] = rt.GetterType;
                }
                else if (rt.GetterType.IsAssignableFrom(existing) && rt.GetterType != existing)
                {
                    // Prefer polymorphic base getter types (e.g., IGameSettingGetter over IGameSettingFloatGetter,
                    // IADamageTypeGetter over IDamageTypeIndexedGetter).
                    recordTypeToGetter[sig] = rt.GetterType;
                }
            }
        }

        return new CategoryRecordTypeIndex(
            recordTypeToGetter,
            topLevelSet,
            topLevelSet.ToArray());
    }

    private static List<RecordType> CollectRecordTypesForRegistration(Type classType, Type getterType)
    {
        var results = CollectAssociatedRecordTypes(getterType);
        if (results.Count == 0)
        {
            results = CollectAssociatedRecordTypes(classType);
        }

        if (results.Count == 0)
        {
            var grupField = classType.GetField("GrupRecordType", BindingFlags.Public | BindingFlags.Static);
            if (grupField?.GetValue(null) is RecordType grupRecordType)
            {
                results.Add(grupRecordType);
            }
        }

        return results;
    }

    private static List<RecordType> CollectAssociatedRecordTypes(Type type)
    {
        var results = new List<RecordType>();
        foreach (var attr in type.GetCustomAttributes<AssociatedRecordTypesAttribute>(inherit: false))
        {
            for (var i = 0; i < attr.Types.Length; i++)
            {
                if (!results.Contains(attr.Types[i]))
                {
                    results.Add(attr.Types[i]);
                }
            }
        }

        if (results.Count > 0)
        {
            return results;
        }

        foreach (var iface in type.GetInterfaces())
        {
            foreach (var attr in iface.GetCustomAttributes<AssociatedRecordTypesAttribute>(inherit: false))
            {
                for (var i = 0; i < attr.Types.Length; i++)
                {
                    if (!results.Contains(attr.Types[i]))
                    {
                        results.Add(attr.Types[i]);
                    }
                }
            }
        }

        return results;
    }

    private sealed class CategoryRecordTypeIndex(
        Dictionary<RecordType, Type> recordTypeToGetter,
        HashSet<RecordType> topLevelRecordTypeSet,
        RecordType[] allTopLevelRecordTypes)
    {
        public Dictionary<RecordType, Type> RecordTypeToGetter { get; } = recordTypeToGetter;
        public HashSet<RecordType> TopLevelRecordTypeSet { get; } = topLevelRecordTypeSet;
        public RecordType[] AllTopLevelRecordTypes { get; } = allTopLevelRecordTypes;
    }
}
