using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Tests.Patching;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Engine;

public sealed class CleaningEngineQueuePolicyAndCancellationTests
{
    [Fact]
    public async Task ExecuteAsync_EnforcesSingleActiveRunGuard_PerRunScopeDisposal_AndLazyWarmupFallback()
    {
        using var harness = new CleaningEngineTestHarness();
        var (masterKey, targetKey, _) = CreateSimpleItmMod(harness, "Base.esm", "Target.esp");

        var enteredExecution = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseExecution = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Adapter.OnEvaluatingItm = _ =>
        {
            enteredExecution.TrySetResult();
            releaseExecution.Task.GetAwaiter().GetResult();
        };

        var createdScopes = 0;
        var disposedScopes = 0;

        // Register IMasterRunCacheFactory as SCOPED with an IDisposable wrapper: DI constructs it
        // inside CleaningEngine's per-run IServiceScope and disposes it when that scope disposes!
        using var cleanProvider = harness.BuildServiceProvider(services =>
        {
            services.AddScoped<Core.Adapters.MasterCache.IMasterRunCacheFactory>(_ =>
                new ScopedMasterCacheFactoryProbe(
                    harness.MasterCacheFactory,
                    () => Interlocked.Increment(ref createdScopes),
                    () => Interlocked.Increment(ref disposedScopes)));
        });

        var engine = cleanProvider.GetRequiredService<ICleaningEngine>();

        // Never called TriggerBackgroundWarmup() — ExecuteAsync must perform lazy warmup fallback.
        harness.Adapter.WarmupCallCount.ShouldBe(0);

        var firstRunTask = Task.Run(() => engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(targetKey.FileName)],
                Mode = CleaningMode.DryRun
            }));

        await enteredExecution.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        engine.IsRunning.ShouldBeTrue();
        Volatile.Read(ref createdScopes).ShouldBe(1);
        Volatile.Read(ref disposedScopes).ShouldBe(0);

        // Second concurrent ExecuteAsync MUST throw InvalidOperationException immediately.
        await Should.ThrowAsync<InvalidOperationException>(() => engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(targetKey.FileName)],
                Mode = CleaningMode.DryRun
            }));

        releaseExecution.TrySetResult();
        var report = await firstRunTask;

        engine.IsRunning.ShouldBeFalse();
        Volatile.Read(ref createdScopes).ShouldBe(1);
        Volatile.Read(ref disposedScopes).ShouldBe(1);
        harness.Adapter.WarmupCallCount.ShouldBeGreaterThanOrEqualTo(1);
        report.WouldCleanCount.ShouldBe(1);
        harness.MasterCacheFactory.CompleteRunCount.ShouldBe(1);
        harness.MasterCacheFactory.DisposeCount.ShouldBe(1);

        // Subsequent sequential run succeeds cleanly once IsRunning resets and disposes a second scope.
        harness.Adapter.OnEvaluatingItm = null;
        var secondReport = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(targetKey.FileName)],
                Mode = CleaningMode.DryRun
            },
            cancellationToken: TestContext.Current.CancellationToken);

        secondReport.WouldCleanCount.ShouldBe(1);
        Volatile.Read(ref createdScopes).ShouldBe(2);
        Volatile.Read(ref disposedScopes).ShouldBe(2);
        _ = masterKey;
    }

    [Fact]
    public async Task ExecuteAsync_CorruptSkipList_FailsClosedWithoutModifyingFiles()
    {
        using var harness = new CleaningEngineTestHarness();
        var (_, targetKey, targetPath) = CreateSimpleItmMod(harness, "Base.esm", "Target.esp");
        var originalBytes = File.ReadAllBytes(targetPath);

        File.WriteAllText(harness.AppPaths.SkipListFilePath, "{ invalid json !!!");

        using var provider = harness.BuildServiceProvider();
        var engine = provider.GetRequiredService<ICleaningEngine>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(targetKey.FileName)],
                Mode = CleaningMode.LiveClean
            },
            cancellationToken: TestContext.Current.CancellationToken);

        report.FatalError.ShouldNotBeNullOrWhiteSpace();
        report.NotRunCount.ShouldBe(1);
        report.CleanedCount.ShouldBe(0);
        File.ReadAllBytes(targetPath).ShouldBe(originalBytes);
    }

    [Fact]
    public async Task ExecuteAsync_TempSpillDiskFull_AbortsRemainingQueueWithFatalError()
    {
        using var harness = new CleaningEngineTestHarness();
        var (_, firstKey, _) = CreateSimpleItmMod(harness, "Base.esm", "FirstSpill.esp");
        var secondKey = ModKey.FromNameAndExtension("SecondSpill.esp");
        var baseOverlay = SkyrimMod.CreateFromBinaryOverlay(Path.Combine(harness.DataDir, "Base.esm"), SkyrimRelease.SkyrimSE);
        var secondMod = new SkyrimMod(secondKey, SkyrimRelease.SkyrimSE);
        secondMod.ModHeader.MasterReferences.Add(new MasterReference { Master = ModKey.FromNameAndExtension("Base.esm") });
        secondMod.Weapons.Add(baseOverlay.Weapons.First().DeepCopy());
        baseOverlay.Dispose();
        harness.WriteMod(secondMod);

        var failingSpillStreamFactory = Substitute.For<ISpillFileStreamFactory>();
        failingSpillStreamFactory.CreateWriteStream(Arg.Any<string>(), Arg.Any<long>())
            .Returns(_ => throw new IOException("Disk full", unchecked((int)0x80070070)));

        // Force spill threshold to 1 byte so Pass 1 immediately triggers temp spill disk-full!
        using var provider = harness.BuildServiceProvider(
            services => services.AddSingleton(failingSpillStreamFactory),
            engineOptions: new CleaningEngineOptions { PassSpillThresholdBytes = 1 });
        var engine = provider.GetRequiredService<ICleaningEngine>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(firstKey.FileName), PluginKey.Parse(secondKey.FileName)],
                Mode = CleaningMode.DryRun,
                StopOnFirstError = false
            },
            cancellationToken: TestContext.Current.CancellationToken);

        report.FatalError.ShouldNotBeNullOrWhiteSpace();
        report.FatalError.ShouldContain("disk space");
        report.FailedCount.ShouldBe(1);
        report.NotRunCount.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_AppliesAppSettingsCacheOverridesWhenDiOptionsAreNull()
    {
        using var harness = new CleaningEngineTestHarness();
        var (_, targetKey, _) = CreateSimpleItmMod(harness, "Base.esm", "SettingsTarget.esp");

        using var provider = harness.BuildServiceProvider();
        var settingsService = provider.GetRequiredService<ISettingsService>();
        await settingsService.UpdateAsync(
            s => s with
            {
                MasterCacheSoftCeilingBytes = 512L * 1024 * 1024,
                MaxOpenMasterHandles = 24
            },
            TestContext.Current.CancellationToken);

        var engine = provider.GetRequiredService<ICleaningEngine>();
        _ = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(targetKey.FileName)],
                Mode = CleaningMode.DryRun
            },
            cancellationToken: TestContext.Current.CancellationToken);

        harness.MasterCacheFactory.LastReceivedOptions.ShouldNotBeNull();
        harness.MasterCacheFactory.LastReceivedOptions.MasterCacheSoftCeilingBytes.ShouldBe(512L * 1024 * 1024);
        harness.MasterCacheFactory.LastReceivedOptions.MaxOpenMasterHandles.ShouldBe(24);
    }

    [Fact]
    public async Task ExecuteAsync_CancellationDuringPreFlightLootLoad_ReturnsCancelledPartialReportWithNotRunAndEmitsRunCompleted()
    {
        using var harness = new CleaningEngineTestHarness();
        var (_, targetKey, _) = CreateSimpleItmMod(harness, "Base.esm", "PreFlightCancel.esp");

        using var cts = new CancellationTokenSource();
        var lootMock = Substitute.For<ILootMetadataService>();
        lootMock.LoadAsync(TargetGame.SkyrimSE, Arg.Any<LootLoadOptions?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                cts.Cancel();
                call.ArgAt<CancellationToken>(2).ThrowIfCancellationRequested();
                return Task.FromResult<LootMetadataSnapshot>(null!);
            });

        using var provider = harness.BuildServiceProvider(services => services.AddSingleton(lootMock));
        var engine = provider.GetRequiredService<ICleaningEngine>();
        var recorder = new SynchronousProgressRecorder();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(targetKey.FileName)],
                Mode = CleaningMode.LiveClean
            },
            recorder,
            cts.Token);

        report.WasCancelled.ShouldBeTrue();
        report.FatalError.ShouldBeNull();
        report.NotRunCount.ShouldBe(1);
        report.Results.Single().Status.ShouldBe(CleaningStatus.NotRun);
        recorder.Events.Last().ShouldBeOfType<RunCompletedProgressEvent>();
    }

    [Fact]
    public async Task ExecuteAsync_EnforcesHardBlockedMasters_SkipListRules_AndAllowsDownstreamDependent()
    {
        using var harness = new CleaningEngineTestHarness();

        // Skyrim.esm is a Hard-Blocked Master.
        var skyrimKey = ModKey.FromNameAndExtension("Skyrim.esm");
        var userSkippedKey = ModKey.FromNameAndExtension("UserSkipped.esp");
        var cleanableChildKey = ModKey.FromNameAndExtension("CleanableChild.esp");

        var skyrim = new SkyrimMod(skyrimKey, SkyrimRelease.SkyrimSE);
        var w = skyrim.Weapons.AddNew("IronSword");
        w.Name = "Iron Sword";

        var userSkipped = new SkyrimMod(userSkippedKey, SkyrimRelease.SkyrimSE);
        userSkipped.ModHeader.MasterReferences.Add(new MasterReference { Master = skyrimKey });
        userSkipped.Weapons.Add(w.DeepCopy()); // ITM, but must be skipped by user rule!

        var child = new SkyrimMod(cleanableChildKey, SkyrimRelease.SkyrimSE);
        child.ModHeader.MasterReferences.Add(new MasterReference { Master = skyrimKey });
        child.Weapons.Add(w.DeepCopy()); // ITM — MUST run even though Skyrim.esm was skipped!

        harness.WriteMod(skyrim);
        harness.WriteMod(userSkipped);
        harness.WriteMod(child);

        using var provider = harness.BuildServiceProvider();
        var skipList = provider.GetRequiredService<ISkipListService>();
        await skipList.AddUserSkipRuleAsync(
            SkipRuleScope.Game,
            TargetGame.SkyrimSE,
            userSkippedKey.FileName,
            SkipRuleMatchKind.Exact,
            "User excluded mod",
            TestContext.Current.CancellationToken);

        var engine = provider.GetRequiredService<ICleaningEngine>();
        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins =
                [
                    PluginKey.Parse(skyrimKey.FileName),
                    PluginKey.Parse(userSkippedKey.FileName),
                    PluginKey.Parse(cleanableChildKey.FileName)
                ],
                Mode = CleaningMode.DryRun
            },
            cancellationToken: TestContext.Current.CancellationToken);

        report.SkippedCount.ShouldBe(2);
        report.WouldCleanCount.ShouldBe(1);

        var skyrimResult = report.Results.Single(r => r.Plugin == PluginKey.Parse(skyrimKey.FileName));
        skyrimResult.Status.ShouldBe(CleaningStatus.Skipped);
        skyrimResult.SkipReason.ShouldBe(SkipListEvaluation.HardBlockedMasterReason);

        var userSkippedResult = report.Results.Single(r => r.Plugin == PluginKey.Parse(userSkippedKey.FileName));
        userSkippedResult.Status.ShouldBe(CleaningStatus.Skipped);
        userSkippedResult.SkipReason.ShouldNotBeNullOrWhiteSpace();

        var childResult = report.Results.Single(r => r.Plugin == PluginKey.Parse(cleanableChildKey.FileName));
        childResult.Status.ShouldBe(CleaningStatus.WouldClean);
        childResult.ItmCount.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_OptInSkipLootVerifiedClean_SkipsKnownCleanOnlyWhenEnabled()
    {
        using var harness = new CleaningEngineTestHarness();
        var (_, targetKey, _) = CreateSimpleItmMod(harness, "Base.esm", "LootVerified.esp");
        var targetPlugin = PluginKey.Parse(targetKey.FileName);

        LootMetadataSnapshot snapshot;
        using (var baseProvider = harness.BuildServiceProvider())
        {
            var realLoot = baseProvider.GetRequiredService<ILootMetadataService>();
            snapshot = await realLoot.LoadAsync(TargetGame.SkyrimSE, cancellationToken: TestContext.Current.CancellationToken);
        }

        var lootMock = Substitute.For<ILootMetadataService>();

        lootMock.LoadAsync(TargetGame.SkyrimSE, Arg.Any<LootLoadOptions?>(), Arg.Any<CancellationToken>())
            .Returns(snapshot);
        lootMock.EvaluatePluginAsync(snapshot, targetPlugin, Arg.Any<string>(), true, Arg.Any<CancellationToken>())
            .Returns(new PluginLootEvaluation
            {
                Plugin = targetPlugin,
                Status = LootCleaningStatus.KnownClean,
                ComputedCrc32 = 0x12345678u
            });

        using var provider = harness.BuildServiceProvider(services =>
        {
            services.AddSingleton(lootMock);
        });
        var engine = provider.GetRequiredService<ICleaningEngine>();

        // Opt-in enabled -> Skipped!
        var skippedReport = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [targetPlugin],
                Mode = CleaningMode.DryRun,
                SkipLootVerifiedClean = true
            },
            cancellationToken: TestContext.Current.CancellationToken);

        skippedReport.SkippedCount.ShouldBe(1);
        skippedReport.Results.Single().Status.ShouldBe(CleaningStatus.Skipped);
        skippedReport.Results.Single().LootStatus.ShouldBe(LootCleaningStatus.KnownClean);
        skippedReport.Results.Single().SkipReason.ShouldBe("Verified clean by LOOT");

        // Opt-in disabled -> Still analyzed and detected!
        var analyzedReport = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [targetPlugin],
                Mode = CleaningMode.DryRun,
                SkipLootVerifiedClean = false
            },
            cancellationToken: TestContext.Current.CancellationToken);

        analyzedReport.WouldCleanCount.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_ContinueOnError_AutoSkipsDependentsOfFailedMaster_WhileStopOnFirstErrorHalts()
    {
        using var harness = new CleaningEngineTestHarness();

        var baseKey = ModKey.FromNameAndExtension("Base.esm");
        var brokenMasterKey = ModKey.FromNameAndExtension("BrokenMaster.esm");
        var dependentKey = ModKey.FromNameAndExtension("Dependent.esp");
        var independentKey = ModKey.FromNameAndExtension("Independent.esp");

        var baseMod = new SkyrimMod(baseKey, SkyrimRelease.SkyrimSE);
        var w = baseMod.Weapons.AddNew("IronSword");
        w.Name = "Iron Sword";
        harness.WriteMod(baseMod);

        // BrokenMaster.esm has valid TES4 header (passes pre-flight) but corrupt/truncated GRUP body -> fails at runtime!
        var brokenTes4 = BinaryPluginTestBuilder.BuildTes4(
            flags: BinaryPluginTestBuilder.EsmFlag,
            numRecords: 2,
            masters: [baseKey.FileName]);
        var truncatedGrup = new byte[] { (byte)'G', (byte)'R', (byte)'U', (byte)'P', 0xFF, 0x00, 0x00, 0x00, 0x00, 0x00 };
        harness.WriteRawPlugin(brokenMasterKey.FileName, BinaryPluginTestBuilder.Combine(brokenTes4, truncatedGrup));

        var dependent = new SkyrimMod(dependentKey, SkyrimRelease.SkyrimSE);
        dependent.ModHeader.MasterReferences.Add(new MasterReference { Master = baseKey });
        dependent.ModHeader.MasterReferences.Add(new MasterReference { Master = brokenMasterKey });
        dependent.Weapons.Add(w.DeepCopy());
        harness.WriteMod(dependent);

        var independent = new SkyrimMod(independentKey, SkyrimRelease.SkyrimSE);
        independent.ModHeader.MasterReferences.Add(new MasterReference { Master = baseKey });
        independent.Weapons.Add(w.DeepCopy());
        harness.WriteMod(independent);

        using var provider = harness.BuildServiceProvider();
        var engine = provider.GetRequiredService<ICleaningEngine>();

        // Continue-on-error (default): BrokenMaster fails, Dependent auto-skips, Independent cleans!
        var continueReport = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins =
                [
                    PluginKey.Parse(brokenMasterKey.FileName),
                    PluginKey.Parse(dependentKey.FileName),
                    PluginKey.Parse(independentKey.FileName)
                ],
                Mode = CleaningMode.DryRun,
                StopOnFirstError = false
            },
            cancellationToken: TestContext.Current.CancellationToken);

        var summary = string.Join("; ", continueReport.Results.Select(r => $"{r.Plugin.FileName}:{r.Status}({r.ErrorMessage ?? r.SkipReason})"));
        continueReport.FailedCount.ShouldBe(1, summary);
        continueReport.SkippedCount.ShouldBe(1, summary);
        continueReport.WouldCleanCount.ShouldBe(1, summary);

        var depResult = continueReport.Results.Single(r => r.Plugin == PluginKey.Parse(dependentKey.FileName));
        depResult.Status.ShouldBe(CleaningStatus.Skipped);
        depResult.SkipReason.ShouldBe($"Prerequisite Master failed: {brokenMasterKey.FileName}");

        // Stop-on-first-error: BrokenMaster fails, Dependent and Independent become NotRun!
        var stopReport = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins =
                [
                    PluginKey.Parse(brokenMasterKey.FileName),
                    PluginKey.Parse(dependentKey.FileName),
                    PluginKey.Parse(independentKey.FileName)
                ],
                Mode = CleaningMode.DryRun,
                StopOnFirstError = true
            },
            cancellationToken: TestContext.Current.CancellationToken);

        stopReport.FailedCount.ShouldBe(1);
        stopReport.NotRunCount.ShouldBe(2);
        stopReport.WouldCleanCount.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_OutOfMemoryException_FlushesMasterCacheAndContinuesToNextIndependentPlugin()
    {
        using var harness = new CleaningEngineTestHarness();
        var (_, plugin1Key, _) = CreateSimpleItmMod(harness, "Base.esm", "OomPlugin.esp");

        var plugin2Key = ModKey.FromNameAndExtension("HealthyPlugin.esp");
        var baseOverlay = SkyrimMod.CreateFromBinaryOverlay(Path.Combine(harness.DataDir, "Base.esm"), SkyrimRelease.SkyrimSE);
        var baseWeapon = baseOverlay.Weapons.First();
        var plugin2 = new SkyrimMod(plugin2Key, SkyrimRelease.SkyrimSE);
        plugin2.ModHeader.MasterReferences.Add(new MasterReference { Master = ModKey.FromNameAndExtension("Base.esm") });
        plugin2.Weapons.Add(baseWeapon.DeepCopy());
        baseOverlay.Dispose();
        harness.WriteMod(plugin2);

        var threwOnce = false;
        harness.Adapter.OnEvaluatingItm = _ =>
        {
            if (!threwOnce)
            {
                threwOnce = true;
                throw new OutOfMemoryException("Simulated memory exhaustion");
            }
        };

        using var provider = harness.BuildServiceProvider();
        var engine = provider.GetRequiredService<ICleaningEngine>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(plugin1Key.FileName), PluginKey.Parse(plugin2Key.FileName)],
                Mode = CleaningMode.DryRun,
                StopOnFirstError = false
            },
            cancellationToken: TestContext.Current.CancellationToken);

        harness.MasterCacheFactory.OomFlushCount.ShouldBe(1);
        report.FailedCount.ShouldBe(1);
        report.WouldCleanCount.ShouldBe(1);
        report.Results[0].Status.ShouldBe(CleaningStatus.Failed);
        report.Results[0].ErrorMessage.ShouldNotBeNull().ShouldContain("Out of memory");
        report.Results[1].Status.ShouldBe(CleaningStatus.WouldClean);
    }

    [Fact]
    public async Task ExecuteAsync_MidPluginCancellation_ProducesCancelledAndNotRunWithoutCorruptingDisk()
    {
        using var harness = new CleaningEngineTestHarness();

        var baseKey = ModKey.FromNameAndExtension("Base.esm");
        var firstKey = ModKey.FromNameAndExtension("LargeFirst.esp");
        var secondKey = ModKey.FromNameAndExtension("SecondPending.esp");

        var baseMod = new SkyrimMod(baseKey, SkyrimRelease.SkyrimSE);
        var firstMod = new SkyrimMod(firstKey, SkyrimRelease.SkyrimSE);
        firstMod.ModHeader.MasterReferences.Add(new MasterReference { Master = baseKey });

        // Add 300 overridden weapons so the 256-record cooperative cancellation checkpoint fires mid-Plugin!
        for (var i = 0; i < 300; i++)
        {
            var w = baseMod.Weapons.AddNew($"Sword_{i:D3}");
            w.Name = $"Sword {i}";
            firstMod.Weapons.Add(w.DeepCopy());
        }

        var secondMod = new SkyrimMod(secondKey, SkyrimRelease.SkyrimSE);
        secondMod.ModHeader.MasterReferences.Add(new MasterReference { Master = baseKey });
        secondMod.Weapons.Add(baseMod.Weapons.First().DeepCopy());

        harness.WriteMod(baseMod);
        var firstPath = harness.WriteMod(firstMod);
        var secondPath = harness.WriteMod(secondMod);
        var firstOriginalBytes = File.ReadAllBytes(firstPath);
        var secondOriginalBytes = File.ReadAllBytes(secondPath);

        using var cts = new CancellationTokenSource();
        var evaluatedCount = 0;
        harness.Adapter.OnEvaluatingItm = _ =>
        {
            if (++evaluatedCount == 100)
            {
                cts.Cancel();
            }
        };

        using var provider = harness.BuildServiceProvider();
        var engine = provider.GetRequiredService<ICleaningEngine>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(firstKey.FileName), PluginKey.Parse(secondKey.FileName)],
                Mode = CleaningMode.LiveClean,
                CreateBackup = true
            },
            cancellationToken: cts.Token);

        report.WasCancelled.ShouldBeTrue();
        report.CancelledCount.ShouldBe(1);
        report.NotRunCount.ShouldBe(1);
        report.Results[0].Plugin.ShouldBe(PluginKey.Parse(firstKey.FileName));
        report.Results[0].Status.ShouldBe(CleaningStatus.Cancelled);
        report.Results[1].Plugin.ShouldBe(PluginKey.Parse(secondKey.FileName));
        report.Results[1].Status.ShouldBe(CleaningStatus.NotRun);

        // Neither file may be corrupted or modified on disk, and no leftover temp files remain.
        File.ReadAllBytes(firstPath).ShouldBe(firstOriginalBytes);
        File.ReadAllBytes(secondPath).ShouldBe(secondOriginalBytes);
        Directory.GetFiles(harness.DataDir, "*.tmp").ShouldBeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_EmitsSynchronousOrderedProgressWithIndeterminateLoadingNonCancellableCommitAndThrottling()
    {
        using var harness = new CleaningEngineTestHarness();

        var baseKey = ModKey.FromNameAndExtension("Base.esm");
        var firstKey = ModKey.FromNameAndExtension("First.esp");
        var secondKey = ModKey.FromNameAndExtension("Second.esp");

        var baseMod = new SkyrimMod(baseKey, SkyrimRelease.SkyrimSE);
        var firstMod = new SkyrimMod(firstKey, SkyrimRelease.SkyrimSE);
        firstMod.ModHeader.MasterReferences.Add(new MasterReference { Master = baseKey });

        // 600 weapons so we cross multiple 256-record checkpoints with fake clock advances.
        for (var i = 0; i < 600; i++)
        {
            var w = baseMod.Weapons.AddNew($"Blade_{i:D3}");
            w.Name = $"Blade {i}";
            firstMod.Weapons.Add(w.DeepCopy());
        }

        var secondMod = new SkyrimMod(secondKey, SkyrimRelease.SkyrimSE);
        secondMod.ModHeader.MasterReferences.Add(new MasterReference { Master = baseKey });
        secondMod.Weapons.Add(baseMod.Weapons.First().DeepCopy());

        harness.WriteMod(baseMod);
        harness.WriteMod(firstMod);
        harness.WriteMod(secondMod);

        using var cts = new CancellationTokenSource();
        var recorder = new SynchronousProgressRecorder();

        // Advance time only 10 ms per record -> should throttle rapid ticks to >= 100 ms spacing.
        var evalCounter = 0;
        harness.Adapter.OnEvaluatingItm = _ =>
        {
            evalCounter++;
            if (evalCounter == 260)
            {
                harness.TimeProvider.Advance(TimeSpan.FromMilliseconds(20)); // < 100 ms -> throttled!
            }
            else if (evalCounter == 520)
            {
                harness.TimeProvider.Advance(TimeSpan.FromMilliseconds(150)); // >= 100 ms -> emitted!
            }
        };

        // Trigger cancellation DURING the non-cancellable atomic replace window on First.esp!
        // First.esp MUST finish cleanly as Cleaned, and Second.esp MUST become NotRun!
        recorder.OnReport = evt =>
        {
            if (evt is PluginPhaseProgressEvent { Phase: CleaningPhase.Committing, IsNonCancellable: true })
            {
                cts.Cancel();
            }
        };

        using var provider = harness.BuildServiceProvider();
        var engine = provider.GetRequiredService<ICleaningEngine>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(firstKey.FileName), PluginKey.Parse(secondKey.FileName)],
                Mode = CleaningMode.LiveClean,
                CreateBackup = true
            },
            recorder,
            cts.Token);

        // First.esp completed its non-cancellable atomic commit; Second.esp did not start.
        report.WasCancelled.ShouldBeTrue();
        report.CleanedCount.ShouldBe(1);
        report.NotRunCount.ShouldBe(1);
        report.Results[0].Status.ShouldBe(CleaningStatus.Cleaned);
        report.Results[1].Status.ShouldBe(CleaningStatus.NotRun);

        // Verify strict lifecycle ordering and key flags.
        recorder.Events.First().ShouldBeOfType<PreFlightProgressEvent>();
        recorder.Events.OfType<RunStartedProgressEvent>().ShouldNotBeEmpty();
        recorder.Events.OfType<PluginStartedProgressEvent>().ShouldNotBeEmpty();
        recorder.Events.OfType<PluginPhaseProgressEvent>().ShouldContain(e => e.Phase == CleaningPhase.LoadingMasters && e.IsIndeterminate);
        recorder.Events.OfType<PluginPhaseProgressEvent>().ShouldContain(e => e.Phase == CleaningPhase.BackingUp);
        recorder.Events.OfType<PluginPhaseProgressEvent>().ShouldContain(e => e.Phase == CleaningPhase.Committing && e.IsNonCancellable);
        recorder.Events.Last().ShouldBeOfType<RunCompletedProgressEvent>();

        // Verify intra-pass throttling (we should have initial + >=100ms tick + final tick, not 600 ticks!).
        var pass1AnalysisEvents = recorder.Events
            .OfType<PluginPhaseProgressEvent>()
            .Where(e => e.Phase == CleaningPhase.AnalyzingPass && e.PassNumber == 1)
            .ToList();
        pass1AnalysisEvents.Count.ShouldBeGreaterThanOrEqualTo(2);
        pass1AnalysisEvents.Count.ShouldBeLessThan(10);
        pass1AnalysisEvents.Last().Processed.ShouldBe(600);
        pass1AnalysisEvents.Last().Total.ShouldBe(600);

        // Verify OverallProgress stays in [0.0, 1.0].
        foreach (var evt in recorder.Events)
        {
            evt.OverallProgress.ShouldBeGreaterThanOrEqualTo(0.0);
            evt.OverallProgress.ShouldBeLessThanOrEqualTo(1.0);
        }
    }

    private static (ModKey MasterKey, ModKey TargetKey, string TargetPath) CreateSimpleItmMod(
        CleaningEngineTestHarness harness,
        string masterFileName,
        string targetFileName)
    {
        var masterKey = ModKey.FromNameAndExtension(masterFileName);
        var targetKey = ModKey.FromNameAndExtension(targetFileName);

        var master = new SkyrimMod(masterKey, SkyrimRelease.SkyrimSE);
        var w = master.Weapons.AddNew("IronSword");
        w.Name = "Iron Sword";

        var target = new SkyrimMod(targetKey, SkyrimRelease.SkyrimSE);
        target.ModHeader.MasterReferences.Add(new MasterReference { Master = masterKey });
        target.Weapons.Add(w.DeepCopy()); // ITM!
        target.Weapons.AddNew("KeepMeSword");

        harness.WriteMod(master);
        var targetPath = harness.WriteMod(target);
        return (masterKey, targetKey, targetPath);
    }

    private sealed class ScopedMasterCacheFactoryProbe : Core.Adapters.MasterCache.IMasterRunCacheFactory, IDisposable
    {
        private readonly Core.Adapters.MasterCache.IMasterRunCacheFactory _inner;
        private readonly Action _onDispose;

        public ScopedMasterCacheFactoryProbe(
            Core.Adapters.MasterCache.IMasterRunCacheFactory inner,
            Action onCreate,
            Action onDispose)
        {
            _inner = inner;
            _onDispose = onDispose;
            onCreate();
        }

        public Core.Adapters.MasterCache.IMasterRunCache CreateRunCache(
            Core.Adapters.IGameCleaningAdapter adapter,
            System.IO.Abstractions.IFileSystem fileSystem,
            CleaningQueuePlan queuePlan,
            CleaningEngineOptions options,
            Noggog.IReadOnlyCache<Mutagen.Bethesda.Plugins.Records.IModMasterStyledGetter, ModKey>? masterFlagsLookup = null,
            Func<PluginKey, string>? masterPathResolver = null,
            IReadOnlySet<PluginKey>? officialBaseMasters = null)
            => _inner.CreateRunCache(adapter, fileSystem, queuePlan, options, masterFlagsLookup, masterPathResolver, officialBaseMasters);

        public void Dispose() => _onDispose();
    }
}
