using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Execution;
using AutoQACNative.App.Input;
using AutoQACNative.App.Logging;
using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.App.Windowing;
using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Games.Fallout4;
using AutoQACNative.Games.Skyrim;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace AutoQACNative.App.Composition;

/// <summary>
/// Single DI composition root for AutoQACNative.App.
/// Only files under Composition/ are permitted to wire game adapter registrations.
/// </summary>
public static class ServiceCompositionRoot
{
    public static IServiceCollection ConfigureServices(
        IServiceCollection services,
        IAppPaths? appPaths = null,
        LaunchOptions? launchOptions = null,
        bool attachGlobalStaticLogger = false)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (appPaths is not null)
        {
            services.Replace(ServiceDescriptor.Singleton(appPaths));
        }

        if (launchOptions is not null)
        {
            services.Replace(ServiceDescriptor.Singleton(launchOptions));
        }

        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        services.AddAutoQACFallout4();

        services.TryAddSingleton<SerilogLoggingLevelController>();
        services.TryAddSingleton<ILoggingLevelController>(static sp => sp.GetRequiredService<SerilogLoggingLevelController>());
        services.TryAddSingleton(sp => DiagnosticLoggingHost.Create(
            sp.GetRequiredService<IAppPaths>(),
            sp.GetRequiredService<ILogRingBuffer>(),
            sp.GetRequiredService<SerilogLoggingLevelController>(),
            sp.GetRequiredService<ILogSinkHealthMonitor>(),
            attachGlobalStaticLogger));

        services.AddLogging(DiagnosticLoggingHost.ConfigureLoggingBuilder);
        services.AddSingleton<ILoggerProvider>(
            static sp => sp.GetRequiredService<DiagnosticLoggingHost>().CreateLoggerProvider());

        // Platform, theming, accessibility, input, and windowing services.
        services.TryAddSingleton<IPlatformShellService, PlatformShellService>();
        services.TryAddSingleton<IThemePlatformProbe>(_ => new PlatformThemeProbe());
        services.TryAddSingleton<IThemeService, ThemeService>();
        services.TryAddSingleton<IReducedMotionPlatformProbe>(_ => new WindowsReducedMotionPlatformProbe());
        services.TryAddSingleton<IReducedMotionService, WindowsReducedMotionService>();
        services.TryAddSingleton<IUiaAnnouncementService>(_ => new UiaAnnouncementService());
        services.TryAddSingleton<IKeyboardShortcutRouter, KeyboardShortcutRouter>();
        services.TryAddTransient<ILandmarkFocusCycler, WorkbenchLandmarkCycler>();
        services.TryAddSingleton<IWindowBoundsManager, WindowBoundsManager>();
        services.TryAddSingleton<IActiveRunCloseGuard, ActiveRunCloseGuard>();
        services.TryAddSingleton<IUiDispatcher>(AvaloniaUiDispatcher.Instance);
        services.TryAddSingleton<ISettingsUpdateCheckHandler, AppUpdateCheckHandlerAdapter>();

        services.TryAddTransient<CleanViewModel>(static sp => new CleanViewModel(
            sp.GetRequiredService<ILoadOrderResolver>(),
            sp.GetRequiredService<ICleaningQueueSorter>(),
            sp.GetRequiredService<ISkipListService>(),
            sp.GetRequiredService<ILootMetadataService>(),
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<IUiaAnnouncementService>()));
        services.TryAddTransient<ReportViewModel>(static sp => new ReportViewModel(
            sp.GetRequiredService<IReportHistoryService>(),
            sp.GetRequiredService<IBackupService>(),
            sp.GetRequiredService<IPlatformShellService>(),
            sp.GetRequiredService<IJsonReportFormatter>(),
            sp.GetRequiredService<IPlainTextReportFormatter>(),
            sp.GetRequiredService<ICsvReportFormatter>(),
            sp.GetRequiredService<ILootYamlReportFormatter>(),
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<IUiaAnnouncementService>(),
            sp.GetService<IReportInteractionService>()));
        services.TryAddTransient<BackupsViewModel>(static sp => new BackupsViewModel(
            sp.GetRequiredService<IBackupService>(),
            sp.GetRequiredService<IPlatformShellService>(),
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<IUiaAnnouncementService>(),
            sp.GetService<IBackupsInteractionService>()));
        services.TryAddTransient<SkipListViewModel>(static sp => new SkipListViewModel(
            sp.GetRequiredService<ISkipListService>(),
            sp.GetRequiredService<IPlatformShellService>(),
            sp.GetRequiredService<IUiaAnnouncementService>(),
            sp.GetService<ISkipListInteractionService>()));
        services.TryAddTransient<SettingsViewModel>(static sp => new SettingsViewModel(
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<IThemeService>(),
            sp.GetRequiredService<IGameRegistry>(),
            sp.GetRequiredService<ILoggingLevelController>(),
            sp.GetRequiredService<IAppPaths>(),
            sp.GetRequiredService<IPlatformShellService>(),
            sp.GetRequiredService<IDiagnosticBundleService>(),
            sp.GetRequiredService<ILogSinkHealthMonitor>(),
            sp.GetRequiredService<IAlternateOutputService>(),
            sp.GetRequiredService<IBackupService>(),
            sp.GetRequiredService<IUiaAnnouncementService>(),
            sp.GetService<ISettingsInteractionService>(),
            sp.GetRequiredService<ISettingsUpdateCheckHandler>(),
            sp.GetRequiredService<IUiDispatcher>()));
        services.TryAddTransient<LiveLogDrawerViewModel>(static sp => new LiveLogDrawerViewModel(
            sp.GetRequiredService<ILogRingBuffer>(),
            sp.GetRequiredService<ILogSinkHealthMonitor>(),
            sp.GetRequiredService<IAppPaths>(),
            sp.GetRequiredService<IPlatformShellService>(),
            sp.GetRequiredService<IDiagnosticBundleService>(),
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<IUiaAnnouncementService>(),
            sp.GetRequiredService<IUiDispatcher>()));
        services.TryAddTransient<MainWindowViewModel>();

        return services;
    }

    public static ServiceProvider BuildServiceProvider(
        IAppPaths? appPaths = null,
        LaunchOptions? launchOptions = null,
        bool attachGlobalStaticLogger = false)
    {
        var services = new ServiceCollection();
        ConfigureServices(services, appPaths, launchOptions, attachGlobalStaticLogger);
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
    }
}
