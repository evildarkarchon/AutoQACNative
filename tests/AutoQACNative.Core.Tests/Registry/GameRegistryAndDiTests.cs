using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.MasterCache;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Updates;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Registry;

public sealed class GameRegistryAndDiTests
{
    [Fact]
    public void AddAutoQACCore_RegistersSingletonsAndResolvesRegisteredDescriptorsAndAdapters()
    {
        var descriptor = CreateDescriptor(TargetGame.SkyrimSE, "Skyrim.esm");
        var adapter = Substitute.For<IGameCleaningAdapter>();
        adapter.Game.Returns(TargetGame.SkyrimSE);
        adapter.Descriptor.Returns(descriptor);

        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACCore(); // Idempotent
        services.AddSingleton(descriptor);
        services.AddSingleton(adapter);

        using var provider = services.BuildServiceProvider();

        var registry = provider.GetRequiredService<IGameRegistry>();
        var adapterRegistry = provider.GetRequiredService<IGameAdapterRegistry>();
        var engine = provider.GetRequiredService<ICleaningEngine>();
        var headerInspector = provider.GetRequiredService<IPluginHeaderInspector>();
        var loadOrderResolver = provider.GetRequiredService<ILoadOrderResolver>();
        var queueSorter = provider.GetRequiredService<ICleaningQueueSorter>();
        var skipListService = provider.GetRequiredService<ISkipListService>();
        var lootYamlParser = provider.GetRequiredService<ILootYamlParser>();
        var crcHasher = provider.GetRequiredService<IPluginCrc32Hasher>();
        var lootMetadataService = provider.GetRequiredService<ILootMetadataService>();
        var diskSpaceProbe = provider.GetRequiredService<IDiskSpaceProbe>();
        var atomicFileMover = provider.GetRequiredService<IAtomicFileMover>();
        var backupService = provider.GetRequiredService<IBackupService>();
        var pluginCommitService = provider.GetRequiredService<IPluginCommitService>();
        var alternateOutputService = provider.GetRequiredService<IAlternateOutputService>();
        var binaryRangePatcher = provider.GetRequiredService<IBinaryRangePatcher>();
        var spillStreamFactory = provider.GetRequiredService<ISpillFileStreamFactory>();
        var spillBufferManagerFactory = provider.GetRequiredService<ISpillBufferManagerFactory>();
        var frameScanner = provider.GetRequiredService<IPluginFrameScanner>();
        var surgicalPatcher = provider.GetRequiredService<ISurgicalPluginPatcher>();
        var unknownSubrecordValidator = provider.GetRequiredService<ICandidateItmUnknownSubrecordValidator>();
        var semanticComparatorFactory = provider.GetRequiredService<ISemanticItmComparatorFactory>();
        var masterRunCacheFactory = provider.GetRequiredService<IMasterRunCacheFactory>();
        var appUpdateChecker = provider.GetRequiredService<IAppUpdateChecker>();

        registry.ShouldBeSameAs(provider.GetRequiredService<IGameRegistry>());
        adapterRegistry.ShouldBeSameAs(provider.GetRequiredService<IGameAdapterRegistry>());
        engine.ShouldBeSameAs(provider.GetRequiredService<ICleaningEngine>());
        headerInspector.ShouldBeSameAs(provider.GetRequiredService<IPluginHeaderInspector>());
        loadOrderResolver.ShouldBeSameAs(provider.GetRequiredService<ILoadOrderResolver>());
        queueSorter.ShouldBeSameAs(provider.GetRequiredService<ICleaningQueueSorter>());
        skipListService.ShouldBeSameAs(provider.GetRequiredService<ISkipListService>());
        lootYamlParser.ShouldBeSameAs(provider.GetRequiredService<ILootYamlParser>());
        crcHasher.ShouldBeSameAs(provider.GetRequiredService<IPluginCrc32Hasher>());
        lootMetadataService.ShouldBeSameAs(provider.GetRequiredService<ILootMetadataService>());
        diskSpaceProbe.ShouldBeSameAs(provider.GetRequiredService<IDiskSpaceProbe>());
        atomicFileMover.ShouldBeSameAs(provider.GetRequiredService<IAtomicFileMover>());
        backupService.ShouldBeSameAs(provider.GetRequiredService<IBackupService>());
        pluginCommitService.ShouldBeSameAs(provider.GetRequiredService<IPluginCommitService>());
        alternateOutputService.ShouldBeSameAs(provider.GetRequiredService<IAlternateOutputService>());
        binaryRangePatcher.ShouldBeSameAs(provider.GetRequiredService<IBinaryRangePatcher>());
        spillStreamFactory.ShouldBeSameAs(provider.GetRequiredService<ISpillFileStreamFactory>());
        spillBufferManagerFactory.ShouldBeSameAs(provider.GetRequiredService<ISpillBufferManagerFactory>());
        frameScanner.ShouldBeSameAs(provider.GetRequiredService<IPluginFrameScanner>());
        surgicalPatcher.ShouldBeSameAs(provider.GetRequiredService<ISurgicalPluginPatcher>());
        unknownSubrecordValidator.ShouldBeSameAs(provider.GetRequiredService<ICandidateItmUnknownSubrecordValidator>());
        semanticComparatorFactory.ShouldBeSameAs(provider.GetRequiredService<ISemanticItmComparatorFactory>());
        masterRunCacheFactory.ShouldBeSameAs(provider.GetRequiredService<IMasterRunCacheFactory>());
        masterRunCacheFactory.ShouldBeOfType<MasterRunCacheFactory>();
        appUpdateChecker.ShouldBeSameAs(provider.GetRequiredService<IAppUpdateChecker>());
        appUpdateChecker.ShouldBeOfType<GitHubReleasesUpdateChecker>();

        registry.SupportedGames.ShouldBe([TargetGame.SkyrimSE]);
        registry.IsSupported(TargetGame.SkyrimSE).ShouldBeTrue();
        registry.IsSupported(TargetGame.Fallout4).ShouldBeFalse();
        registry.GetDescriptor(TargetGame.SkyrimSE).ShouldBeSameAs(descriptor);
        registry.TryGetDescriptor(TargetGame.Fallout4, out var missing).ShouldBeFalse();
        missing.ShouldBeNull();
        Should.Throw<KeyNotFoundException>(() => registry.GetDescriptor(TargetGame.Fallout4));

        adapterRegistry.GetAdapter(TargetGame.SkyrimSE).ShouldBeSameAs(adapter);
        adapterRegistry.TryGetAdapter(TargetGame.Fallout4, out var missingAdapter).ShouldBeFalse();
        missingAdapter.ShouldBeNull();
    }

    [Fact]
    public void GameRegistry_RejectsDuplicateTargetGameRegistrations()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddSingleton(CreateDescriptor(TargetGame.SkyrimSE, "Skyrim.esm"));
        services.AddSingleton(CreateDescriptor(TargetGame.SkyrimSE, "Skyrim.esm"));

        using var provider = services.BuildServiceProvider();

        Should.Throw<InvalidOperationException>(() => provider.GetRequiredService<IGameRegistry>());
    }

    [Fact]
    public void GameAdapterRegistry_RejectsDuplicateTargetGameAdapterRegistrations()
    {
        var first = Substitute.For<IGameCleaningAdapter>();
        first.Game.Returns(TargetGame.Fallout4);
        var second = Substitute.For<IGameCleaningAdapter>();
        second.Game.Returns(TargetGame.Fallout4);

        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddSingleton(first);
        services.AddSingleton(second);

        using var provider = services.BuildServiceProvider();

        Should.Throw<InvalidOperationException>(() => provider.GetRequiredService<IGameAdapterRegistry>());
    }

    private static ITargetGameDescriptor CreateDescriptor(TargetGame game, string masterFileName)
    {
        var descriptor = Substitute.For<ITargetGameDescriptor>();
        var master = PluginKey.Parse(masterFileName);
        descriptor.Game.Returns(game);
        descriptor.DisplayName.Returns(game.ToString());
        descriptor.GameMasterPlugin.Returns(master);
        descriptor.HardBlockedMasters.Returns([master]);
        descriptor.OfficialImplicitMasters.Returns([master]);
        descriptor.CreationClubFileName.Returns($"{master.Name}.ccc");
        descriptor.BundledSkipListPlugins.Returns(Array.Empty<PluginKey>());
        descriptor.LootCoordinates.Returns(new LootGameCoordinates("test", "v0.29", "assets/loot/v0.29/test/masterlist.yaml", "Test"));
        descriptor.OnamPolicy.Returns(OnamPolicy.EsmAndEslOnly);
        descriptor.StoreDiscoverySpecs.Returns(Array.Empty<GameStoreDiscoverySpec>());
        return descriptor;
    }
}
