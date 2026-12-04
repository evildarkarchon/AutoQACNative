using System.Reflection;
using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Execution;
using AutoQACNative.App.Logging;
using AutoQACNative.App.Services;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Settings;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// View host ViewModel for Settings covering all 6 ordered sections (zero new top-level tabs):
/// 1. Appearance
/// 2. Paths &amp; Output
/// 3. Backups
/// 4. Execution &amp; LOOT
/// 5. Diagnostics &amp; Logging
/// 6. About &amp; Licenses
/// </summary>
public sealed partial class SettingsViewModel : PageViewModelBase, IDisposable
{
    public const string LicenseIdentifier = "GPL-3.0-only";
    public static readonly Uri RepositoryRootUrl = new("https://github.com/evildarkarchon/AutoQACNative");
    public static readonly Uri ModManagerSetupGuideUrl = new("https://github.com/evildarkarchon/AutoQACNative#mod-manager-setup");

    private readonly ISettingsService _settingsService;
    private readonly IThemeService? _themeService;
    private readonly IGameRegistry? _gameRegistry;
    private readonly ILoggingLevelController? _loggingLevelController;
    private readonly IAppPaths? _appPaths;
    private readonly IPlatformShellService? _platformShellService;
    private readonly IDiagnosticBundleService? _diagnosticBundleService;
    private readonly ILogSinkHealthMonitor? _logSinkHealthMonitor;
    private readonly IAlternateOutputService? _alternateOutputService;
    private readonly IBackupService? _backupService;
    private readonly IUiaAnnouncementService? _uiaAnnouncements;
    private readonly IUiDispatcher _uiDispatcher;

    private ISettingsUpdateCheckHandler? _updateCheckHandler;
    private TargetGame? _diagnosticTargetGame;
    private ResolvedGameEnvironment? _diagnosticGameEnvironment;
    private LootMetadataSnapshot? _diagnosticLootSnapshot;
    private CleaningEngineOptions? _diagnosticEngineOptions;
    private bool _suppressPersistence;
    private bool _disposed;

    public SettingsViewModel(
        ISettingsService settingsService,
        IThemeService? themeService = null,
        IGameRegistry? gameRegistry = null,
        ILoggingLevelController? loggingLevelController = null,
        IAppPaths? appPaths = null,
        IPlatformShellService? platformShellService = null,
        IDiagnosticBundleService? diagnosticBundleService = null,
        ILogSinkHealthMonitor? logSinkHealthMonitor = null,
        IAlternateOutputService? alternateOutputService = null,
        IBackupService? backupService = null,
        IUiaAnnouncementService? uiaAnnouncementService = null,
        ISettingsInteractionService? interactionService = null,
        ISettingsUpdateCheckHandler? updateCheckHandler = null,
        IUiDispatcher? uiDispatcher = null,
        string? appVersionOverride = null,
        string? appInformationalVersionOverride = null)
        : base(
            NavigationSection.Settings,
            title: "Settings",
            emptyStateTitle: "Settings Ready",
            emptyStateDescription: "Configure Appearance, Target Game paths, Backups, LOOT metadata, and Diagnostics.",
            emptyStateActionLabel: "Reset Window Layout")
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _themeService = themeService;
        _gameRegistry = gameRegistry;
        _loggingLevelController = loggingLevelController;
        _appPaths = appPaths;
        _platformShellService = platformShellService;
        _diagnosticBundleService = diagnosticBundleService;
        _logSinkHealthMonitor = logSinkHealthMonitor;
        _alternateOutputService = alternateOutputService;
        _backupService = backupService;
        _uiaAnnouncements = uiaAnnouncementService;
        _uiDispatcher = uiDispatcher ?? AvaloniaUiDispatcher.Instance;
        InteractionService = interactionService;
        _updateCheckHandler = updateCheckHandler;

        AvailableTargetGames = BuildTargetGameOptions(_gameRegistry);

        var (semVerCore, buildMetadata) = ResolveAppVersionMetadata(appVersionOverride, appInformationalVersionOverride);
        AppVersionCore = semVerCore;
        AppVersionDisplay = $"v{semVerCore}";
        AppBuildMetadata = string.IsNullOrWhiteSpace(buildMetadata)
            ? "Local development build"
            : $"Build {FormatShortBuildMetadata(buildMetadata)}";
        CorrespondingSourceTag = $"v{semVerCore}";
        CorrespondingSourceUrl = new Uri($"https://github.com/evildarkarchon/AutoQACNative/releases/tag/{CorrespondingSourceTag}");

        HasContent = true;
        SelectTargetGameInternal(_settingsService.Current.LastSelectedGame);
        LoadFromSettings(_settingsService.Current);

        if (_loggingLevelController is not null)
        {
            _loggingLevelController.VerboseDiagnosticLogging = VerboseDiagnosticLogging;
            _loggingLevelController.VerboseDiagnosticLoggingChanged += OnExternalVerboseLoggingChanged;
        }

        if (_themeService is not null)
        {
            UpdatePlatformBackdropCapabilities(_themeService.IsHighContrastActive, _themeService.IsMicaSupportedOnPlatform);
            _themeService.ThemeChanged += OnThemeServiceChanged;
        }
    }

    public IReadOnlyList<string> OrderedSectionTitles { get; } =
    [
        "Appearance",
        "Paths & Output",
        "Backups",
        "Execution & LOOT",
        "Diagnostics & Logging",
        "About & Licenses"
    ];

    public IReadOnlyList<AppThemeMode> AvailableThemeModes { get; } =
    [
        AppThemeMode.System,
        AppThemeMode.Light,
        AppThemeMode.Dark
    ];

    public IReadOnlyList<SettingsTargetGameOption> AvailableTargetGames { get; }

    /// <summary>
    /// UI interaction port attached by <see cref="Views.Pages.SettingsView"/> on mount when not
    /// explicitly supplied via constructor injection or tests.
    /// </summary>
    public ISettingsInteractionService? InteractionService { get; set; }

    /// <summary>
    /// Injectable manual update-check seam bound to <c>IAppUpdateChecker</c> by shell wiring.
    /// </summary>
    public ISettingsUpdateCheckHandler? UpdateCheckHandler
    {
        get => _updateCheckHandler;
        set
        {
            if (ReferenceEquals(_updateCheckHandler, value))
            {
                return;
            }

            _updateCheckHandler = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanCheckForUpdates));
            CheckForUpdatesCommand.NotifyCanExecuteChanged();
        }
    }

    public bool CanEditRunConfiguration => !IsRunActive;

    // -------------------------------------------------------------------------
    // Section 1: Appearance
    // -------------------------------------------------------------------------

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

    /// <summary>
    /// Mica toggle is interactive only when High Contrast is inactive and the host OS supports Mica.
    /// </summary>
    public bool CanToggleMicaBackdrop => !IsHighContrastActive && IsMicaAvailable;

    public string MicaBackdropStatusNote => IsHighContrastActive
        ? "Disabled while Windows High Contrast is active."
        : (!IsMicaAvailable ? "Mica backdrop is unavailable on this system; using solid surface fallback." : string.Empty);

    // -------------------------------------------------------------------------
    // Section 2: Paths & Output (per-Target Game)
    // -------------------------------------------------------------------------

    [ObservableProperty]
    private SettingsTargetGameOption? _selectedTargetGame;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomDataPath))]
    [NotifyCanExecuteChangedFor(nameof(ClearCustomDataPathCommand))]
    private string _customDataPath = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomPluginsTxtPath))]
    [NotifyCanExecuteChangedFor(nameof(ClearCustomPluginsTxtPathCommand))]
    private string _customPluginsTxtPath = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditAlternateOutputOptions))]
    [NotifyCanExecuteChangedFor(nameof(BrowseAlternateOutputDirCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearAlternateOutputDirCommand))]
    private bool _alternateOutputEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAlternateOutputDir))]
    [NotifyCanExecuteChangedFor(nameof(ClearAlternateOutputDirCommand))]
    private string _alternateOutputDir = string.Empty;

    [ObservableProperty]
    private bool _alternateOutputZip;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAlternateOutputValidationError))]
    private string? _alternateOutputValidationError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomLootUserlistPath))]
    [NotifyCanExecuteChangedFor(nameof(ClearCustomLootUserlistPathCommand))]
    private string _customLootUserlistPath = string.Empty;

    public bool HasCustomDataPath => !string.IsNullOrWhiteSpace(CustomDataPath);

    public bool HasCustomPluginsTxtPath => !string.IsNullOrWhiteSpace(CustomPluginsTxtPath);

    public bool HasAlternateOutputDir => !string.IsNullOrWhiteSpace(AlternateOutputDir);

    public bool HasAlternateOutputValidationError => !string.IsNullOrWhiteSpace(AlternateOutputValidationError);

    public bool CanEditAlternateOutputOptions => CanEditRunConfiguration && AlternateOutputEnabled;

    public bool HasCustomLootUserlistPath => !string.IsNullOrWhiteSpace(CustomLootUserlistPath);

    public string Mo2SetupGuidanceSummary =>
        "Mod Organizer 2: Extract AutoQACNative outside Data\\ and MO2 mods\\ (never install as a mod). Register AutoQACNative.exe as an executable (optional --game SkyrimSE or --game Fallout4, and optional --config-dir per portable instance). Leave 'Create files in mod instead of overwrite' off so copy-first Backup + atomic File.Move updates owning mod folders cleanly without Overwrite\\ pollution.";

    public string VortexSetupGuidanceSummary =>
        "Vortex: Add AutoQACNative.exe as a Dashboard Tool (optional --game argument), run 'Deploy Mods' before cleaning, and accept Vortex's 'External Changes -> Save Changes' prompt after in-place cleans — or enable Alternate Output Directory (.zip) to install cleaned Plugins as a Vortex override mod.";

    // -------------------------------------------------------------------------
    // Section 3: Backups
    // -------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBackupRootOverride))]
    [NotifyPropertyChangedFor(nameof(EffectiveBackupRootDisplay))]
    [NotifyCanExecuteChangedFor(nameof(ClearBackupRootOverrideCommand))]
    private string _backupRootOverride = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBackupDisabledWarning))]
    private bool _backupEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditBackupRetentionCount))]
    [NotifyPropertyChangedFor(nameof(BackupRetentionSummary))]
    [NotifyCanExecuteChangedFor(nameof(IncrementBackupRetentionCommand))]
    [NotifyCanExecuteChangedFor(nameof(DecrementBackupRetentionCommand))]
    private bool _isBackupRetentionUnlimited;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BackupRetentionCountNumeric))]
    [NotifyPropertyChangedFor(nameof(BackupRetentionCountText))]
    [NotifyPropertyChangedFor(nameof(BackupRetentionSummary))]
    [NotifyCanExecuteChangedFor(nameof(DecrementBackupRetentionCommand))]
    private int _backupRetentionCountValue = AppSettings.DefaultBackupRetentionCount;

    [ObservableProperty]
    private bool _isBackupRootInsideDataWarning;

    public bool HasBackupRootOverride => !string.IsNullOrWhiteSpace(BackupRootOverride);

    public bool IsBackupDisabledWarning => !BackupEnabled;

    public string BackupDisabledWarningMessage =>
        "In-place Backups are disabled. Cleaning Plugins in Data/ will overwrite original files without creating an automatic restore point.";

    public string BackupRootInsideDataWarningMessage =>
        "The configured Backup root resolves inside the active Data/ folder. Store Backups outside Data/ to avoid polluting Mod Organizer 2 Overwrite\\ or Vortex deployed files.";

    public bool CanEditBackupRetentionCount => CanEditRunConfiguration && !IsBackupRetentionUnlimited;

    public decimal? BackupRetentionCountNumeric
    {
        get => BackupRetentionCountValue;
        set
        {
            if (value is { } decimalValue)
            {
                BackupRetentionCountValue = Math.Max(1, (int)Math.Round(decimalValue, MidpointRounding.AwayFromZero));
            }
        }
    }

    public string BackupRetentionCountText
    {
        get => BackupRetentionCountValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value?.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            {
                BackupRetentionCountValue = Math.Max(1, parsed);
            }
            else
            {
                OnPropertyChanged();
            }
        }
    }

    public bool CanDecrementBackupRetention => CanEditBackupRetentionCount && BackupRetentionCountValue > 1;

    public string EffectiveBackupRootDisplay
    {
        get
        {
            var overridePath = NormalizeOptionalText(BackupRootOverride);
            if (_backupService is not null)
            {
                return _backupService.ResolveBackupRoot(overridePath);
            }

            if (overridePath is not null)
            {
                return overridePath;
            }

            return _appPaths?.BackupsDirectory
                ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AutoQACNative",
                    "backups");
        }
    }

    public string BackupRetentionSummary => IsBackupRetentionUnlimited
        ? "Keep all Backups per Plugin (Unlimited)."
        : BackupRetentionCountValue == 1
            ? "Keep the 1 most recent Backup per Plugin (scoped by Target Game and Data/ path)."
            : $"Keep the {BackupRetentionCountValue} most recent Backups per Plugin (scoped by Target Game and Data/ path).";

    // -------------------------------------------------------------------------
    // Section 4: Execution & LOOT
    // -------------------------------------------------------------------------

    [ObservableProperty]
    private bool _skipLootVerifiedClean;

    [ObservableProperty]
    private bool _stopOnFirstError;

    [ObservableProperty]
    private bool _lootAutoCheckOnLaunch = true;

    [ObservableProperty]
    private bool _enableLootUserlist = true;

    // -------------------------------------------------------------------------
    // Section 5: Diagnostics & Logging
    // -------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoggingLevelStatusText))]
    private bool _verboseDiagnosticLogging;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExportDiagnosticBundle))]
    [NotifyCanExecuteChangedFor(nameof(ExportDiagnosticBundleCommand))]
    private bool _isExportingDiagnosticBundle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastExportedBundle))]
    [NotifyCanExecuteChangedFor(nameof(RevealLastExportedBundleCommand))]
    private string? _lastExportedBundlePath;

    public string LoggingLevelStatusText => VerboseDiagnosticLogging
        ? "Active level: Debug (live; includes per-record QAC trace without restarting)."
        : "Active level: Information (default; Microsoft and Avalonia logs clamped to Warning).";

    public string LogsDirectoryPath => _appPaths?.LogsDirectory
        ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AutoQACNative",
            "logs");

    public string ReportsDirectoryPath => _appPaths?.ReportsDirectory
        ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AutoQACNative",
            "reports");

    public string ConfigRootSummary => _appPaths is null
        ? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AutoQACNative")
        : _appPaths.IsPortable
            ? $"Portable ({_appPaths.AppConfigRoot})"
            : $"{_appPaths.AppConfigRoot}";

    public string LogRetentionSummary =>
        $"Rolling UTF-8 files: {DiagnosticLoggingHost.MaxLogFileSizeBytes / (1024 * 1024)} MiB per file × {DiagnosticLoggingHost.RetainedLogFileCount} daily files (2,000-entry live drawer buffer).";

    public string ReportRetentionSummary =>
        $"Persisted JSON Cleaning Reports: {ReportHistoryPersistOptions.DefaultMaxRetainedReports} newest reports retained per Target Game.";

    public bool CanOpenLogsFolder => _platformShellService is not null;

    public bool CanExportDiagnosticBundle => _diagnosticBundleService is not null && !IsExportingDiagnosticBundle;

    public bool HasLastExportedBundle => !string.IsNullOrWhiteSpace(LastExportedBundlePath);

    // -------------------------------------------------------------------------
    // Section 6: About & Licenses / About & Updates
    // -------------------------------------------------------------------------

    public string AppVersionCore { get; }

    public string AppVersionDisplay { get; }

    public string AppBuildMetadata { get; }

    public string LicenseName => LicenseIdentifier;

    public string LicenseAttributionNote =>
        "AutoQACNative is licensed under the GNU General Public License v3.0 only (GPL-3.0-only), matching Mutagen.Bethesda.*. Corresponding source is available at the exact GitHub Release tag below (GPLv3 §6(d)).";

    public string CorrespondingSourceTag { get; }

    public Uri CorrespondingSourceUrl { get; }

    public string CorrespondingSourceUrlDisplay => CorrespondingSourceUrl.AbsoluteUri;

    [ObservableProperty]
    private bool _checkForAppUpdatesOnLaunch = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    private bool _isCheckingForUpdates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpdateCheckError))]
    private SettingsUpdateCheckStatus _updateCheckStatus = SettingsUpdateCheckStatus.Idle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateCheckStatusMessage))]
    private string _updateCheckStatusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvailableUpdate))]
    [NotifyPropertyChangedFor(nameof(AvailableUpdateVersionLabel))]
    [NotifyPropertyChangedFor(nameof(AvailableUpdateSummary))]
    [NotifyPropertyChangedFor(nameof(CanDismissAvailableUpdate))]
    [NotifyCanExecuteChangedFor(nameof(OpenAvailableUpdateReleaseCommand))]
    [NotifyCanExecuteChangedFor(nameof(DismissAvailableUpdateCommand))]
    private AppUpdateNotification? _availableUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDismissAvailableUpdate))]
    [NotifyCanExecuteChangedFor(nameof(DismissAvailableUpdateCommand))]
    private bool _isAvailableUpdateDismissed;

    public bool CanCheckForUpdates => !IsCheckingForUpdates && _updateCheckHandler is not null;

    public bool HasUpdateCheckStatusMessage => !string.IsNullOrWhiteSpace(UpdateCheckStatusMessage);

    public bool IsUpdateCheckError => UpdateCheckStatus == SettingsUpdateCheckStatus.Error;

    public bool HasAvailableUpdate => AvailableUpdate is not null;

    public bool CanDismissAvailableUpdate => AvailableUpdate is not null && !IsAvailableUpdateDismissed;

    public string AvailableUpdateVersionLabel => AvailableUpdate is { } update
        ? $"Update v{update.Version.Trim().TrimStart('v', 'V')} available"
        : string.Empty;

    public string AvailableUpdateSummary => AvailableUpdate?.Summary ?? string.Empty;

    // -------------------------------------------------------------------------
    // Inline action feedback banner
    // -------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusFeedback))]
    [NotifyPropertyChangedFor(nameof(HasInfoStatusFeedback))]
    [NotifyPropertyChangedFor(nameof(HasErrorStatusFeedback))]
    private string? _statusFeedbackMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInfoStatusFeedback))]
    [NotifyPropertyChangedFor(nameof(HasErrorStatusFeedback))]
    private bool _isStatusFeedbackError;

    public bool HasStatusFeedback => !string.IsNullOrWhiteSpace(StatusFeedbackMessage);

    public bool HasInfoStatusFeedback => HasStatusFeedback && !IsStatusFeedbackError;

    public bool HasErrorStatusFeedback => HasStatusFeedback && IsStatusFeedbackError;

    // -------------------------------------------------------------------------
    // Events for shell wiring
    // -------------------------------------------------------------------------

    public event EventHandler? ResetWindowLayoutRequested;

    public event EventHandler<UiPreferences>? AppearancePreferencesChanged;

    public event EventHandler? PathsOrBackupSettingsChanged;

    public event EventHandler? LootSettingsChanged;

    public event EventHandler<SettingsUpdateCheckOutcome>? UpdateCheckCompleted;

    public event EventHandler<string>? UpdateDismissed;

    public void SetRunActive(bool isRunActive) => UpdateRunState(isRunActive);

    public override void UpdateContext(
        TargetGame? game,
        string? gameDisplayName,
        string? activeDataDirectory)
    {
        var previousGame = ActiveGame;
        base.UpdateContext(game, gameDisplayName, activeDataDirectory);

        if (game is { } targetGame && previousGame != targetGame)
        {
            SelectTargetGameInternal(targetGame);
            LoadGameSettings(_settingsService.Current, targetGame);
        }

        ValidateAlternateOutput();
        EvaluateBackupRootSafety();
    }

    /// <summary>
    /// Updates live diagnostic metadata (active Target Game, resolved environment, LOOT snapshot,
    /// and engine options) used when launching Export Diagnostic Bundle from Settings.
    /// </summary>
    public void UpdateDiagnosticContext(
        TargetGame targetGame,
        ResolvedGameEnvironment? gameEnvironment = null,
        LootMetadataSnapshot? lootSnapshot = null,
        CleaningEngineOptions? engineOptions = null)
    {
        _diagnosticTargetGame = targetGame;
        _diagnosticGameEnvironment = gameEnvironment;
        _diagnosticLootSnapshot = lootSnapshot;
        _diagnosticEngineOptions = engineOptions;
    }

    /// <summary>
    /// Syncs a launch-discovered or externally checked update notification into Settings -> About &amp; Updates.
    /// </summary>
    public void ApplyAvailableUpdate(AppUpdateNotification? notification)
    {
        AvailableUpdate = notification;

        if (notification is null)
        {
            IsAvailableUpdateDismissed = false;
            return;
        }

        IsAvailableUpdateDismissed = IsVersionDismissed(notification.Version, _settingsService.Current.DismissedUpdateVersion);
        if (UpdateCheckStatus == SettingsUpdateCheckStatus.Idle)
        {
            UpdateCheckStatus = SettingsUpdateCheckStatus.UpdateAvailable;
            UpdateCheckStatusMessage = $"Update v{notification.Version.Trim().TrimStart('v', 'V')} is available.";
        }
    }

    /// <summary>
    /// Marks the currently displayed available update as dismissed when dismissal originated
    /// outside Settings (for example, from the quiet left-rail footer pill).
    /// </summary>
    public void MarkAvailableUpdateDismissed(string version)
    {
        if (AvailableUpdate is { } available && IsVersionDismissed(available.Version, version))
        {
            IsAvailableUpdateDismissed = true;
        }
    }

    public override void UpdateRunState(bool isRunActive)
    {
        if (IsRunActive == isRunActive)
        {
            return;
        }

        base.UpdateRunState(isRunActive);
        OnPropertyChanged(nameof(CanEditRunConfiguration));
        OnPropertyChanged(nameof(CanEditAlternateOutputOptions));
        OnPropertyChanged(nameof(CanEditBackupRetentionCount));
        NotifyRunConfigurationCommandsCanExecuteChanged();
    }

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
            BackupRootOverride = normalized.BackupRootOverride ?? string.Empty;
            BackupEnabled = normalized.BackupEnabled;
            IsBackupRetentionUnlimited = normalized.BackupRetentionCount is null;
            if (normalized.BackupRetentionCount is { } retentionCount)
            {
                BackupRetentionCountValue = Math.Max(1, retentionCount);
            }

            SkipLootVerifiedClean = normalized.SkipLootVerifiedClean;
            StopOnFirstError = normalized.StopOnFirstError;
            LootAutoCheckOnLaunch = normalized.LootAutoCheckOnLaunch;
            EnableLootUserlist = normalized.EnableLootUserlist;
            VerboseDiagnosticLogging = normalized.VerboseDiagnosticLogging;
            CheckForAppUpdatesOnLaunch = normalized.CheckForAppUpdatesOnLaunch;

            if (AvailableUpdate is { } available)
            {
                IsAvailableUpdateDismissed = IsVersionDismissed(available.Version, normalized.DismissedUpdateVersion);
            }

            var targetGame = SelectedTargetGame?.Game ?? normalized.LastSelectedGame;
            SelectTargetGameInternal(targetGame);
            ApplyGameSettingsFields(normalized.GetGameSettings(targetGame));
        }
        finally
        {
            _suppressPersistence = false;
        }

        ValidateAlternateOutput();
        EvaluateBackupRootSafety();
        OnPropertyChanged(nameof(EffectiveBackupRootDisplay));

        if (_loggingLevelController is not null
            && _loggingLevelController.VerboseDiagnosticLogging != VerboseDiagnosticLogging)
        {
            _loggingLevelController.VerboseDiagnosticLogging = VerboseDiagnosticLogging;
        }
    }

    public void UpdatePlatformBackdropCapabilities(bool isHighContrastActive, bool isMicaAvailable)
    {
        IsHighContrastActive = isHighContrastActive;
        IsMicaAvailable = isMicaAvailable;
        OnPropertyChanged(nameof(CanToggleMicaBackdrop));
        OnPropertyChanged(nameof(MicaBackdropStatusNote));
    }

    // -------------------------------------------------------------------------
    // Section 1: Appearance property handlers & commands
    // -------------------------------------------------------------------------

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

    // -------------------------------------------------------------------------
    // Section 2: Paths & Output property handlers & commands
    // -------------------------------------------------------------------------

    partial void OnSelectedTargetGameChanged(SettingsTargetGameOption? value)
    {
        if (_suppressPersistence || value is null)
        {
            return;
        }

        LoadGameSettings(_settingsService.Current, value.Game);
        ValidateAlternateOutput();
        EvaluateBackupRootSafety();
    }

    partial void OnCustomDataPathChanged(string? oldValue, string newValue)
    {
        if (_suppressPersistence)
        {
            return;
        }

        if (!CanEditRunConfiguration)
        {
            RestorePropertyWithoutPersistence(() => CustomDataPath = oldValue ?? string.Empty);
            return;
        }

        var normalized = NormalizeOptionalText(newValue);
        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistActiveGameSettingsAsync(
            current => current with
            {
                CustomDataPath = normalized,
                SelectedInstallSource = normalized is not null
                    ? StoreEdition.Manual
                    : (current.SelectedInstallSource == StoreEdition.Manual ? null : current.SelectedInstallSource)
            },
            notifyPathsOrBackup: true));
    }

    partial void OnCustomPluginsTxtPathChanged(string? oldValue, string newValue)
    {
        if (_suppressPersistence)
        {
            return;
        }

        if (!CanEditRunConfiguration)
        {
            RestorePropertyWithoutPersistence(() => CustomPluginsTxtPath = oldValue ?? string.Empty);
            return;
        }

        var normalized = NormalizeOptionalText(newValue);
        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistActiveGameSettingsAsync(
            current => current with { CustomPluginsTxtPath = normalized },
            notifyPathsOrBackup: true));
    }

    partial void OnAlternateOutputEnabledChanged(bool oldValue, bool newValue)
    {
        if (_suppressPersistence)
        {
            return;
        }

        if (!CanEditRunConfiguration)
        {
            RestorePropertyWithoutPersistence(() => AlternateOutputEnabled = oldValue);
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistActiveGameSettingsAsync(
            current => current with { AlternateOutputEnabled = newValue },
            notifyPathsOrBackup: true));
    }

    partial void OnAlternateOutputDirChanged(string? oldValue, string newValue)
    {
        if (_suppressPersistence)
        {
            return;
        }

        if (!CanEditRunConfiguration)
        {
            RestorePropertyWithoutPersistence(() => AlternateOutputDir = oldValue ?? string.Empty);
            return;
        }

        var normalized = NormalizeOptionalText(newValue);
        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistActiveGameSettingsAsync(
            current => current with { AlternateOutputDir = normalized },
            notifyPathsOrBackup: true));
    }

    partial void OnAlternateOutputZipChanged(bool oldValue, bool newValue)
    {
        if (_suppressPersistence)
        {
            return;
        }

        if (!CanEditRunConfiguration)
        {
            RestorePropertyWithoutPersistence(() => AlternateOutputZip = oldValue);
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistActiveGameSettingsAsync(
            current => current with { AlternateOutputZip = newValue },
            notifyPathsOrBackup: true));
    }

    partial void OnCustomLootUserlistPathChanged(string? oldValue, string newValue)
    {
        if (_suppressPersistence)
        {
            return;
        }

        if (!CanEditRunConfiguration)
        {
            RestorePropertyWithoutPersistence(() => CustomLootUserlistPath = oldValue ?? string.Empty);
            return;
        }

        var normalized = NormalizeOptionalText(newValue);
        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistActiveGameSettingsAsync(
            current => current with { CustomLootUserlistPath = normalized },
            notifyPathsOrBackup: false,
            notifyLoot: true));
    }

    [RelayCommand(CanExecute = nameof(CanEditRunConfiguration))]
    private async Task BrowseCustomDataPathAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditRunConfiguration || InteractionService is null)
        {
            return;
        }

        var picked = await InteractionService.PickFolderAsync(
            new SettingsFolderPickerRequest(
                $"Select {SelectedTargetGameLabel} Data/ Folder",
                ResolveDirectoryHint(CustomDataPath)),
            cancellationToken);

        if (!string.IsNullOrWhiteSpace(picked))
        {
            await PersistActiveGameSettingsAsync(
                current => current with
                {
                    CustomDataPath = picked.Trim(),
                    SelectedInstallSource = StoreEdition.Manual
                },
                notifyPathsOrBackup: true,
                cancellationToken: cancellationToken);
        }
    }

    [RelayCommand(CanExecute = nameof(CanClearCustomDataPath))]
    private Task ClearCustomDataPathAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditRunConfiguration)
        {
            return Task.CompletedTask;
        }

        return PersistActiveGameSettingsAsync(
            static current => current with
            {
                CustomDataPath = null,
                SelectedInstallSource = current.SelectedInstallSource == StoreEdition.Manual
                    ? null
                    : current.SelectedInstallSource
            },
            notifyPathsOrBackup: true,
            cancellationToken: cancellationToken);
    }

    private bool CanClearCustomDataPath() => CanEditRunConfiguration && HasCustomDataPath;

    [RelayCommand(CanExecute = nameof(CanEditRunConfiguration))]
    private async Task BrowseCustomPluginsTxtPathAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditRunConfiguration || InteractionService is null)
        {
            return;
        }

        var picked = await InteractionService.PickOpenFileAsync(
            new SettingsOpenFilePickerRequest(
                $"Select {SelectedTargetGameLabel} Plugins.txt",
                "Plugins.txt (*.txt)",
                ["*.txt"],
                ResolveDirectoryHint(CustomPluginsTxtPath)),
            cancellationToken);

        if (!string.IsNullOrWhiteSpace(picked))
        {
            await PersistActiveGameSettingsAsync(
                current => current with { CustomPluginsTxtPath = picked.Trim() },
                notifyPathsOrBackup: true,
                cancellationToken: cancellationToken);
        }
    }

    [RelayCommand(CanExecute = nameof(CanClearCustomPluginsTxtPath))]
    private Task ClearCustomPluginsTxtPathAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditRunConfiguration)
        {
            return Task.CompletedTask;
        }

        return PersistActiveGameSettingsAsync(
            static current => current with { CustomPluginsTxtPath = null },
            notifyPathsOrBackup: true,
            cancellationToken: cancellationToken);
    }

    private bool CanClearCustomPluginsTxtPath() => CanEditRunConfiguration && HasCustomPluginsTxtPath;

    [RelayCommand(CanExecute = nameof(CanEditAlternateOutputOptions))]
    private async Task BrowseAlternateOutputDirAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditRunConfiguration || InteractionService is null)
        {
            return;
        }

        var picked = await InteractionService.PickFolderAsync(
            new SettingsFolderPickerRequest(
                $"Select {SelectedTargetGameLabel} Alternate Output Directory",
                ResolveDirectoryHint(AlternateOutputDir)),
            cancellationToken);

        if (!string.IsNullOrWhiteSpace(picked))
        {
            await PersistActiveGameSettingsAsync(
                current => current with { AlternateOutputDir = picked.Trim() },
                notifyPathsOrBackup: true,
                cancellationToken: cancellationToken);
        }
    }

    [RelayCommand(CanExecute = nameof(CanClearAlternateOutputDir))]
    private Task ClearAlternateOutputDirAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditRunConfiguration)
        {
            return Task.CompletedTask;
        }

        return PersistActiveGameSettingsAsync(
            static current => current with { AlternateOutputDir = null },
            notifyPathsOrBackup: true,
            cancellationToken: cancellationToken);
    }

    private bool CanClearAlternateOutputDir() => CanEditRunConfiguration && HasAlternateOutputDir;

    [RelayCommand(CanExecute = nameof(CanEditRunConfiguration))]
    private async Task BrowseCustomLootUserlistPathAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditRunConfiguration || InteractionService is null)
        {
            return;
        }

        var picked = await InteractionService.PickOpenFileAsync(
            new SettingsOpenFilePickerRequest(
                $"Select {SelectedTargetGameLabel} LOOT userlist.yaml",
                "LOOT Userlist (*.yaml;*.yml)",
                ["*.yaml", "*.yml"],
                ResolveDirectoryHint(CustomLootUserlistPath)),
            cancellationToken);

        if (!string.IsNullOrWhiteSpace(picked))
        {
            await PersistActiveGameSettingsAsync(
                current => current with { CustomLootUserlistPath = picked.Trim() },
                notifyPathsOrBackup: false,
                notifyLoot: true,
                cancellationToken: cancellationToken);
        }
    }

    [RelayCommand(CanExecute = nameof(CanClearCustomLootUserlistPath))]
    private Task ClearCustomLootUserlistPathAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditRunConfiguration)
        {
            return Task.CompletedTask;
        }

        return PersistActiveGameSettingsAsync(
            static current => current with { CustomLootUserlistPath = null },
            notifyPathsOrBackup: false,
            notifyLoot: true,
            cancellationToken: cancellationToken);
    }

    private bool CanClearCustomLootUserlistPath() => CanEditRunConfiguration && HasCustomLootUserlistPath;

    [RelayCommand]
    private void OpenModManagerSetupGuide()
    {
        TryOpenUrl(ModManagerSetupGuideUrl, "MO2/Vortex setup guide");
    }

    // -------------------------------------------------------------------------
    // Section 3: Backups property handlers & commands
    // -------------------------------------------------------------------------

    partial void OnBackupRootOverrideChanged(string? oldValue, string newValue)
    {
        if (_suppressPersistence)
        {
            return;
        }

        if (!CanEditRunConfiguration)
        {
            RestorePropertyWithoutPersistence(() => BackupRootOverride = oldValue ?? string.Empty);
            return;
        }

        var normalized = NormalizeOptionalText(newValue);
        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistGlobalSettingsAsync(
            s => s with { BackupRootOverride = normalized },
            notifyPathsOrBackup: true));
    }

    partial void OnBackupEnabledChanged(bool oldValue, bool newValue)
    {
        if (_suppressPersistence)
        {
            return;
        }

        if (!CanEditRunConfiguration)
        {
            RestorePropertyWithoutPersistence(() => BackupEnabled = oldValue);
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistGlobalSettingsAsync(
            s => s with { BackupEnabled = newValue },
            notifyPathsOrBackup: true));
    }

    partial void OnIsBackupRetentionUnlimitedChanged(bool oldValue, bool newValue)
    {
        if (_suppressPersistence)
        {
            return;
        }

        if (!CanEditRunConfiguration)
        {
            RestorePropertyWithoutPersistence(() => IsBackupRetentionUnlimited = oldValue);
            return;
        }

        var nextRetention = newValue ? (int?)null : Math.Max(1, BackupRetentionCountValue);
        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistGlobalSettingsAsync(
            s => s with { BackupRetentionCount = nextRetention },
            notifyPathsOrBackup: true));
    }

    partial void OnBackupRetentionCountValueChanged(int oldValue, int newValue)
    {
        if (newValue < 1)
        {
            RestorePropertyWithoutPersistence(() => BackupRetentionCountValue = 1);
            newValue = 1;
        }

        if (_suppressPersistence)
        {
            return;
        }

        if (!CanEditRunConfiguration)
        {
            RestorePropertyWithoutPersistence(() => BackupRetentionCountValue = Math.Max(1, oldValue));
            return;
        }

        if (IsBackupRetentionUnlimited)
        {
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistGlobalSettingsAsync(
            s => s with { BackupRetentionCount = newValue },
            notifyPathsOrBackup: true));
    }

    [RelayCommand(CanExecute = nameof(CanEditRunConfiguration))]
    private async Task BrowseBackupRootOverrideAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditRunConfiguration || InteractionService is null)
        {
            return;
        }

        var picked = await InteractionService.PickFolderAsync(
            new SettingsFolderPickerRequest(
                "Select Backup Root Directory",
                ResolveDirectoryHint(BackupRootOverride) ?? ResolveDirectoryHint(EffectiveBackupRootDisplay)),
            cancellationToken);

        if (!string.IsNullOrWhiteSpace(picked))
        {
            await PersistGlobalSettingsAsync(
                s => s with { BackupRootOverride = picked.Trim() },
                notifyPathsOrBackup: true,
                cancellationToken: cancellationToken);
        }
    }

    [RelayCommand(CanExecute = nameof(CanClearBackupRootOverride))]
    private Task ClearBackupRootOverrideAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditRunConfiguration)
        {
            return Task.CompletedTask;
        }

        return PersistGlobalSettingsAsync(
            static s => s with { BackupRootOverride = null },
            notifyPathsOrBackup: true,
            cancellationToken: cancellationToken);
    }

    private bool CanClearBackupRootOverride() => CanEditRunConfiguration && HasBackupRootOverride;

    [RelayCommand(CanExecute = nameof(CanEditBackupRetentionCount))]
    private void IncrementBackupRetention()
    {
        if (!CanEditBackupRetentionCount)
        {
            return;
        }

        BackupRetentionCountValue = Math.Min(999, BackupRetentionCountValue + 1);
    }

    [RelayCommand(CanExecute = nameof(CanDecrementBackupRetention))]
    private void DecrementBackupRetention()
    {
        if (!CanDecrementBackupRetention)
        {
            return;
        }

        BackupRetentionCountValue = Math.Max(1, BackupRetentionCountValue - 1);
    }

    // -------------------------------------------------------------------------
    // Section 4: Execution & LOOT property handlers
    // -------------------------------------------------------------------------

    partial void OnSkipLootVerifiedCleanChanged(bool oldValue, bool newValue)
    {
        if (_suppressPersistence)
        {
            return;
        }

        if (!CanEditRunConfiguration)
        {
            RestorePropertyWithoutPersistence(() => SkipLootVerifiedClean = oldValue);
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistGlobalSettingsAsync(
            s => s with { SkipLootVerifiedClean = newValue },
            notifyPathsOrBackup: false));
    }

    partial void OnStopOnFirstErrorChanged(bool oldValue, bool newValue)
    {
        if (_suppressPersistence)
        {
            return;
        }

        if (!CanEditRunConfiguration)
        {
            RestorePropertyWithoutPersistence(() => StopOnFirstError = oldValue);
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistGlobalSettingsAsync(
            s => s with { StopOnFirstError = newValue },
            notifyPathsOrBackup: false));
    }

    partial void OnLootAutoCheckOnLaunchChanged(bool oldValue, bool newValue)
    {
        if (_suppressPersistence)
        {
            return;
        }

        if (!CanEditRunConfiguration)
        {
            RestorePropertyWithoutPersistence(() => LootAutoCheckOnLaunch = oldValue);
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistGlobalSettingsAsync(
            s => s with { LootAutoCheckOnLaunch = newValue },
            notifyPathsOrBackup: false,
            notifyLoot: true));
    }

    partial void OnEnableLootUserlistChanged(bool oldValue, bool newValue)
    {
        if (_suppressPersistence)
        {
            return;
        }

        if (!CanEditRunConfiguration)
        {
            RestorePropertyWithoutPersistence(() => EnableLootUserlist = oldValue);
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => PersistGlobalSettingsAsync(
            s => s with { EnableLootUserlist = newValue },
            notifyPathsOrBackup: false,
            notifyLoot: true));
    }

    // -------------------------------------------------------------------------
    // Section 5: Diagnostics & Logging property handlers & commands
    // -------------------------------------------------------------------------

    partial void OnVerboseDiagnosticLoggingChanged(bool value)
    {
        if (_suppressPersistence)
        {
            return;
        }

        if (_loggingLevelController is not null)
        {
            _loggingLevelController.VerboseDiagnosticLogging = value;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => _settingsService.UpdateAsync(s => s with { VerboseDiagnosticLogging = value }));
    }

    [RelayCommand(CanExecute = nameof(CanOpenLogsFolder))]
    private void OpenLogsFolder()
    {
        if (_platformShellService is null)
        {
            return;
        }

        try
        {
            _platformShellService.OpenFolder(LogsDirectoryPath);
        }
        catch (Exception ex)
        {
            SetStatusFeedback($"Could not open logs folder: {ex.Message}", isError: true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanExportDiagnosticBundle))]
    private async Task ExportDiagnosticBundleAsync(CancellationToken cancellationToken = default)
    {
        if (_diagnosticBundleService is null || IsExportingDiagnosticBundle || InteractionService is null)
        {
            return;
        }

        IsExportingDiagnosticBundle = true;
        try
        {
            var initialPreview = await _diagnosticBundleService.PreviewBundleAsync(
                BuildDiagnosticBundleRequest(redactPaths: true),
                cancellationToken);

            var isDegraded = _logSinkHealthMonitor?.IsFileSinkDegraded ?? false;
            var degradedReason = _logSinkHealthMonitor?.DegradationReason;

            var dialogVm = new DiagnosticBundleExportDialogViewModel(
                initialPreview,
                isFileSinkDegraded: isDegraded,
                fileSinkDegradedReason: degradedReason,
                refreshPreviewAsync: (redact, ct) =>
                    _diagnosticBundleService.PreviewBundleAsync(BuildDiagnosticBundleRequest(redact), ct));

            var confirmed = await InteractionService.ConfirmDiagnosticBundleExportAsync(dialogVm, cancellationToken);
            if (!confirmed)
            {
                return;
            }

            var destinationPath = await InteractionService.PickSaveFileAsync(
                new SettingsSaveFilePickerRequest(
                    Title: "Export Diagnostic Bundle",
                    SuggestedFileName: dialogVm.SuggestedArchiveFileName,
                    DefaultExtension: ".zip",
                    FileTypeFilterName: "ZIP Archive (*.zip)",
                    FileTypePatterns: ["*.zip"]),
                cancellationToken);

            if (string.IsNullOrWhiteSpace(destinationPath))
            {
                return;
            }

            var result = await _diagnosticBundleService.CreateBundleAsync(
                BuildDiagnosticBundleRequest(dialogVm.RedactPaths),
                destinationPath,
                cancellationToken);

            LastExportedBundlePath = result.ArchiveFilePath;
            var fileName = Path.GetFileName(result.ArchiveFilePath);
            var sizeText = DiagnosticBundleEntryItemViewModel.FormatByteSize(result.ArchiveSizeBytes);
            var fileCountNoun = result.Entries.Count == 1 ? "file" : "files";
            var feedback = $"Diagnostic Bundle exported: {fileName} ({sizeText}, {result.Entries.Count} {fileCountNoun}).";
            if (result.Warnings.Count > 0)
            {
                feedback = $"{feedback} {result.Warnings[0]}";
            }

            SetStatusFeedback(feedback, isError: false);
        }
        catch (OperationCanceledException)
        {
            // Expected on user cancellation.
        }
        catch (Exception ex)
        {
            SetStatusFeedback($"Diagnostic Bundle export failed: {ex.Message}", isError: true);
        }
        finally
        {
            IsExportingDiagnosticBundle = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasLastExportedBundle))]
    private void RevealLastExportedBundle()
    {
        if (string.IsNullOrWhiteSpace(LastExportedBundlePath) || _platformShellService is null)
        {
            return;
        }

        try
        {
            _platformShellService.RevealFileInExplorer(LastExportedBundlePath);
        }
        catch (Exception ex)
        {
            SetStatusFeedback($"Could not reveal Diagnostic Bundle: {ex.Message}", isError: true);
        }
    }

    // -------------------------------------------------------------------------
    // Section 6: About & Licenses / About & Updates handlers & commands
    // -------------------------------------------------------------------------

    partial void OnCheckForAppUpdatesOnLaunchChanged(bool value)
    {
        if (_suppressPersistence)
        {
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => _settingsService.UpdateAsync(s => s with { CheckForAppUpdatesOnLaunch = value }));
    }

    [RelayCommand]
    private void OpenCorrespondingSource()
    {
        TryOpenUrl(CorrespondingSourceUrl, "corresponding source release tag");
    }

    [RelayCommand]
    private Task ViewLicenseAsync(CancellationToken cancellationToken = default)
        => ShowBundledLegalDocumentAsync(
            fileName: "LICENSE",
            documentTitle: "AutoQACNative License (GPL-3.0-only)",
            fallbackExplanation:
                "The local LICENSE file was not found next to AutoQACNative.exe (for example, in a local development build before release packaging). " +
                "AutoQACNative is licensed under the GNU General Public License v3.0 only (GPL-3.0-only). " +
                "Official release archives include LICENSE alongside AutoQACNative.exe, and the full text is always available at the corresponding-source GitHub Release tag.",
            cancellationToken);

    [RelayCommand]
    private Task ViewThirdPartyNoticesAsync(CancellationToken cancellationToken = default)
        => ShowBundledLegalDocumentAsync(
            fileName: "THIRD-PARTY-NOTICES.txt",
            documentTitle: "Third-Party Notices",
            fallbackExplanation:
                "THIRD-PARTY-NOTICES.txt was not found next to AutoQACNative.exe. " +
                "In official CI releases, this file is deterministically generated from the resolved runtime dependency graph covering direct/transitive NuGet packages (MIT/Apache-2.0/BSD), the .NET 10 runtime notice, and bundled CC0-1.0 LOOT masterlist snapshots.",
            cancellationToken);

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private async Task CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        var handler = _updateCheckHandler;
        if (handler is null || IsCheckingForUpdates)
        {
            return;
        }

        IsCheckingForUpdates = true;
        UpdateCheckStatus = SettingsUpdateCheckStatus.Checking;
        UpdateCheckStatusMessage = "Checking GitHub Releases for updates…";

        try
        {
            var outcome = await handler.CheckForUpdatesAsync(cancellationToken);
            ApplyUpdateCheckOutcome(outcome);
            UpdateCheckCompleted?.Invoke(this, outcome);
        }
        catch (OperationCanceledException)
        {
            UpdateCheckStatus = SettingsUpdateCheckStatus.Idle;
            UpdateCheckStatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            var errorOutcome = SettingsUpdateCheckOutcome.Error($"Update check failed: {ex.Message}");
            ApplyUpdateCheckOutcome(errorOutcome);
            UpdateCheckCompleted?.Invoke(this, errorOutcome);
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasAvailableUpdate))]
    private void OpenAvailableUpdateRelease()
    {
        if (AvailableUpdate is { } update)
        {
            TryOpenUrl(update.ReleaseUrl, $"release page for v{update.Version.Trim().TrimStart('v', 'V')}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanDismissAvailableUpdate))]
    private async Task DismissAvailableUpdateAsync(CancellationToken cancellationToken = default)
    {
        if (AvailableUpdate is not { } update)
        {
            return;
        }

        var normalizedVersion = update.Version.Trim().TrimStart('v', 'V');
        var handledByChecker = _updateCheckHandler is not null
            && await _updateCheckHandler.TryDismissVersionAsync(normalizedVersion, cancellationToken);
        if (!handledByChecker)
        {
            await _settingsService.UpdateAsync(
                s => s with { DismissedUpdateVersion = normalizedVersion },
                cancellationToken);
        }

        IsAvailableUpdateDismissed = true;
        UpdateDismissed?.Invoke(this, normalizedVersion);
    }

    [RelayCommand]
    private void DismissStatusFeedback()
    {
        IsStatusFeedbackError = false;
        StatusFeedbackMessage = null;
    }

    // -------------------------------------------------------------------------
    // Internal helpers
    // -------------------------------------------------------------------------

    private string SelectedTargetGameLabel => SelectedTargetGame?.DisplayName ?? "Target Game";

    private TargetGame GetEditingTargetGame()
        => SelectedTargetGame?.Game ?? ActiveGame ?? _settingsService.Current.LastSelectedGame;

    private DiagnosticBundleRequest BuildDiagnosticBundleRequest(bool redactPaths)
    {
        var targetGame = _diagnosticTargetGame
            ?? ActiveGame
            ?? SelectedTargetGame?.Game
            ?? _settingsService.Current.LastSelectedGame;

        return new DiagnosticBundleRequest
        {
            TargetGame = targetGame,
            RedactPaths = redactPaths,
            AppVersion = AppVersionCore,
            GameEnvironment = _diagnosticGameEnvironment,
            LootSnapshot = _diagnosticLootSnapshot,
            EngineOptions = _diagnosticEngineOptions
        };
    }

    private async Task ShowBundledLegalDocumentAsync(
        string fileName,
        string documentTitle,
        string fallbackExplanation,
        CancellationToken cancellationToken)
    {
        // Strictly resolve bundled assets from AppBaseDirectory (never Environment.CurrentDirectory per #15).
        var baseDirectory = _appPaths?.AppBaseDirectory ?? AppContext.BaseDirectory;
        var expectedPath = Path.Combine(baseDirectory, fileName);

        bool fileExists;
        string content;

        if (File.Exists(expectedPath))
        {
            try
            {
                content = await File.ReadAllTextAsync(expectedPath, cancellationToken);
                fileExists = true;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                fileExists = false;
                content = $"Could not read {fileName} at '{expectedPath}': {ex.Message}{Environment.NewLine}{Environment.NewLine}{fallbackExplanation}";
            }
        }
        else
        {
            fileExists = false;
            content = $"{fallbackExplanation}{Environment.NewLine}{Environment.NewLine}Expected path: {expectedPath}{Environment.NewLine}Corresponding source: {CorrespondingSourceUrl.AbsoluteUri}";
        }

        if (InteractionService is null)
        {
            if (fileExists && _platformShellService is not null)
            {
                try
                {
                    _platformShellService.OpenFile(expectedPath);
                }
                catch (Exception ex)
                {
                    SetStatusFeedback($"Could not open {fileName}: {ex.Message}", isError: true);
                }
            }
            else
            {
                SetStatusFeedback($"{fileName} is not present at '{expectedPath}'.", isError: false);
            }

            return;
        }

        var dialogVm = new SettingsLicenseViewerDialogViewModel(
            documentTitle: documentTitle,
            expectedFilePath: expectedPath,
            content: content,
            fileExistsOnDisk: fileExists,
            fallbackUrl: CorrespondingSourceUrl,
            fallbackLinkLabel: $"Open {CorrespondingSourceTag} on GitHub",
            openFileExternally: _platformShellService is not null ? _platformShellService.OpenFile : null,
            openFallbackUrl: _platformShellService is not null ? _platformShellService.OpenUrl : null,
            copyTextAsync: InteractionService.CopyTextAsync);

        await InteractionService.ShowLicenseDocumentAsync(dialogVm, cancellationToken);
    }

    private void ApplyUpdateCheckOutcome(SettingsUpdateCheckOutcome outcome)
    {
        UpdateCheckStatus = outcome.Status;
        UpdateCheckStatusMessage = outcome.Message;

        if (outcome.Status == SettingsUpdateCheckStatus.UpdateAvailable
            && !string.IsNullOrWhiteSpace(outcome.LatestVersion)
            && outcome.ReleaseUrl is not null)
        {
            var notification = new AppUpdateNotification(outcome.LatestVersion, outcome.ReleaseUrl, outcome.Summary);
            AvailableUpdate = notification;
            IsAvailableUpdateDismissed = IsVersionDismissed(notification.Version, _settingsService.Current.DismissedUpdateVersion);
        }
        else if (outcome.Status == SettingsUpdateCheckStatus.UpToDate)
        {
            AvailableUpdate = null;
            IsAvailableUpdateDismissed = false;
        }

        if (!string.IsNullOrWhiteSpace(outcome.Message))
        {
            _uiaAnnouncements?.AnnouncePolite(outcome.Message, category: "settings-update-check", bypassThrottle: true);
        }
    }

    private void LoadGameSettings(AppSettings settings, TargetGame targetGame)
    {
        _suppressPersistence = true;
        try
        {
            ApplyGameSettingsFields(settings.Normalize().GetGameSettings(targetGame));
        }
        finally
        {
            _suppressPersistence = false;
        }
    }

    private void ApplyGameSettingsFields(TargetGameSettings gameSettings)
    {
        CustomDataPath = gameSettings.CustomDataPath ?? string.Empty;
        CustomPluginsTxtPath = gameSettings.CustomPluginsTxtPath ?? string.Empty;
        AlternateOutputEnabled = gameSettings.AlternateOutputEnabled;
        AlternateOutputDir = gameSettings.AlternateOutputDir ?? string.Empty;
        AlternateOutputZip = gameSettings.AlternateOutputZip;
        CustomLootUserlistPath = gameSettings.CustomLootUserlistPath ?? string.Empty;
    }

    private void SelectTargetGameInternal(TargetGame targetGame)
    {
        var option = AvailableTargetGames.FirstOrDefault(g => g.Game == targetGame)
            ?? (AvailableTargetGames.Count > 0 ? AvailableTargetGames[0] : null);

        var previousSuppress = _suppressPersistence;
        _suppressPersistence = true;
        try
        {
            SelectedTargetGame = option;
        }
        finally
        {
            _suppressPersistence = previousSuppress;
        }
    }

    private async Task PersistUiUpdateAsync(Func<UiPreferences, UiPreferences> updater)
    {
        var updated = await _settingsService.UpdateAsync(s => s with { Ui = updater(s.Ui) });
        _themeService?.ApplyPreferences(updated.Ui);
        AppearancePreferencesChanged?.Invoke(this, updated.Ui);
    }

    private async Task PersistActiveGameSettingsAsync(
        Func<TargetGameSettings, TargetGameSettings> updater,
        bool notifyPathsOrBackup,
        bool notifyLoot = false,
        CancellationToken cancellationToken = default)
    {
        var game = GetEditingTargetGame();
        var updated = await _settingsService.UpdateAsync(
            s => s.WithGameSettings(game, updater(s.GetGameSettings(game))),
            cancellationToken);

        LoadGameSettings(updated, game);
        ValidateAlternateOutput();
        EvaluateBackupRootSafety();

        if (notifyPathsOrBackup)
        {
            PathsOrBackupSettingsChanged?.Invoke(this, EventArgs.Empty);
        }

        if (notifyLoot)
        {
            LootSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task PersistGlobalSettingsAsync(
        Func<AppSettings, AppSettings> updater,
        bool notifyPathsOrBackup,
        bool notifyLoot = false,
        CancellationToken cancellationToken = default)
    {
        var updated = await _settingsService.UpdateAsync(updater, cancellationToken);
        LoadFromSettings(updated);

        if (notifyPathsOrBackup)
        {
            PathsOrBackupSettingsChanged?.Invoke(this, EventArgs.Empty);
        }

        if (notifyLoot)
        {
            LootSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ValidateAlternateOutput()
    {
        if (!AlternateOutputEnabled)
        {
            AlternateOutputValidationError = null;
            return;
        }

        if (string.IsNullOrWhiteSpace(AlternateOutputDir))
        {
            AlternateOutputValidationError = "Choose an Alternate Output Directory outside Data/.";
            return;
        }

        var effectiveDataDir = ResolveEffectiveDataDirectoryForValidation();
        if (string.IsNullOrWhiteSpace(effectiveDataDir))
        {
            AlternateOutputValidationError = null;
            return;
        }

        if (_alternateOutputService is not null)
        {
            var result = _alternateOutputService.ValidateOutputDirectory(effectiveDataDir, AlternateOutputDir);
            AlternateOutputValidationError = result.IsValid ? null : result.ErrorMessage;
            return;
        }

        AlternateOutputValidationError = IsSameOrInsideDirectory(AlternateOutputDir, effectiveDataDir)
            ? "Alternate Output Directory must be outside the active Data/ folder."
            : null;
    }

    private void EvaluateBackupRootSafety()
    {
        var effectiveDataDir = ResolveEffectiveDataDirectoryForValidation();
        if (string.IsNullOrWhiteSpace(effectiveDataDir))
        {
            IsBackupRootInsideDataWarning = false;
            return;
        }

        var overridePath = NormalizeOptionalText(BackupRootOverride);
        if (_backupService is not null)
        {
            IsBackupRootInsideDataWarning = _backupService.IsBackupRootInsideDataDirectory(effectiveDataDir, overridePath);
            return;
        }

        var effectiveRoot = overridePath ?? _appPaths?.BackupsDirectory;
        IsBackupRootInsideDataWarning = !string.IsNullOrWhiteSpace(effectiveRoot)
            && IsSameOrInsideDirectory(effectiveRoot, effectiveDataDir);
    }

    private string? ResolveEffectiveDataDirectoryForValidation()
    {
        if (!string.IsNullOrWhiteSpace(CustomDataPath))
        {
            return CustomDataPath;
        }

        var editingGame = GetEditingTargetGame();
        if (ActiveGame == editingGame && !string.IsNullOrWhiteSpace(ActiveDataDirectory))
        {
            return ActiveDataDirectory;
        }

        return null;
    }

    private void NotifyRunConfigurationCommandsCanExecuteChanged()
    {
        BrowseCustomDataPathCommand.NotifyCanExecuteChanged();
        ClearCustomDataPathCommand.NotifyCanExecuteChanged();
        BrowseCustomPluginsTxtPathCommand.NotifyCanExecuteChanged();
        ClearCustomPluginsTxtPathCommand.NotifyCanExecuteChanged();
        BrowseAlternateOutputDirCommand.NotifyCanExecuteChanged();
        ClearAlternateOutputDirCommand.NotifyCanExecuteChanged();
        BrowseCustomLootUserlistPathCommand.NotifyCanExecuteChanged();
        ClearCustomLootUserlistPathCommand.NotifyCanExecuteChanged();
        BrowseBackupRootOverrideCommand.NotifyCanExecuteChanged();
        ClearBackupRootOverrideCommand.NotifyCanExecuteChanged();
        IncrementBackupRetentionCommand.NotifyCanExecuteChanged();
        DecrementBackupRetentionCommand.NotifyCanExecuteChanged();
    }

    private void RestorePropertyWithoutPersistence(Action restoreAction)
    {
        _suppressPersistence = true;
        try
        {
            restoreAction();
        }
        finally
        {
            _suppressPersistence = false;
        }
    }

    private void TryOpenUrl(Uri url, string label)
    {
        if (_platformShellService is null)
        {
            SetStatusFeedback($"Unable to open {label}: platform shell service is unavailable.", isError: true);
            return;
        }

        try
        {
            _platformShellService.OpenUrl(url);
        }
        catch (Exception ex)
        {
            SetStatusFeedback($"Could not open {label}: {ex.Message}", isError: true);
        }
    }

    private void SetStatusFeedback(string message, bool isError)
    {
        IsStatusFeedbackError = isError;
        StatusFeedbackMessage = message;
        _uiaAnnouncements?.AnnouncePolite(message, category: "settings-action", bypassThrottle: true);
    }

    private static (string SemVerCore, string? BuildMetadata) ResolveAppVersionMetadata(
        string? versionOverride,
        string? informationalVersionOverride)
    {
        var assembly = typeof(SettingsViewModel).Assembly;
        var infoVersion = !string.IsNullOrWhiteSpace(informationalVersionOverride)
            ? informationalVersionOverride.Trim()
            : assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Trim();

        string? buildMetadata = null;
        string? infoCore = null;
        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            var plusIndex = infoVersion.IndexOf('+');
            if (plusIndex >= 0)
            {
                infoCore = infoVersion[..plusIndex].Trim().TrimStart('v', 'V');
                buildMetadata = infoVersion[(plusIndex + 1)..].Trim();
            }
            else
            {
                infoCore = infoVersion.TrimStart('v', 'V');
            }
        }

        string semVerCore;
        if (!string.IsNullOrWhiteSpace(versionOverride))
        {
            var trimmed = versionOverride.Trim().TrimStart('v', 'V');
            var plusIdx = trimmed.IndexOf('+');
            if (plusIdx >= 0)
            {
                semVerCore = trimmed[..plusIdx].Trim();
                buildMetadata ??= trimmed[(plusIdx + 1)..].Trim();
            }
            else
            {
                semVerCore = trimmed;
            }
        }
        else if (!string.IsNullOrWhiteSpace(infoCore))
        {
            semVerCore = infoCore;
        }
        else
        {
            var asmVersion = assembly.GetName().Version;
            semVerCore = asmVersion is not null
                ? $"{asmVersion.Major}.{asmVersion.Minor}.{Math.Max(0, asmVersion.Build)}"
                : "0.0.0";
        }

        return (semVerCore, buildMetadata);
    }

    private static string FormatShortBuildMetadata(string metadata)
    {
        var trimmed = metadata.Trim();
        return trimmed.Length > 12 ? trimmed[..7] : trimmed;
    }

    private static bool IsVersionDismissed(string candidateVersion, string? dismissedVersion)
        => !string.IsNullOrWhiteSpace(dismissedVersion)
            && string.Equals(
                dismissedVersion.Trim().TrimStart('v', 'V'),
                candidateVersion.Trim().TrimStart('v', 'V'),
                StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<SettingsTargetGameOption> BuildTargetGameOptions(IGameRegistry? registry)
    {
        if (registry is { Descriptors.Count: > 0 })
        {
            return registry.Descriptors
                .Select(static d => new SettingsTargetGameOption(d.Game, d.DisplayName))
                .ToArray();
        }

        return
        [
            new SettingsTargetGameOption(TargetGame.SkyrimSE, "Skyrim SE/AE"),
            new SettingsTargetGameOption(TargetGame.Fallout4, "Fallout 4")
        ];
    }

    private static string? NormalizeOptionalText(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? ResolveDirectoryHint(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var trimmed = path.Trim();
        if (Directory.Exists(trimmed))
        {
            return trimmed;
        }

        var parent = Path.GetDirectoryName(trimmed);
        return !string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent) ? parent : null;
    }

    private static bool IsSameOrInsideDirectory(string candidatePath, string parentDirectory)
    {
        var normalizedCandidate = TryNormalizeDirectoryPath(candidatePath);
        var normalizedParent = TryNormalizeDirectoryPath(parentDirectory);
        if (normalizedCandidate is null || normalizedParent is null)
        {
            return false;
        }

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (string.Equals(normalizedCandidate, normalizedParent, comparison))
        {
            return true;
        }

        var prefix = normalizedParent.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedParent
            : normalizedParent + Path.DirectorySeparatorChar;
        return normalizedCandidate.StartsWith(prefix, comparison);
    }

    private static string? TryNormalizeDirectoryPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var full = Path.GetFullPath(path.Trim());
            var root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root)
                && string.Equals(full, root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                return full;
            }

            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return null;
        }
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

        if (_loggingLevelController is not null)
        {
            _loggingLevelController.VerboseDiagnosticLoggingChanged -= OnExternalVerboseLoggingChanged;
        }
    }

    private void OnExternalVerboseLoggingChanged(object? sender, bool isVerbose)
    {
        DispatchToUi(() =>
        {
            if (_disposed || VerboseDiagnosticLogging == isVerbose)
            {
                return;
            }

            RestorePropertyWithoutPersistence(() => VerboseDiagnosticLogging = isVerbose);
        });
    }

    private void OnThemeServiceChanged(object? sender, ThemeStateSnapshot state)
    {
        DispatchToUi(() =>
        {
            if (!_disposed)
            {
                UpdatePlatformBackdropCapabilities(state.IsHighContrastActive, state.IsMicaSupportedOnPlatform);
            }
        });
    }

    private void DispatchToUi(Action action)
    {
        if (_uiDispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _uiDispatcher.Post(action, DispatcherPriority.Normal);
        }
    }

    protected override void OnEmptyStateAction()
    {
        ViewModelTaskHelpers.FireAndForgetSafe(ResetWindowLayoutAsync);
    }
}
