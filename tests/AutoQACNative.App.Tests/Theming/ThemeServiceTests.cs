using AutoQACNative.App.Services;
using AutoQACNative.Core.Settings;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using FluentAvalonia.Styling;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Theming;

public sealed class ThemeServiceTests
{
    [AvaloniaFact]
    public void Initialize_ConfiguresFluentAvaloniaThemeDefaults_AndAppliesInitialPreferences()
    {
        var probe = new FakeThemePlatformProbe(highContrast: false, micaSupported: true);
        using var service = new ThemeService(probe);
        var faTheme = new FluentAvaloniaTheme { PreferSystemTheme = true };

        var prefs = new UiPreferences
        {
            ThemeMode = AppThemeMode.Dark,
            FollowSystemAccentColor = true,
            UseMicaBackdrop = true
        };

        service.Initialize(Application.Current!, faTheme, prefs);

        faTheme.PreferSystemTheme.ShouldBeFalse();
        faTheme.PreferUserAccentColor.ShouldBeTrue();
        faTheme.CustomAccentColor.ShouldBeNull();
        Application.Current!.RequestedThemeVariant.ShouldBe(ThemeVariant.Dark);
        service.EffectiveThemeVariant.ShouldBe(ThemeVariant.Dark);
        service.IsMicaEffective.ShouldBeTrue();
        service.MicaUnavailableReason.ShouldBeNull();
        service.EffectiveTransparencyLevels.ShouldBe([WindowTransparencyLevel.Mica, WindowTransparencyLevel.None]);

        // Restore Default on shared headless Application
        service.SetThemeMode(AppThemeMode.System);
    }

    [AvaloniaFact]
    public void SetThemeMode_SwitchesLiveAcrossSystemLightAndDark()
    {
        var probe = new FakeThemePlatformProbe(highContrast: false, micaSupported: true);
        using var service = new ThemeService(probe);
        var faTheme = new FluentAvaloniaTheme();
        var snapshots = new List<ThemeStateSnapshot>();
        service.ThemeChanged += (_, state) => snapshots.Add(state);

        service.Initialize(Application.Current!, faTheme, UiPreferences.Default);

        service.SetThemeMode(AppThemeMode.Light);
        Application.Current!.RequestedThemeVariant.ShouldBe(ThemeVariant.Light);
        service.EffectiveThemeVariant.ShouldBe(ThemeVariant.Light);

        service.SetThemeMode(AppThemeMode.Dark);
        Application.Current!.RequestedThemeVariant.ShouldBe(ThemeVariant.Dark);
        service.EffectiveThemeVariant.ShouldBe(ThemeVariant.Dark);

        service.SetThemeMode(AppThemeMode.System);
        Application.Current!.RequestedThemeVariant.ShouldBe(ThemeVariant.Default);
        service.EffectiveThemeVariant.ShouldBe(ThemeVariant.Default);

        snapshots.Count.ShouldBeGreaterThanOrEqualTo(3);
    }

    [AvaloniaFact]
    public void SetFollowSystemAccentColor_TogglesPreferUserAccentColorAndSteelBlueFallback()
    {
        var probe = new FakeThemePlatformProbe(highContrast: false, micaSupported: true);
        using var service = new ThemeService(probe);
        var faTheme = new FluentAvaloniaTheme();

        service.Initialize(Application.Current!, faTheme, UiPreferences.Default);

        faTheme.PreferUserAccentColor.ShouldBeTrue();
        faTheme.CustomAccentColor.ShouldBeNull();

        service.SetFollowSystemAccentColor(false);
        faTheme.PreferUserAccentColor.ShouldBeFalse();
        faTheme.CustomAccentColor.ShouldBe(ThemeService.DefaultFallbackAccentColor);

        service.SetFollowSystemAccentColor(true);
        faTheme.PreferUserAccentColor.ShouldBeTrue();
        faTheme.CustomAccentColor.ShouldBeNull();
    }

    [AvaloniaFact]
    public void HighContrastDetection_OverridesUserThemeAndDisablesMica_AndRestoresWhenDisabled()
    {
        var probe = new FakeThemePlatformProbe(highContrast: false, micaSupported: true);
        using var service = new ThemeService(probe);
        var faTheme = new FluentAvaloniaTheme();
        var window = new Window();

        service.Initialize(Application.Current!, faTheme, new UiPreferences
        {
            ThemeMode = AppThemeMode.Dark,
            FollowSystemAccentColor = true,
            UseMicaBackdrop = true
        });
        service.AttachWindow(window);

        window.TransparencyLevelHint.ShouldBe([WindowTransparencyLevel.Mica, WindowTransparencyLevel.None]);

        // OS enables High Contrast
        probe.SetHighContrast(true);

        service.IsHighContrastActive.ShouldBeTrue();
        service.EffectiveThemeVariant.ShouldBe(FluentAvaloniaTheme.HighContrastTheme);
        Application.Current!.RequestedThemeVariant.ShouldBe(FluentAvaloniaTheme.HighContrastTheme);
        service.IsMicaEffective.ShouldBeFalse();
        service.MicaUnavailableReason.ShouldNotBeNullOrWhiteSpace();
        service.EffectiveTransparencyLevels.ShouldBe([WindowTransparencyLevel.None]);
        window.TransparencyLevelHint.ShouldBe([WindowTransparencyLevel.None]);

        // Changing ThemeMode while High Contrast is active preserves preference without clobbering HC
        service.SetThemeMode(AppThemeMode.Light);
        service.ThemeMode.ShouldBe(AppThemeMode.Light);
        service.EffectiveThemeVariant.ShouldBe(FluentAvaloniaTheme.HighContrastTheme);
        Application.Current!.RequestedThemeVariant.ShouldBe(FluentAvaloniaTheme.HighContrastTheme);

        // OS disables High Contrast -> restores user's Light mode + Mica preference
        probe.SetHighContrast(false);

        service.IsHighContrastActive.ShouldBeFalse();
        service.EffectiveThemeVariant.ShouldBe(ThemeVariant.Light);
        Application.Current!.RequestedThemeVariant.ShouldBe(ThemeVariant.Light);
        service.IsMicaEffective.ShouldBeTrue();
        service.MicaUnavailableReason.ShouldBeNull();
        window.TransparencyLevelHint.ShouldBe([WindowTransparencyLevel.Mica, WindowTransparencyLevel.None]);

        service.SetThemeMode(AppThemeMode.System);
    }

    [AvaloniaFact]
    public void UseMicaBackdrop_TogglesWindowTransparencyLevelHint_AndRespectsPlatformSupport()
    {
        var unsupportedProbe = new FakeThemePlatformProbe(highContrast: false, micaSupported: false);
        using var unsupportedService = new ThemeService(unsupportedProbe);
        var window = new Window();

        unsupportedService.AttachWindow(window);
        unsupportedService.IsMicaSupportedOnPlatform.ShouldBeFalse();
        unsupportedService.IsMicaEffective.ShouldBeFalse();
        unsupportedService.MicaUnavailableReason.ShouldNotBeNullOrWhiteSpace();
        window.TransparencyLevelHint.ShouldBe([WindowTransparencyLevel.None]);

        var supportedProbe = new FakeThemePlatformProbe(highContrast: false, micaSupported: true);
        using var supportedService = new ThemeService(supportedProbe);
        var win11Window = new Window();
        supportedService.AttachWindow(win11Window);

        win11Window.TransparencyLevelHint.ShouldBe([WindowTransparencyLevel.Mica, WindowTransparencyLevel.None]);
        supportedService.IsMicaEffective.ShouldBeTrue();

        supportedService.SetUseMicaBackdrop(false);
        supportedService.IsMicaEffective.ShouldBeFalse();
        win11Window.TransparencyLevelHint.ShouldBe([WindowTransparencyLevel.None]);

        supportedService.SetUseMicaBackdrop(true);
        supportedService.IsMicaEffective.ShouldBeTrue();
        win11Window.TransparencyLevelHint.ShouldBe([WindowTransparencyLevel.Mica, WindowTransparencyLevel.None]);
    }

    [AvaloniaFact]
    public void ApplyPreferences_NormalizesInvalidEnumAndUpdatesAllAppearanceSettingsAtOnce()
    {
        var probe = new FakeThemePlatformProbe(highContrast: false, micaSupported: true);
        using var service = new ThemeService(probe);
        var faTheme = new FluentAvaloniaTheme();

        service.Initialize(Application.Current!, faTheme, UiPreferences.Default);
        service.ApplyPreferences(new UiPreferences
        {
            ThemeMode = (AppThemeMode)999,
            FollowSystemAccentColor = false,
            UseMicaBackdrop = false
        });

        service.ThemeMode.ShouldBe(AppThemeMode.System);
        service.EffectiveThemeVariant.ShouldBe(ThemeVariant.Default);
        service.FollowSystemAccentColor.ShouldBeFalse();
        faTheme.PreferUserAccentColor.ShouldBeFalse();
        faTheme.CustomAccentColor.ShouldBe(ThemeService.DefaultFallbackAccentColor);
        service.UseMicaBackdrop.ShouldBeFalse();
        service.IsMicaEffective.ShouldBeFalse();
    }

    [Fact]
    public void PlatformThemeProbe_DetectsHighContrastFromPlatformSettingsColorValues()
    {
        var platformSettings = Substitute.For<IPlatformSettings>();
        platformSettings.GetColorValues().Returns(new PlatformColorValues
        {
            ThemeVariant = PlatformThemeVariant.Dark,
            ContrastPreference = ColorContrastPreference.High,
            AccentColor1 = Colors.Yellow
        });

        var probe = new PlatformThemeProbe(() => platformSettings);
        probe.IsHighContrastActive().ShouldBeTrue();
    }

    [AvaloniaFact]
    public void AttachWindow_HandlesClosedWindowWithoutThrowingOnSubsequentThemeChanges()
    {
        var probe = new FakeThemePlatformProbe(highContrast: false, micaSupported: true);
        using var service = new ThemeService(probe);
        var window = new Window();
        service.AttachWindow(window);
        window.Show();
        window.Close();

        Should.NotThrow(() =>
        {
            service.SetUseMicaBackdrop(false);
            probe.SetHighContrast(true);
            probe.SetHighContrast(false);
        });
    }

    private sealed class FakeThemePlatformProbe : IThemePlatformProbe
    {
        private bool _highContrast;
        private bool _micaSupported;

        public FakeThemePlatformProbe(bool highContrast, bool micaSupported)
        {
            _highContrast = highContrast;
            _micaSupported = micaSupported;
        }

        public event EventHandler? PlatformThemeChanged;

        public bool IsHighContrastActive() => _highContrast;

        public bool IsMicaSupported() => _micaSupported;

        public void SetHighContrast(bool active)
        {
            _highContrast = active;
            PlatformThemeChanged?.Invoke(this, EventArgs.Empty);
        }

        public void SetMicaSupported(bool supported)
        {
            _micaSupported = supported;
            PlatformThemeChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
