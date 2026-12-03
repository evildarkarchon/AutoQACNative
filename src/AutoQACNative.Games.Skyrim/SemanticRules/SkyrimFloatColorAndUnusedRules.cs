using System.Buffers.Binary;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using AutoQACNative.Core.Adapters.SemanticComparison;
using Mutagen.Bethesda.Skyrim;
using Noggog;

namespace AutoQACNative.Games.Skyrim.SemanticRules;

/// <summary>
/// Audited Skyrim SE/AE (<c>gmSSE</c>) semantic ITM comparison rules covering Part A.2
/// (angle floats, scaled/clamped floats, float color channels) and Part A.3
/// (<c>wbByteColors</c> vs. live <c>wbByteRGBA</c>, <c>wbUnused</c>, literal <c>'Unused'</c>,
/// <c>dfZeroSortKey</c>, flag padding masks, and the Mutagen suspect-property reverse audit).
/// </summary>
internal static class SkyrimFloatColorAndUnusedRules
{
    private const double RadiansToDegrees = 180.0 / Math.PI;

    private static readonly SemanticFloatRule FloatAngleRule = new(SemanticFloatRuleKind.FloatAngle);
    private static readonly SemanticFloatRule ColorChannelRule = new(
        SemanticFloatRuleKind.ColorChannel,
        Scale: 255.0,
        Digits: 0,
        Min: 0.0,
        Max: 255.0);

    private static readonly MethodInfo RegisterConditionDataIgnoreMethod = typeof(SkyrimFloatColorAndUnusedRules)
        .GetMethod(nameof(RegisterConditionDataPropertyIgnore), BindingFlags.Static | BindingFlags.NonPublic)!;

    /// <summary>
    /// Registers all audited Part A.2 and Part A.3 Skyrim SE/AE semantic rules onto <paramref name="builder"/>.
    /// </summary>
    internal static void Register(SemanticRuleRegistryBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        RegisterAngleFloats(builder);
        RegisterScaledClampedAndColorChannelFloats(builder);
        RegisterByteAndRgbaColors(builder);
        RegisterFlagAndCompositeByteMasks(builder);
        RegisterWbUnusedAndLiteralUnused(builder);
        RegisterSyntheticVersioningAndGrupHeaderProperties(builder);
        RegisterConditionDataZeroSortKeyUnusedParameters(builder);
    }

    // -------------------------------------------------------------------------
    // Part A.2.1: Angle Floats (wbFloatAngle)
    // -------------------------------------------------------------------------

    private static void RegisterAngleFloats(SemanticRuleRegistryBuilder builder)
    {
        // 1-3. REFR, ACHR, and all 8 IAPlacedTrapGetter (PARW/PBAR/PBEA/PCON/PFLA/PGRE/PHZD/PMIS)
        //      DATA\Rotation (wbVec3PosRot(DATA).SetRequired) all project through IPlacementGetter.Rotation.
        //      Upstream TES5Edit 4.1.5s bug (TES5Edit/Core/wbInterface.pas:20574-20582): TwbFloatDef.AfterClone
        //      writes `with Self as TwbFloatDef` instead of `with aSource as TwbFloatDef`, so when wbVec3PosRot(DATA)
        //      clones its inner struct via SetSummaryKeyOnValue, fdNormalizer (wbNormalizeRadians) is wiped to nil.
        //      As a result, live SSEEdit 4.1.5s scales DATA\Rotation by 180/Pi rounded to 4 decimals (with
        //      SingleSameValue zero-collapse) WITHOUT modulo-360° wrapping (2*Pi => 360.0000 != 0.0000).
        //      Matching xEdit 4.1.5s's exact ScaledFloat behavior avoids false-positive ITM removals.
        builder.ForRecord<IPlacementGetter>(r => r
            .ScaledFloat(x => x.Rotation, scale: RadiansToDegrees, digits: 4));

        // 4. REFR XTEL\Position/Rotation\Rotation (wbVec3PosRot, raw radians P3Float).
        builder.ForRecord<ITeleportDestinationGetter>(r => r
            .FloatAngle(x => x.Rotation));

        // 5. BPTD Body Parts[*]\BPND\Gore Effects Positioning\Rotation (wbVec3PosRot, raw radians P3Float).
        builder.ForRecord<IBodyPartGetter>(r => r
            .FloatAngle(x => x.GoreRotation));

        // 6. REFR & ACHR XRGD Ragdoll Data (wbRagdoll): opaque array of 28-byte bone structs
        //    [u8 BoneId, wbUnused(3), Vec3 Pos, Vec3Rot Rot (3x wbFloatAngle)].
        //    (Note: SCOL DATA\Placements[*]\Rotation is the 7th xEdit site, unmodeled in Mutagen 0.54.4.)
        builder.ForRecord<IPlacedObjectGetter>(r => r
            .CustomKey(x => x.RagdollData, static (_, value, _) => FormatRagdollDataKey(value)));

        builder.ForRecord<IPlacedNpcGetter>(r => r
            .CustomKey(x => x.RagdollData, static (_, value, _) => FormatRagdollDataKey(value)));
    }

    // -------------------------------------------------------------------------
    // Part A.2.2 & A.2.3: SetNormalizer, wbFloatColors/RGBA, & Non-Default Floats
    // -------------------------------------------------------------------------

    private static void RegisterScaledClampedAndColorChannelFloats(SemanticRuleRegistryBuilder builder)
    {
        // wbXSCL Scale [0.0, 10.0] (raw Single? on REFR, ACHR, and all 8 IAPlacedTrapGetter types)
        // plus XRDS Radius rounded to 2 decimals on REFR and ACHR.
        builder.ForRecord<IPlacedObjectGetter>(r => r
            .ScaledFloat(x => x.Scale, min: 0.0, max: 10.0)
            .ScaledFloat(x => x.Radius, digits: 2));

        builder.ForRecord<IPlacedNpcGetter>(r => r
            .ScaledFloat(x => x.Scale, min: 0.0, max: 10.0)
            .ScaledFloat(x => x.Radius, digits: 2));

        builder.ForRecord<IAPlacedTrapGetter>(r => r
            .ScaledFloat(x => x.Scale, min: 0.0, max: 10.0));

        // LIGH: DATA\FOV [0.001, 160] 4 digits, FNAM FadeValue [0, 10] 4 digits,
        // FalloffExponent / NearClip / FlickerIntensityAmplitude / FlickerMovementAmplitude / Weight (4 digits),
        // FlickerPeriod (scale 0.01, 4 digits). DontShow guards compose orthogonally from A.4.
        builder.ForRecord<ILightGetter>(r => r
            .ScaledFloat(x => x.FOV, digits: 4, min: 0.001, max: 160.0)
            .ScaledFloat(x => x.FadeValue, digits: 4, min: 0.0, max: 10.0)
            .ScaledFloat(x => x.FalloffExponent, digits: 4)
            .ScaledFloat(x => x.NearClip, digits: 4)
            .ScaledFloat(x => x.FlickerPeriod, scale: 0.01, digits: 4)
            .ScaledFloat(x => x.FlickerIntensityAmplitude, digits: 4)
            .ScaledFloat(x => x.FlickerMovementAmplitude, digits: 4)
            .ScaledFloat(x => x.Weight, digits: 4));

        // VOLI: ENAM/FNAM/GNAM raw Single? wbRFloatColors channels — clamp [0, 1] -> [0, 255] 0 digits
        // (avoids Mutagen IBinaryStreamExt.GetColorByte f >= 255 wrap-around).
        builder.ForRecord<IVolumetricLightingGetter>(r => r
            .FloatColorChannel(x => x.ColorR)
            .FloatColorChannel(x => x.ColorG)
            .FloatColorChannel(x => x.ColorB));

        // REFR XPRM: Bounds is ALREADY pre-scaled *2 by Mutagen (PlacedPrimitive.cs:22-24), so scale = 1.0, digits = 4.
        // Unknown is the LIVE Alpha float channel of wbFloatRGBA (scale *255, clamp [0, 255], 0 digits).
        builder.ForRecord<IPlacedPrimitiveGetter>(r => r
            .ScaledFloat(x => x.Bounds, scale: 1.0, digits: 4)
            .FloatColorChannel(x => x.Unknown));

        // IMGS ENAM: legacy 56-byte struct containing 11 default floats + 3 wbFloatColors RGB floats.
        builder.ForRecord<IImageSpaceGetter>(r => r
            .CustomKey(x => x.ENAM, static (_, value, _) => FormatImageSpaceEnamKey(value)));

        // MOVT SPED: 8 walk/run speeds (2 digits) + 3 raw-radian rotation speeds (scale 180/pi, 2 digits, no [0,360) wrap).
        builder.ForRecord<IMovementTypeGetter>(r => r
            .ScaledFloat(x => x.LeftWalk, digits: 2)
            .ScaledFloat(x => x.LeftRun, digits: 2)
            .ScaledFloat(x => x.RightWalk, digits: 2)
            .ScaledFloat(x => x.RightRun, digits: 2)
            .ScaledFloat(x => x.ForwardWalk, digits: 2)
            .ScaledFloat(x => x.ForwardRun, digits: 2)
            .ScaledFloat(x => x.BackWalk, digits: 2)
            .ScaledFloat(x => x.BackRun, digits: 2)
            .ScaledFloat(x => x.RotateInPlaceWalk, scale: RadiansToDegrees, digits: 2)
            .ScaledFloat(x => x.RotateInPlaceRun, scale: RadiansToDegrees, digits: 2)
            .ScaledFloat(x => x.RotateWhileMovingRun, scale: RadiansToDegrees, digits: 2));

        // MOVT INAM: Directional & RotationSpeed (scale 180/pi, 4 digits), MovementSpeed (4 digits).
        builder.ForRecord<IAnimationChangeThresholdsGetter>(r => r
            .ScaledFloat(x => x.Directional, scale: RadiansToDegrees, digits: 4)
            .ScaledFloat(x => x.MovementSpeed, digits: 4)
            .ScaledFloat(x => x.RotationSpeed, scale: RadiansToDegrees, digits: 4));

        // REFR XOCP (OcclusionPlane) & XPTL (RoomPortal): Bounding.xml reads raw Single -> scale *2, default digits.
        builder.ForRecord<IBoundingGetter>(r => r
            .ScaledFloat(x => x.Width, scale: 2.0)
            .ScaledFloat(x => x.Height, scale: 2.0));

        // WRLD ONAM: WorldMapCellOffset is raw P3Float -> scale *0.01, default digits.
        // Note: IStoryManagerQuestGetter.HoursUntilReset (/24) and IWorldspaceGetter.ObjectBoundsMin/Max (/4096)
        // are ALREADY pre-scaled by Mutagen and intentionally use default float comparison without rescaling.
        builder.ForRecord<IWorldspaceGetter>(r => r
            .ScaledFloat(x => x.WorldMapCellOffset, scale: 0.01));
    }

    // -------------------------------------------------------------------------
    // Part A.3.1.2 & A.8.2: 37 wbByteColors (RgbIgnoreAlpha) + 2 <ByteArray> RGB
    //                       vs. 6 Live wbByteRGBA + 1 wbFloatRGBA (LiveRgba)
    // -------------------------------------------------------------------------

    private static void RegisterByteAndRgbaColors(SemanticRuleRegistryBuilder builder)
    {
        // All 37 Mutagen <Color binaryType="Alpha"> properties mapping to xEdit wbByteColors
        // ([u8 R, u8 G, u8 B, wbUnused(1)]): compare R, G, B only; IGNORE Color.A.

        // 1-7. IAmbientColorsGetter (used by CELL.Lighting, LGTM.DirectionalAmbientColors, WTHR.DirectionalAmbientLightingColors)
        builder.ForRecord<IAmbientColorsGetter>(r => r
            .RgbIgnoreAlpha(x => x.DirectionalXPlus)
            .RgbIgnoreAlpha(x => x.DirectionalXMinus)
            .RgbIgnoreAlpha(x => x.DirectionalYPlus)
            .RgbIgnoreAlpha(x => x.DirectionalYMinus)
            .RgbIgnoreAlpha(x => x.DirectionalZPlus)
            .RgbIgnoreAlpha(x => x.DirectionalZMinus)
            .RgbIgnoreAlpha(x => x.Specular));

        // 8. IDecalGetter.Color (IPCT / TXST DODT)
        builder.ForRecord<IDecalGetter>(r => r
            .RgbIgnoreAlpha(x => x.Color));

        // 9. IActivatorGetter.MarkerColor (ACTI PNAM)
        builder.ForRecord<IActivatorGetter>(r => r
            .RgbIgnoreAlpha(x => x.MarkerColor));

        // 10-13. ICellLightingGetter (CELL XCLL)
        builder.ForRecord<ICellLightingGetter>(r => r
            .RgbIgnoreAlpha(x => x.AmbientColor)
            .RgbIgnoreAlpha(x => x.DirectionalColor)
            .RgbIgnoreAlpha(x => x.FogNearColor)
            .RgbIgnoreAlpha(x => x.FogFarColor));

        // 14. ICollisionLayerGetter.DebugColor (COLL FNAM)
        builder.ForRecord<ICollisionLayerGetter>(r => r
            .RgbIgnoreAlpha(x => x.DebugColor));

        // 15-22. IEffectShaderGetter (EFSH DATA)
        builder.ForRecord<IEffectShaderGetter>(r => r
            .RgbIgnoreAlpha(x => x.FillColorKey1)
            .RgbIgnoreAlpha(x => x.FillColorKey2)
            .RgbIgnoreAlpha(x => x.FillColorKey3)
            .RgbIgnoreAlpha(x => x.EdgeEffectColor)
            .RgbIgnoreAlpha(x => x.ColorKey1)
            .RgbIgnoreAlpha(x => x.ColorKey2)
            .RgbIgnoreAlpha(x => x.ColorKey3)
            .RgbIgnoreAlpha(x => x.EdgeColor));

        // 23. ILightGetter.Color (LIGH DATA)
        builder.ForRecord<ILightGetter>(r => r
            .RgbIgnoreAlpha(x => x.Color));

        // 24-27. ILightingTemplateGetter (LGTM DATA)
        builder.ForRecord<ILightingTemplateGetter>(r => r
            .RgbIgnoreAlpha(x => x.AmbientColor)
            .RgbIgnoreAlpha(x => x.DirectionalColor)
            .RgbIgnoreAlpha(x => x.FogNearColor)
            .RgbIgnoreAlpha(x => x.FogFarColor));

        // 28-29. ILinkedReferenceColorGetter (ACHR/REFR XCLP)
        builder.ForRecord<ILinkedReferenceColorGetter>(r => r
            .RgbIgnoreAlpha(x => x.Start)
            .RgbIgnoreAlpha(x => x.End));

        // 30. IRegionGetter.MapColor (REGN RCLR)
        builder.ForRecord<IRegionGetter>(r => r
            .RgbIgnoreAlpha(x => x.MapColor));

        // 31-33. IWaterGetter (WATR DNAM)
        builder.ForRecord<IWaterGetter>(r => r
            .RgbIgnoreAlpha(x => x.ShallowColor)
            .RgbIgnoreAlpha(x => x.DeepColor)
            .RgbIgnoreAlpha(x => x.ReflectionColor));

        // 34-37. IWeatherColorGetter (WTHR NAM0 / PNAM / NAM2 / NAM3)
        builder.ForRecord<IWeatherColorGetter>(r => r
            .RgbIgnoreAlpha(x => x.Sunrise)
            .RgbIgnoreAlpha(x => x.Day)
            .RgbIgnoreAlpha(x => x.Sunset)
            .RgbIgnoreAlpha(x => x.Night));

        // 2 raw <ByteArray> wbByteColors: FLOR.PNAM & FURN.PNAM — compare bytes [0..2] (RGB), ignore byte [3] (wbUnused(1)).
        builder.ForRecord<IFloraGetter>(r => r
            .CustomKey(x => x.PNAM, static (_, value, _) => FormatByteColorSliceKey(value)));

        builder.ForRecord<IFurnitureGetter>(r => r
            .CustomKey(x => x.PNAM, static (_, value, _) => FormatByteColorSliceKey(value)));

        // All 6 live wbByteRGBA <Color binaryType="Alpha"> properties (compare R, G, B, AND A):
        builder.ForRecord<IKeywordGetter>(r => r.LiveRgba(x => x.Color));
        builder.ForRecord<ILocationReferenceTypeGetter>(r => r.LiveRgba(x => x.Color));
        builder.ForRecord<IActionRecordGetter>(r => r.LiveRgba(x => x.Color));
        builder.ForRecord<ILocationGetter>(r => r.LiveRgba(x => x.Color));
        builder.ForRecord<IColorRecordGetter>(r => r.LiveRgba(x => x.Color));
        builder.ForRecord<ITintLayerGetter>(r => r.LiveRgba(x => x.Color));

        // Plus the 1 live wbFloatRGBA <Color binaryType="AlphaFloat"> property (IMAD TintColor / FadeColor):
        builder.ForRecord<IColorFrameGetter>(r => r.LiveRgba(x => x.Color));
    }

    // -------------------------------------------------------------------------
    // Part A.3.1.1 & A.3.4: Composite Padding Masks & aUnknownIsUnused FlagMasks
    // -------------------------------------------------------------------------

    private static void RegisterFlagAndCompositeByteMasks(SemanticRuleRegistryBuilder builder)
    {
        // BODT (ARMA/ARMO/RACE): [u8 Flags (LIVE), wbUnused(3)] -> mask low byte (0xFF).
        // (Note: IBodyTemplateGetter.ActsLike44 is handled in SkyrimNormalizationAndWorkaroundRules.)
        builder.ForRecord<IBodyTemplateGetter>(r => r
            .FlagMask(x => x.Flags, 0xFFUL));

        // CELL XCLC: [u8 Land Flags (bits 0..3 named, aUnknownIsUnused=True), wbUnused(3)] -> mask bits 0..3 (0x0F).
        builder.ForRecord<ICellGridGetter>(r => r
            .FlagMask(x => x.Flags, 0x0FUL));

        // EFSH DATA:
        // - Unknown (bytes 0..3): [u8 Flags (Unused) (LIVE cpNormal), wbUnused(3)] -> mask low byte (0xFF).
        // - SceneGraphEmitDepthLimit (final 4 bytes): [u16 LIVE cpNormal, wbUnused(2)] -> mask low 16 bits (0xFFFF).
        builder.ForRecord<IEffectShaderGetter>(r => r
            .FlagMask(x => x.Unknown, 0xFFUL)
            .FlagMask(x => x.SceneGraphEmitDepthLimit, 0xFFFFUL));

        // IMAD DNAM DoF: [u8 DoF-UseTarget (LIVE), u8 DoF Flags (LIVE), wbUnused(2)] -> mask low 16 bits (0xFFFF).
        builder.ForRecord<IImageSpaceAdapterGetter>(r => r
            .FlagMask(x => x.DepthOfFieldFlags, 0xFFFFUL));

        // QUST QSTA: [u8 Compass Marker Ignores Locks (LIVE), wbUnused(3)] -> mask low byte (0xFF).
        builder.ForRecord<IQuestTargetGetter>(r => r
            .FlagMask(x => x.Flags, 0xFFUL));

        // REFR TNAM Map Marker: [u8 Type (LIVE), wbUnused(1)] -> mask low byte (0xFF).
        builder.ForRecord<IMapMarkerGetter>(r => r
            .FlagMask(x => x.Type, 0xFFUL));

        // IPCT/TXST DODT\Flags: bits 0..3 named, aUnknownIsUnused=True -> 0x0F.
        builder.ForRecord<IDecalGetter>(r => r
            .FlagMask(x => x.Flags, 0x0FUL));

        // IDLE DATA\Flags: bits 0..3 named, aUnknownIsUnused=True -> 0x0F.
        builder.ForRecord<IIdleAnimationGetter>(r => r
            .FlagMask(x => x.Flags, 0x0FUL));

        // PACK PKDT\InterruptFlags & PFO2 Set/Clear InterruptFlags: bits {0..7, 9}, aUnknownIsUnused=True -> 0x02FF.
        builder.ForRecord<IPackageGetter>(r => r
            .FlagMask(x => x.InterruptFlags, 0x02FFUL));

        builder.ForRecord<IPackageFlagsOverrideGetter>(r => r
            .FlagMask(x => x.SetInterruptFlags, 0x02FFUL)
            .FlagMask(x => x.ClearInterruptFlags, 0x02FFUL));

        // RACE VNAM EquipmentFlags: bits 0..12 named, aUnknownIsUnused=True -> 0x1FFF.
        builder.ForRecord<IRaceGetter>(r => r
            .FlagMask(x => x.EquipmentFlags, 0x1FFFUL));

        // RACE MPAV AvailableMorphs:
        // - Brow: bytes 0..3 = wbBrowMorphFlags (bits 0..20, mask 0x001FFFFF, aUnknownIsUnused=True), bytes 4..31 LIVE.
        // - Eye: bytes 0..3 = wbEyesMorphFlags01 (all 32 bits LIVE), byte 4 = wbEyesMorphFlags02 (bits 0..6, mask 0x7F), bytes 5..31 LIVE.
        builder.ForRecord<IAvailableMorphsGetter>(r => r
            .CustomKey(x => x.Brow, static (_, value, _) => FormatBrowMorphKey(value))
            .CustomKey(x => x.Eye, static (_, value, _) => FormatEyeMorphKey(value)));

        // WRLD PNAM Parent Use Flags: bits {0,1,2,3,4,6} named, aUnknownIsUnused=True -> 0x5F (ignores bit 5 UseImageSpaceData & bits 7..15).
        builder.ForRecord<IWorldspaceParentGetter>(r => r
            .FlagMask(x => x.Flags, 0x5FUL));

        // WRLD DATA Flags: bits {0,1,3,4,5,6,7} named, aUnknownIsUnused=True -> 0xFB (ignores unnamed bit 2).
        builder.ForRecord<IWorldspaceGetter>(r => r
            .FlagMask(x => x.Flags, 0xFBUL));

        // WATR DNAM Unknown3 (20 bytes): byte 0 Texture Blend (u8 LIVE), bytes 1..3 wbUnused(3) IGNORED,
        // bytes 4..19 Rain Simulator (4x float LIVE).
        builder.ForRecord<IWaterGetter>(r => r
            .CustomKey(x => x.Unknown3, static (_, value, _) => FormatWaterUnknown3Key(value)));

        // Note: IPerkQuestEffectGetter.Unknown (Mutagen Bug #1), IEnableParentReferenceGetter.Grid (Mutagen Bug #2),
        // and IWeaponDataGetter.Flags (A.4.1 aFlagsToIgnore + A.7.3 wbWEAPAfterLoad) are registered in sibling modules.
    }

    // -------------------------------------------------------------------------
    // Part A.3.1.3, A.3.2, A.3.5.1, A.3.5.2: wbUnused, Literal 'Unused', & Fluff
    // (NEVER blinding the 4 live *Unused* or 58 live *Unknown* properties!)
    // -------------------------------------------------------------------------

    private static void RegisterWbUnusedAndLiteralUnused(SemanticRuleRegistryBuilder builder)
    {
        // --- Non-suspect-named wbUnused & literal 'Unused' definitions ---

        // wbCOED: wbUnused(4) when Owner is untyped (neither NPC_ nor FACT).
        builder.ForRecord<IUntypedOwnerGetter>(r => r
            .Ignore(x => x.VariableData));

        // BOOK DATA: wbUnused(4) Teaches branch 0 (neither TeachesSkill nor TeachesSpell).
        builder.ForRecord<IBookTeachesNothingGetter>(r => r
            .Ignore(x => x.RawContent));

        // SOPM CNAM: wbUnused(CNAM, 0). (FNAM & SNAM are wbUnknown -> LIVE, untouched!)
        builder.ForRecord<ISoundOutputModelGetter>(r => r
            .Ignore(x => x.CNAM));

        // RACE wbBodyParts: wbUnused(INDX, 0) -> IBodyDataGetter.Index (non-obvious name).
        builder.ForRecord<IBodyDataGetter>(r => r
            .Ignore(x => x.Index));

        // LGTM DATA: wbAmbientColors('Unused') -> literal 'Unused' hides entire embedded AmbientColors substruct!
        // (DirectionalAmbientColors [DALC] is LIVE and NOT ignored.)
        builder.ForRecord<ILightingTemplateGetter>(r => r
            .Ignore(x => x.AmbientColors));

        // MGEF DATA\Assoc. Item branch 0: wbFormIDCk('Unused', [NULL]) when archetype has no associated item.
        builder.ForRecord<IMagicEffectArchetypeGetter>(r => r
            .IgnoreWhen(x => x.Association, static x => !ArchetypeHasAssociatedItem(x.Type)));

        // --- All 22 verified IGNORE *Unused* properties (A.3.5.1) ---
        // (Live *Unused* preserved: ICellNavmeshParentGetter.UnusedWorldspaceParent,
        //  INavigationMapInfoCellParentGetter.Unused, IWaterGetter.UnusedNoisemaps, IWeaponGetter.Unused;
        //  Conditional preserved for A.4.2: IPackageBranchGetter.FlagsOverrideUnused.)

        builder.ForRecord<IAIDataGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IAlphaLayerDataGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IBookGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<ICriticalDataGetter>(r => r
            .Ignore(x => x.Unused)
            .Ignore(x => x.Unused2)
            .Ignore(x => x.Unused3)
            .Ignore(x => x.Unused4));
        builder.ForRecord<ILayerHeaderGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<ILockDataGetter>(r => r
            .Ignore(x => x.Unused)
            .Ignore(x => x.Unused2));
        builder.ForRecord<INavigationDoorLinkGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IPlayerSkillsGetter>(r => r
            .Ignore(x => x.Unused)
            .Ignore(x => x.Unused2));
        builder.ForRecord<ISceneActionGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<ISceneGetter>(r => r
            .Ignore(x => x.Unused)
            .Ignore(x => x.Unused2));
        builder.ForRecord<IScenePhaseGetter>(r => r
            .Ignore(x => x.Unused)
            .Ignore(x => x.Unused2));
        builder.ForRecord<IScriptObjectPropertyGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IStaticGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IWeaponDataGetter>(r => r
            .Ignore(x => x.Unused)
            .Ignore(x => x.Unused2));

        // --- All 45 verified IGNORE *Unknown* properties (A.3.5.2) ---
        // (All 58 LIVE *Unknown* properties remain live and untouched!
        //  3 MIXED *Unknown* are masked/decoded via FlagMask/CustomKey;
        //  1 CONDITIONAL IPackageBranchGetter.Unknown is governed by A.4.2.)

        builder.ForRecord<IConditionGetter>(r => r
            .Ignore(x => x.Unknown1)
            .Ignore(x => x.Unknown2));
        builder.ForRecord<IDialogResponseGetter>(r => r
            .Ignore(x => x.Unknown)
            .Ignore(x => x.Unknown2)
            .Ignore(x => x.Unknown3));
        builder.ForRecord<IDialogResponsesGetter>(r => r.Ignore(x => x.UnknownData));
        builder.ForRecord<IEnableParentGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<IGrassGetter>(r => r
            .Ignore(x => x.Unknown)
            .Ignore(x => x.Unknown2)
            .Ignore(x => x.Unknown3));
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
        builder.ForRecord<IImageSpaceDepthOfFieldGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<ILandscapeVertexHeightMapGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<ILeveledItemEntryDataGetter>(r => r
            .Ignore(x => x.Unknown)
            .Ignore(x => x.Unknown2));
        builder.ForRecord<ILeveledNpcEntryDataGetter>(r => r
            .Ignore(x => x.Unknown)
            .Ignore(x => x.Unknown2));
        builder.ForRecord<ILeveledSpellEntryDataGetter>(r => r
            .Ignore(x => x.Unknown)
            .Ignore(x => x.Unknown2));
        builder.ForRecord<ILightingTemplateGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<IMagicEffectGetter>(r => r.Ignore(x => x.Unknown1));
        builder.ForRecord<IPackageFlagsOverrideGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<IPackageGetter>(r => r.Ignore(x => x.Unknown3));
        builder.ForRecord<ISoundOutputAttenuationGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<IWeatherGetter>(r => r
            .Ignore(x => x.Unknown)
            .Ignore(x => x.UnknownColor));

        // --- All 2 *Fluff* properties (wbUnused(3) on PRKR & SNAM) ---
        builder.ForRecord<IPerkPlacementGetter>(r => r.Ignore(x => x.Fluff));
        builder.ForRecord<IRankPlacementGetter>(r => r.Ignore(x => x.Fluff));
    }

    // -------------------------------------------------------------------------
    // Part A.3.5: All 31 Synthetic *Versioning / *DataTypeState Properties
    //             & Container GRUP Header Unknown* Properties
    // -------------------------------------------------------------------------

    private static void RegisterSyntheticVersioningAndGrupHeaderProperties(SemanticRuleRegistryBuilder builder)
    {
        // All 31 synthetic Mutagen *Versioning / *DataTypeState properties:
        // Ignoring these flags lets Mutagen's default-zero truncated fields match xEdit's esOptionalAndMissing.
        builder.ForRecord<IAmbientColorsGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<IAmmunitionGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<ICameraShotGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<ICellLightingGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<ICombatStyleCloseRangeGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<ICombatStyleFlightGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<ICombatStyleGetter>(r => r.Ignore(x => x.CSGDDataTypeState));
        builder.ForRecord<ICombatStyleMeleeGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<ICrimeValuesGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<ICriticalDataGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<IDebrisModelGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<IEffectShaderGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<IEnableParentGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<IEncounterZoneGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<IExplosionGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<IImageSpaceDepthOfFieldGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<ILightDataGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<ILightingTemplateGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<ILinkedReferencesGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<IMaterialObjectGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<IMovementTypeGetter>(r => r.Ignore(x => x.SPEDDataTypeState));
        builder.ForRecord<IObjectEffectGetter>(r => r.Ignore(x => x.ENITDataTypeState));
        builder.ForRecord<IProjectileGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<IQuestAdapterGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<IRaceGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<IShaderParticleGeometryGetter>(r => r.Ignore(x => x.DATADataTypeState));
        builder.ForRecord<IStaticGetter>(r => r.Ignore(x => x.DNAMDataTypeState));
        builder.ForRecord<IWaterGetter>(r => r.Ignore(x => x.DNAMDataTypeState));
        builder.ForRecord<IWaterReflectionGetter>(r => r.Ignore(x => x.Versioning));
        builder.ForRecord<IWeatherGetter>(r => r.Ignore(x => x.NAM0DataTypeState));
        builder.ForRecord<IWorldspaceMapGetter>(r => r.Ignore(x => x.Versioning));

        // Container / GRUP header Unknown* metadata properties (not record subrecords).
        // (ISkyrimGroupGetter<T>.Unknown & ISkyrimListGroupGetter<T>.Unknown are open-generic mod-level GRUP wrappers.)
        builder.ForRecord<ICellGetter>(r => r
            .Ignore(x => x.UnknownGroupData)
            .Ignore(x => x.PersistentUnknownGroupData)
            .Ignore(x => x.TemporaryUnknownGroupData));
        builder.ForRecord<IDialogTopicGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<IWorldspaceGetter>(r => r.Ignore(x => x.SubCellsUnknown));
        builder.ForRecord<ICellBlockGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<ICellSubBlockGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<IWorldspaceBlockGetter>(r => r.Ignore(x => x.Unknown));
        builder.ForRecord<IWorldspaceSubBlockGetter>(r => r.Ignore(x => x.Unknown));
    }

    // -------------------------------------------------------------------------
    // Part A.3.3: All 9 dfZeroSortKey Definitions (CTDA Unused Parameters)
    // -------------------------------------------------------------------------

    private static void RegisterConditionDataZeroSortKeyUnusedParameters(SemanticRuleRegistryBuilder builder)
    {
        // All 9 gmSSE dfZeroSortKey definitions live in CTDA (wbDefinitionsTES5.pas:3867-3877, 3909)
        // and carry cpIgnore + dfZeroSortKey. Mutagen models these 4-byte unused parameter slots as
        // Int32 / String? rather than <ByteArray>, so Ignore(...) suppresses both conflict checks and
        // sort-key contributions with exact xEdit parity.

        // 8 dfZeroSortKey VATS slots {7, 8, 11, 12, 13, 14, 16, 17} + 1 cpIgnore VATS slot {4} (TargetDistance):
        builder.ForRecord<IGetVATSValueIsSuccessConditionDataGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IGetVATSValueIsCriticalConditionDataGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IGetVATSValueIsFatalConditionDataGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IGetVATSValueExplodePartConditionDataGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IGetVATSValueDismemberPartConditionDataGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IGetVATSValueCripplePartConditionDataGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IGetVATSValueIsStrangerConditionDataGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IGetVATSValueIsParalyzingPalmConditionDataGetter>(r => r.Ignore(x => x.Unused));
        builder.ForRecord<IGetVATSValueTargetDistanceConditionDataGetter>(r => r.Ignore(x => x.Unused));

        // wbConditionParameters[1] ('None', cpIgnore + dfZeroSortKey) across all concrete I*ConditionDataGetter types.
        // CRITICAL: Filter by CLR type (Int32 / string) so IGetVATSBackTargetVisibleConditionDataGetter.FirstUnusedIntParameter
        // (type IFormLinkOrIndexGetter<IPlacedSimpleGetter>, mapping to live ParamType1: ptReference at TES5:486) is PRESERVED!
        var conditionDataBase = typeof(IConditionDataGetter);
        var skyrimAssembly = conditionDataBase.Assembly;
        const BindingFlags declaredInstance = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        foreach (var type in skyrimAssembly.GetTypes())
        {
            if (!type.IsInterface
                || type.IsGenericTypeDefinition
                || type == conditionDataBase
                || !conditionDataBase.IsAssignableFrom(type)
                || !type.Name.EndsWith("Getter", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var prop in type.GetProperties(declaredInstance))
            {
                if (prop.GetIndexParameters().Length != 0)
                {
                    continue;
                }

                var isUnusedInt = (prop.Name.Equals("FirstUnusedIntParameter", StringComparison.Ordinal)
                        || prop.Name.Equals("SecondUnusedIntParameter", StringComparison.Ordinal))
                    && prop.PropertyType == typeof(int);

                var isUnusedString = (prop.Name.Equals("FirstUnusedStringParameter", StringComparison.Ordinal)
                        || prop.Name.Equals("SecondUnusedStringParameter", StringComparison.Ordinal))
                    && prop.PropertyType == typeof(string);

                if (!isUnusedInt && !isUnusedString)
                {
                    continue;
                }

                RegisterConditionDataIgnoreMethod
                    .MakeGenericMethod(type, prop.PropertyType)
                    .Invoke(null, [builder, prop]);
            }
        }
    }

    private static void RegisterConditionDataPropertyIgnore<TConditionData, TProp>(
        SemanticRuleRegistryBuilder builder,
        PropertyInfo property)
        where TConditionData : class
    {
        var param = Expression.Parameter(typeof(TConditionData), "x");
        var lambda = Expression.Lambda<Func<TConditionData, TProp>>(
            Expression.Property(param, property),
            param);

        builder.ForRecord<TConditionData>(r => r.Ignore(lambda));
    }

    // -------------------------------------------------------------------------
    // Helpers & Binary Struct Decoders
    // -------------------------------------------------------------------------

    private static bool ArchetypeHasAssociatedItem(MagicEffectArchetype.TypeEnum type)
        => type is MagicEffectArchetype.TypeEnum.Light
            or MagicEffectArchetype.TypeEnum.Bound
            or MagicEffectArchetype.TypeEnum.SummonCreature
            or MagicEffectArchetype.TypeEnum.Guide
            or MagicEffectArchetype.TypeEnum.PeakValueModifier
            or MagicEffectArchetype.TypeEnum.Cloak
            or MagicEffectArchetype.TypeEnum.Werewolf
            or MagicEffectArchetype.TypeEnum.EnhanceWeapon
            or MagicEffectArchetype.TypeEnum.SpawnHazard
            or MagicEffectArchetype.TypeEnum.VampireLord;

    private static string? FormatRagdollDataKey(ReadOnlyMemorySlice<byte>? raw)
    {
        if (!raw.HasValue)
        {
            return null;
        }

        var span = raw.Value.Span;
        if (span.IsEmpty)
        {
            return string.Empty;
        }

        // wbRagdoll (Common:9468-9475): 28-byte bone structs:
        // [0] u8 BoneId, [1..3] wbUnused(3), [4..15] Vec3 Pos (3x float), [16..27] Vec3Rot Rot (3x wbFloatAngle).
        const int boneStride = 28;
        var boneCount = span.Length / boneStride;
        var remainder = span.Length % boneStride;
        var sb = new StringBuilder(boneCount * 96 + remainder * 2 + 8);

        for (var i = 0; i < boneCount; i++)
        {
            if (i > 0)
            {
                sb.Append(';');
            }

            var bone = span.Slice(i * boneStride, boneStride);
            var boneId = bone[0];
            var posX = BinaryPrimitives.ReadSingleLittleEndian(bone.Slice(4, 4));
            var posY = BinaryPrimitives.ReadSingleLittleEndian(bone.Slice(8, 4));
            var posZ = BinaryPrimitives.ReadSingleLittleEndian(bone.Slice(12, 4));
            var rotX = BinaryPrimitives.ReadSingleLittleEndian(bone.Slice(16, 4));
            var rotY = BinaryPrimitives.ReadSingleLittleEndian(bone.Slice(20, 4));
            var rotZ = BinaryPrimitives.ReadSingleLittleEndian(bone.Slice(24, 4));

            sb.Append(boneId.ToString("X2", CultureInfo.InvariantCulture));
            sb.Append('|');
            sb.Append(SemanticValueNormalizers.NormalizeFloatKey(posX, SemanticFloatRule.Default));
            sb.Append('|');
            sb.Append(SemanticValueNormalizers.NormalizeFloatKey(posY, SemanticFloatRule.Default));
            sb.Append('|');
            sb.Append(SemanticValueNormalizers.NormalizeFloatKey(posZ, SemanticFloatRule.Default));
            sb.Append('|');
            sb.Append(SemanticValueNormalizers.NormalizeFloatKey(rotX, FloatAngleRule));
            sb.Append('|');
            sb.Append(SemanticValueNormalizers.NormalizeFloatKey(rotY, FloatAngleRule));
            sb.Append('|');
            sb.Append(SemanticValueNormalizers.NormalizeFloatKey(rotZ, FloatAngleRule));
        }

        if (remainder > 0)
        {
            if (boneCount > 0)
            {
                sb.Append('|');
            }

            sb.Append("REM:");
            sb.Append(Convert.ToHexString(span.Slice(boneCount * boneStride, remainder)));
        }

        return sb.ToString();
    }

    private static string? FormatImageSpaceEnamKey(ReadOnlyMemorySlice<byte>? raw)
    {
        if (!raw.HasValue)
        {
            return null;
        }

        var span = raw.Value.Span;
        if (span.IsEmpty)
        {
            return string.Empty;
        }

        // IMGS.ENAM (TES5:5719-5738): 7 HDR floats + 3 Cinematic floats + 1 Tint Amount float
        // + 3 wbFloatColors RGB floats (indices 11, 12, 13) = 56 bytes.
        var floatCount = span.Length / 4;
        var remainder = span.Length % 4;
        var sb = new StringBuilder(floatCount * 24 + remainder * 2 + 8);

        for (var i = 0; i < floatCount; i++)
        {
            if (i > 0)
            {
                sb.Append('|');
            }

            var value = BinaryPrimitives.ReadSingleLittleEndian(span.Slice(i * 4, 4));
            var rule = i is >= 11 and <= 13 ? ColorChannelRule : SemanticFloatRule.Default;
            sb.Append(SemanticValueNormalizers.NormalizeFloatKey(value, rule));
        }

        if (remainder > 0)
        {
            if (floatCount > 0)
            {
                sb.Append('|');
            }

            sb.Append("REM:");
            sb.Append(Convert.ToHexString(span.Slice(floatCount * 4, remainder)));
        }

        return sb.ToString();
    }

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

    private static string? FormatBrowMorphKey(IMorphGetter? morph)
    {
        if (morph is null)
        {
            return null;
        }

        var span = morph.Data.Span;
        if (span.Length < 4)
        {
            return Convert.ToHexString(span);
        }

        // wbBrowMorphFlags (TES5:8981-9003): u32 bits 0..20 (aUnknownIsUnused=True), followed by 28 live bytes.
        var maskedFlags = BinaryPrimitives.ReadUInt32LittleEndian(span[..4]) & 0x001F_FFFFu;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{maskedFlags:X8}|{Convert.ToHexString(span[4..])}");
    }

    private static string? FormatEyeMorphKey(IMorphGetter? morph)
    {
        if (morph is null)
        {
            return null;
        }

        var span = morph.Data.Span;
        if (span.Length < 5)
        {
            return Convert.ToHexString(span);
        }

        // wbEyesMorphFlags01 (bytes 0..3, all 32 bits LIVE) + wbEyesMorphFlags02 (byte 4, bits 0..6, 0x7F) + 27 live bytes.
        var word1 = BinaryPrimitives.ReadUInt32LittleEndian(span[..4]);
        var byte2 = (byte)(span[4] & 0x7F);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{word1:X8}|{byte2:X2}|{Convert.ToHexString(span[5..])}");
    }

    private static string FormatWaterUnknown3Key(ReadOnlyMemorySlice<byte> raw)
    {
        var span = raw.Span;
        if (span.IsEmpty)
        {
            return string.Empty;
        }

        // WATR.DNAM bytes 48..67 (TES5:10353-10360):
        // [0] u8 Texture Blend (LIVE), [1..3] wbUnused(3) IGNORED, [4..19] 4x float Rain Simulator (LIVE).
        var sb = new StringBuilder(160);
        sb.Append(span[0].ToString("X2", CultureInfo.InvariantCulture));

        if (span.Length > 4)
        {
            var floatEnd = Math.Min(span.Length, 20);
            var floatBytes = span.Slice(4, floatEnd - 4);
            var floatCount = floatBytes.Length / 4;
            var remInFloats = floatBytes.Length % 4;

            for (var i = 0; i < floatCount; i++)
            {
                sb.Append('|');
                var value = BinaryPrimitives.ReadSingleLittleEndian(floatBytes.Slice(i * 4, 4));
                sb.Append(SemanticValueNormalizers.NormalizeFloatKey(value, SemanticFloatRule.Default));
            }

            if (remInFloats > 0)
            {
                sb.Append("|REM:");
                sb.Append(Convert.ToHexString(floatBytes.Slice(floatCount * 4, remInFloats)));
            }

            if (span.Length > 20)
            {
                sb.Append("|TAIL:");
                sb.Append(Convert.ToHexString(span[20..]));
            }
        }

        return sb.ToString();
    }
}
