using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Input;
using AutoQACNative.App.Services;
using AutoQACNative.App.Tests.ViewModels;
using AutoQACNative.App.ViewModels;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.App.Views;
using AutoQACNative.App.Views.Pages;
using AutoQACNative.App.Views.Shell;
using AutoQACNative.App.Windowing;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.LoadOrder;
using AutoQACNative.Core.Logging;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Shell;

[Collection("HeadlessMainWindow")]
public sealed class KeyboardFocusAndClampingHeadlessTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly IAppPaths _appPaths;

    public KeyboardFocusAndClampingHeadlessTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"KeyboardBounds_{Guid.NewGuid():N}");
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
    public async Task Ctrl1ThroughCtrl5_ViaHeadlessKeyPress_NavigatesAllFiveSectionsAndMovesFocus()
    {
        var ct = TestContext.Current.CancellationToken;
        var harness = CreatePopulatedHarness();
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            FlushUi(window);

            var navView = window.FindControl<FANavigationView>("WorkbenchNavigationView")!;
            var cleanPage = window.FindControl<CleanView>("CleanPageView")!;
            var reportPage = window.FindControl<ReportView>("ReportPageView")!;
            var backupsPage = window.FindControl<BackupsView>("BackupsPageView")!;
            var skipListPage = window.FindControl<SkipListView>("SkipListPageView")!;
            var settingsPage = window.FindControl<SettingsView>("SettingsPageView")!;

            // Ctrl+2 -> Report
            window.KeyPressQwerty(PhysicalKey.Digit2, RawInputModifiers.Control);
            FlushUi(window);
            vm.SelectedSection.ShouldBe(NavigationSection.Report);
            navView.SelectedItem.ShouldBe(window.FindControl<FANavigationViewItem>("NavReportItem"));
            reportPage.IsVisible.ShouldBeTrue();
            cleanPage.IsVisible.ShouldBeFalse();
            reportPage.FindControl<Border>("ReportSummaryFocusHost")!.IsFocused.ShouldBeTrue();

            // Ctrl+3 -> Backups
            window.KeyPressQwerty(PhysicalKey.Digit3, RawInputModifiers.Control);
            FlushUi(window);
            vm.SelectedSection.ShouldBe(NavigationSection.Backups);
            navView.SelectedItem.ShouldBe(window.FindControl<FANavigationViewItem>("NavBackupsItem"));
            backupsPage.IsVisible.ShouldBeTrue();
            reportPage.IsVisible.ShouldBeFalse();
            backupsPage.FindControl<Button>("BackupsRefreshButton")!.IsFocused.ShouldBeTrue();

            // Ctrl+4 -> Skip List
            window.KeyPressQwerty(PhysicalKey.Digit4, RawInputModifiers.Control);
            FlushUi(window);
            vm.SelectedSection.ShouldBe(NavigationSection.SkipList);
            navView.SelectedItem.ShouldBe(window.FindControl<FANavigationViewItem>("NavSkipListItem"));
            skipListPage.IsVisible.ShouldBeTrue();
            backupsPage.IsVisible.ShouldBeFalse();
            skipListPage.FindControl<TextBox>("SkipListSearchBox")!.IsFocused.ShouldBeTrue();

            // Ctrl+5 -> Settings
            window.KeyPressQwerty(PhysicalKey.Digit5, RawInputModifiers.Control);
            FlushUi(window);
            vm.SelectedSection.ShouldBe(NavigationSection.Settings);
            navView.SelectedItem.ShouldBe(window.FindControl<FANavigationViewItem>("NavSettingsItem"));
            settingsPage.IsVisible.ShouldBeTrue();
            skipListPage.IsVisible.ShouldBeFalse();
            settingsPage.FindControl<ComboBox>("ThemeModeComboBox")!.IsFocused.ShouldBeTrue();

            // Ctrl+1 -> Clean
            window.KeyPressQwerty(PhysicalKey.Digit1, RawInputModifiers.Control);
            FlushUi(window);
            vm.SelectedSection.ShouldBe(NavigationSection.Clean);
            navView.SelectedItem.ShouldBe(window.FindControl<FANavigationViewItem>("NavCleanItem"));
            cleanPage.IsVisible.ShouldBeTrue();
            settingsPage.IsVisible.ShouldBeFalse();
            cleanPage.FindControl<DataGrid>("CleaningQueueDataGrid")!.IsFocused.ShouldBeTrue();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task CtrlL_ViaHeadlessKeyPress_TogglesLiveLogDrawerOpenAndClosed()
    {
        var ct = TestContext.Current.CancellationToken;
        var harness = CreatePopulatedHarness();
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            FlushUi(window);

            var drawerView = window.FindControl<LiveLogDrawerView>("LiveLogDrawer")!;
            var expandedBody = drawerView.FindControl<Grid>("ExpandedDrawerBody")!;

            vm.IsLogDrawerExpanded.ShouldBeFalse();
            expandedBody.IsVisible.ShouldBeFalse();

            window.KeyPressQwerty(PhysicalKey.L, RawInputModifiers.Control);
            FlushUi(window);
            vm.IsLogDrawerExpanded.ShouldBeTrue();
            expandedBody.IsVisible.ShouldBeTrue();

            window.KeyPressQwerty(PhysicalKey.L, RawInputModifiers.Control);
            FlushUi(window);
            vm.IsLogDrawerExpanded.ShouldBeFalse();
            expandedBody.IsVisible.ShouldBeFalse();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task CtrlF_ViaHeadlessKeyPress_FocusesActiveSearchTextBoxAcrossCleanSkipListReportAndLiveLogDrawer()
    {
        var ct = TestContext.Current.CancellationToken;
        var harness = CreatePopulatedHarness();
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            FlushUi(window);

            // 1. Clean view -> QueueSearchBox gets keyboard focus
            var cleanPage = window.FindControl<CleanView>("CleanPageView")!;
            var cleanSearchBox = cleanPage.FindControl<TextBox>("QueueSearchBox")!;
            var cleanGrid = cleanPage.FindControl<DataGrid>("CleaningQueueDataGrid")!;
            cleanGrid.Focus();
            FlushUi(window);

            window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
            FlushUi(window);
            cleanSearchBox.IsFocused.ShouldBeTrue();

            // 2. Skip List view -> SkipListSearchBox gets keyboard focus
            window.KeyPressQwerty(PhysicalKey.Digit4, RawInputModifiers.Control);
            FlushUi(window);

            var skipListPage = window.FindControl<SkipListView>("SkipListPageView")!;
            var skipListSearchBox = skipListPage.FindControl<TextBox>("SkipListSearchBox")!;
            var skipListRefreshButton = skipListPage.FindControl<Button>("RefreshSkipListButton");
            skipListRefreshButton?.Focus();
            FlushUi(window);

            window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
            FlushUi(window);
            skipListSearchBox.IsFocused.ShouldBeTrue();

            // 3. Report view (starts on Summary tab) -> switches to Records tab and focuses RecordsSearchBox
            window.KeyPressQwerty(PhysicalKey.Digit2, RawInputModifiers.Control);
            vm.ReportPage.SelectedDetailTab = ReportDetailTab.Summary;
            FlushUi(window);

            var reportPage = window.FindControl<ReportView>("ReportPageView")!;
            var recordsSearchBox = reportPage.FindControl<TextBox>("RecordsSearchBox")!;
            reportPage.FocusSummaryHeading();
            FlushUi(window);

            window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
            FlushUi(window);
            vm.ReportPage.SelectedDetailTab.ShouldBe(ReportDetailTab.Records);
            recordsSearchBox.IsFocused.ShouldBeTrue();

            // 4. Expanded Live Log Drawer with focus inside drawer -> focuses LogSearchBox
            window.KeyPressQwerty(PhysicalKey.L, RawInputModifiers.Control);
            FlushUi(window);

            var drawerView = window.FindControl<LiveLogDrawerView>("LiveLogDrawer")!;
            var drawerLevelFilter = drawerView.FindControl<ComboBox>("LevelFilterComboBox")!;
            var drawerSearchBox = drawerView.FindControl<TextBox>("LogSearchBox")!;
            drawerLevelFilter.Focus();
            FlushUi(window);

            window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
            FlushUi(window);
            drawerSearchBox.IsFocused.ShouldBeTrue();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task F5_ViaHeadlessKeyPress_RefreshesActiveViewAndIsSuppressedDuringActiveRun()
    {
        var ct = TestContext.Current.CancellationToken;
        var harness = CreatePopulatedHarness();
        var window = harness.Window;
        var vm = harness.ViewModel;

        var cleanRefreshes = 0;
        var reportRefreshes = 0;
        var backupsRefreshes = 0;
        var skipListRefreshes = 0;

        vm.CleanPage.RefreshRequested += (_, _) => cleanRefreshes++;
        vm.ReportPage.RefreshRequested += (_, _) => reportRefreshes++;
        vm.BackupsPage.RefreshRequested += (_, _) => backupsRefreshes++;
        vm.SkipListPage.RefreshRequested += (_, _) => skipListRefreshes++;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            FlushUi(window);

            // Clean view F5
            window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
            FlushUi(window);
            cleanRefreshes.ShouldBe(1);

            // Report view F5
            window.KeyPressQwerty(PhysicalKey.Digit2, RawInputModifiers.Control);
            FlushUi(window);
            window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
            FlushUi(window);
            reportRefreshes.ShouldBe(1);

            // Backups view F5
            window.KeyPressQwerty(PhysicalKey.Digit3, RawInputModifiers.Control);
            FlushUi(window);
            window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
            FlushUi(window);
            backupsRefreshes.ShouldBe(1);

            // Skip List view F5
            window.KeyPressQwerty(PhysicalKey.Digit4, RawInputModifiers.Control);
            FlushUi(window);
            window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
            FlushUi(window);
            skipListRefreshes.ShouldBe(1);

            // Active run suppresses F5 refresh on Clean
            window.KeyPressQwerty(PhysicalKey.Digit1, RawInputModifiers.Control);
            FlushUi(window);
            vm.BeginRun(CleaningMode.DryRun, totalPlugins: 1);
            FlushUi(window);

            window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
            FlushUi(window);
            cleanRefreshes.ShouldBe(1);

            vm.CompleteRun(autoSwitchToReport: false);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task Esc_ClosesOutputBackupPopoverAndClearsSearch_WhileNeverCancellingActiveCleaningRun()
    {
        var ct = TestContext.Current.CancellationToken;
        var harness = CreatePopulatedHarness();
        var window = harness.Window;
        var vm = harness.ViewModel;

        var cancelRequestedCount = 0;
        vm.RunCancellationRequested += (_, _) => cancelRequestedCount++;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            FlushUi(window);

            var ribbonView = window.FindControl<EnvironmentRibbonView>("EnvironmentRibbon")!;
            var outputPopover = ribbonView.FindControl<Avalonia.Controls.Primitives.Popup>("OutputQuickPopover")!;
            var cleanPage = window.FindControl<CleanView>("CleanPageView")!;
            var cleanSearchBox = cleanPage.FindControl<TextBox>("QueueSearchBox")!;

            // Start an active Live Clean run, then open Output/Backup popover (read-only view during run),
            // expand Live Log Drawer, and enter a Clean search query.
            vm.BeginRun(CleaningMode.LiveClean, totalPlugins: 2);
            vm.EnvironmentRibbon.IsOutputPopoverOpen = true;
            vm.IsLogDrawerExpanded = true;
            vm.CleanPage.SearchQuery = "Dawnguard";
            FlushUi(window);

            outputPopover.IsOpen.ShouldBeTrue();
            vm.IsRunActive.ShouldBeTrue();

            // 1st Esc: closes Output/Backup popover first; drawer & search stay intact; active run NOT cancelled.
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            FlushUi(window);

            vm.EnvironmentRibbon.IsOutputPopoverOpen.ShouldBeFalse();
            outputPopover.IsOpen.ShouldBeFalse();
            vm.IsLogDrawerExpanded.ShouldBeTrue();
            vm.CleanPage.SearchQuery.ShouldBe("Dawnguard");
            vm.IsRunActive.ShouldBeTrue();
            vm.IsCancelRequested.ShouldBeFalse();
            cancelRequestedCount.ShouldBe(0);

            // Focus Clean search box and press Esc: clears search first before collapsing drawer; run NOT cancelled.
            cleanSearchBox.Focus();
            FlushUi(window);

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            FlushUi(window);

            vm.CleanPage.SearchQuery.ShouldBeEmpty();
            vm.IsLogDrawerExpanded.ShouldBeTrue();
            vm.IsRunActive.ShouldBeTrue();
            vm.IsCancelRequested.ShouldBeFalse();
            cancelRequestedCount.ShouldBe(0);

            // Next Esc: collapses Live Log Drawer; run NOT cancelled.
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            FlushUi(window);

            vm.IsLogDrawerExpanded.ShouldBeFalse();
            vm.IsRunActive.ShouldBeTrue();
            vm.IsCancelRequested.ShouldBeFalse();
            cancelRequestedCount.ShouldBe(0);

            // Repeated Esc when no popover/drawer/search is open: NEVER cancels the active cleaning run!
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            FlushUi(window);

            vm.IsRunActive.ShouldBeTrue();
            vm.IsCancelRequested.ShouldBeFalse();
            cancelRequestedCount.ShouldBe(0);

            vm.CompleteRun(autoSwitchToReport: false);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task Esc_ClosesExportPopoverOnReportViewBeforeDrawerOrSearch_WithoutCancellingActiveRun()
    {
        var ct = TestContext.Current.CancellationToken;
        var harness = CreatePopulatedHarness();
        var window = harness.Window;
        var vm = harness.ViewModel;

        var cancelRequestedCount = 0;
        vm.RunCancellationRequested += (_, _) => cancelRequestedCount++;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            FlushUi(window);

            // Navigate to Report view via Ctrl+2
            window.KeyPressQwerty(PhysicalKey.Digit2, RawInputModifiers.Control);
            FlushUi(window);

            var reportPage = window.FindControl<ReportView>("ReportPageView")!;
            var exportButton = reportPage.FindControl<Button>("ExportMenuButton")!;
            exportButton.Flyout.ShouldNotBeNull();

            // Start an active Dry Run, expand drawer, set Report Records search text, and open Export ▾ popover.
            vm.BeginRun(CleaningMode.DryRun, totalPlugins: 1);
            vm.IsLogDrawerExpanded = true;
            vm.ReportPage.RecordsSearchText = "TestRef";
            FlushUi(window);

            exportButton.Flyout!.ShowAt(exportButton);
            FlushUi(window);
            exportButton.Flyout.IsOpen.ShouldBeTrue();

            // 1st Esc must close Export ▾ popover FIRST without collapsing drawer, clearing search, or cancelling run.
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            FlushUi(window);

            exportButton.Flyout.IsOpen.ShouldBeFalse();
            vm.IsLogDrawerExpanded.ShouldBeTrue();
            vm.ReportPage.RecordsSearchText.ShouldBe("TestRef");
            vm.IsRunActive.ShouldBeTrue();
            vm.IsCancelRequested.ShouldBeFalse();
            cancelRequestedCount.ShouldBe(0);

            // Re-open Export ▾ popover and route Esc directly through MainWindow tunnel KeyDown
            // (verifying MainWindow's shortcut router recognizes open ReportView flyouts as popovers).
            exportButton.Flyout.ShowAt(exportButton);
            FlushUi(window);
            exportButton.Flyout.IsOpen.ShouldBeTrue();

            var tunnelEsc = new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.Escape,
                KeyModifiers = KeyModifiers.None,
                Source = window
            };
            window.RaiseEvent(tunnelEsc);
            FlushUi(window);

            tunnelEsc.Handled.ShouldBeTrue();
            exportButton.Flyout.IsOpen.ShouldBeFalse();
            vm.IsLogDrawerExpanded.ShouldBeTrue();
            vm.ReportPage.RecordsSearchText.ShouldBe("TestRef");
            vm.IsRunActive.ShouldBeTrue();
            vm.IsCancelRequested.ShouldBeFalse();
            cancelRequestedCount.ShouldBe(0);

            // Also verify Esc clears Skip List search text cleanly without cancelling an active run.
            window.KeyPressQwerty(PhysicalKey.Digit4, RawInputModifiers.Control);
            FlushUi(window);
            var skipListPage = window.FindControl<SkipListView>("SkipListPageView")!;
            var skipListSearchBox = skipListPage.FindControl<TextBox>("SkipListSearchBox")!;
            vm.SkipListPage.SearchQuery = "USSEP";
            skipListSearchBox.Focus();
            FlushUi(window);

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            FlushUi(window);

            vm.SkipListPage.SearchQuery.ShouldBeEmpty();
            vm.IsRunActive.ShouldBeTrue();
            vm.IsCancelRequested.ShouldBeFalse();
            cancelRequestedCount.ShouldBe(0);

            vm.CompleteRun(autoSwitchToReport: false);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task Space_InLiveMainWindowCleanView_TogglesSelectableRowsWhileLeavingHardBlockedMastersUntouched()
    {
        var ct = TestContext.Current.CancellationToken;
        var harness = CreatePopulatedHarness();
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            FlushUi(window);

            var cleanPage = window.FindControl<CleanView>("CleanPageView")!;
            var grid = cleanPage.FindControl<DataGrid>("CleaningQueueDataGrid")!;
            var liveRegion = window.FindControl<UiaLiveRegionHost>("LiveRegionHost")!;

            var skyrimRow = vm.CleanPage.VisiblePlugins.Single(r => r.Plugin == harness.SkyrimMaster);
            var dawnguardRow = vm.CleanPage.VisiblePlugins.Single(r => r.Plugin == harness.Dawnguard);
            var bundledSkipRow = vm.CleanPage.VisiblePlugins.Single(r => r.Plugin == harness.BundledSkipped);
            var userModRow = vm.CleanPage.VisiblePlugins.Single(r => r.Plugin == harness.UserMod);

            skyrimRow.ProtectionDecision.ShouldBe(SkipListDecision.HardBlockedMaster);
            skyrimRow.CanToggleQueue.ShouldBeFalse();
            dawnguardRow.CanToggleQueue.ShouldBeTrue();
            userModRow.CanToggleQueue.ShouldBeTrue();
            bundledSkipRow.CanToggleQueue.ShouldBeFalse();

            // Verify realized CheckBox for the Hard-Blocked Master is disabled in the visual tree.
            var realizedSkyrimRow = grid.GetVisualDescendants()
                .OfType<DataGridRow>()
                .FirstOrDefault(r => ReferenceEquals(r.DataContext, skyrimRow));
            realizedSkyrimRow.ShouldNotBeNull();
            var skyrimCheckBox = realizedSkyrimRow!.GetVisualDescendants().OfType<CheckBox>().Single();
            skyrimCheckBox.IsEnabled.ShouldBeFalse();
            skyrimCheckBox.IsChecked.ShouldBe(false);

            // Focus CleaningQueueDataGrid for real keyboard routing via MainWindow.
            grid.Focus();
            FlushUi(window);

            // 1. Single normal selectable row: Space toggles ON then OFF.
            grid.SelectedItems.Clear();
            grid.SelectedItems.Add(dawnguardRow);
            FlushUi(window);

            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            FlushUi(window);
            dawnguardRow.IsQueued.ShouldBeTrue();
            vm.CleanPage.QueuedPluginCount.ShouldBe(1);

            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            FlushUi(window);
            dawnguardRow.IsQueued.ShouldBeFalse();
            vm.CleanPage.QueuedPluginCount.ShouldBe(0);

            // 2. Single Hard-Blocked Master row: Space leaves it untouched and emits Polite UIA notice.
            grid.SelectedItems.Clear();
            grid.SelectedItems.Add(skyrimRow);
            FlushUi(window);

            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            FlushUi(window);
            skyrimRow.IsQueued.ShouldBeFalse();
            vm.CleanPage.QueuedPluginCount.ShouldBe(0);
            liveRegion.PoliteRegion.Text.ShouldNotBeNullOrWhiteSpace();
            liveRegion.PoliteRegion.Text!.ShouldContain("Skipped 1");

            // 3. Mixed multi-row selection: Space toggles normal rows ON then OFF while Hard-Blocked Master
            //    and non-overridden Skip List row stay permanently unselected.
            grid.SelectedItems.Clear();
            grid.SelectedItems.Add(skyrimRow);
            grid.SelectedItems.Add(bundledSkipRow);
            grid.SelectedItems.Add(dawnguardRow);
            grid.SelectedItems.Add(userModRow);
            FlushUi(window);

            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            FlushUi(window);

            dawnguardRow.IsQueued.ShouldBeTrue();
            userModRow.IsQueued.ShouldBeTrue();
            skyrimRow.IsQueued.ShouldBeFalse();
            bundledSkipRow.IsQueued.ShouldBeFalse();
            vm.CleanPage.QueuedPluginCount.ShouldBe(2);
            liveRegion.PoliteRegion.Text!.ShouldContain("Skipped 2");

            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            FlushUi(window);

            dawnguardRow.IsQueued.ShouldBeFalse();
            userModRow.IsQueued.ShouldBeFalse();
            skyrimRow.IsQueued.ShouldBeFalse();
            bundledSkipRow.IsQueued.ShouldBeFalse();
            vm.CleanPage.QueuedPluginCount.ShouldBe(0);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaTheory]
    [InlineData(-3840, 120, 1280, 800, 1.0)]   // Disconnected left secondary monitor
    [InlineData(4200, 140, 1200, 740, 1.0)]    // Disconnected far-right monitor
    [InlineData(240, 2600, 1200, 740, 1.0)]    // Disconnected far-bottom monitor
    [InlineData(200, -2200, 1200, 740, 1.0)]   // Disconnected far-top monitor
    [InlineData(1885, 120, 1200, 740, 1.0)]    // Unreachable sliver off right edge (< 100 DIP visible)
    [InlineData(100, 80, 3200, 1800, 1.0)]     // Oversized dimensions exceeding WorkingArea at 100% DPI
    [InlineData(-2500, -900, 2400, 1500, 1.5)] // Disconnected + oversized at 150% DPI
    public void MainWindow_StartupRestoration_ClampsOffScreenAndOversizedPersistedBoundsOntoMockPrimaryWorkingArea(
        double persistedX,
        double persistedY,
        double persistedWidth,
        double persistedHeight,
        double scaling)
    {
        // Mock primary monitor with a 40px top taskbar so WorkingArea has a non-zero Y origin.
        var mockPrimary = new ScreenDescriptor(
            Bounds: new PixelRect(0, 0, 1920, 1080),
            WorkingArea: new PixelRect(0, 40, 1920, 1040),
            Scaling: scaling,
            IsPrimary: true,
            DisplayName: "Mock Primary");

        var settings = new InMemorySettingsService(new AppSettings
        {
            Ui = UiPreferences.Default with
            {
                WindowBounds = new WindowBoundsSettings(
                    X: persistedX,
                    Y: persistedY,
                    Width: persistedWidth,
                    Height: persistedHeight,
                    IsMaximized: false)
            }
        });

        var boundsManager = new WindowBoundsManager(_ => [mockPrimary]);
        var harness = CreatePopulatedHarness(settingsService: settings, windowBoundsManager: boundsManager);
        var window = harness.Window;

        window.Show();
        try
        {
            FlushUi(window);

            var working = mockPrimary.WorkingArea;
            var expectedMaxDipWidth = working.Width / scaling;
            var expectedMaxDipHeight = working.Height / scaling;
            var physicalWidth = (int)Math.Round(window.Width * scaling);
            var physicalHeight = (int)Math.Round(window.Height * scaling);

            window.MinWidth.ShouldBe(WindowBoundsManager.MinWidth);
            window.MinHeight.ShouldBe(WindowBoundsManager.MinHeight);
            window.WindowState.ShouldBe(WindowState.Normal);

            window.Width.ShouldBeGreaterThanOrEqualTo(WindowBoundsManager.MinWidth);
            window.Height.ShouldBeGreaterThanOrEqualTo(WindowBoundsManager.MinHeight);
            window.Width.ShouldBeLessThanOrEqualTo(expectedMaxDipWidth + 0.5);
            window.Height.ShouldBeLessThanOrEqualTo(expectedMaxDipHeight + 0.5);

            window.Position.X.ShouldBeGreaterThanOrEqualTo(working.X);
            window.Position.Y.ShouldBeGreaterThanOrEqualTo(working.Y);
            (window.Position.X + physicalWidth).ShouldBeLessThanOrEqualTo(working.Right);
            (window.Position.Y + physicalHeight).ShouldBeLessThanOrEqualTo(working.Bottom);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_ResetWindowLayout_ClampsAndCentersOnMockPrimaryWorkingArea()
    {
        var mockPrimary = new ScreenDescriptor(
            Bounds: new PixelRect(0, 0, 1920, 1080),
            WorkingArea: new PixelRect(0, 0, 1920, 1040),
            Scaling: 1.5,
            IsPrimary: true,
            DisplayName: "Laptop 150%");

        var settings = new InMemorySettingsService(new AppSettings
        {
            Ui = UiPreferences.Default with
            {
                WindowBounds = new WindowBoundsSettings(-5000, -3000, 1600, 900, IsMaximized: false)
            }
        });

        var boundsManager = new WindowBoundsManager(_ => [mockPrimary]);
        var harness = CreatePopulatedHarness(settingsService: settings, windowBoundsManager: boundsManager);
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.Show();
        try
        {
            FlushUi(window);

            await vm.SettingsPage.ResetWindowLayoutCommand.ExecuteAsync(null);
            FlushUi(window);

            // 1920x1040 @ 150% = 1280 x 693.33 DIPs -> 90% first-launch cap = 1152 x 624 DIPs.
            window.Width.ShouldBe(1152.0, tolerance: 0.5);
            window.Height.ShouldBe(624.0, tolerance: 0.5);
            window.WindowState.ShouldBe(WindowState.Normal);
            window.Position.X.ShouldBeGreaterThanOrEqualTo(mockPrimary.WorkingArea.X);
            window.Position.Y.ShouldBeGreaterThanOrEqualTo(mockPrimary.WorkingArea.Y);
            (window.Position.X + (int)Math.Round(window.Width * mockPrimary.Scaling))
                .ShouldBeLessThanOrEqualTo(mockPrimary.WorkingArea.Right);
            (window.Position.Y + (int)Math.Round(window.Height * mockPrimary.Scaling))
                .ShouldBeLessThanOrEqualTo(mockPrimary.WorkingArea.Bottom);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    private PopulatedHarness CreatePopulatedHarness(
        ISettingsService? settingsService = null,
        IWindowBoundsManager? windowBoundsManager = null)
    {
        var dataDirectory = Path.Combine(_sandboxRoot, "SkyrimSE", "Data");
        Directory.CreateDirectory(dataDirectory);

        var skyrimMaster = PluginKey.Parse("Skyrim.esm");
        var dawnguard = PluginKey.Parse("Dawnguard.esm");
        var userMod = PluginKey.Parse("UserMod.esp");
        var bundledSkipped = PluginKey.Parse("Unofficial Skyrim Special Edition Patch.esp");

        PluginKey[] plugins = [skyrimMaster, dawnguard, bundledSkipped, userMod];
        var loadOrderResolver = CreateLoadOrderResolver(TargetGame.SkyrimSE, dataDirectory, plugins);
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);

        var registry = ViewModelTestHarness.CreateGameRegistry(out _, out _);
        var settings = settingsService ?? new InMemorySettingsService();

        var discovery = Substitute.For<IGameDiscoveryService>();
        var env = ViewModelTestHarness.CreateEnvironment(TargetGame.SkyrimSE, RuntimeEnvironmentKind.Mo2Usvfs, dataDirectory);
        discovery.ResolveEnvironment(TargetGame.SkyrimSE, Arg.Any<TargetGameSettings?>()).Returns(env);
        discovery.ResolveEnvironment(TargetGame.Fallout4, Arg.Any<TargetGameSettings?>())
            .Returns(_ => ViewModelTestHarness.CreateEnvironment(TargetGame.Fallout4, RuntimeEnvironmentKind.VortexDeployed));

        var skipList = Substitute.For<ISkipListService>();
        skipList.CurrentDocument.Returns(UserSkipListDocument.Empty);
        skipList.GetHardBlockedMasters(Arg.Any<TargetGame>()).Returns([skyrimMaster]);
        skipList.GetBundledRules(Arg.Any<TargetGame>()).Returns(
        [
            new BundledSkipRule(
                RuleId: "skyrimse-ussep",
                TargetGame: TargetGame.SkyrimSE,
                Plugin: bundledSkipped,
                Reason: "Bundled protection for USSEP.")
        ]);
        skipList.LoadAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new SkipListLoadResult(true, UserSkipListDocument.Empty)));
        skipList.Evaluate(Arg.Any<TargetGame>(), Arg.Any<PluginKey>())
            .Returns(call =>
            {
                var game = call.ArgAt<TargetGame>(0);
                var plugin = call.ArgAt<PluginKey>(1);
                if (plugin == skyrimMaster)
                {
                    return new SkipListEvaluation
                    {
                        TargetGame = game,
                        Plugin = plugin,
                        Decision = SkipListDecision.HardBlockedMaster,
                        Reason = "Core base-game Master permanently barred from automated cleaning."
                    };
                }

                if (plugin == bundledSkipped)
                {
                    return new SkipListEvaluation
                    {
                        TargetGame = game,
                        Plugin = plugin,
                        Decision = SkipListDecision.SkippedByBundledRule,
                        Reason = "Bundled Skip List protection."
                    };
                }

                return new SkipListEvaluation
                {
                    TargetGame = game,
                    Plugin = plugin,
                    Decision = SkipListDecision.Cleanable
                };
            });

        var loot = Substitute.For<ILootMetadataService>();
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

        var reportHistory = Substitute.For<IReportHistoryService>();
        var sampleReport = new CleaningRunReport
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.DryRun,
            DataDirectory = dataDirectory,
            StartedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-5),
            CompletedAtUtc = DateTimeOffset.UtcNow,
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = dawnguard,
                    Status = CleaningStatus.WouldClean,
                    ItmCount = 2,
                    UdrCount = 1,
                    PassesExecuted = 1,
                    Findings =
                    [
                        new CleaningFinding(
                            Category: CleaningFindingCategory.Udr,
                            PassNumber: 1,
                            Record: new RecordIdentity(dawnguard, 0x02000800u, "REFR", "TestRef"),
                            Action: CleaningFindingAction.UndeletedAndDisabled,
                            Detail: "Repaired deleted reference")
                    ]
                }
            ]
        };
        var persistedSample = new PersistedCleaningReport
        {
            FilePath = Path.Combine(_sandboxRoot, "reports", "SkyrimSE", "sample.json"),
            FileName = "sample.json",
            FileSizeBytes = 1024,
            Document = new JsonCleaningReportDocument
            {
                SchemaVersion = 1,
                Report = sampleReport,
                TotalRecordCount = 1,
                IncludedRecordCount = 1
            }
        };
        reportHistory.ListReportsAsync(Arg.Any<TargetGame>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ReportHistoryListResult(
                TargetGame.SkyrimSE,
                Path.Combine(_sandboxRoot, "reports", "SkyrimSE"),
                [persistedSample],
                Array.Empty<ReportHistoryWarning>())));
        reportHistory.GetLatestReportAsync(Arg.Any<TargetGame>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<PersistedCleaningReport?>(persistedSample));

        var backupService = Substitute.For<IBackupService>();
        backupService.ListRunsAsync(Arg.Any<TargetGame>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BackupRunListResult(
                TargetGame.SkyrimSE,
                Path.Combine(_sandboxRoot, "backups", "SkyrimSE"),
                Array.Empty<BackupRunInfo>(),
                0,
                Array.Empty<BackupRunWarning>())));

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
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter,
            reportHistoryService: reportHistory,
            backupService: backupService);

        var window = new MainWindow(
            vm,
            themeService: null,
            windowBoundsManager: windowBoundsManager ?? new WindowBoundsManager(),
            activeRunCloseGuard: closeGuard,
            shortcutRouter: new KeyboardShortcutRouter(),
            landmarkCycler: new WorkbenchLandmarkCycler(),
            uiaAnnouncementService: uia,
            settingsService: settings);

        return new PopulatedHarness(window, vm, settings, uia, skyrimMaster, dawnguard, bundledSkipped, userMod);
    }

    private static ILoadOrderResolver CreateLoadOrderResolver(
        TargetGame game,
        string dataDirectory,
        IReadOnlyList<PluginKey> plugins)
    {
        var entries = new List<ResolvedLoadOrderEntry>(plugins.Count);
        for (var i = 0; i < plugins.Count; i++)
        {
            var plugin = plugins[i];
            var filePath = Path.Combine(dataDirectory, plugin.FileName);
            var header = new PluginHeaderInfo(
                Plugin: plugin,
                FilePath: filePath,
                RawFlags: plugin.Type == PluginType.Master ? 0x0000_0001u : 0u,
                HasEsmFlag: plugin.Type == PluginType.Master,
                HasEslFlag: plugin.Type == PluginType.Light,
                IsLocalized: false,
                HeaderVersion: 1.7f,
                FormVersion: 44,
                DeclaredMasters: i == 0 ? Array.Empty<PluginKey>() : [plugins[0]],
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

    private static void FlushUi(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private sealed record PopulatedHarness(
        MainWindow Window,
        MainWindowViewModel ViewModel,
        ISettingsService Settings,
        UiaAnnouncementService Uia,
        PluginKey SkyrimMaster,
        PluginKey Dawnguard,
        PluginKey BundledSkipped,
        PluginKey UserMod);
}
