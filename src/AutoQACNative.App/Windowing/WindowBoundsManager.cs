using AutoQACNative.Core.Settings;
using Avalonia;
using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;

namespace AutoQACNative.App.Windowing;

/// <summary>
/// Enforces AutoQACNative's window geometry contract:
/// default <c>1200 x 740</c> DIPs clamped to <c>90%</c> of active <c>WorkingArea</c>,
/// minimum <c>960 x 620</c> DIPs, multi-monitor validation against <c>Screens.All</c>,
/// and never persisting <see cref="WindowState.Minimized"/>.
/// </summary>
public sealed class WindowBoundsManager : IWindowBoundsManager
{
    public const double DefaultWidth = 1200.0;
    public const double DefaultHeight = 740.0;
    public const double MinWidth = 960.0;
    public const double MinHeight = 620.0;
    public const double FirstLaunchWorkingAreaMaxRatio = 0.90;

    private const double MinVisibleWidthDips = 100.0;
    private const double MinVisibleTitleBarHeightDips = 32.0;

    private readonly Func<Window, IReadOnlyList<ScreenDescriptor>>? _screenProvider;

    [ActivatorUtilitiesConstructor]
    public WindowBoundsManager()
        : this(screenProvider: null)
    {
    }

    public WindowBoundsManager(Func<Window, IReadOnlyList<ScreenDescriptor>>? screenProvider)
    {
        _screenProvider = screenProvider;
    }

    public ResolvedWindowPlacement ResolvePlacement(
        WindowBoundsSettings? persisted,
        IReadOnlyList<ScreenDescriptor> screens)
    {
        ArgumentNullException.ThrowIfNull(screens);

        var validPersisted = IsValidBounds(persisted) ? persisted : null;

        if (screens.Count == 0)
        {
            if (validPersisted is null)
            {
                return new ResolvedWindowPlacement(
                    Position: new PixelPoint(0, 0),
                    Width: DefaultWidth,
                    Height: DefaultHeight,
                    WindowState: WindowState.Normal,
                    WasClampedOrReset: persisted is not null);
            }

            var widthNoScreen = Math.Max(MinWidth, validPersisted.Width);
            var heightNoScreen = Math.Max(MinHeight, validPersisted.Height);
            var clampedNoScreen = !NearlyEqual(widthNoScreen, validPersisted.Width)
                || !NearlyEqual(heightNoScreen, validPersisted.Height);

            return new ResolvedWindowPlacement(
                Position: new PixelPoint((int)Math.Round(validPersisted.X), (int)Math.Round(validPersisted.Y)),
                Width: widthNoScreen,
                Height: heightNoScreen,
                WindowState: validPersisted.IsMaximized ? WindowState.Maximized : WindowState.Normal,
                WasClampedOrReset: clampedNoScreen);
        }

        var primary = SelectPrimaryScreen(screens);

        if (validPersisted is null)
        {
            return CreateDefaultPlacementOnScreen(primary, wasClampedOrReset: persisted is not null);
        }

        var matchedScreen = FindBestMatchingScreen(validPersisted, screens);
        if (matchedScreen is null)
        {
            // Disconnected monitor or completely off-screen bounds -> clamp and center on primary monitor.
            var (resetWidth, resetHeight) = ClampRestoredSizeToScreen(validPersisted.Width, validPersisted.Height, primary);
            var resetPosition = CenterInWorkingArea(primary, resetWidth, resetHeight);

            return new ResolvedWindowPlacement(
                Position: resetPosition,
                Width: resetWidth,
                Height: resetHeight,
                WindowState: validPersisted.IsMaximized ? WindowState.Maximized : WindowState.Normal,
                WasClampedOrReset: true);
        }

        var scaling = NormalizeScaling(matchedScreen.Scaling);
        var (clampedWidth, clampedHeight) = ClampRestoredSizeToScreen(validPersisted.Width, validPersisted.Height, matchedScreen);
        var physicalWidth = (int)Math.Round(clampedWidth * scaling);
        var physicalHeight = (int)Math.Round(clampedHeight * scaling);

        var requestedX = (int)Math.Round(validPersisted.X);
        var requestedY = (int)Math.Round(validPersisted.Y);

        var working = matchedScreen.WorkingArea;
        var maxX = Math.Max(working.X, working.Right - physicalWidth);
        var maxY = Math.Max(working.Y, working.Bottom - physicalHeight);

        var clampedX = Math.Clamp(requestedX, working.X, maxX);
        var clampedY = Math.Clamp(requestedY, working.Y, maxY);

        var wasClamped = !NearlyEqual(clampedWidth, validPersisted.Width)
            || !NearlyEqual(clampedHeight, validPersisted.Height)
            || clampedX != requestedX
            || clampedY != requestedY;

        return new ResolvedWindowPlacement(
            Position: new PixelPoint(clampedX, clampedY),
            Width: clampedWidth,
            Height: clampedHeight,
            WindowState: validPersisted.IsMaximized ? WindowState.Maximized : WindowState.Normal,
            WasClampedOrReset: wasClamped);
    }

    public ResolvedWindowPlacement ApplyToWindow(Window window, WindowBoundsSettings? persisted)
    {
        ArgumentNullException.ThrowIfNull(window);

        var screenDescriptors = _screenProvider is not null
            ? (_screenProvider(window) ?? Array.Empty<ScreenDescriptor>())
            : ExtractScreenDescriptors(window);

        return ApplyToWindow(window, persisted, screenDescriptors);
    }

    public ResolvedWindowPlacement ApplyToWindow(
        Window window,
        WindowBoundsSettings? persisted,
        IReadOnlyList<ScreenDescriptor> screens)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(screens);

        var placement = ResolvePlacement(persisted, screens);

        window.MinWidth = MinWidth;
        window.MinHeight = MinHeight;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = placement.Position;
        window.Width = placement.Width;
        window.Height = placement.Height;
        window.WindowState = placement.WindowState;

        return placement;
    }

    public WindowBoundsSettings? CaptureBounds(
        WindowState windowState,
        PixelPoint position,
        Size sizeDips,
        WindowBoundsSettings? lastNormalBounds,
        bool wasMaximizedBeforeMinimize = false)
    {
        var validNormal = IsValidBounds(lastNormalBounds) ? lastNormalBounds : null;

        // NEVER persist Minimized state or Win32 off-screen minimized coordinates (-32000, -32000).
        if (windowState == WindowState.Minimized)
        {
            return validNormal is not null
                ? validNormal with { IsMaximized = wasMaximizedBeforeMinimize }
                : null;
        }

        if (windowState == WindowState.Maximized)
        {
            if (validNormal is not null)
            {
                return validNormal with { IsMaximized = true };
            }

            return TryCreateBounds(position, sizeDips, isMaximized: true);
        }

        return TryCreateBounds(position, sizeDips, isMaximized: false) ?? validNormal;
    }

    public WindowBoundsSettings? CaptureFromWindow(
        Window window,
        WindowBoundsSettings? lastNormalBounds,
        bool wasMaximizedBeforeMinimize = false)
    {
        ArgumentNullException.ThrowIfNull(window);

        var width = double.IsFinite(window.Width) && window.Width > 0
            ? window.Width
            : window.ClientSize.Width;
        var height = double.IsFinite(window.Height) && window.Height > 0
            ? window.Height
            : window.ClientSize.Height;

        return CaptureBounds(
            window.WindowState,
            window.Position,
            new Size(width, height),
            lastNormalBounds,
            wasMaximizedBeforeMinimize);
    }

    public WindowBoundsSettings CreateResetPlacementSettings(IReadOnlyList<ScreenDescriptor> screens)
    {
        var placement = ResolvePlacement(persisted: null, screens);
        return new WindowBoundsSettings(
            X: placement.Position.X,
            Y: placement.Position.Y,
            Width: placement.Width,
            Height: placement.Height,
            IsMaximized: false);
    }

    private static ResolvedWindowPlacement CreateDefaultPlacementOnScreen(
        ScreenDescriptor screen,
        bool wasClampedOrReset)
    {
        var scaling = NormalizeScaling(screen.Scaling);
        var workingDipWidth = screen.WorkingArea.Width / scaling;
        var workingDipHeight = screen.WorkingArea.Height / scaling;

        var width = ClampFirstLaunchDimension(DefaultWidth, MinWidth, workingDipWidth);
        var height = ClampFirstLaunchDimension(DefaultHeight, MinHeight, workingDipHeight);
        var position = CenterInWorkingArea(screen, width, height);

        return new ResolvedWindowPlacement(
            Position: position,
            Width: width,
            Height: height,
            WindowState: WindowState.Normal,
            WasClampedOrReset: wasClampedOrReset);
    }

    private static double ClampFirstLaunchDimension(double defaultDips, double minDips, double workingAreaDips)
    {
        if (!double.IsFinite(workingAreaDips) || workingAreaDips <= 0)
        {
            return defaultDips;
        }

        var capped = Math.Min(defaultDips, workingAreaDips * FirstLaunchWorkingAreaMaxRatio);
        var effectiveMin = Math.Min(minDips, workingAreaDips);
        return Math.Clamp(capped, effectiveMin, workingAreaDips);
    }

    private static (double Width, double Height) ClampRestoredSizeToScreen(
        double requestedWidth,
        double requestedHeight,
        ScreenDescriptor screen)
    {
        var scaling = NormalizeScaling(screen.Scaling);
        var workingDipWidth = screen.WorkingArea.Width / scaling;
        var workingDipHeight = screen.WorkingArea.Height / scaling;

        var width = ClampRestoredDimension(requestedWidth, MinWidth, workingDipWidth);
        var height = ClampRestoredDimension(requestedHeight, MinHeight, workingDipHeight);
        return (width, height);
    }

    private static double ClampRestoredDimension(double requestedDips, double minDips, double workingAreaDips)
    {
        if (!double.IsFinite(workingAreaDips) || workingAreaDips <= 0)
        {
            return Math.Max(minDips, requestedDips);
        }

        // Floor fractional DIP caps (e.g. 1040 / 1.5 = 693.33 -> 693) so platform integer DIP
        // rounding never pushes the restored window 1px past the monitor's WorkingArea.
        var maxDips = workingAreaDips >= 1.0 ? Math.Floor(workingAreaDips) : workingAreaDips;
        var effectiveMin = Math.Min(minDips, maxDips);
        return Math.Clamp(requestedDips, effectiveMin, maxDips);
    }

    private static PixelPoint CenterInWorkingArea(ScreenDescriptor screen, double widthDips, double heightDips)
    {
        var scaling = NormalizeScaling(screen.Scaling);
        var physicalWidth = (int)Math.Round(widthDips * scaling);
        var physicalHeight = (int)Math.Round(heightDips * scaling);

        var x = screen.WorkingArea.X + Math.Max(0, (screen.WorkingArea.Width - physicalWidth) / 2);
        var y = screen.WorkingArea.Y + Math.Max(0, (screen.WorkingArea.Height - physicalHeight) / 2);
        return new PixelPoint(x, y);
    }

    private static ScreenDescriptor? FindBestMatchingScreen(
        WindowBoundsSettings bounds,
        IReadOnlyList<ScreenDescriptor> screens)
    {
        ScreenDescriptor? bestScreen = null;
        long bestArea = 0;

        foreach (var screen in screens)
        {
            var scaling = NormalizeScaling(screen.Scaling);
            var physicalWidth = Math.Max(1, (int)Math.Round(bounds.Width * scaling));
            var physicalHeight = Math.Max(1, (int)Math.Round(bounds.Height * scaling));
            var candidateRect = new PixelRect(
                (int)Math.Round(bounds.X),
                (int)Math.Round(bounds.Y),
                physicalWidth,
                physicalHeight);

            var intersection = candidateRect.Intersect(screen.WorkingArea);
            if (intersection.Width <= 0 || intersection.Height <= 0)
            {
                continue;
            }

            var minRequiredWidth = Math.Min(physicalWidth, (int)Math.Round(MinVisibleWidthDips * scaling));
            var minRequiredHeight = Math.Min(physicalHeight, (int)Math.Round(MinVisibleTitleBarHeightDips * scaling));

            if (intersection.Width < minRequiredWidth || intersection.Height < minRequiredHeight)
            {
                continue;
            }

            var overlapArea = (long)intersection.Width * intersection.Height;
            if (overlapArea > bestArea)
            {
                bestArea = overlapArea;
                bestScreen = screen;
            }
        }

        return bestScreen;
    }

    private static ScreenDescriptor SelectPrimaryScreen(IReadOnlyList<ScreenDescriptor> screens)
    {
        foreach (var screen in screens)
        {
            if (screen.IsPrimary)
            {
                return screen;
            }
        }

        return screens[0];
    }

    private static IReadOnlyList<ScreenDescriptor> ExtractScreenDescriptors(Window window)
    {
        var allScreens = window.Screens?.All;
        if (allScreens is null || allScreens.Count == 0)
        {
            return Array.Empty<ScreenDescriptor>();
        }

        var descriptors = new List<ScreenDescriptor>(allScreens.Count);
        foreach (var screen in allScreens)
        {
            if (screen.WorkingArea.Width > 0 && screen.WorkingArea.Height > 0)
            {
                descriptors.Add(ScreenDescriptor.FromAvaloniaScreen(screen));
            }
        }

        return descriptors;
    }

    private static WindowBoundsSettings? TryCreateBounds(PixelPoint position, Size sizeDips, bool isMaximized)
    {
        if (!double.IsFinite(sizeDips.Width) || !double.IsFinite(sizeDips.Height)
            || sizeDips.Width <= 0 || sizeDips.Height <= 0)
        {
            return null;
        }

        return new WindowBoundsSettings(
            X: position.X,
            Y: position.Y,
            Width: sizeDips.Width,
            Height: sizeDips.Height,
            IsMaximized: isMaximized);
    }

    private static bool IsValidBounds(WindowBoundsSettings? bounds)
        => bounds is not null
            && double.IsFinite(bounds.X)
            && double.IsFinite(bounds.Y)
            && double.IsFinite(bounds.Width)
            && double.IsFinite(bounds.Height)
            && bounds.Width > 0
            && bounds.Height > 0;

    private static double NormalizeScaling(double scaling)
        => double.IsFinite(scaling) && scaling > 0 ? scaling : 1.0;

    private static bool NearlyEqual(double left, double right)
        => Math.Abs(left - right) <= 0.01;
}
