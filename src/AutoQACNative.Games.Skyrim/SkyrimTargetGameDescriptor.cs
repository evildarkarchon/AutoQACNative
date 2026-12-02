using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Games.Skyrim;

/// <summary>
/// Pure, Mutagen-free game metadata descriptor for Skyrim Special Edition / Anniversary Edition.
/// </summary>
public sealed class SkyrimTargetGameDescriptor : ITargetGameDescriptor
{
    public static SkyrimTargetGameDescriptor Instance { get; } = new();

    private static readonly PluginKey SkyrimMaster = PluginKey.Parse("Skyrim.esm");

    private static readonly IReadOnlyList<PluginKey> HardBlocked =
    [
        SkyrimMaster
    ];

    private static readonly IReadOnlyList<PluginKey> OfficialMasters =
    [
        SkyrimMaster,
        PluginKey.Parse("Update.esm"),
        PluginKey.Parse("Dawnguard.esm"),
        PluginKey.Parse("HearthFires.esm"),
        PluginKey.Parse("Dragonborn.esm")
    ];

    private static readonly IReadOnlyList<GameStoreDiscoverySpec> DiscoverySpecs =
    [
        new GameStoreDiscoverySpec(
            StoreEdition.Steam,
            StoreAppId: "489830",
            RegistrySubKey: @"SOFTWARE\WOW6432Node\Bethesda Softworks\Skyrim Special Edition",
            RegistryValueName: "installed path",
            LocalAppDataFolderName: "Skyrim Special Edition"),
        new GameStoreDiscoverySpec(
            StoreEdition.Gog,
            StoreAppId: "1711230643",
            RegistrySubKey: @"SOFTWARE\WOW6432Node\GOG.com\Games\1711230643",
            RegistryValueName: "path",
            LocalAppDataFolderName: "Skyrim Special Edition GOG")
    ];

    private static readonly LootGameCoordinates Loot = new(
        RepositoryName: "skyrimse",
        MasterlistBranch: "v0.29",
        BundledRelativePath: "assets/loot/v0.29/skyrimse/masterlist.yaml",
        LootAppDataFolderName: "Skyrim Special Edition");

    private static readonly IReadOnlySet<string> OnamSignatures = new HashSet<string>(StringComparer.Ordinal)
    {
        "NAVM", "LAND", "REFR", "PGRE", "PMIS", "ACHR", "ACRE",
        "PARW", "PBEA", "PFLA", "PCON", "PBAR", "PHZD",
        "SCEN", "DLBR", "DIAL", "INFO"
    };

    public TargetGame Game => TargetGame.SkyrimSE;
    public string DisplayName => "Skyrim Special Edition / AE";
    public PluginKey GameMasterPlugin => SkyrimMaster;
    public IReadOnlyList<PluginKey> HardBlockedMasters => HardBlocked;
    public IReadOnlyList<PluginKey> OfficialImplicitMasters => OfficialMasters;
    public string CreationClubFileName => "Skyrim.ccc";
    public IReadOnlyList<PluginKey> BundledSkipListPlugins => Array.Empty<PluginKey>();
    public LootGameCoordinates LootCoordinates => Loot;
    public OnamPolicy OnamPolicy => OnamPolicy.EsmAndEslOnly;
    public IReadOnlySet<string> OnamEligibleSignatures => OnamSignatures;
    public bool SupportsOrphanedQuestChildrenGroups => false;
    public IReadOnlyList<GameStoreDiscoverySpec> StoreDiscoverySpecs => DiscoverySpecs;
}
