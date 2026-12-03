using System.Buffers.Binary;
using System.Drawing;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using AutoQACNative.Core.Adapters.SemanticComparison;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Strings;
using Noggog;

namespace AutoQACNative.Games.Fallout4.SemanticRules;

/// <summary>
/// Audited TES5Edit QAC (<c>gmFO4</c>) semantic ITM rules for Part B.7 (custom <c>ctToSortKey</c>
/// callbacks, <c>AddOverlay</c> hooks, lossy 2-decimal <c>wbDiv</c>/<c>wbDivF</c> quantization,
/// active <c>SetAfterLoad</c> in-memory normalizations, and all 44 <c>SetOptionalFrom</c>
/// <c>esOptionalAndMissing</c> structs) and Part B.8 (empty <c>DUAL</c> stub guard, all 5
/// unremapped <c>&lt;ByteArray&gt;</c> FormIDs, structured/float/masked <c>&lt;ByteArray&gt;</c>
/// decoders, GRUP child exclusions, and all 15 confirmed Mutagen <c>0.54.4</c>
/// <c>Mutagen.Bethesda.Fallout4</c> schema/parser workarounds).
/// </summary>
internal static class Fallout4NormalizationAndWorkaroundRules
{
    /// <summary>
    /// Lossy <c>wbDiv(1000, 2)</c> quantization parameters for <c>NPC_.ACBS\Level Mult</c>.
    /// </summary>
    private static readonly SemanticDivRule LevelMultDivRule = new(Divisor: 1000.0, Precision: 2);

    /// <summary>
    /// Corrupted sentinel string produced by Mutagen 0.54.4 <c>ObjectTemplate.cs:91</c>
    /// (<c>data.Slice(12, 4).ToString()</c>).
    /// </summary>
    internal const string MutagenCorruptedStringPropertySentinel = "System.ReadOnlySpan<Byte>[4]";

    private const uint CompressedMajorRecordFlag = 0x0004_0000u;
    private const int Fallout4MajorRecordHeaderLength = 24;

    private static readonly uint SigDnam = MakeSignature('D', 'N', 'A', 'M');
    private static readonly uint SigData = MakeSignature('D', 'A', 'T', 'A');
    private static readonly uint SigObts = MakeSignature('O', 'B', 'T', 'S');
    private static readonly uint SigIdlt = MakeSignature('I', 'D', 'L', 'T');
    private static readonly uint SigTnam = MakeSignature('T', 'N', 'A', 'M');
    private static readonly uint SigXprm = MakeSignature('X', 'P', 'R', 'M');
    private static readonly uint SigQnam = MakeSignature('Q', 'N', 'A', 'M');
    private static readonly uint SigAidt = MakeSignature('A', 'I', 'D', 'T');
    private static readonly uint SigXxxx = MakeSignature('X', 'X', 'X', 'X');

    /// <summary>
    /// Registers all audited Part B.7 and Part B.8 rules into <paramref name="builder"/>.
    /// </summary>
    public static void Register(SemanticRuleRegistryBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        RegisterCustomSortKeyAndOverlayRules(builder);
        RegisterLossyDivQuantizationRules(builder);
        RegisterAfterLoadNormalizationRules(builder);
        RegisterOptionalAndMissingRules(builder);
        RegisterByteArraySpecialHandlingRules(builder);
        RegisterMutagenWorkaroundRules(builder);
    }

    // =========================================================================
    // Part B.7.1: Custom ctToSortKey Callbacks & AddOverlay Hooks (8 semantic-altering)
    // =========================================================================

    private static void RegisterCustomSortKeyAndOverlayRules(SemanticRuleRegistryBuilder builder)
    {
        // B.7.1 #1 (wbConditionQuestOverlay, FO4:1007-1042, 5109, .AddOverlay on CTDA ptQuest {43})
        // AND B.7.1 #6 (wbConditionStringToStr, Common:3596-3615, FO4:5066, ptString {4} -> '0'):
        // Composes cleanly with @rules-floats's IgnoreWhen on ParameterOne*/Two* and handles both
        // standalone and merged registries.
        builder.ForRecord<IFunctionConditionDataGetter>(r => r
            .CustomKey(static x => x.ParameterOneRecord, ExtractConditionParamOneRecordKey)
            .CustomKey(static x => x.ParameterTwoRecord, ExtractConditionParamTwoRecordKey)
            .CustomKey(static x => x.ParameterOneNumber, ExtractConditionParamOneNumberKey)
            .CustomKey(static x => x.ParameterTwoNumber, ExtractConditionParamTwoNumberKey));

        // B.7.1 #2 (wbEdgeToStr, Common:3708-3808, FO4:4328-4330),
        // B.7.1 #3 (wbVertexToStr, Common:4490-4563, FO4:4325-4327),
        // AND Mutagen 0.54.4 Workaround #9 (NavmeshTriangle.Vertices signed P3Int16 -> ushort):
        // Compare NVNM.Triangles by dereferencing Vertices[(ushort)v] into normalized P3Float keys
        // and resolving external edges (Flags & (1 << edge) != 0) through NVNM.EdgeLinks into
        // (EdgeLink.Mesh.FormKey, EdgeLink.TriangleIndex).
        builder.ForRecord<INavmeshGeometryGetter>(r => r
            .CustomKey(static x => x.Triangles, ExtractNavmeshTrianglesKey));

        // B.7.1 #4 (wbPackagePSDTMonthValueToStr, Common:4609-4626, FO4:10495-10498):
        // FormVersion >= 122 decrements ScheduleMonth by 1 in ctToSortKey so v<122 month m
        // compares equal to v>=122 month m+1.
        builder.ForRecord<IPackageGetter>(r => r
            .CustomKey(static x => x.ScheduleMonth, ExtractNormalizedPackageMonthKey));

        // B.7.1 #5 (wbClmtTime, Common:3546-3556, FO4:6061)
        // AND Mutagen 0.54.4 Workaround #14 (Climate.cs:36-55 raw byte 144 -> 00:00 vs xEdit 00:10):
        // Uses raw TNAM bytes from ValidationSlice when available for exact modulo-143 fold;
        // falls back to TimeOnly folding for in-memory records.
        builder.ForRecord<IClimateGetter>(r => r
            .CustomKey(static x => x.SunriseBegin, static (c, t, ctx) => ExtractClimateTimeKey(c, t, slotOffset: 0, ctx))
            .CustomKey(static x => x.SunriseEnd, static (c, t, ctx) => ExtractClimateTimeKey(c, t, slotOffset: 1, ctx))
            .CustomKey(static x => x.SunsetBegin, static (c, t, ctx) => ExtractClimateTimeKey(c, t, slotOffset: 2, ctx))
            .CustomKey(static x => x.SunsetEnd, static (c, t, ctx) => ExtractClimateTimeKey(c, t, slotOffset: 3, ctx)));

        // B.7.1 #7 (wbVTXTPosition, Common:4580-4598, 9077-9085)
        // AND B.8.4 Bucket 2 #6 (LAND.VTXT raw <ByteArray> in Mutagen FO4):
        // Parse 8-byte structs [u16 Position, wbUnused(2), f32 Opacity], ignore bytes [2..3],
        // format Position via wbVTXTPosition ((pos/17, pos%17)), normalize Opacity float,
        // and multiset-sort by Position.
        builder.ForRecord<IAlphaLayerGetter>(r => r
            .CustomKey(static x => x.AlphaLayerData, ExtractLandscapeVtxtKey));

        // B.7.1 #8 (wbFileHashCallback / wbFolderHashCallback on wbModelInfo):
        // FormVersion-gated cpIgnore (<38) / cpNormal (38..39) / cpBenign (>=40) handled in visibility rules.
    }

    // =========================================================================
    // Part B.7.2: Lossy 2-Decimal wbDiv / wbDivF Quantization (gmFO4)
    // =========================================================================

    private static void RegisterLossyDivQuantizationRules(SemanticRuleRegistryBuilder builder)
    {
        // B.7.2 #1: INFO.ENAM\Reset Hours (FO4:9660, itU16 wbDivF(2730.625, 2) — LOSSY!)
        builder.ForRecord<IDialogResponseFlagsGetter>(r => r
            .DivQuantized(static x => x.ResetHours, divisor: 2730.625, precision: 2));

        // B.7.2 #2 + B.7.3 #5: NPC_.ACBS\Level Mult (FO4:10273-10274, itU16 wbDiv(1000, 2) — LOSSY!)
        // + wbACBSLevelMultAfterLoad (Common:897-910) clamps raw u16 to [100, 10000] ([0.10f, 10.00f]).
        builder.ForRecord<IPcLevelMultGetter>(r => r
            .DivQuantized(static x => x.LevelMult, divisor: 1000.0, precision: 2)
            .CustomKey(static x => x.LevelMult, ExtractClampedQuantizedLevelMultKey));

        // Note: The remaining 9 active wbDiv fields in gmFO4 (ASPC.WNAM, MUSC.PNAM, SNDR.BNAM,
        // SNCT.VNAM/UNAM, SOPM.VNAM [Workaround #8 UShort vs itS16 — bit-identical], REVB.DATA
        // DecayHfRatio, NPC_.TEND.Value, PACK.PSDT.ScheduleDurationInMinutes) are bijective/lossless.
    }

    // =========================================================================
    // Part B.7.3: Active SetAfterLoad Hooks in gmFO4 (12 active normalizations)
    // =========================================================================

    private static void RegisterAfterLoadNormalizationRules(SemanticRuleRegistryBuilder builder)
    {
        // B.7.3 #1: NPC_ (wbNPCAfterLoad -> wbCheckMorphKeyOrder, FO4:1943-2020, 10426)
        // Reorders override MSDK/MSDV in lockstep to match master's key order when key sets align.
        builder.ForRecord<INpcGetter>(r => r
            .CustomKey(static x => x.Morphs, ExtractCanonicalNpcMorphsKey));

        // B.7.3 #2: REFR ONLY (wbREFRAfterLoad, FO4:2022-2039, 11805) — NOT ACHR!
        // Masks hidden wbUnused(3) bytes (& 0xFF, composing with FlagMask(0xFF) in float/unused rules)
        // and normalizes LockLevel.Unlocked (0) -> LockLevel.Novice (1) ONLY when ContainingRecord is REFR.
        builder.ForRecord<ILockDataGetter>(r => r
            .CustomKey(static x => x.Level, ExtractNormalizedLockLevelKey));

        // B.7.3 #3: LVLN & LVLI (wbLLEAfterLoad, FO4:2201-2236, 9944, 9968)
        // When owning record has FormVersion < 69, zeroes LVLO.ChanceNone on every entry.
        builder.ForRecord<ILeveledNpcEntryDataGetter>(r => r
            .CustomKey(static x => x.ChanceNone, ExtractLeveledListEntryChanceNoneKey));
        builder.ForRecord<ILeveledItemEntryDataGetter>(r => r
            .CustomKey(static x => x.ChanceNone, ExtractLeveledListEntryChanceNoneKey));

        // B.7.3 #4 + B.8.4 Bucket 4 #12: SCEN.VNAM (wbSCENBehaviorEnumAfterLoad, FO4:2987-2995, 9054, 9056)
        // Clamps Player Dialogue (u32 @ +8) and Observe Combat (u32 @ +12) > 3 down to 3.
        builder.ForRecord<ISceneGetter>(r => r
            .CustomKey(static x => x.VNAM, ExtractSceneBehaviorSettingsKey));

        // B.7.3 #5: NPC_.ACBS.LevelMult (wbACBSLevelMultAfterLoad) — registered in RegisterLossyDivQuantizationRules.

        // B.7.3 #6: PACK.PSDT.Date (wbPACKDateAfterLoad, Common:1109-1138, FO4:10501)
        // Clamps ScheduleDate to [0, maxDayForMonth] accounting for FormVersion < 122 month shift.
        builder.ForRecord<IPackageGetter>(r => r
            .CustomKey(static x => x.ScheduleDate, ExtractClampedPackageDateKey));

        // B.7.3 #7: PACK.CNAM Bool (wbPACKDataBoolAfterLoad, Common:1140-1151, FO4:10526)
        // Mutagen IPackageDataBoolGetter.Data is CLR bool (already normalizes non-zero to true).

        // B.7.3 #8: PERK.DATA.NumRanks (wbPERKNumRanksAfterLoad, Common:1153-1165, FO4:7533)
        // Normalizes NumRanks == 0 to 1.
        builder.ForRecord<IPerkGetter>(r => r
            .CustomKey(static x => x.NumRanks, ExtractNormalizedPerkNumRanksKey));

        // B.7.3 #9: MESG.TNAM (wbMESGAfterLoad, Common:1053-1069, FO4:8141)
        // Deletes DisplayTime when MessageBox flag is set (uses IgnoreWhen to compose with visibility DontShowWhen).
        builder.ForRecord<IMessageGetter>(r => r
            .IgnoreWhen(static x => x.DisplayTime, static x => x.Flags.HasFlag(Message.Flag.MessageBox)));

        // B.7.3 #10: DOBJ.DNAM (wbDOBJObjectsAfterLoad, Common:925-948, FO4:8562)
        // Drops entries whose Use == 0 while preserving SortedArray & cpNormalIgnoreEmpty.
        builder.ForRecord<IDefaultObjectUseGetter>(r => r
            .DontShowWhen(static x => x.Use, static x => x.Use.TypeInt == 0)
            .DontShowWhen(static x => x.Object, static x => x.Use.TypeInt == 0));

        // B.7.3 #11: NAVI.NVMI (wbNAVINavmeshInfosAfterLoad, Common:1071-1107, FO4:7253)
        // Filters out NVMI entries whose NavigationMesh does not resolve to an existing NAVM in ScopedLinkCache,
        // while preserving B.1 #39-#42 sortedness on MapInfos, MergedTo, PreferredMerges, and LinkedDoors.
        builder.ForRecord<INavigationMeshInfoMapGetter>(r => r
            .CustomKey(static x => x.MapInfos, ExtractFilteredSortedNavigationMapInfosKey));

        // B.7.3 #12: REGN.RPLD (wbRPLDAfterLoad, Common:1225-1255, 9492)
        // Canonicalizes polygon vertex order: reverses RegionPointListData when first.X > last.X
        // (or first.X == last.X && first.Y > last.Y).
        builder.ForRecord<IRegionAreaGetter>(r => r
            .CustomKey(static x => x.RegionPointListData, ExtractCanonicalRegionPointsKey));

        // B.7.3 #13: WRLD (wbWorldAfterLoad -> wbWorldAfterSet, Common:1312-1343, 1681-1756, FO4:13114)
        // Uses IgnoreWhen (composing cleanly with visibility DontShowWhen) to prune parent-inherited subrecords
        // when Parent.Worldspace is assigned and corresponding Parent.Flags bit is set.
        builder.ForRecord<IWorldspaceGetter>(r => r
            .IgnoreWhen(static x => x.LandDefaults, static x => HasParentFlag(x, WorldspaceParent.Flag.UseLandData))
            .IgnoreWhen(static x => x.LodWater, static x => HasParentFlag(x, WorldspaceParent.Flag.UseLodData))
            .IgnoreWhen(static x => x.LodWaterHeight, static x => HasParentFlag(x, WorldspaceParent.Flag.UseLodData))
            .IgnoreWhen(static x => x.MapImage, static x => HasParentFlag(x, WorldspaceParent.Flag.UseMapData))
            .IgnoreWhen(static x => x.MapData, static x => HasParentFlag(x, WorldspaceParent.Flag.UseMapData))
            .IgnoreWhen(static x => x.Water, static x => HasParentFlag(x, WorldspaceParent.Flag.UseWaterData))
            .IgnoreWhen(static x => x.Climate, static x => HasParentFlag(x, WorldspaceParent.Flag.UseClimateData)));

        // B.7.3 #14: WRLD.RNAM (wbLargeRefsRNAMAfterLoad) is unconditionally cpIgnore + wbNeverShow.
        // Verified NO-OP / unattached AfterLoad functions (intentionally NOT implemented):
        // wbARMOAfterLoad, wbARMAAfterLoad, wbEFITAfterLoad, unattached wbWEAPAfterLoad & wbCELLAfterLoad.
    }

    // =========================================================================
    // Part B.7.4: SetOptionalFrom (esOptionalAndMissing — All 44 Active Structs)
    // =========================================================================

    private static void RegisterOptionalAndMissingRules(SemanticRuleRegistryBuilder builder)
    {
        // Common (4): wbAmbientColors x2 (from 1), wbCellGrid (from 2), wbLeveledListEntry (from 3)
        builder.ForRecord<IAmbientColorsGetter>(r => r
            .OptionalAndMissing(static x => x.DirectionalXMinus)
            .OptionalAndMissing(static x => x.DirectionalYPlus)
            .OptionalAndMissing(static x => x.DirectionalYMinus)
            .OptionalAndMissing(static x => x.DirectionalZPlus)
            .OptionalAndMissing(static x => x.DirectionalZMinus)
            .OptionalAndMissing(static x => x.Specular)
            .OptionalAndMissing(static x => x.Scale));

        builder.ForRecord<ICellGridGetter>(r => r
            .OptionalAndMissing(static x => x.Flags));

        builder.ForRecord<ILeveledItemEntryDataGetter>(r => r
            .OptionalAndMissing(static x => x.Count)
            .OptionalAndMissing(static x => x.ChanceNone));
        builder.ForRecord<ILeveledNpcEntryDataGetter>(r => r
            .OptionalAndMissing(static x => x.Count)
            .OptionalAndMissing(static x => x.ChanceNone));

        // FO4 (40): XPWR (APlacedTrap/ACHR/REFR, from 1), XLKR (APlacedTrap/ACHR/REFR, from 1),
        // fragmented VMADs (INFO/PACK/PERK/QUST/SCEN, from 3), wbPLDT/wbPLVD (LocationTargetRadius, from 3),
        // XLOC (ACHR/REFR, from 4), wbSNAMMarkerParams (FURN/TERM, from 4), ACTI.RADR (from 4),
        // AMMO.DATA (from 1), CELL.XCLL (from 11), SPGD.DATA (from 10), CSTY.CSME (from 9),
        // CSTY.CSLR (from 3), ENCH.ENIT (from 8), FACT.DATA (from 1), FACT.CRVA (from 7),
        // FURN.WBDT (from 1), EXPL.DATA (from 13), IMGS.DNAM (from 5), CAMS.DATA (from 9),
        // LGTM.DATA (from 15), LIGH.DATA (from 10), COBJ.INTV (from 1), NPC_.TEND (from 1),
        // RACE.PHWT (from 1), REFR.XBSD (from 3), REFR.XLIG (from 4), SOUN.REPT (from 2),
        // STAT.DNAM (from 2), TRNS.DATA (from 2), WATR.DNAM (from 4).
        builder.ForRecord<IWaterReflectionGetter>(r => r
            .OptionalAndMissing(static x => x.Type));

        builder.ForRecord<ILinkedReferencesGetter>(r => r
            .OptionalAndMissing(static x => x.Reference));

        builder.ForRecord<IDialogResponsesAdapterGetter>(r => r
            .OptionalAndMissing(static x => x.ScriptFragments));
        builder.ForRecord<IPackageAdapterGetter>(r => r
            .OptionalAndMissing(static x => x.ScriptFragments));
        builder.ForRecord<IPerkAdapterGetter>(r => r
            .OptionalAndMissing(static x => x.ScriptFragments));
        builder.ForRecord<IQuestAdapterGetter>(r => r
            .OptionalAndMissing(static x => x.ExtraBindDataVersion)
            .OptionalAndMissing(static x => x.Script)
            .OptionalAndMissing(static x => x.Fragments)
            .OptionalAndMissing(static x => x.Aliases));
        builder.ForRecord<ISceneAdapterGetter>(r => r
            .OptionalAndMissing(static x => x.ScriptFragments));

        builder.ForRecord<ILocationTargetRadiusGetter>(r => r
            .OptionalAndMissing(static x => x.CollectionIndex));

        builder.ForRecord<ILockDataGetter>(r => r
            .OptionalAndMissing(static x => x.Flags)
            .OptionalAndMissing(static x => x.Unused));

        builder.ForRecord<IFurnitureMarkerParametersGetter>(r => r
            .OptionalAndMissing(static x => x.Keyword)
            .OptionalAndMissing(static x => x.EntryTypes)
            .OptionalAndMissing(static x => x.Unknown));

        builder.ForRecord<IRadioReceiverGetter>(r => r
            .OptionalAndMissing(static x => x.NoSignalStatic));

        builder.ForRecord<IAmmunitionGetter>(r => r
            .OptionalAndMissing(static x => x.Weight));

        builder.ForRecord<ICellLightingGetter>(r => r
            .OptionalAndMissing(static x => x.FogFarColor)
            .OptionalAndMissing(static x => x.FogMax)
            .OptionalAndMissing(static x => x.LightFadeBegin)
            .OptionalAndMissing(static x => x.LightFadeEnd)
            .OptionalAndMissing(static x => x.Inherits)
            .OptionalAndMissing(static x => x.NearHeightMid)
            .OptionalAndMissing(static x => x.NearHeightRange)
            .OptionalAndMissing(static x => x.ForColorHighNear)
            .OptionalAndMissing(static x => x.ForColorHighFar)
            .OptionalAndMissing(static x => x.HighDensityScale)
            .OptionalAndMissing(static x => x.FogNearScale)
            .OptionalAndMissing(static x => x.FogFarScale)
            .OptionalAndMissing(static x => x.FogHighNearScale)
            .OptionalAndMissing(static x => x.FogHighFarScale)
            .OptionalAndMissing(static x => x.FarHeightMid)
            .OptionalAndMissing(static x => x.FarHeightRange));

        builder.ForRecord<IShaderParticleGeometryGetter>(r => r
            .OptionalAndMissing(static x => x.BoxSize)
            .OptionalAndMissing(static x => x.ParticleDensity));

        builder.ForRecord<ICombatStyleGetter>(r => r
            .OptionalAndMissing(static x => x.MeleeAttackWhenStaggeredMult)
            .OptionalAndMissing(static x => x.LongRangeWaitMult)
            .OptionalAndMissing(static x => x.LongRangeRangeMult));

        builder.ForRecord<IObjectEffectGetter>(r => r
            .OptionalAndMissing(static x => x.WornRestrictions));

        builder.ForRecord<IFactionGetter>(r => r
            .OptionalAndMissing(static x => x.Flags));

        builder.ForRecord<ICrimeValuesGetter>(r => r
            .OptionalAndMissing(static x => x.StealMult)
            .OptionalAndMissing(static x => x.Escape)
            .OptionalAndMissing(static x => x.WerewolfUnused));

        builder.ForRecord<IExplosionGetter>(r => r
            .OptionalAndMissing(static x => x.SoundLevel)
            .OptionalAndMissing(static x => x.PlacedObjectAutoFadeDelay)
            .OptionalAndMissing(static x => x.Stagger)
            .OptionalAndMissing(static x => x.SpawnPosition)
            .OptionalAndMissing(static x => x.SpawnSpreadDegrees)
            .OptionalAndMissing(static x => x.SpawnCount));

        builder.ForRecord<IImageSpaceGetter>(r => r
            .OptionalAndMissing(static x => x.DepthOfFieldVignetteRadius)
            .OptionalAndMissing(static x => x.DepthOfFieldVignetteStrength));

        builder.ForRecord<ICameraShotGetter>(r => r
            .OptionalAndMissing(static x => x.LocationSpring)
            .OptionalAndMissing(static x => x.TargetSpring)
            .OptionalAndMissing(static x => x.RotationOffset));

        builder.ForRecord<ILightingTemplateGetter>(r => r
            .OptionalAndMissing(static x => x.NearHeightMid)
            .OptionalAndMissing(static x => x.NearHeightRange)
            .OptionalAndMissing(static x => x.FogColorHighNear)
            .OptionalAndMissing(static x => x.FogColorHighFar)
            .OptionalAndMissing(static x => x.HighDensityScale)
            .OptionalAndMissing(static x => x.FogNearScale)
            .OptionalAndMissing(static x => x.FogFarScale)
            .OptionalAndMissing(static x => x.FogHighNearScale)
            .OptionalAndMissing(static x => x.FogHighFarScale)
            .OptionalAndMissing(static x => x.FogHeightMid)
            .OptionalAndMissing(static x => x.FogHeightRange));

        builder.ForRecord<ILightGetter>(r => r
            .OptionalAndMissing(static x => x.Exponent)
            .OptionalAndMissing(static x => x.GodRaysNearClip)
            .OptionalAndMissing(static x => x.Value)
            .OptionalAndMissing(static x => x.Weight));

        builder.ForRecord<IConstructibleCreatedObjectCountGetter>(r => r
            .OptionalAndMissing(static x => x.Priority));

        builder.ForRecord<INpcFaceTintingLayerGetter>(r => r
            .OptionalAndMissing(static x => x.Color)
            .OptionalAndMissing(static x => x.TemplateColorIndex));

        builder.ForRecord<IFaceFxPhonemesGetter>(r => r
            .OptionalAndMissing(static x => x.BigAah_LipDST)
            .OptionalAndMissing(static x => x.BMP_LipEee)
            .OptionalAndMissing(static x => x.ChJSh_LipFV)
            .OptionalAndMissing(static x => x.DST_LipK)
            .OptionalAndMissing(static x => x.Eee_LipL)
            .OptionalAndMissing(static x => x.Eh_LipR)
            .OptionalAndMissing(static x => x.FV_LipTh)
            .OptionalAndMissing(static x => x.I)
            .OptionalAndMissing(static x => x.K)
            .OptionalAndMissing(static x => x.N)
            .OptionalAndMissing(static x => x.Oh)
            .OptionalAndMissing(static x => x.OohQ)
            .OptionalAndMissing(static x => x.R)
            .OptionalAndMissing(static x => x.Th)
            .OptionalAndMissing(static x => x.W)
            .OptionalAndMissing(static x => x.Unknowns));

        builder.ForRecord<IPlacedObjectSplineGetter>(r => r
            .OptionalAndMissing(static x => x.IsWindDetachedEnd));

        builder.ForRecord<IPlacedObjectLightingGetter>(r => r
            .OptionalAndMissing(static x => x.NearClip)
            .OptionalAndMissing(static x => x.VolumetricIntensity));

        builder.ForRecord<ISoundRepeatGetter>(r => r
            .OptionalAndMissing(static x => x.Stackable));

        builder.ForRecord<IStaticGetter>(r => r
            .OptionalAndMissing(static x => x.LeafAmplitude)
            .OptionalAndMissing(static x => x.LeafFrequency));

        builder.ForRecord<ITransformGetter>(r => r
            .OptionalAndMissing(static x => x.ZoomMin)
            .OptionalAndMissing(static x => x.ZoomMax));

        builder.ForRecord<IWaterGetter>(r => r
            .OptionalAndMissing(static x => x.SiltAmount)
            .OptionalAndMissing(static x => x.SiltLightColor)
            .OptionalAndMissing(static x => x.SiltDarkColor)
            .OptionalAndMissing(static x => x.ScreenSpaceReflections));
    }

    // =========================================================================
    // Part B.8.4: All 5 Unremapped <ByteArray> FormIDs + Masked/Float <ByteArray>s
    // =========================================================================

    private static void RegisterByteArraySpecialHandlingRules(SemanticRuleRegistryBuilder builder)
    {
        // Bucket 1 — CRITICAL: All 5 <ByteArray>s containing unremapped FormIDs!
        // #1: NAVI.NVSI (FO4:7268) — SORTED wbArrayS of u32 NAVM FormIDs.
        builder.ForRecord<INavigationMeshInfoMapGetter>(r => r
            .FormIdByteArray(static x => x.NVSI, isSorted: true));

        // #2: REFR.XORD (FO4:11422) — 4x u32 REFR FormIDs (unsorted).
        builder.ForRecord<IPlacedObjectGetter>(r => r
            .FormIdByteArray(static x => x.XORD, isSorted: false));

        // #3: RFGP.PNAM (FO4:12523) — 1x u32 PKIN FormID (unsorted).
        builder.ForRecord<IReferenceGroupGetter>(r => r
            .FormIdByteArray(static x => x.PNAM, isSorted: false));

        // #4: SCEN.STSC (FO4:9005) — 1x u32 DIAL/NULL FormID (unsorted).
        builder.ForRecord<ISceneActionGetter>(r => r
            .FormIdByteArray(static x => x.STSC, isSorted: false));

        // #5: PACK.TPIC (FO4:10534) — 1x u32 DIAL FormID (unsorted).
        builder.ForRecord<IPackageDataTopicGetter>(r => r
            .FormIdByteArray(static x => x.TPIC, isSorted: false));

        // Bucket 2 (#6): IAlphaLayerGetter.AlphaLayerData (LAND.VTXT) — registered in RegisterCustomSortKeyAndOverlayRules.
        // Bucket 3 (#7-#10): FLOR.PNAM, FURN.PNAM, TERM.PNAM (owned by float/unused rules);
        // LGTM.Unused is exact 'Unused' (ndUnused=True -> ignored by float/unused rules, FO4:8579).

        // Bucket 4 (#11): LAND.DATA (FO4:9787, Common:8325 wbLandFlags aUnknownIsUnused = True -> u32 & 0xFF).
        // (Bucket 4 #12 SCEN.VNAM is registered in RegisterAfterLoadNormalizationRules.)
        builder.ForRecord<ILandscapeGetter>(r => r
            .CustomKey(static x => x.DATA, ExtractLandscapeDataFlagsKey));

        // Bucket 5: Live <ByteArray>s containing IEEE-754 wbFloats (need -0.0 / subnormal / rounding normalization).
        // (IPlacedObjectSplineGetter.Unknown is wbUnused(0) at FO4:11536; IMorphPresetGetter.UnknownMPPF is itU8 bool at FO4:3076.)
        builder.ForRecord<IPlacedObjectGetter>(r => r
            .CustomKey(static x => x.XCVR, ExtractFloatByteArrayKey)
            .CustomKey(static x => x.XCVL, ExtractFloatByteArrayKey));
        builder.ForRecord<IAPlacedTrapGetter>(r => r
            .CustomKey(static x => x.XCVR, ExtractFloatByteArrayKey));
        builder.ForRecord<ICellWaterVelocityGetter>(r => r
            .CustomKey(static x => x.Unknown2, ExtractFloatByteArrayKey));
        builder.ForRecord<IWaterVelocityGetter>(r => r
            .CustomKey(static x => x.Unknown2, ExtractFloatByteArrayKey)
            .CustomKey(static x => x.Unknown3, ExtractFloatByteArrayKey));
    }

    // =========================================================================
    // Part B.8.1, B.8.3 & B.8.5: Empty Stub Guard, All 15 Mutagen 0.54.4 Workarounds,
    // and GRUP Child Collection Exclusions
    // =========================================================================

    private static void RegisterMutagenWorkaroundRules(SemanticRuleRegistryBuilder builder)
    {
        // B.8.1 Empty Stub Guard: DualCastData.xml has ZERO <Fields>, so typed Mutagen comparison
        // would falsely classify EVERY DUAL override as ITM. Protect fail-safe via NeverItm().
        builder.ForRecord<IDualCastDataGetter>(r => r
            .NeverItm());

        // Workaround #1: ObjectTemplate.cs:91 — IObjectModStringPropertyGetter<T>.Value calls
        // data.Slice(12, 4).ToString(), ALWAYS returning "System.ReadOnlySpan<Byte>[4]" on binary parse!
        // Re-decode the true 4-byte payload from ValidationSlice.RawRecordBytes (OMOD.DATA / OBTS)
        // across all 5 property enum instantiations; fail-safe non-ITM if corrupted sentinel lacks slice.
        RegisterObjectModStringPropertyWorkaround<Armor.Property>(builder);
        RegisterObjectModStringPropertyWorkaround<Furniture.Property>(builder);
        RegisterObjectModStringPropertyWorkaround<Npc.Property>(builder);
        RegisterObjectModStringPropertyWorkaround<Weapon.Property>(builder);
        RegisterObjectModStringPropertyWorkaround<AObjectModification.NoneProperty>(builder);

        // Workaround #2: BendableSpline.xml:11 — DefaultColor uses 16-byte AlphaFloat vs xEdit 12-byte
        // wbFloatColors (FO4:12224), shifting WindSensibility (+24 vs +20) and WindFlexibility (+28 vs +24)!
        // Decode raw 28-byte BNDS.DNAM from ValidationSlice when available (exact RGB wbFloatColors +
        // unshifted WindSensibility & WindFlexibility), with clean in-memory fallback.
        builder.ForRecord<IBendableSplineGetter>(r => r
            .Ignore(static x => x.DNAMDataTypeState)
            .CustomKey(static x => x.DefaultColor, ExtractBendableSplineColorKey)
            .CustomKey(static x => x.WindSensibility, ExtractBendableSplineWindSensibilityKey)
            .CustomKey(static x => x.WindFlexibility, ExtractBendableSplineWindFlexibilityKey));

        // Workaround #3: ActionRecord.xml:9 — AACT.FULL (IActionRecordGetter.Name) omitted translated="Normal"
        // vs xEdit wbLStringKC (FO4:5617). Force case-sensitive Ordinal comparison (idempotent with visibility rules).
        builder.ForRecord<IActionRecordGetter>(r => r
            .CaseSensitiveString(static x => x.Name));

        // Workaround #4: Quest.xml:28 — QUST.NNAM (IQuestGetter.Description) erroneously sets translated="Normal"
        // vs xEdit plain case-insensitive wbString (FO4:10880). Force case-insensitive comparison (idempotent).
        builder.ForRecord<IQuestGetter>(r => r
            .CaseInsensitiveTranslatedString(static x => x.Description));

        // Workaround #5: Race.cs:211-215 — RaceBinaryOverlay.ExtraNAM2CustomParse is empty so
        // ExportingExtraNam2 is always false on overlays (non-Loqui-schema Mutagen serialization helper).
        // CompiledSemanticWalkerFactory.DiscoverSchemaProperties filters strictly to Loqui schema fields,
        // so ExportingExtraNam2 is automatically excluded from semantic comparison (verified in unit tests).

        // Workaround #6: Scene.xml:41-42 — IScenePhaseFragmentGetter swaps widths (UInt8 Index + UInt32 Unknown
        // vs xEdit UInt32 Phase Index + SByte Unknown, FO4:3992-3993). Reconstruct true (u32 PhaseIndex, s8 Unknown)
        // on Index and Unknown; composes cleanly with SortedArray on ISceneScriptFragmentsGetter.PhaseFragments.
        builder.ForRecord<IScenePhaseFragmentGetter>(r => r
            .CustomKey(static x => x.Index, ExtractScenePhaseFragmentPhaseIndexKey)
            .CustomKey(static x => x.Unknown, ExtractScenePhaseFragmentUnknownKey));

        // Workaround #7: PackageIdles.cs:128-132 — PackageIdlesBinaryOverlay.TimerSettingCustomParse is empty,
        // dropping IDLT on overlays when IDLA/IDLC are absent. Recover raw IDLT float from ValidationSlice.
        builder.ForRecord<IPackageIdlesGetter>(r => r
            .CustomKey(static x => x.TimerSetting, ExtractPackageIdlesTimerSettingKey));

        // Workaround #8: SoundOutputModel.xml:7 — SOPM.VNAM uses UShort vs xEdit itS16 (FO4:9446).
        // Mutagen pre-divides by 100 into Single?; raw 16-bit equality is bijective with xEdit wbDiv(100)
        // (verified and covered by unit test; no lossy transform required).

        // Workaround #9: NavmeshGeometry.xml:29, 40 — NavmeshTriangle.Vertices signed P3Int16 -> (ushort) cast
        // handled in ExtractNavmeshTrianglesKey above; WorldspaceNavmeshParent.Coordinates X/Y swap is bijective.

        // Workaround #10: Location.xml:66, 85, 94, 106 — ACEP/LCEP EnableParentReference.Grid mismodeled as
        // P2Int16 (swapCoords="true") instead of u8 Flags + wbUnused(3) (FO4:8082-8088, 8095-8101).
        // Compare ONLY raw byte 0 = (byte)(Grid.Y & 0xFF) and ignore all 3 wbUnused(3) padding bytes.
        builder.ForRecord<IEnableParentReferenceGetter>(r => r
            .CustomKey(static x => x.Grid, ExtractEnableParentFlagsByteKey));

        // Workaround #11: Cell.xml:110-111 — Property typo ForColorHighNear / ForColorHighFar
        // (vs FogColorHighNear / FogColorHighFar on LightingTemplate). Bind via strongly-typed expressions
        // (idempotent with float/unused rules).
        builder.ForRecord<ICellLightingGetter>(r => r
            .RgbIgnoreAlpha(static x => x.ForColorHighNear)
            .RgbIgnoreAlpha(static x => x.ForColorHighFar));

        // Workaround #12: Cell.xml, DialogTopic.xml, Worldspace.xml omit partialForm="true"
        // (only Location.xml and Quest.xml declare it). Register SupportsPartialForm with exact
        // dfKeepInPartialForm properties across all 5 eligible FO4 signatures (idempotent with visibility rules).
        builder.ForRecord<ICellGetter>(r => r
            .SupportsPartialForm(static x => x.EditorID));
        builder.ForRecord<IDialogTopicGetter>(r => r
            .SupportsPartialForm(static x => x.EditorID));
        builder.ForRecord<ILocationGetter>(r => r
            .SupportsPartialForm(
                static x => x.EditorID,
                static x => x.PersistentActorReferencesAdded,
                static x => x.PersistentActorReferencesRemoved,
                static x => x.UniqueActorReferencesAdded,
                static x => x.UniqueActorReferencesRemoved,
                static x => x.LocationRefTypeReferencesAdded,
                static x => x.LocationRefTypeReferencesRemoved,
                static x => x.WorldspaceCellsAdded,
                static x => x.WorldspaceCellsRemoved,
                static x => x.InitiallyDisabledReferencesAdded,
                static x => x.EnableParentReferencesAdded));
        builder.ForRecord<IQuestGetter>(r => r
            .SupportsPartialForm(
                static x => x.EditorID,
                static x => x.VirtualMachineAdapter));
        builder.ForRecord<IWorldspaceGetter>(r => r
            .SupportsPartialForm(
                static x => x.EditorID,
                static x => x.ObjectBoundsMin,
                static x => x.ObjectBoundsMax,
                static x => x.OffsetData,
                static x => x.CellSizeData));

        // Workaround #13: Race.xml + Race.cs — BoneData merges BSMB/BSMS + BMMP into a gendered list;
        // compare Male and Female IBoneGetter lists sorted by Name (case-insensitive, FO4:5473, 5494).
        builder.ForRecord<IRaceGetter>(r => r
            .CustomKey(static x => x.BoneData, ExtractSortedRaceBoneDataKey));

        // Workaround #14: Climate.cs:36-55 — raw byte 144 -> 00:00 vs xEdit 00:10 and >144 throw;
        // handled in RegisterCustomSortKeyAndOverlayRules via ExtractClimateTimeKey / FoldClimateTimeByte.

        // Workaround #15: IBinaryStreamExt.GetColorByte checks f >= 255 instead of f >= 1.0f, wrapping
        // (1.0f, 255.0f) mod 256. Apply FloatColorChannel on raw float Alpha IPlacedPrimitiveGetter.Unknown
        // (idempotent with float/unused rules), plus raw float RGB/RGBA clamp decoders on XPRM.Color,
        // NPC_.TextureLighting (QNAM), and BNDS.DefaultColor (above) when ValidationSlice is present.
        builder.ForRecord<IPlacedPrimitiveGetter>(r => r
            .FloatColorChannel(static x => x.Unknown)
            .CustomKey(static x => x.Color, ExtractPlacedPrimitiveColorKey));
        builder.ForRecord<INpcGetter>(r => r
            .CustomKey(static x => x.TextureLighting, ExtractNpcTextureLightingKey)
            // Workaround #16: Npc.xml:63,67 — AIDT AggroRadiusBehaviorEnabled (byteLength="2", importantByteLength="1")
            // and NoSlowApproach (byteLength="4", importantByteLength="1") discard live cpNormal byte 7
            // (Aggro\Unknown itU8) and bytes 21..23 (wbFromVersion(29, wbByteArray('Unknown', 3))) per
            // TES5Edit/Core/wbDefinitionsFO4.pas:6159-6167. Re-read exact raw AIDT bytes from ValidationSlice
            // when available so differing live unknown bytes (e.g., DLCRobot.esm NPC_ 0179FF) are never falsely ITM'd.
            .CustomKey(static x => x.AggroRadiusBehaviorEnabled, ExtractNpcAidtAggroBehaviorKey)
            .CustomKey(static x => x.NoSlowApproach, ExtractNpcAidtNoSlowApproachKey));

        // B.8.5: Exclude embedded GRUP child collections and GRUP timestamps from all 4 container MajorRecords
        // (CELL, WRLD, DIAL, QUST) so child records never pollute parent MajorRecord ITM comparison.
        builder.ForRecord<ICellGetter>(r => r
            .ExcludeChildGroups(
                static x => x.Landscape,
                static x => x.NavigationMeshes,
                static x => x.Persistent,
                static x => x.Temporary,
                static x => x.Timestamp,
                static x => x.UnknownGroupData,
                static x => x.PersistentTimestamp,
                static x => x.PersistentUnknownGroupData,
                static x => x.TemporaryTimestamp,
                static x => x.TemporaryUnknownGroupData));
        builder.ForRecord<IWorldspaceGetter>(r => r
            .ExcludeChildGroups(
                static x => x.TopCell,
                static x => x.SubCells,
                static x => x.SubCellsTimestamp,
                static x => x.SubCellsUnknown));
        builder.ForRecord<IDialogTopicGetter>(r => r
            .ExcludeChildGroups(
                static x => x.Timestamp,
                static x => x.Unknown,
                static x => x.Responses));
        builder.ForRecord<IQuestGetter>(r => r
            .ExcludeChildGroups(
                static x => x.Timestamp,
                static x => x.Unknown,
                static x => x.DialogBranches,
                static x => x.DialogTopics,
                static x => x.Scenes));
    }

    private static void RegisterObjectModStringPropertyWorkaround<TProperty>(SemanticRuleRegistryBuilder builder)
        where TProperty : struct, Enum
    {
        builder.ForRecord<IObjectModStringPropertyGetter<TProperty>>(r => r
            .CustomKey(static x => x.Value, ExtractObjectModStringPropertyValueKey));
    }

    // =========================================================================
    // Deterministic Key Extractors & Normalizers
    // =========================================================================

    /// <summary>
    /// Exact port of TES5Edit <c>wbClmtTime</c> (<c>TES5Edit/Core/wbDefinitionsCommon.pas:3546-3556</c>):
    /// folds raw 10-minute slot bytes via <c>while aInt &gt; 143 do aInt := aInt - 143</c>.
    /// </summary>
    internal static int FoldClimateTimeByte(int rawSlot)
    {
        var folded = rawSlot;
        while (folded > 143)
        {
            folded -= 143;
        }

        return folded;
    }

    /// <summary>
    /// Reconstructs TES5Edit's 32-bit <c>Phase Index</c> and signed 8-bit <c>Unknown</c> from
    /// Mutagen 0.54.4's width-swapped <see cref="IScenePhaseFragmentGetter"/> (<c>UInt8 Index</c>
    /// + <c>UInt32 Unknown</c>, <c>Scene.xml:41-42</c> vs <c>wbDefinitionsFO4.pas:3992-3993</c>).
    /// </summary>
    internal static (uint PhaseIndex, sbyte Unknown) ReconstructScenePhaseFragmentFields(byte mutagenIndex, uint mutagenUnknown)
    {
        var phaseIndex = mutagenIndex | ((mutagenUnknown & 0x00FF_FFFFu) << 8);
        var unknown = unchecked((sbyte)(mutagenUnknown >> 24));
        return (phaseIndex, unknown);
    }

    private static string? ExtractConditionParamOneRecordKey(
        IFunctionConditionDataGetter data,
        IFormLinkGetter<IFallout4MajorRecordGetter> link,
        SemanticEvaluationContext context)
    {
        var (first, _, _) = Condition.GetParameterTypes(data.Function);
        return ExtractConditionRecordParamKey(first, link, context);
    }

    private static string? ExtractConditionParamTwoRecordKey(
        IFunctionConditionDataGetter data,
        IFormLinkGetter<IFallout4MajorRecordGetter> link,
        SemanticEvaluationContext context)
    {
        var (_, second, _) = Condition.GetParameterTypes(data.Function);
        return ExtractConditionRecordParamKey(second, link, context);
    }

    private static string ExtractConditionRecordParamKey(
        Condition.ParameterType paramType,
        IFormLinkGetter<IFallout4MajorRecordGetter> link,
        SemanticEvaluationContext context)
    {
        if (paramType.GetCategory() != Condition.ParameterCategory.Form)
        {
            return "NONFORM";
        }

        var formKey = link.FormKey;
        if (paramType == Condition.ParameterType.Quest && formKey.IsNull)
        {
            // wbConditionQuestOverlay (FO4:1007-1042): resolve owning Quest FormKey for QUST, SCEN, PACK, INFO.
            formKey = ResolveOwningQuestFormKey(context);
        }

        return SemanticValueNormalizers.FormatFormKey(formKey);
    }

    private static FormKey ResolveOwningQuestFormKey(SemanticEvaluationContext context)
    {
        return context.ContainingRecord switch
        {
            IQuestGetter quest => quest.FormKey,
            ISceneGetter scene => scene.Quest.FormKey,
            IPackageGetter package => package.OwnerQuest.FormKey,
            IDialogResponsesGetter when context.ParentRecord is IDialogTopicGetter topic => topic.Quest.FormKey,
            _ => FormKey.Null
        };
    }

    private static string? ExtractConditionParamOneNumberKey(
        IFunctionConditionDataGetter data,
        int value,
        SemanticEvaluationContext _)
    {
        var (first, _, _) = Condition.GetParameterTypes(data.Function);
        return ExtractConditionNumberParamKey(first, value);
    }

    private static string? ExtractConditionParamTwoNumberKey(
        IFunctionConditionDataGetter data,
        int value,
        SemanticEvaluationContext _)
    {
        var (_, second, _) = Condition.GetParameterTypes(data.Function);
        return ExtractConditionNumberParamKey(second, value);
    }

    private static string ExtractConditionNumberParamKey(Condition.ParameterType paramType, int value)
    {
        // ptNone ({1}) and ptString ({4}, wbConditionStringToStr) emit '0' / dfZeroSortKey.
        if (paramType is Condition.ParameterType.None or Condition.ParameterType.String)
        {
            return "0";
        }

        var category = paramType.GetCategory();
        if (category == Condition.ParameterCategory.Form)
        {
            // Form parameters are compared via remapped ParameterOneRecord/ParameterTwoRecord, never raw unremapped int32.
            return "FORM";
        }

        if (category == Condition.ParameterCategory.None)
        {
            return "0";
        }

        if (paramType == Condition.ParameterType.Float)
        {
            return SemanticValueNormalizers.NormalizeFloatKey(
                BitConverter.Int32BitsToSingle(value),
                SemanticFloatRule.Default);
        }

        return unchecked((uint)value).ToString("X8", CultureInfo.InvariantCulture);
    }

    private static string? ExtractNavmeshTrianglesKey(
        INavmeshGeometryGetter navData,
        IReadOnlyList<INavmeshTriangleGetter>? triangles,
        SemanticEvaluationContext _)
    {
        if (triangles is null)
        {
            return null;
        }

        if (triangles.Count == 0)
        {
            return string.Empty;
        }

        var vertices = navData.Vertices;
        var edgeLinks = navData.EdgeLinks;
        var sb = new StringBuilder(triangles.Count * 96);

        for (var i = 0; i < triangles.Count; i++)
        {
            if (i > 0)
            {
                sb.Append('\u001E');
            }

            var tri = triangles[i];

            // Workaround #9 (signed P3Int16 -> ushort) + B.7.1 #3 wbVertexToStr0/1/2:
            AppendNavmeshVertexKey(sb, vertices, unchecked((ushort)tri.Vertices.X));
            sb.Append('|');
            AppendNavmeshVertexKey(sb, vertices, unchecked((ushort)tri.Vertices.Y));
            sb.Append('|');
            AppendNavmeshVertexKey(sb, vertices, unchecked((ushort)tri.Vertices.Z));
            sb.Append('|');

            // B.7.1 #2 wbEdgeToStr0/1/2: external edges resolve through NVNM.EdgeLinks into (Mesh, TriangleIndex).
            AppendNavmeshEdgeKey(sb, edgeLinks, tri.EdgeLink_0_1, tri.Flags.HasFlag(NavmeshTriangle.Flag.EdgeLink_0_1));
            sb.Append('|');
            AppendNavmeshEdgeKey(sb, edgeLinks, tri.EdgeLink_1_2, tri.Flags.HasFlag(NavmeshTriangle.Flag.EdgeLink_1_2));
            sb.Append('|');
            AppendNavmeshEdgeKey(sb, edgeLinks, tri.EdgeLink_2_0, tri.Flags.HasFlag(NavmeshTriangle.Flag.EdgeLink_2_0));
            sb.Append('|');

            sb.Append(SemanticValueNormalizers.NormalizeFloatKey(tri.Height, SemanticFloatRule.Default));
            sb.Append('|');
            sb.Append(tri.Unknown.ToString("X2", CultureInfo.InvariantCulture));
            sb.Append('|');
            sb.Append(((ushort)tri.Flags).ToString("X4", CultureInfo.InvariantCulture));
            sb.Append('|');
            sb.Append(tri.CoverFlags.ToString("X4", CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    private static void AppendNavmeshVertexKey(StringBuilder sb, IReadOnlyList<P3Float> vertices, ushort vertexIndex)
    {
        if (vertexIndex < vertices.Count)
        {
            sb.Append(SemanticValueNormalizers.NormalizeP3FloatKey(vertices[vertexIndex], SemanticFloatRule.Default));
        }
        else
        {
            sb.Append("IDX:");
            sb.Append(vertexIndex.ToString("X4", CultureInfo.InvariantCulture));
        }
    }

    private static void AppendNavmeshEdgeKey(
        StringBuilder sb,
        IReadOnlyList<IEdgeLinkGetter> edgeLinks,
        short edgeValue,
        bool isExternalEdge)
    {
        if (isExternalEdge)
        {
            if (edgeValue >= 0 && edgeValue < edgeLinks.Count)
            {
                var link = edgeLinks[edgeValue];
                sb.Append("EXT:");
                sb.Append(SemanticValueNormalizers.FormatFormKey(link.Mesh.FormKey));
                sb.Append(':');
                sb.Append(unchecked((ushort)link.TriangleIndex).ToString("X4", CultureInfo.InvariantCulture));
            }
            else
            {
                sb.Append("OOB:");
                sb.Append(unchecked((ushort)edgeValue).ToString("X4", CultureInfo.InvariantCulture));
            }
        }
        else
        {
            sb.Append("INT:");
            sb.Append(unchecked((ushort)edgeValue).ToString("X4", CultureInfo.InvariantCulture));
        }
    }

    private static string? ExtractNormalizedPackageMonthKey(
        IPackageGetter package,
        sbyte scheduleMonth,
        SemanticEvaluationContext _)
    {
        // wbPackagePSDTMonthValueToStr (Common:4615-4620): if FormVersion >= 122 then aInt := Pred(aInt)
        long normalized = scheduleMonth;
        if (package.FormVersion >= 122)
        {
            normalized -= 1;
        }

        return unchecked((ulong)normalized).ToString("X16", CultureInfo.InvariantCulture);
    }

    private static string? ExtractClimateTimeKey(
        IClimateGetter _,
        TimeOnly time,
        int slotOffset,
        SemanticEvaluationContext context)
    {
        // Prefer raw TNAM byte from ValidationSlice when available to bypass Mutagen Climate.cs:36-55
        // (144 -> 00:00 vs xEdit 144 -> 1 = 00:10, and >144 ArgumentException).
        if (TryGetSubrecordPayload(context, SigTnam, out var tnam) && tnam.Length > slotOffset)
        {
            return FoldClimateTimeByte(tnam[slotOffset]).ToString("X4", CultureInfo.InvariantCulture);
        }

        var rawSlot = (time.Hour * 60 + time.Minute) / 10;
        return FoldClimateTimeByte(rawSlot).ToString("X4", CultureInfo.InvariantCulture);
    }

    private static string? ExtractLandscapeVtxtKey(
        IAlphaLayerGetter _,
        ReadOnlyMemorySlice<byte>? alphaLayerData,
        SemanticEvaluationContext __)
    {
        if (!alphaLayerData.HasValue)
        {
            return null;
        }

        var span = alphaLayerData.Value.Span;
        if (span.IsEmpty)
        {
            return string.Empty;
        }

        const int entrySize = 8;
        var count = span.Length / entrySize;
        var remainder = span.Length % entrySize;
        var entries = new string[count];

        for (var i = 0; i < count; i++)
        {
            var chunk = span.Slice(i * entrySize, entrySize);
            var pos = BinaryPrimitives.ReadUInt16LittleEndian(chunk);
            // Bytes [2..3] are wbUnused(2) — intentionally ignored.
            var opacity = BinaryPrimitives.ReadSingleLittleEndian(chunk.Slice(4, 4));
            var opacityKey = SemanticValueNormalizers.NormalizeFloatKey(opacity, SemanticFloatRule.Default);
            entries[i] = string.Create(CultureInfo.InvariantCulture, $"{pos / 17:X2}{pos % 17:X2}:{opacityKey}");
        }

        if (count > 1)
        {
            Array.Sort(entries, StringComparer.Ordinal);
        }

        var sb = new StringBuilder(count * 32 + remainder * 2 + 8);
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                sb.Append('\u001E');
            }

            sb.Append(entries[i]);
        }

        if (remainder > 0)
        {
            sb.Append("|REM:");
            sb.Append(Convert.ToHexString(span.Slice(count * entrySize, remainder)));
        }

        return sb.ToString();
    }

    private static string? ExtractClampedQuantizedLevelMultKey(
        IPcLevelMultGetter _,
        float levelMult,
        SemanticEvaluationContext __)
    {
        if (!float.IsFinite(levelMult))
        {
            return SemanticValueNormalizers.NormalizeDivFloatKey(levelMult, LevelMultDivRule);
        }

        var clamped = Math.Clamp(levelMult, 0.10f, 10.00f);
        return SemanticValueNormalizers.NormalizeDivFloatKey(clamped, LevelMultDivRule);
    }

    private static string? ExtractCanonicalNpcMorphsKey(
        INpcGetter _,
        IReadOnlyList<INpcMorphGetter>? morphs,
        SemanticEvaluationContext __)
    {
        if (morphs is null)
        {
            return null;
        }

        if (morphs.Count == 0)
        {
            return string.Empty;
        }

        // wbCheckMorphKeyOrder (FO4:1943-2015): align (MSDK, MSDV) by Key so reordered
        // identical key->value pairs evaluate as ITM while changed keys/values/counts stay non-ITM.
        var entries = new string[morphs.Count];
        for (var i = 0; i < morphs.Count; i++)
        {
            var m = morphs[i];
            var valKey = SemanticValueNormalizers.NormalizeFloatKey(m.Value, SemanticFloatRule.Default);
            entries[i] = string.Create(CultureInfo.InvariantCulture, $"{m.Key:X8}={valKey}");
        }

        if (entries.Length > 1)
        {
            Array.Sort(entries, StringComparer.Ordinal);
        }

        return string.Join('\u001E', entries);
    }

    private static string? ExtractNormalizedLockLevelKey(
        ILockDataGetter _,
        LockLevel level,
        SemanticEvaluationContext context)
    {
        // B.3.3: Mask hidden wbUnused(3) bytes -> raw u8 level.
        var raw = unchecked((byte)((uint)level & 0xFFu));

        // B.7.3 #2 (wbREFRAfterLoad, FO4:2022-2039): ONLY REFR normalizes 0 (None) -> 1 (Novice1) (NOT ACHR!).
        if (raw == 0 && context.ContainingRecord is IPlacedObjectGetter)
        {
            raw = (byte)LockLevel.Novice1;
        }

        return raw.ToString("X2", CultureInfo.InvariantCulture);
    }

    private static string? ExtractLeveledListEntryChanceNoneKey<TEntry>(
        TEntry _,
        Percent chanceNone,
        SemanticEvaluationContext context)
    {
        // B.7.3 #3 (wbLLEAfterLoad, FO4:2201-2236): zero LVLO.ChanceNone when owning LVLN/LVLI has FormVersion < 69.
        var effective = context.ContainingRecord?.FormVersion < 69
            ? 0.0
            : chanceNone.Value;

        return SemanticValueNormalizers.NormalizeDoubleKey(effective, SemanticFloatRule.Default);
    }

    private static string? ExtractSceneBehaviorSettingsKey(
        ISceneGetter _,
        ReadOnlyMemorySlice<byte>? vnam,
        SemanticEvaluationContext __)
    {
        if (!vnam.HasValue)
        {
            return null;
        }

        var span = vnam.Value.Span;
        if (span.Length < 16)
        {
            return Convert.ToHexString(span);
        }

        // wbSCENBehaviorEnumAfterLoad (FO4:2987-2995, 9044-9057):
        // +0 Death (u32), +4 Combat (u32), +8 Player Dialogue (clamped <= 3), +12 Observe Combat (clamped <= 3).
        var death = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(0, 4));
        var combat = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(4, 4));
        var playerDialogue = Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(8, 4)), 3u);
        var observeCombat = Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(12, 4)), 3u);

        var head = string.Create(
            CultureInfo.InvariantCulture,
            $"{death:X8}|{combat:X8}|{playerDialogue:X8}|{observeCombat:X8}");

        return span.Length == 16
            ? head
            : string.Concat(head, "|", Convert.ToHexString(span.Slice(16)));
    }

    private static string? ExtractClampedPackageDateKey(
        IPackageGetter package,
        byte scheduleDate,
        SemanticEvaluationContext _)
    {
        int month = package.ScheduleMonth;
        if (package.FormVersion < 122)
        {
            month += 1;
        }

        byte maxDate = month switch
        {
            2 => 28,
            4 or 6 or 9 or 11 => 30,
            _ => 31
        };

        var clamped = Math.Min(scheduleDate, maxDate);
        return string.Create(CultureInfo.InvariantCulture, $"+{clamped:X16}");
    }

    private static string? ExtractNormalizedPerkNumRanksKey(
        IPerkGetter _,
        byte numRanks,
        SemanticEvaluationContext __)
    {
        var normalized = numRanks == 0 ? (byte)1 : numRanks;
        return string.Create(CultureInfo.InvariantCulture, $"+{normalized:X16}");
    }

    private static string? ExtractFilteredSortedNavigationMapInfosKey(
        INavigationMeshInfoMapGetter _,
        IReadOnlyList<INavigationMapInfoGetter>? mapInfos,
        SemanticEvaluationContext context)
    {
        if (mapInfos is null)
        {
            return null;
        }

        if (mapInfos.Count == 0)
        {
            return string.Empty;
        }

        var linkCache = context.ScopedLinkCache;
        var entryKeys = new List<string>(mapInfos.Count);

        for (var i = 0; i < mapInfos.Count; i++)
        {
            var info = mapInfos[i];

            // B.7.3 #11 (wbNAVINavmeshInfosAfterLoad, Common:1071-1107):
            // Drop NVMI entries whose Navmesh does not resolve to an existing NAVM in ScopedLinkCache.
            if (linkCache is not null && !linkCache.TryResolve<INavigationMeshGetter>(info.NavigationMesh.FormKey, out INavigationMeshGetter? _))
            {
                continue;
            }

            entryKeys.Add(FormatNavigationMapInfoKey(info));
        }

        if (entryKeys.Count > 1)
        {
            entryKeys.Sort(StringComparer.Ordinal);
        }

        return string.Join('\u001E', entryKeys);
    }

    private static string FormatNavigationMapInfoKey(INavigationMapInfoGetter info)
    {
        var sb = new StringBuilder(128);
        sb.Append(SemanticValueNormalizers.FormatFormKey(info.NavigationMesh.FormKey));
        sb.Append('|');
        sb.Append(info.Unknown.ToString("X8", CultureInfo.InvariantCulture));
        sb.Append('|');
        sb.Append(SemanticValueNormalizers.NormalizeP3FloatKey(info.Point, SemanticFloatRule.Default));
        sb.Append('|');
        sb.Append(SemanticValueNormalizers.NormalizeFloatKey(info.UnknownFloat, SemanticFloatRule.Default));
        sb.Append('|');

        // B.1 #40: MergedTo sorted by FormKey.
        AppendSortedFormLinks(sb, info.MergedTo);
        sb.Append('|');

        // B.1 #41: PreferredMerges sorted by FormKey.
        AppendSortedFormLinks(sb, info.PreferredMerges);
        sb.Append('|');

        // B.1 #42: LinkedDoors sorted by Door FormKey (tie-broken by Unknown CRC).
        if (info.LinkedDoors.Count > 0)
        {
            var doorKeys = new string[info.LinkedDoors.Count];
            for (var i = 0; i < info.LinkedDoors.Count; i++)
            {
                var d = info.LinkedDoors[i];
                doorKeys[i] = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{SemanticValueNormalizers.FormatFormKey(d.Door.FormKey)}:{d.Unknown:X8}");
            }

            if (doorKeys.Length > 1)
            {
                Array.Sort(doorKeys, StringComparer.Ordinal);
            }

            sb.Append(string.Join(',', doorKeys));
        }

        sb.Append('|');
        if (info.Island is { } island)
        {
            sb.Append(SemanticValueNormalizers.NormalizeP3FloatKey(island.Min, SemanticFloatRule.Default));
            sb.Append(':');
            sb.Append(SemanticValueNormalizers.NormalizeP3FloatKey(island.Max, SemanticFloatRule.Default));
            sb.Append(':');
            for (var i = 0; i < island.Triangles.Count; i++)
            {
                var t = island.Triangles[i];
                sb.Append(string.Create(CultureInfo.InvariantCulture, $"{t.X},{t.Y},{t.Z};"));
            }

            sb.Append(':');
            for (var i = 0; i < island.Vertices.Count; i++)
            {
                sb.Append(SemanticValueNormalizers.NormalizeP3FloatKey(island.Vertices[i], SemanticFloatRule.Default));
                sb.Append(';');
            }
        }
        else
        {
            sb.Append("NULL");
        }

        sb.Append('|');
        sb.Append(info.Unknown2.ToString("X8", CultureInfo.InvariantCulture));
        sb.Append('|');

        switch (info.Parent)
        {
            case INavigationMapInfoWorldspaceParentGetter wp:
                sb.Append("WRLD:");
                sb.Append(SemanticValueNormalizers.FormatFormKey(wp.Worldspace.FormKey));
                sb.Append(':');
                sb.Append(wp.Coord.X.ToString(CultureInfo.InvariantCulture));
                sb.Append(',');
                sb.Append(wp.Coord.Y.ToString(CultureInfo.InvariantCulture));
                break;
            case INavigationMapInfoCellParentGetter cp:
                sb.Append("CELL:");
                sb.Append(SemanticValueNormalizers.FormatFormKey(cp.Cell.FormKey));
                break;
            default:
                sb.Append("NONE");
                break;
        }

        return sb.ToString();
    }

    private static void AppendSortedFormLinks<TMajor>(
        StringBuilder sb,
        IReadOnlyList<IFormLinkGetter<TMajor>> links)
        where TMajor : class, IMajorRecordGetter
    {
        if (links.Count == 0)
        {
            return;
        }

        var keys = new string[links.Count];
        for (var i = 0; i < links.Count; i++)
        {
            keys[i] = SemanticValueNormalizers.FormatFormKey(links[i].FormKey);
        }

        if (keys.Length > 1)
        {
            Array.Sort(keys, StringComparer.Ordinal);
        }

        sb.Append(string.Join(',', keys));
    }

    private static string? ExtractCanonicalRegionPointsKey(
        IRegionAreaGetter _,
        IReadOnlyList<P2Float>? points,
        SemanticEvaluationContext __)
    {
        if (points is null)
        {
            return null;
        }

        var count = points.Count;
        if (count == 0)
        {
            return string.Empty;
        }

        var reverse = false;
        if (count > 1)
        {
            var first = points[0];
            var last = points[count - 1];
            reverse = first.X > last.X || (first.X == last.X && first.Y > last.Y);
        }

        var sb = new StringBuilder(count * 32);
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                sb.Append(';');
            }

            var pt = reverse ? points[count - 1 - i] : points[i];
            sb.Append(SemanticValueNormalizers.NormalizeP2FloatKey(pt, SemanticFloatRule.Default));
        }

        return sb.ToString();
    }

    private static bool HasParentFlag(IWorldspaceGetter worldspace, WorldspaceParent.Flag flag)
        => worldspace.Parent is { } parent
           && !parent.Worldspace.IsNull
           && parent.Flags.HasFlag(flag);

    private static string? ExtractLandscapeDataFlagsKey(
        ILandscapeGetter _,
        ReadOnlyMemorySlice<byte>? data,
        SemanticEvaluationContext __)
    {
        if (!data.HasValue)
        {
            return null;
        }

        var span = data.Value.Span;
        if (span.Length < 4)
        {
            return Convert.ToHexString(span);
        }

        // wbLandFlags (Common:8325, aUnknownIsUnused = True): only bits 0..7 (0xFF) are live.
        var masked = BinaryPrimitives.ReadUInt32LittleEndian(span) & 0xFFu;
        return masked.ToString("X2", CultureInfo.InvariantCulture);
    }

    private static string? ExtractFloatByteArrayKey<TRecord>(
        TRecord _,
        ReadOnlyMemorySlice<byte>? rawBytes,
        SemanticEvaluationContext __)
    {
        if (!rawBytes.HasValue)
        {
            return null;
        }

        return FormatFloatSpanKey(rawBytes.Value.Span);
    }

    private static string? ExtractFloatByteArrayKey<TRecord>(
        TRecord _,
        ReadOnlyMemorySlice<byte> rawBytes,
        SemanticEvaluationContext __)
        => FormatFloatSpanKey(rawBytes.Span);

    private static string FormatFloatSpanKey(ReadOnlySpan<byte> span)
    {
        if (span.IsEmpty)
        {
            return string.Empty;
        }

        var count = span.Length / 4;
        var remainder = span.Length % 4;
        var sb = new StringBuilder(count * 24 + remainder * 2 + 8);
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                sb.Append('|');
            }

            var f = BinaryPrimitives.ReadSingleLittleEndian(span.Slice(i * 4, 4));
            sb.Append(SemanticValueNormalizers.NormalizeFloatKey(f, SemanticFloatRule.Default));
        }

        if (remainder > 0)
        {
            if (count > 0)
            {
                sb.Append('|');
            }

            sb.Append("REM:");
            sb.Append(Convert.ToHexString(span.Slice(count * 4, remainder)));
        }

        return sb.ToString();
    }

    private static string? ExtractEnableParentFlagsByteKey(
        IEnableParentReferenceGetter _,
        P2Int16 grid,
        SemanticEvaluationContext __)
    {
        // swapCoords="true" puts raw bytes [0..1] in Grid.Y and [2..3] in Grid.X;
        // raw byte 0 is Flags (itU8), raw bytes 1..3 are wbUnused(3).
        var flagsByte = unchecked((byte)(grid.Y & 0xFF));
        return flagsByte.ToString("X2", CultureInfo.InvariantCulture);
    }

    private static string? ExtractScenePhaseFragmentPhaseIndexKey(
        IScenePhaseFragmentGetter fragment,
        byte mutagenIndex,
        SemanticEvaluationContext _)
    {
        var (phaseIndex, _) = ReconstructScenePhaseFragmentFields(mutagenIndex, fragment.Unknown);
        return phaseIndex.ToString("X8", CultureInfo.InvariantCulture);
    }

    private static string? ExtractScenePhaseFragmentUnknownKey(
        IScenePhaseFragmentGetter fragment,
        uint mutagenUnknown,
        SemanticEvaluationContext _)
    {
        var (_, xeditUnknown) = ReconstructScenePhaseFragmentFields(fragment.Index, mutagenUnknown);
        return unchecked((byte)xeditUnknown).ToString("X2", CultureInfo.InvariantCulture);
    }

    private static string? ExtractSortedRaceBoneDataKey(
        IRaceGetter _,
        IGenderedItemGetter<IReadOnlyList<IBoneGetter>?>? boneData,
        SemanticEvaluationContext __)
    {
        if (boneData is null)
        {
            return null;
        }

        var maleKey = FormatSortedBonesKey(boneData.Male);
        var femaleKey = FormatSortedBonesKey(boneData.Female);
        return string.Concat("M:", maleKey, "|F:", femaleKey);
    }

    private static string FormatSortedBonesKey(IReadOnlyList<IBoneGetter>? bones)
    {
        if (bones is null)
        {
            return "NULL";
        }

        if (bones.Count == 0)
        {
            return string.Empty;
        }

        var keys = new string[bones.Count];
        for (var i = 0; i < bones.Count; i++)
        {
            var bone = bones[i];
            var sb = new StringBuilder(64);
            sb.Append((bone.Name ?? string.Empty).ToUpperInvariant());
            sb.Append('=');

            if (bone.Values is { } values)
            {
                for (var j = 0; j < values.Count; j++)
                {
                    if (j > 0)
                    {
                        sb.Append(',');
                    }

                    sb.Append(SemanticValueNormalizers.NormalizeFloatKey(values[j], SemanticFloatRule.Default));
                }
            }
            else
            {
                sb.Append("NULL");
            }

            sb.Append(':');
            sb.Append(bone.BMMP.HasValue ? Convert.ToHexString(bone.BMMP.Value.Span) : "NULL");
            keys[i] = sb.ToString();
        }

        if (keys.Length > 1)
        {
            Array.Sort(keys, StringComparer.Ordinal);
        }

        return string.Join('\u001E', keys);
    }

    private static string? ExtractObjectModStringPropertyValueKey<TProperty>(
        IObjectModStringPropertyGetter<TProperty> property,
        string value,
        SemanticEvaluationContext context)
        where TProperty : struct, Enum
    {
        // If constructed in-memory with a real string (not Mutagen's corrupted Span.ToString() sentinel),
        // compare directly using case-insensitive semantics.
        if (!string.Equals(value, MutagenCorruptedStringPropertySentinel, StringComparison.Ordinal))
        {
            return value.ToUpperInvariant();
        }

        // Binary-parsed record: decode the actual 4-byte Value 1 payload from raw OMOD.DATA or OBTS subrecords.
        if (TryExtractRawObjectModStringPayloads(property, context, out var rawPayloadKey))
        {
            return rawPayloadKey;
        }

        // Fail-safe: without ValidationSlice, Mutagen 0.54.4 has destroyed the 4-byte payload into a constant
        // sentinel string, so emit a distinct per-record token to prevent false ITM removal.
        return string.Concat(
            "CORRUPTED_NO_SLICE:",
            context.SourceModKey.FileName.String.ToUpperInvariant(),
            ":",
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(property).ToString("X8", CultureInfo.InvariantCulture));
    }

    private static bool TryExtractRawObjectModStringPayloads<TProperty>(
        IObjectModStringPropertyGetter<TProperty> property,
        SemanticEvaluationContext context,
        out string key)
        where TProperty : struct, Enum
    {
        key = string.Empty;
        if (!TryGetUncompressedRecordBody(context, out var body))
        {
            return false;
        }

        var expectedFunc = Convert.ToByte(property.FunctionType, CultureInfo.InvariantCulture);
        var expectedProp = Convert.ToUInt16(property.Property, CultureInfo.InvariantCulture);
        var expectedStepBits = BitConverter.SingleToInt32Bits(property.Step);
        var matches = new List<string>();

        if (context.ContainingRecord is IAObjectModificationGetter)
        {
            if (TryFindSingleSubrecordInBody(body, SigData, out var dataPayload))
            {
                CollectMatchingOmodDataStringProperties(dataPayload, expectedFunc, expectedProp, expectedStepBits, matches);
            }
        }
        else
        {
            var obtsList = EnumerateSubrecordsInBody(body, SigObts);
            for (var obtsIndex = 0; obtsIndex < obtsList.Count; obtsIndex++)
            {
                var perTemplateMatches = new List<string>();
                CollectMatchingObtsStringProperties(obtsList[obtsIndex], expectedFunc, expectedProp, expectedStepBits, perTemplateMatches);
                if (perTemplateMatches.Count > 1)
                {
                    perTemplateMatches.Sort(StringComparer.Ordinal);
                }

                for (var m = 0; m < perTemplateMatches.Count; m++)
                {
                    matches.Add(string.Create(CultureInfo.InvariantCulture, $"T{obtsIndex}:{perTemplateMatches[m]}"));
                }
            }
        }

        if (matches.Count == 0)
        {
            return false;
        }

        if (context.ContainingRecord is IAObjectModificationGetter && matches.Count > 1)
        {
            matches.Sort(StringComparer.Ordinal);
        }

        key = "RAW4:" + string.Join(',', matches);
        return true;
    }

    private static void CollectMatchingOmodDataStringProperties(
        ReadOnlySpan<byte> data,
        byte expectedFunc,
        ushort expectedProp,
        int expectedStepBits,
        List<string> matches)
    {
        // OMOD.DATA layout (ObjectModification.cs:273-305):
        // +0 includeCount(u32), +4 propertyCount(u32), +8 unknown(u16), +10 formType(u32),
        // +14 maxRank(u8), +15 levelTierScaledOffset(u8), +16 attachPoint(u32),
        // +20 attachParentSlotsCount(u32), +24 attachParentSlots[4*n],
        // itemsCount(u32), items[8*n], includes[7*includeCount], properties[24*propertyCount].
        if (data.Length < 24)
        {
            return;
        }

        var includeCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0, 4));
        var propertyCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4));
        var attachParentCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(20, 4));
        var offset = 24L + (attachParentCount * 4L);
        if (offset + 4 > data.Length)
        {
            return;
        }

        var itemsCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice((int)offset, 4));
        offset += 4L + (itemsCount * 8L) + (includeCount * 7L);
        if (offset > data.Length)
        {
            return;
        }

        ScanObjectModPropertyTable(data.Slice((int)offset), propertyCount, expectedFunc, expectedProp, expectedStepBits, matches);
    }

    private static void CollectMatchingObtsStringProperties(
        ReadOnlySpan<byte> obts,
        byte expectedFunc,
        ushort expectedProp,
        int expectedStepBits,
        List<string> matches)
    {
        // OBTS layout (ObjectTemplate.cs:250-270):
        // +0 includeCount(u32), +4 propertyCount(u32), +8 levelMin(u8), +9 pad(u8), +10 levelMax(u8),
        // +11 pad(u8), +12 addonIndex(s16), +14 default(u8), +15 keywordCount(u8),
        // +16 keywords[4*keywordCount], minLevelForRanks(u8), altLevelsPerTier(u8),
        // includes[7*includeCount], properties[24*propertyCount].
        if (obts.Length < 16)
        {
            return;
        }

        var includeCount = BinaryPrimitives.ReadUInt32LittleEndian(obts.Slice(0, 4));
        var propertyCount = BinaryPrimitives.ReadUInt32LittleEndian(obts.Slice(4, 4));
        var keywordCount = obts[15];
        var offset = 16L + (keywordCount * 4L) + 2L + (includeCount * 7L);
        if (offset > obts.Length)
        {
            return;
        }

        ScanObjectModPropertyTable(obts.Slice((int)offset), propertyCount, expectedFunc, expectedProp, expectedStepBits, matches);
    }

    private static void ScanObjectModPropertyTable(
        ReadOnlySpan<byte> table,
        uint propertyCount,
        byte expectedFunc,
        ushort expectedProp,
        int expectedStepBits,
        List<string> matches)
    {
        var maxEntries = Math.Min((long)propertyCount, table.Length / 24L);
        for (var i = 0; i < maxEntries; i++)
        {
            var entry = table.Slice(i * 24, 24);
            if (entry[0] != (byte)ObjectModProperty.ValueType.String)
            {
                continue;
            }

            if (entry[4] != expectedFunc)
            {
                continue;
            }

            if (BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(8, 2)) != expectedProp)
            {
                continue;
            }

            var stepBits = BinaryPrimitives.ReadInt32LittleEndian(entry.Slice(20, 4));
            if (stepBits != expectedStepBits)
            {
                continue;
            }

            // Raw 4-byte Value 1 payload at bytes [12..15] (FO4:5416 wbByteArray 4).
            matches.Add(Convert.ToHexString(entry.Slice(12, 4)));
        }
    }

    private static string? ExtractBendableSplineColorKey(
        IBendableSplineGetter _,
        Color color,
        SemanticEvaluationContext context)
    {
        // Workaround #2 (BendableSpline.xml:11) + Workaround #15 (wbFloatColors clamp [0,1]):
        // Raw BNDS.DNAM bytes [8..19] hold 3x f32 RGB (12 bytes), NOT 16-byte AlphaFloat.
        if (TryGetSubrecordPayload(context, SigDnam, out var dnam) && dnam.Length >= 20)
        {
            var r = SemanticValueNormalizers.NormalizeColorFloatChannelToByte(BinaryPrimitives.ReadSingleLittleEndian(dnam.Slice(8, 4)));
            var g = SemanticValueNormalizers.NormalizeColorFloatChannelToByte(BinaryPrimitives.ReadSingleLittleEndian(dnam.Slice(12, 4)));
            var b = SemanticValueNormalizers.NormalizeColorFloatChannelToByte(BinaryPrimitives.ReadSingleLittleEndian(dnam.Slice(16, 4)));
            return string.Create(CultureInfo.InvariantCulture, $"{r:X2}{g:X2}{b:X2}");
        }

        return SemanticValueNormalizers.NormalizeColorKey(color, SemanticColorRuleKind.RgbIgnoreAlpha);
    }

    private static string? ExtractBendableSplineWindSensibilityKey(
        IBendableSplineGetter _,
        float windSensibility,
        SemanticEvaluationContext context)
    {
        // Workaround #2: xEdit WindSensibility is at BNDS.DNAM +20 (Mutagen reads +24).
        if (TryGetSubrecordPayload(context, SigDnam, out var dnam))
        {
            var effective = dnam.Length >= 24
                ? BinaryPrimitives.ReadSingleLittleEndian(dnam.Slice(20, 4))
                : 0.0f;
            return SemanticValueNormalizers.NormalizeFloatKey(effective, SemanticFloatRule.Default);
        }

        return SemanticValueNormalizers.NormalizeFloatKey(windSensibility, SemanticFloatRule.Default);
    }

    private static string? ExtractBendableSplineWindFlexibilityKey(
        IBendableSplineGetter _,
        float windFlexibility,
        SemanticEvaluationContext context)
    {
        // Workaround #2: xEdit WindFlexibility is at BNDS.DNAM +24 (Mutagen reads +28).
        if (TryGetSubrecordPayload(context, SigDnam, out var dnam))
        {
            var effective = dnam.Length >= 28
                ? BinaryPrimitives.ReadSingleLittleEndian(dnam.Slice(24, 4))
                : 0.0f;
            return SemanticValueNormalizers.NormalizeFloatKey(effective, SemanticFloatRule.Default);
        }

        return SemanticValueNormalizers.NormalizeFloatKey(windFlexibility, SemanticFloatRule.Default);
    }

    private static string? ExtractPackageIdlesTimerSettingKey(
        IPackageIdlesGetter _,
        float? timerSetting,
        SemanticEvaluationContext context)
    {
        if (timerSetting.HasValue)
        {
            return SemanticValueNormalizers.NormalizeFloatKey(timerSetting.Value, SemanticFloatRule.Default);
        }

        // Workaround #7 (PackageIdles.cs:128-132): PackageIdlesBinaryOverlay.TimerSettingCustomParse
        // is empty and drops IDLT when IDLA/IDLC are absent. Recover raw IDLT float from ValidationSlice.
        if (TryGetSubrecordPayload(context, SigIdlt, out var idlt) && idlt.Length >= 4)
        {
            var rawTimer = BinaryPrimitives.ReadSingleLittleEndian(idlt.Slice(0, 4));
            return SemanticValueNormalizers.NormalizeFloatKey(rawTimer, SemanticFloatRule.Default);
        }

        return null;
    }

    private static string? ExtractPlacedPrimitiveColorKey(
        IPlacedPrimitiveGetter _,
        Color color,
        SemanticEvaluationContext context)
    {
        // Workaround #15 (IBinaryStreamExt.GetColorByte f >= 255 wrap bug):
        // XPRM bytes [12..23] hold 3x f32 RGB; clamp [0, 1] -> [0, 255] matching xEdit wbFloatRGBA.
        if (TryGetSubrecordPayload(context, SigXprm, out var xprm) && xprm.Length >= 24)
        {
            var r = SemanticValueNormalizers.NormalizeColorFloatChannelToByte(BinaryPrimitives.ReadSingleLittleEndian(xprm.Slice(12, 4)));
            var g = SemanticValueNormalizers.NormalizeColorFloatChannelToByte(BinaryPrimitives.ReadSingleLittleEndian(xprm.Slice(16, 4)));
            var b = SemanticValueNormalizers.NormalizeColorFloatChannelToByte(BinaryPrimitives.ReadSingleLittleEndian(xprm.Slice(20, 4)));
            return string.Create(CultureInfo.InvariantCulture, $"{r:X2}{g:X2}{b:X2}");
        }

        return SemanticValueNormalizers.NormalizeColorKey(color, SemanticColorRuleKind.RgbIgnoreAlpha);
    }

    private static string? ExtractNpcTextureLightingKey(
        INpcGetter _,
        Color? textureLighting,
        SemanticEvaluationContext context)
    {
        // Workaround #15 (IBinaryStreamExt.GetColorByte f >= 255 wrap bug):
        // NPC_.QNAM holds 4x f32 RGBA; clamp [0, 1] -> [0, 255] matching xEdit wbFloatRGBA.
        if (TryGetSubrecordPayload(context, SigQnam, out var qnam) && qnam.Length >= 16)
        {
            var r = SemanticValueNormalizers.NormalizeColorFloatChannelToByte(BinaryPrimitives.ReadSingleLittleEndian(qnam.Slice(0, 4)));
            var g = SemanticValueNormalizers.NormalizeColorFloatChannelToByte(BinaryPrimitives.ReadSingleLittleEndian(qnam.Slice(4, 4)));
            var b = SemanticValueNormalizers.NormalizeColorFloatChannelToByte(BinaryPrimitives.ReadSingleLittleEndian(qnam.Slice(8, 4)));
            var a = SemanticValueNormalizers.NormalizeColorFloatChannelToByte(BinaryPrimitives.ReadSingleLittleEndian(qnam.Slice(12, 4)));
            return string.Create(CultureInfo.InvariantCulture, $"{r:X2}{g:X2}{b:X2}{a:X2}");
        }

        return textureLighting.HasValue
            ? SemanticValueNormalizers.NormalizeColorKey(textureLighting.Value, SemanticColorRuleKind.LiveRgba)
            : null;
    }

    private static string ExtractNpcAidtAggroBehaviorKey(
        INpcGetter npc,
        bool value,
        SemanticEvaluationContext context)
    {
        if (TryGetSubrecordPayload(context, SigAidt, out var aidt) && aidt.Length >= 8)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{(aidt[6] != 0 ? 1 : 0)}:{aidt[7]:X2}");
        }

        return value ? "1:00" : "0:00";
    }

    private static string ExtractNpcAidtNoSlowApproachKey(
        INpcGetter npc,
        bool value,
        SemanticEvaluationContext context)
    {
        if (TryGetSubrecordPayload(context, SigAidt, out var aidt) && aidt.Length >= 24 && npc.FormVersion >= 29)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{(aidt[20] != 0 ? 1 : 0)}:{aidt[21]:X2}{aidt[22]:X2}{aidt[23]:X2}");
        }

        return value ? "1:000000" : "0:000000";
    }

    // =========================================================================
    // Minimal Fallout 4 Major-Record Subrecord Reader (ValidationSlice fallback)
    // =========================================================================

    private static uint MakeSignature(char c0, char c1, char c2, char c3)
        => (uint)c0 | ((uint)c1 << 8) | ((uint)c2 << 16) | ((uint)c3 << 24);

    private static bool TryGetSubrecordPayload(
        SemanticEvaluationContext context,
        uint targetSignature,
        out ReadOnlySpan<byte> payload)
    {
        payload = default;
        if (!TryGetUncompressedRecordBody(context, out var body))
        {
            return false;
        }

        return TryFindSingleSubrecordInBody(body, targetSignature, out payload);
    }

    private static bool TryGetUncompressedRecordBody(
        SemanticEvaluationContext context,
        out byte[] body)
    {
        body = [];
        var slice = context.ValidationSlice;
        if (slice is null || slice.RawRecordBytes.Length < Fallout4MajorRecordHeaderLength)
        {
            return false;
        }

        var raw = slice.RawRecordBytes.Span;
        var dataSize = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(4, 4));
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(8, 4));
        if (Fallout4MajorRecordHeaderLength + (long)dataSize > raw.Length)
        {
            return false;
        }

        var rawBody = raw.Slice(Fallout4MajorRecordHeaderLength, (int)dataSize);
        if ((flags & CompressedMajorRecordFlag) == 0)
        {
            body = rawBody.ToArray();
            return true;
        }

        if (rawBody.Length < 4)
        {
            return false;
        }

        var uncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(rawBody.Slice(0, 4));
        if (uncompressedSize > 64u * 1024u * 1024u)
        {
            return false;
        }

        try
        {
            using var compressedStream = new MemoryStream(rawBody.Slice(4).ToArray(), writable: false);
            using var zlib = new ZLibStream(compressedStream, CompressionMode.Decompress);
            var decompressed = new byte[uncompressedSize];
            zlib.ReadExactly(decompressed);
            body = decompressed;
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return false;
        }
    }

    private static bool TryFindSingleSubrecordInBody(
        ReadOnlySpan<byte> body,
        uint targetSignature,
        out ReadOnlySpan<byte> payload)
    {
        var pos = 0;
        uint? pendingXxxxLength = null;

        while (pos + 6 <= body.Length)
        {
            var sig = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(pos, 4));
            var len16 = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(pos + 4, 2));
            pos += 6;

            if (sig == SigXxxx && len16 == 4 && pos + 4 <= body.Length)
            {
                pendingXxxxLength = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(pos, 4));
                pos += 4;
                continue;
            }

            var len = pendingXxxxLength ?? len16;
            pendingXxxxLength = null;

            if (pos + (long)len > body.Length)
            {
                break;
            }

            if (sig == targetSignature)
            {
                payload = body.Slice(pos, (int)len);
                return true;
            }

            pos += (int)len;
        }

        payload = default;
        return false;
    }

    private static List<byte[]> EnumerateSubrecordsInBody(ReadOnlySpan<byte> body, uint targetSignature)
    {
        var results = new List<byte[]>();
        var pos = 0;
        uint? pendingXxxxLength = null;

        while (pos + 6 <= body.Length)
        {
            var sig = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(pos, 4));
            var len16 = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(pos + 4, 2));
            pos += 6;

            if (sig == SigXxxx && len16 == 4 && pos + 4 <= body.Length)
            {
                pendingXxxxLength = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(pos, 4));
                pos += 4;
                continue;
            }

            var len = pendingXxxxLength ?? len16;
            pendingXxxxLength = null;

            if (pos + (long)len > body.Length)
            {
                break;
            }

            if (sig == targetSignature)
            {
                results.Add(body.Slice(pos, (int)len).ToArray());
            }

            pos += (int)len;
        }

        return results;
    }
}
