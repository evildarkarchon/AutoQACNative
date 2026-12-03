using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using AutoQACNative.Core.Adapters.SemanticComparison;
using Mutagen.Bethesda.Fallout4;
using Noggog;

namespace AutoQACNative.Games.Fallout4.SemanticRules;

/// <summary>
/// Audited Fallout 4 (<c>gmFO4</c>) semantic ITM comparison rules covering Part B.2
/// (angle floats, pre-degreed <c>isRotation="true"</c> floats, scaled/rounded floats,
/// float color channels) and Part B.3 (<c>dfZeroSortKey</c> condition parameters,
/// <c>wbByteColors</c> vs. live <c>wbByteRGBA</c>, embedded <c>wbUnused</c> byte masks,
/// <c>aUnknownIsUnused</c> flag masks, literal <c>'Unused'</c> (<c>ndUnused</c>) fields,
/// and the 209-property Mutagen suspect-property reverse audit).
/// </summary>
internal static class Fallout4FloatColorAndUnusedRules
{
    private const double RadiansToDegrees = 180.0 / Math.PI;

    // wbFlags(..., aUnknownIsUnused := True) bitmasks verified against TES5Edit/Core/wbDefinitionsFO4.pas & wbDefinitionsCommon.pas
    private const ulong DecalFlagsLiveMask = 0x1FUL;                      // wbDODT (FO4:3346): bits 0..4
    private const ulong RaceEquipmentFlagsLiveMask = 0x7FFFUL;            // wbEquipType (FO4:3528, 11191): bits 0..14
    private const ulong IdleAnimationFlagsLiveMask = 0x0FUL;              // IDLE.DATA\Flags (FO4:9597): bits 0..3
    private const ulong WorldspaceParentFlagsLiveMask = 0x5FUL;           // WRLD.PNAM (FO4:13064): bits {0,1,2,3,4,6}
    private const ulong WorldspaceFlagsLiveMask = 0xFBUL;                 // WRLD.DATA (FO4:13093): bits {0,1,3,4,5,6,7}
    private const ulong CellGridFlagsLiveMask = 0xFFUL;                   // wbLandFlags (Common:8325): bits 0..7 + wbUnused(3)
    private const ulong PackageFlagsLiveMask = 0x28B6_37DDUL;             // wbPackageFlags (Common:8401): named FO4 bits only
    private const ulong ModHeaderFlagsLiveMask = 0x0010_0291UL;           // TES4.HEDR\Flags (FO4:12029): bits {0,4,7,9,20}

    private static readonly SemanticFloatRule FloatAngleRule = new(SemanticFloatRuleKind.FloatAngle);
    private static readonly SemanticFloatRule DegreeAngleRule = new(SemanticFloatRuleKind.DegreeAngle);

    /// <summary>
    /// Registers all audited Part B.2 and Part B.3 Fallout 4 semantic rules onto <paramref name="builder"/>.
    /// </summary>
    public static void Register(SemanticRuleRegistryBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        RegisterAngleFloats(builder);
        RegisterScaledRoundedAndColorChannelFloats(builder);
        RegisterByteAndRgbaColors(builder);
        RegisterFlagAndCompositeByteMasks(builder);
        RegisterWbUnusedAndLiteralUnused(builder);
        RegisterSyntheticVersioningAndGrupHeaderProperties(builder);
        RegisterConditionDataZeroSortKeyUnusedParameters(builder);
    }

    // -------------------------------------------------------------------------
    // Part B.2.1 & B.2.2: Angle Floats (6 common + 29 FO4 wbFloatAngle defs)
    // -------------------------------------------------------------------------

    private static void RegisterAngleFloats(SemanticRuleRegistryBuilder builder)
    {
        // --- 6 common wbFloatAngle defs (wbVec3Rot / wbVec3RotNoLabel, Common:6830-6832, 6848-6850) ---
        // All 7 Mutagen P3Float rotation properties below store RAW RADIANS:

        // 1-3. PARW/PBAR/PBEA/PCON/PFLA/PGRE/PHZD/PMIS, ACHR, and REFR DATA\Rotation
        //      (wbVec3PosRot(DATA).SetRequired, FO4:3196, 4558, 11801).
        //      Upstream TES5Edit 4.1.5s bug (TES5Edit/Core/wbInterface.pas:20574-20582): TwbFloatDef.AfterClone
        //      writes `with Self as TwbFloatDef` instead of `with aSource as TwbFloatDef`, so when wbVec3PosRot(DATA)
        //      clones its inner struct via SetSummaryKeyOnValue, fdNormalizer (wbNormalizeRadians) is wiped to nil.
        //      As a result, live FO4Edit 4.1.5s scales DATA\Rotation by 180/Pi rounded to 4 decimals (with
        //      SingleSameValue zero-collapse) WITHOUT modulo-360° wrapping (2*Pi => 360.0000 != 0.0000).
        //      Matching xEdit 4.1.5s's exact ScaledFloat behavior avoids false-positive ITM removals.
        builder.ForRecord<IAPlacedTrapGetter>(r => r
            .ScaledFloat(x => x.Rotation, scale: RadiansToDegrees, digits: 4));

        builder.ForRecord<IPlacedNpcGetter>(r => r
            .ScaledFloat(x => x.Rotation, scale: RadiansToDegrees, digits: 4));

        builder.ForRecord<IPlacedObjectGetter>(r => r
            .ScaledFloat(x => x.Rotation, scale: RadiansToDegrees, digits: 4));

        // 4. TRNS DATA\Rotation (wbVec3PosRot, FO4:12717).
        builder.ForRecord<ITransformGetter>(r => r
            .FloatAngle(x => x.Rotation));

        // 5. REFR XTEL\Rotation (wbVec3PosRot, FO4:11491).
        builder.ForRecord<ITeleportDestinationGetter>(r => r
            .FloatAngle(x => x.Rotation));

        // 6. REFR & ACHR XRGD[*]\Rotation (wbRagdoll -> wbVec3Rot, Common:9473).
        //    (Note: IRagdollDataGetter.Unused is ignored below in Category A.)
        builder.ForRecord<IRagdollDataGetter>(r => r
            .FloatAngle(x => x.Rotation));

        // 7. SCOL Parts[*]\Placements[*]\Rotation (wbStaticPartPlacements -> wbVec3Rot, Common:9559).
        builder.ForRecord<IStaticPlacementGetter>(r => r
            .FloatAngle(x => x.Rotation));

        // (Note: IBoundingGetter.RotationQ1..Q4 on REFR XPTL/XOCP is a quaternion, NOT wbFloatAngle;
        //  INpcFaceMorphGetter.Rotation and ICameraShotGetter.RotationOffset are plain wbFloat, NOT wbFloatAngle.)

        // --- 29 FO4-specific wbFloatAngle defs (wbDefinitionsFO4.pas) ---

        // 8. FURN & TERM SNAM[*]\Rotation Z (FO4:5255) — Mutagen isRotation="true" (already degrees, needs [0,360) wrap + 4 digits).
        builder.ForRecord<IFurnitureMarkerParametersGetter>(r => r
            .DegreeAngle(x => x.RotationZ));

        // 9. BPTD BPND\Gore Effects - Local Rotate X, Y (FO4:7649-7650) — Mutagen isRotation="true" (pre-degreed).
        builder.ForRecord<IBodyPartGetter>(r => r
            .DegreeAngle(x => x.GoreEffectsLocalRotateX)
            .DegreeAngle(x => x.GoreEffectsLocalRotateY));

        // 10. MOVT SPED (wbSPED, FO4:9084-9292):
        //     - 12 rotation fields (Pitch/Roll/Yaw x Standing/Walk/Run/Sprint) are Mutagen isRotation="true" (pre-degreed).
        //     - FormVersion < 104: all 14 Standing/Sprint fields are wbUnused(4) -> IgnoreWhen(FormVersion < 104).
        //     - FormVersion < 60: Roll/Yaw Walk/Run (4 fields) are also wbUnused(4) -> IgnoreWhen(FormVersion < 60).
        builder.ForRecord<IMovementTypeGetter>(r => r
            .DegreeAngle(x => x.PitchStanding)
            .DegreeAngle(x => x.PitchWalk)
            .DegreeAngle(x => x.PitchRun)
            .DegreeAngle(x => x.PitchSprint)
            .DegreeAngle(x => x.RollStanding)
            .DegreeAngle(x => x.RollWalk)
            .DegreeAngle(x => x.RollRun)
            .DegreeAngle(x => x.RollSprint)
            .DegreeAngle(x => x.YawStanding)
            .DegreeAngle(x => x.YawWalk)
            .DegreeAngle(x => x.YawRun)
            .DegreeAngle(x => x.YawSprint)
            .IgnoreWhen(x => x.LeftStanding, static x => x.FormVersion < 104)
            .IgnoreWhen(x => x.LeftSprint, static x => x.FormVersion < 104)
            .IgnoreWhen(x => x.RightStanding, static x => x.FormVersion < 104)
            .IgnoreWhen(x => x.RightSprint, static x => x.FormVersion < 104)
            .IgnoreWhen(x => x.ForwardStanding, static x => x.FormVersion < 104)
            .IgnoreWhen(x => x.ForwardSprint, static x => x.FormVersion < 104)
            .IgnoreWhen(x => x.BackStanding, static x => x.FormVersion < 104)
            .IgnoreWhen(x => x.BackSprint, static x => x.FormVersion < 104)
            .IgnoreWhen(x => x.PitchStanding, static x => x.FormVersion < 104)
            .IgnoreWhen(x => x.PitchSprint, static x => x.FormVersion < 104)
            .IgnoreWhen(x => x.RollStanding, static x => x.FormVersion < 104)
            .IgnoreWhen(x => x.RollSprint, static x => x.FormVersion < 104)
            .IgnoreWhen(x => x.YawStanding, static x => x.FormVersion < 104)
            .IgnoreWhen(x => x.YawSprint, static x => x.FormVersion < 104)
            .IgnoreWhen(x => x.RollWalk, static x => x.FormVersion < 60)
            .IgnoreWhen(x => x.RollRun, static x => x.FormVersion < 60)
            .IgnoreWhen(x => x.YawWalk, static x => x.FormVersion < 60)
            .IgnoreWhen(x => x.YawRun, static x => x.FormVersion < 60));

        // 11. RACE MovementDataOverrides[*]\SPED:
        //     - Direct DegreeAngle registration on IMovementRotationDataGetter.{Walk, Run} (isRotation="true").
        //     - Full FormVersion-aware CustomKey on IRaceGetter.MovementDataOverrides (preserving wbRArrayS MTYP sort order)
        //       covering all 4 wbFormVersionDecider([28, 60, 104]) branches:
        //         * FormVersion >= 104: IMovementDirectionDataGetter.{Unused1,Unused2} are live Standing/Sprint wbFloat;
        //           IMovementRotationDataGetter.{Unused1,Unused2} are live Standing/Sprint raw-radian wbFloatAngle (Int32 bits);
        //           IMovementDataGetter.Unused (12B) is 3x wbUnused(4) -> ignored.
        //         * 60 <= FormVersion < 104: Unused1/Unused2 ignored; IMovementDataGetter.Unused (12B) is 3x raw-radian wbFloatAngle.
        //         * 28 <= FormVersion < 60: Roll/Yaw ignored; Unused[0..3] is 1x raw-radian wbFloatAngle, Unused[4..11] ignored.
        //         * FormVersion < 28: Roll/Yaw and entire Unused[0..11] ignored.
        builder.ForRecord<IMovementRotationDataGetter>(r => r
            .DegreeAngle(x => x.Walk)
            .DegreeAngle(x => x.Run));

        builder.ForRecord<IRaceGetter>(r => r
            .CustomKey(x => x.MovementDataOverrides, static (race, overrides, _) => FormatRaceMovementOverridesKey(race.FormVersion, overrides)));
    }

    // -------------------------------------------------------------------------
    // Part B.2.3: Non-Default Scaled, Rounded & Color-Channel Floats
    // -------------------------------------------------------------------------

    private static void RegisterScaledRoundedAndColorChannelFloats(SemanticRuleRegistryBuilder builder)
    {
        // ACHR & REFR XRDS Radius: scale=1, digits=2 (FO4:4486, 11457).
        // (Note: unlike Skyrim SE, FO4 wbXSCL and LIGH DATA/FNAM floats have default xEdit normalization.)
        builder.ForRecord<IPlacedNpcGetter>(r => r
            .ScaledFloat(x => x.Radius, digits: 2));

        builder.ForRecord<IPlacedObjectGetter>(r => r
            .ScaledFloat(x => x.Radius, digits: 2));

        // REFR XPRM: Bounds is ALREADY pre-scaled *2 by Mutagen (PlacedPrimitive.cs:23-25), so scale=1.0, digits=4 (FO4:11396-11398).
        // Unknown is the LIVE Alpha float channel of wbFloatRGBA (FO4:11401): clamp [0, 1] -> [0, 255] 0 digits,
        // avoiding Mutagen IBinaryStreamExt.GetColorByte's (f >= 255) modulo-256 wrap-around bug.
        builder.ForRecord<IPlacedPrimitiveGetter>(r => r
            .ScaledFloat(x => x.Bounds, scale: 1.0, digits: 4)
            .FloatColorChannel(x => x.Unknown));

        // REFR XOCP (OcclusionPlane) & XPTL (RoomPortal): wbSizePosRot Width & Height scale *2, default digits (Common:6933-6934).
        builder.ForRecord<IBoundingGetter>(r => r
            .ScaledFloat(x => x.Width, scale: 2.0)
            .ScaledFloat(x => x.Height, scale: 2.0));

        // MOVT INAM: Directional & RotationSpeed scale * (180/Pi), default digits, NO [0,360) wrap (FO4:9335, 9337).
        builder.ForRecord<IAnimationChangeThresholdsGetter>(r => r
            .ScaledFloat(x => x.Directional, scale: RadiansToDegrees)
            .ScaledFloat(x => x.RotationSpeed, scale: RadiansToDegrees));

        // WRLD ONAM: WorldMapCellOffset is raw P3Float -> scale *0.01, default digits (Common:10178, 10181, 10186).
        // Note: IStoryManagerQuestNodeGetter.HoursUntilReset (/24) and IWorldspaceGetter.ObjectBoundsMin/Max (/4096)
        // are ALREADY pre-scaled by Mutagen and intentionally use default float comparison without rescaling.
        // IBendableSplineGetter.DefaultColor (16B AlphaFloat offset bug) is delegated to Fallout4NormalizationAndWorkaroundRules.
        builder.ForRecord<IWorldspaceGetter>(r => r
            .ScaledFloat(x => x.WorldMapCellOffset, scale: 0.01));
    }

    // -------------------------------------------------------------------------
    // Part B.3.2: All 43 wbByteColors (RgbIgnoreAlpha) + 3 <ByteArray> RGB
    //             vs. All 5 Live wbByteRGBA + 2 Live wbFloatRGBA (LiveRgba)
    // -------------------------------------------------------------------------

    private static void RegisterByteAndRgbaColors(SemanticRuleRegistryBuilder builder)
    {
        // All 43 Mutagen <Color binaryType="Alpha"> properties mapping to xEdit wbByteColors
        // ([u8 R, u8 G, u8 B, wbUnused(1)]): compare R, G, B only; IGNORE Color.A.

        // 1-7. IAmbientColorsGetter (7) — CELL.Lighting, LGTM.DirectionalAmbientColors, WTHR.DirectionalAmbientLightingColors
        builder.ForRecord<IAmbientColorsGetter>(r => r
            .RgbIgnoreAlpha(x => x.DirectionalXPlus)
            .RgbIgnoreAlpha(x => x.DirectionalXMinus)
            .RgbIgnoreAlpha(x => x.DirectionalYPlus)
            .RgbIgnoreAlpha(x => x.DirectionalYMinus)
            .RgbIgnoreAlpha(x => x.DirectionalZPlus)
            .RgbIgnoreAlpha(x => x.DirectionalZMinus)
            .RgbIgnoreAlpha(x => x.Specular));

        // 8. IDecalGetter.Color (1) — wbDODT (FO4:3354)
        builder.ForRecord<IDecalGetter>(r => r
            .RgbIgnoreAlpha(x => x.Color));

        // 9. IActivatorGetter.MarkerColor (1) — ACTI.PNAM (FO4:5583)
        builder.ForRecord<IActivatorGetter>(r => r
            .RgbIgnoreAlpha(x => x.MarkerColor));

        // 10-15. ICellLightingGetter (6) — CELL.XCLL (note Mutagen XML typo ForColorHighNear/ForColorHighFar)
        builder.ForRecord<ICellLightingGetter>(r => r
            .RgbIgnoreAlpha(x => x.AmbientColor)
            .RgbIgnoreAlpha(x => x.DirectionalColor)
            .RgbIgnoreAlpha(x => x.FogNearColor)
            .RgbIgnoreAlpha(x => x.FogFarColor)
            .RgbIgnoreAlpha(x => x.ForColorHighNear)
            .RgbIgnoreAlpha(x => x.ForColorHighFar));

        // 16. ICollisionLayerGetter.DebugColor (1) — COLL.FNAM (FO4:9488)
        builder.ForRecord<ICollisionLayerGetter>(r => r
            .RgbIgnoreAlpha(x => x.DebugColor));

        // 17-20. IEffectShaderGetter (4) — EFSH.DNAM
        builder.ForRecord<IEffectShaderGetter>(r => r
            .RgbIgnoreAlpha(x => x.FillColorKey1)
            .RgbIgnoreAlpha(x => x.EdgeEffectColor)
            .RgbIgnoreAlpha(x => x.FillColorKey2)
            .RgbIgnoreAlpha(x => x.FillColorKey3));

        // 21. ILightGetter.Color (1) — LIGH.DATA (FO4:9829)
        builder.ForRecord<ILightGetter>(r => r
            .RgbIgnoreAlpha(x => x.Color));

        // 22-27. ILightingTemplateGetter (6) — LGTM.DATA (FO4:8569-8588)
        builder.ForRecord<ILightingTemplateGetter>(r => r
            .RgbIgnoreAlpha(x => x.AmbientColor)
            .RgbIgnoreAlpha(x => x.DirectionalColor)
            .RgbIgnoreAlpha(x => x.FogNearColor)
            .RgbIgnoreAlpha(x => x.FogFarColor)
            .RgbIgnoreAlpha(x => x.FogColorHighNear)
            .RgbIgnoreAlpha(x => x.FogColorHighFar));

        // 28. INpcFaceTintingLayerGetter.Color (1) — NPC_.TEND (FO4:10394)
        builder.ForRecord<INpcFaceTintingLayerGetter>(r => r
            .RgbIgnoreAlpha(x => x.Color));

        // 29. IRegionGetter.MapColor (1) — REGN.RCLR (FO4:11812)
        builder.ForRecord<IRegionGetter>(r => r
            .RgbIgnoreAlpha(x => x.MapColor));

        // 30-35. IWaterGetter (6) — WATR.DNAM (FO4:12743-12801)
        builder.ForRecord<IWaterGetter>(r => r
            .RgbIgnoreAlpha(x => x.FogShallowColor)
            .RgbIgnoreAlpha(x => x.FogDeepColor)
            .RgbIgnoreAlpha(x => x.FogUnderwaterColor)
            .RgbIgnoreAlpha(x => x.PhysicalReflectionColor)
            .RgbIgnoreAlpha(x => x.SiltLightColor)
            .RgbIgnoreAlpha(x => x.SiltDarkColor));

        // 36-43. IWeatherColorGetter (8) — WTHR.NAM0 (FO4:12987)
        builder.ForRecord<IWeatherColorGetter>(r => r
            .RgbIgnoreAlpha(x => x.Sunrise)
            .RgbIgnoreAlpha(x => x.Day)
            .RgbIgnoreAlpha(x => x.Sunset)
            .RgbIgnoreAlpha(x => x.Night)
            .RgbIgnoreAlpha(x => x.EarlySunrise)
            .RgbIgnoreAlpha(x => x.LateSunrise)
            .RgbIgnoreAlpha(x => x.EarlySunset)
            .RgbIgnoreAlpha(x => x.LateSunset));

        // 3 raw <ByteArray> wbByteColors: FLOR.PNAM, FURN.PNAM, TERM.PNAM — compare bytes [0..2] (RGB), ignore byte [3] (wbUnused(1)).
        // (Note: ILightingTemplateGetter.Unused is wbAmbientColors('Unused') -> ndUnused=True -> unconditionally ignored below!)
        builder.ForRecord<IFloraGetter>(r => r
            .CustomKey(x => x.PNAM, static (_, value, _) => FormatByteColorSliceKey(value)));

        builder.ForRecord<IFurnitureGetter>(r => r
            .CustomKey(x => x.PNAM, static (_, value, _) => FormatByteColorSliceKey(value)));

        builder.ForRecord<ITerminalGetter>(r => r
            .CustomKey(x => x.PNAM, static (_, value, _) => FormatByteColorSliceKey(value)));

        // All 5 live wbByteRGBA <Color binaryType="Alpha"> properties (compare R, G, B, AND A):
        builder.ForRecord<IKeywordGetter>(r => r.LiveRgba(x => x.Color));
        builder.ForRecord<ILocationReferenceTypeGetter>(r => r.LiveRgba(x => x.Color));
        builder.ForRecord<IActionRecordGetter>(r => r.LiveRgba(x => x.Color));
        builder.ForRecord<ILocationGetter>(r => r.LiveRgba(x => x.Color));
        builder.ForRecord<IColorDataGetter>(r => r.LiveRgba(x => x.Color));

        // Plus the 2 live wbFloatRGBA <Color binaryType="AlphaFloat"> properties:
        builder.ForRecord<INpcGetter>(r => r.LiveRgba(x => x.TextureLighting));
        builder.ForRecord<IColorFrameGetter>(r => r.LiveRgba(x => x.Color));
    }

    // -------------------------------------------------------------------------
    // Part B.3.3 & B.4.5C: Embedded wbUnused Byte Masks & aUnknownIsUnused Masks
    // -------------------------------------------------------------------------

    private static void RegisterFlagAndCompositeByteMasks(SemanticRuleRegistryBuilder builder)
    {
        // Embedded wbUnused bytes inside wider Mutagen enum/integer properties (B.3.3):
        // XLOC (ACHR/REFR): [u8 Level, wbUnused(3)] & [u8 Flags, wbUnused(3)] -> mask low byte (0xFF).
        // (Composes cleanly with REFR-only wbREFRAfterLoad 0->1 CustomKey in Fallout4NormalizationAndWorkaroundRules.)
        builder.ForRecord<ILockDataGetter>(r => r
            .FlagMask(x => x.Level, 0xFFUL)
            .FlagMask(x => x.Flags, 0xFFUL));

        // AMMO.DNAM: [u8 Flags, wbUnused(3)] (FO4:5703-5704) -> mask low byte (0xFF).
        builder.ForRecord<IAmmunitionGetter>(r => r
            .FlagMask(x => x.Flags, 0xFFUL));

        // QUST.DNAM: [u8 Type, wbUnused(3)] (FO4:10666-10667) -> mask low byte (0xFF).
        builder.ForRecord<IQuestDataGetter>(r => r
            .FlagMask(x => x.Type, 0xFFUL));

        // CELL.XCLC: [u8 wbLandFlags (bits 0..7 named, aUnknownIsUnused=True), wbUnused(3)] (Common:8325, 8745-8746) -> 0xFF.
        builder.ForRecord<ICellGridGetter>(r => r
            .FlagMask(x => x.Flags, CellGridFlagsLiveMask));

        // IMAD.DNAM DoF: [u8 DoF-UseTarget, u8 DoF Flags, wbUnused(2)] (FO4:7445-7455) -> mask low 16 bits (0xFFFF).
        builder.ForRecord<IImageSpaceAdapterGetter>(r => r
            .FlagMask(x => x.DepthOfFieldFlags, 0xFFFFUL));

        // wbFlags(..., aUnknownIsUnused := True) bitmasks (B.4.5C):
        builder.ForRecord<IDecalGetter>(r => r
            .FlagMask(x => x.Flags, DecalFlagsLiveMask));

        builder.ForRecord<IRaceGetter>(r => r
            .FlagMask(x => x.EquipmentFlags, RaceEquipmentFlagsLiveMask));

        builder.ForRecord<IIdleAnimationGetter>(r => r
            .FlagMask(x => x.Flags, IdleAnimationFlagsLiveMask));

        builder.ForRecord<IWorldspaceParentGetter>(r => r
            .FlagMask(x => x.Flags, WorldspaceParentFlagsLiveMask));

        builder.ForRecord<IWorldspaceGetter>(r => r
            .FlagMask(x => x.Flags, WorldspaceFlagsLiveMask));

        builder.ForRecord<IPackageGetter>(r => r
            .FlagMask(x => x.Flags, PackageFlagsLiveMask));

        builder.ForRecord<IPackageFlagsOverrideGetter>(r => r
            .FlagMask(x => x.SetFlags, PackageFlagsLiveMask)
            .FlagMask(x => x.ClearFlags, PackageFlagsLiveMask));

        builder.ForRecord<IFallout4ModHeaderGetter>(r => r
            .FlagMask(x => x.Flags, ModHeaderFlagsLiveMask));

        // Note: IEnableParentReferenceGetter.Grid (B.3.3 & B.8.3 #10) and ILandscapeGetter.DATA (B.4.5C & B.8.4 #11)
        // are delegated to Fallout4NormalizationAndWorkaroundRules to avoid duplicate CustomKey registration.
        // Note: FO4 wbPKDTInterruptFlags names all 16 bits with aUnknownIsUnused=False, so InterruptFlags is NOT masked.
    }

    // -------------------------------------------------------------------------
    // Part B.3.3 & B.3.5 Category A + Exact 'Unused' (ndUnused = True)
    // (NEVER blinding any of the 97 LIVE Category D Unknown*/Unused*/Break* properties!)
    // -------------------------------------------------------------------------

    private static void RegisterWbUnusedAndLiteralUnused(SemanticRuleRegistryBuilder builder)
    {
        // --- Non-suspect-named wbUnused & literal 'Unused' (ndUnused = True) definitions ---

        // wbCOED: wbUnused(4) when Owner is untyped (neither NPC_ nor FACT, FO4:3228).
        builder.ForRecord<IUntypedOwnerGetter>(r => r
            .Ignore(x => x.VariableData));

        // BOOK.DNAM: wbUnused(4) Teaches branch 0 (FO4:5855).
        builder.ForRecord<IBookTeachesNothingGetter>(r => r
            .Ignore(x => x.RawContent));

        // FURN.WBDT: wbUnused(1) misnamed UsesSkill in Mutagen (FO4:6834).
        builder.ForRecord<IFurnitureGetter>(r => r
            .Ignore(x => x.UsesSkill));

        // COBJ NAM1/NAM2/NAM3: wbUnused(NAM1/2/3) (FO4:10212-10214).
        builder.ForRecord<IConstructibleObjectGetter>(r => r
            .Ignore(x => x.NAM1)
            .Ignore(x => x.NAM2)
            .Ignore(x => x.NAM3));

        // DLVW ENAM/DNAM: wbUnused(ENAM/DNAM) (FO4:8760-8761).
        builder.ForRecord<IDialogViewGetter>(r => r
            .Ignore(x => x.ENAM)
            .Ignore(x => x.DNAM));

        // MGEF.DATA offset +12: {3} wbUnused(4) exposed as MagicSkill in Mutagen (FO4:10045),
        // plus MGEF.DATA\Assoc. Item branch {0}: wbFormIDCk('Unused', [NULL]) (FO4:10034).
        builder.ForRecord<IMagicEffectGetter>(r => r
            .Ignore(x => x.MagicSkill));

        builder.ForRecord<IMagicEffectArchetypeGetter>(r => r
            .IgnoreWhen(x => x.Association, static x => !ArchetypeHasAssociatedItem(x.Type)));

        // Literal 'Unused' (ndUnused = True -> cpIgnore + DontShow = True, wbInterface.pas:13680-13696):
        // - NPC_.NAM7: wbFloat(NAM7, 'Unused', cpNormal, True) (FO4:10361)
        // - WATR.DATA & WATR.GNAM: wbByteArray(DATA/GNAM, 'Unused', 0) (FO4:12739, 12806)
        builder.ForRecord<INpcGetter>(r => r
            .Ignore(x => x.NAM7));

        builder.ForRecord<IWaterGetter>(r => r
            .Ignore(x => x.DATA)
            .Ignore(x => x.GNAM));

        // --- All 54 Category A verified IGNORE suspect properties + 22 exact 'Unused' (ndUnused = True) = 76 properties ---
        // (All 97 LIVE Category D properties remain live and untouched!
        //  IIdleMarkerGetter.Unknown [Category B] remains live fail-safe because Mutagen omits IDLM.PNAM.)

        builder.ForRecord<IConditionGetter>(r => r.Ignore(x => x.Unknown1));
        builder.ForRecord<IFunctionConditionDataGetter>(r => r.Ignore(x => x.Unknown2));
        builder.ForRecord<IEnableParentGetter>(r => r.Ignore(x => x.Unknown));

        // All 5 closed generic instantiations of IObjectModEnumPropertyGetter<T>.Unused
        // and IObjectModStringPropertyGetter<T>.Unused (wbUnused(4), FO4:5427):
        RegisterObjectModPropertyUnused<Armor.Property>(builder);
        RegisterObjectModPropertyUnused<Furniture.Property>(builder);
        RegisterObjectModPropertyUnused<Npc.Property>(builder);
        RegisterObjectModPropertyUnused<Weapon.Property>(builder);
        RegisterObjectModPropertyUnused<AObjectModification.NoneProperty>(builder);

        builder.ForRecord<IOwnershipGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<IRagdollDataGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IScriptObjectPropertyGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IEdgeLinkGetter>(r => r
            .Ignore(x => x.Unknown)
            .Ignore(x => x.Unknown2));
        builder.ForRecord<IArmorGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IAttractionRuleGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IGrassGetter>(r => r
            .Ignore(x => x.Unknown)
            .Ignore(x => x.Unknown2)
            .Ignore(x => x.Unknown3));
        builder.ForRecord<IImageSpaceGetter>(r => r.Ignore(x => x.DepthOfFieldUnused));
        builder.ForRecord<ILandscapeVertexHeightMapGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<ILayerHeaderGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<ILeveledItemEntryDataGetter>(r => r
            .Ignore(x => x.Unused)
            .Ignore(x => x.Unused2));
        builder.ForRecord<ILeveledNpcEntryDataGetter>(r => r
            .Ignore(x => x.Unused)
            .Ignore(x => x.Unused2));

        // LGTM: BOTH .Unused (wbAmbientColors('Unused') -> ndUnused=True, FO4:8579) AND .Unknown (wbUnused(4), FO4:8584)
        // are unconditionally IGNORED! (DirectionalAmbientColors [DALC] is LIVE and NOT ignored.)
        builder.ForRecord<ILightingTemplateGetter>(r => r
            .Ignore(x => x.Unused)
            .Ignore(x => x.Unknown));

        builder.ForRecord<IMagicEffectGetter>(r => r.Ignore(x => x.Unknown1));
        builder.ForRecord<INavigationDoorLinkGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<INpcGetter>(r => r
            .Ignore(x => x.Unknown)
            .Ignore(x => x.Unused));
        builder.ForRecord<IPackageGetter>(r => r.Ignore(x => x.Unknown3));
        builder.ForRecord<IPackageBranchGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<IPlacedObjectMapMarkerGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<IPlacedObjectSplineGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<IProjectileGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IQuestDataGetter>(r => r.Ignore(x => x.Unused));

        builder.ForRecord<IShaderParticleGeometryGetter>(r => r
            .Ignore(x => x.Unknown1)
            .Ignore(x => x.Unknown2)
            .Ignore(x => x.Unknown3)
            .Ignore(x => x.Unknown4)
            .Ignore(x => x.Unknown5)
            .Ignore(x => x.Unknown6)
            .Ignore(x => x.Unknown7)
            .Ignore(x => x.Unknown8)
            .Ignore(x => x.Unknown9)
            .Ignore(x => x.Unknown10)
            .Ignore(x => x.Unknown11)
            .Ignore(x => x.Unknown12));

        builder.ForRecord<IWeatherGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<IWeatherMagicGetter>(r => r.Ignore(x => x.Unknown));

        builder.ForRecord<IFallout4MajorRecordGetter>(r => r
            .Ignore(x => x.FormVersion)
            .Ignore(x => x.Version2));

        builder.ForRecord<IFallout4ModHeaderGetter>(r => r
            .Ignore(x => x.FormVersion)
            .Ignore(x => x.Version2));

        builder.ForRecord<ICellNavmeshParentGetter>(r => r.Ignore(x => x.UnusedWorldspaceParent));

        builder.ForRecord<ISceneGetter>(r => r
            .Ignore(x => x.Unused)
            .Ignore(x => x.Unused2));
        builder.ForRecord<ISceneActionGetter>(r => r.Ignore(x => x.Unused));

        // 20 literal 'Unused' IMAD time-interpolator pairs (wbTimeInterpolatorsMultAdd(..., 'Unused'), FO4:7493-7507):
        // (Note: IImageSpaceAdapterGetter.Unknown [UInt64 Vignette counts, FO4:7456-7457] is LIVE Category D and NOT ignored!)
        builder.ForRecord<IImageSpaceAdapterGetter>(r => r
            .Ignore(x => x.Unknown08)
            .Ignore(x => x.Unknown09)
            .Ignore(x => x.Unknown0A)
            .Ignore(x => x.Unknown0B)
            .Ignore(x => x.Unknown0C)
            .Ignore(x => x.Unknown0D)
            .Ignore(x => x.Unknown0E)
            .Ignore(x => x.Unknown0F)
            .Ignore(x => x.Unknown10)
            .Ignore(x => x.Unknown14)
            .Ignore(x => x.Unknown48)
            .Ignore(x => x.Unknown49)
            .Ignore(x => x.Unknown4A)
            .Ignore(x => x.Unknown4B)
            .Ignore(x => x.Unknown4C)
            .Ignore(x => x.Unknown4D)
            .Ignore(x => x.Unknown4E)
            .Ignore(x => x.Unknown4F)
            .Ignore(x => x.Unknown50)
            .Ignore(x => x.Unknown54));

        // WEAP.DNAM wbFloat('Unused') (FO4:12856, ndUnused=True):
        // (Note: IWeaponGetter.Unknown2 & Unknown3 are LIVE Category D and NOT ignored!)
        builder.ForRecord<IWeaponGetter>(r => r.Ignore(x => x.Unknown));
    }

    // -------------------------------------------------------------------------
    // Part B.3.5 Category C: All 52 Synthetic *Versioning / *DataTypeState
    //                        & Container GRUP Header Unknown* Properties
    // -------------------------------------------------------------------------

    private static void RegisterSyntheticVersioningAndGrupHeaderProperties(SemanticRuleRegistryBuilder builder)
    {
        // All 18 Mutagen *Versioning properties:
        builder.ForRecord<IEnableParentGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<ILinkedReferencesGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<ILocationTargetRadiusGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<ISplineConnectionGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<IWaterReflectionGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<ICellLightingGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<IConstructibleCreatedObjectCountGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<ICrimeValuesGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<IFurnitureMarkerParametersGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<IMovementDataGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<IPlacedObjectLightingGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<IPlacedObjectSplineGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<IQuestAdapterGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<IRadioReceiverGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<ISoundRepeatGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<ISplineLinkGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<IWeatherColorGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<IWeatherMagicGetter>(r => r.Ignore(x => x.Versioning));

        // All 22 Mutagen *DataTypeState properties:
        builder.ForRecord<IBendableSplineGetter>(r => r.Ignore(x => x.DNAMDataTypeState));
        builder.ForRecord<ICameraShotGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<ICombatStyleGetter>(r => r
            .Ignore(x => x.CSMEDataTypeState)
            .Ignore(x => x.CSLRDataTypeState));
        builder.ForRecord<IDebrisModelGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<IFurnitureGetter>(r => r.Ignore(x => x.WBDTDataTypeState));
        builder.ForRecord<IImageSpaceGetter>(r => r.Ignore(x => x.DNAMDataTypeState));
        builder.ForRecord<IImageSpaceAdapterGetter>(r => r.Ignore(x => x.DNAMDataTypeState));
        builder.ForRecord<ILightGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<ILightingTemplateGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<IMaterialObjectGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<IMovementTypeGetter>(r => r.Ignore(x => x.SPEDDataTypeState));
        builder.ForRecord<INpcFaceTintingLayerGetter>(r => r.Ignore(x => x.TENDDataTypeState));
        builder.ForRecord<IObjectEffectGetter>(r => r.Ignore(x => x.ENITDataTypeState));
        builder.ForRecord<IQuestObjectiveTargetGetter>(r => r.Ignore(x => x.QSTADataTypeState));
        builder.ForRecord<IStaticGetter>(r => r.Ignore(x => x.DNAMDataTypeState));
        builder.ForRecord<ITransformGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<IWaterGetter>(r => r.Ignore(x => x.DNAMDataTypeState));
        builder.ForRecord<IWeatherGetter>(r => r
            .Ignore(x => x.NAM0DataTypeState)
            .Ignore(x => x.FNAMDataTypeState)
            .Ignore(x => x.DATADataTypeState)
            .Ignore(x => x.IMSPDataTypeState));

        // All 10 concrete Container / GRUP header Unknown* metadata properties (not record subrecords).
        // (IFallout4GroupGetter<T>.Unknown & IFallout4ListGroupGetter<T>.Unknown are open-generic mod-level GRUP wrappers.)
        builder.ForRecord<ICellGetter>(r => r
            .Ignore(x => x.UnknownGroupData)
            .Ignore(x => x.PersistentUnknownGroupData)
            .Ignore(x => x.TemporaryUnknownGroupData));
        builder.ForRecord<ICellBlockGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<ICellSubBlockGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<IDialogTopicGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<IQuestGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<IWorldspaceGetter>(r => r.Ignore(x => x.SubCellsUnknown));
        builder.ForRecord<IWorldspaceBlockGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<IWorldspaceSubBlockGetter>(r => r.Ignore(x => x.Unknown));
    }

    // -------------------------------------------------------------------------
    // Part B.3.1: dfZeroSortKey CTDA Unused / String / Dual-View Parameter Slots
    // -------------------------------------------------------------------------

    private static void RegisterConditionDataZeroSortKeyUnusedParameters(SemanticRuleRegistryBuilder builder)
    {
        // Both gmFO4 dfZeroSortKey definitions live in wbConditionParameters (FO4:5062-5063):
        //   {0} wbByteArray('Unknown', 4).IncludeFlag(dfZeroSortKey)
        //   {1} wbByteArray('None', 4, cpIgnore).IncludeFlag(dfZeroSortKey)
        // plus {4} ptString (cpIgnore, ctToSortKey = '0'; actual string lives in CIS1/CIS2 ParameterOneString/TwoString).
        //
        // In Mutagen FO4, FunctionConditionDataBinaryOverlay exposes the SAME 4-byte slot as BOTH
        // ParameterOneNumber (int32) AND ParameterOneRecord (IFormLinkGetter) — and likewise for ParameterTwo*.
        // Therefore:
        // - When slot type is None or String (or unmapped -> None): ignore BOTH *Number and *Record!
        // - When slot type is a FormID type: ignore *Number (unremapped raw uint32), compare *Record (FormKey).
        // - When slot type is numeric/enum/float: ignore *Record (bogus FormKey from int bits), compare *Number.
        // (Composes cleanly with IConditionDataGetter.Reference IgnoreWhen in Fallout4VisibilityFlagAndStringRules
        //  and wbConditionQuestOverlay CustomKey in Fallout4NormalizationAndWorkaroundRules.)
        builder.ForRecord<IFunctionConditionDataGetter>(r => r
            .IgnoreWhen(x => x.ParameterOneNumber, static x => ShouldIgnoreConditionNumberSlot(Condition.GetParameterTypes(x.Function).First))
            .IgnoreWhen(x => x.ParameterOneRecord, static x => ShouldIgnoreConditionRecordSlot(Condition.GetParameterTypes(x.Function).First))
            .IgnoreWhen(x => x.ParameterTwoNumber, static x => ShouldIgnoreConditionNumberSlot(Condition.GetParameterTypes(x.Function).Second))
            .IgnoreWhen(x => x.ParameterTwoRecord, static x => ShouldIgnoreConditionRecordSlot(Condition.GetParameterTypes(x.Function).Second)));
    }

    // -------------------------------------------------------------------------
    // Helpers & Binary Struct Decoders
    // -------------------------------------------------------------------------

    private static void RegisterObjectModPropertyUnused<TEnum>(SemanticRuleRegistryBuilder builder)
        where TEnum : struct, Enum
    {
        builder.ForRecord<IObjectModEnumPropertyGetter<TEnum>>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IObjectModStringPropertyGetter<TEnum>>(r => r.Ignore(x => x.Unused));
    }

    private static bool ShouldIgnoreConditionNumberSlot(Condition.ParameterType parameterType)
        => parameterType is Condition.ParameterType.None or Condition.ParameterType.String
            || IsFormIdConditionParameter(parameterType);

    private static bool ShouldIgnoreConditionRecordSlot(Condition.ParameterType parameterType)
        => !IsFormIdConditionParameter(parameterType);

    private static bool IsFormIdConditionParameter(Condition.ParameterType parameterType)
        => parameterType is Condition.ParameterType.Actor
            or Condition.ParameterType.ActorBase
            or Condition.ParameterType.ActorValue
            or Condition.ParameterType.AssociationType
            or Condition.ParameterType.Cell
            or Condition.ParameterType.Class
            or Condition.ParameterType.DamageType
            or Condition.ParameterType.EncounterZone
            or Condition.ParameterType.EquipType
            or Condition.ParameterType.EventData
            or Condition.ParameterType.Faction
            or Condition.ParameterType.FormList
            or Condition.ParameterType.Furniture
            or Condition.ParameterType.Global
            or Condition.ParameterType.IdleForm
            or Condition.ParameterType.InventoryObject
            or Condition.ParameterType.Keyword
            or Condition.ParameterType.Location
            or Condition.ParameterType.MagicEffect
            or Condition.ParameterType.MagicItem
            or Condition.ParameterType.ObjectReference
            or Condition.ParameterType.Owner
            or Condition.ParameterType.Package
            or Condition.ParameterType.Perk
            or Condition.ParameterType.Quest
            or Condition.ParameterType.Race
            or Condition.ParameterType.ReferencableObject
            or Condition.ParameterType.RefType
            or Condition.ParameterType.Region
            or Condition.ParameterType.Scene
            or Condition.ParameterType.Shout
            or Condition.ParameterType.VoiceType
            or Condition.ParameterType.Weather
            or Condition.ParameterType.Worldspace;

    private static bool ArchetypeHasAssociatedItem(MagicEffectArchetype.TypeEnum type)
        => type is MagicEffectArchetype.TypeEnum.Light
            or MagicEffectArchetype.TypeEnum.Bound
            or MagicEffectArchetype.TypeEnum.SummonCreature
            or MagicEffectArchetype.TypeEnum.Guide
            or MagicEffectArchetype.TypeEnum.PeakValueModifier
            or MagicEffectArchetype.TypeEnum.Cloak
            or (MagicEffectArchetype.TypeEnum)36 // Werewolf in wbMGEFAssocItemDecider (FO4:1369)
            or MagicEffectArchetype.TypeEnum.EnhanceWeapon
            or MagicEffectArchetype.TypeEnum.SpawnHazard
            or MagicEffectArchetype.TypeEnum.Damage
            or MagicEffectArchetype.TypeEnum.Immunity;

    private static string? FormatByteColorSliceKey(ReadOnlyMemorySlice<byte>? raw)
    {
        if (!raw.HasValue)
        {
            return null;
        }

        var span = raw.Value.Span;
        if (span.Length < 3)
        {
            return Convert.ToHexString(span);
        }

        // wbByteColors: [u8 R, u8 G, u8 B, wbUnused(1)] — compare bytes [0..2], ignore byte [3].
        if (span.Length <= 4)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{span[0]:X2}{span[1]:X2}{span[2]:X2}");
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{span[0]:X2}{span[1]:X2}{span[2]:X2}|REM:{Convert.ToHexString(span[4..])}");
    }

    private static string FormatRaceMovementOverridesKey(
        ushort formVersion,
        IReadOnlyList<IMovementDataOverrideGetter> overrides)
    {
        if (overrides.Count == 0)
        {
            return string.Empty;
        }

        // RACE Movement Data Overrides is wbRArrayS(wbRStructSK([0], [MTYP, wbSPED])) (FO4:11187-11190).
        // Sort entries by MovementType FormKey (with full payload tie-break for multiset stability).
        var entries = new string[overrides.Count];
        for (var i = 0; i < overrides.Count; i++)
        {
            entries[i] = FormatSingleRaceMovementOverride(formVersion, overrides[i]);
        }

        if (entries.Length > 1)
        {
            Array.Sort(entries, StringComparer.Ordinal);
        }

        return string.Join(';', entries);
    }

    private static string FormatSingleRaceMovementOverride(
        ushort formVersion,
        IMovementDataOverrideGetter entry)
    {
        var sb = new StringBuilder(256);
        sb.Append(SemanticValueNormalizers.FormatFormKey(entry.MovementType.FormKey));
        sb.Append('=');

        var data = entry.MovementData;
        if (data is null)
        {
            sb.Append("NULL");
            return sb.ToString();
        }

        // wbFormVersionDecider([28, 60, 104]) (FO4:9084-9292):
        //   < 28  -> branch {0}: Left/Right/Forward/Back Walk/Run + Pitch Walk/Run; Roll/Yaw & Unused[0..11] wbUnused
        //   28..59 -> branch {1}: same as {0} + Unused[0..3] is 1x wbFloatAngle (raw rad), Unused[4..11] wbUnused
        //   60..103 -> branch {2}: Left/Right/Forward/Back/Pitch/Roll/Yaw Walk/Run + Unused[0..11] is 3x wbFloatAngle (raw rad)
        //   >= 104 -> branch {3}: all 4 Standing/Walk/Run/Sprint live (Unused1/Unused2 as raw f32 / rad wbFloatAngle); Unused[0..11] wbUnused
        var hasStandingSprint = formVersion >= 104;
        var hasRollYaw = formVersion >= 60;

        AppendDirectionData(sb, data.Left, hasStandingSprint);
        sb.Append('|');
        AppendDirectionData(sb, data.Right, hasStandingSprint);
        sb.Append('|');
        AppendDirectionData(sb, data.Forward, hasStandingSprint);
        sb.Append('|');
        AppendDirectionData(sb, data.Back, hasStandingSprint);
        sb.Append('|');
        AppendRotationData(sb, data.Pitch, hasStandingSprint);

        if (hasRollYaw)
        {
            sb.Append('|');
            AppendRotationData(sb, data.Roll, hasStandingSprint);
            sb.Append('|');
            AppendRotationData(sb, data.Yaw, hasStandingSprint);
        }

        if (!hasStandingSprint && formVersion >= 28)
        {
            // Branch {1} (28..59): 1 trailing wbFloatAngle (bytes 0..3); Branch {2} (60..103): 3 trailing wbFloatAngles (bytes 0..11).
            var trailingAngleCount = formVersion >= 60 ? 3 : 1;
            var span = data.Unused.Span;
            for (var a = 0; a < trailingAngleCount; a++)
            {
                sb.Append('|');
                var offset = a * 4;
                var rawRadians = offset + 4 <= span.Length
                    ? BinaryPrimitives.ReadSingleLittleEndian(span.Slice(offset, 4))
                    : 0.0f;
                sb.Append(SemanticValueNormalizers.NormalizeFloatKey(rawRadians, FloatAngleRule));
            }
        }

        return sb.ToString();
    }

    private static void AppendDirectionData(
        StringBuilder sb,
        IMovementDirectionDataGetter dir,
        bool hasStandingSprint)
    {
        if (hasStandingSprint)
        {
            var standing = BitConverter.Int32BitsToSingle(dir.Unused1);
            sb.Append(SemanticValueNormalizers.NormalizeFloatKey(standing, SemanticFloatRule.Default));
            sb.Append(',');
        }

        sb.Append(SemanticValueNormalizers.NormalizeFloatKey(dir.Walk, SemanticFloatRule.Default));
        sb.Append(',');
        sb.Append(SemanticValueNormalizers.NormalizeFloatKey(dir.Run, SemanticFloatRule.Default));

        if (hasStandingSprint)
        {
            sb.Append(',');
            var sprint = BitConverter.Int32BitsToSingle(dir.Unused2);
            sb.Append(SemanticValueNormalizers.NormalizeFloatKey(sprint, SemanticFloatRule.Default));
        }
    }

    private static void AppendRotationData(
        StringBuilder sb,
        IMovementRotationDataGetter rot,
        bool hasStandingSprint)
    {
        if (hasStandingSprint)
        {
            // Mutagen stores Standing in Int32 Unused1 as raw IEEE-754 radians (NOT pre-degreed!).
            var standingRad = BitConverter.Int32BitsToSingle(rot.Unused1);
            sb.Append(SemanticValueNormalizers.NormalizeFloatKey(standingRad, FloatAngleRule));
            sb.Append(',');
        }

        // Mutagen Walk & Run have isRotation="true" (already degrees -> DegreeAngleRule).
        sb.Append(SemanticValueNormalizers.NormalizeFloatKey(rot.Walk, DegreeAngleRule));
        sb.Append(',');
        sb.Append(SemanticValueNormalizers.NormalizeFloatKey(rot.Run, DegreeAngleRule));

        if (hasStandingSprint)
        {
            sb.Append(',');
            // Mutagen stores Sprint in Int32 Unused2 as raw IEEE-754 radians (NOT pre-degreed!).
            var sprintRad = BitConverter.Int32BitsToSingle(rot.Unused2);
            sb.Append(SemanticValueNormalizers.NormalizeFloatKey(sprintRad, FloatAngleRule));
        }
    }
}
