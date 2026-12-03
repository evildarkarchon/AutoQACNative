using AutoQACNative.App.Services;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Settings;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// View host ViewModel for Settings (Appearance, Paths &amp; Output, Backups, Execution &amp; LOOT,
/// Diagnostics &amp; Logging, and About &amp; Licenses; ready for Slice 16).
/// </summary>
public sealed partial class SettingsViewModel : PageViewModelBase, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly IThemeService? _themeService;
    private bool _suppressPersistence;
    private bool _disposed;

    public SettingsViewModel(ISettingsService settingsService, IThemeService? themeService = null)
        : base(
            NavigationSection.Settings,
            title: "Settings",
            emptyStateTitle: "Settings Ready",
            emptyStateDescription: "Configure Appearance, Target Game paths, Backups, LOOT metadata, and Diagnostics.",
            emptyStateActionLabel: "Reset Window Layout")
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _themeService = themeService;
        HasContent = true;
        LoadFromSettings(_settingsService.Current);

        if (_themeService is not null)
        {
            UpdatePlatformBackdropCapabilities(_themeService.IsHighContrastActive, _themeService.IsMicaSupportedOnPlatform);
            _themeService.ThemeChanged += OnThemeServiceChanged;
        }
    }

    public IReadOnlyList<AppThemeMode> AvailableThemeModes { get; } =
    [
        AppThemeMode.System,
        AppThemeMode.Light,
        AppThemeMode.Dark
    ];

    [ObservableProperty]
    private AppThemeMode _themeMode = AppThemeMode.System;

    [ObservableProperty]
    private bool _followSystemAccentColor = true;

    [ObservableProperty]
    private bool _useMicaBackdrop = true;

    [ObservableProperty]
    private bool _isHighContrastActive;

    [ObservableProperty]
    private bool _isMicaAvailable = true;

    [ObservableProperty]
    private bool _verboseDiagnosticLogging;

    [ObservableProperty]
    private bool _checkForAppUpdatesOnLaunch = true;

    /// <summary>
    /// Mica toggle is interactive only when High Contrast is inactive and the host OS supports Mica.
    /// </summary>
    public bool CanToggleMicaBackdrop => !IsHighContrastActive && IsMicaAvailable;

    public string MicaBackdropStatusNote => IsHighContrastActive
        ? "Disabled while Windows High Contrast is active."
        : (!IsMicaAvailable ? "Mica backdrop is unavailable on this system; using solid surface fallback." : string.Empty);

    public event EventHandler? ResetWindowLayoutRequested;

    public event EventHandler<UiPreferences>? AppearancePreferencesChanged;

    public void LoadFromSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = settings.Normalize();

        _suppressPersistence = true;
        try
        {
            ThemeMode = normalized.Ui.ThemeMode;
            FollowSystemAccentColor = normalized.Ui.FollowSystemAccentColor;
            UseMicaBackdrop = normalized.Ui.UseMicaBackdrop;
            VerboseDiagnosticLogging = normalized.VerboseDiagnosticLogging;
            CheckForAppUpdatesOnLaunch = normalized.CheckForAppUpdatesOnLaunch;
        }
        finally
        {
            _suppressPersistence = false;
        }
    }

    public void UpdatePlatformBackdropCapabilities(bool isHighContrastActive, bool isMicaAvailable)
    {
        IsHighContrastActive = isHighContrastActive;
        IsMicaAvailable = isMicaAvailable;
        OnPropertyChanged(nameof(CanToggleMicaBackdrop));
        OnPropertyChanged(nameof(MicaBackdropStatusNote));
    }

    partial void OnThemeModeChanged(AppThemeMode value)
    {
        if (_suppressPersistence)
        {
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistUiUpdateAsync(ui => ui with { ThemeMode = value }));
    }

    partial void OnFollowSystemAccentColorChanged(bool value)
    {
        if (_suppressPersistence)
        {
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistUiUpdateAsync(ui => ui with { FollowSystemAccentColor = value }));
    }

    partial void OnUseMicaBackdropChanged(bool value)
    {
        if (_suppressPersistence)
        {
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistUiUpdateAsync(ui => ui with { UseMicaBackdrop = value }));
    }

    partial void OnVerboseDiagnosticLoggingChanged(bool value)
    {
        if (_suppressPersistence)
        {
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => _settingsService.UpdateAsync(s => s with { VerboseDiagnosticLogging = value }));
    }

    partial void OnCheckForAppUpdatesOnLaunchChanged(bool value)
    {
        if (_suppressPersistence)
        {
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => _settingsService.UpdateAsync(s => s with { CheckForAppUpdatesOnLaunch = value }));
    }

    [RelayCommand]
    private async Task ResetWindowLayoutAsync()
    {
        var updated = await _settingsService.UpdateAsync(static s => s with
        {
            Ui = s.Ui with
            {
                WindowBounds = null,
                InspectorWidth = UiPreferences.DefaultInspectorWidth,
                InspectorExpanded = true,
                LogDrawerHeight = UiPreferences.DefaultLogDrawerHeight
            }
        });

        AppearancePreferencesChanged?.Invoke(this, updated.Ui);
        ResetWindowLayoutRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task PersistUiUpdateAsync(Func<UiPreferences, UiPreferences> updater)
    {
        var updated = await _settingsService.UpdateAsync(s => s with { Ui = updater(s.Ui) });
        _themeService?.ApplyPreferences(updated.Ui);
        AppearancePreferencesChanged?.Invoke(this, updated.Ui);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeServiceChanged;
        }
    }

    private void OnThemeServiceChanged(object? sender, ThemeStateSnapshot state)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            if (!_disposed)
            {
                UpdatePlatformBackdropCapabilities(state.IsHighContrastActive, state.IsMicaSupportedOnPlatform);
            }
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed)
                {
                    UpdatePlatformBackdropCapabilities(state.IsHighContrastActive, state.IsMicaSupportedOnPlatform);
                }
            });
        }
    }

    protected override void OnEmptyStateAction()
    {
        ViewModelTaskHelpers.FireAndForgetSafe(ResetWindowLayoutAsync);
    }
}
