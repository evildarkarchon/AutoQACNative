using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AutoQACNative.Games.Skyrim;

/// <summary>
/// Compile-time DI registration extensions for the Skyrim SE/AE game adapter.
/// </summary>
public static class SkyrimServiceCollectionExtensions
{
    public static IServiceCollection AddAutoQACSkyrim(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(SkyrimTargetGameDescriptor.Instance);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITargetGameDescriptor>(SkyrimTargetGameDescriptor.Instance));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IGameCleaningAdapter, SkyrimCleaningAdapter>());

        return services;
    }
}
