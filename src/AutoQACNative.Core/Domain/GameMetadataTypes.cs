namespace AutoQACNative.Core.Domain;

/// <summary>
/// Controls when a Target Game maintains the TES4 ONAM (overridden forms) subrecord.
/// </summary>
public enum OnamPolicy
{
    /// <summary>
    /// Maintain ONAM only for master-tier plugins (.esm, .esl, and ESM-flagged .esp; Skyrim SE/AE xEdit rule).
    /// Plain .esp and ESL-only .esp without the ESM flag omit ONAM.
    /// </summary>
    EsmAndEslOnly = 0,

    /// <summary>
    /// Maintain ONAM for all plugin types (Fallout 4 rule).
    /// </summary>
    Always = 1
}

/// <summary>
/// Storefront or manual source of a Target Game installation.
/// </summary>
public enum StoreEdition
{
    Steam = 0,
    Gog = 1,
    Manual = 2
}

/// <summary>
/// LOOT v0.29 masterlist coordinates and bundled snapshot location for a Target Game.
/// </summary>
public sealed record LootGameCoordinates(
    string RepositoryName,
    string MasterlistBranch,
    string BundledRelativePath,
    string LootAppDataFolderName);

/// <summary>
/// Store-specific Windows discovery metadata pairing an installation source with its
/// default LocalAppData Plugins.txt folder.
/// </summary>
public sealed record GameStoreDiscoverySpec(
    StoreEdition Edition,
    string StoreAppId,
    string RegistrySubKey,
    string RegistryValueName,
    string LocalAppDataFolderName);
