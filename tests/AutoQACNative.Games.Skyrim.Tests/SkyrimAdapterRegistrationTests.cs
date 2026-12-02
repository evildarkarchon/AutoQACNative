using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Skyrim;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Shouldly;
using Xunit;

namespace AutoQACNative.Games.Skyrim.Tests;

public sealed class SkyrimAdapterRegistrationTests
{
    [Fact]
    public void AddAutoQACSkyrim_RegistersDescriptorAndAdapterIdempotently()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        services.AddAutoQACSkyrim();

        using var provider = services.BuildServiceProvider();

        var registry = provider.GetRequiredService<IGameRegistry>();
        var adapterRegistry = provider.GetRequiredService<IGameAdapterRegistry>();

        registry.SupportedGames.ShouldBe([TargetGame.SkyrimSE]);
        var descriptor = registry.GetDescriptor(TargetGame.SkyrimSE);
        descriptor.Game.ShouldBe(TargetGame.SkyrimSE);
        descriptor.GameMasterPlugin.ShouldBe(PluginKey.Parse("Skyrim.esm"));
        descriptor.HardBlockedMasters.ShouldBe([PluginKey.Parse("Skyrim.esm")]);
        descriptor.OfficialImplicitMasters.ShouldBe(
        [
            PluginKey.Parse("Skyrim.esm"),
            PluginKey.Parse("Update.esm"),
            PluginKey.Parse("Dawnguard.esm"),
            PluginKey.Parse("HearthFires.esm"),
            PluginKey.Parse("Dragonborn.esm")
        ]);
        descriptor.CreationClubFileName.ShouldBe("Skyrim.ccc");
        descriptor.BundledSkipListPlugins.ShouldBeEmpty();
        descriptor.OnamPolicy.ShouldBe(OnamPolicy.EsmAndEslOnly);
        descriptor.SupportsOrphanedQuestChildrenGroups.ShouldBeFalse();
        descriptor.LootCoordinates.RepositoryName.ShouldBe("skyrimse");
        descriptor.LootCoordinates.MasterlistBranch.ShouldBe("v0.29");
        descriptor.StoreDiscoverySpecs.Select(static s => s.LocalAppDataFolderName)
            .ShouldBe(["Skyrim Special Edition", "Skyrim Special Edition GOG"]);

        var adapter = adapterRegistry.GetAdapter(TargetGame.SkyrimSE);
        adapter.Game.ShouldBe(TargetGame.SkyrimSE);
        adapter.DefaultGameRelease.ShouldBe(GameRelease.SkyrimSE);
        adapter.Descriptor.ShouldBeSameAs(descriptor);
    }

    [Fact]
    public void SkyrimAdapterAssembly_DoesNotReferenceFallout4MutagenPackage()
    {
        var referencedAssemblies = typeof(SkyrimServiceCollectionExtensions).Assembly
            .GetReferencedAssemblies()
            .Select(static a => a.Name)
            .ToArray();

        referencedAssemblies.ShouldNotContain("Mutagen.Bethesda.Fallout4");
        referencedAssemblies.ShouldNotContain("Mutagen.Bethesda");
    }
}
