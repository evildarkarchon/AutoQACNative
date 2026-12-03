using System.Globalization;
using System.Text;
using AutoQACNative.Core.Adapters.SemanticComparison;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;

namespace AutoQACNative.Games.Fallout4.SemanticRules;

/// <summary>
/// Audited Fallout 4 (<c>gmFO4</c>) QAC engine defaults, embedded GRUP child exclusions,
/// unconditional &amp; conditional <c>cpIgnore</c>/<c>SetDontShow</c>/<c>wbNeverShow</c>/<c>SetGetCP</c>/
/// <c>cpNormalIgnoreEmpty</c> rules, record header flag masks &amp; mutual-exclusion visibility,
/// <c>PartialForm</c> policies, <c>FormVersion</c>-gated fields, subrecord <c>aUnknownIsUnused</c>
/// bitmasks, and string casing/<c>dfStringTrim</c> exception rules (Parts B.0, B.4, B.6, and B.8.5
/// of the #18 TES5Edit-to-Mutagen semantic ITM rule catalog).
/// </summary>
internal static class Fallout4VisibilityFlagAndStringRules
{
    // Record header flag bitmasks (TES5Edit/Core/wbDefinitionsFO4.pas & wbDefinitionsCommon.pas)
    private const uint AnioUnknown9FlagMask = 1u << 9;          // 0x0000_0200 (ANIO aFlagsToIgnore [9])
    private const uint PartialFormFlagMask = 1u << 14;          // 0x0000_4000 (CELL/DIAL/LCTN/QUST/WRLD aFlagsToIgnore [14])
    private const uint TactRadioStationFlagMask = 1u << 17;     // 0x0002_0000 (TACT aFlagsToIgnore [17])
    private const uint CompressedFlagMask = 1u << 18;           // 0x0004_0000 (CELL/NAVM/LAND/NPC_ aFlagsToIgnore [18])

    // Mutually-exclusive navmesh record header flags on ACTI/CONT/MSTT/STAT/SCOL (Common:1996-2072; FO4:5568-12577)
    private const uint NavmeshFilterFlagMask = 1u << 26;        // 0x0400_0000
    private const uint NavmeshBoundingBoxFlagMask = 1u << 27;   // 0x0800_0000
    private const uint NavmeshGroundFlagMask = 1u << 30;        // 0x4000_0000

    // Subrecord wbFlags(..., aUnknownIsUnused := True) live bitmasks (TES5Edit/Core/wbDefinitionsFO4.pas & Common)
    private const ulong DecalFlagsLiveMask = 0x1FUL;                // wbDODT bits 0..4 (FO4:3346)
    private const ulong RaceEquipTypeFlagsLiveMask = 0x7FFFUL;      // wbEquipType bits 0..14 (FO4:3528, 11191)
    private const ulong IdleFlagsLiveMask = 0x0FUL;                 // IDLE.DATA\Flags bits 0..3 (FO4:9597)
    private const ulong WorldspaceParentFlagsLiveMask = 0x5FUL;     // WRLD.PNAM bits 0,1,2,3,4,6 (FO4:13064)
    private const ulong WorldspaceFlagsLiveMask = 0xFBUL;           // WRLD.DATA bits 0,1,3,4,5,6,7 (FO4:13093)
    private const ulong LandFlagsLiveMask = 0xFFUL;                 // wbLandFlags bits 0..7 (Common:8325)
    private const ulong PackageFlagsLiveMask = 0x28B6_37DDUL;       // wbPackageFlags named gmFO4 bits (Common:8401)

    public static void Register(SemanticRuleRegistryBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        RegisterEngineDefaultsAndChildGroups(builder);
        RegisterUnconditionalCpIgnoreRules(builder);
        RegisterConditionalVisibilityAndPriorityRules(builder);
        RegisterNormalIgnoreEmptyRules(builder);
        RegisterRecordHeaderAndSubrecordFlagRules(builder);
        RegisterPartialFormAndFormVersionRules(builder);
        RegisterStringExceptionRules(builder);
    }

    // -------------------------------------------------------------------------
    // Part B.0 & B.8.5: Engine Defaults, Protected/Benign-Removable Records,
    // GMST/DFOB EditorID Chaining, & Embedded GRUP Child Exclusions
    // -------------------------------------------------------------------------
    private static void RegisterEngineDefaultsAndChildGroups(SemanticRuleRegistryBuilder builder)
    {
        // NAVI is single-file per load order in xEdit (wbConflict.pas:1270-1285) and never ITM-cleaned.
        builder.ForRecord<INavigationMeshInfoMapGetter>(r => r.NeverItm());

        // NAVM is the sole record signature removed on ctConflictBenign by wbCleanDecide (wbConflict.pas:1724-1726).
        // (Note: FO4 NAVM has 0 active cpBenign fields under QAC SimpleRecords = False.)
        builder.ForRecord<INavigationMeshGetter>(r => r.AllowBenignConflictRemoval());

        // GMST chains overrides by case-insensitive EDID (wbString, FO4:6873) with cpBenign FormID (wbImplementation.pas:29160).
        builder.ForRecord<IGameSettingGetter>(r => r.UseEditorIdChaining(caseInsensitiveEditorId: true));

        // DFOB chains overrides by EditorID (.IncludeFlag(dfIndexEditorID), FO4:12241-12245) with cpBenign FormID
        // (wbImplementation.pas:29160). Unlike GMST, DFOB uses wbEDID (wbStringKC), so its EditorID is CASE-SENSITIVE.
        builder.ForRecord<IDefaultObjectGetter>(r => r.UseEditorIdChaining(caseInsensitiveEditorId: false));

        // Record Header metadata (DataSize, VersionControl, FormVersion, Version2) is excluded universally by
        // CompiledSemanticWalkerFactory.MajorRecordHeaderExcludedProperties; TES4 (IFallout4ModHeaderGetter) is not ITM-cleaned.

        // Embedded GRUP child collections & binary GRUP metadata on all 4 container MajorRecords (B.8.5; Top 12 #12).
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

        // FO4-only GroupType 10 (QuestChildren) embedded on IQuestGetter (Quest.xml:30-35).
        builder.ForRecord<IQuestGetter>(r => r.ExcludeChildGroups(
            x => x.Timestamp,
            x => x.Unknown,
            x => x.DialogBranches,
            x => x.DialogTopics,
            x => x.Scenes));
    }

    // -------------------------------------------------------------------------
    // Part B.4.1: Unconditional cpIgnore Subrecords & Fields (Non-wbUnused)
    // -------------------------------------------------------------------------
    // Notes:
    // - DIAL.TIFC, PERK PRKE\Perk Condition Tab Count & PRKF, and IMAD DNAM unused curve counts are not
    //   exposed as getter properties in Mutagen.Bethesda.Fallout4 0.54.4 (computed on binary write).
    // - IFunctionConditionDataGetter ParameterOne*/ParameterTwo* conditional ignores (ptNone/ptString/union
    //   aliasing) are owned by Fallout4FloatColorAndUnusedRules; wbConditionQuestOverlay CustomKey is owned by
    //   Fallout4NormalizationAndWorkaroundRules.
    // - Unlike Skyrim SE, NPC_.DispositionBase (FO4:10278) is LIVE cpNormal in gmFO4 and MUST NOT be ignored.
    private static void RegisterUnconditionalCpIgnoreRules(SemanticRuleRegistryBuilder builder)
    {
        // VMAD Version & ObjectFormat across all scripted types + QUST VMAD Aliases (FO4:3809, 3814, 3948-3949)
        builder.ForRecord<IAVirtualMachineAdapterGetter>(r => r
            .Ignore(x => x.Version)
            .Ignore(x => x.ObjectFormat));

        builder.ForRecord<IQuestFragmentAliasGetter>(r => r
            .Ignore(x => x.Version)
            .Ignore(x => x.ObjectFormat));

        // PACK.PLDT & FACT.PLVD Location union branches {2, 3, 7, 12} ignore payload Data (FO4:4118-4151).
        // NOTE: Unlike Skyrim SE, FO4 branches {10} (Target/Interrupt Data), {11} (TargetLocation/Packdata Target),
        // {13} (NearEditorLocationCell), and {8, 9, 14} (Aliases) are ALL LIVE cpNormal!
        builder.ForRecord<ILocationFallbackGetter>(r => r.IgnoreWhen(
            x => x.Data,
            x => x.Type is LocationTargetRadius.LocationType.NearPackageStart
                or LocationTargetRadius.LocationType.NearEditorLocation
                or LocationTargetRadius.LocationType.AtPackageLocation
                or LocationTargetRadius.LocationType.NearSelf));

        // PACK.PTDA Target Data union branches {6} (Self) and {8} (Unknown) ignore payload Data; CountOrDistance stays LIVE (FO4:4179, 4181)
        builder.ForRecord<IPackageTargetSelfGetter>(r => r.Ignore(x => x.Data));
        builder.ForRecord<IPackageTargetUnknownGetter>(r => r.Ignore(x => x.Data));

        // NVNM\Edge Links on ACTI/FURN/NAVM/STAT unconditionally cpIgnore under QAC SimpleRecords = False (FO4:4340-4347; Common:2447-2453)
        builder.ForRecord<INavmeshGeometryGetter>(r => r.Ignore(x => x.EdgeLinks));

        // CTDA Reference: branch {0} wbInteger('Unused', itU32, nil, cpIgnore) whenever RunOnType != Reference (FO4:5147-5150; Common:6108)
        builder.ForRecord<IConditionDataGetter>(r => r
            .IgnoreWhen(x => x.Reference, x => x.RunOnType != Condition.RunOnType.Reference));

        builder.ForRecord<ITalkingActivatorGetter>(r => r
            .Ignore(x => x.PNAM)
            .Ignore(x => x.FNAM));                                                              // FO4:5621, 5623

        builder.ForRecord<ICombatStyleGetter>(r => r.Ignore(x => x.CSMD));                      // FO4:6188
        builder.ForRecord<IProjectileGetter>(r => r.Ignore(x => x.Unused));                     // FO4:7057 (PROJ.DATA)
        builder.ForRecord<IMessageGetter>(r => r.Ignore(x => x.INAM));                          // FO4:8120
        builder.ForRecord<IMaterialObjectGetter>(r => r.Ignore(x => x.DNAMs));                  // FO4:9316-9317 (cpIgnore + wbNeverShow)
        builder.ForRecord<IPackageBranchGetter>(r => r.Ignore(x => x.Unknown));                 // FO4:10571 (PACK.PFOR)
        builder.ForRecord<IPlacedObjectGetter>(r => r.Ignore(x => x.IsMultiBoundPrimitive));    // FO4:11452 (REFR.XMBP)

        builder.ForRecord<IWorldspaceGetter>(r => r
            .Ignore(x => x.CanopyShadow)                                                        // FO4:13107 (NNAM)
            .Ignore(x => x.OffsetData)                                                          // Common:10292-10309 (OFST, cpIgnore + wbNeverShow)
            .Ignore(x => x.CellSizeData)                                                        // Common:10017-10034 (CLSZ, cpIgnore + wbNeverShow)
            .Ignore(x => x.LargeReferences));                                                   // Common:10079-10097 (RNAM, cpIgnore + wbNeverShow)
    }

    // -------------------------------------------------------------------------
    // Part B.4.3: Conditional SetDontShow & SetGetCP Callbacks (All 13 Audited)
    // -------------------------------------------------------------------------
    // Documented fail-safe limitations & cross-module delegations:
    // - #4/#5 IDLM.PNAM / IDLM.QNAM (wbIdleMarkerPNAMDontShow / wbIdleMarkerQNAMDontShow, FO4:7045-7048):
    //   Mutagen 0.54.4 IdleMarker.xml omits PNAM completely, so IIdleMarkerGetter.Unknown (QNAM) cannot check
    //   PNAM presence from the getter alone; leaving it live is strictly fail-safe (never false-positive ITM).
    // - #8 REGN Data subrecords (RDOT/RDWT/RDMP/RDGS/RDMO/RDSA, FO4:11837-11891): naturally split into
    //   strongly-typed properties by Mutagen Region.cs.
    // - #10 Nested wbModelInfo subrecords (ISimpleModelGetter.Data, IBodyPartGetter.TextureFilesHashes,
    //   IDebrisModelGetter.TextureFileHashes) lack owning MajorRecord FormVersion in RuleBuilder predicates;
    //   major-record IAmmunitionGetter.ModelInfo, IMaterialTypeGetter.ModelData, and
    //   IProjectileGetter.TextureFilesHashes ARE fully version-gated below.
    // - #11 LAND.VNML (wbLandNormalsGetCP, Common:2406-2426) is owned as Benign by Fallout4SortedArrayAndPriorityRules
    //   (both cpBenign and cpNormal preserve non-ITM on LAND).
    // - #12 NVNM\Edge Links (wbNAVMEdgeLinksGetCP) is unconditionally ignored above.
    private static void RegisterConditionalVisibilityAndPriorityRules(SemanticRuleRegistryBuilder builder)
    {
        // #1, #2, #3: CELL interior vs exterior visibility & XCLW priority
        // (Common:2121-2129, 8753; FO4:2076-2108, 5971, 5981, 5986).
        // Note: Unlike Skyrim SE, FO4 CELL.XWEM (FO4:6013) and WRLD.XWEM (FO4:13108) have NO SetDontShow callback.
        builder.ForRecord<ICellGetter>(r => r
            .DontShowWhen(x => x.Grid, x => x.Flags.HasFlag(Cell.Flag.IsInteriorCell))
            .DontShowWhen(x => x.Regions, x => x.Flags.HasFlag(Cell.Flag.IsInteriorCell))
            .DontShowWhen(x => x.Lighting, x => !x.Flags.HasFlag(Cell.Flag.IsInteriorCell))
            .IgnoreWhen(x => x.WaterHeight, x => !x.IsDeleted && x.Flags.HasFlag(Cell.Flag.IsInteriorCell)));

        // #6: MESG.TNAM DisplayTime hidden when MessageBox flag set (wbMESGTNAMDontShow, Common:2241-2250, FO4:8132).
        // (Composes without conflict with IgnoreWhen for wbMESGAfterLoad in Fallout4NormalizationAndWorkaroundRules.)
        builder.ForRecord<IMessageGetter>(r => r
            .DontShowWhen(x => x.DisplayTime, x => x.Flags.HasFlag(Message.Flag.MessageBox)));

        // #7: NPC_.TPTA TemplateActors container + all 13 slots (0..12 including KeywordsTemplate)
        // (wbTemplateActorsDontShow, Common:2373-2382; wbTemplateActorDontShow, Common:2340-2371;
        // wbNPCTemplateActorEntry cpNormalIgnoreEmpty, Common:8600; FO4:10290-10306).
        builder.ForRecord<INpcGetter>(r => r
            .DontShowWhen(x => x.TemplateActors, x => x.UseTemplateActors == 0)
            .IgnoreWhenEmpty(x => x.TemplateActors)
            .CustomKey(x => x.TemplateActors, ExtractNpcTemplateActorsKey));

        // #9: LCTN ACPR/LCPR/ACSR/LCSR Grid hidden when sibling Location resolves to a CELL (wbLCTNCellDontShow, Common:2270-2289, FO4:7986-8033)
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

        // #10: wbModelInfo on major-record getters (Common:2252-2268, 2428-2445, 9368-9369):
        // gcModelTextureFileHashList is FALSE in gmFO4 -> FormVersion < 38: DontShow + cpIgnore;
        // 38..39: cpNormal; >= 40: cpBenign.
        builder.ForRecord<IAmmunitionGetter>(r => r
            .DontShowWhen(x => x.ModelInfo, x => x.FormVersion < 38)
            .IgnoreWhen(x => x.ModelInfo, x => x.FormVersion < 38)
            .ConflictPriorityWhen(x => x.ModelInfo, GetModelInfoPriority));

        builder.ForRecord<IMaterialTypeGetter>(r => r
            .DontShowWhen(x => x.ModelData, x => x.FormVersion < 38)
            .IgnoreWhen(x => x.ModelData, x => x.FormVersion < 38)
            .ConflictPriorityWhen(x => x.ModelData, GetModelInfoPriority));

        builder.ForRecord<IProjectileGetter>(r => r
            .DontShowWhen(x => x.TextureFilesHashes, x => x.FormVersion < 38)
            .IgnoreWhen(x => x.TextureFilesHashes, x => x.FormVersion < 38)
            .ConflictPriorityWhen(x => x.TextureFilesHashes, GetModelInfoPriority));

        // #13: WRLD inherited parent subrecords pruned when Parent.Worldspace != Null and corresponding
        // WorldspaceParent.Flag bit (0..4) is set (wbWorldAfterLoad -> wbWorldAfterSet, Common:1312-1343, 1681-1756, FO4:13114).
        // (Composes without conflict with IgnoreWhen in Fallout4NormalizationAndWorkaroundRules.)
        builder.ForRecord<IWorldspaceGetter>(r => r
            .DontShowWhen(x => x.LandDefaults, static x => HasParentFlag(x, WorldspaceParent.Flag.UseLandData))
            .DontShowWhen(x => x.LodWater, static x => HasParentFlag(x, WorldspaceParent.Flag.UseLodData))
            .DontShowWhen(x => x.LodWaterHeight, static x => HasParentFlag(x, WorldspaceParent.Flag.UseLodData))
            .DontShowWhen(x => x.MapImage, static x => HasParentFlag(x, WorldspaceParent.Flag.UseMapData))
            .DontShowWhen(x => x.MapData, static x => HasParentFlag(x, WorldspaceParent.Flag.UseMapData))
            .DontShowWhen(x => x.Water, static x => HasParentFlag(x, WorldspaceParent.Flag.UseWaterData))
            .DontShowWhen(x => x.Climate, static x => HasParentFlag(x, WorldspaceParent.Flag.UseClimateData)));
    }

    // -------------------------------------------------------------------------
    // Part B.4.2: cpNormalIgnoreEmpty (DOBJ.DNAM + NPC_.TPTA above)
    // -------------------------------------------------------------------------
    private static void RegisterNormalIgnoreEmptyRules(SemanticRuleRegistryBuilder builder)
    {
        // DOBJ.DNAM (FO4:8559-8561): Use & Object ID are cpNormalIgnoreEmpty.
        // (NPC_.TPTA cpNormalIgnoreEmpty is registered on INpcGetter.TemplateActors above.)
        builder.ForRecord<IDefaultObjectUseGetter>(r => r
            .IgnoreWhenEmpty(x => x.Use)
            .IgnoreWhenEmpty(x => x.Object));
    }

    // -------------------------------------------------------------------------
    // Part B.4.5: Record Header Flags (10 aFlagsToIgnore + 5 SetFlagHasDontShow)
    // & Subrecord wbFlags(..., aUnknownIsUnused := True) Bitmasks (9 Audited)
    // -------------------------------------------------------------------------
    private static void RegisterRecordHeaderAndSubrecordFlagRules(SemanticRuleRegistryBuilder builder)
    {
        // 4.5 A: All 10 MajorRecordFlagsRaw aFlagsToIgnore masks (TES5Edit/Core/wbDefinitionsFO4.pas)
        builder.ForRecord<ITalkingActivatorGetter>(r => r.IgnoreHeaderFlags(TactRadioStationFlagMask));          // FO4:5613 [17]
        builder.ForRecord<IAnimatedObjectGetter>(r => r.IgnoreHeaderFlags(AnioUnknown9FlagMask));                // FO4:5716 [9]
        builder.ForRecord<ICellGetter>(r => r.IgnoreHeaderFlags(PartialFormFlagMask | CompressedFlagMask));      // FO4:5897 [14, 18]
        builder.ForRecord<IDialogTopicGetter>(r => r.IgnoreHeaderFlags(PartialFormFlagMask));                    // FO4:6248 [14]
        builder.ForRecord<INavigationMeshGetter>(r => r.IgnoreHeaderFlags(CompressedFlagMask));                  // FO4:7154 [18]
        builder.ForRecord<ILocationGetter>(r => r.IgnoreHeaderFlags(PartialFormFlagMask));                       // FO4:7980 [14]
        builder.ForRecord<ILandscapeGetter>(r => r.IgnoreHeaderFlags(CompressedFlagMask));                       // FO4:9786 [18]
        builder.ForRecord<INpcGetter>(r => r.IgnoreHeaderFlags(CompressedFlagMask));                             // FO4:10229 [18]
        builder.ForRecord<IQuestGetter>(r => r.IgnoreHeaderFlags(PartialFormFlagMask));                          // FO4:10624 [14]
        builder.ForRecord<IWorldspaceGetter>(r => r.IgnoreHeaderFlags(PartialFormFlagMask));                     // FO4:13050 [14]

        // 4.5 B: All 5 mutually-exclusive navmesh SetFlagHasDontShow record types (ACTI, CONT, MSTT, STAT, SCOL)
        builder.ForRecord<IActivatorGetter>(r => r.DontShowHeaderFlagsWhen(GetHiddenNavmeshHeaderFlags));        // FO4:5568-5570
        builder.ForRecord<IContainerGetter>(r => r.DontShowHeaderFlagsWhen(GetHiddenNavmeshHeaderFlags));        // FO4:6120-6122
        builder.ForRecord<IMovableStaticGetter>(r => r.DontShowHeaderFlagsWhen(GetHiddenNavmeshHeaderFlags));    // FO4:7016-7018
        builder.ForRecord<IStaticGetter>(r => r.DontShowHeaderFlagsWhen(GetHiddenNavmeshHeaderFlags));           // FO4:12001-12003
        builder.ForRecord<IStaticCollectionGetter>(r => r.DontShowHeaderFlagsWhen(GetHiddenNavmeshHeaderFlags)); // FO4:12575-12577

        // 4.5 C: All active wbFlags(..., aUnknownIsUnused := True) subrecord masks (9 audited definitions):
        // - #1 ARMO/ARMA BOD2 (wbBipedObjectFlags, FO4:3291): all 32 bits named (0xFFFF_FFFF), no mask needed.
        // - #5 TES4.HEDR\Flags (FO4:12029): header-only, not ITM-cleaned.
        // - #8 LAND.DATA (<ByteArray>, FO4:9787): u32 & 0xFF CustomKey owned by Fallout4NormalizationAndWorkaroundRules.
        builder.ForRecord<IDecalGetter>(r => r.FlagMask(x => x.Flags, DecalFlagsLiveMask));                              // #2 wbDODT (0x1F)
        builder.ForRecord<IRaceGetter>(r => r.FlagMask(x => x.EquipmentFlags, RaceEquipTypeFlagsLiveMask));              // #3 RACE.VNAM (0x7FFF)
        builder.ForRecord<IIdleAnimationGetter>(r => r.FlagMask(x => x.Flags, IdleFlagsLiveMask));                       // #4 IDLE.DATA (0x0F)
        builder.ForRecord<IWorldspaceParentGetter>(r => r.FlagMask(x => x.Flags, WorldspaceParentFlagsLiveMask));        // #6 WRLD.PNAM (0x5F)
        builder.ForRecord<IWorldspaceGetter>(r => r.FlagMask(x => x.Flags, WorldspaceFlagsLiveMask));                    // #7 WRLD.DATA (0xFB)
        builder.ForRecord<ICellGridGetter>(r => r.FlagMask(x => x.Flags, LandFlagsLiveMask));                            // #8 CELL.XCLC (0xFF)
        builder.ForRecord<IPackageGetter>(r => r.FlagMask(x => x.Flags, PackageFlagsLiveMask));                          // #9 PACK.PKDT (0x28B6_37DD)
        builder.ForRecord<IPackageFlagsOverrideGetter>(r => r                                                            // #9 PACK.PFO2 (0x28B6_37DD, FO4:10558-10559)
            .FlagMask(x => x.SetFlags, PackageFlagsLiveMask)
            .FlagMask(x => x.ClearFlags, PackageFlagsLiveMask));
    }

    // -------------------------------------------------------------------------
    // Part B.4.4 & B.4.1: Partial Forms (5 Eligible Types, dfKeepInPartialForm)
    // & FormVersion-Gated Fields (wbFromVersion / wbBelowVersion)
    // -------------------------------------------------------------------------
    // Documented fail-safe context limitations:
    // - CELL gcPartialCellsFromGameMasterOnly (wbImplementation.pas:18366-18371): Core SupportsPartialForm
    //   currently treats any eligible record with flag 0x4000 as a PartialForm without checking originating
    //   master == Fallout4.esm or interior-only restriction.
    // - Nested version-gated subrecords (IAmbientColorsGetter.Specular/.Scale < 30, IWeatherColorGetter
    //   Early/Late < 111, IWeatherAmbientColorSetGetter < 111, IWeatherMagicGetter.Threshold < 130,
    //   IFurnitureMarkerParametersGetter.EntryTypes/.Unknown < 125, IQuestObjectiveTargetGetter.Keyword < 82)
    //   do not receive owning MajorRecord FormVersion; leaving them live is strictly fail-safe.
    // - IMovementTypeGetter wbSPED (< 104 / < 60) is owned by Fallout4FloatColorAndUnusedRules.
    private static void RegisterPartialFormAndFormVersionRules(SemanticRuleRegistryBuilder builder)
    {
        // All 5 PartialForm-eligible record types in gmFO4 (only LCTN & QUST declare partialForm="true" in Mutagen XML;
        // Core inspects (MajorRecordFlagsRaw & 0x4000) != 0 directly for all 5 types).
        builder.ForRecord<ICellGetter>(r => r.SupportsPartialForm(x => x.EditorID));                            // FO4:5893
        builder.ForRecord<IDialogTopicGetter>(r => r.SupportsPartialForm(x => x.EditorID));                     // FO4:6247

        // LCTN keeps EDID + all 10 Added/Removed delta arrays (FO4:7979, 7989..8090); Master/Static arrays inherit.
        builder.ForRecord<ILocationGetter>(r => r.SupportsPartialForm(
            x => x.EditorID,
            x => x.PersistentActorReferencesAdded,
            x => x.PersistentActorReferencesRemoved,
            x => x.UniqueActorReferencesAdded,
            x => x.UniqueActorReferencesRemoved,
            x => x.LocationRefTypeReferencesAdded,
            x => x.LocationRefTypeReferencesRemoved,
            x => x.WorldspaceCellsAdded,
            x => x.WorldspaceCellsRemoved,
            x => x.InitiallyDisabledReferencesAdded,
            x => x.EnableParentReferencesAdded));

        // QUST keeps EDID + VMAD (FO4:3958, 10623).
        builder.ForRecord<IQuestGetter>(r => r.SupportsPartialForm(
            x => x.EditorID,
            x => x.VirtualMachineAdapter));

        // WRLD keeps EDID + NAM0/NAM9 (ObjectBoundsMin/Max) + OFST + CLSZ (FO4:13049; Common:10020-10309).
        builder.ForRecord<IWorldspaceGetter>(r => r.SupportsPartialForm(
            x => x.EditorID,
            x => x.ObjectBoundsMin,
            x => x.ObjectBoundsMax,
            x => x.OffsetData,
            x => x.CellSizeData));

        // EXPL.DATA wbFromVersion(70/91/97/112) (FO4:7287, 7306-7318)
        builder.ForRecord<IExplosionGetter>(r => r
            .IgnoreWhen(x => x.PlacedObjectAutoFadeDelay, x => x.FormVersion < 70)
            .IgnoreWhen(x => x.Stagger, x => x.FormVersion < 91)
            .IgnoreWhen(x => x.InnerRadius, x => x.FormVersion < 97)
            .IgnoreWhen(x => x.SpawnPosition, x => x.FormVersion < 112)
            .IgnoreWhen(x => x.SpawnSpreadDegrees, x => x.FormVersion < 112)
            .IgnoreWhen(x => x.SpawnCount, x => x.FormVersion < 112));

        // IMAD wbFromVersion(116/118) (FO4:7460-7462, 7480-7481)
        builder.ForRecord<IImageSpaceAdapterGetter>(r => r
            .IgnoreWhen(x => x.Unknown, x => x.FormVersion < 116)
            .IgnoreWhen(x => x.DepthOfFieldVignetteRadius, x => x.FormVersion < 118)
            .IgnoreWhen(x => x.DepthOfFieldVignetteStrength, x => x.FormVersion < 118));

        // MATO.DATA wbFromVersion(19/25/31) (FO4:9324-9326)
        builder.ForRecord<IMaterialObjectGetter>(r => r
            .IgnoreWhen(x => x.NormalDampener, x => x.FormVersion < 19)
            .IgnoreWhen(x => x.SinglePassColor, x => x.FormVersion < 25)
            .IgnoreWhen(x => x.IsSinglePass, x => x.FormVersion < 31));

        // NPC_.AIDT wbFromVersion(29) (FO4:6165)
        builder.ForRecord<INpcGetter>(r => r
            .IgnoreWhen(x => x.NoSlowApproach, x => x.FormVersion < 29));

        // RACE.DATA wbFromVersion(96/98/101/109/118/124) (FO4:11009-11129)
        builder.ForRecord<IRaceGetter>(r => r
            .IgnoreWhen(x => x.OnCrippleDebrisScale, x => x.FormVersion < 96)
            .IgnoreWhen(x => x.OnCrippleDebrisCount, x => x.FormVersion < 96)
            .IgnoreWhen(x => x.OnCrippleDecalCount, x => x.FormVersion < 96)
            .IgnoreWhen(x => x.OnCrippleExplosion, x => x.FormVersion < 96)
            .IgnoreWhen(x => x.OnCrippleDebris, x => x.FormVersion < 96)
            .IgnoreWhen(x => x.OnCrippleImpactDataSet, x => x.FormVersion < 96)
            .IgnoreWhen(x => x.OrientationLimitsPitch, x => x.FormVersion < 98)
            .IgnoreWhen(x => x.OrientationLimitsRoll, x => x.FormVersion < 101)
            .IgnoreWhen(x => x.DefaultWeight, x => x.FormVersion < 109)
            .IgnoreWhen(x => x.ExplodableSubsegmentExplosion, x => x.FormVersion < 118)
            .IgnoreWhen(x => x.BeardBipedObject, x => x.FormVersion < 124));

        // WTHR wbFromVersion(31/35/37/111/119/120) (FO4:13023; Common:9787-9939)
        builder.ForRecord<IWeatherGetter>(r => r
            .IgnoreWhen(x => x.CloudLodDiffuseColor, x => x.FormVersion < 31)
            .IgnoreWhen(x => x.CloudLodAmbientColor, x => x.FormVersion < 31)
            .IgnoreWhen(x => x.FogFarColor, x => x.FormVersion < 31)
            .IgnoreWhen(x => x.SkyStaticsColor, x => x.FormVersion < 35)
            .IgnoreWhen(x => x.WaterMultiplierColor, x => x.FormVersion < 37)
            .IgnoreWhen(x => x.SunGlareColor, x => x.FormVersion < 37)
            .IgnoreWhen(x => x.MoonGlareColor, x => x.FormVersion < 37)
            .IgnoreWhen(x => x.ImageSpaceEarlySunrise, x => x.FormVersion < 111)
            .IgnoreWhen(x => x.ImageSpaceLateSunrise, x => x.FormVersion < 111)
            .IgnoreWhen(x => x.ImageSpaceEarlySunset, x => x.FormVersion < 111)
            .IgnoreWhen(x => x.ImageSpaceLateSunset, x => x.FormVersion < 111)
            .IgnoreWhen(x => x.WindTurbulance, x => x.FormVersion < 119)
            .IgnoreWhen(x => x.FogNearHigh, x => x.FormVersion < 119)
            .IgnoreWhen(x => x.FogFarHigh, x => x.FormVersion < 119)
            .IgnoreWhen(x => x.FogDistanceDayNearHeightMid, x => x.FormVersion < 119)
            .IgnoreWhen(x => x.FogDistanceDayNearHeightRange, x => x.FormVersion < 119)
            .IgnoreWhen(x => x.FogDistanceNightNearHeightMid, x => x.FormVersion < 119)
            .IgnoreWhen(x => x.FogDistanceNightNearHeightRange, x => x.FormVersion < 119)
            .IgnoreWhen(x => x.FogDistanceDayHighDensityScale, x => x.FormVersion < 119)
            .IgnoreWhen(x => x.FogDistanceNightHighDensityScale, x => x.FormVersion < 119)
            .IgnoreWhen(x => x.FogDistanceDayFarHeightMid, x => x.FormVersion < 120)
            .IgnoreWhen(x => x.FogDistanceDayFarHeightRange, x => x.FormVersion < 120)
            .IgnoreWhen(x => x.FogDistanceNightFarHeightMid, x => x.FormVersion < 120)
            .IgnoreWhen(x => x.FogDistanceNightFarHeightRange, x => x.FormVersion < 120));
    }

    // -------------------------------------------------------------------------
    // Part B.6: String Casing Exceptions & dfStringTrim (All Audited Exceptions)
    // -------------------------------------------------------------------------
    // Verified Core defaults (SemanticLeafAdapters.cs & SemanticValueNormalizers.cs):
    // - Plain string: case-insensitive by default (1 case-sensitive non-EDID exception below: AACT.FULL).
    // - EditorID: case-sensitive by default (2 case-insensitive exceptions: GMST via UseEditorIdChaining + FLST below;
    //   DFOB stays case-sensitive via UseEditorIdChaining(caseInsensitiveEditorId: false)).
    // - ITranslatedStringGetter: case-sensitive across all languages by default (all 12 exceptions below;
    //   remaining 89/101 stay case-sensitive — notably ACTI/FLOR ATTX, BOOK.DESC, MESG.ITXT, NPC_.SHRT
    //   are wbLStringKC case-sensitive in FO4, diverging from Skyrim SE!).
    // - wbStringForward (STAT.MNAM & TES4.MAST): Mutagen ProcessNullTermination already stops at first '\0'.
    private static void RegisterStringExceptionRules(SemanticRuleRegistryBuilder builder)
    {
        // B.6.2 A: Plain string case-SENSITIVE exception beyond EditorID (1 total — Mutagen schema bug)
        // ActionRecord.xml:9 omitted translated="Normal" for wbFULL (wbLStringKC, FO4:3627, 5617).
        builder.ForRecord<IActionRecordGetter>(r => r.CaseSensitiveString(x => x.Name));

        // B.6.2 B: EditorID case-INSENSITIVE exceptions (2 total: GMST via UseEditorIdChaining above + FLST below)
        builder.ForRecord<IFormListGetter>(r => r.CaseInsensitiveString(x => x.EditorID));                           // FO4:7512

        // B.6.2 C: All 12 case-INSENSITIVE ITranslatedStringGetter exceptions (11 wbLString + QUST.NNAM schema bug)
        builder.ForRecord<ITintTemplateOptionGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Name));           // #1  RACE.TTGP (FO4:3035)
        builder.ForRecord<ITintGroupGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Name));                    // #2  RACE.TTGP (FO4:3055)
        builder.ForRecord<IMorphPresetGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Name));                  // #3  RACE.MPPN (FO4:3073)
        builder.ForRecord<IFaceMorphGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Name));                    // #4  RACE.FMRN (FO4:3109)
        builder.ForRecord<IRankGetter>(r => r.CaseInsensitiveGenderedTranslatedString(x => x.Title));                // #5  FACT.MNAM/FNAM (FO4:6710-6711)
        builder.ForRecord<IGameSettingStringGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Data));            // #6  GMST.DATA (FO4:6875)
        builder.ForRecord<IAPerkEffectGetter>(r => r.CaseInsensitiveTranslatedString(x => x.ButtonLabel));           // #7  PERK.EPF2 (FO4:7599)
        builder.ForRecord<IPerkEntryPointSetTextGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Text));        // #8  PERK.EPFD{7} (FO4:7619)
        builder.ForRecord<IBodyPartGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Name));                     // #9  BPTD.BPTN (FO4:7635)
        builder.ForRecord<IActorValueInformationGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Abbreviation));// #10 AVIF.ANAM (FO4:7767)
        builder.ForRecord<IRegionMapGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Name));                    // #11 REGN.RDMP (FO4:11841)
        builder.ForRecord<IQuestGetter>(r => r.CaseInsensitiveTranslatedString(x => x.Description));                 // #12 QUST.NNAM (FO4:10880, Mutagen bug)

        // B.6.2 D: All 3 dfStringTrim fields (Delphi ASCII <= 0x20 trim, empty -> " ", then case-SENSITIVE Ordinal)
        builder.ForRecord<IDialogTopicGetter>(r => r.TrimTranslatedString(x => x.Name, caseSensitive: true));        // #1 DIAL.FULL (FO4:6250)
        builder.ForRecord<IDialogResponseGetter>(r => r.TrimTranslatedString(x => x.Text, caseSensitive: true));     // #2 INFO.NAM1 (FO4:9678-9679)
        builder.ForRecord<IDialogResponsesGetter>(r => r.TrimTranslatedString(x => x.Prompt, caseSensitive: true));  // #3 INFO.RNAM (FO4:9692)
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

    private static SemanticConflictPriority GetModelInfoPriority(IFallout4MajorRecordGetter record)
        => record.FormVersion switch
        {
            < 38 => SemanticConflictPriority.Ignore,
            < 40 => SemanticConflictPriority.Normal,
            _ => SemanticConflictPriority.Benign
        };

    private static bool HasParentFlag(IWorldspaceGetter worldspace, WorldspaceParent.Flag flag)
        => worldspace.Parent is { } parent
            && !parent.Worldspace.IsNull
            && parent.Flags.HasFlag(flag);

    private static bool IsCellLocation(
        IFormLinkGetter<IComplexLocationGetter> location,
        SemanticEvaluationContext context)
        => !location.IsNull
            && context.ScopedLinkCache is { } linkCache
            && linkCache.TryResolve<ICellGetter>(location.FormKey, out _);

    private static string? ExtractNpcTemplateActorsKey(
        INpcGetter npc,
        ITemplateActorsGetter? templateActors,
        SemanticEvaluationContext _)
    {
        if (templateActors is null)
        {
            return null;
        }

        var flags = npc.UseTemplateActors;
        if (flags == 0)
        {
            return null;
        }

        var sb = new StringBuilder(160);
        AppendTemplateSlot(sb, flags, Npc.TemplateActorType.Traits, 0, templateActors.TraitTemplate);
        AppendTemplateSlot(sb, flags, Npc.TemplateActorType.Stats, 1, templateActors.StatsTemplate);
        AppendTemplateSlot(sb, flags, Npc.TemplateActorType.Factions, 2, templateActors.FactionsTemplate);
        AppendTemplateSlot(sb, flags, Npc.TemplateActorType.SpellList, 3, templateActors.SpellListTemplate);
        AppendTemplateSlot(sb, flags, Npc.TemplateActorType.AiData, 4, templateActors.AiDataTemplate);
        AppendTemplateSlot(sb, flags, Npc.TemplateActorType.AiPackages, 5, templateActors.AiPackagesTemplate);
        AppendTemplateSlot(sb, flags, Npc.TemplateActorType.ModelOrAnimation, 6, templateActors.ModelOrAnimationTemplate);
        AppendTemplateSlot(sb, flags, Npc.TemplateActorType.BaseData, 7, templateActors.BaseDataTemplate);
        AppendTemplateSlot(sb, flags, Npc.TemplateActorType.Inventory, 8, templateActors.InventoryTemplate);
        AppendTemplateSlot(sb, flags, Npc.TemplateActorType.Script, 9, templateActors.ScriptTemplate);
        AppendTemplateSlot(sb, flags, Npc.TemplateActorType.DefPackList, 10, templateActors.DefPackListTemplate);
        AppendTemplateSlot(sb, flags, Npc.TemplateActorType.AttackData, 11, templateActors.AttackDataTemplate);
        AppendTemplateSlot(sb, flags, Npc.TemplateActorType.Keywords, 12, templateActors.KeywordsTemplate);
        return sb.ToString();
    }

    private static void AppendTemplateSlot(
        StringBuilder sb,
        Npc.TemplateActorType activeFlags,
        Npc.TemplateActorType slotFlag,
        int slotIndex,
        IFormLinkGetter<INpcSpawnGetter> slotLink)
    {
        if (!activeFlags.HasFlag(slotFlag))
        {
            return;
        }

        if (sb.Length > 0)
        {
            sb.Append('|');
        }

        sb.Append(slotIndex);
        sb.Append(':');
        sb.Append(SemanticValueNormalizers.FormatFormKey(slotLink.FormKey));
    }
}
