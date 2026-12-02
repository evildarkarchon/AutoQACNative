using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Fallout4;
using AutoQACNative.Games.Skyrim;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Patching;

public sealed class RecordLocatorFrameScannerTests : IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly IPluginFrameScanner _scanner;

    public RecordLocatorFrameScannerTests()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        services.AddAutoQACFallout4();
        _provider = services.BuildServiceProvider();
        _scanner = _provider.GetRequiredService<IPluginFrameScanner>();
    }

    public void Dispose() => _provider.Dispose();

    [Fact]
    public void Scan_CapturesPreExistingEmptyGrupsAndComputesExactHedrNumRecords()
    {
        var ct = TestContext.Current.CancellationToken;
        var emptyArmoGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("ARMO");
        var weapRecord = BinaryPluginTestBuilder.BuildMajorRecord(
            "WEAP",
            rawFormId: 0x0000_0800u,
            subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "TestSword"));
        var weapGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("WEAP", weapRecord);

        // Nested CELL hierarchy with an empty persistent child GRUP (type 8) and populated temporary child GRUP (type 9)
        const uint cellFormId = 0x0000_0900u;
        var cellRec = BinaryPluginTestBuilder.BuildMajorRecord(
            "CELL",
            rawFormId: cellFormId,
            subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "TestInteriorCell"));
        var emptyPersistentGrup = BinaryPluginTestBuilder.BuildGrup(groupType: 8, rawLabel: cellFormId);
        var refrRec = BinaryPluginTestBuilder.BuildMajorRecord(
            "REFR",
            rawFormId: 0x0000_0901u);
        var tempGrup = BinaryPluginTestBuilder.BuildGrup(groupType: 9, rawLabel: cellFormId, refrRec);
        var cellChildrenGrup = BinaryPluginTestBuilder.BuildGrup(groupType: 6, rawLabel: cellFormId, emptyPersistentGrup, tempGrup);
        var subBlockGrup = BinaryPluginTestBuilder.BuildGrup(groupType: 3, rawLabel: 0u, cellRec, cellChildrenGrup);
        var blockGrup = BinaryPluginTestBuilder.BuildGrup(groupType: 2, rawLabel: 0u, subBlockGrup);
        var cellTopGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("CELL", blockGrup);

        var tes4 = BinaryPluginTestBuilder.BuildTes4(
            headerVersion: 1.71f,
            formVersion: 44,
            masters: ["Skyrim.esm"]);

        var pluginBytes = BinaryPluginTestBuilder.Combine(tes4, emptyArmoGrup, weapGrup, cellTopGrup);

        using var ms = new MemoryStream(pluginBytes, writable: false);
        var index = _scanner.Scan(ms, PluginKey.Parse("Sample.esp"), TargetGame.SkyrimSE, ct);

        // Records: WEAP, CELL, REFR = 3
        // Groups: ARMO (empty), WEAP, CELL(0), Block(2), SubBlock(3), CellChildren(6), Persistent(8, empty), Temp(9) = 8
        index.Records.Count.ShouldBe(3);
        index.Groups.Count.ShouldBe(8);
        index.TotalRecordAndGroupCount.ShouldBe(11);

        // Pre-existing empty GRUPs are present in Groups
        index.Groups.Count(g => g.DirectChildRecordIndices.Count == 0 && g.DirectChildGroupIndices.Count == 0).ShouldBe(2);

        // Explicit parent-container linkage: CELL <-> CellChildren (GroupType 6)
        index.TryGetRecord(PluginKey.Parse("Skyrim.esm"), 0x000900u, out var framedCell).ShouldBeTrue();
        framedCell.ChildGroupIndex.ShouldNotBeNull();
        var linkedChildrenGrup = index.Groups[framedCell.ChildGroupIndex.Value];
        linkedChildrenGrup.GroupType.ShouldBe(PluginGroupType.CellChildren);
        linkedChildrenGrup.ParentRecordIndex.ShouldBe(framedCell.Index);
        linkedChildrenGrup.ParentFormKey.ShouldBe(new PluginFormKey(PluginKey.Parse("Skyrim.esm"), 0x000900u));
    }

    [Fact]
    public void Scan_LinksWorldspaceDialogAndFallout4QuestChildrenIncludingOrphanedQuestChildren()
    {
        var ct = TestContext.Current.CancellationToken;
        const uint wrldId = 0x0000_003Cu;
        const uint extCellId = 0x0000_1000u;
        const uint qustId = 0x0000_2000u;
        const uint orphanQustId = 0x0000_2500u;
        const uint dialId = 0x0000_2100u;
        const uint infoId = 0x0000_2101u;

        // WRLD -> GroupType 1 -> GroupType 4 -> GroupType 5 -> CELL
        var wrldRec = BinaryPluginTestBuilder.BuildMajorRecord("WRLD", wrldId, formVersion: 131);
        var extCellRec = BinaryPluginTestBuilder.BuildMajorRecord("CELL", extCellId, formVersion: 131);
        var extSubBlock = BinaryPluginTestBuilder.BuildGrup(5, 0u, extCellRec);
        var extBlock = BinaryPluginTestBuilder.BuildGrup(4, 0u, extSubBlock);
        var worldChildren = BinaryPluginTestBuilder.BuildGrup(1, wrldId, extBlock);
        var wrldTop = BinaryPluginTestBuilder.BuildTopLevelGrup("WRLD", wrldRec, worldChildren);

        // FO4 QUST -> GroupType 10 -> DIAL -> GroupType 7 -> INFO, plus an ORPHANED GroupType 10 (no preceding QUST!)
        var qustRec = BinaryPluginTestBuilder.BuildMajorRecord("QUST", qustId, formVersion: 131);
        var dialRec = BinaryPluginTestBuilder.BuildMajorRecord("DIAL", dialId, formVersion: 131);
        var infoRec = BinaryPluginTestBuilder.BuildMajorRecord("INFO", infoId, formVersion: 131);
        var topicChildren = BinaryPluginTestBuilder.BuildGrup(7, dialId, infoRec);
        var questChildren = BinaryPluginTestBuilder.BuildGrup(10, qustId, dialRec, topicChildren);

        var orphanDial = BinaryPluginTestBuilder.BuildMajorRecord("DIAL", 0x0000_2600u, formVersion: 131);
        var orphanedQuestChildren = BinaryPluginTestBuilder.BuildGrup(10, orphanQustId, orphanDial);

        var qustTop = BinaryPluginTestBuilder.BuildTopLevelGrup("QUST", qustRec, questChildren, orphanedQuestChildren);

        var tes4 = BinaryPluginTestBuilder.BuildTes4(
            headerVersion: 1.0f,
            formVersion: 131,
            masters: ["Fallout4.esm"]);

        var pluginBytes = BinaryPluginTestBuilder.Combine(tes4, wrldTop, qustTop);

        using var ms = new MemoryStream(pluginBytes, writable: false);
        var index = _scanner.Scan(ms, PluginKey.Parse("FalloutPatch.esp"), TargetGame.Fallout4, ct);

        // WRLD <-> WorldChildren (1)
        index.TryGetRecord(PluginKey.Parse("Fallout4.esm"), wrldId, out var framedWrld).ShouldBeTrue();
        framedWrld.ChildGroupIndex.ShouldNotBeNull();
        index.Groups[framedWrld.ChildGroupIndex.Value].GroupType.ShouldBe(PluginGroupType.WorldChildren);
        index.Groups[framedWrld.ChildGroupIndex.Value].ParentRecordIndex.ShouldBe(framedWrld.Index);

        // QUST <-> QuestChildren (10)
        index.TryGetRecord(PluginKey.Parse("Fallout4.esm"), qustId, out var framedQust).ShouldBeTrue();
        framedQust.ChildGroupIndex.ShouldNotBeNull();
        index.Groups[framedQust.ChildGroupIndex.Value].GroupType.ShouldBe(PluginGroupType.QuestChildren);
        index.Groups[framedQust.ChildGroupIndex.Value].IsOrphanedQuestChildren.ShouldBeFalse();
        index.Groups[framedQust.ChildGroupIndex.Value].ParentRecordIndex.ShouldBe(framedQust.Index);

        // DIAL <-> TopicChildren (7)
        index.TryGetRecord(PluginKey.Parse("Fallout4.esm"), dialId, out var framedDial).ShouldBeTrue();
        framedDial.ChildGroupIndex.ShouldNotBeNull();
        index.Groups[framedDial.ChildGroupIndex.Value].GroupType.ShouldBe(PluginGroupType.TopicChildren);
        index.Groups[framedDial.ChildGroupIndex.Value].ParentRecordIndex.ShouldBe(framedDial.Index);

        // Orphaned QuestChildren (10) preserved with ParentRecordIndex == null and decoded ParentFormKey
        var orphanGroup = index.Groups.Single(g => g.IsOrphanedQuestChildren);
        orphanGroup.GroupType.ShouldBe(PluginGroupType.QuestChildren);
        orphanGroup.ParentRecordIndex.ShouldBeNull();
        orphanGroup.ParentFormKey.ShouldBe(new PluginFormKey(PluginKey.Parse("Fallout4.esm"), orphanQustId));
        orphanGroup.DirectChildRecordIndices.Count.ShouldBe(1);
    }

    [Fact]
    public void Scan_FailsClosedOnDuplicateFormKeyWithinPlugin()
    {
        var ct = TestContext.Current.CancellationToken;
        var rec1 = BinaryPluginTestBuilder.BuildMajorRecord(
            "WEAP",
            rawFormId: 0x0000_0801u,
            subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "FirstCopy"));
        var rec2 = BinaryPluginTestBuilder.BuildMajorRecord(
            "WEAP",
            rawFormId: 0x0000_0801u,
            subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "DuplicateCopy"));
        var weapGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("WEAP", rec1, rec2);
        var tes4 = BinaryPluginTestBuilder.BuildTes4(masters: ["Skyrim.esm"]);

        var pluginBytes = BinaryPluginTestBuilder.Combine(tes4, weapGrup);

        using var ms = new MemoryStream(pluginBytes, writable: false);
        var ex = Should.Throw<DuplicateFormKeyException>(() =>
            _scanner.Scan(ms, PluginKey.Parse("CorruptDup.esp"), TargetGame.SkyrimSE, ct));

        ex.Plugin.ShouldBe(PluginKey.Parse("CorruptDup.esp"));
        ex.DuplicateRecord.OriginatingPlugin.ShouldBe(PluginKey.Parse("Skyrim.esm"));
        ex.DuplicateRecord.FormId.ShouldBe(0x000801u);
        ex.DuplicateOffset.ShouldBeGreaterThan(ex.FirstOffset);
    }

    [Fact]
    public void Scan_FailsClosedOnOutOfBoundsLightPluginFormId()
    {
        var ct = TestContext.Current.CancellationToken;
        // New record originating in Light plugin (master index 1 >= 1 master) with FormID 0x1000 (> 0xFFF limit)
        var outOfBoundsRec = BinaryPluginTestBuilder.BuildMajorRecord("WEAP", rawFormId: 0x0100_1000u);
        var weapGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("WEAP", outOfBoundsRec);
        var tes4 = BinaryPluginTestBuilder.BuildTes4(
            flags: BinaryPluginTestBuilder.EsmFlag | BinaryPluginTestBuilder.EslFlag,
            headerVersion: 1.71f,
            masters: ["Skyrim.esm"]);

        var pluginBytes = BinaryPluginTestBuilder.Combine(tes4, weapGrup);

        using var ms = new MemoryStream(pluginBytes, writable: false);
        var ex = Should.Throw<PluginStructuralCorruptionException>(() =>
            _scanner.Scan(ms, PluginKey.Parse("BadLight.esl"), TargetGame.SkyrimSE, ct));

        ex.Message.ShouldContain("Light", Case.Insensitive);

        // Also verify low-range rejection (< 0x800) when HEDR.Version == 1.70f in Skyrim SE
        var lowRangeRec = BinaryPluginTestBuilder.BuildMajorRecord("WEAP", rawFormId: 0x0100_07FFu);
        var lowRangeGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("WEAP", lowRangeRec);
        var tes4V170 = BinaryPluginTestBuilder.BuildTes4(
            flags: BinaryPluginTestBuilder.EslFlag,
            headerVersion: 1.70f,
            masters: ["Skyrim.esm"]);
        var v170Bytes = BinaryPluginTestBuilder.Combine(tes4V170, lowRangeGrup);

        using var ms170 = new MemoryStream(v170Bytes, writable: false);
        Should.Throw<PluginStructuralCorruptionException>(() =>
            _scanner.Scan(ms170, PluginKey.Parse("BadLowRange.esp"), TargetGame.SkyrimSE, ct));

        // Null local FormID (0x000000) is always rejected even on >= 1.71f headers with masters
        var nullLocalRec = BinaryPluginTestBuilder.BuildMajorRecord("WEAP", rawFormId: 0x0100_0000u);
        var nullLocalBytes = BinaryPluginTestBuilder.Combine(
            tes4,
            BinaryPluginTestBuilder.BuildTopLevelGrup("WEAP", nullLocalRec));
        using var msNullLocal = new MemoryStream(nullLocalBytes, writable: false);
        Should.Throw<PluginStructuralCorruptionException>(() =>
            _scanner.Scan(msNullLocal, PluginKey.Parse("BadNullLocal.esl"), TargetGame.SkyrimSE, ct));
    }

    [Fact]
    public void Scan_ChecksCancellationAt1024RecordIntervalViaAdditionalCriteria()
    {
        // Build 2,500 minimal 24-byte WEAP records (~60 KiB) so the 1,024-record checkpoint fires mid-scan
        const int totalRecords = 2500;
        var records = new byte[totalRecords][];
        for (var i = 0; i < totalRecords; i++)
        {
            records[i] = BinaryPluginTestBuilder.BuildMajorRecord("WEAP", rawFormId: 0x0000_0800u + (uint)i);
        }

        var weapGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("WEAP", records);
        var tes4 = BinaryPluginTestBuilder.BuildTes4(masters: ["Skyrim.esm"]);
        var pluginBytes = BinaryPluginTestBuilder.Combine(tes4, weapGrup);

        using var cts = new CancellationTokenSource();
        long bytesRead = 0;
        using var stream = new ThresholdCancellingStream(
            pluginBytes,
            cancelAfterBytes: tes4.Length + 24 + (200 * 24), // cancel after ~200 records
            cts,
            onPosition: pos => bytesRead = pos);

        Should.Throw<OperationCanceledException>(() =>
            _scanner.Scan(stream, PluginKey.Parse("ManyRecords.esp"), TargetGame.SkyrimSE, cts.Token));

        // Must stop right around the 1,024-record checkpoint (far before scanning all 2,500 records)
        var maxExpectedBytes = tes4.Length + 24 + (1024 * 24) + 8192; // +8 KiB stream read-ahead buffer
        bytesRead.ShouldBeLessThanOrEqualTo(maxExpectedBytes);
    }

    [Fact]
    public void Scan_FailsClosedOnClampedDuplicateFormKeysAndStructuralCorruption()
    {
        var ct = TestContext.Current.CancellationToken;
        // 1. Two records with different out-of-range master indices (0x05 and 0x06) in a 1-master plugin
        //    both clamp to CurrentMod:0x000800 -> must fail closed as DuplicateFormKeyException!
        var clamped1 = BinaryPluginTestBuilder.BuildMajorRecord("WEAP", 0x0500_0800u);
        var clamped2 = BinaryPluginTestBuilder.BuildMajorRecord("WEAP", 0x0600_0800u);
        var dupBytes = BinaryPluginTestBuilder.Combine(
            BinaryPluginTestBuilder.BuildTes4(masters: ["Skyrim.esm"]),
            BinaryPluginTestBuilder.BuildTopLevelGrup("WEAP", clamped1, clamped2));

        using (var ms = new MemoryStream(dupBytes, writable: false))
        {
            var ex = Should.Throw<DuplicateFormKeyException>(() =>
                _scanner.Scan(ms, PluginKey.Parse("ClampedDup.esp"), TargetGame.SkyrimSE, ct));
            ex.DuplicateRecord.OriginatingPlugin.ShouldBe(PluginKey.Parse("ClampedDup.esp"));
            ex.DuplicateRecord.FormId.ShouldBe(0x000800u);
        }

        // 2. Missing HEDR subrecord in TES4 -> PluginStructuralCorruptionException
        var missingHedrBytes = BinaryPluginTestBuilder.BuildTes4(includeHedr: false);
        using (var ms = new MemoryStream(missingHedrBytes, writable: false))
        {
            Should.Throw<PluginStructuralCorruptionException>(() =>
                _scanner.Scan(ms, PluginKey.Parse("NoHedr.esp"), TargetGame.SkyrimSE, ct));
        }

        // 3. Trailing garbage bytes after top-level GRUP -> PluginStructuralCorruptionException
        var trailingGarbage = BinaryPluginTestBuilder.Combine(
            BinaryPluginTestBuilder.BuildTes4(masters: ["Skyrim.esm"]),
            BinaryPluginTestBuilder.BuildTopLevelGrup("WEAP"),
            [0x01, 0x02, 0x03, 0x04]);
        using (var ms = new MemoryStream(trailingGarbage, writable: false))
        {
            Should.Throw<PluginStructuralCorruptionException>(() =>
                _scanner.Scan(ms, PluginKey.Parse("TrailingJunk.esp"), TargetGame.SkyrimSE, ct));
        }

        // 4. Fallout 4 GroupType 10 inside a Skyrim SE plugin -> PluginStructuralCorruptionException
        var questChild = BinaryPluginTestBuilder.BuildGrup(10, 0x0000_2500u);
        var qustTop = BinaryPluginTestBuilder.BuildTopLevelGrup("QUST", questChild);
        var invalidSkyrimQuestChildren = BinaryPluginTestBuilder.Combine(
            BinaryPluginTestBuilder.BuildTes4(masters: ["Skyrim.esm"]),
            qustTop);
        using (var ms = new MemoryStream(invalidSkyrimQuestChildren, writable: false))
        {
            Should.Throw<PluginStructuralCorruptionException>(() =>
                _scanner.Scan(ms, PluginKey.Parse("InvalidSkyrimGrup10.esp"), TargetGame.SkyrimSE, ct));
        }
    }
}
