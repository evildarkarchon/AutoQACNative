using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Engine;
using AutoQACNative.Core.Registry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AutoQACNative.Core;

/// <summary>
/// Compile-time DI composition extensions for AutoQACNative.Core.
/// </summary>
public static class CoreServiceCollectionExtensions
{
    public static IServiceCollection AddAutoQACCore(
        this IServiceCollection services,
        CleaningEngineOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(options ?? new CleaningEngineOptions());
        services.TryAddSingleton<IGameRegistry, GameRegistry>();
        services.TryAddSingleton<IGameAdapterRegistry, GameAdapterRegistry>();
        services.TryAddSingleton<ICleaningEngine, CleaningEngine>();

        return services;
    }
}
