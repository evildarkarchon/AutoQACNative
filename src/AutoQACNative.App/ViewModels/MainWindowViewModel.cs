using System.ComponentModel;
using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Execution;
using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.App.Windowing;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Logging;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;

namespace AutoQACNative.App.ViewModels;

/// <summary>
/// Event arguments emitted when a finished or cancelled run auto-switches to the Report view.
/// </summary>
public sealed class AutoSwitchReportEventArgs(bool shouldMoveFocus) : EventArgs
{
    /// <summary>
    /// True when focus should move to the Report heading/summary container; false when a modal
    /// dialog (such as the active-run close guard) is open so focus is not stolen from the modal.
    /// </summary>
    public bool ShouldMoveFocus { get; } = shouldMoveFocus;
}

/// <summary>
/// Root Split Workbench ViewModel for the Avalonia 12 desktop shell.
/// Coordinates the 5 NavigationView pages, persistent Environment &amp; Action Ribbon,
/// Safety Banners, Quiet Left-Rail Footer, Live Log Drawer, responsive collapse thresholds,
/// 32-DIP title bar text, active-run edit locking, UIA announcements, and close-guard /
/// atomic commit window delegation via <see cref="IActiveRunCloseGuard"/>.
/// Consumes only Mutagen-free Core contracts.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    public const double CompactRailBreakpointWidth = 1100.0;
    public const double CollapseInspectorBreakpointWidth = 1024.0;
    private const long DiskSpaceFloorBytes = 64L * 1024 * 1024;

    private readonly ISettingsService _settingsService;
    private readonly ISkipListService _skipListService;
    private readonly IActiveRunCloseGuard _closeGuard;
    private readonly IUiaAnnouncementService _uiaAnnouncements;
    private readonly IReducedMotionService? _reducedMotionService;
    private readonly ICleaningEngine? _cleaningEngine;
    private readonly IReportHistoryService? _reportHistoryService;
    private readonly CleaningEngineOptions? _cleaningEngineOptions;
    private readonly IAppUpdateChecker? _appUpdateChecker;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly TimeProvider _timeProvider;
    private readonly PageViewModelBase[] _allPages;
    private readonly Dictionary<PluginKey, PluginCleaningResult> _completedResultsDuringRun = new();

    private IDisposable? _activeRunGuardHandle;
    private IDisposable? _atomicCommitGuardHandle;
    private CancellationTokenSource? _activeRunCts;
    private CancellationTokenSource? _queueLoadCts;
    private CancellationTokenSource? _reportHistoryLoadCts;
    private CancellationTokenSource? _backupsLoadCts;
    private CancellationTokenSource? _lootLoadCts;
    private CancellationTokenSource? _launchUpdateCheckCts;
    private (TargetGame? Game, string? DataDirectory, string? PluginsTxtPath) _loadedQueueContext;
    private (TargetGame? Game, string? DataDirectory, string? BackupRootOverride) _loadedBackupsContext;
    private (PluginKey Plugin, CleaningPhase Phase, int? PassNumber, bool IsNonCancellable)? _lastAnnouncedPhaseState;
    private string? _lastBackupRootOverride;
    private string _lastAssertiveBannerText = string.Empty;
    private bool _disposed;

    [ActivatorUtilitiesConstructor]
    public MainWindowViewModel(
        IGameRegistry gameRegistry,
        ISettingsService settingsService,
        LaunchOptions launchOptions,
        IGameDiscoveryService gameDiscoveryService,
        ISkipListService skipListService,
        ILootMetadataService lootMetadataService,
        IAlternateOutputService alternateOutputService,
        IDiskSpaceProbe diskSpaceProbe,
        IPlatformShellService platformShellService,
        IThemeService themeService,
        IActiveRunCloseGuard activeRunCloseGuard,
        IUiaAnnouncementService uiaAnnouncementService,
        IReducedMotionService reducedMotionService,
        ILogRingBuffer logRingBuffer,
        ILogSinkHealthMonitor logSinkHealthMonitor,
        IAppPaths appPaths,
        CleanViewModel? cleanPage = null,
        ICleaningEngine? cleaningEngine = null,
        ILoadOrderResolver? loadOrderResolver = null,
        ICleaningQueueSorter? cleaningQueueSorter = null,
        IReportHistoryService? reportHistoryService = null,
        IUiDispatcher? uiDispatcher = null,
        ReportViewModel? reportPage = null,
        LiveLogDrawerViewModel? liveLogDrawer = null,
        IBackupService? backupService = null,
        IDiagnosticBundleService? diagnosticBundleService = null,
        CleaningEngineOptions? cleaningEngineOptions = null,
        BackupsViewModel? backupsPage = null,
        SkipListViewModel? skipListPage = null,
        SettingsViewModel? settingsPage = null,
        IAppUpdateChecker? appUpdateChecker = null,
        ILoggingLevelController? loggingLevelController = null)
        : this(
            gameRegistry,
            settingsService,
            launchOptions,
            gameDiscoveryService,
            skipListService,
            lootMetadataService,
            alternateOutputService,
            diskSpaceProbe,
            platformShellService,
            themeService,
            activeRunCloseGuard,
            uiaAnnouncementService,
            reducedMotionService,
            logRingBuffer,
            logSinkHealthMonitor,
            appPaths,
            timeProvider: null,
            cleanPage: cleanPage,
            cleaningEngine: cleaningEngine,
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: cleaningQueueSorter,
            reportHistoryService: reportHistoryService,
            uiDispatcher: uiDispatcher,
            reportPage: reportPage,
            liveLogDrawer: liveLogDrawer,
            backupService: backupService,
            diagnosticBundleService: diagnosticBundleService,
            cleaningEngineOptions: cleaningEngineOptions,
            backupsPage: backupsPage,
            skipListPage: skipListPage,
            settingsPage: settingsPage,
            appUpdateChecker: appUpdateChecker,
            loggingLevelController: loggingLevelController)
    {
    }

    public MainWindowViewModel(
        IGameRegistry gameRegistry,
        ISettingsService settingsService,
        LaunchOptions launchOptions,
        IGameDiscoveryService gameDiscoveryService,
        ISkipListService skipListService,
        ILootMetadataService lootMetadataService,
        IAlternateOutputService alternateOutputService,
        IDiskSpaceProbe diskSpaceProbe,
        IPlatformShellService platformShellService)
        : this(
            gameRegistry,
            settingsService,
            launchOptions,
            gameDiscoveryService,
            skipListService,
            lootMetadataService,
            alternateOutputService,
            diskSpaceProbe,
            platformShellService,
            themeService: null,
            activeRunCloseGuard: new ActiveRunCloseGuard(),
            uiaAnnouncementService: new UiaAnnouncementService(),
            reducedMotionService: null,
            logRingBuffer: null,
            logSinkHealthMonitor: null,
            appPaths: null,
            timeProvider: null,
            cleanPage: null,
            cleaningEngine: null,
            loadOrderResolver: null,
            cleaningQueueSorter: null,
            reportHistoryService: null,
            uiDispatcher: null,
            reportPage: null,
            liveLogDrawer: null,
            backupService: null,
            diagnosticBundleService: null,
            cleaningEngineOptions: null,
            backupsPage: null,
            skipListPage: null,
            settingsPage: null,
            appUpdateChecker: null,
            loggingLevelController: null)
    {
    }

    internal MainWindowViewModel(
        IGameRegistry gameRegistry,
        ISettingsService settingsService,
        LaunchOptions launchOptions,
        IGameDiscoveryService gameDiscoveryService,
        ISkipListService skipListService,
        ILootMetadataService lootMetadataService,
        IAlternateOutputService alternateOutputService,
        IDiskSpaceProbe diskSpaceProbe,
        IPlatformShellService platformShellService,
        IThemeService? themeService,
        IActiveRunCloseGuard activeRunCloseGuard,
        IUiaAnnouncementService uiaAnnouncementService,
        IReducedMotionService? reducedMotionService,
        ILogRingBuffer? logRingBuffer,
        ILogSinkHealthMonitor? logSinkHealthMonitor,
        IAppPaths? appPaths,
        TimeProvider? timeProvider = null,
        CleanViewModel? cleanPage = null,
        ICleaningEngine? cleaningEngine = null,
        ILoadOrderResolver? loadOrderResolver = null,
        ICleaningQueueSorter? cleaningQueueSorter = null,
        IReportHistoryService? reportHistoryService = null,
        IUiDispatcher? uiDispatcher = null,
        ReportViewModel? reportPage = null,
        LiveLogDrawerViewModel? liveLogDrawer = null,
        IBackupService? backupService = null,
        IDiagnosticBundleService? diagnosticBundleService = null,
        CleaningEngineOptions? cleaningEngineOptions = null,
        BackupsViewModel? backupsPage = null,
        SkipListViewModel? skipListPage = null,
        SettingsViewModel? settingsPage = null,
        IAppUpdateChecker? appUpdateChecker = null,
        ILoggingLevelController? loggingLevelController = null)
    {
        ArgumentNullException.ThrowIfNull(gameRegistry);
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        ArgumentNullException.ThrowIfNull(launchOptions);
        ArgumentNullException.ThrowIfNull(gameDiscoveryService);
        _skipListService = skipListService ?? throw new ArgumentNullException(nameof(skipListService));
        ArgumentNullException.ThrowIfNull(lootMetadataService);
        ArgumentNullException.ThrowIfNull(alternateOutputService);
        ArgumentNullException.ThrowIfNull(diskSpaceProbe);
        ArgumentNullException.ThrowIfNull(platformShellService);
        _closeGuard = activeRunCloseGuard ?? throw new ArgumentNullException(nameof(activeRunCloseGuard));
        _uiaAnnouncements = uiaAnnouncementService ?? throw new ArgumentNullException(nameof(uiaAnnouncementService));
        _reducedMotionService = reducedMotionService;
        _cleaningEngine = cleaningEngine;
        _reportHistoryService = reportHistoryService;
        _cleaningEngineOptions = cleaningEngineOptions;
        _appUpdateChecker = appUpdateChecker;
        _uiDispatcher = uiDispatcher ?? AvaloniaUiDispatcher.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _lastBackupRootOverride = _settingsService.Current.BackupRootOverride;

        CleanPage = cleanPage ?? new CleanViewModel(
            loadOrderResolver,
            cleaningQueueSorter,
            _skipListService,
            lootMetadataService,
            _settingsService,
            _uiaAnnouncements);
        ReportPage = reportPage ?? new ReportViewModel(
            reportHistoryService: _reportHistoryService,
            backupService: backupService,
            platformShellService: platformShellService,
            settingsService: _settingsService,
            uiaAnnouncementService: _uiaAnnouncements);
        BackupsPage = backupsPage ?? new BackupsViewModel(
            backupService: backupService,
            platformShellService: platformShellService,
            settingsService: _settingsService,
            uiaAnnouncementService: _uiaAnnouncements);
        SkipListPage = skipListPage ?? new SkipListViewModel(
            skipListService: _skipListService,
            platformShellService: platformShellService,
            uiaAnnouncementService: _uiaAnnouncements);

        var updateCheckHandler = _appUpdateChecker is not null
            ? new AppUpdateCheckHandlerAdapter(_appUpdateChecker)
            : null;
        SettingsPage = settingsPage ?? new SettingsViewModel(
            _settingsService,
            themeService: themeService,
            gameRegistry: gameRegistry,
            loggingLevelController: loggingLevelController,
            appPaths: appPaths,
            platformShellService: platformShellService,
            diagnosticBundleService: diagnosticBundleService,
            logSinkHealthMonitor: logSinkHealthMonitor,
            alternateOutputService: alternateOutputService,
            backupService: backupService,
            uiaAnnouncementService: _uiaAnnouncements,
            interactionService: null,
            updateCheckHandler: updateCheckHandler,
            uiDispatcher: _uiDispatcher);
        if (SettingsPage.UpdateCheckHandler is null && updateCheckHandler is not null)
        {
            SettingsPage.UpdateCheckHandler = updateCheckHandler;
        }

        _allPages = [CleanPage, ReportPage, BackupsPage, SkipListPage, SettingsPage];

        EnvironmentRibbon = new EnvironmentRibbonViewModel(
            gameRegistry,
            _settingsService,
            gameDiscoveryService,
            alternateOutputService,
            launchOptions);

        SafetyBanners = new SafetyBannerViewModel(
            _settingsService,
            _skipListService,
            diskSpaceProbe,
            platformShellService);

        QuietFooter = new QuietFooterViewModel(
            lootMetadataService,
            _settingsService,
            platformShellService,
            timeProvider,
            _appUpdateChecker);

        if (liveLogDrawer is not null)
        {
            LiveLogDrawer = liveLogDrawer;
            LiveLogDrawer.PropertyChanged += OnLiveLogDrawerPropertyChanged;
        }
        else if (logRingBuffer is not null && logSinkHealthMonitor is not null && appPaths is not null)
        {
            LiveLogDrawer = new LiveLogDrawerViewModel(
                logRingBuffer,
                logSinkHealthMonitor,
                appPaths,
                platformShellService,
                diagnosticBundleService,
                _settingsService,
                _uiaAnnouncements,
                _uiDispatcher);
            LiveLogDrawer.PropertyChanged += OnLiveLogDrawerPropertyChanged;
        }

        // Apply initial UI preferences (log drawer always starts collapsed per #16/#17).
        var uiPrefs = _settingsService.Current.Ui.Normalize();
        CleanPage.ApplyUiPreferences(uiPrefs);
        LogDrawerHeight = uiPrefs.LogDrawerHeight;
        LiveLogDrawer?.ApplyUiPreferences(uiPrefs);
        IsLogDrawerExpanded = false;
        IsReducedMotionEnabled = _reducedMotionService?.IsReducedMotionEnabled ?? false;
        CleanPage.ApplyReducedMotion(IsReducedMotionEnabled);

        // Wire inter-ViewModel synchronization.
        EnvironmentRibbon.GameSelectionChanged += OnRibbonGameSelectionChanged;
        EnvironmentRibbon.EnvironmentChanged += OnRibbonEnvironmentChanged;
        EnvironmentRibbon.OutputSettingsChanged += OnRibbonOutputSettingsChanged;
        EnvironmentRibbon.DryRunRequested += OnRibbonDryRunRequested;
        EnvironmentRibbon.CleanRequested += OnRibbonCleanRequested;
        EnvironmentRibbon.CancelRunRequested += OnRibbonCancelRunRequested;
        SafetyBanners.BannersChanged += OnSafetyBannersChanged;
        SafetyBanners.SkipListRecovered += OnSkipListRecovered;
        QuietFooter.SnapshotChanged += OnQuietFooterSnapshotChanged;
        QuietFooter.AppUpdateDismissed += OnQuietFooterAppUpdateDismissed;
        CleanPage.PropertyChanged += OnCleanPagePropertyChanged;
        CleanPage.QueuePlanChanged += OnCleanQueuePlanChanged;
        CleanPage.RefreshRequested += OnCleanPageRefreshRequested;
        CleanPage.SinglePluginRunRequested += OnCleanPageSinglePluginRunRequested;
        CleanPage.CancelRunRequested += OnCleanPageCancelRunRequested;
        ReportPage.RunLiveCleanWithSameQueueRequested += OnReportRunLiveCleanWithSameQueueRequested;
        ReportPage.BackupRestored += OnReportBackupRestored;
        BackupsPage.BackupsChanged += OnBackupsPageBackupsChanged;
        SkipListPage.SkipListChanged += OnSkipListPageSkipListChanged;
        SettingsPage.PathsOrBackupSettingsChanged += OnSettingsPathsOrBackupSettingsChanged;
        SettingsPage.LootSettingsChanged += OnSettingsLootSettingsChanged;
        SettingsPage.UpdateCheckCompleted += OnSettingsUpdateCheckCompleted;
        SettingsPage.UpdateDismissed += OnSettingsUpdateDismissed;
        _skipListService.SkipListChanged += OnSkipListChanged;
        _settingsService.SettingsChanged += OnSettingsChanged;

        if (_reducedMotionService is not null)
        {
            _reducedMotionService.ReducedMotionChanged += OnReducedMotionChanged;
        }

        foreach (var page in _allPages)
        {
            page.NavigationRequested += OnPageNavigationRequested;
        }

        _selectedSection = NavigationSection.Clean;
        _currentPageViewModel = CleanPage;
        _loadedQueueContext = GetCurrentQueueContext();
        _loadedBackupsContext = GetCurrentBackupsContext();

        SyncAllForActiveGame(triggerLootLoad: false);
    }

    public string ApplicationTitle => "AutoQACNative";

    public IReadOnlyList<NavigationItemDescriptor> NavigationItems => NavigationItemDescriptor.All;

    public IReadOnlyList<ITargetGameDescriptor> SupportedGames => EnvironmentRibbon.SupportedGames;

    public ITargetGameDescriptor? SelectedGame
    {
        get => EnvironmentRibbon.SelectedGame;
        set => EnvironmentRibbon.SelectedGame = value;
    }

    public EnvironmentRibbonViewModel EnvironmentRibbon { get; }

    public SafetyBannerViewModel SafetyBanners { get; }

    public QuietFooterViewModel QuietFooter { get; }

    public LiveLogDrawerViewModel? LiveLogDrawer { get; }

    public IUiaAnnouncementService UiaAnnouncements => _uiaAnnouncements;

    public IActiveRunCloseGuard ActiveRunCloseGuard => _closeGuard;

    public CleanViewModel CleanPage { get; }

    public ReportViewModel ReportPage { get; }

    public BackupsViewModel BackupsPage { get; }

    public SkipListViewModel SkipListPage { get; }

    public SettingsViewModel SettingsPage { get; }

    [ObservableProperty]
    private NavigationSection _selectedSection = NavigationSection.Clean;

    [ObservableProperty]
    private PageViewModelBase _currentPageViewModel;

    [ObservableProperty]
    private double _viewportWidth = 1200.0;

    [ObservableProperty]
    private bool _isNavigationRailCompact;

    [ObservableProperty]
    private bool _isInspectorCollapsedByWidth;

    [ObservableProperty]
    private bool _isLogDrawerExpanded;

    [ObservableProperty]
    private double _logDrawerHeight = UiPreferences.DefaultLogDrawerHeight;

    [ObservableProperty]
    private bool _isReducedMotionEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditConfiguration))]
    [NotifyPropertyChangedFor(nameof(CanCloseImmediately))]
    [NotifyPropertyChangedFor(nameof(IsCloseConfirmationRequired))]
    [NotifyPropertyChangedFor(nameof(ActiveRunTitleSuffix))]
    [NotifyPropertyChangedFor(nameof(TitleBarDisplayText))]
    [NotifyPropertyChangedFor(nameof(CloseGuardPromptMessage))]
    private bool _isRunActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveRunTitleSuffix))]
    [NotifyPropertyChangedFor(nameof(TitleBarDisplayText))]
    [NotifyPropertyChangedFor(nameof(CloseGuardPromptMessage))]
    private CleaningMode? _activeRunMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveRunTitleSuffix))]
    [NotifyPropertyChangedFor(nameof(TitleBarDisplayText))]
    [NotifyPropertyChangedFor(nameof(CloseGuardPromptMessage))]
    private int _runCurrentPluginIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveRunTitleSuffix))]
    [NotifyPropertyChangedFor(nameof(TitleBarDisplayText))]
    [NotifyPropertyChangedFor(nameof(CloseGuardPromptMessage))]
    private int _runTotalPlugins;

    [ObservableProperty]
    private CleaningPhase? _activeRunPhase;

    [ObservableProperty]
    private string? _activeRunPluginName;

    [ObservableProperty]
    private bool _isCancelRequested;

    [ObservableProperty]
    private bool _isInAtomicCommitWindow;

    public bool CanEditConfiguration => !IsRunActive;

    public bool CanCloseImmediately => !_closeGuard.ShouldInterceptClose();

    public bool IsCloseConfirmationRequired => _closeGuard.ShouldInterceptClose();

    public string ActiveGameTitleSuffix => SelectedGame?.DisplayName ?? string.Empty;

    public string ActiveRunTitleSuffix
    {
        get
        {
            if (!IsRunActive || ActiveRunMode is null)
            {
                return string.Empty;
            }

            return CleaningRunFormatting.FormatWindowTitleLiveSuffix(
                ActiveRunMode.Value,
                RunCurrentPluginIndex,
                RunTotalPlugins);
        }
    }

    /// <summary>
    /// Tracks whether a modal dialog (such as the active-run close guard) is currently open in the host window
    /// so auto-switching to Report does not steal keyboard focus from the modal.
    /// </summary>
    public bool IsModalDialogOpen { get; set; }

    /// <summary>
    /// Most recent live execution task started via ribbon or Clean view run actions.
    /// </summary>
    public Task<CleaningRunReport?>? ActiveRunTask { get; private set; }

    /// <summary>
    /// Non-blocking launch-time notify-only update check task started during <see cref="InitializeAsync"/>.
    /// Exposed for deterministic awaiting in integration tests.
    /// </summary>
    public Task? LaunchUpdateCheckTask { get; private set; }

    public string TitleBarDisplayText
    {
        get
        {
            var gamePart = string.IsNullOrWhiteSpace(ActiveGameTitleSuffix)
                ? ApplicationTitle
                : $"{ApplicationTitle} — {ActiveGameTitleSuffix}";

            return string.IsNullOrWhiteSpace(ActiveRunTitleSuffix)
                ? gamePart
                : $"{gamePart} {ActiveRunTitleSuffix}";
        }
    }

    public string CloseGuardPromptMessage => ActiveRunMode == CleaningMode.DryRun
        ? $"A Dry Run is in progress ({RunCurrentPluginIndex}/{RunTotalPlugins}). Cancel safely and exit?"
        : $"A cleaning run is in progress ({RunCurrentPluginIndex}/{RunTotalPlugins}). Cancel safely and exit?";

    public event EventHandler? RunCancellationRequested;

    public event EventHandler<AutoSwitchReportEventArgs>? AutoSwitchedToReport;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _skipListService.LoadAsync(cancellationToken);
        SyncSafetyAndSkipListState();
        StartLaunchUpdateCheck();
        await QuietFooter.LoadMetadataAsync(cancellationToken);
        SyncDiagnosticContexts();
        await ReloadCleanQueueAsync(preserveQueuedSelection: true, cancellationToken);
        await ReloadReportHistoryAsync(cancellationToken);
        await ReloadBackupsAsync(cancellationToken);
    }

    public Task RefreshCleanQueueAsync(bool preserveQueuedSelection = true, CancellationToken cancellationToken = default)
        => ReloadCleanQueueAsync(preserveQueuedSelection, cancellationToken);

    public Task<CleaningRunReport?> ExecuteQueuedRunAsync(
        CleaningMode mode,
        CancellationToken cancellationToken = default)
    {
        var queuedPlugins = CleanPage.GetQueuedPluginsForExecution();
        return ExecuteRunInternalAsync(
            mode,
            queuedPlugins,
            isSinglePluginQuickRun: false,
            cancellationToken);
    }

    public Task<CleaningRunReport?> ExecuteSinglePluginRunAsync(
        PluginKey plugin,
        CleaningMode mode,
        CancellationToken cancellationToken = default)
    {
        if (plugin.IsNull)
        {
            return Task.FromResult<CleaningRunReport?>(null);
        }

        return ExecuteRunInternalAsync(
            mode,
            [plugin],
            isSinglePluginQuickRun: true,
            cancellationToken);
    }

    public void UpdateViewportWidth(double width)
    {
        if (!double.IsFinite(width) || width <= 0)
        {
            return;
        }

        ViewportWidth = width;
        IsNavigationRailCompact = width < CompactRailBreakpointWidth;
        IsInspectorCollapsedByWidth = width < CollapseInspectorBreakpointWidth;
        CleanPage.ApplyResponsiveInspectorCollapse(IsInspectorCollapsedByWidth);
    }

    public void BeginRun(CleaningMode mode, int totalPlugins, Task? runCompletionTask = null)
    {
        var safeTotal = Math.Max(0, totalPlugins);

        _atomicCommitGuardHandle?.Dispose();
        _atomicCommitGuardHandle = null;
        _activeRunGuardHandle?.Dispose();
        _activeRunGuardHandle = _closeGuard.BeginRun(
            safeTotal,
            isDryRun: mode == CleaningMode.DryRun,
            requestCancel: RequestCancelRun,
            runCompletionTask: runCompletionTask);

        IsRunActive = true;
        ActiveRunMode = mode;
        RunTotalPlugins = safeTotal;
        RunCurrentPluginIndex = safeTotal > 0 ? 1 : 0;
        ActiveRunPhase = CleaningPhase.PreFlight;
        ActiveRunPluginName = null;
        IsCancelRequested = false;
        IsInAtomicCommitWindow = false;
        _lastAnnouncedPhaseState = null;

        _closeGuard.UpdateRunProgress(RunCurrentPluginIndex, RunTotalPlugins, ActiveRunPluginName);
        PropagateRunStateToChildren();

        var modeLabel = CleaningRunFormatting.FormatModeLabel(mode);
        var gameLabel = SelectedGame?.DisplayName ?? "Target Game";
        _uiaAnnouncements.AnnouncePolite(
            $"Started {modeLabel} for {gameLabel} ({safeTotal} Plugins).",
            category: "run-lifecycle",
            bypassThrottle: true);
    }

    public void ApplyProgressEvent(CleaningProgressEvent progressEvent)
    {
        ArgumentNullException.ThrowIfNull(progressEvent);

        if (!IsRunActive)
        {
            return;
        }

        RunTotalPlugins = progressEvent.TotalPlugins;
        ActiveRunPhase = progressEvent.Phase;

        switch (progressEvent)
        {
            case PluginStartedProgressEvent started:
                ActiveRunPluginName = started.Plugin.FileName;
                RunCurrentPluginIndex = ClampProgressIndex(started.PluginIndex + 1, progressEvent.TotalPlugins);
                AnnounceCoarsePhaseTransitionIfChanged(
                    started.Plugin,
                    started.Phase,
                    passNumber: null,
                    started.IsNonCancellable,
                    CleaningRunFormatting.FormatPhaseLabel(started));
                break;
            case PluginPhaseProgressEvent phaseEvent:
                ActiveRunPluginName = phaseEvent.Plugin.FileName;
                RunCurrentPluginIndex = ClampProgressIndex(phaseEvent.PluginIndex + 1, progressEvent.TotalPlugins);
                AnnounceCoarsePhaseTransitionIfChanged(
                    phaseEvent.Plugin,
                    phaseEvent.Phase,
                    phaseEvent.PassNumber,
                    phaseEvent.IsNonCancellable,
                    CleaningRunFormatting.FormatPhaseLabel(phaseEvent));
                break;
            case PluginCompletedProgressEvent completed:
                ActiveRunPluginName = completed.Result.Plugin.FileName;
                RunCurrentPluginIndex = ClampProgressIndex(completed.CompletedPlugins, progressEvent.TotalPlugins);
                _completedResultsDuringRun[completed.Result.Plugin] = completed.Result;
                break;
            case RunCompletedProgressEvent:
                RunCurrentPluginIndex = ClampProgressIndex(progressEvent.CompletedPlugins, progressEvent.TotalPlugins);
                break;
            default:
                if (progressEvent.CompletedPlugins > 0)
                {
                    RunCurrentPluginIndex = ClampProgressIndex(progressEvent.CompletedPlugins, progressEvent.TotalPlugins);
                }
                break;
        }

        _closeGuard.UpdateRunProgress(RunCurrentPluginIndex, RunTotalPlugins, ActiveRunPluginName);

        var inCommitWindow = progressEvent.IsNonCancellable || progressEvent.Phase == CleaningPhase.Committing;
        SetAtomicCommitWindow(inCommitWindow);
        CleanPage.ApplyProgressEvent(progressEvent);
        PropagateRunStateToChildren();
    }

    public void SetAtomicCommitWindow(bool inCommitWindow)
    {
        if (inCommitWindow)
        {
            _atomicCommitGuardHandle ??= _closeGuard.EnterNonCancellableCommitWindow(ActiveRunPluginName);
        }
        else if (_atomicCommitGuardHandle is not null)
        {
            _atomicCommitGuardHandle.Dispose();
            _atomicCommitGuardHandle = null;
        }

        IsInAtomicCommitWindow = _closeGuard.IsInNonCancellableCommit;

        if (IsRunActive)
        {
            EnvironmentRibbon.UpdateRunState(IsRunActive, ActiveRunMode, IsCancelRequested, IsInAtomicCommitWindow);
        }
    }

    /// <summary>
    /// Awaits completion of any active non-cancellable atomic File.Move commit window before the
    /// active-run close guard proceeds with cooperative cancellation and shutdown.
    /// </summary>
    public Task WaitForAtomicCommitWindowAsync(CancellationToken cancellationToken = default)
        => _closeGuard.WaitForNonCancellableCommitToFinishAsync(cancellationToken);

    public void RequestCancelRun()
    {
        if (!IsRunActive || IsCancelRequested)
        {
            return;
        }

        IsCancelRequested = true;
        CleanPage.MarkCancelling();
        PropagateRunStateToChildren();

        try
        {
            _activeRunCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        RunCancellationRequested?.Invoke(this, EventArgs.Empty);

        _uiaAnnouncements.AnnouncePolite(
            "Cancellation requested. Waiting for the next safe checkpoint.",
            category: "run-lifecycle",
            bypassThrottle: true);
    }

    public void CompleteRun(bool autoSwitchToReport = true, bool isModalOpen = false)
        => CompleteRunCore(report: null, autoSwitchToReport, isModalOpen);

    public void CompleteRun(
        CleaningRunReport report,
        bool autoSwitchToReport = true,
        bool isModalOpen = false)
    {
        ArgumentNullException.ThrowIfNull(report);
        CompleteRunCore(report, autoSwitchToReport, isModalOpen);
    }

    private void CompleteRunCore(
        CleaningRunReport? report,
        bool autoSwitchToReport,
        bool isModalOpen)
    {
        var completedMode = report?.Mode ?? ActiveRunMode;

        SetAtomicCommitWindow(false);
        _activeRunGuardHandle?.Dispose();
        _activeRunGuardHandle = null;

        IsRunActive = false;
        ActiveRunMode = null;
        RunCurrentPluginIndex = 0;
        RunTotalPlugins = 0;
        ActiveRunPhase = null;
        ActiveRunPluginName = null;
        IsCancelRequested = false;
        _lastAnnouncedPhaseState = null;

        PropagateRunStateToChildren();

        if (autoSwitchToReport)
        {
            SelectedSection = NavigationSection.Report;
            AutoSwitchedToReport?.Invoke(this, new AutoSwitchReportEventArgs(shouldMoveFocus: !isModalOpen));

            var gameLabel = SelectedGame?.DisplayName ?? "Target Game";
            var summary = report is not null
                ? CleaningRunFormatting.FormatRunOutcomeUiaSummary(report, gameLabel)
                : $"{(completedMode == CleaningMode.DryRun ? "Dry Run" : "Quick Auto Clean")} finished for {gameLabel}. Showing Cleaning Report.";

            if (report is not null && !string.IsNullOrWhiteSpace(report.FatalError))
            {
                _uiaAnnouncements.AnnounceAssertive(
                    summary,
                    category: "run-error");
            }
            else
            {
                _uiaAnnouncements.AnnouncePolite(
                    summary,
                    category: "run-complete",
                    bypassThrottle: true);
            }
        }
    }

    /// <summary>
    /// Hierarchical Esc helper for non-modal shell overlays. Never cancels an active run.
    /// </summary>
    public bool TryDismissOpenPopover()
    {
        if (EnvironmentRibbon.IsOutputPopoverOpen)
        {
            EnvironmentRibbon.CloseOutputPopoverCommand.Execute(null);
            return true;
        }

        return false;
    }

    [RelayCommand]
    public void NavigateToSection(NavigationSection section)
    {
        if (Enum.IsDefined(section))
        {
            SelectedSection = section;
        }
    }

    [RelayCommand]
    private void ToggleLogDrawer()
    {
        IsLogDrawerExpanded = !IsLogDrawerExpanded;
    }

    partial void OnIsLogDrawerExpandedChanged(bool value)
    {
        if (LiveLogDrawer is not null && LiveLogDrawer.IsExpanded != value)
        {
            LiveLogDrawer.IsExpanded = value;
        }
    }

    partial void OnLogDrawerHeightChanged(double value)
    {
        if (LiveLogDrawer is not null && !LiveLogDrawer.DrawerHeight.Equals(value))
        {
            LiveLogDrawer.DrawerHeight = value;
        }
    }

    partial void OnIsReducedMotionEnabledChanged(bool value)
    {
        CleanPage.ApplyReducedMotion(value);
    }

    partial void OnSelectedSectionChanged(NavigationSection value)
    {
        CurrentPageViewModel = value switch
        {
            NavigationSection.Clean => CleanPage,
            NavigationSection.Report => ReportPage,
            NavigationSection.Backups => BackupsPage,
            NavigationSection.SkipList => SkipListPage,
            NavigationSection.Settings => SettingsPage,
            _ => CleanPage
        };
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        EnvironmentRibbon.GameSelectionChanged -= OnRibbonGameSelectionChanged;
        EnvironmentRibbon.EnvironmentChanged -= OnRibbonEnvironmentChanged;
        EnvironmentRibbon.OutputSettingsChanged -= OnRibbonOutputSettingsChanged;
        EnvironmentRibbon.DryRunRequested -= OnRibbonDryRunRequested;
        EnvironmentRibbon.CleanRequested -= OnRibbonCleanRequested;
        EnvironmentRibbon.CancelRunRequested -= OnRibbonCancelRunRequested;
        SafetyBanners.BannersChanged -= OnSafetyBannersChanged;
        SafetyBanners.SkipListRecovered -= OnSkipListRecovered;
        QuietFooter.SnapshotChanged -= OnQuietFooterSnapshotChanged;
        QuietFooter.AppUpdateDismissed -= OnQuietFooterAppUpdateDismissed;
        CleanPage.PropertyChanged -= OnCleanPagePropertyChanged;
        CleanPage.QueuePlanChanged -= OnCleanQueuePlanChanged;
        CleanPage.RefreshRequested -= OnCleanPageRefreshRequested;
        CleanPage.SinglePluginRunRequested -= OnCleanPageSinglePluginRunRequested;
        CleanPage.CancelRunRequested -= OnCleanPageCancelRunRequested;
        ReportPage.RunLiveCleanWithSameQueueRequested -= OnReportRunLiveCleanWithSameQueueRequested;
        ReportPage.BackupRestored -= OnReportBackupRestored;
        BackupsPage.BackupsChanged -= OnBackupsPageBackupsChanged;
        SkipListPage.SkipListChanged -= OnSkipListPageSkipListChanged;
        SettingsPage.PathsOrBackupSettingsChanged -= OnSettingsPathsOrBackupSettingsChanged;
        SettingsPage.LootSettingsChanged -= OnSettingsLootSettingsChanged;
        SettingsPage.UpdateCheckCompleted -= OnSettingsUpdateCheckCompleted;
        SettingsPage.UpdateDismissed -= OnSettingsUpdateDismissed;
        _skipListService.SkipListChanged -= OnSkipListChanged;
        _settingsService.SettingsChanged -= OnSettingsChanged;

        if (_reducedMotionService is not null)
        {
            _reducedMotionService.ReducedMotionChanged -= OnReducedMotionChanged;
        }

        if (LiveLogDrawer is not null)
        {
            LiveLogDrawer.PropertyChanged -= OnLiveLogDrawerPropertyChanged;
            LiveLogDrawer.Dispose();
        }

        SettingsPage.Dispose();

        foreach (var page in _allPages)
        {
            page.NavigationRequested -= OnPageNavigationRequested;
        }

        try
        {
            _activeRunCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        CancelAndDisposeCts(ref _queueLoadCts);
        CancelAndDisposeCts(ref _reportHistoryLoadCts);
        CancelAndDisposeCts(ref _backupsLoadCts);
        CancelAndDisposeCts(ref _lootLoadCts);
        CancelAndDisposeCts(ref _launchUpdateCheckCts);

        SetAtomicCommitWindow(false);
        _activeRunGuardHandle?.Dispose();
        _activeRunGuardHandle = null;
    }

    private void OnLiveLogDrawerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (LiveLogDrawer is null)
        {
            return;
        }

        if (e.PropertyName == nameof(LiveLogDrawerViewModel.IsExpanded))
        {
            IsLogDrawerExpanded = LiveLogDrawer.IsExpanded;
        }
        else if (e.PropertyName == nameof(LiveLogDrawerViewModel.DrawerHeight))
        {
            LogDrawerHeight = LiveLogDrawer.DrawerHeight;
        }
    }

    private void OnReducedMotionChanged(object? sender, bool isReducedMotionEnabled)
    {
        DispatchToUi(() =>
        {
            if (!_disposed)
            {
                IsReducedMotionEnabled = isReducedMotionEnabled;
            }
        });
    }

    private void OnRibbonGameSelectionChanged(object? sender, ITargetGameDescriptor? descriptor)
    {
        OnPropertyChanged(nameof(SelectedGame));
        OnPropertyChanged(nameof(ActiveGameTitleSuffix));
        OnPropertyChanged(nameof(TitleBarDisplayText));

        SyncAllForActiveGame(triggerLootLoad: true);

        if (!_disposed && !IsRunActive)
        {
            ViewModelTaskHelpers.FireAndForgetSafe(() => ReloadReportHistoryAsync());
            ViewModelTaskHelpers.FireAndForgetSafe(() => ReloadBackupsAsync());
        }
    }

    private void OnRibbonEnvironmentChanged(object? sender, ResolvedGameEnvironment? environment)
    {
        SyncPageContexts();
        SyncDiagnosticContexts();
        SafetyBanners.EvaluateEnvironmentSafety(environment);
        SyncSafetyAndSkipListState();

        var nextContext = GetCurrentQueueContext();
        if (!IsRunActive && !_disposed && !nextContext.Equals(_loadedQueueContext))
        {
            var preserveSelection = _loadedQueueContext.Game == nextContext.Game;
            ViewModelTaskHelpers.FireAndForgetSafe(() => ReloadCleanQueueAsync(preserveSelection));
        }
        else
        {
            EvaluateQueuedLowDiskSpace();
        }

        var nextBackupsContext = GetCurrentBackupsContext();
        if (!IsRunActive && !_disposed && !nextBackupsContext.Equals(_loadedBackupsContext))
        {
            ViewModelTaskHelpers.FireAndForgetSafe(() => ReloadBackupsAsync());
        }
    }

    private void OnRibbonOutputSettingsChanged(object? sender, EventArgs e)
    {
        SyncSafetyAndSkipListState();
        EvaluateQueuedLowDiskSpace();
    }

    private void OnRibbonDryRunRequested(object? sender, EventArgs e)
    {
        LaunchRunFireAndForget(() => ExecuteQueuedRunAsync(CleaningMode.DryRun));
    }

    private void OnRibbonCleanRequested(object? sender, EventArgs e)
    {
        LaunchRunFireAndForget(() => ExecuteQueuedRunAsync(CleaningMode.LiveClean));
    }

    private void OnRibbonCancelRunRequested(object? sender, EventArgs e)
    {
        RequestCancelRun();
    }

    private void OnCleanPageCancelRunRequested(object? sender, EventArgs e)
    {
        RequestCancelRun();
    }

    private void OnReportRunLiveCleanWithSameQueueRequested(object? sender, DryRunLiveCleanRequestedEventArgs e)
    {
        if (_disposed || IsRunActive)
        {
            return;
        }

        NavigateToSection(NavigationSection.Clean);
        CleanPage.SelectPluginsByKeys(e.AvailablePlugins, e.Notice);
    }

    private void OnReportBackupRestored(object? sender, ReportBackupRestoredEventArgs e)
    {
        if (_disposed || IsRunActive)
        {
            return;
        }

        if (BackupsPage.RefreshCommand.CanExecute(null))
        {
            BackupsPage.RefreshCommand.Execute(null);
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => HandleReportBackupRestoredAsync(e.TargetGame));
    }

    private async Task HandleReportBackupRestoredAsync(TargetGame targetGame)
    {
        if (_disposed || IsRunActive)
        {
            return;
        }

        if (SelectedGame?.Game == targetGame)
        {
            await ReloadCleanQueueAsync(preserveQueuedSelection: true);
        }

        if (!_disposed)
        {
            await ReportPage.RefreshActionAvailabilityAsync();
        }
    }

    private void OnCleanPageSinglePluginRunRequested(object? sender, SinglePluginRunRequestedEventArgs e)
    {
        LaunchRunFireAndForget(() => ExecuteSinglePluginRunAsync(e.Plugin, e.Mode));
    }

    private void OnCleanPageRefreshRequested(object? sender, EventArgs e)
    {
        if (_disposed || IsRunActive)
        {
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => ReloadCleanQueueAsync(preserveQueuedSelection: true));
    }

    private void OnCleanPagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CleanViewModel.QueuedPluginCount))
        {
            EnvironmentRibbon.QueuedPluginCount = CleanPage.QueuedPluginCount;
        }
    }

    private void OnCleanQueuePlanChanged(object? sender, EventArgs e)
    {
        UpdateQueueSafetyDiagnostics();
    }

    private void OnQuietFooterSnapshotChanged(object? sender, LootMetadataSnapshot? snapshot)
    {
        if (_disposed || snapshot is null || SelectedGame?.Game != snapshot.TargetGame)
        {
            return;
        }

        SyncDiagnosticContexts();

        if (IsRunActive)
        {
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => ApplyLootSnapshotToCleanPageAsync(snapshot));
    }

    private void OnQuietFooterAppUpdateDismissed(object? sender, string dismissedVersion)
    {
        if (_disposed)
        {
            return;
        }

        SettingsPage.MarkAvailableUpdateDismissed(dismissedVersion);
    }

    private void OnBackupsPageBackupsChanged(object? sender, BackupsChangedEventArgs e)
    {
        if (_disposed || IsRunActive)
        {
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => HandleBackupsChangedAsync(e));
    }

    private async Task HandleBackupsChangedAsync(BackupsChangedEventArgs e)
    {
        if (_disposed || IsRunActive)
        {
            return;
        }

        if (e.ChangeKind == BackupsChangeKind.Restored && SelectedGame?.Game == e.TargetGame)
        {
            await ReloadCleanQueueAsync(preserveQueuedSelection: true);
        }

        if (!_disposed)
        {
            await ReportPage.RefreshActionAvailabilityAsync();
        }

        if (!_disposed)
        {
            SyncSafetyAndSkipListState();
            EvaluateQueuedLowDiskSpace();
        }
    }

    private void OnSkipListPageSkipListChanged(object? sender, EventArgs e)
    {
        DispatchToUi(() =>
        {
            if (_disposed)
            {
                return;
            }

            SyncSafetyAndSkipListState();
            CleanPage.ReevaluateSkipList();
            UpdateQueueSafetyDiagnostics();
        });
    }

    private void OnSettingsPathsOrBackupSettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed || IsRunActive)
        {
            return;
        }

        var current = _settingsService.Current;
        BackupsPage.ApplySettings(current);
        EnvironmentRibbon.RefreshForActiveGame(current);
        SyncSafetyAndSkipListState();
        EvaluateQueuedLowDiskSpace();
        SyncDiagnosticContexts();

        ViewModelTaskHelpers.FireAndForgetSafe(() => ReloadBackupsAsync());

        if (ReportPage.HasContent)
        {
            ViewModelTaskHelpers.FireAndForgetSafe(() => ReloadReportHistoryAsync());
        }
    }

    private void OnSettingsLootSettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed || IsRunActive)
        {
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => ReloadLootMetadataAsync());
    }

    private void OnSettingsUpdateCheckCompleted(object? sender, SettingsUpdateCheckOutcome outcome)
    {
        if (_disposed)
        {
            return;
        }

        if (outcome.Status == SettingsUpdateCheckStatus.UpdateAvailable
            && !string.IsNullOrWhiteSpace(outcome.LatestVersion)
            && outcome.ReleaseUrl is not null)
        {
            var notification = new AppUpdateNotification(outcome.LatestVersion, outcome.ReleaseUrl, outcome.Summary);
            QuietFooter.SetAvailableAppUpdate(notification);
            if (SettingsPage.IsAvailableUpdateDismissed)
            {
                QuietFooter.MarkAppUpdateDismissed(notification.Version);
            }
        }
        else if (outcome.Status == SettingsUpdateCheckStatus.UpToDate)
        {
            QuietFooter.SetAvailableAppUpdate(null);
        }
    }

    private void OnSettingsUpdateDismissed(object? sender, string dismissedVersion)
    {
        if (_disposed)
        {
            return;
        }

        QuietFooter.MarkAppUpdateDismissed(dismissedVersion);
    }

    private void OnSafetyBannersChanged(object? sender, EventArgs e)
    {
        EnvironmentRibbon.UpdateExecutionBlock(
            SafetyBanners.IsExecutionBlocked,
            SafetyBanners.ExecutionBlockedReason);

        var assertiveText = SafetyBanners.AssertiveAnnouncementText;
        if (!string.IsNullOrWhiteSpace(assertiveText)
            && !string.Equals(assertiveText, _lastAssertiveBannerText, StringComparison.Ordinal))
        {
            _lastAssertiveBannerText = assertiveText;
            _uiaAnnouncements.AnnounceAssertive(assertiveText, category: "safety-banner");
        }
        else if (string.IsNullOrWhiteSpace(assertiveText))
        {
            _lastAssertiveBannerText = string.Empty;
        }
    }

    private void OnSkipListRecovered(object? sender, EventArgs e)
    {
        SyncSafetyAndSkipListState();
        CleanPage.ReevaluateSkipList();
    }

    private void OnSkipListChanged(object? sender, EventArgs e)
    {
        DispatchToUi(() =>
        {
            if (_disposed)
            {
                return;
            }

            SyncSafetyAndSkipListState();
            CleanPage.ReevaluateSkipList();
        });
    }

    private void OnSettingsChanged(object? sender, AppSettings updated)
    {
        DispatchToUi(() =>
        {
            if (_disposed)
            {
                return;
            }

            SettingsPage.LoadFromSettings(updated);
            BackupsPage.ApplySettings(updated);
            QuietFooter.SyncDismissedVersion(updated.DismissedUpdateVersion);
            var uiPrefs = updated.Ui.Normalize();
            if (!CleanPage.IsPersistingOwnSettings)
            {
                CleanPage.ApplyUiPreferences(uiPrefs);
            }

            if (LiveLogDrawer is null || !LiveLogDrawer.IsPersistingOwnSettings)
            {
                LogDrawerHeight = uiPrefs.LogDrawerHeight;
                LiveLogDrawer?.ApplyUiPreferences(uiPrefs);
            }

            if (!IsRunActive && !EnvironmentRibbon.IsPersistingOwnSettings)
            {
                EnvironmentRibbon.RefreshForActiveGame(updated);
            }

            var backupRootChanged = !string.Equals(_lastBackupRootOverride, updated.BackupRootOverride, StringComparison.OrdinalIgnoreCase);
            _lastBackupRootOverride = updated.BackupRootOverride;
            if (backupRootChanged && !IsRunActive)
            {
                if (ReportPage.HasContent)
                {
                    ViewModelTaskHelpers.FireAndForgetSafe(() => ReloadReportHistoryAsync());
                }

                ViewModelTaskHelpers.FireAndForgetSafe(() => ReloadBackupsAsync());
            }

            SyncDiagnosticContexts();
            SyncSafetyAndSkipListState();
            EvaluateQueuedLowDiskSpace();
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

    private void OnPageNavigationRequested(object? sender, NavigationSection destination)
    {
        NavigateToSection(destination);
    }

    private void SyncAllForActiveGame(bool triggerLootLoad)
    {
        SyncPageContexts();
        SafetyBanners.EvaluateEnvironmentSafety(EnvironmentRibbon.ResolvedEnvironment);
        SyncSafetyAndSkipListState();

        var installPath = EnvironmentRibbon.ResolvedEnvironment?.SelectedInstallation?.GameDirectory;
        QuietFooter.SetActiveGame(SelectedGame, installPath);
        SyncDiagnosticContexts();

        if (triggerLootLoad && SelectedGame is not null)
        {
            ViewModelTaskHelpers.FireAndForgetSafe(() => ReloadLootMetadataAsync());
        }
    }

    private void SyncDiagnosticContexts()
    {
        var targetGame = SelectedGame?.Game ?? _settingsService.Current.LastSelectedGame;
        var lootSnapshot = QuietFooter.CurrentSnapshot is { } snap && snap.TargetGame == targetGame
            ? snap
            : null;

        LiveLogDrawer?.UpdateDiagnosticContext(
            targetGame,
            EnvironmentRibbon.ResolvedEnvironment,
            lootSnapshot,
            _cleaningEngineOptions);

        SettingsPage.UpdateDiagnosticContext(
            targetGame,
            EnvironmentRibbon.ResolvedEnvironment,
            lootSnapshot,
            _cleaningEngineOptions);
    }

    private void SyncPageContexts()
    {
        var game = SelectedGame?.Game;
        var displayName = SelectedGame?.DisplayName;
        var dataDir = EnvironmentRibbon.ActiveDataDirectory;

        foreach (var page in _allPages)
        {
            page.UpdateContext(game, displayName, dataDir);
        }
    }

    private void SyncSafetyAndSkipListState()
    {
        var settings = _settingsService.Current;
        var game = SelectedGame?.Game ?? settings.LastSelectedGame;
        var gameSettings = settings.GetGameSettings(game);

        SafetyBanners.EvaluateSettingsAndSkipList(settings, gameSettings);

        SkipListPage.RefreshFromService();
        SkipListPage.IsSkipListCorrupt = _skipListService.IsCorrupt;
        SkipListPage.CorruptReason = _skipListService.LoadError?.Reason;
        SkipListPage.CorruptFilePath = _skipListService.LoadError?.FilePath;

        if (CleanPage.IsSkipListCorrupt != _skipListService.IsCorrupt)
        {
            CleanPage.ReevaluateSkipList();
        }

        if (SelectedGame is not null)
        {
            SkipListPage.HardBlockedMasterCount = _skipListService.GetHardBlockedMasters(SelectedGame.Game).Count;
            SkipListPage.BundledRuleCount = _skipListService.GetBundledRules(SelectedGame.Game).Count;

            if (!_skipListService.IsCorrupt)
            {
                var doc = _skipListService.CurrentDocument ?? UserSkipListDocument.Empty;
                var section = doc.GetGameSection(SelectedGame.Game);
                SkipListPage.UserRuleCount = doc.Global.Skip.Count + section.Skip.Count + section.Allow.Count;
            }
        }
    }

    private void LaunchRunFireAndForget(Func<Task<CleaningRunReport?>> runFactory)
    {
        var task = runFactory();
        ActiveRunTask = task;
        ViewModelTaskHelpers.FireAndForgetSafe(() => task);
    }

    private async Task<CleaningRunReport?> ExecuteRunInternalAsync(
        CleaningMode mode,
        IReadOnlyList<PluginKey> targetPlugins,
        bool isSinglePluginQuickRun,
        CancellationToken externalCancellationToken)
    {
        if (_disposed
            || IsRunActive
            || _cleaningEngine is null
            || _skipListService.IsCorrupt
            || SafetyBanners.IsExecutionBlocked
            || CleanPage.IsSkipListCorrupt
            || SelectedGame is not { } selectedGame
            || string.IsNullOrWhiteSpace(EnvironmentRibbon.ActiveDataDirectory)
            || targetPlugins.Count == 0)
        {
            return null;
        }

        var dataDirectory = EnvironmentRibbon.ActiveDataDirectory!;
        var settings = _settingsService.Current;
        var gameSettings = settings.GetGameSettings(selectedGame.Game);

        if (mode == CleaningMode.LiveClean
            && gameSettings.AlternateOutputEnabled
            && !EnvironmentRibbon.IsAlternateOutputValid)
        {
            return null;
        }

        if (isSinglePluginQuickRun)
        {
            var protection = TryEvaluateSkipList(selectedGame.Game, targetPlugins[0]);
            if (protection is { IsSkipped: true })
            {
                return null;
            }
        }

        var pluginsTxtPath = EnvironmentRibbon.ResolvedEnvironment?.ActivePluginsTxtPath
            ?? gameSettings.CustomPluginsTxtPath;

        var request = new CleaningQueueRequest
        {
            TargetGame = selectedGame.Game,
            DataDirectory = dataDirectory,
            Plugins = targetPlugins,
            Mode = mode,
            PluginsTxtPath = pluginsTxtPath,
            StopOnFirstError = settings.StopOnFirstError,
            SkipLootVerifiedClean = settings.SkipLootVerifiedClean,
            CreateBackup = settings.BackupEnabled,
            BackupRootOverride = settings.BackupRootOverride,
            AlternateOutputDirectory = gameSettings.AlternateOutputEnabled ? gameSettings.AlternateOutputDir : null,
            AlternateOutputAsZip = gameSettings.AlternateOutputEnabled && gameSettings.AlternateOutputZip
        };

        var plannedPlugins = BuildRunPreparationOrder(targetPlugins, isSinglePluginQuickRun);

        var startedAtUtc = _timeProvider.GetUtcNow();
        var fallbackRunId = Guid.NewGuid();
        var runCompletionTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runCts = CancellationTokenSource.CreateLinkedTokenSource(externalCancellationToken);
        _activeRunCts = runCts;
        _completedResultsDuringRun.Clear();

        BeginRun(mode, plannedPlugins.Count, runCompletionTcs.Task);
        CleanPage.BeginRun(mode, plannedPlugins, isSinglePluginQuickRun);

        using var progressAdapter = new CoalescedCleaningProgressAdapter(
            OnCoalescedProgressEvent,
            _uiDispatcher);

        try
        {
            var report = await _cleaningEngine.ExecuteAsync(request, progressAdapter, runCts.Token);
            progressAdapter.Flush();
            progressAdapter.Dispose();

            var (persistedReport, recentCount) = await TryFetchPersistedReportAsync(report);
            CleanPage.CompleteRun(report);
            await TryUpdateReportPageForCompletedRunAsync(report, persistedReport, recentCount);
            CompleteRun(report, autoSwitchToReport: true, isModalOpen: IsModalDialogOpen);
            await ReloadBackupsAsync();
            return report;
        }
        catch (OperationCanceledException)
        {
            progressAdapter.Flush();
            progressAdapter.Dispose();

            var cancelledReport = BuildPartialCancelledReport(
                fallbackRunId,
                request,
                plannedPlugins,
                startedAtUtc);

            var (persistedReport, recentCount) = await TryFetchPersistedReportAsync(cancelledReport);
            CleanPage.CompleteRun(cancelledReport);
            await TryUpdateReportPageForCompletedRunAsync(cancelledReport, persistedReport, recentCount);
            CompleteRun(cancelledReport, autoSwitchToReport: true, isModalOpen: IsModalDialogOpen);
            await ReloadBackupsAsync();
            return cancelledReport;
        }
        catch (Exception ex)
        {
            progressAdapter.Flush();
            progressAdapter.Dispose();

            var fatalReport = BuildFatalErrorReport(
                fallbackRunId,
                request,
                plannedPlugins,
                startedAtUtc,
                ex.Message);

            CleanPage.CompleteRun(fatalReport);
            CompleteRun(autoSwitchToReport: false);

            var modeLabel = CleaningRunFormatting.FormatModeLabel(mode);
            _uiaAnnouncements.AnnounceAssertive(
                $"{modeLabel} failed for {selectedGame.DisplayName}: {ex.Message}",
                category: "run-error");
            return fatalReport;
        }
        finally
        {
            progressAdapter.Dispose();
            SetAtomicCommitWindow(false);
            if (ReferenceEquals(_activeRunCts, runCts))
            {
                _activeRunCts = null;
            }

            runCts.Dispose();
            _completedResultsDuringRun.Clear();
            runCompletionTcs.TrySetResult();
        }
    }

    private IReadOnlyList<PluginKey> BuildRunPreparationOrder(
        IReadOnlyList<PluginKey> targetPlugins,
        bool isSinglePluginQuickRun)
    {
        if (isSinglePluginQuickRun || CleanPage.PlannedExecutionOrder.Count == 0)
        {
            return targetPlugins;
        }

        var ordered = new List<PluginKey>(targetPlugins.Count);
        var seen = new HashSet<PluginKey>();
        var targetSet = new HashSet<PluginKey>(targetPlugins);

        foreach (var planned in CleanPage.PlannedExecutionOrder)
        {
            if (targetSet.Contains(planned) && seen.Add(planned))
            {
                ordered.Add(planned);
            }
        }

        foreach (var target in targetPlugins)
        {
            if (seen.Add(target))
            {
                ordered.Add(target);
            }
        }

        return ordered;
    }

    private void OnCoalescedProgressEvent(CleaningProgressEvent progressEvent)
    {
        if (_disposed || !IsRunActive)
        {
            return;
        }

        ApplyProgressEvent(progressEvent);
    }

    private void AnnounceCoarsePhaseTransitionIfChanged(
        PluginKey plugin,
        CleaningPhase phase,
        int? passNumber,
        bool isNonCancellable,
        string phaseLabel)
    {
        var nextState = (plugin, phase, passNumber, isNonCancellable);
        if (_lastAnnouncedPhaseState == nextState)
        {
            return;
        }

        _lastAnnouncedPhaseState = nextState;
        _uiaAnnouncements.AnnouncePolite(
            $"{plugin.FileName}: {phaseLabel}.",
            category: "run-phase",
            bypassThrottle: false);
    }

    private async Task TryUpdateReportPageForCompletedRunAsync(
        CleaningRunReport report,
        PersistedCleaningReport? persistedReport,
        int? recentCount)
    {
        try
        {
            await ReportPage.SetCompletedRunAsync(report, persistedReport, recentCount);
        }
        catch
        {
            // Action availability verification is fail-open; never mask a completed CleaningRunReport.
            ReportPage.SetCompletedRun(report, persistedReport, recentCount);
        }
    }

    private async Task ReloadReportHistoryAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || IsRunActive)
        {
            return;
        }

        var previousCts = _reportHistoryLoadCts;
        var loadCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _reportHistoryLoadCts = loadCts;

        if (previousCts is not null)
        {
            try
            {
                previousCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            previousCts.Dispose();
        }

        if (SelectedGame is not { } selectedGame)
        {
            loadCts.Dispose();
            if (ReferenceEquals(_reportHistoryLoadCts, loadCts))
            {
                _reportHistoryLoadCts = null;
            }

            return;
        }

        if (_reportHistoryService is null
            && ReportPage.HasContent
            && ReportPage.ActiveGame == selectedGame.Game)
        {
            loadCts.Dispose();
            if (ReferenceEquals(_reportHistoryLoadCts, loadCts))
            {
                _reportHistoryLoadCts = null;
            }

            return;
        }

        try
        {
            await ReportPage.LoadHistoryAsync(
                selectedGame.Game,
                EnvironmentRibbon.ActiveDataDirectory,
                _settingsService.Current.BackupRootOverride,
                loadCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Superseded by a newer Target Game switch or shutdown.
        }
        catch
        {
            // Report history preload is fail-open and must never block startup or game switching.
        }
        finally
        {
            if (ReferenceEquals(_reportHistoryLoadCts, loadCts))
            {
                _reportHistoryLoadCts = null;
            }

            loadCts.Dispose();
        }
    }

    private async Task<(PersistedCleaningReport? Persisted, int? RecentCount)> TryFetchPersistedReportAsync(
        CleaningRunReport report)
    {
        if (_reportHistoryService is null)
        {
            return (null, null);
        }

        try
        {
            var latest = await _reportHistoryService.GetLatestReportAsync(report.TargetGame);
            var matchingPersisted = latest is not null && latest.Report.RunId == report.RunId
                ? latest
                : null;
            return (matchingPersisted, null);
        }
        catch
        {
            // Report history lookup is fail-open; live CleaningRunReport is still presented directly.
            return (null, null);
        }
    }

    private CleaningRunReport BuildPartialCancelledReport(
        Guid runId,
        CleaningQueueRequest request,
        IReadOnlyList<PluginKey> plannedPlugins,
        DateTimeOffset startedAtUtc)
    {
        var results = new List<PluginCleaningResult>(plannedPlugins.Count);
        var activeName = ActiveRunPluginName;

        foreach (var plugin in plannedPlugins)
        {
            if (_completedResultsDuringRun.TryGetValue(plugin, out var completed))
            {
                results.Add(completed);
            }
            else if (!string.IsNullOrWhiteSpace(activeName)
                && string.Equals(plugin.FileName, activeName, StringComparison.OrdinalIgnoreCase))
            {
                results.Add(new PluginCleaningResult
                {
                    Plugin = plugin,
                    Status = CleaningStatus.Cancelled,
                    ErrorMessage = "Cancelled before completion."
                });
                activeName = null;
            }
            else
            {
                results.Add(new PluginCleaningResult
                {
                    Plugin = plugin,
                    Status = CleaningStatus.NotRun
                });
            }
        }

        return new CleaningRunReport
        {
            RunId = runId,
            TargetGame = request.TargetGame,
            Mode = request.Mode,
            DataDirectory = request.DataDirectory,
            StartedAtUtc = startedAtUtc,
            CompletedAtUtc = _timeProvider.GetUtcNow(),
            WasCancelled = true,
            Results = results
        };
    }

    private CleaningRunReport BuildFatalErrorReport(
        Guid runId,
        CleaningQueueRequest request,
        IReadOnlyList<PluginKey> plannedPlugins,
        DateTimeOffset startedAtUtc,
        string fatalError)
    {
        var results = new List<PluginCleaningResult>(plannedPlugins.Count);
        foreach (var plugin in plannedPlugins)
        {
            if (_completedResultsDuringRun.TryGetValue(plugin, out var completed))
            {
                results.Add(completed);
            }
            else
            {
                results.Add(new PluginCleaningResult
                {
                    Plugin = plugin,
                    Status = CleaningStatus.NotRun
                });
            }
        }

        return new CleaningRunReport
        {
            RunId = runId,
            TargetGame = request.TargetGame,
            Mode = request.Mode,
            DataDirectory = request.DataDirectory,
            StartedAtUtc = startedAtUtc,
            CompletedAtUtc = _timeProvider.GetUtcNow(),
            WasCancelled = false,
            FatalError = fatalError,
            Results = results
        };
    }

    private SkipListEvaluation? TryEvaluateSkipList(TargetGame game, PluginKey plugin)
    {
        try
        {
            return _skipListService.Evaluate(game, plugin);
        }
        catch (SkipListCorruptException)
        {
            return new SkipListEvaluation
            {
                TargetGame = game,
                Plugin = plugin,
                Decision = SkipListDecision.HardBlockedMaster,
                Reason = "Skip List configuration is corrupt."
            };
        }
    }

    private (TargetGame? Game, string? DataDirectory, string? PluginsTxtPath) GetCurrentQueueContext()
    {
        var game = SelectedGame?.Game;
        var dataDirectory = EnvironmentRibbon.ActiveDataDirectory;
        var pluginsTxtPath = EnvironmentRibbon.ResolvedEnvironment?.ActivePluginsTxtPath
            ?? (game is { } g ? _settingsService.Current.GetGameSettings(g).CustomPluginsTxtPath : null);
        return (game, dataDirectory, pluginsTxtPath);
    }

    private (TargetGame? Game, string? DataDirectory, string? BackupRootOverride) GetCurrentBackupsContext()
        => (SelectedGame?.Game, EnvironmentRibbon.ActiveDataDirectory, _settingsService.Current.BackupRootOverride);

    private void StartLaunchUpdateCheck()
    {
        if (_disposed || _appUpdateChecker is null)
        {
            return;
        }

        CancelAndDisposeCts(ref _launchUpdateCheckCts);
        var checkCts = new CancellationTokenSource();
        _launchUpdateCheckCts = checkCts;

        var task = RunLaunchUpdateCheckAsync(checkCts);
        LaunchUpdateCheckTask = task;
        ViewModelTaskHelpers.FireAndForgetSafe(() => task);
    }

    private async Task RunLaunchUpdateCheckAsync(CancellationTokenSource checkCts)
    {
        var token = checkCts.Token;
        try
        {
            var result = await _appUpdateChecker!.CheckOnLaunchAsync(token).ConfigureAwait(false);
            if (_disposed || token.IsCancellationRequested)
            {
                return;
            }

            if (result.Status == AppUpdateCheckStatus.UpdateAvailable
                && result.AvailableUpdate is { } release)
            {
                var notification = AppUpdateCheckHandlerAdapter.ToNotification(release);
                if (notification is null)
                {
                    return;
                }

                DispatchToUi(() =>
                {
                    if (_disposed || token.IsCancellationRequested)
                    {
                        return;
                    }

                    QuietFooter.SetAvailableAppUpdate(notification);
                    SettingsPage.ApplyAvailableUpdate(notification);

                    if (result.IsDismissed)
                    {
                        QuietFooter.MarkAppUpdateDismissed(notification.Version);
                        SettingsPage.MarkAvailableUpdateDismissed(notification.Version);
                    }
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown or superseded initialization.
        }
        catch
        {
            // Launch-time update check is strictly silent on network/rate-limit/unexpected failures.
        }
        finally
        {
            if (ReferenceEquals(_launchUpdateCheckCts, checkCts))
            {
                _launchUpdateCheckCts = null;
            }

            checkCts.Dispose();
        }
    }

    private async Task ReloadBackupsAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || IsRunActive)
        {
            return;
        }

        var previousCts = _backupsLoadCts;
        var loadCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _backupsLoadCts = loadCts;

        if (previousCts is not null)
        {
            try
            {
                previousCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            previousCts.Dispose();
        }

        var context = GetCurrentBackupsContext();
        _loadedBackupsContext = context;

        if (context.Game is not { } targetGame)
        {
            if (ReferenceEquals(_backupsLoadCts, loadCts))
            {
                _backupsLoadCts = null;
            }

            loadCts.Dispose();
            return;
        }

        try
        {
            await BackupsPage.LoadBackupsAsync(
                targetGame,
                context.DataDirectory,
                context.BackupRootOverride,
                loadCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Superseded by a newer Target Game/path change or shutdown.
        }
        catch
        {
            // Backups preload is fail-open and must never block startup or game switching.
        }
        finally
        {
            if (ReferenceEquals(_backupsLoadCts, loadCts))
            {
                _backupsLoadCts = null;
            }

            loadCts.Dispose();
        }
    }

    private async Task ReloadLootMetadataAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || IsRunActive)
        {
            return;
        }

        var previousCts = _lootLoadCts;
        var loadCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _lootLoadCts = loadCts;

        if (previousCts is not null)
        {
            try
            {
                previousCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            previousCts.Dispose();
        }

        try
        {
            await QuietFooter.LoadMetadataAsync(loadCts.Token);
            if (!_disposed)
            {
                SyncDiagnosticContexts();
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Superseded by a newer Target Game/LOOT settings change or shutdown.
        }
        catch
        {
            // LOOT metadata is strictly advisory; never propagate reload failures.
        }
        finally
        {
            if (ReferenceEquals(_lootLoadCts, loadCts))
            {
                _lootLoadCts = null;
            }

            loadCts.Dispose();
        }
    }

    private static void CancelAndDisposeCts(ref CancellationTokenSource? cts)
    {
        var current = cts;
        cts = null;
        if (current is null)
        {
            return;
        }

        try
        {
            current.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            current.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task ReloadCleanQueueAsync(
        bool preserveQueuedSelection,
        CancellationToken cancellationToken = default)
    {
        if (_disposed || IsRunActive)
        {
            return;
        }

        var previousCts = _queueLoadCts;
        var loadCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _queueLoadCts = loadCts;

        if (previousCts is not null)
        {
            try
            {
                previousCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            previousCts.Dispose();
        }

        var context = GetCurrentQueueContext();
        _loadedQueueContext = context;

        if (context.Game is not { } targetGame)
        {
            UpdateQueueSafetyDiagnostics();
            return;
        }

        var lootSnapshot = QuietFooter.CurrentSnapshot is { } snap && snap.TargetGame == targetGame
            ? snap
            : null;

        try
        {
            await CleanPage.LoadQueueAsync(
                targetGame,
                context.DataDirectory,
                context.PluginsTxtPath,
                lootSnapshot,
                preserveQueuedSelection,
                loadCts.Token);

            UpdateQueueSafetyDiagnostics();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Superseded by a newer reload or shutdown.
        }
        finally
        {
            if (ReferenceEquals(_queueLoadCts, loadCts))
            {
                _queueLoadCts = null;
            }

            loadCts.Dispose();
        }
    }

    private async Task ApplyLootSnapshotToCleanPageAsync(LootMetadataSnapshot snapshot)
    {
        if (_disposed
            || IsRunActive
            || SelectedGame?.Game != snapshot.TargetGame
            || CleanPage.AllPlugins.Count == 0)
        {
            return;
        }

        await CleanPage.ApplyLootSnapshotAsync(snapshot);
    }

    private void UpdateQueueSafetyDiagnostics()
    {
        SafetyBanners.UpdateMissingMasters(CleanPage.QueuedMissingMasterDiagnostics);
        EvaluateQueuedLowDiskSpace();
    }

    private void EvaluateQueuedLowDiskSpace()
    {
        if (SelectedGame is not { } selectedGame || CleanPage.QueuedPluginCount == 0)
        {
            SafetyBanners.ClearLowDiskSpace();
            return;
        }

        var settings = _settingsService.Current;
        var gameSettings = settings.GetGameSettings(selectedGame.Game);
        var targetVolumePath = gameSettings.AlternateOutputEnabled && !string.IsNullOrWhiteSpace(gameSettings.AlternateOutputDir)
            ? gameSettings.AlternateOutputDir
            : EnvironmentRibbon.ActiveDataDirectory;

        if (string.IsNullOrWhiteSpace(targetVolumePath))
        {
            SafetyBanners.ClearLowDiskSpace();
            return;
        }

        var queuedSet = new HashSet<PluginKey>(CleanPage.GetQueuedPluginsForExecution());
        long totalQueuedBytes = 0;
        foreach (var row in CleanPage.AllPlugins)
        {
            if (!queuedSet.Contains(row.Plugin) || string.IsNullOrWhiteSpace(row.FilePath))
            {
                continue;
            }

            try
            {
                if (File.Exists(row.FilePath))
                {
                    totalQueuedBytes += new FileInfo(row.FilePath).Length;
                }
            }
            catch
            {
                // Best-effort advisory estimate; engine performs authoritative pre-flight check.
            }
        }

        var multiplier = !gameSettings.AlternateOutputEnabled && settings.BackupEnabled ? 2L : 1L;
        var estimatedRequiredBytes = (totalQueuedBytes * multiplier) + DiskSpaceFloorBytes;
        SafetyBanners.EvaluateLowDiskSpace(targetVolumePath, estimatedRequiredBytes);
    }

    private void PropagateRunStateToChildren()
    {
        EnvironmentRibbon.UpdateRunState(IsRunActive, ActiveRunMode, IsCancelRequested, IsInAtomicCommitWindow);
        SafetyBanners.UpdateRunState(IsRunActive);
        QuietFooter.UpdateRunState(IsRunActive);

        foreach (var page in _allPages)
        {
            page.UpdateRunState(IsRunActive);
        }
    }

    private static int ClampProgressIndex(int index, int total)
    {
        if (total <= 0)
        {
            return 0;
        }

        return Math.Clamp(index, 0, total);
    }
}
