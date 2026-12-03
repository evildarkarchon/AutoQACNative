using System.Globalization;
using AutoQACNative.Core.Adapters.SemanticComparison;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace AutoQACNative.Games.Skyrim.SemanticRules;

/// <summary>
/// Audited Skyrim SE/AE (<c>gmSSE</c>) QAC engine defaults, embedded GRUP child exclusions,
/// unconditional &amp; conditional <c>cpIgnore</c>/<c>SetDontShow</c>/<c>cpNormalIgnoreEmpty</c> rules,
/// record header flag rules, <c>PartialForm</c> policies, <c>FormVersion</c>-gated fields, and
/// string casing/<c>dfStringTrim</c>/<c>IAssetLinkGetter</c> rules (Parts A.0, A.4, A.6, and A.8.5
/// of the #18 TES5Edit-to-Mutagen semantic ITM rule catalog).
/// </summary>
internal static class SkyrimVisibilityFlagAndStringRules
{
    // Record header flag bitmasks (TES5Edit/Core/wbDefinitionsTES5.pas & wbDefinitionsCommon.pas)
    private const uint AnioUnknown9FlagMask = 1u << 9;          // 0x0000_0200 (ANIO aFlagsToIgnore [9])
    private const uint PartialFormFlagMask = 1u << 14;          // 0x0000_4000 (CELL/DIAL/WRLD aFlagsToIgnore [14])
    private const uint TactRadioStationFlagMask = 1u << 17;     // 0x0002_0000 (TACT aFlagsToIgnore [17])
    private const uint CompressedFlagMask = 1u << 18;           // 0x0004_0000 (CELL/NAVM/LAND/NPC_ aFlagsToIgnore [18])

    // Mutually-exclusive navmesh record header flags on ACTI/CONT/MSTT/STAT (Common:1996-2072)
    private const uint NavmeshFilterFlagMask = 1u << 26;        // 0x0400_0000
    private const uint NavmeshBoundingBoxFlagMask = 1u << 27;   // 0x0800_0000
    private const uint NavmeshGroundFlagMask = 1u << 30;        // 0x4000_0000

    // WEAP.DNAM combined Flags (low 16b: bits [1,2,4,6] = 0x0056) and Flags2 (high 16b: bits [2,8] = 0x0104_0000).
    // Also subsumes wbWEAPAfterLoad random CK-corrupted bits (Flags bit 6 = 0x0040, Flags2 bit 8 = 0x0100_0000).
    private const ulong WeaponDataFlagsLiveMask = ~0x0104_0056UL & 0xFFFF_FFFFUL; // 0xFEFB_FFA9UL

    private const Light.Flag LightFalloffMask = Light.Flag.ShadowSpotlight | Light.Flag.ShadowHemisphere;
    private const Light.Flag LightFlickerMask =
        Light.Flag.Flicker | Light.Flag.FlickerSlow | Light.Flag.Pulse | Light.Flag.PulseSlow;

    internal static void Register(SemanticRuleRegistryBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        RegisterEngineDefaultsAndChildGroups(builder);
        RegisterUnconditionalCpIgnoreAndFlagMasks(builder);
        RegisterConditionalVisibilityAndPriorityRules(builder);
        RegisterNormalIgnoreEmptyRules(builder);
        RegisterRecordHeaderFlagRules(builder);
        RegisterPartialFormAndFormVersionRules(builder);
        RegisterStringAndAssetLinkRules(builder);
    }

    // -------------------------------------------------------------------------
    // Part A.0 & A.8.5: Engine Defaults, Protected/Benign-Removable Records,
    // GMST EditorID Chaining, & Embedded GRUP Child Exclusions
    // -------------------------------------------------------------------------
    private static void RegisterEngineDefaultsAndChildGroups(SemanticRuleRegistryBuilder builder)
    {
        // NAVI is single-file per load order in xEdit (wbConflict.pas:1270-1285) and never ITM-cleaned.
        builder.ForRecord<INavigationMeshInfoMapGetter>(r => r.NeverItm());

        // NAVM is the sole record signature removed on ctConflictBenign by wbCleanDecide (wbConflict.pas:1724-1726).
        builder.ForRecord<INavigationMeshGetter>(r => r.AllowBenignConflictRemoval());

        // GMST chains overrides by case-insensitive EDID with cpBenign FormID (wbImplementation.pas:29157-29162;
        // wbDefinitionsTES5.pas:5220). Note: DFOB does not exist in gmSSE (Skyrim SE uses singleton DOBJ).
        builder.ForRecord<IGameSettingGetter>(r => r.UseEditorIdChaining(caseInsensitiveEditorId: true));

        // Embedded GRUP child collections & binary GRUP metadata on container MajorRecords (A.8.5; Top 12 #12).
        builder.ForRecord<ICellGetter>(r => r.ExcludeChildGroups(
            x => x.Landscape,
            x => x.NavigationMeshes,
            x => x.Persistent,
            x => x.Temporary,
            x => x.Timestamp,
            x => x.UnknownGroupData,
            x => x.PersistentTimestamp,
            x => x.PersistentUnknownGroupData,
            x => x.TemporaryTimestamp,
            x => x.TemporaryUnknownGroupData));

        builder.ForRecord<IWorldspaceGetter>(r => r.ExcludeChildGroups(
            x => x.TopCell,
            x => x.SubCells,
            x => x.SubCellsTimestamp,
            x => x.SubCellsUnknown));

        builder.ForRecord<IDialogTopicGetter>(r => r.ExcludeChildGroups(
            x => x.Responses,
            x => x.Timestamp,
            x => x.Unknown));
    }

    // -------------------------------------------------------------------------
    // Part A.4.1: Unconditional cpIgnore Fields & aFlagsToIgnore Bitmasks
    // -------------------------------------------------------------------------
    // Note on non-propagating constructor cpIgnore containers (A.0.2 #2 & A.4.1):
    // - IDLE.DATA ('Data (unused)'), REFR.XPTL ('Room Portal (unused)'), and PACK.PFOR (when untemplated)
    //   are intentionally NOT ignored here because xEdit constructor cpIgnore does not propagate to cpNormal children.
    //   (REFR.XPTL stripping when XLOC exists is handled by SkyrimNormalizationAndWorkaroundRules.)
    // Note on WRLD.CLSZ: CLSZ (CellSizeData) is Fallout 4 only and does not exist in gmSSE / Mutagen.Bethesda.Skyrim.
    private static void RegisterUnconditionalCpIgnoreAndFlagMasks(SemanticRuleRegistryBuilder builder)
    {
        // VMAD Version & ObjectFormat across all 36 scripted types + QUST VMAD Aliases (TES5:2723, 2728, 2854-2855)
        builder.ForRecord<IAVirtualMachineAdapterGetter>(r => r
            .Ignore(x => x.Version)
            .Ignore(x => x.ObjectFormat));

        builder.ForRecord<IQuestFragmentAliasGetter>(r => r
            .Ignore(x => x.Version)
            .Ignore(x => x.ObjectFormat));

        // CTDA Reference: branch {0} wbInteger('Unused', itU32, nil, cpIgnore) whenever RunOnType != Reference (TES5:3998)
        builder.ForRecord<IConditionDataGetter>(r => r
            .IgnoreWhen(x => x.Reference, x => x.RunOnType != Condition.RunOnType.Reference));

        builder.ForRecord<ICellGetter>(r => r.Ignore(x => x.LNAM));                             // TES5:4355
        builder.ForRecord<ICombatStyleGetter>(r => r.Ignore(x => x.CSMD));                      // TES5:4624
        builder.ForRecord<IDialogTopicGetter>(r => r.Ignore(x => x.Subtype));                   // TES5:4794 (SNAM SubtypeName is LIVE)
        builder.ForRecord<IMaterialObjectGetter>(r => r.Ignore(x => x.DNAMs));                  // TES5:7450-7451 (cpIgnore + wbNeverShow)
        builder.ForRecord<IMessageGetter>(r => r.Ignore(x => x.INAM));                          // TES5:6528
        builder.ForRecord<INpcConfigurationGetter>(r => r.Ignore(x => x.DispositionBase));      // TES5:8330
        builder.ForRecord<IPackageTargetSelfGetter>(r => r.Ignore(x => x.Data));                // TES5:8577 (PTDA branch {6})
        builder.ForRecord<IPackageTargetUnknownGetter>(r => r.Ignore(x => x.Data));             // TES5:8576 (PTDA branch {5})

        // PACK.PLDT & FACT.PLVD union branches {2, 3, 7, 10, 11, 12} ignore payload Data; {8, 9} (Alias) stay LIVE (TES5:2969-2999)
        builder.ForRecord<ILocationFallbackGetter>(r => r.IgnoreWhen(
            x => x.Data,
            x => x.Type is LocationTargetRadius.LocationType.NearPackageStart
                or LocationTargetRadius.LocationType.NearEditorLocation
                or LocationTargetRadius.LocationType.AtPackageLocation
                or (LocationTargetRadius.LocationType)10
                or (LocationTargetRadius.LocationType)11
                or LocationTargetRadius.LocationType.NearSelf));

        builder.ForRecord<IAPerkEntryPointEffectGetter>(r => r.Ignore(x => x.PerkConditionTabCount)); // TES5:5953
        builder.ForRecord<IQuestGetter>(r => r.Ignore(x => x.QuestFormVersion));                      // TES5:8700
        builder.ForRecord<IPlacedObjectGetter>(r => r.Ignore(x => x.IsMultiBoundPrimitive));          // TES5:9687 (XMBP)

        builder.ForRecord<ISoundMarkerGetter>(r => r
            .Ignore(x => x.FNAM)
            .Ignore(x => x.SNDD));                                                              // TES5:9977-9978

        builder.ForRecord<ITalkingActivatorGetter>(r => r
            .Ignore(x => x.PNAM)
            .Ignore(x => x.FNAM));                                                              // TES5:3349, 3351

        builder.ForRecord<IWaterGetter>(r => r.Ignore(x => x.MNAM));                            // TES5:10331

        builder.ForRecord<IWorldspaceGetter>(r => r
            .Ignore(x => x.LargeReferences)                                                     // Common:10079-10097 (RNAM)
            .Ignore(x => x.OffsetData)                                                          // Common:10292-10304 (OFST)
            .Ignore(x => x.CanopyShadow));                                                      // TES5:10713 (NNAM)

        // WEAP.DNAM aFlagsToIgnore [1,2,4,6] + Flags2 [2,8] (TES5:10480-10529) & wbWEAPAfterLoad (TES5:1615-1649)
        builder.ForRecord<IWeaponDataGetter>(r => r.FlagMask(x => x.Flags, WeaponDataFlagsLiveMask));
    }

    // -------------------------------------------------------------------------
    // Part A.4.2: Conditional SetDontShow & SetGetCP Callbacks
    // -------------------------------------------------------------------------
    // Documented fail-safe parent-context limitations (Core RuleBuilder does not expose parent MajorRecord
    // to nested subrecord predicates; leaving these live is strictly fail-safe and never causes false-positive ITM):
    // 1. Nested wbModelInfo FormVersion < 38 on ISimpleModelGetter.Data / IModelBehaviorGetter.Data /
    //    IModelBodyTextureGetter.Data / IBodyPartGetter.TextureFilesHashes / IDebrisModelGetter.TextureFileHashes
    //    (major-record IProjectileGetter.TextureFilesHashes IS gated below).
    // 2. IAPackageDataGetter.Name / .Flags (BNAM/PNAM inside IPackageGetter.Data) when parent PackageTemplate != Null
    //    (IPackageGetter.ProcedureTree IS gated below).
    // Note: LAND.VNML (wbLandNormalsGetCP) is owned as Benign by SkyrimSortedArrayAndPriorityRules (both cpBenign
    // and cpNormal prevent ITM removal on LAND). REGN RDAT payload types are already statically split by Mutagen.
    private static void RegisterConditionalVisibilityAndPriorityRules(SemanticRuleRegistryBuilder builder)
    {
        // AVIF PerkTree root node FNAM hidden when Perk.IsNull && Index == 0 (TES5:6118-6126)
        builder.ForRecord<IActorValuePerkNodeGetter>(r => r
            .DontShowWhen(x => x.FNAM, x => x.Perk.IsNull && (x.Index ?? 0u) == 0u));

        // BOOK.DATA\Teaches hidden when neither TeachesSkill (0x01) nor TeachesSpell (0x04) is set (Common:2112-2119)
        builder.ForRecord<IBookGetter>(r => r
            .DontShowWhen(x => x.Teaches, x => x.Teaches is null or IBookTeachesNothingGetter));

        // CELL interior vs exterior visibility & XCLW priority (Common:2121-2129; TES5:1660-1684, 4349-4385)
        builder.ForRecord<ICellGetter>(r => r
            .DontShowWhen(x => x.Grid, x => x.Flags.HasFlag(Cell.Flag.IsInteriorCell))
            .DontShowWhen(x => x.Regions, x => x.Flags.HasFlag(Cell.Flag.IsInteriorCell))
            .DontShowWhen(x => x.Lighting, x => !x.Flags.HasFlag(Cell.Flag.IsInteriorCell))
            .DontShowWhen(x => x.WaterEnvironmentMap, x => !x.Flags.HasFlag(Cell.Flag.IsInteriorCell))
            .IgnoreWhen(x => x.WaterHeight, x => !x.IsDeleted && x.Flags.HasFlag(Cell.Flag.IsInteriorCell)));

        // LCTN ACPR/LCPR/ACSR/LCSR Grid hidden when sibling Location resolves to a CELL (wbLCTNCellDontShow, Common:2270-2289)
        builder.ForRecord<IPersistentActorReferenceGetter>(r => r.CustomKey(
            x => x.Grid,
            static (rec, grid, ctx) => IsCellLocation(rec.Location, ctx)
                ? null
                : string.Create(CultureInfo.InvariantCulture, $"{grid.X}|{grid.Y}")));

        builder.ForRecord<ILocationRefTypeReferenceGetter>(r => r.CustomKey(
            x => x.Grid,
            static (rec, grid, ctx) => IsCellLocation(rec.Location, ctx)
                ? null
                : string.Create(CultureInfo.InvariantCulture, $"{grid.X}|{grid.Y}")));

        // LIGH Carry, Falloff, ShadowSpotlight, and Flicker DontShow callbacks (Common:2141-2239)
        builder.ForRecord<ILightGetter>(r => r
            .DontShowWhen(x => x.Name, x => !x.Flags.HasFlag(Light.Flag.CanBeCarried))
            .DontShowWhen(x => x.Time, x => !x.Flags.HasFlag(Light.Flag.CanBeCarried))
            .DontShowWhen(x => x.Value, x => !x.Flags.HasFlag(Light.Flag.CanBeCarried))
            .DontShowWhen(x => x.Weight, x => !x.Flags.HasFlag(Light.Flag.CanBeCarried))
            .DontShowWhen(x => x.FalloffExponent, x => (x.Flags & LightFalloffMask) == 0)
            .DontShowWhen(x => x.FOV, x => !x.Flags.HasFlag(Light.Flag.ShadowSpotlight))
            .DontShowWhen(x => x.NearClip, x => !x.Flags.HasFlag(Light.Flag.ShadowSpotlight))
            .DontShowWhen(x => x.FlickerPeriod, x => (x.Flags & LightFlickerMask) == 0)
            .DontShowWhen(x => x.FlickerIntensityAmplitude, x => (x.Flags & LightFlickerMask) == 0)
            .DontShowWhen(x => x.FlickerMovementAmplitude, x => (x.Flags & LightFlickerMask) == 0));

        // MESG.TNAM DisplayTime hidden when MessageBox flag set (wbMESGTNAMDontShow, Common:2241-2250 & wbMESGAfterLoad)
        builder.ForRecord<IMessageGetter>(r => r
            .DontShowWhen(x => x.DisplayTime, x => x.Flags.HasFlag(Message.Flag.MessageBox)));

        // NAVM NVNM\Edge Links unconditionally cpIgnore in QAC (SimpleRecords = False; wbNAVMEdgeLinksGetCP, Common:2447-2453)
        builder.ForRecord<INavigationMeshDataGetter>(r => r.Ignore(x => x.EdgeLinks));

        // PACK ProcedureTree hidden when PackageTemplate != Null (wbPACKTemplateDontShow, Common:2291-2303)
        builder.ForRecord<IPackageGetter>(r => r
            .DontShowWhen(x => x.ProcedureTree, x => !x.PackageTemplate.IsNull));

        // WRLD.XWEM WaterEnvironmentMap hidden when SmallWorld flag is not set (wbWorldXWEMDontShow, Common:2384-2387)
        builder.ForRecord<IWorldspaceGetter>(r => r
            .DontShowWhen(x => x.WaterEnvironmentMap, x => !x.Flags.HasFlag(Worldspace.Flag.SmallWorld)));

        // PROJ.NAM5 wbModelInfo hidden & cpIgnore when FormVersion < 38 (Common:2252-2268, 2428-2445)
        builder.ForRecord<IProjectileGetter>(r => r
            .DontShowWhen(x => x.TextureFilesHashes, x => x.FormVersion < 38)
            .IgnoreWhen(x => x.TextureFilesHashes, x => x.FormVersion < 38));
    }

    // -------------------------------------------------------------------------
    // Part A.4.4: cpNormalIgnoreEmpty (DOBJ.DNAM)
    // -------------------------------------------------------------------------
    private static void RegisterNormalIgnoreEmptyRules(SemanticRuleRegistryBuilder builder)
    {
        builder.ForRecord<IDefaultObjectGetter>(r => r
            .IgnoreWhenEmpty(x => x.Use)
            .IgnoreWhenEmpty(x => x.Object));
    }

    // -------------------------------------------------------------------------
    // Part A.4.5: Record Header Flags (IgnoreHeaderFlags & DontShowHeaderFlagsWhen)
    // -------------------------------------------------------------------------
    // Documented fail-safe context limitation:
    // - REFR interior-cell flag hiding (bits 16 & 28) and STAT Sky Marker flag hiding (bit 13) require
    //   containing CELL + ScopedLinkCache resolution, which DontShowHeaderFlagsWhen(Func<TRecord, uint>) does
    //   not receive; leaving those bits live is strictly fail-safe (never false-positive ITM).
    // Note: SCOL is absent from Mutagen.Bethesda.Skyrim 0.54.4; navmesh flags are registered on ACTI/CONT/MSTT/STAT.
    private static void RegisterRecordHeaderFlagRules(SemanticRuleRegistryBuilder builder)
    {
        builder.ForRecord<ITalkingActivatorGetter>(r => r.IgnoreHeaderFlags(TactRadioStationFlagMask));
        builder.ForRecord<IAnimatedObjectGetter>(r => r.IgnoreHeaderFlags(AnioUnknown9FlagMask));
        builder.ForRecord<ICellGetter>(r => r.IgnoreHeaderFlags(PartialFormFlagMask | CompressedFlagMask));
        builder.ForRecord<IDialogTopicGetter>(r => r.IgnoreHeaderFlags(PartialFormFlagMask));
        builder.ForRecord<IWorldspaceGetter>(r => r.IgnoreHeaderFlags(PartialFormFlagMask));
        builder.ForRecord<INavigationMeshGetter>(r => r.IgnoreHeaderFlags(CompressedFlagMask));
        builder.ForRecord<ILandscapeGetter>(r => r.IgnoreHeaderFlags(CompressedFlagMask));
        builder.ForRecord<INpcGetter>(r => r.IgnoreHeaderFlags(CompressedFlagMask));

        builder.ForRecord<IActivatorGetter>(r => r.DontShowHeaderFlagsWhen(GetHiddenNavmeshHeaderFlags));
        builder.ForRecord<IContainerGetter>(r => r.DontShowHeaderFlagsWhen(GetHiddenNavmeshHeaderFlags));
        builder.ForRecord<IMoveableStaticGetter>(r => r.DontShowHeaderFlagsWhen(GetHiddenNavmeshHeaderFlags));
        builder.ForRecord<IStaticGetter>(r => r.DontShowHeaderFlagsWhen(GetHiddenNavmeshHeaderFlags));
    }

    // -------------------------------------------------------------------------
    // Part A.4.6: Partial Forms (dfKeepInPartialForm) & FormVersion-Gated Fields
    // -------------------------------------------------------------------------
    // Documented fail-safe parent-context limitation:
    // - IAmbientColorsGetter.Specular / .Scale (wbFromVersion(30), Common:6974-6999) live on nested
    //   IAmbientColorsGetter without access to the owning CELL/LGTM/WTHR FormVersion; leaving them live is fail-safe.
    private static void RegisterPartialFormAndFormVersionRules(SemanticRuleRegistryBuilder builder)
    {
        // Partial-form-capable types in gmSSE: ONLY CELL, DIAL, WRLD (Mutagen omits partialForm="true" on all Skyrim XMLs)
        builder.ForRecord<ICellGetter>(r => r.SupportsPartialForm(x => x.EditorID));
        builder.ForRecord<IDialogTopicGetter>(r => r.SupportsPartialForm(x => x.EditorID));
        builder.ForRecord<IWorldspaceGetter>(r => r.SupportsPartialForm(
            x => x.EditorID,
            x => x.ObjectBoundsMin,
            x => x.ObjectBoundsMax,
            x => x.OffsetData));

        // LGTM.DATA wbFromVersion(34) (TES5:6981-6987)
        builder.ForRecord<ILightingTemplateGetter>(r => r
            .IgnoreWhen(x => x.FogFarColor, x => x.FormVersion < 34)
            .IgnoreWhen(x => x.FogMax, x => x.FormVersion < 34)
            .IgnoreWhen(x => x.LightFadeStartDistance, x => x.FormVersion < 34)
            .IgnoreWhen(x => x.LightFadeEndDistance, x => x.FormVersion < 34));

        // MATO.DATA wbFromVersion(19/25/43) (TES5:7458-7462)
        builder.ForRecord<IMaterialObjectGetter>(r => r
            .IgnoreWhen(x => x.NormalDampener, x => x.FormVersion < 19)
            .IgnoreWhen(x => x.SinglePassColor, x => x.FormVersion < 25)
            .IgnoreWhen(x => x.Flags, x => x.FormVersion < 25)
            .IgnoreWhen(x => x.HasSnow, x => x.FormVersion < 43));

        // MOVT.SPED wbFromVersion(28) (TES5:7483)
        builder.ForRecord<IMovementTypeGetter>(r => r
            .IgnoreWhen(x => x.RotateWhileMovingRun, x => x.FormVersion < 28));

        // SNDR: FNAM wbBelowVersion(35) (TES5:7504; < 35 raw uint32 flags owned by workarounds Bug #4) & LNAM wbFromVersion(34) (TES5:7514)
        builder.ForRecord<ISoundDescriptorGetter>(r => r
            .IgnoreWhen(x => x.String, x => x.FormVersion >= 35)
            .IgnoreWhen(x => x.LoopAndRumble, x => x.FormVersion < 34));

        // WTHR.NAM0 wbWeatherColors wbFromVersion(31/35/37) (Common:9787-9805)
        builder.ForRecord<IWeatherGetter>(r => r
            .IgnoreWhen(x => x.CloudLodDiffuseColor, x => x.FormVersion < 31)
            .IgnoreWhen(x => x.CloudLodAmbientColor, x => x.FormVersion < 31)
            .IgnoreWhen(x => x.FogFarColor, x => x.FormVersion < 31)
            .IgnoreWhen(x => x.SkyStaticsColor, x => x.FormVersion < 35)
            .IgnoreWhen(x => x.WaterMultiplierColor, x => x.FormVersion < 37)
            .IgnoreWhen(x => x.SunGlareColor, x => x.FormVersion < 37)
            .IgnoreWhen(x => x.MoonGlareColor, x => x.FormVersion < 37));
    }

    // -------------------------------------------------------------------------
    // Part A.6: String Casing Exceptions, dfStringTrim (3), & IAssetLinkGetter (48) Audit
    // -------------------------------------------------------------------------
    // Verified Core defaults (SemanticLeafAdapters.cs & SemanticValueNormalizers.cs):
    // - Plain string: case-insensitive (0 case-sensitive non-EDID plain string exceptions in gmSSE).
    // - EditorID: case-sensitive by default (2 case-insensitive exceptions below: GMST & FLST).
    // - ITranslatedStringGetter: case-sensitive across all languages by default (15 exceptions accounted for below).
    // - IAssetLinkGetter (all 48 properties in Mutagen.Bethesda.Skyrim): AssetLinkLeafAdapter<T> automatically
    //   normalizes IAssetLinkGetter.GivenPath (never DataRelativePath) with OrdinalIgnoreCase; all 48 map to
    //   xEdit wbString/wbStringForward (0 case-sensitive exceptions; WRLD.CanopyShadow & WRLD.WaterEnvironmentMap
    //   ignore/hide rules are registered in A.4 above).
    private static void RegisterStringAndAssetLinkRules(SemanticRuleRegistryBuilder builder)
    {
        // A.6.2 B: Case-insensitive EditorID exceptions (2: GMST via UseEditorIdChaining above + FLST below)
        builder.ForRecord<IFormListGetter>(r => r.CaseInsensitiveString(x => x.EditorID));          // TES5:5888

        // A.6.2 C: All 15 ITranslatedStringGetter exceptions (13 wbLString + QUST.NNAM Bug #5 + SNDR.FNAM Bug #4 above)
        builder.ForRecord<IActivatorGetter>(r => r.CaseInsensitiveTranslatedString(x => x.ActivateTextOverride)); // #1 ACTI.RNAM (TES5:3328)
        builder.ForRecord<IBookGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Description));               // #2 BOOK.CNAM (TES5:4263)
        builder.ForRecord<IRankGetter>(r => r.CaseInsensitiveGenderedTranslatedString(x => x.Title));             // #3 & #4 FACT.MNAM/FNAM (TES5:5048-5049)
        builder.ForRecord<IGameSettingStringGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Data));         // #5 GMST.DATA (TES5:5222)
        builder.ForRecord<IAPerkEffectGetter>(r => r.CaseInsensitiveTranslatedString(x => x.ButtonLabel));        // #6 PERK.EPF2 (TES5:5973)
        builder.ForRecord<IPerkEntryPointSetTextGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Text));     // #7 PERK.EPFD{7} (TES5:5993)
        builder.ForRecord<IBodyPartGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Name));                  // #8 BPTD.BPTN (TES5:6009)
        builder.ForRecord<IMessageButtonGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Text));             // #9 MESG.ITXT (TES5:6544)
        builder.ForRecord<INpcGetter>(r => r.CaseInsensitiveTranslatedString(x => x.ShortName));                  // #10 NPC_.SHRT (TES5:8372)
        builder.ForRecord<IRegionMapGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Name));                 // #11 REGN.RDMP (TES5:9918)
        builder.ForRecord<IFloraGetter>(r => r.CaseInsensitiveTranslatedString(x => x.ActivateTextOverride));       // #12 FLOR.RNAM (TES5:10203)
        builder.ForRecord<IWordOfPowerGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Translation));        // #13 WOOP.TNAM (TES5:10650)
        builder.ForRecord<IQuestGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Description));              // #14 QUST.NNAM root (TES5:8934, Bug #5)
        // #15 SNDR.FNAM (ISoundDescriptorGetter.String, TES5:7504-7512, Bug #4): ignored for FormVersion >= 35 above;
        //     raw uint32 flags comparison for FormVersion < 35 is handled by SkyrimNormalizationAndWorkaroundRules.

        // A.6.2 D: All 3 dfStringTrim fields (case-sensitive + Delphi ASCII <= 0x20 trim + empty-to-space)
        builder.ForRecord<IDialogTopicGetter>(r => r.TrimTranslatedString(x => x.Name, caseSensitive: true));     // #1 DIAL.FULL (TES5:4669)
        builder.ForRecord<IDialogResponseGetter>(r => r.TrimTranslatedString(x => x.Text, caseSensitive: true));  // #2 INFO.NAM1 (TES5:7806)
        builder.ForRecord<IDialogResponsesGetter>(r => r.TrimTranslatedString(x => x.Prompt, caseSensitive: true)); // #3 INFO.RNAM (TES5:7824)
    }

    private static uint GetHiddenNavmeshHeaderFlags(IMajorRecordGetter record)
    {
        var flags = unchecked((uint)record.MajorRecordFlagsRaw);
        uint hidden = 0;

        if ((flags & (NavmeshBoundingBoxFlagMask | NavmeshGroundFlagMask)) != 0)
        {
            hidden |= NavmeshFilterFlagMask;
        }

        if ((flags & (NavmeshFilterFlagMask | NavmeshGroundFlagMask)) != 0)
        {
            hidden |= NavmeshBoundingBoxFlagMask;
        }

        if ((flags & (NavmeshFilterFlagMask | NavmeshBoundingBoxFlagMask)) != 0)
        {
            hidden |= NavmeshGroundFlagMask;
        }

        return hidden;
    }

    private static bool IsCellLocation(
        IFormLinkGetter<IComplexLocationGetter> location,
        SemanticEvaluationContext context)
        => !location.IsNull
            && context.ScopedLinkCache is { } linkCache
            && linkCache.TryResolve<ICellGetter>(location.FormKey, out _);
}
