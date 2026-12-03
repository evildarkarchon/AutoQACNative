using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Options controlling auto-persisted Cleaning Report history serialization and retention pruning.
/// </summary>
public sealed record ReportHistoryPersistOptions
{
    public const int DefaultMaxRetainedReports = 10;

    public string? AppVersion { get; init; }
    public string? EnvironmentBadge { get; init; }
    public Guid? BackupRunId { get; init; }
    public string? OutputArchivePath { get; init; }
    public int MaxUncompressedBytes { get; init; } = JsonReportFormatOptions.PersistedHistoryMaxBytes;
    public int MaxRetainedReports { get; init; } = DefaultMaxRetainedReports;
}

/// <summary>
/// A persisted Cleaning Report JSON file loaded from &lt;AppConfigRoot&gt;\reports\&lt;TargetGame&gt;\.
/// </summary>
public sealed record PersistedCleaningReport
{
    public required string FilePath { get; init; }
    public required string FileName { get; init; }
    public required long FileSizeBytes { get; init; }
    public required JsonCleaningReportDocument Document { get; init; }

    public int SchemaVersion => Document.SchemaVersion;
    public CleaningRunReport Report => Document.Report;
    public string? AppVersion => Document.AppVersion;
    public string? EnvironmentBadge => Document.EnvironmentBadge;
    public Guid? BackupRunId => Document.BackupRunId;
    public string? OutputArchivePath => Document.OutputArchivePath;
    public bool RecordsTruncated => Document.RecordsTruncated;
    public int TotalRecordCount => Document.TotalRecordCount;
    public int IncludedRecordCount => Document.IncludedRecordCount;
}

/// <summary>
/// Non-fatal fail-open warning emitted when a persisted Cleaning Report JSON file is corrupt or unreadable.
/// </summary>
public sealed record ReportHistoryWarning(
    string FilePath,
    string FileName,
    string Reason);

/// <summary>
/// Outcome of atomically persisting a Cleaning Report and enforcing per-Target-Game retention.
/// </summary>
public sealed record ReportHistoryPersistResult
{
    public required PersistedCleaningReport PersistedReport { get; init; }
    public required int PrunedReportCount { get; init; }
    public required long BytesFreedByPruning { get; init; }
    public IReadOnlyList<ReportHistoryWarning> Warnings { get; init; } = Array.Empty<ReportHistoryWarning>();
}

/// <summary>
/// Listing of valid persisted Cleaning Reports (newest first) and fail-open warnings for a Target Game.
/// </summary>
public sealed record ReportHistoryListResult(
    TargetGame TargetGame,
    string ReportsDirectory,
    IReadOnlyList<PersistedCleaningReport> Reports,
    IReadOnlyList<ReportHistoryWarning> Warnings);

/// <summary>
/// Outcome of clearing persisted Cleaning Report JSON files for a Target Game.
/// </summary>
public sealed record ReportHistoryClearResult(
    int DeletedReportCount,
    long BytesFreed);

/// <summary>
/// Live on-disk verification result determining which historical actions are currently enabled
/// for a persisted Cleaning Report (Backup restore, Alternate Output folder/archive, Dry Run live re-run).
/// </summary>
public sealed record HistoricalReportActionAvailability
{
    public const string BackupMissingReason = "Backup no longer exists";
    public const string OutputFolderMissingReason = "Output folder no longer exists";
    public const string OutputArchiveMissingReason = "Output archive no longer exists";

    public bool HasBackup { get; init; }
    public bool BackupExists { get; init; }
    public Guid? BackupRunId { get; init; }
    public string? ResolvedBackupDirectory { get; init; }
    public bool CanUndoWholeRun { get; init; }
    public bool CanOpenBackupFolder { get; init; }
    public string? BackupDisabledReason { get; init; }

    public bool HasAlternateOutput { get; init; }
    public string? ResolvedOutputDirectory { get; init; }
    public bool OutputDirectoryExists { get; init; }
    public bool CanOpenOutputFolder { get; init; }
    public string? OutputFolderDisabledReason { get; init; }
    public string? ResolvedOutputArchivePath { get; init; }
    public bool OutputArchiveExists { get; init; }
    public bool CanRevealOutputArchive { get; init; }
    public string? OutputArchiveDisabledReason { get; init; }

    public bool IsDryRun { get; init; }
    public bool CanRunLiveCleanWithSameQueue { get; init; }
    public bool IsDataDirectoryChanged { get; init; }
    public IReadOnlyList<PluginKey> AvailableQueuePlugins { get; init; } = Array.Empty<PluginKey>();
    public IReadOnlyList<PluginKey> MissingQueuePlugins { get; init; } = Array.Empty<PluginKey>();
    public string? DryRunQueueNotice { get; init; }
}

/// <summary>
/// Persists canonical JSON Cleaning Reports per Target Game under &lt;AppConfigRoot&gt;\reports\&lt;TargetGame&gt;\,
/// enforces newest-10 retention, fails open on corrupt files, supports history clearing without touching Backups,
/// and dynamically verifies on-disk availability for historical report actions.
/// </summary>
public interface IReportHistoryService
{
    string GetReportsDirectory(TargetGame game);

    string BuildReportFileName(Guid runId, DateTimeOffset completedAtUtc);

    Task<ReportHistoryPersistResult> PersistReportAsync(
        CleaningRunReport report,
        ReportHistoryPersistOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<ReportHistoryListResult> ListReportsAsync(
        TargetGame game,
        CancellationToken cancellationToken = default);

    Task<PersistedCleaningReport?> GetLatestReportAsync(
        TargetGame game,
        CancellationToken cancellationToken = default);

    Task<PersistedCleaningReport?> LoadReportAsync(
        string reportFilePath,
        CancellationToken cancellationToken = default);

    Task<ReportHistoryClearResult> ClearHistoryAsync(
        TargetGame game,
        CancellationToken cancellationToken = default);

    Task<HistoricalReportActionAvailability> VerifyHistoricalActionsAsync(
        PersistedCleaningReport report,
        string? activeDataDirectory,
        string? backupRootOverride = null,
        CancellationToken cancellationToken = default);
}
