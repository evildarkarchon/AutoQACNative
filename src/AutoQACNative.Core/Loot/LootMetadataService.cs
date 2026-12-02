using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using YamlDotNet.Core;

namespace AutoQACNative.Core.Loot;

/// <summary>
/// Pure-C# LOOT v0.29 4-tier fail-open discovery/cache service, single-source read-only userlist overlay,
/// lazy filename-matched CRC-32 evaluator, Select LOOT-Dirty filter, and Cleaning Report comparison builder.
/// </summary>
public sealed class LootMetadataService : ILootMetadataService
{
    public static readonly TimeSpan DefaultRefreshThrottleInterval = TimeSpan.FromHours(6);

    private static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions CacheJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly IAppPaths _paths;
    private readonly IGameRegistry _gameRegistry;
    private readonly ISkipListService _skipListService;
    private readonly ILootYamlParser _yamlParser;
    private readonly IPluginCrc32Hasher _crc32Hasher;
    private readonly ILootMasterlistHttpClient _httpClient;
    private readonly ILootExternalPathsProvider _externalPathsProvider;
    private readonly ISettingsService? _settingsService;
    private readonly ILogger<LootMetadataService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _refreshThrottleInterval;

    public LootMetadataService(
        IAppPaths paths,
        IGameRegistry gameRegistry,
        ISkipListService skipListService,
        ILootYamlParser yamlParser,
        IPluginCrc32Hasher crc32Hasher,
        ILootMasterlistHttpClient httpClient,
        ILootExternalPathsProvider externalPathsProvider,
        ISettingsService? settingsService = null,
        ILogger<LootMetadataService>? logger = null,
        TimeProvider? timeProvider = null,
        TimeSpan? refreshThrottleInterval = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _gameRegistry = gameRegistry ?? throw new ArgumentNullException(nameof(gameRegistry));
        _skipListService = skipListService ?? throw new ArgumentNullException(nameof(skipListService));
        _yamlParser = yamlParser ?? throw new ArgumentNullException(nameof(yamlParser));
        _crc32Hasher = crc32Hasher ?? throw new ArgumentNullException(nameof(crc32Hasher));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _externalPathsProvider = externalPathsProvider ?? throw new ArgumentNullException(nameof(externalPathsProvider));
        _settingsService = settingsService;
        _logger = logger ?? NullLogger<LootMetadataService>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _refreshThrottleInterval = refreshThrottleInterval ?? DefaultRefreshThrottleInterval;
    }

    public async Task<LootMetadataSnapshot> LoadAsync(
        TargetGame game,
        LootLoadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveOptions = options ?? LootLoadOptions.Default;
        var descriptor = _gameRegistry.GetDescriptor(game);
        var coords = descriptor.LootCoordinates;
        var warnings = new List<LootDiagnosticWarning>();

        var (masterlistDoc, masterlistSource) = await LoadMasterlistTierAsync(
            descriptor,
            effectiveOptions.GameInstallPath,
            warnings,
            cancellationToken).ConfigureAwait(false);

        if (masterlistDoc is not null)
        {
            LogAndCollectDocumentWarnings(masterlistDoc, masterlistSource.FilePath, warnings);
        }

        var (masterlistExact, masterlistRegex) = IndexParsedDocument(masterlistDoc, masterlistSource.FilePath, warnings);

        var (userlistDoc, userlistSource) = await LoadSingleSourceUserlistAsync(
            descriptor,
            effectiveOptions,
            warnings,
            cancellationToken).ConfigureAwait(false);

        if (userlistDoc is not null)
        {
            LogAndCollectDocumentWarnings(userlistDoc, userlistSource.FilePath, warnings);
        }

        var (userlistExact, userlistRegex) = IndexParsedDocument(userlistDoc, userlistSource.FilePath, warnings);

        return new LootMetadataSnapshot(
            targetGame: game,
            masterlistSource: masterlistSource,
            userlistSource: userlistSource,
            warnings: warnings,
            masterlistExact: masterlistExact,
            masterlistRegex: masterlistRegex,
            userlistExact: userlistExact,
            userlistRegex: userlistRegex);
    }

    public async Task<LootRefreshResult> RefreshMasterlistAsync(
        TargetGame game,
        bool force = false,
        LootLoadOptions? loadOptions = null,
        CancellationToken cancellationToken = default)
    {
        if (!force && _settingsService is not null && !_settingsService.Current.LootAutoCheckOnLaunch)
        {
            return new LootRefreshResult(
                Outcome: LootRefreshOutcome.SkippedOfflineMode,
                Snapshot: null);
        }

        var descriptor = _gameRegistry.GetDescriptor(game);
        var coords = descriptor.LootCoordinates;
        var cachedMasterlistPath = GetCachedMasterlistPath(coords);
        var cacheMetaPath = GetCacheMetadataPath(coords);
        var existingMeta = await TryReadCacheMetadataAsync(cacheMetaPath, cancellationToken).ConfigureAwait(false);
        var nowUtc = _timeProvider.GetUtcNow();

        if (!force
            && File.Exists(cachedMasterlistPath)
            && existingMeta?.LastCheckedUtc is { } lastChecked
            && (nowUtc - lastChecked) < _refreshThrottleInterval)
        {
            return new LootRefreshResult(
                Outcome: LootRefreshOutcome.SkippedThrottled,
                Snapshot: null,
                ETag: existingMeta.ETag,
                CheckedAtUtc: lastChecked);
        }

        var masterlistUri = BuildMasterlistUri(coords);
        var conditionalEtag = File.Exists(cachedMasterlistPath) ? existingMeta?.ETag : null;

        LootHttpFetchResponse response;
        try
        {
            response = await _httpClient.FetchMasterlistAsync(masterlistUri, conditionalEtag, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            var warning = new LootDiagnosticWarning(
                Code: LootDiagnosticCodes.RefreshFailed,
                Message: $"Failed to refresh LOOT masterlist for {game}: {ex.Message}",
                Detail: masterlistUri.ToString());
            _logger.LogWarning(ex, "LOOT masterlist refresh failed for {TargetGame} ({Uri}).", game, masterlistUri);
            return new LootRefreshResult(LootRefreshOutcome.Failed, Snapshot: null, ETag: existingMeta?.ETag, CheckedAtUtc: nowUtc, Warning: warning);
        }

        if (response.IsNotModified)
        {
            var effectiveEtag = string.IsNullOrWhiteSpace(response.ETag) ? conditionalEtag : response.ETag;
            var updatedMeta = new LootCacheMetadata(
                ETag: effectiveEtag,
                LastCheckedUtc: nowUtc,
                LastUpdatedUtc: existingMeta?.LastUpdatedUtc ?? GetFileLastWriteUtc(cachedMasterlistPath),
                SourceUrl: masterlistUri.ToString());

            await TryWriteCacheMetadataAtomicAsync(cacheMetaPath, updatedMeta, cancellationToken)
                .ConfigureAwait(false);

            var snapshot = await LoadAsync(game, loadOptions, cancellationToken).ConfigureAwait(false);
            return new LootRefreshResult(
                Outcome: LootRefreshOutcome.NotModified,
                Snapshot: snapshot,
                ETag: effectiveEtag,
                CheckedAtUtc: nowUtc);
        }

        if (response.IsSuccess && !string.IsNullOrWhiteSpace(response.Content))
        {
            // Validate downloaded YAML BEFORE touching cached masterlist on disk.
            try
            {
                _ = _yamlParser.Parse(response.Content, masterlistUri.ToString());
            }
            catch (Exception ex) when (ex is YamlException or InvalidDataException or FormatException)
            {
                var warning = new LootDiagnosticWarning(
                    Code: LootDiagnosticCodes.RefreshInvalidYaml,
                    Message: $"Downloaded LOOT masterlist for {game} failed YAML validation; keeping existing metadata.",
                    Detail: ex.Message);
                _logger.LogWarning(ex, "Rejected invalid downloaded LOOT masterlist YAML for {TargetGame}.", game);
                return new LootRefreshResult(
                    Outcome: LootRefreshOutcome.Failed,
                    Snapshot: null,
                    ETag: existingMeta?.ETag,
                    CheckedAtUtc: nowUtc,
                    Warning: warning);
            }

            try
            {
                await AtomicFileWriter.WriteAllTextUtf8Async(cachedMasterlistPath, response.Content, cancellationToken)
                    .ConfigureAwait(false);

                var updatedMeta = new LootCacheMetadata(
                    ETag: response.ETag,
                    LastCheckedUtc: nowUtc,
                    LastUpdatedUtc: response.LastModifiedUtc ?? nowUtc,
                    SourceUrl: masterlistUri.ToString());
                await TryWriteCacheMetadataAtomicAsync(cacheMetaPath, updatedMeta, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var warning = new LootDiagnosticWarning(
                    Code: LootDiagnosticCodes.CacheWriteFailed,
                    Message: $"Failed to write cached LOOT masterlist for {game}: {ex.Message}",
                    FilePath: cachedMasterlistPath);
                _logger.LogWarning(ex, "Failed to persist cached LOOT masterlist to '{Path}'.", cachedMasterlistPath);
                return new LootRefreshResult(
                    Outcome: LootRefreshOutcome.Failed,
                    Snapshot: null,
                    ETag: existingMeta?.ETag,
                    CheckedAtUtc: nowUtc,
                    Warning: warning);
            }

            var snapshot = await LoadAsync(game, loadOptions, cancellationToken).ConfigureAwait(false);
            return new LootRefreshResult(
                Outcome: LootRefreshOutcome.Updated,
                Snapshot: snapshot,
                ETag: response.ETag,
                CheckedAtUtc: nowUtc);
        }

        var errorMessage = string.IsNullOrWhiteSpace(response.ErrorMessage)
            ? $"LOOT masterlist request returned HTTP {response.StatusCode}."
            : response.ErrorMessage;
        var failureWarning = new LootDiagnosticWarning(
            Code: LootDiagnosticCodes.RefreshFailed,
            Message: errorMessage,
            Detail: masterlistUri.ToString());
        _logger.LogWarning("LOOT masterlist refresh failed for {TargetGame}: {Message}", game, errorMessage);
        return new LootRefreshResult(
            Outcome: LootRefreshOutcome.Failed,
            Snapshot: null,
            ETag: existingMeta?.ETag,
            CheckedAtUtc: nowUtc,
            Warning: failureWarning);
    }

    public Task<uint> ComputePluginCrc32Async(
        string pluginFilePath,
        bool bypassCache = false,
        CancellationToken cancellationToken = default)
        => _crc32Hasher.ComputeCrc32Async(pluginFilePath, bypassCache, cancellationToken);

    public PluginLootEvaluation Classify(
        LootMetadataSnapshot snapshot,
        PluginKey plugin,
        uint crc32)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (plugin.IsNull)
        {
            throw new ArgumentException("PluginKey must not be null.", nameof(plugin));
        }

        var masterlistMatches = new List<LootPluginMetadataEntry>();
        var userlistMatches = new List<LootPluginMetadataEntry>();
        snapshot.CollectMatchingEntries(plugin.FileName, masterlistMatches, userlistMatches);

        if (masterlistMatches.Count == 0 && userlistMatches.Count == 0)
        {
            return new PluginLootEvaluation
            {
                Plugin = plugin,
                Status = LootCleaningStatus.Unknown,
                UnknownReason = snapshot.HasAnyMetadata
                    ? LootUnknownReason.NotInLoot
                    : LootUnknownReason.MetadataUnavailable,
                ComputedCrc32 = crc32,
                HasOtherVersionEntries = false
            };
        }

        var evalWarnings = new List<LootDiagnosticWarning>();
        var hasOtherVersionEntries = HasDifferentCrcEntry(masterlistMatches, crc32)
            || HasDifferentCrcEntry(userlistMatches, crc32);

        // Userlist wins over masterlist on exact CRC match.
        if (TryResolveFromEntries(
            userlistMatches,
            plugin,
            crc32,
            hasOtherVersionEntries,
            snapshot.UserlistSource.FilePath,
            evalWarnings,
            out var userlistResult))
        {
            return userlistResult;
        }

        if (TryResolveFromEntries(
            masterlistMatches,
            plugin,
            crc32,
            hasOtherVersionEntries,
            snapshot.MasterlistSource.FilePath,
            evalWarnings,
            out var masterlistResult))
        {
            return masterlistResult;
        }

        return new PluginLootEvaluation
        {
            Plugin = plugin,
            Status = LootCleaningStatus.Unknown,
            UnknownReason = LootUnknownReason.UnrecognizedCrc,
            ComputedCrc32 = crc32,
            HasOtherVersionEntries = true,
            EvaluationWarnings = evalWarnings
        };
    }

    public async Task<PluginLootEvaluation> EvaluatePluginAsync(
        LootMetadataSnapshot snapshot,
        PluginKey plugin,
        string pluginFilePath,
        bool alwaysComputeCrc = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (plugin.IsNull)
        {
            throw new ArgumentException("PluginKey must not be null.", nameof(plugin));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(pluginFilePath);

        var fileName = Path.GetFileName(pluginFilePath);
        var matchesMetadata = snapshot.MatchesAnyPlugin(plugin)
            || (!string.IsNullOrWhiteSpace(fileName) && snapshot.MatchesAnyPlugin(fileName));

        if (!alwaysComputeCrc && !matchesMetadata)
        {
            return new PluginLootEvaluation
            {
                Plugin = plugin,
                Status = LootCleaningStatus.Unknown,
                UnknownReason = snapshot.HasAnyMetadata
                    ? LootUnknownReason.NotInLoot
                    : LootUnknownReason.MetadataUnavailable,
                ComputedCrc32 = null,
                HasOtherVersionEntries = false
            };
        }

        var crc32 = await _crc32Hasher.ComputeCrc32Async(pluginFilePath, bypassCache: false, cancellationToken)
            .ConfigureAwait(false);
        return Classify(snapshot, plugin, crc32);
    }

    public async Task<IReadOnlyList<PluginLootEvaluation>> EvaluatePluginsAsync(
        LootMetadataSnapshot snapshot,
        IReadOnlyList<(PluginKey Plugin, string FilePath)> plugins,
        bool alwaysComputeCrc = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(plugins);

        if (plugins.Count == 0)
        {
            return Array.Empty<PluginLootEvaluation>();
        }

        var results = new PluginLootEvaluation[plugins.Count];
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 8),
            CancellationToken = cancellationToken
        };

        await Parallel.ForEachAsync(
            Enumerable.Range(0, plugins.Count),
            options,
            async (index, ct) =>
            {
                var (plugin, filePath) = plugins[index];
                results[index] = await EvaluatePluginAsync(snapshot, plugin, filePath, alwaysComputeCrc, ct)
                    .ConfigureAwait(false);
            }).ConfigureAwait(false);

        return results;
    }

    public SelectLootDirtyResult SelectLootDirtyPlugins(
        TargetGame game,
        IReadOnlyList<PluginLootEvaluation> evaluations)
    {
        ArgumentNullException.ThrowIfNull(evaluations);

        // Enforce fail-closed Skip List validation before computing queue selection.
        _skipListService.EnsureReadyForExecution();

        var selected = new List<LootDirtySelectedPlugin>();
        var excluded = new List<LootDirtySelectionExclusion>();

        foreach (var eval in evaluations)
        {
            if (eval.Status != LootCleaningStatus.KnownDirty)
            {
                continue;
            }

            var skipEval = _skipListService.Evaluate(game, eval.Plugin);
            if (skipEval.IsHardBlocked)
            {
                excluded.Add(new LootDirtySelectionExclusion(
                    Plugin: eval.Plugin,
                    Reason: LootDirtySelectionExclusionReason.HardBlockedMaster,
                    Message: SkipListEvaluation.HardBlockedMasterReason,
                    LootEvaluation: eval,
                    SkipListEvaluation: skipEval));
                continue;
            }

            if (skipEval.IsSkipped)
            {
                excluded.Add(new LootDirtySelectionExclusion(
                    Plugin: eval.Plugin,
                    Reason: LootDirtySelectionExclusionReason.SkipListExcluded,
                    Message: skipEval.Reason ?? "Excluded by Skip List.",
                    LootEvaluation: eval,
                    SkipListEvaluation: skipEval));
                continue;
            }

            if (eval.IsNavOnly)
            {
                excluded.Add(new LootDirtySelectionExclusion(
                    Plugin: eval.Plugin,
                    Reason: LootDirtySelectionExclusionReason.NavOnlyManualFixRequired,
                    Message: SelectLootDirtyResult.NavOnlyExclusionMessage,
                    LootEvaluation: eval,
                    SkipListEvaluation: skipEval));
                continue;
            }

            selected.Add(new LootDirtySelectedPlugin(
                Plugin: eval.Plugin,
                LootEvaluation: eval,
                HasDeletedNavmeshWarning: eval.HasDeletedNavmeshes));
        }

        return new SelectLootDirtyResult(selected, excluded);
    }

    public LootCleaningComparison BuildCleaningComparison(
        LootMetadataSnapshot snapshot,
        PluginKey plugin,
        uint? preCleanCrc32,
        uint? postCleanCrc32,
        int actualItmCount,
        int actualUdrCount,
        int actualDeletedNavmeshCount)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (plugin.IsNull)
        {
            throw new ArgumentException("PluginKey must not be null.", nameof(plugin));
        }

        PluginLootEvaluation? preEval = preCleanCrc32.HasValue
            ? Classify(snapshot, plugin, preCleanCrc32.Value)
            : null;

        PluginLootEvaluation? postEval = postCleanCrc32.HasValue
            ? Classify(snapshot, plugin, postCleanCrc32.Value)
            : null;

        var preStatus = preEval?.Status ?? LootCleaningStatus.Unknown;
        LootUnknownReason? preUnknownReason;
        if (preEval is not null)
        {
            preUnknownReason = preEval.UnknownReason;
        }
        else if (!snapshot.HasAnyMetadata)
        {
            preUnknownReason = LootUnknownReason.MetadataUnavailable;
        }
        else if (!snapshot.MatchesAnyPlugin(plugin))
        {
            preUnknownReason = LootUnknownReason.NotInLoot;
        }
        else
        {
            // Plugin is listed in LOOT, but no pre-clean CRC was provided to compare.
            preUnknownReason = null;
        }

        var dirty = preEval?.MatchedDirtyEntry;
        var clean = preEval?.MatchedCleanEntry;
        var lootLabel = string.IsNullOrWhiteSpace(snapshot.MasterlistSource.Branch)
            ? "LOOT"
            : $"LOOT {snapshot.MasterlistSource.Branch}";

        var countsDiverged = false;
        string? informationalNote = null;

        if (dirty is not null)
        {
            countsDiverged = actualItmCount != (long)dirty.ItmCount
                || actualUdrCount != (long)dirty.UdrCount
                || actualDeletedNavmeshCount != (long)dirty.NavCount;

            if (countsDiverged)
            {
                informationalNote =
                    $"Actual on-disk QAC findings (ITM: {actualItmCount}, UDR: {actualUdrCount}, Deleted NAVM: {actualDeletedNavmeshCount}) "
                    + $"differ from {lootLabel} reference counts "
                    + $"(ITM: {dirty.ItmCount}, UDR: {dirty.UdrCount}, Deleted NAVM: {dirty.NavCount}); on-disk results are authoritative.";
            }
        }
        else if (clean is not null)
        {
            countsDiverged = actualItmCount > 0 || actualUdrCount > 0 || actualDeletedNavmeshCount > 0;
            if (countsDiverged)
            {
                informationalNote =
                    $"Actual on-disk QAC findings (ITM: {actualItmCount}, UDR: {actualUdrCount}, Deleted NAVM: {actualDeletedNavmeshCount}) "
                    + $"differ from {lootLabel} clean verification (expected 0 ITM / 0 UDR / 0 Deleted NAVM); on-disk results are authoritative.";
            }
        }

        if (informationalNote is null && postEval?.Status == LootCleaningStatus.KnownClean && postCleanCrc32.HasValue)
        {
            var utilSuffix = string.IsNullOrWhiteSpace(postEval.MatchedCleanEntry?.Utility)
                ? string.Empty
                : $" ({postEval.MatchedCleanEntry.Utility})";
            informationalNote =
                $"Post-clean CRC-32 (0x{postCleanCrc32.Value:X8}) matches {lootLabel} clean verification{utilSuffix}.";
        }

        return new LootCleaningComparison
        {
            PreCleanCrc32 = preCleanCrc32,
            PostCleanCrc32 = postCleanCrc32,
            PreCleanStatus = preStatus,
            PreCleanUnknownReason = preUnknownReason,
            ExpectedItmCount = dirty?.ItmCount ?? (clean is not null ? 0u : null),
            ExpectedUdrCount = dirty?.UdrCount ?? (clean is not null ? 0u : null),
            ExpectedNavCount = dirty?.NavCount ?? (clean is not null ? 0u : null),
            PreCleanUtility = dirty?.Utility ?? clean?.Utility,
            PreCleanDetail = dirty?.Detail,
            PreCleanRequiresManualFix = dirty?.RequiresManualFix == true,
            PostCleanStatus = postEval?.Status,
            PostCleanUnknownReason = postEval?.UnknownReason,
            PostCleanUtility = postEval?.MatchedCleanEntry?.Utility ?? postEval?.MatchedDirtyEntry?.Utility,
            CountsDivergedFromLoot = countsDiverged,
            InformationalNote = informationalNote
        };
    }

    private void LogAndCollectDocumentWarnings(
        LootParsedDocument document,
        string? sourceFilePath,
        List<LootDiagnosticWarning> warnings)
    {
        if (document.SkippedConditionalEntryCount > 0)
        {
            _logger.LogInformation(
                "Ignored {Count} conditional LOOT dirty/clean entries in '{FilePath}' (condition evaluation is disabled in v1).",
                document.SkippedConditionalEntryCount,
                sourceFilePath ?? "<unknown>");
        }

        if (document.Warnings.Count > 0)
        {
            warnings.AddRange(document.Warnings);
        }
    }

    private async Task<(LootParsedDocument? Document, LootMasterlistSourceInfo Source)> LoadMasterlistTierAsync(
        ITargetGameDescriptor descriptor,
        string? gameInstallPath,
        List<LootDiagnosticWarning> warnings,
        CancellationToken cancellationToken)
    {
        var coords = descriptor.LootCoordinates;

        // Tier 1: AutoQACNative-managed HTTPS cache.
        var cachedPath = GetCachedMasterlistPath(coords);
        if (File.Exists(cachedPath))
        {
            var cacheMeta = await TryReadCacheMetadataAsync(GetCacheMetadataPath(coords), cancellationToken)
                .ConfigureAwait(false);
            var parsed = await TryParseMasterlistCandidateAsync(cachedPath, "cached HTTPS masterlist", warnings, cancellationToken)
                .ConfigureAwait(false);
            if (parsed is not null)
            {
                return (parsed, new LootMasterlistSourceInfo(
                    Kind: LootMasterlistSourceKind.CachedHttps,
                    FilePath: cachedPath,
                    RepositoryName: coords.RepositoryName,
                    Branch: coords.MasterlistBranch,
                    ETag: cacheMeta?.ETag,
                    LastCheckedUtc: cacheMeta?.LastCheckedUtc,
                    LastUpdatedUtc: cacheMeta?.LastUpdatedUtc ?? GetFileLastWriteUtc(cachedPath)));
            }
        }

        // Tier 2a: Read-only local standalone LOOT / MO2 installation (with settings.toml awareness).
        foreach (var lootPath in EnumerateLocalLootFileCandidates(descriptor, gameInstallPath, "masterlist.yaml"))
        {
            if (!File.Exists(lootPath))
            {
                continue;
            }

            var parsed = await TryParseMasterlistCandidateAsync(lootPath, "local LOOT masterlist", warnings, cancellationToken)
                .ConfigureAwait(false);
            if (parsed is not null)
            {
                return (parsed, new LootMasterlistSourceInfo(
                    Kind: LootMasterlistSourceKind.LocalLootDesktop,
                    FilePath: lootPath,
                    RepositoryName: coords.RepositoryName,
                    Branch: null,
                    LastUpdatedUtc: GetFileLastWriteUtc(lootPath)));
            }
        }

        // Tier 2b: Read-only local Vortex masterlist (secondary local fallback; branch is externally managed).
        var vortexMasterlistPath = GetVortexMasterlistPath(coords);
        if (vortexMasterlistPath is not null && File.Exists(vortexMasterlistPath))
        {
            var parsed = await TryParseMasterlistCandidateAsync(vortexMasterlistPath, "local Vortex masterlist", warnings, cancellationToken)
                .ConfigureAwait(false);
            if (parsed is not null)
            {
                return (parsed, new LootMasterlistSourceInfo(
                    Kind: LootMasterlistSourceKind.LocalVortex,
                    FilePath: vortexMasterlistPath,
                    RepositoryName: coords.RepositoryName,
                    Branch: null,
                    LastUpdatedUtc: GetFileLastWriteUtc(vortexMasterlistPath)));
            }
        }

        // Tier 3: Bundled CC0-1.0 snapshot under AppContext.BaseDirectory.
        var bundledPath = _paths.GetBundledAssetPath(coords.BundledRelativePath);
        if (File.Exists(bundledPath))
        {
            var snapshotMeta = await TryReadBundledSnapshotEntryAsync(coords, cancellationToken)
                .ConfigureAwait(false);
            var parsed = await TryParseMasterlistCandidateAsync(bundledPath, "bundled LOOT snapshot", warnings, cancellationToken)
                .ConfigureAwait(false);
            if (parsed is not null)
            {
                return (parsed, new LootMasterlistSourceInfo(
                    Kind: LootMasterlistSourceKind.BundledSnapshot,
                    FilePath: bundledPath,
                    RepositoryName: coords.RepositoryName,
                    Branch: coords.MasterlistBranch,
                    BundledCommitSha: snapshotMeta?.CommitSha,
                    LastUpdatedUtc: snapshotMeta?.CommitDateUtc ?? snapshotMeta?.FetchedAtUtc ?? GetFileLastWriteUtc(bundledPath)));
            }
        }

        // Tier 4: Graceful Unknown fallback (never throws or blocks cleaning).
        return (null, new LootMasterlistSourceInfo(
            Kind: LootMasterlistSourceKind.Unavailable,
            FilePath: null,
            RepositoryName: coords.RepositoryName,
            Branch: coords.MasterlistBranch));
    }

    private async Task<LootParsedDocument?> TryParseMasterlistCandidateAsync(
        string filePath,
        string tierLabel,
        List<LootDiagnosticWarning> warnings,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _yamlParser.ParseFileAsync(filePath, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is YamlException or InvalidDataException or IOException or UnauthorizedAccessException or FormatException)
        {
            _logger.LogWarning(
                ex,
                "Failed to load {TierLabel} from '{FilePath}'; failing open to next discovery tier.",
                tierLabel,
                filePath);
            warnings.Add(new LootDiagnosticWarning(
                Code: LootDiagnosticCodes.MasterlistFallback,
                Message: $"Could not load {tierLabel} at '{Path.GetFileName(filePath)}'; falling back to next source.",
                FilePath: filePath,
                Detail: ex.Message));
            return null;
        }
    }

    private IEnumerable<string> EnumerateLocalLootFileCandidates(
        ITargetGameDescriptor descriptor,
        string? gameInstallPath,
        string fileName)
    {
        var lootRoot = _externalPathsProvider.GetLootLocalAppDataDirectory();
        if (string.IsNullOrWhiteSpace(lootRoot) || !Directory.Exists(lootRoot))
        {
            yield break;
        }

        var yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Custom folders declared in %LOCALAPPDATA%\LOOT\settings.toml (matching install path first).
        var settingsTomlPath = Path.Combine(lootRoot, "settings.toml");
        if (File.Exists(settingsTomlPath))
        {
            IReadOnlyList<string> tomlFolders = Array.Empty<string>();
            try
            {
                var tomlContent = File.ReadAllText(settingsTomlPath, Utf8NoBom);
                var parsedGames = LootSettingsTomlParser.ParseGames(tomlContent);
                tomlFolders = LootSettingsTomlParser.ResolveCandidateFolders(parsedGames, descriptor, gameInstallPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Could not read LOOT settings.toml at '{Path}'.", settingsTomlPath);
            }

            foreach (var folder in tomlFolders)
            {
                var modernPath = Path.Combine(lootRoot, "games", folder, fileName);
                if (yielded.Add(modernPath))
                {
                    yield return modernPath;
                }
            }
        }

        // 2. Default modern LOOT/MO2 path: %LOCALAPPDATA%\LOOT\games\<FolderName>\<fileName>
        var defaultModern = Path.Combine(lootRoot, "games", descriptor.LootCoordinates.LootAppDataFolderName, fileName);
        if (yielded.Add(defaultModern))
        {
            yield return defaultModern;
        }
    }

    private string? GetVortexMasterlistPath(LootGameCoordinates coords)
    {
        var vortexRoot = _externalPathsProvider.GetVortexAppDataDirectory();
        return string.IsNullOrWhiteSpace(vortexRoot)
            ? null
            : Path.Combine(vortexRoot, coords.RepositoryName, "masterlist", "masterlist.yaml");
    }

    private string? GetVortexUserlistPath(LootGameCoordinates coords)
    {
        var vortexRoot = _externalPathsProvider.GetVortexAppDataDirectory();
        return string.IsNullOrWhiteSpace(vortexRoot)
            ? null
            : Path.Combine(vortexRoot, coords.RepositoryName, "userlist.yaml");
    }

    private async Task<(LootParsedDocument? Document, LootUserlistSourceInfo Source)> LoadSingleSourceUserlistAsync(
        ITargetGameDescriptor descriptor,
        LootLoadOptions options,
        List<LootDiagnosticWarning> warnings,
        CancellationToken cancellationToken)
    {
        var enableUserlist = options.EnableUserlist
            ?? _settingsService?.Current.EnableLootUserlist
            ?? true;

        if (!enableUserlist)
        {
            return (null, new LootUserlistSourceInfo(LootUserlistSourceKind.Disabled, FilePath: null, Loaded: false));
        }

        // Priority 1: Explicit user override path (never silently combined with LOOT or Vortex).
        var customPath = !string.IsNullOrWhiteSpace(options.CustomUserlistPath)
            ? options.CustomUserlistPath.Trim()
            : _settingsService?.Current.GetGameSettings(descriptor.Game).CustomLootUserlistPath;

        if (!string.IsNullOrWhiteSpace(customPath))
        {
            if (!File.Exists(customPath))
            {
                warnings.Add(new LootDiagnosticWarning(
                    Code: LootDiagnosticCodes.UserlistNotFound,
                    Message: $"Configured LOOT userlist.yaml was not found at '{customPath}'.",
                    FilePath: customPath));
                return (null, new LootUserlistSourceInfo(LootUserlistSourceKind.CustomOverride, customPath, Loaded: false));
            }

            var parsedCustom = await TryParseUserlistAsync(customPath, warnings, cancellationToken)
                .ConfigureAwait(false);
            return (parsedCustom, new LootUserlistSourceInfo(
                LootUserlistSourceKind.CustomOverride,
                customPath,
                Loaded: parsedCustom is not null));
        }

        // Priority 2: Standalone LOOT / MO2 userlist.yaml (stop at the first existing file).
        foreach (var lootUserlistPath in EnumerateLocalLootFileCandidates(descriptor, options.GameInstallPath, "userlist.yaml"))
        {
            if (!File.Exists(lootUserlistPath))
            {
                continue;
            }

            var parsedLoot = await TryParseUserlistAsync(lootUserlistPath, warnings, cancellationToken)
                .ConfigureAwait(false);
            return (parsedLoot, new LootUserlistSourceInfo(
                LootUserlistSourceKind.LocalLootDesktop,
                lootUserlistPath,
                Loaded: parsedLoot is not null));
        }

        // Priority 3: Vortex userlist.yaml (parent of masterlist\).
        var vortexUserlistPath = GetVortexUserlistPath(descriptor.LootCoordinates);
        if (vortexUserlistPath is not null && File.Exists(vortexUserlistPath))
        {
            var parsedVortex = await TryParseUserlistAsync(vortexUserlistPath, warnings, cancellationToken)
                .ConfigureAwait(false);
            return (parsedVortex, new LootUserlistSourceInfo(
                LootUserlistSourceKind.LocalVortex,
                vortexUserlistPath,
                Loaded: parsedVortex is not null));
        }

        return (null, new LootUserlistSourceInfo(LootUserlistSourceKind.None, FilePath: null, Loaded: false));
    }

    private async Task<LootParsedDocument?> TryParseUserlistAsync(
        string filePath,
        List<LootDiagnosticWarning> warnings,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _yamlParser.ParseFileAsync(filePath, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is YamlException or InvalidDataException or IOException or UnauthorizedAccessException or FormatException)
        {
            _logger.LogWarning(
                ex,
                "Fail-open: ignoring malformed or unreadable LOOT userlist.yaml at '{FilePath}'.",
                filePath);
            warnings.Add(new LootDiagnosticWarning(
                Code: LootDiagnosticCodes.UserlistLoadFailed,
                Message: $"Ignored malformed or unreadable LOOT userlist.yaml at '{Path.GetFileName(filePath)}'.",
                FilePath: filePath,
                Detail: ex.Message));
            return null;
        }
    }

    private string GetCachedMasterlistDirectory(LootGameCoordinates coords)
        => Path.Combine(_paths.LootCacheDirectory, coords.MasterlistBranch, coords.RepositoryName);

    private string GetCachedMasterlistPath(LootGameCoordinates coords)
        => Path.Combine(GetCachedMasterlistDirectory(coords), "masterlist.yaml");

    private string GetCacheMetadataPath(LootGameCoordinates coords)
        => Path.Combine(GetCachedMasterlistDirectory(coords), "cache-meta.json");

    private static Uri BuildMasterlistUri(LootGameCoordinates coords)
        => new($"https://raw.githubusercontent.com/loot/{coords.RepositoryName}/{coords.MasterlistBranch}/masterlist.yaml");

    private async Task TryWriteCacheMetadataAtomicAsync(
        string metadataPath,
        LootCacheMetadata metadata,
        CancellationToken cancellationToken)
    {
        try
        {
            var json = JsonSerializer.Serialize(metadata, CacheJsonOptions);
            await AtomicFileWriter.WriteAllTextUtf8Async(metadataPath, json, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not update LOOT cache metadata file '{Path}'.", metadataPath);
        }
    }

    private async Task<LootCacheMetadata?> TryReadCacheMetadataAsync(
        string metadataPath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(metadataPath))
        {
            return null;
        }

        try
        {
            var json = await File.ReadAllTextAsync(metadataPath, Utf8NoBom, cancellationToken)
                .ConfigureAwait(false);
            return JsonSerializer.Deserialize<LootCacheMetadata>(json, CacheJsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Ignoring unreadable LOOT cache metadata file '{Path}'.", metadataPath);
            return null;
        }
    }

    private async Task<BundledSnapshotEntry?> TryReadBundledSnapshotEntryAsync(
        LootGameCoordinates coords,
        CancellationToken cancellationToken)
    {
        var snapshotsRelativePath = $"assets/loot/{coords.MasterlistBranch}/snapshots.json";
        string snapshotsPath;
        try
        {
            snapshotsPath = _paths.GetBundledAssetPath(snapshotsRelativePath);
        }
        catch (ArgumentException)
        {
            return null;
        }

        if (!File.Exists(snapshotsPath))
        {
            return null;
        }

        try
        {
            var json = await File.ReadAllTextAsync(snapshotsPath, Utf8NoBom, cancellationToken)
                .ConfigureAwait(false);
            var manifest = JsonSerializer.Deserialize<BundledSnapshotsManifest>(json, CacheJsonOptions);
            if (manifest?.Snapshots is null)
            {
                return null;
            }

            foreach (var entry in manifest.Snapshots)
            {
                if (string.Equals(entry.RepositoryName, coords.RepositoryName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(entry.RelativePath, coords.BundledRelativePath, StringComparison.OrdinalIgnoreCase))
                {
                    return entry;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Ignoring unreadable bundled LOOT snapshots.json at '{Path}'.", snapshotsPath);
        }

        return null;
    }

    private static DateTimeOffset? GetFileLastWriteUtc(string path)
    {
        try
        {
            return new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static (
        Dictionary<string, List<LootPluginMetadataEntry>> Exact,
        IReadOnlyList<CompiledLootRegexEntry> RegexEntries)
        IndexParsedDocument(
            LootParsedDocument? doc,
            string? sourceFilePath,
            List<LootDiagnosticWarning> warnings)
    {
        var exact = new Dictionary<string, List<LootPluginMetadataEntry>>(StringComparer.OrdinalIgnoreCase);
        var regexEntries = new List<CompiledLootRegexEntry>();

        if (doc is null)
        {
            return (exact, regexEntries);
        }

        foreach (var plugin in doc.Plugins)
        {
            if (!plugin.HasCleaningData)
            {
                continue;
            }

            if (plugin.IsRegex)
            {
                try
                {
                    var anchored = $"^(?:{plugin.Name})$";
                    var regex = new Regex(
                        anchored,
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
                        RegexMatchTimeout);
                    regexEntries.Add(new CompiledLootRegexEntry(regex, plugin));
                }
                catch (ArgumentException ex)
                {
                    warnings.Add(new LootDiagnosticWarning(
                        Code: LootDiagnosticCodes.InvalidRegex,
                        Message: $"Skipped LOOT entry with invalid regular expression '{plugin.Name}'.",
                        FilePath: sourceFilePath,
                        Detail: ex.Message));
                }
            }
            else
            {
                var normalizedName = LootMetadataSnapshot.StripGhostSuffix(plugin.Name);
                if (!exact.TryGetValue(normalizedName, out var list))
                {
                    list = new List<LootPluginMetadataEntry>(1);
                    exact[normalizedName] = list;
                }

                list.Add(plugin);
            }
        }

        return (exact, regexEntries);
    }

    private static bool HasDifferentCrcEntry(IReadOnlyList<LootPluginMetadataEntry> entries, uint crc32)
    {
        foreach (var entry in entries)
        {
            foreach (var dirty in entry.DirtyEntries)
            {
                if (dirty.Crc32 != crc32)
                {
                    return true;
                }
            }

            foreach (var clean in entry.CleanEntries)
            {
                if (clean.Crc32 != crc32)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryResolveFromEntries(
        IReadOnlyList<LootPluginMetadataEntry> entries,
        PluginKey plugin,
        uint crc32,
        bool hasOtherVersionEntries,
        string? sourceFilePath,
        List<LootDiagnosticWarning> evalWarnings,
        out PluginLootEvaluation evaluation)
    {
        LootDirtyEntry? matchedDirty = null;
        LootCleanEntry? matchedClean = null;

        foreach (var entry in entries)
        {
            if (matchedDirty is null)
            {
                foreach (var dirty in entry.DirtyEntries)
                {
                    if (dirty.Crc32 == crc32)
                    {
                        matchedDirty = dirty;
                        break;
                    }
                }
            }

            if (matchedClean is null)
            {
                foreach (var clean in entry.CleanEntries)
                {
                    if (clean.Crc32 == crc32)
                    {
                        matchedClean = clean;
                        break;
                    }
                }
            }
        }

        if (matchedDirty is not null && matchedClean is not null)
        {
            evalWarnings.Add(new LootDiagnosticWarning(
                Code: LootDiagnosticCodes.SameFileCrcConflict,
                Message: $"LOOT metadata lists CRC 0x{crc32:X8} for '{plugin.FileName}' as both dirty and clean in the same file; treating conservatively as KnownDirty.",
                FilePath: sourceFilePath));

            evaluation = new PluginLootEvaluation
            {
                Plugin = plugin,
                Status = LootCleaningStatus.KnownDirty,
                ComputedCrc32 = crc32,
                MatchedDirtyEntry = matchedDirty,
                MatchedCleanEntry = matchedClean,
                HasOtherVersionEntries = hasOtherVersionEntries,
                EvaluationWarnings = evalWarnings
            };
            return true;
        }

        if (matchedDirty is not null)
        {
            evaluation = new PluginLootEvaluation
            {
                Plugin = plugin,
                Status = LootCleaningStatus.KnownDirty,
                ComputedCrc32 = crc32,
                MatchedDirtyEntry = matchedDirty,
                HasOtherVersionEntries = hasOtherVersionEntries,
                EvaluationWarnings = evalWarnings
            };
            return true;
        }

        if (matchedClean is not null)
        {
            evaluation = new PluginLootEvaluation
            {
                Plugin = plugin,
                Status = LootCleaningStatus.KnownClean,
                ComputedCrc32 = crc32,
                MatchedCleanEntry = matchedClean,
                HasOtherVersionEntries = hasOtherVersionEntries,
                EvaluationWarnings = evalWarnings
            };
            return true;
        }

        evaluation = null!;
        return false;
    }

    private sealed record LootCacheMetadata(
        string? ETag,
        DateTimeOffset? LastCheckedUtc,
        DateTimeOffset? LastUpdatedUtc,
        string? SourceUrl);

    private sealed record BundledSnapshotsManifest(
        int SchemaVersion,
        string? MasterlistBranch,
        string? License,
        IReadOnlyList<BundledSnapshotEntry>? Snapshots);

    private sealed record BundledSnapshotEntry(
        string? Repository,
        string? RepositoryName,
        string? Branch,
        string? CommitSha,
        DateTimeOffset? CommitDateUtc,
        DateTimeOffset? FetchedAtUtc,
        string? RelativePath,
        string? Sha256,
        string? License);
}
