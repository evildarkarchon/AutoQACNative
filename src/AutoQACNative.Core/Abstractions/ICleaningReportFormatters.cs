using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Selects whether the Plain Text Cleaning Report formatter emits compact clipboard output
/// (summary + warnings) or full <c>.txt</c> export output (including per-Plugin affected-record listings).
/// </summary>
public enum PlainTextReportMode
{
    Compact = 0,
    Full = 1
}

/// <summary>
/// Optional formatting context and layout controls for <see cref="IPlainTextReportFormatter"/>.
/// </summary>
public sealed record PlainTextReportOptions
{
    public PlainTextReportMode Mode { get; init; } = PlainTextReportMode.Full;
    public string? AppVersion { get; init; }
    public string? EnvironmentBadge { get; init; }
    public string? OutputArchivePath { get; init; }

    public bool IncludeAffectedRecords => Mode == PlainTextReportMode.Full;
}

/// <summary>
/// Formats a <see cref="CleaningRunReport"/> as human-readable plain text in either
/// compact clipboard mode or full <c>.txt</c> export mode.
/// </summary>
public interface IPlainTextReportFormatter
{
    string Format(CleaningRunReport report, PlainTextReportOptions? options = null);
}

/// <summary>
/// Formats affected-record findings from a <see cref="CleaningRunReport"/> or single
/// <see cref="PluginCleaningResult"/> as RFC 4180 CSV with formula neutralization and UTF-8 BOM support.
/// </summary>
public interface ICsvReportFormatter
{
    string Format(CleaningRunReport report);
    string Format(PluginCleaningResult result);
    byte[] FormatUtf8Bom(CleaningRunReport report);
    byte[] FormatUtf8Bom(PluginCleaningResult result);
}

/// <summary>
/// Output flavor for LOOT v0.29 YAML Cleaning Report snippets.
/// </summary>
public enum LootYamlFlavor
{
    /// <summary>
    /// LOOT masterlist PR format using <c>&lt;&lt;: *quickClean</c> / <c>&lt;&lt;: *reqManualFix</c> prelude merge anchors.
    /// </summary>
    MasterlistPr = 0,

    /// <summary>
    /// Standalone userlist-safe format omitting masterlist prelude anchors so snippets parse cleanly in <c>userlist.yaml</c>.
    /// </summary>
    UserlistSafe = 1
}

/// <summary>
/// Optional formatting context for <see cref="ILootYamlReportFormatter"/>.
/// </summary>
public sealed record LootYamlReportOptions
{
    public LootYamlFlavor Flavor { get; init; } = LootYamlFlavor.MasterlistPr;
    public string? AppVersion { get; init; }
}

/// <summary>
/// Result of formatting a single <see cref="PluginCleaningResult"/> as a LOOT v0.29 YAML plugin list item.
/// </summary>
public sealed record LootYamlPluginFormatResult
{
    public required PluginKey Plugin { get; init; }
    public required bool IsEligible { get; init; }
    public string? Yaml { get; init; }
    public string? IneligibleReason { get; init; }
}

/// <summary>
/// Result of formatting an entire <see cref="CleaningRunReport"/> as a LOOT v0.29 YAML document under <c>plugins:</c>.
/// </summary>
public sealed record LootYamlRunFormatResult
{
    public required bool HasEntries { get; init; }
    public required string Yaml { get; init; }
    public IReadOnlyList<PluginKey> IncludedPlugins { get; init; } = Array.Empty<PluginKey>();
    public IReadOnlyList<LootYamlPluginFormatResult> OmittedPlugins { get; init; } = Array.Empty<LootYamlPluginFormatResult>();
}

/// <summary>
/// Formats Cleaning Report outcomes as LOOT v0.29 YAML snippets in Masterlist PR or Userlist-safe flavor
/// using strict status-aware emission rules.
/// </summary>
public interface ILootYamlReportFormatter
{
    LootYamlPluginFormatResult FormatPlugin(
        PluginCleaningResult result,
        CleaningMode mode,
        LootYamlReportOptions? options = null);

    LootYamlRunFormatResult FormatRun(
        CleaningRunReport report,
        LootYamlReportOptions? options = null);
}
