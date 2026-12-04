using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Execution;
using AutoQACNative.App.ViewModels;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Logging;
using AutoQACNative.Core.Settings;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.ViewModels;

public sealed class LiveLogDrawerViewModelTests
{
    private sealed class ImmediateUiDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;

        public void Post(Action action, DispatcherPriority priority = default) => action();
    }

    private static (
        LiveLogDrawerViewModel Sut,
        LogRingBuffer RingBuffer,
        LogSinkHealthMonitor HealthMonitor,
        IAppPaths AppPaths,
        IPlatformShellService ShellService,
        IDiagnosticBundleService BundleService,
        InMemorySettingsService SettingsService,
        UiaAnnouncementService Uia) CreateSut(
            int ringBufferCapacity = LogRingBuffer.DefaultCapacity,
            AppSettings? initialSettings = null,
            bool withBundleService = true)
    {
        var ringBuffer = new LogRingBuffer(ringBufferCapacity);
        var healthMonitor = new LogSinkHealthMonitor();
        var appPaths = Substitute.For<IAppPaths>();
        appPaths.LogsDirectory.Returns(@"C:\AutoQACNative\Config\logs");
        var shellService = Substitute.For<IPlatformShellService>();
        var bundleService = Substitute.For<IDiagnosticBundleService>();
        var settingsService = new InMemorySettingsService(initialSettings);
        var uia = new UiaAnnouncementService();

        var sut = new LiveLogDrawerViewModel(
            ringBuffer,
            healthMonitor,
            appPaths,
            shellService,
            diagnosticBundleService: withBundleService ? bundleService : null,
            settingsService: settingsService,
            uiaAnnouncements: uia,
            uiDispatcher: new ImmediateUiDispatcher());

        return (sut, ringBuffer, healthMonitor, appPaths, shellService, bundleService, settingsService, uia);
    }

    [Fact]
    public void DefaultsToCollapsedWithNoUnreadBadgesAndReadyPreview()
    {
        var (sut, _, _, _, _, _, _, _) = CreateSut();
        using var _ = sut;

        sut.IsExpanded.ShouldBeFalse();
        sut.UnreadWarningCount.ShouldBe(0);
        sut.UnreadErrorCount.ShouldBe(0);
        sut.HasUnreadWarnings.ShouldBeFalse();
        sut.HasUnreadErrors.ShouldBeFalse();
        sut.LatestPreviewLine.ShouldBe("Ready");
        sut.SelectedLevelFilter.ShouldBe("All");
        sut.LevelFilterOptions.ShouldBe(["All", "Info+", "Warn+", "Error"]);
        sut.AutoScroll.ShouldBeTrue();
        sut.DrawerHeight.ShouldBe(UiPreferences.DefaultLogDrawerHeight);
        sut.ToggleButtonTooltip.ShouldContain("Ctrl+L");
    }

    [Fact]
    public void IncomingWarningsAndErrors_IncrementUnreadCountsWhileCollapsed_AndResetOnExpand()
    {
        var (sut, buffer, _, _, _, _, _, _) = CreateSut();
        using var _ = sut;
        var now = new DateTimeOffset(2026, 12, 3, 14, 5, 6, TimeSpan.Zero);

        buffer.Append(now, LogLevel.Information, "AutoQACNative.Engine", "Starting run");
        buffer.Append(now.AddSeconds(1), LogLevel.Warning, "AutoQACNative.Engine", "Deleted navmesh warning");
        buffer.Append(now.AddSeconds(2), LogLevel.Warning, "AutoQACNative.Engine", "Localized REFR.FULL skipped");
        buffer.Append(now.AddSeconds(3), LogLevel.Error, "AutoQACNative.Engine", "Failed to write plugin");
        buffer.Append(now.AddSeconds(4), LogLevel.Critical, "AutoQACNative.Host", "Fatal crash");

        sut.UnreadWarningCount.ShouldBe(2);
        sut.HasUnreadWarnings.ShouldBeTrue();
        sut.UnreadErrorCount.ShouldBe(2);
        sut.HasUnreadErrors.ShouldBeTrue();

        // Expanding resets unread counts.
        sut.ToggleExpandedCommand.Execute(null);
        sut.IsExpanded.ShouldBeTrue();
        sut.UnreadWarningCount.ShouldBe(0);
        sut.UnreadErrorCount.ShouldBe(0);
        sut.HasUnreadWarnings.ShouldBeFalse();
        sut.HasUnreadErrors.ShouldBeFalse();

        // While expanded, incoming Warn/Error entries must NOT accumulate unread counts.
        buffer.Append(now.AddSeconds(5), LogLevel.Warning, "AutoQACNative.Engine", "Warning while open");
        buffer.Append(now.AddSeconds(6), LogLevel.Error, "AutoQACNative.Engine", "Error while open");

        sut.UnreadWarningCount.ShouldBe(0);
        sut.UnreadErrorCount.ShouldBe(0);

        // After collapsing again, new Warn/Error entries resume counting.
        sut.ToggleExpandedCommand.Execute(null);
        sut.IsExpanded.ShouldBeFalse();
        buffer.Append(now.AddSeconds(7), LogLevel.Warning, "AutoQACNative.Engine", "Warning while collapsed again");
        sut.UnreadWarningCount.ShouldBe(1);
    }

    [Fact]
    public void LatestPreviewLine_TracksLatestSignificantEntry_IgnoringDebugAndTraceNoise_AndCollapsesNewlines()
    {
        var (sut, buffer, _, _, _, _, _, _) = CreateSut();
        using var _ = sut;
        var now = new DateTimeOffset(2026, 12, 3, 14, 5, 6, TimeSpan.Zero);

        buffer.Append(now, LogLevel.Debug, "AutoQACNative.Engine", "Per-record debug trace");
        sut.LatestPreviewLine.ShouldBe("Ready");

        buffer.Append(now.AddSeconds(1), LogLevel.Information, "AutoQACNative.Engine", "Cleaned Dawnguard.esm\r\nwith 12 ITMs");
        sut.LatestPreviewLine.ShouldContain("[INF]");
        sut.LatestPreviewLine.ShouldContain("Cleaned Dawnguard.esm with 12 ITMs");
        sut.LatestPreviewLine.ShouldNotContain("\n");
        sut.LatestPreviewLine.ShouldNotContain("\r");

        // Subsequent Debug/Trace entries must not overwrite the latest significant preview.
        buffer.Append(now.AddSeconds(2), LogLevel.Trace, "AutoQACNative.Engine", "Low-level trace");
        buffer.Append(now.AddSeconds(3), LogLevel.Debug, "AutoQACNative.Engine", "Removing record 00012345");
        sut.LatestPreviewLine.ShouldContain("Cleaned Dawnguard.esm with 12 ITMs");

        buffer.Append(now.AddSeconds(4), LogLevel.Warning, "AutoQACNative.Engine", "Deleted NAVM found");
        sut.LatestPreviewLine.ShouldContain("[WRN]");
        sut.LatestPreviewLine.ShouldContain("Deleted NAVM found");
    }

    [Fact]
    public void RingBufferCap_Enforces2000EntryFifoEvictionInFilteredEntriesWithoutFullReset()
    {
        var (sut, buffer, _, _, _, _, _, _) = CreateSut(ringBufferCapacity: LogRingBuffer.DefaultCapacity);
        using var _ = sut;
        var baseTime = new DateTimeOffset(2026, 12, 3, 14, 0, 0, TimeSpan.Zero);

        for (var i = 1; i <= 2_050; i++)
        {
            buffer.Append(baseTime.AddMilliseconds(i), LogLevel.Information, "AutoQACNative.Core.CleaningEngine", $"Log message #{i}");
        }

        sut.FilteredEntries.Count.ShouldBe(2_000);
        sut.FilteredEntries[0].Message.ShouldBe("Log message #51");
        sut.FilteredEntries[^1].Message.ShouldBe("Log message #2050");
        sut.FilteredEntries[^1].ShortCategory.ShouldBe("CleaningEngine");
        sut.FilteredEntries[^1].LevelTag.ShouldBe("INF");
    }

    [Fact]
    public void LevelFilter_FiltersAllInfoPlusWarnPlusAndErrorAccurately()
    {
        var (sut, buffer, _, _, _, _, _, _) = CreateSut();
        using var _ = sut;
        var now = new DateTimeOffset(2026, 12, 3, 14, 0, 0, TimeSpan.Zero);

        buffer.Append(now, LogLevel.Trace, "AutoQACNative.Core", "trace msg");
        buffer.Append(now.AddSeconds(1), LogLevel.Debug, "AutoQACNative.Core", "debug msg");
        buffer.Append(now.AddSeconds(2), LogLevel.Information, "AutoQACNative.Core", "info msg");
        buffer.Append(now.AddSeconds(3), LogLevel.Warning, "AutoQACNative.Core", "warn msg");
        buffer.Append(now.AddSeconds(4), LogLevel.Error, "AutoQACNative.Core", "error msg");
        buffer.Append(now.AddSeconds(5), LogLevel.Critical, "AutoQACNative.Core", "critical msg");

        sut.SelectedLevelFilter = "All";
        sut.FilteredEntries.Count.ShouldBe(6);

        sut.SelectedLevelFilter = "Info+";
        sut.FilteredEntries.Select(e => e.Message).ShouldBe(["info msg", "warn msg", "error msg", "critical msg"]);

        sut.SelectedLevelFilter = "Warn+";
        sut.FilteredEntries.Select(e => e.Message).ShouldBe(["warn msg", "error msg", "critical msg"]);

        sut.SelectedLevelFilter = "Error";
        sut.FilteredEntries.Select(e => e.Message).ShouldBe(["error msg", "critical msg"]);

        // New Debug entry arriving while Error filter is active must NOT appear in FilteredEntries.
        buffer.Append(now.AddSeconds(6), LogLevel.Debug, "AutoQACNative.Core", "ignored debug");
        sut.FilteredEntries.Count.ShouldBe(2);

        // New Error entry arriving while Error filter is active MUST appear incrementally.
        buffer.Append(now.AddSeconds(7), LogLevel.Error, "AutoQACNative.Core", "new error");
        sut.FilteredEntries.Count.ShouldBe(3);
        sut.FilteredEntries[^1].Message.ShouldBe("new error");
    }

    [Fact]
    public void SearchQuery_MatchesMessageCategoryAndException_AndFocusSearchHookRaisesEvent()
    {
        var (sut, buffer, _, _, _, _, _, _) = CreateSut();
        using var _ = sut;
        var now = new DateTimeOffset(2026, 12, 3, 14, 0, 0, TimeSpan.Zero);

        buffer.Append(now, LogLevel.Information, "AutoQACNative.Loot.LootMetadataService", "Loaded masterlist");
        buffer.Append(now.AddSeconds(1), LogLevel.Warning, "AutoQACNative.Core.Cleaner", "Dawnguard.esm had 3 ITMs");
        buffer.Append(now.AddSeconds(2), LogLevel.Error, "AutoQACNative.Core.Backup", "Backup failed", "System.IO.IOException: Disk full");

        sut.HasSearchQuery.ShouldBeFalse();

        // Match message
        sut.SearchQuery = "dawnguard";
        sut.HasSearchQuery.ShouldBeTrue();
        sut.FilteredEntries.Count.ShouldBe(1);
        sut.FilteredEntries[0].Message.ShouldContain("Dawnguard.esm");

        // Match category
        sut.SearchQuery = "LootMetadataService";
        sut.FilteredEntries.Count.ShouldBe(1);
        sut.FilteredEntries[0].Message.ShouldBe("Loaded masterlist");

        // Match exception
        sut.SearchQuery = "Disk full";
        sut.FilteredEntries.Count.ShouldBe(1);
        sut.FilteredEntries[0].Message.ShouldBe("Backup failed");

        // Clear search restores all entries
        sut.ClearSearchCommand.Execute(null);
        sut.SearchQuery.ShouldBeEmpty();
        sut.HasSearchQuery.ShouldBeFalse();
        sut.FilteredEntries.Count.ShouldBe(3);

        // FocusSearchRequested event fires on RequestFocusSearch()
        var focusRequests = 0;
        sut.FocusSearchRequested += (_, _) => focusRequests++;
        sut.RequestFocusSearch();
        focusRequests.ShouldBe(1);
    }

    [Fact]
    public void AutoScroll_PausesOnManualScrollUp_IgnoresExtentGrowth_AndResumesOnToggleOrScrollToBottom()
    {
        var (sut, buffer, _, _, _, _, _, _) = CreateSut();
        using var _ = sut;
        sut.IsExpanded = true;

        var scrollToBottomCount = 0;
        sut.ScrollToBottomRequested += (_, _) => scrollToBottomCount++;

        // Adding entry while expanded & AutoScroll=true requests scroll to bottom.
        buffer.Append(DateTimeOffset.UtcNow, LogLevel.Information, "AutoQACNative.Core", "Line 1");
        scrollToBottomCount.ShouldBe(1);
        sut.AutoScroll.ShouldBeTrue();

        // Extent growth alone (offsetDeltaY == 0) must NOT pause auto-scroll.
        sut.HandleViewportScrolled(offsetDeltaY: 0, offsetY: 180, viewportHeight: 200, extentHeight: 420);
        sut.AutoScroll.ShouldBeTrue();

        // Manual scroll-up away from bottom (offsetDeltaY < 0, distanceFromBottom > 4) pauses auto-scroll.
        sut.HandleViewportScrolled(offsetDeltaY: -40, offsetY: 140, viewportHeight: 200, extentHeight: 420);
        sut.AutoScroll.ShouldBeFalse();
        sut.IsAutoScrollPausedByUserScroll.ShouldBeTrue();

        // New entries while paused do NOT request scroll-to-bottom.
        buffer.Append(DateTimeOffset.UtcNow, LogLevel.Information, "AutoQACNative.Core", "Line 2");
        scrollToBottomCount.ShouldBe(1);

        // Scrolling manually back to the bottom resumes auto-scroll when it was auto-paused by scroll-up.
        sut.HandleViewportScrolled(offsetDeltaY: 80, offsetY: 220, viewportHeight: 200, extentHeight: 420);
        sut.AutoScroll.ShouldBeTrue();
        sut.IsAutoScrollPausedByUserScroll.ShouldBeFalse();

        // Explicit user uncheck of AutoScroll must NOT auto-resume on downward scroll.
        sut.AutoScroll = false;
        sut.IsAutoScrollPausedByUserScroll.ShouldBeFalse();
        sut.HandleViewportScrolled(offsetDeltaY: 20, offsetY: 220, viewportHeight: 200, extentHeight: 420);
        sut.AutoScroll.ShouldBeFalse();

        // Toggling AutoScroll back ON requests immediate scroll to bottom.
        sut.AutoScroll = true;
        scrollToBottomCount.ShouldBe(2);
    }

    [Fact]
    public async Task ClearCopyVisibleAndOpenLogsFolder_ExecuteCleanlyWithStatusFeedback()
    {
        var (sut, buffer, _, appPaths, shellService, _, _, uia) = CreateSut();
        using var _ = sut;

        string? copiedText = null;
        sut.ClipboardWriter = text =>
        {
            copiedText = text;
            return Task.CompletedTask;
        };

        // CopyVisible disabled when no entries are visible.
        sut.CopyVisibleCommand.CanExecute(null).ShouldBeFalse();

        var now = new DateTimeOffset(2026, 12, 3, 14, 10, 0, TimeSpan.Zero);
        buffer.Append(now, LogLevel.Information, "AutoQACNative.Core", "Info message");
        buffer.Append(now.AddSeconds(1), LogLevel.Warning, "AutoQACNative.Core", "Warn message");
        buffer.Append(now.AddSeconds(2), LogLevel.Error, "AutoQACNative.Core", "Error message", "System.Exception: boom");

        // Filter to Warn+ before Copy Visible -> copies ONLY visible entries.
        sut.SelectedLevelFilter = "Warn+";
        sut.CopyVisibleCommand.CanExecute(null).ShouldBeTrue();

        await sut.CopyVisibleCommand.ExecuteAsync(null);
        copiedText.ShouldNotBeNull();
        copiedText!.ShouldNotContain("Info message");
        copiedText.ShouldContain("[WRN]");
        copiedText.ShouldContain("Warn message");
        copiedText.ShouldContain("[ERR]");
        copiedText.ShouldContain("Error message");
        copiedText.ShouldContain("System.Exception: boom");
        sut.StatusFeedbackMessage.ShouldNotBeNullOrWhiteSpace();
        sut.StatusFeedbackMessage!.ShouldContain("2");
        sut.IsStatusFeedbackError.ShouldBeFalse();
        uia.CurrentPoliteText.ShouldNotBeNullOrWhiteSpace();

        // Open Logs Folder calls IPlatformShellService with LogsDirectory.
        sut.OpenLogsFolderCommand.Execute(null);
        shellService.Received(1).OpenFolder(appPaths.LogsDirectory);

        // Clear resets ring buffer, FilteredEntries, and unread counters.
        sut.UnreadWarningCount.ShouldBe(1);
        sut.UnreadErrorCount.ShouldBe(1);
        sut.ClearLogsCommand.Execute(null);
        buffer.Count.ShouldBe(0);
        sut.FilteredEntries.ShouldBeEmpty();
        sut.UnreadWarningCount.ShouldBe(0);
        sut.UnreadErrorCount.ShouldBe(0);
        sut.LatestPreviewLine.ShouldBe("Logs cleared");
        sut.CopyVisibleCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public async Task DrawerHeight_ClampsToBounds_AndCommitDrawerHeightPersistsToSettingsAndEmitsEvent()
    {
        var (sut, _, _, _, _, _, settings, _) = CreateSut();
        using var _ = sut;

        double? committedHeight = null;
        sut.DrawerHeightCommitted += (_, h) => committedHeight = h;

        sut.DrawerHeight = 50;
        sut.DrawerHeight.ShouldBe(UiPreferences.MinLogDrawerHeight);

        sut.DrawerHeight = 999;
        sut.DrawerHeight.ShouldBe(UiPreferences.MaxLogDrawerHeight);

        sut.DrawerHeight = double.NaN;
        sut.DrawerHeight.ShouldBe(UiPreferences.DefaultLogDrawerHeight);

        await sut.CommitDrawerHeightAsync(310, TestContext.Current.CancellationToken);
        sut.DrawerHeight.ShouldBe(310);
        committedHeight.ShouldBe(310);
        settings.Current.Ui.LogDrawerHeight.ShouldBe(310);

        await sut.CommitDrawerHeightAsync(900, TestContext.Current.CancellationToken);
        sut.DrawerHeight.ShouldBe(UiPreferences.MaxLogDrawerHeight);
        committedHeight.ShouldBe(UiPreferences.MaxLogDrawerHeight);
        settings.Current.Ui.LogDrawerHeight.ShouldBe(UiPreferences.MaxLogDrawerHeight);
    }

    [Fact]
    public void FileSinkDegraded_SurfacesNonFatalNoticeAndPoliteUiaAnnouncement()
    {
        var (sut, _, healthMonitor, _, _, _, _, uia) = CreateSut();
        using var _ = sut;

        sut.IsFileSinkDegraded.ShouldBeFalse();
        sut.FileSinkDegradedMessage.ShouldBeNull();

        healthMonitor.ReportFileSinkDegraded("Disk full on AppConfigRoot");

        sut.IsFileSinkDegraded.ShouldBeTrue();
        sut.FileSinkDegradedMessage.ShouldNotBeNullOrWhiteSpace();
        sut.FileSinkDegradedMessage!.ShouldContain("Disk full on AppConfigRoot");
        uia.CurrentPoliteText.ShouldNotBeNullOrWhiteSpace();
        uia.CurrentPoliteText!.ShouldContain("File logging degraded");
    }

    [Fact]
    public async Task ExportDiagnosticBundle_ShowsBundledFilesAndDefaultOnRedaction_AndExportsOnConfirm()
    {
        var (sut, _, _, _, shellService, bundleService, _, uia) = CreateSut();
        using var _ = sut;

        sut.UpdateDiagnosticContext(TargetGame.Fallout4);

        var preview = CreateSamplePreview(TargetGame.Fallout4, redactPaths: true);
        bundleService.PreviewBundleAsync(
                Arg.Is<DiagnosticBundleRequest>(r => r.TargetGame == TargetGame.Fallout4 && r.RedactPaths),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(preview));

        var exportedPath = @"C:\Exports\AutoQACNative_Diagnostics_2026-12-03_14-00-00.zip";
        bundleService.CreateBundleAsync(
                Arg.Is<DiagnosticBundleRequest>(r => r.TargetGame == TargetGame.Fallout4 && r.RedactPaths),
                exportedPath,
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new DiagnosticBundleResult(
                ArchiveFilePath: exportedPath,
                ArchiveSizeBytes: 24_576,
                TotalUncompressedBytes: 98_304,
                RedactPaths: true,
                ExceedsTargetSizeLimit: false,
                Entries:
                [
                    new DiagnosticBundleEntrySummary("diagnostics.json", DiagnosticBundleEntryKind.Metadata, 4096, true),
                    new DiagnosticBundleEntrySummary("logs/autoqac-20261203.log", DiagnosticBundleEntryKind.Log, 12288, true)
                ],
                Warnings: [])));

        DiagnosticBundleExportDialogViewModel? capturedDialog = null;
        string? capturedSuggestedName = null;

        sut.DiagnosticBundleConfirmationHandler = dialogVm =>
        {
            capturedDialog = dialogVm;
            return Task.FromResult(true);
        };
        sut.DiagnosticBundleSavePathPicker = suggestedName =>
        {
            capturedSuggestedName = suggestedName;
            return Task.FromResult<string?>(exportedPath);
        };

        await sut.ExportDiagnosticBundleCommand.ExecuteAsync(null);

        capturedDialog.ShouldNotBeNull();
        capturedDialog!.RedactPaths.ShouldBeTrue();
        capturedDialog.IsFileSinkDegraded.ShouldBeFalse();
        capturedDialog.BundledEntries.Select(e => e.ArchivePath).ShouldBe([
            "diagnostics.json",
            "logs/autoqac-20261203.log",
            "config/settings.json"
        ]);
        capturedDialog.ExcludedCategories.ShouldContain(c => c.Contains(".esm", StringComparison.OrdinalIgnoreCase));
        capturedDialog.PrivacyNotes.ShouldContain(n => n.Contains("enabled by default", StringComparison.OrdinalIgnoreCase));

        capturedSuggestedName.ShouldBe(preview.SuggestedArchiveFileName);

        await bundleService.Received(1).CreateBundleAsync(
            Arg.Is<DiagnosticBundleRequest>(r => r.TargetGame == TargetGame.Fallout4 && r.RedactPaths),
            exportedPath,
            Arg.Any<CancellationToken>());

        sut.LastExportedBundlePath.ShouldBe(exportedPath);
        sut.HasLastExportedBundle.ShouldBeTrue();
        sut.IsStatusFeedbackError.ShouldBeFalse();
        sut.StatusFeedbackMessage.ShouldNotBeNullOrWhiteSpace();
        sut.StatusFeedbackMessage!.ShouldContain("AutoQACNative_Diagnostics_2026-12-03_14-00-00.zip");
        uia.CurrentPoliteText.ShouldNotBeNullOrWhiteSpace();

        sut.RevealLastExportedBundleCommand.Execute(null);
        shellService.Received(1).RevealFileInExplorer(exportedPath);
    }

    [Fact]
    public async Task ExportDiagnosticBundle_AllowsOptingOutOfPrivacyRedaction_RefreshesPreviewAndExportsUnredacted()
    {
        var (sut, _, _, _, _, bundleService, _, _) = CreateSut();
        using var _ = sut;

        bundleService.PreviewBundleAsync(
                Arg.Is<DiagnosticBundleRequest>(r => r.RedactPaths),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(CreateSamplePreview(TargetGame.SkyrimSE, redactPaths: true)));

        bundleService.PreviewBundleAsync(
                Arg.Is<DiagnosticBundleRequest>(r => !r.RedactPaths),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(CreateSamplePreview(TargetGame.SkyrimSE, redactPaths: false)));

        var exportedPath = @"C:\Exports\unredacted.zip";
        bundleService.CreateBundleAsync(
                Arg.Is<DiagnosticBundleRequest>(r => !r.RedactPaths),
                exportedPath,
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new DiagnosticBundleResult(
                ArchiveFilePath: exportedPath,
                ArchiveSizeBytes: 10_240,
                TotalUncompressedBytes: 30_000,
                RedactPaths: false,
                ExceedsTargetSizeLimit: false,
                Entries: [new DiagnosticBundleEntrySummary("diagnostics.json", DiagnosticBundleEntryKind.Metadata, 2048, false)],
                Warnings: [])));

        DiagnosticBundleExportDialogViewModel? capturedDialog = null;
        sut.DiagnosticBundleConfirmationHandler = async dialogVm =>
        {
            capturedDialog = dialogVm;
            dialogVm.RedactPaths.ShouldBeTrue();
            dialogVm.RedactPaths = false;
            await dialogVm.RefreshPreviewAsync(TestContext.Current.CancellationToken);
            return true;
        };
        sut.DiagnosticBundleSavePathPicker = _ => Task.FromResult<string?>(exportedPath);

        await sut.ExportDiagnosticBundleCommand.ExecuteAsync(null);

        capturedDialog.ShouldNotBeNull();
        capturedDialog!.RedactPaths.ShouldBeFalse();
        capturedDialog.BundledEntries.ShouldAllBe(e => !e.IsRedacted);
        capturedDialog.PrivacyNotes.ShouldContain(n => n.Contains("disabled", StringComparison.OrdinalIgnoreCase));

        await bundleService.Received(1).CreateBundleAsync(
            Arg.Is<DiagnosticBundleRequest>(r => !r.RedactPaths),
            exportedPath,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExportDiagnosticBundle_WhenFileSinkDegraded_ShowsNonFatalNoticeAndStillAllowsExport()
    {
        var (sut, _, healthMonitor, _, _, bundleService, _, _) = CreateSut();
        using var _ = sut;

        healthMonitor.ReportFileSinkDegraded("Antivirus locked rolling log file");

        bundleService.PreviewBundleAsync(Arg.Any<DiagnosticBundleRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(CreateSamplePreview(TargetGame.SkyrimSE, redactPaths: true)));

        var exportedPath = @"C:\Exports\degraded.zip";
        bundleService.CreateBundleAsync(Arg.Any<DiagnosticBundleRequest>(), exportedPath, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new DiagnosticBundleResult(
                ArchiveFilePath: exportedPath,
                ArchiveSizeBytes: 8_192,
                TotalUncompressedBytes: 16_384,
                RedactPaths: true,
                ExceedsTargetSizeLimit: false,
                Entries: [new DiagnosticBundleEntrySummary("diagnostics.json", DiagnosticBundleEntryKind.Metadata, 2048, true)],
                Warnings: [])));

        DiagnosticBundleExportDialogViewModel? capturedDialog = null;
        sut.DiagnosticBundleConfirmationHandler = dialogVm =>
        {
            capturedDialog = dialogVm;
            return Task.FromResult(true);
        };
        sut.DiagnosticBundleSavePathPicker = _ => Task.FromResult<string?>(exportedPath);

        await sut.ExportDiagnosticBundleCommand.ExecuteAsync(null);

        capturedDialog.ShouldNotBeNull();
        capturedDialog!.IsFileSinkDegraded.ShouldBeTrue();
        capturedDialog.FileSinkDegradedNotice.ShouldNotBeNullOrWhiteSpace();
        capturedDialog.FileSinkDegradedNotice!.ShouldContain("Antivirus locked rolling log file");

        await bundleService.Received(1).CreateBundleAsync(
            Arg.Any<DiagnosticBundleRequest>(),
            exportedPath,
            Arg.Any<CancellationToken>());
        sut.IsStatusFeedbackError.ShouldBeFalse();
    }

    [Fact]
    public async Task ExportDiagnosticBundle_CancellingConfirmationOrPicker_DoesNotCreateArchive()
    {
        var (sut, _, _, _, _, bundleService, _, _) = CreateSut();
        using var _ = sut;

        bundleService.PreviewBundleAsync(Arg.Any<DiagnosticBundleRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(CreateSamplePreview(TargetGame.SkyrimSE, redactPaths: true)));

        // 1. User cancels confirmation dialog.
        sut.DiagnosticBundleConfirmationHandler = _ => Task.FromResult(false);
        sut.DiagnosticBundleSavePathPicker = _ => Task.FromResult<string?>(@"C:\Exports\should-not-write.zip");

        await sut.ExportDiagnosticBundleCommand.ExecuteAsync(null);
        await bundleService.DidNotReceive().CreateBundleAsync(Arg.Any<DiagnosticBundleRequest>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        sut.StatusFeedbackMessage.ShouldBeNull();

        // 2. User confirms dialog, then cancels save picker.
        sut.DiagnosticBundleConfirmationHandler = _ => Task.FromResult(true);
        sut.DiagnosticBundleSavePathPicker = _ => Task.FromResult<string?>(null);

        await sut.ExportDiagnosticBundleCommand.ExecuteAsync(null);
        await bundleService.DidNotReceive().CreateBundleAsync(Arg.Any<DiagnosticBundleRequest>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        sut.StatusFeedbackMessage.ShouldBeNull();
    }

    [Fact]
    public async Task ExportDiagnosticBundle_WhenCreationThrows_SurfacesErrorStatusWithoutCrashing()
    {
        var (sut, _, _, _, _, bundleService, _, uia) = CreateSut();
        using var _ = sut;

        bundleService.PreviewBundleAsync(Arg.Any<DiagnosticBundleRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(CreateSamplePreview(TargetGame.SkyrimSE, redactPaths: true)));

        bundleService.CreateBundleAsync(Arg.Any<DiagnosticBundleRequest>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<DiagnosticBundleResult>>(_ => throw new IOException("Target directory is read-only"));

        sut.DiagnosticBundleConfirmationHandler = _ => Task.FromResult(true);
        sut.DiagnosticBundleSavePathPicker = _ => Task.FromResult<string?>(@"C:\Exports\fail.zip");

        await sut.ExportDiagnosticBundleCommand.ExecuteAsync(null);

        sut.IsExportingDiagnosticBundle.ShouldBeFalse();
        sut.IsStatusFeedbackError.ShouldBeTrue();
        sut.StatusFeedbackMessage.ShouldNotBeNullOrWhiteSpace();
        sut.StatusFeedbackMessage!.ShouldContain("Target directory is read-only");
        uia.CurrentPoliteText.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ExportDiagnosticBundleCommand_DisabledWhenBundleServiceNotInjected()
    {
        var (sut, _, _, _, _, _, _, _) = CreateSut(withBundleService: false);
        using var _ = sut;

        sut.CanExportDiagnosticBundle.ShouldBeFalse();
        sut.ExportDiagnosticBundleCommand.CanExecute(null).ShouldBeFalse();
    }

    private static DiagnosticBundlePreview CreateSamplePreview(TargetGame game, bool redactPaths)
        => new(
            TargetGame: game,
            SuggestedArchiveFileName: "AutoQACNative_Diagnostics_2026-12-03_14-00-00.zip",
            RedactPaths: redactPaths,
            Entries:
            [
                new DiagnosticBundleEntryPreview("diagnostics.json", DiagnosticBundleEntryKind.Metadata, "App/runtime/environment metadata.", null, redactPaths),
                new DiagnosticBundleEntryPreview("logs/autoqac-20261203.log", DiagnosticBundleEntryKind.Log, "Recent application log file.", 12_288, redactPaths),
                new DiagnosticBundleEntryPreview("config/settings.json", DiagnosticBundleEntryKind.Config, "Application configuration file.", 2_048, redactPaths)
            ],
            PrivacyNotes: redactPaths
                ? [
                    "Privacy redaction is enabled by default: user paths and machine names are replaced with placeholders.",
                    "Plugin filenames (.esm, .esp, .esl) remain unredacted."
                  ]
                : [
                    "Privacy redaction is disabled by explicit opt-out: local file paths and machine names will be included verbatim.",
                    "Plugin filenames (.esm, .esp, .esl) remain unredacted."
                  ],
            ExcludedCategories:
            [
                "Plugin binaries (.esm, .esp, .esl)",
                "Localized string tables (.STRINGS, .DLSTRINGS, .ILSTRINGS)",
                "Backup files and Backup directories"
            ],
            ExcludesPluginBinariesAndBackups: true,
            LatestReportIncluded: false,
            LatestReportTruncated: false);
}
