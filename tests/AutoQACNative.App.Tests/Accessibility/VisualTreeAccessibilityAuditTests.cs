using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Controls;
using AutoQACNative.App.Input;
using AutoQACNative.App.Logging;
using AutoQACNative.App.Services;
using AutoQACNative.App.Tests.ViewModels;
using AutoQACNative.App.ViewModels;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.App.Views;
using AutoQACNative.App.Views.Pages;
using AutoQACNative.App.Views.Shell;
using AutoQACNative.App.Windowing;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Diagnostics;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.LoadOrder;
using AutoQACNative.Core.Logging;
using AutoQACNative.Core.Loot;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using AutoQACNative.Core.SkipList;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;
using Path = System.IO.Path;

namespace AutoQACNative.App.Tests.Accessibility;

[Collection("HeadlessMainWindow")]
public sealed class VisualTreeAccessibilityAuditTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly IAppPaths _appPaths;

    public VisualTreeAccessibilityAuditTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"A11yAudit_{Guid.NewGuid():N}");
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

    #region Auditor Contract Verification (Catches Real Violations)

    [AvaloniaFact]
    public void Auditor_DetectsUnlabeledInteractiveControlsDecorativeIconsOpenPopupsAndInvalidLandmarks()
    {
        var iconOnlyButton = new Button
        {
            Name = "BrokenIconButton",
            Content = new SymbolIcon { Symbol = Symbol.Delete } // Missing AccessibilityView.Raw AND button missing Name!
        };

        var unlabeledToggle = new ToggleButton
        {
            Name = "BrokenToggleButton",
            Content = new PathIcon { Data = StreamGeometry.Parse("M 0,0 L 10,10") } // Missing Raw AND toggle missing Name!
        };

        var unlabeledTextBox = new TextBox
        {
            Name = "BrokenSearchBox",
            Text = "Some typed value",
            PlaceholderText = "Search..."
        };

        var unlabeledComboBox = new ComboBox
        {
            Name = "BrokenComboBox",
            ItemsSource = new[] { "Option A", "Option B" },
            SelectedIndex = 0
        };

        var unlabeledCheckBox = new CheckBox
        {
            Name = "BrokenCheckBox"
        };

        var unlabeledFontIcon = new FAFontIcon
        {
            Name = "BrokenFontIcon",
            Glyph = "\uE710"
        };

        var decorativePathInButton = new Button
        {
            Name = "ButtonWithUnmarkedPath",
            Content = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Children =
                {
                    new Avalonia.Controls.Shapes.Path { Name = "BrokenPath", Data = StreamGeometry.Parse("M 0,0 L 8,8") },
                    new TextBlock { Text = "Action" }
                }
            }
        };

        var decorativeSeparatorGlyph = new TextBlock
        {
            Name = "BrokenSeparatorDot",
            Text = "·"
        };

        var decorativePuaGlyph = new TextBlock
        {
            Name = "BrokenPuaGlyph",
            Text = "\uE710"
        };

        var brokenLandmark = new Border
        {
            Name = "BrokenLandmarkBorder"
        };
        AutomationProperties.SetLandmarkType(brokenLandmark, AutomationLandmarkType.Region);
        // Intentionally missing AccessibilityView.Control and Name.

        var brokenHeading = new TextBlock
        {
            Name = "BrokenHeadingLevel",
            Text = "Too Deep Heading"
        };
        AutomationProperties.SetHeadingLevel(brokenHeading, 4);

        var popupButton = new Button
        {
            Name = "BrokenPopupIconButton",
            Content = new SymbolIcon
            {
                Symbol = Symbol.Dismiss,
                [AutomationProperties.AccessibilityViewProperty] = AccessibilityView.Raw
            }
        };
        var openPopup = new Popup
        {
            Name = "AuditTestPopup",
            Child = popupButton,
            IsOpen = true
        };

        var hostPanel = new StackPanel
        {
            Children =
            {
                iconOnlyButton,
                unlabeledToggle,
                unlabeledTextBox,
                unlabeledComboBox,
                unlabeledCheckBox,
                unlabeledFontIcon,
                decorativePathInButton,
                decorativeSeparatorGlyph,
                decorativePuaGlyph,
                brokenLandmark,
                brokenHeading,
                openPopup
            }
        };

        var window = new Window { Width = 640, Height = 480, Content = hostPanel };
        window.Show();
        try
        {
            FlushLayout(window);

            var report = VisualTreeAccessibilityAuditor.Audit(hostPanel);
            report.IsClean.ShouldBeFalse();

            // Interactive controls
            report.Violations.ShouldContain(v => v.Rule == "InteractiveControlAccessibleName" && v.ControlName == "BrokenIconButton" && v.VisualPath.Contains("Button#BrokenIconButton"));
            report.Violations.ShouldContain(v => v.Rule == "InteractiveControlAccessibleName" && v.ControlName == "BrokenToggleButton");
            report.Violations.ShouldContain(v => v.Rule == "InteractiveControlAccessibleName" && v.ControlName == "BrokenSearchBox");
            report.Violations.ShouldContain(v => v.Rule == "InteractiveControlAccessibleName" && v.ControlName == "BrokenComboBox");
            report.Violations.ShouldContain(v => v.Rule == "InteractiveControlAccessibleName" && v.ControlName == "BrokenCheckBox");
            report.Violations.ShouldContain(v => v.Rule == "InteractiveControlAccessibleName" && v.ControlName == "BrokenPopupIconButton");

            // Decorative icons & glyphs
            report.Violations.ShouldContain(v => v.Rule == "DecorativeIconRawAccessibilityView" && v.ControlType == nameof(SymbolIcon));
            report.Violations.ShouldContain(v => v.Rule == "DecorativeIconRawAccessibilityView" && v.ControlType == nameof(PathIcon));
            report.Violations.ShouldContain(v => v.Rule == "DecorativeIconRawAccessibilityView" && v.ControlName == "BrokenFontIcon");
            report.Violations.ShouldContain(v => v.Rule == "DecorativeIconRawAccessibilityView" && v.ControlName == "BrokenPath");
            report.Violations.ShouldContain(v => v.Rule == "DecorativeIconRawAccessibilityView" && v.ControlName == "BrokenSeparatorDot");
            report.Violations.ShouldContain(v => v.Rule == "DecorativeIconRawAccessibilityView" && v.ControlName == "BrokenPuaGlyph");

            // Landmark & Heading invariants
            report.Violations.ShouldContain(v => v.Rule == "LandmarkAccessibilityView" && v.ControlName == "BrokenLandmarkBorder");
            report.Violations.ShouldContain(v => v.Rule == "LandmarkAccessibleName" && v.ControlName == "BrokenLandmarkBorder");
            report.Violations.ShouldContain(v => v.Rule == "HeadingLevelRange" && v.ControlName == "BrokenHeadingLevel");
        }
        finally
        {
            openPopup.IsOpen = false;
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public void Auditor_PassesWhenControlsUseVisibleTextAccessTextNameOrLabeledByAndIconsAreRaw()
    {
        var label = new TextBlock { Name = "TargetLabel", Text = "Plugin Name" };
        var labeledTextBox = new TextBox { Name = "ValidTextBox" };
        AutomationProperties.SetLabeledBy(labeledTextBox, label);

        var namedComboBox = new ComboBox
        {
            Name = "ValidComboBox",
            ItemsSource = new[] { "Skyrim SE/AE" },
            SelectedIndex = 0
        };
        AutomationProperties.SetName(namedComboBox, "Target Game");

        var accessTextButton = new Button
        {
            Name = "ValidAccessTextButton",
            Content = new AccessText { Text = "_Save" }
        };

        var namedIconButton = new Button
        {
            Name = "ValidIconButton",
            Content = new SymbolIcon
            {
                Symbol = Symbol.ArrowSync,
                [AutomationProperties.AccessibilityViewProperty] = AccessibilityView.Raw
            }
        };
        AutomationProperties.SetName(namedIconButton, "Refresh");

        var validCheckBox = new CheckBox
        {
            Name = "ValidCheckBox",
            Content = "Enable Backups"
        };

        var validSeparator = new TextBlock
        {
            Name = "ValidSeparator",
            Text = "·"
        };
        AccessibilityHelpers.MarkDecorative(validSeparator);

        var validRegion = new Border
        {
            Name = "ValidRegion",
            Child = new StackPanel
            {
                Children =
                {
                    label,
                    labeledTextBox,
                    namedComboBox,
                    accessTextButton,
                    namedIconButton,
                    validCheckBox,
                    validSeparator
                }
            }
        };
        AccessibilityHelpers.ConfigureLandmark(validRegion, AutomationLandmarkType.Region, "Valid Region");

        var window = new Window { Width = 640, Height = 480, Content = validRegion };
        window.Show();
        try
        {
            FlushLayout(window);
            VisualTreeAccessibilityAuditor.AssertAccessible(validRegion, "ValidAccessibleFixture");
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    #endregion

    #region MainWindow Shell, Live Log Drawer, Compact Rail & Output/Backup Popover

    [AvaloniaFact]
    public async Task MainWindow_ShellLandmarks_ExpandedLiveLogDrawer_OutputPopover_AndCompactRail_PassVisualTreeAudit()
    {
        var ct = TestContext.Current.CancellationToken;
        var harness = await CreatePopulatedMainWindowHarnessAsync(ct);
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            FlushLayout(window);

            // Populate SafetyBannerBar (disabling in-place Backups raises a critical safety banner).
            await vm.EnvironmentRibbon.SetBackupEnabledAsync(false);

            // Populate QuietFooter (both app update pill AND subdued LOOT issue badge visible).
            vm.QuietFooter.SetAvailableAppUpdate(new AppUpdateNotification(
                "2.0.0",
                new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v2.0.0"),
                "Accessibility audit release"));

            // Populate and expand LiveLogDrawer (entries + degraded file sink banner + search query + status feedback).
            harness.RingBuffer.Append(DateTimeOffset.UtcNow, LogLevel.Information, "AutoQACNative.Engine", "Started QAC session");
            harness.RingBuffer.Append(DateTimeOffset.UtcNow, LogLevel.Warning, "AutoQACNative.Engine", "Deleted navmesh detected");
            harness.RingBuffer.Append(DateTimeOffset.UtcNow, LogLevel.Error, "AutoQACNative.Engine", "Failed to write plugin", "System.IO.IOException: Sharing violation");
            harness.LogHealthMonitor.ReportFileSinkDegraded("Log directory read-only");
            vm.IsLogDrawerExpanded = true;
            vm.LiveLogDrawer!.SearchQuery = "Engine";
            FlushLayout(window);

            // Verify primary shell landmarks (header/ribbon, navigation, safety banners, main workspace, live log drawer, footer).
            var navView = window.FindControl<FANavigationView>("WorkbenchNavigationView");
            var ribbon = window.FindControl<EnvironmentRibbonView>("EnvironmentRibbon");
            var safetyBanners = window.FindControl<SafetyBannerBarView>("SafetyBannerBar");
            var mainHost = window.FindControl<Border>("MainContentHost");
            var liveLogDrawer = window.FindControl<LiveLogDrawerView>("LiveLogDrawer");
            var quietFooter = window.FindControl<QuietFooterView>("QuietFooter");
            var logSearchBox = liveLogDrawer!.FindControl<TextBox>("LogSearchBox");

            VisualTreeAccessibilityAuditor.AssertLandmark(navView, AutomationLandmarkType.Navigation, "Shell Navigation Rail");
            VisualTreeAccessibilityAuditor.AssertLandmark(ribbon, AutomationLandmarkType.Banner, "Environment and Action Ribbon");
            VisualTreeAccessibilityAuditor.AssertLandmark(safetyBanners, AutomationLandmarkType.Region, "Safety Banner Bar");
            VisualTreeAccessibilityAuditor.AssertLandmark(mainHost, AutomationLandmarkType.Main, "Main Workbench Content");
            VisualTreeAccessibilityAuditor.AssertLandmark(liveLogDrawer, AutomationLandmarkType.Region, "Live Log Drawer");
            VisualTreeAccessibilityAuditor.AssertLandmark(quietFooter, AutomationLandmarkType.ContentInfo, "Quiet Footer");
            VisualTreeAccessibilityAuditor.AssertLandmark(logSearchBox, AutomationLandmarkType.Search, "Live Log Drawer Search");

            // 1. Audit MainWindow with OutputQuickPopover OPEN in In-Place mode.
            vm.EnvironmentRibbon.IsOutputPopoverOpen = true;
            FlushLayout(window);

            var outputPopover = ribbon!.FindControl<Popup>("OutputQuickPopover")!;
            outputPopover.IsOpen.ShouldBeTrue();
            var inPlaceReport = VisualTreeAccessibilityAuditor.AssertAccessible(
                window,
                "MainWindow + Expanded LiveLogDrawer + OutputQuickPopover (In-Place)",
                outputPopover.Child);
            inPlaceReport.InspectedInteractiveControlCount.ShouldBeGreaterThan(15);
            inPlaceReport.InspectedDecorativeIconCount.ShouldBeGreaterThan(10);

            // Verify OutputQuickPopover heading level 3.
            var popoverHeading = outputPopover.Child!.GetVisualDescendants()
                .OfType<TextBlock>()
                .FirstOrDefault(static tb => tb.Text == "Output & Backup Mode");
            VisualTreeAccessibilityAuditor.AssertHeading(popoverHeading, 3, "Output & Backup Mode Popover Heading");

            // 2. Switch OutputQuickPopover to Alternate Output Directory mode with validation error and re-audit.
            await vm.EnvironmentRibbon.SelectAlternateOutputCommand.ExecuteAsync(null);
            await vm.EnvironmentRibbon.SetAlternateOutputDirectoryAsync(Path.Combine(harness.DataDirectory, "NestedOut"));
            FlushLayout(window);

            VisualTreeAccessibilityAuditor.AssertAccessible(
                window,
                "MainWindow + OutputQuickPopover (Alternate Output Mode + Validation Error)",
                outputPopover.Child);

            vm.EnvironmentRibbon.IsOutputPopoverOpen = false;
            FlushLayout(window);

            // 3. Compact navigation rail (< 1100 DIPs exposes CompactLootRefreshButton icon-only button).
            vm.UpdateViewportWidth(1040);
            FlushLayout(window);

            var compactRefresh = window.FindControl<Button>("CompactLootRefreshButton")!;
            compactRefresh.IsVisible.ShouldBeTrue();
            VisualTreeAccessibilityAuditor.AssertAccessible(window, "MainWindow (Compact Navigation Rail)");

            // Restore normal width.
            vm.UpdateViewportWidth(1240);
            FlushLayout(window);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    #endregion

    #region CleanView Populated + Live Progress + Inspector + Empty States

    [AvaloniaFact]
    public async Task CleanView_PopulatedQueueInspectorLiveProgressAndEmptyStates_PassVisualTreeAudit()
    {
        var ct = TestContext.Current.CancellationToken;
        var harness = await CreatePopulatedMainWindowHarnessAsync(ct);
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            vm.NavigateToSection(NavigationSection.Clean);
            FlushLayout(window);

            var cleanView = window.FindControl<CleanView>("CleanPageView")!;
            var cleanVm = vm.CleanPage;

            // Populate realistic status notice, topological order preview, and live execution with atomic commit lock.
            var dawnguardRow = cleanVm.AllPlugins.Single(static r => r.FileName == "Dawnguard.esm");
            var dependentRow = cleanVm.AllPlugins.Single(static r => r.FileName == "DependentMod.esp");
            var bundledSkipRow = cleanVm.AllPlugins.Single(static r => r.FileName == "Update.esm");
            var overriddenRow = cleanVm.AllPlugins.Single(static r => r.FileName == "OverriddenMod.esp");

            dawnguardRow.IsQueued = true;
            dependentRow.IsQueued = true;
            cleanVm.StatusMessage = "Queued 2 Plugins (skipped 1 protected Plugin).";
            cleanVm.SelectedPlugin = bundledSkipRow;

            var runId = Guid.NewGuid();
            cleanVm.BeginRun(CleaningMode.LiveClean, [dawnguardRow.Plugin, dependentRow.Plugin]);
            cleanVm.ApplyProgressEvent(new PluginPhaseProgressEvent
            {
                RunId = runId,
                TargetGame = TargetGame.SkyrimSE,
                TimestampUtc = DateTimeOffset.UtcNow,
                CompletedPlugins = 0,
                TotalPlugins = 2,
                OverallProgress = 0.5,
                Phase = CleaningPhase.Committing,
                PassNumber = 2,
                Plugin = dawnguardRow.Plugin,
                PluginIndex = 0,
                IsNonCancellable = true
            });
            FlushLayout(window);

            // Confirm DataGrid rows are materialized so row checkboxes, badges, and row quick-action buttons are audited.
            var grid = cleanView.FindControl<DataGrid>("CleaningQueueDataGrid")!;
            grid.GetVisualDescendants().OfType<DataGridRow>().Count().ShouldBeGreaterThan(0);

            // Verify CleanView landmarks & headings.
            VisualTreeAccessibilityAuditor.AssertLandmark(cleanView.FindControl<TextBox>("QueueSearchBox"), AutomationLandmarkType.Search, "CleanView Search");
            VisualTreeAccessibilityAuditor.AssertLandmark(cleanView.InspectorContainer, AutomationLandmarkType.Complementary, "CleanView Plugin Inspector");
            VisualTreeAccessibilityAuditor.AssertLandmark(cleanView.FindControl<Border>("StatusMessageBanner"), AutomationLandmarkType.Region, "CleanView Status Notice");
            VisualTreeAccessibilityAuditor.AssertLandmark(cleanView.FindControl<Border>("TopologicalOrderPreviewStrip"), AutomationLandmarkType.Region, "CleanView Topological Order Preview");
            VisualTreeAccessibilityAuditor.AssertLandmark(cleanView.FindControl<Border>("LiveExecutionProgressBar"), AutomationLandmarkType.Region, "CleanView Live Execution Progress");

            var cleanTitle = cleanView.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(static tb => tb.Text == "Cleaning Queue");
            VisualTreeAccessibilityAuditor.AssertHeading(cleanTitle, 1, "CleanView Title");
            var inspectorPluginHeading = cleanView.FindControl<PluginInspectorView>("PluginInspectorContent")!
                .FindControl<TextBlock>("InspectorPluginNameText");
            VisualTreeAccessibilityAuditor.AssertHeading(inspectorPluginHeading, 2, "Plugin Inspector Selected Plugin Heading");

            // Audit populated CleanView with Bundled Skip List row selected + live progress bar + commit lock.
            VisualTreeAccessibilityAuditor.AssertAccessible(cleanView, "CleanView (Populated + Live Progress + Bundled Skip Inspector)");

            // Complete run to realize inline post-run CleaningStatusBadge + WarningsPill + Inspector Last Run Status.
            cleanVm.CompleteRun(new CleaningRunReport
            {
                RunId = runId,
                TargetGame = TargetGame.SkyrimSE,
                Mode = CleaningMode.LiveClean,
                DataDirectory = harness.DataDirectory,
                StartedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-3),
                CompletedAtUtc = DateTimeOffset.UtcNow,
                Results =
                [
                    new PluginCleaningResult
                    {
                        Plugin = dawnguardRow.Plugin,
                        Status = CleaningStatus.Cleaned,
                        ItmCount = 12,
                        UdrCount = 3,
                        DeletedNavmeshCount = 1,
                        PassesExecuted = 2,
                        Warnings = [new CleaningWarning(CleaningWarningCategory.DeletedNavmesh, "Deleted navmesh detected")]
                    },
                    new PluginCleaningResult
                    {
                        Plugin = dependentRow.Plugin,
                        Status = CleaningStatus.Failed,
                        ErrorMessage = "Missing master"
                    }
                ]
            });

            // Switch Inspector selection to Overridden row (exposes RestoreDefaultProtectionButton) and then Dawnguard (exposes RunOutcome + WarningsPill).
            cleanVm.SelectedPlugin = overriddenRow;
            FlushLayout(window);
            VisualTreeAccessibilityAuditor.AssertAccessible(cleanView, "CleanView (Overridden Inspector + Completed Run Badges)");

            cleanVm.SelectedPlugin = dawnguardRow;
            FlushLayout(window);
            VisualTreeAccessibilityAuditor.AssertAccessible(cleanView, "CleanView (Cleaned + Warnings Inspector)");

            // Empty filter matches state.
            cleanVm.SearchQuery = "ZZZ_NoMatches_Audit";
            FlushLayout(window);
            var noMatchesState = cleanView.FindControl<EmptyStateView>("NoFilterMatchesStateView")!;
            noMatchesState.IsVisible.ShouldBeTrue();
            var emptyTitle = noMatchesState.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(static tb => tb.Name == "PART_Title");
            VisualTreeAccessibilityAuditor.AssertHeading(emptyTitle, 2, "CleanView No Filter Matches EmptyStateView Title");
            VisualTreeAccessibilityAuditor.AssertAccessible(cleanView, "CleanView (NoFilterMatchesStateView)");

            // Empty inspector state.
            cleanVm.SearchQuery = string.Empty;
            cleanVm.SelectedPlugin = null;
            FlushLayout(window);
            VisualTreeAccessibilityAuditor.AssertAccessible(cleanView, "CleanView (Empty Inspector State)");

            // Standalone EmptyQueueStateView audit.
            var emptyCleanView = new CleanView { DataContext = new CleanViewModel() };
            var emptyHost = new Window { Width = 1100, Height = 700, Content = emptyCleanView };
            emptyHost.Show();
            try
            {
                FlushLayout(emptyHost);
                emptyCleanView.FindControl<EmptyStateView>("EmptyQueueStateView")!.IsVisible.ShouldBeTrue();
                VisualTreeAccessibilityAuditor.AssertAccessible(emptyCleanView, "CleanView (EmptyQueueStateView)");
            }
            finally
            {
                emptyHost.Close();
            }
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    #endregion

    #region ReportView Populated + All 3 Tabs + Export ▾ Popover + Empty States

    [AvaloniaFact]
    public async Task ReportView_PopulatedAllTabs_OpenExportAndLootPopovers_AndEmptyStates_PassVisualTreeAudit()
    {
        var ct = TestContext.Current.CancellationToken;
        var harness = await CreatePopulatedMainWindowHarnessAsync(ct);
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            vm.NavigateToSection(NavigationSection.Report);
            FlushLayout(window);

            var reportView = window.FindControl<ReportView>("ReportPageView")!;
            var reportVm = vm.ReportPage;

            // 1. Audit EmptyReportStateView first.
            reportView.FindControl<Border>("EmptyReportStateContainer")!.IsVisible.ShouldBeTrue();
            var emptyTitle = reportView.FindControl<EmptyStateView>("EmptyReportStateView")!
                .GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(static tb => tb.Name == "PART_Title");
            VisualTreeAccessibilityAuditor.AssertHeading(emptyTitle, 2, "ReportView EmptyStateView Title");
            VisualTreeAccessibilityAuditor.AssertAccessible(reportView, "ReportView (Empty State)");

            // 2. Populate rich CleaningRunReport with findings, warnings, LOOT comparison divergence, Skipped, Failed, and run warnings.
            var skyrim = PluginKey.Parse("Skyrim.esm");
            var complexMod = PluginKey.Parse("ComplexMod.esp");
            var itmRec = new RecordIdentity(skyrim, 0x00012345, "REFR", "WhiterunTree01");
            var udrRec = new RecordIdentity(skyrim, 0x00023456, "REFR", "BanditBarrel");
            var navRec = new RecordIdentity(complexMod, 0x00034567, "NAVM", "DungeonNavmesh");

            var richReport = new CleaningRunReport
            {
                RunId = Guid.NewGuid(),
                TargetGame = TargetGame.SkyrimSE,
                Mode = CleaningMode.LiveClean,
                DataDirectory = harness.DataDirectory,
                BackupDirectory = Path.Combine(_sandboxRoot, "Backups", "Run1"),
                StartedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-5),
                CompletedAtUtc = DateTimeOffset.UtcNow,
                FatalError = "Non-empty fatal error banner for visual-tree audit",
                Results =
                [
                    new PluginCleaningResult
                    {
                        Plugin = complexMod,
                        Status = CleaningStatus.Cleaned,
                        ItmCount = 5,
                        UdrCount = 2,
                        DeletedNavmeshCount = 1,
                        EmptyGroupsRemoved = 1,
                        PassesExecuted = 2,
                        Duration = TimeSpan.FromMilliseconds(420),
                        PreCleanCrc32 = 0xAABBCCDD,
                        PostCleanCrc32 = 0x11223344,
                        LootStatus = LootCleaningStatus.KnownDirty,
                        LootComparison = new LootCleaningComparison
                        {
                            PreCleanCrc32 = 0xAABBCCDD,
                            PostCleanCrc32 = 0x11223344,
                            PreCleanStatus = LootCleaningStatus.KnownDirty,
                            ExpectedItmCount = 3,
                            ExpectedUdrCount = 1,
                            ExpectedNavCount = 0,
                            PostCleanStatus = LootCleaningStatus.KnownClean,
                            PostCleanUtility = "SSEEdit v4.1.5",
                            CountsDivergedFromLoot = true
                        },
                        Findings =
                        [
                            new CleaningFinding(CleaningFindingCategory.Itm, 1, itmRec, CleaningFindingAction.Removed, "Identical to Skyrim.esm"),
                            new CleaningFinding(CleaningFindingCategory.Udr, 1, udrRec, CleaningFindingAction.UndeletedAndDisabled, "Z set to -30000"),
                            new CleaningFinding(CleaningFindingCategory.DeletedNavmesh, 1, navRec, CleaningFindingAction.Reported, "Manual review needed")
                        ],
                        Warnings =
                        [
                            new CleaningWarning(CleaningWarningCategory.DeletedNavmesh, "Deleted navmesh detected", navRec, PassNumber: 1)
                        ]
                    },
                    new PluginCleaningResult
                    {
                        Plugin = PluginKey.Parse("SkippedMod.esp"),
                        Status = CleaningStatus.Skipped,
                        SkipReason = "Excluded by Skip List"
                    },
                    new PluginCleaningResult
                    {
                        Plugin = PluginKey.Parse("FailedMod.esp"),
                        Status = CleaningStatus.Failed,
                        ErrorMessage = "Failed to load missing Master"
                    }
                ],
                RunWarnings =
                [
                    new CleaningWarning(CleaningWarningCategory.General, "Backup retention pruned 1 old run.")
                ]
            };

            await reportVm.SetCompletedRunAsync(richReport, cancellationToken: ct);
            reportVm.StatusMessage = "Exported Cleaning Report summary.";
            FlushLayout(window);

            // Verify ReportView landmarks & headings.
            VisualTreeAccessibilityAuditor.AssertHeading(reportView.FindControl<TextBlock>("ReportTitleText"), 1, "ReportView Title");
            VisualTreeAccessibilityAuditor.AssertLandmark(reportView.FindControl<Grid>("KpiStripContainer"), AutomationLandmarkType.Region, "ReportView KPI Strip");
            VisualTreeAccessibilityAuditor.AssertLandmark(reportView.FindControl<Border>("ExecutedPluginsMasterPane"), AutomationLandmarkType.Region, "ReportView Executed Plugins Pane");
            VisualTreeAccessibilityAuditor.AssertLandmark(reportView.DetailPaneContainer, AutomationLandmarkType.Complementary, "ReportView Selected Plugin Detail Pane");
            VisualTreeAccessibilityAuditor.AssertLandmark(reportView.FindControl<Border>("SubduedLootReferenceBlock"), AutomationLandmarkType.Region, "ReportView Advisory LOOT Reference");
            VisualTreeAccessibilityAuditor.AssertLandmark(reportView.FindControl<Border>("FatalErrorBanner"), AutomationLandmarkType.Region, "ReportView Fatal Error Banner");
            VisualTreeAccessibilityAuditor.AssertHeading(reportView.FindControl<TextBlock>("SelectedPluginNameText"), 2, "ReportView Selected Plugin Heading");

            // 3. Audit Summary tab + open Export ▾ MenuFlyout + open Copy LOOT YAML ▾ MenuFlyout!
            var exportButton = reportView.FindControl<Button>("ExportMenuButton")!;
            var exportFlyout = exportButton.Flyout.ShouldBeOfType<MenuFlyout>();
            var beforeExportAudit = VisualTreeAccessibilityAuditor.Audit(reportView);
            exportFlyout.ShowAt(exportButton);
            FlushLayout(window);

            var exportOpenAudit = VisualTreeAccessibilityAuditor.AssertAccessible(
                reportView,
                "ReportView (Summary Tab + Open Export MenuFlyout)",
                OverlayLayer.GetOverlayLayer(window));
            exportOpenAudit.InspectedVisualCount.ShouldBeGreaterThan(beforeExportAudit.InspectedVisualCount);

            exportFlyout.Hide();
            FlushLayout(window);

            var lootDropdownButton = reportView.FindControl<Button>("CopyPluginLootYamlDropdownButton")!;
            var lootFlyout = lootDropdownButton.Flyout.ShouldBeOfType<MenuFlyout>();
            lootFlyout.ShowAt(lootDropdownButton);
            FlushLayout(window);

            VisualTreeAccessibilityAuditor.AssertAccessible(
                reportView,
                "ReportView (Summary Tab + Open Copy LOOT YAML MenuFlyout)",
                OverlayLayer.GetOverlayLayer(window));

            lootFlyout.Hide();
            FlushLayout(window);

            // 4. Audit Records tab (with realized DataGrid rows + inline Copy FormID icon buttons + ClearRecordsSearchButton).
            window.Height = 900;
            reportVm.SelectedDetailTab = ReportDetailTab.Records;
            FlushLayout(window);
            reportVm.RecordsSearchText = "REFR";
            FlushLayout(window);

            reportVm.VisibleRecords.Count.ShouldBeGreaterThan(0);
            var recordsSearchBox = reportView.FindControl<TextBox>("RecordsSearchBox")!;
            VisualTreeAccessibilityAuditor.AssertLandmark(recordsSearchBox, AutomationLandmarkType.Search, "ReportView Records Search");
            reportView.FindControl<DataGrid>("RecordsDataGrid")!.GetVisualDescendants().OfType<DataGridRow>().Count().ShouldBeGreaterThan(0);

            VisualTreeAccessibilityAuditor.AssertAccessible(reportView, "ReportView (Records Tab Populated)");

            // Audit NoRecordFilterMatchesStateView.
            reportVm.RecordsSearchText = "ZZZ_NoRecordMatch";
            FlushLayout(window);
            reportView.FindControl<EmptyStateView>("NoRecordFilterMatchesStateView")!.IsVisible.ShouldBeTrue();
            VisualTreeAccessibilityAuditor.AssertAccessible(reportView, "ReportView (Records Tab No Matches)");

            // 5. Audit Warnings tab (both Plugin Warnings + Run Warnings + inline Copy FormID button).
            reportVm.SelectedDetailTab = ReportDetailTab.Warnings;
            FlushLayout(window);
            reportView.FindControl<StackPanel>("SelectedPluginWarningsSection")!.IsVisible.ShouldBeTrue();
            reportView.FindControl<StackPanel>("RunWarningsSection")!.IsVisible.ShouldBeTrue();
            VisualTreeAccessibilityAuditor.AssertAccessible(reportView, "ReportView (Warnings Tab Populated)");

            // Audit NoPluginRecordsStateView (SkippedMod has 0 records) and NoPluginFilterMatchesStateView.
            reportVm.SelectedPlugin = reportVm.AllPlugins[1];
            reportVm.SelectedDetailTab = ReportDetailTab.Records;
            FlushLayout(window);
            reportView.FindControl<EmptyStateView>("NoPluginRecordsStateView")!.IsVisible.ShouldBeTrue();
            VisualTreeAccessibilityAuditor.AssertAccessible(reportView, "ReportView (NoPluginRecordsStateView)");
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    #endregion

    #region BackupsView Populated + Empty State + BackupRestoreDialogView

    [AvaloniaFact]
    public async Task BackupsView_PopulatedAllDiskStatesWarningsEmptyStateAndRestoreDialog_PassVisualTreeAudit()
    {
        var ct = TestContext.Current.CancellationToken;
        var harness = await CreatePopulatedMainWindowHarnessAsync(ct);
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            vm.NavigateToSection(NavigationSection.Backups);
            FlushLayout(window);

            var backupsView = window.FindControl<BackupsView>("BackupsPageView")!;
            var backupsVm = vm.BackupsPage;

            // Populate status info and error banners across checks.
            backupsVm.StatusMessage = "Restored 1 Plugin cleanly.";
            FlushLayout(window);

            // Verify BackupsView landmarks & headings.
            VisualTreeAccessibilityAuditor.AssertHeading(backupsView.FindControl<TextBlock>("BackupsTitleText"), 1, "BackupsView Title");
            VisualTreeAccessibilityAuditor.AssertLandmark(backupsView.FindControl<Grid>("BackupSummaryStrip"), AutomationLandmarkType.Region, "BackupsView Summary Strip");
            VisualTreeAccessibilityAuditor.AssertLandmark(backupsView.FindControl<ItemsControl>("BackupRunsItemsControl"), AutomationLandmarkType.Region, "BackupsView Runs List");
            VisualTreeAccessibilityAuditor.AssertLandmark(backupsView.FindControl<Border>("BackupRootInsideDataBanner"), AutomationLandmarkType.Region, "BackupsView Root Inside Data Warning");
            VisualTreeAccessibilityAuditor.AssertLandmark(backupsView.FindControl<Border>("CorruptManifestWarningsBanner"), AutomationLandmarkType.Region, "BackupsView Corrupt Manifest Warnings");

            // Confirm all 4 BackupDiskStateBadges are materialized in the visual tree.
            backupsView.GetVisualDescendants().OfType<BackupDiskStateBadge>().Count().ShouldBe(4);

            VisualTreeAccessibilityAuditor.AssertAccessible(backupsView, "BackupsView (Populated All 4 Disk States + Warnings)");

            // Audit BackupRestoreDialogView with all sections visible (integrity failures, target access errors, batched warnings, master-dependent advisory).
            var entry = new BackupPluginEntry
            {
                PluginFileName = "MasterA.esm",
                PreCleanCrc32 = 0x11111111,
                PostCleanCrc32 = 0x22222222,
                PreCleanFileSize = 4096,
                PostCleanFileSize = 3900
            };
            var manifest = new BackupManifest
            {
                SchemaVersion = BackupManifest.CurrentSchemaVersion,
                RunId = Guid.NewGuid(),
                CreatedAtUtc = DateTimeOffset.UtcNow,
                TargetGame = TargetGame.SkyrimSE,
                DataPath = @"C:\OldInstall\Data",
                Plugins = [entry]
            };
            var dialogPlan = new BackupRestorePlan(
                @"C:\Backups\SkyrimSE\Run1",
                manifest,
                harness.DataDirectory,
                IsDataPathMismatch: true,
                Items:
                [
                    new BackupRestorePlanItem(
                        entry,
                        @"C:\Backups\SkyrimSE\Run1\MasterA.esm",
                        Path.Combine(harness.DataDirectory, "MasterA.esm"),
                        BackupIntegrityValid: false,
                        ActualBackupCrc32: 0xDEAD0000,
                        DiskState: BackupDiskState.Crc32Drift,
                        CurrentDiskCrc32: 0x99999999,
                        Warnings:
                        [
                            new BackupRestoreWarning(BackupRestoreWarningKind.BackupIntegrityFailed, entry.Plugin, "Pre-clean CRC-32 mismatch."),
                            new BackupRestoreWarning(BackupRestoreWarningKind.TargetFileMissing, entry.Plugin, "Target file is missing."),
                            new BackupRestoreWarning(BackupRestoreWarningKind.Crc32Drift, entry.Plugin, "External modification detected.")
                        ])
                ],
                Warnings:
                [
                    new BackupRestoreWarning(BackupRestoreWarningKind.DataPathMismatch, null, "Active Data path differs from Backup manifest.")
                ],
                MasterDependentAdvisories:
                [
                    new BackupMasterDependentAdvisory(entry.Plugin, [PluginKey.Parse("DependentMod.esp")], "DependentMod.esp was also cleaned in this run.")
                ]);

            var dialogView = new BackupRestoreDialogView
            {
                DataContext = new BackupRestoreDialogViewModel(new BackupRestoreDialogRequest(dialogPlan, IsSinglePluginRestore: true))
            };
            var dialogHost = new Window { Width = 640, Height = 560, Content = dialogView };
            dialogHost.Show();
            try
            {
                FlushLayout(dialogHost);
                VisualTreeAccessibilityAuditor.AssertLandmark(dialogView.FindControl<Border>("IntegrityFailuresBlock"), AutomationLandmarkType.Region, "BackupRestoreDialog Integrity Failures");
                VisualTreeAccessibilityAuditor.AssertLandmark(dialogView.FindControl<Border>("BatchedWarningsBlock"), AutomationLandmarkType.Region, "BackupRestoreDialog Batched Warnings");
                VisualTreeAccessibilityAuditor.AssertLandmark(dialogView.FindControl<Border>("MasterDependentAdvisoryBlock"), AutomationLandmarkType.Region, "BackupRestoreDialog Master Advisory");
                VisualTreeAccessibilityAuditor.AssertAccessible(dialogView, "BackupRestoreDialogView (All Warning Blocks + Checkbox)");
            }
            finally
            {
                dialogHost.Close();
            }

            // Audit BackupsView empty state.
            var emptyBackupsView = new BackupsView { DataContext = new BackupsViewModel() };
            var emptyHost = new Window { Width = 1100, Height = 700, Content = emptyBackupsView };
            emptyHost.Show();
            try
            {
                FlushLayout(emptyHost);
                emptyBackupsView.FindControl<Border>("EmptyBackupsStateContainer")!.IsVisible.ShouldBeTrue();
                VisualTreeAccessibilityAuditor.AssertAccessible(emptyBackupsView, "BackupsView (Empty State)");
            }
            finally
            {
                emptyHost.Close();
            }
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    #endregion

    #region SkipListView Populated (All 4 Tiers + Corrupt Banner + Validation) + Empty States

    [AvaloniaFact]
    public async Task SkipListView_PopulatedAllFourPrecedenceTiersCorruptBannerAndEmptyStates_PassVisualTreeAudit()
    {
        var ct = TestContext.Current.CancellationToken;
        var harness = await CreatePopulatedMainWindowHarnessAsync(ct);
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            vm.NavigateToSection(NavigationSection.SkipList);
            FlushLayout(window);

            var skipListView = window.FindControl<SkipListView>("SkipListPageView")!;
            var skipListVm = vm.SkipListPage;

            // Trigger inline validation error (attempting to allow-override a Hard-Blocked Master).
            skipListVm.SetNewRuleKindCommand.Execute(SkipListRuleInputKind.UserAllowOverride);
            skipListVm.NewRulePattern = "Skyrim.esm";
            await skipListVm.AddRuleCommand.ExecuteAsync(null);
            FlushLayout(window);

            skipListView.FindControl<Border>("ValidationErrorBanner")!.IsVisible.ShouldBeTrue();
            skipListView.FindControl<DataGrid>("SkipListRulesDataGrid")!.GetVisualDescendants().OfType<DataGridRow>().Count().ShouldBeGreaterThan(0);

            // Verify SkipListView landmarks & headings.
            var skipTitle = skipListView.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(static tb => tb.Text == "Skip List");
            VisualTreeAccessibilityAuditor.AssertHeading(skipTitle, 1, "SkipListView Title");
            VisualTreeAccessibilityAuditor.AssertLandmark(skipListView.FindControl<TextBox>("SkipListSearchBox"), AutomationLandmarkType.Search, "SkipListView Search");
            VisualTreeAccessibilityAuditor.AssertLandmark(skipListView.FindControl<Border>("RuleComposerCard"), AutomationLandmarkType.Region, "SkipListView Rule Composer");

            VisualTreeAccessibilityAuditor.AssertAccessible(skipListView, "SkipListView (All 4 Precedence Tiers + Validation Error)");

            // Audit NoFilterMatchesStateView.
            skipListVm.SearchQuery = "ZZZ_NoSkipRuleMatch";
            FlushLayout(window);
            skipListView.FindControl<EmptyStateView>("NoFilterMatchesStateView")!.IsVisible.ShouldBeTrue();
            VisualTreeAccessibilityAuditor.AssertAccessible(skipListView, "SkipListView (NoFilterMatchesStateView)");

            // Audit Corrupt skiplist.json banner state + Empty state in dedicated host.
            var corruptDir = Path.Combine(_sandboxRoot, "corrupt-skiplist");
            Directory.CreateDirectory(corruptDir);
            var corruptPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
            {
                AppBaseDirectory = Path.Combine(corruptDir, "app"),
                CliConfigDir = Path.Combine(corruptDir, "cfg"),
                LocalAppDataDirectory = Path.Combine(corruptDir, "local"),
                TempDirectory = Path.Combine(corruptDir, "temp")
            });
            Directory.CreateDirectory(Path.GetDirectoryName(corruptPaths.SkipListFilePath)!);
            await File.WriteAllTextAsync(corruptPaths.SkipListFilePath, "{ broken json", ct);

            using var corruptSkipListService = new SkipListService(corruptPaths, ViewModelTestHarness.CreateGameRegistry(out _, out _));
            var corruptVm = new SkipListViewModel(skipListService: corruptSkipListService);
            corruptVm.UpdateContext(TargetGame.SkyrimSE, "Skyrim SE/AE", harness.DataDirectory);
            await corruptVm.LoadAsync(TargetGame.SkyrimSE, ct);

            var corruptView = new SkipListView { DataContext = corruptVm };
            var corruptHost = new Window { Width = 1200, Height = 760, Content = corruptView };
            corruptHost.Show();
            try
            {
                FlushLayout(corruptHost);
                var corruptBanner = corruptView.FindControl<Border>("CorruptSkipListBanner")!;
                corruptBanner.IsVisible.ShouldBeTrue();
                VisualTreeAccessibilityAuditor.AssertLandmark(corruptBanner, AutomationLandmarkType.Region, "SkipListView Corrupt Configuration Banner");
                VisualTreeAccessibilityAuditor.AssertAccessible(corruptView, "SkipListView (Corrupt Configuration Banner)");
            }
            finally
            {
                corruptHost.Close();
            }

            // Audit EmptySkipListStateView.
            var emptySkipView = new SkipListView { DataContext = new SkipListViewModel() };
            var emptySkipHost = new Window { Width = 1100, Height = 700, Content = emptySkipView };
            emptySkipHost.Show();
            try
            {
                FlushLayout(emptySkipHost);
                emptySkipView.FindControl<EmptyStateView>("EmptySkipListStateView")!.IsVisible.ShouldBeTrue();
                VisualTreeAccessibilityAuditor.AssertAccessible(emptySkipView, "SkipListView (EmptySkipListStateView)");
            }
            finally
            {
                emptySkipHost.Close();
            }
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    #endregion

    #region SettingsView Populated (All 6 Sections + Warnings + Dialogs)

    [AvaloniaFact]
    public async Task SettingsView_AllSixSectionsWarningsBannersAndDialogs_PassVisualTreeAudit()
    {
        var ct = TestContext.Current.CancellationToken;
        var harness = await CreatePopulatedMainWindowHarnessAsync(ct);
        var window = harness.Window;
        var vm = harness.ViewModel;

        window.Show();
        try
        {
            await vm.InitializeAsync(ct);
            vm.NavigateToSection(NavigationSection.Settings);
            FlushLayout(window);

            var settingsView = window.FindControl<SettingsView>("SettingsPageView")!;
            var settingsVm = vm.SettingsPage;

            // Surface every conditional warning/note/banner in SettingsView.
            settingsVm.BackupEnabled = false;
            settingsVm.BackupRootOverride = Path.Combine(harness.DataDirectory, "Backups");
            settingsVm.AlternateOutputEnabled = true;
            settingsVm.AlternateOutputDir = Path.Combine(harness.DataDirectory, "AltOut");
            settingsVm.UpdatePlatformBackdropCapabilities(isHighContrastActive: false, isMicaAvailable: false);
            settingsVm.ApplyAvailableUpdate(new AppUpdateNotification(
                "2.1.0",
                new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v2.1.0"),
                "Accessibility polish release"));
            settingsVm.SetRunActive(true);
            FlushLayout(window);

            // Verify SettingsView landmarks & headings across all 6 canonical sections.
            var settingsTitle = settingsView.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(static tb => tb.Text == "Settings");
            VisualTreeAccessibilityAuditor.AssertHeading(settingsTitle, 1, "SettingsView Title");

            (string SectionName, string HeadingName)[] expectedSections =
            [
                ("AppearanceSection", "AppearanceSectionHeading"),
                ("PathsAndOutputSection", "PathsAndOutputSectionHeading"),
                ("BackupsSection", "BackupsSectionHeading"),
                ("ExecutionAndLootSection", "ExecutionAndLootSectionHeading"),
                ("DiagnosticsAndLoggingSection", "DiagnosticsAndLoggingSectionHeading"),
                ("AboutAndLicensesSection", "AboutAndLicensesSectionHeading")
            ];

            foreach (var (sectionName, headingName) in expectedSections)
            {
                VisualTreeAccessibilityAuditor.AssertLandmark(
                    settingsView.FindControl<Border>(sectionName),
                    AutomationLandmarkType.Region,
                    $"SettingsView {sectionName}");
                VisualTreeAccessibilityAuditor.AssertHeading(
                    settingsView.FindControl<TextBlock>(headingName),
                    2,
                    $"SettingsView {headingName}");
            }

            VisualTreeAccessibilityAuditor.AssertAccessible(settingsView, "SettingsView (All 6 Sections + Warnings + Active-Run Lock)");

            // Audit SettingsLicenseViewerDialogView & DiagnosticBundleExportDialogView.
            var licenseDialogView = new SettingsLicenseViewerDialogView
            {
                DataContext = new SettingsLicenseViewerDialogViewModel(
                    documentTitle: "Third-Party Notices",
                    expectedFilePath: @"C:\Tools\AutoQACNative\THIRD-PARTY-NOTICES.txt",
                    content: "Fallback notice text",
                    fileExistsOnDisk: false,
                    fallbackUrl: settingsVm.CorrespondingSourceUrl,
                    openFallbackUrl: _ => { },
                    copyTextAsync: (_, _) => Task.FromResult(true))
            };

            var bundlePreview = new DiagnosticBundlePreview(
                TargetGame: TargetGame.SkyrimSE,
                SuggestedArchiveFileName: "AutoQACNative_Diagnostics_Audit.zip",
                RedactPaths: true,
                Entries:
                [
                    new DiagnosticBundleEntryPreview("diagnostics.json", DiagnosticBundleEntryKind.Metadata, "Diagnostic metadata", 512, true)
                ],
                PrivacyNotes: ["Plugin filenames remain unredacted for diagnosis."],
                ExcludedCategories: ["Plugin binaries", "Backups"],
                ExcludesPluginBinariesAndBackups: true,
                LatestReportIncluded: true,
                LatestReportTruncated: false);

            var bundleDialogView = new DiagnosticBundleExportDialogView
            {
                DataContext = new DiagnosticBundleExportDialogViewModel(
                    bundlePreview,
                    isFileSinkDegraded: true,
                    fileSinkDegradedReason: "Disk full")
            };

            var dialogsWindow = new Window
            {
                Width = 760,
                Height = 860,
                Content = new StackPanel
                {
                    Spacing = 12,
                    Children = { licenseDialogView, bundleDialogView }
                }
            };
            dialogsWindow.Show();
            try
            {
                FlushLayout(dialogsWindow);
                VisualTreeAccessibilityAuditor.AssertAccessible(licenseDialogView, "SettingsLicenseViewerDialogView");
                VisualTreeAccessibilityAuditor.AssertAccessible(bundleDialogView, "DiagnosticBundleExportDialogView");
            }
            finally
            {
                dialogsWindow.Close();
            }
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    #endregion

    #region Populated MainWindow Harness

    private sealed record PopulatedMainWindowHarness(
        MainWindow Window,
        MainWindowViewModel ViewModel,
        string DataDirectory,
        LogRingBuffer RingBuffer,
        LogSinkHealthMonitor LogHealthMonitor);

    private async Task<PopulatedMainWindowHarness> CreatePopulatedMainWindowHarnessAsync(CancellationToken cancellationToken)
    {
        var dataDir = Path.Combine(_sandboxRoot, "SkyrimSE", "Data");
        Directory.CreateDirectory(dataDir);

        var skyrim = PluginKey.Parse("Skyrim.esm");
        var update = PluginKey.Parse("Update.esm");
        var customSkip = PluginKey.Parse("CustomSkip.esp");
        var overridden = PluginKey.Parse("OverriddenMod.esp");
        var dawnguard = PluginKey.Parse("Dawnguard.esm");
        var dependent = PluginKey.Parse("DependentMod.esp");
        var missingMaster = PluginKey.Parse("MissingMaster.esm");

        // Create real dummy files on disk so CRC/path inspection works cleanly.
        foreach (var plugin in new[] { skyrim, update, customSkip, overridden, dawnguard, dependent })
        {
            await File.WriteAllTextAsync(Path.Combine(dataDir, plugin.FileName), plugin.FileName, cancellationToken);
        }

        var registry = ViewModelTestHarness.CreateGameRegistry(out _, out _);
        var discovery = Substitute.For<IGameDiscoveryService>();
        discovery.ResolveEnvironment(TargetGame.SkyrimSE, Arg.Any<TargetGameSettings?>())
            .Returns(_ => ViewModelTestHarness.CreateEnvironment(TargetGame.SkyrimSE, RuntimeEnvironmentKind.Mo2Usvfs, dataDirectory: dataDir));
        discovery.ResolveEnvironment(TargetGame.Fallout4, Arg.Any<TargetGameSettings?>())
            .Returns(_ => ViewModelTestHarness.CreateEnvironment(TargetGame.Fallout4, RuntimeEnvironmentKind.VortexDeployed, dataDirectory: dataDir));

        var settings = new InMemorySettingsService();

        var bundledUpdateRule = new BundledSkipRule("bundled:update", TargetGame.SkyrimSE, update, "Bundled official master");
        var bundledOverriddenRule = new BundledSkipRule("bundled:overridden", TargetGame.SkyrimSE, overridden, "Bundled default rule");
        var userCustomRule = new UserSkipRule(customSkip.FileName, SkipRuleMatchKind.Exact, "User-configured exclusion");
        var userAllowOverride = new UserAllowOverride(overridden, "User confirmed override");

        var userDoc = new UserSkipListDocument
        {
            SchemaVersion = UserSkipListDocument.CurrentSchemaVersion,
            Global = GlobalSkipListSection.Empty,
            Games = new Dictionary<TargetGame, GameSkipListSection>
            {
                [TargetGame.SkyrimSE] = new GameSkipListSection(
                    Skip: [userCustomRule],
                    Allow: [userAllowOverride])
            }
        };

        var skipListMock = Substitute.For<ISkipListService>();
        skipListMock.CurrentDocument.Returns(userDoc);
        skipListMock.GetHardBlockedMasters(TargetGame.SkyrimSE).Returns([skyrim]);
        skipListMock.GetBundledRules(TargetGame.SkyrimSE).Returns([bundledUpdateRule, bundledOverriddenRule]);
        skipListMock.LoadAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new SkipListLoadResult(true, userDoc)));
        skipListMock.Evaluate(TargetGame.SkyrimSE, Arg.Any<PluginKey>())
            .Returns(call =>
            {
                var p = call.ArgAt<PluginKey>(1);
                if (p == skyrim)
                {
                    return new SkipListEvaluation { TargetGame = TargetGame.SkyrimSE, Plugin = p, Decision = SkipListDecision.HardBlockedMaster, Reason = SkipListEvaluation.HardBlockedMasterReason };
                }

                if (p == overridden)
                {
                    return new SkipListEvaluation { TargetGame = TargetGame.SkyrimSE, Plugin = p, Decision = SkipListDecision.AllowedByUserOverride, Reason = userAllowOverride.Reason, MatchedBundledRule = bundledOverriddenRule, MatchedAllowOverride = userAllowOverride };
                }

                if (p == customSkip)
                {
                    return new SkipListEvaluation { TargetGame = TargetGame.SkyrimSE, Plugin = p, Decision = SkipListDecision.SkippedByUserRule, Reason = userCustomRule.Reason, MatchedUserSkipRule = userCustomRule };
                }

                if (p == update)
                {
                    return new SkipListEvaluation { TargetGame = TargetGame.SkyrimSE, Plugin = p, Decision = SkipListDecision.SkippedByBundledRule, Reason = bundledUpdateRule.Reason, MatchedBundledRule = bundledUpdateRule };
                }

                return new SkipListEvaluation { TargetGame = TargetGame.SkyrimSE, Plugin = p, Decision = SkipListDecision.Cleanable };
            });

        // LOOT metadata snapshot with corrupt userlist warning (surfaces QuietFooter subdued badge) + dirty/clean/nav-only data.
        var lootSnapshot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(
            _sandboxRoot,
            TargetGame.SkyrimSE,
            customUserlistYaml: "plugins: [invalid");
        var lootService = Substitute.For<ILootMetadataService>();
        lootService.LoadAsync(Arg.Any<TargetGame>(), Arg.Any<LootLoadOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(lootSnapshot));
        lootService.EvaluatePluginsAsync(Arg.Any<LootMetadataSnapshot>(), Arg.Any<IReadOnlyList<(PluginKey, string)>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PluginLootEvaluation>>(
            [
                new PluginLootEvaluation { Plugin = skyrim, Status = LootCleaningStatus.Unknown, UnknownReason = LootUnknownReason.NotInLoot },
                new PluginLootEvaluation
                {
                    Plugin = update,
                    Status = LootCleaningStatus.KnownDirty,
                    ComputedCrc32 = 0xCAFEBABE,
                    MatchedDirtyEntry = new LootDirtyEntry(0xCAFEBABE, 92, 3, 0, "SSEEdit v4.1.5", "Official master")
                },
                new PluginLootEvaluation { Plugin = customSkip, Status = LootCleaningStatus.KnownClean, ComputedCrc32 = 0x10203040 },
                new PluginLootEvaluation { Plugin = overridden, Status = LootCleaningStatus.KnownClean, ComputedCrc32 = 0x10203041 },
                new PluginLootEvaluation
                {
                    Plugin = dawnguard,
                    Status = LootCleaningStatus.KnownDirty,
                    ComputedCrc32 = 0xDEADBEEF,
                    MatchedDirtyEntry = new LootDirtyEntry(0xDEADBEEF, 14, 2, 1, "SSEEdit v4.1.5", "Contains deleted navmesh")
                },
                new PluginLootEvaluation
                {
                    Plugin = dependent,
                    Status = LootCleaningStatus.KnownDirty,
                    ComputedCrc32 = 0x11223344,
                    MatchedDirtyEntry = new LootDirtyEntry(0x11223344, 0, 0, 2, "SSEEdit v4.1.5", "Nav-only entry")
                }
            ]));

        // Load Order with declared Masters (including one missing master to exercise MasterIssuesBanner).
        var loadOrderResolver = CreatePopulatedLoadOrderResolver(
            TargetGame.SkyrimSE,
            dataDir,
            [skyrim, update, customSkip, overridden, dawnguard, dependent],
            new Dictionary<PluginKey, IReadOnlyList<PluginKey>>
            {
                [update] = [skyrim],
                [dawnguard] = [skyrim, update],
                [dependent] = [skyrim, dawnguard, missingMaster]
            });
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);

        // Populated BackupService covering all 4 BackupDiskState values + warnings + Backup root inside Data warning.
        var backupDir = Path.Combine(dataDir, "Backups", "2026-12-03_12-00-00_aabbccdd");
        var backupEntries = new[]
        {
            new BackupPluginEntry { PluginFileName = "Pre.esp", PreCleanCrc32 = 0x10000001, PostCleanCrc32 = 0x10000002, PreCleanFileSize = 4096, PostCleanFileSize = 3900, ItmRemoved = 2, UdrRepaired = 1, RestoredAtUtc = DateTimeOffset.UtcNow },
            new BackupPluginEntry { PluginFileName = "Post.esp", PreCleanCrc32 = 0x20000001, PostCleanCrc32 = 0x20000002, PreCleanFileSize = 4096, PostCleanFileSize = 3900, ItmRemoved = 1 },
            new BackupPluginEntry { PluginFileName = "Drift.esp", PreCleanCrc32 = 0x30000001, PostCleanCrc32 = 0x30000002, PreCleanFileSize = 4096, PostCleanFileSize = 3900, CleanedMasterDependencies = ["Dawnguard.esm"] },
            new BackupPluginEntry { PluginFileName = "Missing.esp", PreCleanCrc32 = 0x40000001, PostCleanCrc32 = 0x40000002, PreCleanFileSize = 4096, PostCleanFileSize = 3900 }
        };
        var backupRunInfo = new BackupRunInfo(
            backupDir,
            "2026-12-03_12-00-00_aabbccdd",
            new BackupManifest
            {
                SchemaVersion = BackupManifest.CurrentSchemaVersion,
                RunId = Guid.NewGuid(),
                CreatedAtUtc = DateTimeOffset.UtcNow,
                TargetGame = TargetGame.SkyrimSE,
                DataPath = @"C:\OldSkyrim\Data",
                Plugins = backupEntries
            },
            TotalSizeBytes: 16384,
            Plugins:
            [
                new BackupPluginStatus(backupEntries[0], Path.Combine(backupDir, "Pre.esp"), true, BackupDiskState.MatchesPreClean, 0x10000001),
                new BackupPluginStatus(backupEntries[1], Path.Combine(backupDir, "Post.esp"), true, BackupDiskState.MatchesPostClean, 0x20000002),
                new BackupPluginStatus(backupEntries[2], Path.Combine(backupDir, "Drift.esp"), false, BackupDiskState.Crc32Drift, 0x99999999),
                new BackupPluginStatus(backupEntries[3], Path.Combine(backupDir, "Missing.esp"), true, BackupDiskState.FileMissing, null)
            ]);
        var backupService = Substitute.For<IBackupService>();
        backupService.ListRunsAsync(Arg.Any<TargetGame>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BackupRunListResult(
                TargetGame.SkyrimSE,
                Path.Combine(dataDir, "Backups"),
                [backupRunInfo],
                16384,
                [new BackupRunWarning(Path.Combine(dataDir, "Backups", "broken_run"), "broken_run", "manifest.json is missing")])));
        backupService.IsBackupRootInsideDataDirectory(Arg.Any<string>(), Arg.Any<string?>()).Returns(true);

        var altOutput = Substitute.For<IAlternateOutputService>();
        altOutput.ValidateOutputDirectory(Arg.Any<string>(), Arg.Any<string?>())
            .Returns(call =>
            {
                var candidate = call.ArgAt<string?>(1);
                if (candidate is not null && candidate.StartsWith(dataDir, StringComparison.OrdinalIgnoreCase))
                {
                    return new AlternateOutputValidationResult(false, candidate, "Alternate Output Directory must be outside Data/.");
                }

                return new AlternateOutputValidationResult(true, candidate);
            });

        var ringBuffer = new LogRingBuffer(capacity: 200);
        var healthMonitor = new LogSinkHealthMonitor();
        var themeService = Substitute.For<IThemeService>();
        var closeGuard = new ActiveRunCloseGuard();
        var uia = new UiaAnnouncementService(TimeSpan.Zero);
        var reducedMotion = Substitute.For<IReducedMotionService>();

        var vm = new MainWindowViewModel(
            registry,
            settings,
            LaunchOptions.Empty,
            discovery,
            skipListMock,
            lootService,
            altOutput,
            Substitute.For<IDiskSpaceProbe>(),
            Substitute.For<IPlatformShellService>(),
            themeService,
            closeGuard,
            uia,
            reducedMotion,
            ringBuffer,
            healthMonitor,
            _appPaths,
            cleanPage: null,
            cleaningEngine: Substitute.For<ICleaningEngine>(),
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter,
            reportHistoryService: null,
            backupService: backupService,
            diagnosticBundleService: null,
            appUpdateChecker: null);

        var window = new MainWindow(
            vm,
            themeService: null,
            windowBoundsManager: new WindowBoundsManager(),
            activeRunCloseGuard: closeGuard,
            shortcutRouter: new KeyboardShortcutRouter(),
            landmarkCycler: new WorkbenchLandmarkCycler(),
            uiaAnnouncementService: uia,
            settingsService: settings);

        return new PopulatedMainWindowHarness(window, vm, dataDir, ringBuffer, healthMonitor);
    }

    private static ILoadOrderResolver CreatePopulatedLoadOrderResolver(
        TargetGame game,
        string dataDirectory,
        IReadOnlyList<PluginKey> plugins,
        IReadOnlyDictionary<PluginKey, IReadOnlyList<PluginKey>> declaredMastersByPlugin)
    {
        var entries = new List<ResolvedLoadOrderEntry>(plugins.Count);
        for (var i = 0; i < plugins.Count; i++)
        {
            var plugin = plugins[i];
            var filePath = Path.Combine(dataDirectory, plugin.FileName);
            var masters = declaredMastersByPlugin.TryGetValue(plugin, out var list) ? list : Array.Empty<PluginKey>();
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
                var missing = new List<PluginKey>();
                foreach (var masterKey in resolved.Header.DeclaredMasters)
                {
                    if (loadOrder.TryGetPlugin(masterKey, out var masterEntry))
                    {
                        orderedMasters.Add(masterEntry);
                    }
                    else
                    {
                        missing.Add(masterKey);
                    }
                }

                if (missing.Count > 0)
                {
                    var missingDiagnostics = missing
                        .Select(m => new MissingMasterDiagnostic(target, m, IsDirect: true))
                        .ToArray();
                    return TransitiveMasterClosure.DependencyFailure(
                        target,
                        missingDiagnostics,
                        [],
                        [],
                        $"Missing required Master: {string.Join(", ", missing.Select(static m => m.FileName))}");
                }

                var closureEntries = new List<ResolvedLoadOrderEntry>(orderedMasters) { resolved };
                return TransitiveMasterClosure.Success(target, orderedMasters, closureEntries);
            });
        return resolver;
    }

    private static void FlushLayout(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    #endregion
}
