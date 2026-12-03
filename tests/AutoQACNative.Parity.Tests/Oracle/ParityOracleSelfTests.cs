using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using AutoQACNative.Core.Adapters.Udr;
using AutoQACNative.Core.Domain;
using Shouldly;
using Xunit;

namespace AutoQACNative.Parity.Tests.Oracle;

public sealed class ParityOracleSelfTests
{
    private static readonly PluginKey SkyrimMaster = PluginKey.Parse("Skyrim.esm");
    private static readonly PluginKey Fallout4Master = PluginKey.Parse("Fallout4.esm");
    private static readonly PluginKey TestPlugin = PluginKey.Parse("TestDirty.esp");

    // =========================================================================
    // Closed Allowlist Contract Tests
    // =========================================================================

    [Fact]
    public void AllowedDivergenceKind_IsClosedEnumWithNoWildcard()
    {
        var names = Enum.GetNames<AllowedDivergenceKind>();
        names.ShouldBe(
        [
            nameof(AllowedDivergenceKind.TopLevelGrupOrder),
            nameof(AllowedDivergenceKind.WorldspaceOfstStripped),
            nameof(AllowedDivergenceKind.CompressedFlagNormalized),
            nameof(AllowedDivergenceKind.UntouchedPhysicalLayout),
            nameof(AllowedDivergenceKind.XEditIncidentalFixup)
        ]);

        var fixupNames = Enum.GetNames<XEditIncidentalFixupKind>();
        fixupNames.Length.ShouldBe(17);
        fixupNames.ShouldNotContain(static n => n.Contains("Wildcard", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Other", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Any", StringComparison.OrdinalIgnoreCase));

        Should.Throw<ArgumentException>(() =>
            RecordedDivergence.Allowed(ParityLayer.SemanticRecordDiff, AllowedDivergenceKind.XEditIncidentalFixup, "missing sub-kind"));
    }

    // =========================================================================
    // Layer 1: XEditLogParser & OutcomeParityChecker Tests
    // =========================================================================

    [Fact]
    public void XEditLogParser_SinglePassSseEditLog_ParsesAllFieldsAccurately()
    {
        const string log = """
            SSEEdit 4.1.5s x64 (Quick Auto Clean) [Auto Load] [Auto Exit] (ABCD1234) starting session 2026-12-03 02:30:00
            [00:01] Background Loader: finished
            [00:01] Undeleting: [REFR:00000810] (places Static01 [STAT:00000801] in GRUP Cell Temporary Children of TestCell [CELL:00000805])
            [00:01] Skipping: [NAVM:00000820] (in TestCell [CELL:00000805])
            [00:01] [Undeleting and Disabling References done]  Processed Records: 12, Undeleted Records: 1, Elapsed Time: 00:00
            [00:01] <Warning: Plugin contains 1 deleted NavMeshes which can not be undeleted>
            [00:01] Removing: [WEAP:00000802] TestSword
            [00:01] Can't remove: [CELL:00000805] TestCell
            [00:01] [Removing "Identical to Master" records done]  Processed Records: 12, Removed Records: 2, Elapsed Time: 00:00
            [00:02] Saving: TestDirty.esp.save.2026_12_03_02_30_02
            [00:02] Quick Clean mode finished.
            """;

        var parsed = XEditLogParser.Parse(log);

        parsed.AppName.ShouldBe("SSEEdit");
        parsed.XEditVersion.ShouldBe("4.1.5s");
        parsed.PassCount.ShouldBe(1);
        parsed.TotalUdrCount.ShouldBe(1);
        parsed.TotalItmCount.ShouldBe(2);
        parsed.DeletedNavmeshCount.ShouldBe(1);
        parsed.UnundeletableReferenceCount.ShouldBe(0);
        parsed.FileModified.ShouldBeTrue();
        parsed.FinishedCleanly.ShouldBeTrue();
        parsed.Errors.ShouldBeEmpty();
        parsed.UndeletedRecordLines.Count.ShouldBe(1);
        parsed.SkippedRecordLines.Count.ShouldBe(1);
        parsed.RemovedRecordLines.Count.ShouldBe(1);
        parsed.CantRemoveRecordLines.Count.ShouldBe(1);
        parsed.SavedFileName.ShouldBe("TestDirty.esp.save.2026_12_03_02_30_02");
    }

    [Fact]
    public void XEditLogParser_MultiPassLog_SumsItmAndUdr_DoesNotSumNavmOrUnundeletableWarnings()
    {
        const string log = """
            FO4Edit 4.1.5s x64 (Quick Auto Clean) [Auto Load] [Auto Exit] (DEADBEEF) starting session 2026-12-03 03:00:00
            [Undeleting and Disabling References done]  Processed Records: 50, Undeleted Records: 3, Elapsed Time: 00:00
            <Warning: Plugin contains 2 deleted NavMeshes which can not be undeleted>
            <Warning: Plugin contains 1 deleted references which can not be undeleted>
            [Removing "Identical to Master" records done]  Processed Records: 50, Removed Records: 4, Elapsed Time: 00:00
            [Undeleting and Disabling References done]  Processed Records: 46, Undeleted Records: 1, Elapsed Time: 00:00
            <Warning: Plugin contains 2 deleted NavMeshes which can not be undeleted>
            <Warning: Plugin contains 1 deleted references which can not be undeleted>
            [Removing "Identical to Master" records done]  Processed Records: 46, Removed Records: 2, Elapsed Time: 00:00
            [Undeleting and Disabling References done]  Processed Records: 44, Undeleted Records: 0, Elapsed Time: 00:00
            <Warning: Plugin contains 2 deleted NavMeshes which can not be undeleted>
            <Warning: Plugin contains 1 deleted references which can not be undeleted>
            [Removing "Identical to Master" records done]  Processed Records: 44, Removed Records: 1, Elapsed Time: 00:00
            Saving: MultiPass.esp.save.2026_12_03_03_00_01
            Quick Clean mode finished.
            """;

        var parsed = XEditLogParser.Parse(log);

        parsed.AppName.ShouldBe("FO4Edit");
        parsed.XEditVersion.ShouldBe("4.1.5s");
        parsed.PassCount.ShouldBe(3);
        parsed.TotalUdrCount.ShouldBe(4); // 3 + 1 + 0
        parsed.TotalItmCount.ShouldBe(7); // 4 + 2 + 1
        parsed.DeletedNavmeshCount.ShouldBe(2); // NOT 6!
        parsed.UnundeletableReferenceCount.ShouldBe(1); // NOT 3!
        parsed.FileModified.ShouldBeTrue();
        parsed.FinishedCleanly.ShouldBeTrue();
    }

    [Fact]
    public void XEditLogParser_UnchangedFile_SetsFileModifiedFalse()
    {
        const string log = """
            SSEEdit 4.1.5s x64 (Quick Auto Clean) [Auto Load] [Auto Exit] (11112222) starting session 2026-12-03 03:10:00
            [Undeleting and Disabling References done]  Processed Records: 5, Undeleted Records: 0, Elapsed Time: 00:00
            [Removing "Identical to Master" records done]  Processed Records: 5, Removed Records: 0, Elapsed Time: 00:00
            Saving: AlreadyClean.esp.save.2026_12_03_03_10_01
            File has not changed, removing: AlreadyClean.esp.save.2026_12_03_03_10_01
            Quick Clean mode finished.
            """;

        var parsed = XEditLogParser.Parse(log);

        parsed.FileModified.ShouldBeFalse();
        parsed.FinishedCleanly.ShouldBeTrue();
        parsed.TotalItmCount.ShouldBe(0);
        parsed.TotalUdrCount.ShouldBe(0);
        parsed.UnchangedRemovedFileName.ShouldBe("AlreadyClean.esp.save.2026_12_03_03_10_01");
    }

    [Theory]
    [InlineData("Error: Selected plugin \"Missing.esp\" does not exist")]
    [InlineData("Fatal: Could not open registry key")]
    [InlineData("Exactly one module must be selected for Quick Clean mode.")]
    [InlineData("Error saving TestDirty.esp.save: Access is denied")]
    public void XEditLogParser_ErrorOrRefusalLogs_SetsFinishedCleanlyFalse(string errorLine)
    {
        var log = $"""
            SSEEdit 4.1.5s x64 (Quick Auto Clean) [Auto Load] [Auto Exit] (11112222) starting session 2026-12-03 03:15:00
            {errorLine}
            Quick Clean mode finished.
            """;

        var parsed = XEditLogParser.Parse(log);

        parsed.FinishedCleanly.ShouldBeFalse();
        parsed.Errors.Count.ShouldBe(1);
        parsed.Errors[0].ShouldBe(errorLine);
    }

    [Fact]
    public void OutcomeParityChecker_EnforcesStrictCountsAndNarrowDeliberateDivergences()
    {
        var xEditLog = new XEditLogParseResult
        {
            XEditVersion = "4.1.5s",
            TotalItmCount = 2,
            TotalUdrCount = 1,
            DeletedNavmeshCount = 1,
            UnundeletableReferenceCount = 1,
            FileModified = true,
            FinishedCleanly = true
        };

        var matchingAutoQac = new PluginCleaningResult
        {
            Plugin = TestPlugin,
            Status = CleaningStatus.Cleaned,
            ItmCount = 2,
            UdrCount = 1,
            DeletedNavmeshCount = 1,
            Warnings =
            [
                // Repeated across two passes for the same record -> must count as 1 distinct warning
                new CleaningWarning(CleaningWarningCategory.UnundeletableUdr, "injected", new RecordIdentity(TestPlugin, 0x900, "REFR"), PassNumber: 1),
                new CleaningWarning(CleaningWarningCategory.UnundeletableUdr, "injected", new RecordIdentity(TestPlugin, 0x900, "REFR"), PassNumber: 2)
            ]
        };

        OutcomeParityChecker.Compare(matchingAutoQac, xEditLog).Passed.ShouldBeTrue();

        // Extra ITM fails without CompressedOnlyItm annotation
        var extraItm = matchingAutoQac with { ItmCount = 3 };
        OutcomeParityChecker.Compare(extraItm, xEditLog).Passed.ShouldBeFalse();

        // Passes with CompressedOnlyItm annotation and records divergence
        var withCompressedAnnotation = OutcomeParityChecker.Compare(
            extraItm,
            xEditLog,
            new OracleComparisonOptions
            {
                DeliberateDivergences = new HashSet<FixtureDeliberateDivergenceKind> { FixtureDeliberateDivergenceKind.CompressedOnlyItm },
                ExpectedCompressedOnlyItmCount = 1
            });
        withCompressedAnnotation.Passed.ShouldBeTrue();
        withCompressedAnnotation.Divergences.ShouldContain(d => d.DeliberateKind == FixtureDeliberateDivergenceKind.CompressedOnlyItm);

        // Localized MapMarker UDR skip requires matching LocalizedMapMarkerSkipped warning
        var skippedLocalizedUdr = matchingAutoQac with
        {
            UdrCount = 0,
            Warnings =
            [
                .. matchingAutoQac.Warnings,
                new CleaningWarning(CleaningWarningCategory.LocalizedMapMarkerSkipped, "localized map marker", new RecordIdentity(SkyrimMaster, 0x810, "REFR"))
            ]
        };
        OutcomeParityChecker.Compare(skippedLocalizedUdr, xEditLog).Passed.ShouldBeFalse();
        var withLocalizedAnnotation = OutcomeParityChecker.Compare(
            skippedLocalizedUdr,
            xEditLog,
            OracleComparisonOptions.WithDeliberate(FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard));
        withLocalizedAnnotation.Passed.ShouldBeTrue();
        withLocalizedAnnotation.Divergences.ShouldContain(d => d.DeliberateKind == FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard);
    }

    // =========================================================================
    // Layer 2: StructuralParityChecker Tests
    // =========================================================================

    [Fact]
    public void StructuralParityChecker_AllowsTopLevelGrupOrder_AndRejectsAllUnexpectedStructuralDiffs()
    {
        var weapRec = BuildMajorRecord("WEAP", 0x0000_0801u, subrecords: [BuildZStringSubrecord("EDID", "TestSword")]);
        var armoRec = BuildMajorRecord("ARMO", 0x0000_0802u, subrecords: [BuildZStringSubrecord("EDID", "TestArmor")]);

        // AutoQAC keeps WEAP before ARMO; xEdit sorts ARMO before WEAP.
        var autoBytes = BuildPlugin(
            BuildTes4(flags: 0x01, numRecords: 4, masters: ["Skyrim.esm"], onamFormIds: [0x0000_0801u, 0x0000_0802u], incc: 0),
            BuildTopLevelGrup("WEAP", weapRec),
            BuildTopLevelGrup("ARMO", armoRec));

        var xEditBytes = BuildPlugin(
            BuildTes4(flags: 0x01, numRecords: 4, masters: ["Skyrim.esm"], onamFormIds: [0x0000_0802u, 0x0000_0801u], incc: 0),
            BuildTopLevelGrup("ARMO", armoRec),
            BuildTopLevelGrup("WEAP", weapRec));

        var autoSnap = StructuralParityChecker.BuildSnapshot(autoBytes, TestPlugin, TargetGame.SkyrimSE);
        var xEditSnap = StructuralParityChecker.BuildSnapshot(xEditBytes, TestPlugin, TargetGame.SkyrimSE);

        var ok = StructuralParityChecker.Compare(autoSnap, xEditSnap);
        ok.Passed.ShouldBeTrue();
        ok.Divergences.ShouldContain(d => d.AllowedKind == AllowedDivergenceKind.TopLevelGrupOrder);
        autoSnap.Tes4.OnamFormIds.ShouldBe([0x0000_0801u, 0x0000_0802u]);

        // Empty GRUP detection
        var withEmptyGrupBytes = BuildPlugin(
            BuildTes4(flags: 0x01, numRecords: 5, masters: ["Skyrim.esm"], onamFormIds: [0x0000_0801u, 0x0000_0802u], incc: 0),
            BuildTopLevelGrup("WEAP", weapRec),
            BuildTopLevelGrup("ARMO", armoRec),
            BuildTopLevelGrup("MISC"));
        var emptySnap = StructuralParityChecker.BuildSnapshot(withEmptyGrupBytes, TestPlugin, TargetGame.SkyrimSE);
        emptySnap.EmptyGrupCount.ShouldBe(1);
        var emptyResult = StructuralParityChecker.Compare(emptySnap, xEditSnap);
        emptyResult.Passed.ShouldBeFalse();
        emptyResult.Violations.ShouldContain(v => v.Code == "AUTOQAC_EMPTY_GRUP_PRESENT");

        // Surviving record mismatch
        var missingRecBytes = BuildPlugin(
            BuildTes4(flags: 0x01, numRecords: 2, masters: ["Skyrim.esm"], onamFormIds: [0x0000_0801u], incc: 0),
            BuildTopLevelGrup("WEAP", weapRec));
        var missingResult = StructuralParityChecker.Compare(
            StructuralParityChecker.BuildSnapshot(missingRecBytes, TestPlugin, TargetGame.SkyrimSE),
            xEditSnap);
        missingResult.Passed.ShouldBeFalse();
        missingResult.Violations.ShouldContain(v => v.Code == "SURVIVING_RECORD_MISSING_IN_AUTOQAC");

        // MAST order, HEDR.NumRecords, INCC, ONAM, and TES4 flag mismatches
        var badHeaderBytes = BuildPlugin(
            BuildTes4(flags: 0x280, numRecords: 99, masters: ["Update.esm", "Skyrim.esm"], onamFormIds: [0x0000_0801u], incc: 5),
            BuildTopLevelGrup("ARMO", armoRec),
            BuildTopLevelGrup("WEAP", weapRec));
        var headerMismatch = StructuralParityChecker.Compare(
            StructuralParityChecker.BuildSnapshot(badHeaderBytes, TestPlugin, TargetGame.SkyrimSE),
            xEditSnap);
        headerMismatch.Passed.ShouldBeFalse();
        headerMismatch.Violations.ShouldContain(v => v.Code == "TES4_MASTERS_MISMATCH");
        headerMismatch.Violations.ShouldContain(v => v.Code == "TES4_HEDR_NUMRECORDS_MISMATCH");
        headerMismatch.Violations.ShouldContain(v => v.Code == "TES4_INCC_MISMATCH");
        headerMismatch.Violations.ShouldContain(v => v.Code == "TES4_ONAM_MISMATCH");
        headerMismatch.Violations.ShouldContain(v => v.Code == "TES4_MASTER_FLAG_MISMATCH");
        headerMismatch.Violations.ShouldContain(v => v.Code == "TES4_LIGHT_FLAG_MISMATCH");
        headerMismatch.Violations.ShouldContain(v => v.Code == "TES4_LOCALIZED_FLAG_MISMATCH");
    }

    [Fact]
    public void StructuralParityChecker_ExtractsXxxxOverflowOnamAccurately()
    {
        var formIds = Enumerable.Range(0, 17_000).Select(static i => 0x0000_1000u + (uint)i).ToArray();
        var bytes = BuildPlugin(
            BuildTes4(flags: 0x01, numRecords: 0, masters: ["Skyrim.esm"], onamFormIds: formIds, forceOnamOverflow: true, incc: 0));

        var snapshot = StructuralParityChecker.BuildSnapshot(bytes, TestPlugin, TargetGame.SkyrimSE);

        snapshot.Tes4.OnamFormIds.Count.ShouldBe(17_000);
        snapshot.Tes4.OnamFormIds[0].ShouldBe(0x0000_1000u);
        snapshot.Tes4.OnamFormIds[^1].ShouldBe(0x0000_1000u + 16_999u);
    }

    // =========================================================================
    // Layer 3: SemanticRecordDiffOracle Tests
    // =========================================================================

    [Fact]
    public void SemanticRecordDiffOracle_DetectsUntouchedRecordByteRegression()
    {
        var inputRec = BuildMajorRecord("WEAP", 0x0000_0801u, subrecords: [BuildZStringSubrecord("EDID", "IronSword")]);
        var mutatedRec = BuildMajorRecord("WEAP", 0x0000_0801u, subrecords: [BuildZStringSubrecord("EDID", "IronSworD")]);

        var inputPlugin = BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("WEAP", inputRec));
        var mutatedPlugin = BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("WEAP", mutatedRec));

        // Even if xEdit also had mutatedRec, AutoQACNative MUST preserve untouched records byte-for-byte vs input!
        var diff = SemanticRecordDiffOracle.Compare(inputPlugin, mutatedPlugin, mutatedPlugin, TestPlugin, TargetGame.SkyrimSE);

        diff.Passed.ShouldBeFalse();
        diff.Violations.ShouldContain(v => v.Code == "UNTOUCHED_RECORD_BYTE_MISMATCH");
    }

    [Fact]
    public void SemanticRecordDiffOracle_EnforcesStrictUdrFieldEquality()
    {
        var deletedRefr = BuildMajorRecord(
            "REFR",
            0x0000_0810u,
            flags: UdrConstants.DeletedFlag,
            subrecords: [BuildUInt32Subrecord("NAME", 0x0000_0801u)]);

        var repairedGood = BuildMajorRecord(
            "REFR",
            0x0000_0810u,
            flags: UdrConstants.InitiallyDisabledFlag,
            subrecords:
            [
                BuildUInt32Subrecord("NAME", 0x0000_0801u),
                BuildXespSubrecord(UdrConstants.PlayerRefFormId, 0x01, pad0: 0x00),
                BuildPlacedDataSubrecord(10f, 20f, -30000f)
            ]);

        // xEdit outputs identical semantics with different subrecord order & XESP padding bytes
        var xEditGood = BuildMajorRecord(
            "REFR",
            0x0000_0810u,
            flags: UdrConstants.InitiallyDisabledFlag,
            subrecords:
            [
                BuildUInt32Subrecord("NAME", 0x0000_0801u),
                BuildPlacedDataSubrecord(10f, 20f, -30000f),
                BuildXespSubrecord(UdrConstants.PlayerRefFormId, 0x01, pad0: 0xAA)
            ]);

        var inputPlugin = BuildSingleCellRefrPlugin(deletedRefr);
        var autoQacGoodPlugin = BuildSingleCellRefrPlugin(repairedGood);
        var xEditGoodPlugin = BuildSingleCellRefrPlugin(xEditGood);

        var passDiff = SemanticRecordDiffOracle.Compare(inputPlugin, autoQacGoodPlugin, xEditGoodPlugin, TestPlugin, TargetGame.SkyrimSE);
        passDiff.Passed.ShouldBeTrue();
        passDiff.RepairedUdrs.Count.ShouldBe(1);
        passDiff.RepairedUdrs[0].PositionZ.ShouldBe(-30000f);
        passDiff.RepairedUdrs[0].InitiallyDisabled.ShouldBeTrue();
        passDiff.RepairedUdrs[0].HasXtel.ShouldBeFalse();
        passDiff.RepairedUdrs[0].XespParentFormId.ShouldBe(UdrConstants.PlayerRefFormId);
        passDiff.RepairedUdrs[0].XespFlags.ShouldBe((byte)0x01);

        // Failing UDR: wrong Z, XTEL still present, wrong XESP parent
        var repairedBad = BuildMajorRecord(
            "REFR",
            0x0000_0810u,
            flags: UdrConstants.InitiallyDisabledFlag,
            subrecords:
            [
                BuildUInt32Subrecord("NAME", 0x0000_0801u),
                BuildSubrecord("XTEL", new byte[32]),
                BuildXespSubrecord(0x0000_0999u, 0x00),
                BuildPlacedDataSubrecord(10f, 20f, 500f)
            ]);

        var failDiff = SemanticRecordDiffOracle.Compare(inputPlugin, BuildSingleCellRefrPlugin(repairedBad), xEditGoodPlugin, TestPlugin, TargetGame.SkyrimSE);
        failDiff.Passed.ShouldBeFalse();
        failDiff.Violations.ShouldContain(v => v.Code == "UDR_TEMPORARY_Z_NOT_MINUS_30000");
        failDiff.Violations.ShouldContain(v => v.Code == "UDR_XTEL_MISMATCH");
        failDiff.Violations.ShouldContain(v => v.Code == "UDR_XESP_PARENT_MISMATCH");
        failDiff.Violations.ShouldContain(v => v.Code == "UDR_XESP_FLAGS_MISMATCH");

        // Persistent UDR preserves Master Position.Z (not -30000)
        var deletedPersistent = BuildMajorRecord(
            "REFR",
            0x0000_0815u,
            flags: UdrConstants.DeletedFlag | UdrConstants.PersistentFlag,
            subrecords: [BuildUInt32Subrecord("NAME", 0x0000_0801u)]);
        var repairedPersistentGood = BuildMajorRecord(
            "REFR",
            0x0000_0815u,
            flags: UdrConstants.PersistentFlag | UdrConstants.InitiallyDisabledFlag,
            subrecords:
            [
                BuildUInt32Subrecord("NAME", 0x0000_0801u),
                BuildXespSubrecord(UdrConstants.PlayerRefFormId, 0x01),
                BuildPlacedDataSubrecord(10f, 20f, 1234.5f)
            ]);
        var repairedPersistentWrongZ = BuildMajorRecord(
            "REFR",
            0x0000_0815u,
            flags: UdrConstants.PersistentFlag | UdrConstants.InitiallyDisabledFlag,
            subrecords:
            [
                BuildUInt32Subrecord("NAME", 0x0000_0801u),
                BuildXespSubrecord(UdrConstants.PlayerRefFormId, 0x01),
                BuildPlacedDataSubrecord(10f, 20f, -30000f)
            ]);

        var persistentPass = SemanticRecordDiffOracle.Compare(
            BuildSingleCellRefrPlugin(deletedPersistent),
            BuildSingleCellRefrPlugin(repairedPersistentGood),
            BuildSingleCellRefrPlugin(repairedPersistentGood),
            TestPlugin,
            TargetGame.SkyrimSE);
        persistentPass.Passed.ShouldBeTrue();
        persistentPass.RepairedUdrs.ShouldHaveSingleItem().IsPersistent.ShouldBeTrue();
        persistentPass.RepairedUdrs[0].PositionZ.ShouldBe(1234.5f);

        var persistentFail = SemanticRecordDiffOracle.Compare(
            BuildSingleCellRefrPlugin(deletedPersistent),
            BuildSingleCellRefrPlugin(repairedPersistentWrongZ),
            BuildSingleCellRefrPlugin(repairedPersistentGood),
            TestPlugin,
            TargetGame.SkyrimSE);
        persistentFail.Passed.ShouldBeFalse();
        persistentFail.Violations.ShouldContain(v => v.Code == "UDR_POSITION_Z_MISMATCH");
    }

    [Fact]
    public void SemanticRecordDiffOracle_AcceptsEveryClosedAllowedDivergenceKind_AndRejectsUnlistedDifferences()
    {
        // 1. WorldspaceOfstStripped (both uncompressed and compressed WRLD)
        var wrldInput = BuildMajorRecord(
            "WRLD",
            0x0000_0850u,
            compress: true,
            subrecords: [BuildZStringSubrecord("EDID", "TestWorld"), BuildSubrecord("OFST", new byte[16])]);
        var wrldAutoStripped = BuildMajorRecord(
            "WRLD",
            0x0000_0850u,
            compress: true,
            subrecords: [BuildZStringSubrecord("EDID", "TestWorld")]);
        var wrldXEditRebuilt = BuildMajorRecord(
            "WRLD",
            0x0000_0850u,
            compress: false,
            subrecords: [BuildZStringSubrecord("EDID", "TestWorld"), BuildSubrecord("OFST", [1, 2, 3, 4, 5, 6, 7, 8])]);

        var wrldDiff = SemanticRecordDiffOracle.Compare(
            BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("WRLD", wrldInput)),
            BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("WRLD", wrldAutoStripped)),
            BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("WRLD", wrldXEditRebuilt)),
            TestPlugin,
            TargetGame.SkyrimSE);
        wrldDiff.Passed.ShouldBeTrue();
        wrldDiff.Divergences.ShouldContain(d => d.AllowedKind == AllowedDivergenceKind.WorldspaceOfstStripped);
        wrldDiff.Divergences.ShouldContain(d => d.AllowedKind == AllowedDivergenceKind.CompressedFlagNormalized);

        // 2. UntouchedPhysicalLayout: subrecord reordering + signed zero in XSCL + XPRM float-color quantization
        var negZero = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(negZero, -0.0f);
        var posZero = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(posZero, 0.0f);

        var xprmA = BuildXprmSubrecord(10f, 10f, 10f, 0.501f, 0.25f, 1.0f, 1.0f, 1u);
        var xprmB = BuildXprmSubrecord(10f, 10f, 10f, 0.502f, 0.25f, 1.0f, 1.0f, 1u); // both quantize 0.501*255=127.755 -> 128, 0.502*255=128.01 -> 128

        var refrInput = BuildMajorRecord("REFR", 0x0000_0860u, subrecords: [BuildSubrecord("XSCL", negZero), xprmA, BuildUInt32Subrecord("NAME", 0x801u)]);
        var refrXEdit = BuildMajorRecord("REFR", 0x0000_0860u, subrecords: [BuildUInt32Subrecord("NAME", 0x801u), BuildSubrecord("XSCL", posZero), xprmB]);

        var layoutDiff = SemanticRecordDiffOracle.Compare(
            BuildSingleCellRefrPlugin(refrInput),
            BuildSingleCellRefrPlugin(refrInput),
            BuildSingleCellRefrPlugin(refrXEdit),
            TestPlugin,
            TargetGame.SkyrimSE);
        layoutDiff.Passed.ShouldBeTrue();
        layoutDiff.Divergences.ShouldContain(d => d.AllowedKind == AllowedDivergenceKind.UntouchedPhysicalLayout);

        // 3. Strict rejection of ANY arbitrary/unlisted subrecord difference!
        var weapA = BuildMajorRecord("WEAP", 0x0000_0870u, subrecords: [BuildZStringSubrecord("EDID", "SwordA"), BuildUInt32Subrecord("DATA", 100u)]);
        var weapB = BuildMajorRecord("WEAP", 0x0000_0870u, subrecords: [BuildZStringSubrecord("EDID", "SwordA"), BuildUInt32Subrecord("DATA", 250u)]);

        var arbitraryDiff = SemanticRecordDiffOracle.Compare(
            BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("WEAP", weapA)),
            BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("WEAP", weapA)),
            BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("WEAP", weapB)),
            TestPlugin,
            TargetGame.SkyrimSE);
        arbitraryDiff.Passed.ShouldBeFalse();
        arbitraryDiff.Violations.ShouldContain(v => v.Code == "UNCLASSIFIED_SUBRECORD_DIVERGENCE" && v.FieldOrSubrecord == "DATA");
    }

    [Fact]
    public void SemanticRecordDiffOracle_ClassifiesAllEnumeratedXEditIncidentalFixups_AndRejectsNonMatchingCases()
    {
        // SseInfoPnamFillOrSort
        AssertIncidentalFixup(
            TargetGame.SkyrimSE,
            "INFO",
            BuildMajorRecord("INFO", 0x0000_0811u, subrecords: [BuildUInt32Subrecord("PNAM", 0u)]),
            BuildMajorRecord("INFO", 0x0000_0811u, subrecords: [BuildUInt32Subrecord("PNAM", 0x0000_0810u)]),
            XEditIncidentalFixupKind.SseInfoPnamFillOrSort);

        // SseWrldRnamCleanup
        AssertIncidentalFixup(
            TargetGame.SkyrimSE,
            "WRLD",
            BuildMajorRecord("WRLD", 0x0000_0812u, subrecords: [BuildSubrecord("RNAM", new byte[12])]),
            BuildMajorRecord("WRLD", 0x0000_0812u, subrecords: []),
            XEditIncidentalFixupKind.SseWrldRnamCleanup);

        // NaviPruning
        AssertIncidentalFixup(
            TargetGame.SkyrimSE,
            "NAVI",
            BuildMajorRecord("NAVI", 0x0000_0813u, subrecords: [BuildSubrecord("NVMI", new byte[16])]),
            BuildMajorRecord("NAVI", 0x0000_0813u, subrecords: []),
            XEditIncidentalFixupKind.NaviPruning);

        // SseCellDataOrXclwFixup (1-byte DATA -> 2-byte DATA + XCLW synthesis)
        var maxFloat = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(maxFloat, float.MaxValue);
        AssertIncidentalFixup(
            TargetGame.SkyrimSE,
            "CELL",
            BuildMajorRecord("CELL", 0x0000_0814u, subrecords: [BuildSubrecord("DATA", [0x03])]),
            BuildMajorRecord("CELL", 0x0000_0814u, subrecords: [BuildSubrecord("DATA", [0x03, 0x00]), BuildSubrecord("XCLW", maxFloat)]),
            XEditIncidentalFixupKind.SseCellDataOrXclwFixup);

        // SseRaceBodtToBod2
        AssertIncidentalFixup(
            TargetGame.SkyrimSE,
            "RACE",
            BuildMajorRecord("RACE", 0x0000_0815u, subrecords: [BuildSubrecord("BODT", new byte[12])]),
            BuildMajorRecord("RACE", 0x0000_0815u, subrecords: [BuildSubrecord("BOD2", new byte[8])]),
            XEditIncidentalFixupKind.SseRaceBodtToBod2);

        // SseRefrXptlRemoval (only when XLOC is present!)
        AssertIncidentalFixup(
            TargetGame.SkyrimSE,
            "REFR",
            BuildMajorRecord("REFR", 0x0000_0816u, subrecords: [BuildSubrecord("XLOC", new byte[20]), BuildSubrecord("XPTL", new byte[36])]),
            BuildMajorRecord("REFR", 0x0000_0816u, subrecords: [BuildSubrecord("XLOC", new byte[20])]),
            XEditIncidentalFixupKind.SseRefrXptlRemoval);

        // Negative check: REFR XPTL removed WITHOUT XLOC must FAIL!
        var xptlNoXlocDiff = SemanticRecordDiffOracle.Compare(
            BuildSingleCellRefrPlugin(BuildMajorRecord("REFR", 0x0000_0816u, subrecords: [BuildSubrecord("XPTL", new byte[36])])),
            BuildSingleCellRefrPlugin(BuildMajorRecord("REFR", 0x0000_0816u, subrecords: [BuildSubrecord("XPTL", new byte[36])])),
            BuildSingleCellRefrPlugin(BuildMajorRecord("REFR", 0x0000_0816u, subrecords: [])),
            TestPlugin,
            TargetGame.SkyrimSE);
        xptlNoXlocDiff.Passed.ShouldBeFalse();

        // Fo4LleOrNpcAfterLoad (LVLI FormVersion < 69 ChanceNone zeroing)
        var lvloBefore = new byte[12];
        lvloBefore[0] = 1;
        lvloBefore[10] = 50; // ChanceNone = 50
        var lvloAfter = (byte[])lvloBefore.Clone();
        lvloAfter[10] = 0;
        AssertIncidentalFixup(
            TargetGame.Fallout4,
            "LVLI",
            BuildMajorRecord("LVLI", 0x0000_0817u, formVersion: 68, subrecords: [BuildSubrecord("LVLO", lvloBefore)]),
            BuildMajorRecord("LVLI", 0x0000_0817u, formVersion: 68, subrecords: [BuildSubrecord("LVLO", lvloAfter)]),
            XEditIncidentalFixupKind.Fo4LleOrNpcAfterLoad);

        // Fo4LleOrNpcAfterLoad (NPC_ MSDK/MSDV lockstep reorder)
        var msdkA = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(msdkA.AsSpan(0, 4), 10u);
        BinaryPrimitives.WriteUInt32LittleEndian(msdkA.AsSpan(4, 4), 20u);
        var msdvA = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(msdvA.AsSpan(0, 4), 100u);
        BinaryPrimitives.WriteUInt32LittleEndian(msdvA.AsSpan(4, 4), 200u);

        var msdkB = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(msdkB.AsSpan(0, 4), 20u);
        BinaryPrimitives.WriteUInt32LittleEndian(msdkB.AsSpan(4, 4), 10u);
        var msdvB = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(msdvB.AsSpan(0, 4), 200u);
        BinaryPrimitives.WriteUInt32LittleEndian(msdvB.AsSpan(4, 4), 100u);

        AssertIncidentalFixup(
            TargetGame.Fallout4,
            "NPC_",
            BuildMajorRecord("NPC_", 0x0000_0818u, formVersion: 131, subrecords: [BuildSubrecord("MSDK", msdkA), BuildSubrecord("MSDV", msdvA)]),
            BuildMajorRecord("NPC_", 0x0000_0818u, formVersion: 131, subrecords: [BuildSubrecord("MSDK", msdkB), BuildSubrecord("MSDV", msdvB)]),
            XEditIncidentalFixupKind.Fo4LleOrNpcAfterLoad);

        // MasterUpdateFixPersistence
        AssertIncidentalFixup(
            TargetGame.SkyrimSE,
            "REFR",
            BuildMajorRecord("REFR", 0x0000_0819u, flags: 0u, subrecords: [BuildUInt32Subrecord("NAME", 0x801u)]),
            BuildMajorRecord("REFR", 0x0000_0819u, flags: UdrConstants.PersistentFlag, subrecords: [BuildUInt32Subrecord("NAME", 0x801u)]),
            XEditIncidentalFixupKind.MasterUpdateFixPersistence);

        // ClampFormIdOnUntouched (1 master -> max valid master index 1; 0x05000801 clamped to 0x01000801)
        AssertIncidentalFixup(
            TargetGame.SkyrimSE,
            "WEAP",
            BuildMajorRecord("WEAP", 0x0000_081Au, subrecords: [BuildUInt32Subrecord("CNAM", 0x0500_0801u)]),
            BuildMajorRecord("WEAP", 0x0000_081Au, subrecords: [BuildUInt32Subrecord("CNAM", 0x0100_0801u)]),
            XEditIncidentalFixupKind.ClampFormIdOnUntouched);
    }

    [Fact]
    public void SemanticRecordDiffOracle_UnknownSubrecordPreserved_RequiresExplicitFixtureAnnotation()
    {
        var withUnknown = BuildMajorRecord(
            "WEAP",
            0x0000_0880u,
            subrecords: [BuildZStringSubrecord("EDID", "UnknownSubWeap"), BuildSubrecord("ZZZZ", [1, 2, 3, 4])]);
        var withoutUnknown = BuildMajorRecord(
            "WEAP",
            0x0000_0880u,
            subrecords: [BuildZStringSubrecord("EDID", "UnknownSubWeap")]);

        var inputPlugin = BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("WEAP", withUnknown));
        var xEditPlugin = BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("WEAP", withoutUnknown));

        // Without annotation -> hard violation
        SemanticRecordDiffOracle.Compare(inputPlugin, inputPlugin, xEditPlugin, TestPlugin, TargetGame.SkyrimSE)
            .Passed.ShouldBeFalse();

        // With explicit per-fixture UnknownSubrecordPreserved annotation -> passes and records deliberate divergence
        var annotated = SemanticRecordDiffOracle.Compare(
            inputPlugin,
            inputPlugin,
            xEditPlugin,
            TestPlugin,
            TargetGame.SkyrimSE,
            options: OracleComparisonOptions.WithDeliberate(FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved));
        annotated.Passed.ShouldBeTrue();
        annotated.Divergences.ShouldContain(d => d.DeliberateKind == FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved);
    }

    // =========================================================================
    // Layer 4: Dual-Direction Idempotency & Unified ParityOracle Tests
    // =========================================================================

    [Fact]
    public void DualDirectionIdempotencyValidator_ValidatesCleanAndFailingRecleans()
    {
        var cleanXEditReclean = new XEditLogParseResult
        {
            XEditVersion = "4.1.5s",
            TotalItmCount = 0,
            TotalUdrCount = 0,
            DeletedNavmeshCount = 1,
            FileModified = false,
            FinishedCleanly = true
        };

        var cleanAutoQacDryRun = new PluginCleaningResult
        {
            Plugin = TestPlugin,
            Status = CleaningStatus.AlreadyClean,
            ItmCount = 0,
            UdrCount = 0,
            DeletedNavmeshCount = 1
        };

        DualDirectionIdempotencyValidator.ValidateBoth(cleanXEditReclean, cleanAutoQacDryRun, expectedDeletedNavmeshCount: 1)
            .Passed.ShouldBeTrue();

        // Failing xEdit reclean: found remaining ITM & modified file
        var dirtyXEditReclean = cleanXEditReclean with { TotalItmCount = 1, FileModified = true };
        var r1 = DualDirectionIdempotencyValidator.ValidateXEditRecleanOfAutoQacOutput(dirtyXEditReclean, expectedDeletedNavmeshCount: 1);
        r1.Passed.ShouldBeFalse();
        r1.Violations.ShouldContain(v => v.Code == "RECLEAN_XEDIT_FOUND_REMAINING_ITMS");
        r1.Violations.ShouldContain(v => v.Code == "RECLEAN_XEDIT_MODIFIED_FILE");

        // Failing AutoQAC DryRun: found remaining UDR & WouldClean
        var dirtyAutoQacDryRun = cleanAutoQacDryRun with { Status = CleaningStatus.WouldClean, UdrCount = 1 };
        var r2 = DualDirectionIdempotencyValidator.ValidateAutoQacDryRunOfXEditOutput(dirtyAutoQacDryRun, expectedDeletedNavmeshCount: 1);
        r2.Passed.ShouldBeFalse();
        r2.Violations.ShouldContain(v => v.Code == "RECLEAN_AUTOQAC_FOUND_REMAINING_UDRS");
        r2.Violations.ShouldContain(v => v.Code == "RECLEAN_AUTOQAC_WOULD_MODIFY_XEDIT_OUTPUT");

        // CompressedOnlyItm deliberate divergence allows DryRun on xEdit output to flag the retained compressed-only ITM
        var compressedDryRun = cleanAutoQacDryRun with { Status = CleaningStatus.WouldClean, ItmCount = 1 };
        var r3 = DualDirectionIdempotencyValidator.ValidateAutoQacDryRunOfXEditOutput(
            compressedDryRun,
            expectedDeletedNavmeshCount: 1,
            OracleComparisonOptions.WithDeliberate(FixtureDeliberateDivergenceKind.CompressedOnlyItm));
        r3.Passed.ShouldBeTrue();
        r3.Divergences.ShouldContain(d => d.DeliberateKind == FixtureDeliberateDivergenceKind.CompressedOnlyItm);
    }

    [Fact]
    public void ParityOracle_EndToEndEvaluationAndDiffSummaryFormatting()
    {
        var weap = BuildMajorRecord("WEAP", 0x0000_0801u, subrecords: [BuildZStringSubrecord("EDID", "TestSword")]);
        var pluginBytes = BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"], incc: 0), BuildTopLevelGrup("WEAP", weap));

        var oracle = new ParityOracle();
        var verdict = oracle.Evaluate(new ParityEvaluationInput
        {
            TargetGame = TargetGame.SkyrimSE,
            Plugin = TestPlugin,
            AutoQacResult = new PluginCleaningResult { Plugin = TestPlugin, Status = CleaningStatus.AlreadyClean },
            XEditLog = new XEditLogParseResult { XEditVersion = "4.1.5s", FileModified = false, FinishedCleanly = true },
            InputPluginBytes = pluginBytes,
            AutoQacOutputBytes = pluginBytes,
            XEditOutputBytes = pluginBytes,
            XEditRecleanOfAutoQacLog = new XEditLogParseResult { XEditVersion = "4.1.5s", FileModified = false, FinishedCleanly = true },
            AutoQacDryRunOfXEditResult = new PluginCleaningResult { Plugin = TestPlugin, Status = CleaningStatus.AlreadyClean }
        });

        verdict.Passed.ShouldBeTrue();
        var summary = verdict.FormatDiffSummary();
        summary.ShouldContain("PASSED");
        summary.ShouldContain("TestDirty.esp");
    }

    [Fact]
    public void ParityOracle_StructuralCorruptionFailClosed_EnforcesFailureStatus()
    {
        var oracle = new ParityOracle();
        var xEditLog = new XEditLogParseResult { XEditVersion = "4.1.5s", FinishedCleanly = true };

        var failedClosed = oracle.Evaluate(new ParityEvaluationInput
        {
            TargetGame = TargetGame.Fallout4,
            Plugin = TestPlugin,
            AutoQacResult = new PluginCleaningResult
            {
                Plugin = TestPlugin,
                Status = CleaningStatus.Failed,
                ErrorMessage = "Duplicate FormKey detected."
            },
            XEditLog = xEditLog,
            Options = OracleComparisonOptions.WithDeliberate(FixtureDeliberateDivergenceKind.StructuralCorruptionFailClosed)
        });
        failedClosed.Passed.ShouldBeTrue();
        failedClosed.RecordedDivergences.ShouldContain(d => d.DeliberateKind == FixtureDeliberateDivergenceKind.StructuralCorruptionFailClosed);

        var didNotFailClosed = oracle.Evaluate(new ParityEvaluationInput
        {
            TargetGame = TargetGame.Fallout4,
            Plugin = TestPlugin,
            AutoQacResult = new PluginCleaningResult { Plugin = TestPlugin, Status = CleaningStatus.AlreadyClean },
            XEditLog = xEditLog,
            Options = OracleComparisonOptions.WithDeliberate(FixtureDeliberateDivergenceKind.StructuralCorruptionFailClosed)
        });
        didNotFailClosed.Passed.ShouldBeFalse();
        didNotFailClosed.Violations.ShouldContain(v => v.Code == "STRUCTURAL_CORRUPTION_NOT_FAILED_CLOSED");
    }

    [Fact]
    public void GoldenManifest_CreateFromXEditRun_ProducesCanonicalManifest()
    {
        var weap = BuildMajorRecord("WEAP", 0x0000_0801u, subrecords: [BuildZStringSubrecord("EDID", "TestSword")]);
        var cleanedBytes = BuildPlugin(
            BuildTes4(numRecords: 2, masters: ["Fallout4.esm"], onamFormIds: [0x0000_0801u], incc: 0),
            BuildTopLevelGrup("WEAP", weap));
        var snap = StructuralParityChecker.BuildSnapshot(cleanedBytes, TestPlugin, TargetGame.Fallout4);

        var xEditLog = new XEditLogParseResult
        {
            AppName = "FO4Edit",
            XEditVersion = "4.1.5s",
            TotalItmCount = 2,
            TotalUdrCount = 0,
            DeletedNavmeshCount = 0,
            UnundeletableReferenceCount = 0,
            FileModified = true,
            FinishedCleanly = true,
            Passes = [new XEditPassSummary(1, 5, 0, "00:00", 5, 2, "00:00", 0, 0)]
        };

        var manifest = GoldenManifest.CreateFromXEditRun(
            TargetGame.Fallout4,
            "top-level-itm-override-new",
            "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789",
            xEditLog,
            snap,
            []);

        manifest.SchemaVersion.ShouldBe(1);
        manifest.XEditVersion.ShouldBe("4.1.5s");
        manifest.TargetGame.ShouldBe(TargetGame.Fallout4);
        manifest.FixtureInputSha256.ShouldBe("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789");
        manifest.PassCount.ShouldBe(1);
        manifest.ItmCount.ShouldBe(2);
        manifest.Modified.ShouldBeTrue();
        manifest.SurvivingRecords.ShouldHaveSingleItem().FormKey.ShouldBe("Fallout4.esm:000801");
    }

    // =========================================================================
    // Golden Manifest Store Tests
    // =========================================================================

    [Fact]
    public void GoldenManifestStore_RoundTrip_DriftDetection_AndVerdictVerification()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_golden_test_{Guid.NewGuid():N}");
        try
        {
            var store = new GoldenManifestStore(tempDir);
            var expectedSha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

            var udr = new RepairedUdrAssertion
            {
                FormKey = "Skyrim.esm:000810",
                Signature = "REFR",
                IsPersistent = false,
                PositionZ = -30000f,
                InitiallyDisabled = true,
                HasXtel = false,
                XespParentFormId = UdrConstants.PlayerRefFormId,
                XespFlags = 0x01
            };

            var manifest = new GoldenManifest
            {
                SchemaVersion = GoldenManifest.CurrentSchemaVersion,
                XEditVersion = "4.1.5s",
                TargetGame = TargetGame.SkyrimSE,
                FixtureId = "udr-all-signatures-and-rules",
                FixtureInputSha256 = expectedSha,
                Modified = true,
                ItmCount = 1,
                UdrCount = 1,
                DeletedNavmeshCount = 1,
                UnundeletableReferenceCount = 0,
                PassCount = 2,
                SurvivingRecords =
                [
                    new SurvivingRecordKey("Skyrim.esm:000810", "REFR"),
                    new SurvivingRecordKey("Skyrim.esm:000801", "WEAP")
                ],
                Tes4 = new Tes4Summary
                {
                    Masters = ["Skyrim.esm"],
                    NumRecords = 4,
                    Incc = 0,
                    OnamFormIds = [0x0000_0810u, 0x0000_0801u],
                    IsMaster = false,
                    IsLight = false,
                    IsLocalized = false
                },
                RepairedUdrs = [udr],
                DeliberateDivergences = []
            };

            var savedPath = store.Save(manifest);
            savedPath.ShouldEndWith(Path.Combine("SkyrimSE", "udr-all-signatures-and-rules.golden.json"));
            store.Exists(TargetGame.SkyrimSE, "udr-all-signatures-and-rules").ShouldBeTrue();

            var loaded = store.Load(TargetGame.SkyrimSE, "udr-all-signatures-and-rules");
            loaded.SchemaVersion.ShouldBe(1);
            loaded.XEditVersion.ShouldBe("4.1.5s");
            loaded.FixtureInputSha256.ShouldBe(expectedSha);
            // Canonical sorting applied on save
            loaded.SurvivingRecords[0].FormKey.ShouldBe("Skyrim.esm:000801");
            loaded.SurvivingRecords[1].FormKey.ShouldBe("Skyrim.esm:000810");
            loaded.Tes4.OnamFormIds.ShouldBe([0x0000_0801u, 0x0000_0810u]);

            // Deterministic JSON re-serialization
            GoldenManifestStore.SerializeDeterministic(loaded)
                .ShouldBe(GoldenManifestStore.SerializeDeterministic(manifest));

            var autoResult = new PluginCleaningResult
            {
                Plugin = TestPlugin,
                Status = CleaningStatus.Cleaned,
                ItmCount = 1,
                UdrCount = 1,
                DeletedNavmeshCount = 1
            };

            var postCleanSnapshot = new PluginStructuralSnapshot
            {
                Plugin = TestPlugin,
                TargetGame = TargetGame.SkyrimSE,
                SurvivingRecords = loaded.SurvivingRecords,
                TopLevelGrupOrder = ["WEAP", "CELL"],
                EmptyGrupCount = 0,
                Tes4 = loaded.Tes4
            };

            // Passing verification
            var passVerdict = GoldenManifestStore.VerifyAgainstGolden(
                loaded,
                expectedSha,
                autoResult,
                postCleanSnapshot,
                [udr]);
            passVerdict.Passed.ShouldBeTrue();

            // Drift failure MUST mention AUTOQAC_UPDATE_GOLDENS=1
            var driftedSha = "ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff";
            var driftVerdict = GoldenManifestStore.VerifyAgainstGolden(
                loaded,
                driftedSha,
                autoResult,
                postCleanSnapshot,
                [udr]);
            driftVerdict.Passed.ShouldBeFalse();
            var driftViolation = driftVerdict.Violations.ShouldHaveSingleItem();
            driftViolation.Code.ShouldBe("GOLDEN_INPUT_SHA256_DRIFT");
            driftViolation.Message.ShouldContain("AUTOQAC_UPDATE_GOLDENS=1");

            // Repaired UDR field mismatch fails verification
            var badUdr = udr with { HasXtel = true };
            var udrMismatchVerdict = GoldenManifestStore.VerifyAgainstGolden(
                loaded,
                expectedSha,
                autoResult,
                postCleanSnapshot,
                [badUdr]);
            udrMismatchVerdict.Passed.ShouldBeFalse();
            udrMismatchVerdict.Violations.ShouldContain(v => v.Code == "GOLDEN_UDR_XTEL_MISMATCH");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    // =========================================================================
    // FailureBundleWriter Tests
    // =========================================================================

    [Fact]
    public void FailureBundleWriter_WritesAllExpectedArtifactsInExactDirectoryStructure()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"autoqac_bundle_test_{Guid.NewGuid():N}");
        try
        {
            var failuresRoot = Path.Combine(tempRoot, "TestResults", "parity-failures");
            var writer = new FailureBundleWriter(failuresRoot);
            var timestamp = new DateTimeOffset(2026, 12, 3, 4, 5, 6, 789, TimeSpan.Zero);

            var verdict = new ParityVerdict
            {
                TargetGame = TargetGame.Fallout4,
                Plugin = PluginKey.Parse("MyMod.esm"),
                Violations = [new ParityViolation(ParityLayer.Outcome, "ITM_COUNT_MISMATCH", "ITM count differed.")]
            };

            var bundleDir = writer.WriteBundle(new FailureBundleRequest
            {
                TargetGame = TargetGame.Fallout4,
                CaseName = "multi-master/chain: test!",
                Plugin = PluginKey.Parse("MyMod.esm"),
                InputPluginBytes = [1, 2, 3],
                AutoQacOutputBytes = [4, 5, 6],
                XEditOutputBytes = [7, 8, 9],
                XEditLogText = "FO4Edit log content",
                XEditRecleanLogText = "FO4Edit reclean log content",
                AutoQacResult = new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("MyMod.esm"),
                    Status = CleaningStatus.Cleaned,
                    ItmCount = 3
                },
                Verdict = verdict,
                TimestampUtc = timestamp
            });

            Path.IsPathRooted(bundleDir).ShouldBeTrue();
            bundleDir.ShouldBe(Path.Combine(failuresRoot, "Fallout4", "multi-master_chain_test!_20261203_040506789"));

            File.ReadAllBytes(Path.Combine(bundleDir, "input.esm")).ShouldBe([1, 2, 3]);
            File.ReadAllBytes(Path.Combine(bundleDir, "autoqac.esm")).ShouldBe([4, 5, 6]);
            File.ReadAllBytes(Path.Combine(bundleDir, "xedit.esm")).ShouldBe([7, 8, 9]);
            File.ReadAllText(Path.Combine(bundleDir, "xedit.log")).ShouldBe("FO4Edit log content");
            File.ReadAllText(Path.Combine(bundleDir, "xedit-reclean.log")).ShouldBe("FO4Edit reclean log content");
            File.ReadAllText(Path.Combine(bundleDir, "autoqac-report.json")).ShouldContain("\"itmCount\": 3");
            var diffSummary = File.ReadAllText(Path.Combine(bundleDir, "diff-summary.txt"));
            diffSummary.ShouldContain("FAILED");
            diffSummary.ShouldContain("ITM_COUNT_MISMATCH");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    // =========================================================================
    // Self-Contained Raw Binary Test Builders
    // =========================================================================

    private static void AssertIncidentalFixup(
        TargetGame targetGame,
        string signature,
        byte[] autoQacRecord,
        byte[] xEditRecord,
        XEditIncidentalFixupKind expectedFixupKind)
    {
        var masterName = targetGame == TargetGame.SkyrimSE ? "Skyrim.esm" : "Fallout4.esm";
        var formVersion = targetGame == TargetGame.SkyrimSE ? (ushort)44 : (ushort)131;

        byte[] BuildWrapped(byte[] rec)
        {
            if (signature == "REFR")
            {
                return BuildSingleCellRefrPlugin(rec, masterName, formVersion);
            }

            if (signature == "INFO")
            {
                var dial = BuildMajorRecord("DIAL", 0x0000_0805u, formVersion: formVersion, subrecords: [BuildZStringSubrecord("EDID", "TestDial")]);
                var topicChildren = BuildGrup(7, 0x0000_0805u, rec);
                return BuildPlugin(
                    BuildTes4(numRecords: 4, formVersion: formVersion, masters: [masterName]),
                    BuildTopLevelGrup("DIAL", dial, topicChildren));
            }

            return BuildPlugin(
                BuildTes4(numRecords: 2, formVersion: formVersion, masters: [masterName]),
                BuildTopLevelGrup(signature, rec));
        }

        var inputPlugin = BuildWrapped(autoQacRecord);
        var xEditPlugin = BuildWrapped(xEditRecord);

        var diff = SemanticRecordDiffOracle.Compare(inputPlugin, inputPlugin, xEditPlugin, TestPlugin, targetGame);
        diff.Passed.ShouldBeTrue(
            $"Expected incidental fixup {expectedFixupKind} to pass, but got violations: {string.Join("; ", diff.Violations.Select(static v => v.Message))}");
        diff.Divergences.ShouldContain(d =>
            d.AllowedKind == AllowedDivergenceKind.XEditIncidentalFixup
            && d.IncidentalFixupKind == expectedFixupKind);
    }

    private static byte[] BuildSingleCellRefrPlugin(byte[] refrRecord, string masterName = "Skyrim.esm", ushort formVersion = 44)
    {
        var cell = BuildMajorRecord("CELL", 0x0000_0805u, formVersion: formVersion, subrecords: [BuildZStringSubrecord("EDID", "TestCell")]);
        var tempChildren = BuildGrup(9, 0x0000_0805u, refrRecord);
        var cellChildren = BuildGrup(6, 0x0000_0805u, tempChildren);
        var subBlock = BuildGrup(3, 0u, cell, cellChildren);
        var block = BuildGrup(2, 0u, subBlock);
        var topCell = BuildTopLevelGrup("CELL", block);
        return BuildPlugin(BuildTes4(numRecords: 7, formVersion: formVersion, masters: [masterName]), topCell);
    }

    private static byte[] BuildSubrecord(string signature, ReadOnlySpan<byte> payload, bool forceOverflow = false)
    {
        var needsOverflow = forceOverflow || payload.Length > ushort.MaxValue;
        var result = new byte[(needsOverflow ? 10 : 0) + 6 + payload.Length];
        var offset = 0;

        if (needsOverflow)
        {
            Encoding.ASCII.GetBytes("XXXX", result.AsSpan(offset, 4));
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 4, 2), 4);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 6, 4), checked((uint)payload.Length));
            offset += 10;
        }

        Encoding.ASCII.GetBytes(signature, result.AsSpan(offset, 4));
        BinaryPrimitives.WriteUInt16LittleEndian(
            result.AsSpan(offset + 4, 2),
            needsOverflow ? (ushort)0 : checked((ushort)payload.Length));
        payload.CopyTo(result.AsSpan(offset + 6));
        return result;
    }

    private static byte[] BuildZStringSubrecord(string signature, string text)
        => BuildSubrecord(signature, Encoding.Latin1.GetBytes(text + '\0'));

    private static byte[] BuildUInt32Subrecord(string signature, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return BuildSubrecord(signature, bytes);
    }

    private static byte[] BuildPlacedDataSubrecord(float x, float y, float z, float rx = 0f, float ry = 0f, float rz = 0f)
    {
        Span<byte> bytes = stackalloc byte[24];
        BinaryPrimitives.WriteSingleLittleEndian(bytes[0..4], x);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[4..8], y);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[8..12], z);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[12..16], rx);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[16..20], ry);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[20..24], rz);
        return BuildSubrecord("DATA", bytes);
    }

    private static byte[] BuildXespSubrecord(uint parentFormId, byte flags, byte pad0 = 0, byte pad1 = 0, byte pad2 = 0)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[0..4], parentFormId);
        bytes[4] = flags;
        bytes[5] = pad0;
        bytes[6] = pad1;
        bytes[7] = pad2;
        return BuildSubrecord("XESP", bytes);
    }

    private static byte[] BuildXprmSubrecord(float bx, float by, float bz, float r, float g, float b, float a, uint type)
    {
        Span<byte> bytes = stackalloc byte[32];
        BinaryPrimitives.WriteSingleLittleEndian(bytes[0..4], bx);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[4..8], by);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[8..12], bz);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[12..16], r);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[16..20], g);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[20..24], b);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[24..28], a);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[28..32], type);
        return BuildSubrecord("XPRM", bytes);
    }

    private static byte[] BuildTes4(
        uint flags = 0,
        float headerVersion = 1.71f,
        ushort formVersion = 44,
        uint numRecords = 0,
        uint nextFormId = 0x800u,
        IReadOnlyList<string>? masters = null,
        IReadOnlyList<uint>? onamFormIds = null,
        bool forceOnamOverflow = false,
        uint? incc = null)
    {
        using var content = new MemoryStream();
        Span<byte> hedr = stackalloc byte[12];
        BinaryPrimitives.WriteSingleLittleEndian(hedr[0..4], headerVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(hedr[4..8], numRecords);
        BinaryPrimitives.WriteUInt32LittleEndian(hedr[8..12], nextFormId);
        content.Write(BuildSubrecord("HEDR", hedr));

        if (masters is not null)
        {
            Span<byte> zeroData = stackalloc byte[8];
            zeroData.Clear();
            foreach (var master in masters)
            {
                content.Write(BuildZStringSubrecord("MAST", master));
                content.Write(BuildSubrecord("DATA", zeroData));
            }
        }

        if (onamFormIds is not null)
        {
            var payload = new byte[onamFormIds.Count * 4];
            for (var i = 0; i < onamFormIds.Count; i++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(i * 4, 4), onamFormIds[i]);
            }

            content.Write(BuildSubrecord("ONAM", payload, forceOnamOverflow));
        }

        if (incc is { } inccValue)
        {
            content.Write(BuildUInt32Subrecord("INCC", inccValue));
        }

        var contentBytes = content.ToArray();
        var result = new byte[24 + contentBytes.Length];
        Encoding.ASCII.GetBytes("TES4", result.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), checked((uint)contentBytes.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), flags);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(20, 2), formVersion);
        Buffer.BlockCopy(contentBytes, 0, result, 24, contentBytes.Length);
        return result;
    }

    private static byte[] BuildMajorRecord(
        string signature,
        uint rawFormId,
        uint flags = 0,
        ushort formVersion = 44,
        bool compress = false,
        params byte[][] subrecords)
    {
        var uncompressedLength = subrecords.Sum(static s => s.Length);
        var uncompressed = new byte[uncompressedLength];
        var offset = 0;
        foreach (var sub in subrecords)
        {
            Buffer.BlockCopy(sub, 0, uncompressed, offset, sub.Length);
            offset += sub.Length;
        }

        byte[] payload;
        var effectiveFlags = flags;
        if (compress)
        {
            effectiveFlags |= UdrConstants.CompressedFlag;
            using var ms = new MemoryStream();
            Span<byte> lenBytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(lenBytes, checked((uint)uncompressed.Length));
            ms.Write(lenBytes);
            using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(uncompressed);
            }

            payload = ms.ToArray();
        }
        else
        {
            payload = uncompressed;
        }

        var result = new byte[24 + payload.Length];
        Encoding.ASCII.GetBytes(signature, result.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), checked((uint)payload.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), effectiveFlags);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12, 4), rawFormId);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(20, 2), formVersion);
        Buffer.BlockCopy(payload, 0, result, 24, payload.Length);
        return result;
    }

    private static byte[] BuildTopLevelGrup(string signature, params byte[][] children)
    {
        Span<byte> label = stackalloc byte[4];
        Encoding.ASCII.GetBytes(signature, label);
        return BuildGrup(0, BinaryPrimitives.ReadUInt32LittleEndian(label), children);
    }

    private static byte[] BuildGrup(int groupType, uint rawLabel, params byte[][] children)
    {
        var contentLength = children.Sum(static c => c.Length);
        var totalLength = 24 + contentLength;
        var result = new byte[totalLength];
        Encoding.ASCII.GetBytes("GRUP", result.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), checked((uint)totalLength));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), rawLabel);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(12, 4), groupType);

        var offset = 24;
        foreach (var child in children)
        {
            Buffer.BlockCopy(child, 0, result, offset, child.Length);
            offset += child.Length;
        }

        return result;
    }

    [Fact]
    public void XEditLogParser_MultiPassSavesWithinSameSecond_ReportsFileModifiedTrue()
    {
        const string log = """
            SSEEdit 4.1.5s x64 (Quick Auto Clean) [Auto Load] [Auto Exit] (A1B2C3D4) starting session 2026-12-03 00:00:01
            [00:00] [Undeleting and Disabling References done]  Processed Records: 10, Undeleted Records: 1, Elapsed Time: 00:00
            [00:00] [Removing "Identical to Master" records done]  Processed Records: 10, Removed Records: 1, Elapsed Time: 00:00
            [00:00] Saving: FastMod.esp.save.2026_12_03_00_00_01
            [00:00] [Undeleting and Disabling References done]  Processed Records: 9, Undeleted Records: 0, Elapsed Time: 00:00
            [00:00] [Removing "Identical to Master" records done]  Processed Records: 9, Removed Records: 0, Elapsed Time: 00:00
            [00:00] Saving: FastMod.esp.save.2026_12_03_00_00_01
            [00:00] File has not changed, removing: FastMod.esp.save.2026_12_03_00_00_01
            [00:00] Quick Clean mode finished.
            """;

        var parsed = XEditLogParser.Parse(log);
        parsed.FinishedCleanly.ShouldBeTrue();
        parsed.PassCount.ShouldBe(2);
        parsed.TotalUdrCount.ShouldBe(1);
        parsed.TotalItmCount.ShouldBe(1);
        parsed.FileModified.ShouldBeTrue();
    }

    [Fact]
    public void SemanticRecordDiffOracle_UntouchedWrldOfstPreservedVsXEditRebuiltOrStripped_AllowedAsWorldspaceOfstStripped()
    {
        var pluginKey = PluginKey.Parse("UntouchedWrld.esp");
        var inputWrld = BuildMajorRecord(
            "WRLD",
            0x00000930u,
            subrecords:
            [
                BuildZStringSubrecord("EDID", "UntouchedWorld"),
                BuildSubrecord("OFST", [0x01, 0x02, 0x03, 0x04])
            ]);
        var xEditWrldStripped = BuildMajorRecord(
            "WRLD",
            0x00000930u,
            subrecords: [BuildZStringSubrecord("EDID", "UntouchedWorld")]);
        var xEditWrldRebuilt = BuildMajorRecord(
            "WRLD",
            0x00000930u,
            subrecords:
            [
                BuildZStringSubrecord("EDID", "UntouchedWorld"),
                BuildSubrecord("OFST", [0xAA, 0xBB, 0xCC, 0xDD])
            ]);

        var inputPlugin = BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("WRLD", inputWrld));
        var xEditStrippedPlugin = BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("WRLD", xEditWrldStripped));
        var xEditRebuiltPlugin = BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("WRLD", xEditWrldRebuilt));

        var strippedDiff = SemanticRecordDiffOracle.Compare(inputPlugin, inputPlugin, xEditStrippedPlugin, pluginKey, TargetGame.SkyrimSE);
        strippedDiff.Passed.ShouldBeTrue();
        strippedDiff.Divergences.ShouldContain(static d => d.AllowedKind == AllowedDivergenceKind.WorldspaceOfstStripped);

        var rebuiltDiff = SemanticRecordDiffOracle.Compare(inputPlugin, inputPlugin, xEditRebuiltPlugin, pluginKey, TargetGame.SkyrimSE);
        rebuiltDiff.Passed.ShouldBeTrue();
        rebuiltDiff.Divergences.ShouldContain(static d => d.AllowedKind == AllowedDivergenceKind.WorldspaceOfstStripped);
    }

    [Fact]
    public void SemanticRecordDiffOracle_ExtractRepairedUdrAssertions_PreservesFull32BitXespParentFormId()
    {
        var pluginKey = PluginKey.Parse("UdrXespMasterIndex.esp");
        var deletedRefr = BuildMajorRecord(
            "REFR",
            0x00000901u,
            flags: UdrConstants.DeletedFlag,
            subrecords:
            [
                BuildUInt32Subrecord("NAME", 0x00000801u),
                BuildPlacedDataSubrecord(1f, 2f, 3f)
            ]);
        var buggyRepairedRefr = BuildMajorRecord(
            "REFR",
            0x00000901u,
            flags: UdrConstants.InitiallyDisabledFlag,
            subrecords:
            [
                BuildUInt32Subrecord("NAME", 0x00000801u),
                BuildXespSubrecord(0x01000014u, 0x01), // Wrong master index 0x01!
                BuildPlacedDataSubrecord(1f, 2f, UdrConstants.DefaultTemporaryUdrZ)
            ]);

        var inputPlugin = BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("REFR", deletedRefr));
        var buggyPlugin = BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("REFR", buggyRepairedRefr));

        var assertions = SemanticRecordDiffOracle.ExtractRepairedUdrAssertions(
            inputPlugin,
            buggyPlugin,
            pluginKey,
            TargetGame.SkyrimSE);

        assertions.Count.ShouldBe(1);
        assertions[0].XespParentFormId.ShouldBe(0x01000014u); // Must NOT mask to 0x00000014u!

        // Golden verification against expected PlayerRef (0x00000014) MUST catch the bad master index byte.
        var snapshot = StructuralParityChecker.BuildSnapshot(buggyPlugin, pluginKey, TargetGame.SkyrimSE);
        var manifest = new GoldenManifest
        {
            XEditVersion = "4.1.5s",
            TargetGame = TargetGame.SkyrimSE,
            FixtureId = "udr-xesp-test",
            FixtureInputSha256 = new string('a', 64),
            Modified = true,
            UdrCount = 1,
            SurvivingRecords = snapshot.SurvivingRecords,
            Tes4 = snapshot.Tes4,
            RepairedUdrs =
            [
                assertions[0] with { XespParentFormId = UdrConstants.PlayerRefFormId }
            ]
        };

        var result = new PluginCleaningResult
        {
            Plugin = pluginKey,
            Status = CleaningStatus.Cleaned,
            UdrCount = 1
        };

        var verdict = GoldenManifestStore.VerifyAgainstGolden(
            manifest,
            new string('a', 64),
            result,
            snapshot,
            assertions);

        verdict.Passed.ShouldBeFalse();
        verdict.Violations.ShouldContain(static v => v.Code == "GOLDEN_UDR_XESP_PARENT_MISMATCH");
    }

    [Fact]
    public void SemanticRecordDiffOracle_RepairedUdr_AllowsNarrowMasterInheritedXprmAndClampedFormId()
    {
        var pluginKey = PluginKey.Parse("UdrInherited.esp");
        var deletedRefr = BuildMajorRecord(
            "REFR",
            0x00000901u,
            flags: UdrConstants.DeletedFlag,
            subrecords:
            [
                BuildUInt32Subrecord("NAME", 0x00000801u),
                BuildPlacedDataSubrecord(1f, 2f, 3f)
            ]);

        // AutoQAC restored master's XPRM float-color + out-of-range master-index XOWN FormID verbatim during UDR repair,
        // while xEdit quantized XPRM color and clamped XOWN to declared master count (1).
        var autoRepairedRefr = BuildMajorRecord(
            "REFR",
            0x00000901u,
            flags: UdrConstants.InitiallyDisabledFlag,
            subrecords:
            [
                BuildUInt32Subrecord("NAME", 0x00000801u),
                BuildXprmSubrecord(10f, 20f, 30f, 0.501f, 0.250f, 0.752f, 0.8f, 1u),
                BuildUInt32Subrecord("XOWN", 0x05000123u),
                BuildXespSubrecord(UdrConstants.PlayerRefFormId, 0x01),
                BuildPlacedDataSubrecord(1f, 2f, UdrConstants.DefaultTemporaryUdrZ)
            ]);
        var xEditRepairedRefr = BuildMajorRecord(
            "REFR",
            0x00000901u,
            flags: UdrConstants.InitiallyDisabledFlag,
            subrecords:
            [
                BuildUInt32Subrecord("NAME", 0x00000801u),
                BuildXprmSubrecord(10f, 20f, 30f, 128f / 255f, 64f / 255f, 192f / 255f, 0.8f, 1u),
                BuildUInt32Subrecord("XOWN", 0x01000123u),
                BuildXespSubrecord(UdrConstants.PlayerRefFormId, 0x01),
                BuildPlacedDataSubrecord(1f, 2f, UdrConstants.DefaultTemporaryUdrZ)
            ]);

        var inputPlugin = BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("REFR", deletedRefr));
        var autoPlugin = BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("REFR", autoRepairedRefr));
        var xEditPlugin = BuildPlugin(BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]), BuildTopLevelGrup("REFR", xEditRepairedRefr));

        var diff = SemanticRecordDiffOracle.Compare(inputPlugin, autoPlugin, xEditPlugin, pluginKey, TargetGame.SkyrimSE);
        diff.Passed.ShouldBeTrue();
        diff.Divergences.ShouldContain(static d => d.AllowedKind == AllowedDivergenceKind.UntouchedPhysicalLayout && d.FieldOrSubrecord == "XPRM");
        diff.Divergences.ShouldContain(static d => d.IncidentalFixupKind == XEditIncidentalFixupKind.ClampFormIdOnUntouched && d.FieldOrSubrecord == "XOWN");
    }

    [Fact]
    public void Oracle_LocalizedMultiLanguageItmPreserved_ReconcilesScopedRecordAndRejectsOutOfScopeRecord()
    {
        var pluginKey = PluginKey.Parse("SseLocTarget.esp");
        var scopedOptions = new OracleComparisonOptions
        {
            DeliberateDivergences = new HashSet<FixtureDeliberateDivergenceKind>
            {
                FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved
            },
            ScopedDeliberateRecordKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SseLocMaster.esm:000802" },
            ScopedDeliberateRecordKeysByKind = new Dictionary<FixtureDeliberateDivergenceKind, IReadOnlySet<string>>
            {
                [FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved] =
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SseLocMaster.esm:000802" }
            },
            ExpectedLocalizedMultiLanguageItmPreservedCount = 1
        };

        // Layer 1: AutoQAC removes 1 ITM, single-language xEdit removes 2 ITMs -> reconciled
        var autoResult = new PluginCleaningResult { Plugin = pluginKey, Status = CleaningStatus.Cleaned, ItmCount = 1 };
        var xEditLog = new XEditLogParseResult { TotalItmCount = 2, FileModified = true, FinishedCleanly = true };
        var l1 = OutcomeParityChecker.Compare(autoResult, xEditLog, scopedOptions);
        l1.Passed.ShouldBeTrue();
        l1.Divergences.ShouldContain(static d => d.DeliberateKind == FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved);

        // Layer 2: Scoped record SseLocMaster.esm:000802 passes; out-of-scope record SseLocMaster.esm:000999 MUST fail!
        var baseTes4 = new Tes4Summary { Masters = ["Skyrim.esm", "SseLocMaster.esm"], NumRecords = 2 };
        var xEditSnap = new PluginStructuralSnapshot { Plugin = pluginKey, TargetGame = TargetGame.SkyrimSE, Tes4 = baseTes4, SurvivingRecords = [] };
        var scopedAutoSnap = xEditSnap with { SurvivingRecords = [new SurvivingRecordKey("SseLocMaster.esm:000802", "WEAP")] };
        var outOfScopeAutoSnap = xEditSnap with { SurvivingRecords = [new SurvivingRecordKey("SseLocMaster.esm:000999", "WEAP")] };

        var l2Scoped = StructuralParityChecker.Compare(scopedAutoSnap, xEditSnap, scopedOptions);
        l2Scoped.Passed.ShouldBeTrue();
        l2Scoped.Divergences.ShouldContain(static d => d.DeliberateKind == FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved);

        var l2OutOfScope = StructuralParityChecker.Compare(outOfScopeAutoSnap, xEditSnap, scopedOptions);
        l2OutOfScope.Passed.ShouldBeFalse();
        l2OutOfScope.Violations.ShouldContain(static v => v.Code == "SURVIVING_RECORD_EXTRA_IN_AUTOQAC" && v.RecordKey == "SseLocMaster.esm:000999");

        // Layer 4: xEdit reclean removes the 1 multi-language record -> reconciled; removing 2 -> fails!
        var recleanOk = DualDirectionIdempotencyValidator.ValidateXEditRecleanOfAutoQacOutput(
            new XEditLogParseResult { TotalItmCount = 1, FileModified = true, FinishedCleanly = true },
            expectedDeletedNavmeshCount: 0,
            scopedOptions);
        recleanOk.Passed.ShouldBeTrue();

        var recleanTooMany = DualDirectionIdempotencyValidator.ValidateXEditRecleanOfAutoQacOutput(
            new XEditLogParseResult { TotalItmCount = 2, FileModified = true, FinishedCleanly = true },
            expectedDeletedNavmeshCount: 0,
            scopedOptions);
        recleanTooMany.Passed.ShouldBeFalse();
        recleanTooMany.Violations.ShouldContain(static v => v.Code == "RECLEAN_XEDIT_FOUND_REMAINING_ITMS");
    }

    [Fact]
    public void Oracle_UnknownSubrecordAndMalformedBody_ReconcilesLayers1And4()
    {
        var pluginKey = PluginKey.Parse("UnknownAndCorrupt.esp");
        var options = new OracleComparisonOptions
        {
            DeliberateDivergences = new HashSet<FixtureDeliberateDivergenceKind>
            {
                FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved,
                FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered
            },
            ExpectedUnknownSubrecordPreservedCount = 1,
            ExpectedMalformedRecordBodyRecoveredCount = 1
        };

        var autoResult = new PluginCleaningResult
        {
            Plugin = pluginKey,
            Status = CleaningStatus.Cleaned,
            ItmCount = 1,
            Warnings =
            [
                new CleaningWarning(
                    CleaningWarningCategory.UnknownSubrecordPreserved,
                    "Unknown subrecord preserved",
                    new RecordIdentity(PluginKey.Parse("Skyrim.esm"), 0x000802u, "WEAP")),
                new CleaningWarning(
                    CleaningWarningCategory.RecordParseSkipped,
                    "Malformed body skipped",
                    new RecordIdentity(PluginKey.Parse("Skyrim.esm"), 0x000803u, "MISC"))
            ]
        };

        // Simulate xEdit removing both the unknown-subrecord WEAP and malformed MISC (TotalItmCount=3 vs AutoQAC 1) + parse error.
        var xEditLog = new XEditLogParseResult
        {
            TotalItmCount = 3,
            FileModified = true,
            FinishedCleanly = false,
            Errors = ["Error: Truncated subrecord in MISC 00000803"]
        };

        var l1 = OutcomeParityChecker.Compare(autoResult, xEditLog, options);
        l1.Passed.ShouldBeTrue();
        l1.Divergences.ShouldContain(static d => d.DeliberateKind == FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved);
        l1.Divergences.ShouldContain(static d => d.DeliberateKind == FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered);

        var l4 = DualDirectionIdempotencyValidator.ValidateXEditRecleanOfAutoQacOutput(
            new XEditLogParseResult { TotalItmCount = 2, FileModified = true, FinishedCleanly = false, Errors = ["Error: Truncated"] },
            expectedDeletedNavmeshCount: 0,
            options);
        l4.Passed.ShouldBeTrue();
    }

    [Fact]
    public void StructuralParityChecker_AlreadyCleanPreExistingEmptyGrups_AndEmptyTopicChildrenRetained_StrictlyChecked()
    {
        var pluginKey = PluginKey.Parse("EmptyGrupCheck.esm");
        var baseTes4 = new Tes4Summary { Masters = ["Fallout4.esm"], NumRecords = 10 };

        // 1. Pre-existing identical empty GRUPs allowed ONLY when AllowUntouchedPreExistingEmptyGrups is true
        var untouchedEmptySnap = new PluginStructuralSnapshot
        {
            Plugin = pluginKey,
            TargetGame = TargetGame.Fallout4,
            Tes4 = baseTes4,
            EmptyGrupCount = 2,
            EmptyGrupDescriptions = ["GRUP(type=TopLevel, label=HDPT, offset=0x100)", "GRUP(type=TopLevel, label=MSTT, offset=0x118)"]
        };

        StructuralParityChecker.Compare(untouchedEmptySnap, untouchedEmptySnap, OracleComparisonOptions.Default)
            .Passed.ShouldBeFalse();
        StructuralParityChecker.Compare(
                untouchedEmptySnap,
                untouchedEmptySnap,
                new OracleComparisonOptions { AllowUntouchedPreExistingEmptyGrups = true })
            .Passed.ShouldBeTrue();

        // 2. AutoQAC prunes empty TopicChildren GRUP while xEdit retains it -> HEDR delta of +1 allowed, non-TopicChildren rejected
        var autoSnap = new PluginStructuralSnapshot
        {
            Plugin = pluginKey,
            TargetGame = TargetGame.Fallout4,
            Tes4 = baseTes4 with { NumRecords = 10 },
            EmptyGrupCount = 0
        };
        var xEditTopicEmptySnap = new PluginStructuralSnapshot
        {
            Plugin = pluginKey,
            TargetGame = TargetGame.Fallout4,
            Tes4 = baseTes4 with { NumRecords = 11 },
            EmptyGrupCount = 1,
            EmptyGrupDescriptions = ["GRUP(type=TopicChildren, label=0x01000801, offset=0x200)"]
        };

        var topicResult = StructuralParityChecker.Compare(autoSnap, xEditTopicEmptySnap);
        topicResult.Passed.ShouldBeTrue();
        topicResult.Divergences.ShouldContain(static d => d.IncidentalFixupKind == XEditIncidentalFixupKind.EmptyParentedGrupRetained);

        var xEditTopLevelEmptySnap = xEditTopicEmptySnap with
        {
            EmptyGrupDescriptions = ["GRUP(type=TopLevel, label=HDPT, offset=0x200)"]
        };
        StructuralParityChecker.Compare(autoSnap, xEditTopLevelEmptySnap).Passed.ShouldBeFalse();
    }

    [Fact]
    public void SemanticRecordDiffOracle_RealGameIncidentalFixups_AcceptsExactMatchesAndRejectsMutations()
    {
        // 1. SSE WEAP\DNAM wbWEAPAfterLoad (clears byte 12 bit 0x40 and byte 41 bit 0x01 only)
        var dnamAuto = new byte[48];
        dnamAuto[12] = 0x41;
        dnamAuto[41] = 0x03;
        var dnamXEdit = (byte[])dnamAuto.Clone();
        dnamXEdit[12] = 0x01;
        dnamXEdit[41] = 0x02;
        AssertIncidentalFixup(
            TargetGame.SkyrimSE,
            "WEAP",
            BuildMajorRecord("WEAP", 0x00000801u, subrecords: [BuildSubrecord("DNAM", dnamAuto)]),
            BuildMajorRecord("WEAP", 0x00000801u, subrecords: [BuildSubrecord("DNAM", dnamXEdit)]),
            XEditIncidentalFixupKind.SseWeapDnamFlagClear);

        // Mutating an unrelated byte in WEAP\DNAM MUST fail
        var dnamBad = (byte[])dnamXEdit.Clone();
        dnamBad[0] = 0xFF;
        var badWeapInput = BuildPlugin(
            BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]),
            BuildTopLevelGrup("WEAP", BuildMajorRecord("WEAP", 0x00000801u, subrecords: [BuildSubrecord("DNAM", dnamAuto)])));
        var badWeapXEdit = BuildPlugin(
            BuildTes4(numRecords: 2, masters: ["Skyrim.esm"]),
            BuildTopLevelGrup("WEAP", BuildMajorRecord("WEAP", 0x00000801u, subrecords: [BuildSubrecord("DNAM", dnamBad)])));
        SemanticRecordDiffOracle.Compare(badWeapInput, badWeapInput, badWeapXEdit, TestPlugin, TargetGame.SkyrimSE)
            .Passed.ShouldBeFalse();

        // 2. SSE DOBJ\DNAM (strips Use==0 and sorts) + DOBJ\EDID synthesis
        var dobjAutoBytes = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(dobjAutoBytes.AsSpan(0, 4), 0x41424344u);
        BinaryPrimitives.WriteUInt32LittleEndian(dobjAutoBytes.AsSpan(4, 4), 0x00000100u);
        BinaryPrimitives.WriteUInt32LittleEndian(dobjAutoBytes.AsSpan(8, 4), 0u); // Use==0 stripped by xEdit
        BinaryPrimitives.WriteUInt32LittleEndian(dobjAutoBytes.AsSpan(12, 4), 0x00000200u);
        BinaryPrimitives.WriteUInt32LittleEndian(dobjAutoBytes.AsSpan(16, 4), 0x31323334u);
        BinaryPrimitives.WriteUInt32LittleEndian(dobjAutoBytes.AsSpan(20, 4), 0x00000300u);
        var dobjXEditBytes = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(dobjXEditBytes.AsSpan(0, 4), 0x31323334u);
        BinaryPrimitives.WriteUInt32LittleEndian(dobjXEditBytes.AsSpan(4, 4), 0x00000300u);
        BinaryPrimitives.WriteUInt32LittleEndian(dobjXEditBytes.AsSpan(8, 4), 0x41424344u);
        BinaryPrimitives.WriteUInt32LittleEndian(dobjXEditBytes.AsSpan(12, 4), 0x00000100u);
        AssertIncidentalFixup(
            TargetGame.SkyrimSE,
            "DOBJ",
            BuildMajorRecord("DOBJ", 0x00000031u, subrecords: [BuildSubrecord("DNAM", dobjAutoBytes)]),
            BuildMajorRecord("DOBJ", 0x00000031u, subrecords: [BuildZStringSubrecord("EDID", "DefaultObjectManager"), BuildSubrecord("DNAM", dobjXEditBytes)]),
            XEditIncidentalFixupKind.SseDobjAfterLoadFixup);

        // 3. SSE REGN\RPLD exact 8-byte vertex reversal
        var rpldAuto = new byte[16];
        BinaryPrimitives.WriteSingleLittleEndian(rpldAuto.AsSpan(0, 4), 10f);
        BinaryPrimitives.WriteSingleLittleEndian(rpldAuto.AsSpan(4, 4), 20f);
        BinaryPrimitives.WriteSingleLittleEndian(rpldAuto.AsSpan(8, 4), 1f);
        BinaryPrimitives.WriteSingleLittleEndian(rpldAuto.AsSpan(12, 4), 2f);
        var rpldXEdit = new byte[16];
        Buffer.BlockCopy(rpldAuto, 8, rpldXEdit, 0, 8);
        Buffer.BlockCopy(rpldAuto, 0, rpldXEdit, 8, 8);
        AssertIncidentalFixup(
            TargetGame.SkyrimSE,
            "REGN",
            BuildMajorRecord("REGN", 0x00000802u, subrecords: [BuildSubrecord("RPLD", rpldAuto)]),
            BuildMajorRecord("REGN", 0x00000802u, subrecords: [BuildSubrecord("RPLD", rpldXEdit)]),
            XEditIncidentalFixupKind.SseRegnRpldVertexReverse);

        // 4. Required default subrecord synthesis (SSE WATR\NAM5, FO4 GLOB\FNAM)
        AssertIncidentalFixup(
            TargetGame.SkyrimSE,
            "WATR",
            BuildMajorRecord("WATR", 0x00000803u, subrecords: [BuildZStringSubrecord("EDID", "Water1")]),
            BuildMajorRecord("WATR", 0x00000803u, subrecords: [BuildZStringSubrecord("EDID", "Water1"), BuildSubrecord("NAM5", [0x00])]),
            XEditIncidentalFixupKind.RequiredDefaultSubrecordSynthesized);
        AssertIncidentalFixup(
            TargetGame.Fallout4,
            "GLOB",
            BuildMajorRecord("GLOB", 0x00000804u, formVersion: 131, subrecords: [BuildZStringSubrecord("EDID", "Glob1")]),
            BuildMajorRecord("GLOB", 0x00000804u, formVersion: 131, subrecords: [BuildZStringSubrecord("EDID", "Glob1"), BuildSubrecord("FNAM", [(byte)'f'])]),
            XEditIncidentalFixupKind.RequiredDefaultSubrecordSynthesized);

        // 5. Repaired UDR DATA 1-ULP wbFloatDigits=6 rounding allowed; large drift MUST fail
        var deletedRefr = BuildMajorRecord("REFR", 0x00000901u, flags: UdrConstants.DeletedFlag, subrecords:
        [
            BuildUInt32Subrecord("NAME", 0x00000801u),
            BuildPlacedDataSubrecord(-3.9932861f, 2f, 3f)
        ]);
        var autoRepairedRefr = BuildMajorRecord("REFR", 0x00000901u, flags: UdrConstants.InitiallyDisabledFlag, subrecords:
        [
            BuildUInt32Subrecord("NAME", 0x00000801u),
            BuildXespSubrecord(UdrConstants.PlayerRefFormId, 0x01),
            BuildPlacedDataSubrecord(BitConverter.Int32BitsToSingle(unchecked((int)0xC07F9200)), 2f, UdrConstants.DefaultTemporaryUdrZ)
        ]);
        var xEditRoundedRefr = BuildMajorRecord("REFR", 0x00000901u, flags: UdrConstants.InitiallyDisabledFlag, subrecords:
        [
            BuildUInt32Subrecord("NAME", 0x00000801u),
            BuildXespSubrecord(UdrConstants.PlayerRefFormId, 0x01),
            BuildPlacedDataSubrecord(BitConverter.Int32BitsToSingle(unchecked((int)0xC07F91FF)), 2f, UdrConstants.DefaultTemporaryUdrZ)
        ]);
        var xEditDriftedRefr = BuildMajorRecord("REFR", 0x00000901u, flags: UdrConstants.InitiallyDisabledFlag, subrecords:
        [
            BuildUInt32Subrecord("NAME", 0x00000801u),
            BuildXespSubrecord(UdrConstants.PlayerRefFormId, 0x01),
            BuildPlacedDataSubrecord(-4.5f, 2f, UdrConstants.DefaultTemporaryUdrZ)
        ]);

        var udrDiffOk = SemanticRecordDiffOracle.Compare(
            BuildSingleCellRefrPlugin(deletedRefr, "Fallout4.esm", 131),
            BuildSingleCellRefrPlugin(autoRepairedRefr, "Fallout4.esm", 131),
            BuildSingleCellRefrPlugin(xEditRoundedRefr, "Fallout4.esm", 131),
            TestPlugin,
            TargetGame.Fallout4);
        udrDiffOk.Passed.ShouldBeTrue();
        udrDiffOk.Divergences.ShouldContain(static d => d.IncidentalFixupKind == XEditIncidentalFixupKind.RepairedUdrFloatRounding);

        var udrDiffBad = SemanticRecordDiffOracle.Compare(
            BuildSingleCellRefrPlugin(deletedRefr, "Fallout4.esm", 131),
            BuildSingleCellRefrPlugin(autoRepairedRefr, "Fallout4.esm", 131),
            BuildSingleCellRefrPlugin(xEditDriftedRefr, "Fallout4.esm", 131),
            TestPlugin,
            TargetGame.Fallout4);
        udrDiffBad.Passed.ShouldBeFalse();

        // 6. Small-magnitude repaired UDR DATA wbFloatDigits=6 rounding (0xBF35A000 vs 0xBF35A006, both round to -0.709473)
        var autoSmallFloatRefr = BuildMajorRecord("REFR", 0x00000901u, flags: UdrConstants.InitiallyDisabledFlag, subrecords:
        [
            BuildUInt32Subrecord("NAME", 0x00000801u),
            BuildXespSubrecord(UdrConstants.PlayerRefFormId, 0x01),
            BuildPlacedDataSubrecord(BitConverter.Int32BitsToSingle(unchecked((int)0xBF35A000)), 2f, UdrConstants.DefaultTemporaryUdrZ)
        ]);
        var xEditSmallFloatRefr = BuildMajorRecord("REFR", 0x00000901u, flags: UdrConstants.InitiallyDisabledFlag, subrecords:
        [
            BuildUInt32Subrecord("NAME", 0x00000801u),
            BuildXespSubrecord(UdrConstants.PlayerRefFormId, 0x01),
            BuildPlacedDataSubrecord(BitConverter.Int32BitsToSingle(unchecked((int)0xBF35A006)), 2f, UdrConstants.DefaultTemporaryUdrZ)
        ]);
        SemanticRecordDiffOracle.Compare(
            BuildSingleCellRefrPlugin(deletedRefr, "Fallout4.esm", 131),
            BuildSingleCellRefrPlugin(autoSmallFloatRefr, "Fallout4.esm", 131),
            BuildSingleCellRefrPlugin(xEditSmallFloatRefr, "Fallout4.esm", 131),
            TestPlugin,
            TargetGame.Fallout4).Passed.ShouldBeTrue();

        // 7. FO4 NPC_\PRKR sorted-array exact multiset permutation allowed; altered element MUST fail
        var prkrA = BuildSubrecord("PRKR", [0x01, 0x02, 0x03, 0x00, 0x01]);
        var prkrB = BuildSubrecord("PRKR", [0x04, 0x05, 0x06, 0x00, 0x02]);
        var prkrC = BuildSubrecord("PRKR", [0x04, 0x05, 0x06, 0x00, 0x03]);
        var npcAuto = BuildPlugin(
            BuildTes4(numRecords: 2, formVersion: 131, masters: ["Fallout4.esm"]),
            BuildTopLevelGrup("NPC_", BuildMajorRecord("NPC_", 0x00000805u, formVersion: 131, subrecords: [prkrA, prkrB])));
        var npcXEditPermuted = BuildPlugin(
            BuildTes4(numRecords: 2, formVersion: 131, masters: ["Fallout4.esm"]),
            BuildTopLevelGrup("NPC_", BuildMajorRecord("NPC_", 0x00000805u, formVersion: 131, subrecords: [prkrB, prkrA])));
        var npcXEditMutated = BuildPlugin(
            BuildTes4(numRecords: 2, formVersion: 131, masters: ["Fallout4.esm"]),
            BuildTopLevelGrup("NPC_", BuildMajorRecord("NPC_", 0x00000805u, formVersion: 131, subrecords: [prkrC, prkrA])));
        SemanticRecordDiffOracle.Compare(npcAuto, npcAuto, npcXEditPermuted, TestPlugin, TargetGame.Fallout4).Passed.ShouldBeTrue();
        SemanticRecordDiffOracle.Compare(npcAuto, npcAuto, npcXEditMutated, TestPlugin, TargetGame.Fallout4).Passed.ShouldBeFalse();
    }

    private static byte[] BuildPlugin(params byte[][] parts)
    {
        var result = new byte[parts.Sum(static p => p.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            Buffer.BlockCopy(part, 0, result, offset, part.Length);
            offset += part.Length;
        }

        return result;
    }
}
