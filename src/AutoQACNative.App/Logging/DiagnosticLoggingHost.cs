using System.Text;
using AutoQACNative.Core.Abstractions;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Configuration;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;

namespace AutoQACNative.App.Logging;

/// <summary>
/// Owns AutoQACNative's Serilog rolling-file + in-memory ring-buffer pipeline,
/// live level switch, and process crash-flush hooks.
/// </summary>
public sealed class DiagnosticLoggingHost : IDisposable
{
    public const long MaxLogFileSizeBytes = 20L * 1024 * 1024;
    public const int RetainedLogFileCount = 14;
    public const string LogFileTemplateName = "autoqac-.log";

    private const string OutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{SourceContext}] {Message:lj}{NewLine}{Exception}";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Logger _logger;
    private readonly ResilientFileLogSink _resilientFileSink;
    private readonly bool _attachedToGlobalStaticLogger;
    private bool _crashHooksRegistered;
    private int _disposed;

    public string LogFilePathTemplate { get; }
    public Serilog.ILogger SerilogLogger => _logger;
    public ILogRingBuffer RingBuffer { get; }
    public SerilogLoggingLevelController LevelController { get; }
    public ILogSinkHealthMonitor HealthMonitor { get; }

    private DiagnosticLoggingHost(
        string logFilePathTemplate,
        Logger logger,
        ResilientFileLogSink resilientFileSink,
        ILogRingBuffer ringBuffer,
        SerilogLoggingLevelController levelController,
        ILogSinkHealthMonitor healthMonitor,
        bool attachGlobalStaticLogger)
    {
        LogFilePathTemplate = logFilePathTemplate;
        _logger = logger;
        _resilientFileSink = resilientFileSink;
        RingBuffer = ringBuffer;
        LevelController = levelController;
        HealthMonitor = healthMonitor;
        _attachedToGlobalStaticLogger = attachGlobalStaticLogger;

        if (attachGlobalStaticLogger)
        {
            Log.Logger = _logger;
        }
    }

    public static DiagnosticLoggingHost Create(
        IAppPaths paths,
        ILogRingBuffer ringBuffer,
        SerilogLoggingLevelController levelController,
        ILogSinkHealthMonitor healthMonitor,
        bool attachGlobalStaticLogger = false,
        ILogEventSink? fileSinkOverride = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(ringBuffer);
        ArgumentNullException.ThrowIfNull(levelController);
        ArgumentNullException.ThrowIfNull(healthMonitor);

        var logFilePathTemplate = Path.Combine(paths.LogsDirectory, LogFileTemplateName);

        ResilientFileLogSink? resilientSink = null;
        ILogEventSink innerFileSink;
        Exception? startupFileError = null;

        if (fileSinkOverride is not null)
        {
            innerFileSink = fileSinkOverride;
        }
        else
        {
            try
            {
                Directory.CreateDirectory(paths.LogsDirectory);
                var hooks = new ResilientFileStreamHooks(ex =>
                    resilientSink?.TransitionToDegraded(
                        $"File logging degraded to in-memory ring buffer after an I/O error: {ex.Message}",
                        ex));
                innerFileSink = LoggerSinkConfiguration.CreateSink(wt => wt.File(
                    path: logFilePathTemplate,
                    outputTemplate: OutputTemplate,
                    fileSizeLimitBytes: MaxLogFileSizeBytes,
                    buffered: false,
                    shared: false,
                    rollingInterval: RollingInterval.Day,
                    rollOnFileSizeLimit: true,
                    retainedFileCountLimit: RetainedLogFileCount,
                    encoding: Utf8NoBom,
                    hooks: hooks));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                innerFileSink = NoOpLogEventSink.Instance;
                startupFileError = ex;
            }
        }

        resilientSink = new ResilientFileLogSink(innerFileSink, healthMonitor, ringBuffer, timeProvider);
        if (innerFileSink is ISetLoggingFailureListener failureSource)
        {
            failureSource.SetFailureListener(resilientSink);
        }

        if (startupFileError is not null)
        {
            resilientSink.TransitionToDegraded(
                $"File logging unavailable at startup ({startupFileError.Message}); degraded to in-memory ring buffer.",
                startupFileError);
        }

        var ringBufferSink = new RingBufferSerilogSink(ringBuffer);

        var logger = new LoggerConfiguration()
            .MinimumLevel.ControlledBy(levelController.LevelSwitch)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Avalonia", LogEventLevel.Warning)
            .WriteTo.Sink(resilientSink)
            .WriteTo.Sink(ringBufferSink)
            .CreateLogger();

        return new DiagnosticLoggingHost(
            logFilePathTemplate,
            logger,
            resilientSink,
            ringBuffer,
            levelController,
            healthMonitor,
            attachGlobalStaticLogger);
    }

    public static void ConfigureLoggingBuilder(ILoggingBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ClearProviders();
        // Delegate runtime filtering entirely to Serilog's live LoggingLevelSwitch & source overrides.
        builder.SetMinimumLevel(LogLevel.Trace);
    }

    public ILoggerProvider CreateLoggerProvider()
        => new SerilogLoggerProvider(_logger, dispose: false);

    public void ConfigureLogging(ILoggingBuilder builder)
    {
        ConfigureLoggingBuilder(builder);
        builder.AddProvider(CreateLoggerProvider());
    }

    public void RegisterCrashFlushHooks()
    {
        if (_crashHooksRegistered)
        {
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        _crashHooksRegistered = true;
    }

    public void HandleUnhandledException(Exception? exception, string source, bool isTerminating)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _logger.Fatal(exception, "Unhandled exception from {Source} (IsTerminating={IsTerminating}).", source, isTerminating);

        if (isTerminating)
        {
            Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_crashHooksRegistered)
        {
            AppDomain.CurrentDomain.UnhandledException -= OnAppDomainUnhandledException;
            TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
            _crashHooksRegistered = false;
        }

        if (_attachedToGlobalStaticLogger)
        {
            Log.CloseAndFlush();
        }
        else
        {
            _logger.Dispose();
        }

        _resilientFileSink.Dispose();
    }

    private void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        => HandleUnhandledException(e.ExceptionObject as Exception, "AppDomain.UnhandledException", e.IsTerminating);

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        => HandleUnhandledException(e.Exception, "TaskScheduler.UnobservedTaskException", isTerminating: false);

    private sealed class NoOpLogEventSink : ILogEventSink
    {
        public static NoOpLogEventSink Instance { get; } = new();
        public void Emit(LogEvent logEvent) { }
    }
}
