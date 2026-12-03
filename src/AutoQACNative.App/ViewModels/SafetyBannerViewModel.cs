using System.Collections.ObjectModel;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AutoQACNative.App.ViewModels;

/// <summary>
/// Strictly enumerated actionable safety and blocking conditions permitted in the top safety banner bar.
/// Routine LOOT freshness/network/userlist errors and app update notices are NEVER permitted here.
/// </summary>
public enum SafetyBannerKind
{
    CorruptSkipList = 0,
    InPlaceBackupsDisabled = 1,
    QuarantinedSettings = 2,
    MissingMasters = 3,
    LowDiskSpace = 4,
    UnsafeInstallInsideData = 5
}

/// <summary>
/// Severity determining visual treatment and Windows UIA LiveSetting politeness.
/// </summary>
public enum SafetyBannerSeverity
{
    Warning = 0,
    Critical = 1
}

/// <summary>
/// Represents a single actionable safety banner item displayed in the top banner bar.
/// </summary>
public sealed class SafetyBannerItem
{
    public required SafetyBannerKind Kind { get; init; }
    public required SafetyBannerSeverity Severity { get; init; }
    public required string Title { get; init; }
    public required string Message { get; init; }
    public bool IsDismissible { get; init; }
    public string? PrimaryActionLabel { get; init; }
    public IRelayCommand? PrimaryActionCommand { get; init; }
    public string? SecondaryActionLabel { get; init; }
    public IRelayCommand? SecondaryActionCommand { get; init; }
    public IRelayCommand? DismissCommand { get; init; }

    public bool IsCritical => Severity == SafetyBannerSeverity.Critical;
    public bool IsAssertive => Severity == SafetyBannerSeverity.Critical;
    public bool HasPrimaryAction => !string.IsNullOrWhiteSpace(PrimaryActionLabel) && PrimaryActionCommand is not null;
    public bool HasSecondaryAction => !string.IsNullOrWhiteSpace(SecondaryActionLabel) && SecondaryActionCommand is not null;
}

/// <summary>
/// Top safety banner bar ViewModel strictly reserved for actionable safety/blocking conditions:
/// in-place Backups disabled, fail-closed corrupt skiplist.json (with Repair/Reset),
/// quarantined settings.json, missing Masters, low disk space, and unsafe install inside Data/.
/// </summary>
public sealed partial class SafetyBannerViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;
    private readonly ISkipListService _skipListService;
    private readonly IDiskSpaceProbe _diskSpaceProbe;
    private readonly IPlatformShellService _platformShellService;

    private bool _isInPlaceBackupsDisabled;
    private bool _isAlternateOutputEnabled;
    private SkipListLoadError? _corruptSkipListError;
    private SettingsLoadWarning? _quarantinedSettingsWarning;
    private IReadOnlyList<string> _missingMasterPlugins = Array.Empty<string>();
    private string? _lowDiskSpaceMessage;
    private string? _unsafeInstallWarningMessage;

    private bool _quarantinedSettingsDismissed;
    private bool _lowDiskSpaceDismissed;
    private bool _unsafeInstallDismissed;

    public SafetyBannerViewModel(
        ISettingsService settingsService,
        ISkipListService skipListService,
        IDiskSpaceProbe diskSpaceProbe,
        IPlatformShellService platformShellService)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _skipListService = skipListService ?? throw new ArgumentNullException(nameof(skipListService));
        _diskSpaceProbe = diskSpaceProbe ?? throw new ArgumentNullException(nameof(diskSpaceProbe));
        _platformShellService = platformShellService ?? throw new ArgumentNullException(nameof(platformShellService));

        Banners = new ObservableCollection<SafetyBannerItem>();
    }

    public ObservableCollection<SafetyBannerItem> Banners { get; }

    [ObservableProperty]
    private bool _isRunActive;

    public bool HasBanners => Banners.Count > 0;

    public bool HasCriticalBanner => Banners.Any(static b => b.IsCritical);

    /// <summary>
    /// True when a fail-closed safety condition blocks starting Dry Run or Live Clean.
    /// </summary>
    public bool IsExecutionBlocked => _corruptSkipListError is not null;

    public string? ExecutionBlockedReason => _corruptSkipListError is { } error
        ? $"Skip List configuration '{error.FilePath}' is corrupt or invalid ({error.Reason}). Repair or reset skiplist.json to continue."
        : null;

    /// <summary>
    /// Combined assertive UIA announcement string for fatal/critical safety banners.
    /// </summary>
    public string AssertiveAnnouncementText => string.Join(
        " ",
        Banners.Where(static b => b.IsAssertive).Select(static b => $"{b.Title}: {b.Message}"));

    public event EventHandler? BannersChanged;

    public event EventHandler? SkipListRecovered;

    public void UpdateRunState(bool isRunActive)
    {
        if (IsRunActive == isRunActive)
        {
            return;
        }

        IsRunActive = isRunActive;
        EnableBackupsCommand.NotifyCanExecuteChanged();
        ResetCorruptSkipListCommand.NotifyCanExecuteChanged();
        ReloadSkipListCommand.NotifyCanExecuteChanged();
    }

    public void EvaluateSettingsAndSkipList(AppSettings settings, TargetGameSettings activeGameSettings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(activeGameSettings);

        _isAlternateOutputEnabled = activeGameSettings.AlternateOutputEnabled;
        _isInPlaceBackupsDisabled = !_isAlternateOutputEnabled && !settings.BackupEnabled;
        _corruptSkipListError = _skipListService.IsCorrupt ? _skipListService.LoadError : null;
        _quarantinedSettingsWarning = _settingsService.LastLoadWarning;

        RebuildBanners();
    }

    public void EvaluateEnvironmentSafety(ResolvedGameEnvironment? environment)
    {
        if (environment is { IsUnsafeInstallLocation: true })
        {
            var warning = string.IsNullOrWhiteSpace(environment.UnsafeInstallLocationWarning)
                ? "AutoQACNative appears to be installed inside the active Target Game's Data/ directory. Move AutoQACNative to an independent tools folder (for example, C:\\Tools\\AutoQACNative\\)."
                : environment.UnsafeInstallLocationWarning;

            if (!string.Equals(_unsafeInstallWarningMessage, warning, StringComparison.Ordinal))
            {
                _unsafeInstallDismissed = false;
            }

            _unsafeInstallWarningMessage = warning;
        }
        else
        {
            _unsafeInstallWarningMessage = null;
            _unsafeInstallDismissed = false;
        }

        RebuildBanners();
    }

    public void UpdateMissingMasters(IReadOnlyList<string>? missingMasterPlugins)
    {
        _missingMasterPlugins = missingMasterPlugins is { Count: > 0 }
            ? missingMasterPlugins.Where(static p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            : Array.Empty<string>();

        RebuildBanners();
    }

    public void EvaluateLowDiskSpace(string? targetVolumePath, long requiredBytes)
    {
        if (string.IsNullOrWhiteSpace(targetVolumePath) || requiredBytes <= 0)
        {
            ClearLowDiskSpace();
            return;
        }

        var availableBytes = _diskSpaceProbe.TryGetAvailableFreeSpaceBytes(targetVolumePath);
        if (availableBytes is null || availableBytes.Value >= requiredBytes)
        {
            ClearLowDiskSpace();
            return;
        }

        var volumeLabel = _diskSpaceProbe.GetVolumeKey(targetVolumePath) ?? targetVolumePath;
        var availableMiB = availableBytes.Value / (1024d * 1024d);
        var requiredMiB = requiredBytes / (1024d * 1024d);

        SetLowDiskSpaceWarning(
            $"Low disk space on {volumeLabel}: {availableMiB:0.#} MiB free, estimated worst-case queued Backup/write requirement is {requiredMiB:0.#} MiB.");
    }

    public void SetLowDiskSpaceWarning(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            ClearLowDiskSpace();
            return;
        }

        if (!string.Equals(_lowDiskSpaceMessage, message, StringComparison.Ordinal))
        {
            _lowDiskSpaceDismissed = false;
        }

        _lowDiskSpaceMessage = message.Trim();
        RebuildBanners();
    }

    public void ClearLowDiskSpace()
    {
        _lowDiskSpaceMessage = null;
        _lowDiskSpaceDismissed = false;
        RebuildBanners();
    }

    public void DismissBanner(SafetyBannerKind kind)
    {
        switch (kind)
        {
            case SafetyBannerKind.QuarantinedSettings:
                _quarantinedSettingsDismissed = true;
                break;
            case SafetyBannerKind.LowDiskSpace:
                _lowDiskSpaceDismissed = true;
                break;
            case SafetyBannerKind.UnsafeInstallInsideData:
                _unsafeInstallDismissed = true;
                break;
            default:
                // Non-dismissible safety/blocking conditions ignore dismiss calls.
                return;
        }

        RebuildBanners();
    }

    [RelayCommand(CanExecute = nameof(CanModifyConfiguration))]
    private async Task EnableBackupsAsync()
    {
        var updated = await _settingsService.UpdateAsync(static s => s with { BackupEnabled = true }).ConfigureAwait(false);
        _isInPlaceBackupsDisabled = !_isAlternateOutputEnabled && !updated.BackupEnabled;
        RebuildBanners();
    }

    [RelayCommand]
    private void RepairCorruptSkipList()
    {
        var path = _corruptSkipListError?.FilePath;
        if (!string.IsNullOrWhiteSpace(path))
        {
            _platformShellService.OpenFile(path);
        }
    }

    [RelayCommand(CanExecute = nameof(CanModifyConfiguration))]
    private async Task ReloadSkipListAsync()
    {
        var loadResult = await _skipListService.LoadAsync().ConfigureAwait(false);
        _corruptSkipListError = loadResult.IsValid ? null : loadResult.Error;
        RebuildBanners();

        if (loadResult.IsValid)
        {
            SkipListRecovered?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand(CanExecute = nameof(CanModifyConfiguration))]
    private async Task ResetCorruptSkipListAsync()
    {
        await _skipListService.ResetCorruptFileAsync(quarantineCorruptCopy: true).ConfigureAwait(false);
        _corruptSkipListError = _skipListService.IsCorrupt ? _skipListService.LoadError : null;
        RebuildBanners();

        if (_corruptSkipListError is null)
        {
            SkipListRecovered?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private void RevealQuarantinedSettings()
    {
        var path = _quarantinedSettingsWarning?.QuarantinedPath;
        if (!string.IsNullOrWhiteSpace(path))
        {
            _platformShellService.RevealFileInExplorer(path);
        }
    }

    private bool CanModifyConfiguration() => !IsRunActive;

    private void RebuildBanners()
    {
        var items = new List<SafetyBannerItem>(6);

        if (_corruptSkipListError is { } skipError)
        {
            items.Add(new SafetyBannerItem
            {
                Kind = SafetyBannerKind.CorruptSkipList,
                Severity = SafetyBannerSeverity.Critical,
                Title = "Corrupt Skip List (Cleaning Blocked)",
                Message = $"skiplist.json failed validation ({skipError.Reason}). Dry Run and Live Clean are blocked until you repair or reset '{skipError.FilePath}'.",
                IsDismissible = false,
                PrimaryActionLabel = "Repair skiplist.json",
                PrimaryActionCommand = RepairCorruptSkipListCommand,
                SecondaryActionLabel = "Reset skiplist.json",
                SecondaryActionCommand = ResetCorruptSkipListCommand
            });
        }

        if (_isInPlaceBackupsDisabled)
        {
            items.Add(new SafetyBannerItem
            {
                Kind = SafetyBannerKind.InPlaceBackupsDisabled,
                Severity = SafetyBannerSeverity.Critical,
                Title = "In-Place Backups Disabled",
                Message = "In-place Backups are disabled. Cleaned Plugins will overwrite Data/ with no automatic restore point.",
                IsDismissible = false,
                PrimaryActionLabel = "Enable Backups",
                PrimaryActionCommand = EnableBackupsCommand
            });
        }

        if (_quarantinedSettingsWarning is { } settingsWarning && !_quarantinedSettingsDismissed)
        {
            items.Add(new SafetyBannerItem
            {
                Kind = SafetyBannerKind.QuarantinedSettings,
                Severity = SafetyBannerSeverity.Warning,
                Title = "Settings Reset After Corruption",
                Message = $"settings.json could not be loaded ({settingsWarning.Reason}). The original file was quarantined at '{settingsWarning.QuarantinedPath}'.",
                IsDismissible = true,
                PrimaryActionLabel = "Reveal Quarantined File",
                PrimaryActionCommand = RevealQuarantinedSettingsCommand,
                DismissCommand = new RelayCommand(() => DismissBanner(SafetyBannerKind.QuarantinedSettings))
            });
        }

        if (_missingMasterPlugins.Count > 0)
        {
            var listedPlugins = string.Join(", ", _missingMasterPlugins);
            var noun = _missingMasterPlugins.Count == 1 ? "Plugin is" : "Plugins are";
            items.Add(new SafetyBannerItem
            {
                Kind = SafetyBannerKind.MissingMasters,
                Severity = SafetyBannerSeverity.Warning,
                Title = "Missing Masters Detected",
                Message = $"{_missingMasterPlugins.Count} queued {noun} missing required Masters ({listedPlugins}) — affected Plugins will fail and dependent Plugins will be skipped.",
                IsDismissible = false
            });
        }

        if (!string.IsNullOrWhiteSpace(_lowDiskSpaceMessage) && !_lowDiskSpaceDismissed)
        {
            items.Add(new SafetyBannerItem
            {
                Kind = SafetyBannerKind.LowDiskSpace,
                Severity = SafetyBannerSeverity.Warning,
                Title = "Low Disk Space Advisory",
                Message = _lowDiskSpaceMessage,
                IsDismissible = true,
                DismissCommand = new RelayCommand(() => DismissBanner(SafetyBannerKind.LowDiskSpace))
            });
        }

        if (!string.IsNullOrWhiteSpace(_unsafeInstallWarningMessage) && !_unsafeInstallDismissed)
        {
            items.Add(new SafetyBannerItem
            {
                Kind = SafetyBannerKind.UnsafeInstallInsideData,
                Severity = SafetyBannerSeverity.Warning,
                Title = "Unsafe Install Location (Inside Data/)",
                Message = _unsafeInstallWarningMessage,
                IsDismissible = true,
                DismissCommand = new RelayCommand(() => DismissBanner(SafetyBannerKind.UnsafeInstallInsideData))
            });
        }

        Banners.Clear();
        foreach (var item in items)
        {
            Banners.Add(item);
        }

        OnPropertyChanged(nameof(HasBanners));
        OnPropertyChanged(nameof(HasCriticalBanner));
        OnPropertyChanged(nameof(IsExecutionBlocked));
        OnPropertyChanged(nameof(ExecutionBlockedReason));
        OnPropertyChanged(nameof(AssertiveAnnouncementText));
        BannersChanged?.Invoke(this, EventArgs.Empty);
    }
}
