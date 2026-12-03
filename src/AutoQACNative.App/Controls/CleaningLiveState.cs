namespace AutoQACNative.App.Controls;

/// <summary>
/// Transient live execution state displayed for a Plugin while a Cleaning Queue run is active.
/// </summary>
public enum CleaningLiveState
{
    None = 0,
    Queued = 1,
    Cleaning = 2,
    Committing = 3
}
