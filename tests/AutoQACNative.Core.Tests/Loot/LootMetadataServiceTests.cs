using System.Text;
using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Loot;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using AutoQACNative.Core.SkipList;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Loot;

public sealed class LootMetadataServiceTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly string _appBaseDir;
    private readonly string _lootLocalAppDataDir;
    private readonly string _vortexAppDataDir;
    private readonly ServiceProvider _provider;
    private readonly IAppPaths _appPaths;
    private readonly IGameRegistry _gameRegistry;
    private readonly SkipListService _skipListService;
    private readonly LootYamlParser _yamlParser = new();
    private readonly PluginCrc32Hasher _crc32Hasher = new();
    private readonly ILootMasterlistHttpClient _httpClient = Substitute.For<ILootMasterlistHttpClient>();
    private readonly ILootExternalPathsProvider _externalPaths = Substitute.For<ILootExternalPathsProvider>();
    private readonly MutableTimeProvider _timeProvider = new(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));

    public LootMetadataServiceTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"LootSvc_{Guid.NewGuid():N}");
        _appBaseDir = Path.Combine(_sandboxRoot, "app");
        _lootLocalAppDataDir = Path.Combine(_sandboxRoot, "external-loot");
        _vortexAppDataDir = Path.Combine(_sandboxRoot, "external-vortex");
        Directory.CreateDirectory(_appBaseDir);

        _appPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = _appBaseDir,
            CliConfigDir = Path.Combine(_sandboxRoot, "config"),
            LocalAppDataDirectory = Path.Combine(_sandboxRoot, "localappdata"),
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });

        _externalPaths.GetLootLocalAppDataDirectory().Returns(_lootLocalAppDataDir);
        _externalPaths.GetVortexAppDataDirectory().Returns(_vortexAppDataDir);

        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddSingleton(CreateDescriptor(
            TargetGame.SkyrimSE,
            gameMaster: "Skyrim.esm",
            bundledSkipList: Array.Empty<string>(),
            repoName: "skyrimse",
            lootFolderName: "Skyrim Special Edition"));
        services.AddSingleton(CreateDescriptor(
            TargetGame.Fallout4,
            gameMaster: "Fallout4.esm",
            bundledSkipList:
            [
                "DLCRobot.esm",
                "DLCworkshop01.esm",
                "DLCCoast.esm",
                "DLCworkshop02.esm",
                "DLCworkshop03.esm",
                "DLCNukaWorld.esm",
                "DLCUltraHighResolution.esm"
            ],
            repoName: "fallout4",
            lootFolderName: "Fallout4"));

        _provider = services.BuildServiceProvider();
        _gameRegistry = _provider.GetRequiredService<IGameRegistry>();
        _skipListService = new SkipListService(_appPaths, _gameRegistry, timeProvider: _timeProvider);
    }

    public void Dispose()
    {
        _skipListService.Dispose();
        _provider.Dispose();
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    private LootMetadataService CreateService(
        ISettingsService? settingsService = null,
        IPluginCrc32Hasher? crcHasher = null,
        TimeSpan? throttleInterval = null)
        => new(
            _appPaths,
            _gameRegistry,
            _skipListService,
            _yamlParser,
            crcHasher ?? _crc32Hasher,
            _httpClient,
            _externalPaths,
            settingsService: settingsService,
            logger: null,
            timeProvider: _timeProvider,
            refreshThrottleInterval: throttleInterval);

    [Fact]
    public async Task DiscoveryChain_SelectsTier1CacheThenTier2LootSettingsTomlAndVortexThenTier3BundledThenTier4Unknown()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();

        // Tier 4: Nothing exists anywhere -> graceful Unavailable fallback (never throws).
        var tier4 = await service.LoadAsync(TargetGame.SkyrimSE, cancellationToken: ct);
        tier4.MasterlistSource.Kind.ShouldBe(LootMasterlistSourceKind.Unavailable);
        tier4.HasAnyMetadata.ShouldBeFalse();
        var tier4Eval = service.Classify(tier4, PluginKey.Parse("Update.esm"), 0x17AB5E20u);
        tier4Eval.Status.ShouldBe(LootCleaningStatus.Unknown);
        tier4Eval.UnknownReason.ShouldBe(LootUnknownReason.MetadataUnavailable);

        // Tier 3: Copy bundled masterlist + snapshots.json under AppBaseDirectory.
        await SeedBundledAssetAsync(
            "skyrimse",
            CreateSimpleMasterlistYaml("BundledOnly.esp", 0x33333333u, itm: 3),
            commitSha: "8374f45853188f9fcb2e45c5059ac93386ec5466");

        var tier3 = await service.LoadAsync(TargetGame.SkyrimSE, cancellationToken: ct);
        tier3.MasterlistSource.Kind.ShouldBe(LootMasterlistSourceKind.BundledSnapshot);
        tier3.MasterlistSource.BundledCommitSha.ShouldBe("8374f45853188f9fcb2e45c5059ac93386ec5466");
        service.Classify(tier3, PluginKey.Parse("BundledOnly.esp"), 0x33333333u)
            .Status.ShouldBe(LootCleaningStatus.KnownDirty);

        // Tier 2b: Local Vortex masterlist takes priority over bundled snapshot.
        var vortexMasterlist = Path.Combine(_vortexAppDataDir, "skyrimse", "masterlist", "masterlist.yaml");
        await WriteFileAsync(vortexMasterlist, CreateSimpleMasterlistYaml("VortexOnly.esp", 0x22222222u, itm: 2));

        var tier2b = await service.LoadAsync(TargetGame.SkyrimSE, cancellationToken: ct);
        tier2b.MasterlistSource.Kind.ShouldBe(LootMasterlistSourceKind.LocalVortex);
        tier2b.MasterlistSource.FilePath.ShouldBe(vortexMasterlist);
        tier2b.MasterlistSource.Branch.ShouldBeNull();
        var vortexEval = service.Classify(tier2b, PluginKey.Parse("VortexOnly.esp"), 0x22222222u);
        vortexEval.Status.ShouldBe(LootCleaningStatus.KnownDirty);
        vortexEval.HasOtherVersionEntries.ShouldBeFalse();

        // Tier 2a: Local standalone LOOT with settings.toml custom game folder matched by install path beats Vortex.
        var customInstallPath = Path.Combine(_sandboxRoot, "Games", "SkyrimSE_Custom");
        var customLootMasterlist = Path.Combine(_lootLocalAppDataDir, "games", "CustomSSE", "masterlist.yaml");
        await WriteFileAsync(customLootMasterlist, CreateSimpleMasterlistYaml("LocalLootOnly.esp", 0x20202020u, itm: 4));
        await WriteFileAsync(
            Path.Combine(_lootLocalAppDataDir, "settings.toml"),
            $"""
            [[games]]
            type = "Skyrim Special Edition"
            name = "Skyrim Special Edition"
            folder = "CustomSSE"
            path = '{customInstallPath}'
            """);

        var tier2a = await service.LoadAsync(
            TargetGame.SkyrimSE,
            new LootLoadOptions { GameInstallPath = customInstallPath },
            ct);
        tier2a.MasterlistSource.Kind.ShouldBe(LootMasterlistSourceKind.LocalLootDesktop);
        tier2a.MasterlistSource.FilePath.ShouldBe(customLootMasterlist);
        service.Classify(tier2a, PluginKey.Parse("LocalLootOnly.esp"), 0x20202020u)
            .Status.ShouldBe(LootCleaningStatus.KnownDirty);

        // Tier 1: AutoQACNative cached HTTPS masterlist beats local LOOT, Vortex, and bundled.
        var cachedMasterlist = Path.Combine(_appPaths.LootCacheDirectory, "v0.29", "skyrimse", "masterlist.yaml");
        await WriteFileAsync(cachedMasterlist, CreateSimpleMasterlistYaml("CachedOnly.esp", 0x11111111u, itm: 1));

        var tier1 = await service.LoadAsync(TargetGame.SkyrimSE, cancellationToken: ct);
        tier1.MasterlistSource.Kind.ShouldBe(LootMasterlistSourceKind.CachedHttps);
        tier1.MasterlistSource.FilePath.ShouldBe(cachedMasterlist);
        service.Classify(tier1, PluginKey.Parse("CachedOnly.esp"), 0x11111111u)
            .Status.ShouldBe(LootCleaningStatus.KnownDirty);

        // Fail-open cascade: Corrupt Tier 1 cache falls down cleanly to Tier 2a with a diagnostic warning!
        await WriteFileAsync(cachedMasterlist, "plugins:\n  - name: [broken yaml");
        var cascaded = await service.LoadAsync(
            TargetGame.SkyrimSE,
            new LootLoadOptions { GameInstallPath = customInstallPath },
            ct);
        cascaded.MasterlistSource.Kind.ShouldBe(LootMasterlistSourceKind.LocalLootDesktop);
        cascaded.Warnings.ShouldContain(static w => w.Code == "LOOT_MASTERLIST_FALLBACK");
    }

    [Fact]
    public async Task RefreshMasterlistAsync_Handles200Update304NotModifiedThrottlingOfflineModeAndRejectsCorruptPayload()
    {
        var ct = TestContext.Current.CancellationToken;
        var expectedUri = new Uri("https://raw.githubusercontent.com/loot/skyrimse/v0.29/masterlist.yaml");
        var v1Yaml = CreateSimpleMasterlistYaml("FreshMod.esp", 0xAAAAAAAAu, itm: 12);
        var v2Yaml = CreateSimpleMasterlistYaml("FreshMod.esp", 0xBBBBBBBBu, itm: 24);

        var settingsService = Substitute.For<ISettingsService>();
        settingsService.Current.Returns(AppSettings.Default with { LootAutoCheckOnLaunch = true });

        var service = CreateService(settingsService: settingsService, throttleInterval: TimeSpan.FromHours(6));

        // 1. Initial 200 OK caches masterlist and stores ETag.
        _httpClient.FetchMasterlistAsync(expectedUri, null, ct)
            .Returns(new LootHttpFetchResponse(200, v1Yaml, ETag: "\"sha-v1\""));

        var initial = await service.RefreshMasterlistAsync(TargetGame.SkyrimSE, force: true, cancellationToken: ct);
        initial.Outcome.ShouldBe(LootRefreshOutcome.Updated);
        initial.ETag.ShouldBe("\"sha-v1\"");
        initial.Snapshot.ShouldNotBeNull();
        initial.Snapshot.MasterlistSource.Kind.ShouldBe(LootMasterlistSourceKind.CachedHttps);
        initial.Snapshot.MasterlistSource.ETag.ShouldBe("\"sha-v1\"");
        service.Classify(initial.Snapshot, PluginKey.Parse("FreshMod.esp"), 0xAAAAAAAAu)
            .Status.ShouldBe(LootCleaningStatus.KnownDirty);

        // 2. Non-forced refresh within throttle window skips HTTP call.
        _timeProvider.CurrentUtc = _timeProvider.CurrentUtc.AddHours(1);
        var throttled = await service.RefreshMasterlistAsync(TargetGame.SkyrimSE, force: false, cancellationToken: ct);
        throttled.Outcome.ShouldBe(LootRefreshOutcome.SkippedThrottled);

        // 3. After throttle expires, sends If-None-Match and handles 304 Not Modified without altering cached file.
        _timeProvider.CurrentUtc = _timeProvider.CurrentUtc.AddHours(7);
        _httpClient.FetchMasterlistAsync(expectedUri, "\"sha-v1\"", ct)
            .Returns(new LootHttpFetchResponse(304, Content: null, ETag: "\"sha-v1\""));

        var notModified = await service.RefreshMasterlistAsync(TargetGame.SkyrimSE, force: false, cancellationToken: ct);
        notModified.Outcome.ShouldBe(LootRefreshOutcome.NotModified);
        notModified.ETag.ShouldBe("\"sha-v1\"");
        notModified.Snapshot.ShouldNotBeNull();
        service.Classify(notModified.Snapshot, PluginKey.Parse("FreshMod.esp"), 0xAAAAAAAAu)
            .Status.ShouldBe(LootCleaningStatus.KnownDirty);

        // 4. Corrupt 200 payload is rejected BEFORE touching cached masterlist on disk.
        _httpClient.FetchMasterlistAsync(expectedUri, "\"sha-v1\"", ct)
            .Returns(new LootHttpFetchResponse(200, Content: "<html>not yaml: [broken", ETag: "\"sha-bad\""));

        var badPayload = await service.RefreshMasterlistAsync(TargetGame.SkyrimSE, force: true, cancellationToken: ct);
        badPayload.Outcome.ShouldBe(LootRefreshOutcome.Failed);
        badPayload.Warning.ShouldNotBeNull();

        var reloadedAfterBad = await service.LoadAsync(TargetGame.SkyrimSE, cancellationToken: ct);
        reloadedAfterBad.MasterlistSource.ETag.ShouldBe("\"sha-v1\"");
        service.Classify(reloadedAfterBad, PluginKey.Parse("FreshMod.esp"), 0xAAAAAAAAu)
            .Status.ShouldBe(LootCleaningStatus.KnownDirty);

        // 5. Valid 200 update replaces cache atomically with new ETag.
        _httpClient.FetchMasterlistAsync(expectedUri, "\"sha-v1\"", ct)
            .Returns(new LootHttpFetchResponse(200, Content: v2Yaml, ETag: "\"sha-v2\""));

        var updated = await service.RefreshMasterlistAsync(TargetGame.SkyrimSE, force: true, cancellationToken: ct);
        updated.Outcome.ShouldBe(LootRefreshOutcome.Updated);
        updated.ETag.ShouldBe("\"sha-v2\"");
        updated.Snapshot.ShouldNotBeNull();
        service.Classify(updated.Snapshot, PluginKey.Parse("FreshMod.esp"), 0xBBBBBBBBu)
            .MatchedDirtyEntry!.ItmCount.ShouldBe(24u);

        // 6. Offline mode setting skips non-forced background refresh cleanly.
        settingsService.Current.Returns(AppSettings.Default with { LootAutoCheckOnLaunch = false });
        _timeProvider.CurrentUtc = _timeProvider.CurrentUtc.AddDays(2);
        var offline = await service.RefreshMasterlistAsync(TargetGame.SkyrimSE, force: false, cancellationToken: ct);
        offline.Outcome.ShouldBe(LootRefreshOutcome.SkippedOfflineMode);

        // 7. Network failure fails open with diagnostic warning and never throws.
        _httpClient.FetchMasterlistAsync(expectedUri, "\"sha-v2\"", ct)
            .Returns(new LootHttpFetchResponse(0, ErrorMessage: "Network unreachable"));
        var networkFailed = await service.RefreshMasterlistAsync(TargetGame.SkyrimSE, force: true, cancellationToken: ct);
        networkFailed.Outcome.ShouldBe(LootRefreshOutcome.Failed);
        networkFailed.Warning.ShouldNotBeNull();
    }

    [Fact]
    public async Task UserlistOverlay_EnforcesSingleSourcePriorityUserlistWinsConflictsAndFailsOpenWhenMalformed()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();

        // Seed masterlist with:
        // - ConflictMod.esp CRC 0x11111111 as dirty (will be overridden to clean by userlist)
        // - DirtyOverride.esp CRC 0x22222222 as clean (will be overridden to dirty by userlist)
        // - SameFileConflict.esp CRC 0x33333333 as BOTH dirty and clean in masterlist
        await SeedBundledAssetAsync(
            "skyrimse",
            """
            plugins:
              - name: 'ConflictMod.esp'
                dirty:
                  - crc: 0x11111111
                    itm: 5
                    util: 'SSEEdit v4.1.5q'
              - name: 'DirtyOverride.esp'
                clean:
                  - crc: 0x22222222
                    util: 'SSEEdit v4.1.5q'
              - name: 'SameFileConflict.esp'
                dirty:
                  - crc: 0x33333333
                    itm: 9
                    util: 'SSEEdit v4.1.5q'
                clean:
                  - crc: 0x33333333
                    util: 'SSEEdit v4.1.5q'
            """,
            commitSha: "abc123");

        // Place BOTH Vortex userlist AND standalone LOOT userlist on disk.
        var vortexUserlist = Path.Combine(_vortexAppDataDir, "skyrimse", "userlist.yaml");
        await WriteFileAsync(
            vortexUserlist,
            """
            plugins:
              - name: 'VortexOnlyUser.esp'
                clean:
                  - crc: 0x99999999
                    util: 'Vortex User'
            """);

        var lootUserlist = Path.Combine(_lootLocalAppDataDir, "games", "Skyrim Special Edition", "userlist.yaml");
        await WriteFileAsync(
            lootUserlist,
            """
            plugins:
              - name: 'ConflictMod.esp'
                clean:
                  - crc: 0x11111111
                    util: 'User verified clean'
              - name: 'DirtyOverride.esp'
                dirty:
                  - crc: 0x22222222
                    itm: 3
                    util: 'User marked dirty'
            """);

        // 1. Standalone LOOT userlist wins as single source; Vortex userlist is NOT combined.
        var snapshot = await service.LoadAsync(TargetGame.SkyrimSE, cancellationToken: ct);
        snapshot.UserlistSource.Kind.ShouldBe(LootUserlistSourceKind.LocalLootDesktop);
        snapshot.UserlistSource.FilePath.ShouldBe(lootUserlist);
        snapshot.UserlistSource.Loaded.ShouldBeTrue();

        service.Classify(snapshot, PluginKey.Parse("ConflictMod.esp"), 0x11111111u)
            .Status.ShouldBe(LootCleaningStatus.KnownClean);
        service.Classify(snapshot, PluginKey.Parse("DirtyOverride.esp"), 0x22222222u)
            .Status.ShouldBe(LootCleaningStatus.KnownDirty);
        service.Classify(snapshot, PluginKey.Parse("VortexOnlyUser.esp"), 0x99999999u)
            .Status.ShouldBe(LootCleaningStatus.Unknown);

        // Same-file dirty + clean conflict is conservatively treated as KnownDirty with diagnostic warning.
        var sameFileEval = service.Classify(snapshot, PluginKey.Parse("SameFileConflict.esp"), 0x33333333u);
        sameFileEval.Status.ShouldBe(LootCleaningStatus.KnownDirty);
        sameFileEval.EvaluationWarnings.ShouldContain(static w => w.Code == "LOOT_SAME_FILE_CRC_CONFLICT");

        // 2. Explicit custom userlist override takes top priority; malformed custom userlist fails open with warning
        //    WITHOUT silently combining standalone LOOT or Vortex userlists!
        var badCustomUserlist = Path.Combine(_sandboxRoot, "custom-bad-userlist.yaml");
        await WriteFileAsync(badCustomUserlist, "plugins:\n  - name: [malformed yaml");

        var malformedSnapshot = await service.LoadAsync(
            TargetGame.SkyrimSE,
            new LootLoadOptions { CustomUserlistPath = badCustomUserlist, EnableUserlist = true },
            ct);
        malformedSnapshot.MasterlistSource.Kind.ShouldBe(LootMasterlistSourceKind.BundledSnapshot);
        malformedSnapshot.UserlistSource.Kind.ShouldBe(LootUserlistSourceKind.CustomOverride);
        malformedSnapshot.UserlistSource.Loaded.ShouldBeFalse();
        malformedSnapshot.Warnings.ShouldContain(w =>
            w.Code == "LOOT_USERLIST_LOAD_FAILED" && w.FilePath == badCustomUserlist);

        // Masterlist stays intact and standalone LOOT userlist was NOT silently merged.
        service.Classify(malformedSnapshot, PluginKey.Parse("ConflictMod.esp"), 0x11111111u)
            .Status.ShouldBe(LootCleaningStatus.KnownDirty);

        // 3. Disabled toggle skips userlist completely.
        var disabledSnapshot = await service.LoadAsync(
            TargetGame.SkyrimSE,
            new LootLoadOptions { EnableUserlist = false },
            ct);
        disabledSnapshot.UserlistSource.Kind.ShouldBe(LootUserlistSourceKind.Disabled);
        disabledSnapshot.UserlistSource.Loaded.ShouldBeFalse();

        // 4. Removing standalone LOOT userlist allows Vortex userlist (parent of masterlist\) to load.
        File.Delete(lootUserlist);
        var vortexSnapshot = await service.LoadAsync(TargetGame.SkyrimSE, cancellationToken: ct);
        vortexSnapshot.UserlistSource.Kind.ShouldBe(LootUserlistSourceKind.LocalVortex);
        vortexSnapshot.UserlistSource.FilePath.ShouldBe(vortexUserlist);
        vortexSnapshot.UserlistSource.Loaded.ShouldBeTrue();
        service.Classify(vortexSnapshot, PluginKey.Parse("VortexOnlyUser.esp"), 0x99999999u)
            .Status.ShouldBe(LootCleaningStatus.KnownClean);
    }

    [Fact]
    public async Task LazyCrcHashing_HashesOnlyFilenameMatchedPluginsDuringScanAndAlwaysHashesWhenRequested()
    {
        var ct = TestContext.Current.CancellationToken;
        var countingHasher = new CountingCrc32Hasher(_crc32Hasher);
        var service = CreateService(crcHasher: countingHasher);

        // "123456789" -> 0xCBF43926; "987654321" -> 0x015F0201
        await SeedBundledAssetAsync(
            "skyrimse",
            """
            plugins:
              - name: 'DirtyMod.esp'
                dirty:
                  - crc: 0xCBF43926
                    itm: 4
                    util: 'SSEEdit v4.1.5q'
              - name: 'BolarsOathReplacer\.es(l|p)'
                clean:
                  - crc: 0x015F0201
                    util: 'SSEEdit v4.1.5q'
              - name: 'OtherVersion.esp'
                dirty:
                  - crc: 0xDEADBEEF
                    itm: 1
                    util: 'SSEEdit v4.1.5q'
            """,
            commitSha: "hash123");

        var snapshot = await service.LoadAsync(TargetGame.SkyrimSE, cancellationToken: ct);

        var dataDir = Path.Combine(_sandboxRoot, "Data");
        Directory.CreateDirectory(dataDir);
        var dirtyPath = Path.Combine(dataDir, "DirtyMod.esp");
        var regexCleanPath = Path.Combine(dataDir, "BolarsOathReplacer.esl.ghost");
        var otherVerPath = Path.Combine(dataDir, "OtherVersion.esp");
        var unlistedPath = Path.Combine(dataDir, "UnlistedMod.esp");

        await File.WriteAllBytesAsync(dirtyPath, "123456789"u8.ToArray(), ct);
        await File.WriteAllBytesAsync(regexCleanPath, "987654321"u8.ToArray(), ct);
        await File.WriteAllBytesAsync(otherVerPath, "123456789"u8.ToArray(), ct);
        await File.WriteAllBytesAsync(unlistedPath, "123456789"u8.ToArray(), ct);

        // Scan mode (alwaysComputeCrc = false): UnlistedMod.esp must NOT be hashed!
        var scanResults = await service.EvaluatePluginsAsync(
            snapshot,
            [
                (PluginKey.Parse("DirtyMod.esp"), dirtyPath),
                (PluginKey.Parse("BolarsOathReplacer.esl"), regexCleanPath),
                (PluginKey.Parse("OtherVersion.esp"), otherVerPath),
                (PluginKey.Parse("UnlistedMod.esp"), unlistedPath)
            ],
            alwaysComputeCrc: false,
            cancellationToken: ct);

        countingHasher.HashedFiles.ShouldNotContain(unlistedPath);
        countingHasher.HashedFiles.Count.ShouldBe(3);

        scanResults[0].Status.ShouldBe(LootCleaningStatus.KnownDirty);
        scanResults[0].ComputedCrc32.ShouldBe(0xCBF43926u);

        scanResults[1].Status.ShouldBe(LootCleaningStatus.KnownClean);
        scanResults[1].ComputedCrc32.ShouldBe(0x015F0201u);

        scanResults[2].Status.ShouldBe(LootCleaningStatus.Unknown);
        scanResults[2].UnknownReason.ShouldBe(LootUnknownReason.UnrecognizedCrc);
        scanResults[2].HasOtherVersionEntries.ShouldBeTrue();
        scanResults[2].StatusDisplayText.ShouldContain("unrecognized CRC");

        scanResults[3].Status.ShouldBe(LootCleaningStatus.Unknown);
        scanResults[3].UnknownReason.ShouldBe(LootUnknownReason.NotInLoot);
        scanResults[3].ComputedCrc32.ShouldBeNull();
        scanResults[3].HasOtherVersionEntries.ShouldBeFalse();

        // Execution mode (alwaysComputeCrc = true): UnlistedMod.esp MUST be hashed.
        var queuedUnlisted = await service.EvaluatePluginAsync(
            snapshot,
            PluginKey.Parse("UnlistedMod.esp"),
            unlistedPath,
            alwaysComputeCrc: true,
            cancellationToken: ct);
        countingHasher.HashedFiles.ShouldContain(unlistedPath);
        queuedUnlisted.Status.ShouldBe(LootCleaningStatus.Unknown);
        queuedUnlisted.ComputedCrc32.ShouldBe(0xCBF43926u);
    }

    [Fact]
    public async Task SelectLootDirtyPlugins_ExcludesHardBlockedSkipListAndNavOnlyWhilePreservingMixedNavDirtyPlugins()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();

        await _skipListService.AddUserSkipRuleAsync(
            SkipRuleScope.Game,
            TargetGame.Fallout4,
            "UserSkipped.esp",
            SkipRuleMatchKind.Exact,
            reason: "Intentional ITMs",
            cancellationToken: ct);

        var evaluations = new[]
        {
            // Hard-Blocked Master (even if userlist hypothetically marked it dirty)
            MakeDirtyEval("Fallout4.esm", 0x10000001u, itm: 10, udr: 0, nav: 0),
            // Bundled Skip List FO4 DLC (dirty with nav: 1)
            MakeDirtyEval("DLCRobot.esm", 0x6462841Au, itm: 51, udr: 38, nav: 1),
            // User Skip List plugin
            MakeDirtyEval("UserSkipped.esp", 0x10000002u, itm: 4, udr: 1, nav: 0),
            // Nav-only dirty plugin (0 ITMs / 0 UDRs, 3 NAVs) -> auto-excluded with manual navmesh fix message
            MakeDirtyEval("NavOnly.esp", 0x10000003u, itm: 0, udr: 0, nav: 3, reqManualFix: true),
            // Mixed ITM/UDR + NAV dirty plugin -> remains SELECTED with deleted-NAVM warning badge
            MakeDirtyEval("MixedDirtyWithNav.esp", 0x10000004u, itm: 12, udr: 5, nav: 2),
            // Ordinary dirty plugin -> selected without NAV warning
            MakeDirtyEval("NormalDirty.esp", 0x10000005u, itm: 7, udr: 0, nav: 0),
            // KnownClean & Unknown -> ignored by Select LOOT-Dirty
            new PluginLootEvaluation { Plugin = PluginKey.Parse("AlreadyClean.esp"), Status = LootCleaningStatus.KnownClean, ComputedCrc32 = 0x20000001u },
            new PluginLootEvaluation { Plugin = PluginKey.Parse("UnknownMod.esp"), Status = LootCleaningStatus.Unknown, UnknownReason = LootUnknownReason.NotInLoot }
        };

        var result = service.SelectLootDirtyPlugins(TargetGame.Fallout4, evaluations);

        result.SelectedPlugins.Select(static p => p.Plugin.FileName)
            .ShouldBe(["MixedDirtyWithNav.esp", "NormalDirty.esp"]);
        result.NavWarningSelectedPlugins.Select(static p => p.Plugin.FileName)
            .ShouldBe(["MixedDirtyWithNav.esp"]);

        result.ExcludedPlugins.Count.ShouldBe(4);
        result.ExcludedPlugins.Single(static e => e.Plugin.FileName == "Fallout4.esm")
            .Reason.ShouldBe(LootDirtySelectionExclusionReason.HardBlockedMaster);
        result.ExcludedPlugins.Single(static e => e.Plugin.FileName == "DLCRobot.esm")
            .Reason.ShouldBe(LootDirtySelectionExclusionReason.SkipListExcluded);
        result.ExcludedPlugins.Single(static e => e.Plugin.FileName == "UserSkipped.esp")
            .Reason.ShouldBe(LootDirtySelectionExclusionReason.SkipListExcluded);

        var navOnlyExclusion = result.ExcludedPlugins.Single(static e => e.Plugin.FileName == "NavOnly.esp");
        navOnlyExclusion.Reason.ShouldBe(LootDirtySelectionExclusionReason.NavOnlyManualFixRequired);
        navOnlyExclusion.Message.ShouldBe(SelectLootDirtyResult.NavOnlyExclusionMessage);

        // Once user explicitly allows DLCRobot.esm, Select LOOT-Dirty includes it with a NAV warning badge!
        await _skipListService.AddAllowOverrideAsync(TargetGame.Fallout4, PluginKey.Parse("DLCRobot.esm"), "Override", ct);
        var afterOverride = service.SelectLootDirtyPlugins(TargetGame.Fallout4, evaluations);
        afterOverride.SelectedPlugins.Select(static p => p.Plugin.FileName)
            .ShouldBe(["DLCRobot.esm", "MixedDirtyWithNav.esp", "NormalDirty.esp"]);
        afterOverride.NavWarningSelectedPlugins.Select(static p => p.Plugin.FileName)
            .ShouldBe(["DLCRobot.esm", "MixedDirtyWithNav.esp"]);

        // Corrupt skiplist.json blocks Select LOOT-Dirty (fail-closed!).
        await File.WriteAllTextAsync(_appPaths.SkipListFilePath, "{ corrupt", ct);
        (await _skipListService.LoadAsync(ct)).IsValid.ShouldBeFalse();
        Should.Throw<SkipListCorruptException>(() => service.SelectLootDirtyPlugins(TargetGame.Fallout4, evaluations));
    }

    [Fact]
    public async Task BuildCleaningComparison_RecordsPrePostLootStatusVerificationAndCountDivergenceNote()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();

        await SeedBundledAssetAsync(
            "skyrimse",
            """
            plugins:
              - name: 'TestMod.esp'
                dirty:
                  - crc: 0x11111111
                    itm: 10
                    udr: 2
                    nav: 1
                    util: 'SSEEdit v4.1.5q'
                    detail: 'Clean using QAC.'
                clean:
                  - crc: 0x22222222
                    util: 'SSEEdit v4.1.5q'
            """,
            commitSha: "cmp123");

        var snapshot = await service.LoadAsync(TargetGame.SkyrimSE, cancellationToken: ct);
        var plugin = PluginKey.Parse("TestMod.esp");

        // Case 1: Exact count match + post-clean CRC verified clean in LOOT.
        var matched = service.BuildCleaningComparison(
            snapshot,
            plugin,
            preCleanCrc32: 0x11111111u,
            postCleanCrc32: 0x22222222u,
            actualItmCount: 10,
            actualUdrCount: 2,
            actualDeletedNavmeshCount: 1);

        matched.PreCleanStatus.ShouldBe(LootCleaningStatus.KnownDirty);
        matched.ExpectedItmCount.ShouldBe(10u);
        matched.ExpectedUdrCount.ShouldBe(2u);
        matched.ExpectedNavCount.ShouldBe(1u);
        matched.PostCleanStatus.ShouldBe(LootCleaningStatus.KnownClean);
        matched.PostCleanVerifiedClean.ShouldBeTrue();
        matched.PostCleanUtility.ShouldBe("SSEEdit v4.1.5q");
        matched.CountsDivergedFromLoot.ShouldBeFalse();

        // Case 2: Actual on-disk QAC counts diverge from LOOT expectations -> factual informational note recorded.
        var diverged = service.BuildCleaningComparison(
            snapshot,
            plugin,
            preCleanCrc32: 0x11111111u,
            postCleanCrc32: 0x33333333u,
            actualItmCount: 9,
            actualUdrCount: 2,
            actualDeletedNavmeshCount: 1);

        diverged.PreCleanStatus.ShouldBe(LootCleaningStatus.KnownDirty);
        diverged.PostCleanStatus.ShouldBe(LootCleaningStatus.Unknown);
        diverged.PostCleanUnknownReason.ShouldBe(LootUnknownReason.UnrecognizedCrc);
        diverged.PostCleanVerifiedClean.ShouldBeFalse();
        diverged.CountsDivergedFromLoot.ShouldBeTrue();
        diverged.InformationalNote.ShouldNotBeNull();
        diverged.InformationalNote.ShouldContain("authoritative");

        // Case 3: Pre-clean CRC matched LOOT clean:, yet on-disk QAC found ITMs -> CountsDivergedFromLoot is true!
        var cleanDiverged = service.BuildCleaningComparison(
            snapshot,
            plugin,
            preCleanCrc32: 0x22222222u,
            postCleanCrc32: 0x44444444u,
            actualItmCount: 2,
            actualUdrCount: 0,
            actualDeletedNavmeshCount: 0);

        cleanDiverged.PreCleanStatus.ShouldBe(LootCleaningStatus.KnownClean);
        cleanDiverged.ExpectedItmCount.ShouldBe(0u);
        cleanDiverged.ExpectedUdrCount.ShouldBe(0u);
        cleanDiverged.ExpectedNavCount.ShouldBe(0u);
        cleanDiverged.CountsDivergedFromLoot.ShouldBeTrue();
        cleanDiverged.InformationalNote.ShouldNotBeNull();
        cleanDiverged.InformationalNote.ShouldContain("authoritative");

        // Case 4: Null pre-clean CRC for a listed plugin must not falsely report UnrecognizedCrc.
        var noPreCrc = service.BuildCleaningComparison(
            snapshot,
            plugin,
            preCleanCrc32: null,
            postCleanCrc32: null,
            actualItmCount: 0,
            actualUdrCount: 0,
            actualDeletedNavmeshCount: 0);

        noPreCrc.PreCleanStatus.ShouldBe(LootCleaningStatus.Unknown);
        noPreCrc.PreCleanUnknownReason.ShouldBeNull();
    }

    [Fact]
    public async Task LoadAsync_LoadsRealBundledSnapshotsFromAppContextBaseDirectoryWithCommitMetadata()
    {
        var ct = TestContext.Current.CancellationToken;
        var realAppPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = AppContext.BaseDirectory,
            CliConfigDir = Path.Combine(_sandboxRoot, "real-config"),
            LocalAppDataDirectory = Path.Combine(_sandboxRoot, "real-localappdata"),
            TempDirectory = Path.Combine(_sandboxRoot, "real-temp")
        });

        var emptyExternalPaths = Substitute.For<ILootExternalPathsProvider>();
        emptyExternalPaths.GetLootLocalAppDataDirectory().Returns(Path.Combine(_sandboxRoot, "no-loot"));
        emptyExternalPaths.GetVortexAppDataDirectory().Returns(Path.Combine(_sandboxRoot, "no-vortex"));

        using var skipList = new SkipListService(realAppPaths, _gameRegistry);
        var service = new LootMetadataService(
            realAppPaths,
            _gameRegistry,
            skipList,
            _yamlParser,
            _crc32Hasher,
            _httpClient,
            emptyExternalPaths);

        var sseSnapshot = await service.LoadAsync(TargetGame.SkyrimSE, cancellationToken: ct);
        sseSnapshot.MasterlistSource.Kind.ShouldBe(LootMasterlistSourceKind.BundledSnapshot);
        sseSnapshot.MasterlistSource.BundledCommitSha.ShouldBe("8374f45853188f9fcb2e45c5059ac93386ec5466");
        service.Classify(sseSnapshot, PluginKey.Parse("Update.esm"), 0x17AB5E20u)
            .Status.ShouldBe(LootCleaningStatus.KnownDirty);

        var fo4Snapshot = await service.LoadAsync(TargetGame.Fallout4, cancellationToken: ct);
        fo4Snapshot.MasterlistSource.Kind.ShouldBe(LootMasterlistSourceKind.BundledSnapshot);
        fo4Snapshot.MasterlistSource.BundledCommitSha.ShouldBe("4c7858a84bc65b34904b53c5e6252d3f6f9b1247");
        service.Classify(fo4Snapshot, PluginKey.Parse("DLCRobot.esm"), 0x6462841Au)
            .Status.ShouldBe(LootCleaningStatus.KnownDirty);
        service.Classify(fo4Snapshot, PluginKey.Parse("DLCworkshop02.esm"), 0x83ABC821u)
            .Status.ShouldBe(LootCleaningStatus.KnownClean);

        // Downgraded FO4 v1.10.163 unrecognized CRC must classify as Unknown (UnrecognizedCrc), never Clean.
        var downgraded = service.Classify(fo4Snapshot, PluginKey.Parse("DLCRobot.esm"), 0x12345678u);
        downgraded.Status.ShouldBe(LootCleaningStatus.Unknown);
        downgraded.UnknownReason.ShouldBe(LootUnknownReason.UnrecognizedCrc);
    }

    [Fact]
    public async Task HttpClientLootMasterlistClient_SendsIfNoneMatchAndHandles200And304AndErrors()
    {
        var ct = TestContext.Current.CancellationToken;
        string? capturedIfNoneMatch = null;
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            capturedIfNoneMatch = request.Headers.TryGetValues("If-None-Match", out var vals)
                ? vals.FirstOrDefault()
                : null;

            if (capturedIfNoneMatch == "\"etag-1\"")
            {
                var notMod = new HttpResponseMessage(System.Net.HttpStatusCode.NotModified);
                notMod.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"etag-1\"");
                return Task.FromResult(notMod);
            }

            if (request.RequestUri!.AbsolutePath.EndsWith("missing", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
            }

            var ok = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("plugins: []", Encoding.UTF8, "text/plain")
            };
            ok.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"etag-1\"");
            return Task.FromResult(ok);
        });

        using var http = new HttpClient(handler);
        using var client = new HttpClientLootMasterlistClient(http);
        var uri = new Uri("https://raw.githubusercontent.com/loot/skyrimse/v0.29/masterlist.yaml");

        var okResp = await client.FetchMasterlistAsync(uri, ifNoneMatchETag: null, ct);
        okResp.IsSuccess.ShouldBeTrue();
        okResp.ETag.ShouldBe("\"etag-1\"");
        okResp.Content.ShouldBe("plugins: []");
        capturedIfNoneMatch.ShouldBeNull();

        var notModResp = await client.FetchMasterlistAsync(uri, ifNoneMatchETag: "\"etag-1\"", ct);
        notModResp.IsNotModified.ShouldBeTrue();
        notModResp.ETag.ShouldBe("\"etag-1\"");
        capturedIfNoneMatch.ShouldBe("\"etag-1\"");

        var notFoundResp = await client.FetchMasterlistAsync(new Uri("https://example.test/missing"), null, ct);
        notFoundResp.StatusCode.ShouldBe(404);
        notFoundResp.ErrorMessage.ShouldNotBeNull();
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => responder(request, cancellationToken);
    }

    private static PluginLootEvaluation MakeDirtyEval(
        string fileName,
        uint crc,
        uint itm,
        uint udr,
        uint nav,
        bool reqManualFix = false)
        => new()
        {
            Plugin = PluginKey.Parse(fileName),
            Status = LootCleaningStatus.KnownDirty,
            ComputedCrc32 = crc,
            HasOtherVersionEntries = true,
            MatchedDirtyEntry = new LootDirtyEntry(crc, itm, udr, nav, "xEdit v4.1.5q", "Clean", reqManualFix)
        };

    private sealed class CountingCrc32Hasher(IPluginCrc32Hasher inner) : IPluginCrc32Hasher
    {
        public List<string> HashedFiles { get; } = [];

        public Task<uint> ComputeCrc32Async(string filePath, bool bypassCache = false, CancellationToken cancellationToken = default)
        {
            lock (HashedFiles)
            {
                HashedFiles.Add(filePath);
            }

            return inner.ComputeCrc32Async(filePath, bypassCache, cancellationToken);
        }

        public uint ComputeCrc32(ReadOnlySpan<byte> data) => inner.ComputeCrc32(data);
        public void ClearCache() => inner.ClearCache();
    }

    private async Task SeedBundledAssetAsync(string repoName, string masterlistYaml, string commitSha)
    {
        var masterlistPath = Path.Combine(_appBaseDir, "assets", "loot", "v0.29", repoName, "masterlist.yaml");
        await WriteFileAsync(masterlistPath, masterlistYaml);

        var snapshotsPath = Path.Combine(_appBaseDir, "assets", "loot", "v0.29", "snapshots.json");
        var snapshotsJson =
            $$"""
            {
              "schemaVersion": 1,
              "masterlistBranch": "v0.29",
              "license": "CC0-1.0",
              "snapshots": [
                {
                  "repository": "loot/{{repoName}}",
                  "repositoryName": "{{repoName}}",
                  "branch": "v0.29",
                  "commitSha": "{{commitSha}}",
                  "commitDateUtc": "2026-11-13T01:56:58Z",
                  "fetchedAtUtc": "2026-12-02T19:55:30Z",
                  "relativePath": "assets/loot/v0.29/{{repoName}}/masterlist.yaml",
                  "license": "CC0-1.0"
                }
              ]
            }
            """;
        await WriteFileAsync(snapshotsPath, snapshotsJson);
    }

    private static string CreateSimpleMasterlistYaml(string pluginName, uint crc, uint itm = 0, uint udr = 0, uint nav = 0)
        => $"""
            prelude:
              common:
                - &quickClean
                  util: 'SSEEdit'
                  detail: 'Clean with xEdit QAC.'
            plugins:
              - name: '{pluginName}'
                dirty:
                  - <<: *quickClean
                    crc: 0x{crc:X8}
                    util: 'SSEEdit v4.1.5q'
                    itm: {itm}
                    udr: {udr}
                    nav: {nav}
            """;

    private static Task WriteFileAsync(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return File.WriteAllTextAsync(path, content, new UTF8Encoding(false), TestContext.Current.CancellationToken);
    }

    private static ITargetGameDescriptor CreateDescriptor(
        TargetGame game,
        string gameMaster,
        IReadOnlyList<string> bundledSkipList,
        string repoName,
        string lootFolderName)
    {
        var descriptor = Substitute.For<ITargetGameDescriptor>();
        var masterKey = PluginKey.Parse(gameMaster);
        descriptor.Game.Returns(game);
        descriptor.DisplayName.Returns(game.ToString());
        descriptor.GameMasterPlugin.Returns(masterKey);
        descriptor.HardBlockedMasters.Returns([masterKey]);
        descriptor.OfficialImplicitMasters.Returns([masterKey, .. bundledSkipList.Select(PluginKey.Parse)]);
        descriptor.CreationClubFileName.Returns($"{masterKey.Name}.ccc");
        descriptor.BundledSkipListPlugins.Returns(bundledSkipList.Select(PluginKey.Parse).ToArray());
        descriptor.LootCoordinates.Returns(new LootGameCoordinates(
            RepositoryName: repoName,
            MasterlistBranch: "v0.29",
            BundledRelativePath: $"assets/loot/v0.29/{repoName}/masterlist.yaml",
            LootAppDataFolderName: lootFolderName));
        descriptor.OnamPolicy.Returns(game == TargetGame.Fallout4 ? OnamPolicy.Always : OnamPolicy.EsmAndEslOnly);
        descriptor.StoreDiscoverySpecs.Returns(Array.Empty<GameStoreDiscoverySpec>());
        return descriptor;
    }

    private sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset CurrentUtc { get; set; } = utcNow;
        public override DateTimeOffset GetUtcNow() => CurrentUtc;
    }
}
