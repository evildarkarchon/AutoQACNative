using AutoQACNative.App.ViewModels;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using NSubstitute;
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
}
