using AutoQACNative.Core.Settings;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using FluentAvalonia.Styling;

namespace AutoQACNative.App.Services;

/// <summary>
/// Platform probe isolating OS High Contrast and Windows 11 Mica availability checks.
/// </summary>
public interface IThemePlatformProbe
{
    event EventHandler? PlatformThemeChanged;

    bool IsHighContrastActive();

    bool IsMicaSupported();
}

/// <summary>
/// Immutable snapshot of active application theme, accent, High Contrast, and Mica backdrop state.
/// </summary>
public sealed record ThemeStateSnapshot(
    AppThemeMode ThemeMode,
    bool FollowSystemAccentColor,
    bool UseMicaBackdrop,
    bool IsHighContrastActive,
    bool IsMicaSupportedOnPlatform,
    bool IsMicaEffective,
    string? MicaUnavailableReason,
    ThemeVariant EffectiveThemeVariant,
    IReadOnlyList<WindowTransparencyLevel> EffectiveTransparencyLevels);

/// <summary>
/// Manages FluentAvalonia theming, live System/Light/Dark switching, Windows accent color
/// integration, automatic Windows High Contrast override, and Mica/solid window backdrops.
/// </summary>
public interface IThemeService : IDisposable
{
    AppThemeMode ThemeMode { get; }
    bool FollowSystemAccentColor { get; }
    bool UseMicaBackdrop { get; }
    bool IsHighContrastActive { get; }
    bool IsMicaSupportedOnPlatform { get; }
    bool IsMicaEffective { get; }
    string? MicaUnavailableReason { get; }
    ThemeVariant EffectiveThemeVariant { get; }
    IReadOnlyList<WindowTransparencyLevel> EffectiveTransparencyLevels { get; }
    ThemeStateSnapshot CurrentState { get; }

    event EventHandler<ThemeStateSnapshot>? ThemeChanged;

    /// <summary>
    /// Binds the theme service to the Avalonia <see cref="Application"/> (auto-discovering
    /// <see cref="FluentAvaloniaTheme"/> in <see cref="Application.Styles"/>) and applies
    /// initial preferences.
    /// </summary>
    void Initialize(Application application, UiPreferences? initialPreferences = null);

    /// <summary>
    /// Binds the theme service to an explicit <see cref="Application"/> and
    /// <see cref="FluentAvaloniaTheme"/> instance and applies initial preferences.
    /// </summary>
    void Initialize(
        Application application,
        FluentAvaloniaTheme? fluentAvaloniaTheme,
        UiPreferences? initialPreferences = null);

    void ApplyPreferences(UiPreferences preferences);
    void SetThemeMode(AppThemeMode mode);
    void SetFollowSystemAccentColor(bool followSystemAccentColor);
    void SetUseMicaBackdrop(bool useMicaBackdrop);
    void RefreshSystemThemeState();

    /// <summary>
    /// Attaches a top-level window so its <see cref="TopLevel.TransparencyLevelHint"/> and
    /// solid fallback background stay synchronized with live theme, High Contrast, and Mica changes.
    /// </summary>
    void AttachWindow(Window window);

    /// <summary>
    /// Applies the current Mica/solid backdrop configuration to the specified window once.
    /// </summary>
    void ApplyWindowBackdrop(Window window);
}
