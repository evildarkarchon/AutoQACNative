using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Games.Skyrim.SemanticRules;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Shouldly;
using Xunit;

namespace AutoQACNative.Games.Skyrim.Tests.SemanticRules;

public sealed class SkyrimSortedArrayAndPriorityRulesTests
{
    private static readonly ModKey SkyrimEsm = ModKey.FromNameAndExtension("Skyrim.esm");
    private static readonly ModKey PatchA = ModKey.FromNameAndExtension("PatchA.esp");
    private static readonly ModKey TargetEsp = ModKey.FromNameAndExtension("Target.esp");

    private static ISemanticRuleRegistry BuildRegistry()
    {
        var builder = new SemanticRuleRegistryBuilder();
        SkyrimSortedArrayAndPriorityRules.Register(builder);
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
            [new SemanticChainEntry(master, SkyrimEsm)]);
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
                new SemanticChainEntry(origin, SkyrimEsm),
                new SemanticChainEntry(intermediate, PatchA)
            ]);
    }

    // -------------------------------------------------------------------------
    // 1. Registry build & metadata invariants (A.1 & A.5)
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

        // Explicit unsorted traps (FLST.LNAM & REFR.XLKR)
        registry.GetPropertyRule(typeof(IFormListGetter), nameof(IFormListGetter.Items))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Unsorted);
        registry.GetPropertyRule(typeof(IPlacedObjectGetter), nameof(IPlacedObjectGetter.LinkedReferences))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Unsorted);

        // Asymmetric XLKR sorted on ACHR and all 8 APlacedTrap types
        registry.GetPropertyRule(typeof(IPlacedNpcGetter), nameof(IPlacedNpcGetter.LinkedReferences))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Sorted);
        registry.GetPropertyRule(typeof(IPlacedArrowGetter), nameof(IAPlacedTrapGetter.LinkedReferences))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Sorted);
        registry.GetPropertyRule(typeof(IPlacedTrapGetter), nameof(IAPlacedTrapGetter.LinkedReferences))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Sorted);

        // Shared Keyword interface covers all 20 Skyrim keyworded types (including QuestAlias)
        registry.GetPropertyRule(typeof(IWeaponGetter), nameof(IKeywordedGetter<IKeywordGetter>.Keywords))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Sorted);
        registry.GetPropertyRule(typeof(IQuestAliasGetter), nameof(IQuestAliasGetter.Keywords))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Sorted);

        // Shared Model AlternateTextures across all 3 Mutagen model interfaces
        registry.GetPropertyRule(typeof(IModelGetter), nameof(IModelGetter.AlternateTextures))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Sorted);
        registry.GetPropertyRule(typeof(IModelBehaviorGetter), nameof(IModelBehaviorGetter.AlternateTextures))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Sorted);
        registry.GetPropertyRule(typeof(IModelBodyTextureGetter), nameof(IModelBodyTextureGetter.AlternateTextures))
            .ArrayOrdering.ShouldBe(SemanticArrayOrdering.Sorted);

        // Spot-check representative A.1 sorted arrays across the catalog
        (Type Type, string Prop)[] expectedSorted =
        [
            (typeof(IAVirtualMachineAdapterGetter), nameof(IAVirtualMachineAdapterGetter.Scripts)),
            (typeof(IScriptEntryGetter), nameof(IScriptEntryGetter.Properties)),
            (typeof(INpcGetter), nameof(INpcGetter.ActorEffect)),
            (typeof(IRaceGetter), nameof(IRaceGetter.ActorEffect)),
            (typeof(IContainerGetter), nameof(IContainerGetter.Items)),
            (typeof(INpcGetter), nameof(INpcGetter.Items)),
            (typeof(IQuestAliasGetter), nameof(IQuestAliasGetter.Items)),
            (typeof(IConstructibleObjectGetter), nameof(IConstructibleObjectGetter.Items)),
            (typeof(INpcGetter), nameof(INpcGetter.Attacks)),
            (typeof(IRaceGetter), nameof(IRaceGetter.Attacks)),
            (typeof(IPlacedObjectGetter), nameof(IPlacedObjectGetter.Reflections)),
            (typeof(IPlacedArrowGetter), nameof(IAPlacedTrapGetter.Reflections)),
            (typeof(IActivateParentsGetter), nameof(IActivateParentsGetter.Parents)),
            (typeof(IArmorAddonGetter), nameof(IArmorAddonGetter.AdditionalRaces)),
            (typeof(IBodyPartDataGetter), nameof(IBodyPartDataGetter.Parts)),
            (typeof(ICellGetter), nameof(ICellGetter.Regions)),
            (typeof(IClimateGetter), nameof(IClimateGetter.WeatherTypes)),
            (typeof(ICollisionLayerGetter), nameof(ICollisionLayerGetter.CollidesWith)),
            (typeof(IDefaultObjectManagerGetter), nameof(IDefaultObjectManagerGetter.Objects)),
            (typeof(IFactionGetter), nameof(IFactionGetter.Relations)),
            (typeof(IFactionGetter), nameof(IFactionGetter.Ranks)),
            (typeof(IHeadPartGetter), nameof(IHeadPartGetter.ExtraParts)),
            (typeof(IImpactDataSetGetter), nameof(IImpactDataSetGetter.Impacts)),
            (typeof(ILandscapeGetter), nameof(ILandscapeGetter.Layers)),
            (typeof(IAlphaLayerGetter), nameof(IAlphaLayerGetter.AlphaLayerData)),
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
            (typeof(ILandscapeTextureGetter), nameof(ILandscapeTextureGetter.Grasses)),
            (typeof(ILeveledItemGetter), nameof(ILeveledItemGetter.Entries)),
            (typeof(ILeveledNpcGetter), nameof(ILeveledNpcGetter.Entries)),
            (typeof(ILeveledSpellGetter), nameof(ILeveledSpellGetter.Entries)),
            (typeof(IMagicEffectGetter), nameof(IMagicEffectGetter.CounterEffects)),
            (typeof(IMagicEffectGetter), nameof(IMagicEffectGetter.Sounds)),
            (typeof(INavigationMeshInfoMapGetter), nameof(INavigationMeshInfoMapGetter.MapInfos)),
            (typeof(INavigationMapInfoGetter), nameof(INavigationMapInfoGetter.MergedTo)),
            (typeof(INavigationMapInfoGetter), nameof(INavigationMapInfoGetter.PreferredMerges)),
            (typeof(INavigationMapInfoGetter), nameof(INavigationMapInfoGetter.LinkedDoors)),
            (typeof(IPreferredPathingGetter), nameof(IPreferredPathingGetter.NavmeshTree)),
            (typeof(INavigationMeshDataGetter), nameof(INavigationMeshDataGetter.DoorTriangles)),
            (typeof(INpcGetter), nameof(INpcGetter.Factions)),
            (typeof(INpcGetter), nameof(INpcGetter.Perks)),
            (typeof(INpcGetter), nameof(INpcGetter.HeadParts)),
            (typeof(INpcSoundTypesGetter), nameof(INpcSoundTypesGetter.Types)),
            (typeof(INpcSoundTypeGetter), nameof(INpcSoundTypeGetter.Sounds)),
            (typeof(INpcGetter), nameof(INpcGetter.TintLayers)),
            (typeof(IOutfitGetter), nameof(IOutfitGetter.Items)),
            (typeof(IPerkScriptFragmentsGetter), nameof(IPerkScriptFragmentsGetter.Fragments)),
            (typeof(IPerkGetter), nameof(IPerkGetter.Effects)),
            (typeof(IAPerkEffectGetter), nameof(IAPerkEffectGetter.Conditions)),
            (typeof(IQuestAdapterGetter), nameof(IQuestAdapterGetter.Fragments)),
            (typeof(IQuestAdapterGetter), nameof(IQuestAdapterGetter.Aliases)),
            (typeof(IQuestFragmentAliasGetter), nameof(IQuestFragmentAliasGetter.Scripts)),
            (typeof(IQuestGetter), nameof(IQuestGetter.Stages)),
            (typeof(IQuestGetter), nameof(IQuestGetter.Objectives)),
            (typeof(IRaceGetter), nameof(IRaceGetter.MovementTypeNames)),
            (typeof(IRaceGetter), nameof(IRaceGetter.Hairs)),
            (typeof(IRaceGetter), nameof(IRaceGetter.Eyes)),
            (typeof(IRaceGetter), nameof(IRaceGetter.MovementTypes)),
            (typeof(IRaceGetter), nameof(IRaceGetter.EquipmentSlots)),
            (typeof(IHeadDataGetter), nameof(IHeadDataGetter.HeadParts)),
            (typeof(IHeadDataGetter), nameof(IHeadDataGetter.RacePresets)),
            (typeof(IHeadDataGetter), nameof(IHeadDataGetter.AvailableHairColors)),
            (typeof(IHeadDataGetter), nameof(IHeadDataGetter.FaceDetails)),
            (typeof(IPlacedObjectGetter), nameof(IPlacedObjectGetter.LinkedRooms)),
            (typeof(IPlacedObjectGetter), nameof(IPlacedObjectGetter.LitWater)),
            (typeof(IRegionGrassesGetter), nameof(IRegionGrassesGetter.Grasses)),
            (typeof(IRegionWeatherGetter), nameof(IRegionWeatherGetter.Weathers)),
            (typeof(IRegionSoundsGetter), nameof(IRegionSoundsGetter.Sounds)),
            (typeof(ISceneScriptFragmentsGetter), nameof(ISceneScriptFragmentsGetter.PhaseFragments)),
            (typeof(IWeatherGetter), nameof(IWeatherGetter.SkyStatics)),
        ];

        foreach (var (type, prop) in expectedSorted)
        {
            registry.GetPropertyRule(type, prop)
                .ArrayOrdering
                .ShouldBe(SemanticArrayOrdering.Sorted, $"Expected {type.Name}.{prop} to be Sorted");
        }
    }

    // -------------------------------------------------------------------------
    // 2. A.1 Unsorted Array Traps (FLST.LNAM & REFR.XLKR) vs Sorted XLKR
    // -------------------------------------------------------------------------

    [Fact]
    public void FormList_Items_Reordered_IsNotItm()
    {
        var fk = new FormKey(SkyrimEsm, 0x000100);
        var a = new FormKey(SkyrimEsm, 0x000200);
        var b = new FormKey(SkyrimEsm, 0x000201);

        var master = new FormList(fk, SkyrimRelease.SkyrimSE) { EditorID = "TestList" };
        master.Items.Add(a.ToLink<ISkyrimMajorRecordGetter>());
        master.Items.Add(b.ToLink<ISkyrimMajorRecordGetter>());

        var target = new FormList(fk, SkyrimRelease.SkyrimSE) { EditorID = "TestList" };
        target.Items.Add(b.ToLink<ISkyrimMajorRecordGetter>());
        target.Items.Add(a.ToLink<ISkyrimMajorRecordGetter>());

        var result = EvaluateTwoMod(master, target);
        result.IsItm.ShouldBeFalse();
    }

    [Fact]
    public void PlacedObject_LinkedReferences_Reordered_IsNotItm()
    {
        var fk = new FormKey(SkyrimEsm, 0x000101);
        var kwA = new FormKey(SkyrimEsm, 0x000300);
        var kwB = new FormKey(SkyrimEsm, 0x000301);
        var refA = new FormKey(SkyrimEsm, 0x000310);
        var refB = new FormKey(SkyrimEsm, 0x000311);

        var master = new PlacedObject(fk, SkyrimRelease.SkyrimSE);
        master.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwA.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refA.ToLink<IPlacedGetter>() });
        master.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwB.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refB.ToLink<IPlacedGetter>() });

        var target = new PlacedObject(fk, SkyrimRelease.SkyrimSE);
        target.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwB.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refB.ToLink<IPlacedGetter>() });
        target.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwA.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refA.ToLink<IPlacedGetter>() });

        var result = EvaluateTwoMod(master, target);
        result.IsItm.ShouldBeFalse();
    }

    [Fact]
    public void PlacedNpc_And_PlacedTrap_LinkedReferences_Reordered_IsItm()
    {
        var fkNpc = new FormKey(SkyrimEsm, 0x000102);
        var fkArrow = new FormKey(SkyrimEsm, 0x000103);
        var kwA = new FormKey(SkyrimEsm, 0x000300);
        var kwB = new FormKey(SkyrimEsm, 0x000301);
        var refA = new FormKey(SkyrimEsm, 0x000310);
        var refB = new FormKey(SkyrimEsm, 0x000311);

        var masterNpc = new PlacedNpc(fkNpc, SkyrimRelease.SkyrimSE);
        masterNpc.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwA.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refA.ToLink<IPlacedGetter>() });
        masterNpc.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwB.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refB.ToLink<IPlacedGetter>() });

        var targetNpc = new PlacedNpc(fkNpc, SkyrimRelease.SkyrimSE);
        targetNpc.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwB.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refB.ToLink<IPlacedGetter>() });
        targetNpc.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwA.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refA.ToLink<IPlacedGetter>() });

        EvaluateTwoMod(masterNpc, targetNpc).IsItm.ShouldBeTrue();

        var masterArrow = new PlacedArrow(fkArrow, SkyrimRelease.SkyrimSE);
        masterArrow.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwA.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refA.ToLink<IPlacedGetter>() });
        masterArrow.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwB.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refB.ToLink<IPlacedGetter>() });

        var targetArrow = new PlacedArrow(fkArrow, SkyrimRelease.SkyrimSE);
        targetArrow.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwB.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refB.ToLink<IPlacedGetter>() });
        targetArrow.LinkedReferences.Add(new LinkedReferences { KeywordOrReference = kwA.ToLink<IKeywordLinkedReferenceGetter>(), Reference = refA.ToLink<IPlacedGetter>() });

        EvaluateTwoMod(masterArrow, targetArrow).IsItm.ShouldBeTrue();
    }

    // -------------------------------------------------------------------------
    // 3. A.1 Sorted Arrays End-to-End Parity Tests
    // -------------------------------------------------------------------------

    [Fact]
    public void Keywords_ReorderedOnWeapon_IsItm_WhenChanged_IsNotItm()
    {
        var fk = new FormKey(SkyrimEsm, 0x000400);
        var kw1 = new FormKey(SkyrimEsm, 0x000401);
        var kw2 = new FormKey(SkyrimEsm, 0x000402);
        var kw3 = new FormKey(SkyrimEsm, 0x000403);

        var master = new Weapon(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestSword",
            Keywords = [kw1.ToLink<IKeywordGetter>(), kw2.ToLink<IKeywordGetter>()]
        };

        var reordered = new Weapon(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestSword",
            Keywords = [kw2.ToLink<IKeywordGetter>(), kw1.ToLink<IKeywordGetter>()]
        };

        var modified = new Weapon(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestSword",
            Keywords = [kw2.ToLink<IKeywordGetter>(), kw3.ToLink<IKeywordGetter>()]
        };

        EvaluateTwoMod(master, reordered).IsItm.ShouldBeTrue();
        EvaluateTwoMod(master, modified).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void VirtualMachineAdapter_ScriptsAndProperties_Reordered_IsItm()
    {
        var fk = new FormKey(SkyrimEsm, 0x000410);

        var master = new Mutagen.Bethesda.Skyrim.Activator(fk, SkyrimRelease.SkyrimSE)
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
                            new ScriptIntProperty { Name = "PropB", Data = 2 }
                        ]
                    },
                    new ScriptEntry { Name = "BetaScript" }
                ]
            }
        };

        var target = new Mutagen.Bethesda.Skyrim.Activator(fk, SkyrimRelease.SkyrimSE)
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
                            new ScriptIntProperty { Name = "PropB", Data = 2 },
                            new ScriptIntProperty { Name = "PropA", Data = 1 }
                        ]
                    }
                ]
            }
        };

        EvaluateTwoMod(master, target).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void Model_AlternateTextures_Reordered_IsItm()
    {
        var fk = new FormKey(SkyrimEsm, 0x000420);
        var tx1 = new FormKey(SkyrimEsm, 0x000421);
        var tx2 = new FormKey(SkyrimEsm, 0x000422);

        var master = new Static(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestStatic",
            Model = new Model
            {
                AlternateTextures =
                [
                    new AlternateTexture { Name = "MeshA", Index = 0, NewTexture = tx1.ToLink<ITextureSetGetter>() },
                    new AlternateTexture { Name = "MeshB", Index = 1, NewTexture = tx2.ToLink<ITextureSetGetter>() }
                ]
            }
        };

        var target = new Static(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestStatic",
            Model = new Model
            {
                AlternateTextures =
                [
                    new AlternateTexture { Name = "MeshB", Index = 1, NewTexture = tx2.ToLink<ITextureSetGetter>() },
                    new AlternateTexture { Name = "MeshA", Index = 0, NewTexture = tx1.ToLink<ITextureSetGetter>() }
                ]
            }
        };

        EvaluateTwoMod(master, target).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void Container_Items_WithDuplicatePrimaryKeyAndExSortKey_Reordered_IsItm()
    {
        var fk = new FormKey(SkyrimEsm, 0x000430);
        var itemFk = new FormKey(SkyrimEsm, 0x000431);

        var master = new Container(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestChest",
            Items =
            [
                new ContainerEntry { Item = new ContainerItem { Item = itemFk.ToLink<IItemGetter>(), Count = 1 } },
                new ContainerEntry { Item = new ContainerItem { Item = itemFk.ToLink<IItemGetter>(), Count = 5 } }
            ]
        };

        var target = new Container(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestChest",
            Items =
            [
                new ContainerEntry { Item = new ContainerItem { Item = itemFk.ToLink<IItemGetter>(), Count = 5 } },
                new ContainerEntry { Item = new ContainerItem { Item = itemFk.ToLink<IItemGetter>(), Count = 1 } }
            ]
        };

        EvaluateTwoMod(master, target).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void LeveledItem_Entries_WithExSortKeyCount_Reordered_IsItm()
    {
        var fk = new FormKey(SkyrimEsm, 0x000440);
        var itemFk = new FormKey(SkyrimEsm, 0x000441);

        var master = new LeveledItem(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestLvli",
            Entries =
            [
                new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Reference = itemFk.ToLink<IItemGetter>(), Count = 1 } },
                new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Reference = itemFk.ToLink<IItemGetter>(), Count = 3 } }
            ]
        };

        var target = new LeveledItem(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestLvli",
            Entries =
            [
                new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Reference = itemFk.ToLink<IItemGetter>(), Count = 3 } },
                new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Reference = itemFk.ToLink<IItemGetter>(), Count = 1 } }
            ]
        };

        EvaluateTwoMod(master, target).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void Location_SortedBenignArrays_AndNestedCoordinates_Reordered_IsItm()
    {
        var fk = new FormKey(SkyrimEsm, 0x000450);
        var actorA = new FormKey(SkyrimEsm, 0x000451);
        var actorB = new FormKey(SkyrimEsm, 0x000452);
        var refA = new FormKey(SkyrimEsm, 0x000453);
        var refB = new FormKey(SkyrimEsm, 0x000454);
        var worldFk = new FormKey(SkyrimEsm, 0x000455);

        var master = new Location(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestLoc",
            UniqueActorReferencesAdded =
            [
                new UniqueActorReference { Actor = actorA.ToLink<INpcGetter>(), Ref = refA.ToLink<IPlacedNpcGetter>() },
                new UniqueActorReference { Actor = actorB.ToLink<INpcGetter>(), Ref = refB.ToLink<IPlacedNpcGetter>() }
            ],
            WorldspaceCellsAdded =
            [
                new LocationCoordinate
                {
                    Location = worldFk.ToLink<IComplexLocationGetter>(),
                    Coordinates = [new P2Int16(1, 2), new P2Int16(-3, 5)]
                }
            ]
        };

        var target = new Location(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestLoc",
            UniqueActorReferencesAdded =
            [
                new UniqueActorReference { Actor = actorB.ToLink<INpcGetter>(), Ref = refB.ToLink<IPlacedNpcGetter>() },
                new UniqueActorReference { Actor = actorA.ToLink<INpcGetter>(), Ref = refA.ToLink<IPlacedNpcGetter>() }
            ],
            WorldspaceCellsAdded =
            [
                new LocationCoordinate
                {
                    Location = worldFk.ToLink<IComplexLocationGetter>(),
                    Coordinates = [new P2Int16(-3, 5), new P2Int16(1, 2)]
                }
            ]
        };

        EvaluateTwoMod(master, target).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void Race_FlattenedSkillBoosts_Reordered_IsItm_WhenChanged_IsNotItm()
    {
        var fk = new FormKey(SkyrimEsm, 0x000460);

        var master = new Race(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestRace",
            SkillBoost0 = new SkillBoost { Skill = ActorValue.OneHanded, Boost = 10 },
            SkillBoost1 = new SkillBoost { Skill = ActorValue.Block, Boost = 5 },
            SkillBoost2 = new SkillBoost { Skill = ActorValue.None, Boost = 0 },
            SkillBoost3 = new SkillBoost { Skill = ActorValue.None, Boost = 0 },
            SkillBoost4 = new SkillBoost { Skill = ActorValue.None, Boost = 0 },
            SkillBoost5 = new SkillBoost { Skill = ActorValue.None, Boost = 0 },
            SkillBoost6 = new SkillBoost { Skill = ActorValue.None, Boost = 0 },
        };

        var reordered = new Race(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestRace",
            SkillBoost0 = new SkillBoost { Skill = ActorValue.None, Boost = 0 },
            SkillBoost1 = new SkillBoost { Skill = ActorValue.Block, Boost = 5 },
            SkillBoost2 = new SkillBoost { Skill = ActorValue.None, Boost = 0 },
            SkillBoost3 = new SkillBoost { Skill = ActorValue.OneHanded, Boost = 10 },
            SkillBoost4 = new SkillBoost { Skill = ActorValue.None, Boost = 0 },
            SkillBoost5 = new SkillBoost { Skill = ActorValue.None, Boost = 0 },
            SkillBoost6 = new SkillBoost { Skill = ActorValue.None, Boost = 0 },
        };

        var modified = new Race(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestRace",
            SkillBoost0 = new SkillBoost { Skill = ActorValue.Block, Boost = 5 },
            SkillBoost1 = new SkillBoost { Skill = ActorValue.OneHanded, Boost = 15 },
            SkillBoost2 = new SkillBoost { Skill = ActorValue.None, Boost = 0 },
            SkillBoost3 = new SkillBoost { Skill = ActorValue.None, Boost = 0 },
            SkillBoost4 = new SkillBoost { Skill = ActorValue.None, Boost = 0 },
            SkillBoost5 = new SkillBoost { Skill = ActorValue.None, Boost = 0 },
            SkillBoost6 = new SkillBoost { Skill = ActorValue.None, Boost = 0 },
        };

        EvaluateTwoMod(master, reordered).IsItm.ShouldBeTrue();
        EvaluateTwoMod(master, modified).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Scene_PhaseFragments_ReorderedWith32BitPhaseIndexReconstruction_IsItm()
    {
        var fk = new FormKey(SkyrimEsm, 0x000470);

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

        var master = new Scene(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestScene",
            VirtualMachineAdapter = new SceneAdapter
            {
                ScriptFragments = new SceneScriptFragments
                {
                    PhaseFragments = [fragA, fragB]
                }
            }
        };

        var target = new Scene(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestScene",
            VirtualMachineAdapter = new SceneAdapter
            {
                ScriptFragments = new SceneScriptFragments
                {
                    PhaseFragments = [fragB.DeepCopy(), fragA.DeepCopy()]
                }
            }
        };

        EvaluateTwoMod(master, target).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void Perk_EffectsAndConditions_Reordered_IsItm()
    {
        var fk = new FormKey(SkyrimEsm, 0x000480);
        var spellA = new FormKey(SkyrimEsm, 0x000481);
        var questA = new FormKey(SkyrimEsm, 0x000482);

        var effAbility = new PerkAbilityEffect
        {
            Rank = 0,
            Priority = 1,
            Ability = spellA.ToLink<ISpellGetter>(),
            Conditions =
            [
                new PerkCondition { RunOnTabIndex = 0 },
                new PerkCondition { RunOnTabIndex = 1 }
            ]
        };
        var effQuest = new PerkQuestEffect
        {
            Rank = 0,
            Priority = 2,
            Quest = questA.ToLink<IQuestGetter>(),
            Stage = 10,
            Unknown = new byte[] { 0x01, 0x00, 0x00 }
        };

        var master = new Perk(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestPerk",
            Effects = [effAbility, effQuest]
        };

        var effAbilityReordered = effAbility.DeepCopy();
        effAbilityReordered.Conditions.Clear();
        effAbilityReordered.Conditions.Add(new PerkCondition { RunOnTabIndex = 1 });
        effAbilityReordered.Conditions.Add(new PerkCondition { RunOnTabIndex = 0 });

        var target = new Perk(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestPerk",
            Effects = [effQuest.DeepCopy(), effAbilityReordered]
        };

        EvaluateTwoMod(master, target).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void Landscape_LayersAndAlphaLayerData_Reordered_IsItm()
    {
        var fk = new FormKey(SkyrimEsm, 0x000490);
        var texA = new FormKey(SkyrimEsm, 0x000491);
        var texB = new FormKey(SkyrimEsm, 0x000492);

        var layer0 = new AlphaLayer
        {
            Header = new LayerHeader { Texture = texA.ToLink<ILandscapeTextureGetter>(), Quadrant = Quadrant.BottomLeft, LayerNumber = 0 },
            AlphaLayerData =
            [
                new AlphaLayerData { Position = 10, Opacity = 0.5f },
                new AlphaLayerData { Position = 34, Opacity = 0.75f }
            ]
        };
        var layer1 = new AlphaLayer
        {
            Header = new LayerHeader { Texture = texB.ToLink<ILandscapeTextureGetter>(), Quadrant = Quadrant.TopRight, LayerNumber = 1 },
            AlphaLayerData =
            [
                new AlphaLayerData { Position = 5, Opacity = 1.0f }
            ]
        };

        var master = new Landscape(fk, SkyrimRelease.SkyrimSE) { Layers = [layer0, layer1] };

        var layer0Reordered = layer0.DeepCopy();
        layer0Reordered.AlphaLayerData =
        [
            new AlphaLayerData { Position = 34, Opacity = 0.75f },
            new AlphaLayerData { Position = 10, Opacity = 0.5f }
        ];
        var target = new Landscape(fk, SkyrimRelease.SkyrimSE) { Layers = [layer1.DeepCopy(), layer0Reordered] };

        EvaluateTwoMod(master, target).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void NavigationMesh_DoorTriangles_And_NavMeshInfoMap_SortedArrays_Reordered_IsItm()
    {
        var navmFk = new FormKey(SkyrimEsm, 0x0004A0);
        var doorA = new FormKey(SkyrimEsm, 0x0004A1);
        var doorB = new FormKey(SkyrimEsm, 0x0004A2);

        var masterNavm = new NavigationMesh(navmFk, SkyrimRelease.SkyrimSE)
        {
            Data = new NavigationMeshData
            {
                DoorTriangles =
                [
                    new DoorTriangle { TriangleBeforeDoor = 1, Door = doorA.ToLink<IPlacedObjectGetter>() },
                    new DoorTriangle { TriangleBeforeDoor = 5, Door = doorB.ToLink<IPlacedObjectGetter>() }
                ]
            }
        };

        var targetNavm = new NavigationMesh(navmFk, SkyrimRelease.SkyrimSE)
        {
            Data = new NavigationMeshData
            {
                DoorTriangles =
                [
                    new DoorTriangle { TriangleBeforeDoor = 5, Door = doorB.ToLink<IPlacedObjectGetter>() },
                    new DoorTriangle { TriangleBeforeDoor = 1, Door = doorA.ToLink<IPlacedObjectGetter>() }
                ]
            }
        };

        EvaluateTwoMod(masterNavm, targetNavm).IsItm.ShouldBeTrue();

        var naviFk = new FormKey(SkyrimEsm, 0x0004B0);
        var nav1 = new FormKey(SkyrimEsm, 0x0004B1);
        var nav2 = new FormKey(SkyrimEsm, 0x0004B2);

        var masterNavi = new NavigationMeshInfoMap(naviFk, SkyrimRelease.SkyrimSE)
        {
            MapInfos =
            [
                new NavigationMapInfo
                {
                    NavigationMesh = nav1.ToLink<INavigationMeshGetter>(),
                    MergedTo = [nav1.ToLink<INavigationMeshGetter>(), nav2.ToLink<INavigationMeshGetter>()],
                    PreferredMerges = [nav1.ToLink<INavigationMeshGetter>(), nav2.ToLink<INavigationMeshGetter>()],
                    LinkedDoors =
                    [
                        new LinkedDoor { Unknown = 11, Door = doorA.ToLink<IPlacedObjectGetter>() },
                        new LinkedDoor { Unknown = 22, Door = doorB.ToLink<IPlacedObjectGetter>() }
                    ]
                },
                new NavigationMapInfo { NavigationMesh = nav2.ToLink<INavigationMeshGetter>() }
            ],
            PreferredPathing = new PreferredPathing
            {
                NavmeshTree =
                [
                    new NavmeshNode { NavMesh = nav1.ToLink<INavigationMeshGetter>(), NodeIndex = 1 },
                    new NavmeshNode { NavMesh = nav2.ToLink<INavigationMeshGetter>(), NodeIndex = 2 }
                ]
            }
        };

        var targetNavi = new NavigationMeshInfoMap(naviFk, SkyrimRelease.SkyrimSE)
        {
            MapInfos =
            [
                new NavigationMapInfo { NavigationMesh = nav2.ToLink<INavigationMeshGetter>() },
                new NavigationMapInfo
                {
                    NavigationMesh = nav1.ToLink<INavigationMeshGetter>(),
                    MergedTo = [nav2.ToLink<INavigationMeshGetter>(), nav1.ToLink<INavigationMeshGetter>()],
                    PreferredMerges = [nav2.ToLink<INavigationMeshGetter>(), nav1.ToLink<INavigationMeshGetter>()],
                    LinkedDoors =
                    [
                        new LinkedDoor { Unknown = 22, Door = doorB.ToLink<IPlacedObjectGetter>() },
                        new LinkedDoor { Unknown = 11, Door = doorA.ToLink<IPlacedObjectGetter>() }
                    ]
                }
            ],
            PreferredPathing = new PreferredPathing
            {
                NavmeshTree =
                [
                    new NavmeshNode { NavMesh = nav2.ToLink<INavigationMeshGetter>(), NodeIndex = 2 },
                    new NavmeshNode { NavMesh = nav1.ToLink<INavigationMeshGetter>(), NodeIndex = 1 }
                ]
            }
        };

        EvaluateTwoMod(masterNavi, targetNavi).IsItm.ShouldBeTrue();
    }

    // -------------------------------------------------------------------------
    // 4. A.5.2 cpBenignIfAdded — ALL 10 Placed Reference Types (XLRL)
    // -------------------------------------------------------------------------

    public static IEnumerable<object[]> AllTenPlacedRefFactories()
    {
        yield return ["REFR", (Func<FormKey, IPlaced>)(fk => new PlacedObject(fk, SkyrimRelease.SkyrimSE))];
        yield return ["ACHR", (Func<FormKey, IPlaced>)(fk => new PlacedNpc(fk, SkyrimRelease.SkyrimSE))];
        yield return ["PARW", (Func<FormKey, IPlaced>)(fk => new PlacedArrow(fk, SkyrimRelease.SkyrimSE))];
        yield return ["PBAR", (Func<FormKey, IPlaced>)(fk => new PlacedBarrier(fk, SkyrimRelease.SkyrimSE))];
        yield return ["PBEA", (Func<FormKey, IPlaced>)(fk => new PlacedBeam(fk, SkyrimRelease.SkyrimSE))];
        yield return ["PCON", (Func<FormKey, IPlaced>)(fk => new PlacedCone(fk, SkyrimRelease.SkyrimSE))];
        yield return ["PFLA", (Func<FormKey, IPlaced>)(fk => new PlacedFlame(fk, SkyrimRelease.SkyrimSE))];
        yield return ["PGRE", (Func<FormKey, IPlaced>)(fk => new PlacedTrap(fk, SkyrimRelease.SkyrimSE))];
        yield return ["PHZD", (Func<FormKey, IPlaced>)(fk => new PlacedHazard(fk, SkyrimRelease.SkyrimSE))];
        yield return ["PMIS", (Func<FormKey, IPlaced>)(fk => new PlacedMissile(fk, SkyrimRelease.SkyrimSE))];
    }

    [Theory]
    [MemberData(nameof(AllTenPlacedRefFactories))]
    public void PlacedRef_Xlrl_BenignIfAdded_AddedModifiedRemoved_AcrossAllTenTypes(
        string signature,
        Func<FormKey, IPlaced> createPlaced)
    {
        var fk = new FormKey(SkyrimEsm, 0x000500);
        var locA = new FormKey(SkyrimEsm, 0x000501);
        var locB = new FormKey(SkyrimEsm, 0x000502);

        // 1. Added in override (Master lacks XLRL, Target adds LocA) -> ITM (ctIdenticalToMaster)
        var masterAbsent = createPlaced(fk);
        var targetAdded = createPlaced(fk);
        targetAdded.LocationReference.SetTo(locA);

        var addedResult = EvaluateTwoMod(masterAbsent, targetAdded);
        addedResult.IsItm.ShouldBeTrue($"{signature}: adding XLRL in override must be ITM");
        addedResult.ConflictThis.ShouldBe(SemanticConflictThis.IdenticalToMaster);

        // 2. Modified in override (Master LocA, Target LocB) -> NOT ITM
        var masterLocA = createPlaced(fk);
        masterLocA.LocationReference.SetTo(locA);
        var targetLocB = createPlaced(fk);
        targetLocB.LocationReference.SetTo(locB);

        var modifiedResult = EvaluateTwoMod(masterLocA, targetLocB);
        modifiedResult.IsItm.ShouldBeFalse($"{signature}: modifying XLRL in override must NOT be ITM");

        // 3. Removed in override (Master LocA, Target clears XLRL) -> NOT ITM
        var targetRemoved = createPlaced(fk);

        var removedResult = EvaluateTwoMod(masterLocA, targetRemoved);
        removedResult.IsItm.ShouldBeFalse($"{signature}: removing XLRL in override must NOT be ITM");

        // 4. 3-mod chain: Origin LocA -> Inter LocB -> Target reverts to LocA -> NOT ITM (RevertingOverridePreserved)
        var interLocB = createPlaced(fk);
        interLocB.LocationReference.SetTo(locB);
        var targetRevertLocA = createPlaced(fk);
        targetRevertLocA.LocationReference.SetTo(locA);
        var threeModRevert = EvaluateThreeMod(masterLocA, interLocB, targetRevertLocA);
        threeModRevert.IsItm.ShouldBeFalse($"{signature}: reverting XLRL override across 3 mods must NOT be ITM");
        threeModRevert.ConflictThis.ShouldBe(SemanticConflictThis.IdenticalToMasterWinsConflict);

        // 5. 3-mod chain: Origin absent -> Inter LocA -> Target LocA -> ITM (wbConflict.pas:579-586)
        var interLocA = createPlaced(fk);
        interLocA.LocationReference.SetTo(locA);
        var threeModSame = EvaluateThreeMod(masterAbsent, interLocA, targetAdded);
        threeModSame.IsItm.ShouldBeTrue($"{signature}: identical XLRL added by Inter and Target must be ITM");
    }

    // -------------------------------------------------------------------------
    // 5. A.5.1, A.5.3, A.5.4 — AllowBenignConflictRemoval, cpBenign, cpOverride,
    //    cpCritical, cpFormID, cpNormalIgnoreEmpty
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
        registry.GetRecordRule(typeof(ILandscapeGetter)).AllowBenignConflictRemoval.ShouldBeFalse();
        registry.GetRecordRule(typeof(IWorldspaceGetter)).AllowBenignConflictRemoval.ShouldBeFalse();
    }

    [Fact]
    public void BenignFields_OnNonNavmRecords_ProduceConflictBenignAndAreNotItm()
    {
        // OBND on standard IObjectBoundedGetter (Weapon)
        var weapFk = new FormKey(SkyrimEsm, 0x000600);
        var masterWeap = new Weapon(weapFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "IronSword",
            ObjectBounds = new ObjectBounds { First = new P3Int16(0, 0, 0), Second = new P3Int16(10, 10, 10) }
        };
        var targetWeap = new Weapon(weapFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "IronSword",
            ObjectBounds = new ObjectBounds { First = new P3Int16(0, 0, 0), Second = new P3Int16(20, 20, 20) }
        };
        var obndRes = EvaluateTwoMod(masterWeap, targetWeap);
        obndRes.IsItm.ShouldBeFalse();
        obndRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // OBND on IObjectBoundedOptionalGetter-only record (SoulGem)
        var slgmFk = new FormKey(SkyrimEsm, 0x000601);
        var masterGem = new SoulGem(slgmFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "Gem1",
            ObjectBounds = new ObjectBounds { First = new P3Int16(0, 0, 0), Second = new P3Int16(1, 1, 1) }
        };
        var targetGem = new SoulGem(slgmFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "Gem1",
            ObjectBounds = new ObjectBounds { First = new P3Int16(0, 0, 0), Second = new P3Int16(2, 2, 2) }
        };
        var slgmRes = EvaluateTwoMod(masterGem, targetGem);
        slgmRes.IsItm.ShouldBeFalse();
        slgmRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // FLST.EDID (cpBenign)
        var flstFk = new FormKey(SkyrimEsm, 0x000602);
        var masterFlst = new FormList(flstFk, SkyrimRelease.SkyrimSE) { EditorID = "ListA" };
        var targetFlst = new FormList(flstFk, SkyrimRelease.SkyrimSE) { EditorID = "ListB" };
        var flstRes = EvaluateTwoMod(masterFlst, targetFlst);
        flstRes.IsItm.ShouldBeFalse();
        flstRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // LCTN CK-computed array (cpBenign)
        var lctnFk = new FormKey(SkyrimEsm, 0x000603);
        var refFk = new FormKey(SkyrimEsm, 0x000604);
        var masterLctn = new Location(lctnFk, SkyrimRelease.SkyrimSE) { EditorID = "Loc1" };
        var targetLctn = new Location(lctnFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "Loc1",
            InitiallyDisabledReferencesAdded = [refFk.ToLink<IPlacedGetter>()]
        };
        var lctnRes = EvaluateTwoMod(masterLctn, targetLctn);
        lctnRes.IsItm.ShouldBeFalse();
        lctnRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // CELL.XWCN / XWCS raw-byte counters (cpBenign)
        var cellFk = new FormKey(SkyrimEsm, 0x000605);
        var masterCell = new Cell(cellFk, SkyrimRelease.SkyrimSE) { XWCN = new byte[] { 1, 0, 0, 0 } };
        var targetCell = new Cell(cellFk, SkyrimRelease.SkyrimSE) { XWCN = new byte[] { 2, 0, 0, 0 } };
        var cellRes = EvaluateTwoMod(masterCell, targetCell);
        cellRes.IsItm.ShouldBeFalse();
        cellRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // INFO.PNAM PreviousDialog (cpBenign)
        var infoFk = new FormKey(SkyrimEsm, 0x000606);
        var prevA = new FormKey(SkyrimEsm, 0x000607);
        var prevB = new FormKey(SkyrimEsm, 0x000608);
        var masterInfo = new DialogResponses(infoFk, SkyrimRelease.SkyrimSE) { PreviousDialog = new FormLinkNullable<IDialogResponsesGetter>(prevA) };
        var targetInfo = new DialogResponses(infoFk, SkyrimRelease.SkyrimSE) { PreviousDialog = new FormLinkNullable<IDialogResponsesGetter>(prevB) };
        var infoRes = EvaluateTwoMod(masterInfo, targetInfo);
        infoRes.IsItm.ShouldBeFalse();
        infoRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // SMBN.SNAM PreviousSibling (cpBenign)
        var smbnFk = new FormKey(SkyrimEsm, 0x000609);
        var masterSmbn = new StoryManagerBranchNode(smbnFk, SkyrimRelease.SkyrimSE) { PreviousSibling = new FormLinkNullable<IAStoryManagerNodeGetter>(prevA) };
        var targetSmbn = new StoryManagerBranchNode(smbnFk, SkyrimRelease.SkyrimSE) { PreviousSibling = new FormLinkNullable<IAStoryManagerNodeGetter>(prevB) };
        var smbnRes = EvaluateTwoMod(masterSmbn, targetSmbn);
        smbnRes.IsItm.ShouldBeFalse();
        smbnRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // WRLD.MHDT MaxHeight (cpBenign)
        var wrldFk = new FormKey(SkyrimEsm, 0x00060A);
        var masterWrld = new Worldspace(wrldFk, SkyrimRelease.SkyrimSE)
        {
            MaxHeight = new WorldspaceMaxHeight { Min = new P2Int16(0, 0), Max = new P2Int16(1, 1), CellData = new byte[] { 1 } }
        };
        var targetWrld = new Worldspace(wrldFk, SkyrimRelease.SkyrimSE)
        {
            MaxHeight = new WorldspaceMaxHeight { Min = new P2Int16(0, 0), Max = new P2Int16(1, 1), CellData = new byte[] { 2 } }
        };
        var wrldRes = EvaluateTwoMod(masterWrld, targetWrld);
        wrldRes.IsItm.ShouldBeFalse();
        wrldRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);
    }

    [Fact]
    public void EditorId_PriorityRules_OverrideOnStandard_CriticalOnGmst_BenignOnFlst()
    {
        // Standard record EditorID -> cpOverride
        var weapFk = new FormKey(SkyrimEsm, 0x000700);
        var masterWeap = new Weapon(weapFk, SkyrimRelease.SkyrimSE) { EditorID = "SwordA" };
        var targetWeap = new Weapon(weapFk, SkyrimRelease.SkyrimSE) { EditorID = "SwordB" };
        var weapRes = EvaluateTwoMod(masterWeap, targetWeap);
        weapRes.IsItm.ShouldBeFalse();
        weapRes.ConflictAll.ShouldBe(SemanticConflictAll.Override);
        weapRes.ConflictThis.ShouldBe(SemanticConflictThis.Override);

        // Reverting override on EditorID across 3 mods -> preserved
        var revertRes = EvaluateThreeMod(masterWeap, targetWeap, new Weapon(weapFk, SkyrimRelease.SkyrimSE) { EditorID = "SwordA" });
        revertRes.IsItm.ShouldBeFalse();
        revertRes.ConflictThis.ShouldBe(SemanticConflictThis.IdenticalToMasterWinsConflict);

        // GMST EditorID -> cpCritical, and differing FormID -> cpBenign preserved (DifferentFormIdBenignPreserved)
        var gmstFkA = new FormKey(SkyrimEsm, 0x000710);
        var gmstFkB = new FormKey(TargetEsp, 0x000810);

        var masterGmst = new GameSettingString(gmstFkA, SkyrimRelease.SkyrimSE) { EditorID = "sGreeting", Data = "Hello" };
        var diffEdidGmst = new GameSettingString(gmstFkA, SkyrimRelease.SkyrimSE) { EditorID = "sFarewell", Data = "Hello" };
        var edidCritRes = EvaluateTwoMod(masterGmst, diffEdidGmst);
        edidCritRes.IsItm.ShouldBeFalse();
        edidCritRes.ConflictAll.ShouldBe(SemanticConflictAll.ConflictCritical);

        var diffFormIdGmst = new GameSettingString(gmstFkB, SkyrimRelease.SkyrimSE) { EditorID = "sgreeting", Data = "Hello" };
        var diffFkRes = EvaluateTwoMod(masterGmst, diffFormIdGmst);
        diffFkRes.IsItm.ShouldBeFalse();
        diffFkRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);
        diffFkRes.Reason.ShouldBe(SemanticItmDecisionReason.DifferentFormIdBenignPreserved);

        var sameFormIdGmst = new GameSettingString(gmstFkA, SkyrimRelease.SkyrimSE) { EditorID = "sGREETING", Data = "Hello" };
        var sameFkRes = EvaluateTwoMod(masterGmst, sameFormIdGmst);
        sameFkRes.IsItm.ShouldBeTrue();
    }

    [Fact]
    public void DefaultObjectManager_Objects_NormalIgnoreEmpty_OmissionIsItm_AdditionIsNotItm()
    {
        var fk = new FormKey(SkyrimEsm, 0x000720);
        var objA = new FormKey(SkyrimEsm, 0x000721);
        var objB = new FormKey(SkyrimEsm, 0x000722);
        var useA = new RecordType("AACT");
        var useB = new RecordType("ARMO");

        var master = new DefaultObjectManager(fk, SkyrimRelease.SkyrimSE)
        {
            Objects =
            [
                new DefaultObject { Use = useA, Object = objA.ToLink<ISkyrimMajorRecordGetter>() },
                new DefaultObject { Use = useB, Object = objB.ToLink<ISkyrimMajorRecordGetter>() }
            ]
        };

        // Reordered -> ITM
        var reordered = new DefaultObjectManager(fk, SkyrimRelease.SkyrimSE)
        {
            Objects =
            [
                new DefaultObject { Use = useB, Object = objB.ToLink<ISkyrimMajorRecordGetter>() },
                new DefaultObject { Use = useA, Object = objA.ToLink<ISkyrimMajorRecordGetter>() }
            ]
        };
        EvaluateTwoMod(master, reordered).IsItm.ShouldBeTrue();

        // Omitting an entry present in Master -> cpNormalIgnoreEmpty -> ITM
        var omitted = new DefaultObjectManager(fk, SkyrimRelease.SkyrimSE)
        {
            Objects =
            [
                new DefaultObject { Use = useA, Object = objA.ToLink<ISkyrimMajorRecordGetter>() }
            ]
        };
        EvaluateTwoMod(master, omitted).IsItm.ShouldBeTrue();

        // Adding an entry absent from Master -> NOT ITM
        var masterSingle = new DefaultObjectManager(fk, SkyrimRelease.SkyrimSE)
        {
            Objects =
            [
                new DefaultObject { Use = useA, Object = objA.ToLink<ISkyrimMajorRecordGetter>() }
            ]
        };
        EvaluateTwoMod(masterSingle, master).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Npc_Quest_Faction_Region_And_PlacedObject_SortedArrays_Reordered_IsItm()
    {
        // NPC_: Factions, Perks, Attacks, TintLayers, ActorEffect, SoundTypes/Sounds
        var npcFk = new FormKey(SkyrimEsm, 0x000800);
        var facA = new FormKey(SkyrimEsm, 0x000801);
        var facB = new FormKey(SkyrimEsm, 0x000802);
        var perkA = new FormKey(SkyrimEsm, 0x000803);
        var perkB = new FormKey(SkyrimEsm, 0x000804);
        var spellA = new FormKey(SkyrimEsm, 0x000805);
        var spellB = new FormKey(SkyrimEsm, 0x000806);
        var sndA = new FormKey(SkyrimEsm, 0x000807);
        var sndB = new FormKey(SkyrimEsm, 0x000808);

        var masterNpc = new Npc(npcFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestNpc",
            Factions =
            [
                new RankPlacement { Faction = facA.ToLink<IFactionGetter>(), Rank = 1 },
                new RankPlacement { Faction = facB.ToLink<IFactionGetter>(), Rank = 2 }
            ],
            Perks =
            [
                new PerkPlacement { Perk = perkA.ToLink<IPerkGetter>(), Rank = 1 },
                new PerkPlacement { Perk = perkB.ToLink<IPerkGetter>(), Rank = 1 }
            ],
            ActorEffect = [spellA.ToLink<ISpellRecordGetter>(), spellB.ToLink<ISpellRecordGetter>()],
            Attacks =
            [
                new Attack { AttackEvent = "attackPowerStart" },
                new Attack { AttackEvent = "attackStart" }
            ],
            TintLayers =
            [
                new TintLayer { Index = 1, InterpolationValue = 0.5f },
                new TintLayer { Index = 2, InterpolationValue = 0.25f }
            ],
            Sound = new NpcSoundTypes
            {
                Types =
                [
                    new NpcSoundType
                    {
                        Type = NpcSoundType.SoundType.Aware,
                        Sounds =
                        [
                            new NpcSound { Sound = new FormLinkNullable<ISoundDescriptorGetter>(sndA), SoundChance = 50 },
                            new NpcSound { Sound = new FormLinkNullable<ISoundDescriptorGetter>(sndB), SoundChance = 50 }
                        ]
                    },
                    new NpcSoundType { Type = NpcSoundType.SoundType.Attack }
                ]
            }
        };

        var targetNpc = new Npc(npcFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestNpc",
            Factions =
            [
                new RankPlacement { Faction = facB.ToLink<IFactionGetter>(), Rank = 2 },
                new RankPlacement { Faction = facA.ToLink<IFactionGetter>(), Rank = 1 }
            ],
            Perks =
            [
                new PerkPlacement { Perk = perkB.ToLink<IPerkGetter>(), Rank = 1 },
                new PerkPlacement { Perk = perkA.ToLink<IPerkGetter>(), Rank = 1 }
            ],
            ActorEffect = [spellB.ToLink<ISpellRecordGetter>(), spellA.ToLink<ISpellRecordGetter>()],
            Attacks =
            [
                new Attack { AttackEvent = "attackStart" },
                new Attack { AttackEvent = "attackPowerStart" }
            ],
            TintLayers =
            [
                new TintLayer { Index = 2, InterpolationValue = 0.25f },
                new TintLayer { Index = 1, InterpolationValue = 0.5f }
            ],
            Sound = new NpcSoundTypes
            {
                Types =
                [
                    new NpcSoundType { Type = NpcSoundType.SoundType.Attack },
                    new NpcSoundType
                    {
                        Type = NpcSoundType.SoundType.Aware,
                        Sounds =
                        [
                            new NpcSound { Sound = new FormLinkNullable<ISoundDescriptorGetter>(sndB), SoundChance = 50 },
                            new NpcSound { Sound = new FormLinkNullable<ISoundDescriptorGetter>(sndA), SoundChance = 50 }
                        ]
                    }
                ]
            }
        };
        EvaluateTwoMod(masterNpc, targetNpc).IsItm.ShouldBeTrue();

        // QUST: Stages, Objectives, Adapter Fragments, Aliases, Alias Scripts
        var qustFk = new FormKey(SkyrimEsm, 0x000810);
        var masterQuest = new Quest(qustFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestQuest",
            Stages = [new QuestStage { Index = 10 }, new QuestStage { Index = 20 }],
            Objectives = [new QuestObjective { Index = 1 }, new QuestObjective { Index = 2 }],
            VirtualMachineAdapter = new QuestAdapter
            {
                Fragments =
                [
                    new QuestScriptFragment { Stage = 10, StageIndex = 0, ScriptName = "QF_Test", FragmentName = "F0" },
                    new QuestScriptFragment { Stage = 20, StageIndex = 0, ScriptName = "QF_Test", FragmentName = "F1" }
                ],
                Aliases =
                [
                    new QuestFragmentAlias
                    {
                        Property = new ScriptObjectProperty { Object = qustFk.ToLink<ISkyrimMajorRecordGetter>(), Alias = 0 },
                        Scripts = [new ScriptEntry { Name = "AliasA" }, new ScriptEntry { Name = "AliasB" }]
                    },
                    new QuestFragmentAlias
                    {
                        Property = new ScriptObjectProperty { Object = qustFk.ToLink<ISkyrimMajorRecordGetter>(), Alias = 1 }
                    }
                ]
            }
        };

        var targetQuest = new Quest(qustFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestQuest",
            Stages = [new QuestStage { Index = 20 }, new QuestStage { Index = 10 }],
            Objectives = [new QuestObjective { Index = 2 }, new QuestObjective { Index = 1 }],
            VirtualMachineAdapter = new QuestAdapter
            {
                Fragments =
                [
                    new QuestScriptFragment { Stage = 20, StageIndex = 0, ScriptName = "QF_Test", FragmentName = "F1" },
                    new QuestScriptFragment { Stage = 10, StageIndex = 0, ScriptName = "QF_Test", FragmentName = "F0" }
                ],
                Aliases =
                [
                    new QuestFragmentAlias
                    {
                        Property = new ScriptObjectProperty { Object = qustFk.ToLink<ISkyrimMajorRecordGetter>(), Alias = 1 }
                    },
                    new QuestFragmentAlias
                    {
                        Property = new ScriptObjectProperty { Object = qustFk.ToLink<ISkyrimMajorRecordGetter>(), Alias = 0 },
                        Scripts = [new ScriptEntry { Name = "AliasB" }, new ScriptEntry { Name = "AliasA" }]
                    }
                ]
            }
        };
        EvaluateTwoMod(masterQuest, targetQuest).IsItm.ShouldBeTrue();

        // FACT: Relations & Ranks
        var factFk = new FormKey(SkyrimEsm, 0x000820);
        var masterFact = new Faction(factFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestFaction",
            Relations =
            [
                new Relation { Target = facA.ToLink<IRelatableGetter>(), Modifier = 1 },
                new Relation { Target = facB.ToLink<IRelatableGetter>(), Modifier = 2 }
            ],
            Ranks = [new Rank { Number = 0 }, new Rank { Number = 1 }]
        };
        var targetFact = new Faction(factFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestFaction",
            Relations =
            [
                new Relation { Target = facB.ToLink<IRelatableGetter>(), Modifier = 2 },
                new Relation { Target = facA.ToLink<IRelatableGetter>(), Modifier = 1 }
            ],
            Ranks = [new Rank { Number = 1 }, new Rank { Number = 0 }]
        };
        EvaluateTwoMod(masterFact, targetFact).IsItm.ShouldBeTrue();

        // REFR: Reflections (XPWR), ActivateParents (XAPR), LinkedRooms (XLRM), LitWater (XLTW)
        var refrFk = new FormKey(SkyrimEsm, 0x000830);
        var ref1 = new FormKey(SkyrimEsm, 0x000831);
        var ref2 = new FormKey(SkyrimEsm, 0x000832);
        var masterRefr = new PlacedObject(refrFk, SkyrimRelease.SkyrimSE)
        {
            Reflections =
            [
                new WaterReflection { Water = ref1.ToLink<IPlacedObjectGetter>() },
                new WaterReflection { Water = ref2.ToLink<IPlacedObjectGetter>() }
            ],
            ActivateParents = new ActivateParents
            {
                Parents =
                [
                    new ActivateParent { Reference = ref1.ToLink<IPlacedGetter>(), Delay = 1.0f },
                    new ActivateParent { Reference = ref2.ToLink<IPlacedGetter>(), Delay = 2.0f }
                ]
            },
            LinkedRooms = [ref1.ToLink<IPlacedObjectGetter>(), ref2.ToLink<IPlacedObjectGetter>()],
            LitWater = [ref1.ToLink<IPlacedObjectGetter>(), ref2.ToLink<IPlacedObjectGetter>()]
        };
        var targetRefr = new PlacedObject(refrFk, SkyrimRelease.SkyrimSE)
        {
            Reflections =
            [
                new WaterReflection { Water = ref2.ToLink<IPlacedObjectGetter>() },
                new WaterReflection { Water = ref1.ToLink<IPlacedObjectGetter>() }
            ],
            ActivateParents = new ActivateParents
            {
                Parents =
                [
                    new ActivateParent { Reference = ref2.ToLink<IPlacedGetter>(), Delay = 2.0f },
                    new ActivateParent { Reference = ref1.ToLink<IPlacedGetter>(), Delay = 1.0f }
                ]
            },
            LinkedRooms = [ref2.ToLink<IPlacedObjectGetter>(), ref1.ToLink<IPlacedObjectGetter>()],
            LitWater = [ref2.ToLink<IPlacedObjectGetter>(), ref1.ToLink<IPlacedObjectGetter>()]
        };
        EvaluateTwoMod(masterRefr, targetRefr).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void AdditionalBenignFields_ModelData_CameraPath_IdleAnimation_LandscapeNormals_PreserveNonItm()
    {
        // ISimpleModelGetter.Data (MODT) -> cpBenign
        var statFk = new FormKey(SkyrimEsm, 0x000840);
        var masterStat = new Static(statFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "Stat1",
            Model = new Model { Data = new byte[] { 1, 2, 3, 4 } }
        };
        var targetStat = new Static(statFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "Stat1",
            Model = new Model { Data = new byte[] { 5, 6, 7, 8 } }
        };
        var statRes = EvaluateTwoMod(masterStat, targetStat);
        statRes.IsItm.ShouldBeFalse();
        statRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // ICameraPathGetter.RelatedPaths (CPTH.ANAM) -> cpBenign
        var cpthFk = new FormKey(SkyrimEsm, 0x000841);
        var p1 = new FormKey(SkyrimEsm, 0x000842);
        var p2 = new FormKey(SkyrimEsm, 0x000843);
        var masterCpth = new CameraPath(cpthFk, SkyrimRelease.SkyrimSE) { RelatedPaths = [p1.ToLink<ICameraPathGetter>()] };
        var targetCpth = new CameraPath(cpthFk, SkyrimRelease.SkyrimSE) { RelatedPaths = [p2.ToLink<ICameraPathGetter>()] };
        var cpthRes = EvaluateTwoMod(masterCpth, targetCpth);
        cpthRes.IsItm.ShouldBeFalse();
        cpthRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // IIdleAnimationGetter.RelatedIdles (IDLE.ANAM) -> cpBenign
        var idleFk = new FormKey(SkyrimEsm, 0x000844);
        var masterIdle = new IdleAnimation(idleFk, SkyrimRelease.SkyrimSE) { RelatedIdles = [p1.ToLink<IIdleRelationGetter>()] };
        var targetIdle = new IdleAnimation(idleFk, SkyrimRelease.SkyrimSE) { RelatedIdles = [p2.ToLink<IIdleRelationGetter>()] };
        var idleRes = EvaluateTwoMod(masterIdle, targetIdle);
        idleRes.IsItm.ShouldBeFalse();
        idleRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);

        // ILandscapeGetter.VertexNormals (LAND.VNML) -> cpBenign
        var landFk = new FormKey(SkyrimEsm, 0x000845);
        var normalsA = new Array2d<P3UInt8>(2, 2, new P3UInt8(0, 0, 127));
        var normalsB = new Array2d<P3UInt8>(2, 2, new P3UInt8(1, 0, 127));
        var masterLand = new Landscape(landFk, SkyrimRelease.SkyrimSE) { VertexNormals = normalsA };
        var targetLand = new Landscape(landFk, SkyrimRelease.SkyrimSE) { VertexNormals = normalsB };
        var landRes = EvaluateTwoMod(masterLand, targetLand);
        landRes.IsItm.ShouldBeFalse();
        landRes.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);
    }

    [Fact]
    public void Container_Items_UntypedOwner_UnusedVariableDataExcludedFromSortKey()
    {
        var fk = new FormKey(SkyrimEsm, 0x000850);
        var itemFk = new FormKey(SkyrimEsm, 0x000851);
        var ownerA = new FormKey(SkyrimEsm, 0x000852);
        var ownerB = new FormKey(SkyrimEsm, 0x000853);
        var junkVar1 = new FormKey(SkyrimEsm, 0x000854);
        var junkVar2 = new FormKey(SkyrimEsm, 0x000855);

        // Compose with A.3.1.3 Ignore on IUntypedOwnerGetter.VariableData (wbUnused(4), TES5:2197).
        // If VariableData were included in the CNTO ExSortKey, differing unused bytes would break pairing!
        var builder = new SemanticRuleRegistryBuilder();
        SkyrimSortedArrayAndPriorityRules.Register(builder);
        builder.ForRecord<IUntypedOwnerGetter>(r => r.Ignore(x => x.VariableData));
        var comparator = new CompiledSemanticItmComparator(builder.Build());

        var master = new Container(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "UntypedOwnerChest",
            Items =
            [
                new ContainerEntry
                {
                    Item = new ContainerItem { Item = itemFk.ToLink<IItemGetter>(), Count = 1 },
                    Data = new ExtraData
                    {
                        Owner = new UntypedOwner
                        {
                            OwnerData = ownerA.ToLink<IOwnerGetter>(),
                            VariableData = junkVar1.ToLink<ISkyrimMajorRecordGetter>()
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
                            OwnerData = ownerB.ToLink<IOwnerGetter>(),
                            VariableData = junkVar1.ToLink<ISkyrimMajorRecordGetter>()
                        },
                        ItemCondition = 1.0f
                    }
                }
            ]
        };

        var target = new Container(fk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "UntypedOwnerChest",
            Items =
            [
                new ContainerEntry
                {
                    Item = new ContainerItem { Item = itemFk.ToLink<IItemGetter>(), Count = 1 },
                    Data = new ExtraData
                    {
                        Owner = new UntypedOwner
                        {
                            OwnerData = ownerB.ToLink<IOwnerGetter>(),
                            VariableData = junkVar2.ToLink<ISkyrimMajorRecordGetter>()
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
                            OwnerData = ownerA.ToLink<IOwnerGetter>(),
                            VariableData = junkVar2.ToLink<ISkyrimMajorRecordGetter>()
                        },
                        ItemCondition = 1.0f
                    }
                }
            ]
        };

        var result = comparator.Evaluate(
            new SemanticChainEntry(target, TargetEsp),
            [new SemanticChainEntry(master, SkyrimEsm)]);
        result.IsItm.ShouldBeTrue();
    }

    [Fact]
    public void PerkAndQuest_VmadFragments_High16BitUnknownIncludedIn32BitSortKey()
    {
        // PERK VMAD\Fragments: same low-16 FragmentIndex, distinct high-16 Unknown, reordered -> ITM
        var perkFk = new FormKey(SkyrimEsm, 0x000860);
        var masterPerk = new Perk(perkFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "HighBitPerk",
            VirtualMachineAdapter = new PerkAdapter
            {
                ScriptFragments = new PerkScriptFragments
                {
                    Fragments =
                    [
                        new IndexedScriptFragment { FragmentIndex = 5, Unknown = 1, ScriptName = "PF_Test", FragmentName = "F_A" },
                        new IndexedScriptFragment { FragmentIndex = 5, Unknown = 2, ScriptName = "PF_Test", FragmentName = "F_B" }
                    ]
                }
            }
        };
        var targetPerk = new Perk(perkFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "HighBitPerk",
            VirtualMachineAdapter = new PerkAdapter
            {
                ScriptFragments = new PerkScriptFragments
                {
                    Fragments =
                    [
                        new IndexedScriptFragment { FragmentIndex = 5, Unknown = 2, ScriptName = "PF_Test", FragmentName = "F_B" },
                        new IndexedScriptFragment { FragmentIndex = 5, Unknown = 1, ScriptName = "PF_Test", FragmentName = "F_A" }
                    ]
                }
            }
        };
        EvaluateTwoMod(masterPerk, targetPerk).IsItm.ShouldBeTrue();

        // QUST VMAD\Fragments: same low-16 Stage + same StageIndex, distinct high-16 Unknown, reordered -> ITM
        var questFk = new FormKey(SkyrimEsm, 0x000861);
        var masterQuest = new Quest(questFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "HighBitQuest",
            VirtualMachineAdapter = new QuestAdapter
            {
                Fragments =
                [
                    new QuestScriptFragment { Stage = 10, Unknown = 1, StageIndex = 0, ScriptName = "QF_Test", FragmentName = "F_A" },
                    new QuestScriptFragment { Stage = 10, Unknown = 2, StageIndex = 0, ScriptName = "QF_Test", FragmentName = "F_B" }
                ]
            }
        };
        var targetQuest = new Quest(questFk, SkyrimRelease.SkyrimSE)
        {
            EditorID = "HighBitQuest",
            VirtualMachineAdapter = new QuestAdapter
            {
                Fragments =
                [
                    new QuestScriptFragment { Stage = 10, Unknown = 2, StageIndex = 0, ScriptName = "QF_Test", FragmentName = "F_B" },
                    new QuestScriptFragment { Stage = 10, Unknown = 1, StageIndex = 0, ScriptName = "QF_Test", FragmentName = "F_A" }
                ]
            }
        };
        EvaluateTwoMod(masterQuest, targetQuest).IsItm.ShouldBeTrue();
    }
}
