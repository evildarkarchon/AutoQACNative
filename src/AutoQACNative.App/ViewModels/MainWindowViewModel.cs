using AutoQACNative.App.Accessibility;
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

    private readonly ISettingsService _settingsService;
    private readonly ISkipListService _skipListService;
    private readonly IActiveRunCloseGuard _closeGuard;
    private readonly IUiaAnnouncementService _uiaAnnouncements;
    private readonly IReducedMotionService? _reducedMotionService;
    private readonly PageViewModelBase[] _allPages;

    private IDisposable? _activeRunGuardHandle;
    private IDisposable? _atomicCommitGuardHandle;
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
        IAppPaths appPaths)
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
            timeProvider: null)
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
            timeProvider: null)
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
        TimeProvider? timeProvider)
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

        CleanPage = new CleanViewModel();
        ReportPage = new ReportViewModel();
        BackupsPage = new BackupsViewModel();
        SkipListPage = new SkipListViewModel();
        SettingsPage = new SettingsViewModel(_settingsService, themeService);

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
            timeProvider);

        if (logRingBuffer is not null && logSinkHealthMonitor is not null && appPaths is not null)
        {
            LiveLogDrawer = new LiveLogDrawerViewModel(
                logRingBuffer,
                logSinkHealthMonitor,
                appPaths,
                platformShellService);
            LiveLogDrawer.PropertyChanged += OnLiveLogDrawerPropertyChanged;
        }

        // Apply initial UI preferences (log drawer always starts collapsed per #16/#17).
        var uiPrefs = _settingsService.Current.Ui.Normalize();
        CleanPage.ApplyUiPreferences(uiPrefs);
        LogDrawerHeight = uiPrefs.LogDrawerHeight;
        if (LiveLogDrawer is not null)
        {
            LiveLogDrawer.DrawerHeight = uiPrefs.LogDrawerHeight;
        }
        IsLogDrawerExpanded = false;
        IsReducedMotionEnabled = _reducedMotionService?.IsReducedMotionEnabled ?? false;

        // Wire inter-ViewModel synchronization.
        EnvironmentRibbon.GameSelectionChanged += OnRibbonGameSelectionChanged;
        EnvironmentRibbon.EnvironmentChanged += OnRibbonEnvironmentChanged;
        EnvironmentRibbon.OutputSettingsChanged += OnRibbonOutputSettingsChanged;
        EnvironmentRibbon.CancelRunRequested += OnRibbonCancelRunRequested;
        SafetyBanners.BannersChanged += OnSafetyBannersChanged;
        SafetyBanners.SkipListRecovered += OnSkipListRecovered;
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

            var modeLabel = ActiveRunMode == CleaningMode.DryRun ? "Dry Run" : "Cleaning";
            return $"[{modeLabel} {RunCurrentPluginIndex}/{RunTotalPlugins}]";
        }
    }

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
        await QuietFooter.LoadMetadataAsync(cancellationToken);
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

        _closeGuard.UpdateRunProgress(RunCurrentPluginIndex, RunTotalPlugins, ActiveRunPluginName);
        PropagateRunStateToChildren();

        var modeLabel = mode == CleaningMode.DryRun ? "Dry Run" : "Quick Auto Clean";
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
                break;
            case PluginPhaseProgressEvent phaseEvent:
                ActiveRunPluginName = phaseEvent.Plugin.FileName;
                RunCurrentPluginIndex = ClampProgressIndex(phaseEvent.PluginIndex + 1, progressEvent.TotalPlugins);
                break;
            case PluginCompletedProgressEvent completed:
                ActiveRunPluginName = completed.Result.Plugin.FileName;
                RunCurrentPluginIndex = ClampProgressIndex(completed.CompletedPlugins, progressEvent.TotalPlugins);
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
        PropagateRunStateToChildren();
        RunCancellationRequested?.Invoke(this, EventArgs.Empty);

        _uiaAnnouncements.AnnouncePolite(
            "Cancellation requested. Waiting for the next safe checkpoint.",
            category: "run-lifecycle",
            bypassThrottle: true);
    }

    public void CompleteRun(bool autoSwitchToReport = true, bool isModalOpen = false)
    {
        var completedMode = ActiveRunMode;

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

        PropagateRunStateToChildren();

        if (autoSwitchToReport)
        {
            SelectedSection = NavigationSection.Report;
            AutoSwitchedToReport?.Invoke(this, new AutoSwitchReportEventArgs(shouldMoveFocus: !isModalOpen));

            var modeLabel = completedMode == CleaningMode.DryRun ? "Dry Run" : "Quick Auto Clean";
            var gameLabel = SelectedGame?.DisplayName ?? "Target Game";
            _uiaAnnouncements.AnnouncePolite(
                $"{modeLabel} finished for {gameLabel}. Showing Cleaning Report.",
                category: "run-complete",
                bypassThrottle: true);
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
        EnvironmentRibbon.CancelRunRequested -= OnRibbonCancelRunRequested;
        SafetyBanners.BannersChanged -= OnSafetyBannersChanged;
        SafetyBanners.SkipListRecovered -= OnSkipListRecovered;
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

        SetAtomicCommitWindow(false);
        _activeRunGuardHandle?.Dispose();
        _activeRunGuardHandle = null;
    }

    private void OnLiveLogDrawerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LiveLogDrawerViewModel.IsExpanded) && LiveLogDrawer is not null)
        {
            IsLogDrawerExpanded = LiveLogDrawer.IsExpanded;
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
    }

    private void OnRibbonEnvironmentChanged(object? sender, ResolvedGameEnvironment? environment)
    {
        SyncPageContexts();
        SafetyBanners.EvaluateEnvironmentSafety(environment);
        SyncSafetyAndSkipListState();
    }

    private void OnRibbonOutputSettingsChanged(object? sender, EventArgs e)
    {
        SyncSafetyAndSkipListState();
    }

    private void OnRibbonCancelRunRequested(object? sender, EventArgs e)
    {
        RequestCancelRun();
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
            var uiPrefs = updated.Ui.Normalize();
            CleanPage.ApplyUiPreferences(uiPrefs);
            LogDrawerHeight = uiPrefs.LogDrawerHeight;

            if (!IsRunActive && !EnvironmentRibbon.IsPersistingOwnSettings)
            {
                EnvironmentRibbon.RefreshForActiveGame(updated);
            }

            SyncSafetyAndSkipListState();
        });
    }

    private static void DispatchToUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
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

        if (triggerLootLoad && SelectedGame is not null)
        {
            ViewModelTaskHelpers.FireAndForgetSafe(() => QuietFooter.LoadMetadataAsync());
        }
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

        SkipListPage.IsSkipListCorrupt = _skipListService.IsCorrupt;
        SkipListPage.CorruptReason = _skipListService.LoadError?.Reason;

        if (SelectedGame is not null)
        {
            SkipListPage.HardBlockedMasterCount = _skipListService.GetHardBlockedMasters(SelectedGame.Game).Count;
            SkipListPage.BundledRuleCount = _skipListService.GetBundledRules(SelectedGame.Game).Count;

            if (!_skipListService.IsCorrupt)
            {
                var doc = _skipListService.CurrentDocument;
                var section = doc.GetGameSection(SelectedGame.Game);
                SkipListPage.UserRuleCount = doc.Global.Skip.Count + section.Skip.Count + section.Allow.Count;
            }
        }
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
