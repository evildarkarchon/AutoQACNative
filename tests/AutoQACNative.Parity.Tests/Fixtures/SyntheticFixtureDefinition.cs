using AutoQACNative.Core.Domain;

namespace AutoQACNative.Parity.Tests.Fixtures;

/// <summary>
/// Closed set of narrow, per-fixture deliberate behavior divergences between AutoQACNative and
/// TES5Edit <c>4.1.5s</c>. Attached strictly to individual synthetic fixtures so the global parity
/// oracle is never weakened.
/// </summary>
public enum FixtureDeliberateDivergenceReason
{
    /// <summary>
    /// AutoQACNative ignores the <c>Compressed</c> (<c>0x0004_0000</c>) record header flag uniformly
    /// across all record types, whereas TES5Edit ignores it only on <c>CELL</c>, <c>LAND</c>,
    /// <c>NAVM</c>, and <c>NPC_</c>.
    /// </summary>
    CompressedOnlyItm = 0,

    /// <summary>
    /// AutoQACNative skips UDR repair with a <see cref="CleaningWarningCategory.LocalizedMapMarkerSkipped"/>
    /// warning when a localized target deletes a <c>PlacedObject</c> carrying a localized
    /// <c>MapMarker.Name</c> (<c>REFR.FULL</c>), preventing corrupt cross-plugin <c>.STRINGS</c> IDs.
    /// </summary>
    LocalizedMapMarkerUdrGuard = 1,

    /// <summary>
    /// AutoQACNative never removes records containing unknown subrecords and emits an
    /// <see cref="CleaningWarningCategory.UnknownSubrecordPreserved"/> warning while preserving the
    /// record bytes verbatim.
    /// </summary>
    UnknownSubrecordPreserved = 2,

    /// <summary>
    /// AutoQACNative recovers cleanly from an isolated malformed record body by emitting a
    /// <see cref="CleaningWarningCategory.RecordParseSkipped"/> warning and preserving the record
    /// verbatim rather than aborting the whole plugin or crashing.
    /// </summary>
    MalformedRecordBodyRecovered = 3,

    /// <summary>
    /// AutoQACNative fails closed (<see cref="CleaningStatus.Failed"/>) without modifying disk bytes
    /// when a plugin exhibits structural framing, <c>TES4</c>, or Light/ESL FormID bounds corruption.
    /// </summary>
    StructuralCorruptionFailClosed = 4,

    /// <summary>
    /// AutoQACNative evaluates all available localized <c>.STRINGS</c> languages (preserving overrides
    /// that differ in a non-active language such as German), whereas single-language xEdit <c>4.1.5s</c>
    /// compares only the active <c>sLanguage</c> and removes the record as ITM.
    /// </summary>
    LocalizedMultiLanguageItmPreserved = 5,

    /// <summary>
    /// xEdit's <c>MasterUpdateFixPersistence</c> sets the <c>Persistent</c> flag on a non-persistent
    /// record during Pass 1 save, turning it into an ITM removed on Pass 2; AutoQACNative preserves
    /// the original record flags read-only.
    /// </summary>
    XEditMasterUpdatePersistencePass2Itm = 6,

    /// <summary>
    /// AutoQACNative repairs a deleted placed reference surgically in-place inside its original
    /// <c>CELL</c> container (ADR-0001), whereas xEdit relocates the repaired UDR to its master's
    /// <c>CELL</c> and removes the now-empty container <c>CELL</c> on Pass 2.
    /// </summary>
    SurgicalInPlaceUdrContainerCellRetained = 7
}

/// <summary>
/// Typed annotation recording an expected deliberate divergence on a specific synthetic fixture.
/// </summary>
public sealed record FixtureDeliberateDivergence(
    FixtureDeliberateDivergenceReason Reason,
    string Explanation,
    string? AffectedRecordLabel = null,
    string? CanonicalRecordKey = null);

/// <summary>
/// A single deterministic file materialized inside a synthetic fixture's <c>Data/</c> directory.
/// </summary>
/// <param name="RelativePath">
/// Forward-slash-normalized relative path inside <c>Data/</c> (e.g. <c>"DirtyMod.esp"</c>,
/// <c>"Strings/LocMod_English.STRINGS"</c>, <c>"LocMod.bsa"</c>).
/// </param>
/// <param name="Content">Exact deterministic raw file bytes.</param>
public sealed record MaterializedFixtureFile(
    string RelativePath,
    byte[] Content);

/// <summary>
/// Immutable descriptor for a programmatic, byte-deterministic synthetic parity fixture.
/// </summary>
public sealed record SyntheticFixtureDefinition
{
    public required string FixtureId { get; init; }
    public required TargetGame TargetGame { get; init; }
    public required string Description { get; init; }
    public required string TargetPluginFileName { get; init; }
    public required IReadOnlyList<string> QueuePlugins { get; init; }
    public required IReadOnlyList<string> MasterPluginFileNames { get; init; }
    public required IReadOnlyList<string> LoadOrderPluginFileNames { get; init; }
    public bool UsesArchives { get; init; }
    public IReadOnlyList<string> ArchiveFileNames { get; init; } = Array.Empty<string>();
    public IReadOnlyList<FixtureDeliberateDivergence> ExpectedDeliberateDivergences { get; init; } =
        Array.Empty<FixtureDeliberateDivergence>();
    public bool ExpectAutoQacAbort { get; init; }
    public required Func<IReadOnlyList<MaterializedFixtureFile>> BuildFiles { get; init; }

    /// <summary>
    /// Materializes this fixture into a fresh isolated workspace containing <c>Data/</c> and
    /// <c>plugins.txt</c>.
    /// </summary>
    public MaterializedFixtureWorkspace Materialize(string? rootDirectory = null)
        => MaterializedFixtureWorkspace.Create(this, rootDirectory);

    /// <summary>
    /// Computes the deterministic <c>fixtureInputSha256</c> directly from the fixture's generated files.
    /// Produces the exact same digest as <see cref="MaterializedFixtureWorkspace.FixtureInputSha256"/>.
    /// </summary>
    public string ComputeInputSha256()
        => FixtureDeterminismHasher.ComputeSha256FromFiles(BuildFiles());
}
