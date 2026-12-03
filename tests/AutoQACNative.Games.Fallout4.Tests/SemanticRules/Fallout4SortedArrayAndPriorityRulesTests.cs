using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Games.Fallout4.SemanticRules;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Records;
using Noggog;
using Shouldly;
using Xunit;

namespace AutoQACNative.Games.Fallout4.Tests.SemanticRules;

public sealed class Fallout4SortedArrayAndPriorityRulesTests
{
    private static readonly ModKey Fallout4Esm = ModKey.FromNameAndExtension("Fallout4.esm");
    private static readonly ModKey PatchA = ModKey.FromNameAndExtension("PatchA.esp");
    private static readonly ModKey TargetEsp = ModKey.FromNameAndExtension("Target.esp");

    private static ISemanticRuleRegistry BuildRegistry()
    {
        var builder = new SemanticRuleRegistryBuilder();
        Fallout4SortedArrayAndPriorityRules.Register(builder);
        return builder.Build();
    }

    private static CompiledSemanticItmComparator CreateComparator()
        => new(BuildRegistry());

    private static SemanticItmEvaluationResult EvaluateTwoMod(
        IMajorRecordGetter master,
        IMajorRecordGetter target)
    {
        var comparator = CreateComparator();
        return comparator.Evaluate(
            new SemanticChainEntry(target, TargetEsp),
            [new SemanticChainEntry(master, Fallout4Esm)]);
    }

    private static SemanticItmEvaluationResult EvaluateThreeMod(
        IMajorRecordGetter origin,
        IMajorRecordGetter intermediate,
        IMajorRecordGetter target)
    {
        var comparator = CreateComparator();
        return comparator.Evaluate(
            new SemanticChainEntry(target, TargetEsp),
            [
                new SemanticChainEntry(origin, Fallout4Esm),
                new SemanticChainEntry(intermediate, PatchA)
            ]);
    }

    // -------------------------------------------------------------------------
    // 1. Registry build & exhaustive B.1 metadata invariants
    // -------------------------------------------------------------------------

    [Fact]
    public void Register_BuildsCleanlyWithZeroRuleConflicts()
    {
        var registry = BuildRegistry();
        registry.ShouldNotBeNull();
    }

    [Fact]
    public void Register_AuditedSortedAndUnsortedArrayMetadata_MatchesCatalog()
    {
        var registry = BuildRegistry();

        // Explicit unsorted array traps (FLST.LNAM, REFR.XLKR, KSSM.KNAM, 4x OBTS.Keywords, OMOD.AttachParentSlots)
        registry.GetPropertyRule(typeof(IFormListGetter), nameof(IFormListGetter.Items))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Unsorted);
        registry.GetPropertyRule(typeof(IPlacedObjectGetter), nameof(IPlacedObjectGetter.LinkedReferences))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Unsorted);
        registry.GetPropertyRule(typeof(ISoundKeywordMappingGetter), nameof(ISoundKeywordMappingGetter.Keywords))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Unsorted);
        registry.GetPropertyRule(typeof(IObjectTemplateGetter<Armor.Property>), nameof(IObjectTemplateGetter<Armor.Property>.Keywords))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Unsorted);
        registry.GetPropertyRule(typeof(IObjectTemplateGetter<Furniture.Property>), nameof(IObjectTemplateGetter<Furniture.Property>.Keywords))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Unsorted);
        registry.GetPropertyRule(typeof(IObjectTemplateGetter<Npc.Property>), nameof(IObjectTemplateGetter<Npc.Property>.Keywords))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Unsorted);
        registry.GetPropertyRule(typeof(IObjectTemplateGetter<Weapon.Property>), nameof(IObjectTemplateGetter<Weapon.Property>.Keywords))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Unsorted);
        registry.GetPropertyRule(typeof(IWeaponModificationGetter), nameof(IAObjectModificationGetter.AttachParentSlots))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Unsorted);

        // Asymmetric XLKR sorted on ACHR and all 8 APlacedTrap types
        registry.GetPropertyRule(typeof(IPlacedNpcGetter), nameof(IPlacedNpcGetter.LinkedReferences))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Sorted);
        registry.GetPropertyRule(typeof(IPlacedArrowGetter), nameof(IAPlacedTrapGetter.LinkedReferences))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Sorted);
        registry.GetPropertyRule(typeof(IPlacedTrapGetter), nameof(IAPlacedTrapGetter.LinkedReferences))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Sorted);

        // Shared wbKeywords covers all 27 sorted keyworded types
        Type[] all27SortedKeywordTypes =
        [
            typeof(IActivatorGetter), typeof(IIngestibleGetter), typeof(IAmmunitionGetter), typeof(IArmorGetter),
            typeof(IArtObjectGetter), typeof(IBookGetter), typeof(IContainerGetter), typeof(IDoorGetter),
            typeof(IFloraGetter), typeof(IFurnitureGetter), typeof(IIdleMarkerGetter), typeof(IIngredientGetter),
            typeof(IInstanceNamingRuleGetter), typeof(IKeyGetter), typeof(ILocationGetter), typeof(ILightGetter),
            typeof(IMagicEffectGetter), typeof(IMiscItemGetter), typeof(IMovableStaticGetter), typeof(INpcGetter),
            typeof(IQuestReferenceAliasGetter), typeof(IRaceGetter), typeof(ISceneGetter), typeof(ISpellGetter),
            typeof(ITalkingActivatorGetter), typeof(ITerminalGetter), typeof(IWeaponGetter)
        ];
        foreach (var kwType in all27SortedKeywordTypes)
        {
            registry.GetPropertyRule(kwType, nameof(IKeywordedGetter<IKeywordGetter>.Keywords))
                .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Sorted, $"Expected {kwType.Name}.Keywords to be Sorted");
        }

        // ARMA BoneData uses CustomKey for sorted gendered bone lists
        registry.GetPropertyRule(typeof(IArmorAddonGetter), nameof(IArmorAddonGetter.BoneData))
            .CustomKeyExtractor.ShouldNotBeNull();

        // Exhaustive check across all registered B.1 SortedArray properties
        (Type Type, string Prop)[] expectedSorted =
        [
            (typeof(IAVirtualMachineAdapterGetter), nameof(IAVirtualMachineAdapterGetter.Scripts)),
            (typeof(IScriptEntryGetter), nameof(IScriptEntryGetter.Properties)),
            (typeof(IScriptStructPropertyGetter), nameof(IScriptStructPropertyGetter.Members)),
            (typeof(IScriptEntryStructsGetter), nameof(IScriptEntryStructsGetter.Members)),
            (typeof(IPerkScriptFragmentsGetter), nameof(IPerkScriptFragmentsGetter.Fragments)),
            (typeof(IScriptFragmentsIndexedGetter), nameof(IScriptFragmentsIndexedGetter.Fragments)),
            (typeof(IQuestAdapterGetter), nameof(IQuestAdapterGetter.Fragments)),
            (typeof(IQuestAdapterGetter), nameof(IQuestAdapterGetter.Aliases)),
            (typeof(IQuestFragmentAliasGetter), nameof(IQuestFragmentAliasGetter.Scripts)),
            (typeof(ISceneScriptFragmentsGetter), nameof(ISceneScriptFragmentsGetter.PhaseFragments)),
            (typeof(IDestructibleGetter), nameof(IDestructibleGetter.Resistances)),
            (typeof(INavmeshGeometryGetter), nameof(INavmeshGeometryGetter.DoorTriangles)),
            (typeof(IAPlacedTrapGetter), nameof(IAPlacedTrapGetter.Reflections)),
            (typeof(IAPlacedTrapGetter), nameof(IAPlacedTrapGetter.LinkedReferences)),
            (typeof(IActivateParentsGetter), nameof(IActivateParentsGetter.Parents)),
            (typeof(INpcGetter), nameof(INpcGetter.ActorEffect)),
            (typeof(IRaceGetter), nameof(IRaceGetter.ActorEffect)),
            (typeof(IContainerGetter), nameof(IContainerGetter.Items)),
            (typeof(IFurnitureGetter), nameof(IFurnitureGetter.Items)),
            (typeof(INpcGetter), nameof(INpcGetter.Items)),
            (typeof(IQuestReferenceAliasGetter), nameof(IQuestReferenceAliasGetter.Items)),
            (typeof(IPlacedNpcGetter), nameof(IPlacedNpcGetter.LinkedReferences)),
            (typeof(IActivatorGetter), nameof(IActivatorGetter.Properties)),
            (typeof(IClassGetter), nameof(IClassGetter.Properties)),
            (typeof(IContainerGetter), nameof(IContainerGetter.Properties)),
            (typeof(IFloraGetter), nameof(IFloraGetter.Properties)),
            (typeof(IFurnitureGetter), nameof(IFurnitureGetter.Properties)),
            (typeof(ILightGetter), nameof(ILightGetter.Properties)),
            (typeof(IMovableStaticGetter), nameof(IMovableStaticGetter.Properties)),
            (typeof(INpcGetter), nameof(INpcGetter.Properties)),
            (typeof(IRaceGetter), nameof(IRaceGetter.Properties)),
            (typeof(IStaticGetter), nameof(IStaticGetter.Properties)),
            (typeof(ITerminalGetter), nameof(ITerminalGetter.Properties)),
            (typeof(IArmorGetter), nameof(IArmorGetter.AttachParentSlots)),
            (typeof(IFurnitureGetter), nameof(IFurnitureGetter.AttachParentSlots)),
            (typeof(INpcGetter), nameof(INpcGetter.AttachParentSlots)),
            (typeof(IRaceGetter), nameof(IRaceGetter.AttachParentSlots)),
            (typeof(IWeaponGetter), nameof(IWeaponGetter.AttachParentSlots)),
            (typeof(IObjectTemplateGetter<Armor.Property>), nameof(IObjectTemplateGetter<Armor.Property>.Properties)),
            (typeof(IObjectTemplateGetter<Furniture.Property>), nameof(IObjectTemplateGetter<Furniture.Property>.Properties)),
            (typeof(IObjectTemplateGetter<Npc.Property>), nameof(IObjectTemplateGetter<Npc.Property>.Properties)),
            (typeof(IObjectTemplateGetter<Weapon.Property>), nameof(IObjectTemplateGetter<Weapon.Property>.Properties)),
            (typeof(IArmorModificationGetter), nameof(IArmorModificationGetter.Properties)),
            (typeof(INpcModificationGetter), nameof(INpcModificationGetter.Properties)),
            (typeof(IWeaponModificationGetter), nameof(IWeaponModificationGetter.Properties)),
            (typeof(IObjectModificationGetter), nameof(IObjectModificationGetter.Properties)),
            (typeof(IUnknownObjectModificationGetter), nameof(IUnknownObjectModificationGetter.Properties)),
            (typeof(IIngestibleGetter), nameof(IIngestibleGetter.Effects)),
            (typeof(IObjectEffectGetter), nameof(IObjectEffectGetter.Effects)),
            (typeof(IIngredientGetter), nameof(IIngredientGetter.Effects)),
            (typeof(ISpellGetter), nameof(ISpellGetter.Effects)),
            (typeof(IArmorAddonGetter), nameof(IArmorAddonGetter.AdditionalRaces)),
            (typeof(ICellGetter), nameof(ICellGetter.Regions)),
            (typeof(ICellGetter), nameof(ICellGetter.PhysicsReferences)),
            (typeof(ICellGetter), nameof(ICellGetter.CombinedMeshes)),
            (typeof(ICellGetter), nameof(ICellGetter.CombinedMeshReferences)),
            (typeof(IClimateGetter), nameof(IClimateGetter.Weathers)),
            (typeof(IFactionGetter), nameof(IFactionGetter.Ranks)),
            (typeof(IFactionGetter), nameof(IFactionGetter.Relations)),
            (typeof(IHeadPartGetter), nameof(IHeadPartGetter.ExtraParts)),
            (typeof(INavigationMeshGetter), nameof(INavigationMeshGetter.PreCutMapEntries)),
            (typeof(IPreCutMapEntryGetter), nameof(IPreCutMapEntryGetter.Triangles)),
            (typeof(INavigationMeshInfoMapGetter), nameof(INavigationMeshInfoMapGetter.MapInfos)),
            (typeof(INavigationMapInfoGetter), nameof(INavigationMapInfoGetter.MergedTo)),
            (typeof(INavigationMapInfoGetter), nameof(INavigationMapInfoGetter.PreferredMerges)),
            (typeof(INavigationMapInfoGetter), nameof(INavigationMapInfoGetter.LinkedDoors)),
            (typeof(IPreferredPathingGetter), nameof(IPreferredPathingGetter.NavmeshTree)),
            (typeof(IPerkGetter), nameof(IPerkGetter.Effects)),
            (typeof(IAPerkEffectGetter), nameof(IAPerkEffectGetter.Conditions)),
            (typeof(IBodyPartDataGetter), nameof(IBodyPartDataGetter.Parts)),
            (typeof(IImpactDataSetGetter), nameof(IImpactDataSetGetter.Impacts)),
            (typeof(ILocationGetter), nameof(ILocationGetter.PersistentActorReferencesAdded)),
            (typeof(ILocationGetter), nameof(ILocationGetter.PersistentActorReferencesStatic)),
            (typeof(ILocationGetter), nameof(ILocationGetter.PersistentActorReferencesRemoved)),
            (typeof(ILocationGetter), nameof(ILocationGetter.UniqueActorReferencesAdded)),
            (typeof(ILocationGetter), nameof(ILocationGetter.UniqueActorReferencesStatic)),
            (typeof(ILocationGetter), nameof(ILocationGetter.UniqueActorReferencesRemoved)),
            (typeof(ILocationGetter), nameof(ILocationGetter.LocationRefTypeReferencesAdded)),
            (typeof(ILocationGetter), nameof(ILocationGetter.LocationRefTypeReferencesStatic)),
            (typeof(ILocationGetter), nameof(ILocationGetter.LocationRefTypeReferencesRemoved)),
            (typeof(ILocationGetter), nameof(ILocationGetter.WorldspaceCellsAdded)),
            (typeof(ILocationGetter), nameof(ILocationGetter.WorldspaceCellsStatic)),
            (typeof(ILocationGetter), nameof(ILocationGetter.WorldspaceCellsRemoved)),
            (typeof(ILocationCoordinateGetter), nameof(ILocationCoordinateGetter.Coordinates)),
            (typeof(ILocationGetter), nameof(ILocationGetter.InitiallyDisabledReferencesAdded)),
            (typeof(ILocationGetter), nameof(ILocationGetter.InitiallyDisabledReferencesStatic)),
            (typeof(ILocationGetter), nameof(ILocationGetter.EnableParentReferencesAdded)),
            (typeof(ILocationGetter), nameof(ILocationGetter.EnableParentReferencesStatic)),
            (typeof(IDefaultObjectManagerGetter), nameof(IDefaultObjectManagerGetter.Objects)),
            (typeof(IOutfitGetter), nameof(IOutfitGetter.Items)),
            (typeof(ISoundDescriptorGetter), nameof(ISoundDescriptorGetter.RatesOfFire)),
            (typeof(ICollisionLayerGetter), nameof(ICollisionLayerGetter.CollidesWith)),
            (typeof(ILeveledItemGetter), nameof(ILeveledItemGetter.FilterKeywordChances)),
            (typeof(ILeveledItemGetter), nameof(ILeveledItemGetter.Entries)),
            (typeof(ILeveledNpcGetter), nameof(ILeveledNpcGetter.FilterKeywordChances)),
            (typeof(ILeveledNpcGetter), nameof(ILeveledNpcGetter.Entries)),
            (typeof(IMagicEffectGetter), nameof(IMagicEffectGetter.CounterEffects)),
            (typeof(IMagicEffectGetter), nameof(IMagicEffectGetter.Sounds)),
            (typeof(IMiscItemGetter), nameof(IMiscItemGetter.Components)),
            (typeof(IConstructibleObjectGetter), nameof(IConstructibleObjectGetter.Components)),
            (typeof(IConstructibleObjectGetter), nameof(IConstructibleObjectGetter.Categories)),
            (typeof(INpcGetter), nameof(INpcGetter.Factions)),
            (typeof(INpcGetter), nameof(INpcGetter.Attacks)),
            (typeof(INpcGetter), nameof(INpcGetter.Perks)),
            (typeof(INpcGetter), nameof(INpcGetter.HeadParts)),
            (typeof(INpcGetter), nameof(INpcGetter.FaceTintingLayers)),
            (typeof(INpcGetter), nameof(INpcGetter.FaceMorphs)),
            (typeof(INpcGetter), nameof(INpcGetter.Sounds)),
            (typeof(IQuestGetter), nameof(IQuestGetter.Stages)),
            (typeof(IQuestReferenceAliasGetter), nameof(IQuestReferenceAliasGetter.Spells)),
            (typeof(IQuestReferenceAliasGetter), nameof(IQuestReferenceAliasGetter.Factions)),
            (typeof(IRaceGetter), nameof(IRaceGetter.MovementTypeNames)),
            (typeof(IRaceGetter), nameof(IRaceGetter.Attacks)),
            (typeof(IRaceGetter), nameof(IRaceGetter.MovementDataOverrides)),
            (typeof(IHeadDataGetter), nameof(IHeadDataGetter.HeadParts)),
            (typeof(IHeadDataGetter), nameof(IHeadDataGetter.FaceDetails)),
            (typeof(IPlacedObjectGetter), nameof(IPlacedObjectGetter.LinkedRooms)),
            (typeof(IPlacedObjectGetter), nameof(IPlacedObjectGetter.LitWater)),
            (typeof(IRegionGrassesGetter), nameof(IRegionGrassesGetter.Grasses)),
            (typeof(IRegionWeatherGetter), nameof(IRegionWeatherGetter.Weathers)),
            (typeof(IRegionSoundsGetter), nameof(IRegionSoundsGetter.Sounds)),
            (typeof(ISoundKeywordMappingGetter), nameof(ISoundKeywordMappingGetter.Sounds)),
            (typeof(ILensFlareGetter), nameof(ILensFlareGetter.Sprites)),
            (typeof(IMaterialSwapGetter), nameof(IMaterialSwapGetter.Substitutions)),
            (typeof(IStaticCollectionGetter), nameof(IStaticCollectionGetter.Parts)),
            (typeof(IStaticPartGetter), nameof(IStaticPartGetter.Placements)),
            (typeof(IWeatherGetter), nameof(IWeatherGetter.SkyStatics)),
            (typeof(IArmorGetter), nameof(IArmorGetter.Resistances)),
            (typeof(IWeaponGetter), nameof(IWeaponGetter.DamageTypes)),
            (typeof(ILandscapeGetter), nameof(ILandscapeGetter.Layers)),
        ];

        foreach (var (type, prop) in expectedSorted)
        {
            registry.GetPropertyRule(type, prop)
                .ArrayOrdering
                .ShouldBe(SemanticArrayOrdering.Sorted, $"Expected {type.Name}.{prop} to be Sorted");
        }
    }

    // -------------------------------------------------------------------------
    // 2. B.1 Explicit Negative Tests — Unsorted Array Traps Stay Order-Sensitive
    //    (FLST.LNAM, REFR.XLKR, KSSM.KNAM, OBTS.Keywords, OMOD.AttachParentSlots,
    //     QUST.Objectives, RACE.HeadData.RacePresets/AvailableHairColors)
    // -------------------------------------------------------------------------

    [Fact]
    public void FormList_Items_Reordered_IsNotItm()
    {
        var fk = new FormKey(Fallout4Esm, 0x000100);
        var a = new FormKey(Fallout4Esm, 0x000200);
        var b = new FormKey(Fallout4Esm, 0x000201);

        var master = new FormList(fk, Fallout4Release.Fallout4) { EditorID = "TestList" };
        master.Items.Add(a.ToLink<IFallout4MajorRecordGetter>());
        master.Items.Add(b.ToLink<IFallout4MajorRecordGetter>());

        var target = new FormList(fk, Fallout4Release.Fallout4) { EditorID = "TestList" };
        target.Items.Add(b.ToLink<IFallout4MajorRecordGetter>());
        target.Items.Add(a.ToLink<IFallout4MajorRecordGetter>());

        EvaluateTwoMod(master, target).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void PlacedObject_LinkedReferences_Reordered_IsNotItm()
    {
        var fk = new FormKey(Fallout4Esm, 0x000101);
        var kwA = new FormKey(Fallout4Esm, 0x000300);
        var kwB = new FormKey(Fallout4Esm, 0x000301);
        var refA = new FormKey(Fallout4Esm, 0x000310);
        var refB = new FormKey(Fallout4Esm, 0x000311);

        var master = new PlacedObject(fk, Fallout4Release.Fallout4);
        master.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwA.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refA.ToLink<IPlacedGetter>() });
        master.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwB.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refB.ToLink<IPlacedGetter>() });

        var target = new PlacedObject(fk, Fallout4Release.Fallout4);
        target.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwB.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refB.ToLink<IPlacedGetter>() });
        target.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwA.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refA.ToLink<IPlacedGetter>() });

        EvaluateTwoMod(master, target).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void SoundKeywordMapping_Keywords_Reordered_IsNotItm_WhileSounds_Reordered_IsItm()
    {
        var fk = new FormKey(Fallout4Esm, 0x000102);
        var kwA = new FormKey(Fallout4Esm, 0x000320);
        var kwB = new FormKey(Fallout4Esm, 0x000321);
        var sndA = new FormKey(Fallout4Esm, 0x000322);
        var sndB = new FormKey(Fallout4Esm, 0x000323);

        // KSSM.KNAM (Keywords) is UNSORTED despite implementing IKeywordedGetter<IKeywordGetter>
        var masterKw = new SoundKeywordMapping(fk, Fallout4Release.Fallout4)
        {
            EditorID = "TestKssm",
            Keywords = [kwA.ToLink<IKeywordGetter>(), kwB.ToLink<IKeywordGetter>()]
        };
        var targetKwReordered = new SoundKeywordMapping(fk, Fallout4Release.Fallout4)
        {
            EditorID = "TestKssm",
            Keywords = [kwB.ToLink<IKeywordGetter>(), kwA.ToLink<IKeywordGetter>()]
        };
        EvaluateTwoMod(masterKw, targetKwReordered).IsItm.ShouldBeFalse();

        // KSSM.RNAM (Sounds) IS SORTED by ReverbClass
        var masterSnd = new SoundKeywordMapping(fk, Fallout4Release.Fallout4)
        {
            EditorID = "TestKssm",
            Sounds =
            [
                new MappingSound { ReverbClass = ReverbClass.Default, Descriptor = sndA.ToLink<ISoundDescriptorGetter>() },
                new MappingSound { ReverbClass = ReverbClass.ClassA, Descriptor = sndB.ToLink<ISoundDescriptorGetter>() }
            ]
        };
        var targetSndReordered = new SoundKeywordMapping(fk, Fallout4Release.Fallout4)
        {
            EditorID = "TestKssm",
            Sounds =
            [
                new MappingSound { ReverbClass = ReverbClass.ClassA, Descriptor = sndB.ToLink<ISoundDescriptorGetter>() },
                new MappingSound { ReverbClass = ReverbClass.Default, Descriptor = sndA.ToLink<ISoundDescriptorGetter>() }
            ]
        };
        EvaluateTwoMod(masterSnd, targetSndReordered).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void ObjectTemplate_Keywords_Reordered_IsNotItm_AcrossAllFourTypes_WhileProperties_IsItm()
    {
        var kwA = new FormKey(Fallout4Esm, 0x000330);
        var kwB = new FormKey(Fallout4Esm, 0x000331);

        // 1. Armor ObjectTemplate.Keywords UNSORTED vs Properties SORTED
        var armoFk = new FormKey(Fallout4Esm, 0x000340);
        var masterArmo = new Armor(armoFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestArmo",
            ObjectTemplates =
            [
                new ObjectTemplate<Armor.Property>
                {
                    Keywords = [kwA.ToLink<IKeywordGetter>(), kwB.ToLink<IKeywordGetter>()]
                }
            ]
        };
        var targetArmoKwReordered = new Armor(armoFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestArmo",
            ObjectTemplates =
            [
                new ObjectTemplate<Armor.Property>
                {
                    Keywords = [kwB.ToLink<IKeywordGetter>(), kwA.ToLink<IKeywordGetter>()]
                }
            ]
        };
        EvaluateTwoMod(masterArmo, targetArmoKwReordered).IsItm.ShouldBeFalse();

        // 2. Furniture ObjectTemplate.Keywords UNSORTED
        var furnFk = new FormKey(Fallout4Esm, 0x000341);
        var masterFurn = new Furniture(furnFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestFurn",
            ObjectTemplates =
            [
                new ObjectTemplate<Furniture.Property>
                {
                    Keywords = [kwA.ToLink<IKeywordGetter>(), kwB.ToLink<IKeywordGetter>()]
                }
            ]
        };
        var targetFurnKwReordered = new Furniture(furnFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestFurn",
            ObjectTemplates =
            [
                new ObjectTemplate<Furniture.Property>
                {
                    Keywords = [kwB.ToLink<IKeywordGetter>(), kwA.ToLink<IKeywordGetter>()]
                }
            ]
        };
        EvaluateTwoMod(masterFurn, targetFurnKwReordered).IsItm.ShouldBeFalse();

        // 3. Npc ObjectTemplate.Keywords UNSORTED
        var npcFk = new FormKey(Fallout4Esm, 0x000342);
        var masterNpc = new Npc(npcFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestNpcObts",
            ObjectTemplates =
            [
                new ObjectTemplate<Npc.Property>
                {
                    Keywords = [kwA.ToLink<IKeywordGetter>(), kwB.ToLink<IKeywordGetter>()]
                }
            ]
        };
        var targetNpcKwReordered = new Npc(npcFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestNpcObts",
            ObjectTemplates =
            [
                new ObjectTemplate<Npc.Property>
                {
                    Keywords = [kwB.ToLink<IKeywordGetter>(), kwA.ToLink<IKeywordGetter>()]
                }
            ]
        };
        EvaluateTwoMod(masterNpc, targetNpcKwReordered).IsItm.ShouldBeFalse();

        // 4. Weapon ObjectTemplate.Keywords UNSORTED, while ObjectTemplate.Properties IS SORTED
        var weapFk = new FormKey(Fallout4Esm, 0x000343);
        var masterWeapKw = new Weapon(weapFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestWeapObts",
            ObjectTemplates =
            [
                new ObjectTemplate<Weapon.Property>
                {
                    Keywords = [kwA.ToLink<IKeywordGetter>(), kwB.ToLink<IKeywordGetter>()]
                }
            ]
        };
        var targetWeapKw = new Weapon(weapFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestWeapObts",
            ObjectTemplates =
            [
                new ObjectTemplate<Weapon.Property>
                {
                    Keywords = [kwB.ToLink<IKeywordGetter>(), kwA.ToLink<IKeywordGetter>()]
                }
            ]
        };
        EvaluateTwoMod(masterWeapKw, targetWeapKw).IsItm.ShouldBeFalse();

        var masterWeapProps = new Weapon(weapFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestWeapObts",
            ObjectTemplates =
            [
                new ObjectTemplate<Weapon.Property>
                {
                    Properties =
                    [
                        new ObjectModFloatProperty<Weapon.Property> { Property = Weapon.Property.Speed, Value = 1.25f },
                        new ObjectModFloatProperty<Weapon.Property> { Property = Weapon.Property.Weight, Value = 3.5f }
                    ]
                }
            ]
        };
        var targetWeapProps = new Weapon(weapFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestWeapObts",
            ObjectTemplates =
            [
                new ObjectTemplate<Weapon.Property>
                {
                    Properties =
                    [
                        new ObjectModFloatProperty<Weapon.Property> { Property = Weapon.Property.Weight, Value = 3.5f },
                        new ObjectModFloatProperty<Weapon.Property> { Property = Weapon.Property.Speed, Value = 1.25f }
                    ]
                }
            ]
        };
        EvaluateTwoMod(masterWeapProps, targetWeapProps).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void ObjectModification_AttachParentSlots_IsUnsorted_WhileProperties_IsSorted()
    {
        var fk = new FormKey(Fallout4Esm, 0x000350);
        var slotA = new FormKey(Fallout4Esm, 0x000351);
        var slotB = new FormKey(Fallout4Esm, 0x000352);

        // OMOD.DATA\Attach Parent Slots is UNSORTED (unlike wbAPPR on WEAP/ARMO)
        var masterSlots = new WeaponModification(fk, Fallout4Release.Fallout4)
        {
            EditorID = "TestOmod",
            AttachParentSlots = [slotA.ToLink<IKeywordGetter>(), slotB.ToLink<IKeywordGetter>()]
        };
        var targetSlots = new WeaponModification(fk, Fallout4Release.Fallout4)
        {
            EditorID = "TestOmod",
            AttachParentSlots = [slotB.ToLink<IKeywordGetter>(), slotA.ToLink<IKeywordGetter>()]
        };
        EvaluateTwoMod(masterSlots, targetSlots).IsItm.ShouldBeFalse();

        // OMOD.DATA\Properties IS SORTED by Property enum (u16)
        var masterProps = new WeaponModification(fk, Fallout4Release.Fallout4)
        {
            EditorID = "TestOmod",
            Properties =
            [
                new ObjectModIntProperty<Weapon.Property> { Property = Weapon.Property.Value, Value = 50 },
                new ObjectModFloatProperty<Weapon.Property> { Property = Weapon.Property.Weight, Value = 2.0f }
            ]
        };
        var targetProps = new WeaponModification(fk, Fallout4Release.Fallout4)
        {
            EditorID = "TestOmod",
            Properties =
            [
                new ObjectModFloatProperty<Weapon.Property> { Property = Weapon.Property.Weight, Value = 2.0f },
                new ObjectModIntProperty<Weapon.Property> { Property = Weapon.Property.Value, Value = 50 }
            ]
        };
        EvaluateTwoMod(masterProps, targetProps).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void Quest_Objectives_And_Race_RacePresetsHairColors_AreUnsortedInFallout4()
    {
        var qustFk = new FormKey(Fallout4Esm, 0x000360);
        var masterQuest = new Quest(qustFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestQuestObj",
            Objectives = [new QuestObjective { Index = 10 }, new QuestObjective { Index = 20 }]
        };
        var targetQuest = new Quest(qustFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestQuestObj",
            Objectives = [new QuestObjective { Index = 20 }, new QuestObjective { Index = 10 }]
        };
        EvaluateTwoMod(masterQuest, targetQuest).IsItm.ShouldBeFalse();

        var raceFk = new FormKey(Fallout4Esm, 0x000361);
        var npcA = new FormKey(Fallout4Esm, 0x000362);
        var npcB = new FormKey(Fallout4Esm, 0x000363);
        var masterRace = new Race(raceFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestRacePresets",
            HeadData = new GenderedItem<HeadData?>(
                new HeadData { RacePresets = [npcA.ToLink<INpcGetter>(), npcB.ToLink<INpcGetter>()] },
                null)
        };
        var targetRace = new Race(raceFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestRacePresets",
            HeadData = new GenderedItem<HeadData?>(
                new HeadData { RacePresets = [npcB.ToLink<INpcGetter>(), npcA.ToLink<INpcGetter>()] },
                null)
        };
        EvaluateTwoMod(masterRace, targetRace).IsItm.ShouldBeFalse();
    }

    // -------------------------------------------------------------------------
    // 3. B.1 Sorted Arrays End-to-End Parity Tests
    // -------------------------------------------------------------------------

    [Fact]
    public void PlacedNpc_And_PlacedTrap_LinkedReferences_And_TrapReflections_Reordered_IsItm()
    {
        var fkNpc = new FormKey(Fallout4Esm, 0x000105);
        var fkArrow = new FormKey(Fallout4Esm, 0x000106);
        var kwA = new FormKey(Fallout4Esm, 0x000300);
        var kwB = new FormKey(Fallout4Esm, 0x000301);
        var refA = new FormKey(Fallout4Esm, 0x000310);
        var refB = new FormKey(Fallout4Esm, 0x000311);

        var masterNpc = new PlacedNpc(fkNpc, Fallout4Release.Fallout4);
        masterNpc.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwA.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refA.ToLink<IPlacedGetter>() });
        masterNpc.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwB.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refB.ToLink<IPlacedGetter>() });

        var targetNpc = new PlacedNpc(fkNpc, Fallout4Release.Fallout4);
        targetNpc.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwB.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refB.ToLink<IPlacedGetter>() });
        targetNpc.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwA.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refA.ToLink<IPlacedGetter>() });

        EvaluateTwoMod(masterNpc, targetNpc).IsItm.ShouldBeTrue();

        var masterArrow = new PlacedArrow(fkArrow, Fallout4Release.Fallout4);
        masterArrow.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwA.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refA.ToLink<IPlacedGetter>() });
        masterArrow.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwB.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refB.ToLink<IPlacedGetter>() });
        masterArrow.Reflections.Add(new WaterReflection { Water = refA.ToLink<IPlacedObjectGetter>() });
        masterArrow.Reflections.Add(new WaterReflection { Water = refB.ToLink<IPlacedObjectGetter>() });

        var targetArrow = new PlacedArrow(fkArrow, Fallout4Release.Fallout4);
        targetArrow.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwB.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refB.ToLink<IPlacedGetter>() });
        targetArrow.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwA.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refA.ToLink<IPlacedGetter>() });
        targetArrow.Reflections.Add(new WaterReflection { Water = refB.ToLink<IPlacedObjectGetter>() });
        targetArrow.Reflections.Add(new WaterReflection { Water = refA.ToLink<IPlacedObjectGetter>() });

        EvaluateTwoMod(masterArrow, targetArrow).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void Keywords_ReorderedOnWeapon_IsItm_WhenChanged_IsNotItm()
    {
        var fk = new FormKey(Fallout4Esm, 0x000400);
        var kw1 = new FormKey(Fallout4Esm, 0x000401);
        var kw2 = new FormKey(Fallout4Esm, 0x000402);
        var kw3 = new FormKey(Fallout4Esm, 0x000403);

        var master = new Weapon(fk, Fallout4Release.Fallout4)
        {
            EditorID = "TestLaser",
            Keywords = [kw1.ToLink<IKeywordGetter>(), kw2.ToLink<IKeywordGetter>()]
        };

        var reordered = new Weapon(fk, Fallout4Release.Fallout4)
        {
            EditorID = "TestLaser",
            Keywords = [kw2.ToLink<IKeywordGetter>(), kw1.ToLink<IKeywordGetter>()]
        };

        var modified = new Weapon(fk, Fallout4Release.Fallout4)
        {
            EditorID = "TestLaser",
            Keywords = [kw2.ToLink<IKeywordGetter>(), kw3.ToLink<IKeywordGetter>()]
        };

        EvaluateTwoMod(master, reordered).IsItm.ShouldBeTrue();
        EvaluateTwoMod(master, modified).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void VirtualMachineAdapter_ScriptsPropertiesAndStructMembers_Reordered_IsItm()
    {
        var fk = new FormKey(Fallout4Esm, 0x000410);

        var master = new Mutagen.Bethesda.Fallout4.Activator(fk, Fallout4Release.Fallout4)
        {
            EditorID = "ScriptedActi",
            VirtualMachineAdapter = new VirtualMachineAdapter
            {
                Scripts =
                [
                    new ScriptEntry
                    {
                        Name = "AlphaScript",
                        Properties =
                        [
                            new ScriptIntProperty { Name = "PropA", Data = 1 },
                            new ScriptStructProperty
                            {
                                Name = "StructProp",
                                Members =
                                [
                                    new ScriptEntry { Name = "MemberA" },
                                    new ScriptEntry { Name = "MemberB" }
                                ]
                            },
                            new ScriptStructListProperty
                            {
                                Name = "StructListProp",
                                Structs =
                                [
                                    new ScriptEntryStructs
                                    {
                                        Members =
                                        [
                                            new ScriptIntProperty { Name = "Field1", Data = 10 },
                                            new ScriptIntProperty { Name = "Field2", Data = 20 }
                                        ]
                                    }
                                ]
                            }
                        ]
                    },
                    new ScriptEntry { Name = "BetaScript" }
                ]
            }
        };

        var target = new Mutagen.Bethesda.Fallout4.Activator(fk, Fallout4Release.Fallout4)
        {
            EditorID = "ScriptedActi",
            VirtualMachineAdapter = new VirtualMachineAdapter
            {
                Scripts =
                [
                    new ScriptEntry { Name = "BetaScript" },
                    new ScriptEntry
                    {
                        Name = "AlphaScript",
                        Properties =
                        [
                            new ScriptStructListProperty
                            {
                                Name = "StructListProp",
                                Structs =
                                [
                                    new ScriptEntryStructs
                                    {
                                        Members =
                                        [
                                            new ScriptIntProperty { Name = "Field2", Data = 20 },
                                            new ScriptIntProperty { Name = "Field1", Data = 10 }
                                        ]
                                    }
                                ]
                            },
                            new ScriptStructProperty
                            {
                                Name = "StructProp",
                                Members =
                                [
                                    new ScriptEntry { Name = "MemberB" },
                                    new ScriptEntry { Name = "MemberA" }
                                ]
                            },
                            new ScriptIntProperty { Name = "PropA", Data = 1 }
                        ]
                    }
                ]
            }
        };

        EvaluateTwoMod(master, target).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void PerkTerminalQuestAndScene_VmadFragments_ReorderedWith32BitKeys_IsItm()
    {
        // PERK VMAD\Fragments with high-16 Unknown reconstruction
        var perkFk = new FormKey(Fallout4Esm, 0x000420);
        var masterPerk = new Perk(perkFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestPerkFrag",
            VirtualMachineAdapter = new PerkAdapter
            {
                ScriptFragments = new PerkScriptFragments
                {
                    Fragments =
                    [
                        new PerkScriptFragment { Index = 5, Unknown = 1, ScriptName = "PF_Test", FragmentName = "F_A" },
                        new PerkScriptFragment { Index = 5, Unknown = 2, ScriptName = "PF_Test", FragmentName = "F_B" }
                    ]
                }
            }
        };
        var targetPerk = new Perk(perkFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestPerkFrag",
            VirtualMachineAdapter = new PerkAdapter
            {
                ScriptFragments = new PerkScriptFragments
                {
                    Fragments =
                    [
                        new PerkScriptFragment { Index = 5, Unknown = 2, ScriptName = "PF_Test", FragmentName = "F_B" },
                        new PerkScriptFragment { Index = 5, Unknown = 1, ScriptName = "PF_Test", FragmentName = "F_A" }
                    ]
                }
            }
        };
        EvaluateTwoMod(masterPerk, targetPerk).IsItm.ShouldBeTrue();

        // TERM VMAD\Fragments (IScriptFragmentsIndexedGetter) with high-16 Unknown reconstruction
        var termFk = new FormKey(Fallout4Esm, 0x000421);
        var masterTerm = new Terminal(termFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestTermFrag",
            VirtualMachineAdapter = new VirtualMachineAdapterIndexed
            {
                ScriptFragments = new ScriptFragmentsIndexed
                {
                    Fragments =
                    [
                        new ScriptFragmentIndexed { FragmentIndex = 3, Unknown = 1, ScriptName = "TF_Test", FragmentName = "F_A" },
                        new ScriptFragmentIndexed { FragmentIndex = 3, Unknown = 2, ScriptName = "TF_Test", FragmentName = "F_B" }
                    ]
                }
            }
        };
        var targetTerm = new Terminal(termFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestTermFrag",
            VirtualMachineAdapter = new VirtualMachineAdapterIndexed
            {
                ScriptFragments = new ScriptFragmentsIndexed
                {
                    Fragments =
                    [
                        new ScriptFragmentIndexed { FragmentIndex = 3, Unknown = 2, ScriptName = "TF_Test", FragmentName = "F_B" },
                        new ScriptFragmentIndexed { FragmentIndex = 3, Unknown = 1, ScriptName = "TF_Test", FragmentName = "F_A" }
                    ]
                }
            }
        };
        EvaluateTwoMod(masterTerm, targetTerm).IsItm.ShouldBeTrue();

        // QUST VMAD\Fragments + Aliases + Alias Scripts
        var questFk = new FormKey(Fallout4Esm, 0x000422);
        var masterQuest = new Quest(questFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestQuestFrag",
            VirtualMachineAdapter = new QuestAdapter
            {
                Fragments =
                [
                    new QuestScriptFragment { Stage = 10, Unknown = 1, StageIndex = 0, ScriptName = "QF_Test", FragmentName = "F_A" },
                    new QuestScriptFragment { Stage = 10, Unknown = 2, StageIndex = 0, ScriptName = "QF_Test", FragmentName = "F_B" }
                ],
                Aliases =
                [
                    new QuestFragmentAlias
                    {
                        Property = new ScriptObjectProperty { Object = questFk.ToLink<IFallout4MajorRecordGetter>(), Alias = 0 },
                        Scripts = [new ScriptEntry { Name = "AliasA" }, new ScriptEntry { Name = "AliasB" }]
                    },
                    new QuestFragmentAlias
                    {
                        Property = new ScriptObjectProperty { Object = questFk.ToLink<IFallout4MajorRecordGetter>(), Alias = 1 }
                    }
                ]
            }
        };
        var targetQuest = new Quest(questFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestQuestFrag",
            VirtualMachineAdapter = new QuestAdapter
            {
                Fragments =
                [
                    new QuestScriptFragment { Stage = 10, Unknown = 2, StageIndex = 0, ScriptName = "QF_Test", FragmentName = "F_B" },
                    new QuestScriptFragment { Stage = 10, Unknown = 1, StageIndex = 0, ScriptName = "QF_Test", FragmentName = "F_A" }
                ],
                Aliases =
                [
                    new QuestFragmentAlias
                    {
                        Property = new ScriptObjectProperty { Object = questFk.ToLink<IFallout4MajorRecordGetter>(), Alias = 1 }
                    },
                    new QuestFragmentAlias
                    {
                        Property = new ScriptObjectProperty { Object = questFk.ToLink<IFallout4MajorRecordGetter>(), Alias = 0 },
                        Scripts = [new ScriptEntry { Name = "AliasB" }, new ScriptEntry { Name = "AliasA" }]
                    }
                ]
            }
        };
        EvaluateTwoMod(masterQuest, targetQuest).IsItm.ShouldBeTrue();

        // SCEN VMAD\PhaseFragments with 32-bit PhaseIndex reconstruction (Scene.xml:41-42 swapped widths)
        var scenFk = new FormKey(Fallout4Esm, 0x000423);
        var fragA = new ScenePhaseFragment
        {
            Flags = ScenePhaseFragment.Flag.OnStart,
            Index = 0x02,
            Unknown = 0x0000_0100u,
            ScriptName = "SF_Test",
            FragmentName = "Fragment_0"
        };
        var fragB = new ScenePhaseFragment
        {
            Flags = ScenePhaseFragment.Flag.OnCompletion,
            Index = 0x01,
            Unknown = 0x0000_0200u,
            ScriptName = "SF_Test",
            FragmentName = "Fragment_1"
        };
        var masterScene = new Scene(scenFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestSceneFrag",
            VirtualMachineAdapter = new SceneAdapter
            {
                ScriptFragments = new SceneScriptFragments { PhaseFragments = [fragA, fragB] }
            }
        };
        var targetScene = new Scene(scenFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestSceneFrag",
            VirtualMachineAdapter = new SceneAdapter
            {
                ScriptFragments = new SceneScriptFragments { PhaseFragments = [fragB.DeepCopy(), fragA.DeepCopy()] }
            }
        };
        EvaluateTwoMod(masterScene, targetScene).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void Container_Items_WithDuplicatePrimaryKeyExSortKeyAndUntypedOwner_Reordered_IsItm()
    {
        var fk = new FormKey(Fallout4Esm, 0x000430);
        var itemFk = new FormKey(Fallout4Esm, 0x000431);
        var ownerA = new FormKey(Fallout4Esm, 0x000432);
        var ownerB = new FormKey(Fallout4Esm, 0x000433);
        var junkVar1 = new FormKey(Fallout4Esm, 0x000434);
        var junkVar2 = new FormKey(Fallout4Esm, 0x000435);

        // Compose with Ignore on IUntypedOwnerGetter.VariableData (wbUnused(4)):
        // differing unused VariableData bytes must NOT break CNTO ExSortKey pairing.
        var builder = new SemanticRuleRegistryBuilder();
        Fallout4SortedArrayAndPriorityRules.Register(builder);
        builder.ForRecord<IUntypedOwnerGetter>(r => r.Ignore(x => x.VariableData));
        var comparator = new CompiledSemanticItmComparator(builder.Build());

        var master = new Container(fk, Fallout4Release.Fallout4)
        {
            EditorID = "TestChest",
            Items =
            [
                new ContainerEntry
                {
                    Item = new ContainerItem { Item = itemFk.ToLink<IItemGetter>(), Count = 1 },
                    Data = new ExtraData
                    {
                        Owner = new UntypedOwner
                        {
                            OwnerData = ownerA.ToLink<IFallout4MajorRecordGetter>(),
                            VariableData = junkVar1.ToLink<IFallout4MajorRecordGetter>()
                        },
                        ItemCondition = 1.0f
                    }
                },
                new ContainerEntry
                {
                    Item = new ContainerItem { Item = itemFk.ToLink<IItemGetter>(), Count = 5 },
                    Data = new ExtraData
                    {
                        Owner = new UntypedOwner
                        {
                            OwnerData = ownerB.ToLink<IFallout4MajorRecordGetter>(),
                            VariableData = junkVar1.ToLink<IFallout4MajorRecordGetter>()
                        },
                        ItemCondition = 1.0f
                    }
                }
            ]
        };

        var target = new Container(fk, Fallout4Release.Fallout4)
        {
            EditorID = "TestChest",
            Items =
            [
                new ContainerEntry
                {
                    Item = new ContainerItem { Item = itemFk.ToLink<IItemGetter>(), Count = 5 },
                    Data = new ExtraData
                    {
                        Owner = new UntypedOwner
                        {
                            OwnerData = ownerB.ToLink<IFallout4MajorRecordGetter>(),
                            VariableData = junkVar2.ToLink<IFallout4MajorRecordGetter>()
                        },
                        ItemCondition = 1.0f
                    }
                },
                new ContainerEntry
                {
                    Item = new ContainerItem { Item = itemFk.ToLink<IItemGetter>(), Count = 1 },
                    Data = new ExtraData
                    {
                        Owner = new UntypedOwner
                        {
                            OwnerData = ownerA.ToLink<IFallout4MajorRecordGetter>(),
                            VariableData = junkVar2.ToLink<IFallout4MajorRecordGetter>()
                        },
                        ItemCondition = 1.0f
                    }
                }
            ]
        };

        var result = comparator.Evaluate(
            new SemanticChainEntry(target, TargetEsp),
            [new SemanticChainEntry(master, Fallout4Esm)]);
        result.IsItm.ShouldBeTrue();
    }

    [Fact]
    public void ArmorAddon_BoneData_ReorderedCaseInsensitive_IsItm_WhenChanged_IsNotItm()
    {
        var fk = new FormKey(Fallout4Esm, 0x000440);

        var master = new ArmorAddon(fk, Fallout4Release.Fallout4)
        {
            EditorID = "TestArma",
            BoneData = new GenderedItem<ExtendedList<Bone>?>(
                [
                    new Bone { Name = "Spine1", Values = [1.0f, 0.5f, 0.0f] },
                    new Bone { Name = "Clavicle_L", Values = [0.25f, 0.75f, 1.0f] }
                ],
                [
                    new Bone { Name = "Pelvis", Values = [0.0f, 0.0f, 0.0f] }
                ])
        };

        var reordered = new ArmorAddon(fk, Fallout4Release.Fallout4)
        {
            EditorID = "TestArma",
            BoneData = new GenderedItem<ExtendedList<Bone>?>(
                [
                    new Bone { Name = "CLAVICLE_L", Values = [0.25f, 0.75f, 1.0f] },
                    new Bone { Name = "spine1", Values = [1.0f, 0.5f, -0.0f] }
                ],
                [
                    new Bone { Name = "PELVIS", Values = [0.0f, 0.0f, 0.0f] }
                ])
        };

        var modified = new ArmorAddon(fk, Fallout4Release.Fallout4)
        {
            EditorID = "TestArma",
            BoneData = new GenderedItem<ExtendedList<Bone>?>(
                [
                    new Bone { Name = "Clavicle_L", Values = [0.25f, 0.75f, 2.0f] },
                    new Bone { Name = "Spine1", Values = [1.0f, 0.5f, 0.0f] }
                ],
                [
                    new Bone { Name = "Pelvis", Values = [0.0f, 0.0f, 0.0f] }
                ])
        };

        EvaluateTwoMod(master, reordered).IsItm.ShouldBeTrue();
        EvaluateTwoMod(master, modified).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Fallout4ExclusiveSortedArrays_CellNavmScolLensMswpMiscCobjDestDamaPrpsAppr_Reordered_IsItm()
    {
        var refA = new FormKey(Fallout4Esm, 0x000450);
        var refB = new FormKey(Fallout4Esm, 0x000451);
        var avA = new FormKey(Fallout4Esm, 0x000452);
        var avB = new FormKey(Fallout4Esm, 0x000453);
        var dtA = new FormKey(Fallout4Esm, 0x000454);
        var dtB = new FormKey(Fallout4Esm, 0x000455);

        // CELL: Regions (XCLR), PhysicsReferences (XPRI), CombinedMeshes & CombinedMeshReferences (XCRI)
        var cellFk = new FormKey(Fallout4Esm, 0x000460);
        var masterCell = new Cell(cellFk, Fallout4Release.Fallout4)
        {
            Regions = [refA.ToLink<IRegionGetter>(), refB.ToLink<IRegionGetter>()],
            PhysicsReferences = [refA.ToLink<IPlacedThingGetter>(), refB.ToLink<IPlacedThingGetter>()],
            CombinedMeshes = [10u, 20u],
            CombinedMeshReferences =
            [
                new CellCombinedMeshReference { Reference = refA.ToLink<IPlacedThingGetter>(), CombinedMesh = 10u },
                new CellCombinedMeshReference { Reference = refB.ToLink<IPlacedThingGetter>(), CombinedMesh = 20u }
            ]
        };
        var targetCell = new Cell(cellFk, Fallout4Release.Fallout4)
        {
            Regions = [refB.ToLink<IRegionGetter>(), refA.ToLink<IRegionGetter>()],
            PhysicsReferences = [refB.ToLink<IPlacedThingGetter>(), refA.ToLink<IPlacedThingGetter>()],
            CombinedMeshes = [20u, 10u],
            CombinedMeshReferences =
            [
                new CellCombinedMeshReference { Reference = refB.ToLink<IPlacedThingGetter>(), CombinedMesh = 20u },
                new CellCombinedMeshReference { Reference = refA.ToLink<IPlacedThingGetter>(), CombinedMesh = 10u }
            ]
        };
        EvaluateTwoMod(masterCell, targetCell).IsItm.ShouldBeTrue();

        // NAVM: NavmeshGeometry.DoorTriangles + PreCutMapEntries + nested Triangles (doubly sorted)
        var navmFk = new FormKey(Fallout4Esm, 0x000461);
        var masterNavm = new NavigationMesh(navmFk, Fallout4Release.Fallout4)
        {
            NavmeshGeometry = new NavmeshGeometry
            {
                DoorTriangles =
                [
                    new DoorTriangle { TriangleBeforeDoor = 1, Door = refA.ToLink<IPlacedObjectGetter>() },
                    new DoorTriangle { TriangleBeforeDoor = 5, Door = refB.ToLink<IPlacedObjectGetter>() }
                ]
            },
            PreCutMapEntries =
            [
                new PreCutMapEntry { Reference = refA.ToLink<IPreCutMapEntryReferenceGetter>(), Triangles = [1, 2, 3] },
                new PreCutMapEntry { Reference = refB.ToLink<IPreCutMapEntryReferenceGetter>(), Triangles = [4, 5] }
            ]
        };
        var targetNavm = new NavigationMesh(navmFk, Fallout4Release.Fallout4)
        {
            NavmeshGeometry = new NavmeshGeometry
            {
                DoorTriangles =
                [
                    new DoorTriangle { TriangleBeforeDoor = 5, Door = refB.ToLink<IPlacedObjectGetter>() },
                    new DoorTriangle { TriangleBeforeDoor = 1, Door = refA.ToLink<IPlacedObjectGetter>() }
                ]
            },
            PreCutMapEntries =
            [
                new PreCutMapEntry { Reference = refB.ToLink<IPreCutMapEntryReferenceGetter>(), Triangles = [5, 4] },
                new PreCutMapEntry { Reference = refA.ToLink<IPreCutMapEntryReferenceGetter>(), Triangles = [3, 1, 2] }
            ]
        };
        EvaluateTwoMod(masterNavm, targetNavm).IsItm.ShouldBeTrue();

        // SCOL: Parts + nested Placements (doubly sorted)
        var scolFk = new FormKey(Fallout4Esm, 0x000462);
        var masterScol = new StaticCollection(scolFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestScol",
            Parts =
            [
                new StaticPart
                {
                    Static = new FormLinkNullable<IStaticTargetGetter>(refA),
                    Placements =
                    [
                        new StaticPlacement { Position = new P3Float(1, 2, 3), Rotation = new P3Float(0, 0, 0), Scale = 1.0f },
                        new StaticPlacement { Position = new P3Float(4, 5, 6), Rotation = new P3Float(0, 0, 0), Scale = 2.0f }
                    ]
                },
                new StaticPart { Static = new FormLinkNullable<IStaticTargetGetter>(refB) }
            ]
        };
        var targetScol = new StaticCollection(scolFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestScol",
            Parts =
            [
                new StaticPart { Static = new FormLinkNullable<IStaticTargetGetter>(refB) },
                new StaticPart
                {
                    Static = new FormLinkNullable<IStaticTargetGetter>(refA),
                    Placements =
                    [
                        new StaticPlacement { Position = new P3Float(4, 5, 6), Rotation = new P3Float(0, 0, 0), Scale = 2.0f },
                        new StaticPlacement { Position = new P3Float(1, 2, 3), Rotation = new P3Float(0, 0, 0), Scale = 1.0f }
                    ]
                }
            ]
        };
        EvaluateTwoMod(masterScol, targetScol).IsItm.ShouldBeTrue();

        // LENS: Sprites (CI LensFlareSpriteId)
        var lensFk = new FormKey(Fallout4Esm, 0x000463);
        var masterLens = new LensFlare(lensFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestLens",
            Sprites =
            [
                new LensFlareSprite { LensFlareSpriteId = "FlareA", Texture = "a.dds" },
                new LensFlareSprite { LensFlareSpriteId = "FlareB", Texture = "b.dds" }
            ]
        };
        var targetLens = new LensFlare(lensFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestLens",
            Sprites =
            [
                new LensFlareSprite { LensFlareSpriteId = "FLAREB", Texture = "b.dds" },
                new LensFlareSprite { LensFlareSpriteId = "flarea", Texture = "a.dds" }
            ]
        };
        EvaluateTwoMod(masterLens, targetLens).IsItm.ShouldBeTrue();

        // MSWP: Substitutions (CI OriginalMaterial)
        var mswpFk = new FormKey(Fallout4Esm, 0x000464);
        var masterMswp = new MaterialSwap(mswpFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestMswp",
            Substitutions =
            [
                new MaterialSubstitution { OriginalMaterial = "MatA.bgsm", ReplacementMaterial = "RepA.bgsm" },
                new MaterialSubstitution { OriginalMaterial = "MatB.bgsm", ReplacementMaterial = "RepB.bgsm" }
            ]
        };
        var targetMswp = new MaterialSwap(mswpFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestMswp",
            Substitutions =
            [
                new MaterialSubstitution { OriginalMaterial = "MATB.bgsm", ReplacementMaterial = "RepB.bgsm" },
                new MaterialSubstitution { OriginalMaterial = "mata.bgsm", ReplacementMaterial = "RepA.bgsm" }
            ]
        };
        EvaluateTwoMod(masterMswp, targetMswp).IsItm.ShouldBeTrue();

        // MISC (CVPA Components) + COBJ (FVPA Components, FNAM Categories)
        var miscFk = new FormKey(Fallout4Esm, 0x000465);
        var masterMisc = new MiscItem(miscFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestJunk",
            Components =
            [
                new MiscItemComponent { Component = refA.ToLink<IComponentGetter>(), Count = 2 },
                new MiscItemComponent { Component = refB.ToLink<IComponentGetter>(), Count = 3 }
            ]
        };
        var targetMisc = new MiscItem(miscFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestJunk",
            Components =
            [
                new MiscItemComponent { Component = refB.ToLink<IComponentGetter>(), Count = 3 },
                new MiscItemComponent { Component = refA.ToLink<IComponentGetter>(), Count = 2 }
            ]
        };
        EvaluateTwoMod(masterMisc, targetMisc).IsItm.ShouldBeTrue();

        var cobjFk = new FormKey(Fallout4Esm, 0x000466);
        var masterCobj = new ConstructibleObject(cobjFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestRecipe",
            Components =
            [
                new ConstructibleObjectComponent { Component = refA.ToLink<IItemGetter>(), Count = 1 },
                new ConstructibleObjectComponent { Component = refB.ToLink<IItemGetter>(), Count = 4 }
            ],
            Categories = [refA.ToLink<IKeywordGetter>(), refB.ToLink<IKeywordGetter>()]
        };
        var targetCobj = new ConstructibleObject(cobjFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestRecipe",
            Components =
            [
                new ConstructibleObjectComponent { Component = refB.ToLink<IItemGetter>(), Count = 4 },
                new ConstructibleObjectComponent { Component = refA.ToLink<IItemGetter>(), Count = 1 }
            ],
            Categories = [refB.ToLink<IKeywordGetter>(), refA.ToLink<IKeywordGetter>()]
        };
        EvaluateTwoMod(masterCobj, targetCobj).IsItm.ShouldBeTrue();

        // WEAP: DEST.Resistances, APPR AttachParentSlots, DAMA DamageTypes; FURN: PRPS Properties
        var weapFk = new FormKey(Fallout4Esm, 0x000467);
        var masterWeap = new Weapon(weapFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestWeapSorted",
            Destructible = new Destructible
            {
                Resistances =
                [
                    new ResistanceDestructible { DamageType = dtA.ToLink<IDamageTypeGetter>(), Value = 10 },
                    new ResistanceDestructible { DamageType = dtB.ToLink<IDamageTypeGetter>(), Value = 20 }
                ]
            },
            AttachParentSlots = [refA.ToLink<IKeywordGetter>(), refB.ToLink<IKeywordGetter>()],
            DamageTypes =
            [
                new WeaponDamageType { DamageType = dtA.ToLink<IDamageTypeGetter>(), Value = 15 },
                new WeaponDamageType { DamageType = dtB.ToLink<IDamageTypeGetter>(), Value = 25 }
            ]
        };
        var targetWeap = new Weapon(weapFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestWeapSorted",
            Destructible = new Destructible
            {
                Resistances =
                [
                    new ResistanceDestructible { DamageType = dtB.ToLink<IDamageTypeGetter>(), Value = 20 },
                    new ResistanceDestructible { DamageType = dtA.ToLink<IDamageTypeGetter>(), Value = 10 }
                ]
            },
            AttachParentSlots = [refB.ToLink<IKeywordGetter>(), refA.ToLink<IKeywordGetter>()],
            DamageTypes =
            [
                new WeaponDamageType { DamageType = dtB.ToLink<IDamageTypeGetter>(), Value = 25 },
                new WeaponDamageType { DamageType = dtA.ToLink<IDamageTypeGetter>(), Value = 15 }
            ]
        };
        EvaluateTwoMod(masterWeap, targetWeap).IsItm.ShouldBeTrue();

        var furnFk = new FormKey(Fallout4Esm, 0x000468);
        var masterFurn = new Furniture(furnFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestFurnProps",
            Properties =
            [
                new ObjectProperty { ActorValue = avA.ToLink<IActorValueInformationGetter>(), Value = 1.0f },
                new ObjectProperty { ActorValue = avB.ToLink<IActorValueInformationGetter>(), Value = 2.0f }
            ]
        };
        var targetFurn = new Furniture(furnFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestFurnProps",
            Properties =
            [
                new ObjectProperty { ActorValue = avB.ToLink<IActorValueInformationGetter>(), Value = 2.0f },
                new ObjectProperty { ActorValue = avA.ToLink<IActorValueInformationGetter>(), Value = 1.0f }
            ]
        };
        EvaluateTwoMod(masterFurn, targetFurn).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void Location_LeveledItem_Perk_Npc_Race_Sndr_And_Spell_SortedArrays_Reordered_IsItm()
    {
        var refA = new FormKey(Fallout4Esm, 0x000470);
        var refB = new FormKey(Fallout4Esm, 0x000471);
        var worldFk = new FormKey(Fallout4Esm, 0x000472);

        // LCTN: ACUN (sorted by Ref [1]), ACEC + nested Coordinates, ACEP (full struct)
        var lctnFk = new FormKey(Fallout4Esm, 0x000473);
        var masterLctn = new Location(lctnFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestLoc",
            UniqueActorReferencesAdded =
            [
                new UniqueActorReference { Actor = refA.ToLink<INpcGetter>(), Ref = refA.ToLink<IPlacedNpcGetter>() },
                new UniqueActorReference { Actor = refB.ToLink<INpcGetter>(), Ref = refB.ToLink<IPlacedNpcGetter>() }
            ],
            WorldspaceCellsAdded =
            [
                new LocationCoordinate
                {
                    Location = worldFk.ToLink<IComplexLocationGetter>(),
                    Coordinates = [new P2Int16(1, 2), new P2Int16(-3, 5)]
                }
            ],
            EnableParentReferencesAdded =
            [
                new EnableParentReference { Actor = refA.ToLink<IPlacedGetter>(), Ref = refB.ToLink<IPlacedGetter>(), Grid = new P2Int16(0, 1) },
                new EnableParentReference { Actor = refB.ToLink<IPlacedGetter>(), Ref = refA.ToLink<IPlacedGetter>(), Grid = new P2Int16(0, 2) }
            ]
        };
        var targetLctn = new Location(lctnFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestLoc",
            UniqueActorReferencesAdded =
            [
                new UniqueActorReference { Actor = refB.ToLink<INpcGetter>(), Ref = refB.ToLink<IPlacedNpcGetter>() },
                new UniqueActorReference { Actor = refA.ToLink<INpcGetter>(), Ref = refA.ToLink<IPlacedNpcGetter>() }
            ],
            WorldspaceCellsAdded =
            [
                new LocationCoordinate
                {
                    Location = worldFk.ToLink<IComplexLocationGetter>(),
                    Coordinates = [new P2Int16(-3, 5), new P2Int16(1, 2)]
                }
            ],
            EnableParentReferencesAdded =
            [
                new EnableParentReference { Actor = refB.ToLink<IPlacedGetter>(), Ref = refA.ToLink<IPlacedGetter>(), Grid = new P2Int16(0, 2) },
                new EnableParentReference { Actor = refA.ToLink<IPlacedGetter>(), Ref = refB.ToLink<IPlacedGetter>(), Grid = new P2Int16(0, 1) }
            ]
        };
        EvaluateTwoMod(masterLctn, targetLctn).IsItm.ShouldBeTrue();

        // LVLI: FilterKeywordChances + Entries (ExSK Count)
        var lvliFk = new FormKey(Fallout4Esm, 0x000474);
        var masterLvli = new LeveledItem(lvliFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestLvli",
            FilterKeywordChances =
            [
                new FilterKeywordChance { FilterKeyword = refA.ToLink<IKeywordGetter>(), Chance = new Percent(0.25) },
                new FilterKeywordChance { FilterKeyword = refB.ToLink<IKeywordGetter>(), Chance = new Percent(0.50) }
            ],
            Entries =
            [
                new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Reference = refA.ToLink<IItemGetter>(), Count = 1 } },
                new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Reference = refA.ToLink<IItemGetter>(), Count = 3 } }
            ]
        };
        var targetLvli = new LeveledItem(lvliFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestLvli",
            FilterKeywordChances =
            [
                new FilterKeywordChance { FilterKeyword = refB.ToLink<IKeywordGetter>(), Chance = new Percent(0.50) },
                new FilterKeywordChance { FilterKeyword = refA.ToLink<IKeywordGetter>(), Chance = new Percent(0.25) }
            ],
            Entries =
            [
                new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Reference = refA.ToLink<IItemGetter>(), Count = 3 } },
                new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Reference = refA.ToLink<IItemGetter>(), Count = 1 } }
            ]
        };
        EvaluateTwoMod(masterLvli, targetLvli).IsItm.ShouldBeTrue();

        // PERK: Effects (Ability, Quest, EntryPoint) + nested Conditions
        var perkFk = new FormKey(Fallout4Esm, 0x000475);
        var effAbility = new PerkAbilityEffect
        {
            Rank = 0,
            Priority = 1,
            Ability = refA.ToLink<ISpellGetter>(),
            Conditions = [new PerkCondition { RunOnTabIndex = 0 }, new PerkCondition { RunOnTabIndex = 1 }]
        };
        var effQuest = new PerkQuestEffect { Rank = 0, Priority = 2, Quest = refA.ToLink<IQuestGetter>(), Stage = 10 };
        var effEntry = new PerkEntryPointModifyValue
        {
            Rank = 0,
            Priority = 3,
            EntryPoint = APerkEntryPointEffect.EntryType.ModMyCriticalHitDamageMult,
            Modification = PerkEntryPointModifyValue.ModificationType.Multiply,
            Value = 1.5f
        };
        var masterPerk = new Perk(perkFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestPerk",
            Effects = [effAbility, effQuest, effEntry]
        };
        var effAbilityReordered = effAbility.DeepCopy();
        effAbilityReordered.Conditions.Clear();
        effAbilityReordered.Conditions.Add(new PerkCondition { RunOnTabIndex = 1 });
        effAbilityReordered.Conditions.Add(new PerkCondition { RunOnTabIndex = 0 });
        var targetPerk = new Perk(perkFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestPerk",
            Effects = [effEntry.DeepCopy(), effQuest.DeepCopy(), effAbilityReordered]
        };
        EvaluateTwoMod(masterPerk, targetPerk).IsItm.ShouldBeTrue();

        // NPC_: Factions, Perks, Attacks, FaceTintingLayers, FaceMorphs, Sounds
        var npcFk = new FormKey(Fallout4Esm, 0x000476);
        var masterNpc = new Npc(npcFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestNpc",
            Factions = [new RankPlacement { Faction = refA.ToLink<IFactionGetter>(), Rank = 1 }, new RankPlacement { Faction = refB.ToLink<IFactionGetter>(), Rank = 2 }],
            Perks = [new PerkPlacement { Perk = refA.ToLink<IPerkGetter>(), Rank = 1 }, new PerkPlacement { Perk = refB.ToLink<IPerkGetter>(), Rank = 1 }],
            Attacks = [new Attack { AttackEvent = "attackPowerStart" }, new Attack { AttackEvent = "attackStart" }],
            FaceTintingLayers = [new NpcFaceTintingLayer { Index = 1, Value = 0.5f }, new NpcFaceTintingLayer { Index = 2, Value = 0.25f }],
            FaceMorphs = [new NpcFaceMorph { Index = 10, Scale = 1.0f }, new NpcFaceMorph { Index = 20, Scale = 2.0f }],
            Sounds = [new NpcSound { Keyword = new FormLinkNullable<IKeywordGetter>(refA) }, new NpcSound { Keyword = new FormLinkNullable<IKeywordGetter>(refB) }]
        };
        var targetNpc = new Npc(npcFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestNpc",
            Factions = [new RankPlacement { Faction = refB.ToLink<IFactionGetter>(), Rank = 2 }, new RankPlacement { Faction = refA.ToLink<IFactionGetter>(), Rank = 1 }],
            Perks = [new PerkPlacement { Perk = refB.ToLink<IPerkGetter>(), Rank = 1 }, new PerkPlacement { Perk = refA.ToLink<IPerkGetter>(), Rank = 1 }],
            Attacks = [new Attack { AttackEvent = "attackStart" }, new Attack { AttackEvent = "attackPowerStart" }],
            FaceTintingLayers = [new NpcFaceTintingLayer { Index = 2, Value = 0.25f }, new NpcFaceTintingLayer { Index = 1, Value = 0.5f }],
            FaceMorphs = [new NpcFaceMorph { Index = 20, Scale = 2.0f }, new NpcFaceMorph { Index = 10, Scale = 1.0f }],
            Sounds = [new NpcSound { Keyword = new FormLinkNullable<IKeywordGetter>(refB) }, new NpcSound { Keyword = new FormLinkNullable<IKeywordGetter>(refA) }]
        };
        EvaluateTwoMod(masterNpc, targetNpc).IsItm.ShouldBeTrue();

        // SNDR: RatesOfFire; SPEL: Effects
        var sndrFk = new FormKey(Fallout4Esm, 0x000477);
        var masterSndr = new SoundDescriptor(sndrFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestSndr",
            RatesOfFire =
            [
                new SoundRateOfFire { RotationsPerMinute = 300, File = "a.wav" },
                new SoundRateOfFire { RotationsPerMinute = 600, File = "b.wav" }
            ]
        };
        var targetSndr = new SoundDescriptor(sndrFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestSndr",
            RatesOfFire =
            [
                new SoundRateOfFire { RotationsPerMinute = 600, File = "b.wav" },
                new SoundRateOfFire { RotationsPerMinute = 300, File = "a.wav" }
            ]
        };
        EvaluateTwoMod(masterSndr, targetSndr).IsItm.ShouldBeTrue();

        var spelFk = new FormKey(Fallout4Esm, 0x000478);
        var masterSpel = new Spell(spelFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestSpel",
            Effects =
            [
                new Effect { BaseEffect = new FormLinkNullable<IMagicEffectGetter>(refA), Data = new EffectData { Magnitude = 10f, Area = 0, Duration = 5 } },
                new Effect { BaseEffect = new FormLinkNullable<IMagicEffectGetter>(refB), Data = new EffectData { Magnitude = 20f, Area = 0, Duration = 10 } }
            ]
        };
        var targetSpel = new Spell(spelFk, Fallout4Release.Fallout4)
        {
            EditorID = "TestSpel",
            Effects =
            [
                new Effect { BaseEffect = new FormLinkNullable<IMagicEffectGetter>(refB), Data = new EffectData { Magnitude = 20f, Area = 0, Duration = 10 } },
                new Effect { BaseEffect = new FormLinkNullable<IMagicEffectGetter>(refA), Data = new EffectData { Magnitude = 10f, Area = 0, Duration = 5 } }
            ]
        };
        EvaluateTwoMod(masterSpel, targetSpel).IsItm.ShouldBeTrue();
    }

    // -------------------------------------------------------------------------
    // 4. B.5.2 cpBenignIfAdded — ALL 10 Placed Reference Types (XLRL)
    // -------------------------------------------------------------------------

    public static IEnumerable<object[]> AllTenPlacedRefFactories()
    {
        yield return ["REFR", (Func<FormKey, IPlaced>)(fk => new PlacedObject(fk, Fallout4Release.Fallout4))];
        yield return ["ACHR", (Func<FormKey, IPlaced>)(fk => new PlacedNpc(fk, Fallout4Release.Fallout4))];
        yield return ["PARW", (Func<FormKey, IPlaced>)(fk => new PlacedArrow(fk, Fallout4Release.Fallout4))];
        yield return ["PBAR", (Func<FormKey, IPlaced>)(fk => new PlacedBarrier(fk, Fallout4Release.Fallout4))];
        yield return ["PBEA", (Func<FormKey, IPlaced>)(fk => new PlacedBeam(fk, Fallout4Release.Fallout4))];
        yield return ["PCON", (Func<FormKey, IPlaced>)(fk => new PlacedCone(fk, Fallout4Release.Fallout4))];
        yield return ["PFLA", (Func<FormKey, IPlaced>)(fk => new PlacedFlame(fk, Fallout4Release.Fallout4))];
        yield return ["PGRE", (Func<FormKey, IPlaced>)(fk => new PlacedTrap(fk, Fallout4Release.Fallout4))];
        yield return ["PHZD", (Func<FormKey, IPlaced>)(fk => new PlacedHazard(fk, Fallout4Release.Fallout4))];
        yield return ["PMIS", (Func<FormKey, IPlaced>)(fk => new PlacedMissile(fk, Fallout4Release.Fallout4))];
    }

    [Theory]
    [MemberData(nameof(AllTenPlacedRefFactories))]
    public void PlacedRef_Xlrl_BenignIfAdded_AddedModifiedRemoved_AcrossAllTenTypes(
        string signature,
        Func<FormKey, IPlaced> createPlaced)
    {
        var fk = new FormKey(Fallout4Esm, 0x000500);
        var locA = new FormKey(Fallout4Esm, 0x000501);
        var locB = new FormKey(Fallout4Esm, 0x000502);

        static void SetLocationReference(IPlaced rec, FormKey loc)
        {
            switch (rec)
            {
                case IPlacedObject o:
                    o.LocationReference.SetTo(loc);
                    break;
                case IPlacedNpc n:
                    n.LocationReference.SetTo(loc);
                    break;
                case IAPlacedTrap t:
                    t.LocationReference.SetTo(loc);
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected placed type: {rec.GetType().Name}");
            }
        }

        // 1. Added in override (Master lacks XLRL, Target adds LocA) -> ITM (ctIdenticalToMaster)
        var masterAbsent = createPlaced(fk);
        var targetAdded = createPlaced(fk);
        SetLocationReference(targetAdded, locA);

        var addedResult = EvaluateTwoMod(masterAbsent, targetAdded);
        addedResult.IsItm.ShouldBeTrue($"{signature}: adding XLRL in override must be ITM");
        addedResult.ConflictThis.ShouldBe(SemanticConflictThis.IdenticalToMaster);

        // 2. Modified in override (Master LocA, Target LocB) -> NOT ITM
        var masterLocA = createPlaced(fk);
        SetLocationReference(masterLocA, locA);
        var targetLocB = createPlaced(fk);
        SetLocationReference(targetLocB, locB);

        var modifiedResult = EvaluateTwoMod(masterLocA, targetLocB);
        modifiedResult.IsItm.ShouldBeFalse($"{signature}: modifying XLRL in override must NOT be ITM");

        // 3. Removed in override (Master LocA, Target clears XLRL) -> NOT ITM
        var targetRemoved = createPlaced(fk);

        var removedResult = EvaluateTwoMod(masterLocA, targetRemoved);
        removedResult.IsItm.ShouldBeFalse($"{signature}: removing XLRL in override must NOT be ITM");

        // 4. 3-mod chain: Origin LocA -> Inter LocB -> Target reverts to LocA -> NOT ITM (RevertingOverridePreserved)
        var interLocB = createPlaced(fk);
        SetLocationReference(interLocB, locB);
        var targetRevertLocA = createPlaced(fk);
        SetLocationReference(targetRevertLocA, locA);

        var threeModRevert = EvaluateThreeMod(masterLocA, interLocB, targetRevertLocA);
        threeModRevert.IsItm.ShouldBeFalse($"{signature}: reverting XLRL override across 3 mods must NOT be ITM");
        threeModRevert.ConflictThis.ShouldBe(SemanticConflictThis.IdenticalToMasterWinsConflict);

        // 5. 3-mod chain: Origin absent -> Inter LocA -> Target LocA -> ITM (wbConflict.pas:579-590)
        var interLocA = createPlaced(fk);
        SetLocationReference(interLocA, locA);

        var threeModSame = EvaluateThreeMod(masterAbsent, interLocA, targetAdded);
        threeModSame.IsItm.ShouldBeTrue($"{signature}: identical XLRL added by Inter and Target must be ITM");
    }

    // -------------------------------------------------------------------------
    // 5. B.5.1, B.5.3, B.5.4 — AllowBenignConflictRemoval, cpBenign, cpOverride,
    //    cpCritical, cpFormID (GMST & DFOB), cpNormalIgnoreEmpty (DOBJ.DNAM)
    // -------------------------------------------------------------------------

    [Fact]
    public void AllowBenignConflictRemoval_OnlyEnabledOnNavigationMesh()
    {
        var registry = BuildRegistry();

        registry.GetRecordRule(typeof(INavigationMeshGetter)).AllowBenignConflictRemoval.ShouldBeTrue();

        registry.GetRecordRule(typeof(IWeaponGetter)).AllowBenignConflictRemoval.ShouldBeFalse();
        registry.GetRecordRule(typeof(ILocationGetter)).AllowBenignConflictRemoval.ShouldBeFalse();
        registry.GetRecordRule(typeof(IFormListGetter)).AllowBenignConflictRemoval.ShouldBeFalse();
        registry.GetRecordRule(typeof(IGameSettingStringGetter)).AllowBenignConflictRemoval.ShouldBeFalse();
        registry.GetRecordRule(typeof(IDefaultObjectGetter)).AllowBenignConflictRemoval.ShouldBeFalse();
        registry.GetRecordRule(typeof(ILandscapeGetter)).AllowBenignConflictRemoval.ShouldBeFalse();
        registry.GetRecordRule(typeof(IWorldspaceGetter)).AllowBenignConflictRemoval.ShouldBeFalse();
    }

    [Fact]
    public void BenignFields_OnNonNavmRecords_ProduceConflictBenignAndAreNotItm()
    {
        // OBND on standard IObjectBoundedGetter (Weapon)
        var weapFk = new FormKey(Fallout4Esm, 0x000600);
        var masterWeap = new Weapon(weapFk, Fallout4Release.Fallout4)
        {
            EditorID = "PipeGun",
            ObjectBounds = new ObjectBounds { First = new P3Int16(0, 0, 0), Second = new P3Int16(10, 10, 10) }
        };
        var targetWeap = new Weapon(weapFk, Fallout4Release.Fallout4)
        {
            EditorID = "PipeGun",
            ObjectBounds = new ObjectBounds { First = new P3Int16(0, 0, 0), Second = new P3Int16(20, 20, 20) }
        };
        var obndRes = EvaluateTwoMod(masterWeap, targetWeap);
        obndRes.IsItm.ShouldBeFalse();
        obndRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // OBND on IObjectBoundedOptionalGetter-only record (Holotape)
        var noteFk = new FormKey(Fallout4Esm, 0x000601);
        var masterTape = new Holotape(noteFk, Fallout4Release.Fallout4)
        {
            EditorID = "Tape1",
            ObjectBounds = new ObjectBounds { First = new P3Int16(0, 0, 0), Second = new P3Int16(1, 1, 1) }
        };
        var targetTape = new Holotape(noteFk, Fallout4Release.Fallout4)
        {
            EditorID = "Tape1",
            ObjectBounds = new ObjectBounds { First = new P3Int16(0, 0, 0), Second = new P3Int16(2, 2, 2) }
        };
        var noteRes = EvaluateTwoMod(masterTape, targetTape);
        noteRes.IsItm.ShouldBeFalse();
        noteRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // FLST.EDID (cpBenign)
        var flstFk = new FormKey(Fallout4Esm, 0x000602);
        var flstRes = EvaluateTwoMod(
            new FormList(flstFk, Fallout4Release.Fallout4) { EditorID = "ListA" },
            new FormList(flstFk, Fallout4Release.Fallout4) { EditorID = "ListB" });
        flstRes.IsItm.ShouldBeFalse();
        flstRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // LCTN CK-computed array (cpBenign)
        var lctnFk = new FormKey(Fallout4Esm, 0x000603);
        var refFk = new FormKey(Fallout4Esm, 0x000604);
        var lctnRes = EvaluateTwoMod(
            new Location(lctnFk, Fallout4Release.Fallout4) { EditorID = "Loc1" },
            new Location(lctnFk, Fallout4Release.Fallout4)
            {
                EditorID = "Loc1",
                InitiallyDisabledReferencesAdded = [refFk.ToLink<IPlacedGetter>()]
            });
        lctnRes.IsItm.ShouldBeFalse();
        lctnRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // CELL.XWCN & REFR.XWCN raw-byte velocity counters (cpBenign)
        var cellFk = new FormKey(Fallout4Esm, 0x000605);
        var cellRes = EvaluateTwoMod(
            new Cell(cellFk, Fallout4Release.Fallout4) { XWCN = new byte[] { 1, 0, 0, 0 } },
            new Cell(cellFk, Fallout4Release.Fallout4) { XWCN = new byte[] { 2, 0, 0, 0 } });
        cellRes.IsItm.ShouldBeFalse();
        cellRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        var refrFk = new FormKey(Fallout4Esm, 0x000606);
        var refrRes = EvaluateTwoMod(
            new PlacedObject(refrFk, Fallout4Release.Fallout4) { XWCN = new byte[] { 1, 0, 0, 0 } },
            new PlacedObject(refrFk, Fallout4Release.Fallout4) { XWCN = new byte[] { 2, 0, 0, 0 } });
        refrRes.IsItm.ShouldBeFalse();
        refrRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // INFO.PNAM, CPTH.ANAM, IDLE.ANAM, SMBN.SNAM (cpBenign)
        var prevA = new FormKey(Fallout4Esm, 0x000607);
        var prevB = new FormKey(Fallout4Esm, 0x000608);

        var infoRes = EvaluateTwoMod(
            new DialogResponses(new FormKey(Fallout4Esm, 0x000609), Fallout4Release.Fallout4) { PreviousDialog = new FormLinkNullable<IDialogResponsesGetter>(prevA) },
            new DialogResponses(new FormKey(Fallout4Esm, 0x000609), Fallout4Release.Fallout4) { PreviousDialog = new FormLinkNullable<IDialogResponsesGetter>(prevB) });
        infoRes.IsItm.ShouldBeFalse();
        infoRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        var cpthRes = EvaluateTwoMod(
            new CameraPath(new FormKey(Fallout4Esm, 0x00060A), Fallout4Release.Fallout4) { RelatedPaths = [prevA.ToLink<ICameraPathGetter>()] },
            new CameraPath(new FormKey(Fallout4Esm, 0x00060A), Fallout4Release.Fallout4) { RelatedPaths = [prevB.ToLink<ICameraPathGetter>()] });
        cpthRes.IsItm.ShouldBeFalse();
        cpthRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        var idleRes = EvaluateTwoMod(
            new IdleAnimation(new FormKey(Fallout4Esm, 0x00060B), Fallout4Release.Fallout4) { RelatedIdles = [prevA.ToLink<IIdleRelationGetter>()] },
            new IdleAnimation(new FormKey(Fallout4Esm, 0x00060B), Fallout4Release.Fallout4) { RelatedIdles = [prevB.ToLink<IIdleRelationGetter>()] });
        idleRes.IsItm.ShouldBeFalse();
        idleRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        var smbnRes = EvaluateTwoMod(
            new StoryManagerBranchNode(new FormKey(Fallout4Esm, 0x00060C), Fallout4Release.Fallout4) { PreviousSibling = new FormLinkNullable<IAStoryManagerNodeGetter>(prevA) },
            new StoryManagerBranchNode(new FormKey(Fallout4Esm, 0x00060C), Fallout4Release.Fallout4) { PreviousSibling = new FormLinkNullable<IAStoryManagerNodeGetter>(prevB) });
        smbnRes.IsItm.ShouldBeFalse();
        smbnRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // LAND.VNML VertexNormals & WRLD.MHDT MaxHeight (cpBenign)
        var landRes = EvaluateTwoMod(
            new Landscape(new FormKey(Fallout4Esm, 0x00060D), Fallout4Release.Fallout4) { VertexNormals = new Array2d<P3UInt8>(2, 2, new P3UInt8(0, 0, 127)) },
            new Landscape(new FormKey(Fallout4Esm, 0x00060D), Fallout4Release.Fallout4) { VertexNormals = new Array2d<P3UInt8>(2, 2, new P3UInt8(1, 0, 127)) });
        landRes.IsItm.ShouldBeFalse();
        landRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        var wrldRes = EvaluateTwoMod(
            new Worldspace(new FormKey(Fallout4Esm, 0x00060E), Fallout4Release.Fallout4)
            {
                MaxHeight = new WorldspaceMaxHeight { Min = new P2Int16(0, 0), Max = new P2Int16(1, 1), CellData = new byte[] { 1 } }
            },
            new Worldspace(new FormKey(Fallout4Esm, 0x00060E), Fallout4Release.Fallout4)
            {
                MaxHeight = new WorldspaceMaxHeight { Min = new P2Int16(0, 0), Max = new P2Int16(1, 1), CellData = new byte[] { 2 } }
            });
        wrldRes.IsItm.ShouldBeFalse();
        wrldRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // wbModelInfo: Static.Model.Data, Ammunition.ModelInfo, MaterialType.ModelData, Projectile.TextureFilesHashes
        var statRes = EvaluateTwoMod(
            new Static(new FormKey(Fallout4Esm, 0x00060F), Fallout4Release.Fallout4) { EditorID = "Stat1", Model = new Model { Data = new byte[] { 1, 2, 3, 4 } } },
            new Static(new FormKey(Fallout4Esm, 0x00060F), Fallout4Release.Fallout4) { EditorID = "Stat1", Model = new Model { Data = new byte[] { 5, 6, 7, 8 } } });
        statRes.IsItm.ShouldBeFalse();
        statRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        var ammoRes = EvaluateTwoMod(
            new Ammunition(new FormKey(Fallout4Esm, 0x000610), Fallout4Release.Fallout4) { EditorID = "Ammo1", ModelInfo = new byte[] { 1, 2, 3, 4 } },
            new Ammunition(new FormKey(Fallout4Esm, 0x000610), Fallout4Release.Fallout4) { EditorID = "Ammo1", ModelInfo = new byte[] { 9, 8, 7, 6 } });
        ammoRes.IsItm.ShouldBeFalse();
        ammoRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        var matoRes = EvaluateTwoMod(
            new MaterialType(new FormKey(Fallout4Esm, 0x000611), Fallout4Release.Fallout4) { EditorID = "Mat1", ModelData = new byte[] { 1, 2 } },
            new MaterialType(new FormKey(Fallout4Esm, 0x000611), Fallout4Release.Fallout4) { EditorID = "Mat1", ModelData = new byte[] { 3, 4 } });
        matoRes.IsItm.ShouldBeFalse();
        matoRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        var projRes = EvaluateTwoMod(
            new Projectile(new FormKey(Fallout4Esm, 0x000612), Fallout4Release.Fallout4) { EditorID = "Proj1", TextureFilesHashes = new byte[] { 1, 2 } },
            new Projectile(new FormKey(Fallout4Esm, 0x000612), Fallout4Release.Fallout4) { EditorID = "Proj1", TextureFilesHashes = new byte[] { 3, 4 } });
        projRes.IsItm.ShouldBeFalse();
        projRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);
    }

    [Fact]
    public void EditorId_PriorityRules_OverrideOnStandard_CriticalOnGmst_ChainedFormIdOnGmstAndDfob()
    {
        // Standard record EditorID -> cpOverride
        var weapFk = new FormKey(Fallout4Esm, 0x000700);
        var masterWeap = new Weapon(weapFk, Fallout4Release.Fallout4) { EditorID = "LaserA" };
        var targetWeap = new Weapon(weapFk, Fallout4Release.Fallout4) { EditorID = "LaserB" };
        var weapRes = EvaluateTwoMod(masterWeap, targetWeap);
        weapRes.IsItm.ShouldBeFalse();
        weapRes.ConflictAll.ShouldBe(SemanticConflictAll.Override);
        weapRes.ConflictThis.ShouldBe(SemanticConflictThis.Override);

        // Reverting override on EditorID across 3 mods -> preserved
        var revertRes = EvaluateThreeMod(masterWeap, targetWeap, new Weapon(weapFk, Fallout4Release.Fallout4) { EditorID = "LaserA" });
        revertRes.IsItm.ShouldBeFalse();
        revertRes.ConflictThis.ShouldBe(SemanticConflictThis.IdenticalToMasterWinsConflict);

        // GMST: EDID is cpCritical + case-insensitive, differing FormID -> DifferentFormIdBenignPreserved
        var gmstFkA = new FormKey(Fallout4Esm, 0x000710);
        var gmstFkB = new FormKey(TargetEsp, 0x000810);

        var masterGmst = new GameSettingString(gmstFkA, Fallout4Release.Fallout4) { EditorID = "sGreeting", Data = "Hello" };
        var diffEdidGmst = new GameSettingString(gmstFkA, Fallout4Release.Fallout4) { EditorID = "sFarewell", Data = "Hello" };
        var edidCritRes = EvaluateTwoMod(masterGmst, diffEdidGmst);
        edidCritRes.IsItm.ShouldBeFalse();
        edidCritRes.ConflictAll.ShouldBe(SemanticConflictAll.ConflictCritical);

        var diffFormIdGmst = new GameSettingString(gmstFkB, Fallout4Release.Fallout4) { EditorID = "sgreeting", Data = "Hello" };
        var diffFkRes = EvaluateTwoMod(masterGmst, diffFormIdGmst);
        diffFkRes.IsItm.ShouldBeFalse();
        diffFkRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);
        diffFkRes.Reason.ShouldBe(SemanticItmDecisionReason.DifferentFormIdBenignPreserved);

        var sameFormIdGmst = new GameSettingString(gmstFkA, Fallout4Release.Fallout4) { EditorID = "sGREETING", Data = "Hello" };
        EvaluateTwoMod(masterGmst, sameFormIdGmst).IsItm.ShouldBeTrue();

        // DFOB: EditorID chaining (cpFormID -> cpBenign) while retaining wbEDID (case-sensitive cpOverride)
        var dfobFkA = new FormKey(Fallout4Esm, 0x000720);
        var dfobFkB = new FormKey(TargetEsp, 0x000820);
        var objFk = new FormKey(Fallout4Esm, 0x000721);

        var masterDfob = new DefaultObject(dfobFkA, Fallout4Release.Fallout4)
        {
            EditorID = "DefaultObj_DO",
            Object = new FormLinkNullable<IFallout4MajorRecordGetter>(objFk)
        };
        var sameDfob = new DefaultObject(dfobFkA, Fallout4Release.Fallout4)
        {
            EditorID = "DefaultObj_DO",
            Object = new FormLinkNullable<IFallout4MajorRecordGetter>(objFk)
        };
        EvaluateTwoMod(masterDfob, sameDfob).IsItm.ShouldBeTrue();

        var diffFkDfob = new DefaultObject(dfobFkB, Fallout4Release.Fallout4)
        {
            EditorID = "DefaultObj_DO",
            Object = new FormLinkNullable<IFallout4MajorRecordGetter>(objFk)
        };
        var dfobDiffFkRes = EvaluateTwoMod(masterDfob, diffFkDfob);
        dfobDiffFkRes.IsItm.ShouldBeFalse();
        dfobDiffFkRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);
        dfobDiffFkRes.Reason.ShouldBe(SemanticItmDecisionReason.DifferentFormIdBenignPreserved);

        // DFOB.EDID uses wbEDID (wbStringKC, case-sensitive cpOverride)
        var caseDiffDfob = new DefaultObject(dfobFkA, Fallout4Release.Fallout4)
        {
            EditorID = "defaultobj_do",
            Object = new FormLinkNullable<IFallout4MajorRecordGetter>(objFk)
        };
        var dfobCaseRes = EvaluateTwoMod(masterDfob, caseDiffDfob);
        dfobCaseRes.IsItm.ShouldBeFalse();
        dfobCaseRes.ConflictAll.ShouldBe(SemanticConflictAll.Override);
    }

    [Fact]
    public void DefaultObjectManager_Objects_NormalIgnoreEmpty_OmissionIsItm_AdditionIsNotItm()
    {
        var fk = new FormKey(Fallout4Esm, 0x000730);
        var objA = new FormKey(Fallout4Esm, 0x000731);
        var objB = new FormKey(Fallout4Esm, 0x000732);
        var useA = new RecordType("AACT");
        var useB = new RecordType("ARMO");

        var master = new DefaultObjectManager(fk, Fallout4Release.Fallout4)
        {
            Objects =
            [
                new DefaultObjectUse { Use = useA, Object = objA.ToLink<IFallout4MajorRecordGetter>() },
                new DefaultObjectUse { Use = useB, Object = objB.ToLink<IFallout4MajorRecordGetter>() }
            ]
        };

        // Reordered -> ITM
        var reordered = new DefaultObjectManager(fk, Fallout4Release.Fallout4)
        {
            Objects =
            [
                new DefaultObjectUse { Use = useB, Object = objB.ToLink<IFallout4MajorRecordGetter>() },
                new DefaultObjectUse { Use = useA, Object = objA.ToLink<IFallout4MajorRecordGetter>() }
            ]
        };
        EvaluateTwoMod(master, reordered).IsItm.ShouldBeTrue();

        // Omitting an entry present in Master -> cpNormalIgnoreEmpty -> ITM
        var omitted = new DefaultObjectManager(fk, Fallout4Release.Fallout4)
        {
            Objects =
            [
                new DefaultObjectUse { Use = useA, Object = objA.ToLink<IFallout4MajorRecordGetter>() }
            ]
        };
        EvaluateTwoMod(master, omitted).IsItm.ShouldBeTrue();

        // Adding an entry absent from Master -> NOT ITM
        var masterSingle = new DefaultObjectManager(fk, Fallout4Release.Fallout4)
        {
            Objects =
            [
                new DefaultObjectUse { Use = useA, Object = objA.ToLink<IFallout4MajorRecordGetter>() }
            ]
        };
        EvaluateTwoMod(masterSingle, master).IsItm.ShouldBeFalse();
    }
}
