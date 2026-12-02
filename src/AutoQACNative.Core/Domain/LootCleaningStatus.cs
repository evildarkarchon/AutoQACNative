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

/// <summary>
/// Distinguishes why a Plugin classified as <see cref="LootCleaningStatus.Unknown"/>
/// so downgraded or unlisted builds are never equated with clean.
/// </summary>
public enum LootUnknownReason
{
    /// <summary>
    /// Plugin filename does not appear in loaded LOOT dirty/clean metadata.
    /// </summary>
    NotInLoot = 0,

    /// <summary>
    /// Plugin filename matches LOOT entries, but its CRC-32 did not match any known build
    /// (for example, downgraded Fallout 4 v1.10.163 against v0.29 masterlist).
    /// </summary>
    UnrecognizedCrc = 1,

    /// <summary>
    /// No LOOT masterlist or userlist metadata was available to evaluate against.
    /// </summary>
    MetadataUnavailable = 2
}

/// <summary>
/// Advisory LOOT pre-clean and post-clean CRC-32 / count comparison metadata recorded
/// alongside authoritative on-disk findings in a Cleaning Report.
/// </summary>
public sealed record LootCleaningComparison
{
    public uint? PreCleanCrc32 { get; init; }
    public uint? PostCleanCrc32 { get; init; }
    public required LootCleaningStatus PreCleanStatus { get; init; }
    public LootUnknownReason? PreCleanUnknownReason { get; init; }
    public uint? ExpectedItmCount { get; init; }
    public uint? ExpectedUdrCount { get; init; }
    public uint? ExpectedNavCount { get; init; }
    public string? PreCleanUtility { get; init; }
    public string? PreCleanDetail { get; init; }
    public bool PreCleanRequiresManualFix { get; init; }
    public LootCleaningStatus? PostCleanStatus { get; init; }
    public LootUnknownReason? PostCleanUnknownReason { get; init; }
    public string? PostCleanUtility { get; init; }
    public bool CountsDivergedFromLoot { get; init; }
    public string? InformationalNote { get; init; }

    public bool PostCleanVerifiedClean => PostCleanStatus == LootCleaningStatus.KnownClean;
}
