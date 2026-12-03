using System.Globalization;
using System.Text;
using AutoQACNative.Core.Adapters.SemanticComparison;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Records;
using Noggog;

namespace AutoQACNative.Games.Fallout4.SemanticRules;

/// <summary>
/// Audited TES5Edit QAC (<c>gmFO4</c>) semantic ITM rules for Part B.1 (all 118 active sorted
/// containers across 116 catalog rows plus explicit unsorted traps <c>FLST.LNAM</c>,
/// <c>REFR.XLKR</c>, <c>KSSM.KNAM</c>, <c>OBTS.Keywords</c>, and <c>OMOD.DATA\Attach Parent Slots</c>)
/// and Part B.5 (<c>cpBenign</c>, <c>cpBenignIfAdded</c> across all 10 placed-reference
/// <c>XLRL</c> types, <c>cpOverride</c>, <c>cpTranslate</c>, <c>cpCritical</c>, <c>cpFormID</c>,
/// <c>cpNormalIgnoreEmpty</c> on <c>DOBJ.DNAM</c>, and <c>NAVM</c> benign-conflict removal).
/// </summary>
internal static class Fallout4SortedArrayAndPriorityRules
{
    public static void Register(SemanticRuleRegistryBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        RegisterSharedSortedArrays(builder);
        RegisterRecordSpecificSortedArrays(builder);
        RegisterUnsortedArrayTraps(builder);
        RegisterConflictPriorityRules(builder);
    }

    // =========================================================================
    // Part B.1 — Shared Sorted Containers (Catalog Rows 1..23, 27, 112)
    // =========================================================================

    private static void RegisterSharedSortedArrays(SemanticRuleRegistryBuilder builder)
    {
        // [Row 1] wbKeywords (wbDefinitionsCommon.pas:8994) — 27 keyworded FO4 types
        //         (ACTI, ALCH, AMMO, ARMO, ARTO, BOOK, CONT, DOOR, FLOR, FURN, IDLM, INGR, INNR,
        //         KEYM, LCTN, LIGH, MGEF, MISC, MSTT, NPC_, QUST alias, RACE, SCEN, SPEL, TACT, TERM, WEAP).
        //         CRITICAL: ISoundKeywordMappingGetter (KSSM.KNAM) and IObjectTemplateGetter<T> (OBTS.Keywords)
        //         also implement IKeywordedGetter<IKeywordGetter> but are UNSORTED — overridden in RegisterUnsortedArrayTraps.
        builder.ForRecord<IKeywordedGetter<IKeywordGetter>>(r => r
            .SortedArray(x => x.Keywords));

        // [Row 2] wbVMADScripts (wbDefinitionsFO4.pas:3819) — all scripted record types.
        //         wbScriptEntry wbStructSK([0]) = case-insensitive ScriptName.
        builder.ForRecord<IAVirtualMachineAdapterGetter>(r => r
            .SortedArray(x => x.Scripts, static (e, _) => NormalizeUpper(e.Name)));

        // [Row 3] wbScriptProperties (wbDefinitionsFO4.pas:3759) — all scripted types + QUST aliases.
        //         wbStructSK([0]) = case-insensitive propertyName.
        builder.ForRecord<IScriptEntryGetter>(r => r
            .SortedArray(x => x.Properties, static (e, _) => NormalizeUpper(e.Name)));

        // [Row 4] wbScriptPropertyStruct (wbDefinitionsFO4.pas:3691) — Papyrus struct members.
        //         wbStructSK([0]) = case-insensitive memberName.
        //         Note: IScriptStructListPropertyGetter.Structs itself is wbArray (UNSORTED, FO4:3718);
        //         only Members inside each struct is sorted.
        builder.ForRecord<IScriptStructPropertyGetter>(r => r
            .SortedArray(x => x.Members, static (e, _) => NormalizeUpper(e.Name)));
        builder.ForRecord<IScriptEntryStructsGetter>(r => r
            .SortedArray(x => x.Members, static (e, _) => NormalizeUpper(e.Name)));

        // [Row 5] PERK & TERM VMAD\Script Fragments\Fragments (wbVMADFragmentedPERK, FO4:3894).
        //         wbStructSK([0]) = Fragment Index itU32 (Mutagen splits into UInt16 low + Int16 Unknown high).
        builder.ForRecord<IPerkScriptFragmentsGetter>(r => r
            .SortedArray(x => x.Fragments, static (e, _) =>
                FormatUInt32(((uint)unchecked((ushort)e.Unknown) << 16) | e.Index)));
        builder.ForRecord<IScriptFragmentsIndexedGetter>(r => r
            .SortedArray(x => x.Fragments, static (e, _) =>
                FormatUInt32(((uint)unchecked((ushort)e.Unknown) << 16) | e.FragmentIndex)));

        // [Row 6..8] QUST VMAD\Fragments (FO4:3928), VMAD\Aliases (FO4:3945), VMAD\Aliases[*]\Alias Scripts (FO4:3950).
        //            Fragments: wbStructSK([0, 1]) = (Quest Stage itU32, Quest Stage Index itU32).
        //            Aliases: wbStructSK([0]) = wbScriptPropertyObject (Object FormID, Alias s16; excludes Unused).
        //            Alias Scripts: wbScriptEntry SK([0]) = case-insensitive Name.
        builder.ForRecord<IQuestAdapterGetter>(r => r
            .SortedArray(x => x.Fragments, static (e, _) => string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatUInt32(((uint)unchecked((ushort)e.Unknown) << 16) | e.Stage)}|{FormatUInt32(unchecked((uint)e.StageIndex))}"))
            .SortedArray(x => x.Aliases, static (e, _) => string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatFormLink(e.Property.Object)}|{FormatSignedInt16(e.Property.Alias)}")));
        builder.ForRecord<IQuestFragmentAliasGetter>(r => r
            .SortedArray(x => x.Scripts, static (e, _) => NormalizeUpper(e.Name)));

        // [Row 9] SCEN VMAD\Phase Fragments (wbVMADFragmentedSCEN, FO4:3984).
        //         wbStructSK([1, 0]) = (Phase Index itU32, Phase Flag itU8).
        //         Mutagen 0.54.4 (Scene.xml:41-42) mis-splits PhaseIndex(u32) + Unknown(s8) into Index(u8) + Unknown(u32);
        //         reconstruct 32-bit PhaseIndex = Index | ((Unknown & 0xFFFFFF) << 8).
        builder.ForRecord<ISceneScriptFragmentsGetter>(r => r
            .SortedArray(x => x.PhaseFragments, static (e, _) => string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatUInt32(e.Index | ((e.Unknown & 0x00FF_FFFFu) << 8))}|{FormatByte((byte)e.Flags)}")));

        // [Row 10] DEST\DAMC Resistances (wbDEST, FO4:4224, 18 destructible record types).
        //          wbStructSK([0]) = Damage Type FormID. (Stages DSTD is UNSORTED wbRArray.)
        builder.ForRecord<IDestructibleGetter>(r => r
            .SortedArray(x => x.Resistances, static (e, _) => FormatFormLink(e.DamageType)));

        // [Row 11] NVNM\Door Links (wbNVNM, FO4:4348, ACTI/FURN/NAVM/STAT).
        //          wbStructSK([0, 2]) = (TriangleBeforeDoor itS16, Door FormID).
        builder.ForRecord<INavmeshGeometryGetter>(r => r
            .SortedArray(x => x.DoorTriangles, static (e, _) => string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatSignedInt16(e.TriangleBeforeDoor)}|{FormatFormLink(e.Door)}")));

        // [Row 12..14, 19..20, 101] Placed reference shared containers:
        //   [Row 12] PARW..PMIS XPWR (FO4:3150): wbStructSK([0]) = Water FormID.
        //   [Row 13, 19] PARW..PMIS & ACHR XLKR (FO4:3159, 4489): wbStructSK([0]) = KeywordOrReference FormID.
        //                (REFR.XLKR is UNSORTED — registered in RegisterUnsortedArrayTraps.)
        //   [Row 14, 20, 101] PARW..PMIS, ACHR, REFR XAPR (FO4:3166, 4498, 11557): wbStructSK([0]) = Reference FormID.
        builder.ForRecord<IAPlacedTrapGetter>(r => r
            .SortedArray(x => x.Reflections, static (e, _) => FormatFormLink(e.Water))
            .SortedArray(x => x.LinkedReferences, static (e, _) => FormatFormLink(e.KeywordOrReference)));
        builder.ForRecord<IPlacedNpcGetter>(r => r
            .SortedArray(x => x.LinkedReferences, static (e, _) => FormatFormLink(e.KeywordOrReference)));
        builder.ForRecord<IActivateParentsGetter>(r => r
            .SortedArray(x => x.Parents, static (e, _) => FormatFormLink(e.Reference)));

        // [Row 15] wbSPLOs Actor Effects (FO4:3220) on NPC_ and RACE — primitive FormID.
        builder.ForRecord<INpcGetter>(r => r
            .SortedArray(x => x.ActorEffect));
        builder.ForRecord<IRaceGetter>(r => r
            .SortedArray(x => x.ActorEffect));

        // [Row 16] wbCNTOs Items (FO4:3251) on CONT, FURN, NPC_, QUST Reference Alias.
        //          wbRStructExSK([0], [1]) + wbStructExSK(CNTO, [0], [1]): Primary [Item FormID], Ex [Count, COED].
        builder.ForRecord<IContainerGetter>(r => r
            .SortedArray(x => x.Items, FormatContainerEntrySortKey));
        builder.ForRecord<IFurnitureGetter>(r => r
            .SortedArray(x => x.Items, FormatContainerEntrySortKey));
        builder.ForRecord<INpcGetter>(r => r
            .SortedArray(x => x.Items, FormatContainerEntrySortKey));
        builder.ForRecord<IQuestReferenceAliasGetter>(r => r
            .SortedArray(x => x.Items, FormatContainerEntrySortKey));

        // [Row 17..18] ACHR.XLTW (FO4:4460) & ACHR.XPWR (FO4:4463) — MUTAGEN 0.54.4 GAP:
        //              PlacedNpc.xml omits XLTW and XPWR; documented here for 118/118 parity accounting.

        // [Row 21] wbPRPS Properties (FO4:5208) across all 11 record types
        //          (ACTI, CLAS, CONT, FLOR, FURN, LIGH, MSTT, NPC_, RACE, STAT, TERM).
        //          wbObjectProperty wbStructSK([0]) = ActorValue FormID.
        builder.ForRecord<IActivatorGetter>(r => r.SortedArray(x => x.Properties, FormatObjectPropertySortKey));
        builder.ForRecord<IClassGetter>(r => r.SortedArray(x => x.Properties, FormatObjectPropertySortKey));
        builder.ForRecord<IContainerGetter>(r => r.SortedArray(x => x.Properties, FormatObjectPropertySortKey));
        builder.ForRecord<IFloraGetter>(r => r.SortedArray(x => x.Properties, FormatObjectPropertySortKey));
        builder.ForRecord<IFurnitureGetter>(r => r.SortedArray(x => x.Properties, FormatObjectPropertySortKey));
        builder.ForRecord<ILightGetter>(r => r.SortedArray(x => x.Properties, FormatObjectPropertySortKey));
        builder.ForRecord<IMovableStaticGetter>(r => r.SortedArray(x => x.Properties, FormatObjectPropertySortKey));
        builder.ForRecord<INpcGetter>(r => r.SortedArray(x => x.Properties, FormatObjectPropertySortKey));
        builder.ForRecord<IRaceGetter>(r => r.SortedArray(x => x.Properties, FormatObjectPropertySortKey));
        builder.ForRecord<IStaticGetter>(r => r.SortedArray(x => x.Properties, FormatObjectPropertySortKey));
        builder.ForRecord<ITerminalGetter>(r => r.SortedArray(x => x.Properties, FormatObjectPropertySortKey));

        // [Row 22] wbAPPR Attach Parent Slots (FO4:5211) on ARMO, FURN, NPC_, RACE, WEAP — primitive FormID.
        //          Note: OMOD.DATA\Attach Parent Slots (FO4:12456) is UNSORTED wbArray (guarded in RegisterUnsortedArrayTraps).
        builder.ForRecord<IArmorGetter>(r => r.SortedArray(x => x.AttachParentSlots));
        builder.ForRecord<IFurnitureGetter>(r => r.SortedArray(x => x.AttachParentSlots));
        builder.ForRecord<INpcGetter>(r => r.SortedArray(x => x.AttachParentSlots));
        builder.ForRecord<IRaceGetter>(r => r.SortedArray(x => x.AttachParentSlots));
        builder.ForRecord<IWeaponGetter>(r => r.SortedArray(x => x.AttachParentSlots));

        // [Row 23] wbObjectModProperties (FO4:5395) — OBTS\Properties (4 closed IObjectTemplateGetter<T>)
        //          and OMOD\DATA\Properties (5 IAObjectModificationGetter subtypes).
        //          wbStructSK([4]) = Property (itU16 enum). (Includes is UNSORTED.)
        builder.ForRecord<IObjectTemplateGetter<Armor.Property>>(r => r
            .SortedArray(x => x.Properties, static (e, _) => FormatUInt16((ushort)e.Property)));
        builder.ForRecord<IObjectTemplateGetter<Furniture.Property>>(r => r
            .SortedArray(x => x.Properties, static (e, _) => FormatUInt16((ushort)e.Property)));
        builder.ForRecord<IObjectTemplateGetter<Npc.Property>>(r => r
            .SortedArray(x => x.Properties, static (e, _) => FormatUInt16((ushort)e.Property)));
        builder.ForRecord<IObjectTemplateGetter<Weapon.Property>>(r => r
            .SortedArray(x => x.Properties, static (e, _) => FormatUInt16((ushort)e.Property)));
        builder.ForRecord<IArmorModificationGetter>(r => r
            .SortedArray(x => x.Properties, static (e, _) => FormatUInt16((ushort)e.Property)));
        builder.ForRecord<INpcModificationGetter>(r => r
            .SortedArray(x => x.Properties, static (e, _) => FormatUInt16((ushort)e.Property)));
        builder.ForRecord<IWeaponModificationGetter>(r => r
            .SortedArray(x => x.Properties, static (e, _) => FormatUInt16((ushort)e.Property)));
        builder.ForRecord<IObjectModificationGetter>(r => r
            .SortedArray(x => x.Properties, static (e, _) => FormatUInt16((ushort)e.Property)));
        builder.ForRecord<IUnknownObjectModificationGetter>(r => r
            .SortedArray(x => x.Properties, static (e, _) => FormatUInt16((ushort)e.Property)));

        // [Row 27] wbEffectsReq (FO4:5545) on ALCH, ENCH, INGR, SPEL.
        //          wbEffect (wbRStruct without SK) sorts by full struct (EFID, EFIT, Conditions),
        //          composing automatically with sub-property rules on IEffectGetter.
        builder.ForRecord<IIngestibleGetter>(r => r.SortedArray(x => x.Effects));
        builder.ForRecord<IObjectEffectGetter>(r => r.SortedArray(x => x.Effects));
        builder.ForRecord<IIngredientGetter>(r => r.SortedArray(x => x.Effects));
        builder.ForRecord<ISpellGetter>(r => r.SortedArray(x => x.Effects));

        // [Row 112] wbDamageTypeArray (wbDefinitionsCommon.pas:8779) on ARMO & WEAP.
        //           wbStructSK([0]) = DamageType FormID.
        builder.ForRecord<IArmorGetter>(r => r
            .SortedArray(x => x.Resistances, static (e, _) => FormatFormLink(e.DamageType)));
        builder.ForRecord<IWeaponGetter>(r => r
            .SortedArray(x => x.DamageTypes, static (e, _) => FormatFormLink(e.DamageType)));
    }

    // =========================================================================
    // Part B.1 — Record-Specific Sorted Containers (Remaining Rows 24..116)
    // Total B.1 accounted: all 118 active wbArrayS / wbRArrayS declarations
    // (116 consolidated catalog rows).
    // =========================================================================

    private static void RegisterRecordSpecificSortedArrays(SemanticRuleRegistryBuilder builder)
    {
        // [Row 24..25] RACE BSMP/BSMB/BSMS (Bone Weight Scales, FO4:5472-5496) & BMMP/BSMB (Bone Range Modifiers, FO4:5494):
        //              Delegated to Fallout4NormalizationAndWorkaroundRules via CustomKey on IRaceGetter.BoneData
        //              (Mutagen 0.54.4 Workaround #13; avoids duplicate CustomKey registration).

        // [Row 26] ARMA BSMB/BSMS Bone Scale Modifiers (FO4:5520) — IGenderedItemGetter<IReadOnlyList<IBoneGetter>?>?
        //          wbRStructSK([0]) = case-insensitive Bone Name (BSMB).
        //          RuleBuilder.SortedArray does not expose an IGenderedItemGetter<IReadOnlyList<T>> overload, so
        //          CustomKey normalizes Male & Female lists as multisets sorted by CI Name.
        // [Row 28] ARMA MODL Additional Races (FO4:5821) — primitive FormID.
        builder.ForRecord<IArmorAddonGetter>(r => r
            .CustomKey(x => x.BoneData, static (_, boneData, _) => FormatGenderedBoneDataSortKey(boneData))
            .SortedArray(x => x.AdditionalRaces));

        // [Row 29..32] CELL sorted containers (FO4:5982, 6023, 6027, 6030):
        //   [Row 29] XCLR Regions — primitive FormID (interior DontShow handled by visibility module).
        //   [Row 30] XPRI PreVis Reference Index (PhysicsReferences) — primitive FormID.
        //   [Row 31] XCRI\Meshes (CombinedMeshes) — primitive UInt32.
        //   [Row 32] XCRI\References (CombinedMeshReferences) — wbStructSK([0]) = Reference FormID.
        builder.ForRecord<ICellGetter>(r => r
            .SortedArray(x => x.Regions)
            .SortedArray(x => x.PhysicsReferences)
            .SortedArray(x => x.CombinedMeshes)
            .SortedArray(x => x.CombinedMeshReferences, static (e, _) => FormatFormLink(e.Reference)));

        // [Row 33] CLMT WLST Weather Types (FO4:6053) — wbStructSK([0]) = Weather FormID.
        builder.ForRecord<IClimateGetter>(r => r
            .SortedArray(x => x.Weathers, static (e, _) => FormatFormLink(e.Weather)));

        // [Row 34] DOOR TNAM Random teleport destinations (FO4:6443) — MUTAGEN 0.54.4 GAP:
        //          Door.xml omits TNAM; documented here for 118/118 parity accounting.

        // [Row 35, 113] FACT Ranks (FO4:6766) & FACT XNAM Relations (Common:8866).
        builder.ForRecord<IFactionGetter>(r => r
            .SortedArray(x => x.Ranks, static (e, _) => e.Number.HasValue ? FormatUInt32(e.Number.Value) : string.Empty)
            .SortedArray(x => x.Relations, static (e, _) => FormatFormLink(e.Target)));

        // [Row 36] HDPT HNAM Extra Parts (FO4:6974) — primitive FormID.
        builder.ForRecord<IHeadPartGetter>(r => r
            .SortedArray(x => x.ExtraParts));

        // [Row 37..38] NAVM MNAM PreCut Map Entries (FO4:7165) & MNAM[*]\Triangles (FO4:7168).
        //              Note: cpNormal (NOT cpBenign!). Doubly sorted: outer by Reference FormID, inner by u16 Triangle.
        builder.ForRecord<INavigationMeshGetter>(r => r
            .SortedArray(x => x.PreCutMapEntries, static (e, _) => FormatFormLink(e.Reference)));
        builder.ForRecord<IPreCutMapEntryGetter>(r => r
            .SortedArray(x => x.Triangles));

        // [Row 39..44] NAVI sorted containers (FO4:7179-7268):
        //   [Row 39] NVMI MapInfos: wbStructSK(NVMI, [0]) = NavigationMesh FormID.
        //   [Row 40] NVMI[*]\Edge Links (MergedTo): primitive FormID.
        //   [Row 41] NVMI[*]\Preferred Edge Links (PreferredMerges): primitive FormID.
        //   [Row 42] NVMI[*]\Door Links (LinkedDoors): wbStructSK([1]) = Door FormID (NOT Unknown [0]!).
        //   [Row 43] NVPP\Road Marker Index (NavmeshTree): wbStructSK([1]) = NodeIndex itU32 (NOT NavMesh [0]!).
        //   [Row 44] NVSI Deleted Navmeshes (FO4:7268): ReadOnlyMemorySlice<byte>? —
        //            delegated to Fallout4NormalizationAndWorkaroundRules via FormIdByteArray(x => x.NVSI, isSorted: true).
        builder.ForRecord<INavigationMeshInfoMapGetter>(r => r
            .SortedArray(x => x.MapInfos, static (e, _) => FormatFormLink(e.NavigationMesh)));
        builder.ForRecord<INavigationMapInfoGetter>(r => r
            .SortedArray(x => x.MergedTo)
            .SortedArray(x => x.PreferredMerges)
            .SortedArray(x => x.LinkedDoors, static (e, _) => FormatFormLink(e.Door)));
        builder.ForRecord<IPreferredPathingGetter>(r => r
            .SortedArray(x => x.NavmeshTree, static (e, _) => FormatUInt32(e.NodeIndex)));

        // [Row 45..46] PERK Effects (FO4:7543) & Effects[*]\Perk Conditions (FO4:7580).
        //              Effects: wbRStructSK([0, 1]) = (PRKE [Rank, Priority, Type], DATA [Quest+Stage | Ability | EntryPoint+Function]).
        //              Perk Conditions: wbRStructSK([0]) = PRKC RunOnTabIndex (itS8). Inner CTDA conditions are UNSORTED.
        builder.ForRecord<IPerkGetter>(r => r
            .SortedArray(x => x.Effects, FormatPerkEffectSortKey));
        builder.ForRecord<IAPerkEffectGetter>(r => r
            .SortedArray(x => x.Conditions, static (e, _) => FormatSignedSByte(unchecked((sbyte)e.RunOnTabIndex))));

        // [Row 47] BPTD Body Parts (FO4:7633) — wbRStructSK([1]) = case-insensitive BPNN PartNode.
        builder.ForRecord<IBodyPartDataGetter>(r => r
            .SortedArray(x => x.Parts, static (e, _) => NormalizeUpper(e.PartNode)));

        // [Row 48] IPDS PNAM Data (FO4:7953) — wbStructSK(PNAM, [0]) = Material FormID.
        builder.ForRecord<IImpactDataSetGetter>(r => r
            .SortedArray(x => x.Impacts, static (e, _) => FormatFormLink(e.Material)));

        // [Row 49..67] LCTN 16 CK-computed arrays + 3 inner Cells coordinate arrays (19 xEdit defs; FO4:7982-8103).
        //              All 16 outer arrays are also cpBenign (registered in RegisterConflictPriorityRules).
        //              CRITICAL SORT KEY FIELDS:
        //              - ACPR/LCPR: SK([0]) Actor (xEdit Ref)
        //              - ACUN/LCUN: SK([1]) Ref (NOT Actor [0]!)
        //              - ACSR/LCSR: SK([1]) Ref (NOT LocationRefType [0]!)
        //              - ACEC/LCEC/RCEC: outer SK([0]) Location (World); inner Cells SK([0, 1]) = (Grid Y itS16, Grid X itS16)
        //              - ACEP/LCEP: full wbStruct('Reference', [...]) (no SK; composes with CustomKey on IEnableParentReferenceGetter.Grid)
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
            .SortedArray(x => x.EnableParentReferencesAdded)
            .SortedArray(x => x.EnableParentReferencesStatic));

        builder.ForRecord<ILocationCoordinateGetter>(r => r
            .SortedArray(x => x.Coordinates, static (p, _) => string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatSignedInt16(p.Y)}|{FormatSignedInt16(p.X)}")));

        // [Row 68] DOBJ DNAM Objects (FO4:8557) — wbStructSK([0]) = Use itU32 RecordType.
        //          (Use == 0 AfterLoad drop handled by workarounds module; cpNormalIgnoreEmpty set below.)
        builder.ForRecord<IDefaultObjectManagerGetter>(r => r
            .SortedArray(x => x.Objects, static (e, _) => FormatUInt32(unchecked((uint)e.Use.TypeInt))));

        // [Row 69] OTFT INAM Items (FO4:9296) — primitive FormID.
        builder.ForRecord<IOutfitGetter>(r => r
            .SortedArray(x => x.Items));

        // [Row 70] SNDR Rates of Fire (FO4:9379) — wbRStructSK([1]) = INTV RotationsPerMinute (itU32).
        builder.ForRecord<ISoundDescriptorGetter>(r => r
            .SortedArray(x => x.RatesOfFire, static (e, _) => e.RotationsPerMinute.HasValue ? FormatUInt32(e.RotationsPerMinute.Value) : string.Empty));

        // [Row 71] COLL CNAM Collides With (FO4:9496) — primitive FormID.
        builder.ForRecord<ICollisionLayerGetter>(r => r
            .SortedArray(x => x.CollidesWith));

        // [Row 72..75] LVLI, LVLN Filter Keyword Chances (LLKC, FO4:9917) & Leveled List Entries (LVLO/COED, FO4:9935, 9958; Common:9120).
        //              LLKC: wbStructSK([0]) = FilterKeyword FormID.
        //              LVLO/COED: wbRStructExSK([0], [1]) + wbStructExSK(LVLO, [0, 2], [3]): Primary [Level u16, Reference], Ex [Count u16, COED].
        //              [Row 75] LVSP (FO4:9981) — WHOLE RECORD MISSING IN MUTAGEN; documented for 118/118 parity accounting.
        builder.ForRecord<ILeveledItemGetter>(r => r
            .SortedArray(x => x.FilterKeywordChances, static (e, _) => FormatFormLink(e.FilterKeyword))
            .SortedArray(x => x.Entries, FormatLeveledItemEntrySortKey));
        builder.ForRecord<ILeveledNpcGetter>(r => r
            .SortedArray(x => x.FilterKeywordChances, static (e, _) => FormatFormLink(e.FilterKeyword))
            .SortedArray(x => x.Entries, FormatLeveledNpcEntrySortKey));

        // [Row 76, 116] MGEF ESCE Counter Effects (FO4:10141) & SNDD Sounds (Common:9230).
        builder.ForRecord<IMagicEffectGetter>(r => r
            .SortedArray(x => x.CounterEffects)
            .SortedArray(x => x.Sounds, static (e, _) => FormatUInt32((uint)e.Type)));

        // [Row 77] MISC CVPA Components (FO4:10172) — wbStructSK([0]) = Component FormID.
        builder.ForRecord<IMiscItemGetter>(r => r
            .SortedArray(x => x.Components, static (e, _) => FormatFormLink(e.Component)));

        // [Row 78..79] COBJ FVPA Components (FO4:10201) & FNAM Categories (FO4:10216).
        builder.ForRecord<IConstructibleObjectGetter>(r => r
            .SortedArray(x => x.Components, static (e, _) => FormatFormLink(e.Component))
            .SortedArray(x => x.Categories));

        // [Row 80..86] NPC_ record-specific sorted containers (FO4:10284-10408; Common:8725):
        //   [Row 80] SNAM Factions: SK([0]) = Faction FormID.
        //   [Row 81] Attacks: wbAttackData SK([1]) = case-insensitive AttackEvent.
        //   [Row 82] PRKR Perks: SK([0]) = Perk FormID.
        //   [Row 83] PNAM Head Parts: primitive FormID.
        //   [Row 84] TETI/TEND Face Tinting Layers: SK([0]) -> TETI SK([1]) = Index (itU16).
        //   [Row 85] FMRI/FMRS Face Morphs: SK([0]) = Index (itU32).
        //   [Row 86] CS2K/CS2D Sounds (wbActorSounds): SK([0]) = Keyword FormID.
        //   Note: MSDK/MSDV Morphs (wbCheckMorphKeyOrder AfterLoad) is owned by Fallout4NormalizationAndWorkaroundRules.
        builder.ForRecord<INpcGetter>(r => r
            .SortedArray(x => x.Factions, static (e, _) => FormatFormLink(e.Faction))
            .SortedArray(x => x.Attacks, static (e, _) => NormalizeUpper(e.AttackEvent))
            .SortedArray(x => x.Perks, static (e, _) => FormatFormLink(e.Perk))
            .SortedArray(x => x.HeadParts)
            .SortedArray(x => x.FaceTintingLayers, static (e, _) => FormatUInt16(e.Index))
            .SortedArray(x => x.FaceMorphs, static (e, _) => e.Index.HasValue ? FormatUInt32(e.Index.Value) : string.Empty)
            .SortedArray(x => x.Sounds, static (e, _) => FormatFormLink(e.Keyword)));

        // [Row 87..89] QUST Stages (FO4:10677), Alias Spells (ALSP, FO4:10822), Alias Factions (ALFC, FO4:10823).
        //              Note: QUST.Objectives is wbRArray (UNSORTED in gmFO4, FO4:10709, unlike gmSSE!).
        builder.ForRecord<IQuestGetter>(r => r
            .SortedArray(x => x.Stages, static (e, _) => FormatUInt16(e.Index)));
        builder.ForRecord<IQuestReferenceAliasGetter>(r => r
            .SortedArray(x => x.Spells)
            .SortedArray(x => x.Factions));

        // [Row 90..97] RACE sorted containers (FO4:10978-11232):
        //   [Row 90] Body Data Parts (FO4:10978): RESHAPED in Mutagen to single IGenderedItemGetter<IBodyDataGetter?>?.
        //   [Row 91] MTNM Movement Type Names (FO4:11139): primitive 4-byte CI wbString.
        //   [Row 92] Attacks (FO4:11148): wbAttackData SK([1]) = case-insensitive AttackEvent.
        //   [Row 93] MTYP/SPED Movement Data Overrides (FO4:11187): SK([0]) = MovementType FormID.
        //   [Row 94, 96] Male/Female Head Parts (FO4:11211, 11229): wbHeadPart SK([0]) = INDX (itU32).
        //   [Row 95, 97] Male/Female Face Details (FTSM/FTSF, FO4:11214, 11232): primitive FormID.
        //   Note: Male/Female Race Presets (RPRM/RPRF) and Hair Colors (AHCM/AHCF) are UNSORTED wbRArray in gmFO4!
        builder.ForRecord<IRaceGetter>(r => r
            .SortedArray(x => x.MovementTypeNames)
            .SortedArray(x => x.Attacks, static (e, _) => NormalizeUpper(e.AttackEvent))
            .SortedArray(x => x.MovementDataOverrides, static (e, _) => FormatFormLink(e.MovementType)));

        builder.ForRecord<IHeadDataGetter>(r => r
            .SortedArray(x => x.HeadParts, static (e, _) => e.Number.HasValue ? FormatUInt32(unchecked((uint)e.Number.Value)) : string.Empty)
            .SortedArray(x => x.FaceDetails));

        // [Row 98..100] REFR XLRM Linked Rooms (FO4:11448) & XLTW Lit Water (FO4:11470) — primitive FormIDs.
        //               [Row 100] REFR.XPWR (FO4:11473) — MUTAGEN 0.54.4 GAP (PlacedObject.xml omits XPWR).
        builder.ForRecord<IPlacedObjectGetter>(r => r
            .SortedArray(x => x.LinkedRooms)
            .SortedArray(x => x.LitWater));

        // [Row 102..105] REGN sorted containers (FO4:11815, 11881, 11887; Common:9502):
        //   [Row 102] RDAT Region Data Entries: SPLIT IN MUTAGEN into 6 typed properties
        //             (Objects, Weather, Map, Land, Grasses, Sounds) — inherently order-independent.
        //   [Row 103] RDGS Grasses: SK([0]) = Grass FormID.
        //   [Row 104] RDWT Weather Types: SK([0]) = Weather FormID.
        //   [Row 105] RDSA Sounds: SK([0]) = Sound FormID.
        builder.ForRecord<IRegionGrassesGetter>(r => r
            .SortedArray(x => x.Grasses, static (e, _) => FormatFormLink(e.Grass)));
        builder.ForRecord<IRegionWeatherGetter>(r => r
            .SortedArray(x => x.Weathers, static (e, _) => FormatFormLink(e.Weather)));
        builder.ForRecord<IRegionSoundsGetter>(r => r
            .SortedArray(x => x.Sounds, static (e, _) => FormatFormLink(e.Sound)));

        // [Row 106] KSSM RNAM Sounds (FO4:12331) — wbStructSK(RNAM, [0]) = ReverbClass (itU32).
        //           Note: KSSM.KNAM (Keywords) is UNSORTED (overridden in RegisterUnsortedArrayTraps).
        builder.ForRecord<ISoundKeywordMappingGetter>(r => r
            .SortedArray(x => x.Sounds, static (e, _) => FormatUInt32((uint)e.ReverbClass)));

        // [Row 107] LENS Lens Flare Sprites (FO4:12347) — wbRStructSK([0]) = case-insensitive LensFlareSpriteId.
        builder.ForRecord<ILensFlareGetter>(r => r
            .SortedArray(x => x.Sprites, static (e, _) => NormalizeUpper(e.LensFlareSpriteId)));

        // [Row 108] MSWP Material Substitutions (FO4:12380) — wbRStructSK([0]) = case-insensitive OriginalMaterial.
        builder.ForRecord<IMaterialSwapGetter>(r => r
            .SortedArray(x => x.Substitutions, static (e, _) => NormalizeUpper(e.OriginalMaterial)));

        // [Row 109..110] SCOL Parts (FO4:12584) & DATA Placements (Common:9557).
        //                Parts: wbRStructSK([0]) = ONAM Static FormID.
        //                Placements: full Placement struct (no SK; composes automatically with FloatAngle on Rotation).
        builder.ForRecord<IStaticCollectionGetter>(r => r
            .SortedArray(x => x.Parts, static (e, _) => FormatFormLink(e.Static)));
        builder.ForRecord<IStaticPartGetter>(r => r
            .SortedArray(x => x.Placements));

        // [Row 111] WTHR TNAM Sky Statics (FO4:13027) — primitive FormID.
        builder.ForRecord<IWeatherGetter>(r => r
            .SortedArray(x => x.SkyStatics));

        // [Row 114..115] LAND Layers (Common:9046) & VTXT Alpha Layer Data (Common:9077):
        //   [Row 114] Layers: wbStructSK(BTXT/ATXT, [1, 3]) = (Quadrant itU8, Layer itS16).
        //   [Row 115] VTXT (IAlphaLayerGetter.AlphaLayerData): ReadOnlyMemorySlice<byte>? in FO4 —
        //             delegated to Fallout4NormalizationAndWorkaroundRules via CustomKey (8-byte struct parse,
        //             ignore wbUnused(2), wbVTXTPosition sort, float Opacity normalization).
        builder.ForRecord<ILandscapeGetter>(r => r
            .SortedArray(x => x.Layers, FormatLandscapeLayerSortKey));
    }

    // =========================================================================
    // Part B.1.1 & B.1.2 — Explicit Unsorted Array Traps
    // =========================================================================

    private static void RegisterUnsortedArrayTraps(SemanticRuleRegistryBuilder builder)
    {
        // FLST.LNAM (wbDefinitionsFO4.pas:7514-7516, 1377-1395): wbFLSTLNAMIsSorted unconditionally returns False.
        builder.ForRecord<IFormListGetter>(r => r
            .UnsortedArray(x => x.Items));

        // REFR.XLKR (wbDefinitionsFO4.pas:11631): wbRArray (UNSORTED), asymmetric with ACHR & 8 APlacedTrap types!
        builder.ForRecord<IPlacedObjectGetter>(r => r
            .UnsortedArray(x => x.LinkedReferences));

        // KSSM.KNAM (wbDefinitionsFO4.pas:12330): wbRArray (UNSORTED), overriding IKeywordedGetter<IKeywordGetter>.Keywords!
        builder.ForRecord<ISoundKeywordMappingGetter>(r => r
            .UnsortedArray(x => x.Keywords));

        // OBTS.Keywords (wbDefinitionsFO4.pas:5444): wbArray (UNSORTED), overriding IKeywordedGetter<IKeywordGetter>.Keywords
        // across all 4 closed IObjectTemplateGetter<T> instantiations (ARMO, FURN, NPC_, WEAP)!
        builder.ForRecord<IObjectTemplateGetter<Armor.Property>>(r => r
            .UnsortedArray(x => x.Keywords));
        builder.ForRecord<IObjectTemplateGetter<Furniture.Property>>(r => r
            .UnsortedArray(x => x.Keywords));
        builder.ForRecord<IObjectTemplateGetter<Npc.Property>>(r => r
            .UnsortedArray(x => x.Keywords));
        builder.ForRecord<IObjectTemplateGetter<Weapon.Property>>(r => r
            .UnsortedArray(x => x.Keywords));

        // OMOD.DATA\Attach Parent Slots (wbDefinitionsFO4.pas:12456): wbArray (UNSORTED), unlike wbAPPR on ARMO/FURN/NPC_/RACE/WEAP.
        builder.ForRecord<IAObjectModificationGetter>(r => r
            .UnsortedArray(x => x.AttachParentSlots));
    }

    // =========================================================================
    // Part B.5 — Conflict Priorities (cpBenign, cpBenignIfAdded, cpOverride,
    //            cpTranslate, cpCritical, cpFormID, cpNormalIgnoreEmpty)
    // =========================================================================

    private static void RegisterConflictPriorityRules(SemanticRuleRegistryBuilder builder)
    {
        // B.5.1 — wbCleanDecide (wbConflict.pas:1728-1748): NAVM is the ONLY gmFO4 record type eligible
        // for removal on ctConflictBenign (even though FO4 NAVM has 0 active cpBenign fields under SimpleRecords=False).
        builder.ForRecord<INavigationMeshGetter>(r => r
            .AllowBenignConflictRemoval());

        // B.5.2 — ALL 10 Placed Reference Types XLRL cpBenignIfAdded (wbDefinitionsFO4.pas:11620, 4516, 3193):
        // REFR (IPlacedObjectGetter), ACHR (IPlacedNpcGetter), and all 8 trap/projectile types
        // PARW, PBAR, PBEA, PCON, PFLA, PGRE, PHZD, PMIS (via IAPlacedTrapGetter).
        builder.ForRecord<IPlacedObjectGetter>(r => r
            .BenignIfAdded(x => x.LocationReference));
        builder.ForRecord<IPlacedNpcGetter>(r => r
            .BenignIfAdded(x => x.LocationReference));
        builder.ForRecord<IAPlacedTrapGetter>(r => r
            .BenignIfAdded(x => x.LocationReference));

        // B.5.3 — cpBenign fields (preserved non-ITM on all non-NAVM records; never ignored for ITM):
        // Note: Computed subrecord counts (KSIZ, LLCT, CITC, SPCT, COCT, MPPC, QUST.VMAD.FragmentCount, OBTE,
        // OBTS/OMOD IncludeCount/PropertyCount, SMQN.QNAM, SNDR.ITMC, NPC_.PRKZ, NPC_.CS2H, INNR.VNAM, LENS.LFSP,
        // TERM.BSIZ/ISIZ, IDLC, ACHR.XWCN) and xEdit internal DIAL INOA/INOM are absent from Mutagen getters.
        // wbTexturedModel Bound Radius (Common:9583-9585) is Oblivion-only (IsOblivion) and inactive in gmFO4.

        // [B.5.3 #1] Object Bounds OBND (Common:9410-9417) — all 41 record types via IObjectBoundedOptionalGetter
        //            (covers all IObjectBoundedGetter types plus optional-only IHolotapeGetter, IBendableSplineGetter, IPackInGetter).
        builder.ForRecord<IObjectBoundedOptionalGetter>(r => r
            .Benign(x => x.ObjectBounds));

        // [B.5.3 #2] Model Texture/Material Info wbModelInfo (MODT/MO2T..MO5T/DMDT/NAM2/NAM5, Common:9256-9343, 9369):
        //            Base priority cpBenign (FormVersion >= 40); FormVersion < 38 Ignore/DontShow and 38..39 Normal
        //            predicates compose cleanly via IgnoreWhen / ConflictPriorityWhen in visibility module.
        builder.ForRecord<ISimpleModelGetter>(r => r
            .Benign(x => x.Data));
        builder.ForRecord<IAmmunitionGetter>(r => r
            .Benign(x => x.ModelInfo));
        builder.ForRecord<IBodyPartGetter>(r => r
            .Benign(x => x.TextureFilesHashes));
        builder.ForRecord<IDebrisModelGetter>(r => r
            .Benign(x => x.TextureFileHashes));
        builder.ForRecord<IMaterialTypeGetter>(r => r
            .Benign(x => x.ModelData));
        builder.ForRecord<IProjectileGetter>(r => r
            .Benign(x => x.TextureFilesHashes));

        // [B.5.3 #4] LAND.VNML Vertex Normals (Common:2406-2426, 9097-9103) — cpBenign when VHGT matches
        //            (preserved non-ITM on LAND whether cpBenign or cpNormal).
        builder.ForRecord<ILandscapeGetter>(r => r
            .Benign(x => x.VertexNormals));

        // [B.5.3 #5] WRLD.MHDT Max Height Data (Common:10197-10225) — cpBenign (preserved non-ITM on WRLD).
        builder.ForRecord<IWorldspaceGetter>(r => r
            .Benign(x => x.MaxHeight));

        // [B.5.3 #6] All 16 LCTN CK-computed reference arrays (FO4:7982-8103):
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

        // [B.5.3 #7] Linked-list Previous/Parent pointers:
        //            INFO.PNAM, CPTH.ANAM, IDLE.ANAM, SMBN/SMQN/SMEN SNAM (PreviousSibling).
        builder.ForRecord<IDialogResponsesGetter>(r => r
            .Benign(x => x.PreviousDialog));
        builder.ForRecord<ICameraPathGetter>(r => r
            .Benign(x => x.RelatedPaths));
        builder.ForRecord<IIdleAnimationGetter>(r => r
            .Benign(x => x.RelatedIdles));
        builder.ForRecord<IAStoryManagerNodeGetter>(r => r
            .Benign(x => x.PreviousSibling));

        // [B.5.3 #8] FLST.EDID (FO4:7512): cpBenign (case-insensitive string owned by visibility module).
        builder.ForRecord<IFormListGetter>(r => r
            .Benign(x => x.EditorID));

        // [B.5.3 #9] Raw-byte Velocity Count subrecords exposed in Mutagen (CELL.XWCN, REFR.XWCN; FO4:5989, 11506):
        builder.ForRecord<ICellGetter>(r => r
            .Benign(x => x.XWCN));
        builder.ForRecord<IPlacedObjectGetter>(r => r
            .Benign(x => x.XWCN));

        // B.5.4 — cpOverride, cpCritical, cpFormID, cpTranslate, & B.4.2 cpNormalIgnoreEmpty:
        // - wbEDID (FO4:3626, 143 record types): cpOverride on base IFallout4MajorRecordGetter;
        //   overridden by IGameSettingGetter (cpCritical) and IFormListGetter (cpBenign).
        builder.ForRecord<IFallout4MajorRecordGetter>(r => r
            .ConflictPriority(x => x.EditorID, SemanticConflictPriority.Override));

        // - GMST (FO4:6873; wbImplementation.pas:29157-29162):
        //   EDID is cpCritical + case-insensitive; UseEditorIdChaining resolves Record Header FormID (cpFormID)
        //   to cpBenign (non-ITM when FormID differs; ITM when FormID, EDID, and DATA match).
        builder.ForRecord<IGameSettingGetter>(r => r
            .UseEditorIdChaining(caseInsensitiveEditorId: true)
            .ConflictPriority(x => x.EditorID, SemanticConflictPriority.Critical));

        // - DFOB (FO4:12241-12245; wbImplementation.pas:29157-29162):
        //   dfIndexEditorID chains overrides by EditorID and resolves cpFormID to cpBenign (DifferentFormIdBenignPreserved),
        //   while retaining wbEDID (case-sensitive, cpOverride) from IFallout4MajorRecordGetter.
        builder.ForRecord<IDefaultObjectGetter>(r => r
            .UseEditorIdChaining(caseInsensitiveEditorId: false));

        // - DOBJ.DNAM (FO4:8557-8561): cpNormalIgnoreEmpty on the DNAM array and Use/Object fields
        //   (omission in override is ctIgnored; addition or value change prevents ITM).
        builder.ForRecord<IDefaultObjectManagerGetter>(r => r
            .IgnoreWhenEmpty(x => x.Objects));
        builder.ForRecord<IDefaultObjectUseGetter>(r => r
            .IgnoreWhenEmpty(x => x.Use)
            .IgnoreWhenEmpty(x => x.Object));

        // - cpTranslate (all wbLString/wbLStringKC fields + PERK.EPFD{6}, QUST.NNAM, TES4.CNAM/SNAM):
        //   identical to cpNormal under QAC (TranslationMode = False); no priority override required.
    }

    // =========================================================================
    // Custom Sort Key Helpers (matching TES5Edit wbStructSK / wbRStructExSK)
    // =========================================================================

    private static string FormatObjectPropertySortKey(IObjectPropertyGetter entry, SemanticEvaluationContext _)
        => FormatFormLink(entry.ActorValue);

    private static string FormatContainerEntrySortKey(IContainerEntryGetter entry, SemanticEvaluationContext _)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{FormatFormLink(entry.Item.Item)}|{FormatSignedInt32(entry.Item.Count)}|{FormatExtraData(entry.Data)}");

    private static string FormatLeveledItemEntrySortKey(ILeveledItemEntryGetter entry, SemanticEvaluationContext _)
        => entry.Data is { } d
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatUInt16(unchecked((ushort)d.Level))}|{FormatFormLink(d.Reference)}|{FormatUInt16(unchecked((ushort)d.Count))}|{FormatExtraData(entry.ExtraData)}")
            : FormatExtraData(entry.ExtraData);

    private static string FormatLeveledNpcEntrySortKey(ILeveledNpcEntryGetter entry, SemanticEvaluationContext _)
        => entry.Data is { } d
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatUInt16(unchecked((ushort)d.Level))}|{FormatFormLink(d.Reference)}|{FormatUInt16(unchecked((ushort)d.Count))}|{FormatExtraData(entry.ExtraData)}")
            : FormatExtraData(entry.ExtraData);

    private static string FormatLandscapeLayerSortKey(IBaseLayerGetter layer, SemanticEvaluationContext _)
        => layer.Header is { } h
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatByte((byte)h.Quadrant)}|{FormatSignedInt16(unchecked((short)h.LayerNumber))}")
            : string.Empty;

    private static string FormatPerkEffectSortKey(IAPerkEffectGetter effect, SemanticEvaluationContext _)
    {
        // wbDefinitionsFO4.pas:7544-7578:
        // wbRStructSK([0, 1]) -> PRKE wbStructSK([1, 2, 0]) = (Rank, Priority, Type) + DATA SK([0, 1]).
        return effect switch
        {
            IPerkQuestEffectGetter q => string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatByte(effect.Rank)}|{FormatByte(effect.Priority)}|00|{FormatFormLink(q.Quest)}|{FormatUInt16(q.Stage)}"),

            IPerkAbilityEffectGetter a => string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatByte(effect.Rank)}|{FormatByte(effect.Priority)}|01|{FormatFormLink(a.Ability)}"),

            IAPerkEntryPointEffectGetter ep => string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatByte(effect.Rank)}|{FormatByte(effect.Priority)}|02|{FormatByte((byte)ep.EntryPoint)}|{FormatByte(GetPerkEntryPointFunctionCode(ep))}"),

            _ => string.Create(
                CultureInfo.InvariantCulture,
                $"{FormatByte(effect.Rank)}|{FormatByte(effect.Priority)}|{effect.GetType().Name}")
        };
    }

    private static byte GetPerkEntryPointFunctionCode(IAPerkEntryPointEffectGetter ep)
        => ep switch
        {
            IPerkEntryPointModifyValueGetter mv => mv.Modification switch
            {
                PerkEntryPointModifyValue.ModificationType.Set => 1,
                PerkEntryPointModifyValue.ModificationType.Add => 2,
                PerkEntryPointModifyValue.ModificationType.Multiply => 3,
                _ => (byte)mv.Modification
            },
            IPerkEntryPointModifyValuesGetter mvs => mvs.Modification switch
            {
                PerkEntryPointModifyValue.ModificationType.Set => 1,
                PerkEntryPointModifyValue.ModificationType.Add => 2,
                PerkEntryPointModifyValue.ModificationType.Multiply => 3,
                _ => (byte)mvs.Modification
            },
            IPerkEntryPointAddRangeToValueGetter => 4,
            IPerkEntryPointModifyActorValueGetter mav => mav.Modification switch
            {
                PerkEntryPointModifyActorValue.ModificationType.AddAVMult => 5,
                PerkEntryPointModifyActorValue.ModificationType.SetToAVMult => 12,
                PerkEntryPointModifyActorValue.ModificationType.MultiplyAVMult => 13,
                PerkEntryPointModifyActorValue.ModificationType.MultiplyOnePlusAVMult => 14,
                _ => (byte)mav.Modification
            },
            IPerkEntryPointAbsoluteValueGetter av => av.Negative ? (byte)7 : (byte)6,
            IPerkEntryPointAddLeveledItemGetter => 8,
            IPerkEntryPointAddActivateChoiceGetter => 9,
            IPerkEntryPointSelectSpellGetter => 10,
            IPerkEntryPointSelectTextGetter => 11,
            IPerkEntryPointSetTextGetter => 15,
            _ => 0
        };

    private static string? FormatGenderedBoneDataSortKey(IGenderedItemGetter<IReadOnlyList<IBoneGetter>?>? boneData)
    {
        if (boneData is null)
        {
            return null;
        }

        var maleKey = FormatSortedBoneListKey(boneData.Male);
        var femaleKey = FormatSortedBoneListKey(boneData.Female);
        if (maleKey is null && femaleKey is null)
        {
            return null;
        }

        return string.Create(CultureInfo.InvariantCulture, $"M:[{maleKey ?? "null"}]|F:[{femaleKey ?? "null"}]");
    }

    private static string? FormatSortedBoneListKey(IReadOnlyList<IBoneGetter>? bones)
    {
        if (bones is null)
        {
            return null;
        }

        if (bones.Count == 0)
        {
            return string.Empty;
        }

        // Stable sort by BSMB Bone Name (CI wbString), preserving relative order of duplicate names
        // matching xEdit wbRArrayS + wbRStructSK([0]) with DupCounter <0000>, <0001>.
        var ordered = bones
            .Select((bone, index) => (SortKey: NormalizeUpper(bone.Name), Bone: bone, Index: index))
            .OrderBy(static x => x.SortKey, StringComparer.Ordinal)
            .ThenBy(static x => x.Index);

        var sb = new StringBuilder(bones.Count * 48);
        var first = true;
        foreach (var item in ordered)
        {
            if (!first)
            {
                sb.Append(';');
            }

            first = false;
            sb.Append(item.SortKey);
            sb.Append('|');
            var values = item.Bone.Values;
            if (values is null)
            {
                sb.Append("null");
            }
            else
            {
                sb.Append(FormatInt32Hex(values.Count));
                for (var i = 0; i < values.Count; i++)
                {
                    sb.Append(',');
                    sb.Append(SemanticValueNormalizers.NormalizeFloatKey(values[i], SemanticFloatRule.Default));
                }
            }

            if (item.Bone.BMMP is { } bmmp)
            {
                sb.Append("|BMMP:");
                sb.Append(Convert.ToHexString(bmmp.Span));
            }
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
