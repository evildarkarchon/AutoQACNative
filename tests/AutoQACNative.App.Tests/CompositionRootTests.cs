using AutoQACNative.App.Composition;
using AutoQACNative.App.Logging;
using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.App.Views;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Serilog.Events;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests;

[Collection("HeadlessMainWindow")]
public sealed class CompositionRootTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly IAppPaths _appPaths;

    public CompositionRootTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"Composition_{Guid.NewGuid():N}");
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
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    [Fact]
    public void BuildServiceProvider_ResolvesGameRegistryAndRuntimeFoundationsAsSingletons()
    {
        using var provider = ServiceCompositionRoot.BuildServiceProvider(_appPaths);

        var registry = provider.GetRequiredService<IGameRegistry>();
        var engine = provider.GetRequiredService<ICleaningEngine>();
        var shellService = provider.GetRequiredService<IPlatformShellService>();
        var paths = provider.GetRequiredService<IAppPaths>();
        var settings = provider.GetRequiredService<ISettingsService>();
        var lockFactory = provider.GetRequiredService<ISingleInstanceLockFactory>();
        var tempSweeper = provider.GetRequiredService<ITempSpillDirectorySweeper>();
        var ringBuffer = provider.GetRequiredService<ILogRingBuffer>();
        var levelController = provider.GetRequiredService<ILoggingLevelController>();
        var healthMonitor = provider.GetRequiredService<ILogSinkHealthMonitor>();
        var loggingHost = provider.GetRequiredService<DiagnosticLoggingHost>();
        var discovery = provider.GetRequiredService<IGameDiscoveryService>();
        var envDetector = provider.GetRequiredService<IRuntimeEnvironmentDetector>();
        var headerInspector = provider.GetRequiredService<IPluginHeaderInspector>();
        var loadOrderResolver = provider.GetRequiredService<ILoadOrderResolver>();
        var queueSorter = provider.GetRequiredService<ICleaningQueueSorter>();
        var skipListService = provider.GetRequiredService<ISkipListService>();
        var lootYamlParser = provider.GetRequiredService<ILootYamlParser>();
        var crcHasher = provider.GetRequiredService<IPluginCrc32Hasher>();
        var lootMetadataService = provider.GetRequiredService<ILootMetadataService>();
        var diskSpaceProbe = provider.GetRequiredService<IDiskSpaceProbe>();
        var atomicFileMover = provider.GetRequiredService<IAtomicFileMover>();
        var backupService = provider.GetRequiredService<IBackupService>();
        var pluginCommitService = provider.GetRequiredService<IPluginCommitService>();
        var alternateOutputService = provider.GetRequiredService<IAlternateOutputService>();
        var binaryRangePatcher = provider.GetRequiredService<IBinaryRangePatcher>();
        var spillBufferManagerFactory = provider.GetRequiredService<ISpillBufferManagerFactory>();
        var frameScanner = provider.GetRequiredService<IPluginFrameScanner>();
        var surgicalPatcher = provider.GetRequiredService<ISurgicalPluginPatcher>();
        var mainViewModel = provider.GetRequiredService<MainWindowViewModel>();

        registry.SupportedGames.ShouldBe([TargetGame.SkyrimSE, TargetGame.Fallout4], ignoreOrder: true);
        registry.GetDescriptor(TargetGame.SkyrimSE).GameMasterPlugin.FileName.ShouldBe("Skyrim.esm");
        registry.GetDescriptor(TargetGame.Fallout4).GameMasterPlugin.FileName.ShouldBe("Fallout4.esm");

        engine.ShouldNotBeNull();
        shellService.ShouldNotBeNull();
        paths.ShouldBeSameAs(_appPaths);
        settings.ShouldBeSameAs(provider.GetRequiredService<ISettingsService>());
        lockFactory.ShouldBeSameAs(provider.GetRequiredService<ISingleInstanceLockFactory>());
        tempSweeper.ShouldBeSameAs(provider.GetRequiredService<ITempSpillDirectorySweeper>());
        ringBuffer.ShouldBeSameAs(provider.GetRequiredService<ILogRingBuffer>());
        levelController.ShouldBeSameAs(provider.GetRequiredService<ILoggingLevelController>());
        healthMonitor.ShouldBeSameAs(provider.GetRequiredService<ILogSinkHealthMonitor>());
        loggingHost.ShouldBeSameAs(provider.GetRequiredService<DiagnosticLoggingHost>());
        discovery.ShouldBeSameAs(provider.GetRequiredService<IGameDiscoveryService>());
        envDetector.ShouldBeSameAs(provider.GetRequiredService<IRuntimeEnvironmentDetector>());
        headerInspector.ShouldBeSameAs(provider.GetRequiredService<IPluginHeaderInspector>());
        loadOrderResolver.ShouldBeSameAs(provider.GetRequiredService<ILoadOrderResolver>());
        queueSorter.ShouldBeSameAs(provider.GetRequiredService<ICleaningQueueSorter>());
        skipListService.ShouldBeSameAs(provider.GetRequiredService<ISkipListService>());
        lootYamlParser.ShouldBeSameAs(provider.GetRequiredService<ILootYamlParser>());
        crcHasher.ShouldBeSameAs(provider.GetRequiredService<IPluginCrc32Hasher>());
        lootMetadataService.ShouldBeSameAs(provider.GetRequiredService<ILootMetadataService>());
        diskSpaceProbe.ShouldBeSameAs(provider.GetRequiredService<IDiskSpaceProbe>());
        atomicFileMover.ShouldBeSameAs(provider.GetRequiredService<IAtomicFileMover>());
        backupService.ShouldBeSameAs(provider.GetRequiredService<IBackupService>());
        pluginCommitService.ShouldBeSameAs(provider.GetRequiredService<IPluginCommitService>());
        alternateOutputService.ShouldBeSameAs(provider.GetRequiredService<IAlternateOutputService>());
        binaryRangePatcher.ShouldBeSameAs(provider.GetRequiredService<IBinaryRangePatcher>());
        spillBufferManagerFactory.ShouldBeSameAs(provider.GetRequiredService<ISpillBufferManagerFactory>());
        frameScanner.ShouldBeSameAs(provider.GetRequiredService<IPluginFrameScanner>());
        surgicalPatcher.ShouldBeSameAs(provider.GetRequiredService<ISurgicalPluginPatcher>());

        mainViewModel.SupportedGames.Select(static d => d.Game)
            .ShouldBe([TargetGame.SkyrimSE, TargetGame.Fallout4], ignoreOrder: true);
        mainViewModel.SelectedGame.ShouldNotBeNull();
    }

    [Fact]
    public void BuildServiceProvider_ResolvesFullReportViewModelAndLiveLogDrawerViewModelAndWiresMainWindowViewModel()
    {
        using var provider = ServiceCompositionRoot.BuildServiceProvider(_appPaths);

        var reportVm1 = provider.GetRequiredService<ReportViewModel>();
        var reportVm2 = provider.GetRequiredService<ReportViewModel>();
        reportVm1.ShouldNotBeSameAs(reportVm2);

        using var drawerVm1 = provider.GetRequiredService<LiveLogDrawerViewModel>();
        using var drawerVm2 = provider.GetRequiredService<LiveLogDrawerViewModel>();
        drawerVm1.ShouldNotBeSameAs(drawerVm2);
        drawerVm1.CanExportDiagnosticBundle.ShouldBeTrue();

        using var mainVm = provider.GetRequiredService<MainWindowViewModel>();
        mainVm.ReportPage.ShouldNotBeNull();
        mainVm.LiveLogDrawer.ShouldNotBeNull();
        mainVm.LiveLogDrawer!.CanExportDiagnosticBundle.ShouldBeTrue();

        var diagRequest = mainVm.LiveLogDrawer.BuildDiagnosticBundleRequest();
        diagRequest.TargetGame.ShouldBe(mainVm.SelectedGame!.Game);
        diagRequest.GameEnvironment.ShouldBeSameAs(mainVm.EnvironmentRibbon.ResolvedEnvironment);
        diagRequest.EngineOptions.ShouldBeSameAs(provider.GetRequiredService<CleaningEngineOptions>());
    }

    [Fact]
    public void BuildServiceProvider_ResolvesBackupsSkipListSettingsUpdateAdapterAndLiveLoggingSwitch()
    {
        using var provider = ServiceCompositionRoot.BuildServiceProvider(_appPaths);

        var updateChecker = provider.GetRequiredService<IAppUpdateChecker>();
        updateChecker.ShouldBeSameAs(provider.GetRequiredService<IAppUpdateChecker>());

        var updateHandler = provider.GetRequiredService<ISettingsUpdateCheckHandler>();
        updateHandler.ShouldBeOfType<AppUpdateCheckHandlerAdapter>();
        updateHandler.ShouldBeSameAs(provider.GetRequiredService<ISettingsUpdateCheckHandler>());

        var backups1 = provider.GetRequiredService<BackupsViewModel>();
        var backups2 = provider.GetRequiredService<BackupsViewModel>();
        backups1.ShouldNotBeSameAs(backups2);

        var skipList1 = provider.GetRequiredService<SkipListViewModel>();
        var skipList2 = provider.GetRequiredService<SkipListViewModel>();
        skipList1.ShouldNotBeSameAs(skipList2);

        using var settings1 = provider.GetRequiredService<SettingsViewModel>();
        using var settings2 = provider.GetRequiredService<SettingsViewModel>();
        settings1.ShouldNotBeSameAs(settings2);
        settings1.CanCheckForUpdates.ShouldBeTrue();
        settings1.CanOpenLogsFolder.ShouldBeTrue();
        settings1.CanExportDiagnosticBundle.ShouldBeTrue();
        settings1.LogsDirectoryPath.ShouldBe(_appPaths.LogsDirectory);
        settings1.ReportsDirectoryPath.ShouldBe(_appPaths.ReportsDirectory);
        settings1.AvailableTargetGames.Select(static g => g.Game)
            .ShouldBe([TargetGame.SkyrimSE, TargetGame.Fallout4], ignoreOrder: true);

        var levelController = provider.GetRequiredService<SerilogLoggingLevelController>();
        using var mainVm = provider.GetRequiredService<MainWindowViewModel>();
        mainVm.BackupsPage.ShouldNotBeNull();
        mainVm.SkipListPage.ShouldNotBeNull();
        mainVm.SettingsPage.ShouldNotBeNull();
        mainVm.SettingsPage.UpdateCheckHandler.ShouldBeSameAs(updateHandler);
        mainVm.SettingsPage.CanCheckForUpdates.ShouldBeTrue();
        mainVm.SettingsPage.CanExportDiagnosticBundle.ShouldBeTrue();

        // Live Serilog LoggingLevelSwitch toggles immediately from DI-wired SettingsPage without restart.
        levelController.LevelSwitch.MinimumLevel.ShouldBe(LogEventLevel.Information);
        mainVm.SettingsPage.VerboseDiagnosticLogging = true;
        levelController.VerboseDiagnosticLogging.ShouldBeTrue();
        levelController.LevelSwitch.MinimumLevel.ShouldBe(LogEventLevel.Debug);

        mainVm.SettingsPage.VerboseDiagnosticLogging = false;
        levelController.VerboseDiagnosticLogging.ShouldBeFalse();
        levelController.LevelSwitch.MinimumLevel.ShouldBe(LogEventLevel.Information);
    }

    [Fact]
    public async Task AppUpdateCheckHandlerAdapter_TranslatesAllStatusesAndForwardsDismissal()
    {
        var ct = TestContext.Current.CancellationToken;
        var release = new AppUpdateReleaseInfo(
            Version: "1.5.0-beta.2",
            TagName: "v1.5.0-beta.2",
            ReleaseUrl: new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.5.0-beta.2"),
            Title: "Beta 2",
            Summary: "Prerelease fixes",
            IsPrerelease: true);

        var checker = Substitute.For<IAppUpdateChecker>();
        var adapter = new AppUpdateCheckHandlerAdapter(checker);

        checker.CheckManuallyAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AppUpdateCheckResult(
                AppUpdateCheckStatus.UpdateAvailable,
                AppUpdateCheckMode.Manual,
                "1.5.0-beta.1",
                CurrentBuildIsPrerelease: true,
                AvailableUpdate: release,
                StatusMessage: "Update v1.5.0-beta.2 is available.")));

        var available = await adapter.CheckForUpdatesAsync(ct);
        available.Status.ShouldBe(SettingsUpdateCheckStatus.UpdateAvailable);
        available.LatestVersion.ShouldBe("1.5.0-beta.2");
        available.ReleaseUrl.ShouldBe(release.ReleaseUrl);
        available.IsPrerelease.ShouldBeTrue();
        available.Summary.ShouldBe("Prerelease fixes");

        checker.CheckManuallyAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AppUpdateCheckResult(
                AppUpdateCheckStatus.UpToDate,
                AppUpdateCheckMode.Manual,
                "1.5.0",
                CurrentBuildIsPrerelease: false,
                StatusMessage: "You are up to date (v1.5.0).")));
        var upToDate = await adapter.CheckForUpdatesAsync(ct);
        upToDate.Status.ShouldBe(SettingsUpdateCheckStatus.UpToDate);
        upToDate.Message.ShouldContain("1.5.0");

        checker.CheckManuallyAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AppUpdateCheckResult(
                AppUpdateCheckStatus.RateLimited,
                AppUpdateCheckMode.Manual,
                "1.5.0",
                CurrentBuildIsPrerelease: false,
                StatusMessage: "GitHub API rate limit reached.")));
        var rateLimited = await adapter.CheckForUpdatesAsync(ct);
        rateLimited.Status.ShouldBe(SettingsUpdateCheckStatus.Error);
        rateLimited.Message.ShouldContain("rate limit");

        var handled = await ((ISettingsUpdateCheckHandler)adapter).TryDismissVersionAsync("1.5.0-beta.2", ct);
        handled.ShouldBeTrue();
        await checker.Received(1).DismissVersionAsync("1.5.0-beta.2", ct);
    }

    [AvaloniaFact]
    public void MainWindow_OpensInHeadlessAvaloniaWithCompiledBindings()
    {
        using var provider = ServiceCompositionRoot.BuildServiceProvider(_appPaths);
        var viewModel = provider.GetRequiredService<MainWindowViewModel>();

        var window = new MainWindow
        {
            DataContext = viewModel
        };

        window.Show();
        try
        {
            window.Title.ShouldBe("AutoQACNative");
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }
}
