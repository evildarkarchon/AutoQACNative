using AutoQACNative.App.Composition;
using AutoQACNative.App.Logging;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AutoQACNative.App.Startup;

/// <summary>
/// Categorizes pre-UI startup failures that halt application launch cleanly.
/// </summary>
public enum AppStartupFailureKind
{
    InvalidArguments = 0,
    ConfigRootNotWritable = 1,
    AlreadyRunning = 2
}

/// <summary>
/// Actionable startup failure payload presented to the user before exiting.
/// </summary>
public sealed record AppStartupFailure(
    AppStartupFailureKind Kind,
    string Title,
    string Message,
    LaunchArgumentsError? ArgumentsError = null);

/// <summary>
/// Owns the initialized DI container, single-instance OS lock handle, and live settings/logging subscriptions.
/// </summary>
public sealed class AppStartupSession : IDisposable
{
    private readonly ServiceProvider? _serviceProvider;
    private readonly ISingleInstanceLockHandle? _instanceLock;
    private readonly ISettingsService? _settingsService;
    private readonly EventHandler<AppSettings>? _settingsChangedHandler;
    private int _disposed;

    public bool IsSuccess => Failure is null;
    public AppStartupFailure? Failure { get; }
    public IServiceProvider? Services => _serviceProvider;
    public TempSpillSweepResult? TempSweepResult { get; }

    private AppStartupSession(
        ServiceProvider? serviceProvider,
        ISingleInstanceLockHandle? instanceLock,
        ISettingsService? settingsService,
        EventHandler<AppSettings>? settingsChangedHandler,
        TempSpillSweepResult? tempSweepResult,
        AppStartupFailure? failure)
    {
        _serviceProvider = serviceProvider;
        _instanceLock = instanceLock;
        _settingsService = settingsService;
        _settingsChangedHandler = settingsChangedHandler;
        TempSweepResult = tempSweepResult;
        Failure = failure;
    }

    internal static AppStartupSession Success(
        ServiceProvider serviceProvider,
        ISingleInstanceLockHandle instanceLock,
        ISettingsService settingsService,
        EventHandler<AppSettings> settingsChangedHandler,
        TempSpillSweepResult tempSweepResult)
        => new(serviceProvider, instanceLock, settingsService, settingsChangedHandler, tempSweepResult, failure: null);

    internal static AppStartupSession Failed(AppStartupFailure failure)
        => new(
            serviceProvider: null,
            instanceLock: null,
            settingsService: null,
            settingsChangedHandler: null,
            tempSweepResult: null,
            failure: failure);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_settingsService is not null && _settingsChangedHandler is not null)
        {
            _settingsService.SettingsChanged -= _settingsChangedHandler;
        }

        _serviceProvider?.Dispose();
        _instanceLock?.Dispose();
    }
}

/// <summary>
/// Executes AutoQACNative's startup safety sequence: CLI argument parsing, &lt;AppConfigRoot&gt; resolution
/// and writability check, per-root OS single-instance locking, dead-PID temp spill sweeping,
/// Serilog diagnostic logging initialization, and atomic settings.json loading.
/// </summary>
public static class AppStartupBootstrap
{
    public static async Task<AppStartupSession> InitializeAsync(
        IReadOnlyList<string>? args,
        Func<string?, AppPathResolutionOptions>? pathOptionsFactory = null,
        bool attachGlobalStaticLogger = true,
        CancellationToken cancellationToken = default)
    {
        var parseResult = LaunchArgumentsParser.Parse(args);
        if (!parseResult.IsSuccess)
        {
            var err = parseResult.Error!;
            return AppStartupSession.Failed(new AppStartupFailure(
                AppStartupFailureKind.InvalidArguments,
                Title: "AutoQACNative — Invalid Launch Arguments",
                Message: $"{err.Message}{Environment.NewLine}{Environment.NewLine}{err.UsageText}",
                ArgumentsError: err));
        }

        var launchOptions = parseResult.Options!;
        var resolutionOptions = pathOptionsFactory is not null
            ? pathOptionsFactory(launchOptions.ConfigDirectoryOverride)
            : AppPathResolutionOptions.FromCurrentEnvironment(launchOptions.ConfigDirectoryOverride);

        AppPaths appPaths;
        try
        {
            appPaths = AppPathsResolver.Resolve(resolutionOptions);
        }
        catch (AppConfigRootNotWritableException ex)
        {
            return AppStartupSession.Failed(new AppStartupFailure(
                AppStartupFailureKind.ConfigRootNotWritable,
                Title: "AutoQACNative — Configuration Directory Not Writable",
                Message: ex.Message));
        }

        var lockResult = new SingleInstanceLockFactory().TryAcquire(appPaths.AppConfigRoot);
        if (!lockResult.Acquired || lockResult.Handle is null)
        {
            return AppStartupSession.Failed(new AppStartupFailure(
                AppStartupFailureKind.AlreadyRunning,
                Title: "AutoQACNative — Already Running",
                Message: $"Another AutoQACNative instance is already running for configuration directory '{appPaths.AppConfigRoot}'. "
                    + "Please close the existing instance before launching again (or pass a separate --config-dir path)."));
        }

        ServiceProvider? provider = null;
        try
        {
            var sweepResult = new TempSpillDirectorySweeper().Sweep(appPaths.TempRunsRootDirectory);

            provider = ServiceCompositionRoot.BuildServiceProvider(
                appPaths,
                launchOptions,
                attachGlobalStaticLogger);

            var loggingHost = provider.GetRequiredService<DiagnosticLoggingHost>();
            loggingHost.RegisterCrashFlushHooks();

            var levelController = provider.GetRequiredService<ILoggingLevelController>();
            var settingsService = provider.GetRequiredService<ISettingsService>();
            var loadResult = await settingsService.LoadAsync(cancellationToken).ConfigureAwait(false);

            levelController.VerboseDiagnosticLogging = loadResult.Settings.VerboseDiagnosticLogging;
            EventHandler<AppSettings> onSettingsChanged = (_, updated) =>
                levelController.VerboseDiagnosticLogging = updated.VerboseDiagnosticLogging;
            settingsService.SettingsChanged += onSettingsChanged;

            var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("AutoQACNative.App.Startup");
            logger.LogInformation(
                "AutoQACNative started. ConfigRoot={ConfigRoot} ({Source}), Portable={IsPortable}, SweptTempDirs={RemovedCount}, SessionGameOverride={GameOverride}.",
                appPaths.AppConfigRoot,
                appPaths.ConfigRootSource,
                appPaths.IsPortable,
                sweepResult.RemovedCount,
                launchOptions.InitialGameOverride);

            if (loadResult.Warning is not null)
            {
                logger.LogWarning(
                    "Startup settings warning: {Reason} (Quarantined={QuarantinedPath})",
                    loadResult.Warning.Reason,
                    loadResult.Warning.QuarantinedPath);
            }

            return AppStartupSession.Success(
                provider,
                lockResult.Handle,
                settingsService,
                onSettingsChanged,
                sweepResult);
        }
        catch
        {
            provider?.Dispose();
            lockResult.Handle.Dispose();
            throw;
        }
    }
}
