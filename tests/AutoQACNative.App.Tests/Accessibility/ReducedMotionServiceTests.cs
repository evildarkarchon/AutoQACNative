using AutoQACNative.App.Accessibility;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Accessibility;

public sealed class ReducedMotionServiceTests
{
    [Fact]
    public void IsReducedMotionEnabled_WhenOsAnimationsEnabledAndNotHighContrast_ReturnsFalse()
    {
        var probe = Substitute.For<IReducedMotionPlatformProbe>();
        probe.IsOsAnimationDisabled().Returns(false);
        probe.IsOsHighContrastActive().Returns(false);

        var service = new WindowsReducedMotionService(probe);

        service.IsSystemAnimationDisabled.ShouldBeFalse();
        service.IsHighContrastActive.ShouldBeFalse();
        service.IsReducedMotionEnabled.ShouldBeFalse();
    }

    [Fact]
    public void IsReducedMotionEnabled_WhenOsAnimationsDisabled_ReturnsTrue()
    {
        var probe = Substitute.For<IReducedMotionPlatformProbe>();
        probe.IsOsAnimationDisabled().Returns(true);
        probe.IsOsHighContrastActive().Returns(false);

        var service = new WindowsReducedMotionService(probe);

        service.IsSystemAnimationDisabled.ShouldBeTrue();
        service.IsHighContrastActive.ShouldBeFalse();
        service.IsReducedMotionEnabled.ShouldBeTrue();
    }

    [Fact]
    public void IsReducedMotionEnabled_WhenHighContrastActiveEvenWithOsAnimationsEnabled_ReturnsTrue()
    {
        var probe = Substitute.For<IReducedMotionPlatformProbe>();
        probe.IsOsAnimationDisabled().Returns(false);
        probe.IsOsHighContrastActive().Returns(true);

        var service = new WindowsReducedMotionService(probe);

        service.IsSystemAnimationDisabled.ShouldBeFalse();
        service.IsHighContrastActive.ShouldBeTrue();
        service.IsReducedMotionEnabled.ShouldBeTrue();
    }

    [Fact]
    public void Refresh_WhenProbeStateChanges_RaisesReducedMotionChangedOncePerEffectiveTransition()
    {
        var animationsDisabled = false;
        var highContrast = false;

        var probe = Substitute.For<IReducedMotionPlatformProbe>();
        probe.IsOsAnimationDisabled().Returns(_ => animationsDisabled);
        probe.IsOsHighContrastActive().Returns(_ => highContrast);

        var service = new WindowsReducedMotionService(probe);
        var events = new List<bool>();
        service.ReducedMotionChanged += (_, enabled) => events.Add(enabled);

        // No change -> no event
        service.Refresh();
        events.ShouldBeEmpty();

        // System animation turned off -> true
        animationsDisabled = true;
        service.Refresh();
        service.IsReducedMotionEnabled.ShouldBeTrue();
        events.ShouldBe([true]);

        // HighContrast also turned on -> still true, so no redundant notification
        highContrast = true;
        service.Refresh();
        service.IsReducedMotionEnabled.ShouldBeTrue();
        events.ShouldBe([true]);

        // System animation re-enabled, but HighContrast still active -> remains true
        animationsDisabled = false;
        service.Refresh();
        service.IsReducedMotionEnabled.ShouldBeTrue();
        events.ShouldBe([true]);

        // HighContrast turned off -> transitions back to false
        highContrast = false;
        service.Refresh();
        service.IsReducedMotionEnabled.ShouldBeFalse();
        events.ShouldBe([true, false]);
    }

    [Fact]
    public void SetHighContrastOverride_OverridesProbeAndNotifiesWhenEffectiveValueChanges()
    {
        var probe = Substitute.For<IReducedMotionPlatformProbe>();
        probe.IsOsAnimationDisabled().Returns(false);
        probe.IsOsHighContrastActive().Returns(false);

        var service = new WindowsReducedMotionService(probe);
        var events = new List<bool>();
        service.ReducedMotionChanged += (_, enabled) => events.Add(enabled);

        service.SetHighContrastOverride(true);
        service.IsHighContrastActive.ShouldBeTrue();
        service.IsReducedMotionEnabled.ShouldBeTrue();
        events.ShouldBe([true]);

        // Clearing override returns to probe value (false)
        service.SetHighContrastOverride(null);
        service.IsHighContrastActive.ShouldBeFalse();
        service.IsReducedMotionEnabled.ShouldBeFalse();
        events.ShouldBe([true, false]);
    }

    [Fact]
    public void DefaultPlatformProbe_DoesNotThrowOnCurrentOperatingSystem()
    {
        var service = new WindowsReducedMotionService();

        // Must safely evaluate without throwing on Windows or non-Windows.
        _ = service.IsReducedMotionEnabled;
        service.Refresh();
    }
}
