using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AutoQACNative.Core.SkipList;

/// <summary>
/// Two-tier Plugin protection and fail-closed Skip List service persisting user deltas at
/// &lt;AppConfigRoot&gt;\skiplist.json (schemaVersion: 1).
/// </summary>
public sealed class SkipListService : ISkipListService, IDisposable
{
    private const string DefaultBundledRationale =
        "Excluded by AutoQACNative's bundled safety Skip List defaults. You can explicitly allow this Plugin if you intend to clean it.";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly string[] RootAllowedProperties = ["schemaVersion", "global", "games"];
    private static readonly string[] GlobalAllowedProperties = ["skip"];
    private static readonly string[] GameSectionAllowedProperties = ["skip", "allow"];
    private static readonly string[] SkipRuleAllowedProperties = ["pattern", "match", "reason"];
    private static readonly string[] AllowOverrideAllowedProperties = ["plugin", "reason"];

    private readonly IAppPaths _paths;
    private readonly IGameRegistry _gameRegistry;
    private readonly ILogger<SkipListService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private UserSkipListDocument _currentDocument = UserSkipListDocument.Empty;
    private SkipListLoadError? _loadError;
    private int _hasLoaded;

    public SkipListService(
        IAppPaths paths,
        IGameRegistry gameRegistry,
        ILogger<SkipListService>? logger = null,
        TimeProvider? timeProvider = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _gameRegistry = gameRegistry ?? throw new ArgumentNullException(nameof(gameRegistry));
        _logger = logger ?? NullLogger<SkipListService>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool IsCorrupt => Volatile.Read(ref _loadError) is not null;
    public SkipListLoadError? LoadError => Volatile.Read(ref _loadError);
    public UserSkipListDocument CurrentDocument => Volatile.Read(ref _currentDocument);

    public event EventHandler? SkipListChanged;

    public async Task<SkipListLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        SkipListLoadResult result;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            result = await LoadCoreUnderLockAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        SkipListChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public async Task<string?> ResetCorruptFileAsync(
        bool quarantineCorruptCopy = true,
        CancellationToken cancellationToken = default)
    {
        string? quarantinePath = null;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var skipListPath = _paths.SkipListFilePath;
            if (quarantineCorruptCopy && File.Exists(skipListPath))
            {
                quarantinePath = QuarantineCorruptSkipListFile(skipListPath);
                _logger.LogWarning(
                    "Quarantined corrupt skiplist.json from '{OriginalPath}' to '{QuarantinedPath}' at user request.",
                    skipListPath,
                    quarantinePath);
            }

            var freshDocument = CreateDefaultPersistedDocument();
            await WriteAtomicAsync(freshDocument, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _currentDocument, freshDocument);
            Volatile.Write(ref _loadError, null);
            Volatile.Write(ref _hasLoaded, 1);
        }
        finally
        {
            _gate.Release();
        }

        SkipListChanged?.Invoke(this, EventArgs.Empty);
        return quarantinePath;
    }

    public void EnsureReadyForExecution()
    {
        EnsureLoadedSynchronouslyIfNeeded();

        var error = Volatile.Read(ref _loadError);
        if (error is not null)
        {
            throw new SkipListCorruptException(error);
        }
    }

    public bool IsHardBlocked(TargetGame game, PluginKey plugin)
    {
        if (plugin.IsNull)
        {
            return false;
        }

        var descriptor = _gameRegistry.GetDescriptor(game);
        foreach (var master in descriptor.HardBlockedMasters)
        {
            if (master.Equals(plugin))
            {
                return true;
            }
        }

        return false;
    }

    public IReadOnlyList<PluginKey> GetHardBlockedMasters(TargetGame game)
        => _gameRegistry.GetDescriptor(game).HardBlockedMasters;

    public IReadOnlyList<BundledSkipRule> GetBundledRules(TargetGame game)
    {
        var descriptor = _gameRegistry.GetDescriptor(game);
        if (descriptor.BundledSkipListPlugins.Count == 0)
        {
            return Array.Empty<BundledSkipRule>();
        }

        var rules = new BundledSkipRule[descriptor.BundledSkipListPlugins.Count];
        var rationale = string.IsNullOrWhiteSpace(descriptor.BundledSkipListRationale)
            ? DefaultBundledRationale
            : descriptor.BundledSkipListRationale;

        for (var i = 0; i < descriptor.BundledSkipListPlugins.Count; i++)
        {
            var plugin = descriptor.BundledSkipListPlugins[i];
            rules[i] = new BundledSkipRule(
                RuleId: $"bundled:{game}:{plugin.FileName}",
                TargetGame: game,
                Plugin: plugin,
                Reason: rationale);
        }

        return rules;
    }

    public SkipListEvaluation Evaluate(TargetGame game, PluginKey plugin)
    {
        if (plugin.IsNull)
        {
            throw new ArgumentException("PluginKey must not be null.", nameof(plugin));
        }

        EnsureReadyForExecution();

        // Level 1: Hard-Blocked Masters (permanently non-overridable in Live Clean and Dry Run).
        if (IsHardBlocked(game, plugin))
        {
            return new SkipListEvaluation
            {
                TargetGame = game,
                Plugin = plugin,
                Decision = SkipListDecision.HardBlockedMaster,
                Reason = SkipListEvaluation.HardBlockedMasterReason
            };
        }

        var document = Volatile.Read(ref _currentDocument);
        var gameSection = document.GetGameSection(game);
        var (matchedScope, matchedUserSkip) = FindMatchingUserSkipRule(document, gameSection, plugin);
        var matchedBundled = FindBundledRule(game, plugin);

        // Level 2: Per-Target Game exact user allow override.
        var matchedAllow = FindMatchingAllowOverride(gameSection, plugin);
        if (matchedAllow is not null)
        {
            return new SkipListEvaluation
            {
                TargetGame = game,
                Plugin = plugin,
                Decision = SkipListDecision.AllowedByUserOverride,
                Reason = matchedAllow.Reason,
                MatchedAllowOverride = matchedAllow,
                MatchedUserRuleScope = matchedScope,
                MatchedUserSkipRule = matchedUserSkip,
                MatchedBundledRule = matchedBundled
            };
        }

        // Level 3: User skip rules (game-scoped or global, exact or */? filename glob).
        if (matchedUserSkip is not null)
        {
            return new SkipListEvaluation
            {
                TargetGame = game,
                Plugin = plugin,
                Decision = SkipListDecision.SkippedByUserRule,
                Reason = string.IsNullOrWhiteSpace(matchedUserSkip.Reason)
                    ? $"Matched user Skip List rule '{matchedUserSkip.Pattern}'."
                    : matchedUserSkip.Reason,
                MatchedUserRuleScope = matchedScope,
                MatchedUserSkipRule = matchedUserSkip,
                MatchedBundledRule = matchedBundled
            };
        }

        // Level 4: Read-only bundled game-specific defaults.
        if (matchedBundled is not null)
        {
            return new SkipListEvaluation
            {
                TargetGame = game,
                Plugin = plugin,
                Decision = SkipListDecision.SkippedByBundledRule,
                Reason = matchedBundled.Reason,
                MatchedBundledRule = matchedBundled
            };
        }

        return new SkipListEvaluation
        {
            TargetGame = game,
            Plugin = plugin,
            Decision = SkipListDecision.Cleanable
        };
    }

    public async Task<UserSkipRule> AddUserSkipRuleAsync(
        SkipRuleScope scope,
        TargetGame? game,
        string pattern,
        SkipRuleMatchKind matchKind,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        ValidateScopeAndGame(scope, game);
        if (!Enum.IsDefined(matchKind))
        {
            throw new ArgumentOutOfRangeException(nameof(matchKind), matchKind, "Unsupported Skip List match kind.");
        }

        UserSkipRule normalizedRule;
        try
        {
            normalizedRule = NormalizeAndValidateSkipRule(pattern, matchKind, reason);
        }
        catch (InvalidDataException ex)
        {
            throw new ArgumentException(ex.Message, nameof(pattern), ex);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAndValidUnderLockAsync(cancellationToken).ConfigureAwait(false);

            var current = _currentDocument;
            UserSkipListDocument updated;

            if (scope == SkipRuleScope.Global)
            {
                var updatedGlobalSkip = UpsertSkipRule(current.Global.Skip, normalizedRule);
                updated = current with
                {
                    Global = new GlobalSkipListSection(updatedGlobalSkip)
                };
            }
            else
            {
                var targetGame = game!.Value;
                var gameSection = current.GetGameSection(targetGame);
                var updatedGameSkip = UpsertSkipRule(gameSection.Skip, normalizedRule);
                updated = WithGameSection(current, targetGame, gameSection with { Skip = updatedGameSkip });
            }

            await WriteAtomicAsync(updated, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _currentDocument, updated);
        }
        finally
        {
            _gate.Release();
        }

        SkipListChanged?.Invoke(this, EventArgs.Empty);
        return normalizedRule;
    }

    public async Task<bool> RemoveUserSkipRuleAsync(
        SkipRuleScope scope,
        TargetGame? game,
        string pattern,
        SkipRuleMatchKind matchKind,
        CancellationToken cancellationToken = default)
    {
        ValidateScopeAndGame(scope, game);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        var trimmedPattern = pattern.Trim();

        var removed = false;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAndValidUnderLockAsync(cancellationToken).ConfigureAwait(false);

            var current = _currentDocument;
            UserSkipListDocument updated = current;

            if (scope == SkipRuleScope.Global)
            {
                var remaining = RemoveMatchingSkipRules(current.Global.Skip, trimmedPattern, matchKind, out removed);
                if (removed)
                {
                    updated = current with { Global = new GlobalSkipListSection(remaining) };
                }
            }
            else
            {
                var targetGame = game!.Value;
                var gameSection = current.GetGameSection(targetGame);
                var remaining = RemoveMatchingSkipRules(gameSection.Skip, trimmedPattern, matchKind, out removed);
                if (removed)
                {
                    updated = WithGameSection(current, targetGame, gameSection with { Skip = remaining });
                }
            }

            if (removed)
            {
                await WriteAtomicAsync(updated, cancellationToken).ConfigureAwait(false);
                Volatile.Write(ref _currentDocument, updated);
            }
        }
        finally
        {
            _gate.Release();
        }

        if (removed)
        {
            SkipListChanged?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    public async Task<UserAllowOverride> AddAllowOverrideAsync(
        TargetGame game,
        PluginKey plugin,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        if (plugin.IsNull)
        {
            throw new ArgumentException("PluginKey must not be null.", nameof(plugin));
        }

        if (IsHardBlocked(game, plugin))
        {
            throw new InvalidOperationException(
                $"'{plugin.FileName}' is a Hard-Blocked Master for {game} and cannot be overridden via the Skip List.");
        }

        var normalizedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        var allowOverride = new UserAllowOverride(plugin, normalizedReason);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAndValidUnderLockAsync(cancellationToken).ConfigureAwait(false);

            var current = _currentDocument;
            var gameSection = current.GetGameSection(game);
            var updatedAllow = UpsertAllowOverride(gameSection.Allow, allowOverride);
            var updated = WithGameSection(current, game, gameSection with { Allow = updatedAllow });

            await WriteAtomicAsync(updated, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _currentDocument, updated);
        }
        finally
        {
            _gate.Release();
        }

        SkipListChanged?.Invoke(this, EventArgs.Empty);
        return allowOverride;
    }

    public async Task<bool> RemoveAllowOverrideAsync(
        TargetGame game,
        PluginKey plugin,
        CancellationToken cancellationToken = default)
    {
        if (plugin.IsNull)
        {
            return false;
        }

        var removed = false;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAndValidUnderLockAsync(cancellationToken).ConfigureAwait(false);

            var current = _currentDocument;
            var gameSection = current.GetGameSection(game);
            var remaining = new List<UserAllowOverride>(gameSection.Allow.Count);
            foreach (var existing in gameSection.Allow)
            {
                if (existing.Plugin.Equals(plugin))
                {
                    removed = true;
                }
                else
                {
                    remaining.Add(existing);
                }
            }

            if (removed)
            {
                var updated = WithGameSection(current, game, gameSection with { Allow = remaining });
                await WriteAtomicAsync(updated, cancellationToken).ConfigureAwait(false);
                Volatile.Write(ref _currentDocument, updated);
            }
        }
        finally
        {
            _gate.Release();
        }

        if (removed)
        {
            SkipListChanged?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    public async Task SaveDocumentAsync(
        UserSkipListDocument document,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        var normalized = NormalizeAndValidateDocument(document);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAndValidUnderLockAsync(cancellationToken).ConfigureAwait(false);

            await WriteAtomicAsync(normalized, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _currentDocument, normalized);
        }
        finally
        {
            _gate.Release();
        }

        SkipListChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _gate.Dispose();
    }

    private async Task<SkipListLoadResult> LoadCoreUnderLockAsync(CancellationToken cancellationToken)
    {
        var skipListPath = _paths.SkipListFilePath;
        if (!File.Exists(skipListPath))
        {
            return ApplyMissingFileState();
        }

        try
        {
            var json = await File.ReadAllTextAsync(skipListPath, Utf8NoBom, cancellationToken)
                .ConfigureAwait(false);
            return ApplyLoadedJsonState(json);
        }
        catch (Exception ex) when (IsRecoverableLoadException(ex))
        {
            return ApplyCorruptFileState(skipListPath, ex);
        }
    }

    private async Task EnsureLoadedAndValidUnderLockAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _hasLoaded) == 0)
        {
            _ = await LoadCoreUnderLockAsync(cancellationToken).ConfigureAwait(false);
        }

        var error = Volatile.Read(ref _loadError);
        if (error is not null)
        {
            throw new SkipListCorruptException(error);
        }
    }

    private void EnsureLoadedSynchronouslyIfNeeded()
    {
        if (Volatile.Read(ref _hasLoaded) != 0)
        {
            return;
        }

        _gate.Wait();
        try
        {
            if (Volatile.Read(ref _hasLoaded) != 0)
            {
                return;
            }

            var skipListPath = _paths.SkipListFilePath;
            if (!File.Exists(skipListPath))
            {
                _ = ApplyMissingFileState();
                return;
            }

            try
            {
                var json = File.ReadAllText(skipListPath, Utf8NoBom);
                _ = ApplyLoadedJsonState(json);
            }
            catch (Exception ex) when (IsRecoverableLoadException(ex))
            {
                _ = ApplyCorruptFileState(skipListPath, ex);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private SkipListLoadResult ApplyMissingFileState()
    {
        Volatile.Write(ref _currentDocument, UserSkipListDocument.Empty);
        Volatile.Write(ref _loadError, null);
        Volatile.Write(ref _hasLoaded, 1);
        return new SkipListLoadResult(IsValid: true, Document: UserSkipListDocument.Empty, Error: null);
    }

    private SkipListLoadResult ApplyLoadedJsonState(string json)
    {
        var parsed = ParseAndValidate(json);
        Volatile.Write(ref _currentDocument, parsed);
        Volatile.Write(ref _loadError, null);
        Volatile.Write(ref _hasLoaded, 1);
        return new SkipListLoadResult(IsValid: true, Document: parsed, Error: null);
    }

    private SkipListLoadResult ApplyCorruptFileState(string skipListPath, Exception ex)
    {
        var error = new SkipListLoadError(skipListPath, ex.Message);
        Volatile.Write(ref _currentDocument, UserSkipListDocument.Empty);
        Volatile.Write(ref _loadError, error);
        Volatile.Write(ref _hasLoaded, 1);
        _logger.LogError(
            ex,
            "Fail-closed: skiplist.json at '{SkipListPath}' is corrupt or invalid and was left untouched on disk: {Reason}",
            skipListPath,
            ex.Message);
        return new SkipListLoadResult(IsValid: false, Document: null, Error: error);
    }

    private static bool IsRecoverableLoadException(Exception ex)
        => ex is JsonException or InvalidDataException or FormatException or NotSupportedException or IOException or UnauthorizedAccessException;

    private UserSkipListDocument CreateDefaultPersistedDocument()
    {
        var games = new Dictionary<TargetGame, GameSkipListSection>();
        foreach (var game in _gameRegistry.SupportedGames)
        {
            games[game] = GameSkipListSection.Empty;
        }

        return new UserSkipListDocument
        {
            SchemaVersion = UserSkipListDocument.CurrentSchemaVersion,
            Global = GlobalSkipListSection.Empty,
            Games = new ReadOnlyDictionary<TargetGame, GameSkipListSection>(games)
        };
    }

    private UserSkipListDocument NormalizeAndValidateDocument(UserSkipListDocument document)
    {
        if (document.SchemaVersion != UserSkipListDocument.CurrentSchemaVersion)
        {
            throw new ArgumentException(
                $"Unsupported Skip List schemaVersion '{document.SchemaVersion}' (expected {UserSkipListDocument.CurrentSchemaVersion}).",
                nameof(document));
        }

        var globalRules = new List<UserSkipRule>();
        if (document.Global?.Skip is not null)
        {
            foreach (var rule in document.Global.Skip)
            {
                globalRules.Add(NormalizeRuleForCaller(rule));
            }
        }

        var normalizedGames = new Dictionary<TargetGame, GameSkipListSection>();
        if (document.Games is not null)
        {
            foreach (var (game, section) in document.Games)
            {
                if (!Enum.IsDefined(game))
                {
                    throw new ArgumentException($"Unsupported TargetGame '{game}' in Skip List document.", nameof(document));
                }

                var skips = new List<UserSkipRule>();
                if (section?.Skip is not null)
                {
                    foreach (var rule in section.Skip)
                    {
                        skips.Add(NormalizeRuleForCaller(rule));
                    }
                }

                var allows = new List<UserAllowOverride>();
                if (section?.Allow is not null)
                {
                    foreach (var allow in section.Allow)
                    {
                        if (allow.Plugin.IsNull)
                        {
                            throw new ArgumentException("Allow override PluginKey must not be null.", nameof(document));
                        }

                        if (_gameRegistry.IsSupported(game) && IsHardBlocked(game, allow.Plugin))
                        {
                            throw new InvalidOperationException(
                                $"'{allow.Plugin.FileName}' is a Hard-Blocked Master for {game} and cannot be overridden via the Skip List.");
                        }

                        var reason = string.IsNullOrWhiteSpace(allow.Reason) ? null : allow.Reason.Trim();
                        allows.Add(new UserAllowOverride(allow.Plugin, reason));
                    }
                }

                normalizedGames[game] = new GameSkipListSection(skips, allows);
            }
        }

        return new UserSkipListDocument
        {
            SchemaVersion = UserSkipListDocument.CurrentSchemaVersion,
            Global = new GlobalSkipListSection(globalRules),
            Games = new ReadOnlyDictionary<TargetGame, GameSkipListSection>(normalizedGames)
        };
    }

    private static UserSkipRule NormalizeRuleForCaller(UserSkipRule rule)
    {
        try
        {
            return NormalizeAndValidateSkipRule(rule.Pattern, rule.Match, rule.Reason);
        }
        catch (InvalidDataException ex)
        {
            throw new ArgumentException(ex.Message, nameof(rule), ex);
        }
    }

    private static void ValidateScopeAndGame(SkipRuleScope scope, TargetGame? game)
    {
        if (!Enum.IsDefined(scope))
        {
            throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unsupported Skip List rule scope.");
        }

        if (scope == SkipRuleScope.Game && (game is null || !Enum.IsDefined(game.Value)))
        {
            throw new ArgumentException("A valid TargetGame must be provided for game-scoped Skip List rules.", nameof(game));
        }

        if (scope == SkipRuleScope.Global && game is not null)
        {
            throw new ArgumentException("Global Skip List rules must not specify a TargetGame.", nameof(game));
        }
    }

    private static IReadOnlyList<UserSkipRule> UpsertSkipRule(
        IReadOnlyList<UserSkipRule> existing,
        UserSkipRule rule)
    {
        var updated = new List<UserSkipRule>(existing.Count + 1);
        var replaced = false;

        foreach (var item in existing)
        {
            if (item.Match == rule.Match
                && string.Equals(item.Pattern, rule.Pattern, StringComparison.OrdinalIgnoreCase))
            {
                updated.Add(rule);
                replaced = true;
            }
            else
            {
                updated.Add(item);
            }
        }

        if (!replaced)
        {
            updated.Add(rule);
        }

        return updated;
    }

    private static IReadOnlyList<UserSkipRule> RemoveMatchingSkipRules(
        IReadOnlyList<UserSkipRule> existing,
        string pattern,
        SkipRuleMatchKind matchKind,
        out bool removed)
    {
        removed = false;
        var remaining = new List<UserSkipRule>(existing.Count);
        foreach (var item in existing)
        {
            if (item.Match == matchKind
                && string.Equals(item.Pattern, pattern, StringComparison.OrdinalIgnoreCase))
            {
                removed = true;
            }
            else
            {
                remaining.Add(item);
            }
        }

        return remaining;
    }

    private static IReadOnlyList<UserAllowOverride> UpsertAllowOverride(
        IReadOnlyList<UserAllowOverride> existing,
        UserAllowOverride allowOverride)
    {
        var updated = new List<UserAllowOverride>(existing.Count + 1);
        var replaced = false;

        foreach (var item in existing)
        {
            if (item.Plugin.Equals(allowOverride.Plugin))
            {
                updated.Add(allowOverride);
                replaced = true;
            }
            else
            {
                updated.Add(item);
            }
        }

        if (!replaced)
        {
            updated.Add(allowOverride);
        }

        return updated;
    }

    private static UserSkipListDocument WithGameSection(
        UserSkipListDocument document,
        TargetGame game,
        GameSkipListSection section)
    {
        var games = new Dictionary<TargetGame, GameSkipListSection>(document.Games)
        {
            [game] = section
        };

        return document with
        {
            Games = new ReadOnlyDictionary<TargetGame, GameSkipListSection>(games)
        };
    }

    private static (SkipRuleScope? Scope, UserSkipRule? Rule) FindMatchingUserSkipRule(
        UserSkipListDocument document,
        GameSkipListSection gameSection,
        PluginKey plugin)
    {
        var fileName = plugin.FileName;

        // Prefer most specific rule: Game exact -> Game glob -> Global exact -> Global glob.
        var match = FindExactSkipMatch(gameSection.Skip, fileName);
        if (match is not null)
        {
            return (SkipRuleScope.Game, match);
        }

        match = FindGlobSkipMatch(gameSection.Skip, fileName);
        if (match is not null)
        {
            return (SkipRuleScope.Game, match);
        }

        match = FindExactSkipMatch(document.Global.Skip, fileName);
        if (match is not null)
        {
            return (SkipRuleScope.Global, match);
        }

        match = FindGlobSkipMatch(document.Global.Skip, fileName);
        if (match is not null)
        {
            return (SkipRuleScope.Global, match);
        }

        return (null, null);
    }

    private static UserSkipRule? FindExactSkipMatch(IReadOnlyList<UserSkipRule> rules, string fileName)
    {
        foreach (var rule in rules)
        {
            if (rule.Match == SkipRuleMatchKind.Exact
                && string.Equals(rule.Pattern, fileName, StringComparison.OrdinalIgnoreCase))
            {
                return rule;
            }
        }

        return null;
    }

    private static UserSkipRule? FindGlobSkipMatch(IReadOnlyList<UserSkipRule> rules, string fileName)
    {
        foreach (var rule in rules)
        {
            if (rule.Match == SkipRuleMatchKind.Glob
                && SkipListGlobMatcher.IsMatch(fileName, rule.Pattern))
            {
                return rule;
            }
        }

        return null;
    }

    private static UserAllowOverride? FindMatchingAllowOverride(GameSkipListSection gameSection, PluginKey plugin)
    {
        foreach (var allow in gameSection.Allow)
        {
            if (allow.Plugin.Equals(plugin))
            {
                return allow;
            }
        }

        return null;
    }

    private BundledSkipRule? FindBundledRule(TargetGame game, PluginKey plugin)
    {
        foreach (var rule in GetBundledRules(game))
        {
            if (rule.Plugin.Equals(plugin))
            {
                return rule;
            }
        }

        return null;
    }

    private UserSkipListDocument ParseAndValidate(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("skiplist.json root must be a JSON object.");
        }

        ValidateAllowedProperties(root, RootAllowedProperties, "root");

        if (!TryGetPropertyIgnoreCase(root, "schemaVersion", out var versionProp)
            || versionProp.ValueKind != JsonValueKind.Number
            || !versionProp.TryGetInt32(out var schemaVersion))
        {
            throw new InvalidDataException("skiplist.json is missing a valid integer 'schemaVersion'.");
        }

        if (schemaVersion != UserSkipListDocument.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported skiplist.json schemaVersion '{schemaVersion}' (expected {UserSkipListDocument.CurrentSchemaVersion}).");
        }

        var globalSection = GlobalSkipListSection.Empty;
        if (TryGetPropertyIgnoreCase(root, "global", out var globalProp))
        {
            if (globalProp.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("skiplist.json 'global' must be a JSON object.");
            }

            ValidateAllowedProperties(globalProp, GlobalAllowedProperties, "global");
            var globalSkipRules = ParseSkipRulesArray(globalProp, "global");
            globalSection = new GlobalSkipListSection(globalSkipRules);
        }

        var gamesMap = new Dictionary<TargetGame, GameSkipListSection>();
        if (TryGetPropertyIgnoreCase(root, "games", out var gamesProp))
        {
            if (gamesProp.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("skiplist.json 'games' must be a JSON object.");
            }

            foreach (var gameProp in gamesProp.EnumerateObject())
            {
                if (!Enum.TryParse<TargetGame>(gameProp.Name, ignoreCase: true, out var targetGame)
                    || !Enum.IsDefined(targetGame))
                {
                    throw new InvalidDataException($"Unknown TargetGame '{gameProp.Name}' in skiplist.json 'games'.");
                }

                if (gamesMap.ContainsKey(targetGame))
                {
                    throw new InvalidDataException($"Duplicate TargetGame entry '{targetGame}' in skiplist.json 'games'.");
                }

                if (gameProp.Value.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException($"skiplist.json 'games.{gameProp.Name}' must be a JSON object.");
                }

                ValidateAllowedProperties(gameProp.Value, GameSectionAllowedProperties, $"games.{gameProp.Name}");
                var skipRules = ParseSkipRulesArray(gameProp.Value, $"games.{gameProp.Name}");
                var allowOverrides = ParseAllowOverridesArray(gameProp.Value, targetGame, $"games.{gameProp.Name}");
                gamesMap[targetGame] = new GameSkipListSection(skipRules, allowOverrides);
            }
        }

        return new UserSkipListDocument
        {
            SchemaVersion = UserSkipListDocument.CurrentSchemaVersion,
            Global = globalSection,
            Games = new ReadOnlyDictionary<TargetGame, GameSkipListSection>(gamesMap)
        };
    }

    private static IReadOnlyList<UserSkipRule> ParseSkipRulesArray(JsonElement container, string sectionName)
    {
        if (!TryGetPropertyIgnoreCase(container, "skip", out var skipProp))
        {
            return Array.Empty<UserSkipRule>();
        }

        if (skipProp.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"skiplist.json '{sectionName}.skip' must be a JSON array.");
        }

        var rules = new List<UserSkipRule>();
        var index = 0;
        foreach (var item in skipProp.EnumerateArray())
        {
            var itemPath = $"{sectionName}.skip[{index}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"skiplist.json '{itemPath}' must be a JSON object.");
            }

            ValidateAllowedProperties(item, SkipRuleAllowedProperties, itemPath);

            if (!TryGetPropertyIgnoreCase(item, "pattern", out var patternProp)
                || patternProp.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException($"skiplist.json '{itemPath}' is missing string 'pattern'.");
            }

            if (!TryGetPropertyIgnoreCase(item, "match", out var matchProp)
                || matchProp.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException($"skiplist.json '{itemPath}' is missing string 'match'.");
            }

            var matchString = matchProp.GetString()!;
            SkipRuleMatchKind matchKind;
            if (matchString.Equals("exact", StringComparison.OrdinalIgnoreCase))
            {
                matchKind = SkipRuleMatchKind.Exact;
            }
            else if (matchString.Equals("glob", StringComparison.OrdinalIgnoreCase))
            {
                matchKind = SkipRuleMatchKind.Glob;
            }
            else
            {
                throw new InvalidDataException(
                    $"skiplist.json '{itemPath}' has invalid match kind '{matchString}' (expected 'exact' or 'glob').");
            }

            var reason = ParseOptionalReason(item, itemPath);
            var normalized = NormalizeAndValidateSkipRule(patternProp.GetString()!, matchKind, reason);
            rules.Add(normalized);
            index++;
        }

        return rules;
    }

    private IReadOnlyList<UserAllowOverride> ParseAllowOverridesArray(
        JsonElement container,
        TargetGame targetGame,
        string sectionName)
    {
        if (!TryGetPropertyIgnoreCase(container, "allow", out var allowProp))
        {
            return Array.Empty<UserAllowOverride>();
        }

        if (allowProp.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"skiplist.json '{sectionName}.allow' must be a JSON array.");
        }

        var overrides = new List<UserAllowOverride>();
        var index = 0;
        foreach (var item in allowProp.EnumerateArray())
        {
            var itemPath = $"{sectionName}.allow[{index}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"skiplist.json '{itemPath}' must be a JSON object.");
            }

            ValidateAllowedProperties(item, AllowOverrideAllowedProperties, itemPath);

            if (!TryGetPropertyIgnoreCase(item, "plugin", out var pluginProp)
                || pluginProp.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException($"skiplist.json '{itemPath}' is missing string 'plugin'.");
            }

            var rawPlugin = pluginProp.GetString();
            if (!PluginKey.TryParse(rawPlugin, out var pluginKey))
            {
                throw new InvalidDataException(
                    $"skiplist.json '{itemPath}' has invalid plugin '{rawPlugin}'.");
            }

            var reason = ParseOptionalReason(item, itemPath);
            if (_gameRegistry.IsSupported(targetGame) && IsHardBlocked(targetGame, pluginKey))
            {
                _logger.LogWarning(
                    "Ignoring user allow override for Hard-Blocked Master '{Plugin}' ({TargetGame}) in skiplist.json; Hard-Blocked Masters cannot be overridden.",
                    pluginKey.FileName,
                    targetGame);
                index++;
                continue;
            }

            overrides.Add(new UserAllowOverride(pluginKey, reason));
            index++;
        }

        return overrides;
    }

    private static void ValidateAllowedProperties(
        JsonElement obj,
        IReadOnlyList<string> allowedNames,
        string context)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            var matched = false;
            foreach (var allowed in allowedNames)
            {
                if (prop.Name.Equals(allowed, StringComparison.OrdinalIgnoreCase))
                {
                    matched = true;
                    break;
                }
            }

            if (!matched)
            {
                throw new InvalidDataException(
                    $"Unrecognized property '{prop.Name}' in skiplist.json '{context}' (allowed: {string.Join(", ", allowedNames)}).");
            }
        }
    }

    private static string? ParseOptionalReason(JsonElement item, string path)
    {
        if (!TryGetPropertyIgnoreCase(item, "reason", out var reasonProp)
            || reasonProp.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (reasonProp.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException($"skiplist.json '{path}.reason' must be a string or null.");
        }

        var trimmed = reasonProp.GetString()?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    private static UserSkipRule NormalizeAndValidateSkipRule(
        string pattern,
        SkipRuleMatchKind matchKind,
        string? reason)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            throw new InvalidDataException("Skip List rule pattern must not be empty or whitespace.");
        }

        var trimmed = pattern.Trim();
        if (SkipListGlobMatcher.ContainsPathSeparator(trimmed))
        {
            throw new InvalidDataException(
                $"Skip List rule pattern '{trimmed}' must be a filename only and must not contain path separators.");
        }

        if (matchKind == SkipRuleMatchKind.Exact)
        {
            if (SkipListGlobMatcher.ContainsWildcard(trimmed))
            {
                throw new InvalidDataException(
                    $"Exact Skip List rule pattern '{trimmed}' must not contain wildcards ('*' or '?'); use match='glob' instead.");
            }

            if (!PluginKey.TryParse(trimmed, out var exactKey))
            {
                throw new InvalidDataException(
                    $"Exact Skip List rule pattern '{trimmed}' must be a valid Bethesda Plugin filename (.esm, .esp, or .esl).");
            }

            trimmed = exactKey.FileName;
        }

        var normalizedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        return new UserSkipRule(trimmed, matchKind, normalizedReason);
    }

    private static bool TryGetPropertyIgnoreCase(
        JsonElement obj,
        string propertyName,
        out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private Task WriteAtomicAsync(UserSkipListDocument document, CancellationToken cancellationToken)
        => AtomicFileWriter.WriteAllBytesAsync(
            _paths.SkipListFilePath,
            SerializeCanonicalJson(document),
            cancellationToken);

    private static byte[] SerializeCanonicalJson(UserSkipListDocument document)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", UserSkipListDocument.CurrentSchemaVersion);

            writer.WritePropertyName("global");
            writer.WriteStartObject();
            WriteSkipRulesArray(writer, document.Global.Skip);
            writer.WriteEndObject();

            writer.WritePropertyName("games");
            writer.WriteStartObject();
            foreach (var (game, section) in document.Games.OrderBy(static kvp => kvp.Key.ToString(), StringComparer.Ordinal))
            {
                writer.WritePropertyName(game.ToString());
                writer.WriteStartObject();
                WriteSkipRulesArray(writer, section.Skip);
                WriteAllowOverridesArray(writer, section.Allow);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    private static void WriteSkipRulesArray(Utf8JsonWriter writer, IReadOnlyList<UserSkipRule> rules)
    {
        writer.WritePropertyName("skip");
        writer.WriteStartArray();
        foreach (var rule in rules)
        {
            writer.WriteStartObject();
            writer.WriteString("pattern", rule.Pattern);
            writer.WriteString("match", rule.Match == SkipRuleMatchKind.Glob ? "glob" : "exact");
            if (!string.IsNullOrWhiteSpace(rule.Reason))
            {
                writer.WriteString("reason", rule.Reason);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteAllowOverridesArray(Utf8JsonWriter writer, IReadOnlyList<UserAllowOverride> allows)
    {
        writer.WritePropertyName("allow");
        writer.WriteStartArray();
        foreach (var allow in allows)
        {
            writer.WriteStartObject();
            writer.WriteString("plugin", allow.Plugin.FileName);
            if (!string.IsNullOrWhiteSpace(allow.Reason))
            {
                writer.WriteString("reason", allow.Reason);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private string QuarantineCorruptSkipListFile(string skipListPath)
    {
        var timestamp = _timeProvider.GetUtcNow().ToString("yyyyMMdd_HHmmssfff", CultureInfo.InvariantCulture);
        var baseQuarantinePath = $"{skipListPath}.corrupt.{timestamp}";
        var quarantinePath = baseQuarantinePath;
        var suffix = 1;

        while (File.Exists(quarantinePath))
        {
            quarantinePath = $"{baseQuarantinePath}_{suffix++}";
        }

        File.Move(skipListPath, quarantinePath, overwrite: false);
        return quarantinePath;
    }
}
