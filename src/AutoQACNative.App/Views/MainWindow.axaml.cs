using System.ComponentModel;
using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Input;
using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels;
using AutoQACNative.App.Windowing;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Settings;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Windowing;

namespace AutoQACNative.App.Views;

public partial class MainWindow : FAAppWindow
{
    private static readonly Uri AppIconAssetUri = new("avares://AutoQACNative.App/Assets/AutoQACNative.ico");

    private readonly IThemeService? _themeService;
    private readonly IWindowBoundsManager _windowBoundsManager;
    private readonly IActiveRunCloseGuard? _injectedCloseGuard;
    private readonly IKeyboardShortcutRouter _shortcutRouter;
    private readonly ILandmarkFocusCycler _landmarkCycler;
    private readonly ISettingsService? _settingsService;

    private MainWindowViewModel? _attachedViewModel;
    private IDisposable? _closeGuardAttachment;
    private WindowBoundsSettings? _lastNormalBounds;
    private bool _wasMaximizedBeforeMinimize;
    private bool _isSyncingNavigationSelection;
    private bool _isCloseGuardModalOpen;
    private bool _isCleanPageModalOpen;
    private bool _isReportPageModalOpen;
    private bool _isBackupsPageModalOpen;
    private bool _isSkipListPageModalOpen;
    private bool _isSettingsPageModalOpen;
    private bool _isLiveLogDrawerModalOpen;
    private bool _isModalDialogOpen;
    private bool _initializedOnOpen;

    public MainWindow()
        : this(
            viewModel: null,
            themeService: null,
            windowBoundsManager: null,
            activeRunCloseGuard: null,
            shortcutRouter: null,
            landmarkCycler: null,
            uiaAnnouncementService: null,
            settingsService: null)
    {
    }

    public MainWindow(
        MainWindowViewModel? viewModel,
        IThemeService? themeService,
        IWindowBoundsManager? windowBoundsManager,
        IActiveRunCloseGuard? activeRunCloseGuard,
        IKeyboardShortcutRouter? shortcutRouter,
        ILandmarkFocusCycler? landmarkCycler,
        IUiaAnnouncementService? uiaAnnouncementService,
        ISettingsService? settingsService)
    {
        _themeService = themeService;
        _windowBoundsManager = windowBoundsManager ?? new WindowBoundsManager();
        _injectedCloseGuard = activeRunCloseGuard;
        _shortcutRouter = shortcutRouter ?? new KeyboardShortcutRouter();
        _landmarkCycler = landmarkCycler ?? new WorkbenchLandmarkCycler();
        _settingsService = settingsService;
        _ = uiaAnnouncementService;

        InitializeComponent();

        TitleBar.ExtendsContentIntoTitleBar = true;
        TitleBar.Height = 32;
        TryLoadAppIcon();

        AddHandler(KeyDownEvent, OnWindowTunnelKeyDown, RoutingStrategies.Tunnel);

        if (CleanPageView is not null)
        {
            CleanPageView.ModalDialogStateChanged += OnCleanPageModalDialogStateChanged;
        }

        if (ReportPageView is not null)
        {
            ReportPageView.ModalDialogStateChanged += OnReportPageModalDialogStateChanged;
        }

        if (BackupsPageView is not null)
        {
            BackupsPageView.ModalDialogStateChanged += OnBackupsPageModalDialogStateChanged;
        }

        if (SkipListPageView is not null)
        {
            SkipListPageView.ModalDialogStateChanged += OnSkipListPageModalDialogStateChanged;
        }

        if (SettingsPageView is not null)
        {
            SettingsPageView.ModalDialogStateChanged += OnSettingsPageModalDialogStateChanged;
        }

        if (LiveLogDrawer is not null)
        {
            LiveLogDrawer.ModalDialogStateChanged += OnLiveLogDrawerModalDialogStateChanged;
        }

        Opened += OnWindowOpened;
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;

        if (viewModel is not null)
        {
            DataContext = viewModel;
        }
    }

    /// <summary>
    /// Optional test/host override for the active-run close guard confirmation prompt.
    /// Defaults to a FluentAvalonia FAContentDialog on live desktop windows.
    /// </summary>
    public Func<ActiveRunClosePrompt, Task<bool>>? CloseConfirmationHandler { get; set; }

    public ILandmarkFocusCycler LandmarkCycler => _landmarkCycler;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        AttachViewModel(DataContext as MainWindowViewModel);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == BoundsProperty)
        {
            var width = Bounds.Width;
            if (width > 0 && double.IsFinite(width))
            {
                _attachedViewModel?.UpdateViewportWidth(width);
            }

            CaptureLastNormalBounds();
        }
        else if (change.Property == WindowStateProperty)
        {
            var previousState = change.GetOldValue<WindowState>();
            var newState = change.GetNewValue<WindowState>();
            if (newState == WindowState.Minimized)
            {
                _wasMaximizedBeforeMinimize = previousState == WindowState.Maximized;
            }
            else if (newState == WindowState.Normal)
            {
                _wasMaximizedBeforeMinimize = false;
                CaptureLastNormalBounds();
            }
            else if (newState == WindowState.Maximized)
            {
                _wasMaximizedBeforeMinimize = true;
            }
        }
    }

    private void TryLoadAppIcon()
    {
        if (!AssetLoader.Exists(AppIconAssetUri))
        {
            return;
        }

        try
        {
            using var windowIconStream = AssetLoader.Open(AppIconAssetUri);
            ((Window)this).Icon = new WindowIcon(windowIconStream);

            using var bitmapStream = AssetLoader.Open(AppIconAssetUri);
            var bitmap = new Bitmap(bitmapStream);
            Icon = bitmap;
            if (TitleBarAppIcon is not null)
            {
                TitleBarAppIcon.Source = bitmap;
            }
        }
        catch
        {
            // Headless or restricted environments may not support decoding ICO bitmaps.
        }
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        if (!_initializedOnOpen)
        {
            _initializedOnOpen = true;

            _themeService?.AttachWindow(this);

            if (_settingsService is not null)
            {
                _windowBoundsManager.ApplyToWindow(this, _settingsService.Current.Ui.WindowBounds);
            }

            RegisterLandmarks();
            AttachCloseGuard();

            if (_attachedViewModel is not null)
            {
                var width = Bounds.Width > 0 ? Bounds.Width : Width;
                _attachedViewModel.UpdateViewportWidth(width);
                SyncNavigationUiFromViewModel();
                ViewModelTaskHelpers.FireAndForgetSafe(() => _attachedViewModel.InitializeAsync());
            }
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        var closeGuard = _injectedCloseGuard ?? _attachedViewModel?.ActiveRunCloseGuard;
        if (e.Cancel
            || _settingsService is null
            || closeGuard?.ShouldInterceptClose(e.CloseReason) == true)
        {
            return;
        }

        var captured = _windowBoundsManager.CaptureFromWindow(this, _lastNormalBounds, _wasMaximizedBeforeMinimize);
        if (captured is null)
        {
            return;
        }

        // Complete the final bounds write before window teardown/service disposal to avoid racing
        // AppStartupSession.Dispose() on process exit. Deadlock-free because JsonSettingsService
        // uses ConfigureAwait(false) and OnSettingsChanged marshals via non-blocking UIThread.Post.
        try
        {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            _settingsService
                .UpdateAsync(s => s with { Ui = s.Ui with { WindowBounds = captured } }, timeoutCts.Token)
                .GetAwaiter()
                .GetResult();
        }
        catch
        {
            // Never block application exit if settings persistence fails or times out on shutdown.
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        Opened -= OnWindowOpened;
        Closing -= OnWindowClosing;
        Closed -= OnWindowClosed;
        RemoveHandler(KeyDownEvent, OnWindowTunnelKeyDown);

        if (CleanPageView is not null)
        {
            CleanPageView.ModalDialogStateChanged -= OnCleanPageModalDialogStateChanged;
        }

        if (ReportPageView is not null)
        {
            ReportPageView.ModalDialogStateChanged -= OnReportPageModalDialogStateChanged;
        }

        if (BackupsPageView is not null)
        {
            BackupsPageView.ModalDialogStateChanged -= OnBackupsPageModalDialogStateChanged;
        }

        if (SkipListPageView is not null)
        {
            SkipListPageView.ModalDialogStateChanged -= OnSkipListPageModalDialogStateChanged;
        }

        if (SettingsPageView is not null)
        {
            SettingsPageView.ModalDialogStateChanged -= OnSettingsPageModalDialogStateChanged;
        }

        if (LiveLogDrawer is not null)
        {
            LiveLogDrawer.ModalDialogStateChanged -= OnLiveLogDrawerModalDialogStateChanged;
        }

        _isCloseGuardModalOpen = false;
        _isCleanPageModalOpen = false;
        _isReportPageModalOpen = false;
        _isBackupsPageModalOpen = false;
        _isSkipListPageModalOpen = false;
        _isSettingsPageModalOpen = false;
        _isLiveLogDrawerModalOpen = false;
        _isModalDialogOpen = false;

        _closeGuardAttachment?.Dispose();
        _closeGuardAttachment = null;

        var vmToDispose = _attachedViewModel;
        AttachViewModel(null);
        vmToDispose?.Dispose();
    }

    private void AttachViewModel(MainWindowViewModel? next)
    {
        if (ReferenceEquals(_attachedViewModel, next))
        {
            return;
        }

        if (_attachedViewModel is not null)
        {
            _attachedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _attachedViewModel.AutoSwitchedToReport -= OnAutoSwitchedToReport;
            _attachedViewModel.SettingsPage.ResetWindowLayoutRequested -= OnResetWindowLayoutRequested;
            _attachedViewModel.IsModalDialogOpen = false;
        }

        _attachedViewModel = next;

        if (_attachedViewModel is not null)
        {
            _attachedViewModel.IsModalDialogOpen = _isModalDialogOpen;
            _attachedViewModel.PropertyChanged += OnViewModelPropertyChanged;
            _attachedViewModel.AutoSwitchedToReport += OnAutoSwitchedToReport;
            _attachedViewModel.SettingsPage.ResetWindowLayoutRequested += OnResetWindowLayoutRequested;

            if (Bounds.Width > 0)
            {
                _attachedViewModel.UpdateViewportWidth(Bounds.Width);
            }
            else if (Width > 0 && double.IsFinite(Width))
            {
                _attachedViewModel.UpdateViewportWidth(Width);
            }

            SyncNavigationUiFromViewModel();
            if (_initializedOnOpen)
            {
                AttachCloseGuard();
            }
        }
    }

    private void AttachCloseGuard()
    {
        _closeGuardAttachment?.Dispose();
        _closeGuardAttachment = null;

        var closeGuard = _injectedCloseGuard ?? _attachedViewModel?.ActiveRunCloseGuard;
        if (closeGuard is not null)
        {
            _closeGuardAttachment = closeGuard.AttachToWindow(this, ConfirmActiveRunCloseAsync);
        }
    }

    private async Task<bool> ConfirmActiveRunCloseAsync(ActiveRunClosePrompt prompt)
    {
        if (CloseConfirmationHandler is { } customHandler)
        {
            SetCloseGuardModalOpen(true);
            try
            {
                return await customHandler(prompt);
            }
            finally
            {
                SetCloseGuardModalOpen(false);
            }
        }

        SetCloseGuardModalOpen(true);
        try
        {
            var dialog = new FAContentDialog
            {
                Title = prompt.Title,
                Content = prompt.Message,
                PrimaryButtonText = "Cancel Run & Exit",
                CloseButtonText = "Keep Running",
                DefaultButton = FAContentDialogButton.Close
            };

            var result = await dialog.ShowAsync(this);
            return result == FAContentDialogResult.Primary;
        }
        finally
        {
            SetCloseGuardModalOpen(false);
        }
    }

    private void OnCleanPageModalDialogStateChanged(object? sender, bool isOpen)
    {
        _isCleanPageModalOpen = isOpen;
        SyncModalDialogState();
    }

    private void OnReportPageModalDialogStateChanged(object? sender, bool isOpen)
    {
        _isReportPageModalOpen = isOpen;
        SyncModalDialogState();
    }

    private void OnBackupsPageModalDialogStateChanged(object? sender, bool isOpen)
    {
        _isBackupsPageModalOpen = isOpen;
        SyncModalDialogState();
    }

    private void OnSkipListPageModalDialogStateChanged(object? sender, bool isOpen)
    {
        _isSkipListPageModalOpen = isOpen;
        SyncModalDialogState();
    }

    private void OnSettingsPageModalDialogStateChanged(object? sender, bool isOpen)
    {
        _isSettingsPageModalOpen = isOpen;
        SyncModalDialogState();
    }

    private void OnLiveLogDrawerModalDialogStateChanged(object? sender, bool isOpen)
    {
        _isLiveLogDrawerModalOpen = isOpen;
        SyncModalDialogState();
    }

    private void SetCloseGuardModalOpen(bool isOpen)
    {
        _isCloseGuardModalOpen = isOpen;
        SyncModalDialogState();
    }

    private void SyncModalDialogState()
    {
        _isModalDialogOpen = _isCloseGuardModalOpen
            || _isCleanPageModalOpen
            || _isReportPageModalOpen
            || _isBackupsPageModalOpen
            || _isSkipListPageModalOpen
            || _isSettingsPageModalOpen
            || _isLiveLogDrawerModalOpen;
        if (_attachedViewModel is not null)
        {
            _attachedViewModel.IsModalDialogOpen = _isModalDialogOpen;
        }
    }

    private void RegisterLandmarks()
    {
        if (WorkbenchNavigationView is not null)
        {
            _landmarkCycler.RegisterLandmark(WorkbenchLandmarkId.LeftRail, WorkbenchNavigationView, () => NavCleanItem);
        }

        if (EnvironmentRibbon is not null)
        {
            _landmarkCycler.RegisterLandmark(WorkbenchLandmarkId.TopRibbon, EnvironmentRibbon);
        }

        if (MainContentHost is not null)
        {
            _landmarkCycler.RegisterLandmark(WorkbenchLandmarkId.MainContent, MainContentHost);
        }

        SyncInspectorLandmark();

        if (LiveLogDrawer is not null)
        {
            _landmarkCycler.RegisterLandmark(WorkbenchLandmarkId.LiveLogDrawer, LiveLogDrawer);
        }
    }

    private void SyncInspectorLandmark()
    {
        var inspectorContainer = _attachedViewModel?.SelectedSection switch
        {
            NavigationSection.Report => ReportPageView?.DetailPaneContainer,
            NavigationSection.Clean => CleanPageView?.InspectorContainer,
            _ => null
        };

        if (inspectorContainer is not null)
        {
            _landmarkCycler.RegisterLandmark(WorkbenchLandmarkId.Inspector, inspectorContainer);
        }
        else
        {
            _landmarkCycler.UnregisterLandmark(WorkbenchLandmarkId.Inspector);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.SelectedSection)
            or nameof(MainWindowViewModel.IsNavigationRailCompact))
        {
            SyncNavigationUiFromViewModel();
        }
    }

    private void OnAutoSwitchedToReport(object? sender, AutoSwitchReportEventArgs e)
    {
        SyncNavigationUiFromViewModel();

        if (e.ShouldMoveFocus && !_isModalDialogOpen)
        {
            if (ReportPageView?.FocusSummaryHeading() != true)
            {
                Dispatcher.UIThread.Post(
                    () =>
                    {
                        if (!_isModalDialogOpen && _attachedViewModel?.SelectedSection == NavigationSection.Report)
                        {
                            ReportPageView?.FocusSummaryHeading();
                        }
                    },
                    DispatcherPriority.Loaded);
            }
        }
    }

    private void OnResetWindowLayoutRequested(object? sender, EventArgs e)
    {
        var placement = _windowBoundsManager.ApplyToWindow(this, persisted: null);
        _lastNormalBounds = new WindowBoundsSettings(
            X: placement.Position.X,
            Y: placement.Position.Y,
            Width: placement.Width,
            Height: placement.Height,
            IsMaximized: false);
    }

    private void OnNavigationSelectionChanged(object? sender, FANavigationViewSelectionChangedEventArgs e)
    {
        if (_isSyncingNavigationSelection || _attachedViewModel is null)
        {
            return;
        }

        if (e.SelectedItem is FANavigationViewItem { Tag: NavigationSection section })
        {
            _attachedViewModel.NavigateToSection(section);
            FocusPrimaryControlForSection(section);
        }
    }

    private void SyncNavigationUiFromViewModel()
    {
        if (_attachedViewModel is null)
        {
            return;
        }

        _isSyncingNavigationSelection = true;
        try
        {
            if (WorkbenchNavigationView is not null)
            {
                var desiredDisplayMode = _attachedViewModel.IsNavigationRailCompact
                    ? FANavigationViewPaneDisplayMode.LeftCompact
                    : FANavigationViewPaneDisplayMode.Left;

                if (WorkbenchNavigationView.PaneDisplayMode != desiredDisplayMode)
                {
                    WorkbenchNavigationView.PaneDisplayMode = desiredDisplayMode;
                }

                var targetItem = _attachedViewModel.SelectedSection switch
                {
                    NavigationSection.Clean => NavCleanItem,
                    NavigationSection.Report => NavReportItem,
                    NavigationSection.Backups => NavBackupsItem,
                    NavigationSection.SkipList => NavSkipListItem,
                    NavigationSection.Settings => NavSettingsItem,
                    _ => NavCleanItem
                };

                if (!ReferenceEquals(WorkbenchNavigationView.SelectedItem, targetItem))
                {
                    WorkbenchNavigationView.SelectedItem = targetItem;
                }
            }

            if (CleanPageView is not null) CleanPageView.IsVisible = _attachedViewModel.SelectedSection == NavigationSection.Clean;
            if (ReportPageView is not null) ReportPageView.IsVisible = _attachedViewModel.SelectedSection == NavigationSection.Report;
            if (BackupsPageView is not null) BackupsPageView.IsVisible = _attachedViewModel.SelectedSection == NavigationSection.Backups;
            if (SkipListPageView is not null) SkipListPageView.IsVisible = _attachedViewModel.SelectedSection == NavigationSection.SkipList;
            if (SettingsPageView is not null) SettingsPageView.IsVisible = _attachedViewModel.SelectedSection == NavigationSection.Settings;

            SyncInspectorLandmark();
        }
        finally
        {
            _isSyncingNavigationSelection = false;
        }
    }

    private void OnWindowTunnelKeyDown(object? sender, KeyEventArgs e)
    {
        if (_attachedViewModel is null)
        {
            return;
        }

        var vm = _attachedViewModel;
        var isFocusInLogDrawer = IsFocusWithinLiveLogDrawer(e.Source);
        var isTextInputFocused = _shortcutRouter.IsTextInputElement(e.Source);
        var hasFocusedDrawerSearch = isFocusInLogDrawer
            && vm.LiveLogDrawer is not null
            && !string.IsNullOrWhiteSpace(vm.LiveLogDrawer.SearchQuery);
        var hasFocusedPageSearch = !isFocusInLogDrawer
            && isTextInputFocused
            && !string.IsNullOrWhiteSpace(vm.CurrentPageViewModel.SearchQuery);
        var hasClearableSearch = isTextInputFocused
            ? (hasFocusedDrawerSearch || hasFocusedPageSearch)
            : (!string.IsNullOrWhiteSpace(vm.CurrentPageViewModel.SearchQuery)
                || (vm.LiveLogDrawer is not null && !string.IsNullOrWhiteSpace(vm.LiveLogDrawer.SearchQuery)));

        var isCleanRowContextMenuOpen = CleanPageView?.ActiveRowContextMenu?.IsOpen == true;
        var isReportRecordContextMenuOpen = ReportPageView?.ActiveRecordContextMenu?.IsOpen == true;
        var isReportFlyoutOpen = ReportPageView?.HasOpenFlyout == true;
        var isPopoverOpen = vm.EnvironmentRibbon.IsOutputPopoverOpen
            || isCleanRowContextMenuOpen
            || isReportRecordContextMenuOpen
            || isReportFlyoutOpen;

        var context = new KeyboardShortcutContext
        {
            IsRunActive = vm.IsRunActive,
            CanStartDryRun = vm.EnvironmentRibbon.DryRunCommand.CanExecute(null),
            IsPopoverOpen = isPopoverOpen,
            IsModalDialogOpen = _isModalDialogOpen,
            IsDrawerOrInspectorDismissible = vm.IsLogDrawerExpanded,
            HasClearableSearchOrSelection = hasClearableSearch,
            IsTextInputFocused = isTextInputFocused
        };

        var handlers = new KeyboardShortcutHandlers
        {
            SwitchView = view =>
            {
                var section = (NavigationSection)(int)view;
                vm.NavigateToSection(section);
                FocusPrimaryControlForSection(section);
                return true;
            },
            CycleLandmark = forward => _landmarkCycler.Cycle(forward),
            ToggleLiveLogDrawer = () =>
            {
                vm.ToggleLogDrawerCommand.Execute(null);
                return true;
            },
            FocusActiveSearch = () => FocusActiveSearchBox(e.Source),
            RefreshActiveView = () =>
            {
                if (vm.CurrentPageViewModel.RefreshCommand.CanExecute(null))
                {
                    vm.CurrentPageViewModel.RefreshCommand.Execute(null);
                    return true;
                }

                return false;
            },
            StartDryRun = () =>
            {
                if (vm.EnvironmentRibbon.DryRunCommand.CanExecute(null))
                {
                    vm.EnvironmentRibbon.DryRunCommand.Execute(null);
                    return true;
                }

                return false;
            },
            ClosePopover = () =>
            {
                if (CleanPageView?.ActiveRowContextMenu is { IsOpen: true } rowContextMenu)
                {
                    rowContextMenu.Close();
                    return true;
                }

                if (ReportPageView?.ActiveRecordContextMenu is { IsOpen: true } recordContextMenu)
                {
                    recordContextMenu.Close();
                    return true;
                }

                if (ReportPageView?.TryDismissOpenFlyout() == true)
                {
                    return true;
                }

                return vm.TryDismissOpenPopover();
            },
            CloseDrawerOrInspector = () =>
            {
                if (vm.IsLogDrawerExpanded)
                {
                    vm.IsLogDrawerExpanded = false;
                    return true;
                }

                return false;
            },
            ClearSearchOrSelection = () =>
            {
                if (isFocusInLogDrawer
                    && vm.LiveLogDrawer is not null
                    && !string.IsNullOrWhiteSpace(vm.LiveLogDrawer.SearchQuery))
                {
                    vm.LiveLogDrawer.ClearSearch();
                    return true;
                }

                if (!string.IsNullOrWhiteSpace(vm.CurrentPageViewModel.SearchQuery))
                {
                    vm.CurrentPageViewModel.ClearSearch();
                    return true;
                }

                if (vm.LiveLogDrawer is not null && !string.IsNullOrWhiteSpace(vm.LiveLogDrawer.SearchQuery))
                {
                    vm.LiveLogDrawer.ClearSearch();
                    return true;
                }

                return false;
            }
        };

        _shortcutRouter.HandleKeyDown(e, context, handlers);
    }

    private bool FocusActiveSearchBox(object? eventSource)
    {
        if (_attachedViewModel is null)
        {
            return false;
        }

        if (_attachedViewModel.IsLogDrawerExpanded && IsFocusWithinLiveLogDrawer(eventSource))
        {
            if (_attachedViewModel.LiveLogDrawer is { } drawerVm)
            {
                drawerVm.RequestFocusSearch();
                if (!ReferenceEquals(LiveLogDrawer?.DataContext, drawerVm))
                {
                    LiveLogDrawer?.FocusSearchBox();
                }

                return true;
            }

            return LiveLogDrawer?.FocusSearchBox() == true;
        }

        return _attachedViewModel.SelectedSection switch
        {
            NavigationSection.Clean => CleanPageView?.FocusSearchBox() == true,
            NavigationSection.Report => FocusReportRecordsSearch(),
            NavigationSection.SkipList => SkipListPageView?.FocusSearchBox() == true,
            _ => false
        };
    }

    private bool FocusReportRecordsSearch()
    {
        if (_attachedViewModel is null)
        {
            return false;
        }

        var reportVm = _attachedViewModel.ReportPage;
        if (!reportVm.HasContent)
        {
            return false;
        }

        reportVm.RequestFocusRecordsSearch();
        if (!ReferenceEquals(ReportPageView?.DataContext, reportVm))
        {
            ReportPageView?.FocusSearchBox();
        }

        return true;
    }

    private bool IsFocusWithinLiveLogDrawer(object? eventSource)
    {
        if (LiveLogDrawer is null)
        {
            return false;
        }

        if (LiveLogDrawer.IsKeyboardFocusWithin)
        {
            return true;
        }

        return eventSource is Visual visual
            && (ReferenceEquals(visual, LiveLogDrawer) || LiveLogDrawer.IsVisualAncestorOf(visual));
    }

    private void FocusPrimaryControlForSection(NavigationSection section)
    {
        if (TryFocusPrimaryControlForSection(section))
        {
            return;
        }

        // Pages other than Clean start with IsVisible="False", so their templates and visual
        // descendants are not materialized until layout runs after becoming visible.
        MainContentHost?.UpdateLayout();
        if (TryFocusPrimaryControlForSection(section))
        {
            return;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (!_isModalDialogOpen && _attachedViewModel?.SelectedSection == section)
                {
                    _ = TryFocusPrimaryControlForSection(section);
                }
            },
            DispatcherPriority.Loaded);
    }

    private bool TryFocusPrimaryControlForSection(NavigationSection section)
        => section switch
        {
            NavigationSection.Clean => CleanPageView?.FocusPrimaryControl() == true,
            NavigationSection.Report => ReportPageView?.FocusSummaryHeading() == true,
            NavigationSection.Backups => BackupsPageView?.FocusPrimaryControl() == true,
            NavigationSection.SkipList => SkipListPageView?.FocusPrimaryControl() == true,
            NavigationSection.Settings => SettingsPageView?.FocusPrimaryControl() == true,
            _ => false
        };

    private void CaptureLastNormalBounds()
    {
        if (WindowState == WindowState.Normal
            && Bounds.Width > 0
            && Bounds.Height > 0
            && double.IsFinite(Bounds.Width)
            && double.IsFinite(Bounds.Height))
        {
            _lastNormalBounds = new WindowBoundsSettings(
                Position.X,
                Position.Y,
                Bounds.Width,
                Bounds.Height,
                IsMaximized: false);
        }
    }
}
