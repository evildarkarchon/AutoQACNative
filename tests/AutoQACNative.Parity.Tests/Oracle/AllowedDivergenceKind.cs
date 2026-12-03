using System.Text.Json.Serialization;

namespace AutoQACNative.Parity.Tests.Oracle;

/// <summary>
/// Closed allowlist of serialization or incidental-fixup divergences permitted between
/// AutoQACNative and <c>SSEEdit</c>/<c>FO4Edit</c> <c>4.1.5s</c> Quick Auto Clean output.
/// Intentionally contains NO wildcard or catch-all member.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<AllowedDivergenceKind>))]
public enum AllowedDivergenceKind
{
    /// <summary>
    /// AutoQACNative preserves untouched top-level <c>GRUP</c> order verbatim, whereas xEdit sorts
    /// top-level <c>GRUP</c>s into canonical signature order.
    /// </summary>
    TopLevelGrupOrder = 0,

    /// <summary>
    /// AutoQACNative strips stale <c>WRLD\OFST</c> subrecords on modified worldspaces, whereas xEdit
    /// rebuilds <c>WRLD\OFST</c>.
    /// </summary>
    WorldspaceOfstStripped = 1,

    /// <summary>
    /// AutoQACNative preserves untouched record compression flags verbatim and ignores the
    /// <c>Compressed</c> (<c>0x00040000</c>) bit uniformly during semantic comparison.
    /// </summary>
    CompressedFlagNormalized = 2,

    /// <summary>
    /// AutoQACNative preserves untouched record subrecord order, unused padding bytes, and float-color
    /// bit patterns verbatim, whereas xEdit re-serializes every surviving record.
    /// </summary>
    UntouchedPhysicalLayout = 3,

    /// <summary>
    /// Narrowly enumerated incidental xEdit <c>AfterLoad</c>/save fixups that xEdit applies to
    /// otherwise untouched records. Must ALWAYS be paired with a specific
    /// <see cref="XEditIncidentalFixupKind"/>.
    /// </summary>
    XEditIncidentalFixup = 4
}

/// <summary>
/// Closed enumeration of specific incidental fixups performed by <c>SSEEdit</c>/<c>FO4Edit</c>
/// on surviving records that AutoQACNative intentionally preserves untouched.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<XEditIncidentalFixupKind>))]
public enum XEditIncidentalFixupKind
{
    /// <summary>Skyrim SE <c>INFO\PNAM</c> previous-info fill or sort fixup.</summary>
    SseInfoPnamFillOrSort = 0,

    /// <summary>Skyrim SE <c>WRLD\RNAM</c> large-reference cleanup.</summary>
    SseWrldRnamCleanup = 1,

    /// <summary><c>NAVI</c> (<c>NVMI</c>/<c>NVSI</c>) stale navmesh-info pruning.</summary>
    NaviPruning = 2,

    /// <summary>Skyrim SE <c>CELL</c> 1-byte <c>DATA</c> expansion or <c>XCLW</c> water-height fixup.</summary>
    SseCellDataOrXclwFixup = 3,

    /// <summary>Skyrim SE <c>RACE</c> legacy <c>BODT</c> to <c>BOD2</c> conversion.</summary>
    SseRaceBodtToBod2 = 4,

    /// <summary>Skyrim SE <c>REFR</c> <c>XPTL</c> removal when <c>XLOC</c> is present.</summary>
    SseRefrXptlRemoval = 5,

    /// <summary>Fallout 4 <c>LVLI</c>/<c>LVLN</c> (<c>wbLLEAfterLoad</c>) or <c>NPC_</c> (<c>wbNPCAfterLoad</c>) fixup.</summary>
    Fo4LleOrNpcAfterLoad = 6,

    /// <summary>xEdit <c>MasterUpdateFixPersistence</c> persistence-flag fixup on untouched records.</summary>
    MasterUpdateFixPersistence = 7,

    /// <summary>xEdit <c>ClampFormID</c> clamping of out-of-range master indices on untouched records.</summary>
    ClampFormIdOnUntouched = 8,

    /// <summary>Fallout 4 <c>WRLD\RNAM</c> large-reference cleanup or <c>WRLD\CLSZ</c> cell-size rebuild.</summary>
    Fo4WrldLargeRefsAndCellSize = 9,

    /// <summary>xEdit synthesizes default <c>WRLD\CNAM</c> (<c>0x0000015F</c> DefaultClimate) on untouched worldspaces lacking <c>CNAM</c>.</summary>
    WrldDefaultClimateSynthesized = 10,

    /// <summary>Skyrim SE <c>wbWEAPAfterLoad</c> clearing CK-corrupted IronSights bits in untouched <c>WEAP\DNAM</c>.</summary>
    SseWeapDnamFlagClear = 11,

    /// <summary>Skyrim SE <c>wbDOBJObjectsAfterLoad</c> pruning <c>Use == 0</c> entries from <c>DOBJ\DNAM</c> and synthesizing required <c>DOBJ\EDID</c>.</summary>
    SseDobjAfterLoadFixup = 12,

    /// <summary>Skyrim SE <c>wbRPLDAfterLoad</c> reversing polygon vertex order in untouched <c>REGN\RPLD</c>.</summary>
    SseRegnRpldVertexReverse = 13,

    /// <summary>xEdit synthesizes missing schema-required default subrecords on untouched records (SSE <c>WATR\NAM5</c>, SSE <c>SCEN\NEXT</c>, FO4 <c>GLOB\FNAM</c>, FO4 <c>NPC_\NAM7</c>).</summary>
    RequiredDefaultSubrecordSynthesized = 14,

    /// <summary>xEdit retains pre-existing empty parented <c>TopicChildren</c>/<c>QuestChildren</c> GRUPs on surviving parents (<c>wbParentedGroupTypes</c>) whereas AutoQACNative prunes them cleanly.</summary>
    EmptyParentedGrupRetained = 15,

    /// <summary>xEdit re-serializes repaired UDR <c>REFR\DATA</c> floats through 6-digit <c>wbFloatDigits</c> rounding (≤1 ULP) whereas AutoQACNative preserves exact Master IEEE-754 bits.</summary>
    RepairedUdrFloatRounding = 16
}

/// <summary>
/// Closed enumeration of narrow, per-fixture deliberate behavior divergences between AutoQACNative
/// and xEdit <c>4.1.5s</c> (Issue #5 / ADR-0001 / ADR-0005). Declared explicitly per fixture so
/// the global differential oracle is never weakened.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<FixtureDeliberateDivergenceKind>))]
public enum FixtureDeliberateDivergenceKind
{
    /// <summary>
    /// AutoQACNative ignores <c>Compressed</c> (<c>0x00040000</c>) uniformly across all record types
    /// (ADR-0005), removing an ITM that differs from its Master solely in compression state.
    /// </summary>
    CompressedOnlyItm = 0,

    /// <summary>
    /// AutoQACNative safely skips UDR repair on localized <c>REFR</c> records carrying a
    /// <c>MapMarker</c> (<c>FULL</c>) string-table entry to prevent string-ID corruption.
    /// </summary>
    LocalizedMapMarkerUdrGuard = 1,

    /// <summary>
    /// AutoQACNative preserves records with unknown subrecords (fail-safe non-ITM) verbatim rather
    /// than dropping or stripping unknown subrecords.
    /// </summary>
    UnknownSubrecordPreserved = 2,

    /// <summary>
    /// AutoQACNative skips/recovers isolated malformed record bodies fail-safely without aborting
    /// the entire plugin or corrupting sibling records.
    /// </summary>
    MalformedRecordBodyRecovered = 3,

    /// <summary>
    /// AutoQACNative fails closed (<see cref="Core.Domain.CleaningStatus.Failed"/>) on structural
    /// framing corruption (truncated GRUP/record, duplicate FormKey, invalid ESL FormID bounds).
    /// </summary>
    StructuralCorruptionFailClosed = 4,

    /// <summary>
    /// AutoQACNative inspects all localized <c>.STRINGS</c> languages (preserving records that differ
    /// in a non-active language such as German), whereas single-language xEdit <c>4.1.5s</c> compares
    /// only the active <c>sLanguage</c> and removes the record as ITM.
    /// </summary>
    LocalizedMultiLanguageItmPreserved = 5,

    /// <summary>
    /// xEdit's Pass 1 save mutated a non-ITM override via <c>MasterUpdateFixPersistence</c>
    /// (<c>Setting Persistent</c>), turning it into an ITM on Pass 2, whereas AutoQACNative preserves
    /// non-ITM overrides untouched.
    /// </summary>
    XEditMasterUpdatePersistencePass2Itm = 6,

    /// <summary>
    /// AutoQACNative's ADR-0001 surgical binary UDR repair patches a deleted reference in-place inside its
    /// existing <c>CELL</c> container, whereas xEdit relocates a cross-cell deleted reference into its
    /// Master's <c>CELL</c> and subsequently removes the emptied source <c>CELL</c> as ITM.
    /// </summary>
    SurgicalInPlaceUdrContainerCellRetained = 7
}

/// <summary>
/// Identifies which layer of the 4-layer differential parity oracle (or golden verifier) produced
/// a violation or recorded divergence.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ParityLayer>))]
public enum ParityLayer
{
    Outcome = 1,
    Structural = 2,
    SemanticRecordDiff = 3,
    DualDirectionIdempotency = 4,
    GoldenManifest = 5
}

/// <summary>
/// Immutable audit record of an explicitly allowed or fixture-annotated divergence observed during
/// differential parity verification.
/// </summary>
public sealed record RecordedDivergence
{
    public ParityLayer Layer { get; }
    public AllowedDivergenceKind? AllowedKind { get; }
    public XEditIncidentalFixupKind? IncidentalFixupKind { get; }
    public FixtureDeliberateDivergenceKind? DeliberateKind { get; }
    public string? RecordKey { get; }
    public string? FieldOrSubrecord { get; }
    public string Description { get; }

    private RecordedDivergence(
        ParityLayer layer,
        AllowedDivergenceKind? allowedKind,
        XEditIncidentalFixupKind? incidentalFixupKind,
        FixtureDeliberateDivergenceKind? deliberateKind,
        string? recordKey,
        string? fieldOrSubrecord,
        string description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            throw new ArgumentException("Divergence description must not be empty.", nameof(description));
        }

        Layer = layer;
        AllowedKind = allowedKind;
        IncidentalFixupKind = incidentalFixupKind;
        DeliberateKind = deliberateKind;
        RecordKey = recordKey;
        FieldOrSubrecord = fieldOrSubrecord;
        Description = description;
    }

    public static RecordedDivergence Allowed(
        ParityLayer layer,
        AllowedDivergenceKind kind,
        string description,
        string? recordKey = null,
        string? fieldOrSubrecord = null)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unrecognized AllowedDivergenceKind.");
        }

        if (kind == AllowedDivergenceKind.XEditIncidentalFixup)
        {
            throw new ArgumentException(
                "XEditIncidentalFixup must be created via IncidentalFixup(...) with a specific XEditIncidentalFixupKind.",
                nameof(kind));
        }

        return new RecordedDivergence(layer, kind, null, null, recordKey, fieldOrSubrecord, description);
    }

    public static RecordedDivergence IncidentalFixup(
        ParityLayer layer,
        XEditIncidentalFixupKind fixupKind,
        string description,
        string? recordKey = null,
        string? fieldOrSubrecord = null)
    {
        if (!Enum.IsDefined(fixupKind))
        {
            throw new ArgumentOutOfRangeException(nameof(fixupKind), fixupKind, "Unrecognized XEditIncidentalFixupKind.");
        }

        return new RecordedDivergence(
            layer,
            AllowedDivergenceKind.XEditIncidentalFixup,
            fixupKind,
            null,
            recordKey,
            fieldOrSubrecord,
            description);
    }

    public static RecordedDivergence Deliberate(
        ParityLayer layer,
        FixtureDeliberateDivergenceKind deliberateKind,
        string description,
        string? recordKey = null,
        string? fieldOrSubrecord = null)
    {
        if (!Enum.IsDefined(deliberateKind))
        {
            throw new ArgumentOutOfRangeException(nameof(deliberateKind), deliberateKind, "Unrecognized FixtureDeliberateDivergenceKind.");
        }

        return new RecordedDivergence(layer, null, null, deliberateKind, recordKey, fieldOrSubrecord, description);
    }

    public string KindLabel => (AllowedKind, IncidentalFixupKind, DeliberateKind) switch
    {
        (AllowedDivergenceKind.XEditIncidentalFixup, { } fixup, _) => $"XEditIncidentalFixup:{fixup}",
        ({ } allowed, _, _) => allowed.ToString(),
        (_, _, { } deliberate) => $"Deliberate:{deliberate}",
        _ => "Unknown"
    };
}

/// <summary>
/// Hard parity violation emitted by any layer of the differential parity oracle.
/// Any unclassified divergence produces a <see cref="ParityViolation"/> and fails the verdict.
/// </summary>
public sealed record ParityViolation(
    ParityLayer Layer,
    string Code,
    string Message,
    string? RecordKey = null,
    string? FieldOrSubrecord = null,
    string? AutoQacValue = null,
    string? XEditValue = null);

/// <summary>
/// Per-fixture options supplied to the parity oracle. Carries narrow deliberate behavior divergence
/// annotations without weakening the global allowlist.
/// </summary>
public sealed record OracleComparisonOptions
{
    public static OracleComparisonOptions Default { get; } = new();

    public IReadOnlySet<FixtureDeliberateDivergenceKind> DeliberateDivergences { get; init; } =
        new HashSet<FixtureDeliberateDivergenceKind>();

    /// <summary>
    /// Optional set of canonical record keys (<c>PluginName:FormIdHex</c>, e.g. <c>Skyrim.esm:000800</c>)
    /// specifically scoped for fixture-level deliberate divergences. When empty, the declared
    /// <see cref="DeliberateDivergences"/> apply only to records matching that specific divergence predicate.
    /// </summary>
    public IReadOnlySet<string> ScopedDeliberateRecordKeys { get; init; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Optional per-kind canonical record keys (<c>OriginatingPlugin:FormIdHex</c>) restricting each
    /// deliberate divergence kind to its exact annotated record(s). When populated for a kind, only
    /// records in that kind's set are eligible for that divergence.
    /// </summary>
    public IReadOnlyDictionary<FixtureDeliberateDivergenceKind, IReadOnlySet<string>> ScopedDeliberateRecordKeysByKind { get; init; } =
        new Dictionary<FixtureDeliberateDivergenceKind, IReadOnlySet<string>>();

    /// <summary>
    /// Optional exact number of <see cref="FixtureDeliberateDivergenceKind.CompressedOnlyItm"/>
    /// records expected to be removed by AutoQACNative beyond xEdit's ITM count.
    /// </summary>
    public int? ExpectedCompressedOnlyItmCount { get; init; }

    /// <summary>
    /// Optional exact number of <see cref="FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard"/>
    /// records expected to be skipped by AutoQACNative rather than repaired.
    /// </summary>
    public int? ExpectedLocalizedMapMarkerUdrSkipCount { get; init; }

    /// <summary>
    /// Optional exact number of <see cref="FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved"/>
    /// records expected to be preserved by multi-language AutoQACNative while removed by single-language xEdit.
    /// </summary>
    public int? ExpectedLocalizedMultiLanguageItmPreservedCount { get; init; }

    /// <summary>
    /// Optional exact number of <see cref="FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved"/>
    /// records expected to be preserved by AutoQACNative.
    /// </summary>
    public int? ExpectedUnknownSubrecordPreservedCount { get; init; }

    /// <summary>
    /// Optional exact number of <see cref="FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered"/>
    /// records expected to be recovered/preserved by AutoQACNative.
    /// </summary>
    public int? ExpectedMalformedRecordBodyRecoveredCount { get; init; }

    /// <summary>
    /// Optional exact number of <see cref="FixtureDeliberateDivergenceKind.XEditMasterUpdatePersistencePass2Itm"/>
    /// records mutated to Persistent on Pass 1 and removed as ITM on Pass 2 by xEdit.
    /// </summary>
    public int? ExpectedXEditMasterUpdatePersistencePass2ItmCount { get; init; }

    /// <summary>
    /// Optional exact number of <see cref="FixtureDeliberateDivergenceKind.SurgicalInPlaceUdrContainerCellRetained"/>
    /// container <c>CELL</c> records retained by AutoQACNative for in-place UDR repairs that xEdit relocated.
    /// </summary>
    public int? ExpectedSurgicalInPlaceUdrContainerCellRetainedCount { get; init; }

    /// <summary>
    /// True ONLY when both AutoQACNative and xEdit left an <c>AlreadyClean</c> plugin byte-for-byte
    /// untouched on disk, permitting pre-existing empty GRUPs that are identical in both outputs.
    /// </summary>
    public bool AllowUntouchedPreExistingEmptyGrups { get; init; }

    public bool HasDeliberate(FixtureDeliberateDivergenceKind kind) => DeliberateDivergences.Contains(kind);

    public bool IsRecordInDeliberateScope(string canonicalRecordKey)
        => ScopedDeliberateRecordKeys.Count == 0 || ScopedDeliberateRecordKeys.Contains(canonicalRecordKey);

    public bool IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind kind, string canonicalRecordKey)
    {
        if (ScopedDeliberateRecordKeysByKind.TryGetValue(kind, out var kindSet) && kindSet.Count > 0)
        {
            return kindSet.Contains(canonicalRecordKey);
        }

        return IsRecordInDeliberateScope(canonicalRecordKey);
    }

    public static OracleComparisonOptions WithDeliberate(
        params FixtureDeliberateDivergenceKind[] kinds)
        => new()
        {
            DeliberateDivergences = new HashSet<FixtureDeliberateDivergenceKind>(kinds)
        };
}
