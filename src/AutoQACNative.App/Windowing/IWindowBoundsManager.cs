using AutoQACNative.Core.Settings;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace AutoQACNative.App.Windowing;

/// <summary>
/// Platform-neutral snapshot of a display monitor's bounds, working area, and DPI scaling factor.
/// </summary>
public sealed record ScreenDescriptor(
    PixelRect Bounds,
    PixelRect WorkingArea,
    double Scaling,
    bool IsPrimary,
    string? DisplayName = null)
{
    public static ScreenDescriptor FromAvaloniaScreen(Screen screen)
    {
        ArgumentNullException.ThrowIfNull(screen);

        return new ScreenDescriptor(
            Bounds: screen.Bounds,
            WorkingArea: screen.WorkingArea,
            Scaling: screen.Scaling > 0 && double.IsFinite(screen.Scaling) ? screen.Scaling : 1.0,
            IsPrimary: screen.IsPrimary,
            DisplayName: screen.DisplayName);
    }
}

/// <summary>
/// Validated window placement geometry ready to apply to an Avalonia <see cref="Window"/>.
/// </summary>
public sealed record ResolvedWindowPlacement(
    PixelPoint Position,
    double Width,
    double Height,
    WindowState WindowState,
    bool WasClampedOrReset);

/// <summary>
/// Manages default sizing, multi-monitor-safe bounds restoration, DPI clamping, and persistence capture
/// for the main Split Workbench window.
/// </summary>
public interface IWindowBoundsManager
{
    ResolvedWindowPlacement ResolvePlacement(
        WindowBoundsSettings? persisted,
        IReadOnlyList<ScreenDescriptor> screens);

    ResolvedWindowPlacement ApplyToWindow(
        Window window,
        WindowBoundsSettings? persisted);

    ResolvedWindowPlacement ApplyToWindow(
        Window window,
        WindowBoundsSettings? persisted,
        IReadOnlyList<ScreenDescriptor> screens);

    WindowBoundsSettings? CaptureBounds(
        WindowState windowState,
        PixelPoint position,
        Size sizeDips,
        WindowBoundsSettings? lastNormalBounds,
        bool wasMaximizedBeforeMinimize = false);

    WindowBoundsSettings? CaptureFromWindow(
        Window window,
        WindowBoundsSettings? lastNormalBounds,
        bool wasMaximizedBeforeMinimize = false);

    WindowBoundsSettings CreateResetPlacementSettings(IReadOnlyList<ScreenDescriptor> screens);
}
