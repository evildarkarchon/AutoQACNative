using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels;
using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Games.Fallout4;
using AutoQACNative.Games.Skyrim;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AutoQACNative.App.Composition;

/// <summary>
/// Single DI composition root for AutoQACNative.App.
/// Only files under Composition/ are permitted to wire game adapter registrations.
/// </summary>
public static class ServiceCompositionRoot
{
    public static IServiceCollection ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddLogging();
        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        services.AddAutoQACFallout4();

        services.TryAddSingleton<IPlatformShellService, PlatformShellService>();
        services.TryAddTransient<MainWindowViewModel>();

        return services;
    }

    public static ServiceProvider BuildServiceProvider()
    {
        var services = new ServiceCollection();
        ConfigureServices(services);
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
    }
}
