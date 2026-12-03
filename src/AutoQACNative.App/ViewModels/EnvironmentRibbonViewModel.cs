using System.Collections.ObjectModel;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AutoQACNative.App.ViewModels;

/// <summary>
/// Represents an entry in the store-edition / install dropdown in the Environment &amp; Action Ribbon.
/// </summary>
public sealed record InstallSourceOption(
    StoreEdition Edition,
    string DisplayLabel,
    string? DataDirectory,
    string? PluginsTxtPath,
    DetectedGameInstallation? DetectedInstallation = null)
{
    public bool IsManualOverride => Edition == StoreEdition.Manual;
}

/// <summary>
/// Persistent top Environment &amp; Action Ribbon ViewModel:
/// Target Game selector, store-edition/install dropdown, passive environment badge
/// (MO2 USVFS / Vortex Deployed / Manual Override / Native with setup help tooltip),
/// clickable Output/Backup status pill + quick popover, and Dry Run (N) / Clean (N) / Cancel Run commands.
/// </summary>
public sealed partial class EnvironmentRibbonViewModel : ObservableObject
{
    private readonly IGameRegistry _gameRegistry;
    private readonly ISettingsService _settingsService;
    private readonly IGameDiscoveryService _gameDiscoveryService;
    private readonly IAlternateOutputService _alternateOutputService;

    private bool _suppressSelectionSideEffects;
    private bool _suppressOutputSideEffects;
    private int _ownSettingsUpdateDepth;

    internal bool IsPersistingOwnSettings => _ownSettingsUpdateDepth > 0;

    public EnvironmentRibbonViewModel(
        IGameRegistry gameRegistry,
        ISettingsService settingsService,
        IGameDiscoveryService gameDiscoveryService,
        IAlternateOutputService alternateOutputService,
        LaunchOptions launchOptions)
    {
        _gameRegistry = gameRegistry ?? throw new ArgumentNullException(nameof(gameRegistry));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _gameDiscoveryService = gameDiscoveryService ?? throw new ArgumentNullException(nameof(gameDiscoveryService));
        _alternateOutputService = alternateOutputService ?? throw new ArgumentNullException(nameof(alternateOutputService));
        ArgumentNullException.ThrowIfNull(launchOptions);

        SupportedGames = _gameRegistry.Descriptors;
        AvailableInstallOptions = new ObservableCollection<InstallSourceOption>();

        var preferredGame = launchOptions.InitialGameOverride ?? _settingsService.Current.LastSelectedGame;
        var initialDescriptor = _gameRegistry.TryGetDescriptor(preferredGame, out var descriptor)
            ? descriptor
            : (SupportedGames.Count > 0 ? SupportedGames[0] : null);

        _suppressSelectionSideEffects = true;
        try
        {
            _selectedGame = initialDescriptor;
        }
        finally
        {
            _suppressSelectionSideEffects = false;
        }

        RefreshForActiveGame(_settingsService.Current);
    }

    public IReadOnlyList<ITargetGameDescriptor> SupportedGames { get; }

    public ObservableCollection<InstallSourceOption> AvailableInstallOptions { get; }

    [ObservableProperty]
    private ITargetGameDescriptor? _selectedGame;

    [ObservableProperty]
    private InstallSourceOption? _selectedInstallOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveDataDirectory))]
    [NotifyPropertyChangedFor(nameof(HasActiveDataDirectory))]
    [NotifyPropertyChangedFor(nameof(EnvironmentKind))]
    [NotifyPropertyChangedFor(nameof(EnvironmentBadgeLabel))]
    [NotifyPropertyChangedFor(nameof(EnvironmentHelpTooltip))]
    [NotifyPropertyChangedFor(nameof(OutputStatusPillTooltip))]
    [NotifyPropertyChangedFor(nameof(DryRunTooltip))]
    [NotifyPropertyChangedFor(nameof(CleanTooltip))]
    private ResolvedGameEnvironment? _resolvedEnvironment;

    [ObservableProperty]
    private bool _isOutputPopoverOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInPlaceOutputEnabled))]
    [NotifyPropertyChangedFor(nameof(IsBackupDisabledWarning))]
    [NotifyPropertyChangedFor(nameof(OutputStatusPillLabel))]
    [NotifyPropertyChangedFor(nameof(OutputStatusPillTooltip))]
    [NotifyPropertyChangedFor(nameof(CleanTooltip))]
    private bool _isAlternateOutputEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBackupDisabledWarning))]
    [NotifyPropertyChangedFor(nameof(OutputStatusPillLabel))]
    [NotifyPropertyChangedFor(nameof(OutputStatusPillTooltip))]
    private bool _backupEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBackupRetentionUnlimited))]
    [NotifyPropertyChangedFor(nameof(OutputStatusPillLabel))]
    [NotifyPropertyChangedFor(nameof(OutputStatusPillTooltip))]
    private int? _backupRetentionCount = AppSettings.DefaultBackupRetentionCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutputStatusPillTooltip))]
    private string? _alternateOutputDirectory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutputStatusPillLabel))]
    [NotifyPropertyChangedFor(nameof(OutputStatusPillTooltip))]
    private bool _alternateOutputZip;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutputStatusPillTooltip))]
    [NotifyPropertyChangedFor(nameof(CleanTooltip))]
    private bool _isAlternateOutputValid = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutputStatusPillTooltip))]
    [NotifyPropertyChangedFor(nameof(CleanTooltip))]
    private string? _alternateOutputValidationError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DryRunButtonLabel))]
    [NotifyPropertyChangedFor(nameof(CleanButtonLabel))]
    private int _queuedPluginCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditConfiguration))]
    [NotifyPropertyChangedFor(nameof(ShowRunActionButtons))]
    [NotifyPropertyChangedFor(nameof(ShowCancelButton))]
    [NotifyPropertyChangedFor(nameof(CancelRunButtonLabel))]
    private bool _isRunActive;

    [ObservableProperty]
    private CleaningMode? _activeRunMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CancelRunButtonLabel))]
    private bool _isCancelling;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CancelRunButtonLabel))]
    private bool _isInAtomicCommitWindow;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DryRunTooltip))]
    [NotifyPropertyChangedFor(nameof(CleanTooltip))]
    private bool _isExecutionBlocked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DryRunTooltip))]
    [NotifyPropertyChangedFor(nameof(CleanTooltip))]
    private string? _executionBlockedReason;

    public bool CanEditConfiguration => !IsRunActive;

    public bool ShowRunActionButtons => !IsRunActive;

    public bool ShowCancelButton => IsRunActive;

    public bool IsInPlaceOutputEnabled => !IsAlternateOutputEnabled;

    public bool IsBackupRetentionUnlimited => BackupRetentionCount is null;

    public bool IsBackupDisabledWarning => !IsAlternateOutputEnabled && !BackupEnabled;

    public string? ActiveDataDirectory => ResolvedEnvironment?.ActiveDataDirectory;

    public bool HasActiveDataDirectory => !string.IsNullOrWhiteSpace(ActiveDataDirectory);

    public RuntimeEnvironmentKind EnvironmentKind =>
        ResolvedEnvironment?.RuntimeEnvironment.Kind ?? RuntimeEnvironmentKind.NativeDirect;

    public string EnvironmentBadgeLabel => EnvironmentKind switch
    {
        RuntimeEnvironmentKind.Mo2Usvfs => "MO2 USVFS",
        RuntimeEnvironmentKind.VortexDeployed => "Vortex Deployed",
        RuntimeEnvironmentKind.ManualOverride => "Manual Override",
        RuntimeEnvironmentKind.NativeDirect => "Native",
        _ => "Native"
    };

    public string EnvironmentHelpTooltip => EnvironmentKind switch
    {
        RuntimeEnvironmentKind.Mo2Usvfs =>
            "Mod Organizer 2 USVFS virtual filesystem detected. Leave 'Create files in mod instead of overwrite' off — AutoQACNative's copy-first Backup and atomic File.Move update owning mod folders cleanly without Overwrite\\ pollution. Register AutoQACNative.exe outside Data\\ and MO2 mods\\.",
        RuntimeEnvironmentKind.VortexDeployed =>
            "Vortex deployment marker (Data\\vortex.deployment.json) detected. Run 'Deploy Mods' before cleaning and accept Vortex's 'External Changes -> Save Changes' prompt after in-place cleans, or switch to Alternate Output Directory (.zip) mode to install cleaned Plugins as a Vortex override mod.",
        RuntimeEnvironmentKind.ManualOverride =>
            "Manual Data/ override is active. The store default Plugins.txt was cleared so Load Order falls back to directory precedence unless you also specify a custom Plugins.txt override in Settings.",
        _ =>
            "Direct Steam/GOG install detected (no MO2 USVFS or Vortex deployment marker found). When using MO2, register AutoQACNative.exe as an executable (optional --game argument). When using Vortex, add it as a Dashboard Tool and deploy mods first."
    };

    public string OutputStatusPillLabel
    {
        get
        {
            if (IsAlternateOutputEnabled)
            {
                return AlternateOutputZip
                    ? "Alternate Output (.zip)"
                    : "Alternate Output (Loose)";
            }

            if (!BackupEnabled)
            {
                return "In-Place · Backup OFF";
            }

            return BackupRetentionCount is { } count
                ? $"In-Place · Backup ON ({count})"
                : "In-Place · Backup ON (Unlimited)";
        }
    }

    public string OutputStatusPillTooltip
    {
        get
        {
            if (IsAlternateOutputEnabled)
            {
                var mode = AlternateOutputZip ? "mod-manager .zip archive" : "loose Plugins";
                var path = string.IsNullOrWhiteSpace(AlternateOutputDirectory)
                    ? "(directory not configured)"
                    : AlternateOutputDirectory;
                var validationNote = !IsAlternateOutputValid && !string.IsNullOrWhiteSpace(AlternateOutputValidationError)
                    ? $" — {AlternateOutputValidationError}"
                    : string.Empty;
                return $"Alternate Output Directory ({mode}): {path}{validationNote}. Data/ stays strictly read-only. Click to configure.";
            }

            if (!BackupEnabled)
            {
                return "In-Place cleaning with Backups DISABLED. Cleaned Plugins will overwrite Data/ with no automatic restore point. Click to configure.";
            }

            var retentionText = BackupRetentionCount is { } count
                ? $"retaining newest {count} Backup(s) per Plugin"
                : "unlimited Backup retention";
            return $"In-Place cleaning with copy-first Backups enabled ({retentionText}). Click to configure.";
        }
    }

    public string DryRunButtonLabel => $"Dry Run ({QueuedPluginCount})";

    public string CleanButtonLabel => $"Clean ({QueuedPluginCount})";

    public string CancelRunButtonLabel => IsInAtomicCommitWindow
        ? "Committing…"
        : (IsCancelling ? "Cancelling…" : "Cancel Run");

    public string DryRunTooltip
    {
        get
        {
            if (IsExecutionBlocked && !string.IsNullOrWhiteSpace(ExecutionBlockedReason))
            {
                return ExecutionBlockedReason;
            }

            if (!HasActiveDataDirectory)
            {
                return "Select a Target Game installation or Data/ directory before starting a Dry Run.";
            }

            return "Run non-destructive Dry Run on queued Plugins without modifying files on disk (Ctrl+Shift+D).";
        }
    }

    public string CleanTooltip
    {
        get
        {
            if (IsExecutionBlocked && !string.IsNullOrWhiteSpace(ExecutionBlockedReason))
            {
                return ExecutionBlockedReason;
            }

            if (!HasActiveDataDirectory)
            {
                return "Select a Target Game installation or Data/ directory before running Quick Auto Clean.";
            }

            if (IsAlternateOutputEnabled && !IsAlternateOutputValid && !string.IsNullOrWhiteSpace(AlternateOutputValidationError))
            {
                return AlternateOutputValidationError;
            }

            return "Execute Quick Auto Clean on queued Plugins. Intentionally has no global keyboard shortcut.";
        }
    }

    public event EventHandler<ITargetGameDescriptor?>? GameSelectionChanged;

    public event EventHandler<ResolvedGameEnvironment?>? EnvironmentChanged;

    public event EventHandler? OutputSettingsChanged;

    public event EventHandler? DryRunRequested;

    public event EventHandler? CleanRequested;

    public event EventHandler? CancelRunRequested;

    public void RefreshForActiveGame(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (SelectedGame is null)
        {
            ResolvedEnvironment = null;
            AvailableInstallOptions.Clear();
            SelectedInstallOption = null;
            NotifyRunCommandsCanExecuteChanged();
            return;
        }

        var game = SelectedGame.Game;
        var gameSettings = settings.GetGameSettings(game);
        var resolved = _gameDiscoveryService.ResolveEnvironment(game, gameSettings);

        ResolvedEnvironment = resolved;
        RebuildInstallOptions(resolved, gameSettings);
        SyncOutputStateFromSettings(settings, gameSettings);
        ValidateAlternateOutput();
        NotifyRunCommandsCanExecuteChanged();
        EnvironmentChanged?.Invoke(this, resolved);
    }

    public void UpdateRunState(
        bool isRunActive,
        CleaningMode? activeRunMode = null,
        bool isCancelling = false,
        bool isInAtomicCommitWindow = false)
    {
        IsRunActive = isRunActive;
        ActiveRunMode = isRunActive ? activeRunMode : null;
        IsCancelling = isRunActive && isCancelling;
        IsInAtomicCommitWindow = isRunActive && isInAtomicCommitWindow;

        if (isRunActive && IsOutputPopoverOpen)
        {
            IsOutputPopoverOpen = false;
        }

        NotifyRunCommandsCanExecuteChanged();
        NotifyOutputCommandsCanExecuteChanged();
    }

    public void UpdateExecutionBlock(bool isBlocked, string? reason)
    {
        IsExecutionBlocked = isBlocked;
        ExecutionBlockedReason = isBlocked ? reason : null;
        NotifyRunCommandsCanExecuteChanged();
    }

    public async Task SetInPlaceOutputModeAsync()
    {
        if (!CanEditConfiguration || SelectedGame is null)
        {
            return;
        }

        var game = SelectedGame.Game;
        var updated = await UpdateSettingsAsOwnAsync(s =>
        {
            var current = s.GetGameSettings(game);
            return s.WithGameSettings(game, current with { AlternateOutputEnabled = false });
        });

        ApplyUpdatedOutputSettings(updated, game);
    }

    public async Task SetAlternateOutputModeAsync()
    {
        if (!CanEditConfiguration || SelectedGame is null)
        {
            return;
        }

        var game = SelectedGame.Game;
        var updated = await UpdateSettingsAsOwnAsync(s =>
        {
            var current = s.GetGameSettings(game);
            return s.WithGameSettings(game, current with { AlternateOutputEnabled = true });
        });

        ApplyUpdatedOutputSettings(updated, game);
    }

    public async Task SetBackupEnabledAsync(bool enabled)
    {
        if (!CanEditConfiguration)
        {
            return;
        }

        var updated = await UpdateSettingsAsOwnAsync(s => s with { BackupEnabled = enabled });

        if (SelectedGame is not null)
        {
            ApplyUpdatedOutputSettings(updated, SelectedGame.Game);
        }
    }

    public async Task SetBackupRetentionCountAsync(int? retentionCount)
    {
        if (!CanEditConfiguration)
        {
            return;
        }

        var normalized = retentionCount is { } count ? Math.Max(1, count) : (int?)null;
        var updated = await UpdateSettingsAsOwnAsync(s => s with { BackupRetentionCount = normalized });

        if (SelectedGame is not null)
        {
            ApplyUpdatedOutputSettings(updated, SelectedGame.Game);
        }
    }

    public async Task SetAlternateOutputDirectoryAsync(string? directoryPath)
    {
        if (!CanEditConfiguration || SelectedGame is null)
        {
            return;
        }

        var game = SelectedGame.Game;
        var updated = await UpdateSettingsAsOwnAsync(s =>
        {
            var current = s.GetGameSettings(game);
            return s.WithGameSettings(game, current with { AlternateOutputDir = directoryPath });
        });

        ApplyUpdatedOutputSettings(updated, game);
    }

    public async Task SetAlternateOutputZipAsync(bool archiveAsZip)
    {
        if (!CanEditConfiguration || SelectedGame is null)
        {
            return;
        }

        var game = SelectedGame.Game;
        var updated = await UpdateSettingsAsOwnAsync(s =>
        {
            var current = s.GetGameSettings(game);
            return s.WithGameSettings(game, current with { AlternateOutputZip = archiveAsZip });
        });

        ApplyUpdatedOutputSettings(updated, game);
    }

    public async Task SetManualDataDirectoryAsync(string? customDataDirectory)
    {
        if (!CanEditConfiguration || SelectedGame is null)
        {
            return;
        }

        var game = SelectedGame.Game;
        var updated = await UpdateSettingsAsOwnAsync(s =>
        {
            var current = s.GetGameSettings(game);
            return s.WithGameSettings(game, current with
            {
                SelectedInstallSource = StoreEdition.Manual,
                CustomDataPath = customDataDirectory
            });
        });

        RefreshForActiveGame(updated);
    }

    [RelayCommand]
    private void ToggleOutputPopover()
    {
        IsOutputPopoverOpen = !IsOutputPopoverOpen;
    }

    [RelayCommand]
    private void CloseOutputPopover()
    {
        IsOutputPopoverOpen = false;
    }

    [RelayCommand(CanExecute = nameof(CanEditConfiguration))]
    private Task SelectInPlaceOutputAsync() => SetInPlaceOutputModeAsync();

    [RelayCommand(CanExecute = nameof(CanEditConfiguration))]
    private Task SelectAlternateOutputAsync() => SetAlternateOutputModeAsync();

    [RelayCommand(CanExecute = nameof(CanStartDryRun))]
    private void DryRun()
    {
        IsOutputPopoverOpen = false;
        DryRunRequested?.Invoke(this, EventArgs.Empty);
    }

    private bool CanStartDryRun() =>
        !IsRunActive
        && !IsExecutionBlocked
        && QueuedPluginCount > 0
        && HasActiveDataDirectory;

    [RelayCommand(CanExecute = nameof(CanStartClean))]
    private void Clean()
    {
        IsOutputPopoverOpen = false;
        CleanRequested?.Invoke(this, EventArgs.Empty);
    }

    private bool CanStartClean() =>
        !IsRunActive
        && !IsExecutionBlocked
        && QueuedPluginCount > 0
        && HasActiveDataDirectory
        && (!IsAlternateOutputEnabled || IsAlternateOutputValid);

    [RelayCommand(CanExecute = nameof(CanCancelRun))]
    private void CancelRun()
    {
        CancelRunRequested?.Invoke(this, EventArgs.Empty);
    }

    private bool CanCancelRun() => IsRunActive && !IsCancelling;

    partial void OnQueuedPluginCountChanged(int value)
    {
        if (value < 0)
        {
            QueuedPluginCount = 0;
            return;
        }

        NotifyRunCommandsCanExecuteChanged();
    }

    partial void OnSelectedGameChanged(ITargetGameDescriptor? oldValue, ITargetGameDescriptor? newValue)
    {
        if (_suppressSelectionSideEffects)
        {
            return;
        }

        if (IsRunActive)
        {
            // Restore locked selection if bound control attempted mutation during an active run.
            if (!ReferenceEquals(oldValue, newValue))
            {
                _suppressSelectionSideEffects = true;
                try
                {
                    SelectedGame = oldValue;
                }
                finally
                {
                    _suppressSelectionSideEffects = false;
                }
            }

            return;
        }

        IsOutputPopoverOpen = false;

        RefreshForActiveGame(_settingsService.Current);
        GameSelectionChanged?.Invoke(this, newValue);

        if (newValue is not null)
        {
            var gameToPersist = newValue.Game;
            ViewModelTaskHelpers.FireAndForgetSafe(() => PersistSelectedGameAsync(gameToPersist));
        }
    }

    partial void OnSelectedInstallOptionChanged(InstallSourceOption? oldValue, InstallSourceOption? newValue)
    {
        if (_suppressSelectionSideEffects || newValue is null || SelectedGame is null)
        {
            return;
        }

        if (IsRunActive)
        {
            _suppressSelectionSideEffects = true;
            try
            {
                SelectedInstallOption = oldValue;
            }
            finally
            {
                _suppressSelectionSideEffects = false;
            }

            return;
        }

        var gameToPersist = SelectedGame.Game;
        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistInstallOptionAsync(gameToPersist, newValue));
    }

    partial void OnIsAlternateOutputEnabledChanged(bool oldValue, bool newValue)
    {
        if (_suppressOutputSideEffects || SelectedGame is null)
        {
            return;
        }

        if (!CanEditConfiguration)
        {
            _suppressOutputSideEffects = true;
            try
            {
                IsAlternateOutputEnabled = oldValue;
            }
            finally
            {
                _suppressOutputSideEffects = false;
            }

            return;
        }

        ValidateAlternateOutput();
        NotifyRunCommandsCanExecuteChanged();
        ViewModelTaskHelpers.FireAndForgetSafe(() => newValue ? SetAlternateOutputModeAsync() : SetInPlaceOutputModeAsync());
    }

    partial void OnBackupEnabledChanged(bool oldValue, bool newValue)
    {
        if (_suppressOutputSideEffects)
        {
            return;
        }

        if (!CanEditConfiguration)
        {
            _suppressOutputSideEffects = true;
            try
            {
                BackupEnabled = oldValue;
            }
            finally
            {
                _suppressOutputSideEffects = false;
            }

            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => SetBackupEnabledAsync(newValue));
    }

    partial void OnAlternateOutputZipChanged(bool oldValue, bool newValue)
    {
        if (_suppressOutputSideEffects || SelectedGame is null)
        {
            return;
        }

        if (!CanEditConfiguration)
        {
            _suppressOutputSideEffects = true;
            try
            {
                AlternateOutputZip = oldValue;
            }
            finally
            {
                _suppressOutputSideEffects = false;
            }

            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => SetAlternateOutputZipAsync(newValue));
    }

    private async Task PersistSelectedGameAsync(TargetGame game)
    {
        await UpdateSettingsAsOwnAsync(s => s with { LastSelectedGame = game });
    }

    private async Task PersistInstallOptionAsync(TargetGame game, InstallSourceOption option)
    {
        var updated = await UpdateSettingsAsOwnAsync(s =>
        {
            var current = s.GetGameSettings(game);
            var next = option.IsManualOverride
                ? current with { SelectedInstallSource = StoreEdition.Manual }
                : current with { SelectedInstallSource = option.Edition, CustomDataPath = null };
            return s.WithGameSettings(game, next);
        });

        if (SelectedGame?.Game == game)
        {
            RefreshForActiveGame(updated);
        }
    }

    private async Task<AppSettings> UpdateSettingsAsOwnAsync(Func<AppSettings, AppSettings> updater)
    {
        _ownSettingsUpdateDepth++;
        try
        {
            return await _settingsService.UpdateAsync(updater);
        }
        finally
        {
            _ownSettingsUpdateDepth--;
        }
    }

    private void ApplyUpdatedOutputSettings(AppSettings updated, TargetGame game)
    {
        SyncOutputStateFromSettings(updated, updated.GetGameSettings(game));
        ValidateAlternateOutput();
        NotifyRunCommandsCanExecuteChanged();
        OutputSettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SyncOutputStateFromSettings(AppSettings settings, TargetGameSettings gameSettings)
    {
        _suppressOutputSideEffects = true;
        try
        {
            IsAlternateOutputEnabled = gameSettings.AlternateOutputEnabled;
            BackupEnabled = settings.BackupEnabled;
            BackupRetentionCount = settings.BackupRetentionCount;
            AlternateOutputDirectory = gameSettings.AlternateOutputDir;
            AlternateOutputZip = gameSettings.AlternateOutputZip;
        }
        finally
        {
            _suppressOutputSideEffects = false;
        }
    }

    private void RebuildInstallOptions(ResolvedGameEnvironment resolved, TargetGameSettings gameSettings)
    {
        _suppressSelectionSideEffects = true;
        try
        {
            AvailableInstallOptions.Clear();

            InstallSourceOption? activeOption = null;

            foreach (var detected in resolved.DetectedInstallations)
            {
                var label = detected.Edition switch
                {
                    StoreEdition.Steam => "Steam",
                    StoreEdition.Gog => "GOG",
                    _ => detected.Edition.ToString()
                };

                var option = new InstallSourceOption(
                    detected.Edition,
                    label,
                    detected.DataDirectory,
                    detected.DefaultPluginsTxtPath,
                    detected);

                AvailableInstallOptions.Add(option);

                if (!resolved.IsManualDataOverride
                    && resolved.SelectedInstallation is not null
                    && resolved.SelectedInstallation.Edition == detected.Edition)
                {
                    activeOption = option;
                }
            }

            var manualOption = new InstallSourceOption(
                StoreEdition.Manual,
                "Manual Data/ Override",
                gameSettings.CustomDataPath,
                gameSettings.CustomPluginsTxtPath,
                DetectedInstallation: null);

            AvailableInstallOptions.Add(manualOption);

            if (resolved.IsManualDataOverride || gameSettings.SelectedInstallSource == StoreEdition.Manual || activeOption is null)
            {
                activeOption = manualOption;
            }

            SelectedInstallOption = activeOption;
        }
        finally
        {
            _suppressSelectionSideEffects = false;
        }
    }

    private void ValidateAlternateOutput()
    {
        if (!IsAlternateOutputEnabled)
        {
            IsAlternateOutputValid = true;
            AlternateOutputValidationError = null;
            return;
        }

        if (string.IsNullOrWhiteSpace(AlternateOutputDirectory))
        {
            IsAlternateOutputValid = false;
            AlternateOutputValidationError = "Choose an Alternate Output Directory outside Data/ before running Live Clean.";
            return;
        }

        if (string.IsNullOrWhiteSpace(ActiveDataDirectory))
        {
            IsAlternateOutputValid = true;
            AlternateOutputValidationError = null;
            return;
        }

        var result = _alternateOutputService.ValidateOutputDirectory(ActiveDataDirectory, AlternateOutputDirectory);
        IsAlternateOutputValid = result.IsValid;
        AlternateOutputValidationError = result.IsValid ? null : result.ErrorMessage;
    }

    private void NotifyRunCommandsCanExecuteChanged()
    {
        DryRunCommand.NotifyCanExecuteChanged();
        CleanCommand.NotifyCanExecuteChanged();
        CancelRunCommand.NotifyCanExecuteChanged();
    }

    private void NotifyOutputCommandsCanExecuteChanged()
    {
        SelectInPlaceOutputCommand.NotifyCanExecuteChanged();
        SelectAlternateOutputCommand.NotifyCanExecuteChanged();
    }
}
