using System.Diagnostics.CodeAnalysis;
using System.IO.Abstractions;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Records;
using Noggog;

namespace AutoQACNative.Core.Adapters.MasterCache;

/// <summary>
/// A single resolved Master override record paired with its originating Master metadata
/// and Master reference table for semantic ITM comparison and UDR repair.
/// </summary>
public sealed record MasterOverrideRecord(
    PluginKey SourcePlugin,
    ModKey SourceModKey,
    IMajorRecordGetter Record,
    IReadOnlySeparatedMasterPackage MasterReferences);

/// <summary>
/// Point-in-time diagnostic counters for a single-run per-Master overlay cache.
/// </summary>
public sealed record MasterCacheStats(
    int CachedMasterCount,
    int OpenHandleCount,
    long EstimatedMemoryBytes,
    long SoftMemoryCeilingBytes,
    int MaxOpenHandles,
    int CacheHits,
    int CacheMisses,
    int ClairvoyantEvictions,
    int PressureEvictions,
    int HandleCapEvictions,
    int Invalidations,
    int OomFlushes,
    int LohCompactions);

/// <summary>
/// Active-Plugin Master pin scope exposing strictly the executing Plugin's ordered transitive Masters
/// behind an ADR-0006 scoped <see cref="ILinkCache"/> facade, typed per-Master override chain lookups,
/// and lazy per-(Master, TopLevelGrupType) raw-record binary slice reads.
/// </summary>
public interface IPluginMasterScope : IDisposable
{
    int ExecutionIndex { get; }
    ILinkCache ScopedLinkCache { get; }
    IReadOnlyList<PluginKey> OrderedMasters { get; }

    bool TryGetMasterOverlay(PluginKey masterKey, [NotNullWhen(true)] out IModGetter? overlay);

    bool TryResolveMasterOverrideChain(
        FormKey formKey,
        Type recordType,
        out IReadOnlyList<MasterOverrideRecord> chain);

    bool TryResolveMasterOverrideChainByEditorId(
        string editorId,
        Type recordType,
        out IReadOnlyList<MasterOverrideRecord> chain);

    bool TryReadMasterRawRecordSlice(
        PluginKey masterKey,
        FormKey formKey,
        RecordType topLevelGrupType,
        [NotNullWhen(true)] out RawRecordValidationSlice? slice,
        ValidationSliceRole role = ValidationSliceRole.OriginatingMaster,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Single-run per-Master reusable overlay &amp; single-mod <c>ImmutableModLinkCache</c> pool
/// with pre-flight clairvoyant disposal, active-Plugin pinning, adaptive memory ceiling / 85%
/// pressure trim, 64 open-handle cap, cleaned-Master invalidation, and OOM flush recovery.
/// </summary>
public interface IMasterRunCache : IDisposable
{
    IPluginMasterScope AcquirePluginScope(
        int executionIndex,
        Action<PluginKey>? onLoadingMaster = null,
        CancellationToken cancellationToken = default);

    void MarkPluginCompleted(int executionIndex);

    void MarkPluginSkipped(int executionIndex);

    void InvalidateMaster(PluginKey masterKey);

    void FlushAllForOutOfMemoryRecovery();

    void CompleteRun();

    MasterCacheStats GetStats();
}

/// <summary>
/// Factory creating isolated single-run <see cref="IMasterRunCache"/> instances for a frozen
/// pre-flight <see cref="CleaningQueuePlan"/>.
/// </summary>
public interface IMasterRunCacheFactory
{
    IMasterRunCache CreateRunCache(
        IGameCleaningAdapter adapter,
        IFileSystem fileSystem,
        CleaningQueuePlan queuePlan,
        CleaningEngineOptions options,
        IReadOnlyCache<IModMasterStyledGetter, ModKey>? masterFlagsLookup = null,
        Func<PluginKey, string>? masterPathResolver = null,
        IReadOnlySet<PluginKey>? officialBaseMasters = null);
}
