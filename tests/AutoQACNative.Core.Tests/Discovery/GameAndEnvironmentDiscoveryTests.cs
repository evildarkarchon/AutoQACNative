using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Discovery;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Discovery;

public sealed class GameAndEnvironmentDiscoveryTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly string _localAppData;
    private readonly IAppPaths _appPaths;

    public GameAndEnvironmentDiscoveryTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"Discovery_{Guid.NewGuid():N}");
        var appDir = CreateDir("Tools", "AutoQACNative");
        _localAppData = CreateDir("LocalAppData");

        _appPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = Path.Combine(_sandboxRoot, "config"),
            LocalAppDataDirectory = _localAppData,
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    [Fact]
    public void DiscoverInstallations_PairsSteamAndGogEditionsWithMatchingDataAndPluginsTxtPaths()
    {
        var steamGameDir = CreateDir("Steam", "Skyrim Special Edition");
        var steamDataDir = CreateDir("Steam", "Skyrim Special Edition", "Data");
        var gogGameDir = CreateDir("GOG", "Skyrim Special Edition GOG");
        var gogDataDir = CreateDir("GOG", "Skyrim Special Edition GOG", "Data");

        var registryReader = Substitute.For<IGameRegistryReader>();
        registryReader.ReadStringValue(
                RegistryHiveKind.LocalMachine,
                @"SOFTWARE\WOW6432Node\Bethesda Softworks\Skyrim Special Edition",
                "installed path")
            .Returns(steamGameDir);
        registryReader.ReadStringValue(
                RegistryHiveKind.LocalMachine,
                @"SOFTWARE\WOW6432Node\GOG.com\Games\1711230643",
                "path")
            .Returns(gogGameDir);

        var service = CreateDiscoveryService(registryReader, usvfsModule: null);

        var installs = service.DiscoverInstallations(TargetGame.SkyrimSE);

        installs.Count.ShouldBe(2);

        var steam = installs.Single(static i => i.Edition == StoreEdition.Steam);
        steam.GameDirectory.ShouldBe(Path.GetFullPath(steamGameDir));
        steam.DataDirectory.ShouldBe(Path.GetFullPath(steamDataDir));
        steam.DefaultPluginsTxtPath.ShouldBe(Path.GetFullPath(Path.Combine(_localAppData, "Skyrim Special Edition", "Plugins.txt")));

        var gog = installs.Single(static i => i.Edition == StoreEdition.Gog);
        gog.GameDirectory.ShouldBe(Path.GetFullPath(gogGameDir));
        gog.DataDirectory.ShouldBe(Path.GetFullPath(gogDataDir));
        gog.DefaultPluginsTxtPath.ShouldBe(Path.GetFullPath(Path.Combine(_localAppData, "Skyrim Special Edition GOG", "Plugins.txt")));
    }

    [Fact]
    public void DiscoverInstallations_FindsSteamInstallViaLibraryFoldersVdfWhenBethesdaRegistryKeyIsMissing()
    {
        var steamRoot = CreateDir("ProgramFiles", "Steam");
        var steamApps = CreateDir("ProgramFiles", "Steam", "steamapps");
        var extraLibRoot = CreateDir("LibraryD", "SteamLibrary");
        var extraSteamApps = CreateDir("LibraryD", "SteamLibrary", "steamapps");
        var gameDir = CreateDir("LibraryD", "SteamLibrary", "steamapps", "common", "Skyrim Special Edition");
        var dataDir = CreateDir("LibraryD", "SteamLibrary", "steamapps", "common", "Skyrim Special Edition", "Data");

        var escapedExtraLib = extraLibRoot.Replace(@"\", @"\\");
        File.WriteAllText(
            Path.Combine(steamApps, "libraryfolders.vdf"),
            $$"""
            "libraryfolders"
            {
                "0"
                {
                    "path" "{{steamRoot.Replace(@"\", @"\\")}}"
                }
                "1"
                {
                    "path" "{{escapedExtraLib}}"
                }
            }
            """);

        File.WriteAllText(
            Path.Combine(extraSteamApps, "appmanifest_489830.acf"),
            """
            "AppState"
            {
                "appid" "489830"
                "installdir" "Skyrim Special Edition"
            }
            """);

        var registryReader = Substitute.For<IGameRegistryReader>();
        registryReader.ReadStringValue(RegistryHiveKind.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath")
            .Returns(steamRoot);

        var service = CreateDiscoveryService(registryReader, usvfsModule: null);

        var installs = service.DiscoverInstallations(TargetGame.SkyrimSE);

        installs.Count.ShouldBe(1);
        installs[0].Edition.ShouldBe(StoreEdition.Steam);
        installs[0].GameDirectory.ShouldBe(Path.GetFullPath(gameDir));
        installs[0].DataDirectory.ShouldBe(Path.GetFullPath(dataDir));
    }

    [Fact]
    public void ResolveEnvironment_ManualDataOverrideClearsDefaultPluginsTxtUnlessExplicitlyOverridden()
    {
        var steamGameDir = CreateDir("Steam", "Skyrim Special Edition");
        _ = CreateDir("Steam", "Skyrim Special Edition", "Data");
        var manualDataDir = CreateDir("CustomGame", "Data");
        var explicitPluginsTxt = Path.Combine(_sandboxRoot, "CustomProfile", "Plugins.txt");

        var registryReader = Substitute.For<IGameRegistryReader>();
        registryReader.ReadStringValue(
                RegistryHiveKind.LocalMachine,
                @"SOFTWARE\WOW6432Node\Bethesda Softworks\Skyrim Special Edition",
                "installed path")
            .Returns(steamGameDir);

        var service = CreateDiscoveryService(registryReader, usvfsModule: null);

        var withoutPluginsOverride = service.ResolveEnvironment(
            TargetGame.SkyrimSE,
            new TargetGameSettings { CustomDataPath = manualDataDir });

        withoutPluginsOverride.IsManualDataOverride.ShouldBeTrue();
        withoutPluginsOverride.ActiveDataDirectory.ShouldBe(Path.GetFullPath(manualDataDir));
        withoutPluginsOverride.ActivePluginsTxtPath.ShouldBeNull();
        withoutPluginsOverride.RuntimeEnvironment.Kind.ShouldBe(RuntimeEnvironmentKind.ManualOverride);

        var withPluginsOverride = service.ResolveEnvironment(
            TargetGame.SkyrimSE,
            new TargetGameSettings
            {
                CustomDataPath = manualDataDir,
                CustomPluginsTxtPath = explicitPluginsTxt
            });

        withPluginsOverride.IsManualDataOverride.ShouldBeTrue();
        withPluginsOverride.ActiveDataDirectory.ShouldBe(Path.GetFullPath(manualDataDir));
        withPluginsOverride.ActivePluginsTxtPath.ShouldBe(Path.GetFullPath(explicitPluginsTxt));
        withPluginsOverride.RuntimeEnvironment.Kind.ShouldBe(RuntimeEnvironmentKind.ManualOverride);
    }

    [Fact]
    public void Detect_VortexDeployedChecksMarkerExistenceWithoutParsingJson()
    {
        var dataDir = CreateDir("Game", "Data");
        var markerPath = Path.Combine(dataDir, "vortex.deployment.json");
        File.WriteAllText(markerPath, "{ intentionally invalid json that must never be parsed");

        var usvfsProbe = Substitute.For<IUsvfsModuleProbe>();
        usvfsProbe.FindLoadedUsvfsModule().Returns((string?)null);

        var detector = new RuntimeEnvironmentDetector(usvfsProbe);

        var info = detector.Detect(dataDir, isManualDataOverride: false);

        info.Kind.ShouldBe(RuntimeEnvironmentKind.VortexDeployed);
        info.DisplayLabel.ShouldBe("Vortex Deployed");
        info.VortexDeploymentMarkerPath.ShouldBe(Path.GetFullPath(markerPath));
    }

    [Fact]
    public void Detect_FollowsStrictPrecedenceUsvfsOverManualOverrideOverVortexOverNative()
    {
        var dataDir = CreateDir("Game", "Data");
        File.WriteAllText(Path.Combine(dataDir, "vortex.deployment.json"), "{}");

        // 1. USVFS wins over manual override and Vortex marker.
        var usvfsProbe = Substitute.For<IUsvfsModuleProbe>();
        usvfsProbe.FindLoadedUsvfsModule().Returns("usvfs_x64.dll");
        var usvfsDetector = new RuntimeEnvironmentDetector(usvfsProbe);

        var usvfsResult = usvfsDetector.Detect(dataDir, isManualDataOverride: true);
        usvfsResult.Kind.ShouldBe(RuntimeEnvironmentKind.Mo2Usvfs);
        usvfsResult.DisplayLabel.ShouldBe("MO2 USVFS");
        usvfsResult.LoadedUsvfsModule.ShouldBe("usvfs_x64.dll");

        // 2. Manual Override wins over Vortex marker when USVFS is absent.
        var noUsvfsProbe = Substitute.For<IUsvfsModuleProbe>();
        noUsvfsProbe.FindLoadedUsvfsModule().Returns((string?)null);
        var detector = new RuntimeEnvironmentDetector(noUsvfsProbe);

        var manualResult = detector.Detect(dataDir, isManualDataOverride: true);
        manualResult.Kind.ShouldBe(RuntimeEnvironmentKind.ManualOverride);
        manualResult.DisplayLabel.ShouldBe("Manual Override");

        // 3. Native / Direct when no USVFS, no manual override, and no Vortex marker.
        var cleanDataDir = CreateDir("CleanGame", "Data");
        var nativeResult = detector.Detect(cleanDataDir, isManualDataOverride: false);
        nativeResult.Kind.ShouldBe(RuntimeEnvironmentKind.NativeDirect);
        nativeResult.DisplayLabel.ShouldBe("Native / Direct");
    }

    [Fact]
    public void IsAppInstalledInsideDataDirectory_FlagsExactOrNestedAppBaseButIgnoresSiblingPrefixes()
    {
        var dataDir = CreateDir("Game", "Data");
        var nestedAppDir = CreateDir("Game", "Data", "AutoQACNative");
        var siblingPrefixDir = CreateDir("Game", "Data2", "AutoQACNative");
        var safeToolsDir = CreateDir("Tools", "SafeAutoQAC");

        var noUsvfsProbe = Substitute.For<IUsvfsModuleProbe>();
        var detector = new RuntimeEnvironmentDetector(noUsvfsProbe);

        detector.IsAppInstalledInsideDataDirectory(dataDir, dataDir).ShouldBeTrue();
        detector.IsAppInstalledInsideDataDirectory(nestedAppDir, dataDir).ShouldBeTrue();
        detector.IsAppInstalledInsideDataDirectory(siblingPrefixDir, dataDir).ShouldBeFalse();
        detector.IsAppInstalledInsideDataDirectory(safeToolsDir, dataDir).ShouldBeFalse();
        detector.IsAppInstalledInsideDataDirectory(safeToolsDir, activeDataDirectory: null).ShouldBeFalse();
    }

    [Fact]
    public void ResolveEnvironment_SurfacesUnsafeInstallWarningWhenAppResidesInsideActiveDataDirectory()
    {
        var dataDir = CreateDir("Game", "Data");
        var nestedAppDir = CreateDir("Game", "Data", "AutoQACNative");
        var unsafePaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = nestedAppDir,
            CliConfigDir = Path.Combine(_sandboxRoot, "unsafe-config"),
            LocalAppDataDirectory = _localAppData,
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });

        var registryReader = Substitute.For<IGameRegistryReader>();
        var service = CreateDiscoveryService(registryReader, usvfsModule: null, pathsOverride: unsafePaths);

        var resolved = service.ResolveEnvironment(
            TargetGame.SkyrimSE,
            new TargetGameSettings { CustomDataPath = dataDir });

        resolved.IsUnsafeInstallLocation.ShouldBeTrue();
        resolved.UnsafeInstallLocationWarning.ShouldNotBeNullOrWhiteSpace();
        resolved.UnsafeInstallLocationWarning.ShouldContain("Data");
    }

    [Fact]
    public void ResolveEnvironment_HonorsSelectedStoreEditionAndDeduplicatesRegistryPlusSteamVdf()
    {
        var steamRoot = CreateDir("ProgramFiles", "Steam");
        var steamApps = CreateDir("ProgramFiles", "Steam", "steamapps");
        var steamGameDir = CreateDir("ProgramFiles", "Steam", "steamapps", "common", "Skyrim Special Edition");
        _ = CreateDir("ProgramFiles", "Steam", "steamapps", "common", "Skyrim Special Edition", "Data");
        var gogGameDir = CreateDir("GOG", "Skyrim Special Edition GOG");
        var gogDataDir = CreateDir("GOG", "Skyrim Special Edition GOG", "Data");

        File.WriteAllText(
            Path.Combine(steamApps, "appmanifest_489830.acf"),
            """
            "AppState"
            {
                "appid" "489830"
                "installdir" "Skyrim Special Edition"
            }
            """);

        var registryReader = Substitute.For<IGameRegistryReader>();
        registryReader.ReadStringValue(
                RegistryHiveKind.LocalMachine,
                @"SOFTWARE\WOW6432Node\Bethesda Softworks\Skyrim Special Edition",
                "installed path")
            .Returns(steamGameDir);
        registryReader.ReadStringValue(RegistryHiveKind.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath")
            .Returns(steamRoot);
        registryReader.ReadStringValue(
                RegistryHiveKind.LocalMachine,
                @"SOFTWARE\WOW6432Node\GOG.com\Games\1711230643",
                "path")
            .Returns(gogGameDir);

        var service = CreateDiscoveryService(registryReader, usvfsModule: null);

        var resolved = service.ResolveEnvironment(
            TargetGame.SkyrimSE,
            new TargetGameSettings { SelectedInstallSource = StoreEdition.Gog });

        resolved.DetectedInstallations.Count.ShouldBe(2);
        resolved.SelectedInstallation.ShouldNotBeNull();
        resolved.SelectedInstallation.Edition.ShouldBe(StoreEdition.Gog);
        resolved.ActiveDataDirectory.ShouldBe(Path.GetFullPath(gogDataDir));
        resolved.ActivePluginsTxtPath.ShouldBe(Path.GetFullPath(Path.Combine(_localAppData, "Skyrim Special Edition GOG", "Plugins.txt")));
    }

    [Fact]
    public void DiscoverInstallations_WhenGogAlsoWritesBethesdaRegistryKey_ClassifiesOnceAsGogWithGogPluginsTxt()
    {
        var gogGameDir = CreateDir("GOG", "Skyrim Special Edition GOG");
        var gogDataDir = CreateDir("GOG", "Skyrim Special Edition GOG", "Data");

        var registryReader = Substitute.For<IGameRegistryReader>();
        registryReader.ReadStringValue(
                RegistryHiveKind.LocalMachine,
                @"SOFTWARE\WOW6432Node\Bethesda Softworks\Skyrim Special Edition",
                "installed path")
            .Returns(gogGameDir);
        registryReader.ReadStringValue(
                RegistryHiveKind.LocalMachine,
                @"SOFTWARE\WOW6432Node\GOG.com\Games\1711230643",
                "path")
            .Returns(gogGameDir);

        var service = CreateDiscoveryService(registryReader, usvfsModule: null);

        var installs = service.DiscoverInstallations(TargetGame.SkyrimSE);

        installs.Count.ShouldBe(1);
        installs[0].Edition.ShouldBe(StoreEdition.Gog);
        installs[0].DataDirectory.ShouldBe(Path.GetFullPath(gogDataDir));
        installs[0].DefaultPluginsTxtPath.ShouldBe(
            Path.GetFullPath(Path.Combine(_localAppData, "Skyrim Special Edition GOG", "Plugins.txt")));

        var resolved = service.ResolveEnvironment(TargetGame.SkyrimSE);
        resolved.SelectedInstallation.ShouldNotBeNull();
        resolved.SelectedInstallation.Edition.ShouldBe(StoreEdition.Gog);
        resolved.ActivePluginsTxtPath.ShouldBe(
            Path.GetFullPath(Path.Combine(_localAppData, "Skyrim Special Edition GOG", "Plugins.txt")));
    }

    private GameDiscoveryService CreateDiscoveryService(
        IGameRegistryReader registryReader,
        string? usvfsModule,
        IAppPaths? pathsOverride = null)
    {
        var skyrimDescriptor = CreateSkyrimDescriptor();
        var gameRegistry = Substitute.For<IGameRegistry>();
        gameRegistry.GetDescriptor(TargetGame.SkyrimSE).Returns(skyrimDescriptor);
        var usvfsProbe = Substitute.For<IUsvfsModuleProbe>();
        usvfsProbe.FindLoadedUsvfsModule().Returns(usvfsModule);
        var envDetector = new RuntimeEnvironmentDetector(usvfsProbe);

        return new GameDiscoveryService(
            gameRegistry,
            pathsOverride ?? _appPaths,
            envDetector,
            registryReader,
            localAppDataDirectory: _localAppData);
    }

    private static ITargetGameDescriptor CreateSkyrimDescriptor()
    {
        var descriptor = Substitute.For<ITargetGameDescriptor>();
        var master = PluginKey.Parse("Skyrim.esm");
        descriptor.Game.Returns(TargetGame.SkyrimSE);
        descriptor.DisplayName.Returns("Skyrim Special Edition / AE");
        descriptor.GameMasterPlugin.Returns(master);
        descriptor.HardBlockedMasters.Returns([master]);
        descriptor.OfficialImplicitMasters.Returns([master]);
        descriptor.CreationClubFileName.Returns("Skyrim.ccc");
        descriptor.BundledSkipListPlugins.Returns(Array.Empty<PluginKey>());
        descriptor.LootCoordinates.Returns(new LootGameCoordinates("skyrimse", "v0.29", "assets/loot/v0.29/skyrimse/masterlist.yaml", "Skyrim Special Edition"));
        descriptor.OnamPolicy.Returns(OnamPolicy.EsmAndEslOnly);
        descriptor.StoreDiscoverySpecs.Returns(
        [
            new GameStoreDiscoverySpec(
                StoreEdition.Steam,
                StoreAppId: "489830",
                RegistrySubKey: @"SOFTWARE\WOW6432Node\Bethesda Softworks\Skyrim Special Edition",
                RegistryValueName: "installed path",
                LocalAppDataFolderName: "Skyrim Special Edition"),
            new GameStoreDiscoverySpec(
                StoreEdition.Gog,
                StoreAppId: "1711230643",
                RegistrySubKey: @"SOFTWARE\WOW6432Node\GOG.com\Games\1711230643",
                RegistryValueName: "path",
                LocalAppDataFolderName: "Skyrim Special Edition GOG")
        ]);
        return descriptor;
    }

    private string CreateDir(params string[] segments)
    {
        var path = Path.Combine([_sandboxRoot, .. segments]);
        Directory.CreateDirectory(path);
        return path;
    }
}
