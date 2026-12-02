using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AutoQACNative.Core.Storage;

/// <summary>
/// Implements ADR-0003 copy-first atomic in-place Plugin commit and storage pre-flight validation.
/// </summary>
public sealed class PluginCommitService : IPluginCommitService
{
    public const long SinglePluginFloorOverheadBytes = 64L * 1024 * 1024;

    private readonly IBackupService _backupService;
    private readonly IPluginCrc32Hasher _crc32Hasher;
    private readonly IDiskSpaceProbe _diskSpaceProbe;
    private readonly IAtomicFileMover _atomicFileMover;
    private readonly IAppConfigRootWritabilityProbe _writabilityProbe;
    private readonly IAppPaths _paths;
    private readonly ILogger<PluginCommitService> _logger;

    public PluginCommitService(
        IAppPaths paths,
        IBackupService backupService,
        IPluginCrc32Hasher crc32Hasher,
        IDiskSpaceProbe? diskSpaceProbe = null,
        IAtomicFileMover? atomicFileMover = null,
        IAppConfigRootWritabilityProbe? writabilityProbe = null,
        ILogger<PluginCommitService>? logger = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _backupService = backupService ?? throw new ArgumentNullException(nameof(backupService));
        _crc32Hasher = crc32Hasher ?? throw new ArgumentNullException(nameof(crc32Hasher));
        _diskSpaceProbe = diskSpaceProbe ?? SystemDiskSpaceProbe.Instance;
        _atomicFileMover = atomicFileMover ?? SystemAtomicFileMover.Instance;
        _writabilityProbe = writabilityProbe ?? FileSystemConfigRootWritabilityProbe.Instance;
        _logger = logger ?? NullLogger<PluginCommitService>.Instance;
    }

    public StoragePreFlightResult ValidateRunStoragePreFlight(RunStoragePreFlightRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DataDirectory);
        ArgumentNullException.ThrowIfNull(request.QueuedPlugins);

        var normalizedDataDir = PathNormalization.NormalizeDirectoryPath(request.DataDirectory);
        var (largestPluginBytes, totalQueuedBytes) = MeasureQueuedPluginSizes(normalizedDataDir, request.QueuedPlugins);

        if (request.IsDryRun)
        {
            return new StoragePreFlightResult(
                HardErrors: Array.Empty<string>(),
                Warnings: Array.Empty<CleaningWarning>(),
                LargestQueuedPluginBytes: largestPluginBytes,
                TotalQueuedPluginBytes: totalQueuedBytes);
        }

        var hardErrors = new List<string>();
        var warnings = new List<CleaningWarning>();
        var volumeBudgets = new Dictionary<string, VolumeSpaceBudget>(PathNormalization.PathComparer);
        var singlePluginFloor = largestPluginBytes + SinglePluginFloorOverheadBytes;

        if (!Directory.Exists(normalizedDataDir))
        {
            hardErrors.Add($"Active Data directory '{normalizedDataDir}' does not exist.");
        }

        if (!string.IsNullOrWhiteSpace(request.AlternateOutputDirectory))
        {
            var validation = AlternateOutputService.ValidateOutputDirectoryCore(
                normalizedDataDir,
                request.AlternateOutputDirectory);
            if (!validation.IsValid || validation.NormalizedOutputDirectory is null)
            {
                hardErrors.Add(validation.ErrorMessage
                    ?? $"Alternate Output Directory '{request.AlternateOutputDirectory}' is invalid.");
            }
            else
            {
                ValidateDirectoryWritable(validation.NormalizedOutputDirectory, "Alternate Output Directory", hardErrors);
                AccumulateVolumeBudget(volumeBudgets, validation.NormalizedOutputDirectory, singlePluginFloor, totalQueuedBytes);

                if (request.AlternateOutputAsZip)
                {
                    ValidateDirectoryWritable(_paths.TempRunsRootDirectory, "Temporary staging root", hardErrors);
                    AccumulateVolumeBudget(volumeBudgets, _paths.TempRunsRootDirectory, singlePluginFloor, totalQueuedBytes);
                }
            }
        }
        else if (Directory.Exists(normalizedDataDir))
        {
            ValidateDirectoryWritable(normalizedDataDir, "Active Data directory", hardErrors);
            AccumulateVolumeBudget(volumeBudgets, normalizedDataDir, singlePluginFloor, largestPluginBytes);

            if (request.CreateBackup)
            {
                string? gameBackupDir = null;
                try
                {
                    gameBackupDir = _backupService.ResolveTargetGameBackupDirectory(
                        request.TargetGame,
                        request.BackupRootOverride);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    hardErrors.Add($"Configured Backup root '{request.BackupRootOverride}' is not a valid directory path: {ex.Message}");
                }

                if (gameBackupDir is not null)
                {
                    if (_backupService.IsBackupRootInsideDataDirectory(normalizedDataDir, request.BackupRootOverride))
                    {
                        warnings.Add(new CleaningWarning(
                            CleaningWarningCategory.General,
                            $"Configured Backup root '{_backupService.ResolveBackupRoot(request.BackupRootOverride)}' lies inside active Data/ directory '{normalizedDataDir}'. "
                            + "Storing Backups inside Data/ can pollute Mod Organizer 2 Overwrite or Vortex Data folders."));
                    }

                    ValidateDirectoryWritable(gameBackupDir, "Backup directory", hardErrors);
                    AccumulateVolumeBudget(volumeBudgets, gameBackupDir, singlePluginFloor, totalQueuedBytes);
                }
            }
        }

        foreach (var (volumeKey, budget) in volumeBudgets)
        {
            var available = _diskSpaceProbe.TryGetAvailableFreeSpaceBytes(budget.SamplePath);
            if (available is not { } freeBytes)
            {
                continue;
            }

            if (freeBytes < budget.HardFloorBytes)
            {
                hardErrors.Add(
                    $"Insufficient free disk space on volume '{volumeKey}': requires at least {budget.HardFloorBytes:N0} bytes "
                    + $"(largest queued Plugin + 64 MiB floor), only {freeBytes:N0} bytes available.");
            }
            else if (freeBytes < budget.CumulativeBytes)
            {
                warnings.Add(new CleaningWarning(
                    CleaningWarningCategory.General,
                    $"Low free disk space on volume '{volumeKey}': {freeBytes:N0} bytes available is below the worst-case queued total of {budget.CumulativeBytes:N0} bytes. "
                    + "Cleaning can proceed, and space will be re-checked before writing each Plugin."));
            }
        }

        return new StoragePreFlightResult(
            HardErrors: hardErrors,
            Warnings: warnings,
            LargestQueuedPluginBytes: largestPluginBytes,
            TotalQueuedPluginBytes: totalQueuedBytes);
    }

    public async Task<InPlacePluginCommitResult> CommitInPlaceAsync(
        InPlacePluginCommitRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Plugin.IsNull)
        {
            throw new ArgumentException("PluginKey must not be null.", nameof(request));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.DataDirectory);
        ArgumentNullException.ThrowIfNull(request.PatchedPayload);

        if (request.CreateBackup && request.BackupSession is null)
        {
            throw new ArgumentException(
                "A BackupSession must be provided when CreateBackup is true.",
                nameof(request));
        }

        var normalizedDataDir = PathNormalization.NormalizeDirectoryPath(request.DataDirectory);
        var exactFileName = AtomicFileWriter.ResolveExactFileNameOnDisk(normalizedDataDir, request.Plugin.FileName);
        var targetPath = Path.Combine(normalizedDataDir, exactFileName);
        var targetInfo = new FileInfo(targetPath);
        if (!targetInfo.Exists)
        {
            return new InPlacePluginCommitResult
            {
                Plugin = request.Plugin,
                Status = PluginCommitStatus.Failed,
                ErrorMessage = $"Target Plugin '{targetPath}' does not exist on disk."
            };
        }

        var preCleanFileSize = targetInfo.Length;
        var preCleanCrc32 = request.PreCleanCrc32
            ?? await _crc32Hasher.ComputeCrc32Async(targetPath, bypassCache: true, cancellationToken)
                .ConfigureAwait(false);

        // Zero-change guard: 0 ITMs and 0 UDRs -> AlreadyClean with zero Backup or disk write.
        if (request.ItmRemoved <= 0 && request.UdrRepaired <= 0)
        {
            return new InPlacePluginCommitResult
            {
                Plugin = request.Plugin,
                Status = PluginCommitStatus.AlreadyClean,
                PreCleanCrc32 = preCleanCrc32,
                PostCleanCrc32 = preCleanCrc32,
                PreCleanFileSize = preCleanFileSize,
                PostCleanFileSize = preCleanFileSize,
                BackupCreated = false
            };
        }

        var postCleanFileSize = request.PatchedPayload.Length;
        var postCleanCrc32 = await request.PatchedPayload.ComputeCrc32Async(_crc32Hasher, cancellationToken)
            .ConfigureAwait(false);

        var metrics = new CommitMetrics(request.Plugin, preCleanCrc32, postCleanCrc32, preCleanFileSize, postCleanFileSize);

        // Identical CRC-32 guard (matching xEdit TargetHoldsWritten gate): no effective byte change.
        if (postCleanCrc32 == preCleanCrc32)
        {
            return new InPlacePluginCommitResult
            {
                Plugin = request.Plugin,
                Status = PluginCommitStatus.AlreadyClean,
                PreCleanCrc32 = preCleanCrc32,
                PostCleanCrc32 = postCleanCrc32,
                PreCleanFileSize = preCleanFileSize,
                PostCleanFileSize = postCleanFileSize,
                BackupCreated = false
            };
        }

        // Explicit ReadOnly check: never silently clear file attributes.
        if (AtomicFileWriter.IsFileReadOnly(targetPath))
        {
            return metrics.ToFailed(
                $"Target Plugin '{targetPath}' is marked ReadOnly. Clear the ReadOnly attribute before cleaning.");
        }

        // Pragmatic per-Plugin free-disk-space re-check across required volumes before writing.
        var spaceError = CheckPerPluginFreeSpace(
            normalizedDataDir,
            request.CreateBackup ? request.BackupSession!.RunDirectoryPath : null,
            preCleanFileSize,
            postCleanFileSize);
        if (spaceError is not null)
        {
            return metrics.ToFailed(spaceError);
        }

        BackupCopyResult? backupCopy = null;
        string? tempPath = null;
        var committed = false;

        try
        {
            // Step 1: Copy-first Backup before touching target Data/.
            if (request.CreateBackup)
            {
                try
                {
                    backupCopy = await request.BackupSession!.CopyPluginForBackupAsync(
                        request.Plugin,
                        targetPath,
                        preCleanCrc32,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    await TryDiscardUncommittedBackupAsync(request.BackupSession, request.Plugin).ConfigureAwait(false);
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    await TryDiscardUncommittedBackupAsync(request.BackupSession, request.Plugin).ConfigureAwait(false);
                    return metrics.ToFailed(
                        $"Backup creation failed for '{exactFileName}'; target Plugin was left untouched: {ex.Message}");
                }
            }

            // Step 2: Write patched bytes to a same-directory temporary file with WriteThrough flush.
            tempPath = AtomicFileWriter.BuildPluginTempFilePath(normalizedDataDir, exactFileName);
            try
            {
                await AtomicFileWriter.WriteStreamDurableAsync(
                    tempPath,
                    (stream, ct) => request.PatchedPayload.WriteToStreamAsync(stream, ct),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                AtomicFileWriter.TryDeleteFile(tempPath);
                await TryDiscardUncommittedBackupAsync(request.BackupSession, request.Plugin).ConfigureAwait(false);
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AtomicFileWriter.TryDeleteFile(tempPath);
                await TryDiscardUncommittedBackupAsync(request.BackupSession, request.Plugin).ConfigureAwait(false);
                return metrics.ToFailed(
                    $"Failed to write temporary staged Plugin '{exactFileName}'; target Plugin was left untouched: {ex.Message}");
            }

            // Final cooperative cancellation check before releasing handles and entering atomic replace.
            if (cancellationToken.IsCancellationRequested)
            {
                AtomicFileWriter.TryDeleteFile(tempPath);
                await TryDiscardUncommittedBackupAsync(request.BackupSession, request.Plugin).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }

            // Step 3: Dispose target Plugin reader handles before entering the non-cancellable commit window.
            if (request.ReleaseReaderHandlesAsync is not null)
            {
                await request.ReleaseReaderHandlesAsync().ConfigureAwait(false);
            }

            // Step 4: Non-cancellable atomic replace via File.Move(temp, target, overwrite: true).
            request.OnEnteringNonCancellableCommit?.Invoke();
            try
            {
                _atomicFileMover.MoveOverwrite(tempPath, targetPath);
                committed = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AtomicFileWriter.TryDeleteFile(tempPath);

                var recovered = false;
                var targetCompromised = await IsTargetCompromisedAsync(targetPath, preCleanCrc32).ConfigureAwait(false);
                if (targetCompromised && backupCopy is not null)
                {
                    recovered = await TryRecoverTargetFromVerifiedBackupAsync(
                        backupCopy.BackupFilePath,
                        targetPath,
                        preCleanCrc32).ConfigureAwait(false);
                }

                // Discard the uncommitted backup whenever the original file is intact or successfully recovered,
                // avoiding unindexed backup folders with no manifest.json. Preserve it only if manual recovery is needed.
                var keepBackupForManualRecovery = targetCompromised && !recovered && backupCopy is not null;
                if (!keepBackupForManualRecovery)
                {
                    await TryDiscardUncommittedBackupAsync(request.BackupSession, request.Plugin).ConfigureAwait(false);
                }

                var recoveryNote = targetCompromised
                    ? recovered
                        ? " Original Plugin was automatically recovered from the verified Backup."
                        : " Target Plugin may be compromised and automatic recovery from Backup failed; restore manually from Backup."
                    : " Original Plugin remained intact.";

                return metrics.ToFailed(
                    $"Atomic replacement failed for '{exactFileName}': {ex.Message}{recoveryNote}",
                    backupCreated: keepBackupForManualRecovery,
                    backupFilePath: keepBackupForManualRecovery ? backupCopy?.BackupFilePath : null,
                    recoveredOriginalFromBackup: recovered);
            }

            // Step 5: Atomically index the committed Plugin in manifest.json.
            if (request.CreateBackup && backupCopy is not null)
            {
                var masterDeps = request.SameRunCleanedMasterDependencies
                    .Where(static m => !m.IsNull)
                    .Select(m => AtomicFileWriter.ResolveExactFileNameOnDisk(normalizedDataDir, m.FileName))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                await request.BackupSession!.RecordCommittedPluginAsync(
                    new BackupPluginEntry
                    {
                        PluginFileName = exactFileName,
                        PreCleanCrc32 = preCleanCrc32,
                        PostCleanCrc32 = postCleanCrc32,
                        PreCleanFileSize = preCleanFileSize,
                        PostCleanFileSize = postCleanFileSize,
                        ItmRemoved = request.ItmRemoved,
                        UdrRepaired = request.UdrRepaired,
                        CleanedMasterDependencies = masterDeps
                    },
                    CancellationToken.None).ConfigureAwait(false);
            }

            return new InPlacePluginCommitResult
            {
                Plugin = request.Plugin,
                Status = PluginCommitStatus.Committed,
                PreCleanCrc32 = preCleanCrc32,
                PostCleanCrc32 = postCleanCrc32,
                PreCleanFileSize = preCleanFileSize,
                PostCleanFileSize = postCleanFileSize,
                BackupCreated = backupCopy is not null,
                BackupFilePath = backupCopy?.BackupFilePath
            };
        }
        finally
        {
            if (!committed)
            {
                AtomicFileWriter.TryDeleteFile(tempPath);
            }
        }
    }

    private void ValidateDirectoryWritable(string directoryPath, string label, List<string> hardErrors)
    {
        try
        {
            _writabilityProbe.EnsureWritable(directoryPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or PathTooLongException or ArgumentException)
        {
            hardErrors.Add($"{label} '{directoryPath}' is not writable: {ex.Message}");
        }
    }

    private string? CheckPerPluginFreeSpace(
        string dataDirectory,
        string? backupDirectory,
        long backupBytesNeeded,
        long tempBytesNeeded)
    {
        var budgets = new Dictionary<string, VolumeSpaceBudget>(PathNormalization.PathComparer);
        AccumulateVolumeBudget(budgets, dataDirectory, hardFloorBytes: 0, cumulativeBytes: tempBytesNeeded);
        if (!string.IsNullOrWhiteSpace(backupDirectory))
        {
            AccumulateVolumeBudget(budgets, backupDirectory, hardFloorBytes: 0, cumulativeBytes: backupBytesNeeded);
        }

        foreach (var (volumeKey, budget) in budgets)
        {
            var available = _diskSpaceProbe.TryGetAvailableFreeSpaceBytes(budget.SamplePath);
            if (available is { } freeBytes && freeBytes < budget.CumulativeBytes)
            {
                return $"Insufficient free disk space on volume '{volumeKey}': need {budget.CumulativeBytes:N0} bytes, only {freeBytes:N0} bytes available.";
            }
        }

        return null;
    }

    private void AccumulateVolumeBudget(
        Dictionary<string, VolumeSpaceBudget> budgets,
        string path,
        long hardFloorBytes,
        long cumulativeBytes)
    {
        var volumeKey = _diskSpaceProbe.GetVolumeKey(path);
        if (string.IsNullOrWhiteSpace(volumeKey))
        {
            return;
        }

        if (budgets.TryGetValue(volumeKey, out var existing))
        {
            budgets[volumeKey] = new VolumeSpaceBudget(
                existing.SamplePath,
                Math.Max(existing.HardFloorBytes, hardFloorBytes),
                existing.CumulativeBytes + cumulativeBytes);
        }
        else
        {
            budgets[volumeKey] = new VolumeSpaceBudget(path, hardFloorBytes, cumulativeBytes);
        }
    }

    private static (long LargestBytes, long TotalBytes) MeasureQueuedPluginSizes(
        string dataDirectory,
        IReadOnlyList<PluginKey> queuedPlugins)
    {
        long largest = 0;
        long total = 0;

        foreach (var plugin in queuedPlugins)
        {
            if (plugin.IsNull)
            {
                continue;
            }

            var filePath = Path.Combine(dataDirectory, plugin.FileName);
            if (!File.Exists(filePath))
            {
                continue;
            }

            try
            {
                var length = new FileInfo(filePath).Length;
                if (length > largest)
                {
                    largest = length;
                }

                total += length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Non-readable files are surfaced during plugin load/pre-flight.
            }
        }

        return (largest, total);
    }

    private async Task<bool> IsTargetCompromisedAsync(string targetPath, uint expectedPreCleanCrc32)
    {
        if (!File.Exists(targetPath))
        {
            return true;
        }

        try
        {
            var currentCrc = await _crc32Hasher.ComputeCrc32Async(
                targetPath,
                bypassCache: true,
                CancellationToken.None).ConfigureAwait(false);
            return currentCrc != expectedPreCleanCrc32;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private async Task<bool> TryRecoverTargetFromVerifiedBackupAsync(
        string backupFilePath,
        string targetPath,
        uint expectedPreCleanCrc32)
    {
        if (!File.Exists(backupFilePath))
        {
            return false;
        }

        try
        {
            await AtomicFileWriter.CopyFileVerifiedAtomicAsync(
                backupFilePath,
                targetPath,
                expectedPreCleanCrc32,
                "autoqac.recover.tmp",
                _atomicFileMover,
                CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _logger.LogError(ex, "Automatic recovery from Backup failed for '{TargetPath}'.", targetPath);
            return false;
        }
    }

    private static async Task TryDiscardUncommittedBackupAsync(IRunBackupSession? session, PluginKey plugin)
    {
        if (session is null)
        {
            return;
        }

        try
        {
            await session.DiscardUncommittedBackupAsync(plugin, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup of uncommitted Backup file.
        }
    }

    private readonly record struct VolumeSpaceBudget(
        string SamplePath,
        long HardFloorBytes,
        long CumulativeBytes);

    private readonly record struct CommitMetrics(
        PluginKey Plugin,
        uint PreCleanCrc32,
        uint PostCleanCrc32,
        long PreCleanFileSize,
        long PostCleanFileSize)
    {
        public InPlacePluginCommitResult ToFailed(
            string errorMessage,
            bool backupCreated = false,
            string? backupFilePath = null,
            bool recoveredOriginalFromBackup = false)
            => new()
            {
                Plugin = Plugin,
                Status = PluginCommitStatus.Failed,
                PreCleanCrc32 = PreCleanCrc32,
                PostCleanCrc32 = PostCleanCrc32,
                PreCleanFileSize = PreCleanFileSize,
                PostCleanFileSize = PostCleanFileSize,
                BackupCreated = backupCreated,
                BackupFilePath = backupFilePath,
                RecoveredOriginalFromBackup = recoveredOriginalFromBackup,
                ErrorMessage = errorMessage
            };
    }
}
