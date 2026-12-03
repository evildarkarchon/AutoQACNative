using System.Security.Cryptography;
using System.Text;
using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Fallout4;
using AutoQACNative.Games.Skyrim;
using Microsoft.Extensions.DependencyInjection;

namespace AutoQACNative.Parity.Tests.Runner;

/// <summary>
/// Resolved real-game source paths (read-only) for Tier 3 parity staging.
/// </summary>
public sealed record ResolvedRealGameSource(
    TargetGame TargetGame,
    string DataDirectory,
    string? SourcePluginsTxtPath,
    bool IsManualOverride);

/// <summary>
/// Isolated per-case staged workspace containing independent <c>Data/</c> and <c>plugins.txt</c>
/// trees for AutoQACNative and xEdit, with zero risk of mutating the user's real game installation.
/// </summary>
public sealed class StagedRealGameCase : IDisposable
{
    private readonly Action? _onAfterDelete;
    private bool _disposed;

    public StagedRealGameCase(
        TargetGame targetGame,
        PluginKey targetPlugin,
        string sourceDataDirectory,
        string caseRootDirectory,
        string autoQacDataDirectory,
        string autoQacPluginsTxtPath,
        string autoQacTargetPluginPath,
        string xEditDataDirectory,
        string xEditPluginsTxtPath,
        string xEditTargetPluginPath,
        IReadOnlyList<PluginKey> transitiveMasters,
        IReadOnlyList<PluginKey> loadOrderPlugins,
        IReadOnlyList<string> stagedArchives,
        bool hasStringsDirectory,
        Action? onAfterDelete = null)
    {
        TargetGame = targetGame;
        TargetPlugin = targetPlugin;
        SourceDataDirectory = sourceDataDirectory;
        CaseRootDirectory = caseRootDirectory;
        AutoQacDataDirectory = autoQacDataDirectory;
        AutoQacPluginsTxtPath = autoQacPluginsTxtPath;
        AutoQacTargetPluginPath = autoQacTargetPluginPath;
        XEditDataDirectory = xEditDataDirectory;
        XEditPluginsTxtPath = xEditPluginsTxtPath;
        XEditTargetPluginPath = xEditTargetPluginPath;
        TransitiveMasters = transitiveMasters;
        LoadOrderPlugins = loadOrderPlugins;
        StagedArchives = stagedArchives;
        HasStringsDirectory = hasStringsDirectory;
        _onAfterDelete = onAfterDelete;
    }

    public TargetGame TargetGame { get; }
    public PluginKey TargetPlugin { get; }
    public string SourceDataDirectory { get; }
    public string CaseRootDirectory { get; }

    public string AutoQacDataDirectory { get; }
    public string AutoQacPluginsTxtPath { get; }
    public string AutoQacTargetPluginPath { get; }

    public string XEditDataDirectory { get; }
    public string XEditPluginsTxtPath { get; }
    public string XEditTargetPluginPath { get; }

    public IReadOnlyList<PluginKey> TransitiveMasters { get; }
    public IReadOnlyList<PluginKey> LoadOrderPlugins { get; }
    public IReadOnlyList<string> StagedArchives { get; }
    public bool HasStringsDirectory { get; }

    /// <summary>
    /// When set to true (for example, to preserve artifacts for a failure bundle),
    /// <see cref="Dispose"/> keeps <see cref="CaseRootDirectory"/> on disk instead of deleting it.
    /// </summary>
    public bool RetainOnDispose { get; set; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!RetainOnDispose)
        {
            StagingFileOps.TryDeleteDirectory(CaseRootDirectory);
            _onAfterDelete?.Invoke();
        }
    }
}

/// <summary>
/// Tier 3 real-game corpus discovery and isolated staging manager with a session-level read-only
/// master/archive cache so real game <c>Data/</c> directories are never modified and require zero
/// administrator privileges.
/// </summary>
public sealed class RealGameCorpusStager : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly string[] ExcludedArchiveKeywords =
    [
        "Textures",
        "Meshes",
        "Voices",
        "Sounds",
        "Animations",
        "Shaders"
    ];

    public static readonly IReadOnlyList<PluginKey> DefaultSkyrimOfficialCorpus =
    [
        PluginKey.Parse("Update.esm"),
        PluginKey.Parse("Dawnguard.esm"),
        PluginKey.Parse("HearthFires.esm"),
        PluginKey.Parse("Dragonborn.esm")
    ];

    public static readonly IReadOnlyList<PluginKey> DefaultFallout4OfficialCorpus =
    [
        PluginKey.Parse("DLCRobot.esm"),
        PluginKey.Parse("DLCworkshop01.esm"),
        PluginKey.Parse("DLCCoast.esm"),
        PluginKey.Parse("DLCworkshop02.esm"),
        PluginKey.Parse("DLCworkshop03.esm"),
        PluginKey.Parse("DLCNukaWorld.esm")
    ];

    public static readonly PluginKey Fallout4OptionalUltraHighResPlugin =
        PluginKey.Parse("DLCUltraHighResolution.esm");

    private readonly ServiceProvider? _ownedProvider;
    private readonly string? _ownedAppRoot;
    private readonly ILoadOrderResolver _loadOrderResolver;
    private readonly IGameDiscoveryService _discoveryService;
    private readonly object _cacheLock = new();
    private readonly Dictionary<string, string> _sessionReadOnlyFileCache = new(StringComparer.OrdinalIgnoreCase);

    private bool _disposed;

    public RealGameCorpusStager(
        ILoadOrderResolver? loadOrderResolver = null,
        IGameDiscoveryService? discoveryService = null,
        string? sessionTempRootDirectory = null)
    {
        var tempBase = string.IsNullOrWhiteSpace(sessionTempRootDirectory)
            ? Path.GetTempPath()
            : Path.GetFullPath(sessionTempRootDirectory);

        SessionRootDirectory = Path.Combine(tempBase, $"AutoQACNative_RealGameSession_{Guid.NewGuid():N}");
        SessionCacheDirectory = Path.Combine(SessionRootDirectory, "cache");
        SessionCasesDirectory = Path.Combine(SessionRootDirectory, "cases");

        Directory.CreateDirectory(SessionCacheDirectory);
        Directory.CreateDirectory(SessionCasesDirectory);

        if (loadOrderResolver is null || discoveryService is null)
        {
            _ownedAppRoot = Path.Combine(SessionRootDirectory, "app");
            var services = new ServiceCollection();
            services.AddSingleton<IAppPaths>(new ParityTestAppPaths(_ownedAppRoot));
            services.AddAutoQACCore();
            services.AddAutoQACSkyrim();
            services.AddAutoQACFallout4();
            _ownedProvider = services.BuildServiceProvider();
        }

        _loadOrderResolver = loadOrderResolver ?? _ownedProvider!.GetRequiredService<ILoadOrderResolver>();
        _discoveryService = discoveryService ?? _ownedProvider!.GetRequiredService<IGameDiscoveryService>();
    }

    public string SessionRootDirectory { get; }
    public string SessionCacheDirectory { get; }
    public string SessionCasesDirectory { get; }

    /// <summary>
    /// Number of unique source files currently held in the session-level read-only cache.
    /// </summary>
    public int CachedFileCount
    {
        get
        {
            lock (_cacheLock)
            {
                return _sessionReadOnlyFileCache.Count;
            }
        }
    }

    public static IReadOnlyList<PluginKey> GetDefaultOfficialCorpus(TargetGame game) => game switch
    {
        TargetGame.SkyrimSE => DefaultSkyrimOfficialCorpus,
        TargetGame.Fallout4 => DefaultFallout4OfficialCorpus,
        _ => throw new ArgumentOutOfRangeException(nameof(game), game, "Unsupported target game.")
    };

    /// <summary>
    /// Resolves the target game's <c>Data/</c> directory via <c>parity.local.json</c> override first,
    /// falling back to <see cref="IGameDiscoveryService.DiscoverInstallations(TargetGame)"/>.
    /// </summary>
    public ResolvedRealGameSource? ResolveGameSource(TargetGame game, ParityConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var overrideDir = config.GetDataDirectoryOverride(game);
        if (overrideDir is not null)
        {
            var fullOverride = Path.GetFullPath(overrideDir);
            if (!Directory.Exists(fullOverride))
            {
                return null;
            }

            return new ResolvedRealGameSource(
                TargetGame: game,
                DataDirectory: fullOverride,
                SourcePluginsTxtPath: null,
                IsManualOverride: true);
        }

        var installs = _discoveryService.DiscoverInstallations(game);
        foreach (var install in installs)
        {
            if (!string.IsNullOrWhiteSpace(install.DataDirectory) && Directory.Exists(install.DataDirectory))
            {
                var pluginsTxt = !string.IsNullOrWhiteSpace(install.DefaultPluginsTxtPath)
                    && File.Exists(install.DefaultPluginsTxtPath)
                        ? install.DefaultPluginsTxtPath
                        : null;

                return new ResolvedRealGameSource(
                    TargetGame: game,
                    DataDirectory: Path.GetFullPath(install.DataDirectory),
                    SourcePluginsTxtPath: pluginsTxt,
                    IsManualOverride: false);
            }
        }

        return null;
    }

    /// <summary>
    /// Discovers the ordered list of Tier 3 corpus plugins present in <paramref name="sourceDataDirectory"/>:
    /// default official DLCs (plus optional <c>DLCUltraHighResolution.esm</c> for Fallout 4 if present)
    /// followed by any deduplicated user-configured <c>realGamePlugins</c> from <paramref name="config"/>.
    /// </summary>
    public static IReadOnlyList<PluginKey> DiscoverCorpusPlugins(
        TargetGame game,
        string sourceDataDirectory,
        ParityConfig config)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDataDirectory);
        ArgumentNullException.ThrowIfNull(config);

        if (!Directory.Exists(sourceDataDirectory))
        {
            return Array.Empty<PluginKey>();
        }

        var candidates = new List<PluginKey>(GetDefaultOfficialCorpus(game));
        if (game == TargetGame.Fallout4)
        {
            candidates.Add(Fallout4OptionalUltraHighResPlugin);
        }

        foreach (var configured in config.GetAdditionalRealGamePlugins(game))
        {
            if (PluginKey.TryParse(configured, out var parsed))
            {
                candidates.Add(parsed);
            }
        }

        var seen = new HashSet<PluginKey>();
        var discovered = new List<PluginKey>();

        foreach (var candidate in candidates)
        {
            if (!seen.Add(candidate))
            {
                continue;
            }

            var path = Path.Combine(sourceDataDirectory, candidate.FileName);
            if (File.Exists(path))
            {
                discovered.Add(candidate);
            }
        }

        return discovered.AsReadOnly();
    }

    /// <summary>
    /// Determines whether an archive in <c>Data/</c> is string-bearing and should be staged:
    /// includes <c>*Interface*</c>, <c>*Misc*</c>, <c>&lt;PluginStem&gt;*.bsa</c>, and
    /// <c>&lt;PluginStem&gt;*Main.ba2</c> (for the target plugin and its transitive masters),
    /// while strictly skipping <c>Textures</c>, <c>Meshes</c>, <c>Voices</c>, <c>Sounds</c>,
    /// <c>Animations</c>, and <c>Shaders</c> archives.
    /// </summary>
    public static bool ShouldStageArchive(
        TargetGame game,
        string archiveFileName,
        IReadOnlySet<string> includedPluginStems)
    {
        if (string.IsNullOrWhiteSpace(archiveFileName))
        {
            return false;
        }

        ArgumentNullException.ThrowIfNull(includedPluginStems);

        var expectedExtension = game switch
        {
            TargetGame.SkyrimSE => ".bsa",
            TargetGame.Fallout4 => ".ba2",
            _ => throw new ArgumentOutOfRangeException(nameof(game), game, "Unsupported target game.")
        };

        if (!archiveFileName.EndsWith(expectedExtension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var stem = Path.GetFileNameWithoutExtension(archiveFileName);
        if (string.IsNullOrWhiteSpace(stem))
        {
            return false;
        }

        // Check longest matching included plugin/master stem first so plugin names themselves
        // (e.g. a mod named MyTexturesMod.esp) do not trigger false exclusion on their own stem.
        string? matchedPluginStem = null;
        foreach (var candidateStem in includedPluginStems)
        {
            if (string.IsNullOrWhiteSpace(candidateStem))
            {
                continue;
            }

            if (stem.StartsWith(candidateStem, StringComparison.OrdinalIgnoreCase)
                && (matchedPluginStem is null || candidateStem.Length > matchedPluginStem.Length))
            {
                matchedPluginStem = candidateStem;
            }
        }

        if (matchedPluginStem is not null)
        {
            var remainder = stem[matchedPluginStem.Length..];
            if (ContainsExcludedArchiveKeyword(remainder))
            {
                return false;
            }

            if (game == TargetGame.SkyrimSE)
            {
                // <PluginStem>*.bsa (and <MasterStem>*.bsa), excluding asset-only suffixes above.
                return true;
            }

            // Fallout 4: <PluginStem>*Main.ba2 (and <MasterStem>*Main.ba2), plus *Interface* / *Misc*.
            return remainder.EndsWith("Main", StringComparison.OrdinalIgnoreCase)
                || remainder.Contains("Interface", StringComparison.OrdinalIgnoreCase)
                || remainder.Contains("Misc", StringComparison.OrdinalIgnoreCase);
        }

        // Unmatched prefix: allow generic *Interface* / *Misc* string-bearing archives unless excluded.
        if (ContainsExcludedArchiveKeyword(stem))
        {
            return false;
        }

        return stem.Contains("Interface", StringComparison.OrdinalIgnoreCase)
            || stem.Contains("Misc", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Stages a single target plugin and its exact minimal transitive masters, loose <c>Strings\</c>,
    /// string-bearing archives, and minimal <c>plugins.txt</c> into two separate isolated temp
    /// <c>Data/</c> directories (one for AutoQACNative, one for xEdit).
    /// </summary>
    public StagedRealGameCase StagePluginCase(
        TargetGame game,
        string sourceDataDirectory,
        PluginKey targetPlugin,
        string? sourcePluginsTxtPath = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDataDirectory);
        if (targetPlugin.IsNull)
        {
            throw new ArgumentException("Target plugin must not be null.", nameof(targetPlugin));
        }

        var fullSourceDataDir = Path.GetFullPath(sourceDataDirectory);
        if (!Directory.Exists(fullSourceDataDir))
        {
            throw new DirectoryNotFoundException($"Source Data directory was not found: '{fullSourceDataDir}'.");
        }

        var loadOrder = _loadOrderResolver.Resolve(new LoadOrderResolutionRequest
        {
            TargetGame = game,
            DataDirectory = fullSourceDataDir,
            PluginsTxtPath = sourcePluginsTxtPath
        });

        var closure = _loadOrderResolver.ResolveTransitiveMasters(loadOrder, targetPlugin);
        if (!closure.IsValid)
        {
            throw new InvalidOperationException(
                $"Failed to resolve transitive masters for '{targetPlugin.FileName}' in '{fullSourceDataDir}': {closure.FailureReason}");
        }

        var caseId = $"{SanitizePathSegment(targetPlugin.Name)}_{Guid.NewGuid():N}";
        var caseRoot = Path.Combine(SessionCasesDirectory, caseId);
        var autoQacRoot = Path.Combine(caseRoot, "autoqac");
        var xEditRoot = Path.Combine(caseRoot, "xedit");
        var autoQacDataDir = Path.Combine(autoQacRoot, "Data");
        var xEditDataDir = Path.Combine(xEditRoot, "Data");

        Directory.CreateDirectory(autoQacDataDir);
        Directory.CreateDirectory(xEditDataDir);

        try
        {
            var cachedPathsUsed = new List<string>();

            // 1. Stage read-only transitive masters via session cache -> hardlink/copy into both Data/ dirs.
            var masterKeys = new List<PluginKey>(closure.OrderedMasters.Count);
            foreach (var masterEntry in closure.OrderedMasters)
            {
                masterKeys.Add(masterEntry.Plugin);
                var cachedMasterPath = GetOrCacheReadOnlySourceFile(game, fullSourceDataDir, masterEntry.FilePath);
                cachedPathsUsed.Add(cachedMasterPath);
                var masterFileName = Path.GetFileName(masterEntry.FilePath);

                StagingFileOps.HardlinkOrCopyFile(cachedMasterPath, Path.Combine(autoQacDataDir, masterFileName));
                StagingFileOps.HardlinkOrCopyFile(cachedMasterPath, Path.Combine(xEditDataDir, masterFileName));
            }

            // 2. Stage target plugin as TWO independent writable copies (never hardlinked!).
            var targetEntry = closure.OrderedPlugins.First(e => e.Plugin.Equals(targetPlugin));
            var targetFileName = Path.GetFileName(targetEntry.FilePath);
            var autoQacTargetPath = Path.Combine(autoQacDataDir, targetFileName);
            var xEditTargetPath = Path.Combine(xEditDataDir, targetFileName);

            StagingFileOps.CopyFileWritable(targetEntry.FilePath, autoQacTargetPath);
            StagingFileOps.CopyFileWritable(targetEntry.FilePath, xEditTargetPath);

            // 3. Stage loose Strings\ directory if present (via session cache -> hardlink/copy).
            var sourceStringsDir = Path.Combine(fullSourceDataDir, "Strings");
            var hasStringsDir = false;
            if (Directory.Exists(sourceStringsDir))
            {
                hasStringsDir = true;
                var autoQacStringsDir = Path.Combine(autoQacDataDir, "Strings");
                var xEditStringsDir = Path.Combine(xEditDataDir, "Strings");
                Directory.CreateDirectory(autoQacStringsDir);
                Directory.CreateDirectory(xEditStringsDir);

                foreach (var sourceStringFile in Directory.EnumerateFiles(sourceStringsDir, "*", SearchOption.AllDirectories))
                {
                    var relativePath = Path.GetRelativePath(sourceStringsDir, sourceStringFile);
                    var cachedStringFile = GetOrCacheReadOnlySourceFile(game, fullSourceDataDir, sourceStringFile);
                    cachedPathsUsed.Add(cachedStringFile);
                    StagingFileOps.HardlinkOrCopyFile(cachedStringFile, Path.Combine(autoQacStringsDir, relativePath));
                    StagingFileOps.HardlinkOrCopyFile(cachedStringFile, Path.Combine(xEditStringsDir, relativePath));
                }
            }

            // 4. Stage only string-bearing archives matching the inclusion/exclusion rules.
            var includedStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in closure.OrderedPlugins)
            {
                includedStems.Add(entry.Plugin.Name);
            }

            var stagedArchives = new List<string>();
            foreach (var sourceFile in Directory.EnumerateFiles(fullSourceDataDir, "*", SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileName(sourceFile);
                if (!ShouldStageArchive(game, fileName, includedStems))
                {
                    continue;
                }

                var cachedArchivePath = GetOrCacheReadOnlySourceFile(game, fullSourceDataDir, sourceFile);
                cachedPathsUsed.Add(cachedArchivePath);
                StagingFileOps.HardlinkOrCopyFile(cachedArchivePath, Path.Combine(autoQacDataDir, fileName));
                StagingFileOps.HardlinkOrCopyFile(cachedArchivePath, Path.Combine(xEditDataDir, fileName));
                stagedArchives.Add(fileName);
            }

            stagedArchives.Sort(StringComparer.OrdinalIgnoreCase);

            // 5. Generate minimal isolated plugins.txt containing ONLY transitive masters + target plugin.
            var orderedPluginKeys = closure.OrderedPlugins.Select(static e => e.Plugin).ToArray();
            var pluginsTxtContent = BuildMinimalPluginsTxtContent(orderedPluginKeys);

            var autoQacPluginsTxtPath = Path.Combine(autoQacRoot, "plugins.txt");
            var xEditPluginsTxtPath = Path.Combine(xEditRoot, "plugins.txt");
            File.WriteAllText(autoQacPluginsTxtPath, pluginsTxtContent, Utf8NoBom);
            File.WriteAllText(xEditPluginsTxtPath, pluginsTxtContent, Utf8NoBom);

            var cachedSnapshot = cachedPathsUsed.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

            return new StagedRealGameCase(
                targetGame: game,
                targetPlugin: targetEntry.Plugin,
                sourceDataDirectory: fullSourceDataDir,
                caseRootDirectory: caseRoot,
                autoQacDataDirectory: autoQacDataDir,
                autoQacPluginsTxtPath: autoQacPluginsTxtPath,
                autoQacTargetPluginPath: autoQacTargetPath,
                xEditDataDirectory: xEditDataDir,
                xEditPluginsTxtPath: xEditPluginsTxtPath,
                xEditTargetPluginPath: xEditTargetPath,
                transitiveMasters: masterKeys.AsReadOnly(),
                loadOrderPlugins: Array.AsReadOnly(orderedPluginKeys),
                stagedArchives: stagedArchives.AsReadOnly(),
                hasStringsDirectory: hasStringsDir,
                onAfterDelete: () => RestoreReadOnlyAttributes(cachedSnapshot));
        }
        catch
        {
            StagingFileOps.TryDeleteDirectory(caseRoot);
            throw;
        }
    }

    public static string BuildMinimalPluginsTxtContent(IReadOnlyList<PluginKey> orderedPlugins)
    {
        ArgumentNullException.ThrowIfNull(orderedPlugins);

        var sb = new StringBuilder();
        foreach (var plugin in orderedPlugins)
        {
            sb.Append('*').AppendLine(plugin.FileName);
        }

        return sb.ToString();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _ownedProvider?.Dispose();
        StagingFileOps.TryDeleteDirectory(SessionRootDirectory);
    }

    private string GetOrCacheReadOnlySourceFile(TargetGame game, string sourceDataDirectory, string sourceFilePath)
    {
        var fullSourcePath = Path.GetFullPath(sourceFilePath);
        var cacheKey = $"{game}|{fullSourcePath}";

        lock (_cacheLock)
        {
            if (_sessionReadOnlyFileCache.TryGetValue(cacheKey, out var cachedPath) && File.Exists(cachedPath))
            {
                return cachedPath;
            }

            var relative = Path.GetRelativePath(sourceDataDirectory, fullSourcePath);
            var sourceDirHash = ComputeSourceDirectoryDiscriminator(sourceDataDirectory);
            var gameCacheRoot = Path.Combine(SessionCacheDirectory, game.ToString(), sourceDirHash);
            var destinationPath = Path.Combine(gameCacheRoot, relative);

            // Always COPY (never hardlink) from real game Data/ into session cache so real Data/ is untouchable.
            StagingFileOps.CopyFileWritable(fullSourcePath, destinationPath);
            MarkReadOnlyBestEffort(destinationPath);

            _sessionReadOnlyFileCache[cacheKey] = destinationPath;
            return destinationPath;
        }
    }

    private void RestoreReadOnlyAttributes(IReadOnlyList<string> cachedPaths)
    {
        lock (_cacheLock)
        {
            if (_disposed)
            {
                return;
            }

            foreach (var path in cachedPaths)
            {
                if (File.Exists(path))
                {
                    MarkReadOnlyBestEffort(path);
                }
            }
        }
    }

    private static void MarkReadOnlyBestEffort(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReadOnly) == 0)
            {
                File.SetAttributes(path, attrs | FileAttributes.ReadOnly);
            }
        }
        catch
        {
            // Best-effort read-only mark on cached master copy.
        }
    }

    private static string ComputeSourceDirectoryDiscriminator(string sourceDataDirectory)
    {
        var normalized = Path.GetFullPath(sourceDataDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToLowerInvariant();
        var hashBytes = SHA256.HashData(Utf8NoBom.GetBytes(normalized));
        return Convert.ToHexString(hashBytes.AsSpan(0, 8)).ToLowerInvariant();
    }

    private static bool ContainsExcludedArchiveKeyword(string text)
    {
        foreach (var keyword in ExcludedArchiveKeywords)
        {
            if (text.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string SanitizePathSegment(string segment)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(segment.Length);
        foreach (var ch in segment)
        {
            sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        }

        return sb.ToString();
    }
}
