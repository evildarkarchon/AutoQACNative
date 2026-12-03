using System.Collections.Concurrent;
using System.Reflection;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Plugins.Records.Mapping;

namespace AutoQACNative.Core.Adapters.Udr;

/// <summary>
/// Canonical xEdit Quick Auto Clean (QAC) 12-signature UDR/deleted-navmesh whitelist
/// (<c>TES5Edit/Core/wbImplementation.pas:21159-21172</c>).
/// </summary>
public static class QacUdrSignatures
{
    public static readonly RecordType NavmeshRecordType = new("NAVM");

    private static readonly HashSet<string> AllSignatureStrings = new(StringComparer.Ordinal)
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
        "PHZD",
        "NAVM"
    };

    private static readonly HashSet<string> RepairableSignatureStrings = new(StringComparer.Ordinal)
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

    private static readonly HashSet<RecordType> AllRecordTypes = new(
        AllSignatureStrings.Select(static s => new RecordType(s)));

    private static readonly HashSet<RecordType> RepairableRecordTypes = new(
        RepairableSignatureStrings.Select(static s => new RecordType(s)));

    private static readonly ConcurrentDictionary<Type, RecordType> RecordTypeCache = new();

    public static IReadOnlySet<string> AllTwelveSignatures => AllSignatureStrings;

    public static IReadOnlySet<RecordType> AllTwelveRecordTypes => AllRecordTypes;

    public static IReadOnlySet<RecordType> RepairablePlacedRefRecordTypes => RepairableRecordTypes;

    public static bool IsQacUdrCandidateSignature(string? signature)
        => signature is not null && AllSignatureStrings.Contains(signature);

    public static bool IsQacUdrCandidateSignature(RecordType recordType)
        => AllRecordTypes.Contains(recordType);

    public static bool IsNavmeshSignature(string? signature)
        => string.Equals(signature, "NAVM", StringComparison.Ordinal);

    public static bool IsNavmeshSignature(RecordType recordType)
        => recordType == NavmeshRecordType;

    public static bool IsRepairablePlacedRefSignature(string? signature)
        => signature is not null && RepairableSignatureStrings.Contains(signature);

    public static bool IsRepairablePlacedRefSignature(RecordType recordType)
        => RepairableRecordTypes.Contains(recordType);

    public static RecordType ResolveRecordType(IMajorRecordGetter record)
    {
        ArgumentNullException.ThrowIfNull(record);

        var classType = record.Registration.ClassType;
        return RecordTypeCache.GetOrAdd(classType, static type =>
        {
            var triggeringField = type.GetField(
                "GrupRecordType",
                BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
            if (triggeringField?.GetValue(null) is RecordType grupRecordType)
            {
                return grupRecordType;
            }

            foreach (var attr in GetAssociatedRecordTypesAttributes(type))
            {
                if (attr.Types.Length > 0)
                {
                    return attr.Types[0];
                }
            }

            throw new InvalidOperationException(
                $"Unable to resolve 4-character RecordType signature for major record type '{type.FullName}'.");
        });
    }

    private static IEnumerable<AssociatedRecordTypesAttribute> GetAssociatedRecordTypesAttributes(Type type)
    {
        foreach (var attr in type.GetCustomAttributes<AssociatedRecordTypesAttribute>(inherit: true))
        {
            yield return attr;
        }

        foreach (var iface in type.GetInterfaces())
        {
            foreach (var attr in iface.GetCustomAttributes<AssociatedRecordTypesAttribute>(inherit: true))
            {
                yield return attr;
            }
        }
    }
}
