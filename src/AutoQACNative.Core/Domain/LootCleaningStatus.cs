namespace AutoQACNative.Core.Domain;

/// <summary>
/// Advisory LOOT Cleaning Status classification for a Plugin against
/// checksum-indexed LOOT metadata.
/// </summary>
public enum LootCleaningStatus
{
    KnownDirty = 0,
    KnownClean = 1,
    Unknown = 2
}
