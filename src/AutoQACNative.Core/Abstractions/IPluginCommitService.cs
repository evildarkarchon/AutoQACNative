using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Inputs for pre-flight storage, writability, path containment, and free-disk-space validation
/// before executing a Cleaning Queue run.
/// </summary>
public sealed record RunStoragePreFlightRequest
{
    public required TargetGame TargetGame { get; init; }
    public required string DataDirectory { get; init; }
    public required IReadOnlyList<PluginKey> QueuedPlugins { get; init; }
    public bool IsDryRun { get; init; }
    public bool CreateBackup { get; init; } = true;
    public string? BackupRootOverride { get; init; }
    public string? AlternateOutputDirectory { get; init; }
    public bool AlternateOutputAsZip { get; init; }
}

/// <summary>
/// Structured outcome of storage pre-flight validation.
/// </summary>
public sealed record StoragePreFlightResult(
    IReadOnlyList<string> HardErrors,
    IReadOnlyList<CleaningWarning> Warnings,
    long LargestQueuedPluginBytes,
    long TotalQueuedPluginBytes)
{
    public bool IsValid => HardErrors.Count == 0;
}

/// <summary>
/// Outcome status of committing patched Plugin bytes to disk (in-place or Alternate Output Directory).
/// </summary>
public enum PluginCommitStatus
{
    Committed = 0,
    AlreadyClean = 1,
    Failed = 2
}

/// <summary>
/// Inputs for an ADR-0003 copy-first atomic in-place Plugin commit.
/// </summary>
public sealed record InPlacePluginCommitRequest
{
    public required string DataDirectory { get; init; }
    public required PluginKey Plugin { get; init; }
    public required PluginPayloadSource PatchedPayload { get; init; }
    public required int ItmRemoved { get; init; }
    public required int UdrRepaired { get; init; }
    public uint? PreCleanCrc32 { get; init; }
    public bool CreateBackup { get; init; } = true;
    public IRunBackupSession? BackupSession { get; init; }
    public IReadOnlyList<PluginKey> SameRunCleanedMasterDependencies { get; init; } = Array.Empty<PluginKey>();
    public Func<ValueTask>? ReleaseReaderHandlesAsync { get; init; }
    public Action? OnEnteringNonCancellableCommit { get; init; }
}

/// <summary>
/// Structured outcome of an in-place Plugin commit attempt.
/// </summary>
public sealed record InPlacePluginCommitResult
{
    public required PluginKey Plugin { get; init; }
    public required PluginCommitStatus Status { get; init; }
    public uint PreCleanCrc32 { get; init; }
    public uint PostCleanCrc32 { get; init; }
    public long PreCleanFileSize { get; init; }
    public long PostCleanFileSize { get; init; }
    public bool BackupCreated { get; init; }
    public string? BackupFilePath { get; init; }
    public bool RecoveredOriginalFromBackup { get; init; }
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Implements ADR-0003 copy-first atomic in-place Plugin commits and pre-flight storage/disk-space checks:
/// zero-change/CRC-32 guard, explicit ReadOnly failure, copy-first Backup, WriteThrough same-directory
/// temp file, handle disposal hook, and atomic <see cref="File.Move(string, string, bool)"/> replacement.
/// </summary>
public interface IPluginCommitService
{
    StoragePreFlightResult ValidateRunStoragePreFlight(RunStoragePreFlightRequest request);

    Task<InPlacePluginCommitResult> CommitInPlaceAsync(
        InPlacePluginCommitRequest request,
        CancellationToken cancellationToken = default);
}
