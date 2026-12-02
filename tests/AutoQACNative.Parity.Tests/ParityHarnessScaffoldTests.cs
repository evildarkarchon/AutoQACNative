using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Fallout4;
using AutoQACNative.Games.Skyrim;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace AutoQACNative.Parity.Tests;

public sealed class ParityHarnessScaffoldTests
{
    [Fact]
    public void MultiGameComposition_ResolvesBothSkyrimSEAndFallout4DescriptorsAndAdapters()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        services.AddAutoQACFallout4();

        using var provider = services.BuildServiceProvider();

        var registry = provider.GetRequiredService<IGameRegistry>();
        var adapterRegistry = provider.GetRequiredService<IGameAdapterRegistry>();

        registry.SupportedGames.ShouldBe([TargetGame.SkyrimSE, TargetGame.Fallout4], ignoreOrder: true);
        adapterRegistry.SupportedGames.ShouldBe([TargetGame.SkyrimSE, TargetGame.Fallout4], ignoreOrder: true);
        registry.GetDescriptor(TargetGame.SkyrimSE).GameMasterPlugin.FileName.ShouldBe("Skyrim.esm");
        registry.GetDescriptor(TargetGame.Fallout4).GameMasterPlugin.FileName.ShouldBe("Fallout4.esm");
    }
}
