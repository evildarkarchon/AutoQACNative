using AutoQACNative.App.Windowing;
using AutoQACNative.Core.Settings;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Windowing;

public sealed class WindowBoundsManagerTests
{
    private readonly WindowBoundsManager _manager = new();

    [Fact]
    public void ResolvePlacement_FirstLaunchOnLargeMonitor_UsesDefault1200x740Centered()
    {
        var primary = new ScreenDescriptor(
            Bounds: new PixelRect(0, 0, 2560, 1440),
            WorkingArea: new PixelRect(0, 0, 2560, 1400),
            Scaling: 1.0,
            IsPrimary: true);

        var placement = _manager.ResolvePlacement(persisted: null, [primary]);

        placement.Width.ShouldBe(WindowBoundsManager.DefaultWidth);
        placement.Height.ShouldBe(WindowBoundsManager.DefaultHeight);
        placement.WindowState.ShouldBe(WindowState.Normal);
        placement.WasClampedOrReset.ShouldBeFalse();
        placement.Position.X.ShouldBe((2560 - 1200) / 2);
        placement.Position.Y.ShouldBe((1400 - 740) / 2);
    }

    [Fact]
    public void ResolvePlacement_FirstLaunchOn1080pAt150PercentScaling_ClampsTo90PercentWorkingAreaAboveMinimum()
    {
        // 1920x1040 physical working area at 150% DPI = 1280 x 693.33 DIPs -> 90% = 1152 x 624 DIPs.
        var laptop = new ScreenDescriptor(
            Bounds: new PixelRect(0, 0, 1920, 1080),
            WorkingArea: new PixelRect(0, 0, 1920, 1040),
            Scaling: 1.5,
            IsPrimary: true);

        var placement = _manager.ResolvePlacement(persisted: null, [laptop]);

        placement.Width.ShouldBe(1152.0, tolerance: 0.5);
        placement.Height.ShouldBe(624.0, tolerance: 0.5);
        placement.Width.ShouldBeGreaterThanOrEqualTo(WindowBoundsManager.MinWidth);
        placement.Height.ShouldBeGreaterThanOrEqualTo(WindowBoundsManager.MinHeight);
        placement.WindowState.ShouldBe(WindowState.Normal);
    }

    [Fact]
    public void ResolvePlacement_FirstLaunchOnVerySmallScreen_NeverExceedsWorkingArea()
    {
        var small = new ScreenDescriptor(
            Bounds: new PixelRect(0, 0, 800, 600),
            WorkingArea: new PixelRect(0, 0, 800, 560),
            Scaling: 1.0,
            IsPrimary: true);

        var placement = _manager.ResolvePlacement(persisted: null, [small]);

        placement.Width.ShouldBeLessThanOrEqualTo(800);
        placement.Height.ShouldBeLessThanOrEqualTo(560);
        placement.Position.X.ShouldBeGreaterThanOrEqualTo(0);
        placement.Position.Y.ShouldBeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public void ResolvePlacement_PersistedOnSecondaryLeftMonitorWithMixedDpi_RestoresOnSecondaryMonitor()
    {
        var leftSecondary = new ScreenDescriptor(
            Bounds: new PixelRect(-1920, 0, 1920, 1080),
            WorkingArea: new PixelRect(-1920, 0, 1920, 1040),
            Scaling: 1.25,
            IsPrimary: false);

        var rightPrimary = new ScreenDescriptor(
            Bounds: new PixelRect(0, 0, 2560, 1440),
            WorkingArea: new PixelRect(0, 0, 2560, 1400),
            Scaling: 1.0,
            IsPrimary: true);

        var persisted = new WindowBoundsSettings(
            X: -1800,
            Y: 60,
            Width: 1100,
            Height: 700,
            IsMaximized: true);

        var placement = _manager.ResolvePlacement(persisted, [leftSecondary, rightPrimary]);

        placement.Position.X.ShouldBe(-1800);
        placement.Position.Y.ShouldBe(60);
        placement.Width.ShouldBe(1100);
        placement.Height.ShouldBe(700);
        placement.WindowState.ShouldBe(WindowState.Maximized);
        placement.WasClampedOrReset.ShouldBeFalse();
    }

    [Fact]
    public void ResolvePlacement_WhenPersistedMonitorWasDisconnected_ResetsAndCentersOnPrimaryScreen()
    {
        var primary = new ScreenDescriptor(
            Bounds: new PixelRect(0, 0, 1920, 1080),
            WorkingArea: new PixelRect(0, 0, 1920, 1040),
            Scaling: 1.0,
            IsPrimary: true);

        // Formerly positioned on a disconnected right-hand monitor
        var disconnectedBounds = new WindowBoundsSettings(
            X: 2400,
            Y: 120,
            Width: 1280,
            Height: 800,
            IsMaximized: false);

        var placement = _manager.ResolvePlacement(disconnectedBounds, [primary]);

        placement.WasClampedOrReset.ShouldBeTrue();
        placement.Position.X.ShouldBeGreaterThanOrEqualTo(0);
        placement.Position.Y.ShouldBeGreaterThanOrEqualTo(0);
        (placement.Position.X + placement.Width).ShouldBeLessThanOrEqualTo(primary.WorkingArea.Right);
        (placement.Position.Y + placement.Height).ShouldBeLessThanOrEqualTo(primary.WorkingArea.Bottom);
    }

    [Fact]
    public void ResolvePlacement_WhenPersistedBoundsAreTooSmallOrPartiallyOffScreen_EnforcesMinimumAndClampsIntoWorkingArea()
    {
        var primary = new ScreenDescriptor(
            Bounds: new PixelRect(0, 0, 1920, 1080),
            WorkingArea: new PixelRect(0, 40, 1920, 1040), // Top taskbar at Y=0..40
            Scaling: 1.0,
            IsPrimary: true);

        var badBounds = new WindowBoundsSettings(
            X: 1500,
            Y: 10, // Hidden under top taskbar
            Width: 600, // Below 960 min
            Height: 400, // Below 620 min
            IsMaximized: false);

        var placement = _manager.ResolvePlacement(badBounds, [primary]);

        placement.WasClampedOrReset.ShouldBeTrue();
        placement.Width.ShouldBe(WindowBoundsManager.MinWidth);
        placement.Height.ShouldBe(WindowBoundsManager.MinHeight);
        placement.Position.X.ShouldBe(1920 - (int)WindowBoundsManager.MinWidth);
        placement.Position.Y.ShouldBe(40);
    }

    [Fact]
    public void CaptureBounds_NeverPersistsMinimizedStateOrOffscreenMinimizedCoordinates()
    {
        var normalBounds = new WindowBoundsSettings(120, 80, 1200, 740, IsMaximized: false);

        var capturedWhenMinimizedFromNormal = _manager.CaptureBounds(
            WindowState.Minimized,
            new PixelPoint(-32000, -32000),
            new Size(160, 28),
            lastNormalBounds: normalBounds,
            wasMaximizedBeforeMinimize: false);

        capturedWhenMinimizedFromNormal.ShouldBe(normalBounds);

        var capturedWhenMinimizedFromMaximized = _manager.CaptureBounds(
            WindowState.Minimized,
            new PixelPoint(-32000, -32000),
            new Size(160, 28),
            lastNormalBounds: normalBounds,
            wasMaximizedBeforeMinimize: true);

        capturedWhenMinimizedFromMaximized.ShouldBe(normalBounds with { IsMaximized = true });

        var capturedWithoutPriorNormal = _manager.CaptureBounds(
            WindowState.Minimized,
            new PixelPoint(-32000, -32000),
            new Size(160, 28),
            lastNormalBounds: null,
            wasMaximizedBeforeMinimize: false);

        capturedWithoutPriorNormal.ShouldBeNull();
    }

    [Fact]
    public void CaptureBounds_WhenMaximized_PreservesNormalGeometryWithIsMaximizedTrue()
    {
        var normalBounds = new WindowBoundsSettings(150, 90, 1240, 760, IsMaximized: false);

        var captured = _manager.CaptureBounds(
            WindowState.Maximized,
            new PixelPoint(0, 0),
            new Size(2560, 1400),
            lastNormalBounds: normalBounds);

        captured.ShouldBe(normalBounds with { IsMaximized = true });
    }

    [Fact]
    public void ResolvePlacement_WhenDpiIncreasesAfterPersist_ClampsOversizedWindowToWorkingAreaDips()
    {
        // Screen shifted to 150% DPI -> 1920x1040 physical = 1280 x 693.33 DIPs.
        var scaledPrimary = new ScreenDescriptor(
            Bounds: new PixelRect(0, 0, 1920, 1080),
            WorkingArea: new PixelRect(0, 0, 1920, 1040),
            Scaling: 1.5,
            IsPrimary: true);

        var oversizedPersisted = new WindowBoundsSettings(
            X: 100,
            Y: 50,
            Width: 1600,
            Height: 900,
            IsMaximized: false);

        var placement = _manager.ResolvePlacement(oversizedPersisted, [scaledPrimary]);

        placement.WasClampedOrReset.ShouldBeTrue();
        placement.Width.ShouldBe(1280.0, tolerance: 0.5);
        placement.Height.ShouldBe(1040.0 / 1.5, tolerance: 0.5);
        placement.Position.X.ShouldBe(0);
        placement.Position.Y.ShouldBe(0);
    }

    [Fact]
    public void CreateResetPlacementSettings_ReturnsCenteredDefaultBoundsWithMaximizedFalse()
    {
        var primary = new ScreenDescriptor(
            Bounds: new PixelRect(0, 0, 2560, 1440),
            WorkingArea: new PixelRect(0, 0, 2560, 1400),
            Scaling: 1.0,
            IsPrimary: true);

        var reset = _manager.CreateResetPlacementSettings([primary]);

        reset.Width.ShouldBe(WindowBoundsManager.DefaultWidth);
        reset.Height.ShouldBe(WindowBoundsManager.DefaultHeight);
        reset.IsMaximized.ShouldBeFalse();
        reset.X.ShouldBe((2560 - 1200) / 2);
        reset.Y.ShouldBe((1400 - 740) / 2);
    }

    [AvaloniaFact]
    public void ApplyToWindow_SetsMinimumBoundsAndResolvedDimensionsInHeadlessAvalonia()
    {
        var window = new Window();

        var placement = _manager.ApplyToWindow(window, persisted: null);

        window.MinWidth.ShouldBe(WindowBoundsManager.MinWidth);
        window.MinHeight.ShouldBe(WindowBoundsManager.MinHeight);
        window.Width.ShouldBe(placement.Width);
        window.Height.ShouldBe(placement.Height);
        window.WindowState.ShouldBe(WindowState.Normal);
    }

    [AvaloniaTheory]
    [InlineData(-4000, -1200, 1280, 800)]
    [InlineData(5000, 200, 1200, 740)]
    [InlineData(300, 3000, 1200, 740)]
    [InlineData(80, 60, 2800, 1600)]
    public void ApplyToWindow_WithMockPrimaryScreen_ClampsOffScreenAndOversizedPersistedBoundsIntoWorkingArea(
        double x,
        double y,
        double width,
        double height)
    {
        var mockPrimary = new ScreenDescriptor(
            Bounds: new PixelRect(0, 0, 1920, 1080),
            WorkingArea: new PixelRect(48, 32, 1872, 1048),
            Scaling: 1.0,
            IsPrimary: true,
            DisplayName: "Mock Primary");

        var window = new Window();
        var persisted = new WindowBoundsSettings(x, y, width, height, IsMaximized: false);

        var placement = _manager.ApplyToWindow(window, persisted, [mockPrimary]);

        placement.WasClampedOrReset.ShouldBeTrue();
        window.WindowStartupLocation.ShouldBe(WindowStartupLocation.Manual);
        window.Position.ShouldBe(placement.Position);
        window.Width.ShouldBe(placement.Width);
        window.Height.ShouldBe(placement.Height);
        window.Position.X.ShouldBeGreaterThanOrEqualTo(mockPrimary.WorkingArea.X);
        window.Position.Y.ShouldBeGreaterThanOrEqualTo(mockPrimary.WorkingArea.Y);
        (window.Position.X + window.Width).ShouldBeLessThanOrEqualTo(mockPrimary.WorkingArea.Right);
        (window.Position.Y + window.Height).ShouldBeLessThanOrEqualTo(mockPrimary.WorkingArea.Bottom);
    }
}
