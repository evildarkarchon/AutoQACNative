using System.Text.RegularExpressions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// A LOOT v0.29 'dirty' checksum-indexed Plugin cleaning entry.
/// </summary>
public sealed record LootDirtyEntry(
    uint Crc32,
    uint ItmCount,
    uint UdrCount,
    uint NavCount,
    string Utility,
    string? Detail = null,
    bool RequiresManualFix = false)
{
    public bool HasDeletedNavmeshes => NavCount > 0;
    public bool IsNavOnly => ItmCount == 0 && UdrCount == 0 && NavCount > 0;
    public string FormattedCrc32 => $"0x{Crc32:X8}";
}

/// <summary>
/// Stable diagnostic warning codes emitted during LOOT discovery, parsing, classification, and refresh.
/// </summary>
public static class LootDiagnosticCodes
{
    public const string ConditionalEntrySkipped = "LOOT_CONDITIONAL_ENTRY_SKIPPED";
    public const string SameFileCrcConflict = "LOOT_SAME_FILE_CRC_CONFLICT";
    public const string InvalidRegex = "LOOT_INVALID_REGEX";
    public const string MasterlistFallback = "LOOT_MASTERLIST_FALLBACK";
    public const string UserlistLoadFailed = "LOOT_USERLIST_LOAD_FAILED";
    public const string UserlistNotFound = "LOOT_USERLIST_NOT_FOUND";
    public const string RefreshFailed = "LOOT_REFRESH_FAILED";
    public const string RefreshInvalidYaml = "LOOT_REFRESH_INVALID_YAML";
    public const string CacheWriteFailed = "LOOT_CACHE_WRITE_FAILED";
}

/// <summary>
/// A LOOT v0.29 'clean' checksum-indexed Plugin verification entry.
/// </summary>
public sealed record LootCleanEntry(
    uint Crc32,
    string Utility)
{
    public string FormattedCrc32 => $"0x{Crc32:X8}";
}

/// <summary>
/// Cleaning entries associated with a single LOOT plugin pattern (exact filename or regex).
/// </summary>
public sealed record LootPluginMetadataEntry(
    string Name,
    bool IsRegex,
    IReadOnlyList<LootDirtyEntry> DirtyEntries,
    IReadOnlyList<LootCleanEntry> CleanEntries)
{
    public bool HasCleaningData => DirtyEntries.Count > 0 || CleanEntries.Count > 0;
}

/// <summary>
/// Non-fatal diagnostic warning produced during LOOT discovery, YAML parsing, or refresh.
/// Surfaced quietly in the UI left-rail footer without blocking cleaning.
/// </summary>
public sealed record LootDiagnosticWarning(
    string Code,
    string Message,
    string? FilePath = null,
    string? Detail = null);

/// <summary>
/// Result of parsing a single LOOT masterlist.yaml or userlist.yaml document.
/// </summary>
public sealed record LootParsedDocument(
    IReadOnlyList<LootPluginMetadataEntry> Plugins,
    int SkippedConditionalEntryCount,
    IReadOnlyList<LootDiagnosticWarning> Warnings);

/// <summary>
/// Pure-C# LOOT v0.29 YAML parser using YamlDotNet MergingParser for dirty/clean cleaning metadata.
/// </summary>
public interface ILootYamlParser
{
    LootParsedDocument Parse(TextReader reader, string? sourceFilePath = null);
    LootParsedDocument Parse(string yamlContent, string? sourceFilePath = null);
    Task<LootParsedDocument> ParseFileAsync(string filePath, CancellationToken cancellationToken = default);
}

/// <summary>
/// IEEE 802.3 CRC-32 file hasher matching LOOT's raw-file checksum calculation,
/// caching (Path, FileSize, LastWriteTimeUtc) to avoid redundant disk reads.
/// </summary>
public interface IPluginCrc32Hasher
{
    Task<uint> ComputeCrc32Async(
        string filePath,
        bool bypassCache = false,
        CancellationToken cancellationToken = default);

    uint ComputeCrc32(ReadOnlySpan<byte> data);

    void ClearCache();
}

/// <summary>
/// Which tier in AutoQACNative's 4-tier discovery chain supplied the active LOOT masterlist.
/// </summary>
public enum LootMasterlistSourceKind
{
    CachedHttps = 0,
    LocalLootDesktop = 1,
    LocalVortex = 2,
    BundledSnapshot = 3,
    Unavailable = 4
}

/// <summary>
/// Which single read-only source supplied the active LOOT userlist overlay.
/// </summary>
public enum LootUserlistSourceKind
{
    None = 0,
    Disabled = 1,
    CustomOverride = 2,
    LocalLootDesktop = 3,
    LocalVortex = 4
}

/// <summary>
/// Provenance and freshness details for the loaded LOOT masterlist.
/// </summary>
public sealed record LootMasterlistSourceInfo(
    LootMasterlistSourceKind Kind,
    string? FilePath,
    string RepositoryName,
    string? Branch,
    string? ETag = null,
    string? BundledCommitSha = null,
    DateTimeOffset? LastCheckedUtc = null,
    DateTimeOffset? LastUpdatedUtc = null);

/// <summary>
/// Provenance details for the single-source read-only LOOT userlist overlay.
/// </summary>
public sealed record LootUserlistSourceInfo(
    LootUserlistSourceKind Kind,
    string? FilePath,
    bool Loaded);

/// <summary>
/// Optional inputs governing LOOT masterlist/userlist discovery for a load or refresh call.
/// </summary>
public sealed record LootLoadOptions
{
    public static LootLoadOptions Default { get; } = new();

    public string? GameInstallPath { get; init; }
    public string? CustomUserlistPath { get; init; }
    public bool? EnableUserlist { get; init; }
}

/// <summary>
/// Outcome of an HTTPS conditional GET refresh against raw.githubusercontent.com/loot/&lt;repo&gt;/v0.29/masterlist.yaml.
/// </summary>
public enum LootRefreshOutcome
{
    Updated = 0,
    NotModified = 1,
    SkippedThrottled = 2,
    SkippedOfflineMode = 3,
    Failed = 4
}

/// <summary>
/// Structured outcome of a manual or launch-time LOOT masterlist refresh check.
/// </summary>
public sealed record LootRefreshResult(
    LootRefreshOutcome Outcome,
    LootMetadataSnapshot? Snapshot,
    string? ETag = null,
    DateTimeOffset? CheckedAtUtc = null,
    LootDiagnosticWarning? Warning = null);

/// <summary>
/// HTTP boundary response returned by <see cref="ILootMasterlistHttpClient"/>.
/// </summary>
public sealed record LootHttpFetchResponse(
    int StatusCode,
    string? Content = null,
    string? ETag = null,
    DateTimeOffset? LastModifiedUtc = null,
    string? ErrorMessage = null)
{
    public bool IsSuccess => StatusCode == 200;
    public bool IsNotModified => StatusCode == 304;
}

/// <summary>
/// HTTP boundary abstraction for fetching LOOT v0.29 masterlists with conditional ETag headers.
/// </summary>
public interface ILootMasterlistHttpClient
{
    Task<LootHttpFetchResponse> FetchMasterlistAsync(
        Uri masterlistUri,
        string? ifNoneMatchETag,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// OS-boundary path provider for read-only discovery of external standalone LOOT/MO2 and Vortex installations.
/// </summary>
public interface ILootExternalPathsProvider
{
    string? GetLootLocalAppDataDirectory();
    string? GetVortexAppDataDirectory();
}

/// <summary>
/// Compiled regex plugin entry paired with its LOOT cleaning entries.
/// </summary>
internal sealed record CompiledLootRegexEntry(
    Regex Pattern,
    LootPluginMetadataEntry Entry);

/// <summary>
/// Immutable, indexed LOOT cleaning metadata snapshot for a Target Game combining the resolved
/// masterlist tier and optional single-source userlist overlay.
/// </summary>
public sealed class LootMetadataSnapshot
{
    private readonly Dictionary<string, List<LootPluginMetadataEntry>> _masterlistExact;
    private readonly IReadOnlyList<CompiledLootRegexEntry> _masterlistRegex;
    private readonly Dictionary<string, List<LootPluginMetadataEntry>> _userlistExact;
    private readonly IReadOnlyList<CompiledLootRegexEntry> _userlistRegex;

    internal LootMetadataSnapshot(
        TargetGame targetGame,
        LootMasterlistSourceInfo masterlistSource,
        LootUserlistSourceInfo userlistSource,
        IReadOnlyList<LootDiagnosticWarning> warnings,
        Dictionary<string, List<LootPluginMetadataEntry>> masterlistExact,
        IReadOnlyList<CompiledLootRegexEntry> masterlistRegex,
        Dictionary<string, List<LootPluginMetadataEntry>> userlistExact,
        IReadOnlyList<CompiledLootRegexEntry> userlistRegex)
    {
        TargetGame = targetGame;
        MasterlistSource = masterlistSource;
        UserlistSource = userlistSource;
        Warnings = warnings;
        _masterlistExact = masterlistExact;
        _masterlistRegex = masterlistRegex;
        _userlistExact = userlistExact;
        _userlistRegex = userlistRegex;
    }

    public TargetGame TargetGame { get; }
    public LootMasterlistSourceInfo MasterlistSource { get; }
    public LootUserlistSourceInfo UserlistSource { get; }
    public IReadOnlyList<LootDiagnosticWarning> Warnings { get; }

    public int IndexedPluginEntryCount
        => _masterlistExact.Count + _masterlistRegex.Count + _userlistExact.Count + _userlistRegex.Count;

    public bool HasAnyMetadata
        => MasterlistSource.Kind != LootMasterlistSourceKind.Unavailable
            || UserlistSource.Loaded
            || IndexedPluginEntryCount > 0;

    public bool MatchesAnyPlugin(PluginKey plugin)
        => !plugin.IsNull && MatchesAnyPlugin(plugin.FileName);

    public bool MatchesAnyPlugin(string pluginFileName)
    {
        if (string.IsNullOrWhiteSpace(pluginFileName))
        {
            return false;
        }

        var normalized = StripGhostSuffix(pluginFileName.Trim());
        if (_masterlistExact.ContainsKey(normalized) || _userlistExact.ContainsKey(normalized))
        {
            return true;
        }

        if (MatchesAnyRegex(_masterlistRegex, normalized) || MatchesAnyRegex(_userlistRegex, normalized))
        {
            return true;
        }

        return false;
    }

    internal void CollectMatchingEntries(
        string pluginFileName,
        List<LootPluginMetadataEntry> masterlistMatches,
        List<LootPluginMetadataEntry> userlistMatches)
    {
        var normalized = StripGhostSuffix(pluginFileName.Trim());

        if (_masterlistExact.TryGetValue(normalized, out var exactMaster))
        {
            masterlistMatches.AddRange(exactMaster);
        }

        foreach (var regexEntry in _masterlistRegex)
        {
            if (SafeIsMatch(regexEntry.Pattern, normalized))
            {
                masterlistMatches.Add(regexEntry.Entry);
            }
        }

        if (_userlistExact.TryGetValue(normalized, out var exactUser))
        {
            userlistMatches.AddRange(exactUser);
        }

        foreach (var regexEntry in _userlistRegex)
        {
            if (SafeIsMatch(regexEntry.Pattern, normalized))
            {
                userlistMatches.Add(regexEntry.Entry);
            }
        }
    }

    internal static string StripGhostSuffix(string fileName)
        => fileName.EndsWith(".ghost", StringComparison.OrdinalIgnoreCase)
            ? fileName[..^6]
            : fileName;

    private static bool MatchesAnyRegex(IReadOnlyList<CompiledLootRegexEntry> entries, string fileName)
    {
        foreach (var entry in entries)
        {
            if (SafeIsMatch(entry.Pattern, fileName))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SafeIsMatch(Regex regex, string input)
    {
        try
        {
            return regex.IsMatch(input);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}

/// <summary>
/// Advisory LOOT evaluation result for a single Plugin.
/// </summary>
public sealed record PluginLootEvaluation
{
    public required PluginKey Plugin { get; init; }
    public required LootCleaningStatus Status { get; init; }
    public LootUnknownReason? UnknownReason { get; init; }
    public uint? ComputedCrc32 { get; init; }
    public LootDirtyEntry? MatchedDirtyEntry { get; init; }
    public LootCleanEntry? MatchedCleanEntry { get; init; }
    public bool HasOtherVersionEntries { get; init; }
    public IReadOnlyList<LootDiagnosticWarning> EvaluationWarnings { get; init; } = Array.Empty<LootDiagnosticWarning>();

    public bool HasDeletedNavmeshes => MatchedDirtyEntry?.HasDeletedNavmeshes == true;
    public bool IsNavOnly => MatchedDirtyEntry?.IsNavOnly == true;
    public bool RequiresManualFix => MatchedDirtyEntry?.RequiresManualFix == true;

    public string StatusDisplayText => Status switch
    {
        LootCleaningStatus.KnownDirty => "Known Dirty",
        LootCleaningStatus.KnownClean => "Known Clean",
        LootCleaningStatus.Unknown => UnknownReason switch
        {
            LootUnknownReason.UnrecognizedCrc => "Unknown (unrecognized CRC — LOOT lists other versions)",
            LootUnknownReason.MetadataUnavailable => "Unknown (LOOT metadata unavailable)",
            _ => "Unknown (not in LOOT)"
        },
        _ => "Unknown"
    };
}

/// <summary>
/// Reason why a KnownDirty Plugin was automatically excluded by the "Select LOOT-Dirty Plugins" preset.
/// </summary>
public enum LootDirtySelectionExclusionReason
{
    HardBlockedMaster = 0,
    SkipListExcluded = 1,
    NavOnlyManualFixRequired = 2
}

/// <summary>
/// A KnownDirty Plugin excluded by the "Select LOOT-Dirty Plugins" preset with its explanatory reason.
/// </summary>
public sealed record LootDirtySelectionExclusion(
    PluginKey Plugin,
    LootDirtySelectionExclusionReason Reason,
    string Message,
    PluginLootEvaluation LootEvaluation,
    SkipListEvaluation? SkipListEvaluation = null);

/// <summary>
/// A KnownDirty Plugin selected by the "Select LOOT-Dirty Plugins" preset.
/// </summary>
public sealed record LootDirtySelectedPlugin(
    PluginKey Plugin,
    PluginLootEvaluation LootEvaluation,
    bool HasDeletedNavmeshWarning);

/// <summary>
/// Result of running the "Select LOOT-Dirty Plugins" queue preset filter.
/// </summary>
public sealed record SelectLootDirtyResult(
    IReadOnlyList<LootDirtySelectedPlugin> SelectedPlugins,
    IReadOnlyList<LootDirtySelectionExclusion> ExcludedPlugins)
{
    public const string NavOnlyExclusionMessage = "Manual navmesh fix required (0 ITMs / 0 UDRs)";

    public IReadOnlyList<LootDirtySelectedPlugin> NavWarningSelectedPlugins { get; } =
        SelectedPlugins.Where(static p => p.HasDeletedNavmeshWarning).ToArray();
}

/// <summary>
/// Pure-C# LOOT v0.29 4-tier discovery, ETag caching, single-source userlist overlay,
/// lazy CRC-32 classification, Select LOOT-Dirty helper, and Cleaning Report comparison service.
/// </summary>
public interface ILootMetadataService
{
    Task<LootMetadataSnapshot> LoadAsync(
        TargetGame game,
        LootLoadOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<LootRefreshResult> RefreshMasterlistAsync(
        TargetGame game,
        bool force = false,
        LootLoadOptions? loadOptions = null,
        CancellationToken cancellationToken = default);

    Task<uint> ComputePluginCrc32Async(
        string pluginFilePath,
        bool bypassCache = false,
        CancellationToken cancellationToken = default);

    PluginLootEvaluation Classify(
        LootMetadataSnapshot snapshot,
        PluginKey plugin,
        uint crc32);

    Task<PluginLootEvaluation> EvaluatePluginAsync(
        LootMetadataSnapshot snapshot,
        PluginKey plugin,
        string pluginFilePath,
        bool alwaysComputeCrc = false,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PluginLootEvaluation>> EvaluatePluginsAsync(
        LootMetadataSnapshot snapshot,
        IReadOnlyList<(PluginKey Plugin, string FilePath)> plugins,
        bool alwaysComputeCrc = false,
        CancellationToken cancellationToken = default);

    SelectLootDirtyResult SelectLootDirtyPlugins(
        TargetGame game,
        IReadOnlyList<PluginLootEvaluation> evaluations);

    LootCleaningComparison BuildCleaningComparison(
        LootMetadataSnapshot snapshot,
        PluginKey plugin,
        uint? preCleanCrc32,
        uint? postCleanCrc32,
        int actualItmCount,
        int actualUdrCount,
        int actualDeletedNavmeshCount);
}
