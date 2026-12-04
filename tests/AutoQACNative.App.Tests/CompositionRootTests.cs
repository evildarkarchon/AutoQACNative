using AutoQACNative.App.Composition;
using AutoQACNative.App.Logging;
using AutoQACNative.App.ViewModels;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.App.Views;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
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
