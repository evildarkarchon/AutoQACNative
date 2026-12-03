using System.Diagnostics;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.MasterCache;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Headers;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Exceptions;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Plugins.Utility;
using Mutagen.Bethesda.Strings;
using Noggog;

namespace AutoQACNative.Core.Engine;

/// <summary>
/// Full Quick Auto Clean (QAC) queue orchestrator implementing per-run <see cref="IServiceScope"/>,
/// single-active-run guard, background warmup with lazy fallback, 3-pass virtual <c>IFileSystem</c>
/// UDR-before-ITM convergence, per-Master cache coordination, cleaned-Master propagation in live
/// and Dry Run modes, cooperative cancellation with non-cancellable atomic commit, and synchronous
/// throttled progress reporting.
/// </summary>
internal sealed class CleaningEngine : ICleaningEngine
{
    public const int MaxConvergencePasses = 3;
    public const int AnalysisCancellationCheckInterval = 256;
    private const int AnalysisCancellationBitmask = AnalysisCancellationCheckInterval - 1;

    private readonly IGameAdapterRegistry _adapterRegistry;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly CleaningEngineOptions _options;
    private readonly ILoadOrderResolver _loadOrderResolver;
    private readonly ICleaningQueueSorter _queueSorter;
    private readonly ISkipListService _skipListService;
    private readonly ILootMetadataService _lootMetadataService;
    private readonly IPluginCrc32Hasher _crc32Hasher;
    private readonly IBackupService _backupService;
    private readonly IPluginCommitService _pluginCommitService;
    private readonly IAlternateOutputService _alternateOutputService;
    private readonly ISpillBufferManagerFactory _spillBufferManagerFactory;
    private readonly IPluginFrameScanner _frameScanner;
    private readonly ISurgicalPluginPatcher _surgicalPatcher;
    private readonly ICandidateItmUnknownSubrecordValidator _unknownSubrecordValidator;
    private readonly ISettingsService? _settingsService;
    private readonly IReportHistoryService? _reportHistoryService;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CleaningEngine> _logger;

    private int _isRunning;
    private int _warmupStarted;
    private int _warmupCompleted;

    public CleaningEngine(
        IGameAdapterRegistry adapterRegistry,
        IServiceScopeFactory scopeFactory,
        CleaningEngineOptions options,
        ILoadOrderResolver loadOrderResolver,
        ICleaningQueueSorter queueSorter,
        ISkipListService skipListService,
        ILootMetadataService lootMetadataService,
        IPluginCrc32Hasher crc32Hasher,
        IBackupService backupService,
        IPluginCommitService pluginCommitService,
        IAlternateOutputService alternateOutputService,
        ISpillBufferManagerFactory spillBufferManagerFactory,
        IPluginFrameScanner frameScanner,
        ISurgicalPluginPatcher surgicalPatcher,
        ICandidateItmUnknownSubrecordValidator unknownSubrecordValidator,
        ISettingsService? settingsService = null,
        TimeProvider? timeProvider = null,
        ILogger<CleaningEngine>? logger = null,
        IReportHistoryService? reportHistoryService = null)
    {
        _adapterRegistry = adapterRegistry ?? throw new ArgumentNullException(nameof(adapterRegistry));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _loadOrderResolver = loadOrderResolver ?? throw new ArgumentNullException(nameof(loadOrderResolver));
        _queueSorter = queueSorter ?? throw new ArgumentNullException(nameof(queueSorter));
        _skipListService = skipListService ?? throw new ArgumentNullException(nameof(skipListService));
        _lootMetadataService = lootMetadataService ?? throw new ArgumentNullException(nameof(lootMetadataService));
        _crc32Hasher = crc32Hasher ?? throw new ArgumentNullException(nameof(crc32Hasher));
        _backupService = backupService ?? throw new ArgumentNullException(nameof(backupService));
        _pluginCommitService = pluginCommitService ?? throw new ArgumentNullException(nameof(pluginCommitService));
        _alternateOutputService = alternateOutputService ?? throw new ArgumentNullException(nameof(alternateOutputService));
        _spillBufferManagerFactory = spillBufferManagerFactory ?? throw new ArgumentNullException(nameof(spillBufferManagerFactory));
        _frameScanner = frameScanner ?? throw new ArgumentNullException(nameof(frameScanner));
        _surgicalPatcher = surgicalPatcher ?? throw new ArgumentNullException(nameof(surgicalPatcher));
        _unknownSubrecordValidator = unknownSubrecordValidator ?? throw new ArgumentNullException(nameof(unknownSubrecordValidator));
        _settingsService = settingsService;
        _reportHistoryService = reportHistoryService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<CleaningEngine>.Instance;
    }

    public bool IsRunning => Volatile.Read(ref _isRunning) != 0;

    public void TriggerBackgroundWarmup()
    {
        if (Interlocked.Exchange(ref _warmupStarted, 1) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                foreach (var game in _adapterRegistry.SupportedGames)
                {
                    if (_adapterRegistry.TryGetAdapter(game, out var adapter))
                    {
                        adapter.Warmup();
                    }
                }

                Volatile.Write(ref _warmupCompleted, 1);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Background Mutagen warmup encountered an error; lazy fallback will retry on run start.");
            }
        });
    }

    public async Task<CleaningRunReport> ExecuteAsync(
        CleaningQueueRequest request,
        IProgress<CleaningProgressEvent>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (Interlocked.CompareExchange(ref _isRunning, 1, 0) != 0)
        {
            throw new InvalidOperationException("A Cleaning Queue run is already in progress.");
        }

        var runId = Guid.NewGuid();
        var startedAtUtc = _timeProvider.GetUtcNow();
        var deduplicatedSelection = DeduplicatePlugins(request.Plugins);
        var tracker = new CleaningProgressTracker(
            runId,
            request.TargetGame,
            deduplicatedSelection.Count,
            progress,
            _timeProvider);

        var runWarnings = new List<CleaningWarning>();
        var results = new List<PluginCleaningResult>(deduplicatedSelection.Count);
        string? fatalError = null;
        var wasCancelled = false;
        string? backupDirectory = null;
        string? alternateOutputPath = null;

        try
        {
            using var runScope = _scopeFactory.CreateScope();
            var adapter = _adapterRegistry.GetAdapter(request.TargetGame);
            EnsureWarmup(adapter);

            var masterCacheFactory = runScope.ServiceProvider.GetService<IMasterRunCacheFactory>()
                ?? throw new InvalidOperationException(
                    $"No {nameof(IMasterRunCacheFactory)} service is registered in dependency injection.");

            var normalizedDataDir = PathNormalization.TryNormalizeDirectoryPath(request.DataDirectory);
            if (normalizedDataDir is null || !Directory.Exists(normalizedDataDir))
            {
                fatalError = $"Active Data directory '{request.DataDirectory}' does not exist or is invalid.";
                return await CompleteFatalRunAsync(
                    runId, request, request.DataDirectory, startedAtUtc,
                    deduplicatedSelection, results, runWarnings, fatalError, tracker).ConfigureAwait(false);
            }

            tracker.ReportPreFlight("Validating Skip List and storage preconditions...");

            // Fail-closed Skip List verification (blocks both Dry Run and Live Clean if skiplist.json is corrupt).
            try
            {
                _skipListService.EnsureReadyForExecution();
            }
            catch (SkipListCorruptException ex)
            {
                fatalError = ex.Message;
                return await CompleteFatalRunAsync(
                    runId, request, normalizedDataDir, startedAtUtc,
                    deduplicatedSelection, results, runWarnings, fatalError, tracker).ConfigureAwait(false);
            }

            // Storage & disk-space pre-flight validation.
            var storagePreFlight = _pluginCommitService.ValidateRunStoragePreFlight(new RunStoragePreFlightRequest
            {
                TargetGame = request.TargetGame,
                DataDirectory = normalizedDataDir,
                QueuedPlugins = deduplicatedSelection,
                IsDryRun = request.IsDryRun,
                CreateBackup = request.CreateBackup,
                BackupRootOverride = request.BackupRootOverride,
                AlternateOutputDirectory = request.AlternateOutputDirectory,
                AlternateOutputAsZip = request.AlternateOutputAsZip
            });

            if (storagePreFlight.Warnings.Count > 0)
            {
                runWarnings.AddRange(storagePreFlight.Warnings);
            }

            if (!storagePreFlight.IsValid)
            {
                fatalError = string.Join(" ", storagePreFlight.HardErrors);
                return await CompleteFatalRunAsync(
                    runId, request, normalizedDataDir, startedAtUtc,
                    deduplicatedSelection, results, runWarnings, fatalError, tracker).ConfigureAwait(false);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                wasCancelled = true;
                AppendNotRunResults(deduplicatedSelection, results, tracker);
                return await BuildAndReportRunCompletedAsync(
                    runId, request, normalizedDataDir, startedAtUtc,
                    wasCancelled, fatalError: null, backupDirectory: null, alternateOutputPath: null,
                    results, runWarnings, tracker).ConfigureAwait(false);
            }

            // Resolve Load Order snapshot & topologically sort Cleaning Queue.
            tracker.ReportPreFlight(
                "Resolving Load Order and sorting Cleaning Queue...",
                inspectedHeaders: 0,
                totalHeadersToInspect: deduplicatedSelection.Count);

            var loadOrder = _loadOrderResolver.Resolve(new LoadOrderResolutionRequest
            {
                TargetGame = request.TargetGame,
                DataDirectory = normalizedDataDir,
                PluginsTxtPath = request.PluginsTxtPath
            });

            var queuePlan = _queueSorter.Sort(loadOrder, deduplicatedSelection);
            tracker.ReportPreFlight(
                "Pre-flight header inspection complete.",
                inspectedHeaders: deduplicatedSelection.Count,
                totalHeadersToInspect: deduplicatedSelection.Count);

            // Best-effort advisory LOOT metadata snapshot (never blocks cleaning if unavailable).
            LootMetadataSnapshot? lootSnapshot;
            try
            {
                lootSnapshot = await TryLoadLootSnapshotAsync(request.TargetGame, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                wasCancelled = true;
                AppendNotRunResults(deduplicatedSelection, results, tracker);
                return await BuildAndReportRunCompletedAsync(
                    runId, request, normalizedDataDir, startedAtUtc,
                    wasCancelled, fatalError: null, backupDirectory: null, alternateOutputPath: null,
                    results, runWarnings, tracker).ConfigureAwait(false);
            }

            // Build full execution order list for RunStartedProgressEvent (runnable + blockers in plan order).
            var plannedOrder = new List<PluginKey>(queuePlan.ExecutionOrder.Count + queuePlan.Blockers.Count);
            foreach (var blocker in queuePlan.Blockers)
            {
                plannedOrder.Add(blocker.Plugin);
            }

            foreach (var entry in queuePlan.ExecutionOrder)
            {
                plannedOrder.Add(entry.Plugin);
            }

            tracker.TotalPlugins = plannedOrder.Count;
            tracker.ReportRunStarted(plannedOrder, queuePlan.IsReordered);

            // Process pre-flight blockers first (respecting Hard-Blocked / Skip List and StopOnFirstError).
            var failedPlugins = new HashSet<PluginKey>();
            var haltedOnError = false;
            var emittedPluginIndex = 0;

            for (var i = 0; i < queuePlan.Blockers.Count; i++)
            {
                var blocker = queuePlan.Blockers[i];
                var skipEval = _skipListService.Evaluate(request.TargetGame, blocker.Plugin);
                if (skipEval.IsSkipped)
                {
                    var skippedResult = new PluginCleaningResult
                    {
                        Plugin = blocker.Plugin,
                        Status = CleaningStatus.Skipped,
                        SkipReason = skipEval.Reason ?? SkipListEvaluation.HardBlockedMasterReason
                    };
                    results.Add(skippedResult);
                    tracker.ReportPluginCompleted(skippedResult, emittedPluginIndex++);
                    continue;
                }

                if (haltedOnError)
                {
                    var notRunResult = new PluginCleaningResult
                    {
                        Plugin = blocker.Plugin,
                        Status = CleaningStatus.NotRun
                    };
                    results.Add(notRunResult);
                    tracker.ReportPluginCompleted(notRunResult, emittedPluginIndex++, incrementCompleted: false);
                    continue;
                }

                var failedResult = new PluginCleaningResult
                {
                    Plugin = blocker.Plugin,
                    Status = CleaningStatus.Failed,
                    ErrorMessage = blocker.Reason
                };
                failedPlugins.Add(blocker.Plugin);
                results.Add(failedResult);
                tracker.ReportPluginCompleted(failedResult, emittedPluginIndex++);

                if (request.StopOnFirstError)
                {
                    haltedOnError = true;
                }
            }

            if (haltedOnError)
            {
                foreach (var entry in queuePlan.ExecutionOrder)
                {
                    var notRunResult = new PluginCleaningResult
                    {
                        Plugin = entry.Plugin,
                        Status = CleaningStatus.NotRun
                    };
                    results.Add(notRunResult);
                    tracker.ReportPluginCompleted(notRunResult, emittedPluginIndex++, incrementCompleted: false);
                }

                return await BuildAndReportRunCompletedAsync(
                    runId, request, normalizedDataDir, startedAtUtc,
                    wasCancelled: false, fatalError: null, backupDirectory: null, alternateOutputPath: null,
                    results, runWarnings, tracker).ConfigureAwait(false);
            }

            // Prepare run-scoped resources: virtual delegating IFileSystem, spill manager, Master cache, Backup/AltOutput.
            var effectiveOptions = ResolveEffectiveOptions();
            var virtualFs = new VirtualPluginFileSystem();
            var masterFlagsLookup = BuildMasterFlagsLookup(loadOrder);
            var officialBaseMasters = new HashSet<PluginKey>(adapter.Descriptor.OfficialImplicitMasters);

            var dataPathsByPlugin = new Dictionary<PluginKey, string>(loadOrder.Plugins.Count);
            foreach (var loEntry in loadOrder.Plugins)
            {
                dataPathsByPlugin[loEntry.Plugin] = loEntry.FilePath;
            }

            string ResolveLogicalDataPath(PluginKey key)
                => dataPathsByPlugin.TryGetValue(key, out var exactPath)
                    ? exactPath
                    : Path.Combine(normalizedDataDir, key.FileName);

            using var spillManager = _spillBufferManagerFactory.CreateRunManager(runId.ToString("N")[..12]);
            using var masterCache = masterCacheFactory.CreateRunCache(
                adapter,
                virtualFs,
                queuePlan,
                effectiveOptions,
                masterFlagsLookup,
                ResolveLogicalDataPath,
                officialBaseMasters);

            var useAlternateOutput = !request.IsDryRun && !string.IsNullOrWhiteSpace(request.AlternateOutputDirectory);
            using var altOutputSession = useAlternateOutput
                ? _alternateOutputService.BeginRunSession(new AlternateOutputSessionRequest
                {
                    RunId = runId,
                    TargetGame = request.TargetGame,
                    DataDirectory = normalizedDataDir,
                    OutputDirectory = request.AlternateOutputDirectory!,
                    ArchiveAsZip = request.AlternateOutputAsZip
                })
                : null;

            var backupSession = !request.IsDryRun && !useAlternateOutput && request.CreateBackup
                ? _backupService.BeginRunBackupSession(
                    request.TargetGame,
                    normalizedDataDir,
                    runId,
                    request.BackupRootOverride)
                : null;

            // Precompute Dry Run Master remaining dependent counts so chained Dry Run buffers
            // are retained strictly while at least one remaining queued Plugin depends on them.
            var dryRunRemainingDependents = ComputeRemainingDependentCounts(queuePlan.ExecutionOrder);
            var dryRunChainedBuffers = new Dictionary<PluginKey, SpillableBuffer>();
            var sameRunCleanedMasters = new HashSet<PluginKey>();

            try
            {
                for (var idx = 0; idx < queuePlan.ExecutionOrder.Count; idx++)
                {
                    var entry = queuePlan.ExecutionOrder[idx];
                    var pluginIndex = emittedPluginIndex++;

                    // Check halt or pre-start cancellation before starting this Plugin.
                    if (haltedOnError || fatalError is not null || cancellationToken.IsCancellationRequested)
                    {
                        if (cancellationToken.IsCancellationRequested && fatalError is null && !haltedOnError)
                        {
                            wasCancelled = true;
                        }

                        masterCache.MarkPluginSkipped(entry.ExecutionIndex);
                        ReleaseDryRunDependencies(entry, dryRunRemainingDependents, dryRunChainedBuffers, virtualFs, masterCache, ResolveLogicalDataPath);

                        var notRunResult = new PluginCleaningResult
                        {
                            Plugin = entry.Plugin,
                            Status = CleaningStatus.NotRun
                        };
                        results.Add(notRunResult);
                        tracker.ReportPluginCompleted(notRunResult, pluginIndex, incrementCompleted: false);
                        continue;
                    }

                    // 1. Hard-Blocked Masters & Skip List check.
                    var skipEval = _skipListService.Evaluate(request.TargetGame, entry.Plugin);
                    if (skipEval.IsSkipped)
                    {
                        masterCache.MarkPluginSkipped(entry.ExecutionIndex);
                        ReleaseDryRunDependencies(entry, dryRunRemainingDependents, dryRunChainedBuffers, virtualFs, masterCache, ResolveLogicalDataPath);

                        var skippedResult = new PluginCleaningResult
                        {
                            Plugin = entry.Plugin,
                            Status = CleaningStatus.Skipped,
                            SkipReason = skipEval.Reason ?? SkipListEvaluation.HardBlockedMasterReason
                        };
                        results.Add(skippedResult);
                        tracker.ReportPluginCompleted(skippedResult, pluginIndex);
                        continue;
                    }

                    // 2. Auto-skip dependents of failed prerequisite Masters.
                    if (TryFindFailedPrerequisiteMaster(entry, failedPlugins, out var failedMaster))
                    {
                        masterCache.MarkPluginSkipped(entry.ExecutionIndex);
                        ReleaseDryRunDependencies(entry, dryRunRemainingDependents, dryRunChainedBuffers, virtualFs, masterCache, ResolveLogicalDataPath);

                        var skippedResult = new PluginCleaningResult
                        {
                            Plugin = entry.Plugin,
                            Status = CleaningStatus.Skipped,
                            SkipReason = $"Prerequisite Master failed: {failedMaster.FileName}"
                        };
                        results.Add(skippedResult);
                        tracker.ReportPluginCompleted(skippedResult, pluginIndex);
                        continue;
                    }

                    var pluginStopwatch = Stopwatch.StartNew();
                    var targetLogicalPath = ResolveLogicalDataPath(entry.Plugin);

                    // 3. Optional LOOT KnownClean pre-clean skip (and pre-clean CRC-32 capture).
                    uint? preCleanCrc32 = null;
                    var preCleanLootStatus = LootCleaningStatus.Unknown;
                    try
                    {
                        if (lootSnapshot is not null)
                        {
                            var lootEval = await _lootMetadataService.EvaluatePluginAsync(
                                lootSnapshot,
                                entry.Plugin,
                                targetLogicalPath,
                                alwaysComputeCrc: true,
                                cancellationToken).ConfigureAwait(false);
                            preCleanCrc32 = lootEval.ComputedCrc32;
                            preCleanLootStatus = lootEval.Status;

                            if (request.SkipLootVerifiedClean && lootEval.Status == LootCleaningStatus.KnownClean)
                            {
                                masterCache.MarkPluginSkipped(entry.ExecutionIndex);
                                ReleaseDryRunDependencies(entry, dryRunRemainingDependents, dryRunChainedBuffers, virtualFs, masterCache, ResolveLogicalDataPath);

                                var lootSkippedResult = new PluginCleaningResult
                                {
                                    Plugin = entry.Plugin,
                                    Status = CleaningStatus.Skipped,
                                    SkipReason = "Verified clean by LOOT",
                                    PreCleanCrc32 = preCleanCrc32,
                                    PostCleanCrc32 = preCleanCrc32,
                                    LootStatus = LootCleaningStatus.KnownClean,
                                    Duration = pluginStopwatch.Elapsed
                                };
                                results.Add(lootSkippedResult);
                                tracker.ReportPluginCompleted(lootSkippedResult, pluginIndex);
                                continue;
                            }
                        }
                        else
                        {
                            preCleanCrc32 = await _crc32Hasher.ComputeCrc32Async(
                                targetLogicalPath,
                                bypassCache: true,
                                cancellationToken).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        wasCancelled = true;
                        masterCache.MarkPluginSkipped(entry.ExecutionIndex);
                        ReleaseDryRunDependencies(entry, dryRunRemainingDependents, dryRunChainedBuffers, virtualFs, masterCache, ResolveLogicalDataPath);

                        var notRunResult = new PluginCleaningResult
                        {
                            Plugin = entry.Plugin,
                            Status = CleaningStatus.NotRun
                        };
                        results.Add(notRunResult);
                        tracker.ReportPluginCompleted(notRunResult, pluginIndex, incrementCompleted: false);
                        continue;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        failedPlugins.Add(entry.Plugin);
                        masterCache.MarkPluginCompleted(entry.ExecutionIndex);
                        ReleaseDryRunDependencies(entry, dryRunRemainingDependents, dryRunChainedBuffers, virtualFs, masterCache, ResolveLogicalDataPath);

                        var ioFailResult = new PluginCleaningResult
                        {
                            Plugin = entry.Plugin,
                            Status = CleaningStatus.Failed,
                            ErrorMessage = $"Failed to read Plugin '{entry.Plugin.FileName}': {ex.Message}",
                            Duration = pluginStopwatch.Elapsed
                        };
                        results.Add(ioFailResult);
                        tracker.ReportPluginCompleted(ioFailResult, pluginIndex);
                        if (request.StopOnFirstError)
                        {
                            haltedOnError = true;
                        }

                        continue;
                    }

                    // 4. Execute the 3-pass QAC cleaning pipeline for this Plugin.
                    tracker.ReportPluginStarted(entry.Plugin, pluginIndex);

                    PluginCleaningResult pluginResult;
                    try
                    {
                        pluginResult = await CleanSinglePluginAsync(
                            request,
                            normalizedDataDir,
                            adapter,
                            entry,
                            pluginIndex,
                            targetLogicalPath,
                            preCleanCrc32,
                            preCleanLootStatus,
                            lootSnapshot,
                            virtualFs,
                            spillManager,
                            masterCache,
                            masterFlagsLookup,
                            backupSession,
                            altOutputSession,
                            sameRunCleanedMasters,
                            dryRunRemainingDependents,
                            dryRunChainedBuffers,
                            tracker,
                            pluginStopwatch,
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        wasCancelled = true;
                        pluginResult = new PluginCleaningResult
                        {
                            Plugin = entry.Plugin,
                            Status = CleaningStatus.Cancelled,
                            PreCleanCrc32 = preCleanCrc32,
                            LootStatus = preCleanLootStatus,
                            Duration = pluginStopwatch.Elapsed
                        };
                    }
                    catch (TempSpillFatalIOException ex)
                    {
                        fatalError = ex.Message;
                        failedPlugins.Add(entry.Plugin);
                        pluginResult = new PluginCleaningResult
                        {
                            Plugin = entry.Plugin,
                            Status = CleaningStatus.Failed,
                            PreCleanCrc32 = preCleanCrc32,
                            LootStatus = preCleanLootStatus,
                            ErrorMessage = ex.Message,
                            Duration = pluginStopwatch.Elapsed
                        };
                    }
                    catch (OutOfMemoryException ex)
                    {
                        _logger.LogError(ex, "Out of memory while cleaning '{Plugin}'. Flushing Master cache for recovery.", entry.Plugin.FileName);
                        masterCache.FlushAllForOutOfMemoryRecovery();
                        failedPlugins.Add(entry.Plugin);
                        pluginResult = new PluginCleaningResult
                        {
                            Plugin = entry.Plugin,
                            Status = CleaningStatus.Failed,
                            PreCleanCrc32 = preCleanCrc32,
                            LootStatus = preCleanLootStatus,
                            ErrorMessage = $"Out of memory while cleaning '{entry.Plugin.FileName}': {ex.Message}",
                            Duration = pluginStopwatch.Elapsed
                        };

                        if (request.StopOnFirstError)
                        {
                            haltedOnError = true;
                        }
                    }
                    catch (Exception ex) when (ex is PluginStructuralCorruptionException
                        or IOException
                        or UnauthorizedAccessException
                        or InvalidDataException
                        or OverflowException)
                    {
                        _logger.LogError(ex, "Cleaning failed for '{Plugin}'.", entry.Plugin.FileName);
                        failedPlugins.Add(entry.Plugin);
                        pluginResult = new PluginCleaningResult
                        {
                            Plugin = entry.Plugin,
                            Status = CleaningStatus.Failed,
                            PreCleanCrc32 = preCleanCrc32,
                            LootStatus = preCleanLootStatus,
                            ErrorMessage = ex.Message,
                            Duration = pluginStopwatch.Elapsed
                        };

                        if (request.StopOnFirstError)
                        {
                            haltedOnError = true;
                        }
                    }
                    finally
                    {
                        masterCache.MarkPluginCompleted(entry.ExecutionIndex);
                        ReleaseDryRunDependencies(entry, dryRunRemainingDependents, dryRunChainedBuffers, virtualFs, masterCache, ResolveLogicalDataPath);
                    }

                    if (pluginResult.Status == CleaningStatus.Failed)
                    {
                        failedPlugins.Add(entry.Plugin);
                        if (request.StopOnFirstError)
                        {
                            haltedOnError = true;
                        }
                    }

                    results.Add(pluginResult);
                    tracker.ReportPluginCompleted(
                        pluginResult,
                        pluginIndex,
                        incrementCompleted: pluginResult.Status is not (CleaningStatus.Cancelled or CleaningStatus.NotRun));
                }

                // Finalize Alternate Output session (e.g. packaging flat-root .zip when enabled).
                if (altOutputSession is not null)
                {
                    try
                    {
                        var finalizeResult = await altOutputSession.FinalizeAsync(CancellationToken.None).ConfigureAwait(false);
                        alternateOutputPath = finalizeResult.ArchiveFilePath ?? finalizeResult.OutputDirectory;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        fatalError ??= $"Failed to finalize Alternate Output Directory: {ex.Message}";
                        runWarnings.Add(new CleaningWarning(
                            CleaningWarningCategory.General,
                            $"Failed to finalize Alternate Output Directory '{altOutputSession.OutputDirectory}': {ex.Message}"));
                    }
                }

                if (backupSession is { HasCommittedBackups: true })
                {
                    backupDirectory = backupSession.RunDirectoryPath;
                }
            }
            finally
            {
                // Dispose any remaining Dry Run chained Master buffers (e.g. on cancellation or early abort).
                foreach (var (masterKey, buffer) in dryRunChainedBuffers)
                {
                    masterCache.InvalidateMaster(masterKey);
                    virtualFs.RemoveOverlay(ResolveLogicalDataPath(masterKey));
                    buffer.Dispose();
                }

                dryRunChainedBuffers.Clear();
                masterCache.CompleteRun();
            }

            return await BuildAndReportRunCompletedAsync(
                runId,
                request,
                normalizedDataDir,
                startedAtUtc,
                wasCancelled,
                fatalError,
                backupDirectory,
                alternateOutputPath,
                results,
                runWarnings,
                tracker).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _isRunning, 0);
        }
    }

    private async Task<PluginCleaningResult> CleanSinglePluginAsync(
        CleaningQueueRequest request,
        string normalizedDataDir,
        IGameCleaningAdapter adapter,
        CleaningQueuePlanEntry entry,
        int pluginIndex,
        string targetLogicalPath,
        uint? preCleanCrc32,
        LootCleaningStatus preCleanLootStatus,
        LootMetadataSnapshot? lootSnapshot,
        VirtualPluginFileSystem virtualFs,
        IRunSpillBufferManager spillManager,
        IMasterRunCache masterCache,
        IReadOnlyCache<IModMasterStyledGetter, ModKey> masterFlagsLookup,
        IRunBackupSession? backupSession,
        IAlternateOutputSession? altOutputSession,
        HashSet<PluginKey> sameRunCleanedMasters,
        Dictionary<PluginKey, int> dryRunRemainingDependents,
        Dictionary<PluginKey, SpillableBuffer> dryRunChainedBuffers,
        CleaningProgressTracker tracker,
        Stopwatch pluginStopwatch,
        CancellationToken cancellationToken)
    {
        var plugin = entry.Plugin;
        var targetModKey = plugin.ToModKey();
        var release = adapter.DefaultGameRelease;
        var constants = GameConstants.Get(release);

        var findings = new List<CleaningFinding>();
        var warnings = new List<CleaningWarning>();
        var modifiedWorldspaceIdentities = new HashSet<RecordIdentity>();
        var reportedDeletedNavmeshes = new HashSet<PluginFormKey>();
        var reportedUdrWarnings = new HashSet<PluginFormKey>();
        var reportedRecordWarnings = new HashSet<PluginFormKey>();

        var totalItmCount = 0;
        var totalUdrCount = 0;
        var totalDeletedNavmeshCount = 0;
        var totalEmptyGroupsRemoved = 0;
        var passesExecuted = 0;
        var anyEffectiveChanges = false;

        SpillableBuffer? currentPassBuffer = null;
        SpillableBuffer? finalizedBuffer = null;
        var transferredDryRunOwnership = false;

        // Pin active Plugin's ordered transitive Masters across Passes 1-3.
        IPluginMasterScope? pluginScope = null;
        try
        {
            if (entry.TransitiveMasterClosure.OrderedMasters.Count > 0)
            {
                var loadedMasterCount = 0;
                var totalMasters = entry.TransitiveMasterClosure.OrderedMasters.Count;
                pluginScope = masterCache.AcquirePluginScope(
                    entry.ExecutionIndex,
                    onLoadingMaster: masterKey =>
                    {
                        loadedMasterCount++;
                        tracker.ReportPhaseTransition(
                            plugin,
                            pluginIndex,
                            CleaningPhase.LoadingMasters,
                            passNumber: 1,
                            processed: loadedMasterCount,
                            total: totalMasters,
                            isIndeterminate: true,
                            detail: $"Loading Master {masterKey.FileName}...");
                    },
                    cancellationToken);
            }
            else
            {
                pluginScope = masterCache.AcquirePluginScope(entry.ExecutionIndex, onLoadingMaster: null, cancellationToken);
            }

            // Up to 3 UDR-before-ITM convergence passes.
            for (var pass = 1; pass <= MaxConvergencePasses; pass++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                tracker.ReportPhaseTransition(
                    plugin,
                    pluginIndex,
                    CleaningPhase.ScanningFrame,
                    passNumber: pass,
                    detail: $"Scanning binary framing (Pass {pass})...");

                PluginFrameIndex frameIndex;
                IReadOnlySeparatedMasterPackage targetMasterRefs;
                using (var scanStream = OpenCurrentPassReadStream(virtualFs, targetLogicalPath, currentPassBuffer))
                {
                    frameIndex = _frameScanner.Scan(scanStream, plugin, request.TargetGame, cancellationToken);
                    targetMasterRefs = BuildMasterPackageFromStream(scanStream, targetModKey, constants, masterFlagsLookup);
                }

                // Zero declared Masters: no overrides exist, but still check for deleted NAVMs on Pass 1.
                var declaredMasterSet = new HashSet<PluginKey>(frameIndex.Header.DeclaredMasters);
                var totalRecords = frameIndex.Records.Count;
                tracker.ReportPhaseTransition(
                    plugin,
                    pluginIndex,
                    CleaningPhase.AnalyzingPass,
                    passNumber: pass,
                    processed: 0,
                    total: totalRecords,
                    detail: $"Analyzing Pass {pass}...");

                var passDeletedRecordIndices = new HashSet<int>();
                var passReplacedRecords = new Dictionary<int, ReadOnlyMemory<byte>>();
                var passUdrRepairedIndices = new HashSet<int>();

                var groupHasDescendantRecords = ComputeGroupHasDescendantRecords(frameIndex);
                var recordsByTopGroup = BucketRecordsByTopLevelGroup(frameIndex);

                IStringsFolderLookup? targetStringsLookup = frameIndex.Header.IsLocalized
                    ? StringsFolderLookupOverlay.TypicalFactory(release, targetModKey, normalizedDataDir, null, virtualFs)
                    : null;

                var targetRecordInfoCache = new RecordTypeInfoCacheReader(
                    () => new MutagenBinaryReadStream(
                        virtualFs.File.OpenRead(targetLogicalPath),
                        new ParsingMeta(constants, targetModKey, targetMasterRefs)),
                    targetModKey,
                    pluginScope.ScopedLinkCache);

                var processedRecords = 0;
                var checkCounter = 0;

                using (var targetSourceStream = OpenCurrentPassReadStream(virtualFs, targetLogicalPath, currentPassBuffer))
                using (var targetOverlay = adapter.OpenMasterOverlay(
                    new ModPath(targetModKey, targetLogicalPath),
                    new BinaryReadParameters
                    {
                        FileSystem = virtualFs,
                        LinkCache = pluginScope.ScopedLinkCache,
                        MasterFlagsLookup = masterFlagsLookup
                    }))
                {
                    // Stream strictly ONE top-level GRUP at a time so at most one target GRUP byte[] is live at once.
                    foreach (var topGroup in frameIndex.Groups)
                    {
                        if (!topGroup.IsTopLevel || string.IsNullOrEmpty(topGroup.TopLevelSignature))
                        {
                            continue;
                        }

                        var topSignature = topGroup.TopLevelSignature;
                        if (!recordsByTopGroup.TryGetValue(topGroup.Index, out var groupRecords) || groupRecords.Count == 0)
                        {
                            continue;
                        }

                        var topGrupRecordType = new RecordType(topSignature);
                        var isWorldspaceTopGroup = topSignature.Equals("WRLD", StringComparison.Ordinal);

                        // Fast-path skip: if no record in this top-level GRUP is deleted, an override,
                        // or EditorID-chained (GMST/DFOB), skip materializing this GRUP's byte[] entirely.
                        if (!GroupNeedsAnalysis(groupRecords, adapter))
                        {
                            processedRecords += groupRecords.Count;
                            tracker.ReportIntraPhaseProgress(
                                plugin,
                                pluginIndex,
                                CleaningPhase.AnalyzingPass,
                                pass,
                                processedRecords,
                                totalRecords);
                            continue;
                        }

                        // Materialize non-NAVM records for ONLY this single top-level GRUP.
                        var groupRecordMap = MaterializeSingleTopLevelGroup(
                            adapter,
                            targetOverlay,
                            topSignature,
                            out var groupHadEnumerationError);

                        // Step A: UDR repairs & deleted NAVM detection (UDR-before-ITM!).
                        for (var rIdx = 0; rIdx < groupRecords.Count; rIdx++)
                        {
                            if ((++checkCounter & AnalysisCancellationBitmask) == 0)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                tracker.ReportIntraPhaseProgress(
                                    plugin,
                                    pluginIndex,
                                    CleaningPhase.AnalyzingPass,
                                    pass,
                                    processedRecords,
                                    totalRecords);
                            }

                            var rec = groupRecords[rIdx];
                            if (!rec.IsDeleted)
                            {
                                continue;
                            }

                            // Orthogonal deleted NAVM reporting (never modified).
                            if (rec.Identity.Signature.Equals("NAVM", StringComparison.Ordinal))
                            {
                                if (reportedDeletedNavmeshes.Add(rec.FormKey)
                                    && adapter.TryReportDeletedNavmesh(
                                        rec.Identity,
                                        isDeleted: true,
                                        pass,
                                        out var navFinding,
                                        out var navWarning))
                                {
                                    findings.Add(navFinding);
                                    warnings.Add(navWarning);
                                    totalDeletedNavmeshCount++;
                                }

                                continue;
                            }

                            if (!adapter.IsUdrEligibleSignature(rec.Identity.Signature))
                            {
                                continue;
                            }

                            // Cooperative cancellation checkpoint before every UDR serialization.
                            cancellationToken.ThrowIfCancellationRequested();

                            var formKey = rec.Identity.ToFormKey();
                            if (!rec.IsOverride || formKey.ModKey == targetModKey)
                            {
                                if (reportedUdrWarnings.Add(rec.FormKey))
                                {
                                    warnings.Add(new CleaningWarning(
                                        CleaningWarningCategory.UnundeletableUdr,
                                        $"Deleted reference {rec.Identity.DisplayLabel} is injected/defined by '{plugin.FileName}' and cannot be undeleted.",
                                        rec.Identity,
                                        pass));
                                }

                                continue;
                            }

                            if (!TryGetTargetRecordGetter(
                                adapter,
                                rec,
                                formKey,
                                groupRecordMap,
                                targetSourceStream,
                                targetModKey,
                                release,
                                targetMasterRefs,
                                pluginScope.ScopedLinkCache,
                                targetStringsLookup,
                                targetRecordInfoCache,
                                frameIndex.Header.HeaderVersion,
                                inWorldspace: isWorldspaceTopGroup && !rec.Identity.Signature.Equals("WRLD", StringComparison.Ordinal),
                                out var deletedRecordGetter,
                                out var parseWarning))
                            {
                                if (parseWarning is not null && reportedUdrWarnings.Add(rec.FormKey))
                                {
                                    warnings.Add(parseWarning with { PassNumber = pass });
                                }

                                continue;
                            }

                            if (!adapter.TryGetMajorRecordGetterType(rec.Identity.Signature, out var refGetterType))
                            {
                                continue;
                            }

                            // Select winning non-deleted, non-partial override strictly among direct MASTs,
                            // falling back to originating Master (matching TES5Edit SetIsDeleted(False)).
                            MasterOverrideRecord? winningMaster = null;
                            RawRecordValidationSlice? winningMasterSlice = null;
                            if (pluginScope.TryResolveMasterOverrideChain(formKey, refGetterType, out var refMasterChain)
                                && refMasterChain.Count > 0)
                            {
                                winningMaster = SelectWinningUdrMaster(refMasterChain, declaredMasterSet);
                                if (winningMaster is not null)
                                {
                                    pluginScope.TryReadMasterRawRecordSlice(
                                        winningMaster.SourcePlugin,
                                        winningMaster.Record.FormKey,
                                        topGrupRecordType,
                                        out winningMasterSlice,
                                        winningMaster.SourcePlugin == refMasterChain[0].SourcePlugin
                                            ? ValidationSliceRole.OriginatingMaster
                                            : ValidationSliceRole.IntermediateMaster,
                                        cancellationToken);
                                }
                            }

                            var isDeletedPersistent = rec.IsPersistent
                                || frameIndex.Groups[rec.ParentGroupIndex].GroupType == PluginGroupType.CellPersistentChildren;

                            var udrContext = new UdrRepairContext(
                                TargetModKey: targetModKey,
                                TargetMasterReferences: targetMasterRefs,
                                IsTargetLocalized: frameIndex.Header.IsLocalized,
                                IsDeletedRecordPersistent: isDeletedPersistent,
                                WinningMasterValidationSlice: winningMasterSlice,
                                TargetModHeaderVersion: frameIndex.Header.HeaderVersion,
                                TargetFormVersion: frameIndex.Header.FormVersion,
                                PassNumber: pass);

                            var udrOutcome = adapter.TryRepairUdr(
                                deletedRecordGetter,
                                winningMaster?.Record,
                                pluginScope.ScopedLinkCache,
                                udrContext,
                                out var repairedBytes);

                            if (udrOutcome.Status == UdrRepairStatus.Repaired && !repairedBytes.IsEmpty)
                            {
                                passReplacedRecords[rec.Index] = repairedBytes;
                                passUdrRepairedIndices.Add(rec.Index);
                                totalUdrCount++;
                                findings.Add(new CleaningFinding(
                                    CleaningFindingCategory.Udr,
                                    pass,
                                    EnrichIdentity(rec.Identity, deletedRecordGetter.EditorID),
                                    CleaningFindingAction.UndeletedAndDisabled));

                                if (isWorldspaceTopGroup)
                                {
                                    TrackModifiedWorldspace(frameIndex, rec.ParentGroupIndex, modifiedWorldspaceIdentities);
                                }
                            }
                            else if (udrOutcome.Status == UdrRepairStatus.SkippedWithWarning
                                && udrOutcome.Warning is not null
                                && reportedUdrWarnings.Add(rec.FormKey))
                            {
                                warnings.Add(udrOutcome.Warning with { PassNumber = pass });
                            }
                        }

                        // Step B: ITM evaluation (after UDR, skipping UDR-repaired records & non-empty containers).
                        if (declaredMasterSet.Count > 0)
                        {
                            for (var rIdx = 0; rIdx < groupRecords.Count; rIdx++)
                            {
                                processedRecords++;
                                if ((++checkCounter & AnalysisCancellationBitmask) == 0)
                                {
                                    cancellationToken.ThrowIfCancellationRequested();
                                    tracker.ReportIntraPhaseProgress(
                                        plugin,
                                        pluginIndex,
                                        CleaningPhase.AnalyzingPass,
                                        pass,
                                        processedRecords,
                                        totalRecords);
                                }

                                var rec = groupRecords[rIdx];
                                if (passUdrRepairedIndices.Contains(rec.Index))
                                {
                                    continue;
                                }

                                var sig = rec.Identity.Signature;
                                if (sig.Equals("NAVI", StringComparison.Ordinal) || sig.Equals("TES4", StringComparison.Ordinal))
                                {
                                    continue;
                                }

                                if (sig.Equals("NAVM", StringComparison.Ordinal) && rec.IsDeleted)
                                {
                                    continue;
                                }

                                // Never remove a container record (CELL/WRLD/DIAL/QUST) whose child GRUP still has live records.
                                if (rec.ChildGroupIndex is { } childGroupIndex && groupHasDescendantRecords[childGroupIndex])
                                {
                                    continue;
                                }

                                var usesEditorIdChaining = adapter.UsesEditorIdChaining(sig);
                                if (!rec.IsOverride && !usesEditorIdChaining)
                                {
                                    continue;
                                }

                                var formKey = rec.Identity.ToFormKey();
                                var isNavm = sig.Equals("NAVM", StringComparison.Ordinal);
                                var recordInWorldspace = isWorldspaceTopGroup && !sig.Equals("WRLD", StringComparison.Ordinal);

                                RawRecordValidationSlice? preReadTargetSlice = null;
                                IMajorRecordGetter targetRecord;
                                if (isNavm)
                                {
                                    // Always materialize NAVM from raw slice (bypassing CellBinaryOverlay.CustomEnd).
                                    preReadTargetSlice = BuildTargetValidationSlice(
                                        targetSourceStream,
                                        rec,
                                        targetModKey,
                                        release,
                                        targetMasterRefs,
                                        pluginScope.ScopedLinkCache,
                                        targetStringsLookup,
                                        targetRecordInfoCache,
                                        frameIndex.Header.HeaderVersion,
                                        recordInWorldspace);

                                    if (!TryMaterializeNavmOrSliceRecord(
                                        adapter,
                                        sig,
                                        preReadTargetSlice,
                                        rec.Identity,
                                        out var navmTarget,
                                        out var navmTargetWarning))
                                    {
                                        if (navmTargetWarning is not null && reportedRecordWarnings.Add(rec.FormKey))
                                        {
                                            warnings.Add(navmTargetWarning with { PassNumber = pass });
                                        }

                                        continue;
                                    }

                                    targetRecord = navmTarget;
                                }
                                else if (!TryGetTargetRecordGetter(
                                    adapter,
                                    rec,
                                    formKey,
                                    groupRecordMap,
                                    targetSourceStream,
                                    targetModKey,
                                    release,
                                    targetMasterRefs,
                                    pluginScope.ScopedLinkCache,
                                    targetStringsLookup,
                                    targetRecordInfoCache,
                                    frameIndex.Header.HeaderVersion,
                                    recordInWorldspace,
                                    out targetRecord!,
                                    out var targetParseWarning))
                                {
                                    if (targetParseWarning is not null && reportedRecordWarnings.Add(rec.FormKey))
                                    {
                                        warnings.Add(targetParseWarning with { PassNumber = pass });
                                    }

                                    continue;
                                }

                                // Resolve Master override chain.
                                IReadOnlyList<SemanticChainEntry> masterChainEntries;
                                IReadOnlyList<RawRecordValidationSlice>? preReadMasterSlices = null;
                                ModKey originatingMasterModKey;
                                IMajorRecordGetter? targetParentRecord = null;

                                if (isNavm)
                                {
                                    if (!TryResolveNavmMasterChain(
                                        adapter,
                                        pluginScope,
                                        formKey,
                                        topGrupRecordType,
                                        rec.Identity,
                                        cancellationToken,
                                        out masterChainEntries,
                                        out preReadMasterSlices,
                                        out originatingMasterModKey,
                                        out var navmMasterWarning))
                                    {
                                        if (navmMasterWarning is not null && reportedRecordWarnings.Add(rec.FormKey))
                                        {
                                            warnings.Add(navmMasterWarning with { PassNumber = pass });
                                        }

                                        continue;
                                    }
                                }
                                else
                                {
                                    if (!adapter.TryGetMajorRecordGetterType(sig, out var getterType))
                                    {
                                        continue;
                                    }

                                    IReadOnlyList<MasterOverrideRecord> resolvedMasters;
                                    if (usesEditorIdChaining && !string.IsNullOrEmpty(targetRecord.EditorID))
                                    {
                                        if (!pluginScope.TryResolveMasterOverrideChainByEditorId(
                                            targetRecord.EditorID,
                                            getterType,
                                            out resolvedMasters)
                                            || resolvedMasters.Count == 0)
                                        {
                                            if (!pluginScope.TryResolveMasterOverrideChain(formKey, getterType, out resolvedMasters)
                                                || resolvedMasters.Count == 0)
                                            {
                                                continue;
                                            }
                                        }
                                    }
                                    else if (!pluginScope.TryResolveMasterOverrideChain(formKey, getterType, out resolvedMasters)
                                        || resolvedMasters.Count == 0)
                                    {
                                        continue;
                                    }

                                    originatingMasterModKey = resolvedMasters[0].SourceModKey;

                                    // For INFO records, resolve parent DIAL on target and masters so Skyrim FillPNAM
                                    // has exact per-file TopicChildren INFO ordering (TES5Edit wbImplementation.pas:28248).
                                    Dictionary<ModKey, IMajorRecordGetter>? masterParentRecordsByMod = null;
                                    if (sig.Equals("INFO", StringComparison.Ordinal)
                                        && frameIndex.Groups[rec.ParentGroupIndex] is { GroupType: PluginGroupType.TopicChildren, ParentRecordIndex: { } parentDialIdx })
                                    {
                                        var parentDialFormKey = frameIndex.Records[parentDialIdx].Identity.ToFormKey();
                                        groupRecordMap.TryGetValue(parentDialFormKey, out targetParentRecord);
                                        if (adapter.TryGetMajorRecordGetterType("DIAL", out var dialGetterType)
                                            && pluginScope.TryResolveMasterOverrideChain(parentDialFormKey, dialGetterType, out var masterDials))
                                        {
                                            masterParentRecordsByMod = new Dictionary<ModKey, IMajorRecordGetter>(masterDials.Count);
                                            for (var d = 0; d < masterDials.Count; d++)
                                            {
                                                masterParentRecordsByMod[masterDials[d].SourceModKey] = masterDials[d].Record;
                                            }
                                        }
                                    }

                                    var entries = new SemanticChainEntry[resolvedMasters.Count];
                                    for (var m = 0; m < resolvedMasters.Count; m++)
                                    {
                                        var mr = resolvedMasters[m];
                                        IMajorRecordGetter? masterParent = null;
                                        masterParentRecordsByMod?.TryGetValue(mr.SourceModKey, out masterParent);
                                        entries[m] = new SemanticChainEntry(
                                            mr.Record,
                                            mr.SourceModKey,
                                            mr.MasterReferences,
                                            ParentRecord: masterParent);
                                    }

                                    masterChainEntries = entries;
                                }

                                if (masterChainEntries.Count == 0)
                                {
                                    continue;
                                }

                                var isInjected = !usesEditorIdChaining && originatingMasterModKey != formKey.ModKey;
                                if (isInjected)
                                {
                                    continue;
                                }

                                var targetEntry = new SemanticChainEntry(
                                    targetRecord,
                                    targetModKey,
                                    targetMasterRefs,
                                    ParentRecord: targetParentRecord);

                                SemanticItmEvaluationResult evalResult;
                                try
                                {
                                    evalResult = adapter.EvaluateSemanticItm(
                                        targetEntry,
                                        masterChainEntries,
                                        pluginScope.ScopedLinkCache,
                                        isInjectedOverride: isInjected);
                                }
                                catch (Exception ex) when (IsRecoverableRecordException(ex))
                                {
                                    if (reportedRecordWarnings.Add(rec.FormKey))
                                    {
                                        warnings.Add(new CleaningWarning(
                                            CleaningWarningCategory.RecordParseSkipped,
                                            $"Preserved {rec.Identity.DisplayLabel}: isolated semantic evaluation error ({ex.GetType().Name}).",
                                            EnrichIdentity(rec.Identity, targetRecord.EditorID),
                                            pass,
                                            ex.Message));
                                    }

                                    continue;
                                }

                                if (!evalResult.IsItm)
                                {
                                    if (evalResult.Warning is not null && reportedRecordWarnings.Add(rec.FormKey))
                                    {
                                        warnings.Add(evalResult.Warning with { PassNumber = pass });
                                    }

                                    continue;
                                }

                                // Candidate-ITM-only dual-side ThrowOnUnknown = true binary validation!
                                cancellationToken.ThrowIfCancellationRequested();

                                var validationSlices = new List<RawRecordValidationSlice>(masterChainEntries.Count + 1);
                                var targetSlice = preReadTargetSlice ?? BuildTargetValidationSlice(
                                    targetSourceStream,
                                    rec,
                                    targetModKey,
                                    release,
                                    targetMasterRefs,
                                    pluginScope.ScopedLinkCache,
                                    targetStringsLookup,
                                    targetRecordInfoCache,
                                    frameIndex.Header.HeaderVersion,
                                    recordInWorldspace);
                                validationSlices.Add(targetSlice);

                                RawRecordValidationSlice?[]? masterSlicesByIndex = null;
                                if (preReadMasterSlices is not null)
                                {
                                    validationSlices.AddRange(preReadMasterSlices);
                                }
                                else
                                {
                                    masterSlicesByIndex = new RawRecordValidationSlice?[masterChainEntries.Count];
                                    for (var m = 0; m < masterChainEntries.Count; m++)
                                    {
                                        var masterEntry = masterChainEntries[m];
                                        var role = m == 0
                                            ? ValidationSliceRole.OriginatingMaster
                                            : ValidationSliceRole.IntermediateMaster;
                                        if (pluginScope.TryReadMasterRawRecordSlice(
                                            masterEntry.SourceModKey.ToPluginKey(),
                                            masterEntry.Record.FormKey,
                                            topGrupRecordType,
                                            out var masterSlice,
                                            role,
                                            cancellationToken))
                                        {
                                            validationSlices.Add(masterSlice);
                                            masterSlicesByIndex[m] = masterSlice;
                                        }
                                    }
                                }

                                var validation = _unknownSubrecordValidator.Validate(targetRecord, validationSlices);
                                if (!validation.IsSafeToRemove)
                                {
                                    if (validation.Warning is not null && reportedRecordWarnings.Add(rec.FormKey))
                                    {
                                        warnings.Add(validation.Warning with { PassNumber = pass });
                                    }

                                    continue;
                                }

                                // Re-evaluate candidate ITM with raw ValidationSlices attached so Mutagen binary-loss
                                // workarounds (e.g., FO4 NPC_ AIDT unknown bytes, SSE QUST alias COCT) eliminate false positives.
                                if (preReadTargetSlice is null && masterSlicesByIndex is not null)
                                {
                                    var enrichedTargetEntry = targetEntry with { ValidationSlice = targetSlice };
                                    var enrichedMasterEntries = new SemanticChainEntry[masterChainEntries.Count];
                                    for (var m = 0; m < masterChainEntries.Count; m++)
                                    {
                                        enrichedMasterEntries[m] = masterChainEntries[m] with { ValidationSlice = masterSlicesByIndex[m] };
                                    }

                                    try
                                    {
                                        var sliceEvalResult = adapter.EvaluateSemanticItm(
                                            enrichedTargetEntry,
                                            enrichedMasterEntries,
                                            pluginScope.ScopedLinkCache,
                                            isInjectedOverride: isInjected);
                                        if (!sliceEvalResult.IsItm)
                                        {
                                            if (sliceEvalResult.Warning is not null && reportedRecordWarnings.Add(rec.FormKey))
                                            {
                                                warnings.Add(sliceEvalResult.Warning with { PassNumber = pass });
                                            }

                                            continue;
                                        }
                                    }
                                    catch (Exception ex) when (IsRecoverableRecordException(ex))
                                    {
                                        if (reportedRecordWarnings.Add(rec.FormKey))
                                        {
                                            warnings.Add(new CleaningWarning(
                                                CleaningWarningCategory.RecordParseSkipped,
                                                $"Preserved {rec.Identity.DisplayLabel}: isolated slice semantic evaluation error ({ex.GetType().Name}).",
                                                EnrichIdentity(rec.Identity, targetRecord.EditorID),
                                                pass,
                                                ex.Message));
                                        }

                                        continue;
                                    }
                                }

                                // Confirmed ITM!
                                passDeletedRecordIndices.Add(rec.Index);
                                totalItmCount++;
                                findings.Add(new CleaningFinding(
                                    CleaningFindingCategory.Itm,
                                    pass,
                                    EnrichIdentity(rec.Identity, targetRecord.EditorID),
                                    CleaningFindingAction.Removed));

                                if (isWorldspaceTopGroup)
                                {
                                    TrackModifiedWorldspace(frameIndex, rec.ParentGroupIndex, modifiedWorldspaceIdentities);
                                }
                            }
                        }
                        else
                        {
                            processedRecords += groupRecords.Count;
                        }

                        _ = groupHadEnumerationError;
                    }
                }

                // Exact final tick at AnalyzingPass completion.
                tracker.ReportIntraPhaseProgress(
                    plugin,
                    pluginIndex,
                    CleaningPhase.AnalyzingPass,
                    pass,
                    totalRecords,
                    totalRecords,
                    forceFinalTick: true);

                // Plan surgical patch for this pass (FinalizeHeaders: false; finalization runs once after convergence).
                tracker.ReportPhaseTransition(
                    plugin,
                    pluginIndex,
                    CleaningPhase.Patching,
                    passNumber: pass,
                    detail: $"Applying surgical patch (Pass {pass})...");

                passesExecuted = pass;
                SurgicalPatchPlan passPlan;
                SpillableBuffer? nextPassBuffer = null;

                using (var patchSourceStream = OpenCurrentPassReadStream(virtualFs, targetLogicalPath, currentPassBuffer))
                {
                    passPlan = _surgicalPatcher.BuildPlan(
                        patchSourceStream,
                        frameIndex,
                        new SurgicalPatchRequest
                        {
                            DeletedRecordIndices = passDeletedRecordIndices,
                            ReplacedRecords = passReplacedRecords,
                            PruneEmptyGroups = true,
                            FinalizeHeaders = false
                        },
                        cancellationToken);

                    if (passPlan.EmptyGroupsRemoved > 0)
                    {
                        totalEmptyGroupsRemoved += passPlan.EmptyGroupsRemoved;
                        findings.Add(new CleaningFinding(
                            CleaningFindingCategory.EmptyGroup,
                            pass,
                            Record: null,
                            CleaningFindingAction.Pruned,
                            Detail: $"Pruned {passPlan.EmptyGroupsRemoved} empty GRUP container(s)."));
                    }

                    if (!passPlan.HasEffectiveChanges)
                    {
                        // Converged! Stop pass loop immediately.
                        break;
                    }

                    anyEffectiveChanges = true;
                    nextPassBuffer = await _surgicalPatcher.MaterializePlanAsync(
                        patchSourceStream,
                        passPlan,
                        spillManager,
                        SpillBufferCategory.PassBuffer,
                        $"{plugin.Name}_p{pass}",
                        cancellationToken).ConfigureAwait(false);
                }

                // Swap pass buffers immediately and dispose previous pass buffer to keep RAM bounded.
                currentPassBuffer?.Dispose();
                currentPassBuffer = nextPassBuffer;
                virtualFs.SetBufferOverlay(targetLogicalPath, currentPassBuffer);
            }

            // Dispose active Master pin scope before finalization/commit so no extra handles linger.
            pluginScope?.Dispose();
            pluginScope = null;

            // Remove transient pass overlay from virtualFs (will be replaced by Dry Run buffer or AltOutput redirect if needed).
            virtualFs.RemoveOverlay(targetLogicalPath);

            // Check whether effective changes occurred (zero-change gate).
            if (!anyEffectiveChanges || currentPassBuffer is null || (totalItmCount == 0 && totalUdrCount == 0))
            {
                return BuildPluginResult(
                    plugin,
                    CleaningStatus.AlreadyClean,
                    totalItmCount,
                    totalUdrCount,
                    totalDeletedNavmeshCount,
                    totalEmptyGroupsRemoved,
                    passesExecuted,
                    preCleanCrc32,
                    postCleanCrc32: preCleanCrc32,
                    overwroteExistingOutput: false,
                    preCleanLootStatus,
                    lootSnapshot,
                    findings,
                    warnings,
                    pluginStopwatch.Elapsed);
            }

            // Finalization pass (ONCE after Passes 1-3 converge): TES4 (HEDR/INCC/ONAM/flags) + WRLD\OFST stripping.
            tracker.ReportPhaseTransition(
                plugin,
                pluginIndex,
                CleaningPhase.Patching,
                passNumber: null,
                detail: "Finalizing TES4 header and worldspace metadata...");

            var finalCategory = request.IsDryRun && dryRunRemainingDependents.GetValueOrDefault(plugin) > 0
                ? SpillBufferCategory.DryRunMasterBuffer
                : SpillBufferCategory.PassBuffer;

            using (var convergedStream = currentPassBuffer.OpenReadStream())
            {
                var convergedFrameIndex = _frameScanner.Scan(convergedStream, plugin, request.TargetGame, cancellationToken);
                var finalPlan = _surgicalPatcher.BuildPlan(
                    convergedStream,
                    convergedFrameIndex,
                    new SurgicalPatchRequest
                    {
                        PruneEmptyGroups = true,
                        FinalizeHeaders = true,
                        HasPriorPassChanges = true,
                        AdditionalModifiedWorldspaceIdentities = modifiedWorldspaceIdentities.Count > 0
                            ? modifiedWorldspaceIdentities
                            : null
                    },
                    cancellationToken);

                if (finalPlan.Patches.Count > 0 || finalCategory == SpillBufferCategory.DryRunMasterBuffer)
                {
                    finalizedBuffer = await _surgicalPatcher.MaterializePlanAsync(
                        convergedStream,
                        finalPlan,
                        spillManager,
                        finalCategory,
                        $"{plugin.Name}_final",
                        cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    finalizedBuffer = currentPassBuffer;
                    currentPassBuffer = null;
                }
            }

            currentPassBuffer?.Dispose();
            currentPassBuffer = null;

            var payloadSource = finalizedBuffer.ToPayloadSource();

            // Dry Run: never touch Data/ on disk; chain finalized buffer in virtualFs if downstream dependents exist.
            if (request.IsDryRun)
            {
                var postCleanCrc32 = await payloadSource.ComputeCrc32Async(_crc32Hasher, cancellationToken)
                    .ConfigureAwait(false);

                if (preCleanCrc32.HasValue && postCleanCrc32 == preCleanCrc32.Value)
                {
                    return BuildPluginResult(
                        plugin,
                        CleaningStatus.AlreadyClean,
                        totalItmCount,
                        totalUdrCount,
                        totalDeletedNavmeshCount,
                        totalEmptyGroupsRemoved,
                        passesExecuted,
                        preCleanCrc32,
                        postCleanCrc32,
                        overwroteExistingOutput: false,
                        preCleanLootStatus,
                        lootSnapshot,
                        findings,
                        warnings,
                        pluginStopwatch.Elapsed);
                }

                if (dryRunRemainingDependents.GetValueOrDefault(plugin) > 0)
                {
                    virtualFs.SetBufferOverlay(targetLogicalPath, finalizedBuffer);
                    masterCache.InvalidateMaster(plugin);
                    dryRunChainedBuffers[plugin] = finalizedBuffer;
                    transferredDryRunOwnership = true;
                }

                return BuildPluginResult(
                    plugin,
                    CleaningStatus.WouldClean,
                    totalItmCount,
                    totalUdrCount,
                    totalDeletedNavmeshCount,
                    totalEmptyGroupsRemoved,
                    passesExecuted,
                    preCleanCrc32,
                    postCleanCrc32,
                    overwroteExistingOutput: false,
                    preCleanLootStatus,
                    lootSnapshot,
                    findings,
                    warnings,
                    pluginStopwatch.Elapsed);
            }

            // Live Clean — Alternate Output Directory mode (Data/ stays strictly read-only).
            if (altOutputSession is not null)
            {
                tracker.ReportPhaseTransition(
                    plugin,
                    pluginIndex,
                    CleaningPhase.Committing,
                    detail: $"Writing '{plugin.FileName}' to Alternate Output Directory...");

                var writeResult = await altOutputSession.WriteCleanedPluginAsync(
                    new AlternateOutputWriteRequest
                    {
                        Plugin = plugin,
                        PatchedPayload = payloadSource,
                        ItmRemoved = totalItmCount,
                        UdrRepaired = totalUdrCount,
                        PreCleanCrc32 = preCleanCrc32
                    },
                    cancellationToken).ConfigureAwait(false);

                if (writeResult.Status == PluginCommitStatus.Failed)
                {
                    return new PluginCleaningResult
                    {
                        Plugin = plugin,
                        Status = CleaningStatus.Failed,
                        ItmCount = totalItmCount,
                        UdrCount = totalUdrCount,
                        DeletedNavmeshCount = totalDeletedNavmeshCount,
                        EmptyGroupsRemoved = totalEmptyGroupsRemoved,
                        PassesExecuted = passesExecuted,
                        PreCleanCrc32 = writeResult.PreCleanCrc32,
                        PostCleanCrc32 = writeResult.PostCleanCrc32,
                        LootStatus = preCleanLootStatus,
                        ErrorMessage = writeResult.ErrorMessage,
                        Duration = pluginStopwatch.Elapsed,
                        Findings = findings,
                        Warnings = warnings
                    };
                }

                if (writeResult.Status == PluginCommitStatus.AlreadyClean)
                {
                    return BuildPluginResult(
                        plugin,
                        CleaningStatus.AlreadyClean,
                        totalItmCount,
                        totalUdrCount,
                        totalDeletedNavmeshCount,
                        totalEmptyGroupsRemoved,
                        passesExecuted,
                        writeResult.PreCleanCrc32,
                        writeResult.PostCleanCrc32,
                        overwroteExistingOutput: false,
                        preCleanLootStatus,
                        lootSnapshot,
                        findings,
                        warnings,
                        pluginStopwatch.Elapsed);
                }

                // Propagate freshly cleaned Master via virtualFs redirect + cache invalidation.
                if (!string.IsNullOrWhiteSpace(writeResult.OutputFilePath))
                {
                    virtualFs.SetFileRedirect(targetLogicalPath, writeResult.OutputFilePath);
                }

                masterCache.InvalidateMaster(plugin);
                sameRunCleanedMasters.Add(plugin);

                return BuildPluginResult(
                    plugin,
                    CleaningStatus.Cleaned,
                    totalItmCount,
                    totalUdrCount,
                    totalDeletedNavmeshCount,
                    totalEmptyGroupsRemoved,
                    passesExecuted,
                    writeResult.PreCleanCrc32,
                    writeResult.PostCleanCrc32,
                    writeResult.OverwroteExistingOutput,
                    preCleanLootStatus,
                    lootSnapshot,
                    findings,
                    warnings,
                    pluginStopwatch.Elapsed);
            }

            // Live Clean — In-Place copy-first atomic commit (ADR-0003).
            if (request.CreateBackup)
            {
                tracker.ReportPhaseTransition(
                    plugin,
                    pluginIndex,
                    CleaningPhase.BackingUp,
                    detail: $"Creating Backup of '{plugin.FileName}'...");
            }

            tracker.ReportPhaseTransition(
                plugin,
                pluginIndex,
                CleaningPhase.Committing,
                isNonCancellable: false,
                detail: $"Staging cleaned '{plugin.FileName}'...");

            var cleanedMasterDeps = new List<PluginKey>();
            foreach (var masterEntry in entry.TransitiveMasterClosure.OrderedMasters)
            {
                if (sameRunCleanedMasters.Contains(masterEntry.Plugin))
                {
                    cleanedMasterDeps.Add(masterEntry.Plugin);
                }
            }

            var commitResult = await _pluginCommitService.CommitInPlaceAsync(
                new InPlacePluginCommitRequest
                {
                    DataDirectory = normalizedDataDir,
                    Plugin = plugin,
                    PatchedPayload = payloadSource,
                    ItmRemoved = totalItmCount,
                    UdrRepaired = totalUdrCount,
                    PreCleanCrc32 = preCleanCrc32,
                    CreateBackup = request.CreateBackup,
                    BackupSession = backupSession,
                    SameRunCleanedMasterDependencies = cleanedMasterDeps,
                    ReleaseReaderHandlesAsync = () =>
                    {
                        masterCache.InvalidateMaster(plugin);
                        return ValueTask.CompletedTask;
                    },
                    OnEnteringNonCancellableCommit = () =>
                    {
                        tracker.ReportPhaseTransition(
                            plugin,
                            pluginIndex,
                            CleaningPhase.Committing,
                            isNonCancellable: true,
                            detail: $"Committing '{plugin.FileName}' atomically...");
                    }
                },
                cancellationToken).ConfigureAwait(false);

            if (commitResult.Status == PluginCommitStatus.Failed)
            {
                return new PluginCleaningResult
                {
                    Plugin = plugin,
                    Status = CleaningStatus.Failed,
                    ItmCount = totalItmCount,
                    UdrCount = totalUdrCount,
                    DeletedNavmeshCount = totalDeletedNavmeshCount,
                    EmptyGroupsRemoved = totalEmptyGroupsRemoved,
                    PassesExecuted = passesExecuted,
                    PreCleanCrc32 = commitResult.PreCleanCrc32,
                    PostCleanCrc32 = commitResult.PostCleanCrc32,
                    LootStatus = preCleanLootStatus,
                    ErrorMessage = commitResult.ErrorMessage,
                    Duration = pluginStopwatch.Elapsed,
                    Findings = findings,
                    Warnings = warnings
                };
            }

            if (commitResult.Status == PluginCommitStatus.AlreadyClean)
            {
                return BuildPluginResult(
                    plugin,
                    CleaningStatus.AlreadyClean,
                    totalItmCount,
                    totalUdrCount,
                    totalDeletedNavmeshCount,
                    totalEmptyGroupsRemoved,
                    passesExecuted,
                    commitResult.PreCleanCrc32,
                    commitResult.PostCleanCrc32,
                    overwroteExistingOutput: false,
                    preCleanLootStatus,
                    lootSnapshot,
                    findings,
                    warnings,
                    pluginStopwatch.Elapsed);
            }

            masterCache.InvalidateMaster(plugin);
            sameRunCleanedMasters.Add(plugin);

            return BuildPluginResult(
                plugin,
                CleaningStatus.Cleaned,
                totalItmCount,
                totalUdrCount,
                totalDeletedNavmeshCount,
                totalEmptyGroupsRemoved,
                passesExecuted,
                commitResult.PreCleanCrc32,
                commitResult.PostCleanCrc32,
                overwroteExistingOutput: false,
                preCleanLootStatus,
                lootSnapshot,
                findings,
                warnings,
                pluginStopwatch.Elapsed);
        }
        finally
        {
            pluginScope?.Dispose();
            currentPassBuffer?.Dispose();
            if (!transferredDryRunOwnership)
            {
                finalizedBuffer?.Dispose();
                if (!sameRunCleanedMasters.Contains(plugin) && !dryRunChainedBuffers.ContainsKey(plugin))
                {
                    virtualFs.RemoveOverlay(targetLogicalPath);
                }
            }
        }
    }

    private PluginCleaningResult BuildPluginResult(
        PluginKey plugin,
        CleaningStatus status,
        int itmCount,
        int udrCount,
        int deletedNavmeshCount,
        int emptyGroupsRemoved,
        int passesExecuted,
        uint? preCleanCrc32,
        uint? postCleanCrc32,
        bool overwroteExistingOutput,
        LootCleaningStatus preCleanLootStatus,
        LootMetadataSnapshot? lootSnapshot,
        IReadOnlyList<CleaningFinding> findings,
        IReadOnlyList<CleaningWarning> warnings,
        TimeSpan duration)
    {
        LootCleaningComparison? comparison = null;
        if (lootSnapshot is not null)
        {
            comparison = _lootMetadataService.BuildCleaningComparison(
                lootSnapshot,
                plugin,
                preCleanCrc32,
                postCleanCrc32,
                itmCount,
                udrCount,
                deletedNavmeshCount);
        }

        // When a Plugin finishes AlreadyClean without writing to disk, never emit phantom
        // EmptyGroupsRemoved counts or EmptyGroup(Pruned) findings that were not committed.
        var effectiveEmptyGroupsRemoved = status == CleaningStatus.AlreadyClean ? 0 : emptyGroupsRemoved;
        var effectiveFindings = status == CleaningStatus.AlreadyClean && findings.Count > 0
            ? findings.Where(static f => f.Category != CleaningFindingCategory.EmptyGroup).ToArray()
            : findings;

        return new PluginCleaningResult
        {
            Plugin = plugin,
            Status = status,
            ItmCount = itmCount,
            UdrCount = udrCount,
            DeletedNavmeshCount = deletedNavmeshCount,
            EmptyGroupsRemoved = effectiveEmptyGroupsRemoved,
            PassesExecuted = passesExecuted,
            PreCleanCrc32 = preCleanCrc32,
            PostCleanCrc32 = postCleanCrc32,
            OverwroteExistingOutput = overwroteExistingOutput,
            LootStatus = comparison?.PreCleanStatus ?? preCleanLootStatus,
            LootComparison = comparison,
            Duration = duration,
            Findings = effectiveFindings,
            Warnings = warnings
        };
    }

    private Task<CleaningRunReport> CompleteFatalRunAsync(
        Guid runId,
        CleaningQueueRequest request,
        string dataDirectory,
        DateTimeOffset startedAtUtc,
        IReadOnlyList<PluginKey> deduplicatedPlugins,
        List<PluginCleaningResult> results,
        List<CleaningWarning> runWarnings,
        string fatalError,
        CleaningProgressTracker tracker)
    {
        AppendNotRunResults(deduplicatedPlugins, results, tracker);
        return BuildAndReportRunCompletedAsync(
            runId,
            request,
            dataDirectory,
            startedAtUtc,
            wasCancelled: false,
            fatalError,
            backupDirectory: null,
            alternateOutputPath: null,
            results,
            runWarnings,
            tracker);
    }

    private static void AppendNotRunResults(
        IReadOnlyList<PluginKey> plugins,
        List<PluginCleaningResult> results,
        CleaningProgressTracker tracker)
    {
        for (var i = 0; i < plugins.Count; i++)
        {
            var notRun = new PluginCleaningResult
            {
                Plugin = plugins[i],
                Status = CleaningStatus.NotRun
            };
            results.Add(notRun);
            tracker.ReportPluginCompleted(notRun, i, incrementCompleted: false);
        }
    }

    private async Task<CleaningRunReport> BuildAndReportRunCompletedAsync(
        Guid runId,
        CleaningQueueRequest request,
        string dataDirectory,
        DateTimeOffset startedAtUtc,
        bool wasCancelled,
        string? fatalError,
        string? backupDirectory,
        string? alternateOutputPath,
        IReadOnlyList<PluginCleaningResult> results,
        IReadOnlyList<CleaningWarning> runWarnings,
        CleaningProgressTracker tracker)
    {
        var report = new CleaningRunReport
        {
            RunId = runId,
            TargetGame = request.TargetGame,
            Mode = request.Mode,
            DataDirectory = dataDirectory,
            StartedAtUtc = startedAtUtc,
            CompletedAtUtc = _timeProvider.GetUtcNow(),
            WasCancelled = wasCancelled,
            FatalError = fatalError,
            BackupDirectory = backupDirectory,
            AlternateOutputPath = alternateOutputPath,
            Results = results,
            RunWarnings = runWarnings
        };

        await TryPersistRunReportAsync(report).ConfigureAwait(false);
        tracker.ReportRunCompleted(report);
        return report;
    }

    private async Task TryPersistRunReportAsync(CleaningRunReport report)
    {
        if (_reportHistoryService is null)
        {
            return;
        }

        try
        {
            var backupRunId = !string.IsNullOrWhiteSpace(report.BackupDirectory)
                ? report.RunId
                : (Guid?)null;
            var outputArchivePath = !string.IsNullOrWhiteSpace(report.AlternateOutputPath)
                && report.AlternateOutputPath.Trim().EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                ? report.AlternateOutputPath
                : null;

            await _reportHistoryService.PersistReportAsync(
                report,
                new ReportHistoryPersistOptions
                {
                    BackupRunId = backupRunId,
                    OutputArchivePath = outputArchivePath
                },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to persist Cleaning Report for run {RunId} ({TargetGame}). Continuing fail-open without affecting cleaning result.",
                report.RunId,
                report.TargetGame);
        }
    }

    private void EnsureWarmup(IGameCleaningAdapter adapter)
    {
        if (Volatile.Read(ref _warmupCompleted) != 0)
        {
            return;
        }

        adapter.Warmup();
        Volatile.Write(ref _warmupCompleted, 1);
    }

    private CleaningEngineOptions ResolveEffectiveOptions()
    {
        var settingsOptions = _settingsService?.Current.ToCleaningEngineOptions();
        return new CleaningEngineOptions
        {
            MasterCacheSoftCeilingBytes = _options.MasterCacheSoftCeilingBytes ?? settingsOptions?.MasterCacheSoftCeilingBytes,
            MaxOpenMasterHandles = _options.MaxOpenMasterHandles ?? settingsOptions?.MaxOpenMasterHandles,
            PassSpillThresholdBytes = _options.PassSpillThresholdBytes ?? settingsOptions?.PassSpillThresholdBytes,
            DryRunTotalRamBudgetBytes = _options.DryRunTotalRamBudgetBytes ?? settingsOptions?.DryRunTotalRamBudgetBytes
        };
    }

    private async Task<LootMetadataSnapshot?> TryLoadLootSnapshotAsync(
        TargetGame targetGame,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _lootMetadataService.LoadAsync(targetGame, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Advisory LOOT metadata load failed for {TargetGame}; continuing without LOOT annotations.", targetGame);
            return null;
        }
    }

    private static IReadOnlyList<PluginKey> DeduplicatePlugins(IReadOnlyList<PluginKey> plugins)
    {
        if (plugins.Count == 0)
        {
            return Array.Empty<PluginKey>();
        }

        var seen = new HashSet<PluginKey>();
        var list = new List<PluginKey>(plugins.Count);
        foreach (var plugin in plugins)
        {
            if (!plugin.IsNull && seen.Add(plugin))
            {
                list.Add(plugin);
            }
        }

        return list;
    }

    private static IReadOnlyCache<IModMasterStyledGetter, ModKey> BuildMasterFlagsLookup(ResolvedLoadOrder loadOrder)
    {
        var cache = new Cache<IModMasterStyledGetter, ModKey>(static item => item.ModKey);
        foreach (var entry in loadOrder.Plugins)
        {
            var style = entry.Header.IsLightPlugin
                ? MasterStyle.Small
                : MasterStyle.Full;
            cache.Set(new KeyedMasterStyle(entry.Plugin.ToModKey(), style));
        }

        return cache;
    }

    private static Dictionary<PluginKey, int> ComputeRemainingDependentCounts(
        IReadOnlyList<CleaningQueuePlanEntry> executionOrder)
    {
        var counts = new Dictionary<PluginKey, int>();
        var queuedSet = new HashSet<PluginKey>(executionOrder.Select(static e => e.Plugin));

        foreach (var entry in executionOrder)
        {
            foreach (var master in entry.TransitiveMasterClosure.OrderedMasters)
            {
                if (queuedSet.Contains(master.Plugin))
                {
                    counts[master.Plugin] = counts.GetValueOrDefault(master.Plugin) + 1;
                }
            }
        }

        return counts;
    }

    private static void ReleaseDryRunDependencies(
        CleaningQueuePlanEntry completedEntry,
        Dictionary<PluginKey, int> remainingDependents,
        Dictionary<PluginKey, SpillableBuffer> dryRunChainedBuffers,
        VirtualPluginFileSystem virtualFs,
        IMasterRunCache masterCache,
        Func<PluginKey, string> resolveLogicalDataPath)
    {
        foreach (var master in completedEntry.TransitiveMasterClosure.OrderedMasters)
        {
            if (!remainingDependents.TryGetValue(master.Plugin, out var remaining))
            {
                continue;
            }

            remaining--;
            remainingDependents[master.Plugin] = remaining;

            if (remaining <= 0 && dryRunChainedBuffers.Remove(master.Plugin, out var buffer))
            {
                masterCache.InvalidateMaster(master.Plugin);
                virtualFs.RemoveOverlay(resolveLogicalDataPath(master.Plugin));
                buffer.Dispose();
            }
        }
    }

    private static bool TryFindFailedPrerequisiteMaster(
        CleaningQueuePlanEntry entry,
        HashSet<PluginKey> failedPlugins,
        out PluginKey failedMaster)
    {
        if (failedPlugins.Count == 0)
        {
            failedMaster = default;
            return false;
        }

        foreach (var prereq in entry.QueuedPrerequisites)
        {
            if (failedPlugins.Contains(prereq))
            {
                failedMaster = prereq;
                return true;
            }
        }

        foreach (var master in entry.TransitiveMasterClosure.OrderedMasters)
        {
            if (failedPlugins.Contains(master.Plugin))
            {
                failedMaster = master.Plugin;
                return true;
            }
        }

        failedMaster = default;
        return false;
    }

    private static Stream OpenCurrentPassReadStream(
        VirtualPluginFileSystem virtualFs,
        string targetLogicalPath,
        SpillableBuffer? currentPassBuffer)
        => currentPassBuffer is not null
            ? currentPassBuffer.OpenReadStream()
            : virtualFs.File.OpenRead(targetLogicalPath);

    private static IReadOnlySeparatedMasterPackage BuildMasterPackageFromStream(
        Stream source,
        ModKey modKey,
        GameConstants constants,
        IReadOnlyCache<IModMasterStyledGetter, ModKey> masterFlagsLookup)
    {
        source.Seek(0, SeekOrigin.Begin);
        var headerLength = constants.ModHeaderLength;
        var prefix = new byte[headerLength];
        source.ReadExactly(prefix, 0, headerLength);

        var contentLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(prefix.AsSpan(4, 4));
        var totalLength = checked((int)(headerLength + contentLength));
        var tes4Bytes = new byte[totalLength];
        Buffer.BlockCopy(prefix, 0, tes4Bytes, 0, headerLength);
        if (contentLength > 0)
        {
            source.ReadExactly(tes4Bytes, headerLength, checked((int)contentLength));
        }

        var headerFrame = new ModHeaderFrame(constants, tes4Bytes);
        var masterRefs = headerFrame.ToMasterReferenceCollection(modKey);
        return SeparatedMasterPackage.Factory(
            constants.Release,
            modKey,
            headerFrame.MasterStyle,
            masterRefs,
            masterFlagsLookup);
    }

    private static bool[] ComputeGroupHasDescendantRecords(PluginFrameIndex frameIndex)
    {
        var count = frameIndex.Groups.Count;
        var hasRecords = new bool[count];
        for (var i = count - 1; i >= 0; i--)
        {
            var group = frameIndex.Groups[i];
            if (group.DirectChildRecordIndices.Count > 0)
            {
                hasRecords[i] = true;
                continue;
            }

            foreach (var childGroupIndex in group.DirectChildGroupIndices)
            {
                if (hasRecords[childGroupIndex])
                {
                    hasRecords[i] = true;
                    break;
                }
            }
        }

        return hasRecords;
    }

    private static Dictionary<int, List<FramedRecord>> BucketRecordsByTopLevelGroup(PluginFrameIndex frameIndex)
    {
        var buckets = new Dictionary<int, List<FramedRecord>>();
        for (var i = 0; i < frameIndex.Records.Count; i++)
        {
            var rec = frameIndex.Records[i];
            if (!buckets.TryGetValue(rec.TopLevelGroupIndex, out var list))
            {
                list = [];
                buckets[rec.TopLevelGroupIndex] = list;
            }

            list.Add(rec);
        }

        return buckets;
    }

    private static bool GroupNeedsAnalysis(List<FramedRecord> records, IGameCleaningAdapter adapter)
    {
        for (var i = 0; i < records.Count; i++)
        {
            var rec = records[i];
            if (rec.IsOverride || rec.IsDeleted || adapter.UsesEditorIdChaining(rec.Identity.Signature))
            {
                return true;
            }
        }

        return false;
    }

    private static Dictionary<FormKey, IMajorRecordGetter> MaterializeSingleTopLevelGroup(
        IGameCleaningAdapter adapter,
        IModGetter targetOverlay,
        string topSignature,
        out bool hadEnumerationError)
    {
        hadEnumerationError = false;
        var map = new Dictionary<FormKey, IMajorRecordGetter>();
        try
        {
            foreach (var record in adapter.EnumerateTopLevelGroupRecords(targetOverlay, topSignature))
            {
                if (record is not null)
                {
                    map.TryAdd(record.FormKey, record);
                }
            }
        }
        catch (Exception ex) when (IsRecoverableRecordException(ex))
        {
            hadEnumerationError = true;
        }

        return map;
    }

    private static bool TryGetTargetRecordGetter(
        IGameCleaningAdapter adapter,
        FramedRecord rec,
        FormKey formKey,
        Dictionary<FormKey, IMajorRecordGetter> groupRecordMap,
        Stream sourceStream,
        ModKey targetModKey,
        Mutagen.Bethesda.GameRelease release,
        IReadOnlySeparatedMasterPackage targetMasterRefs,
        Mutagen.Bethesda.Plugins.Cache.ILinkCache scopedLinkCache,
        IStringsFolderLookup? stringsLookup,
        RecordTypeInfoCacheReader recordInfoCache,
        float headerVersion,
        bool inWorldspace,
        out IMajorRecordGetter record,
        out CleaningWarning? warning)
    {
        if (groupRecordMap.TryGetValue(formKey, out var cached))
        {
            record = cached;
            warning = null;
            return true;
        }

        // Fallback to isolated single-record slice materialization when overlay enumeration skipped or errored.
        var slice = BuildTargetValidationSlice(
            sourceStream,
            rec,
            targetModKey,
            release,
            targetMasterRefs,
            scopedLinkCache,
            stringsLookup,
            recordInfoCache,
            headerVersion,
            inWorldspace);

        return TryMaterializeNavmOrSliceRecord(
            adapter,
            rec.Identity.Signature,
            slice,
            rec.Identity,
            out record!,
            out warning);
    }

    private static bool TryMaterializeNavmOrSliceRecord(
        IGameCleaningAdapter adapter,
        string signature,
        RawRecordValidationSlice slice,
        RecordIdentity identity,
        out IMajorRecordGetter record,
        out CleaningWarning? warning)
    {
        try
        {
            if (adapter.TryMaterializeRecordFromSlice(signature, slice, out var materialized, throwOnUnknown: false))
            {
                record = materialized;
                warning = null;
                return true;
            }

            record = default!;
            warning = null;
            return false;
        }
        catch (Exception ex) when (IsRecoverableRecordException(ex))
        {
            record = default!;
            warning = new CleaningWarning(
                CleaningWarningCategory.RecordParseSkipped,
                $"Skipped isolated unparseable record {identity.DisplayLabel} ({ex.GetType().Name}); raw bytes preserved verbatim.",
                identity,
                Detail: ex.Message);
            return false;
        }
    }

    private static bool TryResolveNavmMasterChain(
        IGameCleaningAdapter adapter,
        IPluginMasterScope pluginScope,
        FormKey formKey,
        RecordType topGrupRecordType,
        RecordIdentity identity,
        CancellationToken cancellationToken,
        out IReadOnlyList<SemanticChainEntry> chainEntries,
        out IReadOnlyList<RawRecordValidationSlice> rawSlices,
        out ModKey originatingMasterModKey,
        out CleaningWarning? warning)
    {
        var entries = new List<SemanticChainEntry>();
        var slices = new List<RawRecordValidationSlice>();
        originatingMasterModKey = ModKey.Null;
        warning = null;

        for (var i = 0; i < pluginScope.OrderedMasters.Count; i++)
        {
            var masterKey = pluginScope.OrderedMasters[i];
            var role = entries.Count == 0
                ? ValidationSliceRole.OriginatingMaster
                : ValidationSliceRole.IntermediateMaster;

            if (!pluginScope.TryReadMasterRawRecordSlice(
                masterKey,
                formKey,
                topGrupRecordType,
                out var masterSlice,
                role,
                cancellationToken))
            {
                continue;
            }

            if (!TryMaterializeNavmOrSliceRecord(
                adapter,
                "NAVM",
                masterSlice,
                identity,
                out var masterNavm,
                out var parseWarning))
            {
                chainEntries = Array.Empty<SemanticChainEntry>();
                rawSlices = Array.Empty<RawRecordValidationSlice>();
                warning = parseWarning;
                return false;
            }

            if (entries.Count == 0)
            {
                originatingMasterModKey = masterSlice.SourceModKey;
            }

            entries.Add(new SemanticChainEntry(
                masterNavm,
                masterSlice.SourceModKey,
                masterSlice.MasterReferences));
            slices.Add(masterSlice);
        }

        chainEntries = entries;
        rawSlices = slices;
        return entries.Count > 0;
    }

    private static MasterOverrideRecord? SelectWinningUdrMaster(
        IReadOnlyList<MasterOverrideRecord> masterChain,
        HashSet<PluginKey> declaredDirectMasters)
    {
        // Latest non-deleted, non-partial override among the target Plugin's direct MAST entries.
        for (var i = masterChain.Count - 1; i >= 0; i--)
        {
            var candidate = masterChain[i];
            if (!declaredDirectMasters.Contains(candidate.SourcePlugin))
            {
                continue;
            }

            if (!candidate.Record.IsDeleted
                && (unchecked((uint)candidate.Record.MajorRecordFlagsRaw) & FramedRecord.PartialFormFlagMask) == 0)
            {
                return candidate;
            }
        }

        // Fallback to originating Master if non-deleted and non-partial (matching xEdit SetIsDeleted(False)).
        var originating = masterChain[0];
        if (!originating.Record.IsDeleted
            && (unchecked((uint)originating.Record.MajorRecordFlagsRaw) & FramedRecord.PartialFormFlagMask) == 0)
        {
            return originating;
        }

        return null;
    }

    private static RawRecordValidationSlice BuildTargetValidationSlice(
        Stream sourceStream,
        FramedRecord rec,
        ModKey targetModKey,
        Mutagen.Bethesda.GameRelease release,
        IReadOnlySeparatedMasterPackage targetMasterRefs,
        Mutagen.Bethesda.Plugins.Cache.ILinkCache scopedLinkCache,
        IStringsFolderLookup? stringsLookup,
        RecordTypeInfoCacheReader recordInfoCache,
        float headerVersion,
        bool inWorldspace)
    {
        var rawBytes = ReadExactSlice(sourceStream, rec.StartOffset, checked((int)rec.Length));
        return new RawRecordValidationSlice(
            SourceModKey: targetModKey,
            RawRecordBytes: rawBytes,
            Release: release,
            MasterReferences: targetMasterRefs,
            ScopedLinkCache: scopedLinkCache,
            StringsLookup: stringsLookup,
            RecordInfoCache: recordInfoCache,
            ModHeaderVersion: headerVersion,
            InWorldspace: inWorldspace,
            SliceRole: ValidationSliceRole.Target);
    }

    private static byte[] ReadExactSlice(Stream source, long offset, int length)
    {
        var buffer = new byte[length];
        source.Seek(offset, SeekOrigin.Begin);
        source.ReadExactly(buffer, 0, length);
        return buffer;
    }

    private static void TrackModifiedWorldspace(
        PluginFrameIndex frameIndex,
        int parentGroupIndex,
        HashSet<RecordIdentity> modifiedWorldspaceIdentities)
    {
        var cursor = parentGroupIndex;
        while (cursor >= 0 && cursor < frameIndex.Groups.Count)
        {
            var group = frameIndex.Groups[cursor];
            if (group.GroupType == PluginGroupType.WorldChildren && group.ParentRecordIndex is { } wrldIndex)
            {
                modifiedWorldspaceIdentities.Add(frameIndex.Records[wrldIndex].Identity);
                return;
            }

            cursor = group.ParentGroupIndex;
        }
    }

    private static RecordIdentity EnrichIdentity(RecordIdentity identity, string? editorId)
        => string.IsNullOrEmpty(identity.EditorId) && !string.IsNullOrEmpty(editorId)
            ? new RecordIdentity(identity.OriginatingPlugin, identity.FormId, identity.Signature, editorId)
            : identity;

    private static bool IsRecoverableRecordException(Exception ex)
        => ex is SubrecordException
            or RecordException
            or MissingRecordException
            or MalformedDataException
            or EndOfStreamException
            or InvalidDataException
            or ArgumentException
            or ArgumentOutOfRangeException
            or OverflowException;
}
