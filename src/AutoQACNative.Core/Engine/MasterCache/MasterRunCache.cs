using System.Diagnostics.CodeAnalysis;
using System.IO.Abstractions;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using Noggog;

namespace AutoQACNative.Core.Adapters.MasterCache;

/// <summary>
/// Injectable Master entry opener seam used by <see cref="MasterRunCache"/>.
/// Defaults to <see cref="MutagenMasterEntryOpener"/> in production.
/// </summary>
public interface IMasterEntryOpener
{
    MasterCacheEntry OpenMaster(
        PluginKey masterKey,
        string filePath,
        IGameCleaningAdapter adapter,
        IFileSystem fileSystem,
        IReadOnlyCache<IModMasterStyledGetter, ModKey>? masterFlagsLookup,
        ILinkCache? precedingMastersLinkCache,
        Action<long> onMemoryDelta,
        CancellationToken cancellationToken);
}

/// <summary>
/// Production <see cref="IMasterEntryOpener"/> that reads TES4 + top-level GRUP ranges via
/// <see cref="MasterTopLevelGrupScanner"/> and opens Mutagen's read-only overlay + single-mod
/// <c>ImmutableModLinkCache</c> through <see cref="IGameCleaningAdapter"/>.
/// </summary>
public sealed class MutagenMasterEntryOpener : IMasterEntryOpener
{
    public static MutagenMasterEntryOpener Instance { get; } = new();

    private MutagenMasterEntryOpener()
    {
    }

    public MasterCacheEntry OpenMaster(
        PluginKey masterKey,
        string filePath,
        IGameCleaningAdapter adapter,
        IFileSystem fileSystem,
        IReadOnlyCache<IModMasterStyledGetter, ModKey>? masterFlagsLookup,
        ILinkCache? precedingMastersLinkCache,
        Action<long> onMemoryDelta,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(adapter);
        ArgumentNullException.ThrowIfNull(fileSystem);
        cancellationToken.ThrowIfCancellationRequested();

        var modKey = masterKey.ToModKey();
        MasterFileHeaderInfo headerInfo;
        using (var headerStream = fileSystem.File.OpenRead(filePath))
        {
            headerInfo = MasterTopLevelGrupScanner.ScanHeaderAndTopLevelGrups(
                headerStream,
                adapter.DefaultGameRelease,
                modKey,
                masterFlagsLookup,
                cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var readParams = new BinaryReadParameters
        {
            FileSystem = fileSystem,
            MasterFlagsLookup = masterFlagsLookup,
            LinkCache = precedingMastersLinkCache,
            Parallel = false,
            ThrowOnUnknownSubrecord = false
        };

        var overlay = adapter.OpenMasterOverlay(new ModPath(modKey, filePath), readParams);
        ILinkCache singleModLinkCache;
        try
        {
            singleModLinkCache = adapter.CreateLinkCache(overlay);
        }
        catch
        {
            overlay.Dispose();
            throw;
        }

        return new MasterCacheEntry(
            masterKey,
            filePath,
            fileSystem,
            overlay,
            singleModLinkCache,
            headerInfo,
            onMemoryDelta);
    }
}

/// <summary>
/// Single-run per-Master overlay &amp; single-mod <c>ImmutableModLinkCache</c> pool (ADR-0006, issue #14):
/// pre-flight clairvoyant disposal (<c>remainingUseCount == 0</c>), active-Plugin pinning,
/// adaptive <c>Clamp(RAM / 4, 1 GiB, 4 GiB)</c> soft memory ceiling + 85% system-pressure trim
/// with farthest-next-use (Bélády MIN) eviction, 64 open-handle cap, pressure/end-of-run-only LOH
/// compaction, cleaned-Master invalidation, and per-Plugin OOM cache-flush recovery.
/// </summary>
public sealed class MasterRunCache : IMasterRunCache
{
    private readonly IGameCleaningAdapter _adapter;
    private readonly IFileSystem _fileSystem;
    private readonly IReadOnlyCache<IModMasterStyledGetter, ModKey>? _masterFlagsLookup;
    private readonly Func<PluginKey, string>? _masterPathResolver;
    private readonly HashSet<PluginKey> _officialBaseMasters;
    private readonly IMemoryStatusProbe _memoryProbe;
    private readonly ILohCompactionTrigger _lohTrigger;
    private readonly IMasterEntryOpener _entryOpener;
    private readonly ILogger<MasterRunCache> _logger;

    private readonly long _softMemoryCeilingBytes;
    private readonly int _maxOpenHandles;
    private readonly GameCategory _gameCategory;

    private readonly Dictionary<int, CleaningQueuePlanEntry> _planByExecutionIndex = [];
    private readonly Dictionary<PluginKey, MasterUsageSchedule> _schedules = [];
    private readonly HashSet<int> _completedOrSkippedExecutionIndices = [];

    private readonly Dictionary<PluginKey, CachedMasterSlot> _entries = [];
    private readonly Dictionary<PluginKey, int> _pinCounts = [];
    private readonly Dictionary<int, IReadOnlyList<PluginKey>> _activePinsByExecutionIndex = [];
    private readonly Dictionary<int, ILinkCache> _activeScopedLinkCachesByExecutionIndex = [];
    private readonly LiveMasterOverlayLinkCache _liveOverlayLinkCache;
    private readonly object _syncLock = new();

    private ILinkCache? _currentLiveScopedLinkCache;
    private ILinkCache? _openingFallbackLinkCache;

    private long _accessSequence;
    private long _estimatedMemoryBytes;
    private long _pressureReclaimedBytes;

    private int _cacheHits;
    private int _cacheMisses;
    private int _clairvoyantEvictions;
    private int _pressureEvictions;
    private int _handleCapEvictions;
    private int _invalidations;
    private int _oomFlushes;
    private int _lohCompactions;
    private bool _everCachedAnyMaster;
    private bool _endOfRunCompactionExecuted;
    private bool _disposed;

    public MasterRunCache(
        IGameCleaningAdapter adapter,
        IFileSystem fileSystem,
        CleaningQueuePlan queuePlan,
        CleaningEngineOptions options,
        IReadOnlyCache<IModMasterStyledGetter, ModKey>? masterFlagsLookup = null,
        Func<PluginKey, string>? masterPathResolver = null,
        IReadOnlySet<PluginKey>? officialBaseMasters = null,
        IMemoryStatusProbe? memoryProbe = null,
        ILohCompactionTrigger? lohTrigger = null,
        IMasterEntryOpener? entryOpener = null,
        ILogger<MasterRunCache>? logger = null)
    {
        _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        ArgumentNullException.ThrowIfNull(queuePlan);
        ArgumentNullException.ThrowIfNull(options);

        _masterFlagsLookup = masterFlagsLookup;
        _masterPathResolver = masterPathResolver;
        _memoryProbe = memoryProbe ?? SystemMemoryStatusProbe.Instance;
        _lohTrigger = lohTrigger ?? SystemLohCompactionTrigger.Instance;
        _entryOpener = entryOpener ?? MutagenMasterEntryOpener.Instance;
        _logger = logger ?? NullLogger<MasterRunCache>.Instance;
        _gameCategory = _adapter.DefaultGameRelease.ToCategory();
        _liveOverlayLinkCache = new LiveMasterOverlayLinkCache(this);

        _officialBaseMasters = BuildOfficialBaseMasterSet(adapter, officialBaseMasters);

        var initialMemorySnapshot = _memoryProbe.GetMemoryStatus();
        _softMemoryCeilingBytes = MasterCachePolicyDefaults.ComputeEffectiveSoftMemoryCeilingBytes(options, initialMemorySnapshot);
        _maxOpenHandles = MasterCachePolicyDefaults.ComputeEffectiveMaxOpenMasterHandles(options);

        BuildPreFlightSchedules(queuePlan);

        _logger.LogInformation(
            "Initialized MasterRunCache for {TargetGame}: SoftCeiling={SoftCeilingBytes} bytes, MaxOpenHandles={MaxHandles}, ScheduledMasters={MasterCount}, QueuedPlugins={PluginCount}.",
            _adapter.Game,
            _softMemoryCeilingBytes,
            _maxOpenHandles,
            _schedules.Count,
            _planByExecutionIndex.Count);
    }

    public IPluginMasterScope AcquirePluginScope(
        int executionIndex,
        Action<PluginKey>? onLoadingMaster = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        CleaningQueuePlanEntry planEntry;
        IReadOnlyList<ResolvedLoadOrderEntry> orderedMasterEntries;
        var pinnedKeys = new List<PluginKey>();

        lock (_syncLock)
        {
            ThrowIfDisposed();

            if (!_planByExecutionIndex.TryGetValue(executionIndex, out planEntry!))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(executionIndex),
                    executionIndex,
                    $"Execution index {executionIndex} is not present in the Cleaning Queue plan.");
            }

            orderedMasterEntries = planEntry.TransitiveMasterClosure.OrderedMasters;

            // Pin all active transitive Masters BEFORE opening any uncached Master so active-Plugin
            // pinning protects already-loaded Masters from mid-open eviction.
            var seenInPlugin = new HashSet<PluginKey>(orderedMasterEntries.Count);
            for (var i = 0; i < orderedMasterEntries.Count; i++)
            {
                var key = orderedMasterEntries[i].Plugin;
                if (seenInPlugin.Add(key))
                {
                    pinnedKeys.Add(key);
                    _pinCounts[key] = _pinCounts.TryGetValue(key, out var count) ? count + 1 : 1;
                }
            }

            _activePinsByExecutionIndex[executionIndex] = pinnedKeys;
        }

        var scopeEntries = new List<MasterCacheEntry>(orderedMasterEntries.Count);
        var openedOk = false;

        try
        {
            for (var i = 0; i < orderedMasterEntries.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var masterLoEntry = orderedMasterEntries[i];
                var masterKey = masterLoEntry.Plugin;

                MasterCacheEntry? existingEntry = null;
                List<MasterCacheEntry>? preOpenEvicted = null;
                var preOpenCompactLoh = false;

                lock (_syncLock)
                {
                    ThrowIfDisposed();
                    if (_entries.TryGetValue(masterKey, out var slot))
                    {
                        slot.LastAccessSequence = ++_accessSequence;
                        _cacheHits++;
                        existingEntry = slot.Entry;
                    }
                    else
                    {
                        _cacheMisses++;
                        // Pre-open trim of non-pinned entries to stay under handle cap and memory limits.
                        preOpenEvicted = TrimNonPinnedEntriesLocked(reserveOneHandleSlot: true);
                        if (_pressureReclaimedBytes >= MasterCachePolicyDefaults.PressureLohCompactionThresholdBytes)
                        {
                            _pressureReclaimedBytes = 0;
                            _lohCompactions++;
                            preOpenCompactLoh = true;
                        }
                    }
                }

                if (preOpenEvicted is { Count: > 0 })
                {
                    DisposeEntriesQuietly(preOpenEvicted);
                }

                if (preOpenCompactLoh)
                {
                    _lohTrigger.RequestNonBlockingCompaction();
                }

                if (existingEntry is not null)
                {
                    scopeEntries.Add(existingEntry);
                    continue;
                }

                onLoadingMaster?.Invoke(masterKey);
                cancellationToken.ThrowIfCancellationRequested();

                var resolvedPath = _masterPathResolver?.Invoke(masterKey) ?? masterLoEntry.FilePath;
                ILinkCache? overlayLinkCache = null;
                if (scopeEntries.Count > 0)
                {
                    // Provide a temporary opening fallback ONLY for the synchronous OpenMasterOverlay call,
                    // while storing the non-retaining _liveOverlayLinkCache on the overlay itself so evicted/invalidated
                    // Masters are never strongly retained by later cached Masters.
                    lock (_syncLock)
                    {
                        _openingFallbackLinkCache = new ScopedMastersLinkCache(_gameCategory, scopeEntries);
                    }

                    overlayLinkCache = _liveOverlayLinkCache;
                }

                MasterCacheEntry openedEntry;
                try
                {
                    openedEntry = _entryOpener.OpenMaster(
                        masterKey,
                        resolvedPath,
                        _adapter,
                        _fileSystem,
                        _masterFlagsLookup,
                        overlayLinkCache,
                        OnEntryMemoryDelta,
                        cancellationToken);
                }
                finally
                {
                    if (overlayLinkCache is not null)
                    {
                        lock (_syncLock)
                        {
                            _openingFallbackLinkCache = null;
                        }
                    }
                }

                var installed = false;
                try
                {
                    lock (_syncLock)
                    {
                        ThrowIfDisposed();
                        if (_entries.TryGetValue(masterKey, out var racedSlot))
                        {
                            racedSlot.LastAccessSequence = ++_accessSequence;
                            scopeEntries.Add(racedSlot.Entry);
                        }
                        else
                        {
                            _entries[masterKey] = new CachedMasterSlot(openedEntry, ++_accessSequence);
                            _estimatedMemoryBytes += openedEntry.EstimatedMemoryBytes;
                            _everCachedAnyMaster = true;
                            installed = true;
                            scopeEntries.Add(openedEntry);
                        }
                    }
                }
                finally
                {
                    if (!installed)
                    {
                        openedEntry.Dispose();
                    }
                }
            }

            var scopedLinkCache = new ScopedMastersLinkCache(_gameCategory, scopeEntries);
            lock (_syncLock)
            {
                _activeScopedLinkCachesByExecutionIndex[executionIndex] = scopedLinkCache;
                _currentLiveScopedLinkCache = scopedLinkCache;
            }

            var scope = new PluginMasterScope(this, executionIndex, scopeEntries, scopedLinkCache);
            openedOk = true;
            return scope;
        }
        finally
        {
            if (!openedOk)
            {
                ReleaseExecutionPins(executionIndex, pinnedKeys);
            }
        }
    }

    public void MarkPluginCompleted(int executionIndex)
        => FinishPluginExecution(executionIndex, runPressureTrim: true);

    public void MarkPluginSkipped(int executionIndex)
        => FinishPluginExecution(executionIndex, runPressureTrim: false);

    public void InvalidateMaster(PluginKey masterKey)
    {
        MasterCacheEntry? toDispose = null;

        lock (_syncLock)
        {
            if (_disposed)
            {
                return;
            }

            if (_entries.Remove(masterKey, out var slot))
            {
                _estimatedMemoryBytes = Math.Max(0, _estimatedMemoryBytes - slot.Entry.EstimatedMemoryBytes);
                _invalidations++;
                toDispose = slot.Entry;
            }
        }

        if (toDispose is not null)
        {
            _logger.LogDebug("Invalidated cached Master '{Master}' after clean.", masterKey.FileName);
            toDispose.Dispose();
        }
    }

    public void FlushAllForOutOfMemoryRecovery()
    {
        List<MasterCacheEntry> toDispose;
        int flushedCount;

        lock (_syncLock)
        {
            if (_disposed)
            {
                return;
            }

            toDispose = new List<MasterCacheEntry>(_entries.Count);
            foreach (var slot in _entries.Values)
            {
                toDispose.Add(slot.Entry);
            }

            flushedCount = toDispose.Count;
            _entries.Clear();
            _pinCounts.Clear();
            _activePinsByExecutionIndex.Clear();
            _activeScopedLinkCachesByExecutionIndex.Clear();
            _currentLiveScopedLinkCache = null;
            _openingFallbackLinkCache = null;
            _estimatedMemoryBytes = 0;
            _pressureReclaimedBytes = 0;
            _oomFlushes++;
            _lohCompactions++;
        }

        DisposeEntriesQuietly(toDispose);

        _logger.LogWarning(
            "Flushed {FlushedCount} cached Master(s) for OutOfMemoryException recovery and requesting forced compacting Gen2 GC.",
            flushedCount);

        _lohTrigger.RequestForcedCompaction();
    }

    public void CompleteRun()
    {
        List<MasterCacheEntry> toDispose;
        bool shouldCompact;

        lock (_syncLock)
        {
            toDispose = new List<MasterCacheEntry>(_entries.Count);
            foreach (var slot in _entries.Values)
            {
                toDispose.Add(slot.Entry);
            }

            _entries.Clear();
            _pinCounts.Clear();
            _activePinsByExecutionIndex.Clear();
            _activeScopedLinkCachesByExecutionIndex.Clear();
            _currentLiveScopedLinkCache = null;
            _openingFallbackLinkCache = null;
            _estimatedMemoryBytes = 0;
            _pressureReclaimedBytes = 0;

            shouldCompact = _everCachedAnyMaster && !_endOfRunCompactionExecuted;
            if (shouldCompact)
            {
                _endOfRunCompactionExecuted = true;
                _lohCompactions++;
            }
        }

        DisposeEntriesQuietly(toDispose);

        if (shouldCompact)
        {
            _logger.LogDebug("Cleaning Queue complete; requesting end-of-run non-blocking LOH compaction.");
            _lohTrigger.RequestNonBlockingCompaction();
        }
    }

    public MasterCacheStats GetStats()
    {
        lock (_syncLock)
        {
            return new MasterCacheStats(
                CachedMasterCount: _entries.Count,
                OpenHandleCount: _entries.Count,
                EstimatedMemoryBytes: _estimatedMemoryBytes,
                SoftMemoryCeilingBytes: _softMemoryCeilingBytes,
                MaxOpenHandles: _maxOpenHandles,
                CacheHits: _cacheHits,
                CacheMisses: _cacheMisses,
                ClairvoyantEvictions: _clairvoyantEvictions,
                PressureEvictions: _pressureEvictions,
                HandleCapEvictions: _handleCapEvictions,
                Invalidations: _invalidations,
                OomFlushes: _oomFlushes,
                LohCompactions: _lohCompactions);
        }
    }

    public void Dispose()
    {
        bool shouldRunComplete;
        lock (_syncLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            shouldRunComplete = true;
        }

        if (shouldRunComplete)
        {
            CompleteRun();
        }
    }

    internal ILinkCache? GetCurrentLiveScopedLinkCache()
    {
        lock (_syncLock)
        {
            if (_disposed)
            {
                return null;
            }

            return _openingFallbackLinkCache ?? _currentLiveScopedLinkCache;
        }
    }

    internal void ReleaseScopePins(int executionIndex, IReadOnlyList<PluginKey> pinnedKeys)
        => ReleaseExecutionPins(executionIndex, pinnedKeys);

    private void ReleaseExecutionPins(int executionIndex, IReadOnlyList<PluginKey> pinnedKeys)
    {
        lock (_syncLock)
        {
            ReleaseExecutionPinsLocked(executionIndex, pinnedKeys);
        }
    }

    private void FinishPluginExecution(int executionIndex, bool runPressureTrim)
    {
        List<MasterCacheEntry> toDispose = [];
        bool triggerNonBlockingLohCompaction = false;

        lock (_syncLock)
        {
            if (_disposed)
            {
                return;
            }

            if (_activePinsByExecutionIndex.TryGetValue(executionIndex, out var activePins))
            {
                ReleaseExecutionPinsLocked(executionIndex, activePins);
            }

            if (!_completedOrSkippedExecutionIndices.Add(executionIndex))
            {
                return;
            }

            if (_planByExecutionIndex.TryGetValue(executionIndex, out var planEntry))
            {
                var orderedMasters = planEntry.TransitiveMasterClosure.OrderedMasters;
                var seen = new HashSet<PluginKey>(orderedMasters.Count);

                for (var i = 0; i < orderedMasters.Count; i++)
                {
                    var masterKey = orderedMasters[i].Plugin;
                    if (!seen.Add(masterKey))
                    {
                        continue;
                    }

                    if (_schedules.TryGetValue(masterKey, out var schedule))
                    {
                        schedule.MarkUseFinished(executionIndex);

                        // Tier 1: Immediate clairvoyant disposal when remainingUseCount == 0.
                        if (schedule.RemainingUseCount == 0
                            && !IsPinnedLocked(masterKey)
                            && _entries.Remove(masterKey, out var slot))
                        {
                            _estimatedMemoryBytes = Math.Max(0, _estimatedMemoryBytes - slot.Entry.EstimatedMemoryBytes);
                            _clairvoyantEvictions++;
                            toDispose.Add(slot.Entry);
                        }
                    }
                }
            }

            if (runPressureTrim)
            {
                var trimmed = TrimNonPinnedEntriesLocked(reserveOneHandleSlot: false);
                if (trimmed.Count > 0)
                {
                    toDispose.AddRange(trimmed);
                }

                if (_pressureReclaimedBytes >= MasterCachePolicyDefaults.PressureLohCompactionThresholdBytes)
                {
                    _pressureReclaimedBytes = 0;
                    _lohCompactions++;
                    triggerNonBlockingLohCompaction = true;
                }
            }
        }

        DisposeEntriesQuietly(toDispose);

        if (triggerNonBlockingLohCompaction)
        {
            _logger.LogDebug(
                "Reclaimed >= {ThresholdBytes} bytes under cache pressure; requesting non-blocking LOH compaction.",
                MasterCachePolicyDefaults.PressureLohCompactionThresholdBytes);
            _lohTrigger.RequestNonBlockingCompaction();
        }
    }

    private void ReleaseExecutionPinsLocked(int executionIndex, IReadOnlyList<PluginKey> pinnedKeys)
    {
        if (_activeScopedLinkCachesByExecutionIndex.Remove(executionIndex, out var removedLinkCache)
            && ReferenceEquals(_currentLiveScopedLinkCache, removedLinkCache))
        {
            _currentLiveScopedLinkCache = null;
            foreach (var remaining in _activeScopedLinkCachesByExecutionIndex.Values)
            {
                _currentLiveScopedLinkCache = remaining;
            }
        }

        if (!_activePinsByExecutionIndex.Remove(executionIndex))
        {
            return;
        }

        for (var i = 0; i < pinnedKeys.Count; i++)
        {
            var key = pinnedKeys[i];
            if (_pinCounts.TryGetValue(key, out var count))
            {
                if (count <= 1)
                {
                    _pinCounts.Remove(key);
                }
                else
                {
                    _pinCounts[key] = count - 1;
                }
            }
        }
    }

    private List<MasterCacheEntry> TrimNonPinnedEntriesLocked(bool reserveOneHandleSlot)
    {
        var evicted = new List<MasterCacheEntry>();

        // 1. Open-handle cap enforcement (default 64).
        var targetMaxHandles = reserveOneHandleSlot
            ? Math.Max(0, _maxOpenHandles - 1)
            : _maxOpenHandles;

        while (_entries.Count > targetMaxHandles)
        {
            if (!TrySelectFarthestNextUseVictimLocked(out var victimKey))
            {
                break;
            }

            if (_entries.Remove(victimKey, out var slot))
            {
                var bytes = slot.Entry.EstimatedMemoryBytes;
                _estimatedMemoryBytes = Math.Max(0, _estimatedMemoryBytes - bytes);
                _pressureReclaimedBytes += bytes;
                _handleCapEvictions++;
                evicted.Add(slot.Entry);
            }
        }

        // 2. Soft memory ceiling & 85% system memory pressure trim.
        while (_estimatedMemoryBytes > _softMemoryCeilingBytes
            || _memoryProbe.GetMemoryStatus().IsUnderSystemMemoryPressure)
        {
            if (!TrySelectFarthestNextUseVictimLocked(out var victimKey))
            {
                break;
            }

            if (_entries.Remove(victimKey, out var slot))
            {
                var bytes = slot.Entry.EstimatedMemoryBytes;
                _estimatedMemoryBytes = Math.Max(0, _estimatedMemoryBytes - bytes);
                _pressureReclaimedBytes += bytes;
                _pressureEvictions++;
                evicted.Add(slot.Entry);
            }
        }

        return evicted;
    }

    /// <summary>
    /// Selects the best non-pinned eviction candidate using Bélády MIN (farthest-next-use),
    /// breaking ties by keeping official base Masters pinned longest, then larger estimated
    /// footprint, then least recently accessed.
    /// </summary>
    private bool TrySelectFarthestNextUseVictimLocked(out PluginKey victimKey)
    {
        victimKey = default;
        var found = false;
        var bestNextUse = -1;
        var bestIsOfficial = true;
        var bestEstimatedBytes = -1L;
        var bestLastAccess = long.MaxValue;

        foreach (var (key, slot) in _entries)
        {
            if (IsPinnedLocked(key))
            {
                continue;
            }

            var nextUse = _schedules.TryGetValue(key, out var schedule)
                ? schedule.NextUseIndex
                : int.MaxValue;
            var isOfficial = _officialBaseMasters.Contains(key);
            var estimatedBytes = slot.Entry.EstimatedMemoryBytes;
            var lastAccess = slot.LastAccessSequence;

            if (!found
                || IsBetterEvictionCandidate(
                    nextUse, isOfficial, estimatedBytes, lastAccess,
                    bestNextUse, bestIsOfficial, bestEstimatedBytes, bestLastAccess))
            {
                found = true;
                victimKey = key;
                bestNextUse = nextUse;
                bestIsOfficial = isOfficial;
                bestEstimatedBytes = estimatedBytes;
                bestLastAccess = lastAccess;
            }
        }

        return found;
    }

    private static bool IsBetterEvictionCandidate(
        int candidateNextUse,
        bool candidateIsOfficial,
        long candidateEstimatedBytes,
        long candidateLastAccess,
        int currentNextUse,
        bool currentIsOfficial,
        long currentEstimatedBytes,
        long currentLastAccess)
    {
        // Primary: farthest next use (Bélády MIN; int.MaxValue = no future use).
        if (candidateNextUse != currentNextUse)
        {
            return candidateNextUse > currentNextUse;
        }

        // Tie-break 1: keep official base Masters pinned longest (evict non-official first).
        if (candidateIsOfficial != currentIsOfficial)
        {
            return !candidateIsOfficial;
        }

        // Tie-break 2: evict larger estimated memory footprint first.
        if (candidateEstimatedBytes != currentEstimatedBytes)
        {
            return candidateEstimatedBytes > currentEstimatedBytes;
        }

        // Tie-break 3: least recently accessed first.
        return candidateLastAccess < currentLastAccess;
    }

    private bool IsPinnedLocked(PluginKey masterKey)
        => _pinCounts.TryGetValue(masterKey, out var count) && count > 0;

    private void OnEntryMemoryDelta(long deltaBytes)
    {
        if (deltaBytes <= 0)
        {
            return;
        }

        lock (_syncLock)
        {
            if (!_disposed)
            {
                _estimatedMemoryBytes += deltaBytes;
            }
        }
    }

    private void BuildPreFlightSchedules(CleaningQueuePlan queuePlan)
    {
        for (var i = 0; i < queuePlan.ExecutionOrder.Count; i++)
        {
            var entry = queuePlan.ExecutionOrder[i];
            _planByExecutionIndex[entry.ExecutionIndex] = entry;

            var orderedMasters = entry.TransitiveMasterClosure.OrderedMasters;
            var seen = new HashSet<PluginKey>(orderedMasters.Count);
            for (var m = 0; m < orderedMasters.Count; m++)
            {
                var masterKey = orderedMasters[m].Plugin;
                if (!seen.Add(masterKey))
                {
                    continue;
                }

                if (!_schedules.TryGetValue(masterKey, out var schedule))
                {
                    schedule = new MasterUsageSchedule();
                    _schedules[masterKey] = schedule;
                }

                schedule.AddUpcomingUse(entry.ExecutionIndex);
            }
        }
    }

    private static HashSet<PluginKey> BuildOfficialBaseMasterSet(
        IGameCleaningAdapter adapter,
        IReadOnlySet<PluginKey>? explicitOverride)
    {
        if (explicitOverride is not null)
        {
            return new HashSet<PluginKey>(explicitOverride);
        }

        var set = new HashSet<PluginKey>();
        var descriptor = adapter.Descriptor;
        if (descriptor is not null)
        {
            for (var i = 0; i < descriptor.HardBlockedMasters.Count; i++)
            {
                set.Add(descriptor.HardBlockedMasters[i]);
            }

            for (var i = 0; i < descriptor.OfficialImplicitMasters.Count; i++)
            {
                set.Add(descriptor.OfficialImplicitMasters[i]);
            }
        }

        return set;
    }

    private static void DisposeEntriesQuietly(List<MasterCacheEntry> entries)
    {
        for (var i = 0; i < entries.Count; i++)
        {
            try
            {
                entries[i].Dispose();
            }
            catch
            {
                // Ensure disposal of one entry never prevents remaining handles from closing.
            }
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(MasterRunCache));
        }
    }

    private sealed class MasterUsageSchedule
    {
        private readonly SortedSet<int> _upcomingUseIndices = [];

        public int RemainingUseCount => _upcomingUseIndices.Count;
        public int NextUseIndex => _upcomingUseIndices.Count > 0 ? _upcomingUseIndices.Min : int.MaxValue;

        public void AddUpcomingUse(int executionIndex) => _upcomingUseIndices.Add(executionIndex);
        public void MarkUseFinished(int executionIndex) => _upcomingUseIndices.Remove(executionIndex);
    }

    private sealed class CachedMasterSlot(MasterCacheEntry entry, long lastAccessSequence)
    {
        public MasterCacheEntry Entry { get; } = entry;
        public long LastAccessSequence { get; set; } = lastAccessSequence;
    }

    private sealed class PluginMasterScope : IPluginMasterScope
    {
        private readonly MasterRunCache _owner;
        private readonly IReadOnlyList<MasterCacheEntry> _orderedEntries;
        private readonly IReadOnlyList<PluginKey> _orderedMasters;
        private readonly Dictionary<PluginKey, MasterCacheEntry> _entriesByPluginKey;
        private int _disposed;

        public PluginMasterScope(
            MasterRunCache owner,
            int executionIndex,
            IReadOnlyList<MasterCacheEntry> orderedEntries,
            ILinkCache scopedLinkCache)
        {
            _owner = owner;
            ExecutionIndex = executionIndex;
            _orderedEntries = orderedEntries;
            ScopedLinkCache = scopedLinkCache;

            var keys = new PluginKey[orderedEntries.Count];
            var byKey = new Dictionary<PluginKey, MasterCacheEntry>(orderedEntries.Count);
            for (var i = 0; i < orderedEntries.Count; i++)
            {
                var entry = orderedEntries[i];
                keys[i] = entry.MasterKey;
                byKey[entry.MasterKey] = entry;
            }

            _orderedMasters = keys;
            _entriesByPluginKey = byKey;
        }

        public int ExecutionIndex { get; }
        public ILinkCache ScopedLinkCache { get; }
        public IReadOnlyList<PluginKey> OrderedMasters => _orderedMasters;

        public bool TryGetMasterOverlay(PluginKey masterKey, [NotNullWhen(true)] out IModGetter? overlay)
        {
            ThrowIfDisposed();
            if (_entriesByPluginKey.TryGetValue(masterKey, out var entry))
            {
                overlay = entry.ModOverlay;
                return true;
            }

            overlay = default;
            return false;
        }

        public bool TryResolveMasterOverrideChain(
            FormKey formKey,
            Type recordType,
            out IReadOnlyList<MasterOverrideRecord> chain)
        {
            ThrowIfDisposed();
            ArgumentNullException.ThrowIfNull(recordType);

            if (formKey.IsNull || recordType == typeof(IMajorRecordGetter) || recordType == typeof(IMajorRecord))
            {
                chain = Array.Empty<MasterOverrideRecord>();
                return false;
            }

            List<MasterOverrideRecord>? matches = null;
            for (var i = 0; i < _orderedEntries.Count; i++)
            {
                var entry = _orderedEntries[i];
                entry.NotifyTypeTouched(recordType);
                if (entry.SingleModLinkCache.TryResolve(formKey, recordType, out var record, ResolveTarget.Winner))
                {
                    matches ??= new List<MasterOverrideRecord>(2);
                    matches.Add(new MasterOverrideRecord(
                        entry.MasterKey,
                        entry.ModKey,
                        record,
                        entry.MasterReferences));
                }
            }

            if (matches is null || matches.Count == 0)
            {
                chain = Array.Empty<MasterOverrideRecord>();
                return false;
            }

            chain = matches;
            return true;
        }

        public bool TryResolveMasterOverrideChainByEditorId(
            string editorId,
            Type recordType,
            out IReadOnlyList<MasterOverrideRecord> chain)
        {
            ThrowIfDisposed();
            ArgumentNullException.ThrowIfNull(recordType);

            if (string.IsNullOrWhiteSpace(editorId)
                || recordType == typeof(IMajorRecordGetter)
                || recordType == typeof(IMajorRecord))
            {
                chain = Array.Empty<MasterOverrideRecord>();
                return false;
            }

            List<MasterOverrideRecord>? matches = null;
            for (var i = 0; i < _orderedEntries.Count; i++)
            {
                var entry = _orderedEntries[i];
                entry.NotifyTypeTouched(recordType);
                if (entry.SingleModLinkCache.TryResolve(editorId, recordType, out var record))
                {
                    matches ??= new List<MasterOverrideRecord>(2);
                    matches.Add(new MasterOverrideRecord(
                        entry.MasterKey,
                        entry.ModKey,
                        record,
                        entry.MasterReferences));
                }
            }

            if (matches is null || matches.Count == 0)
            {
                chain = Array.Empty<MasterOverrideRecord>();
                return false;
            }

            chain = matches;
            return true;
        }

        public bool TryReadMasterRawRecordSlice(
            PluginKey masterKey,
            FormKey formKey,
            RecordType topLevelGrupType,
            [NotNullWhen(true)] out RawRecordValidationSlice? slice,
            ValidationSliceRole role = ValidationSliceRole.OriginatingMaster,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            if (!_entriesByPluginKey.TryGetValue(masterKey, out var entry))
            {
                slice = default;
                return false;
            }

            return entry.TryReadRawRecordSlice(
                formKey,
                topLevelGrupType,
                ScopedLinkCache,
                role,
                out slice,
                cancellationToken);
        }

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                throw new ObjectDisposedException(nameof(PluginMasterScope));
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _owner.ReleaseScopePins(ExecutionIndex, _orderedMasters);
        }
    }
}
