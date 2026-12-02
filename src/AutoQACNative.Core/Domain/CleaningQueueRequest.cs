namespace AutoQACNative.Core.Domain;

/// <summary>
/// Immutable request describing a single Cleaning Queue session submitted to ICleaningEngine.
/// </summary>
public sealed record CleaningQueueRequest
{
    public required TargetGame TargetGame { get; init; }
    public required string DataDirectory { get; init; }
    public required IReadOnlyList<PluginKey> Plugins { get; init; }
    public CleaningMode Mode { get; init; } = CleaningMode.LiveClean;
    public string? PluginsTxtPath { get; init; }
    public bool StopOnFirstError { get; init; }
    public bool SkipLootVerifiedClean { get; init; }
    public bool CreateBackup { get; init; } = true;
    public string? BackupRootOverride { get; init; }
    public string? AlternateOutputDirectory { get; init; }
    public bool AlternateOutputAsZip { get; init; }

    public bool IsDryRun => Mode == CleaningMode.DryRun;
}
