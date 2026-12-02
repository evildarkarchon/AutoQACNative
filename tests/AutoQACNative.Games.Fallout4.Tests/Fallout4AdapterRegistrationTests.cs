using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Fallout4;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Shouldly;
using Xunit;

namespace AutoQACNative.Games.Fallout4.Tests;

public sealed class Fallout4AdapterRegistrationTests
{
    [Fact]
    public void AddAutoQACFallout4_RegistersDescriptorAndAdapterIdempotently()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACFallout4();
        services.AddAutoQACFallout4();

        using var provider = services.BuildServiceProvider();

        var registry = provider.GetRequiredService<IGameRegistry>();
        var adapterRegistry = provider.GetRequiredService<IGameAdapterRegistry>();

        registry.SupportedGames.ShouldBe([TargetGame.Fallout4]);
        var descriptor = registry.GetDescriptor(TargetGame.Fallout4);
        descriptor.Game.ShouldBe(TargetGame.Fallout4);
        descriptor.GameMasterPlugin.ShouldBe(PluginKey.Parse("Fallout4.esm"));
        descriptor.HardBlockedMasters.ShouldBe([PluginKey.Parse("Fallout4.esm")]);
        descriptor.OfficialImplicitMasters.ShouldBe(
        [
            PluginKey.Parse("Fallout4.esm"),
            PluginKey.Parse("DLCRobot.esm"),
            PluginKey.Parse("DLCworkshop01.esm"),
            PluginKey.Parse("DLCCoast.esm"),
            PluginKey.Parse("DLCworkshop02.esm"),
            PluginKey.Parse("DLCworkshop03.esm"),
            PluginKey.Parse("DLCNukaWorld.esm"),
            PluginKey.Parse("DLCUltraHighResolution.esm")
        ]);
        descriptor.CreationClubFileName.ShouldBe("Fallout4.ccc");
        descriptor.BundledSkipListPlugins.ShouldBe(
        [
            PluginKey.Parse("DLCRobot.esm"),
            PluginKey.Parse("DLCworkshop01.esm"),
            PluginKey.Parse("DLCCoast.esm"),
            PluginKey.Parse("DLCworkshop02.esm"),
            PluginKey.Parse("DLCworkshop03.esm"),
            PluginKey.Parse("DLCNukaWorld.esm"),
            PluginKey.Parse("DLCUltraHighResolution.esm")
        ]);
        descriptor.OnamPolicy.ShouldBe(OnamPolicy.Always);
        descriptor.SupportsOrphanedQuestChildrenGroups.ShouldBeTrue();
        descriptor.LootCoordinates.RepositoryName.ShouldBe("fallout4");
        descriptor.LootCoordinates.MasterlistBranch.ShouldBe("v0.29");
        descriptor.StoreDiscoverySpecs.Select(static s => s.LocalAppDataFolderName)
            .ShouldBe(["Fallout4", "Fallout4"]);

        var adapter = adapterRegistry.GetAdapter(TargetGame.Fallout4);
        adapter.Game.ShouldBe(TargetGame.Fallout4);
        adapter.DefaultGameRelease.ShouldBe(GameRelease.Fallout4);
        adapter.Descriptor.ShouldBeSameAs(descriptor);
    }

    [Fact]
    public void Fallout4AdapterAssembly_DoesNotReferenceSkyrimMutagenPackage()
    {
        var referencedAssemblies = typeof(Fallout4ServiceCollectionExtensions).Assembly
            .GetReferencedAssemblies()
            .Select(static a => a.Name)
            .ToArray();

        referencedAssemblies.ShouldNotContain("Mutagen.Bethesda.Skyrim");
        referencedAssemblies.ShouldNotContain("Mutagen.Bethesda");
    }
}
