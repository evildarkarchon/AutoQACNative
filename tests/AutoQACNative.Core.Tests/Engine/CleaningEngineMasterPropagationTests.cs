using System.IO.Compression;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Engine;

public sealed class CleaningEngineMasterPropagationTests
{
    [Fact]
    public async Task ExecuteAsync_DryRun_ChainsCleanedMasterToDownstreamDependentWithoutModifyingData()
    {
        using var harness = new CleaningEngineTestHarness();
        var (_, masterAKey, childBKey, masterAPath, childBPath) = CreateStrictPropagationScenario(harness);

        var masterAOriginalBytes = File.ReadAllBytes(masterAPath);
        var childBOriginalBytes = File.ReadAllBytes(childBPath);

        using var provider = harness.BuildServiceProvider();
        var engine = provider.GetRequiredService<ICleaningEngine>();
        var progressRecorder = new SynchronousProgressRecorder();

        // Queue dependent ChildB BEFORE MasterA to verify topological Master-before-dependent reordering.
        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(childBKey.FileName), PluginKey.Parse(masterAKey.FileName)],
                Mode = CleaningMode.DryRun
            },
            progressRecorder,
            TestContext.Current.CancellationToken);

        report.WasCancelled.ShouldBeFalse();
        report.FatalError.ShouldBeNull();
        report.WouldCleanCount.ShouldBe(2);

        var runStarted = progressRecorder.Events.OfType<RunStartedProgressEvent>().Single();
        runStarted.WasReordered.ShouldBeTrue();
        runStarted.ExecutionOrder.ShouldBe([PluginKey.Parse(masterAKey.FileName), PluginKey.Parse(childBKey.FileName)]);

        var masterResult = report.Results[0];
        var childResult = report.Results[1];

        // MasterA repairs deleted REFR in Pass 1 (UDR) -> removes REFR in Pass 2 -> removes CELL in Pass 3.
        masterResult.Plugin.ShouldBe(PluginKey.Parse(masterAKey.FileName));
        masterResult.Status.ShouldBe(CleaningStatus.WouldClean);
        masterResult.UdrCount.ShouldBe(1);
        masterResult.ItmCount.ShouldBe(2);

        // ChildB ONLY sees its REFR & CELL as ITM because cleaned MasterA no longer has the conflicting deleted REFR!
        // (Against stale pre-clean MasterA, ChildB would be a reverting override with 0 ITMs!)
        childResult.Plugin.ShouldBe(PluginKey.Parse(childBKey.FileName));
        childResult.Status.ShouldBe(CleaningStatus.WouldClean);
        childResult.ItmCount.ShouldBe(2);

        harness.MasterCacheFactory.InvalidatedMasters.ShouldContain(PluginKey.Parse(masterAKey.FileName));

        // Data/ MUST remain 100% untouched on disk!
        File.ReadAllBytes(masterAPath).ShouldBe(masterAOriginalBytes);
        File.ReadAllBytes(childBPath).ShouldBe(childBOriginalBytes);
    }

    [Fact]
    public async Task ExecuteAsync_LiveCleanInPlace_PropagatesCleanedMasterAndRecordsBackupMasterDependencies()
    {
        using var harness = new CleaningEngineTestHarness();
        var (_, masterAKey, childBKey, masterAPath, childBPath) = CreateStrictPropagationScenario(harness);

        using var provider = harness.BuildServiceProvider();
        var engine = provider.GetRequiredService<ICleaningEngine>();
        var backupService = provider.GetRequiredService<IBackupService>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(childBKey.FileName), PluginKey.Parse(masterAKey.FileName)],
                Mode = CleaningMode.LiveClean,
                CreateBackup = true
            },
            cancellationToken: TestContext.Current.CancellationToken);

        report.CleanedCount.ShouldBe(2);
        report.BackupDirectory.ShouldNotBeNullOrWhiteSpace();
        harness.MasterCacheFactory.InvalidatedMasters.ShouldContain(PluginKey.Parse(masterAKey.FileName));

        // ChildB must have removed both REFR and CELL (impossible unless it read cleaned MasterA!).
        report.Results[1].ItmCount.ShouldBe(2);

        using (var cleanedMaster = SkyrimMod.CreateFromBinaryOverlay(masterAPath, SkyrimRelease.SkyrimSE))
        {
            cleanedMaster.Cells.Records.Count.ShouldBe(0);
            cleanedMaster.Weapons.Count.ShouldBe(1);
        }

        using (var cleanedChild = SkyrimMod.CreateFromBinaryOverlay(childBPath, SkyrimRelease.SkyrimSE))
        {
            cleanedChild.Cells.Records.Count.ShouldBe(0);
            cleanedChild.Weapons.Count.ShouldBe(1);
        }

        var runs = await backupService.ListRunsAsync(TargetGame.SkyrimSE, harness.DataDir, cancellationToken: TestContext.Current.CancellationToken);
        var childBackup = runs.Runs.Single().Manifest.Plugins.Single(p => p.PluginFileName.Equals(childBKey.FileName, StringComparison.OrdinalIgnoreCase));
        childBackup.CleanedMasterDependencies.ShouldContain(masterAKey.FileName.String);
    }

    [Fact]
    public async Task ExecuteAsync_LiveCleanAlternateOutputZip_PropagatesCleanedMasterAndKeepsDataUntouched()
    {
        using var harness = new CleaningEngineTestHarness();
        var (_, masterAKey, childBKey, masterAPath, childBPath) = CreateStrictPropagationScenario(harness);

        var masterAOriginalBytes = File.ReadAllBytes(masterAPath);
        var childBOriginalBytes = File.ReadAllBytes(childBPath);

        using var provider = harness.BuildServiceProvider();
        var engine = provider.GetRequiredService<ICleaningEngine>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(masterAKey.FileName), PluginKey.Parse(childBKey.FileName)],
                Mode = CleaningMode.LiveClean,
                AlternateOutputDirectory = harness.AltOutputDir,
                AlternateOutputAsZip = true
            },
            cancellationToken: TestContext.Current.CancellationToken);

        report.CleanedCount.ShouldBe(2);
        report.Results[1].ItmCount.ShouldBe(2); // Proves ChildB read cleaned MasterA from AltOutput redirect!
        report.AlternateOutputPath.ShouldNotBeNullOrWhiteSpace();
        File.Exists(report.AlternateOutputPath).ShouldBeTrue();
        report.AlternateOutputPath.ShouldEndWith(".zip");

        // Data/ MUST remain 100% untouched!
        File.ReadAllBytes(masterAPath).ShouldBe(masterAOriginalBytes);
        File.ReadAllBytes(childBPath).ShouldBe(childBOriginalBytes);

        using var archive = ZipFile.OpenRead(report.AlternateOutputPath);
        var entryNames = archive.Entries.Select(static e => e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        entryNames.ShouldContain(masterAKey.FileName.String);
        entryNames.ShouldContain(childBKey.FileName.String);
    }

    /// <summary>
    /// Builds a strict propagation proof:
    /// - Base.esm defines CELL C + Initially-Disabled PlacedObject R.
    /// - MasterA.esm deletes R (conflicting with Base.esm). Cleaning MasterA repairs R (UDR, Pass 1)
    ///   then removes R (ITM, Pass 2) and C (ITM, Pass 3), eliminating the conflict!
    /// - ChildB.esp depends on Base.esm + MasterA.esm and copies Base.esm's C + R unchanged.
    ///   Against STALE MasterA.esm, ChildB is a reverting override (0 ITMs).
    ///   Against CLEANED MasterA.esm, ChildB has 2 ITMs (R + C)!
    /// </summary>
    private static (ModKey BaseKey, ModKey MasterAKey, ModKey ChildBKey, string MasterAPath, string ChildBPath)
        CreateStrictPropagationScenario(CleaningEngineTestHarness harness)
    {
        var baseKey = ModKey.FromNameAndExtension("Base.esm");
        var masterAKey = ModKey.FromNameAndExtension("MasterA.esm");
        var childBKey = ModKey.FromNameAndExtension("ChildB.esp");

        var baseMod = new SkyrimMod(baseKey, SkyrimRelease.SkyrimSE);
        var baseStatic = baseMod.Statics.AddNew("PropBase");
        var cellFormKey = new FormKey(baseKey, 0x000900);
        var refFormKey = new FormKey(baseKey, 0x000901);

        var baseCell = new Cell(cellFormKey, SkyrimRelease.SkyrimSE) { EditorID = "SharedCell" };
        var baseRef = new PlacedObject(refFormKey, SkyrimRelease.SkyrimSE)
        {
            Base = baseStatic.ToNullableLink(),
            MajorRecordFlagsRaw = 0x0000_0800 // Initially Disabled
        };
        baseCell.Temporary.Add(baseRef);
        AddCellToMod(baseMod, baseCell);

        // MasterA.esm deletes R (making it a UDR that conflicts with Base.esm until cleaned!).
        var masterA = new SkyrimMod(masterAKey, SkyrimRelease.SkyrimSE);
        masterA.ModHeader.MasterReferences.Add(new MasterReference { Master = baseKey });
        masterA.Weapons.AddNew("MasterAUniqueWeapon");
        var masterACell = new Cell(cellFormKey, SkyrimRelease.SkyrimSE) { EditorID = "SharedCell" };
        masterACell.Temporary.Add(new PlacedObject(refFormKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
        AddCellToMod(masterA, masterACell);

        // ChildB.esp depends on Base.esm + MasterA.esm and has an unmodified copy of Base.esm's cell & ref.
        var childB = new SkyrimMod(childBKey, SkyrimRelease.SkyrimSE);
        childB.ModHeader.MasterReferences.Add(new MasterReference { Master = baseKey });
        childB.ModHeader.MasterReferences.Add(new MasterReference { Master = masterAKey });
        childB.Weapons.AddNew("ChildBUniqueWeapon");
        AddCellToMod(childB, baseCell.DeepCopy());

        harness.WriteMod(baseMod);
        var masterAPath = harness.WriteMod(masterA);
        var childBPath = harness.WriteMod(childB);
        return (baseKey, masterAKey, childBKey, masterAPath, childBPath);
    }

    private static void AddCellToMod(SkyrimMod mod, Cell cell)
    {
        var block = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        var subBlock = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        subBlock.Cells.Add(cell);
        block.SubBlocks.Add(subBlock);
        mod.Cells.Records.Add(block);
    }
}
