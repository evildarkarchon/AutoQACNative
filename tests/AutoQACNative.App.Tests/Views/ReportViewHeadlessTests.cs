using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Controls;
using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.App.Views.Pages;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Reporting;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Storage;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.PageViews;

[Collection("HeadlessMainWindow")]
public sealed class ReportViewHeadlessTests : IDisposable
{
    private readonly string _sandboxRoot;

    public ReportViewHeadlessTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"ReportView_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_sandboxRoot);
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
    public void ReportView_EmptyState_AttachesDefaultInteractionService_PreservesInjectedDouble_AndFocusesSummaryHeading()
    {
        // 1. Null InteractionService -> view attaches DefaultInteractionService on mount.
        var defaultVm = new ReportViewModel();
        defaultVm.InteractionService.ShouldBeNull();

        var (window1, view1) = CreateHostWindow(defaultVm);
        window1.Show();
        try
        {
            FlushLayout(window1);

            defaultVm.InteractionService.ShouldBeSameAs(view1.DefaultInteractionService);
            view1.FindControl<Border>("EmptyReportStateContainer")!.IsVisible.ShouldBeTrue();
            view1.FindControl<Grid>("KpiStripContainer")!.IsVisible.ShouldBeFalse();
            view1.FindControl<Grid>("MasterDetailBrowserGrid")!.IsVisible.ShouldBeFalse();
            view1.FindControl<Button>("ExportMenuButton")!.IsEnabled.ShouldBeFalse();
            view1.FindControl<ComboBox>("RecentRunsComboBox")!.IsEnabled.ShouldBeFalse();

            view1.FocusSummaryHeading().ShouldBeTrue();
            view1.FindControl<Border>("ReportSummaryFocusHost")!.IsFocused.ShouldBeTrue();
        }
        finally
        {
            window1.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }

        // Detached -> default service is detached cleanly.
        defaultVm.InteractionService.ShouldBeNull();

        // 2. Pre-injected InteractionService double -> view NEVER overwrites it.
        var injectedDouble = Substitute.For<IReportInteractionService>();
        var injectedVm = new ReportViewModel(interactionService: injectedDouble);

        var (window2, _) = CreateHostWindow(injectedVm);
        window2.Show();
        try
        {
            FlushLayout(window2);
            injectedVm.InteractionService.ShouldBeSameAs(injectedDouble);
        }
        finally
        {
            window2.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }

        injectedVm.InteractionService.ShouldBeSameAs(injectedDouble);
    }

    [AvaloniaFact]
    public async Task ReportView_ToolbarKpisRecentRunsAndClearHistory_UpdateLiveAndRaiseModalDialogStateChanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var historyService = CreateRealReportHistoryService(_sandboxRoot);
        var uia = new UiaAnnouncementService();
        var vm = new ReportViewModel(
            reportHistoryService: historyService,
            uiaAnnouncementService: uia);

        var dryRunReport = CreateSampleReport(
            mode: CleaningMode.DryRun,
            game: TargetGame.SkyrimSE,
            completedAtUtc: new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
            results:
            [
                CreatePluginResult("OlderDry.esp", CleaningStatus.WouldClean, itm: 7, udr: 2, nav: 0, passes: 1, preCrc: 0x11112222)
            ]);

        var liveCleanReport = CreateSampleReport(
            mode: CleaningMode.LiveClean,
            game: TargetGame.SkyrimSE,
            completedAtUtc: new DateTimeOffset(2026, 12, 2, 14, 30, 0, TimeSpan.Zero),
            results:
            [
                CreatePluginResult("MasterA.esm", CleaningStatus.Cleaned, itm: 5, udr: 3, nav: 1, passes: 2, preCrc: 0xAAAA0001, postCrc: 0xBBBB0002, warnings:
                [
                    new CleaningWarning(CleaningWarningCategory.DeletedNavmesh, "Deleted NAVM warning")
                ]),
                CreatePluginResult("SkippedB.esp", CleaningStatus.Skipped, skipReason: "Skip List"),
                CreatePluginResult("FailedC.esp", CleaningStatus.Failed, errorMessage: "Corrupt record")
            ]);

        await historyService.PersistReportAsync(dryRunReport, cancellationToken: ct);
        await historyService.PersistReportAsync(liveCleanReport, cancellationToken: ct);
        await vm.LoadHistoryAsync(TargetGame.SkyrimSE, Path.Combine(_sandboxRoot, "Data"), cancellationToken: ct);

        var (window, view) = CreateHostWindow(vm);
        var modalStates = new List<bool>();
        view.ModalDialogStateChanged += (_, isOpen) => modalStates.Add(isOpen);

        var confirmResults = new Queue<bool>([false, true]);
        var receivedRequests = new List<ReportConfirmationRequest>();
        view.DefaultInteractionService.ConfirmationDialogPresenter = (req, _) =>
        {
            receivedRequests.Add(req);
            return Task.FromResult(confirmResults.Dequeue());
        };

        window.Show();
        try
        {
            FlushLayout(window);

            // Live Clean report KPIs & toolbar
            view.FindControl<TextBlock>("ReportTitleText")!.Text.ShouldBe("Cleaning Report");
            view.FindControl<CleaningStatusBadge>("RunStatusBadge")!.Status.ShouldBe(CleaningStatus.Failed);
            view.FindControl<WarningsPill>("RunWarningsPill")!.WarningCount.ShouldBe(1);
            view.FindControl<TextBlock>("KpiPrimaryCleanedLabel")!.Text.ShouldBe("Cleaned");
            view.FindControl<TextBlock>("KpiPrimaryCleanedValue")!.Text.ShouldBe("1");
            view.FindControl<TextBlock>("KpiItmsValue")!.Text.ShouldBe("5");
            view.FindControl<TextBlock>("KpiUdrsValue")!.Text.ShouldBe("3");
            view.FindControl<TextBlock>("KpiNavmValue")!.Text.ShouldBe("1");
            view.FindControl<TextBlock>("KpiSkippedFailedValue")!.Text.ShouldBe("2");

            var recentCombo = view.FindControl<ComboBox>("RecentRunsComboBox")!;
            recentCombo.IsEnabled.ShouldBeTrue();
            vm.RecentRuns.Count.ShouldBe(2);

            // Switch to older Dry Run via Recent Runs ComboBox
            recentCombo.SelectedItem = vm.RecentRuns[1];
            FlushLayout(window);

            view.FindControl<TextBlock>("ReportTitleText")!.Text.ShouldBe("Dry Run Report");
            view.FindControl<CleaningStatusBadge>("RunStatusBadge")!.Status.ShouldBe(CleaningStatus.WouldClean);
            view.FindControl<TextBlock>("KpiPrimaryCleanedLabel")!.Text.ShouldBe("Would Clean");
            view.FindControl<TextBlock>("KpiPrimaryCleanedValue")!.Text.ShouldBe("1");
            view.FindControl<TextBlock>("KpiItmsValue")!.Text.ShouldBe("7");

            // Clear History -> first attempt cancelled: keeps runs & fires ModalDialogStateChanged(true, false)
            var clearHistoryButton = view.FindControl<Button>("ClearHistoryButton")!;
            clearHistoryButton.IsEnabled.ShouldBeTrue();
            await vm.ClearHistoryCommand.ExecuteAsync(null);
            FlushLayout(window);

            receivedRequests.Count.ShouldBe(1);
            receivedRequests[0].IsDestructive.ShouldBeTrue();
            modalStates.ShouldBe([true, false]);
            vm.RecentRuns.Count.ShouldBe(2);

            // Second attempt confirmed -> clears history & shows empty state
            await vm.ClearHistoryCommand.ExecuteAsync(null);
            FlushLayout(window);

            modalStates.ShouldBe([true, false, true, false]);
            vm.RecentRuns.ShouldBeEmpty();
            view.FindControl<Border>("EmptyReportStateContainer")!.IsVisible.ShouldBeTrue();
            view.FindControl<Border>("StatusMessageBanner")!.IsVisible.ShouldBeTrue();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task ReportView_DynamicContextActions_VerifyBackupAltOutputAndDryRunTooltipsAndModalUndo()
    {
        var ct = TestContext.Current.CancellationToken;
        var backupDir = Path.Combine(_sandboxRoot, "Backups", "Run1");
        var dataDir = Path.Combine(_sandboxRoot, "Data");
        var altOutDir = Path.Combine(_sandboxRoot, "AltOutput");
        var archivePath = Path.Combine(altOutDir, "Cleaned.zip");
        Directory.CreateDirectory(backupDir);
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(altOutDir);
        await File.WriteAllTextAsync(archivePath, "zip-bytes", ct);
        await File.WriteAllTextAsync(Path.Combine(dataDir, "Present.esp"), "plugin-bytes", ct);

        var backupService = Substitute.For<IBackupService>();
        var shellService = Substitute.For<IPlatformShellService>();
        var restorePlan = new BackupRestorePlan(
            RunDirectoryPath: backupDir,
            Manifest: new BackupManifest
            {
                RunId = Guid.NewGuid(),
                CreatedAtUtc = DateTimeOffset.UtcNow,
                TargetGame = TargetGame.SkyrimSE,
                DataPath = dataDir,
                Plugins =
                [
                    new BackupPluginEntry
                    {
                        PluginFileName = "Present.esp",
                        PreCleanCrc32 = 0x11111111,
                        PostCleanCrc32 = 0x22222222,
                        PreCleanFileSize = 100,
                        PostCleanFileSize = 90
                    }
                ]
            },
            ActiveDataDirectory: dataDir,
            IsDataPathMismatch: false,
            Items:
            [
                new BackupRestorePlanItem(
                    Entry: new BackupPluginEntry
                    {
                        PluginFileName = "Present.esp",
                        PreCleanCrc32 = 0x11111111,
                        PostCleanCrc32 = 0x22222222,
                        PreCleanFileSize = 100,
                        PostCleanFileSize = 90
                    },
                    BackupFilePath: Path.Combine(backupDir, "Present.esp"),
                    TargetFilePath: Path.Combine(dataDir, "Present.esp"),
                    BackupIntegrityValid: true,
                    ActualBackupCrc32: 0x11111111,
                    DiskState: BackupDiskState.MatchesPostClean,
                    CurrentDiskCrc32: 0x22222222,
                    Warnings: [])
            ],
            Warnings: [],
            MasterDependentAdvisories: []);

        backupService.PlanRunRestoreAsync(backupDir, dataDir, null, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(restorePlan));
        backupService.RestoreRunAsync(backupDir, dataDir, Arg.Any<BackupRestoreConfirmationOptions?>(), null, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BackupRestoreResult(
                backupDir,
                dataDir,
                [new BackupPluginRestoreOutcome(PluginKey.Parse("Present.esp"), BackupRestoreItemStatus.Restored, Path.Combine(dataDir, "Present.esp"))],
                [])));

        var vm = new ReportViewModel(
            backupService: backupService,
            platformShellService: shellService);
        vm.UpdateContext(TargetGame.SkyrimSE, "Skyrim SE", dataDir);

        var (window, view) = CreateHostWindow(vm);
        var modalStates = new List<bool>();
        view.ModalDialogStateChanged += (_, isOpen) => modalStates.Add(isOpen);
        view.DefaultInteractionService.BackupRestoreDialogPresenter = (_, _) =>
            Task.FromResult<BackupRestoreConfirmationOptions?>(BackupRestoreConfirmationOptions.Default);

        window.Show();
        try
        {
            // 1. In-Place Backup present -> Undo Whole Run & Open Backup Folder enabled
            var backupReport = CreateSampleReport(
                mode: CleaningMode.LiveClean,
                dataDirectory: dataDir,
                backupDirectory: backupDir,
                results: [CreatePluginResult("Present.esp", CleaningStatus.Cleaned, itm: 1, preCrc: 0x11111111, postCrc: 0x22222222)]);
            await vm.SetCompletedRunAsync(backupReport, cancellationToken: ct);
            FlushLayout(window);

            var backupGroup = view.FindControl<StackPanel>("BackupActionsGroup")!;
            var altGroup = view.FindControl<StackPanel>("AlternateOutputActionsGroup")!;
            var undoButton = view.FindControl<Button>("UndoWholeRunButton")!;
            var openBackupButton = view.FindControl<Button>("OpenBackupFolderButton")!;
            var dryRunButton = view.FindControl<Button>("RunLiveCleanWithSameQueueButton")!;

            backupGroup.IsVisible.ShouldBeTrue();
            altGroup.IsVisible.ShouldBeFalse();
            dryRunButton.IsVisible.ShouldBeFalse();
            undoButton.IsEffectivelyEnabled.ShouldBeTrue();
            openBackupButton.IsEffectivelyEnabled.ShouldBeTrue();
            ToolTip.GetShowOnDisabled(undoButton).ShouldBeTrue();
            ToolTip.GetShowOnDisabled(openBackupButton).ShouldBeTrue();

            await vm.UndoWholeRunCommand.ExecuteAsync(null);
            FlushLayout(window);
            modalStates.ShouldBe([true, false]);
            await backupService.Received(1).RestoreRunAsync(backupDir, dataDir, Arg.Any<BackupRestoreConfirmationOptions?>(), null, Arg.Any<CancellationToken>());

            // Delete backup directory and re-verify -> both disable with "Backup no longer exists" tooltip
            Directory.Delete(backupDir, recursive: true);
            await vm.RefreshActionAvailabilityAsync(ct);
            FlushLayout(window);

            undoButton.IsEffectivelyEnabled.ShouldBeFalse();
            openBackupButton.IsEffectivelyEnabled.ShouldBeFalse();
            ((string?)ToolTip.GetTip(undoButton)).ShouldBe(HistoricalReportActionAvailability.BackupMissingReason);
            ((string?)ToolTip.GetTip(openBackupButton)).ShouldBe(HistoricalReportActionAvailability.BackupMissingReason);

            // 2. Alternate Output Directory + .zip -> Backup actions NEVER shown
            var altReport = CreateSampleReport(
                mode: CleaningMode.LiveClean,
                dataDirectory: dataDir,
                alternateOutputPath: archivePath,
                results: [CreatePluginResult("Present.esp", CleaningStatus.Cleaned, itm: 1, preCrc: 0x1, postCrc: 0x2)]);
            await vm.SetCompletedRunAsync(altReport, cancellationToken: ct);
            FlushLayout(window);

            backupGroup.IsVisible.ShouldBeFalse();
            altGroup.IsVisible.ShouldBeTrue();
            var openOutButton = view.FindControl<Button>("OpenOutputFolderButton")!;
            var revealZipButton = view.FindControl<Button>("RevealOutputArchiveButton")!;
            openOutButton.IsEffectivelyEnabled.ShouldBeTrue();
            revealZipButton.IsVisible.ShouldBeTrue();
            revealZipButton.IsEffectivelyEnabled.ShouldBeTrue();
            ToolTip.GetShowOnDisabled(openOutButton).ShouldBeTrue();
            ToolTip.GetShowOnDisabled(revealZipButton).ShouldBeTrue();

            File.Delete(archivePath);
            await vm.RefreshActionAvailabilityAsync(ct);
            FlushLayout(window);
            revealZipButton.IsEffectivelyEnabled.ShouldBeFalse();
            ((string?)ToolTip.GetTip(revealZipButton)).ShouldBe(HistoricalReportActionAvailability.OutputArchiveMissingReason);

            // 3. Dry Run with 1 present + 1 missing plugin -> Run Live Clean enabled + inline DryRunQueueNoticeBanner visible
            var dryReport = CreateSampleReport(
                mode: CleaningMode.DryRun,
                dataDirectory: dataDir,
                results:
                [
                    CreatePluginResult("Present.esp", CleaningStatus.WouldClean, itm: 2, preCrc: 0x1),
                    CreatePluginResult("Missing.esp", CleaningStatus.WouldClean, itm: 1, preCrc: 0x2)
                ]);
            await vm.SetCompletedRunAsync(dryReport, cancellationToken: ct);
            FlushLayout(window);

            dryRunButton.IsVisible.ShouldBeTrue();
            dryRunButton.IsEffectivelyEnabled.ShouldBeTrue();
            ToolTip.GetShowOnDisabled(dryRunButton).ShouldBeTrue();
            view.FindControl<Border>("DryRunQueueNoticeBanner")!.IsVisible.ShouldBeTrue();
            view.FindControl<TextBlock>("DryRunQueueNoticeText")!.Text!.ShouldContain("missing");
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task ReportView_ExportDropdownMenu_ExposesAllRequiredItemsAndExecutesExportsAndCopies()
    {
        var ct = TestContext.Current.CancellationToken;
        var copiedPayloads = new List<string>();
        var savedRequests = new List<ReportSaveFileRequest>();
        var exportDir = Path.Combine(_sandboxRoot, "Exports");
        Directory.CreateDirectory(exportDir);

        var interaction = Substitute.For<IReportInteractionService>();
        interaction.CopyTextAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                copiedPayloads.Add(call.ArgAt<string>(0));
                return Task.FromResult(true);
            });
        interaction.PickSaveFilePathAsync(Arg.Any<ReportSaveFileRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.ArgAt<ReportSaveFileRequest>(0);
                savedRequests.Add(req);
                return Task.FromResult<string?>(Path.Combine(exportDir, req.SuggestedFileName));
            });

        var vm = new ReportViewModel(interactionService: interaction);
        var report = CreateSampleReport(
            mode: CleaningMode.LiveClean,
            results:
            [
                CreatePluginResult("Eligible.esp", CleaningStatus.Cleaned, itm: 3, udr: 1, nav: 0, passes: 2, preCrc: 0x11223344, postCrc: 0x55667788)
            ]);
        await vm.SetCompletedRunAsync(report, cancellationToken: ct);

        var (window, view) = CreateHostWindow(vm);
        window.Show();
        try
        {
            FlushLayout(window);

            var exportButton = view.FindControl<Button>("ExportMenuButton")!;
            exportButton.IsEffectivelyEnabled.ShouldBeTrue();
            var flyout = exportButton.Flyout.ShouldBeOfType<MenuFlyout>();
            flyout.ShowAt(exportButton);
            FlushLayout(window);

            var items = flyout.Items.Cast<object>().ToList();
            items.Count.ShouldBe(8);
            items[4].ShouldBeOfType<Separator>();

            var menuItems = items.OfType<MenuItem>().ToList();
            menuItems.Select(static m => (string?)m.Header).ShouldBe(
            [
                "Export JSON…",
                "Export Plain Text (.txt)…",
                "Export Records CSV…",
                "Export LOOT YAML…",
                "Copy Plain-Text Summary",
                "Copy LOOT Masterlist YAML",
                "Copy LOOT Userlist YAML"
            ]);

            foreach (var item in menuItems)
            {
                item.Command.ShouldNotBeNull();
                item.Command!.CanExecute(item.CommandParameter).ShouldBeTrue();
                item.IsEffectivelyEnabled.ShouldBeTrue();
            }

            flyout.Hide();
            FlushLayout(window);

            // Execute exports & copies through the ViewModel commands bound to the menu items
            await vm.ExportJsonCommand.ExecuteAsync(null);
            await vm.ExportPlainTextCommand.ExecuteAsync(null);
            await vm.ExportRecordsCsvCommand.ExecuteAsync(null);
            await vm.ExportLootYamlCommand.ExecuteAsync(null);
            await vm.CopyPlainTextSummaryCommand.ExecuteAsync(null);
            await vm.CopyRunLootMasterlistYamlCommand.ExecuteAsync(null);
            await vm.CopyRunLootUserlistYamlCommand.ExecuteAsync(null);

            savedRequests.Select(static r => r.DefaultExtension).ShouldBe([".json", ".txt", ".csv", ".yaml"]);
            foreach (var req in savedRequests)
            {
                File.Exists(Path.Combine(exportDir, req.SuggestedFileName)).ShouldBeTrue();
            }

            copiedPayloads.Count.ShouldBe(3);
            copiedPayloads[0].ShouldContain("Eligible.esp");
            copiedPayloads[1].ShouldContain("<<: *quickClean");
            copiedPayloads[2].ShouldNotContain("<<: *quickClean");

            // Ineligible-only run -> LOOT YAML menu items disable with tooltip
            var ineligibleReport = CreateSampleReport(
                mode: CleaningMode.LiveClean,
                results: [CreatePluginResult("SkippedOnly.esp", CleaningStatus.Skipped, skipReason: "Skip List")]);
            await vm.SetCompletedRunAsync(ineligibleReport, cancellationToken: ct);
            flyout.ShowAt(exportButton);
            FlushLayout(window);

            var exportLootItem = menuItems.Single(static m => (string?)m.Header == "Export LOOT YAML…");
            exportLootItem.Command!.CanExecute(null).ShouldBeFalse();
            exportLootItem.IsEffectivelyEnabled.ShouldBeFalse();
            ToolTip.GetShowOnDisabled(exportLootItem).ShouldBeTrue();
            var lootTip = ((string?)ToolTip.GetTip(exportLootItem)).ShouldNotBeNull();
            lootTip.ShouldContain("eligible");
            flyout.Hide();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task ReportView_MasterDetailSummary_CopyLootYamlSplitButton_AndStrictlySubduedLootReferenceBlock()
    {
        var ct = TestContext.Current.CancellationToken;
        var copiedPayloads = new List<string>();
        var interaction = Substitute.For<IReportInteractionService>();
        interaction.CopyTextAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                copiedPayloads.Add(call.ArgAt<string>(0));
                return Task.FromResult(true);
            });

        var vm = new ReportViewModel(interactionService: interaction);
        var comparison = new LootCleaningComparison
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
        };

        var report = CreateSampleReport(
            mode: CleaningMode.LiveClean,
            results:
            [
                CreatePluginResult(
                    "Z_Master.esm",
                    CleaningStatus.Cleaned,
                    itm: 5,
                    udr: 1,
                    nav: 0,
                    passes: 2,
                    preCrc: 0xAABBCCDD,
                    postCrc: 0x11223344,
                    lootStatus: LootCleaningStatus.KnownDirty,
                    lootComparison: comparison),
                CreatePluginResult(
                    "A_Skipped.esp",
                    CleaningStatus.Skipped,
                    skipReason: "Bundled Skip List")
            ]);

        await vm.SetCompletedRunAsync(report, cancellationToken: ct);

        var app = Application.Current!;
        var originalVariant = app.RequestedThemeVariant;
        var (window, view) = CreateHostWindow(vm);
        window.Show();
        try
        {
            FlushLayout(window);

            // Virtualized topological master list preserves execution order Z_Master.esm -> A_Skipped.esp
            var pluginsList = view.FindControl<ListBox>("PluginsListBox")!;
            pluginsList.ItemsPanelRoot.ShouldBeOfType<VirtualizingStackPanel>();
            vm.VisiblePlugins.Select(static p => p.FileName).ShouldBe(["Z_Master.esm", "A_Skipped.esp"]);

            // Summary authoritative counts & monospace CRCs
            view.FindControl<TextBlock>("PluginItmCountText")!.Text.ShouldBe("5");
            view.FindControl<TextBlock>("PluginUdrCountText")!.Text.ShouldBe("1");
            view.FindControl<SelectableTextBlock>("PluginPreCleanCrcText")!.Text.ShouldBe("0xAABBCCDD");
            view.FindControl<SelectableTextBlock>("PluginPostCleanCrcText")!.Text.ShouldBe("0x11223344");
            view.FindControl<SelectableTextBlock>("PluginPreCleanCrcText")!.Classes.Contains("tabular-mono").ShouldBeTrue();

            // Copy LOOT YAML ▾ split button: primary copies Masterlist PR, dropdown menu copies Userlist
            var primaryCopyButton = view.FindControl<Button>("CopyPluginLootMasterlistButton")!;
            var dropdownCopyButton = view.FindControl<Button>("CopyPluginLootYamlDropdownButton")!;
            primaryCopyButton.IsEffectivelyEnabled.ShouldBeTrue();
            dropdownCopyButton.IsEffectivelyEnabled.ShouldBeTrue();

            await vm.CopyPluginLootMasterlistYamlCommand.ExecuteAsync(vm.SelectedPlugin);
            await vm.CopyPluginLootUserlistYamlCommand.ExecuteAsync(vm.SelectedPlugin);
            copiedPayloads.Count.ShouldBe(2);
            copiedPayloads[0].ShouldContain("<<: *quickClean");
            copiedPayloads[1].ShouldNotContain("<<: *quickClean");

            // Subdued LOOT Reference Block content + STRICT neutral/non-warning styling check across Light, Dark, HighContrast
            var lootBlock = view.FindControl<Border>("SubduedLootReferenceBlock")!;
            var lootChip = view.FindControl<LootStatusChip>("LootReferenceStatusChip")!;
            var noteBox = view.FindControl<Border>("LootCountDifferenceNoteBox")!;
            var noteText = view.FindControl<TextBlock>("LootCountDifferenceNoteText")!;
            var postCleanText = view.FindControl<TextBlock>("LootPostCleanVerificationText")!;
            var disclaimerText = view.FindControl<TextBlock>("LootReferenceDisclaimerText")!;

            lootChip.Tone.ShouldBe(SemanticBadgeTone.AdvisoryLoot);
            noteBox.IsVisible.ShouldBeTrue();
            noteText.Text!.ShouldContain("authoritative");
            postCleanText.Text!.ShouldContain("clean:");
            disclaimerText.Text!.ShouldContain("Advisory LOOT reference");

            ThemeVariant[] variants = [ThemeVariant.Light, ThemeVariant.Dark, FluentAvaloniaTheme.HighContrastTheme];
            foreach (var variant in variants)
            {
                app.RequestedThemeVariant = variant;
                FlushLayout(window);

                // NEVER warning or error icons anywhere inside SubduedLootReferenceBlock
                foreach (var icon in lootBlock.GetVisualDescendants().OfType<SymbolIcon>())
                {
                    icon.Symbol.ShouldNotBe(Symbol.Warning);
                    icon.Symbol.ShouldNotBe(Symbol.ErrorCircle);
                    AutomationProperties.GetAccessibilityView(icon).ShouldBe(AccessibilityView.Raw);
                }

                // Under Light & Dark themes, border/background/foreground MUST NOT match StatusWarning* or StatusError*
                if (variant != FluentAvaloniaTheme.HighContrastTheme)
                {
                    var warnBg = GetBrushColor(window, "StatusWarningBackgroundBrush", variant);
                    var warnBorder = GetBrushColor(window, "StatusWarningBorderBrush", variant);
                    var warnFg = GetBrushColor(window, "StatusWarningForegroundBrush", variant);
                    var errBg = GetBrushColor(window, "StatusErrorBackgroundBrush", variant);
                    var errBorder = GetBrushColor(window, "StatusErrorBorderBrush", variant);
                    var errFg = GetBrushColor(window, "StatusErrorForegroundBrush", variant);

                    var blockBorderColor = (lootBlock.BorderBrush as ISolidColorBrush)?.Color;
                    var noteBorderColor = (noteBox.BorderBrush as ISolidColorBrush)?.Color;
                    var noteBgColor = (noteBox.Background as ISolidColorBrush)?.Color;
                    var noteFgColor = (noteText.Foreground as ISolidColorBrush)?.Color;

                    blockBorderColor.ShouldNotBe(warnBorder);
                    blockBorderColor.ShouldNotBe(errBorder);
                    noteBorderColor.ShouldNotBe(warnBorder);
                    noteBorderColor.ShouldNotBe(errBorder);
                    noteBgColor.ShouldNotBe(warnBg);
                    noteBgColor.ShouldNotBe(errBg);
                    noteFgColor.ShouldNotBe(warnFg);
                    noteFgColor.ShouldNotBe(errFg);
                }
            }

            // Select ineligible Skipped plugin -> Copy LOOT YAML split button disables with tooltip
            vm.SelectedPlugin = vm.AllPlugins[1];
            FlushLayout(window);

            primaryCopyButton.IsEffectivelyEnabled.ShouldBeFalse();
            dropdownCopyButton.IsEffectivelyEnabled.ShouldBeFalse();
            ToolTip.GetShowOnDisabled(primaryCopyButton).ShouldBeTrue();
            ToolTip.GetShowOnDisabled(dropdownCopyButton).ShouldBeTrue();
            ((string?)ToolTip.GetTip(primaryCopyButton)).ShouldNotBeNullOrWhiteSpace();

            // Plugin filter with 0 matches shows NoPluginFilterMatchesStateView
            vm.SetPluginFilterCommand.Execute(ReportPluginFilterKind.Warnings);
            FlushLayout(window);
            view.FindControl<EmptyStateView>("NoPluginFilterMatchesStateView")!.IsVisible.ShouldBeTrue();
        }
        finally
        {
            app.RequestedThemeVariant = originalVariant;
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task ReportView_RecordsDataGrid_CtrlFFocus_Filters_CtrlCAndContextMenuCopyFormId_AndWarningsTab()
    {
        var ct = TestContext.Current.CancellationToken;
        var copiedFormIds = new List<string>();
        var interaction = Substitute.For<IReportInteractionService>();
        interaction.CopyTextAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                copiedFormIds.Add(call.ArgAt<string>(0));
                return Task.FromResult(true);
            });

        var skyrim = PluginKey.Parse("Skyrim.esm");
        var mod = PluginKey.Parse("ComplexMod.esp");
        var itmRec = new RecordIdentity(skyrim, 0x00012345, "REFR", "WhiterunTree01");
        var udrRec = new RecordIdentity(skyrim, 0x00023456, "REFR", "BanditBarrel");
        var navRec = new RecordIdentity(mod, 0x00034567, "NAVM", "DungeonNavmesh");
        var locRec = new RecordIdentity(skyrim, 0x00045678, "REFR", "LocalizedMarker");
        var unknownRec = new RecordIdentity(skyrim, 0x00056789, "WEAP", "CustomBlade");

        var vm = new ReportViewModel(interactionService: interaction);
        var report = CreateSampleReport(
            mode: CleaningMode.LiveClean,
            results:
            [
                CreatePluginResult(
                    "ComplexMod.esp",
                    CleaningStatus.Cleaned,
                    itm: 1,
                    udr: 1,
                    nav: 1,
                    passes: 2,
                    preCrc: 0x10101010,
                    postCrc: 0x20202020,
                    findings:
                    [
                        new CleaningFinding(CleaningFindingCategory.Itm, 1, itmRec, CleaningFindingAction.Removed, "Identical to Skyrim.esm"),
                        new CleaningFinding(CleaningFindingCategory.Udr, 1, udrRec, CleaningFindingAction.UndeletedAndDisabled, "Z set to -30000"),
                        new CleaningFinding(CleaningFindingCategory.DeletedNavmesh, 1, navRec, CleaningFindingAction.Reported, "Manual review needed")
                    ],
                    warnings:
                    [
                        new CleaningWarning(CleaningWarningCategory.DeletedNavmesh, "Deleted navmesh detected", navRec, PassNumber: 1),
                        new CleaningWarning(CleaningWarningCategory.LocalizedMapMarkerSkipped, "Skipped localized REFR.FULL UDR", locRec, PassNumber: 1),
                        new CleaningWarning(CleaningWarningCategory.UnknownSubrecordPreserved, "Preserved unknown subrecord XFOO", unknownRec, PassNumber: 2)
                    ])
            ],
            runWarnings:
            [
                new CleaningWarning(CleaningWarningCategory.General, "Backup retention pruned 1 old run.")
            ]);

        await vm.SetCompletedRunAsync(report, cancellationToken: ct);

        var (window, view) = CreateHostWindow(vm);
        window.Show();
        try
        {
            FlushLayout(window);

            // Start on Summary tab -> RequestFocusRecordsSearch (Ctrl+F) switches to Records tab and focuses RecordsSearchBox
            vm.SelectedDetailTab.ShouldBe(ReportDetailTab.Summary);
            vm.RequestFocusRecordsSearch();
            FlushLayout(window);

            vm.SelectedDetailTab.ShouldBe(ReportDetailTab.Records);
            var searchBox = view.FindControl<TextBox>("RecordsSearchBox")!;
            searchBox.IsFocused.ShouldBeTrue();

            var grid = view.FindControl<DataGrid>("RecordsDataGrid")!;
            grid.IsVisible.ShouldBeTrue();
            grid.IsReadOnly.ShouldBeTrue();
            grid.Columns.Count.ShouldBe(7);

            // Ctrl+C on RecordsDataGrid copies selected record FormID
            vm.SelectedRecord = vm.VisibleRecords[0];
            FlushLayout(window);
            var ctrlC = RaiseKeyDown(grid, Key.C, KeyModifiers.Control);
            await Task.Delay(20, ct);
            FlushLayout(window);

            ctrlC.Handled.ShouldBeTrue();
            copiedFormIds.ShouldBe(["00012345"]);

            // Shift+F10 opens row context menu with Copy FormID
            var shiftF10 = RaiseKeyDown(grid, Key.F10, KeyModifiers.Shift);
            FlushLayout(window);
            shiftF10.Handled.ShouldBeTrue();
            view.ActiveRecordContextMenu.ShouldNotBeNull();
            var contextItems = view.ActiveRecordContextMenu!.ItemsSource!.Cast<MenuItem>().ToList();
            contextItems.Single(static m => (string?)m.Header == "Copy FormID").IsEnabled.ShouldBeTrue();

            // Search filter + Esc clear
            vm.RecordsSearchText = "BanditBarrel";
            FlushLayout(window);
            vm.VisibleRecords.Select(static r => r.FormId).ShouldBe(["00023456"]);

            var esc = RaiseKeyDown(searchBox, Key.Escape, KeyModifiers.None);
            FlushLayout(window);
            esc.Handled.ShouldBeTrue();
            vm.RecordsSearchText.ShouldBeEmpty();
            vm.VisibleRecords.Count.ShouldBe(5);

            // Switch to Warnings tab -> shows Plugin warnings AND Run warnings, and header badge reflects combined count
            vm.SelectedDetailTab = ReportDetailTab.Warnings;
            FlushLayout(window);

            view.FindControl<StackPanel>("SelectedPluginWarningsSection")!.IsVisible.ShouldBeTrue();
            view.FindControl<StackPanel>("RunWarningsSection")!.IsVisible.ShouldBeTrue();
            vm.SelectedPluginWarnings.Count.ShouldBe(3);
            vm.RunWarnings.Count.ShouldBe(1);
            vm.SelectedOrRunWarningsCount.ShouldBe(4);
            view.FindControl<TextBlock>("WarningsTabCountText")!.Text.ShouldBe("4");

            await vm.CopyWarningFormIdCommand.ExecuteAsync(vm.SelectedPluginWarnings[0]);
            copiedFormIds.ShouldContain("00034567");

            // Run with a 0-warning selected plugin + run-level warning still shows non-zero count on Warnings tab header
            var runOnlyWarningReport = CreateSampleReport(
                mode: CleaningMode.LiveClean,
                results:
                [
                    CreatePluginResult("CleanPlugin.esp", CleaningStatus.AlreadyClean, preCrc: 0x11111111)
                ],
                runWarnings:
                [
                    new CleaningWarning(CleaningWarningCategory.General, "Backup retention pruned 1 old backup.")
                ]);
            await vm.SetCompletedRunAsync(runOnlyWarningReport, cancellationToken: ct);
            FlushLayout(window);

            vm.SelectedPlugin!.WarningCount.ShouldBe(0);
            vm.SelectedOrRunWarningsCount.ShouldBe(1);
            view.FindControl<TextBlock>("WarningsTabCountText")!.Text.ShouldBe("1");
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task ReportView_AndBackupRestoreDialogContent_RenderAcrossLightDarkHighContrast_AndPassAccessibilityAudit()
    {
        var ct = TestContext.Current.CancellationToken;
        var vm = new ReportViewModel();
        var skyrim = PluginKey.Parse("Skyrim.esm");
        var rec = new RecordIdentity(skyrim, 0x00054321, "REFR", "TestRef");
        var report = CreateSampleReport(
            mode: CleaningMode.LiveClean,
            results:
            [
                CreatePluginResult(
                    "AuditMod.esp",
                    CleaningStatus.Cleaned,
                    itm: 2,
                    udr: 1,
                    nav: 1,
                    passes: 2,
                    preCrc: 0x11111111,
                    postCrc: 0x22222222,
                    lootStatus: LootCleaningStatus.KnownDirty,
                    lootComparison: new LootCleaningComparison
                    {
                        PreCleanCrc32 = 0x11111111,
                        PostCleanCrc32 = 0x22222222,
                        PreCleanStatus = LootCleaningStatus.KnownDirty,
                        ExpectedItmCount = 1,
                        PostCleanStatus = LootCleaningStatus.KnownClean,
                        CountsDivergedFromLoot = true
                    },
                    findings: [new CleaningFinding(CleaningFindingCategory.Itm, 1, rec, CleaningFindingAction.Removed, "ITM")],
                    warnings: [new CleaningWarning(CleaningWarningCategory.DeletedNavmesh, "Deleted NAVM", rec, PassNumber: 1)])
            ],
            runWarnings: [new CleaningWarning(CleaningWarningCategory.General, "Run warning")],
            fatalError: null);

        await vm.SetCompletedRunAsync(report, cancellationToken: ct);

        // Also build BackupRestoreDialogContent with integrity failure + warning + master advisory
        var plan = new BackupRestorePlan(
            RunDirectoryPath: Path.Combine(_sandboxRoot, "Backups", "RunAudit"),
            Manifest: new BackupManifest
            {
                RunId = Guid.NewGuid(),
                CreatedAtUtc = DateTimeOffset.UtcNow,
                TargetGame = TargetGame.SkyrimSE,
                DataPath = @"C:\Old\Data",
                Plugins = []
            },
            ActiveDataDirectory: @"C:\New\Data",
            IsDataPathMismatch: true,
            Items:
            [
                new BackupRestorePlanItem(
                    new BackupPluginEntry
                    {
                        PluginFileName = "AuditMod.esp",
                        PreCleanCrc32 = 0x11111111,
                        PostCleanCrc32 = 0x22222222,
                        PreCleanFileSize = 100,
                        PostCleanFileSize = 90
                    },
                    @"C:\Backups\AuditMod.esp",
                    @"C:\New\Data\AuditMod.esp",
                    BackupIntegrityValid: true,
                    ActualBackupCrc32: 0x11111111,
                    DiskState: BackupDiskState.Crc32Drift,
                    CurrentDiskCrc32: 0x33333333,
                    Warnings: [new BackupRestoreWarning(BackupRestoreWarningKind.Crc32Drift, PluginKey.Parse("AuditMod.esp"), "CRC-32 drift detected.")])
            ],
            Warnings: [new BackupRestoreWarning(BackupRestoreWarningKind.DataPathMismatch, null, "Active Data path differs from Backup path.")],
            MasterDependentAdvisories: [new BackupMasterDependentAdvisory(PluginKey.Parse("AuditMod.esp"), [PluginKey.Parse("Child.esp")], "Dependent Child.esp was also cleaned.")]);

        var dialogPreviewContent = AvaloniaReportInteractionService.BuildBackupRestoreDialogContent(plan);
        var confirmOptions = AvaloniaReportInteractionService.BuildConfirmationOptionsForPlan(plan);
        confirmOptions.AllowDataPathMismatch.ShouldBeTrue();
        confirmOptions.AllowOverwriteDrifted.ShouldBeTrue();
        confirmOptions.AllowMissingTarget.ShouldBeFalse();

        var app = Application.Current!;
        var originalVariant = app.RequestedThemeVariant;

        var reportView = new ReportView { DataContext = vm };
        var window = new Window
        {
            Width = 1240,
            Height = 820,
            Content = new Grid
            {
                RowDefinitions = RowDefinitions.Parse("*,Auto"),
                Children = { reportView, dialogPreviewContent }
            }
        };
        Grid.SetRow(dialogPreviewContent, 1);

        window.Show();
        try
        {
            ThemeVariant[] variants = [ThemeVariant.Light, ThemeVariant.Dark, FluentAvaloniaTheme.HighContrastTheme];
            ReportDetailTab[] tabs = [ReportDetailTab.Summary, ReportDetailTab.Records, ReportDetailTab.Warnings];

            foreach (var variant in variants)
            {
                app.RequestedThemeVariant = variant;

                foreach (var tab in tabs)
                {
                    vm.SelectedDetailTab = tab;
                    FlushLayout(window);

                    if (tab == ReportDetailTab.Records)
                    {
                        var grid = reportView.FindControl<DataGrid>("RecordsDataGrid")!;
                        foreach (var column in grid.Columns)
                        {
                            var headerControl = column.Header as Control;
                            headerControl.ShouldNotBeNull();
                            AutomationProperties.GetName(headerControl!).ShouldNotBeNullOrWhiteSpace();
                        }
                    }

                    AssertVisualTreeAccessibility(reportView);
                    AssertVisualTreeAccessibility(dialogPreviewContent);
                }
            }
        }
        finally
        {
            app.RequestedThemeVariant = originalVariant;
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    private static (Window Window, ReportView View) CreateHostWindow(ReportViewModel vm)
    {
        var view = new ReportView { DataContext = vm };
        var window = new Window
        {
            Width = 1240,
            Height = 760,
            Content = view
        };
        return (window, view);
    }

    private static void FlushLayout(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static KeyEventArgs RaiseKeyDown(Control target, Key key, KeyModifiers modifiers)
    {
        var args = new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = key,
            KeyModifiers = modifiers,
            Source = target
        };
        target.RaiseEvent(args);
        Dispatcher.UIThread.RunJobs();
        return args;
    }

    private static Color GetBrushColor(Window window, string resourceKey, ThemeVariant variant)
    {
        window.TryFindResource(resourceKey, variant, out var resource).ShouldBeTrue($"Missing resource '{resourceKey}' for {variant}.");
        return resource.ShouldBeAssignableTo<ISolidColorBrush>()!.Color;
    }

    private static void AssertVisualTreeAccessibility(Visual root)
    {
        foreach (var descendant in root.GetVisualDescendants())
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
                    (string.IsNullOrWhiteSpace(autoName) && labeledBy is null).ShouldBeFalse(
                        $"Icon-only {button.GetType().Name} '{button.Name ?? "(unnamed)"}' must expose AutomationProperties.Name or LabeledBy.");
                }
            }

            if (descendant is TextBox textBox && textBox.IsVisible)
            {
                var autoName = AutomationProperties.GetName(textBox);
                var labeledBy = AutomationProperties.GetLabeledBy(textBox);
                (string.IsNullOrWhiteSpace(autoName) && labeledBy is null).ShouldBeFalse(
                    $"TextBox '{textBox.Name ?? "(unnamed)"}' must expose AutomationProperties.Name or LabeledBy.");
            }
        }
    }

    private static ReportHistoryService CreateRealReportHistoryService(string root)
    {
        var appDir = Path.Combine(root, $"app_{Guid.NewGuid():N}");
        var cfgDir = Path.Combine(root, $"cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(cfgDir);

        var paths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = cfgDir,
            LocalAppDataDirectory = Path.Combine(root, "localappdata"),
            TempDirectory = Path.Combine(root, "temp")
        });

        return new ReportHistoryService(paths, new JsonReportFormatter(), Substitute.For<IBackupService>());
    }

    private static CleaningRunReport CreateSampleReport(
        CleaningMode mode = CleaningMode.LiveClean,
        TargetGame game = TargetGame.SkyrimSE,
        DateTimeOffset? completedAtUtc = null,
        string? dataDirectory = null,
        string? backupDirectory = null,
        string? alternateOutputPath = null,
        IReadOnlyList<PluginCleaningResult>? results = null,
        IReadOnlyList<CleaningWarning>? runWarnings = null,
        string? fatalError = null)
    {
        var completed = completedAtUtc ?? new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
        return new CleaningRunReport
        {
            RunId = Guid.NewGuid(),
            TargetGame = game,
            Mode = mode,
            StartedAtUtc = completed.AddSeconds(-3),
            CompletedAtUtc = completed,
            DataDirectory = dataDirectory ?? @"C:\Games\SkyrimSE\Data",
            BackupDirectory = backupDirectory,
            AlternateOutputPath = alternateOutputPath,
            Results = results ?? [],
            RunWarnings = runWarnings ?? [],
            FatalError = fatalError
        };
    }

    private static PluginCleaningResult CreatePluginResult(
        string fileName,
        CleaningStatus status,
        int itm = 0,
        int udr = 0,
        int nav = 0,
        int passes = 0,
        uint? preCrc = null,
        uint? postCrc = null,
        string? skipReason = null,
        string? errorMessage = null,
        LootCleaningStatus lootStatus = LootCleaningStatus.Unknown,
        LootCleaningComparison? lootComparison = null,
        IReadOnlyList<CleaningFinding>? findings = null,
        IReadOnlyList<CleaningWarning>? warnings = null)
    {
        return new PluginCleaningResult
        {
            Plugin = PluginKey.Parse(fileName),
            Status = status,
            ItmCount = itm,
            UdrCount = udr,
            DeletedNavmeshCount = nav,
            PassesExecuted = passes,
            Duration = TimeSpan.FromMilliseconds(420),
            PreCleanCrc32 = preCrc,
            PostCleanCrc32 = postCrc,
            SkipReason = skipReason,
            ErrorMessage = errorMessage,
            LootStatus = lootStatus,
            LootComparison = lootComparison,
            Findings = findings ?? [],
            Warnings = warnings ?? []
        };
    }
}
