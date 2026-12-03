using System.Text.Json.Serialization;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Parity.Tests.Oracle;

/// <summary>
/// Per-plugin verdict entry for additional non-primary plugins cleaned in a multi-plugin queue fixture
/// (such as <c>header-flags-and-esl-bounds</c>, <c>sse-onam-esm-vs-esp</c>, <c>fo4-onam-always-on</c>,
/// and <c>chained-queue-propagation</c>).
/// </summary>
public sealed record GoldenPluginVerdict : IComparable<GoldenPluginVerdict>
{
    public required string PluginFileName { get; init; }
    public bool Modified { get; init; }
    public int ItmCount { get; init; }
    public int UdrCount { get; init; }
    public int DeletedNavmeshCount { get; init; }
    public int UnundeletableReferenceCount { get; init; }
    public int PassCount { get; init; }
    public IReadOnlyList<SurvivingRecordKey> SurvivingRecords { get; init; } = Array.Empty<SurvivingRecordKey>();
    public required Tes4Summary Tes4 { get; init; }
    public IReadOnlyList<RepairedUdrAssertion> RepairedUdrs { get; init; } = Array.Empty<RepairedUdrAssertion>();

    public int CompareTo(GoldenPluginVerdict? other)
        => other is null ? 1 : StringComparer.OrdinalIgnoreCase.Compare(PluginFileName, other.PluginFileName);

    public static GoldenPluginVerdict CreateFromXEditRun(
        string pluginFileName,
        XEditLogParseResult xEditLog,
        PluginStructuralSnapshot xEditPostCleanSnapshot,
        IReadOnlyList<RepairedUdrAssertion> xEditRepairedUdrs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginFileName);
        ArgumentNullException.ThrowIfNull(xEditLog);
        ArgumentNullException.ThrowIfNull(xEditPostCleanSnapshot);
        ArgumentNullException.ThrowIfNull(xEditRepairedUdrs);

        return new GoldenPluginVerdict
        {
            PluginFileName = pluginFileName,
            Modified = xEditLog.FileModified,
            ItmCount = xEditLog.TotalItmCount,
            UdrCount = xEditLog.TotalUdrCount,
            DeletedNavmeshCount = xEditLog.DeletedNavmeshCount,
            UnundeletableReferenceCount = xEditLog.UnundeletableReferenceCount,
            PassCount = xEditLog.PassCount,
            SurvivingRecords = xEditPostCleanSnapshot.SurvivingRecords.OrderBy(static r => r).ToList(),
            Tes4 = xEditPostCleanSnapshot.Tes4 with
            {
                OnamFormIds = xEditPostCleanSnapshot.Tes4.OnamFormIds.OrderBy(static id => id).ToList()
            },
            RepairedUdrs = xEditRepairedUdrs.OrderBy(static u => u).ToList()
        };
    }

    public GoldenPluginVerdict Canonicalize() => this with
    {
        SurvivingRecords = SurvivingRecords.OrderBy(static r => r).ToList(),
        Tes4 = Tes4 with { OnamFormIds = Tes4.OnamFormIds.OrderBy(static id => id).ToList() },
        RepairedUdrs = RepairedUdrs.OrderBy(static u => u).ToList()
    };
}

/// <summary>
/// Committed JSON golden verdict manifest captured from a live pinned <c>SSEEdit</c>/<c>FO4Edit</c>
/// <c>4.1.5s</c> Quick Auto Clean run (Issue #10). Enables always-on CI parity verification without
/// requiring an xEdit installation on CI runners.
/// </summary>
public sealed record GoldenManifest
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public required string XEditVersion { get; init; }

    [JsonConverter(typeof(JsonStringEnumConverter<TargetGame>))]
    public required TargetGame TargetGame { get; init; }

    public required string FixtureId { get; init; }
    public required string FixtureInputSha256 { get; init; }
    public bool Modified { get; init; }
    public int ItmCount { get; init; }
    public int UdrCount { get; init; }
    public int DeletedNavmeshCount { get; init; }
    public int UnundeletableReferenceCount { get; init; }
    public int PassCount { get; init; }
    public IReadOnlyList<SurvivingRecordKey> SurvivingRecords { get; init; } = Array.Empty<SurvivingRecordKey>();
    public required Tes4Summary Tes4 { get; init; }
    public IReadOnlyList<RepairedUdrAssertion> RepairedUdrs { get; init; } = Array.Empty<RepairedUdrAssertion>();
    public IReadOnlyList<FixtureDeliberateDivergenceKind> DeliberateDivergences { get; init; } =
        Array.Empty<FixtureDeliberateDivergenceKind>();
    public IReadOnlyList<GoldenPluginVerdict> AdditionalPluginVerdicts { get; init; } =
        Array.Empty<GoldenPluginVerdict>();

    /// <summary>
    /// Creates a canonical, deterministically sorted <see cref="GoldenManifest"/> from a live xEdit QAC run.
    /// </summary>
    public static GoldenManifest CreateFromXEditRun(
        TargetGame targetGame,
        string fixtureId,
        string fixtureInputSha256,
        XEditLogParseResult xEditLog,
        PluginStructuralSnapshot xEditPostCleanSnapshot,
        IReadOnlyList<RepairedUdrAssertion> xEditRepairedUdrs,
        IReadOnlyCollection<FixtureDeliberateDivergenceKind>? deliberateDivergences = null,
        IReadOnlyCollection<GoldenPluginVerdict>? additionalPluginVerdicts = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fixtureId);
        ArgumentException.ThrowIfNullOrWhiteSpace(fixtureInputSha256);
        ArgumentNullException.ThrowIfNull(xEditLog);
        ArgumentNullException.ThrowIfNull(xEditPostCleanSnapshot);
        ArgumentNullException.ThrowIfNull(xEditRepairedUdrs);

        var sortedSurviving = xEditPostCleanSnapshot.SurvivingRecords.OrderBy(static r => r).ToList();
        var sortedUdrs = xEditRepairedUdrs.OrderBy(static u => u).ToList();
        var sortedOnam = xEditPostCleanSnapshot.Tes4.OnamFormIds.OrderBy(static id => id).ToList();
        var sortedDivergences = deliberateDivergences is null
            ? new List<FixtureDeliberateDivergenceKind>()
            : deliberateDivergences.Distinct().OrderBy(static d => d).ToList();
        var sortedAdditional = additionalPluginVerdicts is null
            ? new List<GoldenPluginVerdict>()
            : additionalPluginVerdicts.Select(static v => v.Canonicalize()).OrderBy(static v => v).ToList();

        return new GoldenManifest
        {
            SchemaVersion = CurrentSchemaVersion,
            XEditVersion = string.IsNullOrWhiteSpace(xEditLog.XEditVersion) ? "unknown" : xEditLog.XEditVersion,
            TargetGame = targetGame,
            FixtureId = fixtureId,
            FixtureInputSha256 = fixtureInputSha256.ToLowerInvariant(),
            Modified = xEditLog.FileModified,
            ItmCount = xEditLog.TotalItmCount,
            UdrCount = xEditLog.TotalUdrCount,
            DeletedNavmeshCount = xEditLog.DeletedNavmeshCount,
            UnundeletableReferenceCount = xEditLog.UnundeletableReferenceCount,
            PassCount = xEditLog.PassCount,
            SurvivingRecords = sortedSurviving,
            Tes4 = xEditPostCleanSnapshot.Tes4 with { OnamFormIds = sortedOnam },
            RepairedUdrs = sortedUdrs,
            DeliberateDivergences = sortedDivergences,
            AdditionalPluginVerdicts = sortedAdditional
        };
    }

    /// <summary>
    /// Returns a copy with all collections canonically sorted for byte-deterministic JSON serialization.
    /// </summary>
    public GoldenManifest Canonicalize() => this with
    {
        FixtureInputSha256 = FixtureInputSha256.ToLowerInvariant(),
        SurvivingRecords = SurvivingRecords.OrderBy(static r => r).ToList(),
        Tes4 = Tes4 with { OnamFormIds = Tes4.OnamFormIds.OrderBy(static id => id).ToList() },
        RepairedUdrs = RepairedUdrs.OrderBy(static u => u).ToList(),
        DeliberateDivergences = DeliberateDivergences.Distinct().OrderBy(static d => d).ToList(),
        AdditionalPluginVerdicts = AdditionalPluginVerdicts.Select(static v => v.Canonicalize()).OrderBy(static v => v).ToList()
    };
}
