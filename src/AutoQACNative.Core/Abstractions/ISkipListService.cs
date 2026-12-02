using System.Collections.ObjectModel;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Scope of a user-defined Skip List rule.
/// </summary>
public enum SkipRuleScope
{
    Global = 0,
    Game = 1
}

/// <summary>
/// Filename matching strategy for a user-defined Skip List skip rule.
/// </summary>
public enum SkipRuleMatchKind
{
    Exact = 0,
    Glob = 1
}

/// <summary>
/// Outcome of evaluating a Plugin against AutoQACNative's 4-level protection precedence:
/// Hard-Blocked Master > user allow > user skip > bundled skip.
/// </summary>
public enum SkipListDecision
{
    Cleanable = 0,
    HardBlockedMaster = 1,
    AllowedByUserOverride = 2,
    SkippedByUserRule = 3,
    SkippedByBundledRule = 4
}

/// <summary>
/// Read-only bundled game-specific Skip List rule shipped with AutoQACNative.
/// </summary>
public sealed record BundledSkipRule(
    string RuleId,
    TargetGame TargetGame,
    PluginKey Plugin,
    string Reason);

/// <summary>
/// User-defined skip entry persisted in skiplist.json (exact Plugin filename or filename-only */? glob).
/// </summary>
public sealed record UserSkipRule(
    string Pattern,
    SkipRuleMatchKind Match,
    string? Reason = null);

/// <summary>
/// User-defined per-Target Game exact allow override persisted in skiplist.json.
/// </summary>
public sealed record UserAllowOverride(
    PluginKey Plugin,
    string? Reason = null);

/// <summary>
/// Global user Skip List section applying across all Target Games.
/// </summary>
public sealed record GlobalSkipListSection(IReadOnlyList<UserSkipRule> Skip)
{
    public static GlobalSkipListSection Empty { get; } = new(Array.Empty<UserSkipRule>());
}

/// <summary>
/// Per-Target Game user Skip List section containing skip rules and exact allow overrides.
/// </summary>
public sealed record GameSkipListSection(
    IReadOnlyList<UserSkipRule> Skip,
    IReadOnlyList<UserAllowOverride> Allow)
{
    public static GameSkipListSection Empty { get; } = new(
        Array.Empty<UserSkipRule>(),
        Array.Empty<UserAllowOverride>());
}

/// <summary>
/// Canonical schemaVersion 1 user delta document persisted at &lt;AppConfigRoot&gt;\skiplist.json.
/// </summary>
public sealed record UserSkipListDocument
{
    public const int CurrentSchemaVersion = 1;

    private static readonly IReadOnlyDictionary<TargetGame, GameSkipListSection> EmptyGames =
        new ReadOnlyDictionary<TargetGame, GameSkipListSection>(new Dictionary<TargetGame, GameSkipListSection>());

    public static UserSkipListDocument Empty { get; } = new();

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public GlobalSkipListSection Global { get; init; } = GlobalSkipListSection.Empty;
    public IReadOnlyDictionary<TargetGame, GameSkipListSection> Games { get; init; } = EmptyGames;

    public GameSkipListSection GetGameSection(TargetGame game)
        => Games.TryGetValue(game, out var section) ? section : GameSkipListSection.Empty;
}

/// <summary>
/// Fail-closed configuration error surfaced when skiplist.json is corrupt or fails schema validation.
/// The corrupt file is left untouched on disk until repaired or explicitly reset by the user.
/// </summary>
public sealed record SkipListLoadError(
    string FilePath,
    string Reason);

/// <summary>
/// Result of loading skiplist.json from disk.
/// </summary>
public sealed record SkipListLoadResult(
    bool IsValid,
    UserSkipListDocument? Document,
    SkipListLoadError? Error = null);

/// <summary>
/// Fail-closed exception thrown when cleaning or Skip List evaluation is attempted while skiplist.json
/// is corrupt or schema-invalid.
/// </summary>
public sealed class SkipListCorruptException : InvalidOperationException
{
    public SkipListLoadError LoadError { get; }

    public SkipListCorruptException(SkipListLoadError loadError, Exception? innerException = null)
        : base(
            $"Skip List configuration '{loadError.FilePath}' is corrupt or invalid ({loadError.Reason}). "
            + "Repair or reset skiplist.json before running Dry Run or Live Clean.",
            innerException)
    {
        LoadError = loadError ?? throw new ArgumentNullException(nameof(loadError));
    }
}

/// <summary>
/// Structured evaluation result for a Plugin against Hard-Blocked Masters and Skip List rules.
/// </summary>
public sealed record SkipListEvaluation
{
    public const string HardBlockedMasterReason = "Hard-Blocked Master";

    public required TargetGame TargetGame { get; init; }
    public required PluginKey Plugin { get; init; }
    public required SkipListDecision Decision { get; init; }
    public string? Reason { get; init; }
    public SkipRuleScope? MatchedUserRuleScope { get; init; }
    public UserSkipRule? MatchedUserSkipRule { get; init; }
    public BundledSkipRule? MatchedBundledRule { get; init; }
    public UserAllowOverride? MatchedAllowOverride { get; init; }

    public bool IsSkipped => Decision is SkipListDecision.HardBlockedMaster
        or SkipListDecision.SkippedByUserRule
        or SkipListDecision.SkippedByBundledRule;

    public bool IsHardBlocked => Decision == SkipListDecision.HardBlockedMaster;
    public bool IsOverrideActive => Decision == SkipListDecision.AllowedByUserOverride;

    public bool CanOverride => Decision is SkipListDecision.SkippedByUserRule
        or SkipListDecision.SkippedByBundledRule;

    public bool OverridesBundledRule => IsOverrideActive && MatchedBundledRule is not null;
    public bool OverridesUserSkipRule => IsOverrideActive && MatchedUserSkipRule is not null;
}

/// <summary>
/// Two-tier Plugin protection and fail-closed Skip List service enforcing strict 4-level precedence:
/// Hard-Blocked Master &gt; user allow &gt; user skip (exact / * and ? filename glob) &gt; bundled skip.
/// </summary>
public interface ISkipListService
{
    bool IsCorrupt { get; }
    SkipListLoadError? LoadError { get; }
    UserSkipListDocument CurrentDocument { get; }

    event EventHandler? SkipListChanged;

    Task<SkipListLoadResult> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Explicitly resets skiplist.json to an empty schemaVersion 1 document after a corrupt-file error.
    /// When <paramref name="quarantineCorruptCopy"/> is true and a file exists on disk, preserves it as
    /// skiplist.json.corrupt.&lt;timestamp&gt; before writing the clean file.
    /// </summary>
    Task<string?> ResetCorruptFileAsync(
        bool quarantineCorruptCopy = true,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Ensures skiplist.json has been loaded cleanly and throws <see cref="SkipListCorruptException"/>
    /// if the file is corrupt or schema-invalid (blocking both Live Clean and Dry Run).
    /// </summary>
    void EnsureReadyForExecution();

    bool IsHardBlocked(TargetGame game, PluginKey plugin);
    IReadOnlyList<PluginKey> GetHardBlockedMasters(TargetGame game);
    IReadOnlyList<BundledSkipRule> GetBundledRules(TargetGame game);

    SkipListEvaluation Evaluate(
        TargetGame game,
        PluginKey plugin);

    Task<UserSkipRule> AddUserSkipRuleAsync(
        SkipRuleScope scope,
        TargetGame? game,
        string pattern,
        SkipRuleMatchKind matchKind,
        string? reason = null,
        CancellationToken cancellationToken = default);

    Task<bool> RemoveUserSkipRuleAsync(
        SkipRuleScope scope,
        TargetGame? game,
        string pattern,
        SkipRuleMatchKind matchKind,
        CancellationToken cancellationToken = default);

    Task<UserAllowOverride> AddAllowOverrideAsync(
        TargetGame game,
        PluginKey plugin,
        string? reason = null,
        CancellationToken cancellationToken = default);

    Task<bool> RemoveAllowOverrideAsync(
        TargetGame game,
        PluginKey plugin,
        CancellationToken cancellationToken = default);

    Task SaveDocumentAsync(
        UserSkipListDocument document,
        CancellationToken cancellationToken = default);
}
