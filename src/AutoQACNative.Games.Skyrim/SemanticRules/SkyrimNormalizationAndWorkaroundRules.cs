using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using AutoQACNative.Core.Adapters.SemanticComparison;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Skyrim.Assets;
using Mutagen.Bethesda.Strings;
using Noggog;

namespace AutoQACNative.Games.Skyrim.SemanticRules;

/// <summary>
/// Audited TES5Edit QAC (<c>gmSSE</c>) semantic ITM rules for Part A.7 (custom <c>ctToSortKey</c>
/// callbacks, lossy 2-decimal <c>wbDiv</c>/<c>wbDivF</c> quantization, active <c>SetAfterLoad</c>
/// in-memory normalizations, and <c>SetOptionalFrom</c>/<c>esOptionalAndMissing</c>) and Part A.8
/// (all 4 unremapped <c>&lt;ByteArray&gt;</c> FormIDs, opaque <c>wbString</c> byte arrays, and all
/// 12 confirmed Mutagen <c>0.54.4</c> <c>Mutagen.Bethesda.Skyrim</c> schema/parser workarounds).
/// </summary>
internal static class SkyrimNormalizationAndWorkaroundRules
{
    /// <summary>
    /// Live bit mask for <see cref="IWeaponDataGetter.Flags"/> combining TES5Edit A.4.1
    /// <c>aFlagsToIgnore</c> (<c>DNAM\Flags</c> bits <c>[1,2,4,6]</c> = <c>0x0056</c>,
    /// <c>DNAM\Flags2</c> bits <c>[2,8]</c> shifted <c>&lt;&lt; 16</c> = <c>0x0104_0000</c>)
    /// with A.7.3 <c>wbWEAPAfterLoad</c> random CK flag clearing (<c>0x0040</c> and <c>0x0100_0000</c>).
    /// </summary>
    internal const ulong WeaponDataLiveFlagsMask = 0xFEFB_FFA9UL;

    /// <summary>
    /// Lossy <c>wbDiv(1000, 2)</c> quantization parameters for <c>NPC_.ACBS\Level Mult</c>.
    /// </summary>
    private static readonly SemanticDivRule LevelMultDivRule = new(Divisor: 1000.0, Precision: 2);

    private const uint CompressedMajorRecordFlag = 0x0004_0000u;
    private const int SkyrimMajorRecordHeaderLength = 24;
    private static readonly uint SigAlst = MakeSignature('A', 'L', 'S', 'T');
    private static readonly uint SigAlls = MakeSignature('A', 'L', 'L', 'S');
    private static readonly uint SigAled = MakeSignature('A', 'L', 'E', 'D');
    private static readonly uint SigCoct = MakeSignature('C', 'O', 'C', 'T');
    private static readonly uint SigXxxx = MakeSignature('X', 'X', 'X', 'X');

    /// <summary>
    /// Registers all audited Part A.7 and Part A.8 rules into <paramref name="builder"/>.
    /// </summary>
    internal static void Register(SemanticRuleRegistryBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        RegisterCustomSortKeyRules(builder);
        RegisterLossyDivQuantizationRules(builder);
        RegisterAfterLoadNormalizationRules(builder);
        RegisterOptionalAndMissingRules(builder);
        RegisterByteArrayFormIdAndStringRules(builder);
        RegisterMutagenWorkaroundRules(builder);
    }

    // =========================================================================
    // Part A.7.1: Custom ctToSortKey Callbacks (6 audited callbacks in gmSSE)
    // =========================================================================

    private static void RegisterCustomSortKeyRules(SemanticRuleRegistryBuilder builder)
    {
        // A.7.1 #1 (wbEdgeToStr0/1/2, TES5:5501-5503, Common:3759-3799),
        // A.7.1 #2 (wbVertexToStr0/1/2, TES5:5498-5500, Common:4528-4557),
        // AND Mutagen 0.54.4 Workaround #7 (INavmeshTriangleGetter.Vertices signed P3Int16 -> ushort):
        // Compare NAVM.NVNM.Triangles by dereferencing Vertices[(ushort)v] into normalized P3Float keys
        // and dereferencing external edges (Flags & (1 << edge) != 0) through NVNM.EdgeLinks into
        // (EdgeLink.Mesh.FormKey, EdgeLink.TriangleIndex), so reindexing EdgeLinks evaluates as ITM.
        builder.ForRecord<INavigationMeshDataGetter>(r => r
            .CustomKey(static x => x.Triangles, ExtractNavmeshTrianglesKey));

        // A.7.1 #3 (wbClmtTime, Common:3546-3556) AND Mutagen 0.54.4 Workaround #8 (Climate.cs:51-54):
        // TimeOnly has no built-in leaf adapter; fold 10-minute slot bytes via while (b > 143) b -= 143.
        builder.ForRecord<IClimateGetter>(r => r
            .CustomKey(static x => x.SunriseBegin, ExtractClimateTimeKey)
            .CustomKey(static x => x.SunriseEnd, ExtractClimateTimeKey)
            .CustomKey(static x => x.SunsetBegin, ExtractClimateTimeKey)
            .CustomKey(static x => x.SunsetEnd, ExtractClimateTimeKey));

        // A.7.1 #4 (wbConditionStringToStr, TES5:3912, Common:3613):
        // Mutagen already replaces the cpIgnore 4-byte placeholder int with CIS1/CIS2 string properties
        // (and A.3.3 ignores FirstUnused*/SecondUnused* placeholders). No separate rule needed.

        // A.7.1 #5 (wbConditionTypeToStr, TES5:3976, Common:3673):
        // ctToSortKey emits IntToHex64(aInt, 2), which is a 1:1 bijection with Mutagen's
        // Condition.CompareOperator (bits 0xE0) + Condition.Flags (bits 0x1F). No separate rule needed.

        // A.7.1 #6 (wbVTXTPosition, Common:4580-4587):
        // LAND.VTXT.Position formats row-major hex IntToHex64(pos div 17, 2) + IntToHex64(pos mod 17, 2),
        // composing cleanly with SortedArray(IAlphaLayerGetter.AlphaLayerData) in A.1.
        builder.ForRecord<IAlphaLayerDataGetter>(r => r
            .CustomKey(static x => x.Position, ExtractVtxtPositionKey));
    }

    // =========================================================================
    // Part A.7.2: Lossy 2-Decimal wbDiv / wbDivF Quantization (gmSSE)
    // =========================================================================

    private static void RegisterLossyDivQuantizationRules(SemanticRuleRegistryBuilder builder)
    {
        // A.7.2 #1: INFO.ENAM\Reset Hours (TES5:7777, itU16 wbDivF(2730.625, 2) — LOSSY!)
        // Mutagen pre-divides raw UShort by 65535 * 24 (= raw / 2730.625); multiple raw uint16 values
        // round-trip through 2-decimal text to identical xEdit sort keys.
        builder.ForRecord<IDialogResponseFlagsGetter>(r => r
            .DivQuantized(static x => x.ResetHours, divisor: 2730.625, precision: 2));

        // A.7.2 #2 + A.7.3 #1: NPC_.ACBS\Level Mult (TES5:8324, itU16 wbDiv(1000, 2) — LOSSY!)
        // + wbACBSLevelMultAfterLoad (Common:897-910) clamps raw uint16 to [100, 10000] ([0.10f, 10.00f]).
        // Register both DivQuantized metadata and the combined clamp+quantize CustomKey.
        builder.ForRecord<IPcLevelMultGetter>(r => r
            .DivQuantized(static x => x.LevelMult, divisor: 1000.0, precision: 2)
            .CustomKey(static x => x.LevelMult, ExtractClampedQuantizedLevelMultKey));

        // Note: The remaining 8 active wbDiv fields in gmSSE (ARMO.DNAM ArmorRating, MUSC.PNAM
        // DuckingDecibel, SNDR.BNAM StaticAttenuation, SNCT.VNAM/UNAM, REVB.DATA DecayHfRatio,
        // NPC_.TINV InterpolationValue, PACK.PSDT ScheduleDurationInMinutes) use default 6-digit (or
        // 4-digit for /60) precision and are bijective/lossless. RGDL.RAFD is missing in Mutagen (§8.1).
    }

    // =========================================================================
    // Part A.7.3: Active SetAfterLoad In-Memory Normalizations (gmSSE)
    // =========================================================================

    private static void RegisterAfterLoadNormalizationRules(SemanticRuleRegistryBuilder builder)
    {
        // A.7.3 #1: NPC_.ACBS.LevelMult (wbACBSLevelMultAfterLoad, Common:897-910)
        // Registered above alongside wbDiv(1000, 2) on IPcLevelMultGetter.LevelMult.

        // A.7.3 #2: AVIF.CNAM (wbAVIFSkillAfterLoad, Common:912-923, TES5:6106)
        // Clamps uint32 values > 3 to 0 on raw <ByteArray> IActorValueInformationGetter.CNAM.
        builder.ForRecord<IActorValueInformationGetter>(r => r
            .CustomKey(static x => x.CNAM, ExtractAvifSkillCategoryKey));

        // A.7.3 #3: CELL.XCLW (wbCELLAfterLoad, TES5:1702-1742, 4393)
        // (a) 1-byte DATA -> 2-byte flags already handled by Mutagen Cell.cs:613.
        // (b) If HasWater (0x02) and XCLW is absent, synthesizes XCLW = Default (float.MaxValue / 0x7F7FFFFF).
        // (c) If XCLW == Min (-float.MaxValue / 0xFF7FFFFF), normalizes to 0.0f.
        // Composes cleanly with IgnoreWhen(IsInteriorCell) registered by SkyrimVisibilityFlagAndStringRules.
        builder.ForRecord<ICellGetter>(r => r
            .CustomKey(static x => x.WaterHeight, ExtractCellWaterHeightKey));

        // A.7.3 #4: DOBJ.DNAM (wbDOBJObjectsAfterLoad, Common:925-948, TES5:6963)
        // Drops entries whose Use == 0 while preserving SortedArray on IDefaultObjectManagerGetter.Objects
        // and cpNormalIgnoreEmpty on IDefaultObjectGetter.Use/.Object.
        builder.ForRecord<IDefaultObjectGetter>(r => r
            .DontShowWhen(static x => x.Use, static x => x.Use.TypeInt == 0)
            .DontShowWhen(static x => x.Object, static x => x.Use.TypeInt == 0));

        // A.7.3 #5: EFIT (wbEFITAfterLoad, TES5:1789-1820) — verified no-op in gmSSE (no Actor Value field).

        // A.7.3 #6: MESG.TNAM (wbMESGAfterLoad, Common:1053-1069, TES5:6547)
        // When DNAM & 1 != 0 (MessageBox), strips TNAM (DisplayTime). Uses IgnoreWhen so it composes
        // without conflict alongside DontShowWhen (wbMESGTNAMDontShow) in visibility rules.
        builder.ForRecord<IMessageGetter>(r => r
            .IgnoreWhen(static x => x.DisplayTime, static x => x.Flags.HasFlag(Message.Flag.MessageBox)));

        // A.7.3 #7: NAVI.NVMI (wbNAVINavmeshInfosAfterLoad, Common:1071-1107) — NAVI is NeverItm in QAC.

        // A.7.3 #8: PACK.PSDT.Date (wbPACKDateAfterLoad, Common:1109-1138, TES5:8528)
        // Clamps ScheduleDate to [0, maxDayForMonth] (28 for Feb, 30 for Apr/Jun/Sep/Nov, 31 otherwise;
        // FormVersion < 122 increments 0-based ScheduleMonth by +1).
        builder.ForRecord<IPackageGetter>(r => r
            .CustomKey(static x => x.ScheduleDate, ExtractClampedPackageDateKey));

        // A.7.3 #9: PACK.CNAM Bool (wbPACKDataBoolAfterLoad, Common:1140-1151)
        // Mutagen IPackageDataBoolGetter.Data is CLR bool (already normalizes any nonzero byte to true).

        // A.7.3 #10: PERK.DATA.NumRanks (wbPERKNumRanksAfterLoad, Common:1153-1165, TES5:5911)
        // Normalizes NumRanks == 0 to 1.
        builder.ForRecord<IPerkGetter>(r => r
            .CustomKey(static x => x.NumRanks, ExtractNormalizedPerkNumRanksKey));

        // A.7.3 #11: REFR (wbREFRAfterLoad, TES5:1589-1608, 9882)
        // When XLOC exists: normalizes XLOC\Level == 0 -> 1 (LockLevel.Novice) AND removes XPTL (RoomPortal).
        builder.ForRecord<ILockDataGetter>(r => r
            .CustomKey(static x => x.Level, ExtractNormalizedLockLevelKey));
        builder.ForRecord<IPlacedObjectGetter>(r => r
            .DontShowWhen(static x => x.RoomPortal, static x => x.Lock is not null));

        // A.7.3 #12: REGN.RPLD (wbRPLDAfterLoad, Common:1225-1255, 9492)
        // Canonicalizes polygon vertex order: reverses RegionPointListData if first.X > last.X
        // (or first.X == last.X && first.Y > last.Y).
        builder.ForRecord<IRegionAreaGetter>(r => r
            .CustomKey(static x => x.RegionPointListData, ExtractCanonicalRegionPointsKey));

        // A.7.3 #13: SCRL.SPIT (wbScrollTypeAfterLoad & wbScrollCastAfterLoad, Common:1257-1281, TES5:10058, 10065)
        // Forces Type = 0 (Spell) and CastType = 3 (Scroll) on every SCRL on load, so neither field
        // can ever differ semantically between Master and Override.
        builder.ForRecord<IScrollGetter>(r => r
            .Ignore(static x => x.Type)
            .Ignore(static x => x.CastType));

        // A.7.3 #14: WEAP.DNAM (wbWEAPAfterLoad, TES5:1615-1649, 10561)
        // Clears random CK-corrupted flags DNAM\Flags bit 6 (0x0040) and DNAM\Flags2 bit 8 (0x0100 << 16
        // in Mutagen's merged WeaponData.Flag), combined with A.4.1 aFlagsToIgnore (0x0056 | 0x0104_0000).
        builder.ForRecord<IWeaponDataGetter>(r => r
            .FlagMask(static x => x.Flags, WeaponDataLiveFlagsMask));

        // A.7.3 #15: WRLD (wbWorldAfterLoad -> wbWorldAfterSet, TES5:10719, Common:1312-1343, 1681-1756)
        // When Parent Worldspace is set, Parent.Flags prunes inherited subrecords before conflict comparison:
        // UseLandData (0x01) -> DNAM (LandDefaults),
        // UseLodData (0x02) -> LOD Data (NAM3 LodWater, NAM4 LodWaterHeight),
        // UseMapData (0x04) -> ICON (MapImage), MNAM (MapData),
        // UseWaterData (0x08) -> NAM2 (Water),
        // UseClimateData (0x10) -> CNAM (Climate).
        builder.ForRecord<IWorldspaceGetter>(r => r
            .DontShowWhen(static x => x.LandDefaults, static x => HasParentFlag(x, WorldspaceParent.Flag.UseLandData))
            .DontShowWhen(static x => x.LodWater, static x => HasParentFlag(x, WorldspaceParent.Flag.UseLodData))
            .DontShowWhen(static x => x.LodWaterHeight, static x => HasParentFlag(x, WorldspaceParent.Flag.UseLodData))
            .DontShowWhen(static x => x.MapImage, static x => HasParentFlag(x, WorldspaceParent.Flag.UseMapData))
            .DontShowWhen(static x => x.MapData, static x => HasParentFlag(x, WorldspaceParent.Flag.UseMapData))
            .DontShowWhen(static x => x.Water, static x => HasParentFlag(x, WorldspaceParent.Flag.UseWaterData))
            .DontShowWhen(static x => x.Climate, static x => HasParentFlag(x, WorldspaceParent.Flag.UseClimateData)));
    }

    // =========================================================================
    // Part A.7.4: SetOptionalFrom (esOptionalAndMissing — 38 audited structs)
    // =========================================================================

    private static void RegisterOptionalAndMissingRules(SemanticRuleRegistryBuilder builder)
    {
        // Common (4): wbAmbientColors (from 1), wbCellGrid (from 2), wbLeveledListEntry (from 3)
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
            .OptionalAndMissing(static x => x.Count));
        builder.ForRecord<ILeveledNpcEntryDataGetter>(r => r
            .OptionalAndMissing(static x => x.Count));
        builder.ForRecord<ILeveledSpellEntryDataGetter>(r => r
            .OptionalAndMissing(static x => x.Count));

        // TES5 (34): XLKR (from 1), XPWR (from 1), BODT/BOD2 (from 3), fragmented VMADs (from 3),
        // AMMO.DATA (from 4), CELL.XCLL (from 11), SPGD.DATA (from 10), CSTY CSGD/CSME/CSCR/CSLR (from 0),
        // EFSH.DATA (from 0), ENCH.ENIT (from 8), FACT.CRVA (from 7), PROJ.DATA (from 22),
        // EXPL.DATA (from 10), IMGS.DNAM (from 3), CAMS.DATA (from 8), IPCT.DATA (from 4),
        // MATO.DATA (from 8), RACE wbPHWT/DATA (from 8 / 29), REFR XLOC/XLTW/XRGB, STAT.DNAM (from 2),
        // WATR.DNAM (from 36), plus WRLD.MNAM Break tail.
        builder.ForRecord<ILinkedReferencesGetter>(r => r
            .OptionalAndMissing(static x => x.Reference));

        builder.ForRecord<IWaterReflectionGetter>(r => r
            .OptionalAndMissing(static x => x.Type));

        builder.ForRecord<IBodyTemplateGetter>(r => r
            .OptionalAndMissing(static x => x.ArmorType));

        builder.ForRecord<IDialogResponsesAdapterGetter>(r => r
            .OptionalAndMissing(static x => x.ScriptFragments));
        builder.ForRecord<IPackageAdapterGetter>(r => r
            .OptionalAndMissing(static x => x.ScriptFragments));
        builder.ForRecord<IPerkAdapterGetter>(r => r
            .OptionalAndMissing(static x => x.ScriptFragments));
        builder.ForRecord<IQuestAdapterGetter>(r => r
            .OptionalAndMissing(static x => x.ExtraBindDataVersion)
            .OptionalAndMissing(static x => x.FileName)
            .OptionalAndMissing(static x => x.Fragments)
            .OptionalAndMissing(static x => x.Aliases));
        builder.ForRecord<ISceneAdapterGetter>(r => r
            .OptionalAndMissing(static x => x.ScriptFragments));

        builder.ForRecord<IAmmunitionGetter>(r => r
            .OptionalAndMissing(static x => x.Weight));

        builder.ForRecord<ICellLightingGetter>(r => r
            .OptionalAndMissing(static x => x.FogFarColor)
            .OptionalAndMissing(static x => x.FogMax)
            .OptionalAndMissing(static x => x.LightFadeBegin)
            .OptionalAndMissing(static x => x.LightFadeEnd)
            .OptionalAndMissing(static x => x.Inherits));

        builder.ForRecord<IShaderParticleGeometryGetter>(r => r
            .OptionalAndMissing(static x => x.BoxSize)
            .OptionalAndMissing(static x => x.ParticleDensity));

        // CSTY CSGD/CSME/CSCR/CSLR (SetOptionalFrom(0))
        builder.ForRecord<ICombatStyleGetter>(r => r
            .OptionalAndMissing(static x => x.OffensiveMult)
            .OptionalAndMissing(static x => x.DefensiveMult)
            .OptionalAndMissing(static x => x.GroupOffensiveMult)
            .OptionalAndMissing(static x => x.EquipmentScoreMultMelee)
            .OptionalAndMissing(static x => x.EquipmentScoreMultMagic)
            .OptionalAndMissing(static x => x.EquipmentScoreMultRanged)
            .OptionalAndMissing(static x => x.EquipmentScoreMultShout)
            .OptionalAndMissing(static x => x.EquipmentScoreMultUnarmed)
            .OptionalAndMissing(static x => x.EquipmentScoreMultStaff)
            .OptionalAndMissing(static x => x.AvoidThreatChance)
            .OptionalAndMissing(static x => x.Melee)
            .OptionalAndMissing(static x => x.CloseRange)
            .OptionalAndMissing(static x => x.LongRangeStrafeMult)
            .OptionalAndMissing(static x => x.Flight));

        builder.ForRecord<ICombatStyleMeleeGetter>(r => r
            .OptionalAndMissing(static x => x.AttackStaggeredMult)
            .OptionalAndMissing(static x => x.PowerAttackStaggeredMult)
            .OptionalAndMissing(static x => x.PowerAttackBlockingMult)
            .OptionalAndMissing(static x => x.BashMult)
            .OptionalAndMissing(static x => x.BashRecoilMult)
            .OptionalAndMissing(static x => x.BashAttackMult)
            .OptionalAndMissing(static x => x.BashPowerAttackMult)
            .OptionalAndMissing(static x => x.SpecialAttackMult));

        builder.ForRecord<ICombatStyleCloseRangeGetter>(r => r
            .OptionalAndMissing(static x => x.CircleMult)
            .OptionalAndMissing(static x => x.FallbackMult)
            .OptionalAndMissing(static x => x.FlankDistance)
            .OptionalAndMissing(static x => x.StalkTime));

        builder.ForRecord<ICombatStyleFlightGetter>(r => r
            .OptionalAndMissing(static x => x.HoverChance)
            .OptionalAndMissing(static x => x.DiveBombChance)
            .OptionalAndMissing(static x => x.GroundAttackChance)
            .OptionalAndMissing(static x => x.HoverTime)
            .OptionalAndMissing(static x => x.GroundAttackTime)
            .OptionalAndMissing(static x => x.PerchAttackChance)
            .OptionalAndMissing(static x => x.PerchAttackTime)
            .OptionalAndMissing(static x => x.FlyingAttackChance));

        // EFSH.DATA (SetOptionalFrom(0) — Break tails including AmbientSound FormLink & color/scale/flag tails)
        builder.ForRecord<IEffectShaderGetter>(r => r
            .OptionalAndMissing(static x => x.AmbientSound)
            .OptionalAndMissing(static x => x.FillColorKey2)
            .OptionalAndMissing(static x => x.FillColorKey3)
            .OptionalAndMissing(static x => x.FillColorKey1Scale)
            .OptionalAndMissing(static x => x.FillColorKey2Scale)
            .OptionalAndMissing(static x => x.FillColorKey3Scale)
            .OptionalAndMissing(static x => x.FillColorKey1Time)
            .OptionalAndMissing(static x => x.FillColorKey2Time)
            .OptionalAndMissing(static x => x.FillColorKey3Time)
            .OptionalAndMissing(static x => x.ColorScale)
            .OptionalAndMissing(static x => x.BirthPositionOffset)
            .OptionalAndMissing(static x => x.BirthPositionOffsetRangePlusMinus)
            .OptionalAndMissing(static x => x.ParticleAnimatedStartFrame)
            .OptionalAndMissing(static x => x.ParticleAnimatedStartFrameVariation)
            .OptionalAndMissing(static x => x.ParticleAnimatedEndFrame)
            .OptionalAndMissing(static x => x.ParticleAnimatedLoopStartFrame)
            .OptionalAndMissing(static x => x.ParticleAnimatedLoopStartVariation)
            .OptionalAndMissing(static x => x.ParticleAnimatedFrameCount)
            .OptionalAndMissing(static x => x.ParticleAnimatedFrameCountVariation)
            .OptionalAndMissing(static x => x.Flags)
            .OptionalAndMissing(static x => x.FillTextureScaleU)
            .OptionalAndMissing(static x => x.FillTextureScaleV)
            .OptionalAndMissing(static x => x.SceneGraphEmitDepthLimit));

        builder.ForRecord<IObjectEffectGetter>(r => r
            .OptionalAndMissing(static x => x.WornRestrictions));

        builder.ForRecord<ICrimeValuesGetter>(r => r
            .OptionalAndMissing(static x => x.StealMult)
            .OptionalAndMissing(static x => x.Escape)
            .OptionalAndMissing(static x => x.Werewolf));

        builder.ForRecord<IProjectileGetter>(r => r
            .OptionalAndMissing(static x => x.DecalData)
            .OptionalAndMissing(static x => x.CollisionLayer));

        builder.ForRecord<IExplosionGetter>(r => r
            .OptionalAndMissing(static x => x.VerticalOffsetMult)
            .OptionalAndMissing(static x => x.Flags)
            .OptionalAndMissing(static x => x.SoundLevel));

        builder.ForRecord<IImageSpaceDepthOfFieldGetter>(r => r
            .OptionalAndMissing(static x => x.BlurRadius)
            .OptionalAndMissing(static x => x.Sky));

        builder.ForRecord<ICameraShotGetter>(r => r
            .OptionalAndMissing(static x => x.MinTime)
            .OptionalAndMissing(static x => x.TargetPercentBetweenActors)
            .OptionalAndMissing(static x => x.NearTargetDistance));

        builder.ForRecord<IImpactGetter>(r => r
            .OptionalAndMissing(static x => x.SoundLevel)
            .OptionalAndMissing(static x => x.NoDecalData)
            .OptionalAndMissing(static x => x.Result));

        builder.ForRecord<IMaterialObjectGetter>(r => r
            .OptionalAndMissing(static x => x.NormalDampener)
            .OptionalAndMissing(static x => x.SinglePassColor)
            .OptionalAndMissing(static x => x.Flags)
            .OptionalAndMissing(static x => x.HasSnow));

        builder.ForRecord<IRaceGetter>(r => r
            .OptionalAndMissing(static x => x.MountData));

        builder.ForRecord<ILockDataGetter>(r => r
            .OptionalAndMissing(static x => x.Flags));

        builder.ForRecord<IStaticGetter>(r => r
            .OptionalAndMissing(static x => x.Flags));

        builder.ForRecord<IWaterGetter>(r => r
            .OptionalAndMissing(static x => x.NoiseFlowmapScale));

        builder.ForRecord<IWorldspaceMapGetter>(r => r
            .OptionalAndMissing(static x => x.CameraMinHeight)
            .OptionalAndMissing(static x => x.CameraMaxHeight)
            .OptionalAndMissing(static x => x.CameraInitialPitch));
    }

    // =========================================================================
    // Part A.8.4: All 4 Unremapped <ByteArray> FormIDs + <ByteArray> wbStrings
    // =========================================================================

    private static void RegisterByteArrayFormIdAndStringRules(SemanticRuleRegistryBuilder builder)
    {
        // <ByteArray> FormID #1: NAVI.NVSI (TES5:5673) — SORTED wbArrayS of NAVM FormIDs.
        // Note: NAVI is NeverItm in QAC, but NVSI is still registered so registry/normalizer parity is complete.
        builder.ForRecord<INavigationMeshInfoMapGetter>(r => r
            .FormIdByteArray(static x => x.NVSI, isSorted: true));

        // <ByteArray> FormID #2: REFR.XORD (TES5:9652) — 4x REFR FormIDs (Right, Left, Bottom, Top; unsorted).
        builder.ForRecord<IPlacedObjectGetter>(r => r
            .FormIdByteArray(static x => x.XORD, isSorted: false));

        // <ByteArray> FormID #3: PACK.TPIC (TES5:8581) — 1x DIAL FormID (unsorted).
        builder.ForRecord<IPackageDataTopicGetter>(r => r
            .FormIdByteArray(static x => x.TPIC, isSorted: false));

        // <ByteArray> FormID #4: WATR.GNAM (TES5:10420-10424) — 3x WATR FormIDs (Daytime, Nighttime,
        // Underwater; LIVE cpNormal despite "(Unused)" in label; unsorted).
        builder.ForRecord<IWaterGetter>(r => r
            .FormIdByteArray(static x => x.GNAM, isSorted: false));

        // A.8.4 Opaque <ByteArray> wbStrings on WTHR (TES5:10566-10569: Old Cloud Textures Layers 0..3):
        // xEdit defines DNAM/CNAM/ANAM/BNAM as case-insensitive null-terminated wbString, not raw bytes.
        builder.ForRecord<IWeatherGetter>(r => r
            .CustomKey(static x => x.DNAM, ExtractCaseInsensitiveNullTerminatedStringKey)
            .CustomKey(static x => x.CNAM, ExtractCaseInsensitiveNullTerminatedStringKey)
            .CustomKey(static x => x.ANAM, ExtractCaseInsensitiveNullTerminatedStringKey)
            .CustomKey(static x => x.BNAM, ExtractCaseInsensitiveNullTerminatedStringKey));
    }

    // =========================================================================
    // Part A.8.3: All 12 Confirmed Mutagen 0.54.4 Skyrim SE/AE Workarounds
    // =========================================================================

    private static void RegisterMutagenWorkaroundRules(SemanticRuleRegistryBuilder builder)
    {
        // Workaround #1: IPerkQuestEffectGetter.Stage / .Unknown (Perk.xml:40-41 vs TES5:5928-5929)
        // Mutagen reads itU16 Quest Stage + wbUnused(2) as UInt8 Stage + ByteArray(3) Unknown.
        // Unknown[0] is the LIVE high byte of Quest Stage; ONLY Unknown[1..2] are wbUnused(2).
        builder.ForRecord<IPerkQuestEffectGetter>(r => r
            .CustomKey(static x => x.Unknown, ExtractPerkQuestEffectStageHighByteKey));

        // Workaround #2: IEnableParentReferenceGetter.Grid (Location.xml:106 vs TES5:6400-6418, ACEP/LCEP)
        // Mutagen parses Flags (itU8) + wbUnused(3) as P2Int16 Grid with swapCoords="true"
        // (P2Int16BinaryTranslation reads bytes 0..1 into Y and bytes 2..3 into X).
        // Compare ONLY raw byte 0 = (byte)(Grid.Y & 0xFF) and ignore all 3 wbUnused padding bytes.
        builder.ForRecord<IEnableParentReferenceGetter>(r => r
            .CustomKey(static x => x.Grid, ExtractEnableParentFlagsByteKey));

        // Workaround #3: IWeaponGetter.Unused (WEAP.NNAM, Weapon.xml:29 vs TES5:10460)
        // Named "Unused" (ReadOnlyMemorySlice<byte>?), but xEdit defines wbString(NNAM, 'Embedded Weapon Node'):
        // LIVE case-insensitive null-terminated string, NOT unused!
        builder.ForRecord<IWeaponGetter>(r => r
            .CustomKey(static x => x.Unused, ExtractCaseInsensitiveNullTerminatedStringKey));

        // Workaround #4: ISoundDescriptorGetter.String (SNDR.FNAM, SoundDescriptor.xml:12 vs TES5:7504-7512)
        // Modeled as ITranslatedStringGetter? (translated="Normal"), whereas xEdit defines
        // wbBelowVersion(35, FNAM, wbInteger('Flags', itU32, wbFlags(...))).
        // Ignore when FormVersion >= 35 (also paired with IgnoreWhen in SkyrimVisibilityFlagAndStringRules);
        // compare raw 4-byte uint32 flags (StringsKey when localized, byte-exact Latin-1 when non-localized)
        // when FormVersion < 35.
        builder.ForRecord<ISoundDescriptorGetter>(r => r
            .CustomKey(static x => x.String, ExtractSoundDescriptorFnamFlagsKey));

        // Workaround #5: IQuestGetter.Description (QUST.NNAM root, Quest.xml:28 vs TES5:8934)
        // Modeled as ITranslatedStringGetter? (translated="DL"), whereas xEdit defines plain non-localized
        // case-insensitive wbString(NNAM, 'Description'). (Idempotent with SkyrimVisibilityFlagAndStringRules.)
        builder.ForRecord<IQuestGetter>(r => r
            .CaseInsensitiveTranslatedString(static x => x.Description));

        // Workaround #6: IWeatherGetter.CloudTextures (Weather.cs:63, 406 vs Common:9727-9758)
        // WeatherBinaryOverlay._cloudTextures allocates 29 elements (00TX..L0TX) while xEdit defines 32
        // (00TX..O0TX); layers 29-31 throw during overlay parse (fail-safe non-ITM in slice materialization).
        // Compare all present cloud texture slots via case-insensitive GivenPath with null/empty parity.
        builder.ForRecord<IWeatherGetter>(r => r
            .CustomKey(static x => x.CloudTextures, ExtractWeatherCloudTexturesKey));

        // Workaround #7: INavmeshTriangleGetter.Vertices (NavigationMesh.xml:47 vs TES5:5498-5500)
        // Signed P3Int16 instead of itU16 -> handled in RegisterCustomSortKeyRules via
        // INavigationMeshDataGetter.Triangles CustomKey casting (ushort) before vertex dereference
        // (alongside wbVertexToStr0/1/2 and wbEdgeToStr0/1/2).

        // Workaround #8: IClimateGetter Sunrise/Sunset (Climate.cs:51-54 vs Common:3546-3556)
        // Mutagen throws ArgumentException for raw byte > 144 (fail-safe non-ITM on overlay) and wraps 144 -> 00:00
        // instead of xEdit's while (aInt > 143) aInt -= 143 -> handled in RegisterCustomSortKeyRules via
        // ExtractClimateTimeKey / FoldClimateTimeByte.

        // Workaround #9: PartialForm (0x4000) omitted from ALL Skyrim XMLs (0 XMLs set partialForm="true").
        // Core CompiledSemanticItmComparator inspects (MajorRecordFlagsRaw & 0x4000) != 0 directly whenever
        // SupportsPartialForm is registered on CELL, DIAL, and WRLD. (Idempotent with visibility rules.)
        builder.ForRecord<ICellGetter>(r => r
            .SupportsPartialForm(static x => x.EditorID));
        builder.ForRecord<IDialogTopicGetter>(r => r
            .SupportsPartialForm(static x => x.EditorID));
        builder.ForRecord<IWorldspaceGetter>(r => r
            .SupportsPartialForm(
                static x => x.EditorID,
                static x => x.ObjectBoundsMin,
                static x => x.ObjectBoundsMax,
                static x => x.OffsetData));

        // Workaround #10: CellBinaryOverlay.CustomEnd interleaved-NAVM overwrite bug (Cell.cs:568-578)
        // + A.8.5 GRUP child collections embedded on container MajorRecords.
        // Neutralized by ExcludeChildGroups (so CELL/WRLD/DIAL compare only their own subrecords while
        // child NAVM/REFR/LAND/INFO records are materialized directly from RecordLocator slices in
        // SkyrimCleaningAdapter via NavigationMesh.CreateFromBinary). (Idempotent with visibility rules.)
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
                static x => x.Responses,
                static x => x.Timestamp));

        // Workaround #11: ColorBinaryType.NoAlphaFloat / AlphaFloat unclamped wrap-around
        // (Mutagen IBinaryStreamExt.GetColorByte checks f >= 255 instead of f >= 1.0f, wrapping (1.0f, 255.0f)
        // mod 256). Apply FloatColorChannel (Clamp(v * 255, 0, 255) rounded to 0 digits) on raw float color
        // channel IPlacedPrimitiveGetter.Unknown (LIVE wbFloatRGBA Alpha on REFR.XPRM, PlacedObject.xml:91).
        // (Idempotent with SkyrimFloatColorAndUnusedRules.)
        builder.ForRecord<IPlacedPrimitiveGetter>(r => r
            .FloatColorChannel(static x => x.Unknown));

        // Workaround #12: BodyTemplate.ActsLike44 (BodyTemplate.cs:46, 126)
        // Synthetic Mutagen serialization helper flag that does not exist in TES5Edit.
        // (Idempotent with SkyrimFloatColorAndUnusedRules.)
        builder.ForRecord<IBodyTemplateGetter>(r => r
            .Ignore(static x => x.ActsLike44));

        // Workaround #13: TREE.CNAM bytes [8..39] (Tree.xml:18 vs TES5:10181-10188)
        // Mutagen models the 8 middle wbFloat fields (Trunk/Front/Back/Side Amplitude,
        // Front/Back/Side Frequency, Leaf Flexibility) as an opaque 32-byte ByteArray (Unknown),
        // causing 1-ULP IEEE-754 float differences (e.g. Dragonborn TREE 0EF5A2/0EF5A3/0EF5A5)
        // to fail ITM comparison instead of normalizing at wbFloatDigits = 6.
        builder.ForRecord<ITreeGetter>(r => r
            .CustomKey(static x => x.Unknown, ExtractTreeCnamMiddleFloatsKey));

        // Workaround #14: INFO.PNAM virtual FillPNAM (TES5Edit/Core/wbImplementation.pas:28248-28274)
        // On load, SSEEdit fills absent PNAM on non-deleted INFOs from the immediately preceding
        // non-deleted INFO in the same DIAL's TopicChildren group (or 00000000 if first).
        // Emulate this read-only via context.ParentRecord (IDialogTopicGetter) without mutating disk bytes.
        builder.ForRecord<IDialogResponsesGetter>(r => r
            .CustomKey(static x => x.PreviousDialog, ExtractEffectiveInfoPreviousDialogKey));

        // Workaround #15: QUST Reference Alias wbCOCT (TES5Edit/Core/wbDefinitionsTES5.pas:2219, 8869)
        // wbCOCT is cpBenign (NOT cpIgnore), so an alias where Master omits COCT while Target writes COCT
        // (e.g. Dragonborn QUST 01F142 Alias 1) is ctConflictBenign (non-ITM on QUST) in SSEEdit.
        // Mutagen merges COCT into IQuestAliasGetter.Items and hides COCT presence; recover exact raw COCT
        // state per ALST alias from ValidationSlice when available.
        builder.ForRecord<IQuestAliasGetter>(r => r
            .CustomKey(static x => x.ID, ExtractQuestAliasIdWithCoctKey));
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

    private static string? ExtractClimateTimeKey(
        IClimateGetter _,
        TimeOnly time,
        SemanticEvaluationContext __)
    {
        var rawSlot = (time.Hour * 60 + time.Minute) / 10;
        return FoldClimateTimeByte(rawSlot).ToString("X4", CultureInfo.InvariantCulture);
    }

    private static string? ExtractVtxtPositionKey(
        IAlphaLayerDataGetter _,
        ushort position,
        SemanticEvaluationContext __)
        => string.Create(CultureInfo.InvariantCulture, $"{position / 17:X2}{position % 17:X2}");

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

    private static string? ExtractAvifSkillCategoryKey(
        IActorValueInformationGetter _,
        ReadOnlyMemorySlice<byte>? cnam,
        SemanticEvaluationContext __)
    {
        if (!cnam.HasValue)
        {
            return null;
        }

        var span = cnam.Value.Span;
        if (span.Length < 4)
        {
            return Convert.ToHexString(span);
        }

        var raw = BinaryPrimitives.ReadUInt32LittleEndian(span);
        var normalized = raw > 3u ? 0u : raw;
        return normalized.ToString("X8", CultureInfo.InvariantCulture);
    }

    private static string? ExtractCellWaterHeightKey(
        ICellGetter cell,
        float? waterHeight,
        SemanticEvaluationContext _)
    {
        float effective;
        if (!waterHeight.HasValue)
        {
            if (!cell.Flags.HasFlag(Cell.Flag.HasWater))
            {
                return null;
            }

            // wbCELLAfterLoad (TES5:1722-1725): synthesizes XCLW = 'Default' (float.MaxValue / 0x7F7FFFFF).
            effective = float.MaxValue;
        }
        else if (waterHeight.Value == -float.MaxValue)
        {
            // wbCELLAfterLoad (TES5:1729-1730): replaces XCLW = 'Min' (-float.MaxValue / 0xFF7FFFFF) with 0.0f.
            effective = 0.0f;
        }
        else
        {
            effective = waterHeight.Value;
        }

        return SemanticValueNormalizers.NormalizeFloatKey(effective, SemanticFloatRule.Default);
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

    private static string? ExtractNormalizedLockLevelKey(
        ILockDataGetter _,
        LockLevel level,
        SemanticEvaluationContext __)
    {
        var raw = unchecked((byte)level);
        var normalized = raw == 0 ? (byte)LockLevel.Novice : raw;
        return normalized.ToString("X2", CultureInfo.InvariantCulture);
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
        => worldspace.Parent is { } parent && parent.Flags.HasFlag(flag);

    private static string? ExtractPerkQuestEffectStageHighByteKey(
        IPerkQuestEffectGetter _,
        ReadOnlyMemorySlice<byte> unknownBytes,
        SemanticEvaluationContext __)
        => unknownBytes.Length > 0
            ? unknownBytes[0].ToString("X2", CultureInfo.InvariantCulture)
            : "00";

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

    private static string? ExtractCaseInsensitiveNullTerminatedStringKey<TRecord>(
        TRecord _,
        ReadOnlyMemorySlice<byte>? rawBytes,
        SemanticEvaluationContext __)
    {
        if (!rawBytes.HasValue)
        {
            return null;
        }

        var span = rawBytes.Value.Span;
        var nullIdx = span.IndexOf((byte)0);
        if (nullIdx >= 0)
        {
            span = span[..nullIdx];
        }

        return span.IsEmpty
            ? string.Empty
            : Encoding.Latin1.GetString(span).ToUpperInvariant();
    }

    private static string? ExtractSoundDescriptorFnamFlagsKey(
        ISoundDescriptorGetter record,
        ITranslatedStringGetter? value,
        SemanticEvaluationContext _)
    {
        // wbBelowVersion(35, FNAM, ...): FNAM does not exist / is cpIgnore for FormVersion >= 35.
        if (record.FormVersion >= 35 || value is null)
        {
            return null;
        }

        // Localized plugins store the raw 4-byte FNAM payload in StringsKey even when string-table lookup
        // produces unrelated text or fails.
        if (value is IOptionalStringsKeyGetter { StringsKey: { } rawFlags })
        {
            return string.Create(CultureInfo.InvariantCulture, $"FLAGS:{rawFlags:X8}");
        }

        // Non-localized plugins decode FNAM bytes into String (Latin-1/CP1252); reconstruct raw little-endian
        // 32-bit flag bytes without case folding.
        var rawString = value.String;
        if (rawString is null)
        {
            return null;
        }

        var rawBytes = Encoding.Latin1.GetBytes(rawString);
        if (rawBytes.Length <= 4)
        {
            Span<byte> buf = stackalloc byte[4];
            rawBytes.CopyTo(buf);
            var flags = BinaryPrimitives.ReadUInt32LittleEndian(buf);
            return string.Create(CultureInfo.InvariantCulture, $"FLAGS:{flags:X8}");
        }

        return "RAW:" + Convert.ToHexString(rawBytes);
    }

    private static string? ExtractWeatherCloudTexturesKey(
        IWeatherGetter _,
        IReadOnlyList<IAssetLinkGetter<SkyrimTextureAssetType>?>? cloudTextures,
        SemanticEvaluationContext __)
    {
        if (cloudTextures is null)
        {
            return null;
        }

        var sb = new StringBuilder(cloudTextures.Count * 24);
        var hasAny = false;
        for (var i = 0; i < cloudTextures.Count; i++)
        {
            var link = cloudTextures[i];
            if (link is null || string.IsNullOrEmpty(link.GivenPath))
            {
                continue;
            }

            if (hasAny)
            {
                sb.Append('\u001E');
            }

            hasAny = true;
            sb.Append(i.ToString("D2", CultureInfo.InvariantCulture));
            sb.Append('=');
            sb.Append(SemanticValueNormalizers.NormalizeAssetLinkKey(link));
        }

        return sb.ToString();
    }

    private static string? ExtractNavmeshTrianglesKey(
        INavigationMeshDataGetter navData,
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

            // Workaround #7 (signed P3Int16 -> ushort) + A.7.1 wbVertexToStr0/1/2:
            AppendNavmeshVertexKey(sb, vertices, unchecked((ushort)tri.Vertices.X));
            sb.Append('|');
            AppendNavmeshVertexKey(sb, vertices, unchecked((ushort)tri.Vertices.Y));
            sb.Append('|');
            AppendNavmeshVertexKey(sb, vertices, unchecked((ushort)tri.Vertices.Z));
            sb.Append('|');

            // A.7.1 wbEdgeToStr0/1/2: external edges resolve through NVNM.EdgeLinks into (Mesh, TriangleIndex).
            AppendNavmeshEdgeKey(sb, edgeLinks, tri.EdgeLink_0_1, tri.Flags.HasFlag(NavmeshTriangle.Flag.EdgeLink_0_1));
            sb.Append('|');
            AppendNavmeshEdgeKey(sb, edgeLinks, tri.EdgeLink_1_2, tri.Flags.HasFlag(NavmeshTriangle.Flag.EdgeLink_1_2));
            sb.Append('|');
            AppendNavmeshEdgeKey(sb, edgeLinks, tri.EdgeLink_2_0, tri.Flags.HasFlag(NavmeshTriangle.Flag.EdgeLink_2_0));
            sb.Append('|');

            sb.Append(((ushort)tri.Flags).ToString("X4", CultureInfo.InvariantCulture));
            sb.Append('|');
            sb.Append(tri.CoverFlags.ToString("X4", CultureInfo.InvariantCulture));
            sb.Append('|');
            sb.Append(tri.IsCover ? '1' : '0');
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

    private static string ExtractTreeCnamMiddleFloatsKey(
        ITreeGetter tree,
        ReadOnlyMemorySlice<byte> unknown,
        SemanticEvaluationContext context)
    {
        var span = unknown.Span;
        if (span.Length != 32)
        {
            return Convert.ToHexString(span);
        }

        var sb = new StringBuilder(320);
        for (var i = 0; i < 8; i++)
        {
            if (i > 0)
            {
                sb.Append('|');
            }

            var f = BinaryPrimitives.ReadSingleLittleEndian(span.Slice(i * 4, 4));
            sb.Append(SemanticValueNormalizers.NormalizeFloatKey(f, SemanticFloatRule.Default));
        }

        return sb.ToString();
    }

    private static string? ExtractEffectiveInfoPreviousDialogKey(
        IDialogResponsesGetter info,
        IFormLinkNullableGetter<IDialogResponsesGetter> previousDialog,
        SemanticEvaluationContext context)
    {
        if (previousDialog.FormKeyNullable is { } explicitKey)
        {
            return SemanticValueNormalizers.FormatFormKey(explicitKey);
        }

        // Absent PNAM: emulate TES5Edit FillPNAM (wbImplementation.pas:28248-28274) for non-deleted INFOs
        // when the owning DIAL TopicChildren container is provided on context.ParentRecord.
        if (info.IsDeleted || context.ParentRecord is not IDialogTopicGetter parentDial)
        {
            return null;
        }

        var responses = parentDial.Responses;
        var infoIndex = -1;
        for (var i = 0; i < responses.Count; i++)
        {
            if (responses[i].FormKey == info.FormKey)
            {
                infoIndex = i;
                break;
            }
        }

        if (infoIndex < 0)
        {
            return null;
        }

        for (var i = infoIndex - 1; i >= 0; i--)
        {
            var prev = responses[i];
            if (!prev.IsDeleted)
            {
                return SemanticValueNormalizers.FormatFormKey(prev.FormKey);
            }
        }

        return SemanticValueNormalizers.FormatFormKey(FormKey.Null);
    }

    private static string ExtractQuestAliasIdWithCoctKey(
        IQuestAliasGetter alias,
        uint aliasId,
        SemanticEvaluationContext context)
    {
        var baseKey = aliasId.ToString("X8", CultureInfo.InvariantCulture);
        if (alias.Type != QuestAlias.TypeEnum.Reference
            || !TryGetUncompressedRecordBody(context, out var body))
        {
            return baseKey;
        }

        if (!TryReadQuestReferenceAliasCoct(body, aliasId, out var hasCoct, out var coctValue))
        {
            return baseKey;
        }

        return hasCoct
            ? string.Create(CultureInfo.InvariantCulture, $"{baseKey}|COCT:{coctValue:X8}")
            : string.Create(CultureInfo.InvariantCulture, $"{baseKey}|COCT:ABSENT");
    }

    private static bool TryReadQuestReferenceAliasCoct(
        ReadOnlySpan<byte> body,
        uint targetAliasId,
        out bool hasCoct,
        out uint coctValue)
    {
        hasCoct = false;
        coctValue = 0;

        var pos = 0;
        uint? pendingXxxxLength = null;
        var inTargetRefAlias = false;
        var foundTargetAlias = false;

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

            var payload = body.Slice(pos, (int)len);
            pos += (int)len;

            if (sig == SigAlst && payload.Length == 4)
            {
                var currentId = BinaryPrimitives.ReadUInt32LittleEndian(payload);
                inTargetRefAlias = currentId == targetAliasId;
                if (inTargetRefAlias)
                {
                    foundTargetAlias = true;
                }
            }
            else if (sig == SigAlls)
            {
                inTargetRefAlias = false;
            }
            else if (sig == SigAled)
            {
                if (inTargetRefAlias)
                {
                    return true;
                }

                inTargetRefAlias = false;
            }
            else if (inTargetRefAlias && sig == SigCoct && payload.Length == 4)
            {
                hasCoct = true;
                coctValue = BinaryPrimitives.ReadUInt32LittleEndian(payload);
            }
        }

        return foundTargetAlias;
    }

    private static uint MakeSignature(char c0, char c1, char c2, char c3)
        => (uint)c0 | ((uint)c1 << 8) | ((uint)c2 << 16) | ((uint)c3 << 24);

    private static bool TryGetUncompressedRecordBody(
        SemanticEvaluationContext context,
        out byte[] body)
    {
        body = [];
        var slice = context.ValidationSlice;
        if (slice is null || slice.RawRecordBytes.Length < SkyrimMajorRecordHeaderLength)
        {
            return false;
        }

        var raw = slice.RawRecordBytes.Span;
        var dataSize = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(4, 4));
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(8, 4));
        if (SkyrimMajorRecordHeaderLength + (long)dataSize > raw.Length)
        {
            return false;
        }

        var rawBody = raw.Slice(SkyrimMajorRecordHeaderLength, (int)dataSize);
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
}
