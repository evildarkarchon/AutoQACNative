using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Composition;
using AutoQACNative.App.Controls;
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
using AutoQACNative.Core.SkipList;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Logging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Theming;

[Collection("HeadlessMainWindow")]
public sealed class ThemeResourceResolutionSmokeTests : IDisposable
{
    private static readonly ThemeVariant[] AllThemeVariants =
    [
        ThemeVariant.Light,
        ThemeVariant.Dark,
        FluentAvaloniaTheme.HighContrastTheme
    ];

    private readonly string _sandboxRoot;
    private readonly IAppPaths _appPaths;

    public ThemeResourceResolutionSmokeTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"ThemeSmoke_{Guid.NewGuid():N}");
        var appDir = Path.Combine(_sandboxRoot, "app");
        var cfgDir = Path.Combine(_sandboxRoot, "config");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(cfgDir);

        _appPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = cfgDir,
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
    public void AllDynamicAndStaticResourcesReferencedInApp_ResolveAcrossLightDarkAndHighContrast_WithZeroMissingKeys()
    {
        var app = Application.Current.ShouldBeOfType<App>();
        var originalVariant = app.RequestedThemeVariant;

        var appProjectDir = XamlDynamicResourceAuditor.LocateAppProjectDirectory();
        var discoveredRefs = XamlDynamicResourceAuditor.DiscoverAllResourceReferences(appProjectDir);
        discoveredRefs.Count.ShouldBeGreaterThan(30, "Expected to discover DynamicResource/StaticResource keys across App XAML and C# files.");

        using var provider = ServiceCompositionRoot.BuildServiceProvider(_appPaths);
        using var logCapture = new AvaloniaLogCaptureSink(LogEventLevel.Warning);

        var window = CreateMainWindowFromDi(provider);
        window.Show();
        try
        {
            var missing = new List<string>();

            foreach (var variant in AllThemeVariants)
            {
                app.RequestedThemeVariant = variant;
                FlushLayout(window);

                window.ActualThemeVariant.ShouldBe(variant);

                var applicableGroups = discoveredRefs
                    .Where(r => r.ScopedThemeVariant is null || r.ScopedThemeVariant == variant)
                    .GroupBy(static r => r.ResourceKey, StringComparer.Ordinal)
                    .OrderBy(static g => g.Key, StringComparer.Ordinal);

                foreach (var group in applicableGroups)
                {
                    var found = window.TryFindResource(group.Key, variant, out var value);
                    if (!found || value is null || ReferenceEquals(value, AvaloniaProperty.UnsetValue))
                    {
                        var files = string.Join(", ", group.Select(static r => r.RelativeFilePath).Distinct(StringComparer.Ordinal));
                        missing.Add($"[{variant}] Missing/Unset resource '{group.Key}' referenced by: {files}");
                    }
                }

                // Non-tautological sanity check: a nonexistent sentinel key must report missing.
                window.TryFindResource("AutoQACNative_NonExistent_Sentinel_ResourceKey", variant, out _)
                    .ShouldBeFalse();
            }

            missing.ShouldBeEmpty(string.Join(Environment.NewLine, missing));
            AssertNoAvaloniaErrorsOrResourceWarnings(logCapture, "DynamicResource audit");
        }
        finally
        {
            app.RequestedThemeVariant = originalVariant;
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public void AvaloniaLogCaptureSink_TrapsAvaloniaBindingAndResourceErrors()
    {
        using var logCapture = new AvaloniaLogCaptureSink(LogEventLevel.Warning);

        Logger.TryGet(LogEventLevel.Error, LogArea.Binding)?.Log(
            this,
            "Simulated binding failure for {Key}",
            "MissingResourceKey");

        logCapture.Errors.ShouldContain(static e =>
            e.Area == LogArea.Binding && e.Message.Contains("MissingResourceKey", StringComparison.Ordinal));
    }

    [AvaloniaTheory]
    [InlineData("Light")]
    [InlineData("Dark")]
    [InlineData("HighContrast")]
    public async Task MainWindow_AllFiveViewsLiveLogDrawerAndKeyPopovers_RenderAndApplyTemplatesUnderTheme_WithZeroErrors(
        string themeName)
    {
        var ct = TestContext.Current.CancellationToken;
        var variant = ResolveThemeVariant(themeName);
        var app = Application.Current.ShouldBeOfType<App>();
        var originalVariant = app.RequestedThemeVariant;

        var harness = await CreatePopulatedShellHarnessAsync(ct);
        using var themeService = harness.ThemeService;
        using var skipListService = harness.SkipListService;
        using var uia = harness.Uia;
        using var vm = harness.ViewModel;
        using var logCapture = new AvaloniaLogCaptureSink(LogEventLevel.Warning);

        var window = harness.Window;
        ApplyThemeVariant(themeService, harness.ThemeProbe, variant);

        window.Show();
        try
        {
            FlushLayout(window);
            app.RequestedThemeVariant.ShouldBe(variant);
            window.ActualThemeVariant.ShouldBe(variant);

            // 1. Clean view (populated DataGrid + Plugin Inspector + live non-cancellable run state)
            vm.NavigateToSection(NavigationSection.Clean);
            var cleanView = window.FindControl<CleanView>("CleanPageView").ShouldNotBeNull();
            var dawnguardRow = vm.CleanPage.AllPlugins.First(p => p.Plugin == PluginKey.Parse("Dawnguard.esm"));
            var modCleanRow = vm.CleanPage.AllPlugins.First(p => p.Plugin == PluginKey.Parse("ModClean.esp"));
            dawnguardRow.IsQueued = true;
            modCleanRow.IsQueued = true;
            vm.CleanPage.BeginRun(CleaningMode.LiveClean, [dawnguardRow.Plugin, modCleanRow.Plugin]);
            vm.CleanPage.ApplyProgressEvent(new PluginPhaseProgressEvent
            {
                RunId = Guid.NewGuid(),
                TargetGame = TargetGame.SkyrimSE,
                TimestampUtc = DateTimeOffset.UtcNow,
                CompletedPlugins = 0,
                TotalPlugins = 2,
                OverallProgress = 0.5,
                Phase = CleaningPhase.Committing,
                Plugin = dawnguardRow.Plugin,
                PluginIndex = 0,
                IsNonCancellable = true
            });
            FlushLayout(window);

            cleanView.IsVisible.ShouldBeTrue();
            AssertPositiveBounds(cleanView, $"CleanView ({themeName})");
            var cleanGrid = cleanView.FindControl<DataGrid>("CleaningQueueDataGrid").ShouldNotBeNull();
            cleanGrid.GetVisualDescendants().OfType<DataGridRow>().ShouldNotBeEmpty(
                $"CleanView DataGrid should realize rows under {themeName}.");
            AssertAllVisibleTemplatedControlsResolved(cleanView, $"CleanView ({themeName})");

            // End live run before opening Output/Backup popover so configuration controls are enabled.
            vm.CleanPage.CompleteRun(report: null);
            FlushLayout(window);

            // 2. Output / Backup popover (EnvironmentRibbonView -> OutputQuickPopover) in BOTH In-Place and Alternate modes
            var ribbonView = window.FindControl<EnvironmentRibbonView>("EnvironmentRibbon").ShouldNotBeNull();
            var outputPopover = ribbonView.FindControl<Popup>("OutputQuickPopover").ShouldNotBeNull();

            // Also verify HighContrast backdrop downgrade & semantic brush resolution on live MainWindow.
            if (variant == FluentAvaloniaTheme.HighContrastTheme)
            {
                themeService.IsHighContrastActive.ShouldBeTrue();
                themeService.IsMicaEffective.ShouldBeFalse();
                window.TransparencyLevelHint.ShouldBe([WindowTransparencyLevel.None]);
            }

            vm.EnvironmentRibbon.IsOutputPopoverOpen = true;
            FlushLayout(window);
            outputPopover.IsOpen.ShouldBeTrue($"OutputQuickPopover should open under {themeName}.");
            AssertPopoverVisualTreeResolved(outputPopover, window, $"OutputQuickPopover In-Place ({themeName})");

            // Exercise disabled-Backup warning style on OutputStatusPillButton + SafetyBannerBar.
            await vm.EnvironmentRibbon.SetBackupEnabledAsync(false);
            FlushLayout(window);
            vm.SafetyBanners.HasCriticalBanner.ShouldBeTrue();
            var safetyBannerBar = window.FindControl<SafetyBannerBarView>("SafetyBannerBar").ShouldNotBeNull();
            AssertAllVisibleTemplatedControlsResolved(safetyBannerBar, $"SafetyBannerBar ({themeName})");
            await vm.EnvironmentRibbon.SetBackupEnabledAsync(true);
            FlushLayout(window);

            // Switch popover to Alternate Output Directory mode (with validation error branch visible too).
            vm.EnvironmentRibbon.SelectAlternateOutputCommand.Execute(null);
            FlushLayout(window);
            AssertPopoverVisualTreeResolved(outputPopover, window, $"OutputQuickPopover Alternate Output ({themeName})");

            // Restore In-Place and close Output/Backup popover cleanly.
            vm.EnvironmentRibbon.SelectInPlaceOutputCommand.Execute(null);
            vm.EnvironmentRibbon.IsOutputPopoverOpen = false;
            FlushLayout(window);
            outputPopover.IsOpen.ShouldBeFalse();

            // 3. Report view (all 3 detail tabs: Summary, Records, Warnings) + Export ▾ popover (MenuFlyout)
            vm.NavigateToSection(NavigationSection.Report);
            FlushLayout(window);

            var reportView = window.FindControl<ReportView>("ReportPageView").ShouldNotBeNull();
            reportView.IsVisible.ShouldBeTrue();
            AssertPositiveBounds(reportView, $"ReportView ({themeName})");

            foreach (var detailTab in Enum.GetValues<ReportDetailTab>())
            {
                vm.ReportPage.SelectedDetailTab = detailTab;
                FlushLayout(window);
                AssertAllVisibleTemplatedControlsResolved(reportView, $"ReportView.{detailTab} ({themeName})");
            }

            // Open Export ▾ MenuFlyout and force layout/template resolution of every menu item
            var exportButton = reportView.FindControl<Button>("ExportMenuButton").ShouldNotBeNull();
            exportButton.IsEnabled.ShouldBeTrue($"ExportMenuButton should be enabled for populated report under {themeName}.");
            var exportFlyout = exportButton.Flyout.ShouldBeOfType<MenuFlyout>();

            exportFlyout.ShowAt(exportButton);
            FlushLayout(window);
            exportFlyout.IsOpen.ShouldBeTrue($"Export MenuFlyout should open under {themeName}.");

            var exportMenuItems = exportFlyout.Items.OfType<MenuItem>().ToList();
            exportMenuItems.Count.ShouldBe(7);
            exportFlyout.Items.OfType<Separator>().Count().ShouldBe(1);

            var exportPopupRoot = exportMenuItems[0].GetVisualAncestors().LastOrDefault().ShouldNotBeNull(
                $"Export MenuFlyout should be attached to a popup visual root under {themeName}.");
            if (exportPopupRoot is Avalonia.Layout.Layoutable popupLayoutable)
            {
                popupLayoutable.UpdateLayout();
            }

            if (exportPopupRoot is IThemeVariantHost themedPopupRoot)
            {
                themedPopupRoot.ActualThemeVariant.ShouldBe(variant);
            }

            AssertAllVisibleTemplatedControlsResolved(exportPopupRoot, $"Export MenuFlyout PopupRoot ({themeName})");

            foreach (var menuItem in exportMenuItems)
            {
                menuItem.ApplyTemplate();
                menuItem.Template.ShouldNotBeNull(
                    $"Export MenuItem '{menuItem.Name ?? menuItem.Header?.ToString()}' has null template under {themeName}.");
                AssertPositiveBounds(menuItem, $"Export MenuItem '{menuItem.Name ?? menuItem.Header?.ToString()}' ({themeName})");
            }

            AssertOverlayLayerResolved(window, $"Export MenuFlyout ({themeName})");

            exportFlyout.Hide();
            FlushLayout(window);
            exportFlyout.IsOpen.ShouldBeFalse();

            // 4. Backups view (populated run with all 4 BackupDiskStateBadge states)
            vm.NavigateToSection(NavigationSection.Backups);
            FlushLayout(window);

            var backupsView = window.FindControl<BackupsView>("BackupsPageView").ShouldNotBeNull();
            backupsView.IsVisible.ShouldBeTrue();
            AssertPositiveBounds(backupsView, $"BackupsView ({themeName})");
            backupsView.GetVisualDescendants().OfType<BackupDiskStateBadge>().Count().ShouldBe(4);
            AssertAllVisibleTemplatedControlsResolved(backupsView, $"BackupsView ({themeName})");

            // 5. Skip List view (Hard-Blocked Master + Bundled + User + Override rules)
            vm.NavigateToSection(NavigationSection.SkipList);
            FlushLayout(window);

            var skipListView = window.FindControl<SkipListView>("SkipListPageView").ShouldNotBeNull();
            skipListView.IsVisible.ShouldBeTrue();
            AssertPositiveBounds(skipListView, $"SkipListView ({themeName})");
            var skipGrid = skipListView.FindControl<DataGrid>("SkipListRulesDataGrid").ShouldNotBeNull();
            skipGrid.IsVisible.ShouldBeTrue();
            skipGrid.GetVisualDescendants().OfType<DataGridRow>().ShouldNotBeEmpty(
                $"SkipListView DataGrid should realize rows under {themeName}.");
            AssertAllVisibleTemplatedControlsResolved(skipListView, $"SkipListView ({themeName})");

            // 6. Settings view (all 6 canonical sections)
            vm.NavigateToSection(NavigationSection.Settings);
            FlushLayout(window);

            var settingsView = window.FindControl<SettingsView>("SettingsPageView").ShouldNotBeNull();
            settingsView.IsVisible.ShouldBeTrue();
            AssertPositiveBounds(settingsView, $"SettingsView ({themeName})");
            AssertAllVisibleTemplatedControlsResolved(settingsView, $"SettingsView ({themeName})");

            // 7. Live Log Drawer (expanded/visible with populated entries & degraded file-sink banner)
            vm.IsLogDrawerExpanded = true;
            FlushLayout(window);

            var drawerView = window.FindControl<LiveLogDrawerView>("LiveLogDrawer").ShouldNotBeNull();
            var expandedBody = drawerView.FindControl<Grid>("ExpandedDrawerBody").ShouldNotBeNull();
            expandedBody.IsVisible.ShouldBeTrue();
            AssertPositiveBounds(expandedBody, $"LiveLogDrawer Expanded ({themeName})");
            var logList = drawerView.FindControl<ListBox>("LogEntriesListBox").ShouldNotBeNull();
            logList.GetVisualDescendants().OfType<ListBoxItem>().ShouldNotBeEmpty(
                $"LiveLogDrawer should realize log items under {themeName}.");
            AssertAllVisibleTemplatedControlsResolved(drawerView, $"LiveLogDrawer ({themeName})");

            AssertNoAvaloniaErrorsOrResourceWarnings(logCapture, $"MainWindow full smoke ({themeName})", allowEmptyStateNullBindingChains: false);
        }
        finally
        {
            harness.ThemeProbe.SetHighContrast(false);
            app.RequestedThemeVariant = originalVariant;
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaTheory]
    [InlineData("Light")]
    [InlineData("Dark")]
    [InlineData("HighContrast")]
    public void StandaloneViewsAndDialogs_InstantiateMeasureAndLayoutCleanly_UnderTheme(string themeName)
    {
        var variant = ResolveThemeVariant(themeName);
        var app = Application.Current.ShouldBeOfType<App>();
        var originalVariant = app.RequestedThemeVariant;

        var settingsService = new InMemorySettingsService();
        using var settingsVm = new SettingsViewModel(settingsService);
        using var logCapture = new AvaloniaLogCaptureSink(LogEventLevel.Warning);

        var ringBuffer = new LogRingBuffer(capacity: 64);
        var healthMonitor = new LogSinkHealthMonitor();
        ringBuffer.Append(DateTimeOffset.UtcNow, LogLevel.Information, "AutoQACNative.App", "Standalone smoke entry");
        using var drawerVm = new LiveLogDrawerViewModel(
            ringBuffer,
            healthMonitor,
            _appPaths,
            Substitute.For<IPlatformShellService>(),
            settingsService: settingsService)
        {
            IsExpanded = true
        };

        var restoreDialogVm = CreateSampleRestoreDialogViewModel();
        var diagnosticDialogVm = new DiagnosticBundleExportDialogViewModel(
            new DiagnosticBundlePreview(
                TargetGame: TargetGame.SkyrimSE,
                SuggestedArchiveFileName: "AutoQACNative_Diagnostics_Smoke.zip",
                RedactPaths: true,
                Entries:
                [
                    new DiagnosticBundleEntryPreview("diagnostics.json", DiagnosticBundleEntryKind.Metadata, "Metadata", 512, true)
                ],
                PrivacyNotes: ["Paths are redacted."],
                ExcludedCategories: ["Plugin binaries", "Backups"],
                ExcludesPluginBinariesAndBackups: true,
                LatestReportIncluded: true,
                LatestReportTruncated: false),
            isFileSinkDegraded: true,
            fileSinkDegradedReason: "Simulated degraded file sink.");
        var licenseDialogVm = new SettingsLicenseViewerDialogViewModel(
            "LICENSE",
            @"C:\AutoQACNative\LICENSE",
            "GNU GENERAL PUBLIC LICENSE Version 3",
            fileExistsOnDisk: true);

        (string Name, Control View)[] standaloneViews =
        [
            ("CleanView (Empty)", new CleanView { DataContext = new CleanViewModel() }),
            ("ReportView (Empty)", new ReportView { DataContext = new ReportViewModel() }),
            ("BackupsView (Empty)", new BackupsView { DataContext = new BackupsViewModel() }),
            ("SkipListView (Empty)", new SkipListView { DataContext = new SkipListViewModel() }),
            ("SettingsView", new SettingsView { DataContext = settingsVm }),
            ("LiveLogDrawerView (Expanded)", new LiveLogDrawerView { DataContext = drawerVm }),
            ("BackupRestoreDialogView", new BackupRestoreDialogView { DataContext = restoreDialogVm }),
            ("DiagnosticBundleExportDialogView", new DiagnosticBundleExportDialogView { DataContext = diagnosticDialogVm }),
            ("SettingsLicenseViewerDialogView", new SettingsLicenseViewerDialogView { DataContext = licenseDialogVm })
        ];

        app.RequestedThemeVariant = variant;
        try
        {
            foreach (var (name, view) in standaloneViews)
            {
                var hostWindow = new Window
                {
                    RequestedThemeVariant = variant,
                    Width = 1200,
                    Height = 760,
                    Content = view
                };

                hostWindow.Show();
                try
                {
                    FlushLayout(hostWindow);
                    hostWindow.ActualThemeVariant.ShouldBe(variant);
                    AssertPositiveBounds(view, $"{name} ({themeName})");
                    AssertAllVisibleTemplatedControlsResolved(view, $"{name} ({themeName})");
                }
                finally
                {
                    hostWindow.Close();
                }
            }

            AssertNoAvaloniaErrorsOrResourceWarnings(logCapture, $"Standalone views & dialogs ({themeName})");
        }
        finally
        {
            app.RequestedThemeVariant = originalVariant;
        }
    }

    private async Task<PopulatedShellHarness> CreatePopulatedShellHarnessAsync(CancellationToken ct)
    {
        var gameRegistry = ViewModelTestHarness.CreateGameRegistry(out _, out _);
        var dataDir = @"C:\Games\SkyrimSE\Data";
        var discovery = Substitute.For<IGameDiscoveryService>();
        discovery.ResolveEnvironment(TargetGame.SkyrimSE, Arg.Any<TargetGameSettings?>())
            .Returns(_ => ViewModelTestHarness.CreateEnvironment(TargetGame.SkyrimSE, RuntimeEnvironmentKind.Mo2Usvfs, dataDir));
        discovery.ResolveEnvironment(TargetGame.Fallout4, Arg.Any<TargetGameSettings?>())
            .Returns(_ => ViewModelTestHarness.CreateEnvironment(TargetGame.Fallout4, RuntimeEnvironmentKind.VortexDeployed, @"C:\Games\Fallout 4\Data"));

        var settings = new InMemorySettingsService();
        var themeProbe = new FakeThemePlatformProbe();
        var themeService = new ThemeService(themeProbe);
        themeService.Initialize(Application.Current!, settings.Current.Ui);

        var uia = new UiaAnnouncementService(TimeSpan.Zero);
        var reducedMotion = Substitute.For<IReducedMotionService>();
        var closeGuard = new ActiveRunCloseGuard();
        var platformShell = Substitute.For<IPlatformShellService>();

        var altOutput = Substitute.For<IAlternateOutputService>();
        altOutput.ValidateOutputDirectory(Arg.Any<string>(), Arg.Any<string?>())
            .Returns(call =>
            {
                var altPath = call.ArgAt<string?>(1);
                return string.IsNullOrWhiteSpace(altPath)
                    ? new AlternateOutputValidationResult(false, altPath, "Alternate Output Directory must be set outside Data/.")
                    : new AlternateOutputValidationResult(true, altPath);
            });
        var diskProbe = Substitute.For<IDiskSpaceProbe>();

        var skipListService = new SkipListService(_appPaths, gameRegistry);
        await skipListService.LoadAsync(ct);
        await skipListService.AddUserSkipRuleAsync(
            SkipRuleScope.Game,
            TargetGame.SkyrimSE,
            "UserSkipped.esp",
            SkipRuleMatchKind.Exact,
            "User test rule",
            ct);
        await skipListService.AddAllowOverrideAsync(
            TargetGame.SkyrimSE,
            PluginKey.Parse("Unofficial Skyrim Special Edition Patch.esp"),
            "Theme smoke override",
            ct);

        var skyrim = MakeEntry("Skyrim.esm", 0, PluginActivationState.ImplicitOfficial);
        var dawnguard = MakeEntry("Dawnguard.esm", 1, PluginActivationState.ImplicitOfficial, "Skyrim.esm");
        var ussep = MakeEntry("Unofficial Skyrim Special Edition Patch.esp", 2, PluginActivationState.Active, "Skyrim.esm");
        var modClean = MakeEntry("ModClean.esp", 3, PluginActivationState.Active, "Skyrim.esm", "Dawnguard.esm");
        var modUnknown = MakeEntry("UserSkipped.esp", 4, PluginActivationState.Active, "Skyrim.esm");

        ResolvedLoadOrderEntry[] loadOrderEntries = [skyrim, dawnguard, ussep, modClean, modUnknown];
        var loadOrder = new ResolvedLoadOrder(
            TargetGame.SkyrimSE,
            dataDir,
            null,
            null,
            loadOrderEntries,
            []);

        var loadOrderResolver = Substitute.For<ILoadOrderResolver>();
        loadOrderResolver.Resolve(Arg.Any<LoadOrderResolutionRequest>()).Returns(loadOrder);
        loadOrderResolver.ResolveTransitiveMasters(Arg.Any<ResolvedLoadOrder>(), Arg.Any<PluginKey>())
            .Returns(call =>
            {
                var target = call.ArgAt<PluginKey>(1);
                var entry = loadOrderEntries.First(e => e.Plugin == target);
                var masters = entry.Header.DeclaredMasters
                    .Select(m => loadOrderEntries.First(e => e.Plugin == m))
                    .ToArray();
                return TransitiveMasterClosure.Success(target, masters, [.. masters, entry]);
            });
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);

        var lootSnapshot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(_sandboxRoot, TargetGame.SkyrimSE);
        var lootService = Substitute.For<ILootMetadataService>();
        lootService.LoadAsync(Arg.Any<TargetGame>(), Arg.Any<LootLoadOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(lootSnapshot));
        lootService.EvaluatePluginsAsync(
                Arg.Any<LootMetadataSnapshot>(),
                Arg.Any<IReadOnlyList<(PluginKey, string)>>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PluginLootEvaluation>>(
            [
                new PluginLootEvaluation { Plugin = skyrim.Plugin, Status = LootCleaningStatus.Unknown, UnknownReason = LootUnknownReason.NotInLoot },
                new PluginLootEvaluation
                {
                    Plugin = dawnguard.Plugin,
                    Status = LootCleaningStatus.KnownDirty,
                    ComputedCrc32 = 0x22222222,
                    MatchedDirtyEntry = new LootDirtyEntry(0x22222222, 619, 82, 57, "SSEEdit 4.0.4", "Official DLC")
                },
                new PluginLootEvaluation
                {
                    Plugin = ussep.Plugin,
                    Status = LootCleaningStatus.KnownClean,
                    ComputedCrc32 = 0xCAFEBABE,
                    MatchedCleanEntry = new LootCleanEntry(0xCAFEBABE, "SSEEdit 4.0.4")
                },
                new PluginLootEvaluation
                {
                    Plugin = modClean.Plugin,
                    Status = LootCleaningStatus.KnownClean,
                    ComputedCrc32 = 0x12345678,
                    MatchedCleanEntry = new LootCleanEntry(0x12345678, "SSEEdit 4.0.4")
                },
                new PluginLootEvaluation { Plugin = modUnknown.Plugin, Status = LootCleaningStatus.Unknown, UnknownReason = LootUnknownReason.UnrecognizedCrc }
            ]));

        var backupService = CreatePopulatedBackupService(dataDir);
        var ringBuffer = new LogRingBuffer(capacity: 128);
        var healthMonitor = new LogSinkHealthMonitor();
        healthMonitor.ReportFileSinkDegraded("Simulated degraded file sink for theme smoke.");

        var now = DateTimeOffset.UtcNow;
        ringBuffer.Append(now, LogLevel.Information, "AutoQACNative.Engine", "Started Quick Auto Clean Dry Run");
        ringBuffer.Append(now.AddSeconds(1), LogLevel.Warning, "AutoQACNative.Engine", "Deleted NAVM warning detected");
        ringBuffer.Append(now.AddSeconds(2), LogLevel.Error, "AutoQACNative.Engine", "Simulated error entry", "System.InvalidOperationException: Disk full");
        ringBuffer.Append(now.AddSeconds(3), LogLevel.Debug, "AutoQACNative.Engine", "Debug trace line");

        var vm = new MainWindowViewModel(
            gameRegistry,
            settings,
            LaunchOptions.Empty,
            discovery,
            skipListService,
            lootService,
            altOutput,
            diskProbe,
            platformShell,
            themeService,
            closeGuard,
            uia,
            reducedMotion,
            ringBuffer,
            healthMonitor,
            _appPaths,
            cleanPage: null,
            cleaningEngine: null,
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter,
            backupService: backupService);

        await vm.InitializeAsync(ct);

        // Select a plugin in Clean view so PluginInspectorView populates fully.
        vm.CleanPage.SelectedPlugin = vm.CleanPage.AllPlugins.First(p => p.Plugin == dawnguard.Plugin);

        // Seed a rich CleaningRunReport spanning all 7 canonical statuses + records + warnings so Report tabs & Export ▾ are enabled.
        vm.ReportPage.SetCompletedRun(CreateRichSampleReport(dataDir));

        // Load Backups and Skip List views with populated data.
        await vm.BackupsPage.LoadBackupsAsync(TargetGame.SkyrimSE, dataDir, cancellationToken: ct);
        await vm.SkipListPage.LoadAsync(TargetGame.SkyrimSE, ct);

        var window = new MainWindow(
            vm,
            themeService,
            new WindowBoundsManager(),
            closeGuard,
            new KeyboardShortcutRouter(),
            new WorkbenchLandmarkCycler(),
            uia,
            settings);

        return new PopulatedShellHarness(window, vm, themeService, themeProbe, skipListService, uia);
    }

    private static IBackupService CreatePopulatedBackupService(string dataDir)
    {
        var runDir = @"C:\Backups\SkyrimSE\2026-12-03_12-00-00_12345678";
        var entries = new[]
        {
            CreateBackupPluginEntry("Pre.esp", 0x10000001, 0x10000002),
            CreateBackupPluginEntry("Post.esp", 0x20000001, 0x20000002),
            CreateBackupPluginEntry("Drift.esp", 0x30000001, 0x30000002),
            CreateBackupPluginEntry("Missing.esp", 0x40000001, 0x40000002)
        };
        var manifest = new BackupManifest
        {
            SchemaVersion = BackupManifest.CurrentSchemaVersion,
            RunId = Guid.NewGuid(),
            CreatedAtUtc = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero),
            TargetGame = TargetGame.SkyrimSE,
            DataPath = dataDir,
            Plugins = entries
        };

        var runInfo = new BackupRunInfo(
            runDir,
            "2026-12-03_12-00-00_12345678",
            manifest,
            TotalSizeBytes: 16_384,
            Plugins:
            [
                new BackupPluginStatus(entries[0], Path.Combine(runDir, "Pre.esp"), true, BackupDiskState.MatchesPreClean, 0x10000001),
                new BackupPluginStatus(entries[1], Path.Combine(runDir, "Post.esp"), true, BackupDiskState.MatchesPostClean, 0x20000002),
                new BackupPluginStatus(entries[2], Path.Combine(runDir, "Drift.esp"), true, BackupDiskState.Crc32Drift, 0x99999999),
                new BackupPluginStatus(entries[3], Path.Combine(runDir, "Missing.esp"), true, BackupDiskState.FileMissing, null)
            ]);

        var backupService = Substitute.For<IBackupService>();
        backupService.ListRunsAsync(Arg.Any<TargetGame>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BackupRunListResult(
                TargetGame.SkyrimSE,
                @"C:\Backups\SkyrimSE",
                [runInfo],
                runInfo.TotalSizeBytes,
                [])));
        return backupService;
    }

    private static BackupPluginEntry CreateBackupPluginEntry(string fileName, uint preCrc, uint postCrc)
        => new()
        {
            PluginFileName = fileName,
            PreCleanCrc32 = preCrc,
            PostCleanCrc32 = postCrc,
            PreCleanFileSize = 4096,
            PostCleanFileSize = 3900,
            ItmRemoved = 2,
            UdrRepaired = 1,
            CleanedMasterDependencies = []
        };

    private static CleaningRunReport CreateRichSampleReport(string dataDir)
    {
        var dawnguardKey = PluginKey.Parse("Dawnguard.esm");
        return new CleaningRunReport
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = dataDir,
            StartedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-2),
            CompletedAtUtc = DateTimeOffset.UtcNow,
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = dawnguardKey,
                    Status = CleaningStatus.Cleaned,
                    ItmCount = 12,
                    UdrCount = 3,
                    DeletedNavmeshCount = 1,
                    PassesExecuted = 2,
                    PreCleanCrc32 = 0x22222222,
                    PostCleanCrc32 = 0x33333333,
                    Warnings =
                    [
                        new CleaningWarning(
                            CleaningWarningCategory.DeletedNavmesh,
                            "Deleted navmesh detected",
                            new RecordIdentity(dawnguardKey, 0x00012345u, "NAVM", "DeletedNav"),
                            PassNumber: 1)
                    ],
                    Findings =
                    [
                        new CleaningFinding(CleaningFindingCategory.Itm, 1, new RecordIdentity(dawnguardKey, 0x00010001u, "WEAP", "IronSword"), CleaningFindingAction.Removed),
                        new CleaningFinding(CleaningFindingCategory.Udr, 1, new RecordIdentity(dawnguardKey, 0x00010002u, "REFR", "PlacedChair"), CleaningFindingAction.UndeletedAndDisabled),
                        new CleaningFinding(CleaningFindingCategory.DeletedNavmesh, 1, new RecordIdentity(dawnguardKey, 0x00012345u, "NAVM", "DeletedNav"), CleaningFindingAction.Reported)
                    ]
                },
                new PluginCleaningResult { Plugin = PluginKey.Parse("DryMod.esp"), Status = CleaningStatus.WouldClean, ItmCount = 4, PassesExecuted = 1 },
                new PluginCleaningResult { Plugin = PluginKey.Parse("CleanMod.esp"), Status = CleaningStatus.AlreadyClean, PassesExecuted = 1 },
                new PluginCleaningResult { Plugin = PluginKey.Parse("SkippedMod.esp"), Status = CleaningStatus.Skipped },
                new PluginCleaningResult { Plugin = PluginKey.Parse("FailedMod.esp"), Status = CleaningStatus.Failed, ErrorMessage = "Read-only plugin" },
                new PluginCleaningResult { Plugin = PluginKey.Parse("CancelledMod.esp"), Status = CleaningStatus.Cancelled },
                new PluginCleaningResult { Plugin = PluginKey.Parse("PendingMod.esp"), Status = CleaningStatus.NotRun }
            ]
        };
    }

    private static BackupRestoreDialogViewModel CreateSampleRestoreDialogViewModel()
    {
        var masterKey = PluginKey.Parse("Dawnguard.esm");
        var depKey = PluginKey.Parse("ModClean.esp");
        var masterEntry = CreateBackupPluginEntry("Dawnguard.esm", 0x10000001, 0x10000002);
        var manifest = new BackupManifest
        {
            SchemaVersion = BackupManifest.CurrentSchemaVersion,
            RunId = Guid.NewGuid(),
            CreatedAtUtc = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero),
            TargetGame = TargetGame.SkyrimSE,
            DataPath = @"C:\Games\SkyrimSE\Data",
            Plugins = [masterEntry]
        };
        var driftWarning = new BackupRestoreWarning(
            BackupRestoreWarningKind.Crc32Drift,
            masterKey,
            "Plugin on disk changed since cleaning.");
        var item = new BackupRestorePlanItem(
            masterEntry,
            @"C:\Backups\SkyrimSE\Run1\Dawnguard.esm",
            @"C:\Games\SkyrimSE\Data\Dawnguard.esm",
            BackupIntegrityValid: true,
            ActualBackupCrc32: 0x10000001,
            DiskState: BackupDiskState.Crc32Drift,
            CurrentDiskCrc32: 0x99999999,
            Warnings: [driftWarning]);
        var plan = new BackupRestorePlan(
            @"C:\Backups\SkyrimSE\Run1",
            manifest,
            @"C:\Games\SkyrimSE\Data",
            IsDataPathMismatch: false,
            Items: [item],
            Warnings: [driftWarning],
            MasterDependentAdvisories:
            [
                new BackupMasterDependentAdvisory(masterKey, [depKey], "ModClean.esp depends on Dawnguard.esm.")
            ]);

        return new BackupRestoreDialogViewModel(new BackupRestoreDialogRequest(
            plan,
            IsSinglePluginRestore: true,
            ExpandedDependentsPlan: plan));
    }

    private static ResolvedLoadOrderEntry MakeEntry(
        string fileName,
        int index,
        PluginActivationState state,
        params string[] declaredMasters)
    {
        var key = PluginKey.Parse(fileName);
        var path = $@"C:\Games\SkyrimSE\Data\{key.FileName}";
        var masters = declaredMasters.Select(PluginKey.Parse).ToArray();
        var header = new PluginHeaderInfo(
            Plugin: key,
            FilePath: path,
            RawFlags: key.Type == PluginType.Master ? 0x0000_0001u : 0u,
            HasEsmFlag: key.Type == PluginType.Master,
            HasEslFlag: key.Type == PluginType.Light,
            IsLocalized: false,
            HeaderVersion: 1.7f,
            FormVersion: 44,
            DeclaredMasters: masters,
            LastWriteTimeUtc: DateTimeOffset.UtcNow);

        return new ResolvedLoadOrderEntry(
            Plugin: key,
            FilePath: path,
            GlobalLoadOrderIndex: index,
            Header: header,
            ActivationState: state,
            OfficialIndex: state == PluginActivationState.ImplicitOfficial ? index : null,
            CreationClubIndex: null,
            PluginsTxtIndex: state == PluginActivationState.Active ? index : null);
    }

    private static MainWindow CreateMainWindowFromDi(IServiceProvider provider)
        => new(
            provider.GetRequiredService<MainWindowViewModel>(),
            provider.GetRequiredService<IThemeService>(),
            provider.GetRequiredService<IWindowBoundsManager>(),
            provider.GetRequiredService<IActiveRunCloseGuard>(),
            provider.GetRequiredService<IKeyboardShortcutRouter>(),
            provider.GetRequiredService<ILandmarkFocusCycler>(),
            provider.GetRequiredService<IUiaAnnouncementService>(),
            provider.GetRequiredService<ISettingsService>());

    private static ThemeVariant ResolveThemeVariant(string name) => name switch
    {
        "Light" => ThemeVariant.Light,
        "Dark" => ThemeVariant.Dark,
        "HighContrast" => FluentAvaloniaTheme.HighContrastTheme,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown theme variant name.")
    };

    private static void ApplyThemeVariant(
        ThemeService themeService,
        FakeThemePlatformProbe probe,
        ThemeVariant variant)
    {
        if (variant == FluentAvaloniaTheme.HighContrastTheme)
        {
            probe.SetHighContrast(true);
        }
        else
        {
            probe.SetHighContrast(false);
            themeService.SetThemeMode(variant == ThemeVariant.Dark ? AppThemeMode.Dark : AppThemeMode.Light);
        }
    }

    private static void FlushLayout(TopLevel topLevel)
    {
        topLevel.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        topLevel.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void AssertPositiveBounds(Control control, string context)
    {
        control.Bounds.Width.ShouldBeGreaterThan(0, $"{context} measured width should be > 0.");
        control.Bounds.Height.ShouldBeGreaterThan(0, $"{context} measured height should be > 0.");
    }

    private static void AssertAllVisibleTemplatedControlsResolved(Visual root, string context)
    {
        var templatedControls = root.GetVisualDescendants()
            .OfType<TemplatedControl>()
            .Where(static c => c.IsVisible && c.IsEffectivelyVisible)
            .ToList();

        foreach (var control in templatedControls)
        {
            control.ApplyTemplate();

            if (control is StatusBadge badge)
            {
                badge.Template.ShouldNotBeNull($"StatusBadge '{badge.Label}' in {context} has null Template.");
                badge.Background.ShouldNotBeNull($"StatusBadge '{badge.Label}' in {context} has null Background.");
                badge.Foreground.ShouldNotBeNull($"StatusBadge '{badge.Label}' in {context} has null Foreground.");
                badge.BorderBrush.ShouldNotBeNull($"StatusBadge '{badge.Label}' in {context} has null BorderBrush.");
            }
            else if (control is Button or ToggleButton or RadioButton or CheckBox or TextBox or ComboBox or DataGrid or ListBox or EmptyStateView)
            {
                control.Template.ShouldNotBeNull(
                    $"{control.GetType().Name} '{control.Name ?? "(unnamed)"}' in {context} resolved a null ControlTemplate.");
            }
        }
    }

    private static void AssertPopoverVisualTreeResolved(Popup popover, TopLevel owner, string context)
    {
        popover.Child.ShouldNotBeNull($"{context} has null Child.");

        var popupRoot = popover.Child!.GetVisualAncestors().LastOrDefault();
        popupRoot.ShouldNotBeNull($"{context} should be attached to a live popup visual root when open.");
        if (popupRoot is Avalonia.Layout.Layoutable rootLayoutable)
        {
            rootLayoutable.UpdateLayout();
        }

        if (popupRoot is IThemeVariantHost themedRoot)
        {
            themedRoot.ActualThemeVariant.ShouldBe(owner.ActualThemeVariant);
        }

        if (popover.Child is Control childControl)
        {
            childControl.ApplyTemplate();
            childControl.UpdateLayout();
            AssertPositiveBounds(childControl, context);
            AssertAllVisibleTemplatedControlsResolved(childControl, context);

            var childDescendants = childControl.GetVisualDescendants().ToList();
            childDescendants.OfType<RadioButton>().Count().ShouldBeGreaterThanOrEqualTo(
                2,
                $"{context} should realize OutputMode RadioButtons inside the popup visual tree.");
            childDescendants.OfType<Button>().ShouldNotBeEmpty(
                $"{context} should realize action Buttons inside the popup visual tree.");
        }

        AssertOverlayLayerResolved(owner, context);
    }

    private static void AssertOverlayLayerResolved(TopLevel owner, string context)
    {
        var overlayLayer = OverlayLayer.GetOverlayLayer(owner);
        if (overlayLayer is not null)
        {
            overlayLayer.UpdateLayout();
            AssertAllVisibleTemplatedControlsResolved(overlayLayer, context);
        }
    }

    private static void AssertNoAvaloniaErrorsOrResourceWarnings(
        AvaloniaLogCaptureSink capture,
        string context,
        bool allowEmptyStateNullBindingChains = true)
    {
        var failures = capture.WarningsAndErrors
            .Where(e =>
            {
                if (e.Level >= LogEventLevel.Error)
                {
                    return true;
                }

                if (e.Area is not (LogArea.Binding or LogArea.Property or LogArea.Control or LogArea.Layout or LogArea.Visual))
                {
                    return false;
                }

                // When an empty view renders with a null selection property (e.g. ReportView.SelectedPlugin == null),
                // Avalonia's compiled-binding engine logs Warning[Binding] "Value is null." for hidden detail controls.
                if (allowEmptyStateNullBindingChains
                    && e.Area == LogArea.Binding
                    && e.Message.Contains("Value is null.", StringComparison.Ordinal))
                {
                    return false;
                }

                return true;
            })
            .ToList();

        failures.ShouldBeEmpty(
            $"Unexpected Avalonia log errors/warnings during {context}:{Environment.NewLine}{FormatLogEntries(failures)}");
    }

    private static string FormatLogEntries(IReadOnlyList<CapturedAvaloniaLogEntry> entries)
        => string.Join(
            Environment.NewLine,
            entries.Select(static e => $"[{e.Level}][{e.Area}][{e.SourceType}] {e.Message}"));

    private sealed record PopulatedShellHarness(
        MainWindow Window,
        MainWindowViewModel ViewModel,
        ThemeService ThemeService,
        FakeThemePlatformProbe ThemeProbe,
        SkipListService SkipListService,
        UiaAnnouncementService Uia);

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
