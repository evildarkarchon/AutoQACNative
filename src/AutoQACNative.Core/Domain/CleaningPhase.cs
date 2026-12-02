namespace AutoQACNative.Core.Domain;

/// <summary>
/// Coarse lifecycle phase reported by CleaningProgressEvent updates.
/// </summary>
public enum CleaningPhase
{
    PreFlight = 0,
    ScanningFrame = 1,
    LoadingMasters = 2,
    AnalyzingPass = 3,
    Patching = 4,
    BackingUp = 5,
    Committing = 6,
    Completed = 7
}
