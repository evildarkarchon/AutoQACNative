using System.Globalization;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AutoQACNative.Core.Storage;

/// <summary>
/// Manages Backup storage outside Data/, atomic per-run manifest.json persistence, per-Plugin
/// retention pruning, live disk CRC-32 drift classification, and non-destructive single-Plugin
/// and whole-run restore with Master-dependent advisories.
/// </summary>
public sealed class BackupService : IBackupService
{
    private readonly IAppPaths _paths;
    private readonly IPluginCrc32Hasher _crc32Hasher;
    private readonly IAtomicFileMover _atomicFileMover;
    private readonly ILogger<BackupService> _logger;
    private readonly TimeProvider _timeProvider;

    public BackupService(
        IAppPaths paths,
        IPluginCrc32Hasher crc32Hasher,
        IAtomicFileMover? atomicFileMover = null,
        ILogger<BackupService>? logger = null,
        TimeProvider? timeProvider = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _crc32Hasher = crc32Hasher ?? throw new ArgumentNullException(nameof(crc32Hasher));
        _atomicFileMover = atomicFileMover ?? SystemAtomicFileMover.Instance;
        _logger = logger ?? NullLogger<BackupService>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public string ResolveBackupRoot(string? backupRootOverride = null)
    {
        if (string.IsNullOrWhiteSpace(backupRootOverride))
        {
            return PathNormalization.NormalizeDirectoryPath(_paths.BackupsDirectory);
        }

        return PathNormalization.NormalizeDirectoryPath(backupRootOverride.Trim());
    }

    public string ResolveTargetGameBackupDirectory(TargetGame game, string? backupRootOverride = null)
    {
        if (!Enum.IsDefined(game))
        {
            throw new ArgumentOutOfRangeException(nameof(game), game, "Unsupported Target Game.");
        }

        return Path.Combine(ResolveBackupRoot(backupRootOverride), game.ToString());
    }

    public bool IsBackupRootInsideDataDirectory(string dataDirectory, string? backupRootOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        var backupRoot = ResolveBackupRoot(backupRootOverride);
        return PathNormalization.IsEqualOrSubdirectory(backupRoot, dataDirectory);
    }

    public IRunBackupSession BeginRunBackupSession(
        TargetGame game,
        string dataDirectory,
        Guid runId,
        string? backupRootOverride = null)
    {
        if (!Enum.IsDefined(game))
        {
            throw new ArgumentOutOfRangeException(nameof(game), game, "Unsupported Target Game.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        if (runId == Guid.Empty)
        {
            throw new ArgumentException("RunId must not be empty.", nameof(runId));
        }

        var normalizedDataPath = PathNormalization.NormalizeDirectoryPath(dataDirectory);
        var createdAtUtc = _timeProvider.GetUtcNow();
        var gameBackupDir = ResolveTargetGameBackupDirectory(game, backupRootOverride);
        var folderName = $"{createdAtUtc.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)}_{runId.ToString("N")[..8]}";
        var runDir = Path.Combine(gameBackupDir, folderName);

        return new RunBackupSession(
            runId,
            game,
            normalizedDataPath,
            createdAtUtc,
            runDir,
            _atomicFileMover);
    }

    public async Task<BackupRunListResult> ListRunsAsync(
        TargetGame game,
        string? activeDataDirectory = null,
        string? backupRootOverride = null,
        CancellationToken cancellationToken = default)
    {
        var gameBackupDir = ResolveTargetGameBackupDirectory(game, backupRootOverride);
        var normalizedActiveData = string.IsNullOrWhiteSpace(activeDataDirectory)
            ? null
            : PathNormalization.NormalizeDirectoryPath(activeDataDirectory);

        if (!Directory.Exists(gameBackupDir))
        {
            return new BackupRunListResult(
                TargetGame: game,
                TargetGameBackupDirectory: gameBackupDir,
                Runs: Array.Empty<BackupRunInfo>(),
                TotalDiskUsageBytes: 0,
                Warnings: Array.Empty<BackupRunWarning>());
        }

        var runs = new List<BackupRunInfo>();
        var warnings = new List<BackupRunWarning>();
        long totalDiskUsage = 0;

        foreach (var topLevelFile in EnumerateFilesSafe(gameBackupDir, SearchOption.TopDirectoryOnly))
        {
            totalDiskUsage += TryGetFileLength(topLevelFile);
        }

        foreach (var runDir in EnumerateDirectoriesSafe(gameBackupDir))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var runSizeBytes = CalculateDirectorySizeBytes(runDir);
            totalDiskUsage += runSizeBytes;
            var folderName = Path.GetFileName(runDir);

            var loadResult = await BackupManifestSerializer.TryLoadAsync(runDir, cancellationToken).ConfigureAwait(false);
            if (!loadResult.IsValid || loadResult.Manifest is null)
            {
                warnings.Add(new BackupRunWarning(runDir, folderName, loadResult.ErrorReason!));
                _logger.LogWarning(
                    "Backup run folder '{RunDirectory}' has a missing or corrupt manifest.json and was preserved for manual recovery: {Reason}",
                    runDir,
                    loadResult.ErrorReason);
                continue;
            }

            var manifest = loadResult.Manifest;
            var pluginStatuses = new List<BackupPluginStatus>(manifest.Plugins.Count);
            foreach (var entry in manifest.Plugins)
            {
                var backupFilePath = Path.Combine(runDir, entry.PluginFileName);
                var backupExists = File.Exists(backupFilePath);
                BackupDiskState? diskState = null;
                uint? currentDiskCrc = null;

                if (normalizedActiveData is not null)
                {
                    try
                    {
                        var stateResult = await ClassifyPluginDiskStateAsync(entry, normalizedActiveData, cancellationToken)
                            .ConfigureAwait(false);
                        diskState = stateResult.State;
                        currentDiskCrc = stateResult.CurrentDiskCrc32;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _logger.LogWarning(
                            ex,
                            "Could not classify live disk CRC-32 for '{Plugin}' in '{DataDirectory}'.",
                            entry.PluginFileName,
                            normalizedActiveData);
                    }
                }

                pluginStatuses.Add(new BackupPluginStatus(
                    Entry: entry,
                    BackupFilePath: backupFilePath,
                    BackupFileExists: backupExists,
                    DiskState: diskState,
                    CurrentDiskCrc32: currentDiskCrc));
            }

            runs.Add(new BackupRunInfo(
                RunDirectoryPath: runDir,
                FolderName: folderName,
                Manifest: manifest,
                TotalSizeBytes: runSizeBytes,
                Plugins: pluginStatuses));
        }

        runs.Sort(static (a, b) =>
        {
            var timeCmp = b.Manifest.CreatedAtUtc.CompareTo(a.Manifest.CreatedAtUtc);
            return timeCmp != 0 ? timeCmp : string.Compare(b.FolderName, a.FolderName, StringComparison.OrdinalIgnoreCase);
        });

        return new BackupRunListResult(
            TargetGame: game,
            TargetGameBackupDirectory: gameBackupDir,
            Runs: runs,
            TotalDiskUsageBytes: totalDiskUsage,
            Warnings: warnings);
    }

    public async Task<BackupDiskStateResult> ClassifyPluginDiskStateAsync(
        BackupPluginEntry entry,
        string activeDataDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(activeDataDirectory);

        var plugin = entry.Plugin;
        var normalizedDataDir = PathNormalization.NormalizeDirectoryPath(activeDataDirectory);
        var targetFilePath = Path.Combine(normalizedDataDir, entry.PluginFileName);

        if (!File.Exists(targetFilePath))
        {
            return new BackupDiskStateResult(plugin, targetFilePath, BackupDiskState.FileMissing, CurrentDiskCrc32: null);
        }

        var currentCrc = await _crc32Hasher.ComputeCrc32Async(
            targetFilePath,
            bypassCache: true,
            cancellationToken).ConfigureAwait(false);

        BackupDiskState state;
        if (currentCrc == entry.PreCleanCrc32)
        {
            state = BackupDiskState.MatchesPreClean;
        }
        else if (currentCrc == entry.PostCleanCrc32)
        {
            state = BackupDiskState.MatchesPostClean;
        }
        else
        {
            state = BackupDiskState.Crc32Drift;
        }

        return new BackupDiskStateResult(plugin, targetFilePath, state, currentCrc);
    }

    public async Task<BackupRetentionPruneResult> PruneRetentionAsync(
        TargetGame game,
        int? retentionCount,
        string? backupRootOverride = null,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(game))
        {
            throw new ArgumentOutOfRangeException(nameof(game), game, "Unsupported Target Game.");
        }

        if (retentionCount is null)
        {
            return new BackupRetentionPruneResult(0, 0, 0, Array.Empty<BackupRunWarning>());
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(retentionCount.Value, nameof(retentionCount));

        var listed = await ListRunsAsync(
            game,
            activeDataDirectory: null,
            backupRootOverride: backupRootOverride,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var seenCounts = new Dictionary<RetentionScopeKey, int>();
        var prunedPluginCount = 0;
        var removedRunFolderCount = 0;
        long bytesFreed = 0;

        foreach (var run in listed.Runs)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var keptEntries = new List<BackupPluginEntry>(run.Manifest.Plugins.Count);
            var prunedEntries = new List<BackupPluginEntry>();

            foreach (var entry in run.Manifest.Plugins)
            {
                var scopeKey = new RetentionScopeKey(
                    run.Manifest.TargetGame,
                    run.Manifest.DataPath,
                    entry.Plugin);

                seenCounts.TryGetValue(scopeKey, out var count);
                count++;
                seenCounts[scopeKey] = count;

                if (count <= retentionCount.Value)
                {
                    keptEntries.Add(entry);
                }
                else
                {
                    prunedEntries.Add(entry);
                }
            }

            if (prunedEntries.Count == 0 && keptEntries.Count > 0)
            {
                continue;
            }

            foreach (var pruned in prunedEntries)
            {
                var pluginBackupPath = Path.Combine(run.RunDirectoryPath, pruned.PluginFileName);
                if (File.Exists(pluginBackupPath))
                {
                    bytesFreed += TryGetFileLength(pluginBackupPath);
                    File.Delete(pluginBackupPath);
                }

                prunedPluginCount++;
            }

            if (keptEntries.Count > 0)
            {
                var updatedManifest = run.Manifest with { Plugins = keptEntries };
                await BackupManifestSerializer.WriteAtomicAsync(run.RunDirectoryPath, updatedManifest, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                var manifestPath = Path.Combine(run.RunDirectoryPath, BackupManifest.ManifestFileName);
                if (File.Exists(manifestPath))
                {
                    bytesFreed += TryGetFileLength(manifestPath);
                    File.Delete(manifestPath);
                }

                if (Directory.Exists(run.RunDirectoryPath)
                    && !Directory.EnumerateFileSystemEntries(run.RunDirectoryPath).Any())
                {
                    Directory.Delete(run.RunDirectoryPath, recursive: false);
                    removedRunFolderCount++;
                }
            }
        }

        return new BackupRetentionPruneResult(
            PrunedPluginBackupCount: prunedPluginCount,
            RemovedRunFolderCount: removedRunFolderCount,
            BytesFreed: bytesFreed,
            Warnings: listed.Warnings);
    }

    public Task<BackupRestorePlan> PlanPluginRestoreAsync(
        string runDirectoryPath,
        PluginKey plugin,
        string activeDataDirectory,
        CancellationToken cancellationToken = default)
    {
        if (plugin.IsNull)
        {
            throw new ArgumentException("PluginKey must not be null.", nameof(plugin));
        }

        return PlanRunRestoreAsync(runDirectoryPath, activeDataDirectory, [plugin], cancellationToken);
    }

    public async Task<BackupRestorePlan> PlanRunRestoreAsync(
        string runDirectoryPath,
        string activeDataDirectory,
        IReadOnlyList<PluginKey>? selectedPlugins = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runDirectoryPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(activeDataDirectory);

        var normalizedRunDir = PathNormalization.NormalizeDirectoryPath(runDirectoryPath);
        var normalizedActiveData = PathNormalization.NormalizeDirectoryPath(activeDataDirectory);

        var loadResult = await BackupManifestSerializer.TryLoadAsync(normalizedRunDir, cancellationToken)
            .ConfigureAwait(false);
        if (!loadResult.IsValid || loadResult.Manifest is null)
        {
            throw new InvalidDataException(
                $"Cannot plan restore for Backup run '{normalizedRunDir}': {loadResult.ErrorReason}");
        }

        var manifest = loadResult.Manifest;
        var targetEntries = SelectManifestEntries(manifest, selectedPlugins);
        var isDataPathMismatch = !normalizedActiveData.Equals(manifest.DataPath, PathNormalization.PathComparison);

        var items = new List<BackupRestorePlanItem>(targetEntries.Count);
        var allWarnings = new List<BackupRestoreWarning>();

        if (isDataPathMismatch)
        {
            allWarnings.Add(new BackupRestoreWarning(
                BackupRestoreWarningKind.DataPathMismatch,
                Plugin: null,
                Message: $"Active Data directory '{normalizedActiveData}' differs from Backup source '{manifest.DataPath}'."));
        }

        foreach (var entry in targetEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var plugin = entry.Plugin;
            var backupFilePath = Path.Combine(normalizedRunDir, entry.PluginFileName);
            var targetFilePath = Path.Combine(normalizedActiveData, entry.PluginFileName);
            var itemWarnings = new List<BackupRestoreWarning>();

            var (integrityValid, actualBackupCrc, integrityWarning) = await VerifyBackupIntegrityAsync(
                entry,
                backupFilePath,
                cancellationToken).ConfigureAwait(false);

            if (integrityWarning is not null)
            {
                itemWarnings.Add(integrityWarning);
                allWarnings.Add(integrityWarning);
            }

            BackupDiskState? diskState = null;
            uint? currentDiskCrc = null;
            string? targetAccessError = null;

            try
            {
                var diskStateResult = await ClassifyPluginDiskStateAsync(entry, normalizedActiveData, cancellationToken)
                    .ConfigureAwait(false);
                diskState = diskStateResult.State;
                currentDiskCrc = diskStateResult.CurrentDiskCrc32;
                targetFilePath = diskStateResult.TargetFilePath;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                targetAccessError = $"Cannot access target Plugin '{targetFilePath}' (file may be locked or inaccessible): {ex.Message}";
            }

            if (integrityValid && targetAccessError is null && diskState != BackupDiskState.MatchesPreClean)
            {
                if (isDataPathMismatch)
                {
                    itemWarnings.Add(new BackupRestoreWarning(
                        BackupRestoreWarningKind.DataPathMismatch,
                        plugin,
                        $"Active Data directory '{normalizedActiveData}' differs from Backup source '{manifest.DataPath}'."));
                }

                if (diskState == BackupDiskState.FileMissing)
                {
                    var missingWarning = new BackupRestoreWarning(
                        BackupRestoreWarningKind.TargetFileMissing,
                        plugin,
                        $"Target Plugin '{entry.PluginFileName}' does not currently exist in '{normalizedActiveData}'.");
                    itemWarnings.Add(missingWarning);
                    allWarnings.Add(missingWarning);
                }
                else if (diskState == BackupDiskState.Crc32Drift)
                {
                    var driftWarning = new BackupRestoreWarning(
                        BackupRestoreWarningKind.Crc32Drift,
                        plugin,
                        $"Target Plugin '{entry.PluginFileName}' has been externally modified on disk "
                        + $"(CRC-32 0x{currentDiskCrc:X8} matches neither pre-clean {entry.FormattedPreCleanCrc32} nor post-clean {entry.FormattedPostCleanCrc32}).",
                        ExpectedCrc32: entry.PostCleanCrc32,
                        ActualCrc32: currentDiskCrc);
                    itemWarnings.Add(driftWarning);
                    allWarnings.Add(driftWarning);
                }
            }

            items.Add(new BackupRestorePlanItem(
                Entry: entry,
                BackupFilePath: backupFilePath,
                TargetFilePath: targetFilePath,
                BackupIntegrityValid: integrityValid,
                ActualBackupCrc32: actualBackupCrc,
                DiskState: diskState,
                CurrentDiskCrc32: currentDiskCrc,
                Warnings: itemWarnings,
                TargetAccessError: targetAccessError));
        }

        var advisories = ComputeMasterDependentAdvisories(manifest, targetEntries);

        return new BackupRestorePlan(
            RunDirectoryPath: normalizedRunDir,
            Manifest: manifest,
            ActiveDataDirectory: normalizedActiveData,
            IsDataPathMismatch: isDataPathMismatch,
            Items: items,
            Warnings: allWarnings,
            MasterDependentAdvisories: advisories);
    }

    public Task<BackupRestoreResult> RestorePluginAsync(
        string runDirectoryPath,
        PluginKey plugin,
        string activeDataDirectory,
        BackupRestoreConfirmationOptions? confirmation = null,
        CancellationToken cancellationToken = default)
    {
        if (plugin.IsNull)
        {
            throw new ArgumentException("PluginKey must not be null.", nameof(plugin));
        }

        return RestoreRunAsync(runDirectoryPath, activeDataDirectory, confirmation, [plugin], cancellationToken);
    }

    public async Task<BackupRestoreResult> RestoreRunAsync(
        string runDirectoryPath,
        string activeDataDirectory,
        BackupRestoreConfirmationOptions? confirmation = null,
        IReadOnlyList<PluginKey>? selectedPlugins = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveConfirmation = confirmation ?? BackupRestoreConfirmationOptions.Default;
        var plan = await PlanRunRestoreAsync(
            runDirectoryPath,
            activeDataDirectory,
            selectedPlugins,
            cancellationToken).ConfigureAwait(false);

        var outcomes = new List<BackupPluginRestoreOutcome>(plan.Items.Count);
        var restoredTimestamps = new Dictionary<PluginKey, DateTimeOffset>();

        try
        {
            foreach (var item in plan.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var plugin = item.Entry.Plugin;

                if (!item.BackupIntegrityValid)
                {
                    outcomes.Add(new BackupPluginRestoreOutcome(
                        Plugin: plugin,
                        Status: BackupRestoreItemStatus.IntegrityCheckFailed,
                        TargetFilePath: item.TargetFilePath,
                        Message: item.Warnings.FirstOrDefault(w => w.Kind == BackupRestoreWarningKind.BackupIntegrityFailed)?.Message
                            ?? $"Backup integrity check failed for '{item.Entry.PluginFileName}'.",
                        Warnings: item.Warnings));
                    continue;
                }

                if (item.HasTargetAccessError)
                {
                    outcomes.Add(new BackupPluginRestoreOutcome(
                        Plugin: plugin,
                        Status: BackupRestoreItemStatus.Failed,
                        TargetFilePath: item.TargetFilePath,
                        Message: item.TargetAccessError,
                        Warnings: item.Warnings));
                    continue;
                }

                if (item.IsNoOp)
                {
                    outcomes.Add(new BackupPluginRestoreOutcome(
                        Plugin: plugin,
                        Status: BackupRestoreItemStatus.AlreadyMatchesPreClean,
                        TargetFilePath: item.TargetFilePath,
                        Message: $"'{item.Entry.PluginFileName}' already matches the pre-clean original ({item.Entry.FormattedPreCleanCrc32}).",
                        Warnings: item.Warnings));
                    continue;
                }

                var unconfirmedWarnings = item.Warnings
                    .Where(w => !effectiveConfirmation.IsConfirmed(w.Kind))
                    .ToArray();
                if (unconfirmedWarnings.Length > 0)
                {
                    outcomes.Add(new BackupPluginRestoreOutcome(
                        Plugin: plugin,
                        Status: BackupRestoreItemStatus.ConfirmationRequired,
                        TargetFilePath: item.TargetFilePath,
                        Message: $"Confirmation required before restoring '{item.Entry.PluginFileName}'.",
                        Warnings: unconfirmedWarnings));
                    continue;
                }

                if (AtomicFileWriter.IsFileReadOnly(item.TargetFilePath))
                {
                    outcomes.Add(new BackupPluginRestoreOutcome(
                        Plugin: plugin,
                        Status: BackupRestoreItemStatus.Failed,
                        TargetFilePath: item.TargetFilePath,
                        Message: $"Target Plugin '{item.TargetFilePath}' is marked ReadOnly. Clear the ReadOnly attribute before restoring.",
                        Warnings: item.Warnings));
                    continue;
                }

                var outcome = await ExecuteSinglePluginRestoreAsync(item, cancellationToken).ConfigureAwait(false);
                outcomes.Add(outcome);

                if (outcome.Status == BackupRestoreItemStatus.Restored && outcome.RestoredAtUtc is { } stampedAt)
                {
                    restoredTimestamps[plugin] = stampedAt;
                }
            }
        }
        finally
        {
            if (restoredTimestamps.Count > 0)
            {
                var updatedPlugins = new BackupPluginEntry[plan.Manifest.Plugins.Count];
                for (var i = 0; i < plan.Manifest.Plugins.Count; i++)
                {
                    var entry = plan.Manifest.Plugins[i];
                    updatedPlugins[i] = restoredTimestamps.TryGetValue(entry.Plugin, out var restoredAt)
                        ? entry with { RestoredAtUtc = restoredAt }
                        : entry;
                }

                var updatedManifest = plan.Manifest with { Plugins = updatedPlugins };
                await BackupManifestSerializer.WriteAtomicAsync(
                    plan.RunDirectoryPath,
                    updatedManifest,
                    CancellationToken.None).ConfigureAwait(false);
            }
        }

        return new BackupRestoreResult(
            RunDirectoryPath: plan.RunDirectoryPath,
            ActiveDataDirectory: plan.ActiveDataDirectory,
            Outcomes: outcomes,
            MasterDependentAdvisories: plan.MasterDependentAdvisories);
    }

    public Task<BackupDeleteResult> DeleteRunAsync(
        TargetGame game,
        string runDirectoryPath,
        string? backupRootOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runDirectoryPath);
        cancellationToken.ThrowIfCancellationRequested();

        var gameBackupDir = PathNormalization.NormalizeDirectoryPath(
            ResolveTargetGameBackupDirectory(game, backupRootOverride));
        var normalizedRunDir = PathNormalization.NormalizeDirectoryPath(runDirectoryPath);
        var parentDir = Path.GetDirectoryName(normalizedRunDir);

        if (string.IsNullOrEmpty(parentDir)
            || !parentDir.Equals(gameBackupDir, PathNormalization.PathComparison)
            || !PathNormalization.IsEqualOrSubdirectory(normalizedRunDir, gameBackupDir)
            || normalizedRunDir.Equals(gameBackupDir, PathNormalization.PathComparison))
        {
            throw new ArgumentException(
                $"Run directory '{runDirectoryPath}' must be a direct Backup run folder inside '{gameBackupDir}'.",
                nameof(runDirectoryPath));
        }

        if (!Directory.Exists(normalizedRunDir))
        {
            return Task.FromResult(new BackupDeleteResult(0, 0));
        }

        var bytesFreed = CalculateDirectorySizeBytes(normalizedRunDir);
        Directory.Delete(normalizedRunDir, recursive: true);
        return Task.FromResult(new BackupDeleteResult(1, bytesFreed));
    }

    public Task<BackupDeleteResult> ClearAllBackupsAsync(
        TargetGame game,
        string? backupRootOverride = null,
        CancellationToken cancellationToken = default)
    {
        var gameBackupDir = ResolveTargetGameBackupDirectory(game, backupRootOverride);
        if (!Directory.Exists(gameBackupDir))
        {
            return Task.FromResult(new BackupDeleteResult(0, 0));
        }

        var deletedRuns = 0;
        long bytesFreed = 0;

        foreach (var runDir in EnumerateDirectoriesSafe(gameBackupDir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            bytesFreed += CalculateDirectorySizeBytes(runDir);
            Directory.Delete(runDir, recursive: true);
            deletedRuns++;
        }

        return Task.FromResult(new BackupDeleteResult(deletedRuns, bytesFreed));
    }

    private async Task<(bool IsValid, uint? ActualCrc32, BackupRestoreWarning? Warning)> VerifyBackupIntegrityAsync(
        BackupPluginEntry entry,
        string backupFilePath,
        CancellationToken cancellationToken)
    {
        var plugin = entry.Plugin;
        if (!File.Exists(backupFilePath))
        {
            return (
                false,
                null,
                new BackupRestoreWarning(
                    BackupRestoreWarningKind.BackupIntegrityFailed,
                    plugin,
                    $"Backup file '{backupFilePath}' is missing and cannot be restored.",
                    ExpectedCrc32: entry.PreCleanCrc32,
                    ActualCrc32: null));
        }

        try
        {
            var actualCrc = await _crc32Hasher.ComputeCrc32Async(
                backupFilePath,
                bypassCache: true,
                cancellationToken).ConfigureAwait(false);

            if (actualCrc != entry.PreCleanCrc32)
            {
                return (
                    false,
                    actualCrc,
                    new BackupRestoreWarning(
                        BackupRestoreWarningKind.BackupIntegrityFailed,
                        plugin,
                        $"Backup file '{entry.PluginFileName}' failed CRC-32 integrity verification "
                        + $"(expected {entry.FormattedPreCleanCrc32}, found 0x{actualCrc:X8}). Restore aborted to protect Data/.",
                        ExpectedCrc32: entry.PreCleanCrc32,
                        ActualCrc32: actualCrc));
            }

            return (true, actualCrc, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (
                false,
                null,
                new BackupRestoreWarning(
                    BackupRestoreWarningKind.BackupIntegrityFailed,
                    plugin,
                    $"Could not read Backup file '{backupFilePath}' for integrity verification: {ex.Message}",
                    ExpectedCrc32: entry.PreCleanCrc32,
                    ActualCrc32: null));
        }
    }

    private async Task<BackupPluginRestoreOutcome> ExecuteSinglePluginRestoreAsync(
        BackupRestorePlanItem item,
        CancellationToken cancellationToken)
    {
        var plugin = item.Entry.Plugin;
        try
        {
            await AtomicFileWriter.CopyFileVerifiedAtomicAsync(
                item.BackupFilePath,
                item.TargetFilePath,
                item.Entry.PreCleanCrc32,
                "autoqac.restore.tmp",
                _atomicFileMover,
                cancellationToken).ConfigureAwait(false);

            return new BackupPluginRestoreOutcome(
                Plugin: plugin,
                Status: BackupRestoreItemStatus.Restored,
                TargetFilePath: item.TargetFilePath,
                RestoredAtUtc: _timeProvider.GetUtcNow(),
                Message: $"Restored '{item.Entry.PluginFileName}' from Backup.",
                Warnings: item.Warnings);
        }
        catch (InvalidDataException ex)
        {
            return new BackupPluginRestoreOutcome(
                Plugin: plugin,
                Status: BackupRestoreItemStatus.IntegrityCheckFailed,
                TargetFilePath: item.TargetFilePath,
                Message: ex.Message,
                Warnings: item.Warnings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new BackupPluginRestoreOutcome(
                Plugin: plugin,
                Status: BackupRestoreItemStatus.Failed,
                TargetFilePath: item.TargetFilePath,
                Message: $"Failed to restore '{item.Entry.PluginFileName}': {ex.Message}",
                Warnings: item.Warnings);
        }
    }

    private static IReadOnlyList<BackupPluginEntry> SelectManifestEntries(
        BackupManifest manifest,
        IReadOnlyList<PluginKey>? selectedPlugins)
    {
        if (selectedPlugins is null)
        {
            return manifest.Plugins;
        }

        if (selectedPlugins.Count == 0)
        {
            throw new ArgumentException("At least one Plugin must be selected when specifying selectedPlugins.", nameof(selectedPlugins));
        }

        var requestedSet = new HashSet<PluginKey>();
        foreach (var plugin in selectedPlugins)
        {
            if (plugin.IsNull)
            {
                throw new ArgumentException("Selected PluginKey must not be null.", nameof(selectedPlugins));
            }

            requestedSet.Add(plugin);
        }

        var matched = new List<BackupPluginEntry>(requestedSet.Count);
        var matchedKeys = new HashSet<PluginKey>();
        foreach (var entry in manifest.Plugins)
        {
            if (requestedSet.Contains(entry.Plugin))
            {
                matched.Add(entry);
                matchedKeys.Add(entry.Plugin);
            }
        }

        foreach (var requested in requestedSet)
        {
            if (!matchedKeys.Contains(requested))
            {
                throw new KeyNotFoundException(
                    $"Plugin '{requested.FileName}' was not found in Backup run '{manifest.RunId}'.");
            }
        }

        return matched;
    }

    private static IReadOnlyList<BackupMasterDependentAdvisory> ComputeMasterDependentAdvisories(
        BackupManifest manifest,
        IReadOnlyList<BackupPluginEntry> selectedEntries)
    {
        if (manifest.Plugins.Count <= 1 || selectedEntries.Count == manifest.Plugins.Count)
        {
            return Array.Empty<BackupMasterDependentAdvisory>();
        }

        var selectedSet = new HashSet<PluginKey>(selectedEntries.Select(static e => e.Plugin));
        var orderByPlugin = new Dictionary<PluginKey, int>(manifest.Plugins.Count);
        var directDependents = new Dictionary<PluginKey, List<PluginKey>>();

        for (var i = 0; i < manifest.Plugins.Count; i++)
        {
            var entry = manifest.Plugins[i];
            var plugin = entry.Plugin;
            orderByPlugin[plugin] = i;

            foreach (var depFileName in entry.CleanedMasterDependencies)
            {
                var masterKey = PluginKey.Parse(depFileName);
                if (!directDependents.TryGetValue(masterKey, out var list))
                {
                    list = [];
                    directDependents[masterKey] = list;
                }

                list.Add(plugin);
            }
        }

        var advisories = new List<BackupMasterDependentAdvisory>();
        foreach (var entry in selectedEntries)
        {
            var masterKey = entry.Plugin;
            if (!directDependents.ContainsKey(masterKey))
            {
                continue;
            }

            var visited = new HashSet<PluginKey> { masterKey };
            var queue = new Queue<PluginKey>();
            queue.Enqueue(masterKey);

            var unRestoredDependents = new List<PluginKey>();
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (!directDependents.TryGetValue(current, out var children))
                {
                    continue;
                }

                foreach (var child in children)
                {
                    if (!visited.Add(child))
                    {
                        continue;
                    }

                    queue.Enqueue(child);
                    if (!selectedSet.Contains(child))
                    {
                        unRestoredDependents.Add(child);
                    }
                }
            }

            if (unRestoredDependents.Count == 0)
            {
                continue;
            }

            unRestoredDependents.Sort((a, b) => orderByPlugin[a].CompareTo(orderByPlugin[b]));
            var dependentListText = string.Join(", ", unRestoredDependents.Select(static d => d.FileName));
            advisories.Add(new BackupMasterDependentAdvisory(
                MasterPlugin: masterKey,
                DependentPlugins: unRestoredDependents,
                Message: $"Restoring Master '{masterKey.FileName}' may affect same-run cleaned dependent Plugin(s): {dependentListText}. Consider restoring them or the whole run."));
        }

        return advisories;
    }

    private static IEnumerable<string> EnumerateDirectoriesSafe(string path)
    {
        try
        {
            return Directory.EnumerateDirectories(path, "*", SearchOption.TopDirectoryOnly).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    private static IEnumerable<string> EnumerateFilesSafe(string path, SearchOption option)
    {
        try
        {
            return Directory.EnumerateFiles(path, "*", option).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    private static long CalculateDirectorySizeBytes(string directoryPath)
    {
        long total = 0;
        foreach (var file in EnumerateFilesSafe(directoryPath, SearchOption.AllDirectories))
        {
            total += TryGetFileLength(file);
        }

        return total;
    }

    private static long TryGetFileLength(string filePath)
    {
        try
        {
            return new FileInfo(filePath).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private readonly record struct RetentionScopeKey(TargetGame TargetGame, string DataPath, PluginKey Plugin)
    {
        public bool Equals(RetentionScopeKey other)
            => TargetGame == other.TargetGame
                && PathNormalization.PathComparer.Equals(DataPath, other.DataPath)
                && Plugin.Equals(other.Plugin);

        public override int GetHashCode()
            => HashCode.Combine(
                TargetGame,
                PathNormalization.PathComparer.GetHashCode(DataPath),
                Plugin.GetHashCode());
    }

    private sealed class RunBackupSession : IRunBackupSession
    {
        private readonly IAtomicFileMover _atomicFileMover;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly List<BackupPluginEntry> _committedEntries = [];
        private readonly Dictionary<PluginKey, string> _uncommittedFileNames = [];
        private readonly DateTimeOffset _createdAtUtc;
        private int _hasCommittedBackups;

        public RunBackupSession(
            Guid runId,
            TargetGame targetGame,
            string dataDirectory,
            DateTimeOffset createdAtUtc,
            string runDirectoryPath,
            IAtomicFileMover atomicFileMover)
        {
            RunId = runId;
            TargetGame = targetGame;
            DataDirectory = dataDirectory;
            _createdAtUtc = createdAtUtc;
            RunDirectoryPath = runDirectoryPath;
            _atomicFileMover = atomicFileMover;
        }

        public Guid RunId { get; }
        public TargetGame TargetGame { get; }
        public string DataDirectory { get; }
        public string RunDirectoryPath { get; }
        public bool HasCommittedBackups => Volatile.Read(ref _hasCommittedBackups) != 0;

        public async Task<BackupCopyResult> CopyPluginForBackupAsync(
            PluginKey plugin,
            string sourcePluginPath,
            uint expectedPreCleanCrc32,
            CancellationToken cancellationToken = default)
        {
            if (plugin.IsNull)
            {
                throw new ArgumentException("PluginKey must not be null.", nameof(plugin));
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(sourcePluginPath);
            if (!File.Exists(sourcePluginPath))
            {
                throw new FileNotFoundException($"Source Plugin file not found for Backup: '{sourcePluginPath}'.", sourcePluginPath);
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var sourceDir = Path.GetDirectoryName(sourcePluginPath) ?? DataDirectory;
                var exactFileName = AtomicFileWriter.ResolveExactFileNameOnDisk(sourceDir, Path.GetFileName(sourcePluginPath));
                var destinationPath = Path.Combine(RunDirectoryPath, exactFileName);

                try
                {
                    var (bytesCopied, verifiedCrc) = await AtomicFileWriter.CopyFileVerifiedAtomicAsync(
                        sourcePluginPath,
                        destinationPath,
                        expectedPreCleanCrc32,
                        "backup.tmp",
                        _atomicFileMover,
                        cancellationToken).ConfigureAwait(false);

                    _uncommittedFileNames[plugin] = exactFileName;
                    return new BackupCopyResult(plugin, destinationPath, bytesCopied, verifiedCrc);
                }
                catch
                {
                    CleanupEmptyRunDirectoryIfUncommitted();
                    throw;
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task RecordCommittedPluginAsync(
            BackupPluginEntry entry,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (!PluginKey.TryParse(entry.PluginFileName, out var entryPlugin))
            {
                throw new ArgumentException($"Invalid PluginFileName '{entry.PluginFileName}'.", nameof(entry));
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(RunDirectoryPath);

                var existingIndex = _committedEntries.FindIndex(e => e.Plugin.Equals(entryPlugin));
                if (existingIndex >= 0)
                {
                    _committedEntries[existingIndex] = entry;
                }
                else
                {
                    _committedEntries.Add(entry);
                }

                _uncommittedFileNames.Remove(entryPlugin);

                var manifest = new BackupManifest
                {
                    SchemaVersion = BackupManifest.CurrentSchemaVersion,
                    RunId = RunId,
                    CreatedAtUtc = _createdAtUtc,
                    TargetGame = TargetGame,
                    DataPath = DataDirectory,
                    Plugins = _committedEntries.ToArray()
                };

                await BackupManifestSerializer.WriteAtomicAsync(RunDirectoryPath, manifest, cancellationToken)
                    .ConfigureAwait(false);
                Volatile.Write(ref _hasCommittedBackups, 1);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task DiscardUncommittedBackupAsync(
            PluginKey plugin,
            CancellationToken cancellationToken = default)
        {
            if (plugin.IsNull)
            {
                return;
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_committedEntries.Any(e => e.Plugin.Equals(plugin)))
                {
                    return;
                }

                var fileName = _uncommittedFileNames.TryGetValue(plugin, out var exactName)
                    ? exactName
                    : plugin.FileName;
                _uncommittedFileNames.Remove(plugin);

                AtomicFileWriter.TryDeleteFile(Path.Combine(RunDirectoryPath, fileName));
                CleanupEmptyRunDirectoryIfUncommitted();
            }
            finally
            {
                _gate.Release();
            }
        }

        private void CleanupEmptyRunDirectoryIfUncommitted()
        {
            if (_committedEntries.Count == 0
                && Directory.Exists(RunDirectoryPath)
                && !Directory.EnumerateFileSystemEntries(RunDirectoryPath).Any())
            {
                AtomicFileWriter.TryDeleteDirectoryRecursive(RunDirectoryPath);
            }
        }
    }
}
