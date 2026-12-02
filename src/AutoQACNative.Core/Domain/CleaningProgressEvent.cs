namespace AutoQACNative.Core.Domain;

/// <summary>
/// Immutable base event emitted synchronously in strict order by ICleaningEngine.ExecuteAsync.
/// </summary>
public abstract record CleaningProgressEvent
{
    public required Guid RunId { get; init; }
    public required TargetGame TargetGame { get; init; }

    public int CompletedPlugins
    {
        get;
        init => field = Math.Max(0, value);
    }

    public int TotalPlugins
    {
        get;
        init => field = Math.Max(0, value);
    }

    public double OverallProgress
    {
        get;
        init => field = double.IsNaN(value) ? 0.0 : Math.Clamp(value, 0.0, 1.0);
    }

    public virtual CleaningPhase Phase { get; init; }
    public required DateTimeOffset TimestampUtc { get; init; }
    public bool IsIndeterminate { get; init; }
    public bool IsNonCancellable { get; init; }
}

public sealed record RunStartedProgressEvent : CleaningProgressEvent
{
    public override CleaningPhase Phase { get; init; } = CleaningPhase.PreFlight;
    public required IReadOnlyList<PluginKey> ExecutionOrder { get; init; }
    public bool WasReordered { get; init; }
}

public sealed record PreFlightProgressEvent : CleaningProgressEvent
{
    public override CleaningPhase Phase { get; init; } = CleaningPhase.PreFlight;
    public required string Message { get; init; }
    public int InspectedHeaders { get; init; }
    public int TotalHeadersToInspect { get; init; }
}

public sealed record PluginStartedProgressEvent : CleaningProgressEvent
{
    public override CleaningPhase Phase { get; init; } = CleaningPhase.ScanningFrame;
    public required PluginKey Plugin { get; init; }
    public int PluginIndex { get; init; }
}

public sealed record PluginPhaseProgressEvent : CleaningProgressEvent
{
    public required PluginKey Plugin { get; init; }
    public int PluginIndex { get; init; }
    public int? PassNumber { get; init; }
    public int Processed { get; init; }
    public int Total { get; init; }
    public string? Detail { get; init; }
}

public sealed record PluginCompletedProgressEvent : CleaningProgressEvent
{
    public override CleaningPhase Phase { get; init; } = CleaningPhase.Completed;
    public required PluginCleaningResult Result { get; init; }
    public int PluginIndex { get; init; }
}

public sealed record RunCompletedProgressEvent : CleaningProgressEvent
{
    public override CleaningPhase Phase { get; init; } = CleaningPhase.Completed;
    public required CleaningRunReport Report { get; init; }
}
