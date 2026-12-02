using System.Text.Json.Serialization;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Live on-disk CRC-32 classification comparing a backed-up Plugin against the active Data/ folder.
/// </summary>
public enum BackupDiskState
{
    MatchesPreClean = 0,
    MatchesPostClean = 1,
    Crc32Drift = 2,
    FileMissing = 3
}

/// <summary>
/// Per-Plugin entry recorded in a Backup run's manifest.json (schemaVersion: 1).
/// </summary>
public sealed record BackupPluginEntry
{
    public required string PluginFileName { get; init; }
    public required uint PreCleanCrc32 { get; init; }
    public required uint PostCleanCrc32 { get; init; }
    public required long PreCleanFileSize { get; init; }
    public required long PostCleanFileSize { get; init; }
    public int ItmRemoved { get; init; }
    public int UdrRepaired { get; init; }
    public DateTimeOffset? RestoredAtUtc { get; init; }
    public IReadOnlyList<string> CleanedMasterDependencies { get; init; } = Array.Empty<string>();

    [JsonIgnore]
    public PluginKey Plugin => PluginKey.Parse(PluginFileName);

    [JsonIgnore]
    public string FormattedPreCleanCrc32 => $"0x{PreCleanCrc32:X8}";

    [JsonIgnore]
    public string FormattedPostCleanCrc32 => $"0x{PostCleanCrc32:X8}";
}

/// <summary>
/// Atomic per-run Backup manifest persisted as manifest.json (schemaVersion: 1) inside each run folder.
/// </summary>
public sealed record BackupManifest
{
    public const int CurrentSchemaVersion = 1;
    public const string ManifestFileName = "manifest.json";

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public required Guid RunId { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public required TargetGame TargetGame { get; init; }
    public required string DataPath { get; init; }
    public IReadOnlyList<BackupPluginEntry> Plugins { get; init; } = Array.Empty<BackupPluginEntry>();
}

/// <summary>
/// Non-fatal warning raised when a Backup run directory has a missing or corrupt manifest.json.
/// Unindexed files are preserved for manual Explorer recovery via Open Backup Folder.
/// </summary>
public sealed record BackupRunWarning(
    string RunDirectoryPath,
    string FolderName,
    string Reason);

/// <summary>
/// Live CRC-32 classification result for a single backed-up Plugin against an active Data/ folder.
/// </summary>
public sealed record BackupDiskStateResult(
    PluginKey Plugin,
    string TargetFilePath,
    BackupDiskState State,
    uint? CurrentDiskCrc32 = null)
{
    public string DisplayText => State switch
    {
        BackupDiskState.MatchesPreClean => "Matches Pre-Clean",
        BackupDiskState.MatchesPostClean => "Matches Post-Clean",
        BackupDiskState.Crc32Drift => "CRC-32 Drift",
        BackupDiskState.FileMissing => "File Missing",
        _ => State.ToString()
    };
}

/// <summary>
/// Per-Plugin view within a listed Backup run.
/// </summary>
public sealed record BackupPluginStatus(
    BackupPluginEntry Entry,
    string BackupFilePath,
    bool BackupFileExists,
    BackupDiskState? DiskState = null,
    uint? CurrentDiskCrc32 = null);

/// <summary>
/// Metadata and live inspection summary for a single indexed Backup run folder.
/// </summary>
public sealed record BackupRunInfo(
    string RunDirectoryPath,
    string FolderName,
    BackupManifest Manifest,
    long TotalSizeBytes,
    IReadOnlyList<BackupPluginStatus> Plugins);

/// <summary>
/// Listing of Backup runs, total disk usage, and any corrupt/unindexed run warnings for a Target Game.
/// </summary>
public sealed record BackupRunListResult(
    TargetGame TargetGame,
    string TargetGameBackupDirectory,
    IReadOnlyList<BackupRunInfo> Runs,
    long TotalDiskUsageBytes,
    IReadOnlyList<BackupRunWarning> Warnings);

/// <summary>
/// Summary of per-Plugin retention pruning for a Target Game.
/// </summary>
public sealed record BackupRetentionPruneResult(
    int PrunedPluginBackupCount,
    int RemovedRunFolderCount,
    long BytesFreed,
    IReadOnlyList<BackupRunWarning> Warnings);

/// <summary>
/// Summary of a manual single-run delete or clear-all Backup cleanup operation.
/// </summary>
public sealed record BackupDeleteResult(
    int DeletedRunCount,
    long BytesFreed);

/// <summary>
/// Result of copying an original Plugin into a run Backup folder before in-place modification.
/// </summary>
public sealed record BackupCopyResult(
    PluginKey Plugin,
    string BackupFilePath,
    long BytesCopied,
    uint VerifiedPreCleanCrc32);

/// <summary>
/// Categories of restore pre-flight warnings and integrity blocks.
/// </summary>
public enum BackupRestoreWarningKind
{
    DataPathMismatch = 0,
    TargetFileMissing = 1,
    Crc32Drift = 2,
    BackupIntegrityFailed = 3
}

/// <summary>
/// Structured warning or integrity failure discovered when planning or executing a Backup restore.
/// </summary>
public sealed record BackupRestoreWarning(
    BackupRestoreWarningKind Kind,
    PluginKey? Plugin,
    string Message,
    uint? ExpectedCrc32 = null,
    uint? ActualCrc32 = null);

/// <summary>
/// Non-blocking advisory raised when restoring a Master Plugin from a multi-Plugin run that also
/// cleaned one or more dependent Plugins after that Master.
/// </summary>
public sealed record BackupMasterDependentAdvisory(
    PluginKey MasterPlugin,
    IReadOnlyList<PluginKey> DependentPlugins,
    string Message);

/// <summary>
/// Pre-flight restore inspection for a single Plugin within a Backup run.
/// </summary>
public sealed record BackupRestorePlanItem(
    BackupPluginEntry Entry,
    string BackupFilePath,
    string TargetFilePath,
    bool BackupIntegrityValid,
    uint? ActualBackupCrc32,
    BackupDiskState? DiskState,
    uint? CurrentDiskCrc32,
    IReadOnlyList<BackupRestoreWarning> Warnings,
    string? TargetAccessError = null)
{
    public bool HasTargetAccessError => !string.IsNullOrWhiteSpace(TargetAccessError);
    public bool IsNoOp => BackupIntegrityValid && !HasTargetAccessError && DiskState == BackupDiskState.MatchesPreClean;
    public bool HasIntegrityFailure => !BackupIntegrityValid;
    public bool RequiresConfirmation => !IsNoOp
        && !HasTargetAccessError
        && Warnings.Any(static w => BackupRestoreConfirmationOptions.RequiresUserConfirmation(w.Kind));
}

/// <summary>
/// Complete pre-flight restore plan for a single Plugin or whole Backup run, batching all
/// integrity checks, path/missing/drift warnings, and Master-dependent advisories.
/// </summary>
public sealed record BackupRestorePlan(
    string RunDirectoryPath,
    BackupManifest Manifest,
    string ActiveDataDirectory,
    bool IsDataPathMismatch,
    IReadOnlyList<BackupRestorePlanItem> Items,
    IReadOnlyList<BackupRestoreWarning> Warnings,
    IReadOnlyList<BackupMasterDependentAdvisory> MasterDependentAdvisories)
{
    public bool HasIntegrityFailures => Items.Any(static i => i.HasIntegrityFailure);
    public bool CanRestoreAny => Items.Any(static i => i.BackupIntegrityValid && !i.HasTargetAccessError && !i.IsNoOp);
    public bool RequiresConfirmation => Items.Any(static i => i.RequiresConfirmation);
}

/// <summary>
/// Explicit caller confirmations permitting restore over path mismatch, missing target, or CRC-32 drift.
/// Defaults to false (safe fail-closed unless confirmed).
/// </summary>
public sealed record BackupRestoreConfirmationOptions
{
    public static BackupRestoreConfirmationOptions Default { get; } = new();

    public static BackupRestoreConfirmationOptions ConfirmAll { get; } = new()
    {
        AllowDataPathMismatch = true,
        AllowMissingTarget = true,
        AllowOverwriteDrifted = true
    };

    public bool AllowDataPathMismatch { get; init; }
    public bool AllowMissingTarget { get; init; }
    public bool AllowOverwriteDrifted { get; init; }

    public static bool RequiresUserConfirmation(BackupRestoreWarningKind kind)
        => kind is BackupRestoreWarningKind.DataPathMismatch
            or BackupRestoreWarningKind.TargetFileMissing
            or BackupRestoreWarningKind.Crc32Drift;

    public bool IsConfirmed(BackupRestoreWarningKind kind) => kind switch
    {
        BackupRestoreWarningKind.DataPathMismatch => AllowDataPathMismatch,
        BackupRestoreWarningKind.TargetFileMissing => AllowMissingTarget,
        BackupRestoreWarningKind.Crc32Drift => AllowOverwriteDrifted,
        _ => true
    };
}

/// <summary>
/// Per-Plugin outcome status of executing a Backup restore.
/// </summary>
public enum BackupRestoreItemStatus
{
    Restored = 0,
    AlreadyMatchesPreClean = 1,
    ConfirmationRequired = 2,
    IntegrityCheckFailed = 3,
    Failed = 4
}

/// <summary>
/// Per-Plugin outcome emitted by <see cref="IBackupService.RestorePluginAsync"/> and
/// <see cref="IBackupService.RestoreRunAsync"/>.
/// </summary>
public sealed record BackupPluginRestoreOutcome(
    PluginKey Plugin,
    BackupRestoreItemStatus Status,
    string TargetFilePath,
    DateTimeOffset? RestoredAtUtc = null,
    string? Message = null,
    IReadOnlyList<BackupRestoreWarning>? Warnings = null)
{
    public IReadOnlyList<BackupRestoreWarning> EffectiveWarnings => Warnings ?? Array.Empty<BackupRestoreWarning>();
}

/// <summary>
/// Aggregate outcome of a single-Plugin or whole-run continue-on-error Backup restore.
/// </summary>
public sealed record BackupRestoreResult(
    string RunDirectoryPath,
    string ActiveDataDirectory,
    IReadOnlyList<BackupPluginRestoreOutcome> Outcomes,
    IReadOnlyList<BackupMasterDependentAdvisory> MasterDependentAdvisories)
{
    public int RestoredCount => Count(BackupRestoreItemStatus.Restored);
    public int AlreadyMatchesPreCleanCount => Count(BackupRestoreItemStatus.AlreadyMatchesPreClean);
    public int ConfirmationRequiredCount => Count(BackupRestoreItemStatus.ConfirmationRequired);
    public int IntegrityFailureCount => Count(BackupRestoreItemStatus.IntegrityCheckFailed);
    public int FailedCount => Count(BackupRestoreItemStatus.Failed);
    public bool Succeeded => ConfirmationRequiredCount == 0 && IntegrityFailureCount == 0 && FailedCount == 0;

    private int Count(BackupRestoreItemStatus status)
    {
        var total = 0;
        foreach (var outcome in Outcomes)
        {
            if (outcome.Status == status)
            {
                total++;
            }
        }

        return total;
    }
}

/// <summary>
/// Run-scoped Backup session managing lazy run-folder creation, copy-first Plugin backups,
/// and atomic manifest.json updates after each committed Plugin.
/// </summary>
public interface IRunBackupSession
{
    Guid RunId { get; }
    TargetGame TargetGame { get; }
    string DataDirectory { get; }
    string RunDirectoryPath { get; }
    bool HasCommittedBackups { get; }

    Task<BackupCopyResult> CopyPluginForBackupAsync(
        PluginKey plugin,
        string sourcePluginPath,
        uint expectedPreCleanCrc32,
        CancellationToken cancellationToken = default);

    Task RecordCommittedPluginAsync(
        BackupPluginEntry entry,
        CancellationToken cancellationToken = default);

    Task DiscardUncommittedBackupAsync(
        PluginKey plugin,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Manages Backup storage outside Data/, atomic per-run manifest.json persistence, per-Plugin
/// retention pruning, live disk CRC-32 drift classification, and non-destructive single-Plugin
/// and whole-run restore with Master-dependent advisories.
/// </summary>
public interface IBackupService
{
    string ResolveBackupRoot(string? backupRootOverride = null);
    string ResolveTargetGameBackupDirectory(TargetGame game, string? backupRootOverride = null);
    bool IsBackupRootInsideDataDirectory(string dataDirectory, string? backupRootOverride = null);

    IRunBackupSession BeginRunBackupSession(
        TargetGame game,
        string dataDirectory,
        Guid runId,
        string? backupRootOverride = null);

    Task<BackupRunListResult> ListRunsAsync(
        TargetGame game,
        string? activeDataDirectory = null,
        string? backupRootOverride = null,
        CancellationToken cancellationToken = default);

    Task<BackupDiskStateResult> ClassifyPluginDiskStateAsync(
        BackupPluginEntry entry,
        string activeDataDirectory,
        CancellationToken cancellationToken = default);

    Task<BackupRetentionPruneResult> PruneRetentionAsync(
        TargetGame game,
        int? retentionCount,
        string? backupRootOverride = null,
        CancellationToken cancellationToken = default);

    Task<BackupRestorePlan> PlanPluginRestoreAsync(
        string runDirectoryPath,
        PluginKey plugin,
        string activeDataDirectory,
        CancellationToken cancellationToken = default);

    Task<BackupRestorePlan> PlanRunRestoreAsync(
        string runDirectoryPath,
        string activeDataDirectory,
        IReadOnlyList<PluginKey>? selectedPlugins = null,
        CancellationToken cancellationToken = default);

    Task<BackupRestoreResult> RestorePluginAsync(
        string runDirectoryPath,
        PluginKey plugin,
        string activeDataDirectory,
        BackupRestoreConfirmationOptions? confirmation = null,
        CancellationToken cancellationToken = default);

    Task<BackupRestoreResult> RestoreRunAsync(
        string runDirectoryPath,
        string activeDataDirectory,
        BackupRestoreConfirmationOptions? confirmation = null,
        IReadOnlyList<PluginKey>? selectedPlugins = null,
        CancellationToken cancellationToken = default);

    Task<BackupDeleteResult> DeleteRunAsync(
        TargetGame game,
        string runDirectoryPath,
        string? backupRootOverride = null,
        CancellationToken cancellationToken = default);

    Task<BackupDeleteResult> ClearAllBackupsAsync(
        TargetGame game,
        string? backupRootOverride = null,
        CancellationToken cancellationToken = default);
}
