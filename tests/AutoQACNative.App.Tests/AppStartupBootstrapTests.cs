using AutoQACNative.App.Composition;
using AutoQACNative.App.Logging;
using AutoQACNative.App.Startup;
using AutoQACNative.App.ViewModels;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests;

public sealed class AppStartupBootstrapTests : IDisposable
{
    private readonly string _sandboxRoot;

    public AppStartupBootstrapTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"Startup_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_sandboxRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    [Fact]
    public async Task InitializeAsync_WithValidArgs_ResolvesAllRuntimeServicesSweepsDeadTempDirsAndHonorsSessionGameOverride()
    {
        var appDir = CreateDir("app");
        var configDir = Path.Combine(_sandboxRoot, "config");
        var tempDir = Path.Combine(_sandboxRoot, "temp");
        var deadRunDir = Path.Combine(tempDir, "AutoQACNative", "runs", "987654_stale");
        Directory.CreateDirectory(deadRunDir);
        File.WriteAllText(Path.Combine(deadRunDir, "spill.bin"), "stale");

        using var session = await AppStartupBootstrap.InitializeAsync(
            args: ["--config-dir", configDir, "--game", "Fallout4"],
            pathOptionsFactory: cliDir => new AppPathResolutionOptions
            {
                AppBaseDirectory = appDir,
                CliConfigDir = cliDir,
                LocalAppDataDirectory = Path.Combine(_sandboxRoot, "localappdata"),
                TempDirectory = tempDir
            },
            attachGlobalStaticLogger: false,
            cancellationToken: TestContext.Current.CancellationToken);

        session.IsSuccess.ShouldBeTrue();
        session.Failure.ShouldBeNull();
        session.Services.ShouldNotBeNull();

        Directory.Exists(deadRunDir).ShouldBeFalse();

        var paths = session.Services.GetRequiredService<IAppPaths>();
        var settingsService = session.Services.GetRequiredService<ISettingsService>();
        var ringBuffer = session.Services.GetRequiredService<ILogRingBuffer>();
        var levelController = session.Services.GetRequiredService<ILoggingLevelController>();
        var healthMonitor = session.Services.GetRequiredService<ILogSinkHealthMonitor>();
        var discovery = session.Services.GetRequiredService<IGameDiscoveryService>();
        var envDetector = session.Services.GetRequiredService<IRuntimeEnvironmentDetector>();
        var mainViewModel = session.Services.GetRequiredService<MainWindowViewModel>();
        var logger = session.Services.GetRequiredService<ILogger<AppStartupBootstrapTests>>();

        paths.AppConfigRoot.ShouldBe(Path.GetFullPath(configDir));
        discovery.ShouldNotBeNull();
        envDetector.ShouldNotBeNull();
        healthMonitor.IsFileSinkDegraded.ShouldBeFalse();

        // --game Fallout4 overrides initial UI game for this session without overwriting saved settings.json default (SkyrimSE).
        mainViewModel.SelectedGame.ShouldNotBeNull();
        mainViewModel.SelectedGame.Game.ShouldBe(TargetGame.Fallout4);
        settingsService.Current.LastSelectedGame.ShouldBe(TargetGame.SkyrimSE);

        // Updating verboseDiagnosticLogging in settings syncs the live Serilog LoggingLevelSwitch immediately.
        levelController.VerboseDiagnosticLogging.ShouldBeFalse();
        await settingsService.UpdateAsync(
            s => s with { VerboseDiagnosticLogging = true },
            TestContext.Current.CancellationToken);
        levelController.VerboseDiagnosticLogging.ShouldBeTrue();

        logger.LogDebug("startup-live-debug-entry");
        ringBuffer.Snapshot().Select(static e => e.Message).ShouldContain("startup-live-debug-entry");
    }

    [Fact]
    public async Task InitializeAsync_WithUnknownFlag_FailsWithInvalidArgumentsError()
    {
        using var session = await AppStartupBootstrap.InitializeAsync(
            args: ["--headless"],
            attachGlobalStaticLogger: false,
            cancellationToken: TestContext.Current.CancellationToken);

        session.IsSuccess.ShouldBeFalse();
        session.Failure.ShouldNotBeNull();
        session.Failure.Kind.ShouldBe(AppStartupFailureKind.InvalidArguments);
        session.Failure.Message.ShouldContain("--game");
        session.Failure.Message.ShouldContain("--config-dir");
    }

    [Fact]
    public async Task InitializeAsync_WhenSecondInstanceTargetsSameConfigRoot_ReturnsAlreadyRunningFailure()
    {
        var appDir = CreateDir("app");
        var configDir = Path.Combine(_sandboxRoot, "shared-config");

        AppPathResolutionOptions BuildOptions(string? cliDir) => new()
        {
            AppBaseDirectory = appDir,
            CliConfigDir = cliDir,
            LocalAppDataDirectory = Path.Combine(_sandboxRoot, "localappdata"),
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        };

        using var first = await AppStartupBootstrap.InitializeAsync(
            ["--config-dir", configDir],
            BuildOptions,
            attachGlobalStaticLogger: false,
            cancellationToken: TestContext.Current.CancellationToken);
        first.IsSuccess.ShouldBeTrue();

        using var second = await AppStartupBootstrap.InitializeAsync(
            ["--config-dir", configDir],
            BuildOptions,
            attachGlobalStaticLogger: false,
            cancellationToken: TestContext.Current.CancellationToken);

        second.IsSuccess.ShouldBeFalse();
        second.Failure.ShouldNotBeNull();
        second.Failure.Kind.ShouldBe(AppStartupFailureKind.AlreadyRunning);
        second.Failure.Message.ShouldContain("already running", Case.Insensitive);
    }

    [Fact]
    public async Task InitializeAsync_WhenExplicitConfigRootIsNotWritable_ReturnsConfigRootNotWritableFailure()
    {
        var appDir = CreateDir("app");
        var blockedFile = Path.Combine(_sandboxRoot, "not-a-directory");
        File.WriteAllText(blockedFile, "blocks directory");

        using var session = await AppStartupBootstrap.InitializeAsync(
            ["--config-dir", blockedFile],
            cliDir => new AppPathResolutionOptions
            {
                AppBaseDirectory = appDir,
                CliConfigDir = cliDir,
                LocalAppDataDirectory = Path.Combine(_sandboxRoot, "localappdata"),
                TempDirectory = Path.Combine(_sandboxRoot, "temp")
            },
            attachGlobalStaticLogger: false,
            cancellationToken: TestContext.Current.CancellationToken);

        session.IsSuccess.ShouldBeFalse();
        session.Failure.ShouldNotBeNull();
        session.Failure.Kind.ShouldBe(AppStartupFailureKind.ConfigRootNotWritable);
    }

    private string CreateDir(string name)
    {
        var path = Path.Combine(_sandboxRoot, name);
        Directory.CreateDirectory(path);
        return path;
    }
}
