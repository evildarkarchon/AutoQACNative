using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Environment values used by <see cref="IPrivacyRedactor"/> to deterministically redact
/// personal paths, usernames, and machine names from diagnostic artifacts.
/// </summary>
public sealed record PrivacyRedactionContext
{
    public string? LocalAppData { get; init; }
    public string? AppData { get; init; }
    public string? Temp { get; init; }
    public string? UserProfile { get; init; }
    public string? UserName { get; init; }
    public string? MachineName { get; init; }

    public static PrivacyRedactionContext FromCurrentEnvironment()
        => new()
        {
            LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Temp = Path.GetTempPath(),
            UserProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            UserName = Environment.UserName,
            MachineName = Environment.MachineName
        };
}

/// <summary>
/// Redacts local user paths, usernames, and machine names from logs, configuration files,
/// Cleaning Reports, and diagnostic metadata while preserving Plugin filenames unredacted.
/// </summary>
public interface IPrivacyRedactor
{
    string Redact(string content, bool redactPaths = true);
}

/// <summary>
/// Serialized latest Cleaning Report JSON supplied to <see cref="IDiagnosticBundleService"/>
/// already capped to the requested uncompressed byte limit.
/// </summary>
public sealed record DiagnosticLatestReportPayload(
    string FileName,
    string JsonContent,
    bool RecordsTruncated);

/// <summary>
/// Minimal seam providing the latest persisted Cleaning Report JSON for a Target Game
/// so <see cref="IDiagnosticBundleService"/> stays decoupled from report history storage.
/// </summary>
public interface IDiagnosticLatestReportProvider
{
    Task<DiagnosticLatestReportPayload?> GetLatestReportJsonAsync(
        TargetGame targetGame,
        int maxUncompressedBytes,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Category of an entry included in a Diagnostic Bundle archive.
/// </summary>
public enum DiagnosticBundleEntryKind
{
    Metadata = 0,
    Log = 1,
    Config = 2,
    QuarantinedConfig = 3,
    LatestReport = 4
}

/// <summary>
/// Options controlling what metadata and privacy settings are used when previewing or building
/// a Diagnostic Bundle.
/// </summary>
public sealed record DiagnosticBundleRequest
{
    public required TargetGame TargetGame { get; init; }
    public bool RedactPaths { get; init; } = true;
    public string? AppVersion { get; init; }
    public string? AppCommit { get; init; }
    public ResolvedGameEnvironment? GameEnvironment { get; init; }
    public LootMetadataSnapshot? LootSnapshot { get; init; }
    public CleaningEngineOptions? EngineOptions { get; init; }
}

/// <summary>
/// Preview description of a single entry that will be bundled into a Diagnostic Bundle archive.
/// </summary>
public sealed record DiagnosticBundleEntryPreview(
    string ArchivePath,
    DiagnosticBundleEntryKind Kind,
    string Description,
    long? EstimatedBytes,
    bool IsRedacted);

/// <summary>
/// Pre-export preview of a Diagnostic Bundle listing bundled entries, redaction notes,
/// and explicit binary/Backup exclusion guarantees.
/// </summary>
public sealed record DiagnosticBundlePreview(
    TargetGame TargetGame,
    string SuggestedArchiveFileName,
    bool RedactPaths,
    IReadOnlyList<DiagnosticBundleEntryPreview> Entries,
    IReadOnlyList<string> PrivacyNotes,
    IReadOnlyList<string> ExcludedCategories,
    bool ExcludesPluginBinariesAndBackups,
    bool LatestReportIncluded,
    bool LatestReportTruncated);

/// <summary>
/// Summary of a written entry inside a created Diagnostic Bundle archive.
/// </summary>
public sealed record DiagnosticBundleEntrySummary(
    string ArchivePath,
    DiagnosticBundleEntryKind Kind,
    long UncompressedBytes,
    bool IsRedacted);

/// <summary>
/// Result of atomically building a Diagnostic Bundle .zip archive.
/// </summary>
public sealed record DiagnosticBundleResult(
    string ArchiveFilePath,
    long ArchiveSizeBytes,
    long TotalUncompressedBytes,
    bool RedactPaths,
    bool ExceedsTargetSizeLimit,
    IReadOnlyList<DiagnosticBundleEntrySummary> Entries,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Previews and atomically builds redacted Diagnostic Bundle archives containing recent logs,
/// configuration/quarantine files, generated diagnostics.json metadata, and the latest Cleaning Report,
/// while strictly excluding Plugin binaries, localized string tables, and Backups.
/// </summary>
public interface IDiagnosticBundleService
{
    string GetDefaultArchiveFileName(DateTimeOffset? timestampUtc = null);

    Task<DiagnosticBundlePreview> PreviewBundleAsync(
        DiagnosticBundleRequest request,
        CancellationToken cancellationToken = default);

    Task<DiagnosticBundleResult> CreateBundleAsync(
        DiagnosticBundleRequest request,
        string outputArchivePath,
        CancellationToken cancellationToken = default);
}
