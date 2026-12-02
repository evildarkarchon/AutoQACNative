using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Pure, Mutagen-free game metadata descriptor for a supported Target Game.
/// </summary>
public interface ITargetGameDescriptor
{
    TargetGame Game { get; }
    string DisplayName { get; }
    PluginKey GameMasterPlugin { get; }
    IReadOnlyList<PluginKey> HardBlockedMasters { get; }
    IReadOnlyList<PluginKey> OfficialImplicitMasters { get; }
    string CreationClubFileName { get; }
    IReadOnlyList<PluginKey> BundledSkipListPlugins { get; }
    string? BundledSkipListRationale => null;
    LootGameCoordinates LootCoordinates { get; }
    OnamPolicy OnamPolicy { get; }
    IReadOnlySet<string> OnamEligibleSignatures { get; }
    bool SupportsOrphanedQuestChildrenGroups { get; }
    IReadOnlyList<GameStoreDiscoverySpec> StoreDiscoverySpecs { get; }
}
