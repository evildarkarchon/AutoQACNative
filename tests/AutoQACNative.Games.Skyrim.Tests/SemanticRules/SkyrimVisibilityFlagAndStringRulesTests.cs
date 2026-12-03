using System.Drawing;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Games.Skyrim.SemanticRules;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Skyrim.Assets;
using Mutagen.Bethesda.Strings;
using Noggog;
using Shouldly;
using Xunit;
using SkyrimActivator = Mutagen.Bethesda.Skyrim.Activator;

namespace AutoQACNative.Games.Skyrim.Tests.SemanticRules;

public sealed class SkyrimVisibilityFlagAndStringRulesTests
{
    private static readonly ModKey SkyrimEsm = ModKey.FromNameAndExtension("Skyrim.esm");
    private static readonly ModKey PatchEsp = ModKey.FromNameAndExtension("Patch.esp");
    private static readonly FormKey RecordKey = new(SkyrimEsm, 0x000800);
    private static readonly FormKey AltRecordKey = new(SkyrimEsm, 0x000801);
    private static readonly FormKey OtherRefKey = new(SkyrimEsm, 0x000900);
    private static readonly FormKey OtherRefKey2 = new(SkyrimEsm, 0x000901);

    private static CompiledSemanticItmComparator CreateComparator()
    {
        var builder = new SemanticRuleRegistryBuilder();
        SkyrimVisibilityFlagAndStringRules.Register(builder);
        return new CompiledSemanticItmComparator(builder.Build());
    }

    private static SemanticItmEvaluationResult Evaluate(
        CompiledSemanticItmComparator comparator,
        IMajorRecordGetter master,
        IMajorRecordGetter target,
        ILinkCache? scopedLinkCache = null)
        => comparator.Evaluate(
            new SemanticChainEntry(target, PatchEsp),
            [new SemanticChainEntry(master, SkyrimEsm)],
            scopedLinkCache);

    [Fact]
    public void Register_BuildsCleanlyWithZeroConflicts_AndPopulatesExpectedPolicies()
    {
        var builder = new SemanticRuleRegistryBuilder();
        SkyrimVisibilityFlagAndStringRules.Register(builder);
        var registry = builder.Build();

        registry.GetRecordRule(typeof(INavigationMeshInfoMapGetter)).NeverItm.ShouldBeTrue();
        registry.GetRecordRule(typeof(INavigationMeshGetter)).AllowBenignConflictRemoval.ShouldBeTrue();
        registry.GetRecordRule(typeof(IGameSettingGetter)).UseEditorIdChaining.ShouldBeTrue();
        registry.GetRecordRule(typeof(ICellGetter)).SupportsPartialForm.ShouldBeTrue();
        registry.GetRecordRule(typeof(IDialogTopicGetter)).SupportsPartialForm.ShouldBeTrue();
        registry.GetRecordRule(typeof(IWorldspaceGetter)).SupportsPartialForm.ShouldBeTrue();
        registry.GetPropertyRule(typeof(INavigationMeshDataGetter), nameof(INavigationMeshDataGetter.EdgeLinks))
            .IsUnconditionallyIgnored.ShouldBeTrue();
        registry.GetPropertyRule(typeof(IDefaultObjectGetter), nameof(IDefaultObjectGetter.Use))
            .Priority.ShouldBe(SemanticConflictPriority.NormalIgnoreEmpty);
        registry.GetPropertyRule(typeof(IDefaultObjectGetter), nameof(IDefaultObjectGetter.Object))
            .Priority.ShouldBe(SemanticConflictPriority.NormalIgnoreEmpty);
    }

    // -------------------------------------------------------------------------
    // Part A.0 & A.8.5: Protected NAVI, NAVM benign flag, GMST chaining, GRUP exclusions
    // -------------------------------------------------------------------------

    [Fact]
    public void EngineDefaults_ProtectsNavi_AndAppliesGmstEditorIdChaining()
    {
        var comparator = CreateComparator();

        var naviMaster = new NavigationMeshInfoMap(RecordKey, SkyrimRelease.SkyrimSE);
        var naviTarget = new NavigationMeshInfoMap(RecordKey, SkyrimRelease.SkyrimSE);
        var naviResult = Evaluate(comparator, naviMaster, naviTarget);
        naviResult.IsItm.ShouldBeFalse();
        naviResult.Reason.ShouldBe(SemanticItmDecisionReason.ProtectedRecordType);

        // GMST: identical FormKey + case-only EditorID diff + identical Data => ITM
        // (Keep lowercase type prefix 'i' because Mutagen GameSetting.EditorID setter calls GameSettingUtility.CorrectEDID.)
        var gmstMaster = new GameSettingInt(RecordKey, SkyrimRelease.SkyrimSE) { EditorID = "iTestSetting", Data = 42 };
        var gmstSameKey = new GameSettingInt(RecordKey, SkyrimRelease.SkyrimSE) { EditorID = "iTESTSETTING", Data = 42 };
        Evaluate(comparator, gmstMaster, gmstSameKey).IsItm.ShouldBeTrue();

        // GMST: different FormKey + matching case-insensitive EditorID + identical Data => preserved (cpBenign on FormID)
        var gmstDiffKey = new GameSettingInt(AltRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "itestsetting", Data = 42 };
        var diffKeyResult = Evaluate(comparator, gmstMaster, gmstDiffKey);
        diffKeyResult.IsItm.ShouldBeFalse();
        diffKeyResult.Reason.ShouldBe(SemanticItmDecisionReason.DifferentFormIdBenignPreserved);

        // GMST: different Data => preserved
        var gmstDiffData = new GameSettingInt(RecordKey, SkyrimRelease.SkyrimSE) { EditorID = "iTestSetting", Data = 99 };
        Evaluate(comparator, gmstMaster, gmstDiffData).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void ExcludeChildGroups_IgnoresEmbeddedGrupChildrenAndMetadataOnCellWorldspaceAndDialogTopic()
    {
        var comparator = CreateComparator();

        // CELL embedded GRUP children & timestamps
        var cellMaster = new Cell(RecordKey, SkyrimRelease.SkyrimSE) { EditorID = "TestCell", Timestamp = 1, UnknownGroupData = 10 };
        var cellTarget = new Cell(RecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestCell",
            Timestamp = 2,
            UnknownGroupData = 20,
            PersistentTimestamp = 3,
            PersistentUnknownGroupData = 30,
            TemporaryTimestamp = 4,
            TemporaryUnknownGroupData = 40,
            Landscape = new Landscape(OtherRefKey, SkyrimRelease.SkyrimSE),
        };
        cellTarget.NavigationMeshes.Add(new NavigationMesh(OtherRefKey2, SkyrimRelease.SkyrimSE));
        cellTarget.Persistent.Add(new PlacedObject(new FormKey(SkyrimEsm, 0x000A00), SkyrimRelease.SkyrimSE));
        cellTarget.Temporary.Add(new PlacedObject(new FormKey(SkyrimEsm, 0x000A01), SkyrimRelease.SkyrimSE));
        Evaluate(comparator, cellMaster, cellTarget).IsItm.ShouldBeTrue();

        // WRLD embedded GRUP children & timestamps
        var wrldMaster = new Worldspace(RecordKey, SkyrimRelease.SkyrimSE) { EditorID = "TestWorld", SubCellsTimestamp = 1, SubCellsUnknown = 1 };
        var wrldTarget = new Worldspace(RecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestWorld",
            SubCellsTimestamp = 99,
            SubCellsUnknown = 42,
            TopCell = new Cell(OtherRefKey, SkyrimRelease.SkyrimSE)
        };
        wrldTarget.SubCells.Add(new WorldspaceBlock { BlockNumberX = 1, BlockNumberY = 2 });
        Evaluate(comparator, wrldMaster, wrldTarget).IsItm.ShouldBeTrue();

        // DIAL embedded Responses & GRUP timestamps/unknown
        var dialMaster = new DialogTopic(RecordKey, SkyrimRelease.SkyrimSE) { EditorID = "TestDial", Timestamp = 1, Unknown = 1 };
        var dialTarget = new DialogTopic(RecordKey, SkyrimRelease.SkyrimSE) { EditorID = "TestDial", Timestamp = 7, Unknown = 8 };
        dialTarget.Responses.Add(new DialogResponses(OtherRefKey, SkyrimRelease.SkyrimSE));
        Evaluate(comparator, dialMaster, dialTarget).IsItm.ShouldBeTrue();
    }

    // -------------------------------------------------------------------------
    // Part A.4.1: Unconditional cpIgnore, Condition Reference, LocationFallback, WEAP Flags
    // -------------------------------------------------------------------------

    [Fact]
    public void Worldspace_IgnoresLargeReferencesOffsetDataAndCanopyShadow_AndHidesWaterEnvMapWhenNotSmallWorld()
    {
        var comparator = CreateComparator();

        var master = new Worldspace(RecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "Tamriel",
            Flags = 0,
            OffsetData = new byte[] { 0x01, 0x02, 0x03, 0x04 },
            CanopyShadow = new AssetLink<SkyrimTextureAssetType>("Textures\\CanopyA.dds"),
            WaterEnvironmentMap = new AssetLink<SkyrimTextureAssetType>("Textures\\EnvA.dds")
        };
        master.LargeReferences.Add(new WorldspaceGridReference { GridPosition = new P2Int16(1, 2) });

        var target = new Worldspace(RecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "Tamriel",
            Flags = 0,
            OffsetData = new byte[] { 0xFF, 0xFE },
            CanopyShadow = new AssetLink<SkyrimTextureAssetType>("Textures\\CanopyB.dds"),
            WaterEnvironmentMap = new AssetLink<SkyrimTextureAssetType>("Textures\\EnvB.dds")
        };
        Evaluate(comparator, master, target).IsItm.ShouldBeTrue();

        // SmallWorld set => WaterEnvironmentMap (XWEM) is LIVE and prevents ITM
        master.Flags = Worldspace.Flag.SmallWorld;
        target.Flags = Worldspace.Flag.SmallWorld;
        Evaluate(comparator, master, target).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void UnconditionalCpIgnore_IgnoresAuditedSubrecordsWhilePreservingNonPropagatingLiveContainers()
    {
        var comparator = CreateComparator();

        // VMAD Version / ObjectFormat + QuestFragmentAlias Version / ObjectFormat + QuestFormVersion
        var qMaster = new Quest(RecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "MQ101",
            QuestFormVersion = 40,
            VirtualMachineAdapter = new QuestAdapter { Version = 5, ObjectFormat = 2 }
        };
        qMaster.VirtualMachineAdapter.Aliases.Add(new QuestFragmentAlias { Version = 5, ObjectFormat = 2 });
        var qTarget = new Quest(RecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "MQ101",
            QuestFormVersion = 44,
            VirtualMachineAdapter = new QuestAdapter { Version = 4, ObjectFormat = 1 }
        };
        qTarget.VirtualMachineAdapter.Aliases.Add(new QuestFragmentAlias { Version = 4, ObjectFormat = 1 });
        Evaluate(comparator, qMaster, qTarget).IsItm.ShouldBeTrue();

        // CSTY.CSMD, DIAL.Subtype (SubtypeName LIVE), MATO.DNAMs, MESG.INAM, NPC_.DispositionBase,
        // PERK.PerkConditionTabCount, REFR.IsMultiBoundPrimitive, SOUN.FNAM/SNDD, TACT.PNAM/FNAM, WATR.MNAM
        var cstyM = new CombatStyle(RecordKey, SkyrimRelease.SkyrimSE) { CSMD = new byte[] { 1 } };
        var cstyT = new CombatStyle(RecordKey, SkyrimRelease.SkyrimSE) { CSMD = new byte[] { 2, 3 } };
        Evaluate(comparator, cstyM, cstyT).IsItm.ShouldBeTrue();

        var dialM = new DialogTopic(RecordKey, SkyrimRelease.SkyrimSE) { Subtype = DialogTopic.SubtypeEnum.Custom, SubtypeName = RecordType.Null };
        var dialT = new DialogTopic(RecordKey, SkyrimRelease.SkyrimSE) { Subtype = DialogTopic.SubtypeEnum.Hello, SubtypeName = RecordType.Null };
        Evaluate(comparator, dialM, dialT).IsItm.ShouldBeTrue();
        dialT.SubtypeName = new RecordType("HELO");
        Evaluate(comparator, dialM, dialT).IsItm.ShouldBeFalse();

        var matoM = new MaterialObject(RecordKey, SkyrimRelease.SkyrimSE);
        matoM.DNAMs.Add(new byte[] { 1, 2 });
        var matoT = new MaterialObject(RecordKey, SkyrimRelease.SkyrimSE);
        Evaluate(comparator, matoM, matoT).IsItm.ShouldBeTrue();

        var mesgM = new Message(RecordKey, SkyrimRelease.SkyrimSE) { INAM = new byte[] { 1, 2, 3, 4 } };
        var mesgT = new Message(RecordKey, SkyrimRelease.SkyrimSE) { INAM = new byte[] { 9, 8, 7, 6 } };
        Evaluate(comparator, mesgM, mesgT).IsItm.ShouldBeTrue();

        var npcM = new Npc(RecordKey, SkyrimRelease.SkyrimSE) { Configuration = new NpcConfiguration { DispositionBase = 10 } };
        var npcT = new Npc(RecordKey, SkyrimRelease.SkyrimSE) { Configuration = new NpcConfiguration { DispositionBase = 75 } };
        Evaluate(comparator, npcM, npcT).IsItm.ShouldBeTrue();

        var perkM = new Perk(RecordKey, SkyrimRelease.SkyrimSE);
        perkM.Effects.Add(new PerkEntryPointModifyValue { PerkConditionTabCount = 1 });
        var perkT = new Perk(RecordKey, SkyrimRelease.SkyrimSE);
        perkT.Effects.Add(new PerkEntryPointModifyValue { PerkConditionTabCount = 3 });
        Evaluate(comparator, perkM, perkT).IsItm.ShouldBeTrue();

        var refrM = new PlacedObject(RecordKey, SkyrimRelease.SkyrimSE) { IsMultiBoundPrimitive = false };
        var refrT = new PlacedObject(RecordKey, SkyrimRelease.SkyrimSE) { IsMultiBoundPrimitive = true };
        Evaluate(comparator, refrM, refrT).IsItm.ShouldBeTrue();

        var sounM = new SoundMarker(RecordKey, SkyrimRelease.SkyrimSE) { FNAM = new byte[] { 1 }, SNDD = new byte[] { 2 } };
        var sounT = new SoundMarker(RecordKey, SkyrimRelease.SkyrimSE) { FNAM = new byte[] { 3 }, SNDD = new byte[] { 4 } };
        Evaluate(comparator, sounM, sounT).IsItm.ShouldBeTrue();

        var tactM = new TalkingActivator(RecordKey, SkyrimRelease.SkyrimSE) { PNAM = 1, FNAM = 2 };
        var tactT = new TalkingActivator(RecordKey, SkyrimRelease.SkyrimSE) { PNAM = 99, FNAM = 88 };
        Evaluate(comparator, tactM, tactT).IsItm.ShouldBeTrue();

        var watrM = new Water(RecordKey, SkyrimRelease.SkyrimSE) { MNAM = new byte[] { 0xAA } };
        var watrT = new Water(RecordKey, SkyrimRelease.SkyrimSE) { MNAM = new byte[] { 0xBB } };
        Evaluate(comparator, watrM, watrT).IsItm.ShouldBeTrue();

        // Non-propagating constructor cpIgnore containers MUST stay LIVE: IDLE.DATA, REFR.XPTL, PACK.PFOR (untemplated)
        var idleM = new IdleAnimation(RecordKey, SkyrimRelease.SkyrimSE) { LoopingSecondsMin = 1 };
        var idleT = new IdleAnimation(RecordKey, SkyrimRelease.SkyrimSE) { LoopingSecondsMin = 5 };
        Evaluate(comparator, idleM, idleT).IsItm.ShouldBeFalse();

        var xptlM = new PlacedObject(RecordKey, SkyrimRelease.SkyrimSE) { RoomPortal = new Bounding { Width = 10f } };
        var xptlT = new PlacedObject(RecordKey, SkyrimRelease.SkyrimSE) { RoomPortal = new Bounding { Width = 20f } };
        Evaluate(comparator, xptlM, xptlT).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void ConditionReference_AndPackageLocationUnionPayloads_HonorConditionalCpIgnore()
    {
        var comparator = CreateComparator();

        // CTDA.Reference ignored when RunOnType != Reference, LIVE when RunOnType == Reference
        var qSubjectM = new Quest(RecordKey, SkyrimRelease.SkyrimSE);
        qSubjectM.DialogConditions.Add(new ConditionFloat
        {
            Data = new GetStageConditionData { RunOnType = Condition.RunOnType.Subject, Reference = OtherRefKey.ToLink<ISkyrimMajorRecordGetter>() }
        });
        var qSubjectT = new Quest(RecordKey, SkyrimRelease.SkyrimSE);
        qSubjectT.DialogConditions.Add(new ConditionFloat
        {
            Data = new GetStageConditionData { RunOnType = Condition.RunOnType.Subject, Reference = OtherRefKey2.ToLink<ISkyrimMajorRecordGetter>() }
        });
        Evaluate(comparator, qSubjectM, qSubjectT).IsItm.ShouldBeTrue();

        qSubjectM.DialogConditions[0].Data.RunOnType = Condition.RunOnType.Reference;
        qSubjectT.DialogConditions[0].Data.RunOnType = Condition.RunOnType.Reference;
        Evaluate(comparator, qSubjectM, qSubjectT).IsItm.ShouldBeFalse();

        // PACK PTDA Self/Unknown payload ignored while CountOrDistance stays LIVE
        var packSelfM = new Package(RecordKey, SkyrimRelease.SkyrimSE);
        packSelfM.Data[0] = new PackageDataTarget { Target = new PackageTargetSelf { Data = 111, CountOrDistance = 5 } };
        var packSelfT = new Package(RecordKey, SkyrimRelease.SkyrimSE);
        packSelfT.Data[0] = new PackageDataTarget { Target = new PackageTargetSelf { Data = 222, CountOrDistance = 5 } };
        Evaluate(comparator, packSelfM, packSelfT).IsItm.ShouldBeTrue();

        ((PackageDataTarget)packSelfT.Data[0]).Target.CountOrDistance = 9;
        Evaluate(comparator, packSelfM, packSelfT).IsItm.ShouldBeFalse();

        var packUnkM = new Package(RecordKey, SkyrimRelease.SkyrimSE);
        packUnkM.Data[0] = new PackageDataTarget { Target = new PackageTargetUnknown { Data = 1 } };
        var packUnkT = new Package(RecordKey, SkyrimRelease.SkyrimSE);
        packUnkT.Data[0] = new PackageDataTarget { Target = new PackageTargetUnknown { Data = 999 } };
        Evaluate(comparator, packUnkM, packUnkT).IsItm.ShouldBeTrue();

        // PLDT/PLVD LocationFallback: NearPackageStart ignores Data; AliasForReference keeps Data LIVE
        var factIgnoredM = new Faction(RecordKey, SkyrimRelease.SkyrimSE)
        {
            VendorLocation = new LocationTargetRadius { Target = new LocationFallback { Type = LocationTargetRadius.LocationType.NearPackageStart, Data = 1 } }
        };
        var factIgnoredT = new Faction(RecordKey, SkyrimRelease.SkyrimSE)
        {
            VendorLocation = new LocationTargetRadius { Target = new LocationFallback { Type = LocationTargetRadius.LocationType.NearPackageStart, Data = 777 } }
        };
        Evaluate(comparator, factIgnoredM, factIgnoredT).IsItm.ShouldBeTrue();

        var factLiveM = new Faction(RecordKey, SkyrimRelease.SkyrimSE)
        {
            VendorLocation = new LocationTargetRadius { Target = new LocationFallback { Type = LocationTargetRadius.LocationType.AliasForReference, Data = 1 } }
        };
        var factLiveT = new Faction(RecordKey, SkyrimRelease.SkyrimSE)
        {
            VendorLocation = new LocationTargetRadius { Target = new LocationFallback { Type = LocationTargetRadius.LocationType.AliasForReference, Data = 2 } }
        };
        Evaluate(comparator, factLiveM, factLiveT).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void WeaponDataFlags_IgnoresAFlagsToIgnoreAndCkCorruptedBits_WhilePreservingLiveBits()
    {
        var comparator = CreateComparator();

        var master = new Weapon(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Data = new WeaponData { Flags = WeaponData.Flag.CantDrop }
        };
        var targetIgnoredBits = new Weapon(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Data = new WeaponData
            {
                Flags = WeaponData.Flag.CantDrop
                    | WeaponData.Flag.Automatic
                    | WeaponData.Flag.HasScope
                    | WeaponData.Flag.HideBackpack
                    | WeaponData.Flag.DontUseFirstPersonIsAnim
                    | WeaponData.Flag.NoJamAfterReload
                    | WeaponData.Flag.DontUseThirdPersonISAnim
            }
        };
        Evaluate(comparator, master, targetIgnoredBits).IsItm.ShouldBeTrue();

        var targetLiveBit = new Weapon(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Data = new WeaponData { Flags = WeaponData.Flag.CantDrop | WeaponData.Flag.BoundWeapon }
        };
        Evaluate(comparator, master, targetLiveBit).IsItm.ShouldBeFalse();
    }

    // -------------------------------------------------------------------------
    // Part A.4.2: CELL interior/exterior, NAVM EdgeLinks, BOOK, LIGH, MESG, PACK, AVIF, LCTN, PROJ
    // -------------------------------------------------------------------------

    [Fact]
    public void Cell_InteriorVsExterior_AppliesConditionalDontShowAndIgnoreRules()
    {
        var comparator = CreateComparator();

        // Interior CELL: XCLW (WaterHeight), XCLC (Grid), XCLR (Regions), LNAM all ignored/hidden -> ITM
        var intMaster = new Cell(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Flags = Cell.Flag.IsInteriorCell,
            WaterHeight = 0f,
            Grid = new CellGrid { Point = new P2Int(1, 2) },
            Regions = [OtherRefKey.ToLink<IRegionGetter>()],
            LNAM = new byte[] { 1 },
            Lighting = new CellLighting { FogNear = 100f },
            WaterEnvironmentMap = "EnvA.dds"
        };
        var intTarget = new Cell(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Flags = Cell.Flag.IsInteriorCell,
            WaterHeight = -2147483648f,
            Grid = new CellGrid { Point = new P2Int(9, 9) },
            Regions = [OtherRefKey2.ToLink<IRegionGetter>()],
            LNAM = new byte[] { 2 },
            Lighting = new CellLighting { FogNear = 100f },
            WaterEnvironmentMap = "EnvA.dds"
        };
        Evaluate(comparator, intMaster, intTarget).IsItm.ShouldBeTrue();

        // Interior CELL: XCLL (Lighting) and XWEM (WaterEnvironmentMap) are LIVE
        intTarget.Lighting = new CellLighting { FogNear = 250f };
        Evaluate(comparator, intMaster, intTarget).IsItm.ShouldBeFalse();
        intTarget.Lighting = new CellLighting { FogNear = 100f };
        intTarget.WaterEnvironmentMap = "EnvB.dds";
        Evaluate(comparator, intMaster, intTarget).IsItm.ShouldBeFalse();

        // Deleted Interior CELL: wbCELLXCLWGetConflictPriority exits early when IsDeleted, so XCLW is LIVE
        var delMaster = new Cell(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Flags = Cell.Flag.IsInteriorCell,
            IsDeleted = true,
            WaterHeight = 10f
        };
        var delTarget = new Cell(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Flags = Cell.Flag.IsInteriorCell,
            IsDeleted = true,
            WaterHeight = 20f
        };
        Evaluate(comparator, delMaster, delTarget).IsItm.ShouldBeFalse();

        // Exterior CELL: XCLL (Lighting) and XWEM (WaterEnvironmentMap) are hidden -> ITM
        var extMaster = new Cell(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Flags = 0,
            WaterHeight = 50f,
            Grid = new CellGrid { Point = new P2Int(1, 2) },
            Regions = [OtherRefKey.ToLink<IRegionGetter>()],
            Lighting = new CellLighting { FogNear = 100f },
            WaterEnvironmentMap = "EnvA.dds"
        };
        var extTarget = new Cell(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Flags = 0,
            WaterHeight = 50f,
            Grid = new CellGrid { Point = new P2Int(1, 2) },
            Regions = [OtherRefKey.ToLink<IRegionGetter>()],
            Lighting = new CellLighting { FogNear = 999f },
            WaterEnvironmentMap = "EnvDifferent.dds"
        };
        Evaluate(comparator, extMaster, extTarget).IsItm.ShouldBeTrue();

        // Exterior CELL: XCLW, XCLC, XCLR are LIVE
        extTarget.WaterHeight = 75f;
        Evaluate(comparator, extMaster, extTarget).IsItm.ShouldBeFalse();
        extTarget.WaterHeight = 50f;
        extTarget.Grid = new CellGrid { Point = new P2Int(3, 4) };
        Evaluate(comparator, extMaster, extTarget).IsItm.ShouldBeFalse();
        extTarget.Grid = new CellGrid { Point = new P2Int(1, 2) };
        extTarget.Regions = [OtherRefKey2.ToLink<IRegionGetter>()];
        Evaluate(comparator, extMaster, extTarget).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void NavigationMesh_IgnoresNvnmEdgeLinksInQacMode()
    {
        var comparator = CreateComparator();

        var master = new NavigationMesh(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Data = new NavigationMeshData()
        };
        master.Data.EdgeLinks.Add(new EdgeLink { Mesh = OtherRefKey.ToLink<INavigationMeshGetter>(), TriangleIndex = 1 });

        var target = new NavigationMesh(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Data = new NavigationMeshData()
        };
        target.Data.EdgeLinks.Add(new EdgeLink { Mesh = OtherRefKey2.ToLink<INavigationMeshGetter>(), TriangleIndex = 99 });

        Evaluate(comparator, master, target).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void ConditionalDontShow_BookLightMessagePackageAvifAndProjectile_MatchXEditCallbacks()
    {
        var comparator = CreateComparator();

        // BOOK.Teaches: hidden when BookTeachesNothing, LIVE when Skill/Spell
        var bookM = new Book(RecordKey, SkyrimRelease.SkyrimSE) { Teaches = new BookTeachesNothing { RawContent = 0x1111 } };
        var bookT = new Book(RecordKey, SkyrimRelease.SkyrimSE) { Teaches = new BookTeachesNothing { RawContent = 0x2222 } };
        Evaluate(comparator, bookM, bookT).IsItm.ShouldBeTrue();

        bookM.Teaches = new BookSkill { Skill = Skill.Alchemy };
        bookT.Teaches = new BookSkill { Skill = Skill.Alteration };
        Evaluate(comparator, bookM, bookT).IsItm.ShouldBeFalse();

        // LIGH: Carry, Falloff, ShadowSpot, Flicker hidden when flags absent
        var lightM = new Light(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Flags = 0,
            Name = "Torch A",
            Time = 10,
            Value = 5,
            Weight = 1f,
            FalloffExponent = 1f,
            FOV = 45f,
            NearClip = 1f,
            FlickerPeriod = 1f,
            FlickerIntensityAmplitude = 0.5f,
            FlickerMovementAmplitude = 2f
        };
        var lightT = new Light(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Flags = 0,
            Name = "Torch B",
            Time = 999,
            Value = 500,
            Weight = 99f,
            FalloffExponent = 9f,
            FOV = 90f,
            NearClip = 50f,
            FlickerPeriod = 9f,
            FlickerIntensityAmplitude = 5f,
            FlickerMovementAmplitude = 20f
        };
        Evaluate(comparator, lightM, lightT).IsItm.ShouldBeTrue();

        // Setting CanBeCarried makes Name/Time/Value/Weight LIVE
        lightM.Flags = Light.Flag.CanBeCarried;
        lightT.Flags = Light.Flag.CanBeCarried;
        Evaluate(comparator, lightM, lightT).IsItm.ShouldBeFalse();

        // ShadowHemisphere makes FalloffExponent LIVE; ShadowSpotlight makes FOV/NearClip LIVE; Pulse makes Flicker LIVE
        var lightFalloffM = new Light(RecordKey, SkyrimRelease.SkyrimSE) { Flags = Light.Flag.ShadowHemisphere, FalloffExponent = 1f };
        var lightFalloffT = new Light(RecordKey, SkyrimRelease.SkyrimSE) { Flags = Light.Flag.ShadowHemisphere, FalloffExponent = 2f };
        Evaluate(comparator, lightFalloffM, lightFalloffT).IsItm.ShouldBeFalse();

        var lightSpotM = new Light(RecordKey, SkyrimRelease.SkyrimSE) { Flags = Light.Flag.ShadowSpotlight, FOV = 45f, NearClip = 1f };
        var lightSpotT = new Light(RecordKey, SkyrimRelease.SkyrimSE) { Flags = Light.Flag.ShadowSpotlight, FOV = 90f, NearClip = 1f };
        Evaluate(comparator, lightSpotM, lightSpotT).IsItm.ShouldBeFalse();

        var lightPulseM = new Light(RecordKey, SkyrimRelease.SkyrimSE) { Flags = Light.Flag.Pulse, FlickerPeriod = 1f };
        var lightPulseT = new Light(RecordKey, SkyrimRelease.SkyrimSE) { Flags = Light.Flag.Pulse, FlickerPeriod = 2f };
        Evaluate(comparator, lightPulseM, lightPulseT).IsItm.ShouldBeFalse();

        // MESG.DisplayTime: hidden when MessageBox set, LIVE when unset
        var mesgM = new Message(RecordKey, SkyrimRelease.SkyrimSE) { Flags = Message.Flag.MessageBox, DisplayTime = 1 };
        var mesgT = new Message(RecordKey, SkyrimRelease.SkyrimSE) { Flags = Message.Flag.MessageBox, DisplayTime = 10 };
        Evaluate(comparator, mesgM, mesgT).IsItm.ShouldBeTrue();

        mesgM.Flags = 0;
        mesgT.Flags = 0;
        Evaluate(comparator, mesgM, mesgT).IsItm.ShouldBeFalse();

        // PACK.ProcedureTree: hidden when PackageTemplate != Null, LIVE (including PFOR Unknown) when Null
        var packM = new Package(RecordKey, SkyrimRelease.SkyrimSE) { PackageTemplate = OtherRefKey.ToLink<IPackageGetter>() };
        packM.ProcedureTree.Add(new PackageBranch { BranchType = "Sequence", Unknown = [new byte[] { 1 }] });
        var packT = new Package(RecordKey, SkyrimRelease.SkyrimSE) { PackageTemplate = OtherRefKey.ToLink<IPackageGetter>() };
        packT.ProcedureTree.Add(new PackageBranch { BranchType = "Procedure", Unknown = [new byte[] { 2 }] });
        Evaluate(comparator, packM, packT).IsItm.ShouldBeTrue();

        packM.PackageTemplate.SetToNull();
        packT.PackageTemplate.SetToNull();
        Evaluate(comparator, packM, packT).IsItm.ShouldBeFalse();

        // AVIF PerkTree root node FNAM hidden when Perk.IsNull && Index == 0, LIVE otherwise
        var avifM = new ActorValueInformation(RecordKey, SkyrimRelease.SkyrimSE);
        avifM.PerkTree.Add(new ActorValuePerkNode { Index = 0, FNAM = new byte[] { 0, 0, 0, 0 } });
        var avifT = new ActorValueInformation(RecordKey, SkyrimRelease.SkyrimSE);
        avifT.PerkTree.Add(new ActorValuePerkNode { Index = 0, FNAM = new byte[] { 1, 0, 0, 0 } });
        Evaluate(comparator, avifM, avifT).IsItm.ShouldBeTrue();

        avifM.PerkTree[0].Index = 1;
        avifT.PerkTree[0].Index = 1;
        Evaluate(comparator, avifM, avifT).IsItm.ShouldBeFalse();

        // PROJ.TextureFilesHashes (wbModelInfo): ignored when FormVersion < 38, LIVE when >= 38
        var projM = new Projectile(RecordKey, SkyrimRelease.SkyrimSE) { FormVersion = 37, TextureFilesHashes = new byte[] { 1, 2 } };
        var projT = new Projectile(RecordKey, SkyrimRelease.SkyrimSE) { FormVersion = 37, TextureFilesHashes = new byte[] { 3, 4 } };
        Evaluate(comparator, projM, projT).IsItm.ShouldBeTrue();

        projM.FormVersion = 44;
        projT.FormVersion = 44;
        Evaluate(comparator, projM, projT).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Location_PersistentActorAndRefTypeGrid_HiddenWhenLocationResolvesToCell_LiveWhenWorldspace()
    {
        var comparator = CreateComparator();
        var cellKey = new FormKey(SkyrimEsm, 0x001000);
        var wrldKey = new FormKey(SkyrimEsm, 0x001001);

        var mod = new SkyrimMod(SkyrimEsm, SkyrimRelease.SkyrimSE);
        var block = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        var subBlock = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        subBlock.Cells.Add(new Cell(cellKey, SkyrimRelease.SkyrimSE) { EditorID = "TestInterior" });
        block.SubBlocks.Add(subBlock);
        mod.Cells.Records.Add(block);
        mod.Worldspaces.Add(new Worldspace(wrldKey, SkyrimRelease.SkyrimSE) { EditorID = "TestWorld" });
        var linkCache = mod.ToImmutableLinkCache();

        // Resolving to CELL => Grid hidden => ITM
        var lctnCellM = new Location(RecordKey, SkyrimRelease.SkyrimSE)
        {
            PersistentActorReferencesStatic = [new PersistentActorReference { Location = cellKey.ToLink<IComplexLocationGetter>(), Grid = new P2Int16(1, 2) }],
            LocationRefTypeReferencesStatic = [new LocationRefTypeReference { Location = cellKey.ToLink<IComplexLocationGetter>(), Grid = new P2Int16(3, 4) }]
        };

        var lctnCellT = new Location(RecordKey, SkyrimRelease.SkyrimSE)
        {
            PersistentActorReferencesStatic = [new PersistentActorReference { Location = cellKey.ToLink<IComplexLocationGetter>(), Grid = new P2Int16(9, 9) }],
            LocationRefTypeReferencesStatic = [new LocationRefTypeReference { Location = cellKey.ToLink<IComplexLocationGetter>(), Grid = new P2Int16(8, 8) }]
        };

        Evaluate(comparator, lctnCellM, lctnCellT, linkCache).IsItm.ShouldBeTrue();

        // Resolving to WRLD => Grid LIVE => NOT ITM
        var lctnWrldM = new Location(RecordKey, SkyrimRelease.SkyrimSE)
        {
            PersistentActorReferencesStatic = [new PersistentActorReference { Location = wrldKey.ToLink<IComplexLocationGetter>(), Grid = new P2Int16(1, 2) }]
        };
        var lctnWrldT = new Location(RecordKey, SkyrimRelease.SkyrimSE)
        {
            PersistentActorReferencesStatic = [new PersistentActorReference { Location = wrldKey.ToLink<IComplexLocationGetter>(), Grid = new P2Int16(9, 9) }]
        };
        Evaluate(comparator, lctnWrldM, lctnWrldT, linkCache).IsItm.ShouldBeFalse();
    }

    // -------------------------------------------------------------------------
    // Part A.4.4: cpNormalIgnoreEmpty (DOBJ.DNAM)
    // -------------------------------------------------------------------------

    [Fact]
    public void DefaultObjectManager_NormalIgnoreEmpty_IgnoresOmittedEntriesButPreservesAdditionsAndChanges()
    {
        var comparator = CreateComparator();
        var useKey = new RecordType("GOLD");

        var master = new DefaultObjectManager(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Objects = [new DefaultObject { Use = useKey, Object = OtherRefKey.ToLink<ISkyrimMajorRecordGetter>() }]
        };

        // Target omits entry present in Master => cpNormalIgnoreEmpty => ITM
        var targetOmitted = new DefaultObjectManager(RecordKey, SkyrimRelease.SkyrimSE) { Objects = [] };
        Evaluate(comparator, master, targetOmitted).IsItm.ShouldBeTrue();

        // Target adds entry omitted in Master => prevents ITM
        var masterEmpty = new DefaultObjectManager(RecordKey, SkyrimRelease.SkyrimSE) { Objects = [] };
        Evaluate(comparator, masterEmpty, master).IsItm.ShouldBeFalse();

        // Target changes Object for same Use => prevents ITM
        var targetChanged = new DefaultObjectManager(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Objects = [new DefaultObject { Use = useKey, Object = OtherRefKey2.ToLink<ISkyrimMajorRecordGetter>() }]
        };
        Evaluate(comparator, master, targetChanged).IsItm.ShouldBeFalse();
    }

    // -------------------------------------------------------------------------
    // Part A.4.5 & A.4.6: Header Flags, Navmesh DontShow Flags, PartialForm, FormVersion Gates
    // -------------------------------------------------------------------------

    [Fact]
    public void RecordHeaderFlags_AppliesIgnoredMasksAndMutuallyExclusiveNavmeshDontShowFlags()
    {
        var comparator = CreateComparator();

        // TACT ignores bit 17 (Radio Station, 0x0002_0000); ANIO ignores bit 9 (0x0000_0200)
        var tactM = new TalkingActivator(RecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = 0 };
        var tactT = new TalkingActivator(RecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = 1 << 17 };
        Evaluate(comparator, tactM, tactT).IsItm.ShouldBeTrue();

        var anioM = new AnimatedObject(RecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = 0 };
        var anioT = new AnimatedObject(RecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = 1 << 9 };
        Evaluate(comparator, anioM, anioT).IsItm.ShouldBeTrue();

        // Navmesh mutually-exclusive record flags on ACTI/CONT/MSTT/STAT:
        // Bit 26 (Filter) hidden when Bit 27 (BoundingBox) is set
        const int navFilter = 1 << 26;
        const int navBbox = 1 << 27;
        const int navGround = 1 << 30;

        var statM = new Static(RecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = navBbox };
        var statT = new Static(RecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = navBbox | navFilter };
        Evaluate(comparator, statM, statT).IsItm.ShouldBeTrue();

        // When neither BBox nor Ground is set, differing Filter bit IS live -> NOT ITM
        var statFilterM = new Static(RecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = 0 };
        var statFilterT = new Static(RecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = navFilter };
        Evaluate(comparator, statFilterM, statFilterT).IsItm.ShouldBeFalse();

        // Ground hides BBox on ACTI, CONT, MSTT
        var actiM = new SkyrimActivator(RecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = navGround };
        var actiT = new SkyrimActivator(RecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = navGround | navBbox };
        Evaluate(comparator, actiM, actiT).IsItm.ShouldBeTrue();

        var contM = new Container(RecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = navGround };
        var contT = new Container(RecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = navGround | navFilter };
        Evaluate(comparator, contM, contT).IsItm.ShouldBeTrue();

        var msttM = new MoveableStatic(RecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = navFilter };
        var msttT = new MoveableStatic(RecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = navFilter | navGround };
        Evaluate(comparator, msttM, msttT).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void PartialForms_InheritsOmittedFieldsOnCellDialAndWrld_WhileKeepingPartialFormProperties()
    {
        var comparator = CreateComparator();
        const int partialFlag = 1 << 14;

        // CELL PartialForm inherits omitted Name & Water
        var cellM = new Cell(RecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "WhiterunBreezehome",
            Flags = Cell.Flag.IsInteriorCell,
            Name = "Breezehome",
            Water = OtherRefKey.ToNullableLink<IWaterGetter>()
        };
        var cellPartialT = new Cell(RecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "WhiterunBreezehome",
            Flags = Cell.Flag.IsInteriorCell,
            MajorRecordFlagsRaw = partialFlag
        };
        Evaluate(comparator, cellM, cellPartialT).IsItm.ShouldBeTrue();

        // KeepInPartialForm EditorID differing on PartialForm => NOT ITM
        cellPartialT.EditorID = "WhiterunBreezehomeRenamed";
        Evaluate(comparator, cellM, cellPartialT).IsItm.ShouldBeFalse();

        // WRLD PartialForm keeps ObjectBoundsMin / ObjectBoundsMax (NAM0/NAM9) and inherits omitted Name
        var wrldM = new Worldspace(RecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "Tamriel",
            Name = "Skyrim",
            ObjectBoundsMin = new P2Float(-64f, -64f),
            ObjectBoundsMax = new P2Float(64f, 64f)
        };
        var wrldPartialT = new Worldspace(RecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "Tamriel",
            MajorRecordFlagsRaw = partialFlag,
            ObjectBoundsMin = new P2Float(-64f, -64f),
            ObjectBoundsMax = new P2Float(64f, 64f)
        };
        Evaluate(comparator, wrldM, wrldPartialT).IsItm.ShouldBeTrue();

        wrldPartialT.ObjectBoundsMin = new P2Float(-32f, -32f);
        Evaluate(comparator, wrldM, wrldPartialT).IsItm.ShouldBeFalse();

        // DIAL PartialForm inherits omitted Name
        var dialM = new DialogTopic(RecordKey, SkyrimRelease.SkyrimSE) { EditorID = "HelloTopic", Name = "Hello" };
        var dialPartialT = new DialogTopic(RecordKey, SkyrimRelease.SkyrimSE) { EditorID = "HelloTopic", MajorRecordFlagsRaw = partialFlag };
        Evaluate(comparator, dialM, dialPartialT).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void FormVersionGates_LgtmMatoMovtSndrAndWthr_IgnoreFieldsOutsideValidVersionRange()
    {
        var comparator = CreateComparator();

        // LGTM: < 34 ignores FogFarColor, FogMax, LightFadeStartDistance, LightFadeEndDistance
        var lgtmM = new LightingTemplate(RecordKey, SkyrimRelease.SkyrimSE)
        {
            FormVersion = 33,
            FogFarColor = Color.FromArgb(0, 10, 20, 30),
            FogMax = 0.2f,
            LightFadeStartDistance = 100f,
            LightFadeEndDistance = 200f
        };
        var lgtmT = new LightingTemplate(RecordKey, SkyrimRelease.SkyrimSE)
        {
            FormVersion = 33,
            FogFarColor = Color.FromArgb(0, 99, 88, 77),
            FogMax = 0.9f,
            LightFadeStartDistance = 500f,
            LightFadeEndDistance = 900f
        };
        Evaluate(comparator, lgtmM, lgtmT).IsItm.ShouldBeTrue();
        lgtmM.FormVersion = 34;
        lgtmT.FormVersion = 34;
        Evaluate(comparator, lgtmM, lgtmT).IsItm.ShouldBeFalse();

        // MATO: < 19 ignores NormalDampener; < 25 ignores SinglePassColor/Flags; < 43 ignores HasSnow
        var matoM = new MaterialObject(RecordKey, SkyrimRelease.SkyrimSE)
        {
            FormVersion = 18,
            NormalDampener = 1f,
            SinglePassColor = Color.FromArgb(0, 1, 2, 3),
            Flags = MaterialObject.Flag.SinglePass,
            HasSnow = false
        };
        var matoT = new MaterialObject(RecordKey, SkyrimRelease.SkyrimSE)
        {
            FormVersion = 18,
            NormalDampener = 5f,
            SinglePassColor = Color.FromArgb(0, 9, 8, 7),
            Flags = 0,
            HasSnow = true
        };
        Evaluate(comparator, matoM, matoT).IsItm.ShouldBeTrue();
        matoM.FormVersion = 43;
        matoT.FormVersion = 43;
        Evaluate(comparator, matoM, matoT).IsItm.ShouldBeFalse();

        // MOVT: < 28 ignores RotateWhileMovingRun
        var movtM = new MovementType(RecordKey, SkyrimRelease.SkyrimSE) { FormVersion = 27, RotateWhileMovingRun = 1f };
        var movtT = new MovementType(RecordKey, SkyrimRelease.SkyrimSE) { FormVersion = 27, RotateWhileMovingRun = 9f };
        Evaluate(comparator, movtM, movtT).IsItm.ShouldBeTrue();
        movtM.FormVersion = 28;
        movtT.FormVersion = 28;
        Evaluate(comparator, movtM, movtT).IsItm.ShouldBeFalse();

        // SNDR: >= 35 ignores String (FNAM); < 34 ignores LoopAndRumble (LNAM)
        var sndrFnamM = new SoundDescriptor(RecordKey, SkyrimRelease.SkyrimSE) { FormVersion = 44, String = "A" };
        var sndrFnamT = new SoundDescriptor(RecordKey, SkyrimRelease.SkyrimSE) { FormVersion = 44, String = "B" };
        Evaluate(comparator, sndrFnamM, sndrFnamT).IsItm.ShouldBeTrue();

        var sndrLnamM = new SoundDescriptor(RecordKey, SkyrimRelease.SkyrimSE) { FormVersion = 33, LoopAndRumble = new SoundLoopAndRumble { RumbleValues = 1 } };
        var sndrLnamT = new SoundDescriptor(RecordKey, SkyrimRelease.SkyrimSE) { FormVersion = 33, LoopAndRumble = new SoundLoopAndRumble { RumbleValues = 9 } };
        Evaluate(comparator, sndrLnamM, sndrLnamT).IsItm.ShouldBeTrue();
        sndrLnamM.FormVersion = 34;
        sndrLnamT.FormVersion = 34;
        Evaluate(comparator, sndrLnamM, sndrLnamT).IsItm.ShouldBeFalse();

        // WTHR: < 31 ignores CloudLodDiffuse/Ambient/FogFar; < 35 SkyStatics; < 37 WaterMultiplier/SunGlare/MoonGlare
        var wthrM = new Weather(RecordKey, SkyrimRelease.SkyrimSE)
        {
            FormVersion = 30,
            CloudLodDiffuseColor = new WeatherColor { Day = Color.FromArgb(0, 1, 2, 3) },
            CloudLodAmbientColor = new WeatherColor { Day = Color.FromArgb(0, 1, 2, 3) },
            FogFarColor = new WeatherColor { Day = Color.FromArgb(0, 1, 2, 3) },
            SkyStaticsColor = new WeatherColor { Day = Color.FromArgb(0, 1, 2, 3) },
            WaterMultiplierColor = new WeatherColor { Day = Color.FromArgb(0, 1, 2, 3) },
            SunGlareColor = new WeatherColor { Day = Color.FromArgb(0, 1, 2, 3) },
            MoonGlareColor = new WeatherColor { Day = Color.FromArgb(0, 1, 2, 3) }
        };
        var wthrT = new Weather(RecordKey, SkyrimRelease.SkyrimSE)
        {
            FormVersion = 30,
            CloudLodDiffuseColor = new WeatherColor { Day = Color.FromArgb(0, 9, 9, 9) },
            CloudLodAmbientColor = new WeatherColor { Day = Color.FromArgb(0, 9, 9, 9) },
            FogFarColor = new WeatherColor { Day = Color.FromArgb(0, 9, 9, 9) },
            SkyStaticsColor = new WeatherColor { Day = Color.FromArgb(0, 9, 9, 9) },
            WaterMultiplierColor = new WeatherColor { Day = Color.FromArgb(0, 9, 9, 9) },
            SunGlareColor = new WeatherColor { Day = Color.FromArgb(0, 9, 9, 9) },
            MoonGlareColor = new WeatherColor { Day = Color.FromArgb(0, 9, 9, 9) }
        };
        Evaluate(comparator, wthrM, wthrT).IsItm.ShouldBeTrue();
        wthrM.FormVersion = 37;
        wthrT.FormVersion = 37;
        Evaluate(comparator, wthrM, wthrT).IsItm.ShouldBeFalse();
    }

    // -------------------------------------------------------------------------
    // Part A.6: Strings, FLST/GMST EDID, All 15 TranslatedString Exceptions, 3 dfStringTrim, AssetLink
    // -------------------------------------------------------------------------

    [Fact]
    public void EditorIdCasing_FormListIsCaseInsensitive_StandardRecordIsCaseSensitive()
    {
        var comparator = CreateComparator();

        var flstM = new FormList(RecordKey, SkyrimRelease.SkyrimSE) { EditorID = "TestFormList" };
        var flstT = new FormList(RecordKey, SkyrimRelease.SkyrimSE) { EditorID = "testformlist" };
        Evaluate(comparator, flstM, flstT).IsItm.ShouldBeTrue();

        var weapM = new Weapon(RecordKey, SkyrimRelease.SkyrimSE) { EditorID = "IronSword" };
        var weapT = new Weapon(RecordKey, SkyrimRelease.SkyrimSE) { EditorID = "ironsword" };
        Evaluate(comparator, weapM, weapT).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void TranslatedStrings_AllFifteenAuditedExceptionsBehaveAsExpected_WhileStandardLStringKcStaysCaseSensitive()
    {
        var comparator = CreateComparator();

        // 1. ACTI.RNAM -> IActivatorGetter.ActivateTextOverride
        Evaluate(comparator,
            new SkyrimActivator(RecordKey, SkyrimRelease.SkyrimSE) { ActivateTextOverride = "Pull" },
            new SkyrimActivator(RecordKey, SkyrimRelease.SkyrimSE) { ActivateTextOverride = "PULL" }).IsItm.ShouldBeTrue();

        // 2. BOOK.CNAM -> IBookGetter.Description (case-insensitive), while BOOK.DESC BookText stays case-sensitive!
        Evaluate(comparator,
            new Book(RecordKey, SkyrimRelease.SkyrimSE) { Description = "Note Text", BookText = "Body" },
            new Book(RecordKey, SkyrimRelease.SkyrimSE) { Description = "NOTE TEXT", BookText = "Body" }).IsItm.ShouldBeTrue();
        Evaluate(comparator,
            new Book(RecordKey, SkyrimRelease.SkyrimSE) { BookText = "Body" },
            new Book(RecordKey, SkyrimRelease.SkyrimSE) { BookText = "BODY" }).IsItm.ShouldBeFalse();

        // 3 & 4. FACT.MNAM & FNAM -> IRankGetter.Title (Male & Female)
        var factM = new Faction(RecordKey, SkyrimRelease.SkyrimSE);
        factM.Ranks.Add(new Rank { Title = new GenderedItem<TranslatedString?>("Thane", "Lady Thane") });
        var factT = new Faction(RecordKey, SkyrimRelease.SkyrimSE);
        factT.Ranks.Add(new Rank { Title = new GenderedItem<TranslatedString?>("THANE", "lady thane") });
        Evaluate(comparator, factM, factT).IsItm.ShouldBeTrue();

        // 5. GMST.DATA -> IGameSettingStringGetter.Data
        Evaluate(comparator,
            new GameSettingString(RecordKey, SkyrimRelease.SkyrimSE) { EditorID = "sYes", Data = "Yes" },
            new GameSettingString(RecordKey, SkyrimRelease.SkyrimSE) { EditorID = "sYes", Data = "YES" }).IsItm.ShouldBeTrue();

        // 6 & 7. PERK.EPF2 -> IAPerkEffectGetter.ButtonLabel & PERK.EPFD{7} -> IPerkEntryPointSetTextGetter.Text
        var perkM = new Perk(RecordKey, SkyrimRelease.SkyrimSE);
        perkM.Effects.Add(new PerkEntryPointSetText { ButtonLabel = "Activate", Text = "Set Text" });
        var perkT = new Perk(RecordKey, SkyrimRelease.SkyrimSE);
        perkT.Effects.Add(new PerkEntryPointSetText { ButtonLabel = "ACTIVATE", Text = "SET TEXT" });
        Evaluate(comparator, perkM, perkT).IsItm.ShouldBeTrue();

        // 8. BPTD.BPTN -> IBodyPartGetter.Name
        var bptdM = new BodyPartData(RecordKey, SkyrimRelease.SkyrimSE);
        bptdM.Parts.Add(new BodyPart { Name = "Torso" });
        var bptdT = new BodyPartData(RecordKey, SkyrimRelease.SkyrimSE);
        bptdT.Parts.Add(new BodyPart { Name = "TORSO" });
        Evaluate(comparator, bptdM, bptdT).IsItm.ShouldBeTrue();

        // 9. MESG.ITXT -> IMessageButtonGetter.Text
        var mesgM = new Message(RecordKey, SkyrimRelease.SkyrimSE);
        mesgM.MenuButtons.Add(new MessageButton { Text = "Continue" });
        var mesgT = new Message(RecordKey, SkyrimRelease.SkyrimSE);
        mesgT.MenuButtons.Add(new MessageButton { Text = "CONTINUE" });
        Evaluate(comparator, mesgM, mesgT).IsItm.ShouldBeTrue();

        // 10. NPC_.SHRT -> INpcGetter.ShortName (while Name FULL stays case-sensitive!)
        Evaluate(comparator,
            new Npc(RecordKey, SkyrimRelease.SkyrimSE) { ShortName = "Guard", Name = "Whiterun Guard" },
            new Npc(RecordKey, SkyrimRelease.SkyrimSE) { ShortName = "GUARD", Name = "Whiterun Guard" }).IsItm.ShouldBeTrue();
        Evaluate(comparator,
            new Npc(RecordKey, SkyrimRelease.SkyrimSE) { Name = "Whiterun Guard" },
            new Npc(RecordKey, SkyrimRelease.SkyrimSE) { Name = "WHITERUN GUARD" }).IsItm.ShouldBeFalse();

        // 11. REGN.RDMP -> IRegionMapGetter.Name
        Evaluate(comparator,
            new Region(RecordKey, SkyrimRelease.SkyrimSE) { Map = new RegionMap { Name = "The Rift" } },
            new Region(RecordKey, SkyrimRelease.SkyrimSE) { Map = new RegionMap { Name = "THE RIFT" } }).IsItm.ShouldBeTrue();

        // 12. FLOR.RNAM -> IFloraGetter.ActivateTextOverride
        Evaluate(comparator,
            new Flora(RecordKey, SkyrimRelease.SkyrimSE) { ActivateTextOverride = "Harvest" },
            new Flora(RecordKey, SkyrimRelease.SkyrimSE) { ActivateTextOverride = "HARVEST" }).IsItm.ShouldBeTrue();

        // 13. WOOP.TNAM -> IWordOfPowerGetter.Translation
        Evaluate(comparator,
            new WordOfPower(RecordKey, SkyrimRelease.SkyrimSE) { Translation = "Force" },
            new WordOfPower(RecordKey, SkyrimRelease.SkyrimSE) { Translation = "FORCE" }).IsItm.ShouldBeTrue();

        // 14. QUST.NNAM root -> IQuestGetter.Description (case-insensitive), while IQuestObjectiveGetter.DisplayText stays case-sensitive!
        var questM = new Quest(RecordKey, SkyrimRelease.SkyrimSE) { Description = "Main Quest" };
        questM.Objectives.Add(new QuestObjective { DisplayText = "Talk to Jarl" });
        var questT = new Quest(RecordKey, SkyrimRelease.SkyrimSE) { Description = "MAIN QUEST" };
        questT.Objectives.Add(new QuestObjective { DisplayText = "Talk to Jarl" });
        Evaluate(comparator, questM, questT).IsItm.ShouldBeTrue();

        questT.Objectives[0].DisplayText = "TALK TO JARL";
        Evaluate(comparator, questM, questT).IsItm.ShouldBeFalse();

        // 15. SNDR.FNAM -> ISoundDescriptorGetter.String (ignored when FormVersion >= 35; raw flags < 35 handled by workarounds module)
        Evaluate(comparator,
            new SoundDescriptor(RecordKey, SkyrimRelease.SkyrimSE) { FormVersion = 44, String = "Ignored1" },
            new SoundDescriptor(RecordKey, SkyrimRelease.SkyrimSE) { FormVersion = 44, String = "Ignored2" }).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void StringTrim_AllThreeDfStringTrimFields_TrimAsciiControlAndWhitespaceWhileKeepingCaseSensitivity()
    {
        var comparator = CreateComparator();

        // 1. DIAL.FULL -> IDialogTopicGetter.Name
        Evaluate(comparator,
            new DialogTopic(RecordKey, SkyrimRelease.SkyrimSE) { Name = " \t\r\nGreetings!\x01 " },
            new DialogTopic(RecordKey, SkyrimRelease.SkyrimSE) { Name = "Greetings!" }).IsItm.ShouldBeTrue();
        Evaluate(comparator,
            new DialogTopic(RecordKey, SkyrimRelease.SkyrimSE) { Name = "" },
            new DialogTopic(RecordKey, SkyrimRelease.SkyrimSE) { Name = "   \t" }).IsItm.ShouldBeTrue();
        Evaluate(comparator,
            new DialogTopic(RecordKey, SkyrimRelease.SkyrimSE) { Name = "Greetings!" },
            new DialogTopic(RecordKey, SkyrimRelease.SkyrimSE) { Name = "greetings!" }).IsItm.ShouldBeFalse();

        // 2. INFO.NAM1 -> IDialogResponseGetter.Text
        var infoTextM = new DialogResponses(RecordKey, SkyrimRelease.SkyrimSE);
        infoTextM.Responses.Add(new DialogResponse { Text = "  Watch the skies.\r\n" });
        var infoTextT = new DialogResponses(RecordKey, SkyrimRelease.SkyrimSE);
        infoTextT.Responses.Add(new DialogResponse { Text = "Watch the skies." });
        Evaluate(comparator, infoTextM, infoTextT).IsItm.ShouldBeTrue();

        infoTextT.Responses[0].Text = "watch the skies.";
        Evaluate(comparator, infoTextM, infoTextT).IsItm.ShouldBeFalse();

        // 3. INFO.RNAM -> IDialogResponsesGetter.Prompt
        Evaluate(comparator,
            new DialogResponses(RecordKey, SkyrimRelease.SkyrimSE) { Prompt = "\t Tell me more.  " },
            new DialogResponses(RecordKey, SkyrimRelease.SkyrimSE) { Prompt = "Tell me more." }).IsItm.ShouldBeTrue();
        Evaluate(comparator,
            new DialogResponses(RecordKey, SkyrimRelease.SkyrimSE) { Prompt = "Tell me more." },
            new DialogResponses(RecordKey, SkyrimRelease.SkyrimSE) { Prompt = "TELL ME MORE." }).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void AssetLinks_CompareGivenPathCaseInsensitively_AndDoNotCollapsePrefixDifferences()
    {
        var comparator = CreateComparator();

        // Case-insensitive GivenPath equality across AssetLink properties (TextureSet Diffuse & Static Model File)
        var txstM = new TextureSet(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Diffuse = new AssetLink<SkyrimTextureAssetType>("Sky\\Sun.dds")
        };
        var txstT = new TextureSet(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Diffuse = new AssetLink<SkyrimTextureAssetType>("SKY\\SUN.DDS")
        };
        Evaluate(comparator, txstM, txstT).IsItm.ShouldBeTrue();

        var statM = new Static(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Model = new Model { File = new AssetLink<SkyrimModelAssetType>("Meshes\\Sky\\Sun.nif") }
        };
        var statT = new Static(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Model = new Model { File = new AssetLink<SkyrimModelAssetType>("meshes\\sky\\sun.nif") }
        };
        Evaluate(comparator, statM, statT).IsItm.ShouldBeTrue();

        // Differing GivenPath prefix ("Textures\\Sky\\Sun.dds" vs "Sky\\Sun.dds") MUST NOT be ITM
        // even though Mutagen's DataRelativePath normalizes both to "textures\\sky\\sun.dds".
        var txstPrefixed = new TextureSet(RecordKey, SkyrimRelease.SkyrimSE)
        {
            Diffuse = new AssetLink<SkyrimTextureAssetType>("Textures\\Sky\\Sun.dds")
        };
        Evaluate(comparator, txstM, txstPrefixed).IsItm.ShouldBeFalse();

        // List of IAssetLinkGetter (SoundDescriptor.SoundFiles): case-insensitive GivenPath equality
        var sndrM = new SoundDescriptor(RecordKey, SkyrimRelease.SkyrimSE);
        sndrM.SoundFiles.Add(new AssetLink<SkyrimSoundAssetType>("Sound\\FX\\Wind.wav"));
        var sndrT = new SoundDescriptor(RecordKey, SkyrimRelease.SkyrimSE);
        sndrT.SoundFiles.Add(new AssetLink<SkyrimSoundAssetType>("sound\\fx\\WIND.WAV"));
        Evaluate(comparator, sndrM, sndrT).IsItm.ShouldBeTrue();
    }
}
