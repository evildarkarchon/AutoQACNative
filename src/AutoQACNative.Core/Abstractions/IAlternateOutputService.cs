using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Result of validating that an Alternate Output Directory lies strictly outside the active Data/ folder.
/// </summary>
public sealed record AlternateOutputValidationResult(
    bool IsValid,
    string? NormalizedOutputDirectory,
    string? ErrorMessage = null);

/// <summary>
/// Inputs for starting a run-scoped Alternate Output Directory session (loose flat files or flat-root .zip).
/// </summary>
public sealed record AlternateOutputSessionRequest
{
    public required Guid RunId { get; init; }
    public required TargetGame TargetGame { get; init; }
    public required string DataDirectory { get; init; }
    public required string OutputDirectory { get; init; }
    public bool ArchiveAsZip { get; init; }
}

/// <summary>
/// Inputs for emitting a single Plugin through an Alternate Output Directory session.
/// </summary>
public sealed record AlternateOutputWriteRequest
{
    public required PluginKey Plugin { get; init; }
    public required PluginPayloadSource PatchedPayload { get; init; }
    public required int ItmRemoved { get; init; }
    public required int UdrRepaired { get; init; }
    public uint? PreCleanCrc32 { get; init; }
}

/// <summary>
/// Outcome of emitting a single Plugin in an Alternate Output Directory session.
/// </summary>
public sealed record AlternateOutputWriteResult
{
    public required PluginKey Plugin { get; init; }
    public required PluginCommitStatus Status { get; init; }
    public uint PreCleanCrc32 { get; init; }
    public uint PostCleanCrc32 { get; init; }
    public long PostCleanFileSize { get; init; }
    public string? OutputFilePath { get; init; }
    public bool OverwroteExistingOutput { get; init; }
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Outcome of finalizing an Alternate Output Directory session (packaging flat-root .zip when enabled
/// and cleaning up temporary staging files).
/// </summary>
public sealed record AlternateOutputFinalizeResult(
    bool ArchiveAsZip,
    string OutputDirectory,
    string? ArchiveFilePath,
    int CleanedPluginCount,
    IReadOnlyList<PluginKey> EmittedPlugins);

/// <summary>
/// Run-scoped Alternate Output Directory session keeping Data/ strictly read-only, resolving
/// same-run cleaned Master overlays without picking up stale prior-run files, and writing
/// Cleaned-only Plugins either as loose flat files or a flat archive-root mod-manager .zip.
/// </summary>
public interface IAlternateOutputSession : IDisposable
{
    Guid RunId { get; }
    TargetGame TargetGame { get; }
    string DataDirectory { get; }
    string OutputDirectory { get; }
    bool ArchiveAsZip { get; }
    int CleanedPluginCount { get; }

    string ResolvePluginReadPath(PluginKey plugin);

    Task<AlternateOutputWriteResult> WriteCleanedPluginAsync(
        AlternateOutputWriteRequest request,
        CancellationToken cancellationToken = default);

    Task<AlternateOutputFinalizeResult> FinalizeAsync(
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Validates Alternate Output Directory isolation from Data/ and creates run-scoped output sessions.
/// </summary>
public interface IAlternateOutputService
{
    AlternateOutputValidationResult ValidateOutputDirectory(
        string dataDirectory,
        string? outputDirectory);

    IAlternateOutputSession BeginRunSession(AlternateOutputSessionRequest request);
}
