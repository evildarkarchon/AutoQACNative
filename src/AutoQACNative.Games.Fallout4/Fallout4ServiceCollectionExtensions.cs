using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AutoQACNative.Games.Fallout4;

/// <summary>
/// Compile-time DI registration extensions for the Fallout 4 game adapter.
/// </summary>
public static class Fallout4ServiceCollectionExtensions
{
    public static IServiceCollection AddAutoQACFallout4(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(Fallout4TargetGameDescriptor.Instance);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITargetGameDescriptor>(Fallout4TargetGameDescriptor.Instance));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IGameCleaningAdapter, Fallout4CleaningAdapter>());

        return services;
    }
}
