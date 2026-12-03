using System.Buffers.Binary;
using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters.Udr;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Games.Fallout4;
using AutoQACNative.Games.Skyrim;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Headers;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Skyrim;
using Shouldly;
using Xunit;

namespace AutoQACNative.Parity.Tests.Fixtures;

/// <summary>
/// Proves AutoQACNative's real <see cref="ICleaningEngine"/> runs cleanly over every synthetic
/// fixture across both <see cref="TargetGame.SkyrimSE"/> and <see cref="TargetGame.Fallout4"/>
/// and actually triggers each fixture's intended ITM, UDR, NAVM, header, warning, propagation,
/// and fail-closed behaviors.
/// </summary>
public sealed class SyntheticFixtureBehaviorTests
{
    public static IEnumerable<object[]> BothGames()
    {
        yield return [TargetGame.SkyrimSE];
        yield return [TargetGame.Fallout4];
    }

    [Theory]
    [MemberData(nameof(BothGames))]
    public async Task AlreadyClean_ReportsAlreadyCleanWithZeroByteChanges(TargetGame game)
    {
        var (ws, report, originalBytes) = await RunFixtureAsync(game, "already-clean");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.AlreadyClean, result.ErrorMessage ?? "no error");
            result.ItmCount.ShouldBe(0);
            result.UdrCount.ShouldBe(0);
            result.DeletedNavmeshCount.ShouldBe(0);
            File.ReadAllBytes(ws.TargetPluginPath).ShouldBe(originalBytes);
        }
    }

    [Theory]
    [MemberData(nameof(BothGames))]
    public async Task TopLevelItmOverrideNew_RemovesItmAndPreservesOverridesAndNewRecords(TargetGame game)
    {
        var (ws, report, _) = await RunFixtureAsync(game, "top-level-itm-override-new");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
            result.ItmCount.ShouldBe(1);
            result.UdrCount.ShouldBe(0);

            var frame = ScanFile(ws.TargetPluginPath, game);
            frame.Records.Count.ShouldBe(3); // Modified WEAP + Modified ARMO + New MISC
            frame.Header.DeclaredMasters.Count.ShouldBe(1);
        }
    }

    [Theory]
    [MemberData(nameof(BothGames))]
    public async Task MultiMasterChain_RemovesOriginatingItmAndPreservesItpoAndRevertingOverride(TargetGame game)
    {
        var (ws, report, _) = await RunFixtureAsync(game, "multi-master-chain");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
            result.ItmCount.ShouldBe(1);

            var frame = ScanFile(ws.TargetPluginPath, game);
            frame.Records.Select(static r => r.Identity.FormId).ShouldBe([0x000802u, 0x000803u], ignoreOrder: true);
        }
    }

    [Theory]
    [MemberData(nameof(BothGames))]
    public async Task UdrAllSignaturesAndRules_RepairsAllTwelveRefsAndEmitsExpectedWarnings(TargetGame game)
    {
        var (ws, report, _) = await RunFixtureAsync(game, "udr-all-signatures-and-rules");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
            result.UdrCount.ShouldBe(12); // Temp REFR + Persistent REFR + MultiMaster REFR + 9 remaining signatures
            result.DeletedNavmeshCount.ShouldBe(1);
            result.Warnings.Count(static w => w.Category == CleaningWarningCategory.DeletedNavmesh).ShouldBe(1);
            result.Warnings.Count(static w => w.Category == CleaningWarningCategory.UnundeletableUdr).ShouldBe(2);

            if (game == TargetGame.SkyrimSE)
            {
                using var overlay = SkyrimMod.CreateFromBinaryOverlay(ws.TargetPluginPath, SkyrimRelease.SkyrimSE);
                var cell = overlay.Cells.Records.Single().SubBlocks.Single().Cells.Single();

                var repairedTemp = cell.Temporary.OfType<Mutagen.Bethesda.Skyrim.IPlacedObjectGetter>()
                    .Single(static r => r.FormKey.ID == 0x000901);
                repairedTemp.IsDeleted.ShouldBeFalse();
                repairedTemp.Placement!.Position.Z.ShouldBe(UdrConstants.DefaultTemporaryUdrZ);
                ((uint)repairedTemp.MajorRecordFlagsRaw & UdrConstants.InitiallyDisabledFlag).ShouldNotBe(0u);
                repairedTemp.TeleportDestination.ShouldBeNull();
                repairedTemp.EnableParent!.Reference.FormKey.ID.ShouldBe(UdrConstants.PlayerRefFormId);
                repairedTemp.EnableParent.Flags.ShouldBe(Mutagen.Bethesda.Skyrim.EnableParent.Flag.SetEnableStateToOppositeOfParent);
                repairedTemp.Scale.ShouldBe(1.25f);

                var repairedPersist = cell.Persistent.OfType<Mutagen.Bethesda.Skyrim.IPlacedObjectGetter>()
                    .Single(static r => r.FormKey.ID == 0x000902);
                repairedPersist.IsDeleted.ShouldBeFalse();
                repairedPersist.Placement!.Position.Z.ShouldBe(777.5f);
                ((uint)repairedPersist.MajorRecordFlagsRaw & UdrConstants.PersistentFlag).ShouldNotBe(0u);

                var repairedMulti = cell.Temporary.OfType<Mutagen.Bethesda.Skyrim.IPlacedObjectGetter>()
                    .Single(static r => r.FormKey.ID == 0x000903);
                repairedMulti.Scale.ShouldBe(2.25f);
                repairedMulti.Placement!.Position.X.ShouldBe(555f);
            }
            else
            {
                using var overlay = Fallout4Mod.CreateFromBinaryOverlay(ws.TargetPluginPath, Fallout4Release.Fallout4);
                var cell = overlay.Cells.Records.Single().SubBlocks.Single().Cells.Single();

                var repairedTemp = cell.Temporary.OfType<Mutagen.Bethesda.Fallout4.IPlacedObjectGetter>()
                    .Single(static r => r.FormKey.ID == 0x000901);
                repairedTemp.IsDeleted.ShouldBeFalse();
                repairedTemp.Position.Z.ShouldBe(UdrConstants.DefaultTemporaryUdrZ);
                ((uint)repairedTemp.MajorRecordFlagsRaw & UdrConstants.InitiallyDisabledFlag).ShouldNotBe(0u);
                repairedTemp.TeleportDestination.ShouldBeNull();
                repairedTemp.EnableParent!.Reference.FormKey.ID.ShouldBe(UdrConstants.PlayerRefFormId);
                repairedTemp.EnableParent.Flags.ShouldBe(Mutagen.Bethesda.Fallout4.EnableParent.Flag.SetEnableStateToOppositeOfParent);
                repairedTemp.Scale.ShouldBe(1.4f);

                var repairedPersist = cell.Persistent.OfType<Mutagen.Bethesda.Fallout4.IPlacedObjectGetter>()
                    .Single(static r => r.FormKey.ID == 0x000902);
                repairedPersist.IsDeleted.ShouldBeFalse();
                repairedPersist.Position.Z.ShouldBe(888.25f);
                ((uint)repairedPersist.MajorRecordFlagsRaw & UdrConstants.PersistentFlag).ShouldNotBe(0u);

                var repairedMulti = cell.Temporary.OfType<Mutagen.Bethesda.Fallout4.IPlacedObjectGetter>()
                    .Single(static r => r.FormKey.ID == 0x000903);
                repairedMulti.Scale.ShouldBe(2.5f);
                repairedMulti.Position.X.ShouldBe(555f);
            }
        }
    }

    [Theory]
    [MemberData(nameof(BothGames))]
    public async Task MultiPassConvergence_CascadesAcrossThreePassesAndPrunesEmptyGroups(TargetGame game)
    {
        var (ws, report, _) = await RunFixtureAsync(game, "multi-pass-convergence");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
            result.PassesExecuted.ShouldBe(3);
            result.EmptyGroupsRemoved.ShouldBeGreaterThan(0);

            // SSE: (REFR+CELL) + (REFR+ExtCELL+WRLD) + (INFO+DIAL) = 7 ITMs
            // FO4: (REFR+CELL) + (REFR+ExtCELL+WRLD) + (INFO+DIAL+QUST) = 8 ITMs
            result.ItmCount.ShouldBe(game == TargetGame.SkyrimSE ? 7 : 8);

            var frame = ScanFile(ws.TargetPluginPath, game);
            frame.Records.Count.ShouldBe(1);
            frame.Records[0].Identity.Signature.ShouldBe("MISC");
        }
    }

    [Theory]
    [MemberData(nameof(BothGames))]
    public async Task NestedCellWrldNavmNavi_ExercisesInccOfstXclwXlrlNavmNaviAndPartialForm(TargetGame game)
    {
        var (ws, report, _) = await RunFixtureAsync(game, "nested-cell-wrld-navm-navi");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");

            // Removed ITMs: InteriorXclwCell + PartialFormCell + XLRL-added REFR (cpBenignIfAdded)
            // + EdgeLinkNavm + ExtUncompItm + ExtCompItm = 6 ITMs!
            result.ItmCount.ShouldBe(6);

            var cleanedBytes = File.ReadAllBytes(ws.TargetPluginPath);
            var release = game == TargetGame.SkyrimSE ? GameRelease.SkyrimSE : GameRelease.Fallout4;
            var constants = GameConstants.Get(release);
            var headerFrame = new ModHeaderFrame(constants, cleanedBytes);
            var inccPin = headerFrame.EnumerateSubrecords().Single(static s => s.RecordType == new RecordType("INCC"));
            BinaryPrimitives.ReadUInt32LittleEndian(inccPin.Content).ShouldBe(1u);

            var frame = ScanFile(ws.TargetPluginPath, game);
            // NAVI MUST survive!
            frame.Records.ShouldContain(static r => r.Identity.Signature == "NAVI");
            // XLRL-added REFR (0x903) MUST be removed via cpBenignIfAdded; XLRL-removed REFR (0x906) MUST survive!
            frame.Records.ShouldNotContain(static r => r.Identity.Signature == "REFR" && r.Identity.FormId == 0x000903u);
            frame.Records.ShouldContain(static r => r.Identity.Signature == "REFR" && r.Identity.FormId == 0x000906u);
            // EdgeLinks-only NAVM MUST be removed!
            frame.Records.ShouldNotContain(static r => r.Identity.Signature == "NAVM");

            // Check WRLD\OFST: stripped on 0x910 (uncompressed) and 0x920 (compressed), preserved on 0x930 (untouched)!
            HasSubrecord(cleanedBytes, frame, 0x000910u, "WRLD", "OFST").ShouldBeFalse();
            HasSubrecord(cleanedBytes, frame, 0x000920u, "WRLD", "OFST").ShouldBeFalse();
            HasSubrecord(cleanedBytes, frame, 0x000930u, "WRLD", "OFST").ShouldBeTrue();
        }
    }

    [Theory]
    [MemberData(nameof(BothGames))]
    public async Task SemanticNormalizations_RemovesNormalizedItmsAndPreservesCaseSensitiveEdid(TargetGame game)
    {
        var (ws, report, _) = await RunFixtureAsync(game, "semantic-normalizations");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");

            // 8 ITMs: float ±0.0, angle 2π REFR, case-insensitive normal string, reordered subrecords WEAP,
            // sorted KWDA WEAP, compressed-only WEAP, compressed-only NPC_, VCS1/VCS2/FormVersion MISC.
            result.ItmCount.ShouldBe(8);

            var frame = ScanFile(ws.TargetPluginPath, game);
            // Case-sensitive EDID WEAP (0x804) and modified holding CELL (0x710) survive!
            frame.Records.Select(static r => r.Identity.FormId).ShouldContain(0x000804u);
            frame.Records.Select(static r => r.Identity.FormId).ShouldNotContain(0x000807u); // Compressed-only WEAP removed!
        }
    }

    [Theory]
    [MemberData(nameof(BothGames))]
    public async Task HeaderFlagsAndEslBounds_EnforcesMasterAndLightFlagsAcrossEsmEslAndLightEsp(TargetGame game)
    {
        var (ws, report, _) = await RunFixtureAsync(game, "header-flags-and-esl-bounds");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            report.CleanedCount.ShouldBe(3);

            foreach (var pluginName in ws.Definition.QueuePlugins)
            {
                var path = ws.GetDataFilePath(pluginName);
                var bytes = File.ReadAllBytes(path);
                var flags = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8, 4));

                if (pluginName.EndsWith(".esm", StringComparison.OrdinalIgnoreCase))
                {
                    (flags & RawBinaryFixtureHelpers.EsmFlag).ShouldNotBe(0u);
                    (flags & RawBinaryFixtureHelpers.EslFlag).ShouldBe(0u);
                }
                else if (pluginName.EndsWith(".esl", StringComparison.OrdinalIgnoreCase))
                {
                    (flags & RawBinaryFixtureHelpers.EsmFlag).ShouldNotBe(0u);
                    (flags & RawBinaryFixtureHelpers.EslFlag).ShouldNotBe(0u);
                }
                else
                {
                    (flags & RawBinaryFixtureHelpers.EsmFlag).ShouldBe(0u);
                    (flags & RawBinaryFixtureHelpers.EslFlag).ShouldNotBe(0u);
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(BothGames))]
    public async Task LocalizedStringsAndMapMarker_DetectsNonEnglishItmPreservesStringIdAndSkipsLocalizedMapMarkerUdr(TargetGame game)
    {
        var (ws, report, _) = await RunFixtureAsync(game, "localized-strings-and-mapmarker");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
            result.ItmCount.ShouldBe(1); // WEAP 0x01000801 (matching English & German despite different string ID 201 vs 101)
            result.UdrCount.ShouldBe(1); // Normal REFR 0x01000901 repaired
            result.Warnings.Count(static w => w.Category == CleaningWarningCategory.LocalizedMapMarkerSkipped).ShouldBe(1);

            var cleanedBytes = File.ReadAllBytes(ws.TargetPluginPath);
            var frame = ScanFile(ws.TargetPluginPath, game);

            // German-differing WEAP (0x000802) survived AND preserved its original .STRINGS ID 202 byte-for-byte!
            var keptWeap = frame.Records.Single(static r => r.Identity.Signature == "WEAP" && r.Identity.FormId == 0x000802u);
            var weapSlice = new byte[keptWeap.Length];
            Buffer.BlockCopy(cleanedBytes, checked((int)keptWeap.StartOffset), weapSlice, 0, checked((int)keptWeap.Length));
            var fullSub = RawBinaryFixtureHelpers.ParseRawSubrecords(weapSlice).Single(static s => s.Signature == "FULL");
            BinaryPrimitives.ReadUInt32LittleEndian(fullSub.RawBytes.AsSpan(6, 4)).ShouldBe(202u);
        }
    }

    [Theory]
    [MemberData(nameof(BothGames))]
    public async Task UnknownSubrecordAndCorruption_PreservesUnknownAndMalformedBodiesWithWarnings(TargetGame game)
    {
        var (ws, report, _) = await RunFixtureAsync(game, "unknown-subrecord-and-corruption");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
            result.ItmCount.ShouldBe(1);
            result.Warnings.Count(static w => w.Category == CleaningWarningCategory.UnknownSubrecordPreserved).ShouldBe(1);
            result.Warnings.Count(static w => w.Category == CleaningWarningCategory.RecordParseSkipped).ShouldBe(1);

            var frame = ScanFile(ws.TargetPluginPath, game);
            frame.Records.Select(static r => r.Identity.FormId).ShouldBe([0x000802u, 0x000803u], ignoreOrder: true);
        }
    }

    [Theory]
    [MemberData(nameof(BothGames))]
    public async Task StructuralCorruptionAbort_FailsClosedWithoutModifyingDiskBytes(TargetGame game)
    {
        var (ws, report, originalBytes) = await RunFixtureAsync(game, "structural-corruption-abort");
        using (ws)
        {
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Failed);
            result.ErrorMessage.ShouldNotBeNullOrWhiteSpace();
            File.ReadAllBytes(ws.TargetPluginPath).ShouldBe(originalBytes);
        }
    }

    [Theory]
    [MemberData(nameof(BothGames))]
    public async Task ChainedQueuePropagation_CleansMasterFirstAndPropagatesToDependent(TargetGame game)
    {
        var (ws, report, _) = await RunFixtureAsync(game, "chained-queue-propagation");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            report.CleanedCount.ShouldBe(2);

            // Engine topologically reorders [Dependent.esp, Master.esm] -> [Master.esm, Dependent.esp]
            var masterResult = report.Results[0];
            var dependentResult = report.Results[1];

            masterResult.Plugin.FileName.ShouldEndWith("QueueMaster.esm");
            masterResult.UdrCount.ShouldBe(1);
            masterResult.ItmCount.ShouldBe(2); // REFR (Pass 2) + CELL (Pass 3)

            dependentResult.Plugin.FileName.ShouldEndWith("QueueDependent.esp");
            dependentResult.ItmCount.ShouldBe(2); // Possible ONLY because cleaned Master.esm propagated!
        }
    }

    [Fact]
    public async Task SseDialInfoPnam_RemovesItmInfoAndPreservesUntouchedPnamChain()
    {
        var (ws, report, _) = await RunFixtureAsync(TargetGame.SkyrimSE, "sse-dial-info-pnam");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
            result.ItmCount.ShouldBe(1);

            var frame = ScanFile(ws.TargetPluginPath, TargetGame.SkyrimSE);
            frame.Records.Where(static r => r.Identity.Signature == "INFO")
                .Select(static r => r.Identity.FormId)
                .ShouldBe([0x000852u, 0x000853u]);
        }
    }

    [Fact]
    public async Task SseWrldRnamAndLegacySubrecords_RemovesRnamOnlyWrldAndPreservesBodtAndXptl()
    {
        var (ws, report, _) = await RunFixtureAsync(TargetGame.SkyrimSE, "sse-wrld-rnam-and-legacy-subrecords");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
            result.ItmCount.ShouldBe(2); // WEAP + RNAM-only WRLD

            var cleanedBytes = File.ReadAllBytes(ws.TargetPluginPath);
            var frame = ScanFile(ws.TargetPluginPath, TargetGame.SkyrimSE);
            frame.Records.ShouldNotContain(static r => r.Identity.Signature == "WRLD");
            HasSubrecord(cleanedBytes, frame, 0x000820u, "RACE", "BODT").ShouldBeTrue();
            HasSubrecord(cleanedBytes, frame, 0x000831u, "REFR", "XLOC").ShouldBeTrue();
            HasSubrecord(cleanedBytes, frame, 0x000831u, "REFR", "XPTL").ShouldBeTrue();
        }
    }

    [Fact]
    public async Task SseOnamEsmVsEsp_EmitsOnamOnEsmAndEslAndStripsOnamFromEsp()
    {
        var (ws, report, _) = await RunFixtureAsync(TargetGame.SkyrimSE, "sse-onam-esm-vs-esp");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            report.CleanedCount.ShouldBe(3);

            GetOnamFormIds(ws.GetDataFilePath("SseOnamMaster.esm"), GameRelease.SkyrimSE).ShouldBe([0x000901u]);
            GetOnamFormIds(ws.GetDataFilePath("SseOnamLight.esl"), GameRelease.SkyrimSE).ShouldBe([0x000901u]);
            GetOnamFormIds(ws.GetDataFilePath("SseOnamPlugin.esp"), GameRelease.SkyrimSE).ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task Fo4QustGroup10AndOrphan_CascadesNormalQuestAndPreservesOrphanedGroup10WithoutSyntheticQust()
    {
        var (ws, report, _) = await RunFixtureAsync(TargetGame.Fallout4, "fo4-qust-group10-and-orphan");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
            result.ItmCount.ShouldBe(3); // Normal DIAL + Normal QUST + Orphan ITM DIAL

            var frame = ScanFile(ws.TargetPluginPath, TargetGame.Fallout4);
            frame.Records.Count.ShouldBe(1);
            frame.Records[0].Identity.Signature.ShouldBe("DIAL");
            frame.Records[0].Identity.FormId.ShouldBe(0x000813u);
            frame.Records.ShouldNotContain(static r => r.Identity.Signature == "QUST");

            var orphanGroup = frame.Groups.Single(static g => g.GroupType == PluginGroupType.QuestChildren);
            orphanGroup.IsOrphanedQuestChildren.ShouldBeTrue();
        }
    }

    [Fact]
    public async Task Fo4OnamAlwaysOn_EmitsOnamForTemporaryRefrAcrossEsmEslAndEsp()
    {
        var (ws, report, _) = await RunFixtureAsync(TargetGame.Fallout4, "fo4-onam-always-on");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            report.CleanedCount.ShouldBe(3);

            // Temporary REFR 0x000901 included; Persistent REFR 0x000902 excluded!
            GetOnamFormIds(ws.GetDataFilePath("Fo4OnamMaster.esm"), GameRelease.Fallout4).ShouldBe([0x000901u]);
            GetOnamFormIds(ws.GetDataFilePath("Fo4OnamLight.esl"), GameRelease.Fallout4).ShouldBe([0x000901u]);
            GetOnamFormIds(ws.GetDataFilePath("Fo4OnamPlugin.esp"), GameRelease.Fallout4).ShouldBe([0x000901u]);
        }
    }

    [Fact]
    public async Task Fo4PrecombineNavmMhdt_PreservesModifiedPrecombineMnamMhdtAndRemovesReorderedSortedItms()
    {
        var (ws, report, _) = await RunFixtureAsync(TargetGame.Fallout4, "fo4-precombine-navm-mhdt");
        using (ws)
        {
            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
            result.ItmCount.ShouldBe(2); // Reordered XPRI/XCRI CELL (0x902) + Reordered NAVM\MNAM (0x903)

            var frame = ScanFile(ws.TargetPluginPath, TargetGame.Fallout4);
            var ids = frame.Records.Select(static r => r.Identity.FormId).ToHashSet();
            ids.ShouldContain(0x000901u); // Modified precombine CELL preserved
            ids.ShouldNotContain(0x000902u); // Reordered XPRI/XCRI CELL removed
            ids.ShouldNotContain(0x000903u); // Reordered NAVM\MNAM removed
            ids.ShouldContain(0x000904u); // Modified NAVM\MNAM preserved
            ids.ShouldContain(0x000910u); // Modified WRLD\MHDT preserved
        }
    }

    // -------------------------------------------------------------------------
    // Isolated DI Engine Execution Helpers
    // -------------------------------------------------------------------------
    private static async Task<(MaterializedFixtureWorkspace Workspace, CleaningRunReport Report, byte[] OriginalTargetBytes)> RunFixtureAsync(
        TargetGame game,
        string fixtureId)
    {
        var fixture = SyntheticFixtureCatalog.Get(game, fixtureId);
        var ws = fixture.Materialize();
        var originalBytes = File.ReadAllBytes(ws.TargetPluginPath);

        var appRoot = Path.Combine(ws.RootDirectory, "_app");
        var services = new ServiceCollection();
        services.AddSingleton<IAppPaths>(new IsolatedFixtureAppPaths(appRoot));
        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        services.AddAutoQACFallout4();

        await using var provider = services.BuildServiceProvider();
        var engine = provider.GetRequiredService<ICleaningEngine>();
        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = game,
                DataDirectory = ws.DataDirectory,
                PluginsTxtPath = ws.PluginsTxtPath,
                Plugins = fixture.QueuePlugins.Select(PluginKey.Parse).ToArray(),
                Mode = CleaningMode.LiveClean,
                CreateBackup = false
            },
            cancellationToken: TestContext.Current.CancellationToken);

        return (ws, report, originalBytes);
    }

    private static PluginFrameIndex ScanFile(string filePath, TargetGame game)
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        services.AddAutoQACFallout4();
        using var provider = services.BuildServiceProvider();
        var scanner = provider.GetRequiredService<IPluginFrameScanner>();
        return scanner.ScanFile(filePath, PluginKey.Parse(Path.GetFileName(filePath)), game, TestContext.Current.CancellationToken);
    }

    private static bool HasSubrecord(byte[] pluginBytes, PluginFrameIndex frame, uint formId, string recordSig, string subrecordSig)
    {
        var rec = frame.Records.Single(r => r.Identity.FormId == formId && r.Identity.Signature == recordSig);
        var raw = new byte[rec.Length];
        Buffer.BlockCopy(pluginBytes, checked((int)rec.StartOffset), raw, 0, checked((int)rec.Length));
        var decompressed = RawBinaryFixtureHelpers.DecompressMajorRecordBytes(raw);
        return RawBinaryFixtureHelpers.ParseRawSubrecords(decompressed).Any(s => s.Signature == subrecordSig);
    }

    private static uint[] GetOnamFormIds(string pluginPath, GameRelease release)
    {
        var bytes = File.ReadAllBytes(pluginPath);
        var header = new ModHeaderFrame(GameConstants.Get(release), bytes);
        var ids = new List<uint>();
        foreach (var sub in header.EnumerateSubrecords())
        {
            if (sub.RecordType == new RecordType("ONAM"))
            {
                for (var offset = 0; offset + 4 <= sub.Content.Length; offset += 4)
                {
                    ids.Add(BinaryPrimitives.ReadUInt32LittleEndian(sub.Content.Slice(offset, 4)));
                }
            }
        }

        return ids.ToArray();
    }

    private sealed class IsolatedFixtureAppPaths(string root) : IAppPaths
    {
        public string AppBaseDirectory { get; } = AppContext.BaseDirectory;
        public string AppConfigRoot { get; } = Path.Combine(root, "config");
        public AppConfigRootSource ConfigRootSource => AppConfigRootSource.CliArgument;
        public bool IsPortable => false;
        public string SettingsFilePath => Path.Combine(AppConfigRoot, "settings.json");
        public string SkipListFilePath => Path.Combine(AppConfigRoot, "skiplist.json");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string ReportsDirectory => Path.Combine(root, "reports");
        public string BackupsDirectory => Path.Combine(root, "backups");
        public string LootCacheDirectory => Path.Combine(root, "loot");
        public string TempRunsRootDirectory => Path.Combine(root, "runs");

        public string GetBundledAssetPath(string relativePath) => Path.Combine(AppBaseDirectory, relativePath);
        public string GetTargetGameReportsDirectory(TargetGame game) => Path.Combine(ReportsDirectory, game.ToString());
        public string GetTargetGameBackupsDirectory(TargetGame game) => Path.Combine(BackupsDirectory, game.ToString());
        public string GetRunSpillDirectory(int processId, string runId) => Path.Combine(TempRunsRootDirectory, $"{processId}_{runId}");
    }
}
