using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Domain;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using NSubstitute;

namespace AutoQACNative.Core.Tests.LoadOrder;

/// <summary>
/// Shared test harness providing an isolated temporary sandbox and real Core DI wiring
/// for IPluginHeaderInspector, ILoadOrderResolver, and ICleaningQueueSorter seam tests.
/// </summary>
internal sealed class LoadOrderTestHarness : IDisposable
{
    private readonly ServiceProvider _provider;

    public string SandboxRoot { get; }
    public IPluginHeaderInspector HeaderInspector { get; }
    public ILoadOrderResolver LoadOrderResolver { get; }
    public ICleaningQueueSorter QueueSorter { get; }

    public LoadOrderTestHarness(string prefix)
    {
        SandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(SandboxRoot);

        var services = new ServiceCollection();
        services.AddAutoQACCore();

        RegisterGame(
            services,
            TargetGame.SkyrimSE,
            GameRelease.SkyrimSE,
            "Skyrim.esm",
            ["Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm"],
            "Skyrim.ccc");

        RegisterGame(
            services,
            TargetGame.Fallout4,
            GameRelease.Fallout4,
            "Fallout4.esm",
            [
                "Fallout4.esm",
                "DLCRobot.esm",
                "DLCworkshop01.esm",
                "DLCCoast.esm",
                "DLCworkshop02.esm",
                "DLCworkshop03.esm",
                "DLCNukaWorld.esm",
                "DLCUltraHighResolution.esm"
            ],
            "Fallout4.ccc");

        _provider = services.BuildServiceProvider();
        HeaderInspector = _provider.GetRequiredService<IPluginHeaderInspector>();
        LoadOrderResolver = _provider.GetRequiredService<ILoadOrderResolver>();
        QueueSorter = _provider.GetRequiredService<ICleaningQueueSorter>();
    }

    public string CreateDir(params string[] segments)
    {
        var path = Path.Combine([SandboxRoot, .. segments]);
        Directory.CreateDirectory(path);
        return path;
    }

    public void Dispose()
    {
        _provider.Dispose();
        if (Directory.Exists(SandboxRoot))
        {
            Directory.Delete(SandboxRoot, recursive: true);
        }
    }

    private static void RegisterGame(
        IServiceCollection services,
        TargetGame game,
        GameRelease release,
        string gameMaster,
        IReadOnlyList<string> officialMasters,
        string cccFileName)
    {
        var descriptor = Substitute.For<ITargetGameDescriptor>();
        var masterKey = PluginKey.Parse(gameMaster);
        descriptor.Game.Returns(game);
        descriptor.DisplayName.Returns(game.ToString());
        descriptor.GameMasterPlugin.Returns(masterKey);
        descriptor.HardBlockedMasters.Returns([masterKey]);
        descriptor.OfficialImplicitMasters.Returns(officialMasters.Select(PluginKey.Parse).ToArray());
        descriptor.CreationClubFileName.Returns(cccFileName);
        descriptor.BundledSkipListPlugins.Returns(Array.Empty<PluginKey>());
        descriptor.LootCoordinates.Returns(new LootGameCoordinates("test", "v0.29", "assets/loot/test.yaml", "Test"));
        descriptor.OnamPolicy.Returns(game == TargetGame.Fallout4 ? OnamPolicy.Always : OnamPolicy.EsmAndEslOnly);
        descriptor.StoreDiscoverySpecs.Returns(Array.Empty<GameStoreDiscoverySpec>());

        var adapter = Substitute.For<IGameCleaningAdapter>();
        adapter.Game.Returns(game);
        adapter.Descriptor.Returns(descriptor);
        adapter.DefaultGameRelease.Returns(release);

        services.AddSingleton(descriptor);
        services.AddSingleton(adapter);
    }
}
