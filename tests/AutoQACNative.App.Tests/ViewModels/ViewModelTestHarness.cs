using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Loot;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using AutoQACNative.Core.SkipList;
using NSubstitute;

namespace AutoQACNative.App.Tests.ViewModels;

internal sealed class InMemorySettingsService : ISettingsService
{
    public InMemorySettingsService(
        AppSettings? initialSettings = null,
        SettingsLoadWarning? loadWarning = null)
    {
        Current = (initialSettings ?? AppSettings.Default).Normalize();
        LastLoadWarning = loadWarning;
    }

    public AppSettings Current { get; private set; }

    public SettingsLoadWarning? LastLoadWarning { get; set; }

    public int UpdateCallCount { get; private set; }

    public event EventHandler<AppSettings>? SettingsChanged;

    public Task<SettingsLoadResult> LoadAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(new SettingsLoadResult(Current, LastLoadWarning));

    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        Current = settings.Normalize();
        SettingsChanged?.Invoke(this, Current);
        return Task.CompletedTask;
    }

    public Task<AppSettings> UpdateAsync(
        Func<AppSettings, AppSettings> updater,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updater);
        UpdateCallCount++;
        Current = updater(Current).Normalize();
        SettingsChanged?.Invoke(this, Current);
        return Task.FromResult(Current);
    }
}

internal sealed class FakeTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow;

    public FakeTimeProvider(DateTimeOffset utcNow)
    {
        _utcNow = utcNow;
    }

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan delta) => _utcNow += delta;
}

internal static class ViewModelTestHarness
{
    public static ITargetGameDescriptor CreateDescriptor(TargetGame game)
    {
        var descriptor = Substitute.For<ITargetGameDescriptor>();
        descriptor.Game.Returns(game);

        if (game == TargetGame.SkyrimSE)
        {
            descriptor.DisplayName.Returns("Skyrim SE/AE");
            descriptor.GameMasterPlugin.Returns(PluginKey.Parse("Skyrim.esm"));
            descriptor.HardBlockedMasters.Returns([PluginKey.Parse("Skyrim.esm")]);
            descriptor.BundledSkipListPlugins.Returns([PluginKey.Parse("Unofficial Skyrim Special Edition Patch.esp")]);
            descriptor.LootCoordinates.Returns(new LootGameCoordinates(
                RepositoryName: "skyrimse",
                MasterlistBranch: "v0.29",
                BundledRelativePath: @"assets\loot\v0.29\skyrimse\masterlist.yaml",
                LootAppDataFolderName: "Skyrim Special Edition"));
        }
        else
        {
            descriptor.DisplayName.Returns("Fallout 4");
            descriptor.GameMasterPlugin.Returns(PluginKey.Parse("Fallout4.esm"));
            descriptor.HardBlockedMasters.Returns([PluginKey.Parse("Fallout4.esm")]);
            descriptor.BundledSkipListPlugins.Returns([PluginKey.Parse("Unofficial Fallout 4 Patch.esp")]);
            descriptor.LootCoordinates.Returns(new LootGameCoordinates(
                RepositoryName: "fallout4",
                MasterlistBranch: "v0.29",
                BundledRelativePath: @"assets\loot\v0.29\fallout4\masterlist.yaml",
                LootAppDataFolderName: "Fallout4"));
        }

        return descriptor;
    }

    public static IGameRegistry CreateGameRegistry(
        out ITargetGameDescriptor skyrim,
        out ITargetGameDescriptor fallout4)
    {
        skyrim = CreateDescriptor(TargetGame.SkyrimSE);
        fallout4 = CreateDescriptor(TargetGame.Fallout4);

        var registry = Substitute.For<IGameRegistry>();
        registry.SupportedGames.Returns([TargetGame.SkyrimSE, TargetGame.Fallout4]);
        registry.Descriptors.Returns([skyrim, fallout4]);
        registry.GetDescriptor(TargetGame.SkyrimSE).Returns(skyrim);
        registry.GetDescriptor(TargetGame.Fallout4).Returns(fallout4);

        registry.TryGetDescriptor(TargetGame.SkyrimSE, out Arg.Any<ITargetGameDescriptor?>())
            .Returns(call =>
            {
                call[1] = CreateDescriptor(TargetGame.SkyrimSE);
                return true;
            });
        registry.TryGetDescriptor(TargetGame.Fallout4, out Arg.Any<ITargetGameDescriptor?>())
            .Returns(call =>
            {
                call[1] = CreateDescriptor(TargetGame.Fallout4);
                return true;
            });

        // Return exact instances created above so ReferenceEquals holds in ComboBox selection tests.
        var skyrimRef = skyrim;
        var fallout4Ref = fallout4;
        registry.TryGetDescriptor(TargetGame.SkyrimSE, out Arg.Any<ITargetGameDescriptor?>())
            .Returns(call =>
            {
                call[1] = skyrimRef;
                return true;
            });
        registry.TryGetDescriptor(TargetGame.Fallout4, out Arg.Any<ITargetGameDescriptor?>())
            .Returns(call =>
            {
                call[1] = fallout4Ref;
                return true;
            });

        return registry;
    }

    public static ResolvedGameEnvironment CreateEnvironment(
        TargetGame game,
        RuntimeEnvironmentKind envKind = RuntimeEnvironmentKind.NativeDirect,
        string? dataDirectory = @"C:\Games\SkyrimSE\Data",
        bool isManualOverride = false,
        bool isUnsafeInstallLocation = false,
        string? unsafeInstallWarning = null,
        IReadOnlyList<DetectedGameInstallation>? detectedInstalls = null)
    {
        var installs = detectedInstalls ??
        [
            new DetectedGameInstallation(
                game,
                StoreEdition.Steam,
                StoreAppId: game == TargetGame.SkyrimSE ? "489830" : "377160",
                GameDirectory: @"C:\Games\SkyrimSE",
                DataDirectory: dataDirectory ?? @"C:\Games\SkyrimSE\Data",
                DefaultPluginsTxtPath: @"C:\Users\Test\AppData\Local\Skyrim Special Edition\Plugins.txt"),
            new DetectedGameInstallation(
                game,
                StoreEdition.Gog,
                StoreAppId: "1711230643",
                GameDirectory: @"D:\GOG\SkyrimSE",
                DataDirectory: @"D:\GOG\SkyrimSE\Data",
                DefaultPluginsTxtPath: @"C:\Users\Test\AppData\Local\Skyrim Special Edition GOG\Plugins.txt")
        ];

        var selected = isManualOverride ? null : installs.FirstOrDefault();
        var badgeLabel = envKind switch
        {
            RuntimeEnvironmentKind.Mo2Usvfs => "MO2 USVFS",
            RuntimeEnvironmentKind.VortexDeployed => "Vortex Deployed",
            RuntimeEnvironmentKind.ManualOverride => "Manual Override",
            _ => "Native"
        };

        return new ResolvedGameEnvironment(
            Game: game,
            DetectedInstallations: installs,
            SelectedInstallation: selected,
            ActiveDataDirectory: dataDirectory,
            ActivePluginsTxtPath: selected?.DefaultPluginsTxtPath,
            IsManualDataOverride: isManualOverride,
            RuntimeEnvironment: new RuntimeEnvironmentInfo(envKind, badgeLabel),
            IsUnsafeInstallLocation: isUnsafeInstallLocation,
            UnsafeInstallLocationWarning: unsafeInstallWarning);
    }

    public static async Task<LootMetadataSnapshot> CreateRealLootSnapshotAsync(
        string sandboxRoot,
        TargetGame game,
        string? masterlistYaml = "plugins: []\n",
        string? customUserlistYaml = null,
        bool makeUnavailable = false)
    {
        var appDir = Path.Combine(sandboxRoot, $"app_{Guid.NewGuid():N}");
        var configDir = Path.Combine(sandboxRoot, $"cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(configDir);

        var paths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = configDir,
            LocalAppDataDirectory = Path.Combine(sandboxRoot, "local"),
            TempDirectory = Path.Combine(sandboxRoot, "temp")
        });

        var registry = CreateGameRegistry(out _, out _);
        var coords = registry.GetDescriptor(game).LootCoordinates;

        if (!makeUnavailable && masterlistYaml is not null)
        {
            var bundledPath = paths.GetBundledAssetPath(coords.BundledRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(bundledPath)!);
            await File.WriteAllTextAsync(bundledPath, masterlistYaml);
        }

        string? userlistPath = null;
        if (customUserlistYaml is not null)
        {
            userlistPath = Path.Combine(configDir, "userlist.yaml");
            await File.WriteAllTextAsync(userlistPath, customUserlistYaml);
        }

        var skipList = new SkipListService(paths, registry);
        var httpClient = Substitute.For<ILootMasterlistHttpClient>();
        var externalPaths = Substitute.For<ILootExternalPathsProvider>();

        var service = new LootMetadataService(
            paths,
            registry,
            skipList,
            new LootYamlParser(),
            new PluginCrc32Hasher(),
            httpClient,
            externalPaths);

        return await service.LoadAsync(
            game,
            new LootLoadOptions
            {
                CustomUserlistPath = userlistPath,
                EnableUserlist = customUserlistYaml is not null
            });
    }
}
