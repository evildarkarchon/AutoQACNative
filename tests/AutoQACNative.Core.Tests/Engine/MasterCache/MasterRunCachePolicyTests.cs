using System.IO.Abstractions;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.MasterCache;
using AutoQACNative.Core.Domain;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using Noggog;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Engine.MasterCache;

public sealed class MasterRunCachePolicyTests
{
    private const long GiB = 1024L * 1024 * 1024;
    private const long MiB = 1024L * 1024;

    [Theory]
    [InlineData(2L * GiB, 1L * GiB)]   // 2 GiB / 4 = 512 MiB -> clamped to 1 GiB
    [InlineData(8L * GiB, 2L * GiB)]   // 8 GiB / 4 = 2 GiB
    [InlineData(32L * GiB, 4L * GiB)]  // 32 GiB / 4 = 8 GiB -> clamped to 4 GiB
    public void AdaptiveSoftMemoryCeiling_ClampsQuarterRamBetween1GiBAnd4GiB(long totalRamBytes, long expectedCeilingBytes)
    {
        var snapshot = new MemoryStatusSnapshot(totalRamBytes, MemoryLoadBytes: 0, HighMemoryLoadThresholdBytes: totalRamBytes);
        var effective = MasterCachePolicyDefaults.ComputeEffectiveSoftMemoryCeilingBytes(new CleaningEngineOptions(), snapshot);
        effective.ShouldBe(expectedCeilingBytes);
    }

    [Fact]
    public void CleaningEngineOptions_OverridesAutoDefaultsWhenNonNull()
    {
        var snapshot = new MemoryStatusSnapshot(16L * GiB, 0, 16L * GiB);
        var options = new CleaningEngineOptions
        {
            MasterCacheSoftCeilingBytes = 512L * MiB,
            MaxOpenMasterHandles = 16
        };

        MasterCachePolicyDefaults.ComputeEffectiveSoftMemoryCeilingBytes(options, snapshot).ShouldBe(512L * MiB);
        MasterCachePolicyDefaults.ComputeEffectiveMaxOpenMasterHandles(options).ShouldBe(16);

        var defaults = new CleaningEngineOptions();
        MasterCachePolicyDefaults.ComputeEffectiveMaxOpenMasterHandles(defaults).ShouldBe(64);
    }

    [Fact]
    public void ClairvoyantEviction_DisposesMasterImmediatelyWhenRemainingUseCountReachesZero()
    {
        var baseKey = PluginKey.Parse("Skyrim.esm");
        var sharedKey = PluginKey.Parse("Shared.esm");
        var uniqueKey = PluginKey.Parse("UniqueA.esp");

        var plan = BuildQueuePlan(
            ("Plugin0.esp", [baseKey, sharedKey, uniqueKey]),
            ("Plugin1.esp", [baseKey, sharedKey]),
            ("Plugin2.esp", [baseKey]));

        var opener = new FakeMasterEntryOpener(entrySizeBytes: 10 * MiB);
        var memoryProbe = new FakeMemoryStatusProbe(16 * GiB, 2 * GiB, 14 * GiB);
        var lohTrigger = new FakeLohCompactionTrigger();

        using var cache = CreateCache(plan, new CleaningEngineOptions(), opener, memoryProbe, lohTrigger);

        // Plugin 0: opens Base, Shared, UniqueA
        using (var scope0 = cache.AcquirePluginScope(0, cancellationToken: TestContext.Current.CancellationToken))
        {
            scope0.OrderedMasters.ShouldBe([baseKey, sharedKey, uniqueKey]);
            cache.GetStats().CachedMasterCount.ShouldBe(3);
            cache.GetStats().CacheMisses.ShouldBe(3);
        }

        cache.MarkPluginCompleted(0);

        // UniqueA had remainingUseCount == 0 -> immediately disposed! Base & Shared remain cached.
        opener.IsDisposed(uniqueKey).ShouldBeTrue();
        opener.IsDisposed(sharedKey).ShouldBeFalse();
        opener.IsDisposed(baseKey).ShouldBeFalse();
        cache.GetStats().CachedMasterCount.ShouldBe(2);
        cache.GetStats().ClairvoyantEvictions.ShouldBe(1);

        // Plugin 1: cache hits for Base & Shared (no new opens!)
        var loadedOnPlugin1 = new List<PluginKey>();
        using (var scope1 = cache.AcquirePluginScope(1, loadedOnPlugin1.Add, TestContext.Current.CancellationToken))
        {
            scope1.OrderedMasters.ShouldBe([baseKey, sharedKey]);
        }

        loadedOnPlugin1.ShouldBeEmpty();
        cache.GetStats().CacheHits.ShouldBe(2);

        cache.MarkPluginCompleted(1);

        // Shared now has remainingUseCount == 0 -> immediately disposed! Base remains cached.
        opener.IsDisposed(sharedKey).ShouldBeTrue();
        opener.IsDisposed(baseKey).ShouldBeFalse();
        cache.GetStats().CachedMasterCount.ShouldBe(1);
        cache.GetStats().ClairvoyantEvictions.ShouldBe(2);

        // Plugin 2 skipped (e.g., Skip List / failed prerequisite) -> Base remainingUseCount reaches 0 and is disposed!
        cache.MarkPluginSkipped(2);
        opener.IsDisposed(baseKey).ShouldBeTrue();
        cache.GetStats().CachedMasterCount.ShouldBe(0);
        cache.GetStats().ClairvoyantEvictions.ShouldBe(3);

        // No LOH compaction occurred after every plugin (only happens on >=128 MiB pressure or CompleteRun)
        lohTrigger.NonBlockingCount.ShouldBe(0);
        lohTrigger.ForcedCount.ShouldBe(0);

        cache.CompleteRun();
        lohTrigger.NonBlockingCount.ShouldBe(1);

        // Calling CompleteRun/Dispose again is idempotent (no duplicate end-of-run compaction)
        cache.CompleteRun();
        cache.Dispose();
        lohTrigger.NonBlockingCount.ShouldBe(1);
    }

    [Fact]
    public void ActivePluginPinning_AndFarthestNextUseEviction_UnderSoftCeilingWithOfficialMasterTieBreak()
    {
        var officialBase = PluginKey.Parse("Skyrim.esm");
        var nearMaster = PluginKey.Parse("Near.esp");
        var farMaster = PluginKey.Parse("Far.esp");
        var tiedNonOfficial = PluginKey.Parse("TiedMod.esp");
        var triggerMaster = PluginKey.Parse("Trigger.esp");

        // Execution schedule:
        // 0: uses [officialBase, nearMaster, farMaster, tiedNonOfficial] (4 * 40 MiB = 160 MiB > 100 MiB soft ceiling, ALL PINNED!)
        // 1: uses [nearMaster] (nextUse = 1)
        // 2: uses [officialBase, tiedNonOfficial] (both nextUse = 2 -> tie-break keeps officialBase pinned longest!)
        // 3: uses [triggerMaster]
        // 4: uses [farMaster] (nextUse = 4 -> farthest next use!)
        var plan = BuildQueuePlan(
            ("P0.esp", [officialBase, nearMaster, farMaster, tiedNonOfficial]),
            ("P1.esp", [nearMaster]),
            ("P2.esp", [officialBase, tiedNonOfficial]),
            ("P3.esp", [triggerMaster]),
            ("P4.esp", [farMaster]));

        var opener = new FakeMasterEntryOpener(entrySizeBytes: 40 * MiB);
        var memoryProbe = new FakeMemoryStatusProbe(16 * GiB, 2 * GiB, 14 * GiB);
        var lohTrigger = new FakeLohCompactionTrigger();
        var options = new CleaningEngineOptions { MasterCacheSoftCeilingBytes = 100 * MiB };

        using var cache = CreateCache(
            plan,
            options,
            opener,
            memoryProbe,
            lohTrigger,
            officialBaseMasters: new HashSet<PluginKey> { officialBase });

        // While Plugin 0 is active, all 4 Masters (160 MiB > 100 MiB ceiling) are pinned and MUST NOT be evicted!
        using (var scope0 = cache.AcquirePluginScope(0, cancellationToken: TestContext.Current.CancellationToken))
        {
            scope0.OrderedMasters.Count.ShouldBe(4);
            cache.GetStats().CachedMasterCount.ShouldBe(4);
            cache.GetStats().EstimatedMemoryBytes.ShouldBe(160 * MiB);
            cache.GetStats().PressureEvictions.ShouldBe(0);
        }

        // Once Plugin 0 completes and unpins, soft ceiling (100 MiB) trims 160 MiB -> 80 MiB by evicting 2 Masters:
        // 1st victim: farMaster (nextUse=4, farthest!)
        // 2nd victim: tiedNonOfficial (nextUse=2, non-official loses tie-break to officialBase nextUse=2!)
        // Survivors: nearMaster (nextUse=1) and officialBase (nextUse=2, official!)
        cache.MarkPluginCompleted(0);

        opener.IsDisposed(farMaster).ShouldBeTrue();
        opener.IsDisposed(tiedNonOfficial).ShouldBeTrue();
        opener.IsDisposed(nearMaster).ShouldBeFalse();
        opener.IsDisposed(officialBase).ShouldBeFalse();

        var stats = cache.GetStats();
        stats.CachedMasterCount.ShouldBe(2);
        stats.EstimatedMemoryBytes.ShouldBe(80 * MiB);
        stats.PressureEvictions.ShouldBe(2);

        // Only 80 MiB reclaimed (< 128 MiB threshold) -> NO LOH compaction yet!
        lohTrigger.NonBlockingCount.ShouldBe(0);
    }

    [Fact]
    public void SystemMemoryPressureAbove85Percent_TrimsNonPinnedMastersAndCompactsLohAfter128MiBReclaimed()
    {
        var m1 = PluginKey.Parse("M1.esm");
        var m2 = PluginKey.Parse("M2.esm");
        var m3 = PluginKey.Parse("M3.esm");

        var plan = BuildQueuePlan(
            ("P0.esp", [m1, m2, m3]),
            ("P1.esp", [m1]),
            ("P2.esp", [m2]),
            ("P3.esp", [m3]));

        // Each Master = 70 MiB -> 3 Masters = 210 MiB, well under 1 GiB soft ceiling!
        var opener = new FakeMasterEntryOpener(entrySizeBytes: 70 * MiB);
        var memoryProbe = new FakeMemoryStatusProbe(totalRam: 8 * GiB, load: 1 * GiB, highThreshold: 10 * GiB);
        var lohTrigger = new FakeLohCompactionTrigger();

        using var cache = CreateCache(plan, new CleaningEngineOptions(), opener, memoryProbe, lohTrigger);

        using (var scope0 = cache.AcquirePluginScope(0, cancellationToken: TestContext.Current.CancellationToken))
        {
            // Flip system memory load to 86% while P0 is pinned: pinned entries must NOT be evicted!
            memoryProbe.MemoryLoadBytes = (long)(10 * GiB * 0.86);
            cache.GetStats().CachedMasterCount.ShouldBe(3);
        }

        // Complete P0 under 86% system memory pressure -> trims non-pinned Masters (210 MiB >= 128 MiB -> LOH compaction!)
        cache.MarkPluginCompleted(0);

        cache.GetStats().CachedMasterCount.ShouldBe(0);
        cache.GetStats().PressureEvictions.ShouldBe(3);
        opener.DisposalOrder.ShouldBe([m3, m2, m1]); // farthest-next-use order: P3 (m3) -> P2 (m2) -> P1 (m1)
        lohTrigger.NonBlockingCount.ShouldBe(1);
        lohTrigger.ForcedCount.ShouldBe(0);
    }

    [Fact]
    public void OpenHandleCapOf64_EvictsFarthestNextUseNonPinnedMastersAndNeverExceedsCap()
    {
        const int totalMasters = 70;
        var masters = Enumerable.Range(0, totalMasters)
            .Select(i => PluginKey.Parse($"Master_{i:D3}.esm"))
            .ToArray();

        // Schedule: first 70 plugins each open one distinct master, and all 70 masters have a second use
        // at execution index 70 + i (so Master_069 has the farthest next use, Master_000 has the nearest).
        var queueEntries = new List<(string, PluginKey[])>(totalMasters * 2);
        for (var i = 0; i < totalMasters; i++)
        {
            queueEntries.Add(($"First_{i:D3}.esp", [masters[i]]));
        }

        for (var i = 0; i < totalMasters; i++)
        {
            queueEntries.Add(($"Second_{i:D3}.esp", [masters[i]]));
        }

        var plan = BuildQueuePlan([.. queueEntries]);
        var opener = new FakeMasterEntryOpener(entrySizeBytes: 1 * MiB);
        var memoryProbe = new FakeMemoryStatusProbe(16 * GiB, 2 * GiB, 14 * GiB);
        var lohTrigger = new FakeLohCompactionTrigger();

        using var cache = CreateCache(plan, new CleaningEngineOptions(), opener, memoryProbe, lohTrigger);

        var maxObservedOpenHandles = 0;
        for (var i = 0; i < totalMasters; i++)
        {
            using (var _ = cache.AcquirePluginScope(i, cancellationToken: TestContext.Current.CancellationToken))
            {
                var openNow = cache.GetStats().OpenHandleCount;
                if (openNow > maxObservedOpenHandles)
                {
                    maxObservedOpenHandles = openNow;
                }

                openNow.ShouldBeLessThanOrEqualTo(MasterCachePolicyDefaults.DefaultMaxOpenMasterHandles);
            }

            cache.MarkPluginCompleted(i);
        }

        maxObservedOpenHandles.ShouldBe(64);
        cache.GetStats().MaxOpenHandles.ShouldBe(64);
        cache.GetStats().OpenHandleCount.ShouldBe(64);
        cache.GetStats().HandleCapEvictions.ShouldBe(totalMasters - 64);

        // Because Master_000..Master_063 have nearest next uses (70..133), Master_063..Master_068 were evicted
        // in farthest-next-use order before Master_000 was ever touched.
        opener.IsDisposed(masters[0]).ShouldBeFalse();
        opener.IsDisposed(masters[63]).ShouldBeTrue();
    }

    [Fact]
    public void FlushAllForOutOfMemoryRecovery_DisposesAllMastersForcesCompactingGcAndAllowsCleanContinuation()
    {
        var baseKey = PluginKey.Parse("Skyrim.esm");
        var extraKey = PluginKey.Parse("Extra.esp");

        var plan = BuildQueuePlan(
            ("P0.esp", [baseKey, extraKey]),
            ("P1.esp", [baseKey]));

        var opener = new FakeMasterEntryOpener(entrySizeBytes: 50 * MiB);
        var memoryProbe = new FakeMemoryStatusProbe(16 * GiB, 2 * GiB, 14 * GiB);
        var lohTrigger = new FakeLohCompactionTrigger();

        using var cache = CreateCache(plan, new CleaningEngineOptions(), opener, memoryProbe, lohTrigger);

        // Simulate OutOfMemoryException occurring mid-Plugin 0 while its scope is active
        using (var _ = cache.AcquirePluginScope(0, cancellationToken: TestContext.Current.CancellationToken))
        {
            cache.GetStats().CachedMasterCount.ShouldBe(2);
            cache.FlushAllForOutOfMemoryRecovery();
        }

        // Engine marks the OOM-failed Plugin 0 finished/skipped so remainingUseCount reflects its termination
        cache.MarkPluginSkipped(0);

        opener.IsDisposed(baseKey).ShouldBeTrue();
        opener.IsDisposed(extraKey).ShouldBeTrue();

        var statsAfterOom = cache.GetStats();
        statsAfterOom.CachedMasterCount.ShouldBe(0);
        statsAfterOom.OpenHandleCount.ShouldBe(0);
        statsAfterOom.EstimatedMemoryBytes.ShouldBe(0);
        statsAfterOom.OomFlushes.ShouldBe(1);
        statsAfterOom.LohCompactions.ShouldBe(1);
        lohTrigger.ForcedCount.ShouldBe(1);
        lohTrigger.NonBlockingCount.ShouldBe(0);

        // Next plugin in continue-on-error mode cleanly re-opens its needed Master
        using (var scope1 = cache.AcquirePluginScope(1, cancellationToken: TestContext.Current.CancellationToken))
        {
            scope1.OrderedMasters.ShouldBe([baseKey]);
            cache.GetStats().CachedMasterCount.ShouldBe(1);
        }

        cache.MarkPluginCompleted(1);
        cache.GetStats().CachedMasterCount.ShouldBe(0);
    }

    [Fact]
    public void AcquirePluginScope_CancellationMidLoad_ReleasesAllPinsCleanly()
    {
        var m1 = PluginKey.Parse("M1.esm");
        var m2 = PluginKey.Parse("M2.esm");

        var plan = BuildQueuePlan(
            ("P0.esp", [m1, m2]),
            ("P1.esp", [m1]));

        var opener = new FakeMasterEntryOpener(entrySizeBytes: 10 * MiB);
        var memoryProbe = new FakeMemoryStatusProbe(16 * GiB, 2 * GiB, 14 * GiB);
        var lohTrigger = new FakeLohCompactionTrigger();

        using var cache = CreateCache(plan, new CleaningEngineOptions(), opener, memoryProbe, lohTrigger);
        using var cts = new CancellationTokenSource();

        // Cancel right after M1 loads and before M2 opens
        Should.Throw<OperationCanceledException>(() =>
            cache.AcquirePluginScope(
                0,
                onLoadingMaster: key =>
                {
                    if (key == m2)
                    {
                        cts.Cancel();
                    }
                },
                cancellationToken: cts.Token));

        // M1 was loaded before cancellation; marking P0 and P1 skipped must immediately dispose M1
        // (proving M1 did NOT leak pinned on cancellation!)
        cache.MarkPluginSkipped(0);
        cache.MarkPluginSkipped(1);
        opener.IsDisposed(m1).ShouldBeTrue();
        cache.GetStats().CachedMasterCount.ShouldBe(0);
    }

    [Fact]
    public void MasterRunCacheFactory_ResolvesCleanlyFromMicrosoftDependencyInjection()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IMasterRunCacheFactory, MasterRunCacheFactory>();

        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IMasterRunCacheFactory>();
        factory.ShouldBeOfType<MasterRunCacheFactory>();

        var servicesWithLogger = new ServiceCollection();
        servicesWithLogger.AddSingleton<Microsoft.Extensions.Logging.ILoggerFactory>(
            Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
        servicesWithLogger.AddSingleton<IMasterRunCacheFactory, MasterRunCacheFactory>();

        using var providerWithLogger = servicesWithLogger.BuildServiceProvider();
        providerWithLogger.GetRequiredService<IMasterRunCacheFactory>().ShouldBeOfType<MasterRunCacheFactory>();
    }

    private static MasterRunCache CreateCache(
        CleaningQueuePlan plan,
        CleaningEngineOptions options,
        IMasterEntryOpener opener,
        IMemoryStatusProbe memoryProbe,
        ILohCompactionTrigger lohTrigger,
        IReadOnlySet<PluginKey>? officialBaseMasters = null)
    {
        var descriptor = Substitute.For<ITargetGameDescriptor>();
        descriptor.HardBlockedMasters.Returns([]);
        descriptor.OfficialImplicitMasters.Returns([]);

        var adapter = Substitute.For<IGameCleaningAdapter>();
        adapter.Game.Returns(TargetGame.SkyrimSE);
        adapter.DefaultGameRelease.Returns(GameRelease.SkyrimSE);
        adapter.Descriptor.Returns(descriptor);

        var factory = new MasterRunCacheFactory(memoryProbe, lohTrigger, opener);
        return (MasterRunCache)factory.CreateRunCache(
            adapter,
            new FileSystem(),
            plan,
            options,
            officialBaseMasters: officialBaseMasters);
    }

    private static CleaningQueuePlan BuildQueuePlan(params (string PluginFileName, PluginKey[] Masters)[] plugins)
    {
        var selectionOrder = new List<PluginKey>(plugins.Length);
        var entries = new List<CleaningQueuePlanEntry>(plugins.Length);

        for (var i = 0; i < plugins.Length; i++)
        {
            var pluginKey = PluginKey.Parse(plugins[i].PluginFileName);
            selectionOrder.Add(pluginKey);

            var targetPath = $@"C:\Data\{pluginKey.FileName}";
            var targetLoEntry = BuildLoadOrderEntry(pluginKey, targetPath, 100 + i, plugins[i].Masters);

            var masterLoEntries = plugins[i].Masters
                .Select((m, idx) => BuildLoadOrderEntry(m, $@"C:\Data\{m.FileName}", idx, Array.Empty<PluginKey>()))
                .ToArray();

            var orderedPlugins = new ResolvedLoadOrderEntry[masterLoEntries.Length + 1];
            Array.Copy(masterLoEntries, orderedPlugins, masterLoEntries.Length);
            orderedPlugins[^1] = targetLoEntry;

            var closure = TransitiveMasterClosure.Success(pluginKey, masterLoEntries, orderedPlugins);

            entries.Add(new CleaningQueuePlanEntry(
                Plugin: pluginKey,
                OriginalSelectionIndex: i,
                ExecutionIndex: i,
                LoadOrderEntry: targetLoEntry,
                TransitiveMasterClosure: closure,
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

    private sealed class FakeMemoryStatusProbe(long totalRam, long load, long highThreshold) : IMemoryStatusProbe
    {
        public long TotalAvailableMemoryBytes { get; set; } = totalRam;
        public long MemoryLoadBytes { get; set; } = load;
        public long HighMemoryLoadThresholdBytes { get; set; } = highThreshold;

        public MemoryStatusSnapshot GetMemoryStatus()
            => new(TotalAvailableMemoryBytes, MemoryLoadBytes, HighMemoryLoadThresholdBytes);
    }

    private sealed class FakeLohCompactionTrigger : ILohCompactionTrigger
    {
        public int NonBlockingCount { get; private set; }
        public int ForcedCount { get; private set; }

        public void RequestNonBlockingCompaction() => NonBlockingCount++;
        public void RequestForcedCompaction() => ForcedCount++;
    }

    private sealed class FakeMasterEntryOpener(long entrySizeBytes) : IMasterEntryOpener
    {
        private readonly Dictionary<PluginKey, bool> _disposedFlags = [];
        public List<PluginKey> DisposalOrder { get; } = [];

        public bool IsDisposed(PluginKey key)
            => _disposedFlags.TryGetValue(key, out var disposed) && disposed;

        public MasterCacheEntry OpenMaster(
            PluginKey masterKey,
            string filePath,
            IGameCleaningAdapter adapter,
            IFileSystem fileSystem,
            IReadOnlyCache<IModMasterStyledGetter, ModKey>? masterFlagsLookup,
            ILinkCache? precedingMastersLinkCache,
            Action<long> onMemoryDelta,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var modKey = masterKey.ToModKey();
            _disposedFlags[masterKey] = false;
            var overlay = Substitute.For<IModDisposeGetter>();
            overlay.ModKey.Returns(modKey);
            overlay.GameRelease.Returns(GameRelease.SkyrimSE);
            overlay.UsingLocalization.Returns(false);
            overlay.When(static x => x.Dispose()).Do(_ =>
            {
                if (!_disposedFlags[masterKey])
                {
                    _disposedFlags[masterKey] = true;
                    DisposalOrder.Add(masterKey);
                }
            });

            var linkCache = Substitute.For<ILinkCache>();
            var masterRefs = Substitute.For<IReadOnlySeparatedMasterPackage>();
            var headerInfo = new MasterFileHeaderInfo(
                modKey,
                GameRelease.SkyrimSE,
                masterRefs,
                modHeaderVersion: 1.71f,
                tes4TotalLength: 64,
                topLevelGrupsByType: new Dictionary<RecordType, IReadOnlyList<TopLevelGrupSpan>>());

            return new MasterCacheEntry(
                masterKey,
                filePath,
                fileSystem,
                overlay,
                linkCache,
                headerInfo,
                onMemoryDelta,
                initialEstimatedMemoryBytes: entrySizeBytes);
        }
    }
}
