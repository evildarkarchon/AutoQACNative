namespace AutoQACNative.Core.Domain;

/// <summary>
/// Optional tuning overrides for Master overlay caching and pass buffer spilling.
/// Null properties select automatic runtime defaults.
/// </summary>
public sealed record CleaningEngineOptions
{
    public long? MasterCacheSoftCeilingBytes { get; init; }
    public int? MaxOpenMasterHandles { get; init; }
    public long? PassSpillThresholdBytes { get; init; }
    public long? DryRunTotalRamBudgetBytes { get; init; }
}
