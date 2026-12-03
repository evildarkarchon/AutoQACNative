using System.IO.Abstractions;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.MasterCache;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Skyrim;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Engine.MasterCache;

public sealed class MasterRunCacheIntegrationTests : IDisposable
{
    private readonly string _tempDir;

    public MasterRunCacheIntegrationTests()
    {
        Mutagen.Bethesda.Plugins.Warmup.Init();
        _tempDir = Path.Combine(Path.GetTempPath(), "AutoQACNative_MasterCacheIntTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public void RealSkyrimMasters_ReusesCachedOverlayResolvesOverrideChainsRawSlicesAndReloadsAfterInvalidation()
    {
        var baseKey = PluginKey.Parse("Base.esm");
        var midKey = PluginKey.Parse("Mid.esp");

        var baseMod = new SkyrimMod(baseKey.ToModKey(), SkyrimRelease.SkyrimSE);
        var baseWeapon = baseMod.Weapons.AddNew("SharedSword");
        baseWeapon.Name = "Base Blade";
        var baseGmst = new GameSettingFloat(baseMod) { EditorID = "fTestGmst", Data = 1.5f };
        baseMod.GameSettings.Add(baseGmst);
        var basePath = WriteMod(baseMod);

        var midMod = new SkyrimMod(midKey.ToModKey(), SkyrimRelease.SkyrimSE);
        var midWeapon = midMod.Weapons.GetOrAddAsOverride(baseWeapon);
        midWeapon.Name = "Mid Blade Before Clean";
        var midGmst = new GameSettingFloat(midMod) { EditorID = "fTestGmst", Data = 2.5f };
        midMod.GameSettings.Add(midGmst);
        var midPath = WriteMod(midMod);

        // Queue:
        // 0: ChildA.esp depends on [Base.esm, Mid.esp]
        // 1: ChildB.esp depends on [Base.esm, Mid.esp] (runs after Mid.esp is invalidated & updated!)
        var plan = BuildPlan(
            ("ChildA.esp", [(baseKey, basePath), (midKey, midPath)]),
            ("ChildB.esp", [(baseKey, basePath), (midKey, midPath)]));

        var adapter = ResolveSkyrimAdapter();
        var factory = new MasterRunCacheFactory();
        var validator = new CandidateItmUnknownSubrecordValidator();

        using var cache = factory.CreateRunCache(adapter, new FileSystem(), plan, new CleaningEngineOptions());

        // Step 0: opens Base.esm & Mid.esp
        using (var scope0 = cache.AcquirePluginScope(0, cancellationToken: TestContext.Current.CancellationToken))
        {
            scope0.TryGetMasterOverlay(baseKey, out var baseOverlay).ShouldBeTrue();
            baseOverlay.ModKey.ShouldBe(baseKey.ToModKey());

            // Typed FormKey override chain in Load Order: [Base.esm, Mid.esp]
            scope0.TryResolveMasterOverrideChain(baseWeapon.FormKey, typeof(IWeaponGetter), out var weaponChain)
                .ShouldBeTrue();
            weaponChain.Count.ShouldBe(2);
            weaponChain[0].SourcePlugin.ShouldBe(baseKey);
            ((IWeaponGetter)weaponChain[0].Record).Name?.String.ShouldBe("Base Blade");
            weaponChain[1].SourcePlugin.ShouldBe(midKey);
            ((IWeaponGetter)weaponChain[1].Record).Name?.String.ShouldBe("Mid Blade Before Clean");

            // Typed EditorID override chain for GMST: [Base.esm, Mid.esp]
            scope0.TryResolveMasterOverrideChainByEditorId("fTestGmst", typeof(IGameSettingGetter), out var gmstChain)
                .ShouldBeTrue();
            gmstChain.Count.ShouldBe(2);
            ((IGameSettingFloatGetter)gmstChain[0].Record).Data.ShouldBe(1.5f);
            ((IGameSettingFloatGetter)gmstChain[1].Record).Data.ShouldBe(2.5f);

            // Lazy per-(Master, TopLevelGrupType) raw-slice read feeds CandidateItmUnknownSubrecordValidator cleanly
            scope0.TryReadMasterRawRecordSlice(
                    midKey,
                    baseWeapon.FormKey,
                    new RecordType("WEAP"),
                    out var rawSlice,
                    ValidationSliceRole.IntermediateMaster,
                    TestContext.Current.CancellationToken)
                .ShouldBeTrue();

            rawSlice.SourceModKey.ShouldBe(midKey.ToModKey());
            rawSlice.Release.ShouldBe(GameRelease.SkyrimSE);
            rawSlice.ScopedLinkCache.ShouldBeSameAs(scope0.ScopedLinkCache);
            rawSlice.RecordInfoCache.ShouldNotBeNull();
            rawSlice.ModHeaderVersion.ShouldNotBeNull();
            rawSlice.InWorldspace.ShouldBeFalse();
            rawSlice.SliceRole.ShouldBe(ValidationSliceRole.IntermediateMaster);
            rawSlice.RawRecordBytes.IsEmpty.ShouldBeFalse();

            var validationResult = validator.Validate(weaponChain[1].Record, [rawSlice]);
            validationResult.IsSafeToRemove.ShouldBeTrue();
        }

        cache.MarkPluginCompleted(0);
        cache.GetStats().CacheMisses.ShouldBe(2);
        cache.GetStats().CachedMasterCount.ShouldBe(2);

        // Simulate cleaning Mid.esp: invalidate cached Master so file handle closes & rewrite cleaned file!
        cache.InvalidateMaster(midKey);
        cache.GetStats().Invalidations.ShouldBe(1);
        cache.GetStats().CachedMasterCount.ShouldBe(1);

        var cleanedMidMod = new SkyrimMod(midKey.ToModKey(), SkyrimRelease.SkyrimSE);
        var cleanedMidWeapon = cleanedMidMod.Weapons.GetOrAddAsOverride(baseWeapon);
        cleanedMidWeapon.Name = "Mid Blade After Clean";
        cleanedMidMod.WriteToBinary(midPath);

        // Step 1: Base.esm is a cache hit, while Mid.esp is re-opened fresh with cleaned contents!
        using (var scope1 = cache.AcquirePluginScope(1, cancellationToken: TestContext.Current.CancellationToken))
        {
            scope1.TryResolveMasterOverrideChain(baseWeapon.FormKey, typeof(IWeaponGetter), out var refreshedChain)
                .ShouldBeTrue();
            refreshedChain.Count.ShouldBe(2);
            ((IWeaponGetter)refreshedChain[1].Record).Name?.String.ShouldBe("Mid Blade After Clean");

            // Raw slice also reflects the newly written cleaned binary!
            scope1.TryReadMasterRawRecordSlice(
                    midKey,
                    baseWeapon.FormKey,
                    new RecordType("WEAP"),
                    out var refreshedSlice,
                    ValidationSliceRole.IntermediateMaster,
                    TestContext.Current.CancellationToken)
                .ShouldBeTrue();
            validator.Validate(refreshedChain[1].Record, [refreshedSlice]).IsSafeToRemove.ShouldBeTrue();
        }

        cache.GetStats().CacheHits.ShouldBe(1);   // Base.esm reused
        cache.GetStats().CacheMisses.ShouldBe(3); // Base + Mid(before) + Mid(after invalidation)

        cache.MarkPluginCompleted(1);
        // Both Base.esm and Mid.esp now have remainingUseCount == 0 -> clairvoyantly disposed!
        cache.GetStats().CachedMasterCount.ShouldBe(0);
        cache.GetStats().ClairvoyantEvictions.ShouldBe(2);
    }

    [Fact]
    public void WorldspaceNavmRawSlice_MaterializesViaNavigationMeshCreateFromBinaryWithInWorldspaceTrue()
    {
        var masterKey = PluginKey.Parse("NavmMaster.esm");
        var masterMod = new SkyrimMod(masterKey.ToModKey(), SkyrimRelease.SkyrimSE);
        var world = masterMod.Worldspaces.AddNew("TestWorld");
        var extCell = new Cell(masterMod) { EditorID = "TestExtCell" };
        var navm = new NavigationMesh(masterMod) { EditorID = "TestWorldNavm" };
        extCell.NavigationMeshes.Add(navm);
        var wrldBlock = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0 };
        var wrldSubBlock = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0 };
        wrldSubBlock.Items.Add(extCell);
        wrldBlock.Items.Add(wrldSubBlock);
        world.SubCells.Add(wrldBlock);

        var masterPath = WriteMod(masterMod);
        var plan = BuildPlan(("Child.esp", [(masterKey, masterPath)]));

        var adapter = ResolveSkyrimAdapter();
        var factory = new MasterRunCacheFactory();

        using var cache = factory.CreateRunCache(adapter, new FileSystem(), plan, new CleaningEngineOptions());
        using var scope = cache.AcquirePluginScope(0, cancellationToken: TestContext.Current.CancellationToken);

        scope.TryReadMasterRawRecordSlice(
                masterKey,
                navm.FormKey,
                new RecordType("WRLD"),
                out var navmSlice,
                ValidationSliceRole.OriginatingMaster,
                TestContext.Current.CancellationToken)
            .ShouldBeTrue();

        navmSlice.InWorldspace.ShouldBeTrue();
        navmSlice.RawRecordBytes.IsEmpty.ShouldBeFalse();

        // Materialize directly via public NavigationMesh.CreateFromBinary(MutagenFrame)
        var constants = GameConstants.Get(navmSlice.Release);
        var meta = new ParsingMeta(constants, navmSlice.SourceModKey, navmSlice.MasterReferences)
        {
            LinkCache = navmSlice.ScopedLinkCache,
            StringsLookup = navmSlice.StringsLookup,
            RecordInfoCache = navmSlice.RecordInfoCache,
            ModHeaderVersion = navmSlice.ModHeaderVersion,
            InWorldspace = navmSlice.InWorldspace
        };
        using var stream = new MutagenMemoryReadStream(new ReadOnlyMemorySlice<byte>(navmSlice.RawRecordBytes.ToArray()), meta);
        var materialized = NavigationMesh.CreateFromBinary(new MutagenFrame(stream));
        materialized.FormKey.ShouldBe(navm.FormKey);
        materialized.EditorID.ShouldBe("TestWorldNavm");
    }

    [Fact]
    public void CachedMasterCoedLookup_AfterPrecedingMasterInvalidation_ResolvesAgainstLiveRefreshedMasterWithoutRetainingOldOverlay()
    {
        var m1Key = PluginKey.Parse("CoedBaseM1.esm");
        var m2Key = PluginKey.Parse("CoedChildM2.esp");

        var m1Mod = new SkyrimMod(m1Key.ToModKey(), SkyrimRelease.SkyrimSE);
        var faction = m1Mod.Factions.AddNew("FactionBeforeClean");
        var weapon = m1Mod.Weapons.AddNew("TestSword");
        var m1Path = WriteMod(m1Mod);

        var m2Mod = new SkyrimMod(m2Key.ToModKey(), SkyrimRelease.SkyrimSE);
        var container = m2Mod.Containers.AddNew("FactionOwnedMasterChest");
        container.Items =
        [
            new ContainerEntry
            {
                Item = new ContainerItem
                {
                    Item = weapon.ToLink(),
                    Count = 1
                },
                Data = new ExtraData
                {
                    Owner = new FactionOwner
                    {
                        Faction = faction.ToLink(),
                        RequiredRank = 4
                    }
                }
            }
        ];
        var m2Path = WriteMod(m2Mod);

        // Queue:
        // 0: Plugin0.esp uses [M1, M2] -> opens and caches both M1 and M2
        // 1: Plugin1.esp uses [M1, M2] -> runs AFTER M1 is invalidated and rewritten while M2 stays cached!
        var plan = BuildPlan(
            ("Plugin0.esp", [(m1Key, m1Path), (m2Key, m2Path)]),
            ("Plugin1.esp", [(m1Key, m1Path), (m2Key, m2Path)]));

        var adapter = ResolveSkyrimAdapter();
        var factory = new MasterRunCacheFactory();
        using var cache = factory.CreateRunCache(adapter, new FileSystem(), plan, new CleaningEngineOptions());

        // Acquire scope 0 in a separate non-inlined helper so stack locals don't root M1's old overlay
        var oldM1WeakRef = AcquireStep0AndCaptureM1WeakRef(cache, m1Key, TestContext.Current.CancellationToken);
        cache.MarkPluginCompleted(0);

        // Invalidate M1 while keeping M2 cached
        cache.InvalidateMaster(m1Key);
        cache.GetStats().CachedMasterCount.ShouldBe(1);

        // Force GC and verify M2's cached overlay does NOT strongly retain evicted/invalidated M1
        for (var i = 0; i < 3 && oldM1WeakRef.IsAlive; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }

        oldM1WeakRef.IsAlive.ShouldBeFalse();

        // Rewrite M1 on disk (simulating a cleaned Master)
        var cleanedM1Mod = new SkyrimMod(m1Key.ToModKey(), SkyrimRelease.SkyrimSE);
        var cleanedFaction = new Faction(faction.FormKey, SkyrimRelease.SkyrimSE) { EditorID = "FactionAfterClean" };
        cleanedM1Mod.Factions.Add(cleanedFaction);
        var cleanedWeapon = new Weapon(weapon.FormKey, SkyrimRelease.SkyrimSE) { EditorID = "TestSword" };
        cleanedM1Mod.Weapons.Add(cleanedWeapon);
        cleanedM1Mod.WriteToBinary(m1Path);

        // Step 1: M2 is a CACHE HIT (same overlay opened during Step 0), M1 is freshly re-opened!
        using (var scope1 = cache.AcquirePluginScope(1, cancellationToken: TestContext.Current.CancellationToken))
        {
            cache.GetStats().CacheHits.ShouldBe(1); // M2 reused from Step 0!
            scope1.TryGetMasterOverlay(m2Key, out var cachedM2Overlay).ShouldBeTrue();
            var m2Skyrim = cachedM2Overlay.ShouldBeAssignableTo<ISkyrimModGetter>();
            var loadedContainer = m2Skyrim.Containers.ShouldHaveSingleItem();
            loadedContainer.Items.ShouldNotBeNull();

            // Reading M2's COED ExtraData.Owner now triggers M2's BinaryReadParameters.LinkCache ->
            // LiveMasterOverlayLinkCache -> scope1's live ScopedMastersLinkCache -> refreshed M1!
            var owner = loadedContainer.Items[0].Data?.Owner.ShouldBeAssignableTo<IFactionOwnerGetter>();
            owner.ShouldNotBeNull();
            owner.Faction.FormKey.ShouldBe(faction.FormKey);
            owner.RequiredRank.ShouldBe(4);

            // Confirm live scope resolves the refreshed M1 faction
            scope1.ScopedLinkCache.TryResolve<IFactionGetter>(faction.FormKey, out var liveFaction).ShouldBeTrue();
            liveFaction.EditorID.ShouldBe("FactionAfterClean");
        }

        cache.MarkPluginCompleted(1);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference AcquireStep0AndCaptureM1WeakRef(
        IMasterRunCache cache,
        PluginKey m1Key,
        CancellationToken cancellationToken)
    {
        using var scope0 = cache.AcquirePluginScope(0, cancellationToken: cancellationToken);
        scope0.TryGetMasterOverlay(m1Key, out var oldM1Overlay).ShouldBeTrue();
        return new WeakReference(oldM1Overlay);
    }

    private static IGameCleaningAdapter ResolveSkyrimAdapter()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IGameAdapterRegistry>().GetAdapter(TargetGame.SkyrimSE);
    }

    private string WriteMod(SkyrimMod mod)
    {
        var path = Path.Combine(_tempDir, mod.ModKey.FileName);
        mod.WriteToBinary(path);
        return path;
    }

    private static CleaningQueuePlan BuildPlan(params (string PluginFileName, (PluginKey Key, string Path)[] Masters)[] plugins)
    {
        var selectionOrder = new List<PluginKey>(plugins.Length);
        var entries = new List<CleaningQueuePlanEntry>(plugins.Length);

        for (var i = 0; i < plugins.Length; i++)
        {
            var pluginKey = PluginKey.Parse(plugins[i].PluginFileName);
            selectionOrder.Add(pluginKey);

            var targetLoEntry = BuildLoadOrderEntry(
                pluginKey,
                Path.Combine("C:\\Data", pluginKey.FileName),
                100 + i,
                plugins[i].Masters.Select(static m => m.Key).ToArray());

            var masterLoEntries = plugins[i].Masters
                .Select((m, idx) => BuildLoadOrderEntry(m.Key, m.Path, idx, Array.Empty<PluginKey>()))
                .ToArray();

            var orderedPlugins = new ResolvedLoadOrderEntry[masterLoEntries.Length + 1];
            Array.Copy(masterLoEntries, orderedPlugins, masterLoEntries.Length);
            orderedPlugins[^1] = targetLoEntry;

            entries.Add(new CleaningQueuePlanEntry(
                Plugin: pluginKey,
                OriginalSelectionIndex: i,
                ExecutionIndex: i,
                LoadOrderEntry: targetLoEntry,
                TransitiveMasterClosure: TransitiveMasterClosure.Success(pluginKey, masterLoEntries, orderedPlugins),
                QueuedPrerequisites: Array.Empty<PluginKey>(),
                QueuedDependents: Array.Empty<PluginKey>()));
        }

        return new CleaningQueuePlan(
            SelectionOrder: selectionOrder,
            ExecutionOrder: entries,
            Blockers: Array.Empty<CleaningQueueBlocker>(),
            IsReordered: false,
            DuplicateEntriesRemoved: 0);
    }

    private static ResolvedLoadOrderEntry BuildLoadOrderEntry(
        PluginKey key,
        string path,
        int index,
        IReadOnlyList<PluginKey> masters)
    {
        var header = new PluginHeaderInfo(
            Plugin: key,
            FilePath: path,
            RawFlags: key.Type == PluginType.Master ? 0x1u : 0u,
            HasEsmFlag: key.Type == PluginType.Master,
            HasEslFlag: key.Type == PluginType.Light,
            IsLocalized: false,
            HeaderVersion: 1.71f,
            FormVersion: 44,
            DeclaredMasters: masters,
            LastWriteTimeUtc: DateTimeOffset.UtcNow);

        return new ResolvedLoadOrderEntry(
            Plugin: key,
            FilePath: path,
            GlobalLoadOrderIndex: index,
            Header: header,
            ActivationState: PluginActivationState.Active,
            OfficialIndex: null,
            CreationClubIndex: null,
            PluginsTxtIndex: index);
    }
}
