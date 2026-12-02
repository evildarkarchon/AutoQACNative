namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Summary of a best-effort startup sweep of stale &lt;Temp&gt;\AutoQACNative\runs\&lt;pid&gt;_&lt;runId&gt;\ folders.
/// </summary>
public sealed record TempSpillSweepResult(
    int RemovedCount,
    int SkippedLiveCount,
    int SkippedUnrecognizedCount,
    int FailedCount,
    IReadOnlyList<string> RemovedDirectories)
{
    public static TempSpillSweepResult Empty { get; } = new(0, 0, 0, 0, Array.Empty<string>());
}

/// <summary>
/// Sweeps stale run-scoped temp spill folders belonging to dead processes at startup.
/// </summary>
public interface ITempSpillDirectorySweeper
{
    TempSpillSweepResult Sweep(string tempRunsRootDirectory);
}
