using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Mutagen-encapsulated entry point for executing Quick Auto Clean (QAC) Cleaning Queues.
/// </summary>
public interface ICleaningEngine
{
    bool IsRunning { get; }
    void TriggerBackgroundWarmup();
    Task<CleaningRunReport> ExecuteAsync(
        CleaningQueueRequest request,
        IProgress<CleaningProgressEvent>? progress = null,
        CancellationToken cancellationToken = default);
}
