using System.Runtime.InteropServices;
using AutoQACNative.Core.Settings;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using FluentAvalonia.Styling;

namespace AutoQACNative.App.Services;

/// <summary>
/// Default platform probe using Avalonia <see cref="IPlatformSettings"/> with Windows Win32
/// fallback probes for High Contrast and Windows 11 Mica capability.
/// </summary>
public sealed class PlatformThemeProbe : IThemePlatformProbe
{
    private const uint SpiGetHighContrast = 0x0042;
    private const uint HcfHighContrastOn = 0x00000001;
    private const int SmRemoteSession = 0x1000;

    private readonly Func<IPlatformSettings?> _platformSettingsAccessor;

    public PlatformThemeProbe(Func<IPlatformSettings?>? platformSettingsAccessor = null)
    {
        _platformSettingsAccessor = platformSettingsAccessor ?? (() => Application.Current?.PlatformSettings);
    }

    public event EventHandler? PlatformThemeChanged;

    public bool IsHighContrastActive()
    {
        var platformSettings = _platformSettingsAccessor();
        if (platformSettings is not null)
        {
            var colorValues = platformSettings.GetColorValues();
            if (colorValues.ContrastPreference == ColorContrastPreference.High)
            {
                return true;
            }
        }

        if (OperatingSystem.IsWindows())
        {
            return IsWindowsHighContrastEnabled();
        }

        return false;
    }

    public bool IsMicaSupported()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            return false;
        }

        // RDP sessions disable Mica composition cleanly back to solid surfaces.
        if (GetSystemMetrics(SmRemoteSession) != 0)
        {
            return false;
        }

        return true;
    }

    internal void NotifyPlatformThemeChanged()
        => PlatformThemeChanged?.Invoke(this, EventArgs.Empty);

    private static bool IsWindowsHighContrastEnabled()
    {
        var info = new HighContrastInfo
        {
            Size = (uint)Marshal.SizeOf<HighContrastInfo>()
        };

        return SystemParametersInfoW(SpiGetHighContrast, info.Size, ref info, 0)
            && (info.Flags & HcfHighContrastOn) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrastInfo
    {
        public uint Size;
        public uint Flags;
        public nint DefaultScheme;
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(
        uint uiAction,
        uint uiParam,
        ref HighContrastInfo pvParam,
        uint fWinIni);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int nIndex);
}

/// <summary>
/// Coordinates <see cref="FluentAvaloniaTheme"/> configuration, live System/Light/Dark switching,
/// Windows accent integration, automatic High Contrast override, and Mica/solid window backdrops.
/// </summary>
public sealed class ThemeService : IThemeService
{
    public const string HighContrastMicaDisabledReason =
        "Mica backdrop is disabled while Windows High Contrast is active.";

    public const string PlatformMicaUnavailableReason =
        "Mica backdrop is unavailable on this platform or display session; using solid surface fallback.";

    /// <summary>
    /// Neutral steel-blue accent used when "Follow Windows accent color" is turned off
    /// or on platforms without a system accent color.
    /// </summary>
    public static readonly Color DefaultFallbackAccentColor = Color.FromRgb(0x2B, 0x6C, 0xB0);

    private static readonly IReadOnlyList<WindowTransparencyLevel> MicaWithSolidFallback =
    [
        WindowTransparencyLevel.Mica,
        WindowTransparencyLevel.None
    ];

    private static readonly IReadOnlyList<WindowTransparencyLevel> SolidOnlyBackdrop =
    [
        WindowTransparencyLevel.None
    ];

    private readonly IThemePlatformProbe _platformProbe;
    private readonly List<WeakReference<Window>> _attachedWindows = [];

    private Application? _application;
    private FluentAvaloniaTheme? _fluentAvaloniaTheme;
    private IPlatformSettings? _subscribedPlatformSettings;
    private bool _disposed;

    public ThemeService(IThemePlatformProbe? platformProbe = null)
    {
        _platformProbe = platformProbe ?? new PlatformThemeProbe();
        _platformProbe.PlatformThemeChanged += OnPlatformThemeChanged;

        ThemeMode = UiPreferences.Default.ThemeMode;
        FollowSystemAccentColor = UiPreferences.Default.FollowSystemAccentColor;
        UseMicaBackdrop = UiPreferences.Default.UseMicaBackdrop;
        IsHighContrastActive = _platformProbe.IsHighContrastActive();
        IsMicaSupportedOnPlatform = _platformProbe.IsMicaSupported();
    }

    public AppThemeMode ThemeMode { get; private set; }
    public bool FollowSystemAccentColor { get; private set; }
    public bool UseMicaBackdrop { get; private set; }
    public bool IsHighContrastActive { get; private set; }
    public bool IsMicaSupportedOnPlatform { get; private set; }

    public bool IsMicaEffective
        => UseMicaBackdrop && !IsHighContrastActive && IsMicaSupportedOnPlatform;

    public string? MicaUnavailableReason =>
        IsHighContrastActive
            ? HighContrastMicaDisabledReason
            : (!IsMicaSupportedOnPlatform ? PlatformMicaUnavailableReason : null);

    public ThemeVariant EffectiveThemeVariant
        => IsHighContrastActive
            ? FluentAvaloniaTheme.HighContrastTheme
            : MapThemeMode(ThemeMode);

    public IReadOnlyList<WindowTransparencyLevel> EffectiveTransparencyLevels
        => IsMicaEffective ? MicaWithSolidFallback : SolidOnlyBackdrop;

    public ThemeStateSnapshot CurrentState => new(
        ThemeMode,
        FollowSystemAccentColor,
        UseMicaBackdrop,
        IsHighContrastActive,
        IsMicaSupportedOnPlatform,
        IsMicaEffective,
        MicaUnavailableReason,
        EffectiveThemeVariant,
        EffectiveTransparencyLevels);

    public event EventHandler<ThemeStateSnapshot>? ThemeChanged;

    public void Initialize(Application application, UiPreferences? initialPreferences = null)
    {
        ArgumentNullException.ThrowIfNull(application);

        var discoveredTheme = FindFluentAvaloniaTheme(application);
        Initialize(application, discoveredTheme, initialPreferences);
    }

    public void Initialize(
        Application application,
        FluentAvaloniaTheme? fluentAvaloniaTheme,
        UiPreferences? initialPreferences = null)
    {
        ArgumentNullException.ThrowIfNull(application);
        ObjectDisposedException.ThrowIf(_disposed, this);

        DetachPlatformSettings();

        _application = application;
        _fluentAvaloniaTheme = fluentAvaloniaTheme ?? FindFluentAvaloniaTheme(application);

        if (_application.PlatformSettings is { } platformSettings)
        {
            _subscribedPlatformSettings = platformSettings;
            _subscribedPlatformSettings.ColorValuesChanged += OnPlatformColorValuesChanged;
        }

        var normalized = (initialPreferences ?? UiPreferences.Default).Normalize();
        ThemeMode = normalized.ThemeMode;
        FollowSystemAccentColor = normalized.FollowSystemAccentColor;
        UseMicaBackdrop = normalized.UseMicaBackdrop;
        IsHighContrastActive = _platformProbe.IsHighContrastActive();
        IsMicaSupportedOnPlatform = _platformProbe.IsMicaSupported();

        ApplyCurrentState(raiseEvent: true);
    }

    public void ApplyPreferences(UiPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var normalized = preferences.Normalize();
        ThemeMode = normalized.ThemeMode;
        FollowSystemAccentColor = normalized.FollowSystemAccentColor;
        UseMicaBackdrop = normalized.UseMicaBackdrop;

        ApplyCurrentState(raiseEvent: true);
    }

    public void SetThemeMode(AppThemeMode mode)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        ThemeMode = Enum.IsDefined(mode) ? mode : AppThemeMode.System;
        ApplyCurrentState(raiseEvent: true);
    }

    public void SetFollowSystemAccentColor(bool followSystemAccentColor)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        FollowSystemAccentColor = followSystemAccentColor;
        ApplyCurrentState(raiseEvent: true);
    }

    public void SetUseMicaBackdrop(bool useMicaBackdrop)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        UseMicaBackdrop = useMicaBackdrop;
        ApplyCurrentState(raiseEvent: true);
    }

    public void RefreshSystemThemeState()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        IsHighContrastActive = _platformProbe.IsHighContrastActive();
        IsMicaSupportedOnPlatform = _platformProbe.IsMicaSupported();
        ApplyCurrentState(raiseEvent: true);
    }

    public void AttachWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        ObjectDisposedException.ThrowIf(_disposed, this);

        PruneDeadWindows();

        var alreadyTracked = false;
        foreach (var weakRef in _attachedWindows)
        {
            if (weakRef.TryGetTarget(out var existing) && ReferenceEquals(existing, window))
            {
                alreadyTracked = true;
                break;
            }
        }

        if (!alreadyTracked)
        {
            _attachedWindows.Add(new WeakReference<Window>(window));
            window.Closed += OnAttachedWindowClosed;
            window.ActualThemeVariantChanged += OnAttachedWindowActualThemeVariantChanged;
        }

        ApplyWindowBackdrop(window);
    }

    public void ApplyWindowBackdrop(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        window.TransparencyLevelHint = EffectiveTransparencyLevels;

        var lookupVariant = EffectiveThemeVariant == ThemeVariant.Default
            ? window.ActualThemeVariant
            : EffectiveThemeVariant;

        if (window.TryFindResource("SolidBackgroundFillColorBaseBrush", lookupVariant, out var fallbackObj)
            && fallbackObj is IBrush solidFallbackBrush)
        {
            window.TransparencyBackgroundFallback = solidFallbackBrush;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _platformProbe.PlatformThemeChanged -= OnPlatformThemeChanged;
        DetachPlatformSettings();

        foreach (var weakRef in _attachedWindows)
        {
            if (weakRef.TryGetTarget(out var window))
            {
                window.Closed -= OnAttachedWindowClosed;
                window.ActualThemeVariantChanged -= OnAttachedWindowActualThemeVariantChanged;
            }
        }

        _attachedWindows.Clear();
    }

    private void ApplyCurrentState(bool raiseEvent)
    {
        ConfigureFluentAvaloniaTheme();

        if (_application is not null)
        {
            _application.RequestedThemeVariant = EffectiveThemeVariant;
        }

        UpdateAttachedWindows();

        if (raiseEvent)
        {
            ThemeChanged?.Invoke(this, CurrentState);
        }
    }

    private void ConfigureFluentAvaloniaTheme()
    {
        if (_fluentAvaloniaTheme is null)
        {
            return;
        }

        // Never let FluentAvalonia clobber explicit user theme overrides.
        _fluentAvaloniaTheme.PreferSystemTheme = false;
        _fluentAvaloniaTheme.UseSystemFontOnWindows = true;

        if (FollowSystemAccentColor)
        {
            // CustomAccentColor overrides PreferUserAccentColor, so clear it first to restore system accent.
            _fluentAvaloniaTheme.CustomAccentColor = null;
            _fluentAvaloniaTheme.PreferUserAccentColor = true;
        }
        else
        {
            _fluentAvaloniaTheme.PreferUserAccentColor = false;
            _fluentAvaloniaTheme.CustomAccentColor = DefaultFallbackAccentColor;
        }
    }

    private void UpdateAttachedWindows()
    {
        PruneDeadWindows();

        foreach (var weakRef in _attachedWindows)
        {
            if (weakRef.TryGetTarget(out var window))
            {
                ApplyWindowBackdrop(window);
            }
        }
    }

    private void PruneDeadWindows()
    {
        for (var i = _attachedWindows.Count - 1; i >= 0; i--)
        {
            if (!_attachedWindows[i].TryGetTarget(out _))
            {
                _attachedWindows.RemoveAt(i);
            }
        }
    }

    private void OnAttachedWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not Window closedWindow)
        {
            return;
        }

        closedWindow.Closed -= OnAttachedWindowClosed;
        closedWindow.ActualThemeVariantChanged -= OnAttachedWindowActualThemeVariantChanged;
        for (var i = _attachedWindows.Count - 1; i >= 0; i--)
        {
            if (!_attachedWindows[i].TryGetTarget(out var target) || ReferenceEquals(target, closedWindow))
            {
                _attachedWindows.RemoveAt(i);
            }
        }
    }

    private void OnAttachedWindowActualThemeVariantChanged(object? sender, EventArgs e)
    {
        if (_disposed || sender is not Window window)
        {
            return;
        }

        ApplyWindowBackdrop(window);
    }

    private void OnPlatformColorValuesChanged(object? sender, PlatformColorValues e)
    {
        if (_disposed)
        {
            return;
        }

        RefreshSystemThemeState();
    }

    private void OnPlatformThemeChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        RefreshSystemThemeState();
    }

    private void DetachPlatformSettings()
    {
        if (_subscribedPlatformSettings is not null)
        {
            _subscribedPlatformSettings.ColorValuesChanged -= OnPlatformColorValuesChanged;
            _subscribedPlatformSettings = null;
        }
    }

    private static FluentAvaloniaTheme? FindFluentAvaloniaTheme(Application application)
    {
        foreach (var style in application.Styles)
        {
            if (style is FluentAvaloniaTheme faTheme)
            {
                return faTheme;
            }
        }

        return null;
    }

    private static ThemeVariant MapThemeMode(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Light => ThemeVariant.Light,
        AppThemeMode.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default
    };
}
