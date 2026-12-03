using System.Buffers.Binary;
using AutoQACNative.Core.Adapters.MasterCache;
using AutoQACNative.Core.Tests.Patching;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Engine.MasterCache;

public sealed class MasterTopLevelGrupScannerTests
{
    [Fact]
    public void ScanHeaderAndTopLevelGrups_DiscoversAllTopLevelRangesWithoutReadingPayloads()
    {
        var masterModKey = ModKey.FromFileName("BaseMaster.esm");
        var tes4 = BinaryPluginTestBuilder.BuildTes4(
            flags: BinaryPluginTestBuilder.EsmFlag,
            headerVersion: 1.71f,
            numRecords: 4);

        var weapRec = BinaryPluginTestBuilder.BuildMajorRecord(
            "WEAP",
            rawFormId: 0x0000_0800u,
            subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "TestSword"));
        var weapGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("WEAP", weapRec);

        var factRec = BinaryPluginTestBuilder.BuildMajorRecord(
            "FACT",
            rawFormId: 0x0000_0801u,
            subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "TestFaction"));
        var factGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("FACT", factRec);

        var pluginBytes = BinaryPluginTestBuilder.Combine(tes4, weapGrup, factGrup);
        using var trackingStream = new ReadTrackingMemoryStream(pluginBytes);

        var headerInfo = MasterTopLevelGrupScanner.ScanHeaderAndTopLevelGrups(
            trackingStream,
            GameRelease.SkyrimSE,
            masterModKey,
            cancellationToken: TestContext.Current.CancellationToken);

        headerInfo.ModKey.ShouldBe(masterModKey);
        headerInfo.Release.ShouldBe(GameRelease.SkyrimSE);
        headerInfo.ModHeaderVersion.ShouldBe(1.71f);
        headerInfo.Tes4TotalLength.ShouldBe(tes4.Length);
        headerInfo.TopLevelGrupsByType.Count.ShouldBe(2);

        var weapSpan = headerInfo.TopLevelGrupsByType[new RecordType("WEAP")].ShouldHaveSingleItem();
        weapSpan.StartOffset.ShouldBe(tes4.Length);
        weapSpan.EndOffsetExclusive.ShouldBe(tes4.Length + weapGrup.Length);

        var factSpan = headerInfo.TopLevelGrupsByType[new RecordType("FACT")].ShouldHaveSingleItem();
        factSpan.StartOffset.ShouldBe(tes4.Length + weapGrup.Length);
        factSpan.EndOffsetExclusive.ShouldBe(pluginBytes.Length);

        // Verify payloads inside GRUPs were never read during top-level discovery
        trackingStream.TotalBytesRead.ShouldBeLessThanOrEqualTo(tes4.Length + (2 * 24));
    }

    [Fact]
    public void ScanTopLevelGrupRecords_IndexesNestedWorldspaceNavmAndCompressedRecordsWithoutScanningOtherGrups()
    {
        var baseModKey = ModKey.FromFileName("Skyrim.esm");
        var dlcModKey = ModKey.FromFileName("Dawnguard.esm");

        var tes4 = BinaryPluginTestBuilder.BuildTes4(
            flags: BinaryPluginTestBuilder.EsmFlag,
            headerVersion: 1.71f,
            masters: ["Skyrim.esm"]);

        // An untouched STAT group whose bytes must never be read when scanning WRLD
        var statRec = BinaryPluginTestBuilder.BuildMajorRecord(
            "STAT",
            rawFormId: 0x0100_0900u,
            subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "UntouchedStatic"));
        var statGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("STAT", statRec);

        // Nested WRLD -> WorldChildren -> CELL -> CellChildren -> CellTemporaryChildren -> NAVM (compressed)
        var wrldRec = BinaryPluginTestBuilder.BuildMajorRecord(
            "WRLD",
            rawFormId: 0x0000_003Cu, // overrides Skyrim.esm:00003C
            subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "Tamriel"));
        var navmRec = BinaryPluginTestBuilder.BuildMajorRecord(
            "NAVM",
            rawFormId: 0x0100_0A00u, // new record in Dawnguard.esm (master index 1)
            compress: true,
            subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "TestNavm"));
        var tempGrup = BinaryPluginTestBuilder.BuildGrup(groupType: 9, rawLabel: 0x0100_0A01u, navmRec);
        var cellRec = BinaryPluginTestBuilder.BuildMajorRecord(
            "CELL",
            rawFormId: 0x0100_0A01u,
            subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "ExtCell"));
        var cellChildren = BinaryPluginTestBuilder.BuildGrup(groupType: 6, rawLabel: 0x0100_0A01u, tempGrup);
        var wrldChildren = BinaryPluginTestBuilder.BuildGrup(groupType: 1, rawLabel: 0x0000_003Cu, cellRec, cellChildren);
        var wrldGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("WRLD", wrldRec, wrldChildren);

        var pluginBytes = BinaryPluginTestBuilder.Combine(tes4, statGrup, wrldGrup);
        using var stream = new ReadTrackingMemoryStream(pluginBytes);

        var headerInfo = MasterTopLevelGrupScanner.ScanHeaderAndTopLevelGrups(
            stream,
            GameRelease.SkyrimSE,
            dlcModKey,
            cancellationToken: TestContext.Current.CancellationToken);

        stream.ResetReadTracking();

        var index = MasterTopLevelGrupScanner.ScanTopLevelGrupRecords(
            stream,
            headerInfo,
            new RecordType("WRLD"),
            TestContext.Current.CancellationToken);

        // Verify STAT range was never read
        var statStart = tes4.Length;
        var statEnd = tes4.Length + statGrup.Length;
        stream.ReadRanges.ShouldNotContain(r => r.Start < statEnd && r.End > statStart);

        // Verify WRLD, CELL, and NAVM were indexed with correct FormKeys, raw byte slices, and InWorldspace flags
        var wrldKey = new FormKey(baseModKey, 0x0000_003Cu);
        var cellKey = new FormKey(dlcModKey, 0x0000_0A01u);
        var navmKey = new FormKey(dlcModKey, 0x0000_0A00u);

        index.ShouldContainKey(wrldKey);
        index[wrldKey].RecordType.ShouldBe(new RecordType("WRLD"));
        index[wrldKey].InWorldspace.ShouldBeFalse();
        index[wrldKey].Length.ShouldBe(wrldRec.Length);

        index.ShouldContainKey(cellKey);
        index[cellKey].RecordType.ShouldBe(new RecordType("CELL"));
        index[cellKey].InWorldspace.ShouldBeTrue();

        index.ShouldContainKey(navmKey);
        var navmLoc = index[navmKey];
        navmLoc.RecordType.ShouldBe(new RecordType("NAVM"));
        navmLoc.InWorldspace.ShouldBeTrue();
        navmLoc.Length.ShouldBe(navmRec.Length);

        // Slice directly from pluginBytes and verify exact un-decompressed bytes match
        var rawSlice = pluginBytes.AsSpan((int)navmLoc.Offset, navmLoc.Length);
        rawSlice.SequenceEqual(navmRec).ShouldBeTrue();
        (BinaryPrimitives.ReadUInt32LittleEndian(rawSlice.Slice(8, 4)) & BinaryPluginTestBuilder.CompressedFlag)
            .ShouldNotBe(0u);
    }

    [Fact]
    public void TryFindRecordHeaderInSingleMaster_SkipsExcludedGrupsAndFindsRecordType()
    {
        var masterModKey = ModKey.FromFileName("Master.esm");
        var tes4 = BinaryPluginTestBuilder.BuildTes4(flags: BinaryPluginTestBuilder.EsmFlag);

        var factRec = BinaryPluginTestBuilder.BuildMajorRecord(
            "FACT",
            rawFormId: 0x0000_0801u,
            subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "SomeFaction"));
        var factGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("FACT", factRec);

        var miscRec = BinaryPluginTestBuilder.BuildMajorRecord(
            "MISC",
            rawFormId: 0x0000_0802u,
            subrecords: BinaryPluginTestBuilder.BuildZStringSubrecord("EDID", "SomeMisc"));
        var miscGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("MISC", miscRec);

        var pluginBytes = BinaryPluginTestBuilder.Combine(tes4, factGrup, miscGrup);
        using var stream = new ReadTrackingMemoryStream(pluginBytes);

        var headerInfo = MasterTopLevelGrupScanner.ScanHeaderAndTopLevelGrups(
            stream,
            GameRelease.SkyrimSE,
            masterModKey,
            cancellationToken: TestContext.Current.CancellationToken);

        stream.ResetReadTracking();

        var targetFormKey = new FormKey(masterModKey, 0x0000_0802u);
        var found = MasterTopLevelGrupScanner.TryFindRecordHeaderInSingleMaster(
            stream,
            headerInfo,
            targetFormKey,
            out var location,
            skipTopLevelGrups: new HashSet<RecordType> { new("FACT") },
            cancellationToken: TestContext.Current.CancellationToken);

        found.ShouldBeTrue();
        location.RecordType.ShouldBe(new RecordType("MISC"));
        location.Length.ShouldBe(miscRec.Length);

        // FACT GRUP must have been skipped completely
        var factStart = tes4.Length;
        var factEnd = tes4.Length + factGrup.Length;
        stream.ReadRanges.ShouldNotContain(r => r.Start < factEnd && r.End > factStart);
    }

    [Fact]
    public void ScanTopLevelGrupRecords_HonorsCancellationToken()
    {
        var masterModKey = ModKey.FromFileName("Cancel.esm");
        var tes4 = BinaryPluginTestBuilder.BuildTes4(flags: BinaryPluginTestBuilder.EsmFlag);
        var records = new byte[1100][];
        for (var i = 0; i < records.Length; i++)
        {
            records[i] = BinaryPluginTestBuilder.BuildMajorRecord(
                "MISC",
                rawFormId: (uint)(0x0000_0800 + i));
        }

        var miscGrup = BinaryPluginTestBuilder.BuildTopLevelGrup("MISC", records);
        var pluginBytes = BinaryPluginTestBuilder.Combine(tes4, miscGrup);
        using var stream = new MemoryStream(pluginBytes);

        var headerInfo = MasterTopLevelGrupScanner.ScanHeaderAndTopLevelGrups(
            stream,
            GameRelease.SkyrimSE,
            masterModKey,
            cancellationToken: TestContext.Current.CancellationToken);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Should.Throw<OperationCanceledException>(() =>
            MasterTopLevelGrupScanner.ScanTopLevelGrupRecords(
                stream,
                headerInfo,
                new RecordType("MISC"),
                cts.Token));
    }

    private sealed class ReadTrackingMemoryStream : MemoryStream
    {
        public ReadTrackingMemoryStream(byte[] buffer)
            : base(buffer, writable: false)
        {
        }

        public long TotalBytesRead { get; private set; }
        public List<(long Start, long End)> ReadRanges { get; } = [];

        public void ResetReadTracking()
        {
            TotalBytesRead = 0;
            ReadRanges.Clear();
        }

        private bool _tracking;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_tracking)
            {
                return base.Read(buffer, offset, count);
            }

            _tracking = true;
            try
            {
                var start = Position;
                var read = base.Read(buffer, offset, count);
                if (read > 0)
                {
                    TotalBytesRead += read;
                    ReadRanges.Add((start, start + read));
                }

                return read;
            }
            finally
            {
                _tracking = false;
            }
        }

        public override int Read(Span<byte> buffer)
        {
            if (_tracking)
            {
                return base.Read(buffer);
            }

            _tracking = true;
            try
            {
                var start = Position;
                var read = base.Read(buffer);
                if (read > 0)
                {
                    TotalBytesRead += read;
                    ReadRanges.Add((start, start + read));
                }

                return read;
            }
            finally
            {
                _tracking = false;
            }
        }
    }
}
