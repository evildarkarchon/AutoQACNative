using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Parity.Tests.Runner;

/// <summary>
/// Effective parity harness configuration merged from environment variables and optional
/// gitignored <c>parity.local.json</c>.
/// Precedence for xEdit executable resolution:
/// per-game env (<c>AUTOQAC_SSEEDIT_PATH</c> / <c>AUTOQAC_FO4EDIT_PATH</c>)
/// &gt; unified env (<c>AUTOQAC_XEDIT_PATH</c>)
/// &gt; per-game JSON (<c>sseEditPath</c> / <c>fo4EditPath</c>)
/// &gt; unified JSON (<c>xEditPath</c>).
/// </summary>
public sealed record ParityConfig
{
    public const int DefaultPerPluginTimeoutSeconds = 180;
    public const string DefaultConfigFileName = "parity.local.json";

    private static readonly IReadOnlyDictionary<TargetGame, IReadOnlyList<string>> EmptyRealGamePlugins =
        new ReadOnlyDictionary<TargetGame, IReadOnlyList<string>>(
            new Dictionary<TargetGame, IReadOnlyList<string>>());

    public string? XEditPath { get; init; }
    public string? SseEditPath { get; init; }
    public string? Fo4EditPath { get; init; }
    public string? ConfigFilePath { get; init; }

    public bool ParityRequired { get; init; }
    public bool StrictXEditVersion { get; init; }
    public bool UpdateGoldens { get; init; }
    public bool AllowNonBaselineGoldens { get; init; }
    public bool SkipReclean { get; init; }

    public TimeSpan PerPluginTimeout { get; init; } = TimeSpan.FromSeconds(DefaultPerPluginTimeoutSeconds);

    public string? SkyrimDataDirectory { get; init; }
    public string? Fallout4DataDirectory { get; init; }

    public IReadOnlyDictionary<TargetGame, IReadOnlyList<string>> RealGamePlugins { get; init; } = EmptyRealGamePlugins;

    /// <summary>
    /// Pre-resolved per-game executable paths preserving strict env-over-JSON precedence.
    /// When null (e.g., direct object construction in tests), <see cref="ResolveXEditPath"/>
    /// falls back to <see cref="SseEditPath"/>/<see cref="Fo4EditPath"/> then <see cref="XEditPath"/>.
    /// </summary>
    internal IReadOnlyDictionary<TargetGame, string?>? ResolvedXEditPaths { get; init; }

    public string? ResolveXEditPath(TargetGame game)
    {
        if (ResolvedXEditPaths is not null && ResolvedXEditPaths.TryGetValue(game, out var resolved))
        {
            return resolved;
        }

        return game switch
        {
            TargetGame.SkyrimSE => NormalizePathOrNull(SseEditPath) ?? NormalizePathOrNull(XEditPath),
            TargetGame.Fallout4 => NormalizePathOrNull(Fo4EditPath) ?? NormalizePathOrNull(XEditPath),
            _ => throw new ArgumentOutOfRangeException(nameof(game), game, "Unsupported target game.")
        };
    }

    public string? GetDataDirectoryOverride(TargetGame game) => game switch
    {
        TargetGame.SkyrimSE => NormalizePathOrNull(SkyrimDataDirectory),
        TargetGame.Fallout4 => NormalizePathOrNull(Fallout4DataDirectory),
        _ => throw new ArgumentOutOfRangeException(nameof(game), game, "Unsupported target game.")
    };

    public IReadOnlyList<string> GetAdditionalRealGamePlugins(TargetGame game)
        => RealGamePlugins.TryGetValue(game, out var list) ? list : Array.Empty<string>();

    internal static string? NormalizePathOrNull(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// Loads <see cref="ParityConfig"/> from an injectable environment reader and optional <c>parity.local.json</c>.
/// </summary>
public static class ParityConfigLoader
{
    public const string EnvXEditPath = "AUTOQAC_XEDIT_PATH";
    public const string EnvSseEditPath = "AUTOQAC_SSEEDIT_PATH";
    public const string EnvFo4EditPath = "AUTOQAC_FO4EDIT_PATH";
    public const string EnvParityConfig = "AUTOQAC_PARITY_CONFIG";
    public const string EnvParityRequired = "AUTOQAC_PARITY_REQUIRED";
    public const string EnvStrictXEditVersion = "AUTOQAC_PARITY_STRICT_XEDIT_VERSION";
    public const string EnvUpdateGoldens = "AUTOQAC_UPDATE_GOLDENS";
    public const string EnvAllowNonBaselineGoldens = "AUTOQAC_ALLOW_NON_BASELINE_GOLDENS";
    public const string EnvSkipReclean = "AUTOQAC_PARITY_SKIP_RECLEAN";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static ParityConfig Load(
        Func<string, string?>? getEnvironmentVariable = null,
        string? explicitConfigPath = null,
        string? searchStartDirectory = null)
    {
        var env = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;

        var configPath = ResolveConfigFilePath(env, explicitConfigPath, searchStartDirectory);
        ParityLocalJsonModel? fileModel = null;

        if (configPath is not null)
        {
            var json = File.ReadAllText(configPath);
            fileModel = JsonSerializer.Deserialize<ParityLocalJsonModel>(json, JsonOptions)
                ?? new ParityLocalJsonModel();
        }

        var envXEditPath = ParityConfig.NormalizePathOrNull(env(EnvXEditPath));
        var envSseEditPath = ParityConfig.NormalizePathOrNull(env(EnvSseEditPath));
        var envFo4EditPath = ParityConfig.NormalizePathOrNull(env(EnvFo4EditPath));

        var jsonXEditPath = ParityConfig.NormalizePathOrNull(fileModel?.XEditPath);
        var jsonSseEditPath = ParityConfig.NormalizePathOrNull(fileModel?.SseEditPath);
        var jsonFo4EditPath = ParityConfig.NormalizePathOrNull(fileModel?.Fo4EditPath);

        // Strict precedence: per-game env > unified env > per-game JSON > unified JSON.
        var resolvedSse = envSseEditPath ?? envXEditPath ?? jsonSseEditPath ?? jsonXEditPath;
        var resolvedFo4 = envFo4EditPath ?? envXEditPath ?? jsonFo4EditPath ?? jsonXEditPath;

        var timeoutSeconds = fileModel?.PerPluginTimeoutSeconds ?? ParityConfig.DefaultPerPluginTimeoutSeconds;
        if (timeoutSeconds <= 0)
        {
            throw new InvalidOperationException(
                $"Invalid perPluginTimeoutSeconds ({timeoutSeconds}) in '{configPath}'. Value must be greater than zero.");
        }

        var parityRequired = ParseBoolEnv(env(EnvParityRequired)) ?? false;
        var strictVersion = ParseBoolEnv(env(EnvStrictXEditVersion)) ?? fileModel?.StrictXEditVersion ?? false;
        var updateGoldens = ParseBoolEnv(env(EnvUpdateGoldens)) ?? false;
        var allowNonBaselineGoldens = ParseBoolEnv(env(EnvAllowNonBaselineGoldens)) ?? false;
        var skipReclean = ParseBoolEnv(env(EnvSkipReclean)) ?? fileModel?.SkipReclean ?? false;

        var realGamePlugins = ParseRealGamePlugins(fileModel?.RealGamePlugins);

        return new ParityConfig
        {
            XEditPath = envXEditPath ?? jsonXEditPath,
            SseEditPath = envSseEditPath ?? jsonSseEditPath,
            Fo4EditPath = envFo4EditPath ?? jsonFo4EditPath,
            ConfigFilePath = configPath,
            ParityRequired = parityRequired,
            StrictXEditVersion = strictVersion,
            UpdateGoldens = updateGoldens,
            AllowNonBaselineGoldens = allowNonBaselineGoldens,
            SkipReclean = skipReclean,
            PerPluginTimeout = TimeSpan.FromSeconds(timeoutSeconds),
            SkyrimDataDirectory = ParityConfig.NormalizePathOrNull(fileModel?.SkyrimDataDirectory),
            Fallout4DataDirectory = ParityConfig.NormalizePathOrNull(fileModel?.Fallout4DataDirectory),
            RealGamePlugins = realGamePlugins,
            ResolvedXEditPaths = new ReadOnlyDictionary<TargetGame, string?>(
                new Dictionary<TargetGame, string?>
                {
                    [TargetGame.SkyrimSE] = resolvedSse,
                    [TargetGame.Fallout4] = resolvedFo4
                })
        };
    }

    public static string? DiscoverLocalConfigFile(string? startDirectory = null)
    {
        var current = string.IsNullOrWhiteSpace(startDirectory)
            ? AppContext.BaseDirectory
            : Path.GetFullPath(startDirectory);

        var dir = new DirectoryInfo(current);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, ParityConfig.DefaultConfigFileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private static string? ResolveConfigFilePath(
        Func<string, string?> env,
        string? explicitConfigPath,
        string? searchStartDirectory)
    {
        var directPath = ParityConfig.NormalizePathOrNull(explicitConfigPath)
            ?? ParityConfig.NormalizePathOrNull(env(EnvParityConfig));

        if (directPath is not null)
        {
            var fullPath = Path.GetFullPath(directPath);
            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException(
                    $"Configured parity config file was not found at '{fullPath}'.",
                    fullPath);
            }

            return fullPath;
        }

        return DiscoverLocalConfigFile(searchStartDirectory);
    }

    private static bool? ParseBoolEnv(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed.Equals("1", StringComparison.Ordinal)
            || trimmed.Equals("true", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (trimmed.Equals("0", StringComparison.Ordinal)
            || trimmed.Equals("false", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("no", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        throw new FormatException(
            $"Invalid boolean environment variable value '{raw}'. Expected 1/0, true/false, or yes/no.");
    }

    private static IReadOnlyDictionary<TargetGame, IReadOnlyList<string>> ParseRealGamePlugins(
        Dictionary<string, List<string>?>? rawMap)
    {
        if (rawMap is null || rawMap.Count == 0)
        {
            return new ReadOnlyDictionary<TargetGame, IReadOnlyList<string>>(
                new Dictionary<TargetGame, IReadOnlyList<string>>());
        }

        var result = new Dictionary<TargetGame, List<string>>();
        foreach (var (key, plugins) in rawMap)
        {
            if (plugins is null || plugins.Count == 0)
            {
                continue;
            }

            if (!TryParseTargetGameKey(key, out var game))
            {
                throw new InvalidOperationException(
                    $"Unrecognized target game key '{key}' in realGamePlugins. Supported keys: SkyrimSE, Fallout4.");
            }

            if (!result.TryGetValue(game, out var list))
            {
                list = [];
                result[game] = list;
            }

            foreach (var plugin in plugins)
            {
                if (!string.IsNullOrWhiteSpace(plugin))
                {
                    var normalized = plugin.Trim();
                    if (!list.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                    {
                        list.Add(normalized);
                    }
                }
            }
        }

        var readOnly = new Dictionary<TargetGame, IReadOnlyList<string>>(result.Count);
        foreach (var (game, list) in result)
        {
            readOnly[game] = list.AsReadOnly();
        }

        return new ReadOnlyDictionary<TargetGame, IReadOnlyList<string>>(readOnly);
    }

    private static bool TryParseTargetGameKey(string key, out TargetGame game)
    {
        var normalized = key.Trim();
        if (normalized.Equals("SkyrimSE", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("Skyrim", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("SSE", StringComparison.OrdinalIgnoreCase))
        {
            game = TargetGame.SkyrimSE;
            return true;
        }

        if (normalized.Equals("Fallout4", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("FO4", StringComparison.OrdinalIgnoreCase))
        {
            game = TargetGame.Fallout4;
            return true;
        }

        game = default;
        return false;
    }

    private sealed class ParityLocalJsonModel
    {
        [JsonPropertyName("xEditPath")]
        public string? XEditPath { get; set; }

        [JsonPropertyName("sseEditPath")]
        public string? SseEditPath { get; set; }

        [JsonPropertyName("fo4EditPath")]
        public string? Fo4EditPath { get; set; }

        [JsonPropertyName("perPluginTimeoutSeconds")]
        public int? PerPluginTimeoutSeconds { get; set; }

        [JsonPropertyName("skyrimDataDirectory")]
        public string? SkyrimDataDirectory { get; set; }

        [JsonPropertyName("fallout4DataDirectory")]
        public string? Fallout4DataDirectory { get; set; }

        [JsonPropertyName("realGamePlugins")]
        public Dictionary<string, List<string>?>? RealGamePlugins { get; set; }

        [JsonPropertyName("strictXEditVersion")]
        public bool? StrictXEditVersion { get; set; }

        [JsonPropertyName("skipReclean")]
        public bool? SkipReclean { get; set; }
    }
}
