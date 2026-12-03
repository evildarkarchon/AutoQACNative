using System.Globalization;
using System.Text.Json;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AutoQACNative.Core.Reporting;

/// <summary>
/// Manages atomic persisted Cleaning Report history per Target Game with newest-10 retention,
/// fail-open corrupt JSON handling, Backup-safe history clearing, and live historical action verification.
/// </summary>
public sealed class ReportHistoryService : IReportHistoryService
{
    private readonly IAppPaths _paths;
    private readonly IJsonReportFormatter _jsonFormatter;
    private readonly IBackupService _backupService;
    private readonly ILogger<ReportHistoryService> _logger;

    public ReportHistoryService(
        IAppPaths paths,
        IJsonReportFormatter jsonFormatter,
        IBackupService backupService,
        ILogger<ReportHistoryService>? logger = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _jsonFormatter = jsonFormatter ?? throw new ArgumentNullException(nameof(jsonFormatter));
        _backupService = backupService ?? throw new ArgumentNullException(nameof(backupService));
        _logger = logger ?? NullLogger<ReportHistoryService>.Instance;
    }

    public string GetReportsDirectory(TargetGame game)
    {
        ValidateTargetGame(game);
        return PathNormalization.NormalizeDirectoryPath(_paths.GetTargetGameReportsDirectory(game));
    }

    public string BuildReportFileName(Guid runId, DateTimeOffset completedAtUtc)
    {
        if (runId == Guid.Empty)
        {
            throw new ArgumentException("RunId must not be empty.", nameof(runId));
        }

        var utc = completedAtUtc.ToUniversalTime();
        var timestamp = utc.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        var shortRunId = runId.ToString("N")[..8];
        return $"{timestamp}_{shortRunId}.json";
    }

    public async Task<ReportHistoryPersistResult> PersistReportAsync(
        CleaningRunReport report,
        ReportHistoryPersistOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        ValidateTargetGame(report.TargetGame);
        if (report.RunId == Guid.Empty)
        {
            throw new ArgumentException("Report RunId must not be empty.", nameof(report));
        }

        var effectiveOptions = options ?? new ReportHistoryPersistOptions();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(effectiveOptions.MaxUncompressedBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(effectiveOptions.MaxRetainedReports);

        var reportsDir = GetReportsDirectory(report.TargetGame);
        var fileName = BuildReportFileName(report.RunId, report.CompletedAtUtc);
        var filePath = Path.Combine(reportsDir, fileName);

        var formatted = _jsonFormatter.Format(
            report,
            new JsonReportFormatOptions
            {
                MaxUncompressedBytes = effectiveOptions.MaxUncompressedBytes,
                AppVersion = effectiveOptions.AppVersion,
                EnvironmentBadge = effectiveOptions.EnvironmentBadge,
                BackupRunId = effectiveOptions.BackupRunId,
                OutputArchivePath = effectiveOptions.OutputArchivePath
            });

        // Validate round-trip deserialization BEFORE committing to disk so invalid payloads never leave corrupt files behind.
        var persistedDoc = _jsonFormatter.Deserialize(formatted.Utf8Bytes);

        await AtomicFileWriter.WriteAllBytesAsync(filePath, formatted.Utf8Bytes, cancellationToken)
            .ConfigureAwait(false);

        var persistedReport = new PersistedCleaningReport
        {
            FilePath = filePath,
            FileName = fileName,
            FileSizeBytes = formatted.Utf8Bytes.LongLength,
            Document = persistedDoc
        };

        var (prunedCount, bytesFreed, warnings) = await PruneExcessReportsAsync(
            report.TargetGame,
            effectiveOptions.MaxRetainedReports,
            cancellationToken).ConfigureAwait(false);

        return new ReportHistoryPersistResult
        {
            PersistedReport = persistedReport,
            PrunedReportCount = prunedCount,
            BytesFreedByPruning = bytesFreed,
            Warnings = warnings
        };
    }

    public async Task<ReportHistoryListResult> ListReportsAsync(
        TargetGame game,
        CancellationToken cancellationToken = default)
    {
        var reportsDir = GetReportsDirectory(game);
        if (!Directory.Exists(reportsDir))
        {
            return new ReportHistoryListResult(
                TargetGame: game,
                ReportsDirectory: reportsDir,
                Reports: Array.Empty<PersistedCleaningReport>(),
                Warnings: Array.Empty<ReportHistoryWarning>());
        }

        var reports = new List<PersistedCleaningReport>();
        var warnings = new List<ReportHistoryWarning>();

        foreach (var filePath in EnumerateReportJsonFilesSafe(reportsDir))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var (loaded, warning) = await TryLoadReportFileAsync(filePath, cancellationToken)
                .ConfigureAwait(false);
            if (loaded is not null)
            {
                reports.Add(loaded);
            }
            else if (warning is not null)
            {
                warnings.Add(warning);
            }
        }

        SortReportsNewestFirst(reports);

        return new ReportHistoryListResult(
            TargetGame: game,
            ReportsDirectory: reportsDir,
            Reports: reports,
            Warnings: warnings);
    }

    public async Task<PersistedCleaningReport?> GetLatestReportAsync(
        TargetGame game,
        CancellationToken cancellationToken = default)
    {
        var listed = await ListReportsAsync(game, cancellationToken).ConfigureAwait(false);
        return listed.Reports.Count > 0 ? listed.Reports[0] : null;
    }

    public async Task<PersistedCleaningReport?> LoadReportAsync(
        string reportFilePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportFilePath);
        if (!File.Exists(reportFilePath))
        {
            return null;
        }

        var (loaded, _) = await TryLoadReportFileAsync(reportFilePath, cancellationToken)
            .ConfigureAwait(false);
        return loaded;
    }

    public Task<ReportHistoryClearResult> ClearHistoryAsync(
        TargetGame game,
        CancellationToken cancellationToken = default)
    {
        var reportsDir = GetReportsDirectory(game);
        if (!Directory.Exists(reportsDir))
        {
            return Task.FromResult(new ReportHistoryClearResult(0, 0));
        }

        var deletedCount = 0;
        long bytesFreed = 0;

        foreach (var filePath in EnumerateReportJsonFilesSafe(reportsDir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var length = TryGetFileLength(filePath);
                File.Delete(filePath);
                bytesFreed += length;
                deletedCount++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(
                    ex,
                    "Could not delete persisted Cleaning Report '{ReportFilePath}' during ClearHistory.",
                    filePath);
            }
        }

        return Task.FromResult(new ReportHistoryClearResult(deletedCount, bytesFreed));
    }

    public async Task<HistoricalReportActionAvailability> VerifyHistoricalActionsAsync(
        PersistedCleaningReport report,
        string? activeDataDirectory,
        string? backupRootOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(report.Document);
        ArgumentNullException.ThrowIfNull(report.Report);

        var runReport = report.Report;
        var normalizedActiveData = PathNormalization.TryNormalizeDirectoryPath(activeDataDirectory);
        var normalizedReportData = PathNormalization.TryNormalizeDirectoryPath(runReport.DataDirectory);
        var isDataDirectoryChanged = normalizedActiveData is null
            || normalizedReportData is null
            || !normalizedActiveData.Equals(normalizedReportData, PathNormalization.PathComparison);

        // 1. In-Place + Backup verification via IBackupService.
        var hasBackup = runReport.Mode == CleaningMode.LiveClean
            && (report.BackupRunId.HasValue || !string.IsNullOrWhiteSpace(runReport.BackupDirectory));
        var expectedBackupRunId = hasBackup ? (report.BackupRunId ?? runReport.RunId) : (Guid?)null;
        var backupExists = false;
        string? resolvedBackupDirectory = null;
        var canUndoWholeRun = false;
        var canOpenBackupFolder = false;
        string? backupDisabledReason = null;

        if (hasBackup)
        {
            var listedBackups = await _backupService.ListRunsAsync(
                runReport.TargetGame,
                activeDataDirectory: null,
                backupRootOverride: backupRootOverride,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var normalizedReportBackupDir = PathNormalization.TryNormalizeDirectoryPath(runReport.BackupDirectory);
            var matchedRun = FindMatchingBackupRun(listedBackups.Runs, expectedBackupRunId!.Value, normalizedReportBackupDir);

            if (matchedRun is not null && Directory.Exists(matchedRun.RunDirectoryPath))
            {
                resolvedBackupDirectory = PathNormalization.NormalizeDirectoryPath(matchedRun.RunDirectoryPath);
                backupExists = true;
                canOpenBackupFolder = true;
                canUndoWholeRun = matchedRun.Plugins.Any(static p => p.BackupFileExists);
                backupDisabledReason = canUndoWholeRun
                    ? null
                    : HistoricalReportActionAvailability.BackupMissingReason;
            }
            else
            {
                backupDisabledReason = HistoricalReportActionAvailability.BackupMissingReason;
            }
        }

        // 2. Alternate Output Directory / .zip verification.
        var rawAltPath = string.IsNullOrWhiteSpace(runReport.AlternateOutputPath)
            ? null
            : runReport.AlternateOutputPath.Trim();
        var rawArchivePath = string.IsNullOrWhiteSpace(report.OutputArchivePath)
            ? null
            : report.OutputArchivePath.Trim();
        var hasAlternateOutput = rawAltPath is not null || rawArchivePath is not null;

        string? resolvedOutputArchivePath = null;
        string? resolvedOutputDirectory = null;
        var outputDirectoryExists = false;
        var outputArchiveExists = false;
        var canOpenOutputFolder = false;
        var canRevealOutputArchive = false;
        string? outputFolderDisabledReason = null;
        string? outputArchiveDisabledReason = null;

        if (hasAlternateOutput)
        {
            var archiveCandidate = rawArchivePath
                ?? (IsZipFilePath(rawAltPath) ? rawAltPath : null);
            resolvedOutputArchivePath = TryNormalizeFilePath(archiveCandidate);

            if (rawAltPath is not null && !IsZipFilePath(rawAltPath))
            {
                resolvedOutputDirectory = PathNormalization.TryNormalizeDirectoryPath(rawAltPath);
            }
            else if (resolvedOutputArchivePath is not null)
            {
                resolvedOutputDirectory = PathNormalization.TryNormalizeDirectoryPath(
                    Path.GetDirectoryName(resolvedOutputArchivePath));
            }

            outputDirectoryExists = resolvedOutputDirectory is not null && Directory.Exists(resolvedOutputDirectory);
            outputArchiveExists = resolvedOutputArchivePath is not null && File.Exists(resolvedOutputArchivePath);

            canOpenOutputFolder = outputDirectoryExists;
            if (resolvedOutputDirectory is not null && !outputDirectoryExists)
            {
                outputFolderDisabledReason = HistoricalReportActionAvailability.OutputFolderMissingReason;
            }

            canRevealOutputArchive = outputArchiveExists;
            if (resolvedOutputArchivePath is not null && !outputArchiveExists)
            {
                outputArchiveDisabledReason = HistoricalReportActionAvailability.OutputArchiveMissingReason;
            }
        }

        // 3. Dry Run queued Plugin verification against activeDataDirectory.
        var isDryRun = runReport.Mode == CleaningMode.DryRun;
        var availableQueuePlugins = new List<PluginKey>();
        var missingQueuePlugins = new List<PluginKey>();
        var canRunLiveCleanWithSameQueue = false;
        string? dryRunQueueNotice = null;

        if (isDryRun)
        {
            var seen = new HashSet<PluginKey>();
            var activeDirExists = normalizedActiveData is not null && Directory.Exists(normalizedActiveData);

            foreach (var result in runReport.Results)
            {
                if (result.Plugin.IsNull || !seen.Add(result.Plugin))
                {
                    continue;
                }

                if (activeDirExists && File.Exists(Path.Combine(normalizedActiveData!, result.Plugin.FileName)))
                {
                    availableQueuePlugins.Add(result.Plugin);
                }
                else
                {
                    missingQueuePlugins.Add(result.Plugin);
                }
            }

            canRunLiveCleanWithSameQueue = availableQueuePlugins.Count > 0;
            dryRunQueueNotice = BuildDryRunQueueNotice(
                isDataDirectoryChanged,
                availableQueuePlugins.Count,
                missingQueuePlugins.Count);
        }

        return new HistoricalReportActionAvailability
        {
            HasBackup = hasBackup,
            BackupExists = backupExists,
            BackupRunId = expectedBackupRunId,
            ResolvedBackupDirectory = resolvedBackupDirectory,
            CanUndoWholeRun = canUndoWholeRun,
            CanOpenBackupFolder = canOpenBackupFolder,
            BackupDisabledReason = backupDisabledReason,

            HasAlternateOutput = hasAlternateOutput,
            ResolvedOutputDirectory = resolvedOutputDirectory,
            OutputDirectoryExists = outputDirectoryExists,
            CanOpenOutputFolder = canOpenOutputFolder,
            OutputFolderDisabledReason = outputFolderDisabledReason,
            ResolvedOutputArchivePath = resolvedOutputArchivePath,
            OutputArchiveExists = outputArchiveExists,
            CanRevealOutputArchive = canRevealOutputArchive,
            OutputArchiveDisabledReason = outputArchiveDisabledReason,

            IsDryRun = isDryRun,
            CanRunLiveCleanWithSameQueue = canRunLiveCleanWithSameQueue,
            IsDataDirectoryChanged = isDataDirectoryChanged,
            AvailableQueuePlugins = availableQueuePlugins,
            MissingQueuePlugins = missingQueuePlugins,
            DryRunQueueNotice = dryRunQueueNotice
        };
    }

    private static BackupRunInfo? FindMatchingBackupRun(
        IReadOnlyList<BackupRunInfo> runs,
        Guid expectedRunId,
        string? normalizedReportBackupDir)
    {
        BackupRunInfo? idMatch = null;
        BackupRunInfo? dirMatch = null;

        foreach (var run in runs)
        {
            var normalizedRunDir = PathNormalization.TryNormalizeDirectoryPath(run.RunDirectoryPath);
            var matchesDir = normalizedReportBackupDir is not null
                && normalizedRunDir is not null
                && normalizedRunDir.Equals(normalizedReportBackupDir, PathNormalization.PathComparison);
            var matchesId = run.Manifest.RunId == expectedRunId;

            if (matchesId && matchesDir)
            {
                return run;
            }

            if (matchesId && idMatch is null)
            {
                idMatch = run;
            }

            if (matchesDir && dirMatch is null)
            {
                dirMatch = run;
            }
        }

        return idMatch ?? dirMatch;
    }

    private static string? BuildDryRunQueueNotice(
        bool isDataDirectoryChanged,
        int availableCount,
        int missingCount)
    {
        var parts = new List<string>(2);
        if (isDataDirectoryChanged)
        {
            parts.Add("Active Data directory differs from the original Dry Run Data directory.");
        }

        if (availableCount == 0 && missingCount > 0)
        {
            parts.Add("None of the originally queued Plugins exist in the active Data directory.");
        }
        else if (missingCount > 0)
        {
            parts.Add(missingCount == 1
                ? "1 originally queued Plugin is missing from the active Data directory."
                : $"{missingCount} originally queued Plugins are missing from the active Data directory.");
        }

        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    private static bool IsZipFilePath(string? path)
        => !string.IsNullOrWhiteSpace(path)
            && path.Trim().EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    private static string? TryNormalizeFilePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(rawPath.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private async Task<(int PrunedCount, long BytesFreed, IReadOnlyList<ReportHistoryWarning> Warnings)> PruneExcessReportsAsync(
        TargetGame game,
        int maxRetainedReports,
        CancellationToken cancellationToken)
    {
        var listed = await ListReportsAsync(game, cancellationToken).ConfigureAwait(false);
        if (listed.Reports.Count <= maxRetainedReports)
        {
            return (0, 0, listed.Warnings);
        }

        var prunedCount = 0;
        long bytesFreed = 0;

        for (var i = maxRetainedReports; i < listed.Reports.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var victim = listed.Reports[i];
            try
            {
                if (File.Exists(victim.FilePath))
                {
                    var length = TryGetFileLength(victim.FilePath);
                    File.Delete(victim.FilePath);
                    bytesFreed += length;
                    prunedCount++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to prune expired persisted Cleaning Report '{ReportFilePath}'.",
                    victim.FilePath);
            }
        }

        return (prunedCount, bytesFreed, listed.Warnings);
    }

    private async Task<(PersistedCleaningReport? Report, ReportHistoryWarning? Warning)> TryLoadReportFileAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(filePath);
        try
        {
            var bytes = await ReadAllBytesSharedAsync(filePath, cancellationToken).ConfigureAwait(false);
            var document = _jsonFormatter.Deserialize(bytes);

            var report = new PersistedCleaningReport
            {
                FilePath = filePath,
                FileName = fileName,
                FileSizeBytes = bytes.LongLength,
                Document = document
            };
            return (report, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException
            or InvalidDataException
            or FormatException
            or ArgumentException
            or IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            _logger.LogWarning(
                ex,
                "Skipping corrupt or unreadable persisted Cleaning Report '{ReportFilePath}': {Reason}",
                filePath,
                ex.Message);
            return (null, new ReportHistoryWarning(filePath, fileName, ex.Message));
        }
    }

    private static async Task<byte[]> ReadAllBytesSharedAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 16_384,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        using var memory = new MemoryStream(stream.CanSeek && stream.Length <= int.MaxValue ? (int)stream.Length : 0);
        await stream.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
        return memory.ToArray();
    }

    private static void SortReportsNewestFirst(List<PersistedCleaningReport> reports)
    {
        reports.Sort(static (a, b) =>
        {
            var timeCmp = b.Report.CompletedAtUtc.CompareTo(a.Report.CompletedAtUtc);
            return timeCmp != 0
                ? timeCmp
                : string.Compare(b.FileName, a.FileName, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static IEnumerable<string> EnumerateReportJsonFilesSafe(string directoryPath)
    {
        try
        {
            return Directory.EnumerateFiles(directoryPath, "*.json", SearchOption.TopDirectoryOnly).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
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

    private static void ValidateTargetGame(TargetGame game)
    {
        if (!Enum.IsDefined(game))
        {
            throw new ArgumentOutOfRangeException(nameof(game), game, "Unsupported Target Game.");
        }
    }
}
