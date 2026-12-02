namespace AutoQACNative.Core.Domain;

/// <summary>
/// Structured per-Plugin outcome recorded in a CleaningRunReport.
/// </summary>
public sealed record PluginCleaningResult
{
    public required PluginKey Plugin { get; init; }
    public required CleaningStatus Status { get; init; }
    public int ItmCount { get; init; }
    public int UdrCount { get; init; }
    public int DeletedNavmeshCount { get; init; }
    public int EmptyGroupsRemoved { get; init; }
    public int PassesExecuted { get; init; }
    public uint? PreCleanCrc32 { get; init; }
    public uint? PostCleanCrc32 { get; init; }
    public bool OverwroteExistingOutput { get; init; }
    public LootCleaningStatus LootStatus { get; init; } = LootCleaningStatus.Unknown;
    public LootCleaningComparison? LootComparison { get; init; }
    public string? SkipReason { get; init; }
    public string? ErrorMessage { get; init; }
    public TimeSpan Duration { get; init; }
    public IReadOnlyList<CleaningWarning> Warnings { get; init; } = Array.Empty<CleaningWarning>();
    public IReadOnlyList<CleaningFinding> Findings { get; init; } = Array.Empty<CleaningFinding>();
}
