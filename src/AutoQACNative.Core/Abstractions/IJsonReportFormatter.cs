using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Options and optional ambient metadata controlling canonical schemaVersion 1 JSON Cleaning Report formatting.
/// </summary>
public sealed record JsonReportFormatOptions
{
    public const int PersistedHistoryMaxBytes = 10 * 1024 * 1024;
    public const int DiagnosticBundleMaxBytes = 5 * 1024 * 1024;

    /// <summary>
    /// Unlimited explicit Export JSON profile (100% of affected records written).
    /// </summary>
    public static JsonReportFormatOptions ExplicitExport { get; } = new();

    /// <summary>
    /// Persisted report history profile enforcing the 10 MiB uncompressed UTF-8 truncation cap.
    /// </summary>
    public static JsonReportFormatOptions PersistedHistory { get; } = new()
    {
        MaxUncompressedBytes = PersistedHistoryMaxBytes
    };

    /// <summary>
    /// Diagnostic Bundle profile enforcing the 5 MiB uncompressed UTF-8 truncation cap.
    /// </summary>
    public static JsonReportFormatOptions DiagnosticBundle { get; } = new()
    {
        MaxUncompressedBytes = DiagnosticBundleMaxBytes
    };

    /// <summary>
    /// Maximum uncompressed UTF-8 byte length before raw affected-record arrays are truncated.
    /// Null indicates unlimited explicit export.
    /// </summary>
    public int? MaxUncompressedBytes { get; init; }

    public string? AppVersion { get; init; }
    public string? EnvironmentBadge { get; init; }
    public Guid? BackupRunId { get; init; }
    public string? OutputArchivePath { get; init; }
}

/// <summary>
/// Serialized schemaVersion 1 JSON Cleaning Report payload along with size and truncation telemetry.
/// </summary>
public sealed record JsonReportFormatResult
{
    public required string Json { get; init; }
    public required byte[] Utf8Bytes { get; init; }
    public required int UncompressedByteCount { get; init; }
    public required bool RecordsTruncated { get; init; }
    public required int TotalRecordCount { get; init; }
    public required int IncludedRecordCount { get; init; }
}

/// <summary>
/// Structured deserialized representation of a schemaVersion 1 JSON Cleaning Report document,
/// preserving both the reconstructed <see cref="CleaningRunReport"/> and envelope metadata.
/// </summary>
public sealed record JsonCleaningReportDocument
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public required CleaningRunReport Report { get; init; }
    public string? AppVersion { get; init; }
    public string? EnvironmentBadge { get; init; }
    public Guid? BackupRunId { get; init; }
    public string? OutputArchivePath { get; init; }
    public bool RecordsTruncated { get; init; }
    public int TotalRecordCount { get; init; }
    public int IncludedRecordCount { get; init; }
}

/// <summary>
/// Canonical schemaVersion 1 JSON Cleaning Report serializer, deserializer, and byte-cap truncation guard
/// shared identically between explicit Export JSON, persisted report history, and Diagnostic Bundle exports.
/// </summary>
public interface IJsonReportFormatter
{
    JsonReportFormatResult Format(
        CleaningRunReport report,
        JsonReportFormatOptions? options = null);

    JsonReportFormatResult FormatDocument(
        JsonCleaningReportDocument document,
        int? maxUncompressedBytes = null);

    string FormatToString(
        CleaningRunReport report,
        JsonReportFormatOptions? options = null);

    JsonCleaningReportDocument Deserialize(string json);

    JsonCleaningReportDocument Deserialize(ReadOnlySpan<byte> utf8Json);

    JsonReportFormatResult TruncateExistingJson(
        string json,
        int maxUncompressedBytes);

    JsonReportFormatResult TruncateExistingJson(
        ReadOnlySpan<byte> utf8Json,
        int maxUncompressedBytes);
}
