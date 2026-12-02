using AutoQACNative.App.Logging;
using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels;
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

        services.TryAddSingleton<IPlatformShellService, PlatformShellService>();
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
