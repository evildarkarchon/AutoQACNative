using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Games.Fallout4;

/// <summary>
/// Pure, Mutagen-free game metadata descriptor for Fallout 4.
/// </summary>
public sealed class Fallout4TargetGameDescriptor : ITargetGameDescriptor
{
    public static Fallout4TargetGameDescriptor Instance { get; } = new();

    private static readonly PluginKey Fallout4Master = PluginKey.Parse("Fallout4.esm");

    private static readonly IReadOnlyList<PluginKey> HardBlocked =
    [
        Fallout4Master
    ];

    private static readonly IReadOnlyList<PluginKey> OfficialDlcs =
    [
        PluginKey.Parse("DLCRobot.esm"),
        PluginKey.Parse("DLCworkshop01.esm"),
        PluginKey.Parse("DLCCoast.esm"),
        PluginKey.Parse("DLCworkshop02.esm"),
        PluginKey.Parse("DLCworkshop03.esm"),
        PluginKey.Parse("DLCNukaWorld.esm"),
        PluginKey.Parse("DLCUltraHighResolution.esm")
    ];

    private static readonly IReadOnlyList<PluginKey> OfficialMasters =
    [
        Fallout4Master,
        .. OfficialDlcs
    ];

    private static readonly IReadOnlyList<GameStoreDiscoverySpec> DiscoverySpecs =
    [
        new GameStoreDiscoverySpec(
            StoreEdition.Steam,
            StoreAppId: "377160",
            RegistrySubKey: @"SOFTWARE\WOW6432Node\Bethesda Softworks\Fallout4",
            RegistryValueName: "installed path",
            LocalAppDataFolderName: "Fallout4"),
        new GameStoreDiscoverySpec(
            StoreEdition.Gog,
            StoreAppId: "1998527297",
            RegistrySubKey: @"SOFTWARE\WOW6432Node\GOG.com\Games\1998527297",
            RegistryValueName: "path",
            LocalAppDataFolderName: "Fallout4")
    ];

    private static readonly LootGameCoordinates Loot = new(
        RepositoryName: "fallout4",
        MasterlistBranch: "v0.29",
        BundledRelativePath: "assets/loot/v0.29/fallout4/masterlist.yaml",
        LootAppDataFolderName: "Fallout4");

    private static readonly IReadOnlySet<string> OnamSignatures = new HashSet<string>(StringComparer.Ordinal)
    {
        "NAVM", "LAND", "REFR", "PGRE", "PMIS", "ACHR", "ACRE",
        "PARW", "PBEA", "PFLA", "PCON", "PBAR", "PHZD",
        "SCEN", "DLBR", "DIAL", "INFO"
    };

    public TargetGame Game => TargetGame.Fallout4;
    public string DisplayName => "Fallout 4";
    public PluginKey GameMasterPlugin => Fallout4Master;
    public IReadOnlyList<PluginKey> HardBlockedMasters => HardBlocked;
    public IReadOnlyList<PluginKey> OfficialImplicitMasters => OfficialMasters;
    public string CreationClubFileName => "Fallout4.ccc";
    public IReadOnlyList<PluginKey> BundledSkipListPlugins => OfficialDlcs;
    public string BundledSkipListRationale =>
        "Fallout 4 official DLCs are default-skipped because cleaning them is generally not recommended across 1.10.163 and 1.11.221 installations. "
        + "You can explicitly allow this Plugin if you intend to clean it.";
    public LootGameCoordinates LootCoordinates => Loot;
    public OnamPolicy OnamPolicy => OnamPolicy.Always;
    public IReadOnlySet<string> OnamEligibleSignatures => OnamSignatures;
    public bool SupportsOrphanedQuestChildrenGroups => true;
    public IReadOnlyList<GameStoreDiscoverySpec> StoreDiscoverySpecs => DiscoverySpecs;
}
