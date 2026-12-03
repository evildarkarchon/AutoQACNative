using System.Buffers.Binary;
using System.Drawing;
using System.Text;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Games.Skyrim.SemanticRules;
using Loqui;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Skyrim.Assets;
using Mutagen.Bethesda.Strings;
using Noggog;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.Games.Skyrim.Tests.SemanticRules;

public sealed class SkyrimNormalizationAndWorkaroundRulesTests
{
    private static readonly ModKey SkyrimEsm = ModKey.FromNameAndExtension("Skyrim.esm");
    private static readonly ModKey UpdateEsm = ModKey.FromNameAndExtension("Update.esm");
    private static readonly ModKey MasterPluginEsp = ModKey.FromNameAndExtension("MasterPlugin.esp");
    private static readonly ModKey PatchEsp = ModKey.FromNameAndExtension("Patch.esp");
    private static readonly FormKey BaseKey = new(SkyrimEsm, 0x000800);
    private static readonly FormKey MasterPluginRecordKey = new(MasterPluginEsp, 0x000800);

    private static CompiledSemanticItmComparator CreateComparator(Action<SemanticRuleRegistryBuilder>? extra = null)
    {
        var builder = new SemanticRuleRegistryBuilder();
        SkyrimNormalizationAndWorkaroundRules.Register(builder);
        extra?.Invoke(builder);
        return new CompiledSemanticItmComparator(builder.Build());
    }

    private static IReadOnlySeparatedMasterPackage CreateMasterPackage(ModKey modKey, params ModKey[] masters)
    {
        var refs = masters.Select(static m => new MasterReference { Master = m }).ToArray();
        return SeparatedMasterPackage.Factory(
            GameRelease.SkyrimSE,
            modKey,
            MasterStyle.Full,
            new MasterReferenceCollection(modKey, refs),
            masterFlagLookup: null);
    }

    private static byte[] PackFormIds(params uint[] formIds)
    {
        var bytes = new byte[formIds.Length * 4];
        for (var i = 0; i < formIds.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4, 4), formIds[i]);
        }

        return bytes;
    }

    private static SemanticItmEvaluationResult EvaluatePair(
        CompiledSemanticItmComparator comparator,
        IMajorRecordGetter master,
        IMajorRecordGetter target,
        IReadOnlySeparatedMasterPackage? masterRefs = null,
        IReadOnlySeparatedMasterPackage? targetRefs = null,
        ModKey? masterModKey = null)
        => comparator.Evaluate(
            new SemanticChainEntry(target, PatchEsp, targetRefs),
            [new SemanticChainEntry(master, masterModKey ?? SkyrimEsm, masterRefs)]);

    // =========================================================================
    // Registry Build & Conflict-Free Verification
    // =========================================================================

    [Fact]
    public void Register_BuildsCleanlyWithZeroConflicts()
    {
        var builder = new SemanticRuleRegistryBuilder();
        Should.NotThrow(() => SkyrimNormalizationAndWorkaroundRules.Register(builder));
        var registry = Should.NotThrow(() => builder.Build());

        registry.GetPropertyRule(typeof(IDialogResponseFlagsGetter), nameof(IDialogResponseFlagsGetter.ResetHours))
            .DivRule.ShouldBe(new SemanticDivRule(2730.625, 2));
        registry.GetPropertyRule(typeof(IPcLevelMultGetter), nameof(IPcLevelMultGetter.LevelMult))
            .DivRule.ShouldBe(new SemanticDivRule(1000.0, 2));
        registry.GetPropertyRule(typeof(INavigationMeshInfoMapGetter), nameof(INavigationMeshInfoMapGetter.NVSI))
            .ByteArrayRule.ShouldBe(new SemanticByteArrayRule(SemanticByteArrayRuleKind.FormIdArray, IsSorted: true));
        registry.GetPropertyRule(typeof(IPlacedObjectGetter), nameof(IPlacedObjectGetter.XORD))
            .ByteArrayRule.ShouldBe(new SemanticByteArrayRule(SemanticByteArrayRuleKind.FormIdArray, IsSorted: false));
        registry.GetPropertyRule(typeof(IPackageDataTopicGetter), nameof(IPackageDataTopicGetter.TPIC))
            .ByteArrayRule.ShouldBe(new SemanticByteArrayRule(SemanticByteArrayRuleKind.FormIdArray, IsSorted: false));
        registry.GetPropertyRule(typeof(IWaterGetter), nameof(IWaterGetter.GNAM))
            .ByteArrayRule.ShouldBe(new SemanticByteArrayRule(SemanticByteArrayRuleKind.FormIdArray, IsSorted: false));
    }

    // =========================================================================
    // Part A.7.1: Custom ctToSortKey Callbacks
    // =========================================================================

    [Fact]
    public void A7_1_NavmeshTriangles_EdgeToStrReindexedEdgeLinksAndVertexToStrEvaluateCorrectly()
    {
        // Pair with EdgeLinks cpIgnore (registered in visibility rules) to verify full xEdit parity.
        var comparator = CreateComparator(b =>
            b.ForRecord<INavigationMeshDataGetter>(r => r.Ignore(static x => x.EdgeLinks)));

        var navA = new FormKey(SkyrimEsm, 0x001001);
        var navB = new FormKey(SkyrimEsm, 0x001002);

        NavigationMesh MakeNavm(bool swapEdgeLinks, FormKey edge0Mesh, bool isCover = false, bool useDuplicateVertexIdx = false)
        {
            var navm = new NavigationMesh(BaseKey, SkyrimRelease.SkyrimSE);
            var data = new NavigationMeshData
            {
                Vertices =
                {
                    new P3Float(0f, 0f, 0f),
                    new P3Float(10f, 0f, 0f),
                    new P3Float(0f, 10f, 0f),
                    new P3Float(0f, 0f, 0f) // duplicate coordinate of vertex 0
                }
            };

            if (!swapEdgeLinks)
            {
                data.EdgeLinks.Add(new EdgeLink { Mesh = edge0Mesh.ToLink<INavigationMeshGetter>(), TriangleIndex = 7 });
                data.EdgeLinks.Add(new EdgeLink { Mesh = navB.ToLink<INavigationMeshGetter>(), TriangleIndex = 3 });
            }
            else
            {
                data.EdgeLinks.Add(new EdgeLink { Mesh = navB.ToLink<INavigationMeshGetter>(), TriangleIndex = 3 });
                data.EdgeLinks.Add(new EdgeLink { Mesh = edge0Mesh.ToLink<INavigationMeshGetter>(), TriangleIndex = 7 });
            }

            data.Triangles.Add(new NavmeshTriangle
            {
                Vertices = new P3Int16(useDuplicateVertexIdx ? (short)3 : (short)0, 1, 2),
                EdgeLink_0_1 = swapEdgeLinks ? (short)1 : (short)0,
                EdgeLink_1_2 = swapEdgeLinks ? (short)0 : (short)1,
                EdgeLink_2_0 = -1,
                Flags = NavmeshTriangle.Flag.EdgeLink_0_1 | NavmeshTriangle.Flag.EdgeLink_1_2,
                CoverFlags = 0x0010,
                IsCover = isCover
            });
            navm.Data = data;
            return navm;
        }

        // Reindexed EdgeLinks pointing to the same (Mesh, TriangleIndex) => ITM
        EvaluatePair(comparator, MakeNavm(false, navA), MakeNavm(true, navA)).IsItm.ShouldBeTrue();

        // Reindexed vertex referencing duplicate coordinates => wbVertexToStr produces identical key => ITM
        EvaluatePair(comparator, MakeNavm(false, navA, useDuplicateVertexIdx: false), MakeNavm(false, navA, useDuplicateVertexIdx: true))
            .IsItm.ShouldBeTrue();

        // Changed external edge target mesh => NOT ITM
        EvaluatePair(comparator, MakeNavm(false, navA), MakeNavm(false, navB)).IsItm.ShouldBeFalse();

        // Changed IsCover (CoverTriangles) => NOT ITM
        EvaluatePair(comparator, MakeNavm(false, navA, isCover: false), MakeNavm(false, navA, isCover: true))
            .IsItm.ShouldBeFalse();
    }

    [Fact]
    public void A7_1_LandscapeVtxtPosition_FormatsRowMajorHexAndComparesSortedOrder()
    {
        var comparator = CreateComparator(b =>
            b.ForRecord<IAlphaLayerGetter>(r => r.SortedArray(static x => x.AlphaLayerData)));

        Landscape MakeLand(params (ushort Pos, float Opacity)[] entries)
        {
            var layer = new AlphaLayer();
            foreach (var (pos, opacity) in entries)
            {
                layer.AlphaLayerData ??= [];
                layer.AlphaLayerData.Add(new AlphaLayerData { Position = pos, Opacity = opacity });
            }

            var land = new Landscape(BaseKey, SkyrimRelease.SkyrimSE);
            land.Layers.Add(layer);
            return land;
        }

        // Reordered VTXT positions (row 1 col 2 = 19, row 0 col 5 = 5) => ITM
        EvaluatePair(comparator, MakeLand((19, 0.5f), (5, 1.0f)), MakeLand((5, 1.0f), (19, 0.5f))).IsItm.ShouldBeTrue();

        // Different position => NOT ITM
        EvaluatePair(comparator, MakeLand((19, 0.5f)), MakeLand((20, 0.5f))).IsItm.ShouldBeFalse();
    }

    // =========================================================================
    // Part A.7.2: Lossy 2-Decimal wbDiv / wbDivF Quantization
    // =========================================================================

    [Fact]
    public void A7_2_InfoResetHours_QuantizesToTwoDecimalPlacesMatchingWbDivF()
    {
        var comparator = CreateComparator();

        DialogResponses MakeInfo(ushort rawU16) => new(BaseKey, SkyrimRelease.SkyrimSE)
        {
            Flags = new DialogResponseFlags
            {
                ResetHours = rawU16 / 65535f * 24f
            }
        };

        // Raw 2731 (1.000137h) and 2735 (1.001602h) both round to 1.00h at 2 decimals => ITM
        EvaluatePair(comparator, MakeInfo(2731), MakeInfo(2735)).IsItm.ShouldBeTrue();

        // Raw 2731 (1.00h) vs 2760 (1.010757h -> 1.01h) => NOT ITM
        EvaluatePair(comparator, MakeInfo(2731), MakeInfo(2760)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void A7_2_And_A7_3_NpcLevelMult_ClampsToRangeAndQuantizesToTwoDecimals()
    {
        var comparator = CreateComparator();

        Npc MakeNpc(float levelMult) => new(BaseKey, SkyrimRelease.SkyrimSE)
        {
            Configuration = new NpcConfiguration
            {
                Level = new PcLevelMult { LevelMult = levelMult }
            }
        };

        // Lossy 2-decimal wbDiv(1000, 2): raw 1001 (1.001) and 1004 (1.004) both sort as 1.00 => ITM
        EvaluatePair(comparator, MakeNpc(1.001f), MakeNpc(1.004f)).IsItm.ShouldBeTrue();

        // wbACBSLevelMultAfterLoad lower clamp: 0.05f clamps to 0.10f => ITM
        EvaluatePair(comparator, MakeNpc(0.05f), MakeNpc(0.10f)).IsItm.ShouldBeTrue();

        // wbACBSLevelMultAfterLoad upper clamp: 15.0f clamps to 10.00f => ITM
        EvaluatePair(comparator, MakeNpc(15.0f), MakeNpc(10.00f)).IsItm.ShouldBeTrue();

        // Distinct quantized values inside valid range: 1.00f vs 1.02f => NOT ITM
        EvaluatePair(comparator, MakeNpc(1.00f), MakeNpc(1.02f)).IsItm.ShouldBeFalse();
    }

    // =========================================================================
    // Part A.7.3: Active SetAfterLoad Normalizations
    // =========================================================================

    [Fact]
    public void A7_3_AvifCnam_ClampsValuesAboveThreeToZero()
    {
        var comparator = CreateComparator();

        ActorValueInformation MakeAvif(uint category)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, category);
            return new ActorValueInformation(BaseKey, SkyrimRelease.SkyrimSE) { CNAM = bytes };
        }

        // > 3 clamps to 0 => ITM
        EvaluatePair(comparator, MakeAvif(0), MakeAvif(4)).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, MakeAvif(99), MakeAvif(0)).IsItm.ShouldBeTrue();

        // Valid distinct categories 1 vs 2 => NOT ITM
        EvaluatePair(comparator, MakeAvif(1), MakeAvif(2)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void A7_3_CellWaterHeight_SynthesizesDefaultWhenHasWaterAndNormalizesMinToZero()
    {
        var comparator = CreateComparator();

        Cell MakeCell(Cell.Flag flags, float? waterHeight) => new(BaseKey, SkyrimRelease.SkyrimSE)
        {
            Flags = flags,
            WaterHeight = waterHeight
        };

        // HasWater + null synthesizes Default (float.MaxValue) => ITM
        EvaluatePair(
            comparator,
            MakeCell(Cell.Flag.HasWater, null),
            MakeCell(Cell.Flag.HasWater, float.MaxValue)).IsItm.ShouldBeTrue();

        // Min (-float.MaxValue) normalizes to 0.0f => ITM
        EvaluatePair(
            comparator,
            MakeCell(Cell.Flag.HasWater, -float.MaxValue),
            MakeCell(Cell.Flag.HasWater, 0.0f)).IsItm.ShouldBeTrue();

        // Without HasWater, null stays absent vs explicit 0.0f => NOT ITM
        EvaluatePair(
            comparator,
            MakeCell(default, null),
            MakeCell(default, 0.0f)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void A7_3_DefaultObjectManager_DropsZeroUseEntries()
    {
        var comparator = CreateComparator(b => b
            .ForRecord<IDefaultObjectManagerGetter>(r => r.SortedArray(static x => x.Objects))
            .ForRecord<IDefaultObjectGetter>(r => r
                .IgnoreWhenEmpty(static x => x.Use)
                .IgnoreWhenEmpty(static x => x.Object)));

        var liveRecordType = new RecordType("GOLD");
        var goldKey = new FormKey(SkyrimEsm, 0x00000F);
        var otherKey = new FormKey(SkyrimEsm, 0x000010);

        DefaultObjectManager MakeDobj(params (RecordType Use, FormKey Obj)[] items)
        {
            var dobj = new DefaultObjectManager(BaseKey, SkyrimRelease.SkyrimSE) { Objects = [] };
            foreach (var (use, obj) in items)
            {
                dobj.Objects.Add(new DefaultObject
                {
                    Use = use,
                    Object = obj.ToLink<ISkyrimMajorRecordGetter>()
                });
            }

            return dobj;
        }

        // Extra Use == 0 entry dropped on load => ITM whether present on Master or Override
        EvaluatePair(
            comparator,
            MakeDobj((new RecordType(0), otherKey), (liveRecordType, goldKey)),
            MakeDobj((liveRecordType, goldKey))).IsItm.ShouldBeTrue();

        EvaluatePair(
            comparator,
            MakeDobj((liveRecordType, goldKey)),
            MakeDobj((liveRecordType, goldKey), (new RecordType(0), otherKey))).IsItm.ShouldBeTrue();

        // Live Use != 0 object change => NOT ITM
        EvaluatePair(
            comparator,
            MakeDobj((liveRecordType, goldKey)),
            MakeDobj((liveRecordType, otherKey))).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void A7_3_MessageDisplayTime_IgnoredWhenMessageBoxFlagSet()
    {
        var comparator = CreateComparator();

        Message MakeMesg(Message.Flag flags, uint? displayTime) => new(BaseKey, SkyrimRelease.SkyrimSE)
        {
            Flags = flags,
            DisplayTime = displayTime
        };

        // MessageBox flag strips TNAM => ITM
        EvaluatePair(comparator, MakeMesg(Message.Flag.MessageBox, 5), MakeMesg(Message.Flag.MessageBox, null)).IsItm.ShouldBeTrue();

        // Notification (MessageBox not set) => TNAM is live => NOT ITM
        EvaluatePair(comparator, MakeMesg(default, 5), MakeMesg(default, 10)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void A7_3_PackageScheduleDate_ClampsToMaxDayForMonth()
    {
        var comparator = CreateComparator();

        Package MakePack(sbyte month, byte date, ushort formVersion = 44) => new(BaseKey, SkyrimRelease.SkyrimSE)
        {
            FormVersion = formVersion,
            ScheduleMonth = month,
            ScheduleDate = date
        };

        // FormVersion < 122 uses 0-based month (+1): ScheduleMonth=1 -> February (max 28)
        EvaluatePair(comparator, MakePack(1, 31), MakePack(1, 28)).IsItm.ShouldBeTrue();

        // ScheduleMonth=3 -> April (max 30)
        EvaluatePair(comparator, MakePack(3, 31), MakePack(3, 30)).IsItm.ShouldBeTrue();

        // ScheduleMonth=0 -> January (max 31): 30 vs 31 => NOT ITM
        EvaluatePair(comparator, MakePack(0, 30), MakePack(0, 31)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void A7_3_PerkNumRanks_NormalizesZeroToOne()
    {
        var comparator = CreateComparator();

        Perk MakePerk(byte numRanks) => new(BaseKey, SkyrimRelease.SkyrimSE)
        {
            NumRanks = numRanks
        };

        EvaluatePair(comparator, MakePerk(0), MakePerk(1)).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, MakePerk(1), MakePerk(2)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void A7_3_PlacedObjectAfterLoad_NormalizesLockLevelZeroToNoviceAndStripsRoomPortalWhenLocked()
    {
        var comparator = CreateComparator();

        PlacedObject MakeRefr(LockData? lockData, Bounding? roomPortal) => new(BaseKey, SkyrimRelease.SkyrimSE)
        {
            Lock = lockData,
            RoomPortal = roomPortal
        };

        // XLOC present: Level 0 -> Novice (1) AND XPTL removed => ITM
        EvaluatePair(
            comparator,
            MakeRefr(new LockData { Level = (LockLevel)0 }, new Bounding { Width = 100f }),
            MakeRefr(new LockData { Level = LockLevel.Novice }, null)).IsItm.ShouldBeTrue();

        // XLOC present: distinct non-zero lock levels => NOT ITM
        EvaluatePair(
            comparator,
            MakeRefr(new LockData { Level = LockLevel.Novice }, null),
            MakeRefr(new LockData { Level = LockLevel.Master }, null)).IsItm.ShouldBeFalse();

        // XLOC absent: XPTL (RoomPortal) is NOT stripped => differing Width is NOT ITM
        EvaluatePair(
            comparator,
            MakeRefr(null, new Bounding { Width = 100f }),
            MakeRefr(null, new Bounding { Width = 200f })).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void A7_3_RegionPointListData_CanonicalizesReversedPolygonWinding()
    {
        var comparator = CreateComparator();

        Region MakeRegion(params P2Float[] points)
        {
            var area = new RegionArea { RegionPointListData = new ExtendedList<P2Float>(points) };
            var regn = new Region(BaseKey, SkyrimRelease.SkyrimSE);
            regn.RegionAreas.Add(area);
            return regn;
        }

        // Reversed winding where first.X > last.X canonicalizes identically => ITM
        EvaluatePair(
            comparator,
            MakeRegion(new P2Float(0f, 0f), new P2Float(5f, 10f), new P2Float(10f, 0f)),
            MakeRegion(new P2Float(10f, 0f), new P2Float(5f, 10f), new P2Float(0f, 0f))).IsItm.ShouldBeTrue();

        // Tie on X, first.Y > last.Y reverses => ITM
        EvaluatePair(
            comparator,
            MakeRegion(new P2Float(5f, 1f), new P2Float(8f, 3f), new P2Float(5f, 9f)),
            MakeRegion(new P2Float(5f, 9f), new P2Float(8f, 3f), new P2Float(5f, 1f))).IsItm.ShouldBeTrue();

        // Genuinely different middle point => NOT ITM
        EvaluatePair(
            comparator,
            MakeRegion(new P2Float(0f, 0f), new P2Float(5f, 10f), new P2Float(10f, 0f)),
            MakeRegion(new P2Float(0f, 0f), new P2Float(5f, 20f), new P2Float(10f, 0f))).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void A7_3_ScrollSpit_IgnoresNormalizedTypeAndCastType()
    {
        var comparator = CreateComparator();

        Scroll MakeScroll(SpellType type, CastType castType, uint baseCost = 50) => new(BaseKey, SkyrimRelease.SkyrimSE)
        {
            Type = type,
            CastType = castType,
            BaseCost = baseCost
        };

        // wbScrollTypeAfterLoad & wbScrollCastAfterLoad force Type=0, CastType=3 => ITM
        EvaluatePair(
            comparator,
            MakeScroll(SpellType.Spell, CastType.FireAndForget),
            MakeScroll(SpellType.Ability, CastType.Concentration)).IsItm.ShouldBeTrue();

        // Live BaseCost difference => NOT ITM
        EvaluatePair(
            comparator,
            MakeScroll(SpellType.Spell, CastType.FireAndForget, baseCost: 50),
            MakeScroll(SpellType.Spell, CastType.FireAndForget, baseCost: 75)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void A7_3_WeaponDataFlags_MasksCkCorruptedBitsAndIgnoredFlags()
    {
        var comparator = CreateComparator();

        Weapon MakeWeap(WeaponData.Flag flags) => new(BaseKey, SkyrimRelease.SkyrimSE)
        {
            Data = new WeaponData { Flags = flags }
        };

        // Random CK bits cleared by wbWEAPAfterLoad (0x0040 & 0x0100_0000) + aFlagsToIgnore => ITM
        var noisyFlags = WeaponData.Flag.CantDrop
            | WeaponData.Flag.DontUseFirstPersonIsAnim
            | WeaponData.Flag.DontUseThirdPersonISAnim
            | WeaponData.Flag.Automatic
            | WeaponData.Flag.HasScope
            | WeaponData.Flag.HideBackpack
            | WeaponData.Flag.NoJamAfterReload;

        EvaluatePair(comparator, MakeWeap(WeaponData.Flag.CantDrop), MakeWeap(noisyFlags)).IsItm.ShouldBeTrue();

        // Live gameplay flag difference (CantDrop vs NonHostile) => NOT ITM
        EvaluatePair(comparator, MakeWeap(WeaponData.Flag.CantDrop), MakeWeap(WeaponData.Flag.NonHostile)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void A7_3_WorldspaceAfterSet_PrunesInheritedSubrecordsBasedOnParentFlags()
    {
        var comparator = CreateComparator();
        var parentWorldKey = new FormKey(SkyrimEsm, 0x00003C);
        var waterA = new FormKey(SkyrimEsm, 0x000018);
        var waterB = new FormKey(SkyrimEsm, 0x000019);
        var climateA = new FormKey(SkyrimEsm, 0x00015F);
        var climateB = new FormKey(SkyrimEsm, 0x000160);

        Worldspace MakeWorld(WorldspaceParent.Flag parentFlags, bool alternateValues) => new(BaseKey, SkyrimRelease.SkyrimSE)
        {
            Parent = new WorldspaceParent
            {
                Worldspace = parentWorldKey.ToLink<IWorldspaceGetter>(),
                Flags = parentFlags
            },
            LandDefaults = new WorldspaceLandDefaults { DefaultLandHeight = alternateValues ? -1000f : -2048f },
            LodWater = (alternateValues ? waterB : waterA).ToNullableLink<IWaterGetter>(),
            LodWaterHeight = alternateValues ? 100f : 0f,
            MapImage = new AssetLink<SkyrimTextureAssetType>(alternateValues ? @"textures\b.dds" : @"textures\a.dds"),
            MapData = new WorldspaceMap { UsableDimensions = alternateValues ? new P2Int(2048, 2048) : new P2Int(1024, 1024) },
            Water = (alternateValues ? waterB : waterA).ToNullableLink<IWaterGetter>(),
            Climate = (alternateValues ? climateB : climateA).ToNullableLink<IClimateGetter>()
        };

        var allInherited = WorldspaceParent.Flag.UseLandData
            | WorldspaceParent.Flag.UseLodData
            | WorldspaceParent.Flag.UseMapData
            | WorldspaceParent.Flag.UseWaterData
            | WorldspaceParent.Flag.UseClimateData;

        // All 5 Use* flags set => all inherited subrecords pruned => ITM
        EvaluatePair(comparator, MakeWorld(allInherited, false), MakeWorld(allInherited, true)).IsItm.ShouldBeTrue();

        // Removing UseWaterData makes Water live => NOT ITM
        EvaluatePair(
            comparator,
            MakeWorld(allInherited & ~WorldspaceParent.Flag.UseWaterData, false),
            MakeWorld(allInherited & ~WorldspaceParent.Flag.UseWaterData, true)).IsItm.ShouldBeFalse();

        // Removing UseLodData makes LodWater/LodWaterHeight live => NOT ITM
        EvaluatePair(
            comparator,
            MakeWorld(allInherited & ~WorldspaceParent.Flag.UseLodData, false),
            MakeWorld(allInherited & ~WorldspaceParent.Flag.UseLodData, true)).IsItm.ShouldBeFalse();
    }

    // =========================================================================
    // Part A.7.4: SetOptionalFrom (esOptionalAndMissing)
    // =========================================================================

    [Fact]
    public void A7_4_SetOptionalFrom_TreatsAbsentTailAsEqualToExplicitAllZeroTail()
    {
        var comparator = CreateComparator();

        // CombatStyle.Melee (CSME SetOptionalFrom(0)): null vs all-zero struct => ITM; non-zero => NOT ITM
        var cstyNull = new CombatStyle(BaseKey, SkyrimRelease.SkyrimSE) { Melee = null };
        var cstyZero = new CombatStyle(BaseKey, SkyrimRelease.SkyrimSE) { Melee = new CombatStyleMelee() };
        var cstyLive = new CombatStyle(BaseKey, SkyrimRelease.SkyrimSE)
        {
            Melee = new CombatStyleMelee { AttackStaggeredMult = 1.5f }
        };

        EvaluatePair(comparator, cstyNull, cstyZero).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, cstyNull, cstyLive).IsItm.ShouldBeFalse();

        // ObjectEffect.WornRestrictions (ENCH.ENIT SetOptionalFrom(8)): absent (null) vs explicit FormKey.Null => ITM
        var enchAbsent = new ObjectEffect(BaseKey, SkyrimRelease.SkyrimSE);
        var enchZero = new ObjectEffect(BaseKey, SkyrimRelease.SkyrimSE)
        {
            WornRestrictions = FormKey.Null.ToNullableLink<IFormListGetter>()
        };
        var enchLive = new ObjectEffect(BaseKey, SkyrimRelease.SkyrimSE)
        {
            WornRestrictions = new FormKey(SkyrimEsm, 0x001234).ToNullableLink<IFormListGetter>()
        };

        EvaluatePair(comparator, enchAbsent, enchZero).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, enchAbsent, enchLive).IsItm.ShouldBeFalse();
    }

    // =========================================================================
    // Part A.8.4: All 4 <ByteArray> Unremapped FormIDs + WTHR <ByteArray> wbStrings
    // =========================================================================

    [Fact]
    public void A8_4_FormIdByteArray_1_NaviNvsi_RemapsAndSortsAcrossDifferingMasterIndices()
    {
        var comparator = CreateComparator();

        // MasterPlugin.esp master table: [00=Skyrim.esm, 01=Update.esm]; Patch.esp master table: [00=Update.esm, 01=Skyrim.esm]
        var masterRefs = CreateMasterPackage(MasterPluginEsp, SkyrimEsm, UpdateEsm);
        var targetRefs = CreateMasterPackage(PatchEsp, UpdateEsm, SkyrimEsm);

        // Master NVSI: [Skyrim:0x1111 (idx 00), Update:0x2222 (idx 01)]
        // Target NVSI: [Update:0x2222 (idx 00), Skyrim:0x1111 (idx 01)] (REORDERED + remapped local indices!)
        var masterNavi = new NavigationMeshInfoMap(MasterPluginRecordKey, SkyrimRelease.SkyrimSE)
        {
            NVSI = PackFormIds(0x0000_1111u, 0x0100_2222u)
        };
        var targetNaviSame = new NavigationMeshInfoMap(MasterPluginRecordKey, SkyrimRelease.SkyrimSE)
        {
            NVSI = PackFormIds(0x0000_2222u, 0x0100_1111u)
        };
        var targetNaviDiff = new NavigationMeshInfoMap(MasterPluginRecordKey, SkyrimRelease.SkyrimSE)
        {
            NVSI = PackFormIds(0x0000_2222u, 0x0100_9999u)
        };

        EvaluatePair(comparator, masterNavi, targetNaviSame, masterRefs, targetRefs, MasterPluginEsp).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, masterNavi, targetNaviDiff, masterRefs, targetRefs, MasterPluginEsp).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void A8_4_FormIdByteArray_2_RefrXord_RemapsFourFormIdsOrderSensitively()
    {
        var comparator = CreateComparator();
        var masterRefs = CreateMasterPackage(MasterPluginEsp, SkyrimEsm, UpdateEsm);
        var targetRefs = CreateMasterPackage(PatchEsp, UpdateEsm, SkyrimEsm);

        var masterRefr = new PlacedObject(MasterPluginRecordKey, SkyrimRelease.SkyrimSE)
        {
            XORD = PackFormIds(0x0000_0100u, 0x0100_0200u, 0x0000_0300u, 0x0000_0000u)
        };
        var targetRefrSame = new PlacedObject(MasterPluginRecordKey, SkyrimRelease.SkyrimSE)
        {
            XORD = PackFormIds(0x0100_0100u, 0x0000_0200u, 0x0100_0300u, 0x0000_0000u)
        };
        // Swapped Right/Left => order-sensitive => NOT ITM
        var targetRefrReordered = new PlacedObject(MasterPluginRecordKey, SkyrimRelease.SkyrimSE)
        {
            XORD = PackFormIds(0x0000_0200u, 0x0100_0100u, 0x0100_0300u, 0x0000_0000u)
        };

        EvaluatePair(comparator, masterRefr, targetRefrSame, masterRefs, targetRefs, MasterPluginEsp).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, masterRefr, targetRefrReordered, masterRefs, targetRefs, MasterPluginEsp).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void A8_4_FormIdByteArray_3_PackageDataTopicTpic_RemapsDialFormId()
    {
        var comparator = CreateComparator();
        var masterRefs = CreateMasterPackage(MasterPluginEsp, SkyrimEsm, UpdateEsm);
        var targetRefs = CreateMasterPackage(PatchEsp, UpdateEsm, SkyrimEsm);

        Package MakePackWithTpic(uint rawDialFormId)
        {
            var pack = new Package(MasterPluginRecordKey, SkyrimRelease.SkyrimSE);
            pack.Data[0] = new PackageDataTopic { TPIC = PackFormIds(rawDialFormId) };
            return pack;
        }

        // Index 0 in MasterPlugin.esp == Index 1 in Patch.esp (both resolve to Skyrim.esm:0x004444) => ITM
        EvaluatePair(comparator, MakePackWithTpic(0x0000_4444u), MakePackWithTpic(0x0100_4444u), masterRefs, targetRefs, MasterPluginEsp)
            .IsItm.ShouldBeTrue();

        // Index 0 in Patch.esp resolves to Update.esm:0x004444 (different ModKey!) => NOT ITM
        EvaluatePair(comparator, MakePackWithTpic(0x0000_4444u), MakePackWithTpic(0x0000_4444u), masterRefs, targetRefs, MasterPluginEsp)
            .IsItm.ShouldBeFalse();
    }

    [Fact]
    public void A8_4_FormIdByteArray_4_WaterGnam_RemapsThreeWaterFormIds()
    {
        var comparator = CreateComparator();
        var masterRefs = CreateMasterPackage(MasterPluginEsp, SkyrimEsm, UpdateEsm);
        var targetRefs = CreateMasterPackage(PatchEsp, UpdateEsm, SkyrimEsm);

        var masterWatr = new Water(MasterPluginRecordKey, SkyrimRelease.SkyrimSE)
        {
            GNAM = PackFormIds(0x0000_0018u, 0x0100_0019u, 0x0000_0000u)
        };
        var targetWatrSame = new Water(MasterPluginRecordKey, SkyrimRelease.SkyrimSE)
        {
            GNAM = PackFormIds(0x0100_0018u, 0x0000_0019u, 0x0000_0000u)
        };
        var targetWatrDiff = new Water(MasterPluginRecordKey, SkyrimRelease.SkyrimSE)
        {
            GNAM = PackFormIds(0x0100_0018u, 0x0000_001Au, 0x0000_0000u)
        };

        EvaluatePair(comparator, masterWatr, targetWatrSame, masterRefs, targetRefs, MasterPluginEsp).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, masterWatr, targetWatrDiff, masterRefs, targetRefs, MasterPluginEsp).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void A8_4_WeatherOldCloudTextureByteArrays_CompareAsCaseInsensitiveNullTerminatedStrings()
    {
        var comparator = CreateComparator();

        var masterWthr = new Weather(BaseKey, SkyrimRelease.SkyrimSE)
        {
            DNAM = Encoding.Latin1.GetBytes("Sky\\Cloud0.dds\0GARBAGE"),
            CNAM = Encoding.Latin1.GetBytes("Sky\\Cloud1.dds\0")
        };
        var targetWthrSame = new Weather(BaseKey, SkyrimRelease.SkyrimSE)
        {
            DNAM = Encoding.Latin1.GetBytes("sky\\cloud0.DDS\0other"),
            CNAM = Encoding.Latin1.GetBytes("SKY\\CLOUD1.DDS\0")
        };
        var targetWthrDiff = new Weather(BaseKey, SkyrimRelease.SkyrimSE)
        {
            DNAM = Encoding.Latin1.GetBytes("Sky\\Cloud9.dds\0"),
            CNAM = Encoding.Latin1.GetBytes("Sky\\Cloud1.dds\0")
        };

        EvaluatePair(comparator, masterWthr, targetWthrSame).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, masterWthr, targetWthrDiff).IsItm.ShouldBeFalse();
    }

    // =========================================================================
    // Part A.8.3: Dedicated Unit Tests for ALL 12 Mutagen 0.54.4 SSE Workarounds
    // =========================================================================

    [Fact]
    public void Workaround01_PerkQuestEffect_PreservesUnknownByte0HighByteAndIgnoresPaddingBytes1And2()
    {
        var comparator = CreateComparator();
        var questKey = new FormKey(SkyrimEsm, 0x002000);

        Perk MakePerk(byte stageLow, byte stageHigh, byte pad1, byte pad2)
        {
            var perk = new Perk(BaseKey, SkyrimRelease.SkyrimSE);
            perk.Effects.Add(new PerkQuestEffect
            {
                Quest = questKey.ToLink<IQuestGetter>(),
                Stage = stageLow,
                Unknown = new byte[] { stageHigh, pad1, pad2 }
            });
            return perk;
        }

        // Same Stage (0x010A = 266), differing wbUnused(2) padding bytes [1..2] => ITM
        EvaluatePair(comparator, MakePerk(0x0A, 0x01, 0x00, 0x00), MakePerk(0x0A, 0x01, 0xAB, 0xCD)).IsItm.ShouldBeTrue();

        // Differing Unknown[0] (LIVE high byte of uint16 Quest Stage!) => NOT ITM
        EvaluatePair(comparator, MakePerk(0x0A, 0x01, 0x00, 0x00), MakePerk(0x0A, 0x02, 0x00, 0x00)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Workaround02_EnableParentReferenceGrid_ComparesOnlyByte0FlagsIgnoringThreeUnusedBytes()
    {
        var comparator = CreateComparator();
        var actorKey = new FormKey(SkyrimEsm, 0x003001);
        var refKey = new FormKey(SkyrimEsm, 0x003002);

        Location MakeLocation(short gridX, short gridY)
        {
            var loc = new Location(BaseKey, SkyrimRelease.SkyrimSE);
            loc.EnableParentReferencesAdded =
            [
                new EnableParentReference
                {
                    Actor = actorKey.ToLink<IPlacedGetter>(),
                    Ref = refKey.ToLink<IPlacedGetter>(),
                    Grid = new P2Int16(gridX, gridY)
                }
            ];
            return loc;
        }

        // swapCoords="true": raw byte 0 = (byte)(Grid.Y & 0xFF); bytes 1..3 = (Grid.Y >> 8) and Grid.X (wbUnused(3)).
        // Same low byte of Grid.Y (0x01), differing padding in high byte of Grid.Y and Grid.X => ITM
        EvaluatePair(comparator, MakeLocation(0, 0x0001), MakeLocation(0x7F34, unchecked((short)0xAB01))).IsItm.ShouldBeTrue();

        // Differing low byte of Grid.Y (0x01 vs 0x02) => NOT ITM
        EvaluatePair(comparator, MakeLocation(0, 0x0001), MakeLocation(0, 0x0002)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Workaround03_WeaponUnusedNnam_ComparesAsLiveCaseInsensitiveNullTerminatedString()
    {
        var comparator = CreateComparator();

        Weapon MakeWeap(byte[] nnam) => new(BaseKey, SkyrimRelease.SkyrimSE) { Unused = nnam };

        // Case-insensitive + stops at first NUL byte => ITM
        EvaluatePair(
            comparator,
            MakeWeap(Encoding.Latin1.GetBytes("WeaponBack\0\xFF\xEE")),
            MakeWeap(Encoding.Latin1.GetBytes("weaponback\0\x01\x02"))).IsItm.ShouldBeTrue();

        // LIVE string differs => MUST NOT be ignored => NOT ITM
        EvaluatePair(
            comparator,
            MakeWeap(Encoding.Latin1.GetBytes("WeaponBack\0")),
            MakeWeap(Encoding.Latin1.GetBytes("WeaponSword\0"))).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Workaround04_SoundDescriptorFnam_IgnoresAtVersion35PlusAndComparesRawFlagsBelow35()
    {
        var comparator = CreateComparator();

        SoundDescriptor MakeSndr(ushort formVersion, ITranslatedStringGetter? fnam)
        {
            var sndr = new SoundDescriptor(BaseKey, SkyrimRelease.SkyrimSE) { FormVersion = formVersion };
            if (fnam is not null)
            {
                sndr.String = new TranslatedString(Language.English, fnam.String);
            }

            return sndr;
        }

        // FormVersion >= 35 (SSE v44): FNAM ignored => ITM even when text differs
        EvaluatePair(
            comparator,
            MakeSndr(44, new TranslatedString(Language.English, "A")),
            MakeSndr(44, new TranslatedString(Language.English, "B"))).IsItm.ShouldBeTrue();

        // FormVersion < 35 (non-localized raw bytes): byte 0x61 ('a') vs 0x41 ('A') are distinct bitmasks => NOT ITM
        EvaluatePair(
            comparator,
            MakeSndr(34, new TranslatedString(Language.English, "a")),
            MakeSndr(34, new TranslatedString(Language.English, "A"))).IsItm.ShouldBeFalse();

        // FormVersion < 35 (localized): StringsKey carries raw 4-byte uint32 flags, ignoring bogus localized text
        static ISoundDescriptorGetter MakeLocalizedSndr(ushort formVersion, uint stringsKey, string bogusText)
        {
            var backing = new SoundDescriptor(BaseKey, SkyrimRelease.SkyrimSE) { FormVersion = formVersion };
            var sub = Substitute.For<ISoundDescriptorGetter>();
            sub.Registration.Returns(((ILoquiObject)backing).Registration);
            sub.FormKey.Returns(BaseKey);
            sub.FormVersion.Returns(formVersion);
            sub.Category.Returns(backing.Category);
            sub.AlternateSoundFor.Returns(backing.AlternateSoundFor);
            sub.OutputModel.Returns(backing.OutputModel);
            sub.SoundFiles.Returns(backing.SoundFiles);
            sub.Conditions.Returns(backing.Conditions);
            sub.LoopAndRumble.Returns((ISoundLoopAndRumbleGetter?)null);
            sub.String.Returns(new FakeLocalizedString(stringsKey, bogusText));
            return sub;
        }

        var locMaster = MakeLocalizedSndr(34, stringsKey: 0x0000_0010u, bogusText: "BogusTableEntryA");
        var locTargetSame = MakeLocalizedSndr(34, stringsKey: 0x0000_0010u, bogusText: "BogusTableEntryB");
        var locTargetDiff = MakeLocalizedSndr(34, stringsKey: 0x0000_0001u, bogusText: "BogusTableEntryA");

        EvaluatePair(comparator, locMaster, locTargetSame).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, locMaster, locTargetDiff).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Workaround05_QuestDescriptionNnam_ComparesCaseInsensitively()
    {
        var comparator = CreateComparator();

        Quest MakeQuest(string description) => new(BaseKey, SkyrimRelease.SkyrimSE)
        {
            Description = description
        };

        EvaluatePair(comparator, MakeQuest("Find the Dragonstone"), MakeQuest("FIND THE DRAGONSTONE")).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, MakeQuest("Find the Dragonstone"), MakeQuest("Return the Horn")).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Workaround06_WeatherCloudTextures_ComparesGivenPathCaseInsensitivelyAcrossSlots()
    {
        var comparator = CreateComparator();

        Weather MakeWeather(int slot, string? path)
        {
            var wthr = new Weather(BaseKey, SkyrimRelease.SkyrimSE);
            if (path is not null)
            {
                wthr.CloudTextures[slot] = new AssetLink<SkyrimTextureAssetType>(path);
            }

            return wthr;
        }

        // Case-insensitive GivenPath equality => ITM
        EvaluatePair(
            comparator,
            MakeWeather(0, @"Sky\CloudsUpper.dds"),
            MakeWeather(0, @"sky\cloudsupper.DDS")).IsItm.ShouldBeTrue();

        // Null vs empty GivenPath parity => ITM
        EvaluatePair(comparator, MakeWeather(0, null), MakeWeather(0, string.Empty)).IsItm.ShouldBeTrue();

        // Different texture path => NOT ITM
        EvaluatePair(
            comparator,
            MakeWeather(0, @"Sky\CloudsUpper.dds"),
            MakeWeather(0, @"Sky\CloudsLower.dds")).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Workaround07_NavmeshTriangleVertices_CastsSignedP3Int16ToUInt16Safely()
    {
        var comparator = CreateComparator();

        NavigationMesh MakeHighIndexNavm(short signedIndex)
        {
            var navm = new NavigationMesh(BaseKey, SkyrimRelease.SkyrimSE);
            var data = new NavigationMeshData();
            data.Triangles.Add(new NavmeshTriangle
            {
                Vertices = new P3Int16(signedIndex, 0, 1),
                EdgeLink_0_1 = -1,
                EdgeLink_1_2 = -1,
                EdgeLink_2_0 = -1
            });
            navm.Data = data;
            return navm;
        }

        // Raw uint16 32768 (0x8000) is read by Mutagen as signed short -32768; casting to ushort avoids
        // negative-index crashes and distinguishes distinct high vertex indices cleanly.
        var highIndexA = unchecked((short)32768);
        var highIndexB = unchecked((short)32769);

        EvaluatePair(comparator, MakeHighIndexNavm(highIndexA), MakeHighIndexNavm(highIndexA)).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, MakeHighIndexNavm(highIndexA), MakeHighIndexNavm(highIndexB)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Workaround08_ClimateTimes_FoldsSlotBytesViaWbClmtTimeAndComparesTimeOnly()
    {
        var comparator = CreateComparator();

        // Direct verification of exact wbClmtTime loop: while (aInt > 143) aInt -= 143
        SkyrimNormalizationAndWorkaroundRules.FoldClimateTimeByte(0).ShouldBe(0);
        SkyrimNormalizationAndWorkaroundRules.FoldClimateTimeByte(143).ShouldBe(143);
        SkyrimNormalizationAndWorkaroundRules.FoldClimateTimeByte(144).ShouldBe(1);   // xEdit maps 144 -> 1 (00:10), NOT 00:00!
        SkyrimNormalizationAndWorkaroundRules.FoldClimateTimeByte(286).ShouldBe(143);
        SkyrimNormalizationAndWorkaroundRules.FoldClimateTimeByte(287).ShouldBe(1);

        Climate MakeClimate(TimeOnly sunriseBegin, TimeOnly sunsetEnd) => new(BaseKey, SkyrimRelease.SkyrimSE)
        {
            SunriseBegin = sunriseBegin,
            SunriseEnd = new TimeOnly(7, 0),
            SunsetBegin = new TimeOnly(18, 0),
            SunsetEnd = sunsetEnd
        };

        EvaluatePair(comparator, MakeClimate(new TimeOnly(5, 30), new TimeOnly(20, 10)), MakeClimate(new TimeOnly(5, 30), new TimeOnly(20, 10)))
            .IsItm.ShouldBeTrue();

        EvaluatePair(comparator, MakeClimate(new TimeOnly(5, 30), new TimeOnly(20, 10)), MakeClimate(new TimeOnly(5, 40), new TimeOnly(20, 10)))
            .IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Workaround09_PartialFormFlag0x4000_InheritsOmittedSubrecordsOnCellDialAndWrld()
    {
        var comparator = CreateComparator();
        const int partialFormFlag = 0x4000;

        // CELL with PartialForm (0x4000) omitting Name inherits from Master => ITM
        var masterCell = new Cell(BaseKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "WhiterunOrigin",
            Name = "Whiterun"
        };
        var partialCell = new Cell(BaseKey, SkyrimRelease.SkyrimSE)
        {
            MajorRecordFlagsRaw = partialFormFlag,
            EditorID = "WhiterunOrigin",
            Name = null
        };
        EvaluatePair(comparator, masterCell, partialCell).IsItm.ShouldBeTrue();

        // DIAL with PartialForm (0x4000) omitting Name inherits from Master => ITM
        var masterDial = new DialogTopic(BaseKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "HelloTopic",
            Name = "Greetings"
        };
        var partialDial = new DialogTopic(BaseKey, SkyrimRelease.SkyrimSE)
        {
            MajorRecordFlagsRaw = partialFormFlag,
            EditorID = "HelloTopic",
            Name = null
        };
        EvaluatePair(comparator, masterDial, partialDial).IsItm.ShouldBeTrue();

        // WRLD with PartialForm (0x4000) omitting Name inherits from Master => ITM
        var masterWrld = new Worldspace(BaseKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "Tamriel",
            Name = "Skyrim"
        };
        var partialWrld = new Worldspace(BaseKey, SkyrimRelease.SkyrimSE)
        {
            MajorRecordFlagsRaw = partialFormFlag,
            EditorID = "Tamriel",
            Name = null
        };
        EvaluatePair(comparator, masterWrld, partialWrld).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void Workaround10_EmbeddedGrupChildCollections_ExcludedFromParentMajorRecordItm()
    {
        var comparator = CreateComparator();

        // CELL differing only in embedded NavigationMeshes / Persistent / Timestamp => ITM
        var masterCell = new Cell(BaseKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestCell",
            Timestamp = 10
        };
        var targetCell = new Cell(BaseKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestCell",
            Timestamp = 99
        };
        targetCell.NavigationMeshes.Add(new NavigationMesh(new FormKey(PatchEsp, 0x009001), SkyrimRelease.SkyrimSE));
        targetCell.Persistent.Add(new PlacedObject(new FormKey(PatchEsp, 0x009002), SkyrimRelease.SkyrimSE));

        EvaluatePair(comparator, masterCell, targetCell).IsItm.ShouldBeTrue();

        // DIAL differing only in embedded Responses / Timestamp => ITM
        var masterDial = new DialogTopic(BaseKey, SkyrimRelease.SkyrimSE) { EditorID = "TopicA", Timestamp = 1 };
        var targetDial = new DialogTopic(BaseKey, SkyrimRelease.SkyrimSE) { EditorID = "TopicA", Timestamp = 2 };
        targetDial.Responses.Add(new DialogResponses(new FormKey(PatchEsp, 0x009003), SkyrimRelease.SkyrimSE));

        EvaluatePair(comparator, masterDial, targetDial).IsItm.ShouldBeTrue();

        // WRLD differing only in embedded TopCell / SubCellsTimestamp => ITM
        var masterWrld = new Worldspace(BaseKey, SkyrimRelease.SkyrimSE) { EditorID = "Tamriel", SubCellsTimestamp = 1 };
        var targetWrld = new Worldspace(BaseKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "Tamriel",
            SubCellsTimestamp = 5,
            TopCell = new Cell(new FormKey(PatchEsp, 0x009004), SkyrimRelease.SkyrimSE)
        };

        EvaluatePair(comparator, masterWrld, targetWrld).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void Workaround11_FloatColorChannelClamping_PreventsGetColorByteWrapAround()
    {
        var comparator = CreateComparator();

        PlacedObject MakePrimitive(float alpha) => new(BaseKey, SkyrimRelease.SkyrimSE)
        {
            Primitive = new PlacedPrimitive
            {
                Color = Color.FromArgb(255, 128, 64, 32),
                Unknown = alpha
            }
        };

        // 1.0f and 1.5f both clamp to 255 (Mutagen's buggy GetColorByte would wrap 1.5f * 255 mod 256!) => ITM
        EvaluatePair(comparator, MakePrimitive(1.0f), MakePrimitive(1.5f)).IsItm.ShouldBeTrue();

        // 0.0f and -0.25f both clamp to 0 => ITM
        EvaluatePair(comparator, MakePrimitive(0.0f), MakePrimitive(-0.25f)).IsItm.ShouldBeTrue();

        // Distinct in-range alpha floats (0.2f vs 0.8f) => NOT ITM
        EvaluatePair(comparator, MakePrimitive(0.2f), MakePrimitive(0.8f)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Workaround12_BodyTemplateActsLike44_IgnoredSyntheticSerializationHelper()
    {
        var comparator = CreateComparator();

        Armor MakeArmor(bool actsLike44) => new(BaseKey, SkyrimRelease.SkyrimSE)
        {
            BodyTemplate = new BodyTemplate
            {
                FirstPersonFlags = BipedObjectFlag.Body,
                ArmorType = ArmorType.HeavyArmor,
                ActsLike44 = actsLike44
            }
        };

        EvaluatePair(comparator, MakeArmor(false), MakeArmor(true)).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void Workaround13_TreeCnamMiddleFloats_NormalizesEightFloatsAtWbFloatDigits6()
    {
        var comparator = CreateComparator();

        static byte[] MakeTreeUnknown(uint firstFloatBits)
        {
            var buf = new byte[32];
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), firstFloatBits);
            return buf;
        }

        // 0x3DA8F5C3 (0.082500003f) vs 0x3DA8F5C2 (0.082499996f) — 1 ULP in Dragonborn TREE 0EF5A2
        var master = new Tree(BaseKey, SkyrimRelease.SkyrimSE) { Unknown = MakeTreeUnknown(0x3DA8_F5C3u) };
        var target1Ulp = new Tree(BaseKey, SkyrimRelease.SkyrimSE) { Unknown = MakeTreeUnknown(0x3DA8_F5C2u) };
        var targetDiff = new Tree(BaseKey, SkyrimRelease.SkyrimSE) { Unknown = MakeTreeUnknown(BitConverter.SingleToUInt32Bits(0.25f)) };

        EvaluatePair(comparator, master, target1Ulp).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, master, targetDiff).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Workaround14_InfoFillPnam_MatchesAbsentMasterPnamAgainstExplicitTargetPnamViaParentDial()
    {
        var comparator = CreateComparator();

        var dialKey = new FormKey(SkyrimEsm, 0x000900);
        var info1Key = new FormKey(SkyrimEsm, 0x000901);
        var info2Key = new FormKey(SkyrimEsm, 0x000902);

        // Master DIAL has [info1 (no PNAM), info2 (no PNAM)]
        var masterDial = new DialogTopic(dialKey, SkyrimRelease.SkyrimSE);
        var masterInfo1 = new DialogResponses(info1Key, SkyrimRelease.SkyrimSE);
        var masterInfo2 = new DialogResponses(info2Key, SkyrimRelease.SkyrimSE);
        masterDial.Responses.Add(masterInfo1);
        masterDial.Responses.Add(masterInfo2);

        // Target has explicit PNAM = Null on info1 and explicit PNAM = info1 on info2
        var targetInfo1 = new DialogResponses(info1Key, SkyrimRelease.SkyrimSE);
        targetInfo1.PreviousDialog.SetTo(FormKey.Null);
        var targetInfo2Match = new DialogResponses(info2Key, SkyrimRelease.SkyrimSE);
        targetInfo2Match.PreviousDialog.SetTo(info1Key);
        var targetInfo2Diff = new DialogResponses(info2Key, SkyrimRelease.SkyrimSE);
        targetInfo2Diff.PreviousDialog.SetTo(FormKey.Null);

        var masterEntry1 = new SemanticChainEntry(masterInfo1, SkyrimEsm, ParentRecord: masterDial);
        var masterEntry2 = new SemanticChainEntry(masterInfo2, SkyrimEsm, ParentRecord: masterDial);

        comparator.Evaluate(new SemanticChainEntry(targetInfo1, PatchEsp), [masterEntry1]).IsItm.ShouldBeTrue();
        comparator.Evaluate(new SemanticChainEntry(targetInfo2Match, PatchEsp), [masterEntry2]).IsItm.ShouldBeTrue();
        comparator.Evaluate(new SemanticChainEntry(targetInfo2Diff, PatchEsp), [masterEntry2]).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Workaround15_QuestAliasCoct_PreservesNonItmWhenMasterOmitsCoctAndTargetAddsCoct()
    {
        var comparator = CreateComparator();

        static byte[] BuildQuestRawBytes(bool includeCoct)
        {
            using var body = new MemoryStream();
            void WriteSub(string sig, byte[] payload)
            {
                body.Write(System.Text.Encoding.ASCII.GetBytes(sig));
                var len = new byte[2];
                BinaryPrimitives.WriteUInt16LittleEndian(len, (ushort)payload.Length);
                body.Write(len);
                body.Write(payload);
            }

            var alst = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(alst, 1u);
            WriteSub("ALST", alst);
            if (includeCoct)
            {
                var coct = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(coct, 2u);
                WriteSub("COCT", coct);
            }

            WriteSub("ALED", []);

            var bodyBytes = body.ToArray();
            var rec = new byte[24 + bodyBytes.Length];
            System.Text.Encoding.ASCII.GetBytes("QUST", rec.AsSpan(0, 4));
            BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(4, 4), (uint)bodyBytes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(12, 4), BaseKey.ID);
            BinaryPrimitives.WriteUInt16LittleEndian(rec.AsSpan(20, 2), 44);
            bodyBytes.CopyTo(rec.AsSpan(24));
            return rec;
        }

        Quest MakeQuest() => new(BaseKey, SkyrimRelease.SkyrimSE)
        {
            Aliases =
            [
                new QuestAlias { ID = 1, Type = QuestAlias.TypeEnum.Reference }
            ]
        };

        var masterPkg = Mutagen.Bethesda.Plugins.Masters.SeparatedMasterPackage.Factory(
            GameRelease.SkyrimSE,
            SkyrimEsm,
            MasterStyle.Full,
            new Mutagen.Bethesda.Plugins.Masters.MasterReferenceCollection(SkyrimEsm),
            masterFlagLookup: null);
        var targetPkg = Mutagen.Bethesda.Plugins.Masters.SeparatedMasterPackage.Factory(
            GameRelease.SkyrimSE,
            PatchEsp,
            MasterStyle.Full,
            new Mutagen.Bethesda.Plugins.Masters.MasterReferenceCollection(PatchEsp, [new MasterReference { Master = SkyrimEsm }]),
            masterFlagLookup: null);

        var masterSliceNoCoct = new RawRecordValidationSlice(
            SliceRole: ValidationSliceRole.OriginatingMaster,
            SourceModKey: SkyrimEsm,
            Release: GameRelease.SkyrimSE,
            MasterReferences: masterPkg,
            RawRecordBytes: BuildQuestRawBytes(includeCoct: false));
        var targetSliceWithCoct = new RawRecordValidationSlice(
            SliceRole: ValidationSliceRole.Target,
            SourceModKey: PatchEsp,
            Release: GameRelease.SkyrimSE,
            MasterReferences: targetPkg,
            RawRecordBytes: BuildQuestRawBytes(includeCoct: true));
        var masterSliceWithCoct = new RawRecordValidationSlice(
            SliceRole: ValidationSliceRole.OriginatingMaster,
            SourceModKey: SkyrimEsm,
            Release: GameRelease.SkyrimSE,
            MasterReferences: masterPkg,
            RawRecordBytes: BuildQuestRawBytes(includeCoct: true));

        // Master omits COCT while Target writes COCT=2 (Dragonborn QUST 01F142 regression) => NOT ITM!
        comparator.Evaluate(
            new SemanticChainEntry(MakeQuest(), PatchEsp, ValidationSlice: targetSliceWithCoct),
            [new SemanticChainEntry(MakeQuest(), SkyrimEsm, ValidationSlice: masterSliceNoCoct)]).IsItm.ShouldBeFalse();

        // Both write COCT=2 => ITM!
        comparator.Evaluate(
            new SemanticChainEntry(MakeQuest(), PatchEsp, ValidationSlice: targetSliceWithCoct),
            [new SemanticChainEntry(MakeQuest(), SkyrimEsm, ValidationSlice: masterSliceWithCoct)]).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void OptionalEmptyString_MatchesAbsentSubrecordLikeXEditCellXnam()
    {
        var comparator = CreateComparator();

        // Update CELL 023772 / Dawnguard 01EE7A / 0237C8 / Dragonborn 01B4CF regression:
        // Master has XNAM = "" (empty string) while Target omits XNAM (<null>) => ITM!
        var masterEmpty = new Cell(BaseKey, SkyrimRelease.SkyrimSE) { WaterNoiseTexture = string.Empty };
        var targetAbsent = new Cell(BaseKey, SkyrimRelease.SkyrimSE) { WaterNoiseTexture = null };
        var targetNonEmpty = new Cell(BaseKey, SkyrimRelease.SkyrimSE) { WaterNoiseTexture = @"Water\Noise.dds" };

        EvaluatePair(comparator, masterEmpty, targetAbsent).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, masterEmpty, targetNonEmpty).IsItm.ShouldBeFalse();
    }

    private sealed class FakeLocalizedString(uint stringsKey, string text) : ITranslatedStringGetter, IOptionalStringsKeyGetter
    {
        public uint? StringsKey => stringsKey;
        public string? String { get => text; set => throw new NotSupportedException(); }
        public Language TargetLanguage => Language.English;
        public int NumLanguages => 1;

        public bool TryLookup(Language language, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out string str)
        {
            if (language == Language.English)
            {
                str = text;
                return true;
            }

            str = null;
            return false;
        }

        public TranslatedString DeepCopy() => new(Language.English, text);

        public IEnumerator<KeyValuePair<Language, string>> GetEnumerator()
        {
            yield return new KeyValuePair<Language, string>(Language.English, text);
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
