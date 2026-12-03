using System.Globalization;
using System.Text;
using AutoQACNative.Core.Adapters.SemanticComparison;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Skyrim;
using Noggog;

namespace AutoQACNative.Games.Skyrim.SemanticRules;

/// <summary>
/// Audited TES5Edit QAC (<c>gmSSE</c>) semantic ITM rules for Part A.1 (all 105 active sorted
/// containers plus explicit unsorted traps <c>FLST.LNAM</c> and <c>REFR.XLKR</c>) and Part A.5
/// (<c>cpBenign</c>, <c>cpBenignIfAdded</c> across all 10 placed-reference <c>XLRL</c> types,
/// <c>cpOverride</c>, <c>cpTranslate</c>, <c>cpCritical</c>, <c>cpFormID</c>, <c>cpNormalIgnoreEmpty</c>,
/// and <c>NAVM</c> benign-conflict removal).
/// </summary>
internal static class SkyrimSortedArrayAndPriorityRules
{
    internal static void Register(SemanticRuleRegistryBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        RegisterSharedSortedArrays(builder);
        RegisterRecordSpecificSortedArrays(builder);
        RegisterUnsortedArrayTraps(builder);
        RegisterConflictPriorityRules(builder);
    }

    // =========================================================================
    // Part A.1.2 — Shared Sorted Containers (21 xEdit definitions)
    // =========================================================================

    private static void RegisterSharedSortedArrays(SemanticRuleRegistryBuilder builder)
    {
        // [1] wbKeywords (wbDefinitionsCommon.pas:8994) — 1 def covering all 20 Skyrim keyworded types
        //     (19 major record interfaces + IQuestAliasGetter.Keywords). Zero unsorted exceptions in gmSSE.
        builder.ForRecord<IKeywordedGetter<IKeywordGetter>>(r => r
            .SortedArray(x => x.Keywords));

        // [2] wbVMADScripts (wbDefinitionsTES5.pas:2733) — 1 def covering all 36 scripted record types.
        //     wbScriptEntry wbStructSK([0]) = case-insensitive ScriptName.
        builder.ForRecord<IAVirtualMachineAdapterGetter>(r => r
            .SortedArray(x => x.Scripts, static (e, _) => NormalizeUpper(e.Name)));

        // [3] wbScriptEntry.Properties (wbDefinitionsTES5.pas:2668) — 1 def across all 36 scripted types + QUST aliases.
        //     wbStructSK([0]) = case-insensitive propertyName.
        builder.ForRecord<IScriptEntryGetter>(r => r
            .SortedArray(x => x.Properties, static (e, _) => NormalizeUpper(e.Name)));

        // [4..9] wbMODS, wbMO2S, wbMO3S, wbMO4S, wbMO5S, wbDMDSs (wbDefinitionsTES5.pas:3004-3018) — 6 defs.
        //     wbAlternateTexture wbStructSK([0, 2]) = (case-insensitive 3D Name, itS32 3D Index).
        //     Mutagen defines AlternateTextures independently on IModelGetter, IModelBehaviorGetter, and IModelBodyTextureGetter.
        builder.ForRecord<IModelGetter>(r => r
            .SortedArray(x => x.AlternateTextures, FormatAlternateTextureSortKey));
        builder.ForRecord<IModelBehaviorGetter>(r => r
            .SortedArray(x => x.AlternateTextures, FormatAlternateTextureSortKey));
        builder.ForRecord<IModelBodyTextureGetter>(r => r
            .SortedArray(x => x.AlternateTextures, FormatAlternateTextureSortKey));

        // [10] wbSPLOs (wbDefinitionsTES5.pas:2192) — 1 def on NPC_ and RACE (primitive FormID).
        builder.ForRecord<INpcGetter>(r => r
            .SortedArray(x => x.ActorEffect));
        builder.ForRecord<IRaceGetter>(r => r
            .SortedArray(x => x.ActorEffect));

        // [11..12] wbCNTOs & wbCNTOsNoReach (wbDefinitionsTES5.pas:2220, 2237) — 2 defs on CONT, NPC_, QUST aliases, COBJ.
        //     wbCNTO wbRStructExSK([0], [1]) + wbStructExSK(CNTO, [0], [1]): Primary [Item FormID], Ex [Count, COED].
        builder.ForRecord<IContainerGetter>(r => r
            .SortedArray(x => x.Items, FormatContainerEntrySortKey));
        builder.ForRecord<INpcGetter>(r => r
            .SortedArray(x => x.Items, FormatContainerEntrySortKey));
        builder.ForRecord<IQuestAliasGetter>(r => r
            .SortedArray(x => x.Items, FormatContainerEntrySortKey));
        builder.ForRecord<IConstructibleObjectGetter>(r => r
            .SortedArray(x => x.Items, FormatContainerEntrySortKey));

        // [13..14] wbAttackData on NPC_ & RACE (wbDefinitionsTES5.pas:8347, 9376) — 2 defs.
        //     wbRStructSK([1]) = case-insensitive ATKE Attack Event.
        builder.ForRecord<INpcGetter>(r => r
            .SortedArray(x => x.Attacks, static (e, _) => NormalizeUpper(e.AttackEvent)));
        builder.ForRecord<IRaceGetter>(r => r
            .SortedArray(x => x.Attacks, static (e, _) => NormalizeUpper(e.AttackEvent)));

        // [15..16] ReferenceRecord XPWR & REFR XPWR (wbDefinitionsTES5.pas:2139, 9693) — 2 defs (REFR + 8 APlacedTrap types).
        //     wbStructSK(XPWR, [0]) = Water Reference FormID.
        builder.ForRecord<IPlacedObjectGetter>(r => r
            .SortedArray(x => x.Reflections, static (e, _) => FormatFormLink(e.Water)));
        builder.ForRecord<IAPlacedTrapGetter>(r => r
            .SortedArray(x => x.Reflections, static (e, _) => FormatFormLink(e.Water)));

        // [17..18] ReferenceRecord XLKR & ACHR XLKR (wbDefinitionsTES5.pas:2148, 3247) — 2 defs (ACHR + 8 APlacedTrap types).
        //     wbStructSK(XLKR, [0]) = Keyword/Ref FormID.
        //     NOTE: REFR.XLKR (IPlacedObjectGetter.LinkedReferences) is UNSORTED — registered in RegisterUnsortedArrayTraps.
        builder.ForRecord<IPlacedNpcGetter>(r => r
            .SortedArray(x => x.LinkedReferences, static (e, _) => FormatFormLink(e.KeywordOrReference)));
        builder.ForRecord<IAPlacedTrapGetter>(r => r
            .SortedArray(x => x.LinkedReferences, static (e, _) => FormatFormLink(e.KeywordOrReference)));

        // [19..21] ReferenceRecord XAPR, ACHR XAPR, REFR XAPR (wbDefinitionsTES5.pas:2154, 3255, 9770) — 3 defs (all 10 placed types).
        //     wbStructSK(XAPR, [0]) = Reference FormID.
        builder.ForRecord<IActivateParentsGetter>(r => r
            .SortedArray(x => x.Parents, static (e, _) => FormatFormLink(e.Reference)));
    }

    // =========================================================================
    // Part A.1.3 — Record-Specific Sorted Containers (84 xEdit definitions)
    // Total A.1 accounted: 21 shared + 84 record-specific = 105 definitions.
    // =========================================================================

    private static void RegisterRecordSpecificSortedArrays(SemanticRuleRegistryBuilder builder)
    {
        // [22] ARMA MODL Additional Races (wbDefinitionsTES5.pas:4221) — primitive FormID.
        builder.ForRecord<IArmorAddonGetter>(r => r
            .SortedArray(x => x.AdditionalRaces));

        // [23] BPTD Body Parts (wbDefinitionsTES5.pas:6007) — wbRStructSK([2]) = case-insensitive BPNN Part Node.
        builder.ForRecord<IBodyPartDataGetter>(r => r
            .SortedArray(x => x.Parts, static (e, _) => NormalizeUpper(e.PartNode)));

        // [24] CELL XCLR Regions (wbDefinitionsTES5.pas:4361) — primitive FormID (interior DontShow handled by visibility module).
        builder.ForRecord<ICellGetter>(r => r
            .SortedArray(x => x.Regions));

        // [25] CLMT WLST Weather Types (wbDefinitionsTES5.pas:4457) — wbStructSK([0]) = Weather FormID.
        builder.ForRecord<IClimateGetter>(r => r
            .SortedArray(x => x.WeatherTypes, static (e, _) => FormatFormLink(e.Weather)));

        // [26] COLL CNAM Collides With (wbDefinitionsTES5.pas:7618) — primitive FormID.
        builder.ForRecord<ICollisionLayerGetter>(r => r
            .SortedArray(x => x.CollidesWith));

        // [27] DOBJ DNAM Objects (wbDefinitionsTES5.pas:6958) — wbStructSK([0]) = Use itU32 RecordType.
        //      (Use == 0 drop handled by workarounds module on IDefaultObjectGetter; cpNormalIgnoreEmpty set below.)
        builder.ForRecord<IDefaultObjectManagerGetter>(r => r
            .SortedArray(x => x.Objects, static (e, _) => FormatUInt32(unchecked((uint)e.Use.TypeInt))));

        // [28] DOOR TNAM Random teleport destinations (wbDefinitionsTES5.pas:4840) — MUTAGEN 0.54.4 GAP:
        //      Mutagen's Door.xml omits TNAM completely during binary load; documented here for 105/105 parity accounting.

        // [29..30] FACT XNAM Relations (wbDefinitionsCommon.pas:8866) & FACT Ranks (wbDefinitionsTES5.pas:5099).
        builder.ForRecord<IFactionGetter>(r => r
            .SortedArray(x => x.Relations, static (e, _) => FormatFormLink(e.Target))
            .SortedArray(x => x.Ranks, static (e, _) => e.Number.HasValue ? FormatUInt32(e.Number.Value) : string.Empty));

        // [31] HDPT HNAM Extra Parts (wbDefinitionsTES5.pas:5294) — primitive FormID.
        builder.ForRecord<IHeadPartGetter>(r => r
            .SortedArray(x => x.ExtraParts));

        // [32] IPDS PNAM Data (wbDefinitionsTES5.pas:6269) — wbStructSK(PNAM, [0]) = Material FormID.
        builder.ForRecord<IImpactDataSetGetter>(r => r
            .SortedArray(x => x.Impacts, static (e, _) => FormatFormLink(e.Material)));

        // [33..34] LAND Layers (wbDefinitionsCommon.pas:9046) & Layers[*]\VTXT Alpha Layer Data (wbDefinitionsCommon.pas:9077).
        //      Layers: wbStructSK(BTXT/ATXT, [1, 3]) = (Quadrant itU8, Layer itS16).
        //      VTXT: plain SortedArray composes cleanly with workarounds module's wbVTXTPosition CustomKey on IAlphaLayerDataGetter.Position.
        builder.ForRecord<ILandscapeGetter>(r => r
            .SortedArray(x => x.Layers, FormatLandscapeLayerSortKey));
        builder.ForRecord<IAlphaLayerGetter>(r => r
            .SortedArray(x => x.AlphaLayerData));

        // [35..53] LCTN 16 CK-computed arrays + 3 inner Cells coordinate arrays (19 xEdit defs; wbDefinitionsTES5.pas:6299-6418).
        //      All 16 outer arrays are also cpBenign (registered in RegisterConflictPriorityRules).
        //      CRITICAL SORT KEY FIELDS:
        //      - ACPR/LCPR: [0] Actor (xEdit Ref)
        //      - ACUN/LCUN: [1] Ref (NOT Actor [0]!)
        //      - ACSR/LCSR: [1] Ref (NOT LocationRefType [0]!)
        //      - ACEC/LCEC/RCEC: outer [0] Location (World); inner Cells [0, 1] = (Grid Y itS16, Grid X itS16)
        //      - ACEP/LCEP: [0] Actor (xEdit Ref)
        builder.ForRecord<ILocationGetter>(r => r
            .SortedArray(x => x.PersistentActorReferencesAdded, static (e, _) => FormatFormLink(e.Actor))
            .SortedArray(x => x.PersistentActorReferencesStatic, static (e, _) => FormatFormLink(e.Actor))
            .SortedArray(x => x.PersistentActorReferencesRemoved)
            .SortedArray(x => x.UniqueActorReferencesAdded, static (e, _) => FormatFormLink(e.Ref))
            .SortedArray(x => x.UniqueActorReferencesStatic, static (e, _) => FormatFormLink(e.Ref))
            .SortedArray(x => x.UniqueActorReferencesRemoved)
            .SortedArray(x => x.LocationRefTypeReferencesAdded, static (e, _) => FormatFormLink(e.Ref))
            .SortedArray(x => x.LocationRefTypeReferencesStatic, static (e, _) => FormatFormLink(e.Ref))
            .SortedArray(x => x.LocationRefTypeReferencesRemoved)
            .SortedArray(x => x.WorldspaceCellsAdded, static (e, _) => FormatFormLink(e.Location))
            .SortedArray(x => x.WorldspaceCellsStatic, static (e, _) => FormatFormLink(e.Location))
            .SortedArray(x => x.WorldspaceCellsRemoved, static (e, _) => FormatFormLink(e.Location))
            .SortedArray(x => x.InitiallyDisabledReferencesAdded)
            .SortedArray(x => x.InitiallyDisabledReferencesStatic)
            .SortedArray(x => x.EnableParentReferencesAdded, static (e, _) => FormatFormLink(e.Actor))
            .SortedArray(x => x.EnableParentReferencesStatic, static (e, _) => FormatFormLink(e.Actor)));

        builder.ForRecord<ILocationCoordinateGetter>(r => r
            .SortedArray(x => x.Coordinates, static (p, _) => string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatSignedInt16(p.Y)}|{FormatSignedInt16(p.X)}")));

        // [54] LTEX GNAM Grasses (wbDefinitionsTES5.pas:8004) — primitive FormID.
        builder.ForRecord<ILandscapeTextureGetter>(r => r
            .SortedArray(x => x.Grasses));

        // [55..57] LVLI, LVLN, LVSP Leveled List Entries (wbDefinitionsTES5.pas:8044, 8022, 8063; Common:9120).
        //      LVLI/LVLN: Primary [Level, Reference], Ex [Count, COED].
        //      LVSP: Primary [Level, Reference], Ex [Count] (no COED in xEdit).
        builder.ForRecord<ILeveledItemGetter>(r => r
            .SortedArray(x => x.Entries, FormatLeveledItemEntrySortKey));
        builder.ForRecord<ILeveledNpcGetter>(r => r
            .SortedArray(x => x.Entries, FormatLeveledNpcEntrySortKey));
        builder.ForRecord<ILeveledSpellGetter>(r => r
            .SortedArray(x => x.Entries, FormatLeveledSpellEntrySortKey));

        // [58..59] MGEF ESCE Counter Effects (wbDefinitionsTES5.pas:8218) & SNDD Sounds (Common:9230).
        builder.ForRecord<IMagicEffectGetter>(r => r
            .SortedArray(x => x.CounterEffects)
            .SortedArray(x => x.Sounds, static (e, _) => FormatUInt32((uint)e.Type)));

        // [60..65] NAVI sorted containers (wbDefinitionsTES5.pas:5587-5673):
        //      [60] NVMI MapInfos: wbStructSK(NVMI, [0]) = NavigationMesh FormID.
        //      [61] NVMI[*]\Edge Links (MergedTo): primitive FormID.
        //      [62] NVMI[*]\Preferred Edge Links (PreferredMerges): primitive FormID.
        //      [63] NVMI[*]\Door Links (LinkedDoors): wbStructSK([1]) = Door FormID (NOT Unknown [0]!).
        //      [64] NVPP\Road Marker Index (NavmeshTree): wbStructSK([1]) = NodeIndex itU32 (NOT NavMesh [0]!).
        //      [65] NVSI Deleted Navmeshes (wbDefinitionsTES5.pas:5673): opaque ReadOnlyMemorySlice<byte>? —
        //           delegated to SkyrimNormalizationAndWorkaroundRules via FormIdByteArray(x => x.NVSI, isSorted: true).
        builder.ForRecord<INavigationMeshInfoMapGetter>(r => r
            .SortedArray(x => x.MapInfos, static (e, _) => FormatFormLink(e.NavigationMesh)));
        builder.ForRecord<INavigationMapInfoGetter>(r => r
            .SortedArray(x => x.MergedTo)
            .SortedArray(x => x.PreferredMerges)
            .SortedArray(x => x.LinkedDoors, static (e, _) => FormatFormLink(e.Door)));
        builder.ForRecord<IPreferredPathingGetter>(r => r
            .SortedArray(x => x.NavmeshTree, static (e, _) => FormatUInt32(e.NodeIndex)));

        // [66] NAVM NVNM\Door Links (wbDefinitionsTES5.pas:5521) — wbStructSK([0, 2]) = (TriangleBeforeDoor itS16, Door FormID).
        builder.ForRecord<INavigationMeshDataGetter>(r => r
            .SortedArray(x => x.DoorTriangles, static (e, _) => string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatSignedInt16(e.TriangleBeforeDoor)}|{FormatFormLink(e.Door)}")));

        // [67..72] NPC_ sorted containers (wbDefinitionsTES5.pas:8336, 8353, 8424, 4564, 8468; Common:8853, 9539).
        builder.ForRecord<INpcGetter>(r => r
            .SortedArray(x => x.Factions, static (e, _) => FormatFormLink(e.Faction))
            .SortedArray(x => x.Perks, static (e, _) => FormatFormLink(e.Perk))
            .SortedArray(x => x.HeadParts)
            .SortedArray(x => x.TintLayers, static (e, _) => e.Index.HasValue ? FormatUInt16(e.Index.Value) : string.Empty));
        builder.ForRecord<INpcSoundTypesGetter>(r => r
            .SortedArray(x => x.Types, static (e, _) => e.Type.HasValue ? FormatUInt32((uint)e.Type.Value) : string.Empty));
        builder.ForRecord<INpcSoundTypeGetter>(r => r
            .SortedArray(x => x.Sounds, static (e, _) => FormatFormLink(e.Sound)));

        // [73] OTFT INAM Items (wbDefinitionsTES5.pas:7432) — primitive FormID.
        builder.ForRecord<IOutfitGetter>(r => r
            .SortedArray(x => x.Items));

        // [74..76] PERK VMAD\Fragments (wbDefinitionsTES5.pas:2807), Effects (5918), Effects[*]\Perk Conditions (5956).
        //      Mutagen 0.54.4 splits itU32 Fragment Index into UInt16 FragmentIndex (low 16) + Int16 Unknown (high 16).
        builder.ForRecord<IPerkScriptFragmentsGetter>(r => r
            .SortedArray(x => x.Fragments, static (e, _) =>
                FormatUInt32(((uint)unchecked((ushort)e.Unknown) << 16) | e.FragmentIndex)));
        builder.ForRecord<IPerkGetter>(r => r
            .SortedArray(x => x.Effects, FormatPerkEffectSortKey));
        builder.ForRecord<IAPerkEffectGetter>(r => r
            .SortedArray(x => x.Conditions, FormatPerkConditionSortKey));

        // [77..81] QUST VMAD\Fragments (wbDefinitionsTES5.pas:2834), VMAD\Aliases (2851), VMAD\Aliases[*]\Alias Scripts (2856),
        //          Stages (8710), Objectives (8755).
        //      Mutagen 0.54.4 splits itU32 Quest Stage into UInt16 Stage (low 16) + Int16 Unknown (high 16).
        builder.ForRecord<IQuestAdapterGetter>(r => r
            .SortedArray(x => x.Fragments, static (e, _) => string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatUInt32(((uint)unchecked((ushort)e.Unknown) << 16) | e.Stage)}|{FormatSignedInt32(e.StageIndex)}"))
            .SortedArray(x => x.Aliases, static (e, _) => string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatFormLink(e.Property.Object)}|{FormatSignedInt16(e.Property.Alias)}")));
        builder.ForRecord<IQuestFragmentAliasGetter>(r => r
            .SortedArray(x => x.Scripts, static (e, _) => NormalizeUpper(e.Name)));
        builder.ForRecord<IQuestGetter>(r => r
            .SortedArray(x => x.Stages, static (e, _) => FormatUInt16(e.Index))
            .SortedArray(x => x.Objectives, static (e, _) => FormatUInt16(e.Index)));

        // [82..96] RACE sorted containers (15 xEdit defs: wbDefinitionsTES5.pas:9269-9477; Common:8903):
        //      [82] DATA\Skill Boosts (wbArrayS fixed 7, wbStructSK([0]) Skill itS8): flattened in Mutagen into
        //           SkillBoost0..SkillBoost6; compared as a sorted 7-element multiset via CustomKey on SkillBoost0
        //           with SkillBoost1..SkillBoost6 ignored so permutations evaluate as ITM.
        //      [83] MTNM Movement Type Names (case-insensitive 4-char strings).
        //      [84] Body Data\Male/Female\Parts (wbBodyParts, TES5:9272): RESHAPED in Mutagen to single
        //           IGenderedItemGetter<IBodyDataGetter?> (not a list; INDX unused byte handled by unused rules).
        //      [85] HNAM Hairs, [86] ENAM Eyes, [87] Movement Types (MTYP), [88] QNAM Equip Slots.
        //      [89..90] Head Data Male/Female Head Parts (wbHeadParts ×2, INDX itU32).
        //      [91..92] RPRM/RPRF Race Presets (×2), [93..94] AHCM/AHCF Hair Colors (×2), [95..96] FTSM/FTSF Face Details (×2).
        builder.ForRecord<IRaceGetter>(r => r
            .CustomKey(x => x.SkillBoost0, static (race, _, _) => FormatSortedRaceSkillBoosts(race))
            .Ignore(x => x.SkillBoost1)
            .Ignore(x => x.SkillBoost2)
            .Ignore(x => x.SkillBoost3)
            .Ignore(x => x.SkillBoost4)
            .Ignore(x => x.SkillBoost5)
            .Ignore(x => x.SkillBoost6)
            .SortedArray(x => x.MovementTypeNames)
            .SortedArray(x => x.Hairs)
            .SortedArray(x => x.Eyes)
            .SortedArray(x => x.MovementTypes, static (e, _) => FormatFormLink(e.MovementType))
            .SortedArray(x => x.EquipmentSlots));

        builder.ForRecord<IHeadDataGetter>(r => r
            .SortedArray(x => x.HeadParts, static (e, _) => e.Number.HasValue ? FormatUInt32(unchecked((uint)e.Number.Value)) : string.Empty)
            .SortedArray(x => x.RacePresets)
            .SortedArray(x => x.AvailableHairColors)
            .SortedArray(x => x.FaceDetails));

        // [97..98] REFR XLRM Linked Rooms (wbDefinitionsTES5.pas:9683) & XLTW Lit Water (9703) — primitive FormIDs.
        builder.ForRecord<IPlacedObjectGetter>(r => r
            .SortedArray(x => x.LinkedRooms)
            .SortedArray(x => x.LitWater));

        // [99..102] REGN sorted containers (wbDefinitionsTES5.pas:9893, 9959, 9965; Common:9502):
        //      [99] Region Data Entries (RDAT): SPLIT IN MUTAGEN into 6 typed properties
        //           (IRegionGetter.Objects, .Weather, .Map, .Land, .Grasses, .Sounds), already order-independent by RDAT.Type.
        //      [100] RDGS Grasses, [101] RDWT Weather Types, [102] RDSA Sounds.
        builder.ForRecord<IRegionGrassesGetter>(r => r
            .SortedArray(x => x.Grasses, static (e, _) => FormatFormLink(e.Grass)));
        builder.ForRecord<IRegionWeatherGetter>(r => r
            .SortedArray(x => x.Weathers, static (e, _) => FormatFormLink(e.Weather)));
        builder.ForRecord<IRegionSoundsGetter>(r => r
            .SortedArray(x => x.Sounds, static (e, _) => FormatFormLink(e.Sound)));

        // [103] SCEN VMAD\Phase Fragments (wbDefinitionsTES5.pas:2889) — wbStructSK([1, 0]) = (Phase Index itU32, Phase Flag itU8).
        //      Mutagen 0.54.4 mis-splits PhaseIndex(u32) + wbUnknown(1) into Index(u8) + Unknown(u32);
        //      reconstruct 32-bit PhaseIndex = Index | ((Unknown & 0xFFFFFF) << 8).
        builder.ForRecord<ISceneScriptFragmentsGetter>(r => r
            .SortedArray(x => x.PhaseFragments, static (e, _) => string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatUInt32(e.Index | ((e.Unknown & 0x00FF_FFFFu) << 8))}|{FormatByte((byte)e.Flags)}")));

        // [104] SCOL DATA Placements (wbDefinitionsCommon.pas:9557) — MUTAGEN 0.54.4 GAP:
        //       SCOL record type is not implemented in Mutagen.Bethesda.Skyrim (fail-safe non-ITM).

        // [105] WTHR TNAM Sky Statics (wbDefinitionsTES5.pas:10616) — primitive FormID.
        builder.ForRecord<IWeatherGetter>(r => r
            .SortedArray(x => x.SkyStatics));
    }

    // =========================================================================
    // Part A.1.1 & A.1.2 — Explicit Unsorted Array Traps
    // =========================================================================

    private static void RegisterUnsortedArrayTraps(SemanticRuleRegistryBuilder builder)
    {
        // FLST.LNAM (wbDefinitionsTES5.pas:5892-5894): wbFLSTLNAMIsSorted unconditionally returns False.
        builder.ForRecord<IFormListGetter>(r => r
            .UnsortedArray(x => x.Items));

        // REFR.XLKR (wbDefinitionsTES5.pas:9840): wbRArray (UNSORTED), asymmetric with ACHR & 8 APlacedTrap types!
        builder.ForRecord<IPlacedObjectGetter>(r => r
            .UnsortedArray(x => x.LinkedReferences));
    }

    // =========================================================================
    // Part A.5 — Conflict Priorities (cpBenign, cpBenignIfAdded, cpOverride,
    //            cpTranslate, cpCritical, cpFormID, cpNormalIgnoreEmpty)
    // =========================================================================

    private static void RegisterConflictPriorityRules(SemanticRuleRegistryBuilder builder)
    {
        // A.5.1 — wbCleanDecide (wbConflict.pas:1724-1726): NAVM is the ONLY gmSSE record type eligible
        // for removal on ctConflictBenign (even though NAVM has 0 active cpBenign fields under SimpleRecords=False).
        builder.ForRecord<INavigationMeshGetter>(r => r
            .AllowBenignConflictRemoval());

        // A.5.2 — ALL 10 Placed Reference Types XLRL cpBenignIfAdded (wbDefinitionsTES5.pas:9837, 3270, 2166):
        // REFR (IPlacedObjectGetter), ACHR (IPlacedNpcGetter), and all 8 trap/projectile types
        // PARW, PBAR, PBEA, PCON, PFLA, PGRE, PHZD, PMIS (via IAPlacedTrapGetter).
        builder.ForRecord<IPlacedObjectGetter>(r => r
            .BenignIfAdded(x => x.LocationReference));
        builder.ForRecord<IPlacedNpcGetter>(r => r
            .BenignIfAdded(x => x.LocationReference));
        builder.ForRecord<IAPlacedTrapGetter>(r => r
            .BenignIfAdded(x => x.LocationReference));

        // A.5.3 — cpBenign fields (143 active xEdit annotations in gmSSE; preserved non-ITM on all non-NAVM records):
        // Note: Mutagen-synthesized count subrecords (LLCT, CITC, SPCT, COCT, QUST.VMAD.FragmentCount,
        // SMQN.QNAM, NPC_.PRKZ, LENS.LFSP, IDLC, KSIZ) and xEdit internal DIAL INOA/INOM are absent from getters.

        // Raw-byte counters exposed in Mutagen (CELL.XWCN/XWCS, REFR.XWCN/XWCS):
        builder.ForRecord<ICellGetter>(r => r
            .Benign(x => x.XWCN)
            .Benign(x => x.XWCS));
        builder.ForRecord<IPlacedObjectGetter>(r => r
            .Benign(x => x.XWCN)
            .Benign(x => x.XWCS));

        // FLST.EDID (wbDefinitionsTES5.pas:5888): cpBenign (case-insensitive string owned by visibility module).
        builder.ForRecord<IFormListGetter>(r => r
            .Benign(x => x.EditorID));

        // Prev/Parent sibling links: CPTH.ANAM, IDLE.ANAM, SMBN/SMQN/SMEN SNAM (PreviousSibling), INFO.PNAM.
        builder.ForRecord<ICameraPathGetter>(r => r
            .Benign(x => x.RelatedPaths));
        builder.ForRecord<IIdleAnimationGetter>(r => r
            .Benign(x => x.RelatedIdles));
        builder.ForRecord<IAStoryManagerNodeGetter>(r => r
            .Benign(x => x.PreviousSibling));
        builder.ForRecord<IDialogResponsesGetter>(r => r
            .Benign(x => x.PreviousDialog));

        // All 16 LCTN CK-computed reference arrays (wbDefinitionsTES5.pas:6301-6420):
        builder.ForRecord<ILocationGetter>(r => r
            .Benign(x => x.PersistentActorReferencesAdded)
            .Benign(x => x.PersistentActorReferencesStatic)
            .Benign(x => x.PersistentActorReferencesRemoved)
            .Benign(x => x.UniqueActorReferencesAdded)
            .Benign(x => x.UniqueActorReferencesStatic)
            .Benign(x => x.UniqueActorReferencesRemoved)
            .Benign(x => x.LocationRefTypeReferencesAdded)
            .Benign(x => x.LocationRefTypeReferencesStatic)
            .Benign(x => x.LocationRefTypeReferencesRemoved)
            .Benign(x => x.WorldspaceCellsAdded)
            .Benign(x => x.WorldspaceCellsStatic)
            .Benign(x => x.WorldspaceCellsRemoved)
            .Benign(x => x.InitiallyDisabledReferencesAdded)
            .Benign(x => x.InitiallyDisabledReferencesStatic)
            .Benign(x => x.EnableParentReferencesAdded)
            .Benign(x => x.EnableParentReferencesStatic));

        // Object Bounds OBND (wbDefinitionsCommon.pas:9410-9417) — 39 record types via IObjectBoundedOptionalGetter
        // (covers all 38 IObjectBoundedGetter types plus ISoulGemGetter which implements IObjectBoundedOptionalGetter only).
        builder.ForRecord<IObjectBoundedOptionalGetter>(r => r
            .Benign(x => x.ObjectBounds));

        // Model Texture Hashes wbModelInfo (MODT/MO*T/DMDT/NAM2/NAM5, Common:9256-9342):
        // Base priority cpBenign for FormVersion >= 38 (FormVersion < 38 ignore/DontShow composed by visibility module).
        builder.ForRecord<ISimpleModelGetter>(r => r
            .Benign(x => x.Data));
        builder.ForRecord<IModelBehaviorGetter>(r => r
            .Benign(x => x.Data));
        builder.ForRecord<IModelBodyTextureGetter>(r => r
            .Benign(x => x.Data));
        builder.ForRecord<IBodyPartGetter>(r => r
            .Benign(x => x.TextureFilesHashes));
        builder.ForRecord<IDebrisModelGetter>(r => r
            .Benign(x => x.TextureFileHashes));
        builder.ForRecord<IProjectileGetter>(r => r
            .Benign(x => x.TextureFilesHashes));

        // LAND.VNML Vertex Normals (Common:9097-9103) — cpBenign (preserved non-ITM on LAND).
        builder.ForRecord<ILandscapeGetter>(r => r
            .Benign(x => x.VertexNormals));

        // WRLD.MHDT Max Height Data (Common:10197-10225) — cpBenign (preserved non-ITM on WRLD).
        builder.ForRecord<IWorldspaceGetter>(r => r
            .Benign(x => x.MaxHeight));

        // A.5.4 — cpOverride, cpCritical, cpFormID, cpTranslate, & A.4.4 cpNormalIgnoreEmpty:
        // - wbEDID (TES5:2621, 131 record types): cpOverride on base ISkyrimMajorRecordGetter;
        //   overridden by IGameSettingGetter (cpCritical) and IFormListGetter (cpBenign).
        builder.ForRecord<ISkyrimMajorRecordGetter>(r => r
            .ConflictPriority(x => x.EditorID, SemanticConflictPriority.Override));

        // - GMST (TES5:5220; wbImplementation.pas:29157-29162):
        //   EDID is cpCritical + case-insensitive, and UseEditorIdChaining resolves Record Header FormID
        //   (cpFormID) to cpBenign (non-ITM when FormID differs; ITM when FormID, EDID, and DATA match).
        builder.ForRecord<IGameSettingGetter>(r => r
            .UseEditorIdChaining(caseInsensitiveEditorId: true)
            .ConflictPriority(x => x.EditorID, SemanticConflictPriority.Critical));

        // - DOBJ.DNAM (TES5:6960-6961): the ONLY 2 cpNormalIgnoreEmpty fields in gmSSE
        //   (omission in override is ctIgnored; addition or value change prevents ITM).
        builder.ForRecord<IDefaultObjectGetter>(r => r
            .IgnoreWhenEmpty(x => x.Use)
            .IgnoreWhenEmpty(x => x.Object));

        // - cpTranslate (27 fields in gmSSE): identical to cpNormal under QAC (TranslationMode = False);
        //   no priority override required beyond default cpNormal.
    }

    // =========================================================================
    // Custom Sort Key Helpers (matching TES5Edit wbStructSK / wbRStructExSK)
    // =========================================================================

    private static string FormatAlternateTextureSortKey(IAlternateTextureGetter entry, SemanticEvaluationContext _)
        => string.Create(CultureInfo.InvariantCulture, $"{NormalizeUpper(entry.Name)}|{FormatSignedInt32(entry.Index)}");

    private static string FormatContainerEntrySortKey(IContainerEntryGetter entry, SemanticEvaluationContext _)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{FormatFormLink(entry.Item.Item)}|{FormatSignedInt32(entry.Item.Count)}|{FormatExtraData(entry.Data)}");

    private static string FormatLeveledItemEntrySortKey(ILeveledItemEntryGetter entry, SemanticEvaluationContext _)
        => entry.Data is { } d
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatSignedInt16(d.Level)}|{FormatFormLink(d.Reference)}|{FormatSignedInt16(d.Count)}|{FormatExtraData(entry.ExtraData)}")
            : FormatExtraData(entry.ExtraData);

    private static string FormatLeveledNpcEntrySortKey(ILeveledNpcEntryGetter entry, SemanticEvaluationContext _)
        => entry.Data is { } d
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatSignedInt16(d.Level)}|{FormatFormLink(d.Reference)}|{FormatSignedInt16(d.Count)}|{FormatExtraData(entry.ExtraData)}")
            : FormatExtraData(entry.ExtraData);

    private static string FormatLeveledSpellEntrySortKey(ILeveledSpellEntryGetter entry, SemanticEvaluationContext _)
        => entry.Data is { } d
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatSignedInt16(d.Level)}|{FormatFormLink(d.Reference)}|{FormatSignedInt16(d.Count)}")
            : string.Empty;

    private static string FormatLandscapeLayerSortKey(IBaseLayerGetter layer, SemanticEvaluationContext _)
        => layer.Header is { } h
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatByte((byte)h.Quadrant)}|{FormatSignedInt16(unchecked((short)h.LayerNumber))}")
            : string.Empty;

    private static string FormatPerkEffectSortKey(IAPerkEffectGetter effect, SemanticEvaluationContext _)
    {
        var sb = new StringBuilder(96);
        sb.Append(FormatByte(effect.Rank));
        sb.Append('|');
        sb.Append(FormatByte(effect.Priority));
        sb.Append('|');

        switch (effect)
        {
            case IPerkQuestEffectGetter q:
                // Include Unknown[0] high byte of Quest Stage (Mutagen 0.54.4 Bug #1).
                var stageU16 = (ushort)(q.Stage | ((q.Unknown.Length > 0 ? q.Unknown[0] : 0) << 8));
                sb.Append("0|");
                sb.Append(FormatFormLink(q.Quest));
                sb.Append('|');
                sb.Append(FormatUInt16(stageU16));
                break;

            case IPerkAbilityEffectGetter a:
                sb.Append("1|");
                sb.Append(FormatFormLink(a.Ability));
                break;

            case IAPerkEntryPointEffectGetter ep:
                sb.Append("2|");
                sb.Append(FormatByte((byte)ep.EntryPoint));
                sb.Append('|');
                sb.Append(ep.Flags is { } flags ? FormatUInt16(flags.FragmentIndex) : string.Empty);
                sb.Append('|');
                AppendPerkEntryPointParametersKey(ep, sb);
                break;

            default:
                sb.Append(effect.GetType().Name);
                break;
        }

        // ExSK [2]: Perk Conditions (sorted by RunOnTabIndex)
        sb.Append("|C:");
        sb.Append(FormatInt32Hex(effect.Conditions.Count));
        if (effect.Conditions.Count > 0)
        {
            var condKeys = new string[effect.Conditions.Count];
            for (var i = 0; i < effect.Conditions.Count; i++)
            {
                condKeys[i] = FormatPerkConditionSortKey(effect.Conditions[i], SemanticEvaluationContext.Empty);
            }

            Array.Sort(condKeys, StringComparer.Ordinal);
            for (var i = 0; i < condKeys.Length; i++)
            {
                sb.Append(';');
                sb.Append(condKeys[i]);
            }
        }

        return sb.ToString();
    }

    private static void AppendPerkEntryPointParametersKey(IAPerkEntryPointEffectGetter ep, StringBuilder sb)
    {
        switch (ep)
        {
            case IPerkEntryPointAbsoluteValueGetter av:
                sb.Append("AV:").Append(av.Negative ? '1' : '0');
                break;
            case IPerkEntryPointAddActivateChoiceGetter ac:
                sb.Append("AC:").Append(FormatFormLink(ac.Spell));
                break;
            case IPerkEntryPointAddLeveledItemGetter li:
                sb.Append("LI:").Append(FormatFormLink(li.Item));
                break;
            case IPerkEntryPointAddRangeToValueGetter rv:
                sb.Append("RV:")
                    .Append(SemanticValueNormalizers.NormalizeFloatKey(rv.From, SemanticFloatRule.Default))
                    .Append(':')
                    .Append(SemanticValueNormalizers.NormalizeFloatKey(rv.To, SemanticFloatRule.Default));
                break;
            case IPerkEntryPointModifyActorValueGetter mav:
                sb.Append("MAV:")
                    .Append(FormatSignedInt32((int)mav.ActorValue))
                    .Append(':')
                    .Append(FormatByte((byte)mav.Modification))
                    .Append(':')
                    .Append(SemanticValueNormalizers.NormalizeFloatKey(mav.Value, SemanticFloatRule.Default));
                break;
            case IPerkEntryPointModifyValueGetter mv:
                sb.Append("MV:")
                    .Append(FormatByte((byte)mv.Modification))
                    .Append(':')
                    .Append(mv.Value.HasValue ? SemanticValueNormalizers.NormalizeFloatKey(mv.Value.Value, SemanticFloatRule.Default) : string.Empty);
                break;
            case IPerkEntryPointModifyValuesGetter mvs:
                sb.Append("MVS:")
                    .Append(FormatByte((byte)mvs.Modification))
                    .Append(':')
                    .Append(mvs.Value.HasValue ? SemanticValueNormalizers.NormalizeFloatKey(mvs.Value.Value, SemanticFloatRule.Default) : string.Empty)
                    .Append(':')
                    .Append(mvs.Value2.HasValue ? SemanticValueNormalizers.NormalizeFloatKey(mvs.Value2.Value, SemanticFloatRule.Default) : string.Empty);
                break;
            case IPerkEntryPointSelectSpellGetter ss:
                sb.Append("SS:").Append(FormatFormLink(ss.Spell));
                break;
            case IPerkEntryPointSelectTextGetter st:
                sb.Append("ST:").Append(NormalizeUpper(st.Text));
                break;
            case IPerkEntryPointSetTextGetter set:
                sb.Append("SET:").Append(SemanticValueNormalizers.NormalizeTranslatedStringKey(set.Text, new SemanticStringRule(CaseSensitive: false)));
                break;
            default:
                sb.Append(ep.GetType().Name);
                break;
        }
    }

    private static string FormatPerkConditionSortKey(IPerkConditionGetter cond, SemanticEvaluationContext _)
    {
        // Primary: PRKC RunOnTabIndex (signed sbyte in xEdit); Ex: Conditions summary.
        var tabKey = FormatSignedSByte(unchecked((sbyte)cond.RunOnTabIndex));
        if (cond.Conditions.Count == 0)
        {
            return tabKey;
        }

        var sb = new StringBuilder(48);
        sb.Append(tabKey);
        sb.Append('|');
        sb.Append(FormatInt32Hex(cond.Conditions.Count));
        for (var i = 0; i < cond.Conditions.Count; i++)
        {
            var c = cond.Conditions[i];
            sb.Append(',');
            sb.Append((byte)c.CompareOperator);
            sb.Append(':');
            sb.Append((byte)c.Flags);
            sb.Append(':');
            sb.Append(c.Data.GetType().Name);
        }

        return sb.ToString();
    }

    private static string FormatSortedRaceSkillBoosts(IRaceGetter race)
    {
        ISkillBoostGetter[] slots =
        [
            race.SkillBoost0,
            race.SkillBoost1,
            race.SkillBoost2,
            race.SkillBoost3,
            race.SkillBoost4,
            race.SkillBoost5,
            race.SkillBoost6
        ];

        // Stable sort by Skill (itS8) matching xEdit wbArrayS + wbStructSK([0]), preserving relative order of identical skills.
        var ordered = slots
            .Select((slot, index) => (SkillByte: unchecked((sbyte)slot.Skill), Boost: slot.Boost, Index: index))
            .OrderBy(static x => x.SkillByte)
            .ThenBy(static x => x.Index);

        var sb = new StringBuilder(64);
        var first = true;
        foreach (var item in ordered)
        {
            if (!first)
            {
                sb.Append(';');
            }

            first = false;
            sb.Append(FormatSignedSByte(item.SkillByte));
            sb.Append(':');
            sb.Append(FormatSignedSByte(item.Boost));
        }

        return sb.ToString();
    }

    private static string FormatExtraData(IExtraDataGetter? data)
    {
        if (data is null)
        {
            return string.Empty;
        }

        var condKey = SemanticValueNormalizers.NormalizeFloatKey(data.ItemCondition, SemanticFloatRule.Default);
        return data.Owner switch
        {
            IFactionOwnerGetter f => string.Create(
                CultureInfo.InvariantCulture,
                $"F:{FormatFormLink(f.Faction)}:{FormatSignedInt32(f.RequiredRank)}:{condKey}"),
            INpcOwnerGetter n => string.Create(
                CultureInfo.InvariantCulture,
                $"N:{FormatFormLink(n.Npc)}:{FormatFormLink(n.Global)}:{condKey}"),
            IUntypedOwnerGetter u => string.Create(
                CultureInfo.InvariantCulture,
                $"U:{FormatFormLink(u.OwnerData)}:{condKey}"),
            _ => string.Create(CultureInfo.InvariantCulture, $"O:{condKey}")
        };
    }

    private static string NormalizeUpper(string? value)
        => string.IsNullOrEmpty(value) ? string.Empty : value.ToUpperInvariant();

    private static string FormatFormLink(IFormLinkGetter? link)
        => link?.FormKeyNullable is { } fk
            ? SemanticValueNormalizers.FormatFormKey(fk)
            : "000000:Null";

    private static string FormatByte(byte value)
        => value.ToString("X2", CultureInfo.InvariantCulture);

    private static string FormatSignedSByte(sbyte value)
        => unchecked((byte)(value ^ sbyte.MinValue)).ToString("X2", CultureInfo.InvariantCulture);

    private static string FormatUInt16(ushort value)
        => value.ToString("X4", CultureInfo.InvariantCulture);

    private static string FormatSignedInt16(short value)
        => unchecked((ushort)(value ^ short.MinValue)).ToString("X4", CultureInfo.InvariantCulture);

    private static string FormatUInt32(uint value)
        => value.ToString("X8", CultureInfo.InvariantCulture);

    private static string FormatSignedInt32(int value)
        => unchecked((uint)(value ^ int.MinValue)).ToString("X8", CultureInfo.InvariantCulture);

    private static string FormatInt32Hex(int value)
        => value.ToString("X8", CultureInfo.InvariantCulture);
}
