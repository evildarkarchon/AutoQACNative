namespace AutoQACNative.Core.Domain;

/// <summary>
/// Canonical per-Plugin outcome status emitted in a Cleaning Report.
/// </summary>
public enum CleaningStatus
{
    Cleaned = 0,
    WouldClean = 1,
    AlreadyClean = 2,
    Skipped = 3,
    Failed = 4,
    Cancelled = 5,
    NotRun = 6
}
