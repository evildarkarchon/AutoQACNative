using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Fallout4;
using AutoQACNative.Games.Skyrim;
using Microsoft.Extensions.DependencyInjection;

namespace AutoQACNative.Parity.Tests.Runner;

/// <summary>
/// Isolated <see cref="IAppPaths"/> implementation rooted in a temporary per-run directory so parity tests
/// never read or mutate the user's real <c>%LOCALAPPDATA%</c> settings, skiplist, backups, or LOOT cache.
/// </summary>
public sealed class ParityTestAppPaths : IAppPaths
{
    public ParityTestAppPaths(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);

        RootDirectory = Path.GetFullPath(rootDirectory);
        var configDir = Path.Combine(RootDirectory, "Config");
        var cacheDir = Path.Combine(RootDirectory, "Cache");
        var backupDir = Path.Combine(RootDirectory, "Backups");
        var tempDir = Path.Combine(RootDirectory, "Temp");

        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(cacheDir);
        Directory.CreateDirectory(backupDir);
        Directory.CreateDirectory(tempDir);

        AppBaseDirectory = AppContext.BaseDirectory;
        AppConfigRoot = configDir;
        SettingsFilePath = Path.Combine(configDir, "settings.json");
        SkipListFilePath = Path.Combine(configDir, "skiplist.json");
        LogsDirectory = Path.Combine(cacheDir, "logs");
        ReportsDirectory = Path.Combine(configDir, "reports");
        BackupsDirectory = backupDir;
        LootCacheDirectory = Path.Combine(cacheDir, "loot");
        TempRunsRootDirectory = Path.Combine(tempDir, "runs");
    }

    public string RootDirectory { get; }
    public string AppBaseDirectory { get; }
    public string AppConfigRoot { get; }
    public AppConfigRootSource ConfigRootSource => AppConfigRootSource.CliArgument;
    public bool IsPortable => false;

    public string SettingsFilePath { get; }
    public string SkipListFilePath { get; }
    public string LogsDirectory { get; }
    public string ReportsDirectory { get; }
    public string BackupsDirectory { get; }
    public string LootCacheDirectory { get; }
    public string TempRunsRootDirectory { get; }

    public string GetBundledAssetPath(string relativePath)
        => Path.Combine(AppBaseDirectory, relativePath);

    public string GetTargetGameReportsDirectory(TargetGame game)
        => Path.Combine(ReportsDirectory, game.ToString());

    public string GetTargetGameBackupsDirectory(TargetGame game)
        => Path.Combine(BackupsDirectory, game.ToString());

    public string GetRunSpillDirectory(int processId, string runId)
        => Path.Combine(TempRunsRootDirectory, $"{processId}_{runId}");
}

/// <summary>
/// Executes AutoQACNative's real production <see cref="ICleaningEngine"/> inside an isolated per-run DI container
/// and temporary <see cref="IAppPaths"/> workspace.
/// </summary>
public sealed class AutoQacParityRunner
{
    public const string ParityAllowOverrideReason = "Parity test isolated copy override";

    private readonly string? _tempRootDirectory;
    private readonly CleaningEngineOptions? _engineOptions;
    private readonly Action<IServiceCollection>? _configureServices;

    public AutoQacParityRunner(
        string? tempRootDirectory = null,
        CleaningEngineOptions? engineOptions = null,
        Action<IServiceCollection>? configureServices = null)
    {
        _tempRootDirectory = tempRootDirectory;
        _engineOptions = engineOptions;
        _configureServices = configureServices;
    }

    public Task<CleaningRunReport> CleanPluginAsync(
        TargetGame game,
        string dataDir,
        string pluginsTxtPath,
        PluginKey plugin,
        CleaningMode mode = CleaningMode.LiveClean,
        bool allowSkipListOverride = false,
        CancellationToken ct = default)
    {
        if (plugin.IsNull)
        {
            throw new ArgumentException("Target plugin must not be null.", nameof(plugin));
        }

        return CleanQueueAsync(
            game,
            dataDir,
            pluginsTxtPath,
            [plugin],
            mode,
            allowSkipListOverride,
            ct);
    }

    public async Task<CleaningRunReport> CleanQueueAsync(
        TargetGame game,
        string dataDir,
        string pluginsTxtPath,
        IReadOnlyList<PluginKey> plugins,
        CleaningMode mode = CleaningMode.LiveClean,
        bool allowSkipListOverride = false,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDir);
        ArgumentNullException.ThrowIfNull(plugins);
        if (plugins.Count == 0)
        {
            throw new ArgumentException("Cleaning queue must contain at least one plugin.", nameof(plugins));
        }

        var tempBase = string.IsNullOrWhiteSpace(_tempRootDirectory)
            ? Path.GetTempPath()
            : Path.GetFullPath(_tempRootDirectory);

        var runAppRoot = Path.Combine(tempBase, $"AutoQACNative_ParityApp_{Guid.NewGuid():N}");
        var appPaths = new ParityTestAppPaths(runAppRoot);

        try
        {
            var services = new ServiceCollection();
            // Register isolated IAppPaths BEFORE AddAutoQACCore() so TryAddSingleton preserves it.
            services.AddSingleton<IAppPaths>(appPaths);
            services.AddAutoQACCore(_engineOptions);
            services.AddAutoQACSkyrim();
            services.AddAutoQACFallout4();
            _configureServices?.Invoke(services);

            await using var provider = services.BuildServiceProvider();

            if (allowSkipListOverride)
            {
                var skipListService = provider.GetRequiredService<ISkipListService>();
                foreach (var plugin in plugins)
                {
                    // Hard-Blocked Masters (e.g. Skyrim.esm, Fallout4.esm) remain permanently blocked
                    // and cannot be overridden; bundled Skip List entries (e.g. FO4 official DLCs) can be overridden.
                    if (!plugin.IsNull && !skipListService.IsHardBlocked(game, plugin))
                    {
                        await skipListService.AddAllowOverrideAsync(
                            game,
                            plugin,
                            ParityAllowOverrideReason,
                            ct).ConfigureAwait(false);
                    }
                }
            }

            var engine = provider.GetRequiredService<ICleaningEngine>();
            var request = new CleaningQueueRequest
            {
                TargetGame = game,
                DataDirectory = Path.GetFullPath(dataDir),
                Plugins = plugins,
                Mode = mode,
                PluginsTxtPath = string.IsNullOrWhiteSpace(pluginsTxtPath)
                    ? null
                    : Path.GetFullPath(pluginsTxtPath),
                StopOnFirstError = false,
                SkipLootVerifiedClean = false,
                CreateBackup = false
            };

            return await engine.ExecuteAsync(request, progress: null, cancellationToken: ct)
                .ConfigureAwait(false);
        }
        finally
        {
            StagingFileOps.TryDeleteDirectory(runAppRoot);
        }
    }
}
