namespace AutoQACNative.Core.Domain;

/// <summary>
/// Structured Cleaning Report produced by a Live Clean or Dry Run Cleaning Queue session.
/// </summary>
public sealed record CleaningRunReport
{
    public required Guid RunId { get; init; }
    public required TargetGame TargetGame { get; init; }
    public required CleaningMode Mode { get; init; }
    public required string DataDirectory { get; init; }
    public required DateTimeOffset StartedAtUtc { get; init; }
    public required DateTimeOffset CompletedAtUtc { get; init; }
    public bool WasCancelled { get; init; }
    public string? FatalError { get; init; }
    public string? BackupDirectory { get; init; }
    public string? AlternateOutputPath { get; init; }
    public IReadOnlyList<PluginCleaningResult> Results { get; init; } = Array.Empty<PluginCleaningResult>();
    public IReadOnlyList<CleaningWarning> RunWarnings { get; init; } = Array.Empty<CleaningWarning>();

    public TimeSpan Duration => CompletedAtUtc - StartedAtUtc;
    public int TotalItms => Results.Sum(static r => r.ItmCount);
    public int TotalUdrs => Results.Sum(static r => r.UdrCount);
    public int TotalDeletedNavmeshes => Results.Sum(static r => r.DeletedNavmeshCount);
    public int CleanedCount => CountByStatus(CleaningStatus.Cleaned);
    public int WouldCleanCount => CountByStatus(CleaningStatus.WouldClean);
    public int AlreadyCleanCount => CountByStatus(CleaningStatus.AlreadyClean);
    public int SkippedCount => CountByStatus(CleaningStatus.Skipped);
    public int FailedCount => CountByStatus(CleaningStatus.Failed);
    public int CancelledCount => CountByStatus(CleaningStatus.Cancelled);
    public int NotRunCount => CountByStatus(CleaningStatus.NotRun);

    private int CountByStatus(CleaningStatus status)
    {
        var count = 0;
        foreach (var result in Results)
        {
            if (result.Status == status)
            {
                count++;
            }
        }

        return count;
    }
}
