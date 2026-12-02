using AutoQACNative.App.Logging;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Logging;
using AutoQACNative.Core.Runtime;
using Microsoft.Extensions.Logging;
using Serilog.Core;
using Serilog.Events;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Logging;

public sealed class DiagnosticLoggingHostTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly IAppPaths _paths;

    public DiagnosticLoggingHostTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"Serilog_{Guid.NewGuid():N}");
        var appDir = Path.Combine(_sandboxRoot, "app");
        Directory.CreateDirectory(appDir);

        _paths = AppPathsResolver.Resolve(new AppPathResolutionOptions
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
    public void DiagnosticLoggingHost_WritesDailyRollingUtf8LogAndClampsMicrosoftAndAvaloniaToWarning()
    {
        var ringBuffer = new LogRingBuffer();
        var levelController = new SerilogLoggingLevelController();
        var healthMonitor = new LogSinkHealthMonitor();

        using (var host = DiagnosticLoggingHost.Create(_paths, ringBuffer, levelController, healthMonitor))
        using (var loggerFactory = LoggerFactory.Create(host.ConfigureLogging))
        {
            var appLogger = loggerFactory.CreateLogger("AutoQACNative.Core.Engine.CleaningEngine");
            var microsoftLogger = loggerFactory.CreateLogger("Microsoft.Extensions.Hosting");
            var avaloniaLogger = loggerFactory.CreateLogger("Avalonia.Rendering");

            appLogger.LogDebug("hidden-at-default-info-level");
            appLogger.LogInformation("visible-app-info");
            microsoftLogger.LogInformation("clamped-microsoft-info");
            microsoftLogger.LogWarning("visible-microsoft-warning");
            avaloniaLogger.LogInformation("clamped-avalonia-info");
            avaloniaLogger.LogWarning("visible-avalonia-warning");
        }

        var logFiles = Directory.GetFiles(_paths.LogsDirectory, "autoqac-*.log");
        logFiles.Length.ShouldBe(1);
        Path.GetFileName(logFiles[0]).ShouldMatch(@"^autoqac-\d{8}\.log$");

        var content = File.ReadAllText(logFiles[0]);
        content.ShouldContain("visible-app-info");
        content.ShouldNotContain("hidden-at-default-info-level");
        content.ShouldNotContain("clamped-microsoft-info");
        content.ShouldContain("visible-microsoft-warning");
        content.ShouldNotContain("clamped-avalonia-info");
        content.ShouldContain("visible-avalonia-warning");

        var snapshot = ringBuffer.Snapshot();
        snapshot.Select(static e => e.Message).ShouldContain("visible-app-info");
        snapshot.Select(static e => e.Message).ShouldNotContain("hidden-at-default-info-level");
        snapshot.Select(static e => e.Message).ShouldNotContain("clamped-microsoft-info");
        snapshot.Select(static e => e.Message).ShouldNotContain("clamped-avalonia-info");
        healthMonitor.IsFileSinkDegraded.ShouldBeFalse();
    }

    [Fact]
    public void LoggingLevelController_SwitchesLiveBetweenInformationAndDebugWithoutRestart()
    {
        var ringBuffer = new LogRingBuffer();
        var levelController = new SerilogLoggingLevelController();
        var healthMonitor = new LogSinkHealthMonitor();

        using var host = DiagnosticLoggingHost.Create(_paths, ringBuffer, levelController, healthMonitor);
        using var loggerFactory = LoggerFactory.Create(host.ConfigureLogging);
        var logger = loggerFactory.CreateLogger("AutoQACNative.Core.Test");

        levelController.VerboseDiagnosticLogging.ShouldBeFalse();
        levelController.MinimumLevel.ShouldBe(LogLevel.Information);

        logger.LogDebug("debug-before-enable");
        ringBuffer.Snapshot().Select(static e => e.Message).ShouldNotContain("debug-before-enable");

        levelController.VerboseDiagnosticLogging = true;
        levelController.MinimumLevel.ShouldBe(LogLevel.Debug);

        logger.LogDebug("debug-while-enabled");
        ringBuffer.Snapshot().Select(static e => e.Message).ShouldContain("debug-while-enabled");

        levelController.VerboseDiagnosticLogging = false;
        levelController.MinimumLevel.ShouldBe(LogLevel.Information);

        logger.LogDebug("debug-after-disable");
        ringBuffer.Snapshot().Select(static e => e.Message).ShouldNotContain("debug-after-disable");
    }

    [Fact]
    public void ResilientFileSink_DegradesGracefullyToRingBufferOnMidRunIoErrorWithoutThrowing()
    {
        var ringBuffer = new LogRingBuffer();
        var levelController = new SerilogLoggingLevelController();
        var healthMonitor = new LogSinkHealthMonitor();
        FileSinkDegradedEventArgs? degradedEvent = null;
        healthMonitor.FileSinkDegraded += (_, e) => degradedEvent = e;

        var failingSink = new FailingAfterFirstEmitSink();
        using var host = DiagnosticLoggingHost.Create(
            _paths,
            ringBuffer,
            levelController,
            healthMonitor,
            fileSinkOverride: failingSink);
        using var loggerFactory = LoggerFactory.Create(host.ConfigureLogging);
        var logger = loggerFactory.CreateLogger("AutoQACNative.Core.Engine");

        Should.NotThrow(() =>
        {
            logger.LogInformation("first-ok");
            logger.LogInformation("second-triggers-disk-full");
            logger.LogInformation("third-still-captured-in-ring-buffer");
        });

        healthMonitor.IsFileSinkDegraded.ShouldBeTrue();
        degradedEvent.ShouldNotBeNull();
        degradedEvent.Reason.ShouldContain("Simulated disk full");

        // After degrading, subsequent writes must not keep hitting the failing file sink.
        failingSink.EmitCalls.ShouldBe(2);

        var messages = ringBuffer.Snapshot().Select(static e => e.Message).ToList();
        messages.ShouldContain("first-ok");
        messages.ShouldContain("second-triggers-disk-full");
        messages.ShouldContain("third-still-captured-in-ring-buffer");
        ringBuffer.Snapshot().ShouldContain(static e =>
            e.Level == LogLevel.Warning && e.Message.Contains("ring buffer", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void HandleUnhandledException_LogsFatalEntryAndFlushesToDiskOnTerminatingCrash()
    {
        var ringBuffer = new LogRingBuffer();
        var levelController = new SerilogLoggingLevelController();
        var healthMonitor = new LogSinkHealthMonitor();

        using var host = DiagnosticLoggingHost.Create(_paths, ringBuffer, levelController, healthMonitor);
        host.RegisterCrashFlushHooks();
        host.HandleUnhandledException(
            new InvalidOperationException("Simulated fatal crash"),
            "TestCrashSource",
            isTerminating: true);

        var logFiles = Directory.GetFiles(_paths.LogsDirectory, "autoqac-*.log");
        logFiles.Length.ShouldBe(1);
        var content = File.ReadAllText(logFiles[0]);
        content.ShouldContain("Simulated fatal crash");
        content.ShouldContain("TestCrashSource");

        ringBuffer.Snapshot().ShouldContain(static e =>
            e.Level == LogLevel.Critical && e.Exception != null && e.Exception.Contains("Simulated fatal crash", StringComparison.Ordinal));
    }

    [Fact]
    public void RealRollingFileSink_DegradesGracefullyWhenLogFileOpenFailsWithIoError()
    {
        var ringBuffer = new LogRingBuffer();
        var levelController = new SerilogLoggingLevelController();
        var healthMonitor = new LogSinkHealthMonitor();

        Directory.CreateDirectory(_paths.LogsDirectory);
        // Lock today's rolling log file exclusively before Serilog tries to open it on first emit.
        var lockedLogFilePath = Path.Combine(_paths.LogsDirectory, $"autoqac-{DateTime.Now:yyyyMMdd}.log");

        using (new FileStream(lockedLogFilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        using (var host = DiagnosticLoggingHost.Create(_paths, ringBuffer, levelController, healthMonitor))
        using (var loggerFactory = LoggerFactory.Create(host.ConfigureLogging))
        {
            var logger = loggerFactory.CreateLogger("AutoQACNative.Core.Engine");

            Should.NotThrow(() => logger.LogInformation("event-while-log-file-locked"));
        }

        healthMonitor.IsFileSinkDegraded.ShouldBeTrue();
        healthMonitor.DegradationReason.ShouldNotBeNullOrWhiteSpace();
        ringBuffer.Snapshot().Select(static e => e.Message).ShouldContain("event-while-log-file-locked");
        ringBuffer.Snapshot().ShouldContain(static e =>
            e.Level == LogLevel.Warning && e.Message.Contains("ring buffer", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class FailingAfterFirstEmitSink : ILogEventSink
    {
        public int EmitCalls { get; private set; }

        public void Emit(LogEvent logEvent)
        {
            EmitCalls++;
            if (EmitCalls >= 2)
            {
                throw new IOException("Simulated disk full");
            }
        }
    }
}
