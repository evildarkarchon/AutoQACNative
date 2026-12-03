using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;

namespace AutoQACNative.Core.Adapters.MasterCache;

/// <summary>
/// Per-Master cache entry seam consumed by <see cref="ScopedMastersLinkCache"/>.
/// </summary>
public interface IScopedMasterEntry
{
    ModKey ModKey { get; }
    IModGetter ModOverlay { get; }
    ILinkCache SingleModLinkCache { get; }

    /// <summary>
    /// Records that a typed query touched <paramref name="queryType"/> on this Master
    /// so O(1) deterministic memory accounting tracks newly indexed top-level GRUP sizes.
    /// </summary>
    void NotifyTypeTouched(Type queryType);

    /// <summary>
    /// Single-Master streaming header fallback for untyped COED/RecordTypeInfoCacheReader lookups
    /// when IFactionGetter-first misses. Scans only 24-byte headers without enumerating GRUP payloads.
    /// </summary>
    bool TryFindRecordTypeByHeaderScan(
        FormKey formKey,
        IReadOnlySet<RecordType>? skipTopLevelGrups,
        out RecordType recordType);
}
