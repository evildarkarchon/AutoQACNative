using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Tests.Patching;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Engine;

public sealed class CleaningEngineMultiPassTests
{
    [Fact]
    public async Task ExecuteAsync_MultiPassConvergence_RemovesChildItmInPass1ThenParentCellInPass2AndStopsCleanly()
    {
        using var harness = new CleaningEngineTestHarness();

        var masterKey = ModKey.FromNameAndExtension("BaseMaster.esm");
        var targetKey = ModKey.FromNameAndExtension("ChildCellItm.esp");

        var master = new SkyrimMod(masterKey, SkyrimRelease.SkyrimSE);
        var baseStatic = master.Statics.AddNew("BaseRock");
        var cellFormKey = new FormKey(masterKey, 0x000900);
        var refFormKey = new FormKey(masterKey, 0x000901);

        var masterBlock = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        var masterSubBlock = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        var masterCell = new Cell(cellFormKey, SkyrimRelease.SkyrimSE) { EditorID = "TestInteriorCell" };
        var masterRef = new PlacedObject(refFormKey, SkyrimRelease.SkyrimSE)
        {
            Base = baseStatic.ToNullableLink()
        };
        masterCell.Temporary.Add(masterRef);
        masterSubBlock.Cells.Add(masterCell);
        masterBlock.SubBlocks.Add(masterSubBlock);
        master.Cells.Records.Add(masterBlock);

        // Keep one legitimate new record in target so the cleaned plugin still has content.
        var target = new SkyrimMod(targetKey, SkyrimRelease.SkyrimSE);
        target.ModHeader.MasterReferences.Add(new MasterReference { Master = masterKey });
        target.Weapons.AddNew("UniqueNewSword");

        var targetBlock = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        var targetSubBlock = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        var targetCell = masterCell.DeepCopy();
        targetSubBlock.Cells.Add(targetCell);
        targetBlock.SubBlocks.Add(targetSubBlock);
        target.Cells.Records.Add(targetBlock);

        harness.WriteMod(master);
        var targetPath = harness.WriteMod(target);
        var preCleanBytes = File.ReadAllBytes(targetPath);

        using var provider = harness.BuildServiceProvider();
        var engine = provider.GetRequiredService<ICleaningEngine>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(targetKey.FileName)],
                Mode = CleaningMode.LiveClean,
                CreateBackup = true
            },
            cancellationToken: TestContext.Current.CancellationToken);

        report.WasCancelled.ShouldBeFalse();
        report.FatalError.ShouldBeNull();
        var result = report.Results.Single();
        result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error message");
        report.CleanedCount.ShouldBe(1);
        result.ItmCount.ShouldBe(2); // Pass 1: REFR, Pass 2: CELL
        result.UdrCount.ShouldBe(0);
        result.EmptyGroupsRemoved.ShouldBeGreaterThan(0);
        result.PassesExecuted.ShouldBe(3); // Pass 1 removed REFR, Pass 2 removed CELL, Pass 3 converged with 0 changes.

        // Verify exact pass tagging: REFR removed in Pass 1, CELL removed in Pass 2!
        var refrFinding = result.Findings.Single(f => f.Category == CleaningFindingCategory.Itm && f.Record?.Signature == "REFR");
        var cellFinding = result.Findings.Single(f => f.Category == CleaningFindingCategory.Itm && f.Record?.Signature == "CELL");
        refrFinding.PassNumber.ShouldBe(1);
        refrFinding.Action.ShouldBe(CleaningFindingAction.Removed);
        cellFinding.PassNumber.ShouldBe(2);
        cellFinding.Action.ShouldBe(CleaningFindingAction.Removed);

        // Verify cleaned file on disk is readable, has 0 cells, keeps UniqueNewSword, and differs from pre-clean bytes.
        var postCleanBytes = File.ReadAllBytes(targetPath);
        postCleanBytes.ShouldNotBe(preCleanBytes);
        using var cleanedOverlay = SkyrimMod.CreateFromBinaryOverlay(targetPath, SkyrimRelease.SkyrimSE);
        cleanedOverlay.Cells.Records.Count.ShouldBe(0);
        cleanedOverlay.Weapons.Count.ShouldBe(1);
        cleanedOverlay.Weapons.First().EditorID.ShouldBe("UniqueNewSword");
    }

    [Fact]
    public async Task ExecuteAsync_MultiPassUdrBeforeItm_RepairsUdrInPass1AndRemovesResultingItmInPass2()
    {
        using var harness = new CleaningEngineTestHarness();

        var masterKey = ModKey.FromNameAndExtension("BaseMaster.esm");
        var targetKey = ModKey.FromNameAndExtension("UdrThenItm.esp");

        var master = new SkyrimMod(masterKey, SkyrimRelease.SkyrimSE);
        var baseStatic = master.Statics.AddNew("DisabledMarker");
        var cellFormKey = new FormKey(masterKey, 0x000900);
        var refFormKey = new FormKey(masterKey, 0x000901);

        var masterBlock = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        var masterSubBlock = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        var masterCell = new Cell(cellFormKey, SkyrimRelease.SkyrimSE) { EditorID = "UdrCell" };
        // Master ref is ALREADY initially disabled, so UDR repair in Pass 1 restores it to match Master!
        var masterRef = new PlacedObject(refFormKey, SkyrimRelease.SkyrimSE)
        {
            Base = baseStatic.ToNullableLink(),
            MajorRecordFlagsRaw = 0x0000_0800 // Initially Disabled
        };
        masterCell.Temporary.Add(masterRef);
        masterSubBlock.Cells.Add(masterCell);
        masterBlock.SubBlocks.Add(masterSubBlock);
        master.Cells.Records.Add(masterBlock);

        // Target deletes that placed reference.
        var target = new SkyrimMod(targetKey, SkyrimRelease.SkyrimSE);
        target.ModHeader.MasterReferences.Add(new MasterReference { Master = masterKey });
        target.Weapons.AddNew("KeeperBlade");

        var targetBlock = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        var targetSubBlock = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        var targetCell = new Cell(cellFormKey, SkyrimRelease.SkyrimSE) { EditorID = "UdrCell" };
        var deletedRef = new PlacedObject(refFormKey, SkyrimRelease.SkyrimSE)
        {
            IsDeleted = true
        };
        targetCell.Temporary.Add(deletedRef);
        targetSubBlock.Cells.Add(targetCell);
        targetBlock.SubBlocks.Add(targetSubBlock);
        target.Cells.Records.Add(targetBlock);

        harness.WriteMod(master);
        var targetPath = harness.WriteMod(target);

        using var provider = harness.BuildServiceProvider();
        var engine = provider.GetRequiredService<ICleaningEngine>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(targetKey.FileName)],
                Mode = CleaningMode.LiveClean,
                CreateBackup = false
            },
            cancellationToken: TestContext.Current.CancellationToken);

        var result = report.Results.Single();
        result.Status.ShouldBe(CleaningStatus.Cleaned);
        result.UdrCount.ShouldBe(1);
        result.ItmCount.ShouldBe(2); // Pass 2: repaired REFR matches Master -> ITM! Pass 3: childless CELL -> ITM!
        result.PassesExecuted.ShouldBe(3);

        var udrFinding = result.Findings.Single(f => f.Category == CleaningFindingCategory.Udr);
        udrFinding.PassNumber.ShouldBe(1);
        udrFinding.Action.ShouldBe(CleaningFindingAction.UndeletedAndDisabled);

        var refrItmFinding = result.Findings.Single(f => f.Category == CleaningFindingCategory.Itm && f.Record?.Signature == "REFR");
        refrItmFinding.PassNumber.ShouldBe(2);

        var cellItmFinding = result.Findings.Single(f => f.Category == CleaningFindingCategory.Itm && f.Record?.Signature == "CELL");
        cellItmFinding.PassNumber.ShouldBe(3);

        using var cleanedOverlay = SkyrimMod.CreateFromBinaryOverlay(targetPath, SkyrimRelease.SkyrimSE);
        cleanedOverlay.Cells.Records.Count.ShouldBe(0);
        cleanedOverlay.Weapons.Count.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_ReportsDeletedNavmeshOnceWithoutModifyingRecord()
    {
        using var harness = new CleaningEngineTestHarness();

        var masterKey = ModKey.FromNameAndExtension("BaseMaster.esm");
        var targetKey = ModKey.FromNameAndExtension("DeletedNavmMod.esp");

        var master = new SkyrimMod(masterKey, SkyrimRelease.SkyrimSE);
        var weapon = master.Weapons.AddNew("ItmWeapon");
        weapon.Name = "Iron Dagger";
        var cellFormKey = new FormKey(masterKey, 0x000910);
        var navmFormKey = new FormKey(masterKey, 0x000911);

        var masterBlock = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        var masterSubBlock = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        var masterCell = new Cell(cellFormKey, SkyrimRelease.SkyrimSE) { EditorID = "NavCell" };
        masterCell.NavigationMeshes.Add(new NavigationMesh(navmFormKey, SkyrimRelease.SkyrimSE));
        masterSubBlock.Cells.Add(masterCell);
        masterBlock.SubBlocks.Add(masterSubBlock);
        master.Cells.Records.Add(masterBlock);

        // Target has 1 ITM weapon (forces Pass 2!) AND 1 deleted NAVM (must be reported ONCE and preserved!).
        var target = new SkyrimMod(targetKey, SkyrimRelease.SkyrimSE);
        target.ModHeader.MasterReferences.Add(new MasterReference { Master = masterKey });
        target.Weapons.Add(weapon.DeepCopy()); // ITM -> removed in Pass 1

        var targetBlock = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        var targetSubBlock = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        var targetCell = new Cell(cellFormKey, SkyrimRelease.SkyrimSE) { EditorID = "NavCell" };
        targetCell.NavigationMeshes.Add(new NavigationMesh(navmFormKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
        targetSubBlock.Cells.Add(targetCell);
        targetBlock.SubBlocks.Add(targetSubBlock);
        target.Cells.Records.Add(targetBlock);

        harness.WriteMod(master);
        var targetPath = harness.WriteMod(target);

        using var provider = harness.BuildServiceProvider();
        var engine = provider.GetRequiredService<ICleaningEngine>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(targetKey.FileName)],
                Mode = CleaningMode.LiveClean,
                CreateBackup = false
            },
            cancellationToken: TestContext.Current.CancellationToken);

        var result = report.Results.Single();
        result.Status.ShouldBe(CleaningStatus.Cleaned);
        result.ItmCount.ShouldBe(1);
        result.DeletedNavmeshCount.ShouldBe(1);
        result.Warnings.Count(w => w.Category == CleaningWarningCategory.DeletedNavmesh).ShouldBe(1);
        result.Findings.Count(f => f.Category == CleaningFindingCategory.DeletedNavmesh).ShouldBe(1);

        // Verify the deleted NAVM still exists unmodified on disk while the ITM weapon was removed.
        using var cleanedOverlay = SkyrimMod.CreateFromBinaryOverlay(targetPath, SkyrimRelease.SkyrimSE);
        cleanedOverlay.Weapons.Count.ShouldBe(0);
        var survivingCell = cleanedOverlay.Cells.Records.Single().SubBlocks.Single().Cells.Single();
        survivingCell.NavigationMeshes.Count.ShouldBe(1);
        survivingCell.NavigationMeshes.Single().IsDeleted.ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_UnknownSubrecordOnCandidateItm_DemotesToNonItmWithWarningAndLeavesPluginUntouched()
    {
        using var harness = new CleaningEngineTestHarness();

        var masterKey = ModKey.FromNameAndExtension("BaseMaster.esm");
        var targetKey = ModKey.FromNameAndExtension("UnknownSubrecordItm.esp");

        // Build master with 1 clean WEAP (FormID 0x000800).
        var masterWeap = BinaryPluginTestBuilder.BuildMajorRecord(
            "WEAP",
            rawFormId: 0x000800u,
            flags: 0,
            subrecords: [BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "IronSword")]);
        var masterGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("WEAP", masterWeap);
        var masterTes4 = BinaryPluginTestBuilder.BuildTes4(flags: BinaryPluginTestBuilder.EsmFlag, numRecords: 2);
        var masterBytes = BinaryPluginTestBuilder.Combine(masterTes4, masterGrup);

        // Build target overriding the same WEAP with identical EDID PLUS an unknown subrecord "ZZZZ".
        var targetWeap = BinaryPluginTestBuilder.BuildMajorRecord(
            "WEAP",
            rawFormId: 0x000800u,
            flags: 0,
            subrecords:
            [
                BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "IronSword"),
                BinaryPluginTestBuilder.BuildSubrecord("ZZZZ", [0x01, 0x02, 0x03, 0x04])
            ]);
        var targetGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("WEAP", targetWeap);
        var targetTes4 = BinaryPluginTestBuilder.BuildTes4(numRecords: 2, masters: [masterKey.FileName]);
        var targetBytes = BinaryPluginTestBuilder.Combine(targetTes4, targetGrup);

        harness.WriteRawPlugin(masterKey.FileName, masterBytes);
        var targetPath = harness.WriteRawPlugin(targetKey.FileName, targetBytes);

        using var provider = harness.BuildServiceProvider();
        var engine = provider.GetRequiredService<ICleaningEngine>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(targetKey.FileName)],
                Mode = CleaningMode.LiveClean,
                CreateBackup = true
            },
            cancellationToken: TestContext.Current.CancellationToken);

        var result = report.Results.Single();
        result.Status.ShouldBe(CleaningStatus.AlreadyClean);
        result.ItmCount.ShouldBe(0);
        result.Warnings.ShouldContain(w =>
            w.Category == CleaningWarningCategory.UnknownSubrecordPreserved
            && w.Message.Contains("ZZZZ"));

        // File must be preserved byte-for-byte with zero Backup created.
        File.ReadAllBytes(targetPath).ShouldBe(targetBytes);
        report.BackupDirectory.ShouldBeNull();
    }

    [Fact]
    public async Task ExecuteAsync_AlreadyCleanPlugin_MakesZeroDiskWritesAndCreatesNoBackup()
    {
        using var harness = new CleaningEngineTestHarness();

        var masterKey = ModKey.FromNameAndExtension("BaseMaster.esm");
        var targetKey = ModKey.FromNameAndExtension("CleanPlugin.esp");

        var master = new SkyrimMod(masterKey, SkyrimRelease.SkyrimSE);
        var masterWeapon = master.Weapons.AddNew("SteelSword");
        masterWeapon.Name = "Steel Sword";

        var target = new SkyrimMod(targetKey, SkyrimRelease.SkyrimSE);
        target.ModHeader.MasterReferences.Add(new MasterReference { Master = masterKey });
        var editedWeapon = masterWeapon.DeepCopy();
        editedWeapon.Name = "Sharpened Steel Sword";
        target.Weapons.Add(editedWeapon);

        harness.WriteMod(master);
        var targetPath = harness.WriteMod(target);
        var originalBytes = File.ReadAllBytes(targetPath);

        using var provider = harness.BuildServiceProvider();
        var engine = provider.GetRequiredService<ICleaningEngine>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(targetKey.FileName)],
                Mode = CleaningMode.LiveClean,
                CreateBackup = true
            },
            cancellationToken: TestContext.Current.CancellationToken);

        var result = report.Results.Single();
        result.Status.ShouldBe(CleaningStatus.AlreadyClean);
        result.PassesExecuted.ShouldBe(1);
        result.ItmCount.ShouldBe(0);
        result.UdrCount.ShouldBe(0);
        report.BackupDirectory.ShouldBeNull();
        File.ReadAllBytes(targetPath).ShouldBe(originalBytes);
    }

    [Fact]
    public async Task ExecuteAsync_ZeroMasterPlugin_CompletesAsAlreadyCleanWithoutLoadingMasters()
    {
        using var harness = new CleaningEngineTestHarness();

        var standaloneKey = ModKey.FromNameAndExtension("StandaloneZeroMaster.esp");
        var standalone = new SkyrimMod(standaloneKey, SkyrimRelease.SkyrimSE);
        standalone.Weapons.AddNew("StandaloneBlade");
        var targetPath = harness.WriteMod(standalone);
        var originalBytes = File.ReadAllBytes(targetPath);

        using var provider = harness.BuildServiceProvider();
        var engine = provider.GetRequiredService<ICleaningEngine>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(standaloneKey.FileName)],
                Mode = CleaningMode.LiveClean,
                CreateBackup = true
            },
            cancellationToken: TestContext.Current.CancellationToken);

        var result = report.Results.Single();
        result.Status.ShouldBe(CleaningStatus.AlreadyClean);
        result.PassesExecuted.ShouldBe(1);
        result.ItmCount.ShouldBe(0);
        result.UdrCount.ShouldBe(0);
        report.BackupDirectory.ShouldBeNull();
        File.ReadAllBytes(targetPath).ShouldBe(originalBytes);
    }

    [Fact]
    public async Task ExecuteAsync_PreExistingEmptyGroupOnly_ReturnsAlreadyCleanWithZeroPhantomEmptyGroupFindings()
    {
        using var harness = new CleaningEngineTestHarness();

        var masterKey = ModKey.FromNameAndExtension("BaseMaster.esm");
        var targetKey = ModKey.FromNameAndExtension("EmptyGroupOnly.esp");

        var masterTes4 = BinaryPluginTestBuilder.BuildTes4(flags: BinaryPluginTestBuilder.EsmFlag, numRecords: 0);
        harness.WriteRawPlugin(masterKey.FileName, masterTes4);

        var emptyWeapGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("WEAP");
        var targetTes4 = BinaryPluginTestBuilder.BuildTes4(numRecords: 1, masters: [masterKey.FileName]);
        var targetBytes = BinaryPluginTestBuilder.Combine(targetTes4, emptyWeapGrup);
        var targetPath = harness.WriteRawPlugin(targetKey.FileName, targetBytes);

        using var provider = harness.BuildServiceProvider();
        var engine = provider.GetRequiredService<ICleaningEngine>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(targetKey.FileName)],
                Mode = CleaningMode.LiveClean,
                CreateBackup = true
            },
            cancellationToken: TestContext.Current.CancellationToken);

        var result = report.Results.Single();
        result.Status.ShouldBe(CleaningStatus.AlreadyClean);
        result.ItmCount.ShouldBe(0);
        result.UdrCount.ShouldBe(0);
        result.EmptyGroupsRemoved.ShouldBe(0);
        result.Findings.ShouldNotContain(f => f.Category == CleaningFindingCategory.EmptyGroup);
        report.BackupDirectory.ShouldBeNull();
        File.ReadAllBytes(targetPath).ShouldBe(targetBytes);
    }
}
