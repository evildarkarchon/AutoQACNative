using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Composition;
using AutoQACNative.App.Execution;
using AutoQACNative.App.Input;
using AutoQACNative.App.Services;
using AutoQACNative.App.Tests.ViewModels;
using AutoQACNative.App.ViewModels;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.App.Views;
using AutoQACNative.App.Windowing;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.LoadOrder;
using AutoQACNative.Core.Logging;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Windowing;
using FluentIcons.Avalonia.Fluent;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Shell;

[Collection("HeadlessMainWindow")]
public sealed class SplitWorkbenchShellIntegrationTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly IAppPaths _appPaths;

    public SplitWorkbenchShellIntegrationTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"Shell_{Guid.NewGuid():N}");
        var appDir = Path.Combine(_sandboxRoot, "app");
        Directory.CreateDirectory(appDir);

        _appPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = Path.Combine(_sandboxRoot, "config"),
            LocalAppDataDirectory = Path.Combine(_sandboxRoot, "localappdata"),
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });
    }

    public void Dispose()
    {
        HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    [AvaloniaFact]
    public void MainWindow_BootsOnClean_WithFAAppWindowChrome_5NavItems_Landmarks_AndLiveRegion()
    {
        using var provider = ServiceCompositionRoot.BuildServiceProvider(_appPaths);
        var window = CreateDiMainWindow(provider);

        window.Show();
        try
        {
            window.ShouldBeAssignableTo<FAAppWindow>();
            window.Title.ShouldBe("AutoQACNative");
            window.TitleBar.ExtendsContentIntoTitleBar.ShouldBeTrue();
            window.TitleBar.Height.ShouldBe(32);

            var vm = (MainWindowViewModel)window.DataContext!;
            vm.SelectedSection.ShouldBe(NavigationSection.Clean);

            var navView = window.FindControl<FANavigationView>("WorkbenchNavigationView");
            navView.ShouldNotBeNull();
            navView!.MenuItems.Count.ShouldBe(5);
            AutomationProperties.GetLandmarkType(navView).ShouldBe(AutomationLandmarkType.Navigation);
            AutomationProperties.GetAccessibilityView(navView).ShouldBe(AccessibilityView.Control);

            var ribbon = window.FindControl<Control>("EnvironmentRibbon");
            ribbon.ShouldNotBeNull();
            AutomationProperties.GetLandmarkType(ribbon!).ShouldBe(AutomationLandmarkType.Banner);
            AutomationProperties.GetAccessibilityView(ribbon!).ShouldBe(AccessibilityView.Control);

            var mainHost = window.FindControl<Control>("MainContentHost");
            mainHost.ShouldNotBeNull();
            AutomationProperties.GetLandmarkType(mainHost!).ShouldBe(AutomationLandmarkType.Main);
            AutomationProperties.GetAccessibilityView(mainHost!).ShouldBe(AccessibilityView.Control);

            var liveRegion = window.FindControl<UiaLiveRegionHost>("LiveRegionHost");
            liveRegion.ShouldNotBeNull();
            liveRegion!.Service.ShouldBeSameAs(vm.UiaAnnouncements);

            var titleBarText = window.FindControl<TextBlock>("TitleBarDisplayTextBlock");
            titleBarText.ShouldNotBeNull();
            titleBarText!.Text.ShouldNotBeNull();
            titleBarText.Text!.ShouldContain("AutoQACNative");
            titleBarText.Text!.ShouldContain(vm.SelectedGame!.DisplayName);

            window.FindControl<Control>("CleanPageView")!.IsVisible.ShouldBeTrue();
            window.FindControl<Control>("ReportPageView")!.IsVisible.ShouldBeFalse();
            window.FindControl<Control>("BackupsPageView")!.IsVisible.ShouldBeFalse();
            window.FindControl<Control>("SkipListPageView")!.IsVisible.ShouldBeFalse();
            window.FindControl<Control>("SettingsPageView")!.IsVisible.ShouldBeFalse();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public void MainWindow_SwitchesThemesAcrossLightDarkAndHighContrast_AcrossAll5ViewsWithoutErrors()
    {
        var themeProbe = new FakeThemePlatformProbe();
        using var themeService = new ThemeService(themeProbe);
        var reducedMotionProbe = Substitute.For<IReducedMotionPlatformProbe>();
        var reducedMotion = new WindowsReducedMotionService(reducedMotionProbe);

        var app = Application.Current!;
        var originalVariant = app.RequestedThemeVariant;

        themeService.Initialize(app, UiPreferences.Default);
        themeService.ThemeChanged += (_, s) => reducedMotion.SetHighContrastOverride(s.IsHighContrastActive);

        using var provider = ServiceCompositionRoot.BuildServiceProvider(_appPaths);
        var vm = provider.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow(
            vm,
            themeService,
            provider.GetRequiredService<IWindowBoundsManager>(),
            provider.GetRequiredService<IActiveRunCloseGuard>(),
            provider.GetRequiredService<IKeyboardShortcutRouter>(),
            provider.GetRequiredService<ILandmarkFocusCycler>(),
            provider.GetRequiredService<IUiaAnnouncementService>(),
            provider.GetRequiredService<ISettingsService>());

        window.Show();
        try
        {
            ThemeVariant[] variants =
            [
                ThemeVariant.Light,
                ThemeVariant.Dark,
                FluentAvaloniaTheme.HighContrastTheme
            ];

            foreach (var variant in variants)
            {
                if (variant == FluentAvaloniaTheme.HighContrastTheme)
                {
                    themeProbe.SetHighContrast(true);
                    reducedMotion.IsReducedMotionEnabled.ShouldBeTrue();
                }
                else
                {
                    themeProbe.SetHighContrast(false);
                    themeService.SetThemeMode(variant == ThemeVariant.Dark ? AppThemeMode.Dark : AppThemeMode.Light);
                }

                app.RequestedThemeVariant.ShouldBe(variant);

                foreach (var section in Enum.GetValues<NavigationSection>())
                {
                    vm.NavigateToSection(section);
                    vm.IsLogDrawerExpanded = true;
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                }

                window.TryFindResource("WorkbenchSurfaceCardBrush", variant, out var cardBrush).ShouldBeTrue();
                cardBrush.ShouldNotBeNull();
                window.TryFindResource("FocusRingBrush", variant, out var focusBrush).ShouldBeTrue();
                focusBrush.ShouldNotBeNull();
            }
        }
        finally
        {
            themeProbe.SetHighContrast(false);
            app.RequestedThemeVariant = originalVariant;
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public void MainWindow_VisualTreeAccessibilityAudit_ExposesAccessibleNamesAndRawDecorativeIcons()
    {
        using var provider = ServiceCompositionRoot.BuildServiceProvider(_appPaths);
        var window = CreateDiMainWindow(provider);
        var vm = (MainWindowViewModel)window.DataContext!;

        window.Show();
        try
        {
            vm.IsLogDrawerExpanded = true;

            foreach (var section in Enum.GetValues<NavigationSection>())
            {
                vm.NavigateToSection(section);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                foreach (var descendant in window.GetVisualDescendants())
                {
                    if (descendant is SymbolIcon icon)
                    {
                        var view = AutomationProperties.GetAccessibilityView(icon);
                        view.ShouldBe(AccessibilityView.Raw, $"Decorative SymbolIcon ({icon.Symbol}) must use AccessibilityView.Raw.");
                    }

                    if (descendant is Button button && button.IsVisible && button.IsEffectivelyVisible && button.Focusable)
                    {
                        var hasVisibleText = button.Content is string s && !string.IsNullOrWhiteSpace(s)
                            || button.GetVisualDescendants().OfType<TextBlock>().Any(static tb => tb.IsVisible && !string.IsNullOrWhiteSpace(tb.Text));
                        var autoName = AutomationProperties.GetName(button);
                        var labeledBy = AutomationProperties.GetLabeledBy(button);

                        if (!hasVisibleText)
                        {
                            (string.IsNullOrWhiteSpace(autoName) && labeledBy is null)
                                .ShouldBeFalse($"Icon-only {button.GetType().Name} '{button.Name ?? "(unnamed)"}' (TemplatedParent={button.TemplatedParent?.GetType().Name ?? "none"}) must expose AutomationProperties.Name or LabeledBy.");
                        }
                    }

                    if (descendant is TextBox textBox && textBox.IsVisible)
                    {
                        var autoName = AutomationProperties.GetName(textBox);
                        var labeledBy = AutomationProperties.GetLabeledBy(textBox);
                        (string.IsNullOrWhiteSpace(autoName) && labeledBy is null)
                            .ShouldBeFalse($"TextBox '{textBox.Name ?? "(unnamed)"}' must expose AutomationProperties.Name or LabeledBy.");
                    }
                }
            }
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public void MainWindow_ResponsiveCollapse_CollapsesRailBelow1100AndInspectorBelow1024()
    {
        using var provider = ServiceCompositionRoot.BuildServiceProvider(_appPaths);
        var window = CreateDiMainWindow(provider);
        var vm = (MainWindowViewModel)window.DataContext!;

        window.Show();
        try
        {
            var navView = window.FindControl<FANavigationView>("WorkbenchNavigationView")!;
            var cleanView = window.FindControl<Views.Pages.CleanView>("CleanPageView")!;
            var inspector = cleanView.InspectorContainer!;

            vm.UpdateViewportWidth(1200);
            navView.PaneDisplayMode.ShouldBe(FANavigationViewPaneDisplayMode.Left);
            inspector.IsVisible.ShouldBeTrue();

            vm.UpdateViewportWidth(1060);
            navView.PaneDisplayMode.ShouldBe(FANavigationViewPaneDisplayMode.LeftCompact);
            inspector.IsVisible.ShouldBeTrue();

            vm.UpdateViewportWidth(980);
            navView.PaneDisplayMode.ShouldBe(FANavigationViewPaneDisplayMode.LeftCompact);
            inspector.IsVisible.ShouldBeFalse();

            vm.UpdateViewportWidth(1200);
            navView.PaneDisplayMode.ShouldBe(FANavigationViewPaneDisplayMode.Left);
            inspector.IsVisible.ShouldBeTrue();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public void MainWindow_KeyboardShortcuts_RouteViewsDrawerSearchRefreshDryRun_NoLiveClean_AndEscSafety()
    {
        var harness = CreateMockedWindow();
        var window = harness.Window;
        var vm = harness.ViewModel;

        var dryRunCount = 0;
        var cleanCount = 0;
        var refreshCount = 0;
        vm.EnvironmentRibbon.DryRunRequested += (_, _) => dryRunCount++;
        vm.EnvironmentRibbon.CleanRequested += (_, _) => cleanCount++;
        vm.CleanPage.RefreshRequested += (_, _) => refreshCount++;
        vm.EnvironmentRibbon.QueuedPluginCount = 2;

        window.Show();
        try
        {
            // Ctrl+2..Ctrl+5, Ctrl+1 view navigation.
            RaiseTunnelKey(window, Key.D2, KeyModifiers.Control);
            vm.SelectedSection.ShouldBe(NavigationSection.Report);

            RaiseTunnelKey(window, Key.D3, KeyModifiers.Control);
            vm.SelectedSection.ShouldBe(NavigationSection.Backups);

            RaiseTunnelKey(window, Key.D4, KeyModifiers.Control);
            vm.SelectedSection.ShouldBe(NavigationSection.SkipList);

            RaiseTunnelKey(window, Key.D5, KeyModifiers.Control);
            vm.SelectedSection.ShouldBe(NavigationSection.Settings);

            RaiseTunnelKey(window, Key.D1, KeyModifiers.Control);
            vm.SelectedSection.ShouldBe(NavigationSection.Clean);

            // Ctrl+L toggles Live Log Drawer.
            vm.IsLogDrawerExpanded.ShouldBeFalse();
            RaiseTunnelKey(window, Key.L, KeyModifiers.Control);
            vm.IsLogDrawerExpanded.ShouldBeTrue();

            // F5 refreshes active view.
            RaiseTunnelKey(window, Key.F5, KeyModifiers.None);
            refreshCount.ShouldBe(1);

            // Ctrl+Shift+D triggers Dry Run.
            RaiseTunnelKey(window, Key.D, KeyModifiers.Control | KeyModifiers.Shift);
            dryRunCount.ShouldBe(1);

            // Live Clean intentionally has NO global hotkey.
            RaiseTunnelKey(window, Key.C, KeyModifiers.Control | KeyModifiers.Shift);
            RaiseTunnelKey(window, Key.Enter, KeyModifiers.Control);
            cleanCount.ShouldBe(0);

            // Hierarchical Esc: Popover -> Drawer -> Search, NEVER cancelling active runs.
            vm.EnvironmentRibbon.ToggleOutputPopoverCommand.Execute(null);
            vm.CleanPage.SearchQuery = "Dawnguard";
            vm.BeginRun(CleaningMode.DryRun, totalPlugins: 2);
            vm.EnvironmentRibbon.IsOutputPopoverOpen.ShouldBeFalse(); // run auto-closes popover

            vm.IsLogDrawerExpanded = true;
            RaiseTunnelKey(window, Key.Escape, KeyModifiers.None);
            vm.IsLogDrawerExpanded.ShouldBeFalse();
            vm.IsRunActive.ShouldBeTrue();
            vm.IsCancelRequested.ShouldBeFalse();

            RaiseTunnelKey(window, Key.Escape, KeyModifiers.None);
            vm.CleanPage.SearchQuery.ShouldBeEmpty();
            vm.IsRunActive.ShouldBeTrue();
            vm.IsCancelRequested.ShouldBeFalse();

            vm.CompleteRun(autoSwitchToReport: false);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_LiveLogDrawer_CtrlLAcrossAllViews_ContextualCtrlFAndEsc_ModalGuard_AndHeightPersistence()
    {
        var ct = TestContext.Current.CancellationToken;
        var initialSettings = new InMemorySettingsService(new AppSettings
        {
            Ui = UiPreferences.Default with { LogDrawerHeight = 310 }
        });
        var diagService = Substitute.For<IDiagnosticBundleService>();
        diagService.PreviewBundleAsync(Arg.Any<DiagnosticBundleRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.ArgAt<DiagnosticBundleRequest>(0);
                return Task.FromResult(new DiagnosticBundlePreview(
                    TargetGame: req.TargetGame,
                    SuggestedArchiveFileName: "AutoQACNative_Diagnostics_2026-12-03_10-00-00.zip",
                    RedactPaths: req.RedactPaths,
                    Entries:
                    [
                        new DiagnosticBundleEntryPreview("diagnostics.json", DiagnosticBundleEntryKind.Metadata, "Diagnostic metadata", 512, req.RedactPaths)
                    ],
                    PrivacyNotes: ["Plugin filenames remain unredacted for diagnosis."],
                    ExcludedCategories: ["Plugin binaries", "Backups"],
                    ExcludesPluginBinariesAndBackups: true,
                    LatestReportIncluded: false,
                    LatestReportTruncated: false));
            });
        var harness = CreateMockedWindow(
            settingsService: initialSettings,
            diagnosticBundleService: diagService);
        var window = harness.Window;
        var vm = harness.ViewModel;

        // Seed a completed report so ReportPage has content and starts on Summary tab.
        vm.ReportPage.SetCompletedRun(new CleaningRunReport
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.DryRun,
            DataDirectory = @"C:\Games\SkyrimSE\Data",
            StartedAtUtc = DateTimeOffset.UtcNow,
            CompletedAtUtc = DateTimeOffset.UtcNow,
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("ModA.esp"),
                    Status = CleaningStatus.WouldClean,
                    ItmCount = 1,
                    PassesExecuted = 1
                }
            ]
        });

        var reportSearchFocusRequested = 0;
        vm.ReportPage.FocusRecordsSearchRequested += (_, _) => reportSearchFocusRequested++;

        var drawerSearchFocusRequested = 0;
        vm.LiveLogDrawer!.FocusSearchRequested += (_, _) => drawerSearchFocusRequested++;

        window.Show();
        try
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            // Restored persisted height on startup while starting collapsed.
            vm.IsLogDrawerExpanded.ShouldBeFalse();
            vm.LogDrawerHeight.ShouldBe(310);
            vm.LiveLogDrawer.DrawerHeight.ShouldBe(310);

            var drawerView = window.FindControl<Views.Shell.LiveLogDrawerView>("LiveLogDrawer")!;
            var expandedBody = drawerView.FindControl<Grid>("ExpandedDrawerBody")!;
            var drawerSearchBox = drawerView.FindControl<TextBox>("LogSearchBox")!;
            expandedBody.Height.ShouldBe(310);

            // Ctrl+L toggles Live Log Drawer from every one of the 5 workbench views.
            foreach (var section in Enum.GetValues<NavigationSection>())
            {
                vm.NavigateToSection(section);
                Dispatcher.UIThread.RunJobs();

                var before = vm.IsLogDrawerExpanded;
                RaiseTunnelKey(window, Key.L, KeyModifiers.Control);
                vm.IsLogDrawerExpanded.ShouldBe(!before);

                RaiseTunnelKey(window, Key.L, KeyModifiers.Control);
                vm.IsLogDrawerExpanded.ShouldBe(before);
            }

            // Contextual Ctrl+F on Clean focuses Clean's QueueSearchBox (not drawer).
            vm.NavigateToSection(NavigationSection.Clean);
            vm.IsLogDrawerExpanded = true;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var cleanView = window.FindControl<Views.Pages.CleanView>("CleanPageView")!;
            var cleanSearchBox = cleanView.FindControl<TextBox>("QueueSearchBox")!;
            RaiseTunnelKey(window, Key.F, KeyModifiers.Control);
            cleanSearchBox.IsFocused.ShouldBeTrue();
            drawerSearchFocusRequested.ShouldBe(0);

            // Contextual Ctrl+F on Report (while focus is outside drawer) invokes ReportViewModel.RequestFocusRecordsSearch()
            // switching detail tab to Records and raising FocusRecordsSearchRequested.
            vm.NavigateToSection(NavigationSection.Report);
            vm.ReportPage.SelectedDetailTab = ReportDetailTab.Summary;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var reportView = window.FindControl<Views.Pages.ReportView>("ReportPageView")!;
            reportView.FocusSummaryHeading();
            RaiseTunnelKey(window, Key.F, KeyModifiers.Control);
            vm.ReportPage.SelectedDetailTab.ShouldBe(ReportDetailTab.Records);
            reportSearchFocusRequested.ShouldBe(1);
            drawerSearchFocusRequested.ShouldBe(0);

            // Contextual Ctrl+F when expanded LiveLogDrawer has focus routes to drawer search.
            var levelFilter = drawerView.FindControl<ComboBox>("LevelFilterComboBox")!;
            levelFilter.Focus();
            Dispatcher.UIThread.RunJobs();
            RaiseTunnelKey(window, Key.F, KeyModifiers.Control, source: levelFilter);
            drawerSearchFocusRequested.ShouldBe(1);
            drawerSearchBox.IsFocused.ShouldBeTrue();

            // Esc while focused in drawer search box with non-empty text clears drawer search FIRST (leaving drawer expanded),
            // and 2nd Esc collapses the drawer (without cancelling any active run).
            vm.LiveLogDrawer.SearchQuery = "navmesh";
            vm.BeginRun(CleaningMode.DryRun, totalPlugins: 1);

            var esc1 = RaiseTunnelKey(window, Key.Escape, KeyModifiers.None, source: drawerSearchBox);
            esc1.Handled.ShouldBeTrue();
            vm.LiveLogDrawer.SearchQuery.ShouldBeEmpty();
            vm.IsLogDrawerExpanded.ShouldBeTrue();
            vm.IsRunActive.ShouldBeTrue();
            vm.IsCancelRequested.ShouldBeFalse();

            var esc2 = RaiseTunnelKey(window, Key.Escape, KeyModifiers.None, source: drawerSearchBox);
            esc2.Handled.ShouldBeTrue();
            vm.IsLogDrawerExpanded.ShouldBeFalse();
            vm.IsRunActive.ShouldBeTrue();
            vm.IsCancelRequested.ShouldBeFalse();

            vm.CompleteRun(autoSwitchToReport: false);

            // Committing drawer height persists to settings, updates MainWindowViewModel.LogDrawerHeight, and obeys echo guard.
            vm.IsLogDrawerExpanded = true;
            await vm.LiveLogDrawer.CommitDrawerHeightAsync(375, ct);
            Dispatcher.UIThread.RunJobs();

            initialSettings.Current.Ui.LogDrawerHeight.ShouldBe(375);
            vm.LogDrawerHeight.ShouldBe(375);
            vm.LiveLogDrawer.DrawerHeight.ShouldBe(375);
            expandedBody.Height.ShouldBe(375);

            // LiveLogDrawerView.ModalDialogStateChanged wires into MainWindow.SyncModalDialogState() and traps global shortcuts.
            var modalOpenedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var modalDecisionTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            drawerView.DiagnosticBundleDialogPresenter = _ =>
            {
                modalOpenedTcs.TrySetResult();
                return modalDecisionTcs.Task;
            };

            vm.NavigateToSection(NavigationSection.Clean);
            var exportTask = vm.LiveLogDrawer.ExportDiagnosticBundleCommand.ExecuteAsync(null);
            await modalOpenedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
            Dispatcher.UIThread.RunJobs();

            vm.IsModalDialogOpen.ShouldBeTrue();

            // Global shortcuts must be suppressed while the Diagnostic Bundle modal is open.
            RaiseTunnelKey(window, Key.D2, KeyModifiers.Control);
            vm.SelectedSection.ShouldBe(NavigationSection.Clean);
            RaiseTunnelKey(window, Key.L, KeyModifiers.Control);
            vm.IsLogDrawerExpanded.ShouldBeTrue();
            var modalEsc = RaiseTunnelKey(window, Key.Escape, KeyModifiers.None);
            modalEsc.Handled.ShouldBeFalse();

            modalDecisionTcs.TrySetResult(false);
            await exportTask.WaitAsync(TimeSpan.FromSeconds(2), ct);
            Dispatcher.UIThread.RunJobs();

            vm.IsModalDialogOpen.ShouldBeFalse();
            RaiseTunnelKey(window, Key.D2, KeyModifiers.Control);
            vm.SelectedSection.ShouldBe(NavigationSection.Report);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_ActiveRunCloseGuard_InterceptsCloseAndWaitsForAtomicCommitWindow()
    {
        var harness = CreateMockedWindow();
        var window = harness.Window;
        var vm = harness.ViewModel;

        var runTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelRequested = false;
        vm.RunCancellationRequested += (_, _) => cancelRequested = true;

        ActiveRunClosePrompt? receivedPrompt = null;
        window.CloseConfirmationHandler = prompt =>
        {
            receivedPrompt = prompt;
            return Task.FromResult(true);
        };

        var windowClosed = false;
        window.Closed += (_, _) => windowClosed = true;

        window.Show();
        vm.BeginRun(CleaningMode.LiveClean, totalPlugins: 3, runCompletionTask: runTcs.Task);
        vm.SetAtomicCommitWindow(true);

        // User triggers Close during non-cancellable atomic commit window.
        window.Close();
        Dispatcher.UIThread.RunJobs();

        receivedPrompt.ShouldNotBeNull();
        receivedPrompt!.IsInNonCancellableCommit.ShouldBeTrue();
        cancelRequested.ShouldBeTrue();
        windowClosed.ShouldBeFalse();

        // Releasing the atomic commit window and finishing the run allows teardown.
        vm.SetAtomicCommitWindow(false);
        runTcs.TrySetResult();

        await Task.Delay(50, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();

        windowClosed.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task MainWindow_SafetyBannerVsQuietFooter_RoutesCriticalBannerToAssertiveUiaAndKeepsLootQuiet()
    {
        var corruptUserlistSnapshot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(
            _sandboxRoot,
            TargetGame.SkyrimSE,
            customUserlistYaml: "plugins: [invalid");

        var harness = CreateMockedWindow(corruptUserlistSnapshot);
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.Show();
        try
        {
            await vm.InitializeAsync(TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();

            // Corrupt LOOT userlist stays strictly in QuietFooter; top SafetyBannerBar stays hidden.
            vm.QuietFooter.HasSubduedIssue.ShouldBeTrue();
            vm.SafetyBanners.HasBanners.ShouldBeFalse();
            window.FindControl<Control>("SafetyBannerBar")!.IsVisible.ShouldBeFalse();

            // Disabling in-place Backups surfaces a Critical SafetyBanner AND emits an Assertive UIA announcement.
            await vm.EnvironmentRibbon.SetBackupEnabledAsync(false);
            Dispatcher.UIThread.RunJobs();

            vm.SafetyBanners.HasCriticalBanner.ShouldBeTrue();
            window.FindControl<Control>("SafetyBannerBar")!.IsVisible.ShouldBeTrue();
            var liveRegion = window.FindControl<UiaLiveRegionHost>("LiveRegionHost")!;
            liveRegion.AssertiveRegion.Text.ShouldNotBeNull();
            liveRegion.AssertiveRegion.Text!.ShouldContain("In-Place Backups Disabled");
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_BoundsClampingAndResetWindowLayout_RestoresSafePlacement()
    {
        var boundsManager = new WindowBoundsManager();
        var primaryScreen = new ScreenDescriptor(
            Bounds: new PixelRect(0, 0, 1920, 1080),
            WorkingArea: new PixelRect(0, 0, 1920, 1040),
            Scaling: 1.5,
            IsPrimary: true,
            DisplayName: "Laptop 150%");

        // Off-screen persisted bounds clamp cleanly onto the primary screen's working area.
        var offscreenPersisted = new WindowBoundsSettings(-9000, -4000, 1200, 740, IsMaximized: false);
        var resolved = boundsManager.ResolvePlacement(offscreenPersisted, [primaryScreen]);
        resolved.WasClampedOrReset.ShouldBeTrue();
        resolved.Position.X.ShouldBeGreaterThanOrEqualTo(0);
        resolved.Position.Y.ShouldBeGreaterThanOrEqualTo(0);

        // Reset Window Layout command in SettingsViewModel clears persisted WindowBounds and triggers MainWindow reset.
        var harness = CreateMockedWindow();
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.Show();
        try
        {
            await vm.SettingsPage.ResetWindowLayoutCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            window.Width.ShouldBeGreaterThanOrEqualTo(WindowBoundsManager.MinWidth);
            window.Height.ShouldBeGreaterThanOrEqualTo(WindowBoundsManager.MinHeight);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [Fact]
    public void ServiceCompositionRoot_ResolvesAllShellThemeAccessibilityInputAndWindowingServices()
    {
        using var provider = ServiceCompositionRoot.BuildServiceProvider(_appPaths);

        provider.GetRequiredService<IThemeService>().ShouldBeSameAs(provider.GetRequiredService<IThemeService>());
        provider.GetRequiredService<IReducedMotionService>().ShouldBeSameAs(provider.GetRequiredService<IReducedMotionService>());
        provider.GetRequiredService<IUiaAnnouncementService>().ShouldBeSameAs(provider.GetRequiredService<IUiaAnnouncementService>());
        provider.GetRequiredService<IKeyboardShortcutRouter>().ShouldBeSameAs(provider.GetRequiredService<IKeyboardShortcutRouter>());
        provider.GetRequiredService<ILandmarkFocusCycler>().ShouldNotBeSameAs(provider.GetRequiredService<ILandmarkFocusCycler>());
        provider.GetRequiredService<IWindowBoundsManager>().ShouldBeSameAs(provider.GetRequiredService<IWindowBoundsManager>());
        provider.GetRequiredService<IActiveRunCloseGuard>().ShouldBeSameAs(provider.GetRequiredService<IActiveRunCloseGuard>());
        provider.GetRequiredService<IUiDispatcher>().ShouldBeSameAs(AvaloniaUiDispatcher.Instance);
        provider.GetRequiredService<CleanViewModel>().ShouldNotBeSameAs(provider.GetRequiredService<CleanViewModel>());

        using var vm = provider.GetRequiredService<MainWindowViewModel>();
        vm.LiveLogDrawer.ShouldNotBeNull();
        vm.ActiveRunCloseGuard.ShouldBeSameAs(provider.GetRequiredService<IActiveRunCloseGuard>());
        vm.UiaAnnouncements.ShouldBeSameAs(provider.GetRequiredService<IUiaAnnouncementService>());
    }

    [AvaloniaFact]
    public async Task MainWindow_RealJsonSettingsServiceUpdate_MarshalsToUiThreadAndBindsLogDrawerHeight()
    {
        using var provider = ServiceCompositionRoot.BuildServiceProvider(_appPaths);
        var settingsService = provider.GetRequiredService<ISettingsService>();
        await settingsService.LoadAsync(TestContext.Current.CancellationToken);

        var window = CreateDiMainWindow(provider);
        var vm = (MainWindowViewModel)window.DataContext!;

        window.Show();
        try
        {
            // Real JsonSettingsService.UpdateAsync uses ConfigureAwait(false) and fires SettingsChanged on a background thread.
            await settingsService.UpdateAsync(
                static s => s with
                {
                    BackupEnabled = false,
                    Ui = s.Ui with { LogDrawerHeight = 340 }
                },
                TestContext.Current.CancellationToken);

            Dispatcher.UIThread.RunJobs();

            vm.SafetyBanners.HasCriticalBanner.ShouldBeTrue();
            vm.LogDrawerHeight.ShouldBe(340);
            vm.LiveLogDrawer!.DrawerHeight.ShouldBe(340);

            var drawerView = window.FindControl<Views.Shell.LiveLogDrawerView>("LiveLogDrawer")!;
            var expandedBody = drawerView.FindControl<Grid>("ExpandedDrawerBody")!;
            expandedBody.Height.ShouldBe(340);

            // Reset window layout restores default 220 DIP height.
            await vm.SettingsPage.ResetWindowLayoutCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            vm.LogDrawerHeight.ShouldBe(UiPreferences.DefaultLogDrawerHeight);
            vm.LiveLogDrawer.DrawerHeight.ShouldBe(UiPreferences.DefaultLogDrawerHeight);
            expandedBody.Height.ShouldBe(UiPreferences.DefaultLogDrawerHeight);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_InterceptedCloseDoesNotSaveBounds_AndRealClosePersistsSynchronously()
    {
        var settings = new InMemorySettingsService();
        var harness = CreateMockedWindow(settingsService: settings);
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.CloseConfirmationHandler = _ => Task.FromResult(false);

        window.Show();
        try
        {
            vm.BeginRun(CleaningMode.LiveClean, totalPlugins: 2);
            var updatesBeforeInterceptedClose = settings.UpdateCallCount;

            // Close is intercepted by ActiveRunCloseGuard and declined -> must NOT save WindowBounds prematurely.
            window.Close();
            await Task.Delay(30, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();

            settings.UpdateCallCount.ShouldBe(updatesBeforeInterceptedClose);
            settings.Current.Ui.WindowBounds.ShouldBeNull();

            // Complete run and perform real close -> WindowBounds persisted synchronously before close finishes.
            vm.CompleteRun(autoSwitchToReport: false);
            window.Close();
            Dispatcher.UIThread.RunJobs();

            settings.Current.Ui.WindowBounds.ShouldNotBeNull();
        }
        finally
        {
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_LiveRunCompletion_AutoSwitchesToReportMovesFocusEmitsSinglePoliteSummary_AndRetainsCleanRowStatuses()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = PluginKey.Parse("ModA.esp");
        var loadOrderResolver = CreateSinglePluginLoadOrderResolver(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", modA);
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);
        var cleaningEngine = Substitute.For<ICleaningEngine>();
        var report = new CleaningRunReport
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\SkyrimSE\Data",
            StartedAtUtc = DateTimeOffset.UtcNow,
            CompletedAtUtc = DateTimeOffset.UtcNow,
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = modA,
                    Status = CleaningStatus.Cleaned,
                    ItmCount = 2,
                    PassesExecuted = 1
                }
            ]
        };

        cleaningEngine.ExecuteAsync(
                Arg.Any<CleaningQueueRequest>(),
                Arg.Any<IProgress<CleaningProgressEvent>?>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(report));

        var harness = CreateMockedWindow(
            cleaningEngine: cleaningEngine,
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter);
        var window = harness.Window;
        var vm = harness.ViewModel;

        AutoSwitchReportEventArgs? autoSwitch = null;
        vm.AutoSwitchedToReport += (_, args) => autoSwitch = args;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            Dispatcher.UIThread.RunJobs();

            var rowA = vm.CleanPage.AllPlugins.Single(r => r.Plugin == modA);
            rowA.IsQueued = true;
            Dispatcher.UIThread.RunJobs();

            await vm.ExecuteQueuedRunAsync(CleaningMode.LiveClean, ct);
            Dispatcher.UIThread.RunJobs();

            vm.SelectedSection.ShouldBe(NavigationSection.Report);
            window.FindControl<Control>("ReportPageView")!.IsVisible.ShouldBeTrue();
            window.FindControl<Control>("CleanPageView")!.IsVisible.ShouldBeFalse();

            autoSwitch.ShouldNotBeNull();
            autoSwitch!.ShouldMoveFocus.ShouldBeTrue();

            var reportView = window.FindControl<Views.Pages.ReportView>("ReportPageView")!;
            var focusHost = reportView.FindControl<Border>("ReportSummaryFocusHost")!;
            focusHost.IsFocused.ShouldBeTrue();

            var liveRegion = window.FindControl<UiaLiveRegionHost>("LiveRegionHost")!;
            liveRegion.PoliteRegion.Text.ShouldBe(
                CleaningRunFormatting.FormatRunOutcomeUiaSummary(report, "Skyrim SE/AE"));

            // Navigating back to Clean retains inline per-row status.
            vm.NavigateToSection(NavigationSection.Clean);
            Dispatcher.UIThread.RunJobs();
            rowA.RunStatus.ShouldBe(CleaningStatus.Cleaned);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_LiveRunCompletesWhileCloseGuardModalIsOpen_SwitchesToReportWithoutStealingFocus()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = PluginKey.Parse("ModA.esp");
        var loadOrderResolver = CreateSinglePluginLoadOrderResolver(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", modA);
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);
        var cleaningEngine = Substitute.For<ICleaningEngine>();

        var releaseRunTcs = new TaskCompletionSource<CleaningRunReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        cleaningEngine.ExecuteAsync(
                Arg.Any<CleaningQueueRequest>(),
                Arg.Any<IProgress<CleaningProgressEvent>?>(),
                Arg.Any<CancellationToken>())
            .Returns(releaseRunTcs.Task);

        var harness = CreateMockedWindow(
            cleaningEngine: cleaningEngine,
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter);
        var window = harness.Window;
        var vm = harness.ViewModel;

        var modalOpenedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var modalDecisionTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        window.CloseConfirmationHandler = _ =>
        {
            modalOpenedTcs.TrySetResult();
            return modalDecisionTcs.Task;
        };

        AutoSwitchReportEventArgs? autoSwitch = null;
        vm.AutoSwitchedToReport += (_, args) => autoSwitch = args;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            Dispatcher.UIThread.RunJobs();

            vm.CleanPage.AllPlugins.Single(r => r.Plugin == modA).IsQueued = true;
            var runTask = vm.ExecuteQueuedRunAsync(CleaningMode.LiveClean, ct);

            // Attempt to close window while run is active -> modal close guard opens.
            window.Close();
            Dispatcher.UIThread.RunJobs();
            await modalOpenedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);

            vm.IsModalDialogOpen.ShouldBeTrue();

            // Run completes while the modal dialog is still open.
            releaseRunTcs.TrySetResult(new CleaningRunReport
            {
                RunId = Guid.NewGuid(),
                TargetGame = TargetGame.SkyrimSE,
                Mode = CleaningMode.LiveClean,
                DataDirectory = @"C:\Games\SkyrimSE\Data",
                StartedAtUtc = DateTimeOffset.UtcNow,
                CompletedAtUtc = DateTimeOffset.UtcNow,
                Results =
                [
                    new PluginCleaningResult
                    {
                        Plugin = modA,
                        Status = CleaningStatus.Cleaned,
                        PassesExecuted = 1
                    }
                ]
            });

            await runTask.WaitAsync(TimeSpan.FromSeconds(2), ct);
            Dispatcher.UIThread.RunJobs();

            // Underlying view switched to Report, but focus was NOT stolen from the open modal dialog.
            vm.SelectedSection.ShouldBe(NavigationSection.Report);
            window.FindControl<Control>("ReportPageView")!.IsVisible.ShouldBeTrue();
            autoSwitch.ShouldNotBeNull();
            autoSwitch!.ShouldMoveFocus.ShouldBeFalse();

            var reportView = window.FindControl<Views.Pages.ReportView>("ReportPageView")!;
            var focusHost = reportView.FindControl<Border>("ReportSummaryFocusHost")!;
            focusHost.IsFocused.ShouldBeFalse();

            // Dismiss modal with "Keep Running" -> modal flag clears cleanly.
            modalDecisionTcs.TrySetResult(false);
            await Task.Delay(30, ct);
            Dispatcher.UIThread.RunJobs();
            vm.IsModalDialogOpen.ShouldBeFalse();
        }
        finally
        {
            modalDecisionTcs.TrySetResult(false);
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_CleanPageModalDialog_TrapsGlobalShortcutsSyncsVmStateAndLetsEscPassThrough()
    {
        var ct = TestContext.Current.CancellationToken;
        var bundledMod = PluginKey.Parse("BundledProtected.esp");
        var cleanMod = PluginKey.Parse("CleanMod.esp");
        var loadOrderResolver = CreateMultiPluginLoadOrderResolver(
            TargetGame.SkyrimSE,
            @"C:\Games\SkyrimSE\Data",
            [bundledMod, cleanMod]);
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);

        var bundledRule = new BundledSkipRule("bundled:test", TargetGame.SkyrimSE, bundledMod, "Excluded by bundled default.");
        var skipList = Substitute.For<ISkipListService>();
        skipList.CurrentDocument.Returns(UserSkipListDocument.Empty);
        skipList.GetHardBlockedMasters(Arg.Any<TargetGame>()).Returns([PluginKey.Parse("Skyrim.esm")]);
        skipList.GetBundledRules(Arg.Any<TargetGame>()).Returns([bundledRule]);
        skipList.LoadAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new SkipListLoadResult(true, UserSkipListDocument.Empty)));
        skipList.Evaluate(TargetGame.SkyrimSE, bundledMod)
            .Returns(new SkipListEvaluation
            {
                TargetGame = TargetGame.SkyrimSE,
                Plugin = bundledMod,
                Decision = SkipListDecision.SkippedByBundledRule,
                Reason = bundledRule.Reason,
                MatchedBundledRule = bundledRule
            });
        skipList.Evaluate(TargetGame.SkyrimSE, cleanMod)
            .Returns(new SkipListEvaluation
            {
                TargetGame = TargetGame.SkyrimSE,
                Plugin = cleanMod,
                Decision = SkipListDecision.Cleanable
            });

        var harness = CreateMockedWindow(
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter,
            skipListService: skipList);
        var window = harness.Window;
        var vm = harness.ViewModel;

        var modalOpenedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var modalDecisionTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanView = window.FindControl<Views.Pages.CleanView>("CleanPageView")!;
        cleanView.OverrideConfirmationPresenter = _ =>
        {
            modalOpenedTcs.TrySetResult();
            return modalDecisionTcs.Task;
        };

        var dryRunCount = 0;
        var refreshCount = 0;
        vm.EnvironmentRibbon.DryRunRequested += (_, _) => dryRunCount++;
        vm.CleanPage.RefreshRequested += (_, _) => refreshCount++;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            Dispatcher.UIThread.RunJobs();

            var cleanRow = vm.CleanPage.AllPlugins.Single(r => r.Plugin == cleanMod);
            var bundledRow = vm.CleanPage.AllPlugins.Single(r => r.Plugin == bundledMod);
            cleanRow.IsQueued = true;
            vm.CleanPage.SelectedPlugin = bundledRow;
            vm.IsLogDrawerExpanded = true;
            vm.CleanPage.SearchQuery = "Bundled";
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            // Open Skip List override confirmation modal from CleanView.
            vm.CleanPage.RequestOverrideCommand.Execute(bundledRow);
            await modalOpenedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
            Dispatcher.UIThread.RunJobs();

            vm.IsModalDialogOpen.ShouldBeTrue();

            // Global shortcuts must ALL be blocked while CleanView's modal dialog is open.
            RaiseTunnelKey(window, Key.D2, KeyModifiers.Control);
            vm.SelectedSection.ShouldBe(NavigationSection.Clean);

            RaiseTunnelKey(window, Key.L, KeyModifiers.Control);
            vm.IsLogDrawerExpanded.ShouldBeTrue();

            RaiseTunnelKey(window, Key.F5, KeyModifiers.None);
            refreshCount.ShouldBe(0);

            RaiseTunnelKey(window, Key.D, KeyModifiers.Control | KeyModifiers.Shift);
            dryRunCount.ShouldBe(0);

            // Esc must NOT collapse the Live Log Drawer or clear search; it must remain unhandled so FAContentDialog receives it.
            var escArgs = RaiseTunnelKey(window, Key.Escape, KeyModifiers.None);
            escArgs.Handled.ShouldBeFalse();
            vm.IsLogDrawerExpanded.ShouldBeTrue();
            vm.CleanPage.SearchQuery.ShouldBe("Bundled");

            // Dismiss modal -> vm.IsModalDialogOpen resets and global shortcuts resume.
            modalDecisionTcs.TrySetResult(false);
            await Task.Delay(30, ct);
            Dispatcher.UIThread.RunJobs();

            vm.IsModalDialogOpen.ShouldBeFalse();
            RaiseTunnelKey(window, Key.D2, KeyModifiers.Control);
            vm.SelectedSection.ShouldBe(NavigationSection.Report);
        }
        finally
        {
            modalDecisionTcs.TrySetResult(false);
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_OpenCleanRowContextMenu_EscDismissesMenuBeforeDrawerOrSearch()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = PluginKey.Parse("ModA.esp");
        var loadOrderResolver = CreateSinglePluginLoadOrderResolver(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", modA);
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);

        var harness = CreateMockedWindow(
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter);
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var cleanView = window.FindControl<Views.Pages.CleanView>("CleanPageView")!;
            var grid = cleanView.FindControl<DataGrid>("CleaningQueueDataGrid")!;
            var rowA = vm.CleanPage.AllPlugins.Single(r => r.Plugin == modA);

            vm.IsLogDrawerExpanded = true;
            vm.CleanPage.SearchQuery = "ModA";
            grid.SelectedItem = rowA;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            // Open row context menu via Shift+F10 on the DataGrid.
            var shiftF10 = new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.F10,
                KeyModifiers = KeyModifiers.Shift,
                Source = grid
            };
            grid.RaiseEvent(shiftF10);
            Dispatcher.UIThread.RunJobs();

            cleanView.ActiveRowContextMenu.ShouldNotBeNull();
            cleanView.ActiveRowContextMenu!.IsOpen.ShouldBeTrue();

            // 1st Esc: dismisses the open row ContextMenu FIRST; drawer and search remain intact.
            var esc1 = RaiseTunnelKey(window, Key.Escape, KeyModifiers.None);
            esc1.Handled.ShouldBeTrue();
            cleanView.ActiveRowContextMenu.IsOpen.ShouldBeFalse();
            vm.IsLogDrawerExpanded.ShouldBeTrue();
            vm.CleanPage.SearchQuery.ShouldBe("ModA");

            // 2nd Esc: collapses the Live Log Drawer; search still intact.
            var esc2 = RaiseTunnelKey(window, Key.Escape, KeyModifiers.None);
            esc2.Handled.ShouldBeTrue();
            vm.IsLogDrawerExpanded.ShouldBeFalse();
            vm.CleanPage.SearchQuery.ShouldBe("ModA");

            // 3rd Esc: clears search.
            var esc3 = RaiseTunnelKey(window, Key.Escape, KeyModifiers.None);
            esc3.Handled.ShouldBeTrue();
            vm.CleanPage.SearchQuery.ShouldBeEmpty();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_PopulatedCleanViewAndInspector_PassesVisualTreeAccessibilityAudit()
    {
        var ct = TestContext.Current.CancellationToken;
        var skyrim = PluginKey.Parse("Skyrim.esm");
        var dawnguard = PluginKey.Parse("Dawnguard.esm");
        var bundled = PluginKey.Parse("BundledProtected.esp");
        var dependent = PluginKey.Parse("DependentMod.esp");

        var loadOrderResolver = CreateMultiPluginLoadOrderResolver(
            TargetGame.SkyrimSE,
            @"C:\Games\SkyrimSE\Data",
            [skyrim, dawnguard, bundled, dependent],
            declaredMastersByPlugin: new Dictionary<PluginKey, IReadOnlyList<PluginKey>>
            {
                [dawnguard] = [skyrim],
                [bundled] = [skyrim],
                [dependent] = [skyrim, dawnguard]
            });
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);

        var bundledRule = new BundledSkipRule("bundled:audit", TargetGame.SkyrimSE, bundled, "Excluded by bundled default.");
        var skipList = Substitute.For<ISkipListService>();
        skipList.CurrentDocument.Returns(UserSkipListDocument.Empty);
        skipList.GetHardBlockedMasters(Arg.Any<TargetGame>()).Returns([skyrim]);
        skipList.GetBundledRules(Arg.Any<TargetGame>()).Returns([bundledRule]);
        skipList.LoadAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new SkipListLoadResult(true, UserSkipListDocument.Empty)));
        skipList.Evaluate(TargetGame.SkyrimSE, skyrim)
            .Returns(new SkipListEvaluation
            {
                TargetGame = TargetGame.SkyrimSE,
                Plugin = skyrim,
                Decision = SkipListDecision.HardBlockedMaster,
                Reason = SkipListEvaluation.HardBlockedMasterReason
            });
        skipList.Evaluate(TargetGame.SkyrimSE, bundled)
            .Returns(new SkipListEvaluation
            {
                TargetGame = TargetGame.SkyrimSE,
                Plugin = bundled,
                Decision = SkipListDecision.SkippedByBundledRule,
                Reason = bundledRule.Reason,
                MatchedBundledRule = bundledRule
            });
        skipList.Evaluate(TargetGame.SkyrimSE, dawnguard)
            .Returns(new SkipListEvaluation { TargetGame = TargetGame.SkyrimSE, Plugin = dawnguard, Decision = SkipListDecision.Cleanable });
        skipList.Evaluate(TargetGame.SkyrimSE, dependent)
            .Returns(new SkipListEvaluation { TargetGame = TargetGame.SkyrimSE, Plugin = dependent, Decision = SkipListDecision.Cleanable });

        var harness = CreateMockedWindow(
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter,
            skipListService: skipList);
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            Dispatcher.UIThread.RunJobs();

            var dawnguardRow = vm.CleanPage.AllPlugins.Single(r => r.Plugin == dawnguard);
            var dependentRow = vm.CleanPage.AllPlugins.Single(r => r.Plugin == dependent);
            var bundledRow = vm.CleanPage.AllPlugins.Single(r => r.Plugin == bundled);

            // Populate inspector, topological preview strip, live progress bar + commit lock, and log drawer simultaneously.
            vm.CleanPage.SelectedPlugin = bundledRow;
            dawnguardRow.IsQueued = true;
            dependentRow.IsQueued = true;
            vm.CleanPage.ShowTopologicalOrderPreview.ShouldBeTrue();
            vm.IsLogDrawerExpanded = true;

            var runId = Guid.NewGuid();
            vm.BeginRun(CleaningMode.LiveClean, totalPlugins: 2);
            vm.CleanPage.BeginRun(CleaningMode.LiveClean, [dawnguard, dependent]);
            vm.ApplyProgressEvent(new PluginPhaseProgressEvent
            {
                RunId = runId,
                TargetGame = TargetGame.SkyrimSE,
                Plugin = dawnguard,
                PluginIndex = 0,
                Phase = CleaningPhase.Committing,
                IsNonCancellable = true,
                CompletedPlugins = 0,
                TotalPlugins = 2,
                OverallProgress = 0.45,
                TimestampUtc = DateTimeOffset.UtcNow
            });

            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var cleanView = window.FindControl<Views.Pages.CleanView>("CleanPageView")!;
            var grid = cleanView.FindControl<DataGrid>("CleaningQueueDataGrid")!;
            grid.GetVisualDescendants().OfType<DataGridRow>().Count().ShouldBeGreaterThan(0);

            foreach (var descendant in window.GetVisualDescendants())
            {
                if (descendant is SymbolIcon icon)
                {
                    AutomationProperties.GetAccessibilityView(icon).ShouldBe(
                        AccessibilityView.Raw,
                        $"Decorative SymbolIcon ({icon.Symbol}) must use AccessibilityView.Raw.");
                }

                if (descendant is Button button && button.IsVisible && button.IsEffectivelyVisible && button.Focusable)
                {
                    var hasVisibleText = button.Content is string s && !string.IsNullOrWhiteSpace(s)
                        || button.GetVisualDescendants().OfType<TextBlock>().Any(static tb => tb.IsVisible && !string.IsNullOrWhiteSpace(tb.Text));
                    var autoName = AutomationProperties.GetName(button);
                    var labeledBy = AutomationProperties.GetLabeledBy(button);

                    if (!hasVisibleText)
                    {
                        (string.IsNullOrWhiteSpace(autoName) && labeledBy is null)
                            .ShouldBeFalse($"Icon-only {button.GetType().Name} '{button.Name ?? "(unnamed)"}' must expose AutomationProperties.Name or LabeledBy.");
                    }
                }

                if (descendant is TextBox textBox && textBox.IsVisible)
                {
                    var autoName = AutomationProperties.GetName(textBox);
                    var labeledBy = AutomationProperties.GetLabeledBy(textBox);
                    (string.IsNullOrWhiteSpace(autoName) && labeledBy is null)
                        .ShouldBeFalse($"TextBox '{textBox.Name ?? "(unnamed)"}' must expose AutomationProperties.Name or LabeledBy.");
                }
            }

            vm.CompleteRun(autoSwitchToReport: false);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_ReportPageModalDialog_TrapsGlobalShortcutsSyncsVmStateAndLetsEscPassThrough()
    {
        var ct = TestContext.Current.CancellationToken;
        var historyService = new AutoQACNative.Core.Reporting.ReportHistoryService(
            _appPaths,
            new AutoQACNative.Core.Reporting.JsonReportFormatter(),
            Substitute.For<IBackupService>());

        var report = new CleaningRunReport
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\SkyrimSE\Data",
            StartedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-3),
            CompletedAtUtc = DateTimeOffset.UtcNow,
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("ModalMod.esp"),
                    Status = CleaningStatus.Cleaned,
                    ItmCount = 2,
                    PassesExecuted = 1,
                    PreCleanCrc32 = 0x11111111,
                    PostCleanCrc32 = 0x22222222
                }
            ]
        };
        await historyService.PersistReportAsync(report, cancellationToken: ct);

        var harness = CreateMockedWindow(reportHistoryService: historyService);
        var window = harness.Window;
        var vm = harness.ViewModel;

        var modalOpenedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var modalDecisionTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reportView = window.FindControl<Views.Pages.ReportView>("ReportPageView")!;
        reportView.DefaultInteractionService.ConfirmationDialogPresenter = (_, _) =>
        {
            modalOpenedTcs.TrySetResult();
            return modalDecisionTcs.Task;
        };

        var dryRunCount = 0;
        var refreshCount = 0;
        vm.EnvironmentRibbon.DryRunRequested += (_, _) => dryRunCount++;
        vm.ReportPage.RefreshRequested += (_, _) => refreshCount++;
        vm.EnvironmentRibbon.QueuedPluginCount = 1;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            vm.NavigateToSection(NavigationSection.Report);
            vm.IsLogDrawerExpanded = true;
            vm.ReportPage.RecordsSearchText = "Modal";
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            vm.ReportPage.ClearHistoryCommand.CanExecute(null).ShouldBeTrue();

            // Open Clear History confirmation modal from ReportView.
            var clearTask = vm.ReportPage.ClearHistoryCommand.ExecuteAsync(null);
            await modalOpenedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
            Dispatcher.UIThread.RunJobs();

            vm.IsModalDialogOpen.ShouldBeTrue();

            // Global shortcuts must ALL be blocked while ReportView's modal dialog is open.
            RaiseTunnelKey(window, Key.D1, KeyModifiers.Control);
            vm.SelectedSection.ShouldBe(NavigationSection.Report);

            RaiseTunnelKey(window, Key.L, KeyModifiers.Control);
            vm.IsLogDrawerExpanded.ShouldBeTrue();

            RaiseTunnelKey(window, Key.F5, KeyModifiers.None);
            refreshCount.ShouldBe(0);

            RaiseTunnelKey(window, Key.D, KeyModifiers.Control | KeyModifiers.Shift);
            dryRunCount.ShouldBe(0);

            // Esc must NOT collapse the Live Log Drawer or clear search; it must remain unhandled so FAContentDialog receives it.
            var escArgs = RaiseTunnelKey(window, Key.Escape, KeyModifiers.None);
            escArgs.Handled.ShouldBeFalse();
            vm.IsLogDrawerExpanded.ShouldBeTrue();
            vm.ReportPage.RecordsSearchText.ShouldBe("Modal");

            // Dismiss modal -> vm.IsModalDialogOpen resets and global shortcuts resume.
            modalDecisionTcs.TrySetResult(false);
            await clearTask.WaitAsync(TimeSpan.FromSeconds(2), ct);
            Dispatcher.UIThread.RunJobs();

            vm.IsModalDialogOpen.ShouldBeFalse();
            RaiseTunnelKey(window, Key.D1, KeyModifiers.Control);
            vm.SelectedSection.ShouldBe(NavigationSection.Clean);
        }
        finally
        {
            modalDecisionTcs.TrySetResult(false);
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public void MainWindow_OpenReportRecordContextMenu_EscDismissesMenuBeforeDrawerOrSearch()
    {
        var harness = CreateMockedWindow();
        var window = harness.Window;
        var vm = harness.ViewModel;

        var skyrim = PluginKey.Parse("Skyrim.esm");
        var report = new CleaningRunReport
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\SkyrimSE\Data",
            StartedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-2),
            CompletedAtUtc = DateTimeOffset.UtcNow,
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("ModA.esp"),
                    Status = CleaningStatus.Cleaned,
                    ItmCount = 1,
                    PassesExecuted = 1,
                    Findings =
                    [
                        new CleaningFinding(
                            CleaningFindingCategory.Itm,
                            1,
                            new RecordIdentity(skyrim, 0x00012345, "REFR", "WhiterunTree01"),
                            CleaningFindingAction.Removed,
                            "Identical to Skyrim.esm")
                    ]
                }
            ]
        };

        vm.ReportPage.SetCompletedRun(report);

        window.Show();
        try
        {
            vm.NavigateToSection(NavigationSection.Report);
            vm.ReportPage.SelectedDetailTab = ReportDetailTab.Records;
            vm.IsLogDrawerExpanded = true;
            vm.ReportPage.RecordsSearchText = "Whiterun";
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var reportView = window.FindControl<Views.Pages.ReportView>("ReportPageView")!;
            var grid = reportView.FindControl<DataGrid>("RecordsDataGrid")!;
            grid.SelectedItem = vm.ReportPage.VisibleRecords[0];
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            // Open Records row context menu via Shift+F10 on the DataGrid.
            var shiftF10 = new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.F10,
                KeyModifiers = KeyModifiers.Shift,
                Source = grid
            };
            grid.RaiseEvent(shiftF10);
            Dispatcher.UIThread.RunJobs();

            reportView.ActiveRecordContextMenu.ShouldNotBeNull();
            reportView.ActiveRecordContextMenu!.IsOpen.ShouldBeTrue();

            // 1st Esc: dismisses the open Records ContextMenu FIRST; drawer and search remain intact.
            var esc1 = RaiseTunnelKey(window, Key.Escape, KeyModifiers.None);
            esc1.Handled.ShouldBeTrue();
            reportView.ActiveRecordContextMenu.IsOpen.ShouldBeFalse();
            vm.IsLogDrawerExpanded.ShouldBeTrue();
            vm.ReportPage.RecordsSearchText.ShouldBe("Whiterun");

            // 2nd Esc: collapses the Live Log Drawer; search still intact.
            var esc2 = RaiseTunnelKey(window, Key.Escape, KeyModifiers.None);
            esc2.Handled.ShouldBeTrue();
            vm.IsLogDrawerExpanded.ShouldBeFalse();
            vm.ReportPage.RecordsSearchText.ShouldBe("Whiterun");

            // 3rd Esc: clears Records search.
            var esc3 = RaiseTunnelKey(window, Key.Escape, KeyModifiers.None);
            esc3.Handled.ShouldBeTrue();
            vm.ReportPage.RecordsSearchText.ShouldBeEmpty();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_F6LandmarkCycling_IncludesCleanInspectorAndReportPluginDetailPane()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = PluginKey.Parse("ModA.esp");
        var loadOrderResolver = CreateSinglePluginLoadOrderResolver(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", modA);
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);

        var harness = CreateMockedWindow(
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter);
        var window = harness.Window;
        var vm = harness.ViewModel;

        vm.ReportPage.SetCompletedRun(new CleaningRunReport
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\SkyrimSE\Data",
            StartedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-2),
            CompletedAtUtc = DateTimeOffset.UtcNow,
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = modA,
                    Status = CleaningStatus.Cleaned,
                    ItmCount = 1,
                    PassesExecuted = 1,
                    PreCleanCrc32 = 0x11111111,
                    PostCleanCrc32 = 0x22222222
                }
            ]
        });

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            vm.UpdateViewportWidth(1200);
            vm.IsLogDrawerExpanded = true;
            vm.CleanPage.SelectedPlugin = vm.CleanPage.AllPlugins.First();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var cleanView = window.FindControl<Views.Pages.CleanView>("CleanPageView")!;
            var cleanInspector = cleanView.InspectorContainer!;
            var reportView = window.FindControl<Views.Pages.ReportView>("ReportPageView")!;
            var reportDetailPane = reportView.DetailPaneContainer!;
            var drawerView = window.FindControl<Views.Shell.LiveLogDrawerView>("LiveLogDrawer")!;

            // Clean page: F6 cycles MainContent -> Clean Inspector -> LiveLogDrawer.
            cleanView.FocusSearchBox().ShouldBeTrue();
            Dispatcher.UIThread.RunJobs();

            RaiseTunnelKey(window, Key.F6, KeyModifiers.None);
            cleanInspector.IsKeyboardFocusWithin.ShouldBeTrue();

            RaiseTunnelKey(window, Key.F6, KeyModifiers.None);
            drawerView.IsKeyboardFocusWithin.ShouldBeTrue();

            // Report page: F6 cycles MainContent -> Report PluginDetailPane -> LiveLogDrawer, and Shift+F6 returns to PluginDetailPane.
            vm.NavigateToSection(NavigationSection.Report);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            reportView.FocusSummaryHeading().ShouldBeTrue();
            Dispatcher.UIThread.RunJobs();

            RaiseTunnelKey(window, Key.F6, KeyModifiers.None);
            reportDetailPane.IsKeyboardFocusWithin.ShouldBeTrue();

            RaiseTunnelKey(window, Key.F6, KeyModifiers.None);
            drawerView.IsKeyboardFocusWithin.ShouldBeTrue();

            RaiseTunnelKey(window, Key.F6, KeyModifiers.Shift);
            reportDetailPane.IsKeyboardFocusWithin.ShouldBeTrue();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_ModalDialogStateChanged_FromBackupsSkipListAndSettingsViews_GuardsShortcutsAndAutoSwitchFocus()
    {
        var ct = TestContext.Current.CancellationToken;
        var runDir = Path.Combine(_sandboxRoot, "backups", "SkyrimSE", "2026-12-03_11-00-00");
        Directory.CreateDirectory(runDir);
        var backupService = Substitute.For<IBackupService>();
        backupService.ResolveTargetGameBackupDirectory(TargetGame.SkyrimSE, Arg.Any<string?>())
            .Returns(Path.Combine(_sandboxRoot, "backups", "SkyrimSE"));
        backupService.ListRunsAsync(TargetGame.SkyrimSE, Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BackupRunListResult(
                TargetGame.SkyrimSE,
                Path.Combine(_sandboxRoot, "backups", "SkyrimSE"),
                Array.Empty<BackupRunInfo>(),
                TotalDiskUsageBytes: 0,
                [new BackupRunWarning(runDir, "2026-12-03_11-00-00", "Corrupt manifest.json")])));

        var skipList = Substitute.For<ISkipListService>();
        skipList.IsCorrupt.Returns(true);
        skipList.LoadError.Returns(new SkipListLoadError(Path.Combine(_sandboxRoot, "skiplist.json"), "Malformed JSON"));
        skipList.CurrentDocument.Returns(UserSkipListDocument.Empty);
        skipList.GetHardBlockedMasters(Arg.Any<TargetGame>()).Returns([PluginKey.Parse("Skyrim.esm")]);
        skipList.GetBundledRules(Arg.Any<TargetGame>()).Returns(Array.Empty<BundledSkipRule>());
        skipList.LoadAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new SkipListLoadResult(false, UserSkipListDocument.Empty, new SkipListLoadError(Path.Combine(_sandboxRoot, "skiplist.json"), "Malformed JSON"))));

        var harness = CreateMockedWindow(
            skipListService: skipList,
            backupService: backupService);
        var window = harness.Window;
        var vm = harness.ViewModel;

        AutoSwitchReportEventArgs? autoSwitchArgs = null;
        vm.AutoSwitchedToReport += (_, e) => autoSwitchArgs = e;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            Dispatcher.UIThread.RunJobs();

            // 1) BackupsView modal dialog tracking
            vm.NavigateToSection(NavigationSection.Backups);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var backupsView = window.FindControl<Views.Pages.BackupsView>("BackupsPageView")!;
            var backupsOpened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var backupsDecision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            backupsView.DefaultInteractionService.ConfirmationDialogPresenter = (_, _) =>
            {
                backupsOpened.TrySetResult();
                return backupsDecision.Task;
            };

            var clearAllTask = vm.BackupsPage.ClearAllCommand.ExecuteAsync(null);
            await backupsOpened.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
            Dispatcher.UIThread.RunJobs();

            vm.IsModalDialogOpen.ShouldBeTrue();
            RaiseTunnelKey(window, Key.D1, KeyModifiers.Control);
            vm.SelectedSection.ShouldBe(NavigationSection.Backups);

            // Auto-switch to Report while Backups modal is open must not steal focus.
            vm.BeginRun(CleaningMode.DryRun, totalPlugins: 1);
            vm.CompleteRun(autoSwitchToReport: true, isModalOpen: vm.IsModalDialogOpen);
            autoSwitchArgs.ShouldNotBeNull();
            autoSwitchArgs!.ShouldMoveFocus.ShouldBeFalse();

            backupsDecision.TrySetResult(false);
            await clearAllTask.WaitAsync(TimeSpan.FromSeconds(2), ct);
            Dispatcher.UIThread.RunJobs();
            vm.IsModalDialogOpen.ShouldBeFalse();

            // 2) SkipListView modal dialog tracking
            vm.NavigateToSection(NavigationSection.SkipList);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var skipListView = window.FindControl<Views.Pages.SkipListView>("SkipListPageView")!;
            var skipListOpened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var skipListDecision = new TaskCompletionSource<SkipListCorruptResetConfirmationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            skipListView.DefaultInteractionService.CorruptResetConfirmationDialogPresenter = (_, _) =>
            {
                skipListOpened.TrySetResult();
                return skipListDecision.Task;
            };

            var resetTask = vm.SkipListPage.ResetCorruptSkipListCommand.ExecuteAsync(null);
            await skipListOpened.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
            Dispatcher.UIThread.RunJobs();

            vm.IsModalDialogOpen.ShouldBeTrue();
            RaiseTunnelKey(window, Key.D1, KeyModifiers.Control);
            vm.SelectedSection.ShouldBe(NavigationSection.SkipList);

            skipListDecision.TrySetResult(new SkipListCorruptResetConfirmationResult(false, true));
            await resetTask.WaitAsync(TimeSpan.FromSeconds(2), ct);
            Dispatcher.UIThread.RunJobs();
            vm.IsModalDialogOpen.ShouldBeFalse();

            // 3) SettingsView modal dialog tracking (embedded LICENSE viewer)
            vm.NavigateToSection(NavigationSection.Settings);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var settingsView = window.FindControl<Views.Pages.SettingsView>("SettingsPageView")!;
            var settingsOpened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var settingsClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            settingsView.DefaultInteractionService.LicenseDocumentDialogPresenter = (_, _) =>
            {
                settingsOpened.TrySetResult();
                return settingsClosed.Task;
            };

            var licenseTask = vm.SettingsPage.ViewLicenseCommand.ExecuteAsync(null);
            await settingsOpened.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
            Dispatcher.UIThread.RunJobs();

            vm.IsModalDialogOpen.ShouldBeTrue();
            RaiseTunnelKey(window, Key.D1, KeyModifiers.Control);
            vm.SelectedSection.ShouldBe(NavigationSection.Settings);

            settingsClosed.TrySetResult();
            await licenseTask.WaitAsync(TimeSpan.FromSeconds(2), ct);
            Dispatcher.UIThread.RunJobs();
            vm.IsModalDialogOpen.ShouldBeFalse();

            // Once all modals are closed, Ctrl+1 navigates normally again.
            RaiseTunnelKey(window, Key.D1, KeyModifiers.Control);
            vm.SelectedSection.ShouldBe(NavigationSection.Clean);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_LaunchUpdatePillInQuietFooter_SyncsBidirectionallyWithSettingsAndKeepsFiveNavItems()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService();
        var release = new AppUpdateReleaseInfo(
            Version: "2.5.0",
            TagName: "v2.5.0",
            ReleaseUrl: new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v2.5.0"),
            Title: "AutoQACNative v2.5.0");

        var updateChecker = Substitute.For<IAppUpdateChecker>();
        updateChecker.CurrentVersion.Returns("1.0.0");
        updateChecker.CheckOnLaunchAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AppUpdateCheckResult(
                AppUpdateCheckStatus.UpdateAvailable,
                AppUpdateCheckMode.Launch,
                "1.0.0",
                false,
                AvailableUpdate: release,
                IsDismissed: false,
                StatusMessage: "Update v2.5.0 available.")));
        _ = updateChecker.DismissVersionAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => settings.UpdateAsync(
                s => s with { DismissedUpdateVersion = call.ArgAt<string>(0) },
                call.ArgAt<CancellationToken>(1)));

        var harness = CreateMockedWindow(
            settingsService: settings,
            appUpdateChecker: updateChecker);
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            await vm.LaunchUpdateCheckTask!.WaitAsync(TimeSpan.FromSeconds(2), ct);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var navView = window.FindControl<FANavigationView>("WorkbenchNavigationView")!;
            navView.MenuItems.Count.ShouldBe(5);

            var footerView = window.FindControl<Views.Shell.QuietFooterView>("QuietFooter")!;
            var updatePill = footerView.FindControl<Border>("AppUpdatePillBorder")!;
            updatePill.IsVisible.ShouldBeTrue();
            vm.SettingsPage.HasAvailableUpdate.ShouldBeTrue();
            vm.SettingsPage.CanDismissAvailableUpdate.ShouldBeTrue();

            // Dismissing in Settings hides the QuietFooter pill immediately.
            await vm.SettingsPage.DismissAvailableUpdateCommand.ExecuteAsync(null);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            updatePill.IsVisible.ShouldBeFalse();
            settings.Current.DismissedUpdateVersion.ShouldBe("2.5.0");
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    private static MainWindow CreateDiMainWindow(IServiceProvider provider)
        => new(
            provider.GetRequiredService<MainWindowViewModel>(),
            provider.GetRequiredService<IThemeService>(),
            provider.GetRequiredService<IWindowBoundsManager>(),
            provider.GetRequiredService<IActiveRunCloseGuard>(),
            provider.GetRequiredService<IKeyboardShortcutRouter>(),
            provider.GetRequiredService<ILandmarkFocusCycler>(),
            provider.GetRequiredService<IUiaAnnouncementService>(),
            provider.GetRequiredService<ISettingsService>());

    private (MainWindow Window, MainWindowViewModel ViewModel) CreateMockedWindow(
        LootMetadataSnapshot? lootSnapshot = null,
        ISettingsService? settingsService = null,
        ICleaningEngine? cleaningEngine = null,
        ILoadOrderResolver? loadOrderResolver = null,
        ICleaningQueueSorter? cleaningQueueSorter = null,
        ISkipListService? skipListService = null,
        IDiagnosticBundleService? diagnosticBundleService = null,
        IReportHistoryService? reportHistoryService = null,
        IBackupService? backupService = null,
        IAppUpdateChecker? appUpdateChecker = null)
    {
        var registry = ViewModelTestHarness.CreateGameRegistry(out _, out _);
        var settings = settingsService ?? new InMemorySettingsService();
        var discovery = Substitute.For<IGameDiscoveryService>();
        discovery.ResolveEnvironment(TargetGame.SkyrimSE, Arg.Any<TargetGameSettings?>())
            .Returns(_ => ViewModelTestHarness.CreateEnvironment(TargetGame.SkyrimSE, RuntimeEnvironmentKind.Mo2Usvfs));
        discovery.ResolveEnvironment(TargetGame.Fallout4, Arg.Any<TargetGameSettings?>())
            .Returns(_ => ViewModelTestHarness.CreateEnvironment(TargetGame.Fallout4, RuntimeEnvironmentKind.VortexDeployed));

        var skipList = skipListService ?? CreateDefaultCleanableSkipListService();

        var loot = Substitute.For<ILootMetadataService>();
        if (lootSnapshot is not null)
        {
            loot.LoadAsync(Arg.Any<TargetGame>(), Arg.Any<LootLoadOptions>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(lootSnapshot));
        }

        var altOutput = Substitute.For<IAlternateOutputService>();
        altOutput.ValidateOutputDirectory(Arg.Any<string>(), Arg.Any<string?>())
            .Returns(call => new AlternateOutputValidationResult(true, call.ArgAt<string?>(1)));

        var diskProbe = Substitute.For<IDiskSpaceProbe>();
        var shell = Substitute.For<IPlatformShellService>();
        var closeGuard = new ActiveRunCloseGuard();
        var uia = new UiaAnnouncementService();
        var ringBuffer = new LogRingBuffer();
        var healthMonitor = new LogSinkHealthMonitor();

        var themeService = Substitute.For<IThemeService>();
        var reducedMotion = Substitute.For<IReducedMotionService>();

        var vm = new MainWindowViewModel(
            registry,
            settings,
            LaunchOptions.Empty,
            discovery,
            skipList,
            loot,
            altOutput,
            diskProbe,
            shell,
            themeService,
            closeGuard,
            uia,
            reducedMotion,
            ringBuffer,
            healthMonitor,
            _appPaths,
            cleanPage: null,
            cleaningEngine: cleaningEngine,
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: cleaningQueueSorter,
            reportHistoryService: reportHistoryService,
            backupService: backupService,
            diagnosticBundleService: diagnosticBundleService,
            appUpdateChecker: appUpdateChecker);

        var window = new MainWindow(
            vm,
            themeService: null,
            windowBoundsManager: new WindowBoundsManager(),
            activeRunCloseGuard: closeGuard,
            shortcutRouter: new KeyboardShortcutRouter(),
            landmarkCycler: new WorkbenchLandmarkCycler(),
            uiaAnnouncementService: uia,
            settingsService: settings);

        return (window, vm);
    }

    private static ISkipListService CreateDefaultCleanableSkipListService()
    {
        var skipList = Substitute.For<ISkipListService>();
        skipList.CurrentDocument.Returns(UserSkipListDocument.Empty);
        skipList.GetHardBlockedMasters(Arg.Any<TargetGame>()).Returns([PluginKey.Parse("Skyrim.esm")]);
        skipList.GetBundledRules(Arg.Any<TargetGame>()).Returns(Array.Empty<BundledSkipRule>());
        skipList.LoadAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new SkipListLoadResult(true, UserSkipListDocument.Empty)));
        skipList.Evaluate(Arg.Any<TargetGame>(), Arg.Any<PluginKey>())
            .Returns(call => new SkipListEvaluation
            {
                TargetGame = call.ArgAt<TargetGame>(0),
                Plugin = call.ArgAt<PluginKey>(1),
                Decision = SkipListDecision.Cleanable
            });
        return skipList;
    }

    private static ILoadOrderResolver CreateSinglePluginLoadOrderResolver(
        TargetGame game,
        string dataDirectory,
        PluginKey plugin)
        => CreateMultiPluginLoadOrderResolver(game, dataDirectory, [plugin]);

    private static ILoadOrderResolver CreateMultiPluginLoadOrderResolver(
        TargetGame game,
        string dataDirectory,
        IReadOnlyList<PluginKey> plugins,
        IReadOnlyDictionary<PluginKey, IReadOnlyList<PluginKey>>? declaredMastersByPlugin = null)
    {
        var entries = new List<ResolvedLoadOrderEntry>(plugins.Count);
        for (var i = 0; i < plugins.Count; i++)
        {
            var plugin = plugins[i];
            var filePath = Path.Combine(dataDirectory, plugin.FileName);
            var masters = declaredMastersByPlugin is not null && declaredMastersByPlugin.TryGetValue(plugin, out var list)
                ? list
                : Array.Empty<PluginKey>();
            var header = new PluginHeaderInfo(
                Plugin: plugin,
                FilePath: filePath,
                RawFlags: plugin.Type == PluginType.Master ? 0x0000_0001u : 0u,
                HasEsmFlag: plugin.Type == PluginType.Master,
                HasEslFlag: plugin.Type == PluginType.Light,
                IsLocalized: false,
                HeaderVersion: 1.7f,
                FormVersion: 44,
                DeclaredMasters: masters,
                LastWriteTimeUtc: DateTimeOffset.UtcNow);
            entries.Add(new ResolvedLoadOrderEntry(
                Plugin: plugin,
                FilePath: filePath,
                GlobalLoadOrderIndex: i,
                Header: header,
                ActivationState: PluginActivationState.Active,
                OfficialIndex: null,
                CreationClubIndex: null,
                PluginsTxtIndex: i));
        }

        var loadOrder = new ResolvedLoadOrder(
            game,
            dataDirectory,
            null,
            null,
            entries,
            Array.Empty<UnreadablePluginDiagnostic>());

        var resolver = Substitute.For<ILoadOrderResolver>();
        resolver.Resolve(Arg.Any<LoadOrderResolutionRequest>()).Returns(loadOrder);
        resolver.ResolveTransitiveMasters(Arg.Any<ResolvedLoadOrder>(), Arg.Any<PluginKey>())
            .Returns(call =>
            {
                var target = call.ArgAt<PluginKey>(1);
                if (!loadOrder.TryGetPlugin(target, out var resolved))
                {
                    return TransitiveMasterClosure.TargetMissing(target, dataDirectory);
                }

                var orderedMasters = new List<ResolvedLoadOrderEntry>();
                foreach (var masterKey in resolved.Header.DeclaredMasters)
                {
                    if (loadOrder.TryGetPlugin(masterKey, out var masterEntry))
                    {
                        orderedMasters.Add(masterEntry);
                    }
                }

                var closureEntries = new List<ResolvedLoadOrderEntry>(orderedMasters) { resolved };
                return TransitiveMasterClosure.Success(target, orderedMasters, closureEntries);
            });
        return resolver;
    }

    private static KeyEventArgs RaiseTunnelKey(Window window, Key key, KeyModifiers modifiers, Avalonia.Interactivity.Interactive? source = null)
    {
        var receiver = source ?? window;
        var args = new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = key,
            KeyModifiers = modifiers,
            Source = receiver
        };

        receiver.RaiseEvent(args);
        Dispatcher.UIThread.RunJobs();
        return args;
    }

    private sealed class FakeThemePlatformProbe : IThemePlatformProbe
    {
        private bool _highContrast;

        public event EventHandler? PlatformThemeChanged;

        public bool IsHighContrastActive() => _highContrast;

        public bool IsMicaSupported() => true;

        public void SetHighContrast(bool active)
        {
            _highContrast = active;
            PlatformThemeChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
