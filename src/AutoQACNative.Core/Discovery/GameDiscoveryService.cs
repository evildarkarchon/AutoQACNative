using System.Text.RegularExpressions;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;

namespace AutoQACNative.Core.Discovery;

/// <summary>
/// Discovers Steam and GOG Target Game installations, pairs each with its matching Data/ and
/// LocalAppData Plugins.txt paths, and evaluates passive runtime environment and install-location safety.
/// </summary>
public sealed partial class GameDiscoveryService : IGameDiscoveryService
{
    private readonly IGameRegistry _gameRegistry;
    private readonly IAppPaths _appPaths;
    private readonly IRuntimeEnvironmentDetector _environmentDetector;
    private readonly IGameRegistryReader _registryReader;
    private readonly string _localAppDataDirectory;

    public GameDiscoveryService(
        IGameRegistry gameRegistry,
        IAppPaths appPaths,
        IRuntimeEnvironmentDetector environmentDetector,
        IGameRegistryReader? registryReader = null,
        string? localAppDataDirectory = null)
    {
        _gameRegistry = gameRegistry ?? throw new ArgumentNullException(nameof(gameRegistry));
        _appPaths = appPaths ?? throw new ArgumentNullException(nameof(appPaths));
        _environmentDetector = environmentDetector ?? throw new ArgumentNullException(nameof(environmentDetector));
        _registryReader = registryReader ?? WindowsGameRegistryReader.Instance;
        _localAppDataDirectory = string.IsNullOrWhiteSpace(localAppDataDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : localAppDataDirectory;
    }

    public IReadOnlyList<DetectedGameInstallation> DiscoverInstallations(TargetGame game)
    {
        var descriptor = _gameRegistry.GetDescriptor(game);
        var discovered = new List<DetectedGameInstallation>();
        var claimedDataDirs = new HashSet<string>(PathNormalization.PathComparer);

        // Pass 1: Storefront-authoritative sources (GOG game registry keys and Steam appmanifest/VDF).
        // Checking these first prevents a GOG install that also writes the shared Bethesda Softworks
        // registry key from being misclassified as Steam.
        foreach (var spec in descriptor.StoreDiscoverySpecs)
        {
            foreach (var candidateGameDir in EnumerateAuthoritativeGameDirectories(spec))
            {
                TryAddInstallation(game, spec, candidateGameDir, claimedDataDirs, discovered);
            }
        }

        // Pass 2: Shared Bethesda registry fallback (for Steam installs without VDF/appmanifest hits).
        foreach (var spec in descriptor.StoreDiscoverySpecs)
        {
            if (spec.Edition != StoreEdition.Steam)
            {
                continue;
            }

            var registryPath = _registryReader.ReadStringValue(
                RegistryHiveKind.LocalMachine,
                spec.RegistrySubKey,
                spec.RegistryValueName);

            if (!string.IsNullOrWhiteSpace(registryPath))
            {
                TryAddInstallation(game, spec, registryPath, claimedDataDirs, discovered);
            }
        }

        // Preserve descriptor StoreDiscoverySpecs ordering (e.g., Steam before GOG when both exist in distinct folders).
        var specOrder = descriptor.StoreDiscoverySpecs
            .Select(static (spec, index) => (spec.Edition, index))
            .ToDictionary(static x => x.Edition, static x => x.index);
        discovered.Sort((a, b) =>
            specOrder.GetValueOrDefault(a.Edition, int.MaxValue)
                .CompareTo(specOrder.GetValueOrDefault(b.Edition, int.MaxValue)));

        return discovered;
    }

    public ResolvedGameEnvironment ResolveEnvironment(TargetGame game, TargetGameSettings? gameSettings = null)
    {
        var settings = (gameSettings ?? TargetGameSettings.Default).Normalize();
        var detectedInstallations = DiscoverInstallations(game);

        DetectedGameInstallation? selectedInstallation = null;
        string? activeDataDirectory;
        string? activePluginsTxtPath;
        bool isManualDataOverride;

        if (!string.IsNullOrWhiteSpace(settings.CustomDataPath))
        {
            isManualDataOverride = true;
            activeDataDirectory = PathNormalization.TryNormalizeDirectoryPath(settings.CustomDataPath);
            // Clear default Plugins.txt assumption whenever manual Data/ override is active
            // unless Plugins.txt is explicitly overridden.
            activePluginsTxtPath = PathNormalization.TryNormalizeDirectoryPath(settings.CustomPluginsTxtPath);
        }
        else
        {
            isManualDataOverride = false;
            if (settings.SelectedInstallSource is { } preferredEdition)
            {
                selectedInstallation = detectedInstallations.FirstOrDefault(i => i.Edition == preferredEdition);
            }

            selectedInstallation ??= detectedInstallations.Count > 0 ? detectedInstallations[0] : null;
            activeDataDirectory = selectedInstallation?.DataDirectory;
            activePluginsTxtPath = PathNormalization.TryNormalizeDirectoryPath(settings.CustomPluginsTxtPath)
                ?? selectedInstallation?.DefaultPluginsTxtPath;
        }

        var runtimeEnvironment = _environmentDetector.Detect(activeDataDirectory, isManualDataOverride);
        var isUnsafeInstallLocation = _environmentDetector.IsAppInstalledInsideDataDirectory(
            _appPaths.AppBaseDirectory,
            activeDataDirectory);

        string? unsafeWarning = isUnsafeInstallLocation
            ? $"AutoQACNative is running from inside the active Target Game's Data folder ('{activeDataDirectory}'). "
              + @"Move AutoQACNative to an independent tools folder (for example, C:\Tools\AutoQACNative\)."
            : null;

        return new ResolvedGameEnvironment(
            Game: game,
            DetectedInstallations: detectedInstallations,
            SelectedInstallation: selectedInstallation,
            ActiveDataDirectory: activeDataDirectory,
            ActivePluginsTxtPath: activePluginsTxtPath,
            IsManualDataOverride: isManualDataOverride,
            RuntimeEnvironment: runtimeEnvironment,
            IsUnsafeInstallLocation: isUnsafeInstallLocation,
            UnsafeInstallLocationWarning: unsafeWarning);
    }

    private IEnumerable<string> EnumerateAuthoritativeGameDirectories(GameStoreDiscoverySpec spec)
    {
        if (spec.Edition == StoreEdition.Gog)
        {
            var gogPath = _registryReader.ReadStringValue(
                RegistryHiveKind.LocalMachine,
                spec.RegistrySubKey,
                spec.RegistryValueName);

            if (!string.IsNullOrWhiteSpace(gogPath))
            {
                yield return gogPath;
            }

            yield break;
        }

        if (spec.Edition == StoreEdition.Steam)
        {
            foreach (var steamGameDir in FindSteamInstallDirectories(spec.StoreAppId))
            {
                yield return steamGameDir;
            }
        }
    }

    private IEnumerable<string> FindSteamInstallDirectories(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
        {
            yield break;
        }

        var steamRoot = _registryReader.ReadStringValue(RegistryHiveKind.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath")
            ?? _registryReader.ReadStringValue(RegistryHiveKind.CurrentUser, @"SOFTWARE\Valve\Steam", "SteamPath");

        if (string.IsNullOrWhiteSpace(steamRoot))
        {
            yield break;
        }

        var libraryRoots = new HashSet<string>(PathNormalization.PathComparer);
        var normalizedSteamRoot = PathNormalization.TryNormalizeDirectoryPath(steamRoot);
        if (normalizedSteamRoot is not null)
        {
            libraryRoots.Add(normalizedSteamRoot);
        }

        var vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdfPath))
        {
            foreach (var parsedRoot in ReadVdfValues(vdfPath, "path"))
            {
                var normalized = PathNormalization.TryNormalizeDirectoryPath(parsedRoot);
                if (normalized is not null)
                {
                    libraryRoots.Add(normalized);
                }
            }
        }

        var manifestFileName = $"appmanifest_{appId}.acf";
        foreach (var libraryRoot in libraryRoots)
        {
            var manifestPath = Path.Combine(libraryRoot, "steamapps", manifestFileName);
            if (!File.Exists(manifestPath))
            {
                continue;
            }

            var installDirName = ReadVdfValues(manifestPath, "installdir").FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(installDirName))
            {
                yield return Path.Combine(libraryRoot, "steamapps", "common", installDirName);
            }
        }
    }

    private static IEnumerable<string> ReadVdfValues(string filePath, string targetKey)
    {
        string content;
        try
        {
            content = File.ReadAllText(filePath);
        }
        catch (IOException)
        {
            yield break;
        }
        catch (UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (Match match in VdfKeyValueRegex().Matches(content))
        {
            if (match.Groups["key"].Value.Equals(targetKey, StringComparison.OrdinalIgnoreCase))
            {
                var unescaped = match.Groups["value"].Value.Replace(@"\\", @"\", StringComparison.Ordinal);
                if (!string.IsNullOrWhiteSpace(unescaped))
                {
                    yield return unescaped;
                }
            }
        }
    }

    private void TryAddInstallation(
        TargetGame game,
        GameStoreDiscoverySpec spec,
        string rawGameDirectory,
        HashSet<string> claimedDataDirs,
        List<DetectedGameInstallation> discovered)
    {
        var gameDir = PathNormalization.TryNormalizeDirectoryPath(rawGameDirectory);
        if (gameDir is null)
        {
            return;
        }

        var dataDir = PathNormalization.TryNormalizeDirectoryPath(Path.Combine(gameDir, "Data"));
        if (dataDir is null || !Directory.Exists(dataDir) || !claimedDataDirs.Add(dataDir))
        {
            return;
        }

        var defaultPluginsTxt = Path.GetFullPath(
            Path.Combine(_localAppDataDirectory, spec.LocalAppDataFolderName, "Plugins.txt"));

        discovered.Add(new DetectedGameInstallation(
            Game: game,
            Edition: spec.Edition,
            StoreAppId: spec.StoreAppId,
            GameDirectory: gameDir,
            DataDirectory: dataDir,
            DefaultPluginsTxtPath: defaultPluginsTxt));
    }

    [GeneratedRegex("\"\\s*(?<key>[^\"\\r\\n]+?)\\s*\"\\s+\"(?<value>[^\"\\r\\n]+)\"", RegexOptions.Compiled)]
    private static partial Regex VdfKeyValueRegex();
}
