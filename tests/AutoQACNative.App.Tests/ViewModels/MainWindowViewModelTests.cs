using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Controls;
using AutoQACNative.App.Execution;
using AutoQACNative.App.Logging;
using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.App.Windowing;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.LoadOrder;
using AutoQACNative.Core.Logging;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using AutoQACNative.Core.SkipList;
using Avalonia.Threading;
using NSubstitute;
using Serilog.Events;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.ViewModels;

public sealed class MainWindowViewModelTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly InMemorySettingsService _settingsService = new();
    private readonly IGameDiscoveryService _discoveryService = Substitute.For<IGameDiscoveryService>();
    private readonly ISkipListService _skipListService = Substitute.For<ISkipListService>();
    private readonly ILootMetadataService _lootMetadataService = Substitute.For<ILootMetadataService>();
    private readonly IAlternateOutputService _alternateOutputService = Substitute.For<IAlternateOutputService>();
    private readonly IDiskSpaceProbe _diskSpaceProbe = Substitute.For<IDiskSpaceProbe>();
    private readonly IPlatformShellService _platformShell = Substitute.For<IPlatformShellService>();
    private readonly IGameRegistry _gameRegistry;
    private readonly ITargetGameDescriptor _skyrim;
    private readonly ITargetGameDescriptor _fallout4;

    public MainWindowViewModelTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"MainVM_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_sandboxRoot);

        _gameRegistry = ViewModelTestHarness.CreateGameRegistry(out _skyrim, out _fallout4);

        _discoveryService.ResolveEnvironment(TargetGame.SkyrimSE, Arg.Any<TargetGameSettings?>())
            .Returns(_ => ViewModelTestHarness.CreateEnvironment(TargetGame.SkyrimSE));
        _discoveryService.ResolveEnvironment(TargetGame.Fallout4, Arg.Any<TargetGameSettings?>())
            .Returns(_ => ViewModelTestHarness.CreateEnvironment(TargetGame.Fallout4, dataDirectory: @"D:\Games\Fallout4\Data"));

        _skipListService.CurrentDocument.Returns(UserSkipListDocument.Empty);
        _skipListService.GetHardBlockedMasters(TargetGame.SkyrimSE).Returns([PluginKey.Parse("Skyrim.esm")]);
        _skipListService.GetHardBlockedMasters(TargetGame.Fallout4).Returns([PluginKey.Parse("Fallout4.esm")]);
        _skipListService.GetBundledRules(Arg.Any<TargetGame>()).Returns(Array.Empty<BundledSkipRule>());
        _skipListService.LoadAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new SkipListLoadResult(true, UserSkipListDocument.Empty)));

        _alternateOutputService.ValidateOutputDirectory(Arg.Any<string>(), Arg.Any<string?>())
            .Returns(call => new AlternateOutputValidationResult(true, call.ArgAt<string?>(1)));
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    private MainWindowViewModel CreateSut(LaunchOptions? launchOptions = null)
        => new(
            _gameRegistry,
            _settingsService,
            launchOptions ?? LaunchOptions.Empty,
            _discoveryService,
            _skipListService,
            _lootMetadataService,
            _alternateOutputService,
            _diskSpaceProbe,
            _platformShell);

    [Fact]
    public void LaunchesOnCleanWithFiveCanonicalNavigationItemsAndCollapsedLogDrawer()
    {
        using var sut = CreateSut();

        sut.SelectedSection.ShouldBe(NavigationSection.Clean);
        sut.CurrentPageViewModel.ShouldBeSameAs(sut.CleanPage);
        sut.IsLogDrawerExpanded.ShouldBeFalse();
        sut.ApplicationTitle.ShouldBe("AutoQACNative");

        sut.NavigationItems.Select(static i => i.Section).ShouldBe(
        [
            NavigationSection.Clean,
            NavigationSection.Report,
            NavigationSection.Backups,
            NavigationSection.SkipList,
            NavigationSection.Settings
        ]);
        sut.NavigationItems.Select(static i => i.Label).ShouldBe(
            ["Clean", "Report", "Backups", "Skip List", "Settings"]);
        sut.NavigationItems.Select(static i => i.ShortcutHint).ShouldBe(
            ["Ctrl+1", "Ctrl+2", "Ctrl+3", "Ctrl+4", "Ctrl+5"]);

        sut.NavigateToSectionCommand.Execute(NavigationSection.Report);
        sut.CurrentPageViewModel.ShouldBeSameAs(sut.ReportPage);

        sut.NavigateToSectionCommand.Execute(NavigationSection.Backups);
        sut.CurrentPageViewModel.ShouldBeSameAs(sut.BackupsPage);

        sut.NavigateToSectionCommand.Execute(NavigationSection.SkipList);
        sut.CurrentPageViewModel.ShouldBeSameAs(sut.SkipListPage);

        sut.NavigateToSectionCommand.Execute(NavigationSection.Settings);
        sut.CurrentPageViewModel.ShouldBeSameAs(sut.SettingsPage);

        // Empty-state CTA on Report navigates back to Clean.
        sut.ReportPage.EmptyStateActionCommand.Execute(null);
        sut.SelectedSection.ShouldBe(NavigationSection.Clean);
        sut.CurrentPageViewModel.ShouldBeSameAs(sut.CleanPage);
    }

    [Theory]
    [InlineData(1200.0, false, false, true)]
    [InlineData(1100.0, false, false, true)]
    [InlineData(1099.9, true, false, true)]
    [InlineData(1024.0, true, false, true)]
    [InlineData(1023.9, true, true, false)]
    [InlineData(960.0, true, true, false)]
    public void ResponsiveBreakpoints_CollapseRailBelow1100AndInspectorBelow1024(
        double width,
        bool expectedCompactRail,
        bool expectedInspectorCollapsedByWidth,
        bool expectedInspectorVisible)
    {
        using var sut = CreateSut();

        sut.UpdateViewportWidth(width);

        sut.IsNavigationRailCompact.ShouldBe(expectedCompactRail);
        sut.IsInspectorCollapsedByWidth.ShouldBe(expectedInspectorCollapsedByWidth);
        sut.CleanPage.IsInspectorCollapsedByWidth.ShouldBe(expectedInspectorCollapsedByWidth);
        sut.CleanPage.IsInspectorEffectivelyVisible.ShouldBe(expectedInspectorVisible);
    }

    [Fact]
    public void TitleBarDisplayText_UpdatesWithTargetGameAndLiveRunProgressSuffix()
    {
        using var sut = CreateSut();

        sut.TitleBarDisplayText.ShouldBe("AutoQACNative — Skyrim SE/AE");
        sut.ActiveRunTitleSuffix.ShouldBeEmpty();

        sut.BeginRun(CleaningMode.DryRun, totalPlugins: 5);
        sut.TitleBarDisplayText.ShouldBe("AutoQACNative — Skyrim SE/AE [Dry Run 1/5]");

        sut.ApplyProgressEvent(new PluginStartedProgressEvent
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            Plugin = PluginKey.Parse("Dawnguard.esm"),
            PluginIndex = 2,
            CompletedPlugins = 2,
            TotalPlugins = 5,
            TimestampUtc = DateTimeOffset.UtcNow
        });
        sut.TitleBarDisplayText.ShouldBe("AutoQACNative — Skyrim SE/AE [Dry Run 3/5]");

        sut.CompleteRun(autoSwitchToReport: false);
        sut.TitleBarDisplayText.ShouldBe("AutoQACNative — Skyrim SE/AE");

        sut.SelectedGame = _fallout4;
        sut.TitleBarDisplayText.ShouldBe("AutoQACNative — Fallout 4");

        sut.BeginRun(CleaningMode.LiveClean, totalPlugins: 2);
        sut.TitleBarDisplayText.ShouldBe("AutoQACNative — Fallout 4 [Cleaning 1/2]");
    }

    [Fact]
    public async Task ActiveRun_LocksEdits_TracksAtomicCommitWindowForCloseGuard_AndAutoSwitchesToReport()
    {
        using var sut = CreateSut();
        AutoSwitchReportEventArgs? autoSwitchArgs = null;
        sut.AutoSwitchedToReport += (_, args) => autoSwitchArgs = args;

        sut.CanCloseImmediately.ShouldBeTrue();
        sut.IsCloseConfirmationRequired.ShouldBeFalse();
        sut.CanEditConfiguration.ShouldBeTrue();

        sut.BeginRun(CleaningMode.LiveClean, totalPlugins: 3);

        sut.CanCloseImmediately.ShouldBeFalse();
        sut.IsCloseConfirmationRequired.ShouldBeTrue();
        sut.CanEditConfiguration.ShouldBeFalse();
        sut.EnvironmentRibbon.CanEditConfiguration.ShouldBeFalse();
        sut.SafetyBanners.IsRunActive.ShouldBeTrue();
        sut.QuietFooter.IsRunActive.ShouldBeTrue();
        sut.CleanPage.IsRunActive.ShouldBeTrue();
        sut.CloseGuardPromptMessage.ShouldBe("A cleaning run is in progress (1/3). Cancel safely and exit?");

        // Enter non-cancellable atomic File.Move commit window.
        var runId = Guid.NewGuid();
        sut.ApplyProgressEvent(new PluginPhaseProgressEvent
        {
            RunId = runId,
            TargetGame = TargetGame.SkyrimSE,
            Plugin = PluginKey.Parse("Update.esm"),
            PluginIndex = 0,
            Phase = CleaningPhase.Committing,
            IsNonCancellable = true,
            CompletedPlugins = 0,
            TotalPlugins = 3,
            TimestampUtc = DateTimeOffset.UtcNow
        });

        sut.IsInAtomicCommitWindow.ShouldBeTrue();
        sut.EnvironmentRibbon.IsInAtomicCommitWindow.ShouldBeTrue();

        var ct = TestContext.Current.CancellationToken;
        var waitTask = sut.WaitForAtomicCommitWindowAsync(ct);
        waitTask.IsCompleted.ShouldBeFalse();

        // Leaving the commit window completes the close-guard awaiter.
        sut.ApplyProgressEvent(new PluginCompletedProgressEvent
        {
            RunId = runId,
            TargetGame = TargetGame.SkyrimSE,
            PluginIndex = 0,
            CompletedPlugins = 1,
            TotalPlugins = 3,
            IsNonCancellable = false,
            TimestampUtc = DateTimeOffset.UtcNow,
            Result = new PluginCleaningResult
            {
                Plugin = PluginKey.Parse("Update.esm"),
                Status = CleaningStatus.Cleaned,
                PassesExecuted = 1
            }
        });

        await waitTask.WaitAsync(TimeSpan.FromSeconds(2), ct);
        sut.IsInAtomicCommitWindow.ShouldBeFalse();

        // Completing run while a modal dialog is open switches to Report WITHOUT stealing focus.
        sut.CompleteRun(autoSwitchToReport: true, isModalOpen: true);
        sut.SelectedSection.ShouldBe(NavigationSection.Report);
        autoSwitchArgs.ShouldNotBeNull();
        autoSwitchArgs!.ShouldMoveFocus.ShouldBeFalse();
        sut.CanEditConfiguration.ShouldBeTrue();
        sut.CanCloseImmediately.ShouldBeTrue();
    }

    [Fact]
    public void TryDismissOpenPopover_ClosesOutputPopoverWithoutCancellingActiveRun()
    {
        using var sut = CreateSut();
        sut.EnvironmentRibbon.ToggleOutputPopoverCommand.Execute(null);
        sut.EnvironmentRibbon.IsOutputPopoverOpen.ShouldBeTrue();

        sut.TryDismissOpenPopover().ShouldBeTrue();
        sut.EnvironmentRibbon.IsOutputPopoverOpen.ShouldBeFalse();

        sut.BeginRun(CleaningMode.DryRun, totalPlugins: 2);
        sut.TryDismissOpenPopover().ShouldBeFalse();
        sut.IsRunActive.ShouldBeTrue();
        sut.IsCancelRequested.ShouldBeFalse();
    }

    [Fact]
    public async Task RoutineLootErrors_StayInQuietFooter_NeverEscalateToTopSafetyBanners()
    {
        var corruptUserlistSnapshot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(
            _sandboxRoot,
            TargetGame.SkyrimSE,
            customUserlistYaml: "plugins: [broken");
        _lootMetadataService.LoadAsync(TargetGame.SkyrimSE, Arg.Any<LootLoadOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(corruptUserlistSnapshot));

        using var sut = CreateSut();
        await sut.InitializeAsync(TestContext.Current.CancellationToken);

        sut.QuietFooter.HasSubduedIssue.ShouldBeTrue();
        sut.QuietFooter.SubduedIssueLabel.ShouldBe("Userlist warning");

        // Top safety banner bar must remain completely clear of routine LOOT issues.
        sut.SafetyBanners.HasBanners.ShouldBeFalse();
        sut.EnvironmentRibbon.IsExecutionBlocked.ShouldBeFalse();
    }

    [Fact]
    public void SwitchingTargetGame_ResolvesEnvironmentOncePerSwitch()
    {
        using var sut = CreateSut();
        _discoveryService.ClearReceivedCalls();

        sut.SelectedGame = _fallout4;

        _discoveryService.Received(1)
            .ResolveEnvironment(TargetGame.Fallout4, Arg.Any<TargetGameSettings?>());
        _discoveryService.DidNotReceive()
            .ResolveEnvironment(TargetGame.SkyrimSE, Arg.Any<TargetGameSettings?>());
    }

    [Fact]
    public async Task FailingSettingsPersistenceFromPropertySetter_NeverLeaksUnobservedException()
    {
        var failingSettings = Substitute.For<ISettingsService>();
        failingSettings.Current.Returns(AppSettings.Default);
        failingSettings.UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<AppSettings>(new IOException("Simulated disk write failure")));

        var unobservedExceptions = new List<Exception>();
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, e) =>
        {
            unobservedExceptions.Add(e.Exception);
            e.SetObserved();
        };

        TaskScheduler.UnobservedTaskException += handler;
        try
        {
            using var sut = new MainWindowViewModel(
                _gameRegistry,
                failingSettings,
                LaunchOptions.Empty,
                _discoveryService,
                _skipListService,
                _lootMetadataService,
                _alternateOutputService,
                _diskSpaceProbe,
                _platformShell);

            sut.SelectedGame = _fallout4;
            sut.SettingsPage.ThemeMode = AppThemeMode.Dark;

            await Task.Delay(50, TestContext.Current.CancellationToken);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            unobservedExceptions.ShouldBeEmpty();
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= handler;
        }
    }

    [Fact]
    public async Task AsyncViewModelMutations_PreserveCallerSynchronizationContext()
    {
        var previousContext = SynchronizationContext.Current;
        var recordingContext = new RecordingSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(recordingContext);

        try
        {
            var asyncSettings = new AsyncYieldingSettingsService();
            var asyncSkipList = Substitute.For<ISkipListService>();
            asyncSkipList.IsCorrupt.Returns(false);
            asyncSkipList.CurrentDocument.Returns(UserSkipListDocument.Empty);
            asyncSkipList.GetHardBlockedMasters(Arg.Any<TargetGame>()).Returns([PluginKey.Parse("Skyrim.esm")]);
            asyncSkipList.GetBundledRules(Arg.Any<TargetGame>()).Returns(Array.Empty<BundledSkipRule>());
            asyncSkipList.LoadAsync(Arg.Any<CancellationToken>())
                .Returns(async _ =>
                {
                    await Task.Yield();
                    return new SkipListLoadResult(true, UserSkipListDocument.Empty);
                });

            var snapshot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(_sandboxRoot, TargetGame.SkyrimSE);
            var asyncLoot = Substitute.For<ILootMetadataService>();
            asyncLoot.LoadAsync(Arg.Any<TargetGame>(), Arg.Any<LootLoadOptions>(), Arg.Any<CancellationToken>())
                .Returns(async _ =>
                {
                    await Task.Yield();
                    return snapshot;
                });

            using var sut = new MainWindowViewModel(
                _gameRegistry,
                asyncSettings,
                LaunchOptions.Empty,
                _discoveryService,
                asyncSkipList,
                asyncLoot,
                _alternateOutputService,
                _diskSpaceProbe,
                _platformShell);

            var observedBannersOnContext = false;
            sut.SafetyBanners.BannersChanged += (_, _) =>
            {
                if (SynchronizationContext.Current == recordingContext)
                {
                    observedBannersOnContext = true;
                }
            };

            await sut.InitializeAsync(TestContext.Current.CancellationToken);
            await sut.EnvironmentRibbon.SetBackupEnabledAsync(false);

            recordingContext.PostCount.ShouldBeGreaterThan(0);
            observedBannersOnContext.ShouldBeTrue();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    [Fact]
    public async Task BatchDryRunAndLiveClean_UsesCoalescedProgress_UpdatesTitleCommitWindowAndPerRowStatuses_AndAutoSwitchesToReport()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = PluginKey.Parse("ModA.esp");
        var modB = PluginKey.Parse("ModB.esp");
        var loadOrderResolver = CreateMockLoadOrderResolver(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", [modA, modB]);
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);
        var cleaningEngine = Substitute.For<ICleaningEngine>();
        var reportHistory = Substitute.For<IReportHistoryService>();
        var uia = new UiaAnnouncementService(TimeSpan.Zero);
        var dispatcher = new ImmediateUiDispatcher();
        var announcements = new List<UiaAnnouncement>();
        uia.Announced += (_, a) => announcements.Add(a);

        _skipListService.Evaluate(TargetGame.SkyrimSE, Arg.Any<PluginKey>())
            .Returns(call => new SkipListEvaluation
            {
                TargetGame = TargetGame.SkyrimSE,
                Plugin = call.ArgAt<PluginKey>(1),
                Decision = SkipListDecision.Cleanable
            });

        var runId = Guid.NewGuid();
        var startedUtc = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var completedUtc = startedUtc.AddSeconds(4);
        var expectedReport = new CleaningRunReport
        {
            RunId = runId,
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\SkyrimSE\Data",
            StartedAtUtc = startedUtc,
            CompletedAtUtc = completedUtc,
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = modA,
                    Status = CleaningStatus.Cleaned,
                    ItmCount = 3,
                    UdrCount = 1,
                    PassesExecuted = 2,
                    Warnings = [new CleaningWarning(CleaningWarningCategory.General, "Deleted navmesh detected.")]
                },
                new PluginCleaningResult
                {
                    Plugin = modB,
                    Status = CleaningStatus.AlreadyClean,
                    PassesExecuted = 1
                }
            ]
        };

        var persistedReport = new PersistedCleaningReport
        {
            FilePath = Path.Combine(_sandboxRoot, "report.json"),
            FileName = "report.json",
            FileSizeBytes = 1024,
            Document = new JsonCleaningReportDocument
            {
                Report = expectedReport,
                AppVersion = "1.0.0"
            }
        };

        reportHistory.GetLatestReportAsync(TargetGame.SkyrimSE, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<PersistedCleaningReport?>(persistedReport));

        CleaningQueueRequest? capturedRequest = null;
        string? observedTitleMidRun = null;
        bool observedCommitWindow = false;
        bool observedRowCommitting = false;
        var phaseAnnouncementsDuringTicks = 0;

        using var sut = CreateWiredSut(
            cleaningEngine: cleaningEngine,
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter,
            reportHistoryService: reportHistory,
            uiaAnnouncementService: uia,
            uiDispatcher: dispatcher);

        cleaningEngine.ExecuteAsync(
                Arg.Any<CleaningQueueRequest>(),
                Arg.Any<IProgress<CleaningProgressEvent>?>(),
                Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedRequest = call.ArgAt<CleaningQueueRequest>(0);
                var progress = call.ArgAt<IProgress<CleaningProgressEvent>?>(1)!;

                progress.Report(new RunStartedProgressEvent
                {
                    RunId = runId,
                    TargetGame = TargetGame.SkyrimSE,
                    ExecutionOrder = [modA, modB],
                    CompletedPlugins = 0,
                    TotalPlugins = 2,
                    TimestampUtc = startedUtc
                });

                progress.Report(new PluginStartedProgressEvent
                {
                    RunId = runId,
                    TargetGame = TargetGame.SkyrimSE,
                    Plugin = modA,
                    PluginIndex = 0,
                    CompletedPlugins = 0,
                    TotalPlugins = 2,
                    TimestampUtc = startedUtc
                });

                // Simulate rapid 100 ms intra-phase ticks: only the first phase transition may announce.
                var beforeTicks = announcements.Count(a => a.Category == "run-phase");
                for (var processed = 10; processed <= 50; processed += 10)
                {
                    progress.Report(new PluginPhaseProgressEvent
                    {
                        RunId = runId,
                        TargetGame = TargetGame.SkyrimSE,
                        Plugin = modA,
                        PluginIndex = 0,
                        Phase = CleaningPhase.AnalyzingPass,
                        PassNumber = 1,
                        Processed = processed,
                        Total = 100,
                        CompletedPlugins = 0,
                        TotalPlugins = 2,
                        OverallProgress = processed / 200.0,
                        TimestampUtc = startedUtc
                    });
                }

                phaseAnnouncementsDuringTicks = announcements.Count(a => a.Category == "run-phase") - beforeTicks;

                progress.Report(new PluginPhaseProgressEvent
                {
                    RunId = runId,
                    TargetGame = TargetGame.SkyrimSE,
                    Plugin = modA,
                    PluginIndex = 0,
                    Phase = CleaningPhase.Committing,
                    IsNonCancellable = true,
                    CompletedPlugins = 0,
                    TotalPlugins = 2,
                    OverallProgress = 0.45,
                    TimestampUtc = startedUtc
                });

                observedCommitWindow = sut.IsInAtomicCommitWindow
                    && sut.EnvironmentRibbon.IsInAtomicCommitWindow
                    && sut.ActiveRunCloseGuard.IsInNonCancellableCommit
                    && sut.CleanPage.ExecutionStatus.IsNonCancellable;
                observedRowCommitting = sut.CleanPage.AllPlugins.Single(r => r.Plugin == modA).LiveState == CleaningLiveState.Committing;

                progress.Report(new PluginCompletedProgressEvent
                {
                    RunId = runId,
                    TargetGame = TargetGame.SkyrimSE,
                    PluginIndex = 0,
                    CompletedPlugins = 1,
                    TotalPlugins = 2,
                    IsNonCancellable = false,
                    TimestampUtc = startedUtc,
                    Result = expectedReport.Results[0]
                });

                progress.Report(new PluginStartedProgressEvent
                {
                    RunId = runId,
                    TargetGame = TargetGame.SkyrimSE,
                    Plugin = modB,
                    PluginIndex = 1,
                    CompletedPlugins = 1,
                    TotalPlugins = 2,
                    TimestampUtc = startedUtc
                });

                observedTitleMidRun = sut.TitleBarDisplayText;

                progress.Report(new PluginCompletedProgressEvent
                {
                    RunId = runId,
                    TargetGame = TargetGame.SkyrimSE,
                    PluginIndex = 1,
                    CompletedPlugins = 2,
                    TotalPlugins = 2,
                    TimestampUtc = completedUtc,
                    Result = expectedReport.Results[1]
                });

                progress.Report(new RunCompletedProgressEvent
                {
                    RunId = runId,
                    TargetGame = TargetGame.SkyrimSE,
                    CompletedPlugins = 2,
                    TotalPlugins = 2,
                    OverallProgress = 1.0,
                    TimestampUtc = completedUtc,
                    Report = expectedReport
                });

                return Task.FromResult(expectedReport);
            });

        await sut.InitializeAsync(ct);

        sut.CleanPage.AllPlugins.Count.ShouldBe(2);
        sut.CleanPage.AllPlugins[0].IsQueued = true;
        sut.CleanPage.AllPlugins[1].IsQueued = true;
        sut.EnvironmentRibbon.QueuedPluginCount.ShouldBe(2);

        AutoSwitchReportEventArgs? autoSwitch = null;
        sut.AutoSwitchedToReport += (_, args) => autoSwitch = args;

        sut.EnvironmentRibbon.CleanCommand.Execute(null);
        var activeRun = sut.ActiveRunTask.ShouldNotBeNull();
        await activeRun;

        capturedRequest.ShouldNotBeNull();
        capturedRequest!.Mode.ShouldBe(CleaningMode.LiveClean);
        capturedRequest.TargetGame.ShouldBe(TargetGame.SkyrimSE);
        capturedRequest.DataDirectory.ShouldBe(@"C:\Games\SkyrimSE\Data");
        capturedRequest.Plugins.ShouldBe([modA, modB]);
        capturedRequest.CreateBackup.ShouldBeTrue();

        phaseAnnouncementsDuringTicks.ShouldBe(1);
        observedCommitWindow.ShouldBeTrue();
        observedRowCommitting.ShouldBeTrue();
        observedTitleMidRun.ShouldBe("AutoQACNative — Skyrim SE/AE [Cleaning 2/2]");

        sut.IsRunActive.ShouldBeFalse();
        sut.IsInAtomicCommitWindow.ShouldBeFalse();
        sut.ActiveRunCloseGuard.IsInNonCancellableCommit.ShouldBeFalse();
        sut.TitleBarDisplayText.ShouldBe("AutoQACNative — Skyrim SE/AE");

        // Auto-switched to Report with focus move and populated report details.
        sut.SelectedSection.ShouldBe(NavigationSection.Report);
        autoSwitch.ShouldNotBeNull();
        autoSwitch!.ShouldMoveFocus.ShouldBeTrue();
        sut.ReportPage.HasContent.ShouldBeTrue();
        sut.ReportPage.LatestReport.ShouldBeSameAs(persistedReport);
        sut.ReportPage.LatestRunReport.ShouldBeSameAs(expectedReport);
        sut.ReportPage.LatestRunSummary.ShouldBe(
            CleaningRunFormatting.FormatRunOutcomeUiaSummary(expectedReport, "Skyrim SE/AE"));

        // Single Polite UIA outcome summary, zero Assertive announcements.
        var completionAnnouncements = announcements.Where(a => a.Category == "run-complete").ToList();
        completionAnnouncements.Count.ShouldBe(1);
        completionAnnouncements[0].Politeness.ShouldBe(UiaAnnouncementPoliteness.Polite);
        completionAnnouncements[0].Message.ShouldBe(
            CleaningRunFormatting.FormatRunOutcomeUiaSummary(expectedReport, "Skyrim SE/AE"));
        announcements.Where(a => a.Politeness == UiaAnnouncementPoliteness.Assertive).ShouldBeEmpty();

        // Inline per-row statuses retained on Clean when user returns.
        sut.NavigateToSection(NavigationSection.Clean);
        var rowA = sut.CleanPage.AllPlugins.Single(r => r.Plugin == modA);
        var rowB = sut.CleanPage.AllPlugins.Single(r => r.Plugin == modB);
        rowA.RunStatus.ShouldBe(CleaningStatus.Cleaned);
        rowA.WarningCount.ShouldBe(1);
        rowA.LiveState.ShouldBe(CleaningLiveState.None);
        rowB.RunStatus.ShouldBe(CleaningStatus.AlreadyClean);
        rowB.LiveState.ShouldBe(CleaningLiveState.None);
    }

    [Fact]
    public async Task SinglePluginQuickRun_ExecutesSinglePluginWithoutMutatingMultiPluginQueueCheckboxes()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = PluginKey.Parse("ModA.esp");
        var modB = PluginKey.Parse("ModB.esp");
        var modC = PluginKey.Parse("ModC.esp");
        var loadOrderResolver = CreateMockLoadOrderResolver(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", [modA, modB, modC]);
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);
        var cleaningEngine = Substitute.For<ICleaningEngine>();

        _skipListService.Evaluate(TargetGame.SkyrimSE, Arg.Any<PluginKey>())
            .Returns(call => new SkipListEvaluation
            {
                TargetGame = TargetGame.SkyrimSE,
                Plugin = call.ArgAt<PluginKey>(1),
                Decision = SkipListDecision.Cleanable
            });

        CleaningQueueRequest? capturedRequest = null;
        bool observedSingleQuickRunFlag = false;

        using var sut = CreateWiredSut(
            cleaningEngine: cleaningEngine,
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter,
            uiDispatcher: new ImmediateUiDispatcher());

        cleaningEngine.ExecuteAsync(
                Arg.Any<CleaningQueueRequest>(),
                Arg.Any<IProgress<CleaningProgressEvent>?>(),
                Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedRequest = call.ArgAt<CleaningQueueRequest>(0);
                observedSingleQuickRunFlag = sut.CleanPage.ExecutionStatus.IsSinglePluginQuickRun;
                return Task.FromResult(new CleaningRunReport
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
                            Plugin = modC,
                            Status = CleaningStatus.WouldClean,
                            ItmCount = 2,
                            PassesExecuted = 1
                        }
                    ]
                });
            });

        await sut.InitializeAsync(ct);

        var rowA = sut.CleanPage.AllPlugins.Single(r => r.Plugin == modA);
        var rowB = sut.CleanPage.AllPlugins.Single(r => r.Plugin == modB);
        var rowC = sut.CleanPage.AllPlugins.Single(r => r.Plugin == modC);

        rowA.IsQueued = true;
        rowB.IsQueued = true;
        sut.EnvironmentRibbon.QueuedPluginCount.ShouldBe(2);

        sut.CleanPage.DryRunPluginCommand.Execute(rowC);
        var activeRun = sut.ActiveRunTask.ShouldNotBeNull();
        await activeRun;

        capturedRequest.ShouldNotBeNull();
        capturedRequest!.Mode.ShouldBe(CleaningMode.DryRun);
        capturedRequest.Plugins.ShouldBe([modC]);
        observedSingleQuickRunFlag.ShouldBeTrue();

        // Multi-Plugin checkboxes and ribbon queue count remain completely untouched.
        rowA.IsQueued.ShouldBeTrue();
        rowB.IsQueued.ShouldBeTrue();
        rowC.IsQueued.ShouldBeFalse();
        sut.CleanPage.QueuedPluginCount.ShouldBe(2);
        sut.EnvironmentRibbon.QueuedPluginCount.ShouldBe(2);

        rowC.RunStatus.ShouldBe(CleaningStatus.WouldClean);
        rowA.RunStatus.ShouldBeNull();
        rowB.RunStatus.ShouldBeNull();
        sut.SelectedSection.ShouldBe(NavigationSection.Report);
        sut.ReportPage.HasContent.ShouldBeTrue();
    }

    [Fact]
    public async Task CooperativeCancelRun_MarksCancellingPreservesCommitWindow_AndAutoSwitchesPartialResultsToReport()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = PluginKey.Parse("ModA.esp");
        var modB = PluginKey.Parse("ModB.esp");
        var modC = PluginKey.Parse("ModC.esp");
        var loadOrderResolver = CreateMockLoadOrderResolver(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", [modA, modB, modC]);
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);
        var cleaningEngine = Substitute.For<ICleaningEngine>();
        var uia = new UiaAnnouncementService(TimeSpan.Zero);
        var announcements = new List<UiaAnnouncement>();
        uia.Announced += (_, a) => announcements.Add(a);

        _skipListService.Evaluate(TargetGame.SkyrimSE, Arg.Any<PluginKey>())
            .Returns(call => new SkipListEvaluation
            {
                TargetGame = TargetGame.SkyrimSE,
                Plugin = call.ArgAt<PluginKey>(1),
                Decision = SkipListDecision.Cleanable
            });

        var enteredCommitTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCommitTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runId = Guid.NewGuid();
        var engineSawCancel = false;

        cleaningEngine.ExecuteAsync(
                Arg.Any<CleaningQueueRequest>(),
                Arg.Any<IProgress<CleaningProgressEvent>?>(),
                Arg.Any<CancellationToken>())
            .Returns(async Task<CleaningRunReport> (call) =>
            {
                var progress = call.ArgAt<IProgress<CleaningProgressEvent>?>(1)!;
                var engineCt = call.ArgAt<CancellationToken>(2);

                progress.Report(new PluginCompletedProgressEvent
                {
                    RunId = runId,
                    TargetGame = TargetGame.SkyrimSE,
                    PluginIndex = 0,
                    CompletedPlugins = 1,
                    TotalPlugins = 3,
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Result = new PluginCleaningResult
                    {
                        Plugin = modA,
                        Status = CleaningStatus.Cleaned,
                        ItmCount = 1,
                        PassesExecuted = 1
                    }
                });

                progress.Report(new PluginStartedProgressEvent
                {
                    RunId = runId,
                    TargetGame = TargetGame.SkyrimSE,
                    Plugin = modB,
                    PluginIndex = 1,
                    CompletedPlugins = 1,
                    TotalPlugins = 3,
                    TimestampUtc = DateTimeOffset.UtcNow
                });

                progress.Report(new PluginPhaseProgressEvent
                {
                    RunId = runId,
                    TargetGame = TargetGame.SkyrimSE,
                    Plugin = modB,
                    PluginIndex = 1,
                    Phase = CleaningPhase.Committing,
                    IsNonCancellable = true,
                    CompletedPlugins = 1,
                    TotalPlugins = 3,
                    TimestampUtc = DateTimeOffset.UtcNow
                });

                enteredCommitTcs.TrySetResult();
                await releaseCommitTcs.Task;

                engineSawCancel = engineCt.IsCancellationRequested;
                engineCt.ThrowIfCancellationRequested();
                throw new InvalidOperationException("Expected cooperative cancellation.");
            });

        using var sut = CreateWiredSut(
            cleaningEngine: cleaningEngine,
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter,
            uiaAnnouncementService: uia,
            uiDispatcher: new ImmediateUiDispatcher());

        await sut.InitializeAsync(ct);
        foreach (var row in sut.CleanPage.AllPlugins)
        {
            row.IsQueued = true;
        }

        var runTask = sut.ExecuteQueuedRunAsync(CleaningMode.LiveClean, ct);
        await enteredCommitTcs.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);

        // Atomic commit window is active; Cancel from CleanPage marks Cancelling without interrupting commit.
        sut.IsRunActive.ShouldBeTrue();
        sut.ActiveRunPhase.ShouldBe(CleaningPhase.Committing);
        sut.IsInAtomicCommitWindow.ShouldBeTrue();
        var commitWait = sut.WaitForAtomicCommitWindowAsync(ct);
        commitWait.IsCompleted.ShouldBeFalse();

        sut.CleanPage.ExecutionStatus.CancelRunCommand.Execute(null);

        sut.IsCancelRequested.ShouldBeTrue();
        sut.CleanPage.ExecutionStatus.IsCancelling.ShouldBeTrue();
        sut.CleanPage.ExecutionStatus.CancelButtonLabel.ShouldBe("Committing…");
        sut.CleanPage.ExecutionStatus.CancelRunCommand.CanExecute(null).ShouldBeFalse();
        sut.EnvironmentRibbon.IsCancelling.ShouldBeTrue();
        sut.EnvironmentRibbon.CancelRunButtonLabel.ShouldBe("Committing…");
        sut.EnvironmentRibbon.CancelRunCommand.CanExecute(null).ShouldBeFalse();
        commitWait.IsCompleted.ShouldBeFalse();

        // Leaving the commit window switches cancel button label to "Cancelling…" while remaining disabled.
        sut.SetAtomicCommitWindow(false);
        sut.EnvironmentRibbon.CancelRunButtonLabel.ShouldBe("Cancelling…");
        await commitWait.WaitAsync(TimeSpan.FromSeconds(2), ct);

        // Release engine -> throws OperationCanceledException -> partial results auto-switch to Report.
        releaseCommitTcs.TrySetResult();
        var report = await runTask.WaitAsync(TimeSpan.FromSeconds(2), ct);

        engineSawCancel.ShouldBeTrue();
        report.ShouldNotBeNull();
        report!.WasCancelled.ShouldBeTrue();
        report.CleanedCount.ShouldBe(1);
        report.CancelledCount.ShouldBe(1);
        report.NotRunCount.ShouldBe(1);

        sut.IsRunActive.ShouldBeFalse();
        sut.IsInAtomicCommitWindow.ShouldBeFalse();
        sut.SelectedSection.ShouldBe(NavigationSection.Report);
        sut.ReportPage.HasContent.ShouldBeTrue();
        sut.ReportPage.LatestRunReport.ShouldBeSameAs(report);

        sut.CleanPage.AllPlugins.Single(r => r.Plugin == modA).RunStatus.ShouldBe(CleaningStatus.Cleaned);
        sut.CleanPage.AllPlugins.Single(r => r.Plugin == modB).RunStatus.ShouldBe(CleaningStatus.Cancelled);
        sut.CleanPage.AllPlugins.Single(r => r.Plugin == modC).RunStatus.ShouldBe(CleaningStatus.NotRun);

        var completionAnnouncements = announcements.Where(a => a.Category == "run-complete").ToList();
        completionAnnouncements.Count.ShouldBe(1);
        completionAnnouncements[0].Politeness.ShouldBe(UiaAnnouncementPoliteness.Polite);
        completionAnnouncements[0].Message.ShouldContain("cancelled");
        completionAnnouncements[0].Message.ShouldContain("1 Cancelled");
        completionAnnouncements[0].Message.ShouldContain("1 Not Run");
    }

    [Fact]
    public async Task FailClosedCorruptSkipList_BlocksDryRunAndLiveClean_AndRecoveryReevaluatesCleanQueue()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = PluginKey.Parse("ModA.esp");
        var loadOrderResolver = CreateMockLoadOrderResolver(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", [modA]);
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);
        var cleaningEngine = Substitute.For<ICleaningEngine>();

        var isCorrupt = true;
        var corruptError = new SkipListLoadError(@"C:\Config\skiplist.json", "Invalid JSON token");
        _skipListService.IsCorrupt.Returns(_ => isCorrupt);
        _skipListService.LoadError.Returns(_ => isCorrupt ? corruptError : null);
        _skipListService.LoadAsync(Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(isCorrupt
                ? new SkipListLoadResult(false, null, corruptError)
                : new SkipListLoadResult(true, UserSkipListDocument.Empty)));
        _skipListService.Evaluate(TargetGame.SkyrimSE, Arg.Any<PluginKey>())
            .Returns(call => isCorrupt
                ? throw new SkipListCorruptException(corruptError)
                : new SkipListEvaluation
                {
                    TargetGame = TargetGame.SkyrimSE,
                    Plugin = call.ArgAt<PluginKey>(1),
                    Decision = SkipListDecision.Cleanable
                });
        _skipListService.ResetCorruptFileAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                isCorrupt = false;
                return Task.FromResult<string?>(@"C:\Config\skiplist.json.corrupt");
            });

        using var sut = CreateWiredSut(
            cleaningEngine: cleaningEngine,
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter,
            uiDispatcher: new ImmediateUiDispatcher());

        await sut.InitializeAsync(ct);

        var rowA = sut.CleanPage.AllPlugins.Single(r => r.Plugin == modA);
        sut.SafetyBanners.IsExecutionBlocked.ShouldBeTrue();
        sut.CleanPage.IsSkipListCorrupt.ShouldBeTrue();
        sut.EnvironmentRibbon.DryRunCommand.CanExecute(null).ShouldBeFalse();
        sut.EnvironmentRibbon.CleanCommand.CanExecute(null).ShouldBeFalse();
        sut.CleanPage.DryRunPluginCommand.CanExecute(rowA).ShouldBeFalse();
        sut.CleanPage.CleanPluginCommand.CanExecute(rowA).ShouldBeFalse();

        // Direct fail-closed execution attempts must also refuse to call ICleaningEngine for BOTH Dry Run and Live Clean.
        (await sut.ExecuteQueuedRunAsync(CleaningMode.DryRun, ct)).ShouldBeNull();
        (await sut.ExecuteQueuedRunAsync(CleaningMode.LiveClean, ct)).ShouldBeNull();
        (await sut.ExecuteSinglePluginRunAsync(modA, CleaningMode.DryRun, ct)).ShouldBeNull();
        (await sut.ExecuteSinglePluginRunAsync(modA, CleaningMode.LiveClean, ct)).ShouldBeNull();
        await cleaningEngine.DidNotReceiveWithAnyArgs().ExecuteAsync(default!, default, ct);

        // Recovering skiplist.json via SafetyBanners re-evaluates CleanPage and unblocks commands.
        await sut.SafetyBanners.ResetCorruptSkipListCommand.ExecuteAsync(null);

        sut.SafetyBanners.IsExecutionBlocked.ShouldBeFalse();
        sut.CleanPage.IsSkipListCorrupt.ShouldBeFalse();
        sut.CleanPage.DryRunPluginCommand.CanExecute(rowA).ShouldBeTrue();
        sut.CleanPage.CleanPluginCommand.CanExecute(rowA).ShouldBeTrue();

        rowA.IsQueued = true;
        sut.EnvironmentRibbon.DryRunCommand.CanExecute(null).ShouldBeTrue();
        sut.EnvironmentRibbon.CleanCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public async Task QueueLifecycle_MissingMastersLowDiskSpaceQuietFooterRefreshAndFatalError_WireSafetyBannersLootAndUia()
    {
        var ct = TestContext.Current.CancellationToken;
        var brokenMod = PluginKey.Parse("BrokenDependent.esp");
        var missingMaster = PluginKey.Parse("MissingMaster.esm");
        var loadOrderResolver = CreateMockLoadOrderResolver(
            TargetGame.SkyrimSE,
            @"C:\Games\SkyrimSE\Data",
            [brokenMod],
            missingMastersByPlugin: new Dictionary<PluginKey, IReadOnlyList<PluginKey>>
            {
                [brokenMod] = [missingMaster]
            });
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);
        var cleaningEngine = Substitute.For<ICleaningEngine>();
        var uia = new UiaAnnouncementService(TimeSpan.Zero);
        var announcements = new List<UiaAnnouncement>();
        uia.Announced += (_, a) => announcements.Add(a);

        _skipListService.Evaluate(TargetGame.SkyrimSE, Arg.Any<PluginKey>())
            .Returns(call => new SkipListEvaluation
            {
                TargetGame = TargetGame.SkyrimSE,
                Plugin = call.ArgAt<PluginKey>(1),
                Decision = SkipListDecision.Cleanable
            });

        // Low free disk space on active Data/ directory (below 64 MiB floor).
        _diskSpaceProbe.TryGetAvailableFreeSpaceBytes(@"C:\Games\SkyrimSE\Data").Returns(10L * 1024 * 1024);
        _diskSpaceProbe.GetVolumeKey(@"C:\Games\SkyrimSE\Data").Returns("C:\\");

        var initialSnapshot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(
            _sandboxRoot,
            TargetGame.SkyrimSE,
            masterlistYaml: "plugins: []\n");
        var updatedSnapshot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(
            _sandboxRoot,
            TargetGame.SkyrimSE,
            masterlistYaml: "plugins:\n  - name: 'BrokenDependent.esp'\n    dirty:\n      - crc: 0x12345678\n        util: 'xEdit'\n        itm: 4\n");

        _lootMetadataService.LoadAsync(TargetGame.SkyrimSE, Arg.Any<LootLoadOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(initialSnapshot));
        _lootMetadataService.RefreshMasterlistAsync(TargetGame.SkyrimSE, true, Arg.Any<LootLoadOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LootRefreshResult(LootRefreshOutcome.Updated, updatedSnapshot)));
        _lootMetadataService.EvaluatePluginsAsync(
                updatedSnapshot,
                Arg.Any<IReadOnlyList<(PluginKey Plugin, string FilePath)>>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PluginLootEvaluation>>(
            [
                new PluginLootEvaluation
                {
                    Plugin = brokenMod,
                    Status = LootCleaningStatus.KnownDirty,
                    ComputedCrc32 = 0x12345678,
                    MatchedDirtyEntry = new LootDirtyEntry(0x12345678, 4, 0, 0, "xEdit")
                }
            ]));

        using var sut = CreateWiredSut(
            cleaningEngine: cleaningEngine,
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter,
            uiaAnnouncementService: uia,
            uiDispatcher: new ImmediateUiDispatcher());

        await sut.InitializeAsync(ct);

        var row = sut.CleanPage.AllPlugins.Single(r => r.Plugin == brokenMod);
        row.LootStatus.ShouldBe(LootCleaningStatus.Unknown);

        // Queuing a plugin with a missing Master updates BOTH MissingMasters and LowDiskSpace safety banners.
        row.IsQueued = true;
        sut.SafetyBanners.Banners.ShouldContain(b => b.Kind == SafetyBannerKind.MissingMasters);
        sut.SafetyBanners.Banners.ShouldContain(b => b.Kind == SafetyBannerKind.LowDiskSpace);

        // Refreshing LOOT metadata in QuietFooter raises SnapshotChanged -> updates CleanPage row LOOT status.
        await sut.QuietFooter.CheckLootUpdateCommand.ExecuteAsync(null);
        await Task.Delay(25, ct);
        row.LootStatus.ShouldBe(LootCleaningStatus.KnownDirty);

        // Fatal unhandled exception from ICleaningEngine cleans up run state and emits Assertive UIA alert.
        cleaningEngine.ExecuteAsync(
                Arg.Any<CleaningQueueRequest>(),
                Arg.Any<IProgress<CleaningProgressEvent>?>(),
                Arg.Any<CancellationToken>())
            .Returns<Task<CleaningRunReport>>(_ => Task.FromException<CleaningRunReport>(new IOException("Disk vanished")));

        var fatalReport = await sut.ExecuteQueuedRunAsync(CleaningMode.LiveClean, ct);
        fatalReport.ShouldNotBeNull();
        fatalReport!.FatalError.ShouldBe("Disk vanished");
        sut.IsRunActive.ShouldBeFalse();
        sut.SelectedSection.ShouldBe(NavigationSection.Clean);
        announcements.ShouldContain(a =>
            a.Politeness == UiaAnnouncementPoliteness.Assertive
            && a.Category == "run-error"
            && a.Message.Contains("Disk vanished", StringComparison.Ordinal));

        // Unqueuing clears missing-Master and low-disk-space banners.
        row.IsQueued = false;
        sut.SafetyBanners.Banners.ShouldNotContain(b => b.Kind == SafetyBannerKind.MissingMasters);
        sut.SafetyBanners.Banners.ShouldNotContain(b => b.Kind == SafetyBannerKind.LowDiskSpace);
    }

    [Fact]
    public async Task QueueLifecycle_GameSwitchRefreshAndSkipListChanged_ReloadAndReevaluateCleanPage()
    {
        var ct = TestContext.Current.CancellationToken;
        var skyrimMod = PluginKey.Parse("SkyrimMod.esp");
        var fo4Mod = PluginKey.Parse("FalloutMod.esp");
        var resolveCount = 0;

        var resolver = Substitute.For<ILoadOrderResolver>();
        resolver.Resolve(Arg.Any<LoadOrderResolutionRequest>())
            .Returns(call =>
            {
                resolveCount++;
                var req = call.ArgAt<LoadOrderResolutionRequest>(0);
                var plugin = req.TargetGame == TargetGame.Fallout4 ? fo4Mod : skyrimMod;
                var entry = CreateLoadOrderEntry(req.DataDirectory, plugin, 0);
                return new ResolvedLoadOrder(
                    req.TargetGame,
                    req.DataDirectory,
                    null,
                    null,
                    [entry],
                    Array.Empty<UnreadablePluginDiagnostic>());
            });
        resolver.ResolveTransitiveMasters(Arg.Any<ResolvedLoadOrder>(), Arg.Any<PluginKey>())
            .Returns(call =>
            {
                var lo = call.ArgAt<ResolvedLoadOrder>(0);
                var target = call.ArgAt<PluginKey>(1);
                return lo.TryGetPlugin(target, out var entry)
                    ? TransitiveMasterClosure.Success(target, Array.Empty<ResolvedLoadOrderEntry>(), [entry])
                    : TransitiveMasterClosure.TargetMissing(target, lo.DataDirectory);
            });

        var skipSkyrimMod = false;
        _skipListService.Evaluate(Arg.Any<TargetGame>(), Arg.Any<PluginKey>())
            .Returns(call =>
            {
                var game = call.ArgAt<TargetGame>(0);
                var plugin = call.ArgAt<PluginKey>(1);
                var skipped = game == TargetGame.SkyrimSE && plugin == skyrimMod && skipSkyrimMod;
                return new SkipListEvaluation
                {
                    TargetGame = game,
                    Plugin = plugin,
                    Decision = skipped ? SkipListDecision.SkippedByUserRule : SkipListDecision.Cleanable,
                    Reason = skipped ? "User rule added" : null
                };
            });

        using var sut = CreateWiredSut(
            loadOrderResolver: resolver,
            cleaningQueueSorter: new CleaningQueueSorter(resolver),
            uiDispatcher: new ImmediateUiDispatcher());

        await sut.InitializeAsync(ct);
        sut.CleanPage.AllPlugins.Select(static r => r.Plugin).ShouldBe([skyrimMod]);
        sut.CleanPage.AllPlugins[0].IsQueued = true;
        sut.EnvironmentRibbon.QueuedPluginCount.ShouldBe(1);

        // F5 / Refresh reloads queue and preserves queued selection.
        var resolvesBeforeRefresh = resolveCount;
        sut.CleanPage.RefreshCommand.Execute(null);
        await Task.Delay(25, ct);
        resolveCount.ShouldBeGreaterThan(resolvesBeforeRefresh);
        sut.CleanPage.AllPlugins[0].IsQueued.ShouldBeTrue();
        sut.EnvironmentRibbon.QueuedPluginCount.ShouldBe(1);

        // External ISkipListService.SkipListChanged re-evaluates CleanPage and unqueues newly skipped Plugin.
        skipSkyrimMod = true;
        _skipListService.SkipListChanged += Raise.Event();
        sut.CleanPage.AllPlugins[0].IsSkipListBlocked.ShouldBeTrue();
        sut.CleanPage.AllPlugins[0].IsQueued.ShouldBeFalse();
        sut.EnvironmentRibbon.QueuedPluginCount.ShouldBe(0);

        // Switching active Target Game reloads CleanPage for Fallout 4.
        sut.SelectedGame = _fallout4;
        await Task.Delay(25, ct);
        sut.CleanPage.AllPlugins.Select(static r => r.Plugin).ShouldBe([fo4Mod]);
    }

    [Fact]
    public async Task ExecuteQueuedRun_WithNonImmediateQueuedDispatcher_FlushesPendingProgressBeforeDisposeOnCancelAndFatalError()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = PluginKey.Parse("ModA.esp");
        var modB = PluginKey.Parse("ModB.esp");
        var modC = PluginKey.Parse("ModC.esp");
        var loadOrderResolver = CreateMockLoadOrderResolver(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", [modA, modB, modC]);
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);
        var cleaningEngine = Substitute.For<ICleaningEngine>();
        var queuedDispatcher = new QueuedUiDispatcher();

        _skipListService.Evaluate(TargetGame.SkyrimSE, Arg.Any<PluginKey>())
            .Returns(call => new SkipListEvaluation
            {
                TargetGame = TargetGame.SkyrimSE,
                Plugin = call.ArgAt<PluginKey>(1),
                Decision = SkipListDecision.Cleanable
            });

        var runId = Guid.NewGuid();
        var throwFatalInsteadOfCancel = false;
        cleaningEngine.ExecuteAsync(
                Arg.Any<CleaningQueueRequest>(),
                Arg.Any<IProgress<CleaningProgressEvent>?>(),
                Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var progress = call.ArgAt<IProgress<CleaningProgressEvent>?>(1)!;

                // Report completed ModA and active ModB; with a queued background dispatcher,
                // these callbacks remain buffered and have NOT been dispatched yet when ExecuteAsync exits!
                progress.Report(new PluginCompletedProgressEvent
                {
                    RunId = runId,
                    TargetGame = TargetGame.SkyrimSE,
                    PluginIndex = 0,
                    CompletedPlugins = 1,
                    TotalPlugins = 3,
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Result = new PluginCleaningResult
                    {
                        Plugin = modA,
                        Status = CleaningStatus.Cleaned,
                        ItmCount = 2,
                        PassesExecuted = 1
                    }
                });

                progress.Report(new PluginStartedProgressEvent
                {
                    RunId = runId,
                    TargetGame = TargetGame.SkyrimSE,
                    Plugin = modB,
                    PluginIndex = 1,
                    CompletedPlugins = 1,
                    TotalPlugins = 3,
                    TimestampUtc = DateTimeOffset.UtcNow
                });

                queuedDispatcher.PendingCount.ShouldBeGreaterThan(0);

                return throwFatalInsteadOfCancel
                    ? Task.FromException<CleaningRunReport>(new IOException("Simulated disk error"))
                    : Task.FromCanceled<CleaningRunReport>(new CancellationToken(canceled: true));
            });

        using var sut = CreateWiredSut(
            cleaningEngine: cleaningEngine,
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter,
            uiDispatcher: queuedDispatcher);

        await sut.InitializeAsync(ct);
        foreach (var row in sut.CleanPage.AllPlugins)
        {
            row.IsQueued = true;
        }

        // 1. Cancellation path: Flush() before Dispose() preserves ModA=Cleaned, ModB=Cancelled, ModC=NotRun.
        var cancelledReport = await sut.ExecuteQueuedRunAsync(CleaningMode.LiveClean, ct);
        cancelledReport.ShouldNotBeNull();
        cancelledReport!.WasCancelled.ShouldBeTrue();
        cancelledReport.Results.Single(r => r.Plugin == modA).Status.ShouldBe(CleaningStatus.Cleaned);
        cancelledReport.Results.Single(r => r.Plugin == modB).Status.ShouldBe(CleaningStatus.Cancelled);
        cancelledReport.Results.Single(r => r.Plugin == modC).Status.ShouldBe(CleaningStatus.NotRun);

        // 2. Fatal exception path: Flush() before Dispose() preserves ModA=Cleaned in the fatal report.
        queuedDispatcher.Clear();
        throwFatalInsteadOfCancel = true;
        var fatalReport = await sut.ExecuteQueuedRunAsync(CleaningMode.LiveClean, ct);
        fatalReport.ShouldNotBeNull();
        fatalReport!.FatalError.ShouldBe("Simulated disk error");
        fatalReport.Results.Single(r => r.Plugin == modA).Status.ShouldBe(CleaningStatus.Cleaned);
        fatalReport.Results.Single(r => r.Plugin == modB).Status.ShouldBe(CleaningStatus.NotRun);
        fatalReport.Results.Single(r => r.Plugin == modC).Status.ShouldBe(CleaningStatus.NotRun);
    }

    [Fact]
    public async Task EngineReturnedFatalErrorReport_EmitsAssertiveUiaAnnouncementInsteadOfPolite()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = PluginKey.Parse("ModA.esp");
        var loadOrderResolver = CreateMockLoadOrderResolver(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", [modA]);
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);
        var cleaningEngine = Substitute.For<ICleaningEngine>();
        var uia = new UiaAnnouncementService(TimeSpan.Zero);
        var announcements = new List<UiaAnnouncement>();
        uia.Announced += (_, a) => announcements.Add(a);

        _skipListService.Evaluate(TargetGame.SkyrimSE, Arg.Any<PluginKey>())
            .Returns(call => new SkipListEvaluation
            {
                TargetGame = TargetGame.SkyrimSE,
                Plugin = call.ArgAt<PluginKey>(1),
                Decision = SkipListDecision.Cleanable
            });

        var fatalReport = new CleaningRunReport
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\SkyrimSE\Data",
            StartedAtUtc = DateTimeOffset.UtcNow,
            CompletedAtUtc = DateTimeOffset.UtcNow,
            FatalError = "Pre-flight safety check failed: insufficient disk space.",
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = modA,
                    Status = CleaningStatus.NotRun
                }
            ]
        };

        cleaningEngine.ExecuteAsync(
                Arg.Any<CleaningQueueRequest>(),
                Arg.Any<IProgress<CleaningProgressEvent>?>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(fatalReport));

        using var sut = CreateWiredSut(
            cleaningEngine: cleaningEngine,
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter,
            uiaAnnouncementService: uia,
            uiDispatcher: new ImmediateUiDispatcher());

        await sut.InitializeAsync(ct);
        sut.CleanPage.AllPlugins.Single(r => r.Plugin == modA).IsQueued = true;

        var returned = await sut.ExecuteQueuedRunAsync(CleaningMode.LiveClean, ct);

        returned.ShouldBeSameAs(fatalReport);
        sut.SelectedSection.ShouldBe(NavigationSection.Report);
        announcements.Where(a => a.Category == "run-complete").ShouldBeEmpty();
        announcements.ShouldContain(a =>
            a.Politeness == UiaAnnouncementPoliteness.Assertive
            && a.Category == "run-error"
            && a.Message.Contains("Pre-flight safety check failed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MixedValidAndBlockerQueue_PreparesAllQueuedRowsIncludingBlockers_AndMatchesTotalPlugins()
    {
        var ct = TestContext.Current.CancellationToken;
        var validMod = PluginKey.Parse("ValidMod.esp");
        var blockerMod = PluginKey.Parse("BlockerMod.esp");
        var missingMaster = PluginKey.Parse("MissingMaster.esm");
        var loadOrderResolver = CreateMockLoadOrderResolver(
            TargetGame.SkyrimSE,
            @"C:\Games\SkyrimSE\Data",
            [validMod, blockerMod],
            missingMastersByPlugin: new Dictionary<PluginKey, IReadOnlyList<PluginKey>>
            {
                [blockerMod] = [missingMaster]
            });
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);
        var cleaningEngine = Substitute.For<ICleaningEngine>();

        _skipListService.Evaluate(TargetGame.SkyrimSE, Arg.Any<PluginKey>())
            .Returns(call => new SkipListEvaluation
            {
                TargetGame = TargetGame.SkyrimSE,
                Plugin = call.ArgAt<PluginKey>(1),
                Decision = SkipListDecision.Cleanable
            });

        var observedRunTotalPlugins = 0;
        var observedStatusTotalPlugins = 0;
        CleaningLiveState observedBlockerLiveState = CleaningLiveState.None;
        CleaningStatus? observedBlockerRunStatus = CleaningStatus.Cleaned;

        using var sut = CreateWiredSut(
            cleaningEngine: cleaningEngine,
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter,
            uiDispatcher: new ImmediateUiDispatcher());

        cleaningEngine.ExecuteAsync(
                Arg.Any<CleaningQueueRequest>(),
                Arg.Any<IProgress<CleaningProgressEvent>?>(),
                Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var blockerRowDuringRun = sut.CleanPage.AllPlugins.Single(r => r.Plugin == blockerMod);
                observedRunTotalPlugins = sut.RunTotalPlugins;
                observedStatusTotalPlugins = sut.CleanPage.ExecutionStatus.TotalPlugins;
                observedBlockerLiveState = blockerRowDuringRun.LiveState;
                observedBlockerRunStatus = blockerRowDuringRun.RunStatus;

                return Task.FromResult(new CleaningRunReport
                {
                    RunId = Guid.NewGuid(),
                    TargetGame = TargetGame.SkyrimSE,
                    Mode = CleaningMode.DryRun,
                    DataDirectory = @"C:\Games\SkyrimSE\Data",
                    StartedAtUtc = DateTimeOffset.UtcNow,
                    CompletedAtUtc = DateTimeOffset.UtcNow,
                    Results =
                    [
                        new PluginCleaningResult { Plugin = validMod, Status = CleaningStatus.AlreadyClean, PassesExecuted = 1 },
                        new PluginCleaningResult { Plugin = blockerMod, Status = CleaningStatus.Failed, ErrorMessage = "Missing required Master: MissingMaster.esm" }
                    ]
                });
            });

        await sut.InitializeAsync(ct);

        var validRow = sut.CleanPage.AllPlugins.Single(r => r.Plugin == validMod);
        var blockerRow = sut.CleanPage.AllPlugins.Single(r => r.Plugin == blockerMod);

        // Seed a stale prior RunStatus on the blocker row before starting the new run.
        blockerRow.ApplyCleaningResult(new PluginCleaningResult
        {
            Plugin = blockerMod,
            Status = CleaningStatus.Cleaned,
            PassesExecuted = 1
        });
        blockerRow.RunStatus.ShouldBe(CleaningStatus.Cleaned);

        validRow.IsQueued = true;
        blockerRow.IsQueued = true;
        sut.CleanPage.PlannedExecutionOrder.ShouldBe([validMod]);

        await sut.ExecuteQueuedRunAsync(CleaningMode.DryRun, ct);

        observedRunTotalPlugins.ShouldBe(2);
        observedStatusTotalPlugins.ShouldBe(2);
        observedBlockerLiveState.ShouldBe(CleaningLiveState.Queued);
        observedBlockerRunStatus.ShouldBeNull();
        blockerRow.RunStatus.ShouldBe(CleaningStatus.Failed);
    }

    [Fact]
    public void ReducedMotionAndHighContrast_PropagateToCleanExecutionStatusEffectiveIsIndeterminate()
    {
        var osAnimationDisabled = false;
        var probe = Substitute.For<IReducedMotionPlatformProbe>();
        probe.IsOsAnimationDisabled().Returns(_ => osAnimationDisabled);
        probe.IsOsHighContrastActive().Returns(false);
        var reducedMotion = new WindowsReducedMotionService(probe);

        using var sut = CreateWiredSut(
            reducedMotionService: reducedMotion,
            uiDispatcher: new ImmediateUiDispatcher());

        sut.IsReducedMotionEnabled.ShouldBeFalse();
        sut.CleanPage.IsReducedMotionEnabled.ShouldBeFalse();

        var plugin = PluginKey.Parse("Dawnguard.esm");
        sut.BeginRun(CleaningMode.DryRun, totalPlugins: 1);
        sut.CleanPage.BeginRun(CleaningMode.DryRun, [plugin]);
        sut.ApplyProgressEvent(new PluginPhaseProgressEvent
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            Plugin = plugin,
            PluginIndex = 0,
            Phase = CleaningPhase.LoadingMasters,
            IsIndeterminate = true,
            CompletedPlugins = 0,
            TotalPlugins = 1,
            OverallProgress = 0.15,
            TimestampUtc = DateTimeOffset.UtcNow
        });

        sut.CleanPage.ExecutionStatus.IsIndeterminate.ShouldBeTrue();
        sut.CleanPage.ExecutionStatus.EffectiveIsIndeterminate.ShouldBeTrue();

        // Activating High Contrast enables reduced motion and suppresses indeterminate animation.
        reducedMotion.SetHighContrastOverride(true);
        sut.IsReducedMotionEnabled.ShouldBeTrue();
        sut.CleanPage.IsReducedMotionEnabled.ShouldBeTrue();
        sut.CleanPage.ExecutionStatus.EffectiveIsIndeterminate.ShouldBeFalse();

        reducedMotion.SetHighContrastOverride(false);
        sut.IsReducedMotionEnabled.ShouldBeFalse();
        sut.CleanPage.ExecutionStatus.EffectiveIsIndeterminate.ShouldBeTrue();

        // OS Reduced Motion preference also disables indeterminate animation.
        osAnimationDisabled = true;
        reducedMotion.Refresh();
        sut.IsReducedMotionEnabled.ShouldBeTrue();
        sut.CleanPage.ExecutionStatus.EffectiveIsIndeterminate.ShouldBeFalse();
    }

    [Fact]
    public async Task StartupAndGameSwitch_PreloadPersistedReportHistoryWithoutLeavingClean_AndPushLiveRunIntoRecentRuns()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = PluginKey.Parse("ModA.esp");
        var loadOrderResolver = CreateMockLoadOrderResolver(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", [modA]);
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);
        var cleaningEngine = Substitute.For<ICleaningEngine>();
        var reportHistory = Substitute.For<IReportHistoryService>();

        var skyrimReports = Enumerable.Range(0, 12)
            .Select(i => CreatePersistedReport(
                TargetGame.SkyrimSE,
                Guid.NewGuid(),
                new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero).AddMinutes(-i),
                modA))
            .ToArray();

        reportHistory.ListReportsAsync(TargetGame.SkyrimSE, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ReportHistoryListResult(
                TargetGame.SkyrimSE,
                _sandboxRoot,
                skyrimReports,
                Array.Empty<ReportHistoryWarning>())));
        reportHistory.ListReportsAsync(TargetGame.Fallout4, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ReportHistoryListResult(
                TargetGame.Fallout4,
                _sandboxRoot,
                Array.Empty<PersistedCleaningReport>(),
                Array.Empty<ReportHistoryWarning>())));
        reportHistory.VerifyHistoricalActionsAsync(
                Arg.Any<PersistedCleaningReport>(),
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new HistoricalReportActionAvailability
            {
                IsDryRun = call.ArgAt<PersistedCleaningReport>(0).Report.Mode == CleaningMode.DryRun
            }));

        using var sut = CreateWiredSut(
            cleaningEngine: cleaningEngine,
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter,
            reportHistoryService: reportHistory,
            uiDispatcher: new ImmediateUiDispatcher());

        // Startup preloads up to 10 reports for SkyrimSE while landing on Clean.
        await sut.InitializeAsync(ct);

        sut.SelectedSection.ShouldBe(NavigationSection.Clean);
        sut.CurrentPageViewModel.ShouldBeSameAs(sut.CleanPage);
        sut.ReportPage.HasContent.ShouldBeTrue();
        sut.ReportPage.RecentRuns.Count.ShouldBe(ReportHistoryPersistOptions.DefaultMaxRetainedReports);
        sut.ReportPage.RecentReportCount.ShouldBe(ReportHistoryPersistOptions.DefaultMaxRetainedReports);
        sut.ReportPage.LatestRunReport!.RunId.ShouldBe(skyrimReports[0].Report.RunId);

        // Switching Target Game to Fallout 4 loads Fallout 4's empty history while staying on Clean.
        sut.SelectedGame = _fallout4;
        await Task.Delay(30, ct);

        sut.SelectedSection.ShouldBe(NavigationSection.Clean);
        sut.ReportPage.HasContent.ShouldBeFalse();
        sut.ReportPage.RecentRuns.ShouldBeEmpty();

        // Switching back to SkyrimSE reloads SkyrimSE's persisted reports while staying on Clean.
        sut.SelectedGame = _skyrim;
        await Task.Delay(30, ct);

        sut.SelectedSection.ShouldBe(NavigationSection.Clean);
        sut.ReportPage.HasContent.ShouldBeTrue();
        sut.ReportPage.RecentRuns.Count.ShouldBe(ReportHistoryPersistOptions.DefaultMaxRetainedReports);

        // Live run completion pushes the new run to the top of RecentRuns (still capped at 10) and auto-switches to Report.
        var liveRunId = Guid.NewGuid();
        var liveReport = new CleaningRunReport
        {
            RunId = liveRunId,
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
                    ItmCount = 1,
                    PassesExecuted = 1
                }
            ]
        };
        var livePersisted = new PersistedCleaningReport
        {
            FilePath = Path.Combine(_sandboxRoot, "live.json"),
            FileName = "live.json",
            FileSizeBytes = 512,
            Document = new JsonCleaningReportDocument { Report = liveReport, AppVersion = "1.0.0" }
        };
        reportHistory.GetLatestReportAsync(TargetGame.SkyrimSE, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<PersistedCleaningReport?>(livePersisted));
        cleaningEngine.ExecuteAsync(
                Arg.Any<CleaningQueueRequest>(),
                Arg.Any<IProgress<CleaningProgressEvent>?>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(liveReport));

        sut.CleanPage.AllPlugins.Single(r => r.Plugin == modA).IsQueued = true;
        await sut.ExecuteQueuedRunAsync(CleaningMode.LiveClean, ct);

        sut.SelectedSection.ShouldBe(NavigationSection.Report);
        sut.ReportPage.LatestRunReport!.RunId.ShouldBe(liveRunId);
        sut.ReportPage.RecentRuns[0].RunId.ShouldBe(liveRunId);
        sut.ReportPage.RecentRuns.Count.ShouldBe(ReportHistoryPersistOptions.DefaultMaxRetainedReports);
    }

    [Fact]
    public async Task LiveLogDrawer_DiagnosticContext_StaysSynchronizedAcrossStartupLootRefreshEnvironmentAndGameSwitch()
    {
        var ct = TestContext.Current.CancellationToken;
        var engineOptions = new CleaningEngineOptions();
        var diagBundleService = Substitute.For<IDiagnosticBundleService>();
        var skyrimEnvInitial = ViewModelTestHarness.CreateEnvironment(
            TargetGame.SkyrimSE,
            RuntimeEnvironmentKind.Mo2Usvfs,
            dataDirectory: @"C:\Games\SkyrimSE\Data");
        var falloutEnv = ViewModelTestHarness.CreateEnvironment(
            TargetGame.Fallout4,
            RuntimeEnvironmentKind.VortexDeployed,
            dataDirectory: @"D:\Games\Fallout4\Data");

        _discoveryService.ResolveEnvironment(TargetGame.SkyrimSE, Arg.Any<TargetGameSettings?>())
            .Returns(_ => skyrimEnvInitial);
        _discoveryService.ResolveEnvironment(TargetGame.Fallout4, Arg.Any<TargetGameSettings?>())
            .Returns(_ => falloutEnv);

        var skyrimLoot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(_sandboxRoot, TargetGame.SkyrimSE);
        var skyrimLootUpdated = await ViewModelTestHarness.CreateRealLootSnapshotAsync(_sandboxRoot, TargetGame.SkyrimSE);
        var falloutLoot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(_sandboxRoot, TargetGame.Fallout4);

        _lootMetadataService.LoadAsync(TargetGame.SkyrimSE, Arg.Any<LootLoadOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(skyrimLoot));
        _lootMetadataService.LoadAsync(TargetGame.Fallout4, Arg.Any<LootLoadOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(falloutLoot));
        _lootMetadataService.RefreshMasterlistAsync(TargetGame.SkyrimSE, true, Arg.Any<LootLoadOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LootRefreshResult(LootRefreshOutcome.Updated, skyrimLootUpdated)));

        using var sut = CreateWiredSut(
            diagnosticBundleService: diagBundleService,
            cleaningEngineOptions: engineOptions,
            uiDispatcher: new ImmediateUiDispatcher());

        sut.LiveLogDrawer.ShouldNotBeNull();
        sut.LiveLogDrawer!.CanExportDiagnosticBundle.ShouldBeTrue();

        var initialReq = sut.LiveLogDrawer.BuildDiagnosticBundleRequest();
        initialReq.TargetGame.ShouldBe(TargetGame.SkyrimSE);
        initialReq.GameEnvironment.ShouldBeSameAs(skyrimEnvInitial);
        initialReq.EngineOptions.ShouldBeSameAs(engineOptions);
        initialReq.LootSnapshot.ShouldBeNull();

        // After InitializeAsync, LOOT snapshot is populated on diagnostic context.
        await sut.InitializeAsync(ct);
        var afterInitReq = sut.LiveLogDrawer.BuildDiagnosticBundleRequest();
        afterInitReq.LootSnapshot.ShouldBeSameAs(skyrimLoot);

        // After manual LOOT refresh, diagnostic context picks up updated snapshot.
        await sut.QuietFooter.CheckLootUpdateCommand.ExecuteAsync(null);
        var afterLootRefreshReq = sut.LiveLogDrawer.BuildDiagnosticBundleRequest();
        afterLootRefreshReq.LootSnapshot.ShouldBeSameAs(skyrimLootUpdated);

        // After Target Game switch, diagnostic context reflects Fallout 4 environment and LOOT snapshot.
        sut.SelectedGame = _fallout4;
        await Task.Delay(30, ct);
        var afterSwitchReq = sut.LiveLogDrawer.BuildDiagnosticBundleRequest();
        afterSwitchReq.TargetGame.ShouldBe(TargetGame.Fallout4);
        afterSwitchReq.GameEnvironment.ShouldBeSameAs(falloutEnv);
        afterSwitchReq.LootSnapshot.ShouldBeSameAs(falloutLoot);
        afterSwitchReq.EngineOptions.ShouldBeSameAs(engineOptions);
    }

    [Fact]
    public async Task DryRunReport_RunLiveCleanWithSameQueue_SelectsAvailablePluginsInCleanSurfacesNoticeAndSwitchesToClean()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = PluginKey.Parse("ModA.esp");
        var modB = PluginKey.Parse("ModB.esp");
        var modC = PluginKey.Parse("ModC.esp");
        var missingMod = PluginKey.Parse("RemovedMod.esp");
        var loadOrderResolver = CreateMockLoadOrderResolver(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", [modA, modB, modC]);
        var queueSorter = new CleaningQueueSorter(loadOrderResolver);
        var reportHistory = Substitute.For<IReportHistoryService>();
        var uia = new UiaAnnouncementService(TimeSpan.Zero);
        var announcements = new List<UiaAnnouncement>();
        uia.Announced += (_, a) => announcements.Add(a);

        _skipListService.Evaluate(TargetGame.SkyrimSE, Arg.Any<PluginKey>())
            .Returns(call => new SkipListEvaluation
            {
                TargetGame = TargetGame.SkyrimSE,
                Plugin = call.ArgAt<PluginKey>(1),
                Decision = SkipListDecision.Cleanable
            });

        var dryRunPersisted = CreatePersistedReport(
            TargetGame.SkyrimSE,
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            modA,
            mode: CleaningMode.DryRun);

        const string expectedNotice = "1 originally queued Plugin is missing from the active Data/ directory (RemovedMod.esp).";
        reportHistory.ListReportsAsync(TargetGame.SkyrimSE, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ReportHistoryListResult(
                TargetGame.SkyrimSE,
                _sandboxRoot,
                [dryRunPersisted],
                Array.Empty<ReportHistoryWarning>())));
        reportHistory.VerifyHistoricalActionsAsync(
                Arg.Any<PersistedCleaningReport>(),
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new HistoricalReportActionAvailability
            {
                IsDryRun = true,
                CanRunLiveCleanWithSameQueue = true,
                AvailableQueuePlugins = [modA, modC],
                MissingQueuePlugins = [missingMod],
                DryRunQueueNotice = expectedNotice
            }));

        using var sut = CreateWiredSut(
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: queueSorter,
            reportHistoryService: reportHistory,
            uiaAnnouncementService: uia,
            uiDispatcher: new ImmediateUiDispatcher());

        await sut.InitializeAsync(ct);

        // Pre-select ModB on Clean, then navigate to Report to trigger "Run Live Clean with Same Queue".
        sut.CleanPage.AllPlugins.Single(r => r.Plugin == modB).IsQueued = true;
        sut.NavigateToSection(NavigationSection.Report);
        sut.SelectedSection.ShouldBe(NavigationSection.Report);
        sut.ReportPage.RunLiveCleanWithSameQueueCommand.CanExecute(null).ShouldBeTrue();

        sut.ReportPage.RunLiveCleanWithSameQueueCommand.Execute(null);

        sut.SelectedSection.ShouldBe(NavigationSection.Clean);
        sut.IsRunActive.ShouldBeFalse(); // Must never silently auto-start Live Clean
        sut.CleanPage.GetQueuedPluginsForExecution().ShouldBe([modA, modC]);
        sut.CleanPage.AllPlugins.Single(r => r.Plugin == modB).IsQueued.ShouldBeFalse();
        sut.EnvironmentRibbon.QueuedPluginCount.ShouldBe(2);
        sut.CleanPage.StatusMessage.ShouldNotBeNull();
        sut.CleanPage.StatusMessage!.ShouldContain(expectedNotice);
        announcements.ShouldContain(a =>
            a.Category == "queue-selection"
            && a.Message.Contains(expectedNotice, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReportBackupRestored_RefreshesCleanQueueBackupsPageAndReportActionAvailability()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = PluginKey.Parse("ModA.esp");
        var resolveCount = 0;
        var loadOrderResolver = Substitute.For<ILoadOrderResolver>();
        loadOrderResolver.Resolve(Arg.Any<LoadOrderResolutionRequest>())
            .Returns(call =>
            {
                resolveCount++;
                var req = call.ArgAt<LoadOrderResolutionRequest>(0);
                var entry = CreateLoadOrderEntry(req.DataDirectory, modA, 0);
                return new ResolvedLoadOrder(
                    req.TargetGame,
                    req.DataDirectory,
                    null,
                    null,
                    [entry],
                    Array.Empty<UnreadablePluginDiagnostic>());
            });
        loadOrderResolver.ResolveTransitiveMasters(Arg.Any<ResolvedLoadOrder>(), Arg.Any<PluginKey>())
            .Returns(call =>
            {
                var lo = call.ArgAt<ResolvedLoadOrder>(0);
                var target = call.ArgAt<PluginKey>(1);
                return lo.TryGetPlugin(target, out var entry)
                    ? TransitiveMasterClosure.Success(target, Array.Empty<ResolvedLoadOrderEntry>(), [entry])
                    : TransitiveMasterClosure.TargetMissing(target, lo.DataDirectory);
            });

        _skipListService.Evaluate(TargetGame.SkyrimSE, Arg.Any<PluginKey>())
            .Returns(call => new SkipListEvaluation
            {
                TargetGame = TargetGame.SkyrimSE,
                Plugin = call.ArgAt<PluginKey>(1),
                Decision = SkipListDecision.Cleanable
            });

        var backupRunId = Guid.NewGuid();
        var backupDir = Path.Combine(_sandboxRoot, "backup-run");
        Directory.CreateDirectory(backupDir);

        var persisted = CreatePersistedReport(
            TargetGame.SkyrimSE,
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            modA,
            backupRunId: backupRunId);

        var verifyCalls = 0;
        var reportHistory = Substitute.For<IReportHistoryService>();
        reportHistory.ListReportsAsync(TargetGame.SkyrimSE, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ReportHistoryListResult(
                TargetGame.SkyrimSE,
                _sandboxRoot,
                [persisted],
                Array.Empty<ReportHistoryWarning>())));
        reportHistory.VerifyHistoricalActionsAsync(
                Arg.Any<PersistedCleaningReport>(),
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                verifyCalls++;
                return Task.FromResult(new HistoricalReportActionAvailability
                {
                    HasBackup = true,
                    BackupRunId = backupRunId,
                    ResolvedBackupDirectory = backupDir,
                    CanUndoWholeRun = true,
                    CanOpenBackupFolder = true
                });
            });

        var backupService = Substitute.For<IBackupService>();
        var restorePlan = new BackupRestorePlan(
            RunDirectoryPath: backupDir,
            Manifest: new BackupManifest
            {
                RunId = backupRunId,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                TargetGame = TargetGame.SkyrimSE,
                DataPath = @"C:\Games\SkyrimSE\Data"
            },
            ActiveDataDirectory: @"C:\Games\SkyrimSE\Data",
            IsDataPathMismatch: false,
            Items: Array.Empty<BackupRestorePlanItem>(),
            Warnings: Array.Empty<BackupRestoreWarning>(),
            MasterDependentAdvisories: Array.Empty<BackupMasterDependentAdvisory>());
        backupService.PlanRunRestoreAsync(backupDir, @"C:\Games\SkyrimSE\Data", null, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(restorePlan));
        backupService.RestoreRunAsync(backupDir, @"C:\Games\SkyrimSE\Data", Arg.Any<BackupRestoreConfirmationOptions?>(), Arg.Any<IReadOnlyList<PluginKey>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BackupRestoreResult(
                RunDirectoryPath: backupDir,
                ActiveDataDirectory: @"C:\Games\SkyrimSE\Data",
                Outcomes: [new BackupPluginRestoreOutcome(modA, BackupRestoreItemStatus.Restored, @"C:\Games\SkyrimSE\Data\ModA.esp", DateTimeOffset.UtcNow)],
                MasterDependentAdvisories: Array.Empty<BackupMasterDependentAdvisory>())));

        var interaction = Substitute.For<IReportInteractionService>();
        interaction.ConfirmBackupRestoreAsync(restorePlan, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BackupRestoreConfirmationOptions?>(BackupRestoreConfirmationOptions.Default));

        using var sut = CreateWiredSut(
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: new CleaningQueueSorter(loadOrderResolver),
            reportHistoryService: reportHistory,
            backupService: backupService,
            uiDispatcher: new ImmediateUiDispatcher());
        sut.ReportPage.InteractionService = interaction;

        var backupsRefreshCount = 0;
        sut.BackupsPage.RefreshRequested += (_, _) => backupsRefreshCount++;

        await sut.InitializeAsync(ct);
        sut.CleanPage.AllPlugins.Single(r => r.Plugin == modA).IsQueued = true;

        var resolvesBeforeRestore = resolveCount;
        var verifyCallsBeforeRestore = verifyCalls;

        await sut.ReportPage.UndoWholeRunCommand.ExecuteAsync(null);
        await Task.Delay(30, ct);

        resolveCount.ShouldBeGreaterThan(resolvesBeforeRestore);
        sut.CleanPage.AllPlugins.Single(r => r.Plugin == modA).IsQueued.ShouldBeTrue();
        backupsRefreshCount.ShouldBe(1);
        verifyCalls.ShouldBeGreaterThan(verifyCallsBeforeRestore);
    }

    [Fact]
    public async Task LiveLogDrawer_HeightPersistence_RespectsEchoGuardAndSyncsExternalSettingsUpdates()
    {
        var ct = TestContext.Current.CancellationToken;
        var initialSettings = new InMemorySettingsService(new AppSettings
        {
            Ui = UiPreferences.Default with { LogDrawerHeight = 290 }
        });

        using var sut = new MainWindowViewModel(
            _gameRegistry,
            initialSettings,
            LaunchOptions.Empty,
            _discoveryService,
            _skipListService,
            _lootMetadataService,
            _alternateOutputService,
            _diskSpaceProbe,
            _platformShell,
            themeService: Substitute.For<IThemeService>(),
            activeRunCloseGuard: new ActiveRunCloseGuard(),
            uiaAnnouncementService: new UiaAnnouncementService(),
            reducedMotionService: Substitute.For<IReducedMotionService>(),
            logRingBuffer: new LogRingBuffer(),
            logSinkHealthMonitor: new LogSinkHealthMonitor(),
            appPaths: Substitute.For<IAppPaths>(),
            uiDispatcher: new ImmediateUiDispatcher());

        sut.IsLogDrawerExpanded.ShouldBeFalse();
        sut.LogDrawerHeight.ShouldBe(290);
        sut.LiveLogDrawer!.DrawerHeight.ShouldBe(290);

        var drawerHeightChangeCount = 0;
        sut.LiveLogDrawer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LiveLogDrawerViewModel.DrawerHeight))
            {
                drawerHeightChangeCount++;
            }
        };

        // Committing height from drawer updates settings and MainWindowViewModel without echo-applying back.
        await sut.LiveLogDrawer.CommitDrawerHeightAsync(360, ct);

        initialSettings.Current.Ui.LogDrawerHeight.ShouldBe(360);
        sut.LogDrawerHeight.ShouldBe(360);
        sut.LiveLogDrawer.DrawerHeight.ShouldBe(360);
        drawerHeightChangeCount.ShouldBe(1);

        // External settings change updates both MainWindowViewModel and LiveLogDrawer.
        await initialSettings.UpdateAsync(
            static s => s with { Ui = s.Ui with { LogDrawerHeight = 410 } },
            ct);

        sut.LogDrawerHeight.ShouldBe(410);
        sut.LiveLogDrawer.DrawerHeight.ShouldBe(410);
        drawerHeightChangeCount.ShouldBe(2);
    }

    [Fact]
    public async Task LaunchAndManualUpdateCheck_SyncQuietFooterAndSettingsBidirectionally_AndForwardDismissal()
    {
        var ct = TestContext.Current.CancellationToken;
        var v200Release = new AppUpdateReleaseInfo(
            Version: "2.0.0",
            TagName: "v2.0.0",
            ReleaseUrl: new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v2.0.0"),
            Title: "AutoQACNative v2.0.0",
            Summary: "Faster cleaning and improved reporting");
        var v210Release = new AppUpdateReleaseInfo(
            Version: "2.1.0",
            TagName: "v2.1.0",
            ReleaseUrl: new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v2.1.0"),
            Title: "AutoQACNative v2.1.0",
            Summary: "New backup improvements");

        var updateChecker = Substitute.For<IAppUpdateChecker>();
        updateChecker.CurrentVersion.Returns("1.0.0");
        updateChecker.CheckOnLaunchAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AppUpdateCheckResult(
                Status: AppUpdateCheckStatus.UpdateAvailable,
                Mode: AppUpdateCheckMode.Launch,
                CurrentVersion: "1.0.0",
                CurrentBuildIsPrerelease: false,
                AvailableUpdate: v200Release,
                IsDismissed: false,
                StatusMessage: "Update v2.0.0 available.")));
        _ = updateChecker.DismissVersionAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => _settingsService.UpdateAsync(
                s => s with { DismissedUpdateVersion = call.ArgAt<string>(0) },
                call.ArgAt<CancellationToken>(1)));

        using var sut = CreateWiredSut(
            uiDispatcher: new ImmediateUiDispatcher(),
            appUpdateChecker: updateChecker);

        await sut.InitializeAsync(ct);
        var launchTask = sut.LaunchUpdateCheckTask.ShouldNotBeNull();
        await launchTask.WaitAsync(TimeSpan.FromSeconds(2), ct);

        // Launch check surfaces quiet pill + Settings notice, never escalating to SafetyBanners.
        sut.QuietFooter.IsAppUpdatePillVisible.ShouldBeTrue();
        sut.QuietFooter.AppUpdatePillLabel.ShouldBe("Update v2.0.0 available");
        sut.SettingsPage.HasAvailableUpdate.ShouldBeTrue();
        sut.SettingsPage.IsAvailableUpdateDismissed.ShouldBeFalse();
        sut.SafetyBanners.HasBanners.ShouldBeFalse();

        // Dismissing in QuietFooter forwards to IAppUpdateChecker and syncs SettingsPage.
        await sut.QuietFooter.DismissAppUpdateCommand.ExecuteAsync(null);
        await updateChecker.Received(1).DismissVersionAsync("2.0.0", Arg.Any<CancellationToken>());
        _settingsService.Current.DismissedUpdateVersion.ShouldBe("2.0.0");
        sut.QuietFooter.IsAppUpdatePillVisible.ShouldBeFalse();
        sut.SettingsPage.IsAvailableUpdateDismissed.ShouldBeTrue();
        sut.SettingsPage.CanDismissAvailableUpdate.ShouldBeFalse();

        // Manual check in Settings finding a newer version (v2.1.0) re-surfaces the quiet footer pill.
        updateChecker.CheckManuallyAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AppUpdateCheckResult(
                Status: AppUpdateCheckStatus.UpdateAvailable,
                Mode: AppUpdateCheckMode.Manual,
                CurrentVersion: "1.0.0",
                CurrentBuildIsPrerelease: false,
                AvailableUpdate: v210Release,
                IsDismissed: false,
                StatusMessage: "Update v2.1.0 is available.")));

        await sut.SettingsPage.CheckForUpdatesCommand.ExecuteAsync(null);
        sut.QuietFooter.IsAppUpdatePillVisible.ShouldBeTrue();
        sut.QuietFooter.AppUpdatePillLabel.ShouldBe("Update v2.1.0 available");
        sut.SettingsPage.HasAvailableUpdate.ShouldBeTrue();
        sut.SettingsPage.IsAvailableUpdateDismissed.ShouldBeFalse();

        // Dismissing in Settings forwards to IAppUpdateChecker and hides the quiet footer pill.
        await sut.SettingsPage.DismissAvailableUpdateCommand.ExecuteAsync(null);
        await updateChecker.Received(1).DismissVersionAsync("2.1.0", Arg.Any<CancellationToken>());
        _settingsService.Current.DismissedUpdateVersion.ShouldBe("2.1.0");
        sut.SettingsPage.IsAvailableUpdateDismissed.ShouldBeTrue();
        sut.QuietFooter.IsAppUpdatePillVisible.ShouldBeFalse();

        // Manual check reporting UpToDate clears the quiet footer pill.
        updateChecker.CheckManuallyAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AppUpdateCheckResult(
                Status: AppUpdateCheckStatus.UpToDate,
                Mode: AppUpdateCheckMode.Manual,
                CurrentVersion: "2.1.0",
                CurrentBuildIsPrerelease: false,
                StatusMessage: "You are up to date (v2.1.0).")));

        await sut.SettingsPage.CheckForUpdatesCommand.ExecuteAsync(null);
        sut.QuietFooter.AvailableAppUpdate.ShouldBeNull();
        sut.QuietFooter.IsAppUpdatePillVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task LaunchUpdateCheck_RemainsSilentOnFailuresAndCancelsInFlightCheckOnDispose()
    {
        var ct = TestContext.Current.CancellationToken;
        var startedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedCancelTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var checker = Substitute.For<IAppUpdateChecker>();
        checker.CheckOnLaunchAsync(Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var token = call.ArgAt<CancellationToken>(0);
                startedTcs.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                catch (OperationCanceledException)
                {
                    observedCancelTcs.TrySetResult();
                    throw;
                }

                return new AppUpdateCheckResult(
                    AppUpdateCheckStatus.Failed,
                    AppUpdateCheckMode.Launch,
                    "1.0.0",
                    false);
            });

        var sut = CreateWiredSut(
            uiDispatcher: new ImmediateUiDispatcher(),
            appUpdateChecker: checker);

        // InitializeAsync must return without blocking on the in-flight launch check.
        await sut.InitializeAsync(ct);
        await startedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);

        sut.Dispose();
        await observedCancelTcs.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
        sut.QuietFooter.IsAppUpdatePillVisible.ShouldBeFalse();
        sut.SafetyBanners.HasBanners.ShouldBeFalse();

        // Silent failure result never surfaces banners or Settings error status.
        var failingChecker = Substitute.For<IAppUpdateChecker>();
        failingChecker.CheckOnLaunchAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AppUpdateCheckResult(
                AppUpdateCheckStatus.RateLimited,
                AppUpdateCheckMode.Launch,
                "1.0.0",
                false,
                HttpStatusCode: 429)));

        using var sut2 = CreateWiredSut(
            uiDispatcher: new ImmediateUiDispatcher(),
            appUpdateChecker: failingChecker);
        await sut2.InitializeAsync(ct);
        await sut2.LaunchUpdateCheckTask!.WaitAsync(TimeSpan.FromSeconds(2), ct);

        sut2.QuietFooter.IsAppUpdatePillVisible.ShouldBeFalse();
        sut2.SafetyBanners.HasBanners.ShouldBeFalse();
        sut2.SettingsPage.UpdateCheckStatus.ShouldBe(SettingsUpdateCheckStatus.Idle);
    }

    [Fact]
    public async Task LaunchUpdateCheck_DeferredUiCallbackAfterCtsDisposed_DoesNotThrowAndPropagatesUpdate()
    {
        var ct = TestContext.Current.CancellationToken;
        var deferredDispatcher = new DeferredUiDispatcher();
        var release = new AppUpdateReleaseInfo(
            Version: "3.0.0",
            TagName: "v3.0.0",
            ReleaseUrl: new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v3.0.0"),
            Title: "AutoQACNative v3.0.0",
            Summary: "Major release");

        var checker = Substitute.For<IAppUpdateChecker>();
        checker.CurrentVersion.Returns("1.0.0");
        checker.CheckOnLaunchAsync(Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                await Task.Yield();
                return new AppUpdateCheckResult(
                    AppUpdateCheckStatus.UpdateAvailable,
                    AppUpdateCheckMode.Launch,
                    "1.0.0",
                    CurrentBuildIsPrerelease: false,
                    AvailableUpdate: release,
                    IsDismissed: false,
                    StatusMessage: "Update v3.0.0 available.");
            });

        using var sut = CreateWiredSut(
            uiDispatcher: deferredDispatcher,
            appUpdateChecker: checker);

        await sut.InitializeAsync(ct);
        var launchTask = sut.LaunchUpdateCheckTask.ShouldNotBeNull();
        await launchTask.WaitAsync(TimeSpan.FromSeconds(2), ct);

        // LaunchUpdateCheckTask has finished and disposed its CancellationTokenSource,
        // while the posted UI callback is still queued on the UI dispatcher.
        deferredDispatcher.PendingCount.ShouldBeGreaterThan(0);

        Should.NotThrow(() => deferredDispatcher.Flush());

        sut.QuietFooter.IsAppUpdatePillVisible.ShouldBeTrue();
        sut.QuietFooter.AppUpdatePillLabel.ShouldBe("Update v3.0.0 available");
        sut.SettingsPage.HasAvailableUpdate.ShouldBeTrue();
        sut.SettingsPage.AvailableUpdateVersionLabel.ShouldBe("Update v3.0.0 available");
        sut.SettingsPage.IsAvailableUpdateDismissed.ShouldBeFalse();
    }

    [Fact]
    public async Task SkipListPage_ResetCorruptSkipListAndAddRule_ClearsSafetyBannerUnblocksRibbonAndUpdatesCleanQueue()
    {
        var ct = TestContext.Current.CancellationToken;
        var appDir = Path.Combine(_sandboxRoot, "app");
        var cfgDir = Path.Combine(_sandboxRoot, "config");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(cfgDir);

        var appPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = cfgDir,
            LocalAppDataDirectory = Path.Combine(_sandboxRoot, "local"),
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });

        await File.WriteAllTextAsync(appPaths.SkipListFilePath, "{ invalid json", ct);

        var realSkipList = new SkipListService(appPaths, _gameRegistry);
        var modA = PluginKey.Parse("ModA.esp");
        var loadOrderResolver = CreateMockLoadOrderResolver(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", [modA]);

        var skipListInteraction = Substitute.For<ISkipListInteractionService>();
        skipListInteraction.ConfirmCorruptResetAsync(Arg.Any<SkipListCorruptResetConfirmationRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new SkipListCorruptResetConfirmationResult(Confirmed: true, QuarantineCorruptCopy: true)));

        using var sut = new MainWindowViewModel(
            _gameRegistry,
            _settingsService,
            LaunchOptions.Empty,
            _discoveryService,
            realSkipList,
            _lootMetadataService,
            _alternateOutputService,
            _diskSpaceProbe,
            _platformShell,
            themeService: Substitute.For<IThemeService>(),
            activeRunCloseGuard: new ActiveRunCloseGuard(),
            uiaAnnouncementService: new UiaAnnouncementService(),
            reducedMotionService: Substitute.For<IReducedMotionService>(),
            logRingBuffer: new LogRingBuffer(),
            logSinkHealthMonitor: new LogSinkHealthMonitor(),
            appPaths: appPaths,
            cleanPage: null,
            cleaningEngine: null,
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: new CleaningQueueSorter(loadOrderResolver),
            uiDispatcher: new ImmediateUiDispatcher());
        sut.SkipListPage.InteractionService = skipListInteraction;

        await sut.InitializeAsync(ct);

        sut.SkipListPage.IsSkipListCorrupt.ShouldBeTrue();
        sut.SafetyBanners.IsExecutionBlocked.ShouldBeTrue();
        sut.EnvironmentRibbon.IsExecutionBlocked.ShouldBeTrue();
        sut.CleanPage.IsSkipListCorrupt.ShouldBeTrue();

        // Reset corrupt skiplist.json via SkipListPage -> clears banner, unblocks ribbon, restores Clean queue eligibility.
        await sut.SkipListPage.ResetCorruptSkipListCommand.ExecuteAsync(null);

        sut.SkipListPage.IsSkipListCorrupt.ShouldBeFalse();
        sut.SafetyBanners.IsExecutionBlocked.ShouldBeFalse();
        sut.SafetyBanners.HasBanners.ShouldBeFalse();
        sut.EnvironmentRibbon.IsExecutionBlocked.ShouldBeFalse();
        sut.CleanPage.IsSkipListCorrupt.ShouldBeFalse();
        sut.CleanPage.AllPlugins.Single(r => r.Plugin == modA).IsSkipListBlocked.ShouldBeFalse();

        // Adding a custom Skip List rule in SkipListPage immediately propagates to CleanPage.
        sut.SkipListPage.NewRulePattern = "ModA.esp";
        sut.SkipListPage.NewRuleReason = "Intentional ITMs";
        await sut.SkipListPage.AddRuleCommand.ExecuteAsync(null);

        sut.CleanPage.AllPlugins.Single(r => r.Plugin == modA).IsSkipListBlocked.ShouldBeTrue();
        sut.CleanPage.AllPlugins.Single(r => r.Plugin == modA).ProtectionDecision.ShouldBe(SkipListDecision.SkippedByUserRule);
    }

    [Fact]
    public async Task SettingsPage_LiveLoggingSwitch_BackupAndPathSettings_AndLootSettings_PropagateAcrossShell()
    {
        var ct = TestContext.Current.CancellationToken;
        var levelController = new SerilogLoggingLevelController(initialVerboseDiagnosticLogging: false);
        var backupService = Substitute.For<IBackupService>();
        backupService.ResolveBackupRoot(Arg.Any<string?>())
            .Returns(call => call.ArgAt<string?>(0) ?? Path.Combine(_sandboxRoot, "default-backups"));
        backupService.ResolveTargetGameBackupDirectory(Arg.Any<TargetGame>(), Arg.Any<string?>())
            .Returns(call => Path.Combine(call.ArgAt<string?>(1) ?? Path.Combine(_sandboxRoot, "default-backups"), call.ArgAt<TargetGame>(0).ToString()));
        backupService.ListRunsAsync(Arg.Any<TargetGame>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new BackupRunListResult(
                call.ArgAt<TargetGame>(0),
                Path.Combine(call.ArgAt<string?>(2) ?? Path.Combine(_sandboxRoot, "default-backups"), call.ArgAt<TargetGame>(0).ToString()),
                Array.Empty<BackupRunInfo>(),
                TotalDiskUsageBytes: 0,
                Array.Empty<BackupRunWarning>())));

        var lootLoadCount = 0;
        var snapshot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(_sandboxRoot, TargetGame.SkyrimSE);
        _lootMetadataService.LoadAsync(TargetGame.SkyrimSE, Arg.Any<LootLoadOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                lootLoadCount++;
                return Task.FromResult(snapshot);
            });

        using var sut = CreateWiredSut(
            backupService: backupService,
            uiDispatcher: new ImmediateUiDispatcher(),
            loggingLevelController: levelController);

        await sut.InitializeAsync(ct);

        // Live Serilog LoggingLevelSwitch toggles without restart.
        levelController.LevelSwitch.MinimumLevel.ShouldBe(LogEventLevel.Information);
        sut.SettingsPage.VerboseDiagnosticLogging = true;
        levelController.LevelSwitch.MinimumLevel.ShouldBe(LogEventLevel.Debug);

        // Disabling backups in Settings propagates to SafetyBanners, EnvironmentRibbon, and BackupsPage.
        sut.SettingsPage.BackupEnabled = false;
        sut.SafetyBanners.HasCriticalBanner.ShouldBeTrue();
        sut.EnvironmentRibbon.BackupEnabled.ShouldBeFalse();
        sut.BackupsPage.IsBackupEnabled.ShouldBeFalse();

        // Changing Backup root override refreshes BackupsPage with the new root.
        var customBackupRoot = Path.Combine(_sandboxRoot, "custom-backups");
        sut.SettingsPage.BackupRootOverride = customBackupRoot;
        await Task.Delay(30, ct);
        sut.BackupsPage.BackupDirectoryPath.ShouldBe(Path.Combine(customBackupRoot, nameof(TargetGame.SkyrimSE)));

        // Changing LOOT settings reloads QuietFooter LOOT metadata.
        var lootLoadsBefore = lootLoadCount;
        sut.SettingsPage.EnableLootUserlist = false;
        await Task.Delay(30, ct);
        lootLoadCount.ShouldBeGreaterThan(lootLoadsBefore);
    }

    [Fact]
    public async Task BackupsPage_RestoreAndDelete_RefreshCleanAndReport_AndActiveRunLocksAllFivePages()
    {
        var ct = TestContext.Current.CancellationToken;
        var modA = PluginKey.Parse("ModA.esp");
        var resolveCount = 0;
        var loadOrderResolver = Substitute.For<ILoadOrderResolver>();
        loadOrderResolver.Resolve(Arg.Any<LoadOrderResolutionRequest>())
            .Returns(call =>
            {
                resolveCount++;
                var req = call.ArgAt<LoadOrderResolutionRequest>(0);
                var entry = CreateLoadOrderEntry(req.DataDirectory, modA, 0);
                return new ResolvedLoadOrder(req.TargetGame, req.DataDirectory, null, null, [entry], Array.Empty<UnreadablePluginDiagnostic>());
            });
        loadOrderResolver.ResolveTransitiveMasters(Arg.Any<ResolvedLoadOrder>(), Arg.Any<PluginKey>())
            .Returns(call =>
            {
                var lo = call.ArgAt<ResolvedLoadOrder>(0);
                var target = call.ArgAt<PluginKey>(1);
                return lo.TryGetPlugin(target, out var entry)
                    ? TransitiveMasterClosure.Success(target, Array.Empty<ResolvedLoadOrderEntry>(), [entry])
                    : TransitiveMasterClosure.TargetMissing(target, lo.DataDirectory);
            });
        _skipListService.Evaluate(TargetGame.SkyrimSE, Arg.Any<PluginKey>())
            .Returns(call => new SkipListEvaluation
            {
                TargetGame = TargetGame.SkyrimSE,
                Plugin = call.ArgAt<PluginKey>(1),
                Decision = SkipListDecision.Cleanable
            });

        var runId = Guid.NewGuid();
        var runDir = Path.Combine(_sandboxRoot, "backups", "SkyrimSE", "2026-12-03_10-00-00");
        Directory.CreateDirectory(runDir);
        var backupFilePath = Path.Combine(runDir, "ModA.esp");
        await File.WriteAllBytesAsync(backupFilePath, [1, 2, 3, 4], ct);

        var pluginEntry = new BackupPluginEntry
        {
            PluginFileName = "ModA.esp",
            PreCleanCrc32 = 0x11223344,
            PostCleanCrc32 = 0x55667788,
            PreCleanFileSize = 4,
            PostCleanFileSize = 4
        };

        var manifest = new BackupManifest
        {
            RunId = runId,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            TargetGame = TargetGame.SkyrimSE,
            DataPath = @"C:\Games\SkyrimSE\Data",
            Plugins = [pluginEntry]
        };

        var runInfo = new BackupRunInfo(
            RunDirectoryPath: runDir,
            FolderName: "2026-12-03_10-00-00",
            Manifest: manifest,
            TotalSizeBytes: 4,
            Plugins:
            [
                new BackupPluginStatus(
                    pluginEntry,
                    backupFilePath,
                    BackupFileExists: true,
                    DiskState: BackupDiskState.MatchesPostClean,
                    CurrentDiskCrc32: 0x55667788)
            ]);

        var listResult = new BackupRunListResult(
            TargetGame.SkyrimSE,
            Path.Combine(_sandboxRoot, "backups", "SkyrimSE"),
            [runInfo],
            TotalDiskUsageBytes: 4,
            Array.Empty<BackupRunWarning>());

        var restorePlan = new BackupRestorePlan(
            RunDirectoryPath: runDir,
            Manifest: manifest,
            ActiveDataDirectory: @"C:\Games\SkyrimSE\Data",
            IsDataPathMismatch: false,
            Items:
            [
                new BackupRestorePlanItem(
                    pluginEntry,
                    backupFilePath,
                    @"C:\Games\SkyrimSE\Data\ModA.esp",
                    BackupIntegrityValid: true,
                    ActualBackupCrc32: 0x11223344,
                    DiskState: BackupDiskState.MatchesPostClean,
                    CurrentDiskCrc32: 0x55667788,
                    Warnings: Array.Empty<BackupRestoreWarning>())
            ],
            Warnings: Array.Empty<BackupRestoreWarning>(),
            MasterDependentAdvisories: Array.Empty<BackupMasterDependentAdvisory>());

        var backupService = Substitute.For<IBackupService>();
        backupService.ResolveTargetGameBackupDirectory(TargetGame.SkyrimSE, Arg.Any<string?>())
            .Returns(Path.Combine(_sandboxRoot, "backups", "SkyrimSE"));
        backupService.ListRunsAsync(TargetGame.SkyrimSE, Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(listResult));
        backupService.PlanRunRestoreAsync(runDir, @"C:\Games\SkyrimSE\Data", null, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(restorePlan));
        backupService.RestoreRunAsync(runDir, @"C:\Games\SkyrimSE\Data", Arg.Any<BackupRestoreConfirmationOptions?>(), null, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BackupRestoreResult(
                runDir,
                @"C:\Games\SkyrimSE\Data",
                [new BackupPluginRestoreOutcome(modA, BackupRestoreItemStatus.Restored, @"C:\Games\SkyrimSE\Data\ModA.esp", DateTimeOffset.UtcNow)],
                Array.Empty<BackupMasterDependentAdvisory>())));
        backupService.DeleteRunAsync(TargetGame.SkyrimSE, runDir, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BackupDeleteResult(DeletedRunCount: 1, BytesFreed: 4)));

        var verifyCalls = 0;
        var persistedReport = CreatePersistedReport(TargetGame.SkyrimSE, runId, DateTimeOffset.UtcNow, modA, backupRunId: runId);
        var reportHistory = Substitute.For<IReportHistoryService>();
        reportHistory.ListReportsAsync(TargetGame.SkyrimSE, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ReportHistoryListResult(TargetGame.SkyrimSE, _sandboxRoot, [persistedReport], Array.Empty<ReportHistoryWarning>())));
        reportHistory.VerifyHistoricalActionsAsync(Arg.Any<PersistedCleaningReport>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                verifyCalls++;
                return Task.FromResult(new HistoricalReportActionAvailability
                {
                    HasBackup = true,
                    BackupRunId = runId,
                    ResolvedBackupDirectory = runDir,
                    CanUndoWholeRun = true,
                    CanOpenBackupFolder = true
                });
            });

        var backupsInteraction = Substitute.For<IBackupsInteractionService>();
        backupsInteraction.ConfirmBackupRestoreAsync(Arg.Any<BackupRestoreDialogRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BackupRestoreDialogResult?>(
                new BackupRestoreDialogResult(BackupRestoreConfirmationOptions.Default, IncludeMasterDependents: false)));
        backupsInteraction.ConfirmAsync(Arg.Any<BackupsConfirmationRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));

        using var sut = CreateWiredSut(
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: new CleaningQueueSorter(loadOrderResolver),
            reportHistoryService: reportHistory,
            backupService: backupService,
            uiDispatcher: new ImmediateUiDispatcher());
        sut.BackupsPage.InteractionService = backupsInteraction;

        await sut.InitializeAsync(ct);
        sut.BackupsPage.Runs.Count.ShouldBe(1);

        // Active-run locking propagates across all 5 pages.
        sut.BeginRun(CleaningMode.LiveClean, totalPlugins: 1);
        sut.CleanPage.IsRunActive.ShouldBeTrue();
        sut.ReportPage.IsRunActive.ShouldBeTrue();
        sut.BackupsPage.IsRunActive.ShouldBeTrue();
        sut.BackupsPage.ClearAllCommand.CanExecute(null).ShouldBeFalse();
        sut.SkipListPage.IsRunActive.ShouldBeTrue();
        sut.SkipListPage.AddRuleCommand.CanExecute(null).ShouldBeFalse();
        sut.SettingsPage.IsRunActive.ShouldBeTrue();
        sut.SettingsPage.CanEditRunConfiguration.ShouldBeFalse();

        sut.CompleteRun(autoSwitchToReport: false);
        sut.CleanPage.IsRunActive.ShouldBeFalse();
        sut.ReportPage.IsRunActive.ShouldBeFalse();
        sut.BackupsPage.IsRunActive.ShouldBeFalse();
        sut.SkipListPage.IsRunActive.ShouldBeFalse();
        sut.SettingsPage.IsRunActive.ShouldBeFalse();
        sut.SettingsPage.CanEditRunConfiguration.ShouldBeTrue();

        // Restoring from BackupsPage refreshes CleanPage queue and ReportPage action availability.
        var resolvesBeforeRestore = resolveCount;
        var verifiesBeforeRestore = verifyCalls;
        await sut.BackupsPage.UndoRunCommand.ExecuteAsync(sut.BackupsPage.Runs[0]);
        await Task.Delay(30, ct);
        resolveCount.ShouldBeGreaterThan(resolvesBeforeRestore);
        verifyCalls.ShouldBeGreaterThan(verifiesBeforeRestore);

        // Deleting a run from BackupsPage refreshes ReportPage action availability.
        var verifiesBeforeDelete = verifyCalls;
        await sut.BackupsPage.DeleteRunCommand.ExecuteAsync(sut.BackupsPage.Runs[0]);
        await Task.Delay(30, ct);
        verifyCalls.ShouldBeGreaterThan(verifiesBeforeDelete);
    }

    private MainWindowViewModel CreateWiredSut(
        ICleaningEngine? cleaningEngine = null,
        ILoadOrderResolver? loadOrderResolver = null,
        ICleaningQueueSorter? cleaningQueueSorter = null,
        IReportHistoryService? reportHistoryService = null,
        IUiaAnnouncementService? uiaAnnouncementService = null,
        IUiDispatcher? uiDispatcher = null,
        IReducedMotionService? reducedMotionService = null,
        IBackupService? backupService = null,
        IDiagnosticBundleService? diagnosticBundleService = null,
        CleaningEngineOptions? cleaningEngineOptions = null,
        IAppUpdateChecker? appUpdateChecker = null,
        ILoggingLevelController? loggingLevelController = null)
        => new(
            _gameRegistry,
            _settingsService,
            LaunchOptions.Empty,
            _discoveryService,
            _skipListService,
            _lootMetadataService,
            _alternateOutputService,
            _diskSpaceProbe,
            _platformShell,
            themeService: Substitute.For<IThemeService>(),
            activeRunCloseGuard: new ActiveRunCloseGuard(),
            uiaAnnouncementService: uiaAnnouncementService ?? new UiaAnnouncementService(),
            reducedMotionService: reducedMotionService ?? Substitute.For<IReducedMotionService>(),
            logRingBuffer: new LogRingBuffer(),
            logSinkHealthMonitor: new LogSinkHealthMonitor(),
            appPaths: Substitute.For<IAppPaths>(),
            cleanPage: null,
            cleaningEngine: cleaningEngine,
            loadOrderResolver: loadOrderResolver,
            cleaningQueueSorter: cleaningQueueSorter,
            reportHistoryService: reportHistoryService,
            uiDispatcher: uiDispatcher,
            reportPage: null,
            liveLogDrawer: null,
            backupService: backupService,
            diagnosticBundleService: diagnosticBundleService,
            cleaningEngineOptions: cleaningEngineOptions,
            appUpdateChecker: appUpdateChecker,
            loggingLevelController: loggingLevelController);

    private PersistedCleaningReport CreatePersistedReport(
        TargetGame game,
        Guid runId,
        DateTimeOffset completedAtUtc,
        PluginKey plugin,
        CleaningMode mode = CleaningMode.LiveClean,
        string? dataDirectory = null,
        Guid? backupRunId = null)
    {
        var dir = dataDirectory ?? (game == TargetGame.Fallout4 ? @"D:\Games\Fallout4\Data" : @"C:\Games\SkyrimSE\Data");
        var report = new CleaningRunReport
        {
            RunId = runId,
            TargetGame = game,
            Mode = mode,
            DataDirectory = dir,
            StartedAtUtc = completedAtUtc.AddSeconds(-3),
            CompletedAtUtc = completedAtUtc,
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = plugin,
                    Status = mode == CleaningMode.DryRun ? CleaningStatus.WouldClean : CleaningStatus.Cleaned,
                    ItmCount = 2,
                    PassesExecuted = 1
                }
            ]
        };

        var fileName = $"{completedAtUtc:yyyy-MM-dd_HH-mm-ss}_{runId.ToString("N")[..8]}.json";
        return new PersistedCleaningReport
        {
            FilePath = Path.Combine(_sandboxRoot, fileName),
            FileName = fileName,
            FileSizeBytes = 512,
            Document = new JsonCleaningReportDocument
            {
                Report = report,
                AppVersion = "1.0.0",
                BackupRunId = backupRunId
            }
        };
    }

    private static ResolvedLoadOrderEntry CreateLoadOrderEntry(
        string dataDirectory,
        PluginKey plugin,
        int index,
        IReadOnlyList<PluginKey>? declaredMasters = null)
    {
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
            DeclaredMasters: declaredMasters ?? Array.Empty<PluginKey>(),
            LastWriteTimeUtc: DateTimeOffset.UtcNow);

        return new ResolvedLoadOrderEntry(
            Plugin: plugin,
            FilePath: filePath,
            GlobalLoadOrderIndex: index,
            Header: header,
            ActivationState: PluginActivationState.Active,
            OfficialIndex: null,
            CreationClubIndex: null,
            PluginsTxtIndex: index);
    }

    private static ILoadOrderResolver CreateMockLoadOrderResolver(
        TargetGame game,
        string dataDirectory,
        IReadOnlyList<PluginKey> plugins,
        IReadOnlyDictionary<PluginKey, IReadOnlyList<PluginKey>>? missingMastersByPlugin = null)
    {
        var entries = new List<ResolvedLoadOrderEntry>(plugins.Count);
        for (var i = 0; i < plugins.Count; i++)
        {
            var key = plugins[i];
            var missing = missingMastersByPlugin is not null && missingMastersByPlugin.TryGetValue(key, out var list)
                ? list
                : Array.Empty<PluginKey>();
            entries.Add(CreateLoadOrderEntry(dataDirectory, key, i, missing));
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
                if (missingMastersByPlugin is not null && missingMastersByPlugin.TryGetValue(target, out var missingList) && missingList.Count > 0)
                {
                    return TransitiveMasterClosure.DependencyFailure(
                        target,
                        missingList.Select(m => new MissingMasterDiagnostic(target, m, IsDirect: true)).ToArray(),
                        Array.Empty<UnreadableMasterDiagnostic>(),
                        Array.Empty<DependencyCycleDiagnostic>(),
                        $"Missing required Master: {missingList[0].FileName}");
                }

                return loadOrder.TryGetPlugin(target, out var entry)
                    ? TransitiveMasterClosure.Success(target, Array.Empty<ResolvedLoadOrderEntry>(), [entry])
                    : TransitiveMasterClosure.TargetMissing(target, dataDirectory);
            });

        return resolver;
    }

    private sealed class ImmediateUiDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;

        public void Post(Action action, DispatcherPriority priority) => action();
    }

    private sealed class QueuedUiDispatcher : IUiDispatcher
    {
        private readonly Queue<Action> _queue = new();

        public int PendingCount => _queue.Count;

        public bool CheckAccess() => true;

        public void Post(Action action, DispatcherPriority priority) => _queue.Enqueue(action);

        public void Clear() => _queue.Clear();
    }

    private sealed class DeferredUiDispatcher : IUiDispatcher
    {
        private readonly Queue<Action> _queue = new();

        public int PendingCount
        {
            get
            {
                lock (_queue)
                {
                    return _queue.Count;
                }
            }
        }

        public bool CheckAccess() => false;

        public void Post(Action action, DispatcherPriority priority)
        {
            lock (_queue)
            {
                _queue.Enqueue(action);
            }
        }

        public void Flush()
        {
            while (true)
            {
                Action next;
                lock (_queue)
                {
                    if (_queue.Count == 0)
                    {
                        return;
                    }

                    next = _queue.Dequeue();
                }

                next();
            }
        }
    }

    private sealed class RecordingSynchronizationContext : SynchronizationContext
    {
        private int _postCount;
        public int PostCount => Volatile.Read(ref _postCount);

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref _postCount);
            var prev = Current;
            SetSynchronizationContext(this);
            try
            {
                d(state);
            }
            finally
            {
                SetSynchronizationContext(prev);
            }
        }
    }

    private sealed class AsyncYieldingSettingsService : ISettingsService
    {
        public AppSettings Current { get; private set; } = AppSettings.Default;
        public SettingsLoadWarning? LastLoadWarning => null;
        public event EventHandler<AppSettings>? SettingsChanged;

        public async Task<SettingsLoadResult> LoadAsync(CancellationToken cancellationToken = default)
        {
            await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            return new SettingsLoadResult(Current);
        }

        public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            Current = settings.Normalize();
            SettingsChanged?.Invoke(this, Current);
        }

        public async Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> updater, CancellationToken cancellationToken = default)
        {
            await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            Current = updater(Current).Normalize();
            SettingsChanged?.Invoke(this, Current);
            return Current;
        }
    }
}
