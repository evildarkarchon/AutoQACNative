using System.Buffers.Binary;
using System.Text;
using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Games.Fallout4;
using AutoQACNative.Games.Skyrim;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Patching;

public sealed class SurgicalPluginPatcherTests : IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly IPluginFrameScanner _scanner;
    private readonly ISurgicalPluginPatcher _patcher;
    private readonly ISpillBufferManagerFactory _spillFactory;
    private readonly string _sandboxRoot;

    public SurgicalPluginPatcherTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"Surgical_{Guid.NewGuid():N}");
        var appDir = Path.Combine(_sandboxRoot, "app");
        Directory.CreateDirectory(appDir);

        var appPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = Path.Combine(_sandboxRoot, "config"),
            LocalAppDataDirectory = Path.Combine(_sandboxRoot, "localappdata"),
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });

        var services = new ServiceCollection();
        services.AddSingleton<IAppPaths>(appPaths);
        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        services.AddAutoQACFallout4();
        _provider = services.BuildServiceProvider();

        _scanner = _provider.GetRequiredService<IPluginFrameScanner>();
        _patcher = _provider.GetRequiredService<ISurgicalPluginPatcher>();
        _spillFactory = _provider.GetRequiredService<ISpillBufferManagerFactory>();
    }

    public void Dispose()
    {
        _provider.Dispose();
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    [Fact]
    public async Task BuildAndApply_PrunesNestedEmptyCellGrupsBottomUpAndRecalculatesAncestorSizesAndHedr()
    {
        var ct = TestContext.Current.CancellationToken;
        // Build two interior cells in separate sub-blocks under the same block, plus a surviving WEAP record with unknown subrecord.
        // Deleting all records under Cell1 cascades: Temp(9) -> CellChildren(6) -> SubBlock1(3) pruned,
        // while Block(2) and top-level GRUP(CELL) survive with recalculated lengths for Cell2!
        const uint cell1Id = 0x0000_0900u;
        const uint cell1RefId = 0x0000_0901u;
        const uint cell2Id = 0x0000_0910u;
        const uint cell2RefKeepId = 0x0000_0911u;
        const uint cell2RefDeleteId = 0x0000_0912u;

        var cell1 = BinaryPluginTestBuilder.BuildMajorRecord("CELL", cell1Id, subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "InteriorOne"));
        var cell1Ref = BinaryPluginTestBuilder.BuildMajorRecord("REFR", cell1RefId);
        var cell1Temp = BinaryPluginTestBuilder.BuildGrup(9, cell1Id, cell1Ref);
        var cell1Children = BinaryPluginTestBuilder.BuildGrup(6, cell1Id, cell1Temp);
        var subBlock1 = BinaryPluginTestBuilder.BuildGrup(3, 1u, cell1, cell1Children);

        var cell2 = BinaryPluginTestBuilder.BuildMajorRecord("CELL", cell2Id, subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "InteriorTwo"));
        var cell2RefKeep = BinaryPluginTestBuilder.BuildMajorRecord("REFR", cell2RefKeepId);
        var cell2RefDelete = BinaryPluginTestBuilder.BuildMajorRecord("REFR", cell2RefDeleteId);
        var cell2Temp = BinaryPluginTestBuilder.BuildGrup(9, cell2Id, cell2RefKeep, cell2RefDelete);
        var cell2Children = BinaryPluginTestBuilder.BuildGrup(6, cell2Id, cell2Temp);
        var subBlock2 = BinaryPluginTestBuilder.BuildGrup(3, 2u, cell2, cell2Children);

        var block = BinaryPluginTestBuilder.BuildGrup(2, 0u, subBlock1, subBlock2);
        var cellTop = BinaryPluginTestBuilder.BuildTopLevelGrup("CELL", block);

        // Also include an untouched WEAP record carrying a custom/unknown subrecord and exact bit-pattern float bytes.
        var unknownSub = BinaryPluginTestBuilder.BuildSubrecord("XYZZ", [0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x80, 0x00, 0x00]);
        var weapUntouched = BinaryPluginTestBuilder.BuildMajorRecord(
            "WEAP",
            rawFormId: 0x0100_0800u,
            subrecords: [BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "UntouchedSword"), unknownSub]);
        var weapTop = BinaryPluginTestBuilder.BuildTopLevelGrup("WEAP", weapUntouched);

        // Include a pre-existing empty ARMO GRUP.
        var emptyArmoTop = BinaryPluginTestBuilder.BuildTopLevelGrup("ARMO");

        var tes4 = BinaryPluginTestBuilder.BuildTes4(
            flags: BinaryPluginTestBuilder.EsmFlag,
            headerVersion: 1.71f,
            formVersion: 44,
            numRecords: 999, // intentionally stale
            masters: ["Skyrim.esm"]);

        var pluginBytes = BinaryPluginTestBuilder.Combine(tes4, emptyArmoTop, weapTop, cellTop);
        var pluginKey = PluginKey.Parse("NestedPrune.esm");

        using var source = new MemoryStream(pluginBytes, writable: false);
        var frameIndex = _scanner.Scan(source, pluginKey, TargetGame.SkyrimSE, ct);

        frameIndex.TryGetRecord(PluginKey.Parse("Skyrim.esm"), cell1Id, out var fCell1).ShouldBeTrue();
        frameIndex.TryGetRecord(PluginKey.Parse("Skyrim.esm"), cell1RefId, out var fCell1Ref).ShouldBeTrue();
        frameIndex.TryGetRecord(PluginKey.Parse("Skyrim.esm"), cell2RefDeleteId, out var fCell2RefDel).ShouldBeTrue();

        var plan = _patcher.BuildPlan(
            source,
            frameIndex,
            new SurgicalPatchRequest
            {
                DeletedRecordIndices = new HashSet<int> { fCell1.Index, fCell1Ref.Index, fCell2RefDel.Index },
                FinalizeHeaders = true
            },
            ct);

        plan.HasEffectiveChanges.ShouldBeTrue();
        plan.DeletedRecordCount.ShouldBe(3);
        // Pruned GRUPs: emptyArmoTop, cell1Temp(9), cell1Children(6), subBlock1(3) = 4
        plan.EmptyGroupsRemoved.ShouldBe(4);
        // Surviving records: weapUntouched, cell2, cell2RefKeep = 3
        // Surviving groups: weapTop, cellTop, block(2), subBlock2(3), cell2Children(6), cell2Temp(9) = 6
        plan.SurvivingRecordCount.ShouldBe(3);
        plan.SurvivingGroupCount.ShouldBe(6);
        plan.ResultingHedrNumRecords.ShouldBe(9u);
        plan.ResultingInteriorCellCount.ShouldBe(1u); // only cell2 survives under GRUP(CELL)
        plan.ResultingOnamFormIds.ShouldBe([cell2RefKeepId]); // non-persistent REFR override in .esm

        using var dest = new MemoryStream();
        var patchResult = await _patcher.ApplyPlanAsync(source, dest, plan, ct);
        patchResult.OutputLength.ShouldBe(plan.ExpectedOutputLength);

        var outputBytes = dest.ToArray();

        // Re-scan patched bytes to prove structural framing, exact GRUP lengths, and HEDR.NumRecords match!
        using var verifyStream = new MemoryStream(outputBytes, writable: false);
        var rescan = _scanner.Scan(verifyStream, pluginKey, TargetGame.SkyrimSE, ct);
        rescan.Records.Count.ShouldBe(3);
        rescan.Groups.Count.ShouldBe(6);
        rescan.Header.OriginalHedrNumRecords.ShouldBe(9u);
        rescan.Header.HasIncc.ShouldBeTrue();
        rescan.Header.HasOnam.ShouldBeTrue();

        // Untouched WEAP record bytes (including unknown XYZZ subrecord) must be preserved byte-for-byte!
        rescan.TryGetRecord(pluginKey, 0x000800u, out var rescannedWeap).ShouldBeTrue();
        outputBytes.AsSpan((int)rescannedWeap.StartOffset, (int)rescannedWeap.Length)
            .SequenceEqual(weapUntouched)
            .ShouldBeTrue();
    }

    [Fact]
    public async Task BuildAndApply_CascadesEmptyGrupPruningAllTheWayToTopLevelGrupAndEmitsZeroIncc()
    {
        var ct = TestContext.Current.CancellationToken;
        const uint cellId = 0x0000_0900u;
        const uint refId = 0x0000_0901u;

        var cell = BinaryPluginTestBuilder.BuildMajorRecord("CELL", cellId);
        var refr = BinaryPluginTestBuilder.BuildMajorRecord("REFR", refId);
        var tempGrup = BinaryPluginTestBuilder.BuildGrup(9, cellId, refr);
        var cellChildren = BinaryPluginTestBuilder.BuildGrup(6, cellId, tempGrup);
        var subBlock = BinaryPluginTestBuilder.BuildGrup(3, 0u, cell, cellChildren);
        var block = BinaryPluginTestBuilder.BuildGrup(2, 0u, subBlock);
        var cellTop = BinaryPluginTestBuilder.BuildTopLevelGrup("CELL", block);
        var tes4 = BinaryPluginTestBuilder.BuildTes4(masters: ["Skyrim.esm"], incc: 1u);

        var pluginBytes = BinaryPluginTestBuilder.Combine(tes4, cellTop);
        var pluginKey = PluginKey.Parse("EmptyAllCells.esp");

        using var source = new MemoryStream(pluginBytes, writable: false);
        var frameIndex = _scanner.Scan(source, pluginKey, TargetGame.SkyrimSE, ct);

        var plan = _patcher.BuildPlan(
            source,
            frameIndex,
            new SurgicalPatchRequest
            {
                DeletedRecordIndices = new HashSet<int> { 0, 1 }, // both CELL and REFR
                FinalizeHeaders = true
            },
            ct);

        // Temp(9) -> CellChildren(6) -> SubBlock(3) -> Block(2) -> TopLevel CELL(0) = 5 pruned!
        plan.EmptyGroupsRemoved.ShouldBe(5);
        plan.SurvivingRecordCount.ShouldBe(0);
        plan.SurvivingGroupCount.ShouldBe(0);
        plan.ResultingHedrNumRecords.ShouldBe(0u);
        plan.ResultingInteriorCellCount.ShouldBe(0u);

        using var dest = new MemoryStream();
        await _patcher.ApplyPlanAsync(source, dest, plan, ct);
        var outputBytes = dest.ToArray();

        using var verify = new MemoryStream(outputBytes, writable: false);
        var rescan = _scanner.Scan(verify, pluginKey, TargetGame.SkyrimSE, ct);
        rescan.Records.ShouldBeEmpty();
        rescan.Groups.ShouldBeEmpty();
        rescan.Header.OriginalHedrNumRecords.ShouldBe(0u);
        rescan.Header.HasIncc.ShouldBeTrue();
    }

    [Fact]
    public void BuildPlan_RejectsDeletingContainerRecordWhileChildGrupHasSurvivingRecords()
    {
        var ct = TestContext.Current.CancellationToken;
        const uint cellId = 0x0000_0900u;
        var cell = BinaryPluginTestBuilder.BuildMajorRecord("CELL", cellId);
        var refr = BinaryPluginTestBuilder.BuildMajorRecord("REFR", 0x0000_0901u);
        var temp = BinaryPluginTestBuilder.BuildGrup(9, cellId, refr);
        var children = BinaryPluginTestBuilder.BuildGrup(6, cellId, temp);
        var subBlock = BinaryPluginTestBuilder.BuildGrup(3, 0u, cell, children);
        var block = BinaryPluginTestBuilder.BuildGrup(2, 0u, subBlock);
        var cellTop = BinaryPluginTestBuilder.BuildTopLevelGrup("CELL", block);
        var tes4 = BinaryPluginTestBuilder.BuildTes4(masters: ["Skyrim.esm"]);

        using var source = new MemoryStream(BinaryPluginTestBuilder.Combine(tes4, cellTop), writable: false);
        var frameIndex = _scanner.Scan(source, PluginKey.Parse("ContainerGuard.esp"), TargetGame.SkyrimSE, ct);
        frameIndex.TryGetRecord(PluginKey.Parse("Skyrim.esm"), cellId, out var framedCell).ShouldBeTrue();

        Should.Throw<InvalidOperationException>(() => _patcher.BuildPlan(
            source,
            frameIndex,
            new SurgicalPatchRequest
            {
                DeletedRecordIndices = new HashSet<int> { framedCell.Index }
            },
            ct));
    }

    [Fact]
    public void BuildPlan_FinalizationGateLeavesAlreadyCleanPluginUntouchedEvenWithStaleHeader()
    {
        var ct = TestContext.Current.CancellationToken;
        var weap = BinaryPluginTestBuilder.BuildMajorRecord("WEAP", 0x0100_0800u);
        var weapTop = BinaryPluginTestBuilder.BuildTopLevelGrup("WEAP", weap);
        var tes4 = BinaryPluginTestBuilder.BuildTes4(
            numRecords: 7777, // stale!
            masters: ["Skyrim.esm"],
            onamFormIds: [0x0000_0123u]); // stale ONAM on Skyrim .esp!

        using var source = new MemoryStream(BinaryPluginTestBuilder.Combine(tes4, weapTop), writable: false);
        var frameIndex = _scanner.Scan(source, PluginKey.Parse("AlreadyClean.esp"), TargetGame.SkyrimSE, ct);

        var plan = _patcher.BuildPlan(
            source,
            frameIndex,
            new SurgicalPatchRequest
            {
                FinalizeHeaders = true
            },
            ct);

        plan.HasEffectiveChanges.ShouldBeFalse();
        plan.Patches.ShouldBeEmpty();
        plan.ExpectedOutputLength.ShouldBe(source.Length);
    }

    [Fact]
    public async Task BuildAndApply_RebuildsOnamWithOverflowXxxxSubrecordAbove64KiBAndRoundTripsInSkyrimOverlay()
    {
        var ct = TestContext.Current.CancellationToken;
        // 16,401 non-persistent REFR overrides + 1 persistent REFR override + 1 ITM WEAP to delete.
        // Surviving ONAM count = 16,401 (> 16,383 -> 65,604 bytes > 65,535 -> requires 10-byte XXXX overflow!)
        const int nonPersistentRefCount = 16_401;
        const uint cellId = 0x0000_0500u;

        var cellRec = BinaryPluginTestBuilder.BuildMajorRecord("CELL", cellId);
        var tempChildren = new byte[nonPersistentRefCount][];
        // Intentionally insert in reverse FormID order to verify canonical ascending ONAM sorting!
        for (var i = 0; i < nonPersistentRefCount; i++)
        {
            var formId = 0x0001_0000u + (uint)(nonPersistentRefCount - 1 - i);
            tempChildren[i] = BinaryPluginTestBuilder.BuildMajorRecord("REFR", formId);
        }

        var persistentRef = BinaryPluginTestBuilder.BuildMajorRecord(
            "REFR",
            rawFormId: 0x0000_0501u,
            flags: BinaryPluginTestBuilder.PersistentFlag);

        var persistentGrup = BinaryPluginTestBuilder.BuildGrup(8, cellId, persistentRef);
        var tempGrup = BinaryPluginTestBuilder.BuildGrup(9, cellId, tempChildren);
        var cellChildren = BinaryPluginTestBuilder.BuildGrup(6, cellId, persistentGrup, tempGrup);
        var subBlock = BinaryPluginTestBuilder.BuildGrup(3, 0u, cellRec, cellChildren);
        var block = BinaryPluginTestBuilder.BuildGrup(2, 0u, subBlock);
        var cellTop = BinaryPluginTestBuilder.BuildTopLevelGrup("CELL", block);

        var itmWeap = BinaryPluginTestBuilder.BuildMajorRecord("WEAP", 0x0000_0777u);
        var weapTop = BinaryPluginTestBuilder.BuildTopLevelGrup("WEAP", itmWeap);

        // Include unknown TES4 subrecord XYZZ to verify zero-loss TES4 rewriting!
        var unknownTes4Sub = BinaryPluginTestBuilder.BuildSubrecord("XYZZ", [0xCA, 0xFE, 0xBA, 0xBE]);
        var tes4 = BinaryPluginTestBuilder.BuildTes4(
            flags: 0u, // .esm extension must enforce MasterFlag (0x01)
            headerVersion: 1.71f,
            formVersion: 44,
            numRecords: 1u,
            nextFormId: 0x0000_0999u,
            masters: ["Skyrim.esm"],
            extraSubrecordsAfterMasters: [unknownTes4Sub]);

        var pluginBytes = BinaryPluginTestBuilder.Combine(tes4, weapTop, cellTop);
        var pluginKey = PluginKey.Parse("LargeOnam.esm");

        using var source = new MemoryStream(pluginBytes, writable: false);
        var frameIndex = _scanner.Scan(source, pluginKey, TargetGame.SkyrimSE, ct);

        frameIndex.TryGetRecord(PluginKey.Parse("Skyrim.esm"), 0x000777u, out var framedItmWeap).ShouldBeTrue();

        var plan = _patcher.BuildPlan(
            source,
            frameIndex,
            new SurgicalPatchRequest
            {
                DeletedRecordIndices = new HashSet<int> { framedItmWeap.Index },
                FinalizeHeaders = true
            },
            ct);

        plan.ResultingOnamFormIds.Count.ShouldBe(nonPersistentRefCount);
        plan.ResultingOnamFormIds[0].ShouldBe(0x0001_0000u);
        plan.ResultingOnamFormIds[^1].ShouldBe(0x0001_0000u + nonPersistentRefCount - 1);
        plan.ResultingOnamFormIds.ShouldNotContain(0x0000_0501u); // persistent excluded
        plan.ResultingOnamFormIds.ShouldNotContain(cellId);       // CELL excluded

        var patchedPath = Path.Combine(_sandboxRoot, pluginKey.FileName);
        await using (var outFile = File.Create(patchedPath))
        {
            await _patcher.ApplyPlanAsync(source, outFile, plan, ct);
        }

        // Verify raw XXXX + ONAM header encoding and unknown XYZZ preservation
        var patchedBytes = await File.ReadAllBytesAsync(patchedPath, ct);
        Encoding.ASCII.GetString(patchedBytes, 0, 4).ShouldBe("TES4");
        var tes4Flags = BinaryPrimitives.ReadUInt32LittleEndian(patchedBytes.AsSpan(8, 4));
        (tes4Flags & BinaryPluginTestBuilder.EsmFlag).ShouldNotBe(0u); // enforced by .esm extension!

        // Round-trip through REAL Mutagen SkyrimMod.CreateFromBinaryOverlay!
        using var overlay = SkyrimMod.CreateFromBinaryOverlay(
            new ModPath(ModKey.FromFileName(pluginKey.FileName), patchedPath),
            SkyrimRelease.SkyrimSE);

        overlay.ModHeader.Flags.HasFlag(SkyrimModHeader.HeaderFlag.Master).ShouldBeTrue();
        overlay.ModHeader.Stats.NumRecords.ShouldBe(plan.ResultingHedrNumRecords);
        overlay.ModHeader.Stats.NextFormID.ShouldBe(0x0000_0999u);
        overlay.ModHeader.INCC.ShouldBe(1);
        overlay.ModHeader.OverriddenForms.ShouldNotBeNull();
        overlay.ModHeader.OverriddenForms.Count.ShouldBe(nonPersistentRefCount);
        overlay.ModHeader.OverriddenForms[0].FormKey.ID.ShouldBe(0x0001_0000u);
        overlay.ModHeader.OverriddenForms[^1].FormKey.ID.ShouldBe(0x0001_0000u + nonPersistentRefCount - 1);

        // Verify unknown XYZZ TES4 subrecord survived verbatim!
        patchedBytes.AsSpan(0, 24 + (int)BinaryPrimitives.ReadUInt32LittleEndian(patchedBytes.AsSpan(4, 4)))
            .IndexOf(unknownTes4Sub)
            .ShouldBeGreaterThanOrEqualTo(24);
    }

    [Fact]
    public async Task BuildAndApply_EnforcesOnamPerGamePolicyBetweenSkyrimEspAndFallout4Esp()
    {
        var ct = TestContext.Current.CancellationToken;
        const uint cellId = 0x0000_0500u;
        const uint refId = 0x0000_0501u;
        const uint itmId = 0x0000_0502u;

        byte[] BuildPlugin(string masterName, ushort formVersion, float headerVersion)
        {
            var cell = BinaryPluginTestBuilder.BuildMajorRecord("CELL", cellId, formVersion: formVersion);
            var refr = BinaryPluginTestBuilder.BuildMajorRecord("REFR", refId, formVersion: formVersion);
            var itmRef = BinaryPluginTestBuilder.BuildMajorRecord("REFR", itmId, formVersion: formVersion);
            var temp = BinaryPluginTestBuilder.BuildGrup(9, cellId, refr, itmRef);
            var children = BinaryPluginTestBuilder.BuildGrup(6, cellId, temp);
            var subBlock = BinaryPluginTestBuilder.BuildGrup(3, 0u, cell, children);
            var block = BinaryPluginTestBuilder.BuildGrup(2, 0u, subBlock);
            var cellTop = BinaryPluginTestBuilder.BuildTopLevelGrup("CELL", block);
            var tes4 = BinaryPluginTestBuilder.BuildTes4(
                flags: 0u,
                headerVersion: headerVersion,
                formVersion: formVersion,
                masters: [masterName],
                onamFormIds: [refId, itmId]);
            return BinaryPluginTestBuilder.Combine(tes4, cellTop);
        }

        // 1. Skyrim SE .esp -> ONAM MUST be stripped!
        var skyrimBytes = BuildPlugin("Skyrim.esm", 44, 1.71f);
        using (var ms = new MemoryStream(skyrimBytes, writable: false))
        {
            var key = PluginKey.Parse("SkyrimPlugin.esp");
            var idx = _scanner.Scan(ms, key, TargetGame.SkyrimSE, ct);
            idx.TryGetRecord(PluginKey.Parse("Skyrim.esm"), itmId, out var itm).ShouldBeTrue();

            var plan = _patcher.BuildPlan(ms, idx, new SurgicalPatchRequest
            {
                DeletedRecordIndices = new HashSet<int> { itm.Index },
                FinalizeHeaders = true
            }, ct);

            plan.ResultingOnamFormIds.ShouldBeEmpty();

            var outPath = Path.Combine(_sandboxRoot, key.FileName);
            await using (var fs = File.Create(outPath))
            {
                await _patcher.ApplyPlanAsync(ms, fs, plan, ct);
            }

            using var overlay = SkyrimMod.CreateFromBinaryOverlay(
                new ModPath(ModKey.FromFileName(key.FileName), outPath),
                SkyrimRelease.SkyrimSE);
            overlay.ModHeader.OverriddenForms.ShouldBeNull();
        }

        // 2. Fallout 4 .esp -> ONAM MUST be emitted even on .esp!
        var fo4Bytes = BuildPlugin("Fallout4.esm", 131, 1.0f);
        using (var ms = new MemoryStream(fo4Bytes, writable: false))
        {
            var key = PluginKey.Parse("Fallout4Plugin.esp");
            var idx = _scanner.Scan(ms, key, TargetGame.Fallout4, ct);
            idx.TryGetRecord(PluginKey.Parse("Fallout4.esm"), itmId, out var itm).ShouldBeTrue();

            var plan = _patcher.BuildPlan(ms, idx, new SurgicalPatchRequest
            {
                DeletedRecordIndices = new HashSet<int> { itm.Index },
                FinalizeHeaders = true
            }, ct);

            plan.ResultingOnamFormIds.ShouldBe([refId]);

            var outPath = Path.Combine(_sandboxRoot, key.FileName);
            await using (var fs = File.Create(outPath))
            {
                await _patcher.ApplyPlanAsync(ms, fs, plan, ct);
            }

            using var overlay = Fallout4Mod.CreateFromBinaryOverlay(
                new ModPath(ModKey.FromFileName(key.FileName), outPath),
                Fallout4Release.Fallout4);
            overlay.ModHeader.OverriddenForms.ShouldNotBeNull();
            overlay.ModHeader.OverriddenForms.Select(static f => f.FormKey.ID).ShouldBe([refId]);
        }
    }

    [Theory]
    [InlineData(TargetGame.SkyrimSE, "Skyrim.esm", 1.71f, (ushort)44, false, false)]
    [InlineData(TargetGame.SkyrimSE, "Skyrim.esm", 1.71f, (ushort)44, false, true)]
    [InlineData(TargetGame.SkyrimSE, "Skyrim.esm", 1.71f, (ushort)44, true, false)]
    [InlineData(TargetGame.SkyrimSE, "Skyrim.esm", 1.71f, (ushort)44, true, true)]
    [InlineData(TargetGame.Fallout4, "Fallout4.esm", 1.0f, (ushort)131, false, false)]
    [InlineData(TargetGame.Fallout4, "Fallout4.esm", 1.0f, (ushort)131, false, true)]
    [InlineData(TargetGame.Fallout4, "Fallout4.esm", 1.0f, (ushort)131, true, true)]
    public async Task BuildAndApply_StripsStaleWrldOfstCompressedAndUncompressedAndRoundTripsThroughMutagenOverlay(
        TargetGame targetGame,
        string masterFileName,
        float headerVersion,
        ushort formVersion,
        bool compressWorldspace,
        bool useOverflowOfst)
    {
        var ct = TestContext.Current.CancellationToken;
        const uint modifiedWrldId = 0x0000_003Cu;
        const uint untouchedWrldId = 0x0000_003Du;
        const uint extCellId = 0x0000_1200u;
        const uint itmRefId = 0x0000_1201u;
        const uint keepRefId = 0x0000_1202u;

        // Build OFST payload (70 KiB when testing XXXX overflow, 16 bytes otherwise)
        var ofstPayload = new byte[useOverflowOfst ? 70_000 : 16];
        for (var i = 0; i < ofstPayload.Length; i++)
        {
            ofstPayload[i] = unchecked((byte)(i & 0xFF));
        }

        var modifiedWrld = BinaryPluginTestBuilder.BuildMajorRecord(
            "WRLD",
            rawFormId: modifiedWrldId,
            formVersion: formVersion,
            compress: compressWorldspace,
            subrecords:
            [
                BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "ModifiedWorld"),
                BinaryPluginTestBuilder.BuildZStringSubrecord("FULL", "Modified World Name"),
                BinaryPluginTestBuilder.BuildSubrecord("OFST", ofstPayload, forceOverflow: useOverflowOfst)
            ]);

        var extCell = BinaryPluginTestBuilder.BuildMajorRecord("CELL", extCellId, formVersion: formVersion);
        var itmRef = BinaryPluginTestBuilder.BuildMajorRecord("REFR", itmRefId, formVersion: formVersion);
        var keepRef = BinaryPluginTestBuilder.BuildMajorRecord("REFR", keepRefId, formVersion: formVersion);
        var tempChildren = BinaryPluginTestBuilder.BuildGrup(9, extCellId, itmRef, keepRef);
        var cellChildren = BinaryPluginTestBuilder.BuildGrup(6, extCellId, tempChildren);
        var extSubBlock = BinaryPluginTestBuilder.BuildGrup(5, 0u, extCell, cellChildren);
        var extBlock = BinaryPluginTestBuilder.BuildGrup(4, 0u, extSubBlock);
        var modifiedWorldChildren = BinaryPluginTestBuilder.BuildGrup(1, modifiedWrldId, extBlock);

        // Second WRLD whose children are NOT modified -> its OFST must be preserved verbatim!
        var untouchedOfst = new byte[] { 0x10, 0x20, 0x30, 0x40, 0x50, 0x60, 0x70, 0x80 };
        var untouchedWrld = BinaryPluginTestBuilder.BuildMajorRecord(
            "WRLD",
            rawFormId: untouchedWrldId,
            formVersion: formVersion,
            compress: compressWorldspace,
            subrecords:
            [
                BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "UntouchedWorld"),
                BinaryPluginTestBuilder.BuildSubrecord("OFST", untouchedOfst)
            ]);

        var wrldTop = BinaryPluginTestBuilder.BuildTopLevelGrup(
            "WRLD",
            modifiedWrld,
            modifiedWorldChildren,
            untouchedWrld);

        var tes4 = BinaryPluginTestBuilder.BuildTes4(
            headerVersion: headerVersion,
            formVersion: formVersion,
            masters: [masterFileName]);

        var pluginBytes = BinaryPluginTestBuilder.Combine(tes4, wrldTop);
        var pluginKey = PluginKey.Parse($"WrldOfst_{targetGame}_{compressWorldspace}_{useOverflowOfst}.esp");

        using var source = new MemoryStream(pluginBytes, writable: false);
        var frameIndex = _scanner.Scan(source, pluginKey, targetGame, ct);

        frameIndex.TryGetRecord(PluginKey.Parse(masterFileName), itmRefId, out var framedItm).ShouldBeTrue();

        var plan = _patcher.BuildPlan(
            source,
            frameIndex,
            new SurgicalPatchRequest
            {
                DeletedRecordIndices = new HashSet<int> { framedItm.Index },
                FinalizeHeaders = true
            },
            ct);

        plan.WorldspaceOfstStrippedCount.ShouldBe(1);
        plan.ResultingInteriorCellCount.ShouldBe(0u); // exterior cell under WRLD must NOT be counted in INCC!

        var outPath = Path.Combine(_sandboxRoot, pluginKey.FileName);
        using (var spillManager = _spillFactory.CreateRunManager($"wrld-{Guid.NewGuid():N}"))
        using (var materialized = await _patcher.MaterializePlanAsync(
            source,
            plan,
            spillManager,
            SpillBufferCategory.PassBuffer,
            pluginKey.FileName,
            ct))
        {
            materialized.Length.ShouldBe(plan.ExpectedOutputLength);
            await using var outFile = File.Create(outPath);
            await materialized.ToPayloadSource().WriteToStreamAsync(outFile, ct);
        }

        // Re-scan to verify exact framing + compression flag preservation
        var rescan = _scanner.ScanFile(outPath, pluginKey, targetGame, ct);
        rescan.Header.OriginalHedrNumRecords.ShouldBe((uint)rescan.TotalRecordAndGroupCount);
        rescan.TryGetRecord(PluginKey.Parse(masterFileName), modifiedWrldId, out var rescannedModWrld).ShouldBeTrue();
        rescannedModWrld.IsCompressed.ShouldBe(compressWorldspace);

        // Round-trip through REAL Mutagen overlay loader!
        var modPath = new ModPath(ModKey.FromFileName(pluginKey.FileName), outPath);
        if (targetGame == TargetGame.SkyrimSE)
        {
            using var skyrimOverlay = SkyrimMod.CreateFromBinaryOverlay(modPath, SkyrimRelease.SkyrimSE);
            var modWorld = skyrimOverlay.Worldspaces.Single(w => w.FormKey.ID == modifiedWrldId);
            modWorld.EditorID.ShouldBe("ModifiedWorld");
            modWorld.Name?.String.ShouldBe("Modified World Name");
            modWorld.OffsetData.ShouldBeNull();
            modWorld.IsCompressed.ShouldBe(compressWorldspace);

            var keptWorld = skyrimOverlay.Worldspaces.Single(w => w.FormKey.ID == untouchedWrldId);
            keptWorld.EditorID.ShouldBe("UntouchedWorld");
            keptWorld.OffsetData.ShouldNotBeNull();
            keptWorld.OffsetData.Value.ToArray().ShouldBe(untouchedOfst);
        }
        else
        {
            using var fo4Overlay = Fallout4Mod.CreateFromBinaryOverlay(modPath, Fallout4Release.Fallout4);
            var modWorld = fo4Overlay.Worldspaces.Single(w => w.FormKey.ID == modifiedWrldId);
            modWorld.EditorID.ShouldBe("ModifiedWorld");
            modWorld.Name?.String.ShouldBe("Modified World Name");
            modWorld.OffsetData.ShouldBeNull();
            modWorld.IsCompressed.ShouldBe(compressWorldspace);

            var keptWorld = fo4Overlay.Worldspaces.Single(w => w.FormKey.ID == untouchedWrldId);
            keptWorld.EditorID.ShouldBe("UntouchedWorld");
            keptWorld.OffsetData.ShouldNotBeNull();
            keptWorld.OffsetData.Value.ToArray().ShouldBe(untouchedOfst);
        }
    }

    [Fact]
    public async Task BuildAndApply_SupportsRecordReplacementAndPreservesOrPrunesFallout4OrphanedQuestChildren()
    {
        var ct = TestContext.Current.CancellationToken;
        const uint orphanQustId = 0x0000_2500u;
        const uint dialKeepId = 0x0000_2600u;
        const uint dialDeleteId = 0x0000_2601u;

        var dialKeep = BinaryPluginTestBuilder.BuildMajorRecord(
            "DIAL",
            dialKeepId,
            formVersion: 131,
            subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "KeepDial"));
        var dialDelete = BinaryPluginTestBuilder.BuildMajorRecord(
            "DIAL",
            dialDeleteId,
            formVersion: 131,
            subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "DeleteDial"));
        var orphanGroup = BinaryPluginTestBuilder.BuildGrup(10, orphanQustId, dialKeep, dialDelete);
        var qustTop = BinaryPluginTestBuilder.BuildTopLevelGrup("QUST", orphanGroup);

        var tes4 = BinaryPluginTestBuilder.BuildTes4(
            headerVersion: 1.0f,
            formVersion: 131,
            masters: ["Fallout4.esm"]);

        var pluginBytes = BinaryPluginTestBuilder.Combine(tes4, qustTop);
        var pluginKey = PluginKey.Parse("OrphanQuest.esp");

        // Pass 1: Delete one child AND replace the other with a longer record -> orphaned QuestChildren survives with exact updated GRUP length!
        using var source1 = new MemoryStream(pluginBytes, writable: false);
        var index1 = _scanner.Scan(source1, pluginKey, TargetGame.Fallout4, ct);
        index1.TryGetRecord(PluginKey.Parse("Fallout4.esm"), dialKeepId, out var fKeep).ShouldBeTrue();
        index1.TryGetRecord(PluginKey.Parse("Fallout4.esm"), dialDeleteId, out var fDelete).ShouldBeTrue();

        var expandedDial = BinaryPluginTestBuilder.BuildMajorRecord(
            "DIAL",
            dialKeepId,
            formVersion: 131,
            subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "KeepDialWithMuchLongerEditorId"));

        var plan1 = _patcher.BuildPlan(
            source1,
            index1,
            new SurgicalPatchRequest
            {
                DeletedRecordIndices = new HashSet<int> { fDelete.Index },
                ReplacedRecords = new Dictionary<int, ReadOnlyMemory<byte>> { [fKeep.Index] = expandedDial },
                FinalizeHeaders = true
            },
            ct);

        plan1.EmptyGroupsRemoved.ShouldBe(0);
        plan1.SurvivingRecordCount.ShouldBe(1);
        plan1.SurvivingGroupCount.ShouldBe(2); // QUST(0) + orphaned QuestChildren(10)

        using var pass1Out = new MemoryStream();
        await _patcher.ApplyPlanAsync(source1, pass1Out, plan1, ct);
        var pass1Bytes = pass1Out.ToArray();

        // Pass 2: Delete the final surviving child -> orphaned QuestChildren(10) AND top-level QUST(0) both prune!
        using var source2 = new MemoryStream(pass1Bytes, writable: false);
        var index2 = _scanner.Scan(source2, pluginKey, TargetGame.Fallout4, ct);
        index2.Groups.Single(g => g.IsOrphanedQuestChildren).DirectChildRecordIndices.Count.ShouldBe(1);

        var plan2 = _patcher.BuildPlan(
            source2,
            index2,
            new SurgicalPatchRequest
            {
                DeletedRecordIndices = new HashSet<int> { 0 },
                FinalizeHeaders = true
            },
            ct);

        plan2.EmptyGroupsRemoved.ShouldBe(2);
        plan2.SurvivingRecordCount.ShouldBe(0);
        plan2.SurvivingGroupCount.ShouldBe(0);
        plan2.ResultingHedrNumRecords.ShouldBe(0u);
    }

    [Fact]
    public async Task BuildAndApply_SupportsMultiPassDeferredFinalizationAndPrunedWorldChildrenOfstStripping()
    {
        var ct = TestContext.Current.CancellationToken;
        const uint wrldId = 0x0000_003Cu;
        const uint extCellId = 0x0000_1400u;
        const uint itmRefId = 0x0000_1401u;

        var wrld = BinaryPluginTestBuilder.BuildMajorRecord(
            "WRLD",
            wrldId,
            compress: true,
            subrecords:
            [
                BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "DeferredWorld"),
                BinaryPluginTestBuilder.BuildSubrecord("OFST", [0xAA, 0xBB, 0xCC, 0xDD])
            ]);
        var extCell = BinaryPluginTestBuilder.BuildMajorRecord("CELL", extCellId);
        var itmRef = BinaryPluginTestBuilder.BuildMajorRecord("REFR", itmRefId);
        var tempGrup = BinaryPluginTestBuilder.BuildGrup(9, extCellId, itmRef);
        var cellChildren = BinaryPluginTestBuilder.BuildGrup(6, extCellId, tempGrup);
        var extSubBlock = BinaryPluginTestBuilder.BuildGrup(5, 0u, extCell, cellChildren);
        var extBlock = BinaryPluginTestBuilder.BuildGrup(4, 0u, extSubBlock);
        var worldChildren = BinaryPluginTestBuilder.BuildGrup(1, wrldId, extBlock);
        var wrldTop = BinaryPluginTestBuilder.BuildTopLevelGrup("WRLD", wrld, worldChildren);

        var tes4 = BinaryPluginTestBuilder.BuildTes4(
            flags: 0u, // .esl extension must enforce Master + Small at finalization!
            headerVersion: 1.71f,
            numRecords: 999u,
            masters: ["Skyrim.esm"]);

        var pluginKey = PluginKey.Parse("DeferredLight.esl");
        var originalBytes = BinaryPluginTestBuilder.Combine(tes4, wrldTop);

        // Pass 1 (intermediate, FinalizeHeaders = false): delete extCell + itmRef -> WorldChildren(1) completely prunes,
        // while TES4 and WRLD\OFST remain untouched until finalization!
        using var pass1Source = new MemoryStream(originalBytes, writable: false);
        var index1 = _scanner.Scan(pass1Source, pluginKey, TargetGame.SkyrimSE, ct);
        index1.TryGetRecord(PluginKey.Parse("Skyrim.esm"), wrldId, out var framedWrld).ShouldBeTrue();
        index1.TryGetRecord(PluginKey.Parse("Skyrim.esm"), extCellId, out var framedCell).ShouldBeTrue();
        index1.TryGetRecord(PluginKey.Parse("Skyrim.esm"), itmRefId, out var framedRef).ShouldBeTrue();

        var pass1Plan = _patcher.BuildPlan(
            pass1Source,
            index1,
            new SurgicalPatchRequest
            {
                DeletedRecordIndices = new HashSet<int> { framedCell.Index, framedRef.Index },
                FinalizeHeaders = false
            },
            ct);

        pass1Plan.EmptyGroupsRemoved.ShouldBe(5); // Temp(9), CellChildren(6), SubBlock(5), Block(4), WorldChildren(1)
        pass1Plan.WorldspaceOfstStrippedCount.ShouldBe(0); // deferred until finalization!

        using var pass1Dest = new MemoryStream();
        await _patcher.ApplyPlanAsync(pass1Source, pass1Dest, pass1Plan, ct);
        var pass1Bytes = pass1Dest.ToArray();

        // Finalization pass on converged buffer with HasPriorPassChanges = true + AdditionalModifiedWorldspaceIdentities
        using var finalSource = new MemoryStream(pass1Bytes, writable: false);
        var indexFinal = _scanner.Scan(finalSource, pluginKey, TargetGame.SkyrimSE, ct);
        indexFinal.Header.OriginalHedrNumRecords.ShouldBe(999u); // Pass 1 did not rewrite TES4!

        var finalPlan = _patcher.BuildPlan(
            finalSource,
            indexFinal,
            new SurgicalPatchRequest
            {
                FinalizeHeaders = true,
                HasPriorPassChanges = true,
                AdditionalModifiedWorldspaceIdentities = new HashSet<RecordIdentity> { framedWrld.Identity }
            },
            ct);

        finalPlan.HasEffectiveChanges.ShouldBeTrue();
        finalPlan.WorldspaceOfstStrippedCount.ShouldBe(1);
        finalPlan.SurvivingRecordCount.ShouldBe(1);
        finalPlan.SurvivingGroupCount.ShouldBe(1);
        finalPlan.ResultingHedrNumRecords.ShouldBe(2u);

        var outPath = Path.Combine(_sandboxRoot, pluginKey.FileName);
        await using (var fs = File.Create(outPath))
        {
            await _patcher.ApplyPlanAsync(finalSource, fs, finalPlan, ct);
        }

        using var overlay = SkyrimMod.CreateFromBinaryOverlay(
            new ModPath(ModKey.FromFileName(pluginKey.FileName), outPath),
            SkyrimRelease.SkyrimSE);

        overlay.ModHeader.Flags.HasFlag(SkyrimModHeader.HeaderFlag.Master).ShouldBeTrue();
        overlay.ModHeader.Flags.HasFlag(SkyrimModHeader.HeaderFlag.Small).ShouldBeTrue();
        overlay.ModHeader.Stats.NumRecords.ShouldBe(2u);
        overlay.ModHeader.INCC.ShouldBe(0);
        overlay.Worldspaces.Single().EditorID.ShouldBe("DeferredWorld");
        overlay.Worldspaces.Single().OffsetData.ShouldBeNull();
    }

    [Fact]
    public async Task BuildAndApply_PrunesPreExistingEmptyGrupOnlyAsEffectiveStructuralChangeAndShrinksOverflowOnam()
    {
        var ct = TestContext.Current.CancellationToken;
        // Pre-existing empty GRUP + surviving multi-master overrides (Master 0 and Master 1) with an existing XXXX-prefixed ONAM
        const uint m0InfoId = 0x0000_0300u;
        const uint m1NavmId = 0x0100_0200u;
        const uint m0DialId = 0x0000_0250u;
        const uint localRefId = 0x0200_0800u; // new record -> must NOT be in ONAM!

        var dialRec = BinaryPluginTestBuilder.BuildMajorRecord("DIAL", m0DialId);
        var infoRec = BinaryPluginTestBuilder.BuildMajorRecord("INFO", m0InfoId);
        var topicChildren = BinaryPluginTestBuilder.BuildGrup(7, m0DialId, infoRec);
        var dialTop = BinaryPluginTestBuilder.BuildTopLevelGrup("DIAL", dialRec, topicChildren);

        const uint cellId = 0x0000_0400u;
        var cellRec = BinaryPluginTestBuilder.BuildMajorRecord("CELL", cellId);
        var navmRec = BinaryPluginTestBuilder.BuildMajorRecord("NAVM", m1NavmId);
        var localRef = BinaryPluginTestBuilder.BuildMajorRecord("REFR", localRefId);
        var tempGrup = BinaryPluginTestBuilder.BuildGrup(9, cellId, navmRec, localRef);
        var cellChildren = BinaryPluginTestBuilder.BuildGrup(6, cellId, tempGrup);
        var subBlock = BinaryPluginTestBuilder.BuildGrup(3, 0u, cellRec, cellChildren);
        var block = BinaryPluginTestBuilder.BuildGrup(2, 0u, subBlock);
        var cellTop = BinaryPluginTestBuilder.BuildTopLevelGrup("CELL", block);

        var emptyMiscTop = BinaryPluginTestBuilder.BuildTopLevelGrup("MISC");

        // Build TES4 with a forced XXXX-prefixed stale ONAM (testing clean XXXX removal when shrinking < 64 KiB)
        var staleOverflowOnam = BinaryPluginTestBuilder.BuildOnamSubrecord([0x0000_0001u, 0x0000_0002u], forceOverflow: true);
        var tes4 = BinaryPluginTestBuilder.BuildTes4(
            flags: BinaryPluginTestBuilder.EsmFlag,
            headerVersion: 1.71f,
            masters: ["Skyrim.esm", "Update.esm"],
            extraSubrecordsAfterMasters: [staleOverflowOnam]);

        var pluginKey = PluginKey.Parse("EmptyGrupOnly.esm");
        using var source = new MemoryStream(
            BinaryPluginTestBuilder.Combine(tes4, emptyMiscTop, dialTop, cellTop),
            writable: false);

        var frameIndex = _scanner.Scan(source, pluginKey, TargetGame.SkyrimSE, ct);

        // Zero record deletions/replacements — ONLY the pre-existing empty MISC GRUP is pruned!
        var plan = _patcher.BuildPlan(
            source,
            frameIndex,
            new SurgicalPatchRequest
            {
                FinalizeHeaders = true
            },
            ct);

        plan.HasEffectiveChanges.ShouldBeTrue();
        plan.DeletedRecordCount.ShouldBe(0);
        plan.EmptyGroupsRemoved.ShouldBe(1);
        // Canonical ONAM order: Master 0 (DIAL 0x00000250, INFO 0x00000300), then Master 1 (NAVM 0x01000200); local REFR excluded!
        plan.ResultingOnamFormIds.ShouldBe([m0DialId, m0InfoId, m1NavmId]);

        var outPath = Path.Combine(_sandboxRoot, pluginKey.FileName);
        await using (var fs = File.Create(outPath))
        {
            await _patcher.ApplyPlanAsync(source, fs, plan, ct);
        }

        // Verify stale XXXX subrecord was removed when ONAM shrank below 64 KiB
        var outBytes = await File.ReadAllBytesAsync(outPath, ct);
        var tes4Len = 24 + (int)BinaryPrimitives.ReadUInt32LittleEndian(outBytes.AsSpan(4, 4));
        outBytes.AsSpan(0, tes4Len).IndexOf("XXXX"u8).ShouldBe(-1);

        using var overlay = SkyrimMod.CreateFromBinaryOverlay(
            new ModPath(ModKey.FromFileName(pluginKey.FileName), outPath),
            SkyrimRelease.SkyrimSE);
        overlay.ModHeader.OverriddenForms.ShouldNotBeNull();
        overlay.ModHeader.OverriddenForms.Count.ShouldBe(3);
        overlay.ModHeader.Stats.NumRecords.ShouldBe(plan.ResultingHedrNumRecords);
    }

    [Fact]
    public async Task BuildAndApply_PreservesLocalizedStringsIndicesFloatBitPatternsAndUntouchedCompressedRecordsVerbatim()
    {
        var ct = TestContext.Current.CancellationToken;
        // Localized plugin (TES4.Localized = 0x80) with:
        // - Untouched uncompressed WEAP holding a 4-byte .STRINGS lstring index (0x0004_2A19) in FULL,
        //   negative-zero / denormal float bit patterns, and an unknown subrecord;
        // - Untouched compressed ARMO holding a 4-byte .STRINGS lstring index (0x0000_BEEF) in FULL;
        // - One ITM WEAP deleted so finalization runs.
        var untouchedUncompressedWeap = BinaryPluginTestBuilder.BuildMajorRecord(
            "WEAP",
            rawFormId: 0x0100_0801u,
            subrecords:
            [
                BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "LocalizedSword"),
                BinaryPluginTestBuilder.BuildUInt32Subrecord("FULL", 0x0004_2A19u), // localized .STRINGS ID!
                BinaryPluginTestBuilder.BuildSubrecord("DATA", [0x00, 0x00, 0x00, 0x80, 0x01, 0x00, 0x00, 0x00, 0x0A, 0x00]), // -0.0f + denormal float bit patterns
                BinaryPluginTestBuilder.BuildSubrecord("UNKN", [0x13, 0x37, 0xC0, 0xDE])
            ]);
        var itmWeap = BinaryPluginTestBuilder.BuildMajorRecord("WEAP", rawFormId: 0x0000_0700u);
        var weapTop = BinaryPluginTestBuilder.BuildTopLevelGrup("WEAP", itmWeap, untouchedUncompressedWeap);

        var untouchedCompressedArmo = BinaryPluginTestBuilder.BuildMajorRecord(
            "ARMO",
            rawFormId: 0x0100_0802u,
            compress: true,
            subrecords:
            [
                BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "LocalizedCompressedArmor"),
                BinaryPluginTestBuilder.BuildUInt32Subrecord("FULL", 0x0000_BEEFu)
            ]);
        var armoTop = BinaryPluginTestBuilder.BuildTopLevelGrup("ARMO", untouchedCompressedArmo);

        var tes4 = BinaryPluginTestBuilder.BuildTes4(
            flags: BinaryPluginTestBuilder.LocalizedFlag,
            headerVersion: 1.71f,
            masters: ["Skyrim.esm"]);

        var pluginKey = PluginKey.Parse("LocalizedFidelity.esp");
        using var source = new MemoryStream(
            BinaryPluginTestBuilder.Combine(tes4, weapTop, armoTop),
            writable: false);

        var frameIndex = _scanner.Scan(source, pluginKey, TargetGame.SkyrimSE, ct);
        frameIndex.Header.IsLocalized.ShouldBeTrue();
        frameIndex.TryGetRecord(PluginKey.Parse("Skyrim.esm"), 0x000700u, out var framedItm).ShouldBeTrue();

        var plan = _patcher.BuildPlan(
            source,
            frameIndex,
            new SurgicalPatchRequest
            {
                DeletedRecordIndices = new HashSet<int> { framedItm.Index },
                FinalizeHeaders = true
            },
            ct);

        using var dest = new MemoryStream();
        await _patcher.ApplyPlanAsync(source, dest, plan, ct);
        var outputBytes = dest.ToArray();

        using var verifyStream = new MemoryStream(outputBytes, writable: false);
        var rescan = _scanner.Scan(verifyStream, pluginKey, TargetGame.SkyrimSE, ct);
        rescan.Header.IsLocalized.ShouldBeTrue();

        rescan.TryGetRecord(pluginKey, 0x000801u, out var survivingWeap).ShouldBeTrue();
        outputBytes.AsSpan((int)survivingWeap.StartOffset, (int)survivingWeap.Length)
            .SequenceEqual(untouchedUncompressedWeap)
            .ShouldBeTrue();

        rescan.TryGetRecord(pluginKey, 0x000802u, out var survivingArmo).ShouldBeTrue();
        survivingArmo.IsCompressed.ShouldBeTrue();
        outputBytes.AsSpan((int)survivingArmo.StartOffset, (int)survivingArmo.Length)
            .SequenceEqual(untouchedCompressedArmo)
            .ShouldBeTrue();
    }

    [Theory]
    [InlineData("LightMaster.esl", 0u, true)]                                   // .esl enforces Master+Small -> ONAM emitted
    [InlineData("MasterFlagged.esp", BinaryPluginTestBuilder.EsmFlag, true)]    // ESM-flagged .esp -> ONAM emitted
    [InlineData("LightFlaggedEspfe.esp", BinaryPluginTestBuilder.EslFlag, false)] // ESL-only .esp (no ESM flag) -> ONAM omitted per xEdit rule
    public async Task BuildAndApply_EnforcesSkyrimOnamDistinctionAcrossEslEsmFlaggedEspAndEspfe(
        string fileName,
        uint initialFlags,
        bool expectedEmitOnam)
    {
        var ct = TestContext.Current.CancellationToken;
        const uint cellId = 0x0000_0500u;
        const uint refId = 0x0000_0501u;
        const uint itmId = 0x0000_0502u;

        var cell = BinaryPluginTestBuilder.BuildMajorRecord("CELL", cellId);
        var keepRef = BinaryPluginTestBuilder.BuildMajorRecord("REFR", refId);
        var itmRef = BinaryPluginTestBuilder.BuildMajorRecord("REFR", itmId);
        var temp = BinaryPluginTestBuilder.BuildGrup(9, cellId, keepRef, itmRef);
        var children = BinaryPluginTestBuilder.BuildGrup(6, cellId, temp);
        var subBlock = BinaryPluginTestBuilder.BuildGrup(3, 0u, cell, children);
        var block = BinaryPluginTestBuilder.BuildGrup(2, 0u, subBlock);
        var cellTop = BinaryPluginTestBuilder.BuildTopLevelGrup("CELL", block);
        var tes4 = BinaryPluginTestBuilder.BuildTes4(
            flags: initialFlags,
            headerVersion: 1.71f,
            masters: ["Skyrim.esm"],
            onamFormIds: [refId, itmId]);

        var pluginKey = PluginKey.Parse(fileName);
        using var source = new MemoryStream(BinaryPluginTestBuilder.Combine(tes4, cellTop), writable: false);
        var index = _scanner.Scan(source, pluginKey, TargetGame.SkyrimSE, ct);
        index.TryGetRecord(PluginKey.Parse("Skyrim.esm"), itmId, out var itm).ShouldBeTrue();

        var plan = _patcher.BuildPlan(
            source,
            index,
            new SurgicalPatchRequest
            {
                DeletedRecordIndices = new HashSet<int> { itm.Index },
                FinalizeHeaders = true
            },
            ct);

        if (expectedEmitOnam)
        {
            plan.ResultingOnamFormIds.ShouldBe([refId]);
        }
        else
        {
            plan.ResultingOnamFormIds.ShouldBeEmpty();
        }

        var outPath = Path.Combine(_sandboxRoot, fileName);
        await using (var fs = File.Create(outPath))
        {
            await _patcher.ApplyPlanAsync(source, fs, plan, ct);
        }

        using var overlay = SkyrimMod.CreateFromBinaryOverlay(
            new ModPath(ModKey.FromFileName(fileName), outPath),
            SkyrimRelease.SkyrimSE);

        if (expectedEmitOnam)
        {
            overlay.ModHeader.OverriddenForms.ShouldNotBeNull();
            overlay.ModHeader.OverriddenForms.Select(static f => f.FormKey.ID).ShouldBe([refId]);
        }
        else
        {
            overlay.ModHeader.OverriddenForms.ShouldBeNull();
        }
    }
}
