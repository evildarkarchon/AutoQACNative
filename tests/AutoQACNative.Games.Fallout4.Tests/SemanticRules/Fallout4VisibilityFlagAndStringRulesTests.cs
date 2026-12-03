using System.Drawing;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Games.Fallout4.SemanticRules;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Strings;
using Noggog;
using Shouldly;
using Xunit;
using Fallout4Activator = Mutagen.Bethesda.Fallout4.Activator;

namespace AutoQACNative.Games.Fallout4.Tests.SemanticRules;

public sealed class Fallout4VisibilityFlagAndStringRulesTests
{
    private static readonly ModKey Fallout4Esm = ModKey.FromNameAndExtension("Fallout4.esm");
    private static readonly ModKey PatchEsp = ModKey.FromNameAndExtension("Patch.esp");
    private static readonly FormKey RecordKey = new(Fallout4Esm, 0x000800);
    private static readonly FormKey AltRecordKey = new(Fallout4Esm, 0x000801);
    private static readonly FormKey OtherRefKey = new(Fallout4Esm, 0x000900);
    private static readonly FormKey OtherRefKey2 = new(Fallout4Esm, 0x000901);

    private static CompiledSemanticItmComparator CreateComparator()
    {
        var builder = new SemanticRuleRegistryBuilder();
        Fallout4VisibilityFlagAndStringRules.Register(builder);
        return new CompiledSemanticItmComparator(builder.Build());
    }

    private static SemanticItmEvaluationResult Evaluate(
        CompiledSemanticItmComparator comparator,
        IMajorRecordGetter master,
        IMajorRecordGetter target,
        ILinkCache? scopedLinkCache = null)
        => comparator.Evaluate(
            new SemanticChainEntry(target, PatchEsp),
            [new SemanticChainEntry(master, Fallout4Esm)],
            scopedLinkCache);

    [Fact]
    public void Register_BuildsCleanlyWithZeroConflicts_AndPopulatesExpectedPolicies()
    {
        var builder = new SemanticRuleRegistryBuilder();
        Fallout4VisibilityFlagAndStringRules.Register(builder);
        var registry = builder.Build();

        registry.GetRecordRule(typeof(INavigationMeshInfoMapGetter)).NeverItm.ShouldBeTrue();
        registry.GetRecordRule(typeof(INavigationMeshGetter)).AllowBenignConflictRemoval.ShouldBeTrue();
        registry.GetRecordRule(typeof(IGameSettingGetter)).UseEditorIdChaining.ShouldBeTrue();
        registry.GetRecordRule(typeof(IDefaultObjectGetter)).UseEditorIdChaining.ShouldBeTrue();

        // All 5 FO4 PartialForm-eligible types
        registry.GetRecordRule(typeof(ICellGetter)).SupportsPartialForm.ShouldBeTrue();
        registry.GetRecordRule(typeof(IDialogTopicGetter)).SupportsPartialForm.ShouldBeTrue();
        registry.GetRecordRule(typeof(ILocationGetter)).SupportsPartialForm.ShouldBeTrue();
        registry.GetRecordRule(typeof(IQuestGetter)).SupportsPartialForm.ShouldBeTrue();
        registry.GetRecordRule(typeof(IWorldspaceGetter)).SupportsPartialForm.ShouldBeTrue();

        registry.GetPropertyRule(typeof(INavmeshGeometryGetter), nameof(INavmeshGeometryGetter.EdgeLinks))
            .IsUnconditionallyIgnored.ShouldBeTrue();
        registry.GetPropertyRule(typeof(IDefaultObjectUseGetter), nameof(IDefaultObjectUseGetter.Use))
            .Priority.ShouldBe(SemanticConflictPriority.NormalIgnoreEmpty);
        registry.GetPropertyRule(typeof(IDefaultObjectUseGetter), nameof(IDefaultObjectUseGetter.Object))
            .Priority.ShouldBe(SemanticConflictPriority.NormalIgnoreEmpty);
        registry.GetPropertyRule(typeof(INpcGetter), nameof(INpcGetter.TemplateActors))
            .Priority.ShouldBe(SemanticConflictPriority.NormalIgnoreEmpty);
        registry.GetPropertyRule(typeof(IActionRecordGetter), nameof(IActionRecordGetter.Name))
            .StringRule.CaseSensitive.ShouldBe(true);
        registry.GetPropertyRule(typeof(IFormListGetter), nameof(IFormListGetter.EditorID))
            .StringRule.CaseSensitive.ShouldBe(false);
    }

    // -------------------------------------------------------------------------
    // Part B.0 & B.8.5: Protected NAVI, GMST & DFOB EditorID Chaining, GRUP Exclusions
    // -------------------------------------------------------------------------

    [Fact]
    public void EngineDefaults_ProtectsNavi_AndAppliesGmstAndDfobEditorIdChainingSemantics()
    {
        var comparator = CreateComparator();

        // NAVI is never ITM-cleaned
        var naviMaster = new NavigationMeshInfoMap(RecordKey, Fallout4Release.Fallout4);
        var naviTarget = new NavigationMeshInfoMap(RecordKey, Fallout4Release.Fallout4);
        var naviResult = Evaluate(comparator, naviMaster, naviTarget);
        naviResult.IsItm.ShouldBeFalse();
        naviResult.Reason.ShouldBe(SemanticItmDecisionReason.ProtectedRecordType);

        // GMST: identical FormKey + case-only EditorID diff + identical Data => ITM
        // (Keep lowercase type prefix 'i' because Mutagen GameSetting.EditorID setter preserves/normalizes prefix.)
        var gmstMaster = new GameSettingInt(RecordKey, Fallout4Release.Fallout4) { EditorID = "iTestSetting", Data = 42 };
        var gmstSameKey = new GameSettingInt(RecordKey, Fallout4Release.Fallout4) { EditorID = "iTESTSETTING", Data = 42 };
        Evaluate(comparator, gmstMaster, gmstSameKey).IsItm.ShouldBeTrue();

        // GMST: different FormKey + matching case-insensitive EditorID + identical Data => preserved (cpBenign on FormID)
        var gmstDiffKey = new GameSettingInt(AltRecordKey, Fallout4Release.Fallout4) { EditorID = "itestsetting", Data = 42 };
        var gmstDiffKeyResult = Evaluate(comparator, gmstMaster, gmstDiffKey);
        gmstDiffKeyResult.IsItm.ShouldBeFalse();
        gmstDiffKeyResult.Reason.ShouldBe(SemanticItmDecisionReason.DifferentFormIdBenignPreserved);

        // GMST: different Data => preserved
        var gmstDiffData = new GameSettingInt(RecordKey, Fallout4Release.Fallout4) { EditorID = "iTestSetting", Data = 99 };
        Evaluate(comparator, gmstMaster, gmstDiffData).IsItm.ShouldBeFalse();

        // DFOB: identical FormKey + exact EditorID + identical Object => ITM
        var dfobMaster = new DefaultObject(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "DefaultObjTest",
            Object = OtherRefKey.ToNullableLink<IFallout4MajorRecordGetter>()
        };
        var dfobSame = new DefaultObject(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "DefaultObjTest",
            Object = OtherRefKey.ToNullableLink<IFallout4MajorRecordGetter>()
        };
        Evaluate(comparator, dfobMaster, dfobSame).IsItm.ShouldBeTrue();

        // DFOB uses wbEDID (wbStringKC): case-only EditorID diff MUST NOT be ITM!
        var dfobCaseDiff = new DefaultObject(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "DEFAULTOBJTEST",
            Object = OtherRefKey.ToNullableLink<IFallout4MajorRecordGetter>()
        };
        Evaluate(comparator, dfobMaster, dfobCaseDiff).IsItm.ShouldBeFalse();

        // DFOB: different FormKey + exact EditorID + identical Object => preserved (cpBenign on FormID)
        var dfobDiffKey = new DefaultObject(AltRecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "DefaultObjTest",
            Object = OtherRefKey.ToNullableLink<IFallout4MajorRecordGetter>()
        };
        var dfobDiffKeyResult = Evaluate(comparator, dfobMaster, dfobDiffKey);
        dfobDiffKeyResult.IsItm.ShouldBeFalse();
        dfobDiffKeyResult.Reason.ShouldBe(SemanticItmDecisionReason.DifferentFormIdBenignPreserved);

        // DFOB: different Object => preserved
        var dfobDiffObj = new DefaultObject(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "DefaultObjTest",
            Object = OtherRefKey2.ToNullableLink<IFallout4MajorRecordGetter>()
        };
        Evaluate(comparator, dfobMaster, dfobDiffObj).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void ExcludeChildGroups_IgnoresEmbeddedGrupChildrenAndMetadataOnCellWorldspaceDialogTopicAndQuest()
    {
        var comparator = CreateComparator();

        // CELL embedded GRUP children & timestamps
        var cellMaster = new Cell(RecordKey, Fallout4Release.Fallout4) { EditorID = "TestCell", Timestamp = 1, UnknownGroupData = 10 };
        var cellTarget = new Cell(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "TestCell",
            Timestamp = 2,
            UnknownGroupData = 20,
            PersistentTimestamp = 3,
            PersistentUnknownGroupData = 30,
            TemporaryTimestamp = 4,
            TemporaryUnknownGroupData = 40,
            Landscape = new Landscape(OtherRefKey, Fallout4Release.Fallout4)
        };
        cellTarget.NavigationMeshes.Add(new NavigationMesh(OtherRefKey2, Fallout4Release.Fallout4));
        cellTarget.Persistent.Add(new PlacedObject(new FormKey(Fallout4Esm, 0x000A00), Fallout4Release.Fallout4));
        cellTarget.Temporary.Add(new PlacedObject(new FormKey(Fallout4Esm, 0x000A01), Fallout4Release.Fallout4));
        Evaluate(comparator, cellMaster, cellTarget).IsItm.ShouldBeTrue();

        // WRLD embedded GRUP children & timestamps
        var wrldMaster = new Worldspace(RecordKey, Fallout4Release.Fallout4) { EditorID = "TestWorld", SubCellsTimestamp = 1, SubCellsUnknown = 1 };
        var wrldTarget = new Worldspace(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "TestWorld",
            SubCellsTimestamp = 99,
            SubCellsUnknown = 42,
            TopCell = new Cell(OtherRefKey, Fallout4Release.Fallout4)
        };
        wrldTarget.SubCells.Add(new WorldspaceBlock { BlockNumberX = 1, BlockNumberY = 2 });
        Evaluate(comparator, wrldMaster, wrldTarget).IsItm.ShouldBeTrue();

        // DIAL embedded Responses & GRUP timestamps/unknown
        var dialMaster = new DialogTopic(RecordKey, Fallout4Release.Fallout4) { EditorID = "TestDial", Timestamp = 1, Unknown = 1 };
        var dialTarget = new DialogTopic(RecordKey, Fallout4Release.Fallout4) { EditorID = "TestDial", Timestamp = 7, Unknown = 8 };
        dialTarget.Responses.Add(new DialogResponses(OtherRefKey, Fallout4Release.Fallout4));
        Evaluate(comparator, dialMaster, dialTarget).IsItm.ShouldBeTrue();

        // FO4-only QUST GroupType 10 (QuestChildren) embedded children & timestamps
        var questMaster = new Quest(RecordKey, Fallout4Release.Fallout4) { EditorID = "MQ101", Timestamp = 1, Unknown = 1 };
        var questTarget = new Quest(RecordKey, Fallout4Release.Fallout4) { EditorID = "MQ101", Timestamp = 5, Unknown = 9 };
        questTarget.DialogBranches.Add(new DialogBranch(new FormKey(Fallout4Esm, 0x000B00), Fallout4Release.Fallout4));
        questTarget.DialogTopics.Add(new DialogTopic(new FormKey(Fallout4Esm, 0x000B01), Fallout4Release.Fallout4));
        questTarget.Scenes.Add(new Scene(new FormKey(Fallout4Esm, 0x000B02), Fallout4Release.Fallout4));
        Evaluate(comparator, questMaster, questTarget).IsItm.ShouldBeTrue();
    }

    // -------------------------------------------------------------------------
    // Part B.4.1 & B.4.3 #13: WRLD Unconditional Ignores & Parent-Flag Pruning
    // -------------------------------------------------------------------------

    [Fact]
    public void Worldspace_IgnoresUnconditionalSubrecords_AndHidesParentInheritedFieldsWhenParentFlagsSet()
    {
        var comparator = CreateComparator();

        var master = new Worldspace(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "Commonwealth",
            Flags = 0,
            OffsetData = new byte[] { 0x01, 0x02, 0x03, 0x04 },
            CellSizeData = new byte[] { 0x10, 0x20, 0x30, 0x40 },
            CanopyShadow = "Textures\\CanopyA.dds",
            WaterEnvironmentMap = "Textures\\EnvA.dds"
        };
        master.LargeReferences.Add(new WorldspaceGridReference { GridPosition = new P2Int16(1, 2) });

        var target = new Worldspace(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "Commonwealth",
            Flags = 0,
            OffsetData = new byte[] { 0xFF, 0xFE },
            CellSizeData = new byte[] { 0xAA, 0xBB },
            CanopyShadow = "Textures\\CanopyB.dds",
            WaterEnvironmentMap = "Textures\\EnvA.dds"
        };
        Evaluate(comparator, master, target).IsItm.ShouldBeTrue();

        // FO4 divergence from Skyrim SE: WRLD.XWEM has NO SetDontShow callback, so it is LIVE even when SmallWorld is unset!
        target.WaterEnvironmentMap = "Textures\\EnvB.dds";
        Evaluate(comparator, master, target).IsItm.ShouldBeFalse();

        // WRLD Parent-Flag Pruning (B.4.3 #13): when Parent.Worldspace != Null and corresponding bit is set,
        // inherited subrecords (LandDefaults, LodWater, LodWaterHeight, MapImage, MapData, Water, Climate) are hidden.
        const WorldspaceParent.Flag allInheritedFlags =
            WorldspaceParent.Flag.UseLandData
            | WorldspaceParent.Flag.UseLodData
            | WorldspaceParent.Flag.UseMapData
            | WorldspaceParent.Flag.UseWaterData
            | WorldspaceParent.Flag.UseClimateData;

        var childM = new Worldspace(RecordKey, Fallout4Release.Fallout4)
        {
            Parent = new WorldspaceParent { Worldspace = OtherRefKey.ToLink<IWorldspaceGetter>(), Flags = allInheritedFlags },
            LandDefaults = new WorldspaceLandDefaults { DefaultLandHeight = -100f },
            LodWater = OtherRefKey.ToNullableLink<IWaterGetter>(),
            LodWaterHeight = 10f,
            MapImage = "MapA.dds",
            MapData = new WorldspaceMap { UsableDimensions = new P2Int(100, 100) },
            Water = OtherRefKey.ToNullableLink<IWaterGetter>(),
            Climate = OtherRefKey.ToNullableLink<IClimateGetter>()
        };
        var childT = new Worldspace(RecordKey, Fallout4Release.Fallout4)
        {
            Parent = new WorldspaceParent { Worldspace = OtherRefKey.ToLink<IWorldspaceGetter>(), Flags = allInheritedFlags },
            LandDefaults = new WorldspaceLandDefaults { DefaultLandHeight = 999f },
            LodWater = OtherRefKey2.ToNullableLink<IWaterGetter>(),
            LodWaterHeight = 500f,
            MapImage = "MapB.dds",
            MapData = new WorldspaceMap { UsableDimensions = new P2Int(999, 999) },
            Water = OtherRefKey2.ToNullableLink<IWaterGetter>(),
            Climate = OtherRefKey2.ToNullableLink<IClimateGetter>()
        };
        Evaluate(comparator, childM, childT).IsItm.ShouldBeTrue();

        // Clearing UseWaterData makes Water LIVE -> NOT ITM
        childM.Parent.Flags = allInheritedFlags & ~WorldspaceParent.Flag.UseWaterData;
        childT.Parent.Flags = allInheritedFlags & ~WorldspaceParent.Flag.UseWaterData;
        Evaluate(comparator, childM, childT).IsItm.ShouldBeFalse();

        // When Parent.Worldspace is Null, flags do NOT hide inherited subrecords -> NOT ITM
        childM.Parent.Flags = allInheritedFlags;
        childT.Parent.Flags = allInheritedFlags;
        childM.Parent.Worldspace.SetToNull();
        childT.Parent.Worldspace.SetToNull();
        Evaluate(comparator, childM, childT).IsItm.ShouldBeFalse();
    }

    // -------------------------------------------------------------------------
    // Part B.4.1: Unconditional cpIgnore Subrecords & Condition/Package Unions
    // -------------------------------------------------------------------------

    [Fact]
    public void UnconditionalCpIgnore_IgnoresAllAuditedSubrecordsWhilePreservingLiveFo4Fields()
    {
        var comparator = CreateComparator();

        // VMAD Version / ObjectFormat + QuestFragmentAlias Version / ObjectFormat
        var qMaster = new Quest(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "MQ101",
            VirtualMachineAdapter = new QuestAdapter { Version = 6, ObjectFormat = 2 }
        };
        qMaster.VirtualMachineAdapter.Aliases.Add(new QuestFragmentAlias { Version = 6, ObjectFormat = 2 });
        var qTarget = new Quest(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "MQ101",
            VirtualMachineAdapter = new QuestAdapter { Version = 5, ObjectFormat = 1 }
        };
        qTarget.VirtualMachineAdapter.Aliases.Add(new QuestFragmentAlias { Version = 5, ObjectFormat = 1 });
        Evaluate(comparator, qMaster, qTarget).IsItm.ShouldBeTrue();

        // TACT.PNAM/FNAM, CSTY.CSMD, PROJ.Unused (DATA), MESG.INAM, MATO.DNAMs, PACK.PFOR, REFR.XMBP
        Evaluate(comparator,
            new TalkingActivator(RecordKey, Fallout4Release.Fallout4) { PNAM = 1, FNAM = 2 },
            new TalkingActivator(RecordKey, Fallout4Release.Fallout4) { PNAM = 99, FNAM = 88 }).IsItm.ShouldBeTrue();

        Evaluate(comparator,
            new CombatStyle(RecordKey, Fallout4Release.Fallout4) { CSMD = new byte[] { 1 } },
            new CombatStyle(RecordKey, Fallout4Release.Fallout4) { CSMD = new byte[] { 2, 3 } }).IsItm.ShouldBeTrue();

        Evaluate(comparator,
            new Projectile(RecordKey, Fallout4Release.Fallout4) { Unused = new byte[] { 0xAA, 0xBB } },
            new Projectile(RecordKey, Fallout4Release.Fallout4) { Unused = new byte[] { 0xCC, 0xDD } }).IsItm.ShouldBeTrue();

        Evaluate(comparator,
            new Message(RecordKey, Fallout4Release.Fallout4) { INAM = 1 },
            new Message(RecordKey, Fallout4Release.Fallout4) { INAM = 999 }).IsItm.ShouldBeTrue();

        var matoM = new MaterialObject(RecordKey, Fallout4Release.Fallout4);
        matoM.DNAMs.Add(new byte[] { 1, 2 });
        var matoT = new MaterialObject(RecordKey, Fallout4Release.Fallout4);
        Evaluate(comparator, matoM, matoT).IsItm.ShouldBeTrue();

        var packM = new Package(RecordKey, Fallout4Release.Fallout4);
        packM.ProcedureTree.Add(new PackageBranch { BranchType = "Sequence", Unknown = [new byte[] { 1, 2 }] });
        var packT = new Package(RecordKey, Fallout4Release.Fallout4);
        packT.ProcedureTree.Add(new PackageBranch { BranchType = "Sequence", Unknown = [new byte[] { 9, 8 }] });
        Evaluate(comparator, packM, packT).IsItm.ShouldBeTrue();

        Evaluate(comparator,
            new PlacedObject(RecordKey, Fallout4Release.Fallout4) { IsMultiBoundPrimitive = false },
            new PlacedObject(RecordKey, Fallout4Release.Fallout4) { IsMultiBoundPrimitive = true }).IsItm.ShouldBeTrue();

        // FO4 divergence from Skyrim SE: NPC_.DispositionBase (FO4:10278) is LIVE cpNormal and MUST NOT be ignored!
        Evaluate(comparator,
            new Npc(RecordKey, Fallout4Release.Fallout4) { DispositionBase = 10 },
            new Npc(RecordKey, Fallout4Release.Fallout4) { DispositionBase = 75 }).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void ConditionReference_AndPackageLocationUnionPayloads_HonorConditionalCpIgnore()
    {
        var comparator = CreateComparator();

        // CTDA.Reference ignored when RunOnType != Reference, LIVE when RunOnType == Reference
        var qSubjectM = new Quest(RecordKey, Fallout4Release.Fallout4);
        qSubjectM.DialogConditions.Add(new ConditionFloat
        {
            Data = new FunctionConditionData { RunOnType = Condition.RunOnType.Subject, Reference = OtherRefKey.ToLink<IFallout4MajorRecordGetter>() }
        });
        var qSubjectT = new Quest(RecordKey, Fallout4Release.Fallout4);
        qSubjectT.DialogConditions.Add(new ConditionFloat
        {
            Data = new FunctionConditionData { RunOnType = Condition.RunOnType.Subject, Reference = OtherRefKey2.ToLink<IFallout4MajorRecordGetter>() }
        });
        Evaluate(comparator, qSubjectM, qSubjectT).IsItm.ShouldBeTrue();

        qSubjectM.DialogConditions[0].Data.RunOnType = Condition.RunOnType.Reference;
        qSubjectT.DialogConditions[0].Data.RunOnType = Condition.RunOnType.Reference;
        Evaluate(comparator, qSubjectM, qSubjectT).IsItm.ShouldBeFalse();

        // PACK PTDA Self/Unknown payload Data ignored while CountOrDistance stays LIVE
        var packSelfM = new Package(RecordKey, Fallout4Release.Fallout4);
        packSelfM.Data[0] = new PackageDataTarget { Target = new PackageTargetSelf { Data = 111, CountOrDistance = 5 } };
        var packSelfT = new Package(RecordKey, Fallout4Release.Fallout4);
        packSelfT.Data[0] = new PackageDataTarget { Target = new PackageTargetSelf { Data = 222, CountOrDistance = 5 } };
        Evaluate(comparator, packSelfM, packSelfT).IsItm.ShouldBeTrue();

        ((PackageDataTarget)packSelfT.Data[0]).Target.CountOrDistance = 9;
        Evaluate(comparator, packSelfM, packSelfT).IsItm.ShouldBeFalse();

        var packUnkM = new Package(RecordKey, Fallout4Release.Fallout4);
        packUnkM.Data[0] = new PackageDataTarget { Target = new PackageTargetUnknown { Data = 1 } };
        var packUnkT = new Package(RecordKey, Fallout4Release.Fallout4);
        packUnkT.Data[0] = new PackageDataTarget { Target = new PackageTargetUnknown { Data = 999 } };
        Evaluate(comparator, packUnkM, packUnkT).IsItm.ShouldBeTrue();

        // PLDT/PLVD LocationFallback: {2, 3, 7, 12} ignore Data
        foreach (var ignoredType in new[]
                 {
                     LocationTargetRadius.LocationType.NearPackageStart,
                     LocationTargetRadius.LocationType.NearEditorLocation,
                     LocationTargetRadius.LocationType.AtPackageLocation,
                     LocationTargetRadius.LocationType.NearSelf
                 })
        {
            var factM = new Faction(RecordKey, Fallout4Release.Fallout4)
            {
                VendorLocation = new LocationTargetRadius { Target = new LocationFallback { Type = ignoredType, Data = 1 } }
            };
            var factT = new Faction(RecordKey, Fallout4Release.Fallout4)
            {
                VendorLocation = new LocationTargetRadius { Target = new LocationFallback { Type = ignoredType, Data = 777 } }
            };
            Evaluate(comparator, factM, factT).IsItm.ShouldBeTrue();
        }

        // FO4 PLDT/PLVD LIVE fallback branches: {8, 9, 10, 11, 13, 14} MUST keep Data LIVE (unlike Skyrim where 10/11 were ignored!)
        foreach (var liveType in new[]
                 {
                     LocationTargetRadius.LocationType.AliasForReference,
                     LocationTargetRadius.LocationType.AliasForLocation,
                     LocationTargetRadius.LocationType.Target,
                     LocationTargetRadius.LocationType.TargetLocation,
                     LocationTargetRadius.LocationType.NearEditorLocationCell,
                     LocationTargetRadius.LocationType.AliasForCollection
                 })
        {
            var factM = new Faction(RecordKey, Fallout4Release.Fallout4)
            {
                VendorLocation = new LocationTargetRadius { Target = new LocationFallback { Type = liveType, Data = 1 } }
            };
            var factT = new Faction(RecordKey, Fallout4Release.Fallout4)
            {
                VendorLocation = new LocationTargetRadius { Target = new LocationFallback { Type = liveType, Data = 2 } }
            };
            Evaluate(comparator, factM, factT).IsItm.ShouldBeFalse();
        }
    }

    // -------------------------------------------------------------------------
    // Part B.4.3: CELL, NAVM EdgeLinks, MESG, NPC_.TPTA, wbModelInfo, LCTN Grid
    // -------------------------------------------------------------------------

    [Fact]
    public void Cell_InteriorVsExterior_AppliesConditionalDontShowAndIgnoreRules()
    {
        var comparator = CreateComparator();

        // Interior CELL: XCLW (WaterHeight), XCLC (Grid), XCLR (Regions) ignored/hidden -> ITM
        var intMaster = new Cell(RecordKey, Fallout4Release.Fallout4)
        {
            Flags = Cell.Flag.IsInteriorCell,
            WaterHeight = 0f,
            Grid = new CellGrid { Point = new P2Int(1, 2) },
            Regions = [OtherRefKey.ToLink<IRegionGetter>()],
            Lighting = new CellLighting { FogNear = 100f }
        };
        var intTarget = new Cell(RecordKey, Fallout4Release.Fallout4)
        {
            Flags = Cell.Flag.IsInteriorCell,
            WaterHeight = -2147483648f,
            Grid = new CellGrid { Point = new P2Int(9, 9) },
            Regions = [OtherRefKey2.ToLink<IRegionGetter>()],
            Lighting = new CellLighting { FogNear = 100f }
        };
        Evaluate(comparator, intMaster, intTarget).IsItm.ShouldBeTrue();

        // Interior CELL: XCLL (Lighting) is LIVE
        intTarget.Lighting = new CellLighting { FogNear = 250f };
        Evaluate(comparator, intMaster, intTarget).IsItm.ShouldBeFalse();

        // Deleted Interior CELL: wbCELLXCLWGetConflictPriority exits early when IsDeleted, so XCLW is LIVE
        var delMaster = new Cell(RecordKey, Fallout4Release.Fallout4)
        {
            Flags = Cell.Flag.IsInteriorCell,
            IsDeleted = true,
            WaterHeight = 10f
        };
        var delTarget = new Cell(RecordKey, Fallout4Release.Fallout4)
        {
            Flags = Cell.Flag.IsInteriorCell,
            IsDeleted = true,
            WaterHeight = 20f
        };
        Evaluate(comparator, delMaster, delTarget).IsItm.ShouldBeFalse();

        // Exterior CELL: XCLL (Lighting) is hidden -> ITM
        var extMaster = new Cell(RecordKey, Fallout4Release.Fallout4)
        {
            Flags = 0,
            WaterHeight = 50f,
            Grid = new CellGrid { Point = new P2Int(1, 2) },
            Regions = [OtherRefKey.ToLink<IRegionGetter>()],
            Lighting = new CellLighting { FogNear = 100f },
            WaterEnvironmentMap = "EnvA.dds"
        };
        var extTarget = new Cell(RecordKey, Fallout4Release.Fallout4)
        {
            Flags = 0,
            WaterHeight = 50f,
            Grid = new CellGrid { Point = new P2Int(1, 2) },
            Regions = [OtherRefKey.ToLink<IRegionGetter>()],
            Lighting = new CellLighting { FogNear = 999f },
            WaterEnvironmentMap = "EnvA.dds"
        };
        Evaluate(comparator, extMaster, extTarget).IsItm.ShouldBeTrue();

        // Exterior CELL: XCLW, XCLC, XCLR, AND FO4 XWEM (no DontShow in gmFO4!) are LIVE
        extTarget.WaterHeight = 75f;
        Evaluate(comparator, extMaster, extTarget).IsItm.ShouldBeFalse();
        extTarget.WaterHeight = 50f;
        extTarget.Grid = new CellGrid { Point = new P2Int(3, 4) };
        Evaluate(comparator, extMaster, extTarget).IsItm.ShouldBeFalse();
        extTarget.Grid = new CellGrid { Point = new P2Int(1, 2) };
        extTarget.Regions = [OtherRefKey2.ToLink<IRegionGetter>()];
        Evaluate(comparator, extMaster, extTarget).IsItm.ShouldBeFalse();
        extTarget.Regions = [OtherRefKey.ToLink<IRegionGetter>()];
        extTarget.WaterEnvironmentMap = "EnvDifferent.dds";
        Evaluate(comparator, extMaster, extTarget).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void NavmeshGeometry_IgnoresNvnmEdgeLinksInQacMode()
    {
        var comparator = CreateComparator();

        var master = new NavigationMesh(RecordKey, Fallout4Release.Fallout4)
        {
            NavmeshGeometry = new NavmeshGeometry()
        };
        master.NavmeshGeometry.EdgeLinks.Add(new EdgeLink { Mesh = OtherRefKey.ToLink<INavigationMeshGetter>(), TriangleIndex = 1 });

        var target = new NavigationMesh(RecordKey, Fallout4Release.Fallout4)
        {
            NavmeshGeometry = new NavmeshGeometry()
        };
        target.NavmeshGeometry.EdgeLinks.Add(new EdgeLink { Mesh = OtherRefKey2.ToLink<INavigationMeshGetter>(), TriangleIndex = 99 });

        Evaluate(comparator, master, target).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void ConditionalDontShowAndGetCp_MessageTemplateActorsAndModelInfo_MatchXEditCallbacks()
    {
        var comparator = CreateComparator();

        // #6 MESG.TNAM DisplayTime: hidden when MessageBox set, LIVE when unset
        var mesgM = new Message(RecordKey, Fallout4Release.Fallout4) { Flags = Message.Flag.MessageBox, DisplayTime = 1 };
        var mesgT = new Message(RecordKey, Fallout4Release.Fallout4) { Flags = Message.Flag.MessageBox, DisplayTime = 10 };
        Evaluate(comparator, mesgM, mesgT).IsItm.ShouldBeTrue();

        mesgM.Flags = 0;
        mesgT.Flags = 0;
        Evaluate(comparator, mesgM, mesgT).IsItm.ShouldBeFalse();

        // #7 NPC_.TPTA TemplateActors:
        // (a) UseTemplateActors == 0 hides entire TemplateActors container -> ITM
        var npcZeroM = new Npc(RecordKey, Fallout4Release.Fallout4)
        {
            UseTemplateActors = 0,
            TemplateActors = new TemplateActors { TraitTemplate = OtherRefKey.ToLink<INpcSpawnGetter>() }
        };
        var npcZeroT = new Npc(RecordKey, Fallout4Release.Fallout4)
        {
            UseTemplateActors = 0,
            TemplateActors = new TemplateActors { TraitTemplate = OtherRefKey2.ToLink<INpcSpawnGetter>() }
        };
        Evaluate(comparator, npcZeroM, npcZeroT).IsItm.ShouldBeTrue();

        // (b) Individual slot gating (Traits enabled -> Stats & Keywords hidden; Keywords bit 12 enabled -> Keywords LIVE)
        var npcSlotM = new Npc(RecordKey, Fallout4Release.Fallout4)
        {
            UseTemplateActors = Npc.TemplateActorType.Traits,
            TemplateActors = new TemplateActors
            {
                TraitTemplate = OtherRefKey.ToLink<INpcSpawnGetter>(),
                StatsTemplate = OtherRefKey.ToLink<INpcSpawnGetter>(),
                KeywordsTemplate = OtherRefKey.ToLink<INpcSpawnGetter>()
            }
        };
        var npcSlotT = new Npc(RecordKey, Fallout4Release.Fallout4)
        {
            UseTemplateActors = Npc.TemplateActorType.Traits,
            TemplateActors = new TemplateActors
            {
                TraitTemplate = OtherRefKey.ToLink<INpcSpawnGetter>(),
                StatsTemplate = OtherRefKey2.ToLink<INpcSpawnGetter>(),
                KeywordsTemplate = OtherRefKey2.ToLink<INpcSpawnGetter>()
            }
        };
        Evaluate(comparator, npcSlotM, npcSlotT).IsItm.ShouldBeTrue();

        // Enabling bit 12 (Keywords, FO4's 13th slot) makes KeywordsTemplate LIVE -> NOT ITM
        npcSlotM.UseTemplateActors = Npc.TemplateActorType.Traits | Npc.TemplateActorType.Keywords;
        npcSlotT.UseTemplateActors = Npc.TemplateActorType.Traits | Npc.TemplateActorType.Keywords;
        Evaluate(comparator, npcSlotM, npcSlotT).IsItm.ShouldBeFalse();

        // (c) cpNormalIgnoreEmpty on TemplateActors: omitted in Target -> ITM; added in Target -> NOT ITM
        var npcOmittedT = new Npc(RecordKey, Fallout4Release.Fallout4)
        {
            UseTemplateActors = Npc.TemplateActorType.Traits | Npc.TemplateActorType.Keywords,
            TemplateActors = null
        };
        Evaluate(comparator, npcSlotM, npcOmittedT).IsItm.ShouldBeTrue();
        Evaluate(comparator, npcOmittedT, npcSlotM).IsItm.ShouldBeFalse();

        // #10 wbModelInfo (AMMO.NAM2, MATT.MODT, PROJ.NAM2):
        // FormVersion < 38 -> DontShow + cpIgnore (ITM); 38..39 -> cpNormal (Override); >= 40 -> cpBenign (ConflictBenign, preserved)
        var ammoM = new Ammunition(RecordKey, Fallout4Release.Fallout4) { FormVersion = 37, ModelInfo = new byte[] { 1, 2 } };
        var ammoT = new Ammunition(RecordKey, Fallout4Release.Fallout4) { FormVersion = 37, ModelInfo = new byte[] { 3, 4 } };
        Evaluate(comparator, ammoM, ammoT).IsItm.ShouldBeTrue();

        ammoM.FormVersion = 39;
        ammoT.FormVersion = 39;
        var ammoNormal = Evaluate(comparator, ammoM, ammoT);
        ammoNormal.IsItm.ShouldBeFalse();
        ammoNormal.ConflictAll.ShouldBe(SemanticConflictAll.Override);

        ammoM.FormVersion = 131;
        ammoT.FormVersion = 131;
        var ammoBenign = Evaluate(comparator, ammoM, ammoT);
        ammoBenign.IsItm.ShouldBeFalse();
        ammoBenign.ConflictAll.ShouldBe(SemanticConflictAll.ConflictBenign);

        var mattM = new MaterialType(RecordKey, Fallout4Release.Fallout4) { FormVersion = 37, ModelData = new byte[] { 1 } };
        var mattT = new MaterialType(RecordKey, Fallout4Release.Fallout4) { FormVersion = 37, ModelData = new byte[] { 2 } };
        Evaluate(comparator, mattM, mattT).IsItm.ShouldBeTrue();
        mattM.FormVersion = 131;
        mattT.FormVersion = 131;
        Evaluate(comparator, mattM, mattT).ConflictAll.ShouldBe(SemanticConflictAll.ConflictBenign);

        var projM = new Projectile(RecordKey, Fallout4Release.Fallout4) { FormVersion = 37, TextureFilesHashes = new byte[] { 1 } };
        var projT = new Projectile(RecordKey, Fallout4Release.Fallout4) { FormVersion = 37, TextureFilesHashes = new byte[] { 2 } };
        Evaluate(comparator, projM, projT).IsItm.ShouldBeTrue();
        projM.FormVersion = 131;
        projT.FormVersion = 131;
        Evaluate(comparator, projM, projT).ConflictAll.ShouldBe(SemanticConflictAll.ConflictBenign);
    }

    [Fact]
    public void Location_PersistentActorAndRefTypeGrid_HiddenWhenLocationResolvesToCell_LiveWhenWorldspace()
    {
        var comparator = CreateComparator();
        var cellKey = new FormKey(Fallout4Esm, 0x001000);
        var wrldKey = new FormKey(Fallout4Esm, 0x001001);

        var mod = new Fallout4Mod(Fallout4Esm, Fallout4Release.Fallout4);
        var block = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        var subBlock = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        subBlock.Cells.Add(new Cell(cellKey, Fallout4Release.Fallout4) { EditorID = "TestInterior" });
        block.SubBlocks.Add(subBlock);
        mod.Cells.Records.Add(block);
        mod.Worldspaces.Add(new Worldspace(wrldKey, Fallout4Release.Fallout4) { EditorID = "TestWorld" });
        var linkCache = mod.ToImmutableLinkCache();

        // Resolving to CELL => Grid hidden => ITM
        var lctnCellM = new Location(RecordKey, Fallout4Release.Fallout4)
        {
            PersistentActorReferencesStatic = [new PersistentActorReference { Location = cellKey.ToLink<IComplexLocationGetter>(), Grid = new P2Int16(1, 2) }],
            LocationRefTypeReferencesStatic = [new LocationRefTypeReference { Location = cellKey.ToLink<IComplexLocationGetter>(), Grid = new P2Int16(3, 4) }]
        };
        var lctnCellT = new Location(RecordKey, Fallout4Release.Fallout4)
        {
            PersistentActorReferencesStatic = [new PersistentActorReference { Location = cellKey.ToLink<IComplexLocationGetter>(), Grid = new P2Int16(9, 9) }],
            LocationRefTypeReferencesStatic = [new LocationRefTypeReference { Location = cellKey.ToLink<IComplexLocationGetter>(), Grid = new P2Int16(8, 8) }]
        };
        Evaluate(comparator, lctnCellM, lctnCellT, linkCache).IsItm.ShouldBeTrue();

        // Resolving to WRLD => Grid LIVE => NOT ITM
        var lctnWrldM = new Location(RecordKey, Fallout4Release.Fallout4)
        {
            PersistentActorReferencesStatic = [new PersistentActorReference { Location = wrldKey.ToLink<IComplexLocationGetter>(), Grid = new P2Int16(1, 2) }]
        };
        var lctnWrldT = new Location(RecordKey, Fallout4Release.Fallout4)
        {
            PersistentActorReferencesStatic = [new PersistentActorReference { Location = wrldKey.ToLink<IComplexLocationGetter>(), Grid = new P2Int16(9, 9) }]
        };
        Evaluate(comparator, lctnWrldM, lctnWrldT, linkCache).IsItm.ShouldBeFalse();
    }

    // -------------------------------------------------------------------------
    // Part B.4.2: cpNormalIgnoreEmpty (DOBJ.DNAM)
    // -------------------------------------------------------------------------

    [Fact]
    public void DefaultObjectManager_NormalIgnoreEmpty_IgnoresOmittedEntriesButPreservesAdditionsAndChanges()
    {
        var comparator = CreateComparator();
        var useKey = new RecordType("GOLD");

        var master = new DefaultObjectManager(RecordKey, Fallout4Release.Fallout4)
        {
            Objects = [new DefaultObjectUse { Use = useKey, Object = OtherRefKey.ToLink<IFallout4MajorRecordGetter>() }]
        };

        // Target omits entry present in Master => cpNormalIgnoreEmpty => ITM
        var targetOmitted = new DefaultObjectManager(RecordKey, Fallout4Release.Fallout4) { Objects = [] };
        Evaluate(comparator, master, targetOmitted).IsItm.ShouldBeTrue();

        // Target adds entry omitted in Master => prevents ITM
        var masterEmpty = new DefaultObjectManager(RecordKey, Fallout4Release.Fallout4) { Objects = [] };
        Evaluate(comparator, masterEmpty, master).IsItm.ShouldBeFalse();

        // Target changes Object for same Use => prevents ITM
        var targetChanged = new DefaultObjectManager(RecordKey, Fallout4Release.Fallout4)
        {
            Objects = [new DefaultObjectUse { Use = useKey, Object = OtherRefKey2.ToLink<IFallout4MajorRecordGetter>() }]
        };
        Evaluate(comparator, master, targetChanged).IsItm.ShouldBeFalse();
    }

    // -------------------------------------------------------------------------
    // Part B.4.5: Header Flags (10 aFlagsToIgnore + 5 Navmesh DontShow) & Subrecord Masks
    // -------------------------------------------------------------------------

    [Fact]
    public void RecordHeaderFlags_AppliesAllTenIgnoredMasksAndFiveNavmeshDontShowTypes()
    {
        var comparator = CreateComparator();

        // 10 aFlagsToIgnore types (including TACT bit 17, ANIO bit 9, PartialForm bit 14, Compressed bit 18)
        Evaluate(comparator,
            new TalkingActivator(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 0 },
            new TalkingActivator(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 1 << 17 }).IsItm.ShouldBeTrue();

        Evaluate(comparator,
            new AnimatedObject(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 0 },
            new AnimatedObject(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 1 << 9 }).IsItm.ShouldBeTrue();

        Evaluate(comparator,
            new Cell(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 0 },
            new Cell(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = (1 << 14) | (1 << 18) }).IsItm.ShouldBeTrue();

        Evaluate(comparator,
            new DialogTopic(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 0 },
            new DialogTopic(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 1 << 14 }).IsItm.ShouldBeTrue();

        Evaluate(comparator,
            new NavigationMesh(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 0 },
            new NavigationMesh(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 1 << 18 }).IsItm.ShouldBeTrue();

        Evaluate(comparator,
            new Location(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 0 },
            new Location(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 1 << 14 }).IsItm.ShouldBeTrue();

        Evaluate(comparator,
            new Landscape(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 0 },
            new Landscape(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 1 << 18 }).IsItm.ShouldBeTrue();

        Evaluate(comparator,
            new Npc(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 0 },
            new Npc(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 1 << 18 }).IsItm.ShouldBeTrue();

        Evaluate(comparator,
            new Quest(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 0 },
            new Quest(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 1 << 14 }).IsItm.ShouldBeTrue();

        Evaluate(comparator,
            new Worldspace(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 0 },
            new Worldspace(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 1 << 14 }).IsItm.ShouldBeTrue();

        // Non-ignored flag bit still prevents ITM
        Evaluate(comparator,
            new TalkingActivator(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 0 },
            new TalkingActivator(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 1 << 15 }).IsItm.ShouldBeFalse();

        // All 5 navmesh mutually-exclusive record header flag types (ACTI, CONT, MSTT, STAT, SCOL)
        const int navFilter = 1 << 26;
        const int navBbox = 1 << 27;
        const int navGround = 1 << 30;

        Evaluate(comparator,
            new Static(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = navBbox },
            new Static(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = navBbox | navFilter }).IsItm.ShouldBeTrue();

        // Negative: differing single clean navmesh flag is LIVE -> NOT ITM
        Evaluate(comparator,
            new Static(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = 0 },
            new Static(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = navFilter }).IsItm.ShouldBeFalse();

        Evaluate(comparator,
            new Fallout4Activator(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = navGround },
            new Fallout4Activator(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = navGround | navBbox }).IsItm.ShouldBeTrue();

        Evaluate(comparator,
            new Container(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = navGround },
            new Container(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = navGround | navFilter }).IsItm.ShouldBeTrue();

        Evaluate(comparator,
            new MovableStatic(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = navFilter },
            new MovableStatic(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = navFilter | navGround }).IsItm.ShouldBeTrue();

        // FO4-only SCOL (StaticCollection)
        Evaluate(comparator,
            new StaticCollection(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = navBbox },
            new StaticCollection(RecordKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = navBbox | navGround }).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void SubrecordFlagMasks_AllActiveUnknownIsUnusedMasks_MaskUnusedBitsWhilePreservingLiveBits()
    {
        var comparator = CreateComparator();

        // #2 wbDODT (0x1F): bit 5 masked, bit 0 live
        Evaluate(comparator,
            new TextureSet(RecordKey, Fallout4Release.Fallout4) { Decal = new Decal { Flags = Decal.Flag.POMShadows } },
            new TextureSet(RecordKey, Fallout4Release.Fallout4) { Decal = new Decal { Flags = Decal.Flag.POMShadows | (Decal.Flag)0x20 } }).IsItm.ShouldBeTrue();
        Evaluate(comparator,
            new TextureSet(RecordKey, Fallout4Release.Fallout4) { Decal = new Decal { Flags = Decal.Flag.POMShadows } },
            new TextureSet(RecordKey, Fallout4Release.Fallout4) { Decal = new Decal { Flags = Decal.Flag.AlphaBlending } }).IsItm.ShouldBeFalse();

        // #3 RACE.VNAM (0x7FFF): bit 15 masked, bit 14 live
        Evaluate(comparator,
            new Race(RecordKey, Fallout4Release.Fallout4) { EquipmentFlags = (EquipTypeFlag)0x0001 },
            new Race(RecordKey, Fallout4Release.Fallout4) { EquipmentFlags = (EquipTypeFlag)0x8001 }).IsItm.ShouldBeTrue();
        Evaluate(comparator,
            new Race(RecordKey, Fallout4Release.Fallout4) { EquipmentFlags = (EquipTypeFlag)0x0001 },
            new Race(RecordKey, Fallout4Release.Fallout4) { EquipmentFlags = (EquipTypeFlag)0x4001 }).IsItm.ShouldBeFalse();

        // #4 IDLE.DATA\Flags (0x0F): bit 4 masked, bit 3 live
        Evaluate(comparator,
            new IdleAnimation(RecordKey, Fallout4Release.Fallout4) { Flags = (IdleAnimation.Flag)0x01 },
            new IdleAnimation(RecordKey, Fallout4Release.Fallout4) { Flags = (IdleAnimation.Flag)0x11 }).IsItm.ShouldBeTrue();
        Evaluate(comparator,
            new IdleAnimation(RecordKey, Fallout4Release.Fallout4) { Flags = (IdleAnimation.Flag)0x01 },
            new IdleAnimation(RecordKey, Fallout4Release.Fallout4) { Flags = (IdleAnimation.Flag)0x09 }).IsItm.ShouldBeFalse();

        // #6 WRLD.PNAM (0x5F): bit 5 (UseImageSpaceData) & bit 7 masked; bit 6 (UseSkyCell) live!
        Evaluate(comparator,
            new Worldspace(RecordKey, Fallout4Release.Fallout4) { Parent = new WorldspaceParent { Flags = WorldspaceParent.Flag.UseSkyCell } },
            new Worldspace(RecordKey, Fallout4Release.Fallout4) { Parent = new WorldspaceParent { Flags = WorldspaceParent.Flag.UseSkyCell | WorldspaceParent.Flag.UseImageSpaceData | (WorldspaceParent.Flag)0x0080 } }).IsItm.ShouldBeTrue();
        Evaluate(comparator,
            new Worldspace(RecordKey, Fallout4Release.Fallout4) { Parent = new WorldspaceParent { Flags = 0 } },
            new Worldspace(RecordKey, Fallout4Release.Fallout4) { Parent = new WorldspaceParent { Flags = WorldspaceParent.Flag.UseSkyCell } }).IsItm.ShouldBeFalse();

        // #7 WRLD.DATA (0xFB): bit 2 (0x04) masked; bit 1 (CannotFastTravel) live!
        Evaluate(comparator,
            new Worldspace(RecordKey, Fallout4Release.Fallout4) { Flags = Worldspace.Flag.SmallWorld },
            new Worldspace(RecordKey, Fallout4Release.Fallout4) { Flags = Worldspace.Flag.SmallWorld | (Worldspace.Flag)0x04 }).IsItm.ShouldBeTrue();
        Evaluate(comparator,
            new Worldspace(RecordKey, Fallout4Release.Fallout4) { Flags = Worldspace.Flag.SmallWorld },
            new Worldspace(RecordKey, Fallout4Release.Fallout4) { Flags = Worldspace.Flag.SmallWorld | Worldspace.Flag.CannotFastTravel }).IsItm.ShouldBeFalse();

        // #8 CELL.XCLC\Flags (0xFF): bit 8 masked; bit 7 live
        Evaluate(comparator,
            new Cell(RecordKey, Fallout4Release.Fallout4) { Grid = new CellGrid { Flags = (CellGrid.Flag)0x01 } },
            new Cell(RecordKey, Fallout4Release.Fallout4) { Grid = new CellGrid { Flags = (CellGrid.Flag)0x0101 } }).IsItm.ShouldBeTrue();
        Evaluate(comparator,
            new Cell(RecordKey, Fallout4Release.Fallout4) { Grid = new CellGrid { Flags = (CellGrid.Flag)0x01 } },
            new Cell(RecordKey, Fallout4Release.Fallout4) { Grid = new CellGrid { Flags = (CellGrid.Flag)0x0081 } }).IsItm.ShouldBeFalse();

        // #9 PACK.PKDT\Flags & PACK.PFO2\SetFlags/ClearFlags (0x28B6_37DD):
        // All masked bits (~0x28B6_37DD = 0xD749_C822) ignored; live bit 29 (0x2000_0000) preserved!
        const Package.Flag maskedPackBits = (Package.Flag)0xD749_C822u;
        const Package.Flag livePackBit = (Package.Flag)0x2000_0000u;

        Evaluate(comparator,
            new Package(RecordKey, Fallout4Release.Fallout4) { Flags = Package.Flag.OffersServices },
            new Package(RecordKey, Fallout4Release.Fallout4) { Flags = Package.Flag.OffersServices | maskedPackBits }).IsItm.ShouldBeTrue();
        Evaluate(comparator,
            new Package(RecordKey, Fallout4Release.Fallout4) { Flags = Package.Flag.OffersServices },
            new Package(RecordKey, Fallout4Release.Fallout4) { Flags = Package.Flag.OffersServices | livePackBit }).IsItm.ShouldBeFalse();

        var pfoM = new Package(RecordKey, Fallout4Release.Fallout4);
        pfoM.ProcedureTree.Add(new PackageBranch { FlagsOverride = new PackageFlagsOverride { SetFlags = Package.Flag.OffersServices, ClearFlags = 0 } });
        var pfoT = new Package(RecordKey, Fallout4Release.Fallout4);
        pfoT.ProcedureTree.Add(new PackageBranch { FlagsOverride = new PackageFlagsOverride { SetFlags = Package.Flag.OffersServices | maskedPackBits, ClearFlags = maskedPackBits } });
        Evaluate(comparator, pfoM, pfoT).IsItm.ShouldBeTrue();

        pfoT.ProcedureTree[0].FlagsOverride!.ClearFlags = livePackBit;
        Evaluate(comparator, pfoM, pfoT).IsItm.ShouldBeFalse();
    }

    // -------------------------------------------------------------------------
    // Part B.4.4 & B.4.1: All 5 PartialForm Types & FormVersion-Gated Fields
    // -------------------------------------------------------------------------

    [Fact]
    public void PartialForms_InheritsOmittedFieldsAcrossAllFiveEligibleTypes_WhileKeepingPartialFormProperties()
    {
        var comparator = CreateComparator();
        const int partialFlag = 1 << 14;

        // 1. CELL PartialForm: inherits omitted Name & Water; keeps EditorID
        var cellM = new Cell(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "DiamondCityHomePlate",
            Flags = Cell.Flag.IsInteriorCell,
            Name = "Home Plate",
            Water = OtherRefKey.ToNullableLink<IWaterGetter>()
        };
        var cellPartialT = new Cell(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "DiamondCityHomePlate",
            Flags = Cell.Flag.IsInteriorCell,
            MajorRecordFlagsRaw = partialFlag
        };
        Evaluate(comparator, cellM, cellPartialT).IsItm.ShouldBeTrue();
        cellPartialT.EditorID = "DiamondCityHomePlateRenamed";
        Evaluate(comparator, cellM, cellPartialT).IsItm.ShouldBeFalse();

        // 2. DIAL PartialForm: inherits omitted Name; keeps EditorID
        var dialM = new DialogTopic(RecordKey, Fallout4Release.Fallout4) { EditorID = "HelloTopic", Name = "Hello" };
        var dialPartialT = new DialogTopic(RecordKey, Fallout4Release.Fallout4) { EditorID = "HelloTopic", MajorRecordFlagsRaw = partialFlag };
        Evaluate(comparator, dialM, dialPartialT).IsItm.ShouldBeTrue();
        dialPartialT.EditorID = "HelloTopicRenamed";
        Evaluate(comparator, dialM, dialPartialT).IsItm.ShouldBeFalse();

        // 3. LCTN PartialForm: inherits omitted Name & Static (LCPR) arrays; keeps EditorID & Added/Removed delta arrays (ACPR/RCPR/...)
        var lctnM = new Location(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "SanctuaryLocation",
            Name = "Sanctuary Hills",
            PersistentActorReferencesStatic = [new PersistentActorReference { Actor = OtherRefKey.ToLink<IPlacedNpcGetter>() }],
            InitiallyDisabledReferencesAdded = [OtherRefKey.ToLink<IPlacedGetter>()]
        };
        var lctnPartialT = new Location(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "SanctuaryLocation",
            MajorRecordFlagsRaw = partialFlag,
            InitiallyDisabledReferencesAdded = [OtherRefKey.ToLink<IPlacedGetter>()]
        };
        Evaluate(comparator, lctnM, lctnPartialT).IsItm.ShouldBeTrue();

        // Differing KeepInPartialForm delta array (ACID) on PartialForm => NOT ITM
        lctnPartialT.InitiallyDisabledReferencesAdded = [OtherRefKey2.ToLink<IPlacedGetter>()];
        Evaluate(comparator, lctnM, lctnPartialT).IsItm.ShouldBeFalse();

        // 4. QUST PartialForm: inherits omitted Name; keeps EditorID & VirtualMachineAdapter (VMAD)
        var questM = new Quest(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "MQ101",
            Name = "War Never Changes",
            VirtualMachineAdapter = new QuestAdapter { Scripts = [new ScriptEntry { Name = "MQ101Script" }] }
        };
        var questPartialT = new Quest(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "MQ101",
            MajorRecordFlagsRaw = partialFlag,
            VirtualMachineAdapter = new QuestAdapter { Scripts = [new ScriptEntry { Name = "MQ101Script" }] }
        };
        Evaluate(comparator, questM, questPartialT).IsItm.ShouldBeTrue();

        // Differing KeepInPartialForm VMAD on PartialForm => NOT ITM
        questPartialT.VirtualMachineAdapter.Scripts[0].Name = "MQ101OtherScript";
        Evaluate(comparator, questM, questPartialT).IsItm.ShouldBeFalse();

        // 5. WRLD PartialForm: inherits omitted Name; keeps EditorID & ObjectBoundsMin/Max (NAM0/NAM9)
        var wrldM = new Worldspace(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "Commonwealth",
            Name = "Commonwealth",
            ObjectBoundsMin = new P2Float(-64f, -64f),
            ObjectBoundsMax = new P2Float(64f, 64f)
        };
        var wrldPartialT = new Worldspace(RecordKey, Fallout4Release.Fallout4)
        {
            EditorID = "Commonwealth",
            MajorRecordFlagsRaw = partialFlag,
            ObjectBoundsMin = new P2Float(-64f, -64f),
            ObjectBoundsMax = new P2Float(64f, 64f)
        };
        Evaluate(comparator, wrldM, wrldPartialT).IsItm.ShouldBeTrue();

        wrldPartialT.ObjectBoundsMin = new P2Float(-32f, -32f);
        Evaluate(comparator, wrldM, wrldPartialT).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void FormVersionGates_ExplImadMatoNpcRaceAndWthr_IgnoreFieldsBelowVersionThreshold()
    {
        var comparator = CreateComparator();

        // EXPL: < 70 AutoFadeDelay, < 91 Stagger, < 97 InnerRadius, < 112 Spawn*
        var explM = new Explosion(RecordKey, Fallout4Release.Fallout4)
        {
            FormVersion = 69,
            PlacedObjectAutoFadeDelay = 1f,
            Stagger = Explosion.StaggerAmount.Small,
            InnerRadius = 10f,
            SpawnPosition = new P3Float(1, 2, 3),
            SpawnSpreadDegrees = 15f,
            SpawnCount = 2
        };
        var explT = new Explosion(RecordKey, Fallout4Release.Fallout4)
        {
            FormVersion = 69,
            PlacedObjectAutoFadeDelay = 9f,
            Stagger = Explosion.StaggerAmount.Large,
            InnerRadius = 99f,
            SpawnPosition = new P3Float(9, 8, 7),
            SpawnSpreadDegrees = 90f,
            SpawnCount = 8
        };
        Evaluate(comparator, explM, explT).IsItm.ShouldBeTrue();
        explM.FormVersion = 112;
        explT.FormVersion = 112;
        Evaluate(comparator, explM, explT).IsItm.ShouldBeFalse();

        // IMAD: < 116 Unknown, < 118 DepthOfFieldVignetteRadius/Strength
        var imadM = new ImageSpaceAdapter(RecordKey, Fallout4Release.Fallout4) { FormVersion = 115, Unknown = 1 };
        imadM.DepthOfFieldVignetteRadius = [new KeyFrame { Time = 0f, Value = 1f }];
        var imadT = new ImageSpaceAdapter(RecordKey, Fallout4Release.Fallout4) { FormVersion = 115, Unknown = 9 };
        imadT.DepthOfFieldVignetteRadius = [new KeyFrame { Time = 1f, Value = 5f }];
        Evaluate(comparator, imadM, imadT).IsItm.ShouldBeTrue();
        imadM.FormVersion = 118;
        imadT.FormVersion = 118;
        Evaluate(comparator, imadM, imadT).IsItm.ShouldBeFalse();

        // MATO: < 19 NormalDampener, < 25 SinglePassColor, < 31 IsSinglePass
        var matoM = new MaterialObject(RecordKey, Fallout4Release.Fallout4)
        {
            FormVersion = 18,
            NormalDampener = 1f,
            SinglePassColor = Color.FromArgb(0, 1, 2, 3),
            IsSinglePass = false
        };
        var matoT = new MaterialObject(RecordKey, Fallout4Release.Fallout4)
        {
            FormVersion = 18,
            NormalDampener = 5f,
            SinglePassColor = Color.FromArgb(0, 9, 8, 7),
            IsSinglePass = true
        };
        Evaluate(comparator, matoM, matoT).IsItm.ShouldBeTrue();
        matoM.FormVersion = 31;
        matoT.FormVersion = 31;
        Evaluate(comparator, matoM, matoT).IsItm.ShouldBeFalse();

        // NPC_.AIDT: < 29 NoSlowApproach
        Evaluate(comparator,
            new Npc(RecordKey, Fallout4Release.Fallout4) { FormVersion = 28, NoSlowApproach = false },
            new Npc(RecordKey, Fallout4Release.Fallout4) { FormVersion = 28, NoSlowApproach = true }).IsItm.ShouldBeTrue();
        Evaluate(comparator,
            new Npc(RecordKey, Fallout4Release.Fallout4) { FormVersion = 29, NoSlowApproach = false },
            new Npc(RecordKey, Fallout4Release.Fallout4) { FormVersion = 29, NoSlowApproach = true }).IsItm.ShouldBeFalse();

        // RACE: OrientationLimitsRoll gated at FormVersion < 101 (xEdit FO4:11129 vs Mutagen XML 98), BeardBipedObject < 124
        var raceM = new Race(RecordKey, Fallout4Release.Fallout4)
        {
            FormVersion = 100,
            OrientationLimitsRoll = 10f,
            BeardBipedObject = BipedObject.Beard
        };
        var raceT = new Race(RecordKey, Fallout4Release.Fallout4)
        {
            FormVersion = 100,
            OrientationLimitsRoll = 90f,
            BeardBipedObject = BipedObject.None
        };
        Evaluate(comparator, raceM, raceT).IsItm.ShouldBeTrue();
        raceM.FormVersion = 101;
        raceT.FormVersion = 101;
        Evaluate(comparator, raceM, raceT).IsItm.ShouldBeFalse();

        // WTHR: < 119 WindTurbulance, < 120 FogDistanceDayFarHeightRange
        var wthrM = new Weather(RecordKey, Fallout4Release.Fallout4)
        {
            FormVersion = 118,
            WindTurbulance = new Percent(0.1),
            FogDistanceDayFarHeightRange = 100f
        };
        var wthrT = new Weather(RecordKey, Fallout4Release.Fallout4)
        {
            FormVersion = 118,
            WindTurbulance = new Percent(0.9),
            FogDistanceDayFarHeightRange = 999f
        };
        Evaluate(comparator, wthrM, wthrT).IsItm.ShouldBeTrue();
        wthrM.FormVersion = 120;
        wthrT.FormVersion = 120;
        Evaluate(comparator, wthrM, wthrT).IsItm.ShouldBeFalse();
    }

    // -------------------------------------------------------------------------
    // Part B.6: AACT.FULL, FLST EDID, All 12 TranslatedString Exceptions, 3 dfStringTrim
    // -------------------------------------------------------------------------

    [Fact]
    public void PlainStringAndEditorIdCasing_ActionRecordNameIsCaseSensitive_FormListEdidIsCaseInsensitive()
    {
        var comparator = CreateComparator();

        // B.6.2 A: AACT.FULL (IActionRecordGetter.Name) MUST be case-SENSITIVE (Mutagen schema bug omitted translated="Normal")
        Evaluate(comparator,
            new ActionRecord(RecordKey, Fallout4Release.Fallout4) { Name = "ActionFire" },
            new ActionRecord(RecordKey, Fallout4Release.Fallout4) { Name = "actionfire" }).IsItm.ShouldBeFalse();
        Evaluate(comparator,
            new ActionRecord(RecordKey, Fallout4Release.Fallout4) { Name = "ActionFire" },
            new ActionRecord(RecordKey, Fallout4Release.Fallout4) { Name = "ActionFire" }).IsItm.ShouldBeTrue();

        // Ordinary plain string (AACT.DNAM Notes) stays case-INSENSITIVE
        Evaluate(comparator,
            new ActionRecord(RecordKey, Fallout4Release.Fallout4) { Notes = "Fire Weapon" },
            new ActionRecord(RecordKey, Fallout4Release.Fallout4) { Notes = "FIRE WEAPON" }).IsItm.ShouldBeTrue();

        // B.6.2 B: FLST.EDID is case-INSENSITIVE, while standard EditorID stays case-SENSITIVE
        Evaluate(comparator,
            new FormList(RecordKey, Fallout4Release.Fallout4) { EditorID = "TestFormList" },
            new FormList(RecordKey, Fallout4Release.Fallout4) { EditorID = "testformlist" }).IsItm.ShouldBeTrue();

        Evaluate(comparator,
            new Weapon(RecordKey, Fallout4Release.Fallout4) { EditorID = "LaserRifle" },
            new Weapon(RecordKey, Fallout4Release.Fallout4) { EditorID = "laserrifle" }).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void TranslatedStrings_AllTwelveAuditedExceptionsAreCaseInsensitive_WhileFo4LStringKcDivergencesStayCaseSensitive()
    {
        var comparator = CreateComparator();

        // #1 & #2: RACE.TTGP -> ITintTemplateOptionGetter.Name & ITintGroupGetter.Name
        var raceTintM = new Race(RecordKey, Fallout4Release.Fallout4);
        raceTintM.HeadData = new GenderedItem<HeadData?>(new HeadData
        {
            TintLayers =
            [
                new TintGroup
                {
                    Name = "Skin Tone",
                    Options = [new TintTemplateOption { Name = "Pale" }]
                }
            ]
        }, null);
        var raceTintT = new Race(RecordKey, Fallout4Release.Fallout4);
        raceTintT.HeadData = new GenderedItem<HeadData?>(new HeadData
        {
            TintLayers =
            [
                new TintGroup
                {
                    Name = "SKIN TONE",
                    Options = [new TintTemplateOption { Name = "PALE" }]
                }
            ]
        }, null);
        Evaluate(comparator, raceTintM, raceTintT).IsItm.ShouldBeTrue();

        // #3 & #4: RACE.MPPN -> IMorphPresetGetter.Name & RACE.FMRN -> IFaceMorphGetter.Name
        var raceMorphM = new Race(RecordKey, Fallout4Release.Fallout4);
        raceMorphM.HeadData = new GenderedItem<HeadData?>(new HeadData
        {
            MorphGroups = [new MorphGroup { MorphPresets = [new MorphPreset { Name = "Preset One" }] }],
            FaceMorphs = [new FaceMorph { Name = "Brow Ridge" }]
        }, null);
        var raceMorphT = new Race(RecordKey, Fallout4Release.Fallout4);
        raceMorphT.HeadData = new GenderedItem<HeadData?>(new HeadData
        {
            MorphGroups = [new MorphGroup { MorphPresets = [new MorphPreset { Name = "PRESET ONE" }] }],
            FaceMorphs = [new FaceMorph { Name = "BROW RIDGE" }]
        }, null);
        Evaluate(comparator, raceMorphM, raceMorphT).IsItm.ShouldBeTrue();

        // #5: FACT.MNAM/FNAM -> IRankGetter.Title (both Male & Female)
        var factM = new Faction(RecordKey, Fallout4Release.Fallout4);
        factM.Ranks.Add(new Rank { Title = new GenderedItem<TranslatedString?>("Paladin", "Sentinel") });
        var factT = new Faction(RecordKey, Fallout4Release.Fallout4);
        factT.Ranks.Add(new Rank { Title = new GenderedItem<TranslatedString?>("PALADIN", "sentinel") });
        Evaluate(comparator, factM, factT).IsItm.ShouldBeTrue();

        // #6: GMST.DATA -> IGameSettingStringGetter.Data
        Evaluate(comparator,
            new GameSettingString(RecordKey, Fallout4Release.Fallout4) { EditorID = "sYes", Data = "Yes" },
            new GameSettingString(RecordKey, Fallout4Release.Fallout4) { EditorID = "sYes", Data = "YES" }).IsItm.ShouldBeTrue();

        // #7 & #8: PERK.EPF2 -> IAPerkEffectGetter.ButtonLabel & PERK.EPFD{7} -> IPerkEntryPointSetTextGetter.Text
        var perkM = new Perk(RecordKey, Fallout4Release.Fallout4);
        perkM.Effects.Add(new PerkEntryPointSetText { ButtonLabel = "Hack", Text = "Override Text" });
        var perkT = new Perk(RecordKey, Fallout4Release.Fallout4);
        perkT.Effects.Add(new PerkEntryPointSetText { ButtonLabel = "HACK", Text = "OVERRIDE TEXT" });
        Evaluate(comparator, perkM, perkT).IsItm.ShouldBeTrue();

        // #9: BPTD.BPTN -> IBodyPartGetter.Name
        var bptdM = new BodyPartData(RecordKey, Fallout4Release.Fallout4);
        bptdM.Parts.Add(new BodyPart { Name = "Torso" });
        var bptdT = new BodyPartData(RecordKey, Fallout4Release.Fallout4);
        bptdT.Parts.Add(new BodyPart { Name = "TORSO" });
        Evaluate(comparator, bptdM, bptdT).IsItm.ShouldBeTrue();

        // #10: AVIF.ANAM -> IActorValueInformationGetter.Abbreviation
        Evaluate(comparator,
            new ActorValueInformation(RecordKey, Fallout4Release.Fallout4) { Abbreviation = "STR" },
            new ActorValueInformation(RecordKey, Fallout4Release.Fallout4) { Abbreviation = "str" }).IsItm.ShouldBeTrue();

        // #11: REGN.RDMP -> IRegionMapGetter.Name
        Evaluate(comparator,
            new Region(RecordKey, Fallout4Release.Fallout4) { Map = new RegionMap { Name = "Glowing Sea" } },
            new Region(RecordKey, Fallout4Release.Fallout4) { Map = new RegionMap { Name = "GLOWING SEA" } }).IsItm.ShouldBeTrue();

        // #12: QUST.NNAM -> IQuestGetter.Description (Mutagen bug: plain wbString modeled as ITranslatedStringGetter)
        // while IQuestObjectiveGetter.DisplayText stays case-SENSITIVE!
        var questM = new Quest(RecordKey, Fallout4Release.Fallout4) { Description = "Out of Time" };
        questM.Objectives.Add(new QuestObjective { DisplayText = "Search Sanctuary" });
        var questT = new Quest(RecordKey, Fallout4Release.Fallout4) { Description = "OUT OF TIME" };
        questT.Objectives.Add(new QuestObjective { DisplayText = "Search Sanctuary" });
        Evaluate(comparator, questM, questT).IsItm.ShouldBeTrue();

        questT.Objectives[0].DisplayText = "SEARCH SANCTUARY";
        Evaluate(comparator, questM, questT).IsItm.ShouldBeFalse();

        // Crucial FO4 vs Skyrim SE divergences (ALL 5 are wbLStringKC -> CASE-SENSITIVE in gmFO4!):
        Evaluate(comparator,
            new Fallout4Activator(RecordKey, Fallout4Release.Fallout4) { ActivateTextOverride = "Activate" },
            new Fallout4Activator(RecordKey, Fallout4Release.Fallout4) { ActivateTextOverride = "ACTIVATE" }).IsItm.ShouldBeFalse();

        Evaluate(comparator,
            new Flora(RecordKey, Fallout4Release.Fallout4) { ActivateTextOverride = "Harvest" },
            new Flora(RecordKey, Fallout4Release.Fallout4) { ActivateTextOverride = "HARVEST" }).IsItm.ShouldBeFalse();

        Evaluate(comparator,
            new Book(RecordKey, Fallout4Release.Fallout4) { Description = "Perk Magazine" },
            new Book(RecordKey, Fallout4Release.Fallout4) { Description = "PERK MAGAZINE" }).IsItm.ShouldBeFalse();

        var mesgM = new Message(RecordKey, Fallout4Release.Fallout4);
        mesgM.MenuButtons.Add(new MessageButton { Text = "Accept" });
        var mesgT = new Message(RecordKey, Fallout4Release.Fallout4);
        mesgT.MenuButtons.Add(new MessageButton { Text = "ACCEPT" });
        Evaluate(comparator, mesgM, mesgT).IsItm.ShouldBeFalse();

        Evaluate(comparator,
            new Npc(RecordKey, Fallout4Release.Fallout4) { ShortName = "Settler" },
            new Npc(RecordKey, Fallout4Release.Fallout4) { ShortName = "SETTLER" }).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void StringTrim_AllThreeDfStringTrimFields_TrimAsciiControlAndWhitespaceWhileKeepingCaseSensitivity()
    {
        var comparator = CreateComparator();

        // #1 DIAL.FULL -> IDialogTopicGetter.Name
        Evaluate(comparator,
            new DialogTopic(RecordKey, Fallout4Release.Fallout4) { Name = " \t\r\nGreetings!\x01 " },
            new DialogTopic(RecordKey, Fallout4Release.Fallout4) { Name = "Greetings!" }).IsItm.ShouldBeTrue();
        Evaluate(comparator,
            new DialogTopic(RecordKey, Fallout4Release.Fallout4) { Name = "" },
            new DialogTopic(RecordKey, Fallout4Release.Fallout4) { Name = "   \t" }).IsItm.ShouldBeTrue();
        Evaluate(comparator,
            new DialogTopic(RecordKey, Fallout4Release.Fallout4) { Name = "Greetings!" },
            new DialogTopic(RecordKey, Fallout4Release.Fallout4) { Name = "greetings!" }).IsItm.ShouldBeFalse();

        // #2 INFO.NAM1 -> IDialogResponseGetter.Text
        var infoTextM = new DialogResponses(RecordKey, Fallout4Release.Fallout4);
        infoTextM.Responses.Add(new DialogResponse { Text = "  Another settlement needs our help.\r\n" });
        var infoTextT = new DialogResponses(RecordKey, Fallout4Release.Fallout4);
        infoTextT.Responses.Add(new DialogResponse { Text = "Another settlement needs our help." });
        Evaluate(comparator, infoTextM, infoTextT).IsItm.ShouldBeTrue();

        infoTextT.Responses[0].Text = "another settlement needs our help.";
        Evaluate(comparator, infoTextM, infoTextT).IsItm.ShouldBeFalse();

        // #3 INFO.RNAM -> IDialogResponsesGetter.Prompt
        Evaluate(comparator,
            new DialogResponses(RecordKey, Fallout4Release.Fallout4) { Prompt = "\t Ask about Vault 111.  " },
            new DialogResponses(RecordKey, Fallout4Release.Fallout4) { Prompt = "Ask about Vault 111." }).IsItm.ShouldBeTrue();
        Evaluate(comparator,
            new DialogResponses(RecordKey, Fallout4Release.Fallout4) { Prompt = "Ask about Vault 111." },
            new DialogResponses(RecordKey, Fallout4Release.Fallout4) { Prompt = "ASK ABOUT VAULT 111." }).IsItm.ShouldBeFalse();
    }
}
