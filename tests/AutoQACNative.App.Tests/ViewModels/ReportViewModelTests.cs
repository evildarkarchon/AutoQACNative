using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Loot;
using AutoQACNative.Core.Reporting;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using AutoQACNative.Core.Storage;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.ViewModels;

public sealed class ReportViewModelTests
{
    [Fact]
    public void SetCompletedRun_LiveClean_SetsTitleStatusKpiCountsAndTopologicalPluginOrder()
    {
        var sut = new ReportViewModel();
        var report = CreateSampleReport(
            mode: CleaningMode.LiveClean,
            results:
            [
                CreatePluginResult("MasterA.esm", CleaningStatus.Cleaned, itm: 4, udr: 1, nav: 0, passes: 2, preCrc: 0x11111111, postCrc: 0x22222222),
                CreatePluginResult("ChildB.esp", CleaningStatus.AlreadyClean, itm: 0, udr: 0, nav: 1, passes: 1, preCrc: 0x33333333, warnings:
                [
                    new CleaningWarning(CleaningWarningCategory.DeletedNavmesh, "Deleted navmesh detected.")
                ]),
                CreatePluginResult("SkippedC.esp", CleaningStatus.Skipped, skipReason: "Skip List"),
                CreatePluginResult("BrokenD.esp", CleaningStatus.Failed, errorMessage: "Header parse failed")
            ]);

        sut.SetCompletedRun(report);

        sut.HasContent.ShouldBeTrue();
        sut.ShowEmptyState.ShouldBeFalse();
        sut.ReportTitle.ShouldBe("Cleaning Report");
        sut.IsDryRun.ShouldBeFalse();
        sut.RunStatus.ShouldBe(CleaningStatus.Failed); // Failed plugin present
        sut.PrimaryCleanedKpiLabel.ShouldBe("Cleaned");
        sut.PrimaryCleanedKpiCount.ShouldBe(1);
        sut.TotalItms.ShouldBe(4);
        sut.TotalUdrs.ShouldBe(1);
        sut.TotalDeletedNavmeshes.ShouldBe(1);
        sut.SkippedOrFailedCount.ShouldBe(2);
        sut.TotalWarningCount.ShouldBe(1);

        // Topological execution order strictly preserved (not re-sorted alphabetically).
        sut.AllPlugins.Select(static p => p.FileName).ShouldBe(
            ["MasterA.esm", "ChildB.esp", "SkippedC.esp", "BrokenD.esp"]);
        sut.VisiblePlugins.Select(static p => p.FileName).ShouldBe(
            ["MasterA.esm", "ChildB.esp", "SkippedC.esp", "BrokenD.esp"]);
        sut.SelectedPlugin.ShouldNotBeNull();
        sut.SelectedPlugin!.FileName.ShouldBe("MasterA.esm");
    }

    [Fact]
    public void SetCompletedRun_DryRun_SetsDryRunTitleWouldCleanKpiAndStatus()
    {
        var sut = new ReportViewModel();
        var report = CreateSampleReport(
            mode: CleaningMode.DryRun,
            results:
            [
                CreatePluginResult("Zeta.esp", CleaningStatus.WouldClean, itm: 7, udr: 2, nav: 0, passes: 1, preCrc: 0xAABBCCDD),
                CreatePluginResult("Alpha.esp", CleaningStatus.AlreadyClean, itm: 0, udr: 0, nav: 0, passes: 1, preCrc: 0x55667788)
            ]);

        sut.SetCompletedRun(report);

        sut.ReportTitle.ShouldBe("Dry Run Report");
        sut.IsDryRun.ShouldBeTrue();
        sut.RunStatus.ShouldBe(CleaningStatus.WouldClean);
        sut.PrimaryCleanedKpiLabel.ShouldBe("Would Clean");
        sut.PrimaryCleanedKpiCount.ShouldBe(1);
        sut.TotalItms.ShouldBe(7);
        sut.TotalUdrs.ShouldBe(2);
        sut.SkippedOrFailedCount.ShouldBe(0);
        sut.VisiblePlugins.Select(static p => p.FileName).ShouldBe(["Zeta.esp", "Alpha.esp"]);
    }

    [Fact]
    public void PluginFilters_AllChangedWarningsFailedAndSkipped_FilterAndPreserveTopologicalOrder()
    {
        var sut = new ReportViewModel();
        var report = CreateSampleReport(
            mode: CleaningMode.LiveClean,
            results:
            [
                CreatePluginResult("Z_Master.esm", CleaningStatus.Cleaned, itm: 3, udr: 0, nav: 0, passes: 1, preCrc: 0x10000001, postCrc: 0x10000002),
                CreatePluginResult("A_Warn.esp", CleaningStatus.Cleaned, itm: 1, udr: 0, nav: 1, passes: 1, preCrc: 0x20000001, postCrc: 0x20000002, warnings:
                [
                    new CleaningWarning(CleaningWarningCategory.DeletedNavmesh, "Deleted NAVM")
                ]),
                CreatePluginResult("M_Clean.esp", CleaningStatus.AlreadyClean, preCrc: 0x30000001),
                CreatePluginResult("B_Skip.esp", CleaningStatus.Skipped, skipReason: "User Skip List"),
                CreatePluginResult("C_Fail.esp", CleaningStatus.Failed, errorMessage: "IO Error")
            ]);

        sut.SetCompletedRun(report);

        sut.AllPluginsCount.ShouldBe(5);
        sut.ChangedPluginsCount.ShouldBe(2);
        sut.WarningsPluginsCount.ShouldBe(1);
        sut.FailedAndSkippedPluginsCount.ShouldBe(2);

        sut.SetPluginFilterCommand.Execute(ReportPluginFilterKind.Changed);
        sut.IsChangedPluginsFilterSelected.ShouldBeTrue();
        sut.SelectedPluginFilter.ShouldBe(ReportPluginFilterLabels.Changed);
        sut.VisiblePlugins.Select(static p => p.FileName).ShouldBe(["Z_Master.esm", "A_Warn.esp"]);

        sut.SetPluginFilterByNameCommand.Execute("Warnings");
        sut.IsWarningsPluginsFilterSelected.ShouldBeTrue();
        sut.VisiblePlugins.Select(static p => p.FileName).ShouldBe(["A_Warn.esp"]);
        sut.SelectedPlugin!.FileName.ShouldBe("A_Warn.esp");

        sut.SetPluginFilterCommand.Execute(ReportPluginFilterKind.FailedAndSkipped);
        sut.IsFailedAndSkippedPluginsFilterSelected.ShouldBeTrue();
        sut.VisiblePlugins.Select(static p => p.FileName).ShouldBe(["B_Skip.esp", "C_Fail.esp"]);

        sut.SetPluginFilterCommand.Execute(ReportPluginFilterKind.All);
        sut.VisiblePlugins.Select(static p => p.FileName).ShouldBe(
            ["Z_Master.esm", "A_Warn.esp", "M_Clean.esp", "B_Skip.esp", "C_Fail.esp"]);
    }

    [Fact]
    public async Task SelectedPlugin_RecordsTab_FiltersByCategorySearchesTextAndCopiesFormId()
    {
        var interaction = Substitute.For<IReportInteractionService>();
        interaction.CopyTextAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        var uia = new UiaAnnouncementService();

        var sut = new ReportViewModel(
            uiaAnnouncementService: uia,
            interactionService: interaction);

        var skyrim = PluginKey.Parse("Skyrim.esm");
        var mod = PluginKey.Parse("RecordsMod.esp");

        var itmRec = new RecordIdentity(skyrim, 0x00012345, "REFR", "WhiterunTree01");
        var udrRec = new RecordIdentity(skyrim, 0x00023456, "REFR", "BanditCampBarrel");
        var navRec = new RecordIdentity(mod, 0x00034567, "NAVM", "DungeonNavmesh");
        var locRec = new RecordIdentity(skyrim, 0x00045678, "REFR", "LocalizedMarker");

        var report = CreateSampleReport(
            mode: CleaningMode.LiveClean,
            results:
            [
                CreatePluginResult(
                    "RecordsMod.esp",
                    CleaningStatus.Cleaned,
                    itm: 1,
                    udr: 1,
                    nav: 1,
                    passes: 2,
                    preCrc: 0x12345678,
                    postCrc: 0x87654321,
                    findings:
                    [
                        new CleaningFinding(CleaningFindingCategory.Itm, 1, itmRec, CleaningFindingAction.Removed, "Identical to Skyrim.esm"),
                        new CleaningFinding(CleaningFindingCategory.Udr, 1, udrRec, CleaningFindingAction.UndeletedAndDisabled, "Z set to -30000"),
                        new CleaningFinding(CleaningFindingCategory.DeletedNavmesh, 1, navRec, CleaningFindingAction.Reported, "Manual fix required")
                    ],
                    warnings:
                    [
                        new CleaningWarning(CleaningWarningCategory.DeletedNavmesh, "Deleted navmesh detected", navRec, PassNumber: 1),
                        new CleaningWarning(CleaningWarningCategory.LocalizedMapMarkerSkipped, "Skipped localized REFR.FULL UDR", locRec, PassNumber: 1)
                    ])
            ]);

        sut.SetCompletedRun(report);

        // DeletedNavmesh finding + matching DeletedNavmesh warning merge into one row; plus LocalizedMapMarkerSkipped => 4 rows total.
        sut.VisibleRecords.Count.ShouldBe(4);
        sut.AllRecordsCount.ShouldBe(4);
        sut.ItmRecordsCount.ShouldBe(1);
        sut.UdrRecordsCount.ShouldBe(1);
        sut.DeletedNavmeshRecordsCount.ShouldBe(1);
        sut.WarningRecordsCount.ShouldBe(2);

        // Category filters
        sut.SetRecordFilterCommand.Execute(ReportRecordFilterKind.Itm);
        sut.VisibleRecords.Select(static r => r.FormId).ShouldBe(["00012345"]);

        sut.SetRecordFilterByNameCommand.Execute("UDR");
        sut.VisibleRecords.Select(static r => r.FormId).ShouldBe(["00023456"]);

        sut.SetRecordFilterCommand.Execute(ReportRecordFilterKind.DeletedNavmesh);
        sut.VisibleRecords.Select(static r => r.FormId).ShouldBe(["00034567"]);

        sut.SetRecordFilterCommand.Execute(ReportRecordFilterKind.Warnings);
        sut.VisibleRecords.Select(static r => r.FormId).ShouldBe(["00034567", "00045678"]);

        sut.SetRecordFilterCommand.Execute(ReportRecordFilterKind.All);
        sut.VisibleRecords.Count.ShouldBe(4);

        // Search via RecordsSearchText (synced with SearchQuery for Ctrl+F / Esc)
        sut.RecordsSearchText = "BanditCamp";
        sut.SearchQuery.ShouldBe("BanditCamp");
        sut.VisibleRecords.Select(static r => r.FormId).ShouldBe(["00023456"]);

        sut.ClearSearch();
        sut.RecordsSearchText.ShouldBe(string.Empty);
        sut.VisibleRecords.Count.ShouldBe(4);

        // Ctrl+F hook switches to Records tab and raises FocusRecordsSearchRequested
        var focusRequested = false;
        sut.FocusRecordsSearchRequested += (_, _) => focusRequested = true;
        sut.SelectedDetailTab = ReportDetailTab.Summary;
        sut.RequestFocusRecordsSearch();
        focusRequested.ShouldBeTrue();
        sut.SelectedDetailTab.ShouldBe(ReportDetailTab.Records);
        sut.SelectedDetailTabIndex.ShouldBe(1);

        // Copy FormID from selected record and explicit row
        sut.SelectedRecord = sut.VisibleRecords[0];
        await sut.CopyRecordFormIdCommand.ExecuteAsync(null);
        await interaction.Received(1).CopyTextAsync("00012345", Arg.Any<CancellationToken>());
        uia.CurrentPoliteText.ShouldContain("00012345");

        await sut.CopyRecordFormIdCommand.ExecuteAsync(sut.VisibleRecords[1]);
        await interaction.Received(1).CopyTextAsync("00023456", Arg.Any<CancellationToken>());
    }

    [Fact]
    public void SelectedPlugin_SubduedLootReferenceAndWarningsTab_ExposeCalmFactualMetadataAndAllWarnings()
    {
        var sut = new ReportViewModel();
        var skyrim = PluginKey.Parse("Skyrim.esm");
        var record = new RecordIdentity(skyrim, 0x00099999, "WEAP", "ModSword");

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
                    "LootRefMod.esp",
                    CleaningStatus.Cleaned,
                    itm: 5,
                    udr: 1,
                    nav: 0,
                    passes: 2,
                    preCrc: 0xAABBCCDD,
                    postCrc: 0x11223344,
                    lootStatus: LootCleaningStatus.KnownDirty,
                    lootComparison: comparison,
                    warnings:
                    [
                        new CleaningWarning(CleaningWarningCategory.UnknownSubrecordPreserved, "Preserved unknown subrecord XFOO", record, PassNumber: 1),
                        new CleaningWarning(CleaningWarningCategory.RecordParseSkipped, "Isolated record parse skipped", record, PassNumber: 2)
                    ])
            ],
            runWarnings:
            [
                new CleaningWarning(CleaningWarningCategory.General, "Backup retention pruned 1 old backup.")
            ]);

        sut.SetCompletedRun(report);

        var lootRef = sut.SelectedPlugin!.LootReference;
        lootRef.PreCleanStatus.ShouldBe(LootCleaningStatus.KnownDirty);
        lootRef.PreCleanStatusLabel.ShouldBe("LOOT: Dirty");
        lootRef.IsPostCleanVerifiedClean.ShouldBeTrue();
        lootRef.PostCleanVerificationText.ShouldNotBeNull();
        lootRef.PostCleanVerificationText!.ShouldContain("clean:");
        lootRef.CountsDivergedFromLoot.ShouldBeTrue();
        lootRef.HasCountDifferenceNote.ShouldBeTrue();
        var note = lootRef.CountDifferenceNote.ShouldNotBeNull();
        note.ShouldContain("5 ITM");
        note.ShouldContain("3 ITM");
        note.ShouldContain("authoritative");
        note.ToUpperInvariant().ShouldNotContain("ERROR");
        note.ToUpperInvariant().ShouldNotContain("WARNING");

        // Warnings tab exposes selected plugin warnings and run warnings cleanly.
        sut.SelectedPluginWarnings.Count.ShouldBe(2);
        sut.SelectedPluginWarnings.Select(static w => w.Category).ShouldBe(
            [CleaningWarningCategory.UnknownSubrecordPreserved, CleaningWarningCategory.RecordParseSkipped]);
        sut.RunWarnings.Count.ShouldBe(1);
        sut.HasRunWarnings.ShouldBeTrue();
        sut.HasSelectedPluginWarnings.ShouldBeTrue();
        sut.SelectedOrRunWarningsCount.ShouldBe(3);
        sut.TotalWarningCount.ShouldBe(3);
    }

    [Fact]
    public void SelectedOrRunWarningsCount_IncludesRunWarningsWhenSelectedPluginHasZeroWarnings()
    {
        var sut = new ReportViewModel();
        var report = CreateSampleReport(
            mode: CleaningMode.LiveClean,
            results:
            [
                CreatePluginResult("CleanPlugin.esp", CleaningStatus.AlreadyClean, preCrc: 0x11111111),
                CreatePluginResult("WarnPlugin.esp", CleaningStatus.Cleaned, itm: 1, preCrc: 0x22222222, postCrc: 0x33333333, warnings:
                [
                    new CleaningWarning(CleaningWarningCategory.DeletedNavmesh, "Deleted NAVM")
                ])
            ],
            runWarnings:
            [
                new CleaningWarning(CleaningWarningCategory.General, "Backup retention pruned 1 old backup."),
                new CleaningWarning(CleaningWarningCategory.General, "Disk space approaching threshold.")
            ]);

        var changedProperties = new List<string?>();
        sut.PropertyChanged += (_, e) => changedProperties.Add(e.PropertyName);

        sut.SetCompletedRun(report);

        sut.SelectedPlugin!.FileName.ShouldBe("CleanPlugin.esp");
        sut.SelectedPlugin.WarningCount.ShouldBe(0);
        sut.SelectedPluginWarnings.Count.ShouldBe(0);
        sut.RunWarnings.Count.ShouldBe(2);
        sut.HasAnySelectedOrRunWarnings.ShouldBeTrue();
        sut.SelectedOrRunWarningsCount.ShouldBe(2);
        changedProperties.ShouldContain(nameof(ReportViewModel.SelectedOrRunWarningsCount));

        // Switching to a plugin with 1 warning updates SelectedOrRunWarningsCount to 1 + 2 = 3.
        changedProperties.Clear();
        sut.SelectedPlugin = sut.AllPlugins[1];
        sut.SelectedOrRunWarningsCount.ShouldBe(3);
        changedProperties.ShouldContain(nameof(ReportViewModel.SelectedOrRunWarningsCount));
    }

    [Fact]
    public async Task LoadHistoryAsync_LoadsUpToTenPersistedRunsSelectsNewestAndSwitchesHistoricalRun()
    {
        using var sandbox = new TempSandbox();
        var historyService = CreateRealReportHistoryService(sandbox.Root);
        var sut = new ReportViewModel(reportHistoryService: historyService);

        var olderReport = CreateSampleReport(
            mode: CleaningMode.DryRun,
            game: TargetGame.SkyrimSE,
            completedAtUtc: new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
            results:
            [
                CreatePluginResult("OlderDryRun.esp", CleaningStatus.WouldClean, itm: 9, udr: 0, preCrc: 0x11112222)
            ]);

        var newerReport = CreateSampleReport(
            mode: CleaningMode.LiveClean,
            game: TargetGame.SkyrimSE,
            completedAtUtc: new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero),
            results:
            [
                CreatePluginResult("NewerClean.esp", CleaningStatus.Cleaned, itm: 2, udr: 1, preCrc: 0x33334444, postCrc: 0x55556666)
            ]);

        var ct = TestContext.Current.CancellationToken;
        await historyService.PersistReportAsync(olderReport, cancellationToken: ct);
        await historyService.PersistReportAsync(newerReport, cancellationToken: ct);

        // Drop a corrupt JSON file to verify fail-open warning handling.
        var corruptPath = Path.Combine(historyService.GetReportsDirectory(TargetGame.SkyrimSE), "2026-12-03_corrupt.json");
        await File.WriteAllTextAsync(corruptPath, "{ not-valid-json", ct);

        await sut.LoadHistoryAsync(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", cancellationToken: ct);

        sut.RecentRuns.Count.ShouldBe(2);
        sut.RecentReportCount.ShouldBe(2);
        sut.HasRecentRuns.ShouldBeTrue();
        sut.HistoryWarningsCount.ShouldBe(1);
        sut.SelectedRecentRun.ShouldNotBeNull();
        sut.SelectedRecentRun!.RunId.ShouldBe(newerReport.RunId);
        sut.ReportTitle.ShouldBe("Cleaning Report");
        sut.VisiblePlugins.Select(static p => p.FileName).ShouldBe(["NewerClean.esp"]);

        // Switching to older historical run updates entire report state.
        sut.SelectedRecentRun = sut.RecentRuns[1];
        sut.ReportTitle.ShouldBe("Dry Run Report");
        sut.TotalItms.ShouldBe(9);
        sut.VisiblePlugins.Select(static p => p.FileName).ShouldBe(["OlderDryRun.esp"]);

        // Switching to Fallout 4 with no history shows empty state.
        await sut.LoadHistoryAsync(TargetGame.Fallout4, @"C:\Games\Fallout4\Data", cancellationToken: ct);
        sut.RecentRuns.ShouldBeEmpty();
        sut.HasContent.ShouldBeFalse();
        sut.ShowEmptyState.ShouldBeTrue();
    }

    [Fact]
    public async Task ClearHistoryCommand_RequiresConfirmationAndDeletesOnlyActiveGameReports()
    {
        var ct = TestContext.Current.CancellationToken;
        using var sandbox = new TempSandbox();
        var historyService = CreateRealReportHistoryService(sandbox.Root);
        var interaction = Substitute.For<IReportInteractionService>();
        var uia = new UiaAnnouncementService();

        var sut = new ReportViewModel(
            reportHistoryService: historyService,
            uiaAnnouncementService: uia,
            interactionService: interaction);

        await historyService.PersistReportAsync(CreateSampleReport(
            game: TargetGame.SkyrimSE,
            results: [CreatePluginResult("SkyrimMod.esp", CleaningStatus.Cleaned, itm: 1, preCrc: 0x1, postCrc: 0x2)]), cancellationToken: ct);
        await historyService.PersistReportAsync(CreateSampleReport(
            game: TargetGame.Fallout4,
            results: [CreatePluginResult("FalloutMod.esp", CleaningStatus.Cleaned, itm: 1, preCrc: 0x3, postCrc: 0x4)]), cancellationToken: ct);

        await sut.LoadHistoryAsync(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", cancellationToken: ct);
        sut.ClearHistoryCommand.CanExecute(null).ShouldBeTrue();

        // Cancel confirmation -> nothing deleted.
        interaction.ConfirmAsync(Arg.Any<ReportConfirmationRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(false));

        await sut.ClearHistoryCommand.ExecuteAsync(null);
        sut.RecentRuns.Count.ShouldBe(1);
        sut.HasContent.ShouldBeTrue();
        (await historyService.ListReportsAsync(TargetGame.SkyrimSE, ct)).Reports.Count.ShouldBe(1);

        // Active run locks ClearHistoryCommand.
        sut.UpdateRunState(isRunActive: true);
        sut.ClearHistoryCommand.CanExecute(null).ShouldBeFalse();
        sut.UpdateRunState(isRunActive: false);
        sut.ClearHistoryCommand.CanExecute(null).ShouldBeTrue();

        // Confirm -> deletes SkyrimSE history, leaves Fallout4 untouched.
        interaction.ConfirmAsync(Arg.Any<ReportConfirmationRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));

        await sut.ClearHistoryCommand.ExecuteAsync(null);
        sut.RecentRuns.ShouldBeEmpty();
        sut.RecentReportCount.ShouldBe(0);
        sut.HasContent.ShouldBeFalse();
        sut.ShowEmptyState.ShouldBeTrue();
        (await historyService.ListReportsAsync(TargetGame.SkyrimSE, ct)).Reports.ShouldBeEmpty();
        (await historyService.ListReportsAsync(TargetGame.Fallout4, ct)).Reports.Count.ShouldBe(1);
        uia.CurrentPoliteText.ShouldContain("Cleared");
    }

    [Fact]
    public async Task DynamicActions_InPlaceBackup_EnablesUndoAndOpenUntilBackupDeletedAndRestoresOnConfirmation()
    {
        var ct = TestContext.Current.CancellationToken;
        using var sandbox = new TempSandbox();
        var dataDir = Path.Combine(sandbox.Root, "Data");
        Directory.CreateDirectory(dataDir);

        var pluginPath = Path.Combine(dataDir, "HeroMod.esp");
        var preCleanBytes = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var postCleanBytes = new byte[] { 9, 9, 9, 9, 5, 6, 7, 8 };
        await File.WriteAllBytesAsync(pluginPath, preCleanBytes, ct);

        var hasher = new PluginCrc32Hasher();
        var preCrc = await hasher.ComputeCrc32Async(pluginPath, bypassCache: true, cancellationToken: ct);

        var paths = CreateAppPaths(sandbox.Root);
        var backupService = new BackupService(paths, hasher, SystemAtomicFileMover.Instance);
        var historyService = new ReportHistoryService(paths, new JsonReportFormatter(), backupService);
        var shell = Substitute.For<IPlatformShellService>();
        var interaction = Substitute.For<IReportInteractionService>();
        var uia = new UiaAnnouncementService();

        var runId = Guid.NewGuid();
        var session = backupService.BeginRunBackupSession(TargetGame.SkyrimSE, dataDir, runId);
        await session.CopyPluginForBackupAsync(PluginKey.Parse("HeroMod.esp"), pluginPath, preCrc, ct);
        await File.WriteAllBytesAsync(pluginPath, postCleanBytes, ct);
        var postCrc = await hasher.ComputeCrc32Async(pluginPath, bypassCache: true, cancellationToken: ct);

        await session.RecordCommittedPluginAsync(new BackupPluginEntry
        {
            PluginFileName = "HeroMod.esp",
            PreCleanCrc32 = preCrc,
            PostCleanCrc32 = postCrc,
            PreCleanFileSize = preCleanBytes.Length,
            PostCleanFileSize = postCleanBytes.Length,
            ItmRemoved = 2,
            UdrRepaired = 1
        }, ct);

        var report = CreateSampleReport(
            mode: CleaningMode.LiveClean,
            game: TargetGame.SkyrimSE,
            dataDirectory: dataDir,
            runId: runId,
            backupDirectory: session.RunDirectoryPath,
            results:
            [
                CreatePluginResult("HeroMod.esp", CleaningStatus.Cleaned, itm: 2, udr: 1, preCrc: preCrc, postCrc: postCrc)
            ]);

        await historyService.PersistReportAsync(report, new ReportHistoryPersistOptions { BackupRunId = runId }, ct);

        var sut = new ReportViewModel(
            reportHistoryService: historyService,
            backupService: backupService,
            platformShellService: shell,
            uiaAnnouncementService: uia,
            interactionService: interaction);

        await sut.LoadHistoryAsync(TargetGame.SkyrimSE, dataDir, cancellationToken: ct);

        sut.ShowBackupActions.ShouldBeTrue();
        sut.ShowAlternateOutputActions.ShouldBeFalse();
        sut.ShowDryRunActions.ShouldBeFalse();
        sut.UndoWholeRunCommand.CanExecute(null).ShouldBeTrue();
        sut.OpenBackupFolderCommand.CanExecute(null).ShouldBeTrue();

        sut.OpenBackupFolderCommand.Execute(null);
        shell.Received(1).OpenFolder(Arg.Is<string>(p => string.Equals(p, session.RunDirectoryPath, StringComparison.OrdinalIgnoreCase)));

        // Cancel restore confirmation -> file stays post-clean.
        interaction.ConfirmBackupRestoreAsync(Arg.Any<BackupRestorePlan>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BackupRestoreConfirmationOptions?>(null));

        await sut.UndoWholeRunCommand.ExecuteAsync(null);
        (await File.ReadAllBytesAsync(pluginPath, ct)).ShouldBe(postCleanBytes);

        // Confirm restore -> restores original pre-clean bytes and raises BackupRestored event.
        ReportBackupRestoredEventArgs? restoredArgs = null;
        sut.BackupRestored += (_, e) => restoredArgs = e;
        interaction.ConfirmBackupRestoreAsync(Arg.Any<BackupRestorePlan>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BackupRestoreConfirmationOptions?>(BackupRestoreConfirmationOptions.ConfirmAll));

        await sut.UndoWholeRunCommand.ExecuteAsync(null);
        (await File.ReadAllBytesAsync(pluginPath, ct)).ShouldBe(preCleanBytes);
        restoredArgs.ShouldNotBeNull();
        restoredArgs!.Result.RestoredCount.ShouldBe(1);
        uia.CurrentPoliteText.ShouldContain("Restored");

        // Delete the backup folder on disk and refresh -> buttons disable with explicit tooltip.
        Directory.Delete(session.RunDirectoryPath, recursive: true);
        await sut.RefreshActionAvailabilityAsync(ct);

        sut.ShowBackupActions.ShouldBeTrue();
        sut.UndoWholeRunCommand.CanExecute(null).ShouldBeFalse();
        sut.OpenBackupFolderCommand.CanExecute(null).ShouldBeFalse();
        sut.UndoWholeRunTooltip.ShouldContain("Backup no longer exists");
        sut.OpenBackupFolderTooltip.ShouldContain("Backup no longer exists");
    }

    [Fact]
    public async Task DynamicActions_AlternateOutputAndZip_EnableWhenPresentAndDisableWithTooltipWhenMissing()
    {
        var ct = TestContext.Current.CancellationToken;
        using var sandbox = new TempSandbox();
        var dataDir = Path.Combine(sandbox.Root, "Data");
        var outDir = Path.Combine(sandbox.Root, "AltOut");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(outDir);
        var zipPath = Path.Combine(outDir, "AutoQAC_SkyrimSE.zip");
        await File.WriteAllBytesAsync(zipPath, [0x50, 0x4B, 0x05, 0x06], ct);

        var historyService = CreateRealReportHistoryService(sandbox.Root);
        var shell = Substitute.For<IPlatformShellService>();

        var report = CreateSampleReport(
            mode: CleaningMode.LiveClean,
            game: TargetGame.SkyrimSE,
            dataDirectory: dataDir,
            alternateOutputPath: outDir,
            results:
            [
                CreatePluginResult("AltMod.esp", CleaningStatus.Cleaned, itm: 1, preCrc: 0x10, postCrc: 0x20)
            ]);

        await historyService.PersistReportAsync(report, new ReportHistoryPersistOptions { OutputArchivePath = zipPath }, ct);

        var sut = new ReportViewModel(
            reportHistoryService: historyService,
            platformShellService: shell);

        await sut.LoadHistoryAsync(TargetGame.SkyrimSE, dataDir, cancellationToken: ct);

        sut.ShowAlternateOutputActions.ShouldBeTrue();
        sut.ShowBackupActions.ShouldBeFalse();
        sut.ShowRevealOutputArchiveAction.ShouldBeTrue();
        sut.OpenOutputFolderCommand.CanExecute(null).ShouldBeTrue();
        sut.RevealOutputArchiveCommand.CanExecute(null).ShouldBeTrue();

        sut.OpenOutputFolderCommand.Execute(null);
        shell.Received(1).OpenFolder(Arg.Is<string>(p => string.Equals(p, outDir, StringComparison.OrdinalIgnoreCase)));

        sut.RevealOutputArchiveCommand.Execute(null);
        shell.Received(1).RevealFileInExplorer(Arg.Is<string>(p => string.Equals(p, zipPath, StringComparison.OrdinalIgnoreCase)));

        // Delete .zip only -> Reveal disables, Open Folder stays enabled.
        File.Delete(zipPath);
        await sut.RefreshActionAvailabilityAsync(ct);

        sut.OpenOutputFolderCommand.CanExecute(null).ShouldBeTrue();
        sut.RevealOutputArchiveCommand.CanExecute(null).ShouldBeFalse();
        sut.RevealOutputArchiveTooltip.ShouldContain("no longer exists");

        // Delete output folder -> Open Folder disables too.
        Directory.Delete(outDir, recursive: true);
        await sut.RefreshActionAvailabilityAsync(ct);

        sut.OpenOutputFolderCommand.CanExecute(null).ShouldBeFalse();
        sut.OpenOutputFolderTooltip.ShouldContain("no longer exists");
    }

    [Fact]
    public async Task DynamicActions_DryRun_SurfacesMissingPluginAndChangedDataNoticesAndRaisesLiveCleanEvent()
    {
        var ct = TestContext.Current.CancellationToken;
        using var sandbox = new TempSandbox();
        var originalDataDir = Path.Combine(sandbox.Root, "DataOld");
        var activeDataDir = Path.Combine(sandbox.Root, "DataNew");
        Directory.CreateDirectory(originalDataDir);
        Directory.CreateDirectory(activeDataDir);

        await File.WriteAllBytesAsync(Path.Combine(activeDataDir, "Present.esp"), [1, 2, 3], ct);

        var historyService = CreateRealReportHistoryService(sandbox.Root);
        var report = CreateSampleReport(
            mode: CleaningMode.DryRun,
            game: TargetGame.SkyrimSE,
            dataDirectory: originalDataDir,
            results:
            [
                CreatePluginResult("Present.esp", CleaningStatus.WouldClean, itm: 3, preCrc: 0x111),
                CreatePluginResult("Missing.esp", CleaningStatus.WouldClean, itm: 1, preCrc: 0x222)
            ]);

        await historyService.PersistReportAsync(report, cancellationToken: ct);

        var sut = new ReportViewModel(reportHistoryService: historyService);
        await sut.LoadHistoryAsync(TargetGame.SkyrimSE, activeDataDir, cancellationToken: ct);

        sut.ShowDryRunActions.ShouldBeTrue();
        sut.ShowBackupActions.ShouldBeFalse();
        sut.ShowAlternateOutputActions.ShouldBeFalse();
        sut.HasDryRunQueueNotice.ShouldBeTrue();
        sut.DryRunQueueNotice.ShouldNotBeNull();
        sut.DryRunQueueNotice!.ShouldContain("differs");
        sut.DryRunQueueNotice.ShouldContain("missing");
        sut.RunLiveCleanWithSameQueueCommand.CanExecute(null).ShouldBeTrue();

        DryRunLiveCleanRequestedEventArgs? requestedArgs = null;
        sut.RunLiveCleanWithSameQueueRequested += (_, e) => requestedArgs = e;

        sut.RunLiveCleanWithSameQueueCommand.Execute(null);
        requestedArgs.ShouldNotBeNull();
        requestedArgs!.AvailablePlugins.Select(static p => p.FileName).ShouldBe(["Present.esp"]);
        requestedArgs.MissingPlugins.Select(static p => p.FileName).ShouldBe(["Missing.esp"]);
        requestedArgs.IsDataDirectoryChanged.ShouldBeTrue();

        // Delete remaining plugin -> Run Live Clean disables with clear notice.
        File.Delete(Path.Combine(activeDataDir, "Present.esp"));
        await sut.RefreshActionAvailabilityAsync(ct);

        sut.RunLiveCleanWithSameQueueCommand.CanExecute(null).ShouldBeFalse();
        sut.DryRunQueueNotice!.ShouldContain("None of the originally queued Plugins");
    }

    [Fact]
    public async Task FullRunExportsAndCopyActions_WriteExpectedPayloadsAndCompactVsFullFormats()
    {
        var ct = TestContext.Current.CancellationToken;
        using var sandbox = new TempSandbox();
        var interaction = Substitute.For<IReportInteractionService>();
        var uia = new UiaAnnouncementService();

        var copiedTexts = new List<string>();
        interaction.CopyTextAsync(Arg.Do<string>(s => copiedTexts.Add(s)), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));

        var jsonPath = Path.Combine(sandbox.Root, "report.json");
        var txtPath = Path.Combine(sandbox.Root, "report.txt");
        var csvPath = Path.Combine(sandbox.Root, "records.csv");
        var yamlPath = Path.Combine(sandbox.Root, "loot.yaml");

        interaction.PickSaveFilePathAsync(Arg.Any<ReportSaveFileRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.Arg<ReportSaveFileRequest>();
                return Task.FromResult<string?>(req.DefaultExtension switch
                {
                    ".json" => jsonPath,
                    ".txt" => txtPath,
                    ".csv" => csvPath,
                    ".yaml" => yamlPath,
                    _ => null
                });
            });

        var skyrim = PluginKey.Parse("Skyrim.esm");
        var rec = new RecordIdentity(skyrim, 0x00012345, "REFR", "ExportedTree");
        var report = CreateSampleReport(
            mode: CleaningMode.LiveClean,
            results:
            [
                CreatePluginResult(
                    "ExportMod.esp",
                    CleaningStatus.Cleaned,
                    itm: 2,
                    udr: 1,
                    nav: 0,
                    passes: 2,
                    preCrc: 0x11223344,
                    postCrc: 0x55667788,
                    findings:
                    [
                        new CleaningFinding(CleaningFindingCategory.Itm, 1, rec, CleaningFindingAction.Removed, "Identical to master")
                    ])
            ]);

        var sut = new ReportViewModel(
            uiaAnnouncementService: uia,
            interactionService: interaction);
        sut.SetCompletedRun(report);

        sut.CanExportReport.ShouldBeTrue();
        sut.CanExportRunLootYaml.ShouldBeTrue();

        // 1. Export JSON (explicit unlimited export)
        await sut.ExportJsonCommand.ExecuteAsync(null);
        File.Exists(jsonPath).ShouldBeTrue();
        var jsonContent = await File.ReadAllTextAsync(jsonPath, ct);
        jsonContent.ShouldContain("\"schemaVersion\": 1");
        jsonContent.ShouldContain("ExportMod.esp");
        jsonContent.ShouldContain("ExportedTree");

        // 2. Export Plain Text (.txt) — Full mode includes affected records
        await sut.ExportPlainTextCommand.ExecuteAsync(null);
        File.Exists(txtPath).ShouldBeTrue();
        var txtContent = await File.ReadAllTextAsync(txtPath, ct);
        txtContent.ShouldContain("Affected Records");
        txtContent.ShouldContain("[REFR:00012345] ExportedTree");

        // 3. Export Records CSV — UTF-8 with BOM
        await sut.ExportRecordsCsvCommand.ExecuteAsync(null);
        File.Exists(csvPath).ShouldBeTrue();
        var csvBytes = await File.ReadAllBytesAsync(csvPath, ct);
        csvBytes[0].ShouldBe((byte)0xEF);
        csvBytes[1].ShouldBe((byte)0xBB);
        csvBytes[2].ShouldBe((byte)0xBF);
        var csvText = System.Text.Encoding.UTF8.GetString(csvBytes, 3, csvBytes.Length - 3);
        csvText.ShouldContain("Plugin,Status,Pass,Category,FormID,Signature,EditorID,Action,Detail");
        csvText.ShouldContain("00012345,REFR,ExportedTree");

        // 4. Export LOOT YAML — top-level plugins: wrapper
        await sut.ExportLootYamlCommand.ExecuteAsync(null);
        File.Exists(yamlPath).ShouldBeTrue();
        var yamlContent = await File.ReadAllTextAsync(yamlPath, ct);
        yamlContent.ShouldStartWith("plugins:\n");
        yamlContent.ShouldContain("<<: *quickClean");
        yamlContent.ShouldContain("0x11223344");
        yamlContent.ShouldContain("0x55667788");

        // 5. Copy Plain-Text Summary — Compact mode excludes Affected Records listing
        await sut.CopyPlainTextSummaryCommand.ExecuteAsync(null);
        copiedTexts[^1].ShouldContain("ExportMod.esp");
        copiedTexts[^1].ShouldNotContain("Affected Records");

        // 6. Copy LOOT Masterlist YAML (whole run, includes *quickClean)
        await sut.CopyRunLootMasterlistYamlCommand.ExecuteAsync(null);
        copiedTexts[^1].ShouldStartWith("plugins:\n");
        copiedTexts[^1].ShouldContain("<<: *quickClean");

        // 7. Copy LOOT Userlist YAML (whole run, omits prelude anchor)
        await sut.CopyRunLootUserlistYamlCommand.ExecuteAsync(null);
        copiedTexts[^1].ShouldStartWith("plugins:\n");
        copiedTexts[^1].ShouldNotContain("*quickClean");
        copiedTexts[^1].ShouldContain("0x11223344");
    }

    [Fact]
    public async Task PerPluginLootYamlAndCsvActions_EnforceEligibilityTooltipsAndSinglePluginFormat()
    {
        var ct = TestContext.Current.CancellationToken;
        using var sandbox = new TempSandbox();
        var interaction = Substitute.For<IReportInteractionService>();
        var copiedTexts = new List<string>();
        interaction.CopyTextAsync(Arg.Do<string>(s => copiedTexts.Add(s)), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));

        var pluginCsvPath = Path.Combine(sandbox.Root, "plugin.csv");
        interaction.PickSaveFilePathAsync(Arg.Any<ReportSaveFileRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>(pluginCsvPath));

        var skyrim = PluginKey.Parse("Skyrim.esm");
        var report = CreateSampleReport(
            mode: CleaningMode.LiveClean,
            results:
            [
                CreatePluginResult(
                    "Eligible.esp",
                    CleaningStatus.Cleaned,
                    itm: 1,
                    udr: 0,
                    preCrc: 0xAAAAAAAA,
                    postCrc: 0xBBBBBBBB,
                    findings:
                    [
                        new CleaningFinding(CleaningFindingCategory.Itm, 1, new RecordIdentity(skyrim, 0x00001000, "MISC", "Cup"), CleaningFindingAction.Removed)
                    ]),
                CreatePluginResult("SkippedMod.esp", CleaningStatus.Skipped, skipReason: "Skip List"),
                CreatePluginResult("FailedMod.esp", CleaningStatus.Failed, errorMessage: "Read failed"),
                CreatePluginResult("CancelledMod.esp", CleaningStatus.Cancelled),
                CreatePluginResult("NotRunMod.esp", CleaningStatus.NotRun)
            ]);

        var sut = new ReportViewModel(interactionService: interaction);
        sut.SetCompletedRun(report);

        // Eligible plugin: single-plugin snippet (starts with "- name:", not "plugins:")
        sut.SelectedPlugin!.FileName.ShouldBe("Eligible.esp");
        sut.CanCopySelectedPluginLootYaml.ShouldBeTrue();
        sut.CopyPluginLootMasterlistYamlCommand.CanExecute(null).ShouldBeTrue();
        sut.CopyPluginLootUserlistYamlCommand.CanExecute(null).ShouldBeTrue();
        sut.ExportPluginCsvCommand.CanExecute(null).ShouldBeTrue();

        await sut.CopyPluginLootMasterlistYamlCommand.ExecuteAsync(null);
        copiedTexts[^1].ShouldStartWith("- name: 'Eligible.esp'");
        copiedTexts[^1].ShouldContain("<<: *quickClean");

        await sut.CopyPluginLootUserlistYamlCommand.ExecuteAsync(null);
        copiedTexts[^1].ShouldStartWith("- name: 'Eligible.esp'");
        copiedTexts[^1].ShouldNotContain("*quickClean");

        await sut.ExportPluginCsvCommand.ExecuteAsync(null);
        var csvBytes = await File.ReadAllBytesAsync(pluginCsvPath, ct);
        csvBytes[0].ShouldBe((byte)0xEF);
        var csvText = System.Text.Encoding.UTF8.GetString(csvBytes, 3, csvBytes.Length - 3);
        csvText.ShouldContain("Eligible.esp");
        csvText.ShouldContain("00001000");

        // Ineligible statuses disable per-Plugin Copy LOOT YAML with explanatory tooltip.
        foreach (var plugin in sut.AllPlugins.Skip(1))
        {
            sut.SelectedPlugin = plugin;
            plugin.CanCopyLootYaml.ShouldBeFalse();
            plugin.CopyLootYamlTooltip.ShouldNotBeNullOrWhiteSpace();
            sut.CanCopySelectedPluginLootYaml.ShouldBeFalse();
            sut.CopyPluginLootMasterlistYamlCommand.CanExecute(null).ShouldBeFalse();
            sut.CopyPluginLootUserlistYamlCommand.CanExecute(null).ShouldBeFalse();
            sut.SelectedPluginLootYamlTooltip.ShouldBe(plugin.CopyLootYamlTooltip);
        }

        // Report with ONLY ineligible plugins disables whole-run LOOT YAML export/copy too.
        var allIneligibleReport = CreateSampleReport(
            mode: CleaningMode.DryRun,
            results:
            [
                CreatePluginResult("CleanDry.esp", CleaningStatus.AlreadyClean, preCrc: 0x12345678),
                CreatePluginResult("SkippedDry.esp", CleaningStatus.Skipped)
            ]);
        sut.SetCompletedRun(allIneligibleReport);

        sut.CanExportRunLootYaml.ShouldBeFalse();
        sut.ExportLootYamlCommand.CanExecute(null).ShouldBeFalse();
        sut.CopyRunLootMasterlistYamlCommand.CanExecute(null).ShouldBeFalse();
        sut.CopyRunLootUserlistYamlCommand.CanExecute(null).ShouldBeFalse();
        sut.RunLootYamlTooltip.ShouldContain("eligible");
    }

    [Fact]
    public async Task EdgeCases_CancelledSaveDialogTruncatedPersistedReportAndFailClosedClearHistory()
    {
        var ct = TestContext.Current.CancellationToken;
        using var sandbox = new TempSandbox();
        var historyService = CreateRealReportHistoryService(sandbox.Root);
        var interaction = Substitute.For<IReportInteractionService>();
        interaction.PickSaveFilePathAsync(Arg.Any<ReportSaveFileRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>(null));

        var report = CreateSampleReport(
            mode: CleaningMode.LiveClean,
            results: [CreatePluginResult("Truncated.esp", CleaningStatus.Cleaned, itm: 100, preCrc: 0x1, postCrc: 0x2)]);

        var persistedTruncated = new PersistedCleaningReport
        {
            FilePath = Path.Combine(sandbox.Root, "truncated.json"),
            FileName = "truncated.json",
            FileSizeBytes = 10_000_000,
            Document = new JsonCleaningReportDocument
            {
                Report = report,
                RecordsTruncated = true,
                TotalRecordCount = 50_000,
                IncludedRecordCount = 12_000
            }
        };

        var sut = new ReportViewModel(
            reportHistoryService: historyService,
            interactionService: interaction);
        sut.SetLatestReport(persistedTruncated);

        sut.RecordsTruncated.ShouldBeTrue();
        sut.RecordsTruncatedNotice.ShouldNotBeNull();
        sut.RecordsTruncatedNotice!.ShouldContain("12,000");
        sut.RecordsTruncatedNotice.ShouldContain("50,000");

        // Cancelling save picker leaves StatusMessage unset (no false export confirmation).
        await sut.ExportJsonCommand.ExecuteAsync(null);
        sut.StatusMessage.ShouldBeNull();

        // Fail-closed ClearHistory when InteractionService is null (never deletes without confirmation).
        await historyService.PersistReportAsync(report, cancellationToken: ct);
        await sut.LoadHistoryAsync(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", cancellationToken: ct);
        sut.InteractionService = null;
        await sut.ClearHistoryCommand.ExecuteAsync(null);
        (await historyService.ListReportsAsync(TargetGame.SkyrimSE, ct)).Reports.Count.ShouldBe(1);
    }

    [Fact]
    public async Task UndoWholeRunAsync_WhenCancelledOrFinallyRefreshFails_DoesNotFaultAndResetsRestoringFlag()
    {
        using var sandbox = new TempSandbox();
        var dataDir = Path.Combine(sandbox.Root, "Data");
        var backupDir = Path.Combine(sandbox.Root, "Backups", "Run1");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(backupDir);

        var historyService = Substitute.For<IReportHistoryService>();
        var backupService = Substitute.For<IBackupService>();
        var interaction = Substitute.For<IReportInteractionService>();

        var available = new HistoricalReportActionAvailability
        {
            HasBackup = true,
            CanUndoWholeRun = true,
            CanOpenBackupFolder = true,
            ResolvedBackupDirectory = backupDir,
            BackupRunId = Guid.NewGuid()
        };

        var verifyTokens = new List<CancellationToken>();
        var throwOnVerify = false;
        historyService.VerifyHistoricalActionsAsync(
                Arg.Any<PersistedCleaningReport>(),
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var token = call.ArgAt<CancellationToken>(3);
                verifyTokens.Add(token);
                token.ThrowIfCancellationRequested();
                if (throwOnVerify)
                {
                    throw new IOException("Transient backup manifest read error.");
                }

                return Task.FromResult(available);
            });

        var emptyPlan = new BackupRestorePlan(
            RunDirectoryPath: backupDir,
            Manifest: new BackupManifest
            {
                RunId = Guid.NewGuid(),
                CreatedAtUtc = DateTimeOffset.UtcNow,
                TargetGame = TargetGame.SkyrimSE,
                DataPath = dataDir,
                Plugins = []
            },
            ActiveDataDirectory: dataDir,
            IsDataPathMismatch: false,
            Items: [],
            Warnings: [],
            MasterDependentAdvisories: []);

        var planStartedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var capturedCommandToken = CancellationToken.None;
        backupService.PlanRunRestoreAsync(backupDir, dataDir, null, Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                capturedCommandToken = call.ArgAt<CancellationToken>(3);
                planStartedTcs.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, capturedCommandToken);
                return emptyPlan;
            });

        var sut = new ReportViewModel(
            reportHistoryService: historyService,
            backupService: backupService,
            interactionService: interaction);
        sut.UpdateContext(TargetGame.SkyrimSE, "Skyrim SE", dataDir);

        var report = CreateSampleReport(
            mode: CleaningMode.LiveClean,
            dataDirectory: dataDir,
            backupDirectory: backupDir,
            results: [CreatePluginResult("ModA.esp", CleaningStatus.Cleaned, itm: 1, preCrc: 0x1, postCrc: 0x2)]);
        await sut.SetCompletedRunAsync(report, cancellationToken: TestContext.Current.CancellationToken);

        verifyTokens.Clear();

        // 1. Cancellation during restore must NOT throw out of finally; finally must pass CancellationToken.None.
        var undoTask = sut.UndoWholeRunCommand.ExecuteAsync(null);
        await planStartedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        sut.UndoWholeRunCommand.Cancel();
        await undoTask;

        capturedCommandToken.IsCancellationRequested.ShouldBeTrue();
        sut.IsRestoringBackup.ShouldBeFalse();
        verifyTokens.Count.ShouldBe(1);
        verifyTokens[0].CanBeCanceled.ShouldBeFalse();

        // 2. Transient exception in finally refresh must be caught non-fatally and leave IsRestoringBackup false.
        backupService.PlanRunRestoreAsync(backupDir, dataDir, null, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(emptyPlan));
        interaction.ConfirmBackupRestoreAsync(emptyPlan, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BackupRestoreConfirmationOptions?>(null));
        throwOnVerify = true;
        sut.StatusMessage = null;

        await sut.UndoWholeRunCommand.ExecuteAsync(TestContext.Current.CancellationToken);
        sut.IsRestoringBackup.ShouldBeFalse();
        sut.StatusMessage.ShouldNotBeNull();
        sut.StatusMessage!.ShouldContain("Transient backup manifest read error");
    }

    [Fact]
    public async Task ShellLaunchCommandsAndClearHistory_OnFailureOrCancellation_SetStatusMessageAndAnnounceWithoutFaulting()
    {
        using var sandbox = new TempSandbox();
        var dataDir = Path.Combine(sandbox.Root, "Data");
        var backupDir = Path.Combine(sandbox.Root, "Backups", "Run1");
        var altOutDir = Path.Combine(sandbox.Root, "AltOutput");
        var archivePath = Path.Combine(altOutDir, "Cleaned.zip");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(backupDir);
        Directory.CreateDirectory(altOutDir);
        await File.WriteAllTextAsync(archivePath, "zip", TestContext.Current.CancellationToken);

        var shell = Substitute.For<IPlatformShellService>();
        shell.When(s => s.OpenFolder(Arg.Any<string>()))
            .Do(_ => throw new InvalidOperationException("Explorer launch blocked."));
        shell.When(s => s.RevealFileInExplorer(Arg.Any<string>()))
            .Do(_ => throw new InvalidOperationException("Shell reveal blocked."));

        var historyService = Substitute.For<IReportHistoryService>();
        var interaction = Substitute.For<IReportInteractionService>();
        var uia = new UiaAnnouncementService();

        var sut = new ReportViewModel(
            reportHistoryService: historyService,
            platformShellService: shell,
            uiaAnnouncementService: uia,
            interactionService: interaction);
        sut.UpdateContext(TargetGame.SkyrimSE, "Skyrim SE", dataDir);

        // 1. OpenBackupFolder failure -> updates StatusMessage + announces politely without throwing.
        historyService.VerifyHistoricalActionsAsync(
                Arg.Any<PersistedCleaningReport>(),
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new HistoricalReportActionAvailability
            {
                HasBackup = true,
                CanOpenBackupFolder = true,
                ResolvedBackupDirectory = backupDir
            }));

        await sut.SetCompletedRunAsync(
            CreateSampleReport(dataDirectory: dataDir, backupDirectory: backupDir, results: [CreatePluginResult("ModA.esp", CleaningStatus.Cleaned, itm: 1)]),
            cancellationToken: TestContext.Current.CancellationToken);

        sut.OpenBackupFolderCommand.Execute(null);
        sut.StatusMessage.ShouldNotBeNull();
        sut.StatusMessage!.ShouldContain("Explorer launch blocked");
        uia.CurrentPoliteText.ShouldBe(sut.StatusMessage);

        // 2. OpenOutputFolder & RevealOutputArchive failures -> update StatusMessage + announce politely without throwing.
        historyService.VerifyHistoricalActionsAsync(
                Arg.Any<PersistedCleaningReport>(),
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new HistoricalReportActionAvailability
            {
                HasAlternateOutput = true,
                CanOpenOutputFolder = true,
                CanRevealOutputArchive = true,
                ResolvedOutputDirectory = altOutDir,
                ResolvedOutputArchivePath = archivePath
            }));

        await sut.SetCompletedRunAsync(
            CreateSampleReport(dataDirectory: dataDir, alternateOutputPath: archivePath, results: [CreatePluginResult("ModA.esp", CleaningStatus.Cleaned, itm: 1)]),
            cancellationToken: TestContext.Current.CancellationToken);

        sut.OpenOutputFolderCommand.Execute(null);
        sut.StatusMessage!.ShouldContain("Alternate Output Directory");
        sut.StatusMessage.ShouldContain("Explorer launch blocked");
        uia.CurrentPoliteText.ShouldBe(sut.StatusMessage);

        sut.RevealOutputArchiveCommand.Execute(null);
        sut.StatusMessage!.ShouldContain("output archive");
        sut.StatusMessage.ShouldContain("Shell reveal blocked");
        uia.CurrentPoliteText.ShouldBe(sut.StatusMessage);

        // 3. ClearHistoryAsync failure & cancellation -> non-fatal, sets StatusMessage + announces on failure.
        var persistedReport = new PersistedCleaningReport
        {
            FilePath = Path.Combine(sandbox.Root, "r1.json"),
            FileName = "r1.json",
            FileSizeBytes = 128,
            Document = new JsonCleaningReportDocument
            {
                Report = CreateSampleReport(dataDirectory: dataDir, results: [CreatePluginResult("ModA.esp", CleaningStatus.Cleaned, itm: 1)])
            }
        };
        historyService.ListReportsAsync(TargetGame.SkyrimSE, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ReportHistoryListResult(TargetGame.SkyrimSE, sandbox.Root, [persistedReport], [])));
        await sut.LoadHistoryAsync(TargetGame.SkyrimSE, dataDir, cancellationToken: TestContext.Current.CancellationToken);

        // Cancellation during confirmation does not fault or overwrite StatusMessage.
        sut.StatusMessage = null;
        var confirmStartedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        interaction.ConfirmAsync(Arg.Any<ReportConfirmationRequest>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var token = call.ArgAt<CancellationToken>(1);
                confirmStartedTcs.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return true;
            });
        var cancelClearTask = sut.ClearHistoryCommand.ExecuteAsync(null);
        await confirmStartedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        sut.ClearHistoryCommand.Cancel();
        await cancelClearTask;
        sut.StatusMessage.ShouldBeNull();

        // Storage exception sets StatusMessage and announces politely without faulting.
        interaction.ConfirmAsync(Arg.Any<ReportConfirmationRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));
        historyService.ClearHistoryAsync(TargetGame.SkyrimSE, Arg.Any<CancellationToken>())
            .Returns<Task<ReportHistoryClearResult>>(_ => throw new IOException("Disk permission denied."));

        await sut.ClearHistoryCommand.ExecuteAsync(TestContext.Current.CancellationToken);
        sut.StatusMessage.ShouldNotBeNull();
        sut.StatusMessage!.ShouldContain("Failed to clear Report history");
        sut.StatusMessage.ShouldContain("Disk permission denied");
        uia.CurrentPoliteText.ShouldBe(sut.StatusMessage);
    }

    private static IAppPaths CreateAppPaths(string sandboxRoot)
        => AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = Path.Combine(sandboxRoot, "app"),
            CliConfigDir = Path.Combine(sandboxRoot, "cfg"),
            LocalAppDataDirectory = Path.Combine(sandboxRoot, "local"),
            TempDirectory = Path.Combine(sandboxRoot, "temp")
        });

    private static ReportHistoryService CreateRealReportHistoryService(string sandboxRoot, IBackupService? backupService = null)
    {
        var paths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = Path.Combine(sandboxRoot, "app"),
            CliConfigDir = Path.Combine(sandboxRoot, "cfg"),
            LocalAppDataDirectory = Path.Combine(sandboxRoot, "local"),
            TempDirectory = Path.Combine(sandboxRoot, "temp")
        });

        var effectiveBackup = backupService ?? new BackupService(paths, new PluginCrc32Hasher(), SystemAtomicFileMover.Instance);
        return new ReportHistoryService(paths, new JsonReportFormatter(), effectiveBackup);
    }

    private sealed class TempSandbox : IDisposable
    {
        public TempSandbox()
        {
            Root = Path.Combine(Path.GetTempPath(), $"AutoQACNative_ReportVmTests_{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    private static CleaningRunReport CreateSampleReport(
        CleaningMode mode = CleaningMode.LiveClean,
        TargetGame game = TargetGame.SkyrimSE,
        string dataDirectory = @"C:\Games\SkyrimSE\Data",
        Guid? runId = null,
        DateTimeOffset? completedAtUtc = null,
        bool wasCancelled = false,
        string? fatalError = null,
        string? backupDirectory = null,
        string? alternateOutputPath = null,
        IReadOnlyList<PluginCleaningResult>? results = null,
        IReadOnlyList<CleaningWarning>? runWarnings = null)
    {
        var completed = completedAtUtc ?? new DateTimeOffset(2026, 12, 3, 16, 0, 0, TimeSpan.Zero);
        return new CleaningRunReport
        {
            RunId = runId ?? Guid.NewGuid(),
            TargetGame = game,
            Mode = mode,
            DataDirectory = dataDirectory,
            StartedAtUtc = completed.AddSeconds(-4),
            CompletedAtUtc = completed,
            WasCancelled = wasCancelled,
            FatalError = fatalError,
            BackupDirectory = backupDirectory,
            AlternateOutputPath = alternateOutputPath,
            Results = results ?? Array.Empty<PluginCleaningResult>(),
            RunWarnings = runWarnings ?? Array.Empty<CleaningWarning>()
        };
    }

    private static PluginCleaningResult CreatePluginResult(
        string fileName,
        CleaningStatus status,
        int itm = 0,
        int udr = 0,
        int nav = 0,
        int passes = 1,
        uint? preCrc = null,
        uint? postCrc = null,
        LootCleaningStatus lootStatus = LootCleaningStatus.Unknown,
        LootCleaningComparison? lootComparison = null,
        string? skipReason = null,
        string? errorMessage = null,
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
            PreCleanCrc32 = preCrc,
            PostCleanCrc32 = postCrc,
            LootStatus = lootStatus,
            LootComparison = lootComparison,
            SkipReason = skipReason,
            ErrorMessage = errorMessage,
            Duration = TimeSpan.FromMilliseconds(250),
            Findings = findings ?? Array.Empty<CleaningFinding>(),
            Warnings = warnings ?? Array.Empty<CleaningWarning>()
        };
    }
}
