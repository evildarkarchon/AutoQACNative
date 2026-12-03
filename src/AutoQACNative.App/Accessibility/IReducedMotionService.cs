namespace AutoQACNative.App.Accessibility;

/// <summary>
/// Platform probe isolating OS animation preference and High Contrast queries for deterministic testing.
/// </summary>
public interface IReducedMotionPlatformProbe
{
    /// <summary>
    /// Returns <see langword="true"/> when the OS reports that client-area animations are disabled
    /// (e.g., Windows <c>SPI_GETCLIENTAREAANIMATION == FALSE</c>). Defaults to <see langword="false"/> on non-Windows.
    /// </summary>
    bool IsOsAnimationDisabled();

    /// <summary>
    /// Returns <see langword="true"/> when OS or application High Contrast mode is active.
    /// </summary>
    bool IsOsHighContrastActive();
}

/// <summary>
/// Exposes effective reduced-motion state combining OS animation preferences and active High Contrast mode.
/// </summary>
public interface IReducedMotionService
{
    /// <summary>
    /// Gets whether reduced motion is currently enabled (OS client-area animations disabled OR High Contrast active).
    /// </summary>
    bool IsReducedMotionEnabled { get; }

    /// <summary>
    /// Gets whether the OS reports client-area animations disabled.
    /// </summary>
    bool IsSystemAnimationDisabled { get; }

    /// <summary>
    /// Gets whether High Contrast mode is currently considered active.
    /// </summary>
    bool IsHighContrastActive { get; }

    /// <summary>
    /// Raised whenever the effective <see cref="IsReducedMotionEnabled"/> value transitions.
    /// </summary>
    event EventHandler<bool>? ReducedMotionChanged;

    /// <summary>
    /// Re-queries the platform probe and raises <see cref="ReducedMotionChanged"/> if the effective state changed.
    /// </summary>
    void Refresh();

    /// <summary>
    /// Applies or clears an explicit High Contrast state notification (for example from theme/platform color updates).
    /// Passing <see langword="null"/> returns High Contrast detection to the platform probe.
    /// </summary>
    void SetHighContrastOverride(bool? isHighContrast);
}
