using System.Buffers.Binary;
using System.Drawing;
using System.IO.Compression;
using System.Text;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Games.Fallout4.SemanticRules;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Strings;
using Noggog;
using Shouldly;
using Xunit;

namespace AutoQACNative.Games.Fallout4.Tests.SemanticRules;

public sealed class Fallout4NormalizationAndWorkaroundRulesTests
{
    private static readonly ModKey Fallout4Esm = ModKey.FromNameAndExtension("Fallout4.esm");
    private static readonly ModKey DlcRobotEsm = ModKey.FromNameAndExtension("DLCRobot.esm");
    private static readonly ModKey MasterPluginEsp = ModKey.FromNameAndExtension("MasterPlugin.esp");
    private static readonly ModKey PatchEsp = ModKey.FromNameAndExtension("Patch.esp");
    private static readonly FormKey BaseKey = new(Fallout4Esm, 0x000800);

    private static CompiledSemanticItmComparator CreateComparator(Action<SemanticRuleRegistryBuilder>? extra = null)
    {
        var builder = new SemanticRuleRegistryBuilder();
        Fallout4NormalizationAndWorkaroundRules.Register(builder);
        extra?.Invoke(builder);
        return new CompiledSemanticItmComparator(builder.Build());
    }

    private static IReadOnlySeparatedMasterPackage CreateMasterPackage(ModKey modKey, params ModKey[] masters)
    {
        var refs = masters.Select(static m => new MasterReference { Master = m }).ToArray();
        return SeparatedMasterPackage.Factory(
            GameRelease.Fallout4,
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

    private static byte[] PackFloats(params float[] values)
    {
        var bytes = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4, 4), values[i]);
        }

        return bytes;
    }

    private static byte[] BuildSubrecord(string signature, ReadOnlySpan<byte> payload)
    {
        var bytes = new byte[6 + payload.Length];
        Encoding.ASCII.GetBytes(signature, bytes.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4, 2), checked((ushort)payload.Length));
        payload.CopyTo(bytes.AsSpan(6));
        return bytes;
    }

    private static byte[] BuildMajorRecordBytes(
        string signature,
        uint formId,
        uint flags,
        ushort formVersion,
        params byte[][] subrecords)
    {
        using var bodyStream = new MemoryStream();
        foreach (var sub in subrecords)
        {
            bodyStream.Write(sub, 0, sub.Length);
        }

        var bodyBytes = bodyStream.ToArray();
        byte[] payload;
        if ((flags & 0x0004_0000u) != 0)
        {
            using var compStream = new MemoryStream();
            var sizePrefix = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(sizePrefix, (uint)bodyBytes.Length);
            compStream.Write(sizePrefix, 0, 4);
            using (var zlib = new ZLibStream(compStream, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(bodyBytes, 0, bodyBytes.Length);
            }

            payload = compStream.ToArray();
        }
        else
        {
            payload = bodyBytes;
        }

        var record = new byte[24 + payload.Length];
        Encoding.ASCII.GetBytes(signature, record.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(4, 4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8, 4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(12, 4), formId);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(20, 2), formVersion);
        payload.CopyTo(record.AsSpan(24));
        return record;
    }

    private static RawRecordValidationSlice CreateSlice(ModKey modKey, byte[] rawBytes, params ModKey[] masters)
        => new(
            modKey,
            rawBytes,
            GameRelease.Fallout4,
            CreateMasterPackage(modKey, masters));

    private static SemanticItmEvaluationResult EvaluatePair(
        CompiledSemanticItmComparator comparator,
        IMajorRecordGetter master,
        IMajorRecordGetter target,
        IReadOnlySeparatedMasterPackage? masterRefs = null,
        IReadOnlySeparatedMasterPackage? targetRefs = null,
        RawRecordValidationSlice? masterSlice = null,
        RawRecordValidationSlice? targetSlice = null,
        IMajorRecordGetter? parentRecord = null,
        ILinkCache? scopedLinkCache = null,
        ModKey? masterModKey = null)
        => comparator.Evaluate(
            new SemanticChainEntry(target, PatchEsp, targetRefs, targetSlice, parentRecord),
            [new SemanticChainEntry(master, masterModKey ?? Fallout4Esm, masterRefs, masterSlice, parentRecord)],
            scopedLinkCache);

    // =========================================================================
    // Registry Build & Metadata Verification
    // =========================================================================

    [Fact]
    public void Register_BuildsCleanlyWithZeroConflictsAndExpectedCoreRules()
    {
        var builder = new SemanticRuleRegistryBuilder();
        Should.NotThrow(() => Fallout4NormalizationAndWorkaroundRules.Register(builder));
        var registry = Should.NotThrow(() => builder.Build());

        // B.7.2: Both lossy 2-decimal wbDiv/wbDivF rules
        registry.GetPropertyRule(typeof(IDialogResponseFlagsGetter), nameof(IDialogResponseFlagsGetter.ResetHours))
            .DivRule.ShouldBe(new SemanticDivRule(2730.625, 2));
        registry.GetPropertyRule(typeof(IPcLevelMultGetter), nameof(IPcLevelMultGetter.LevelMult))
            .DivRule.ShouldBe(new SemanticDivRule(1000.0, 2));

        // B.8.1: Empty DUAL stub protected via NeverItm
        registry.GetRecordRule(typeof(IDualCastDataGetter)).NeverItm.ShouldBeTrue();

        // B.8.4 Bucket 1: All 5 unremapped <ByteArray> FormIDs
        registry.GetPropertyRule(typeof(INavigationMeshInfoMapGetter), nameof(INavigationMeshInfoMapGetter.NVSI))
            .ByteArrayRule.ShouldBe(new SemanticByteArrayRule(SemanticByteArrayRuleKind.FormIdArray, IsSorted: true));
        registry.GetPropertyRule(typeof(IPlacedObjectGetter), nameof(IPlacedObjectGetter.XORD))
            .ByteArrayRule.ShouldBe(new SemanticByteArrayRule(SemanticByteArrayRuleKind.FormIdArray, IsSorted: false));
        registry.GetPropertyRule(typeof(IReferenceGroupGetter), nameof(IReferenceGroupGetter.PNAM))
            .ByteArrayRule.ShouldBe(new SemanticByteArrayRule(SemanticByteArrayRuleKind.FormIdArray, IsSorted: false));
        registry.GetPropertyRule(typeof(ISceneActionGetter), nameof(ISceneActionGetter.STSC))
            .ByteArrayRule.ShouldBe(new SemanticByteArrayRule(SemanticByteArrayRuleKind.FormIdArray, IsSorted: false));
        registry.GetPropertyRule(typeof(IPackageDataTopicGetter), nameof(IPackageDataTopicGetter.TPIC))
            .ByteArrayRule.ShouldBe(new SemanticByteArrayRule(SemanticByteArrayRuleKind.FormIdArray, IsSorted: false));

        // B.8.3 #12: All 5 FO4 PartialForm signatures registered
        registry.GetRecordRule(typeof(ICellGetter)).SupportsPartialForm.ShouldBeTrue();
        registry.GetRecordRule(typeof(IDialogTopicGetter)).SupportsPartialForm.ShouldBeTrue();
        registry.GetRecordRule(typeof(ILocationGetter)).SupportsPartialForm.ShouldBeTrue();
        registry.GetRecordRule(typeof(IQuestGetter)).SupportsPartialForm.ShouldBeTrue();
        registry.GetRecordRule(typeof(IWorldspaceGetter)).SupportsPartialForm.ShouldBeTrue();
    }

    // =========================================================================
    // Part B.7.1: Custom ctToSortKey Callbacks & AddOverlay Hooks
    // =========================================================================

    [Fact]
    public void B7_1_1_ConditionQuestOverlay_ResolvesNullQuestToOwningQuestAcrossQustScenPackAndInfo()
    {
        var comparator = CreateComparator();
        var questKey = new FormKey(Fallout4Esm, 0x001234);
        var otherQuestKey = new FormKey(Fallout4Esm, 0x005678);

        static ConditionFloat MakeQuestCondition(FormKey questParam) => new()
        {
            CompareOperator = CompareOperator.EqualTo,
            ComparisonValue = 1.0f,
            Data = new FunctionConditionData
            {
                Function = Condition.Function.GetQuestRunning,
                ParameterOneRecord = new FormLink<IFallout4MajorRecordGetter>(questParam),
                ParameterOneNumber = (int)questParam.ID
            }
        };

        // 1. QUST (self)
        var qustNull = new Quest(questKey, Fallout4Release.Fallout4) { DialogConditions = [MakeQuestCondition(FormKey.Null)] };
        var qustSelf = new Quest(questKey, Fallout4Release.Fallout4) { DialogConditions = [MakeQuestCondition(questKey)] };
        var qustOther = new Quest(questKey, Fallout4Release.Fallout4) { DialogConditions = [MakeQuestCondition(otherQuestKey)] };
        EvaluatePair(comparator, qustSelf, qustNull).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, qustOther, qustNull).IsItm.ShouldBeFalse();

        // 2. SCEN (SCEN.PNAM Quest)
        var scenNull = new Scene(BaseKey, Fallout4Release.Fallout4) { Quest = questKey.ToNullableLink<IQuestGetter>(), Conditions = [MakeQuestCondition(FormKey.Null)] };
        var scenExplicit = new Scene(BaseKey, Fallout4Release.Fallout4) { Quest = questKey.ToNullableLink<IQuestGetter>(), Conditions = [MakeQuestCondition(questKey)] };
        var scenOther = new Scene(BaseKey, Fallout4Release.Fallout4) { Quest = questKey.ToNullableLink<IQuestGetter>(), Conditions = [MakeQuestCondition(otherQuestKey)] };
        EvaluatePair(comparator, scenExplicit, scenNull).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, scenOther, scenNull).IsItm.ShouldBeFalse();

        // 3. PACK (PACK.QNAM OwnerQuest)
        var packNull = new Package(BaseKey, Fallout4Release.Fallout4) { OwnerQuest = questKey.ToNullableLink<IQuestGetter>(), Conditions = [MakeQuestCondition(FormKey.Null)] };
        var packExplicit = new Package(BaseKey, Fallout4Release.Fallout4) { OwnerQuest = questKey.ToNullableLink<IQuestGetter>(), Conditions = [MakeQuestCondition(questKey)] };
        var packOther = new Package(BaseKey, Fallout4Release.Fallout4) { OwnerQuest = questKey.ToNullableLink<IQuestGetter>(), Conditions = [MakeQuestCondition(otherQuestKey)] };
        EvaluatePair(comparator, packExplicit, packNull).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, packOther, packNull).IsItm.ShouldBeFalse();

        // 4. INFO (parent DIAL.QNAM via ParentRecord)
        var parentDial = new DialogTopic(new FormKey(Fallout4Esm, 0x002222), Fallout4Release.Fallout4)
        {
            Quest = questKey.ToLink<IQuestGetter>()
        };
        var infoNull = new DialogResponses(BaseKey, Fallout4Release.Fallout4) { Conditions = [MakeQuestCondition(FormKey.Null)] };
        var infoExplicit = new DialogResponses(BaseKey, Fallout4Release.Fallout4) { Conditions = [MakeQuestCondition(questKey)] };
        var infoOther = new DialogResponses(BaseKey, Fallout4Release.Fallout4) { Conditions = [MakeQuestCondition(otherQuestKey)] };
        EvaluatePair(comparator, infoExplicit, infoNull, parentRecord: parentDial).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, infoOther, infoNull, parentRecord: parentDial).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B7_1_2_And_3_NavmeshTriangles_EdgeToStrVertexToStrAndSignedVertexCastEvaluateCorrectly()
    {
        var comparator = CreateComparator(b =>
            b.ForRecord<INavmeshGeometryGetter>(r => r.Ignore(static x => x.EdgeLinks)));

        var navA = new FormKey(Fallout4Esm, 0x001001);
        var navB = new FormKey(Fallout4Esm, 0x001002);

        NavigationMesh MakeNavm(bool swapEdgeLinks, FormKey edge0Mesh, float height = 1.0f, byte unknown = 0, bool useDuplicateVertexIdx = false)
        {
            var navm = new NavigationMesh(BaseKey, Fallout4Release.Fallout4);
            var data = new NavmeshGeometry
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
                Height = height,
                Unknown = unknown,
                Flags = NavmeshTriangle.Flag.EdgeLink_0_1 | NavmeshTriangle.Flag.EdgeLink_1_2,
                CoverFlags = 0x0010
            });
            navm.NavmeshGeometry = data;
            return navm;
        }

        // Reindexed EdgeLinks pointing to the same (Mesh, TriangleIndex) => ITM
        EvaluatePair(comparator, MakeNavm(false, navA), MakeNavm(true, navA)).IsItm.ShouldBeTrue();

        // Reindexed vertex referencing identical coordinates => wbVertexToStr ITM
        EvaluatePair(comparator, MakeNavm(false, navA, useDuplicateVertexIdx: false), MakeNavm(false, navA, useDuplicateVertexIdx: true))
            .IsItm.ShouldBeTrue();

        // Changed external edge target mesh => NOT ITM
        EvaluatePair(comparator, MakeNavm(false, navA), MakeNavm(false, navB)).IsItm.ShouldBeFalse();

        // Changed Height or live Unknown byte => NOT ITM
        EvaluatePair(comparator, MakeNavm(false, navA, height: 1.0f), MakeNavm(false, navA, height: 2.5f)).IsItm.ShouldBeFalse();
        EvaluatePair(comparator, MakeNavm(false, navA, unknown: 0), MakeNavm(false, navA, unknown: 1)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B7_1_4_PackageScheduleMonth_AlignsFormVersionBelow122WithVersion122Plus()
    {
        var comparator = CreateComparator();

        Package MakePack(ushort formVersion, sbyte month) => new(BaseKey, Fallout4Release.Fallout4)
        {
            FormVersion = formVersion,
            ScheduleMonth = month
        };

        // FormVersion < 122 month 0 == FormVersion >= 122 month 1 (Pred(1) == 0) => ITM
        EvaluatePair(comparator, MakePack(121, 0), MakePack(122, 1)).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, MakePack(121, 1), MakePack(131, 2)).IsItm.ShouldBeTrue();

        // Same FormVersion with different months => NOT ITM
        EvaluatePair(comparator, MakePack(131, 1), MakePack(131, 2)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B7_1_6_ConditionStringToStr_IgnoresRawPlaceholderIntAndComparesCisStrings()
    {
        var comparator = CreateComparator();

        Quest MakeQuestWithStringCond(int rawInt1, int rawInt2, string? str1, string? str2) => new(BaseKey, Fallout4Release.Fallout4)
        {
            DialogConditions =
            [
                new ConditionFloat
                {
                    CompareOperator = CompareOperator.EqualTo,
                    ComparisonValue = 1.0f,
                    Data = new FunctionConditionData
                    {
                        Function = Condition.Function.GetVMScriptVariable,
                        ParameterOneNumber = rawInt1,
                        ParameterTwoNumber = rawInt2,
                        ParameterOneString = str1,
                        ParameterTwoString = str2
                    }
                }
            ]
        };

        // Differing raw CTDA placeholder ints with identical CIS1/CIS2 strings => ITM
        EvaluatePair(
            comparator,
            MakeQuestWithStringCond(0x11111111, 0x22222222, "MyScript", "MyVar"),
            MakeQuestWithStringCond(0x33333333, 0x44444444, "myscript", "myvar")).IsItm.ShouldBeTrue();

        // Differing CIS2 string => NOT ITM
        EvaluatePair(
            comparator,
            MakeQuestWithStringCond(0, 0, "MyScript", "MyVarA"),
            MakeQuestWithStringCond(0, 0, "MyScript", "MyVarB")).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B7_1_7_LandscapeVtxtByteArray_SortsByPositionIgnoresUnused2AndNormalizesOpacity()
    {
        var comparator = CreateComparator();

        static byte[] PackVtxt(params (ushort Pos, ushort Unused, float Opacity)[] entries)
        {
            var bytes = new byte[entries.Length * 8];
            for (var i = 0; i < entries.Length; i++)
            {
                var span = bytes.AsSpan(i * 8, 8);
                BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(0, 2), entries[i].Pos);
                BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(2, 2), entries[i].Unused);
                BinaryPrimitives.WriteSingleLittleEndian(span.Slice(4, 4), entries[i].Opacity);
            }

            return bytes;
        }

        Landscape MakeLand(byte[] vtxt)
        {
            var land = new Landscape(BaseKey, Fallout4Release.Fallout4);
            land.Layers.Add(new AlphaLayer { AlphaLayerData = vtxt });
            return land;
        }

        // Reordered positions + differing wbUnused(2) + (-0.0f vs +0.0f) opacity => ITM
        var master = MakeLand(PackVtxt((19, 0x0000, -0.0f), (5, 0x1234, 0.75f)));
        var reordered = MakeLand(PackVtxt((5, 0xBEEF, 0.75f), (19, 0xCAFE, +0.0f)));
        EvaluatePair(comparator, master, reordered).IsItm.ShouldBeTrue();

        // Different opacity => NOT ITM
        var diffOpacity = MakeLand(PackVtxt((19, 0, 0.25f), (5, 0, 0.75f)));
        EvaluatePair(comparator, master, diffOpacity).IsItm.ShouldBeFalse();

        // Different position => NOT ITM
        var diffPos = MakeLand(PackVtxt((20, 0, 0.0f), (5, 0, 0.75f)));
        EvaluatePair(comparator, master, diffPos).IsItm.ShouldBeFalse();
    }

    // =========================================================================
    // Part B.7.2: Lossy 2-Decimal wbDiv / wbDivF Quantization
    // =========================================================================

    [Fact]
    public void B7_2_1_InfoResetHours_QuantizesToTwoDecimalPlacesMatchingWbDivF()
    {
        var comparator = CreateComparator();

        DialogResponses MakeInfo(ushort rawU16) => new(BaseKey, Fallout4Release.Fallout4)
        {
            Flags = new DialogResponseFlags
            {
                ResetHours = rawU16 / 65535f * 24f
            }
        };

        // Raw 2731 (1.000137h) and 2735 (1.001602h) both quantize to 1.00h => ITM
        EvaluatePair(comparator, MakeInfo(2731), MakeInfo(2735)).IsItm.ShouldBeTrue();

        // Raw 2731 (1.00h) vs 2760 (1.010757h -> 1.01h) => NOT ITM
        EvaluatePair(comparator, MakeInfo(2731), MakeInfo(2760)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B7_2_2_And_B7_3_5_NpcLevelMult_ClampsToRangeAndQuantizesToTwoDecimals()
    {
        var comparator = CreateComparator();

        Npc MakeNpc(float levelMult) => new(BaseKey, Fallout4Release.Fallout4)
        {
            Level = new PcLevelMult { LevelMult = levelMult }
        };

        // Lossy 2-decimal wbDiv(1000, 2): 1.001f and 1.004f both sort as 1.00 => ITM
        EvaluatePair(comparator, MakeNpc(1.001f), MakeNpc(1.004f)).IsItm.ShouldBeTrue();

        // Lower clamp: 0.05f clamps to 0.10f => ITM
        EvaluatePair(comparator, MakeNpc(0.05f), MakeNpc(0.10f)).IsItm.ShouldBeTrue();

        // Upper clamp: 15.0f clamps to 10.00f => ITM
        EvaluatePair(comparator, MakeNpc(15.0f), MakeNpc(10.00f)).IsItm.ShouldBeTrue();

        // Distinct quantized values inside range: 1.00f vs 1.02f => NOT ITM
        EvaluatePair(comparator, MakeNpc(1.00f), MakeNpc(1.02f)).IsItm.ShouldBeFalse();
    }

    // =========================================================================
    // Part B.7.3: Active SetAfterLoad Normalizations
    // =========================================================================

    [Fact]
    public void B7_3_1_NpcMorphs_WbCheckMorphKeyOrderTreatsReorderedAlignedKeyValuePairsAsItm()
    {
        var comparator = CreateComparator();

        Npc MakeNpc(params (uint Key, float Value)[] morphs)
        {
            var npc = new Npc(BaseKey, Fallout4Release.Fallout4);
            foreach (var (k, v) in morphs)
            {
                npc.Morphs.Add(new NpcMorph { Key = k, Value = v });
            }

            return npc;
        }

        // Reordered identical (Key, Value) pairs => ITM
        EvaluatePair(
            comparator,
            MakeNpc((0x10u, 0.25f), (0x20u, 0.75f)),
            MakeNpc((0x20u, 0.75f), (0x10u, 0.25f))).IsItm.ShouldBeTrue();

        // Changed value for a key => NOT ITM
        EvaluatePair(
            comparator,
            MakeNpc((0x10u, 0.25f), (0x20u, 0.75f)),
            MakeNpc((0x20u, 0.80f), (0x10u, 0.25f))).IsItm.ShouldBeFalse();

        // Changed key set => NOT ITM
        EvaluatePair(
            comparator,
            MakeNpc((0x10u, 0.25f), (0x20u, 0.75f)),
            MakeNpc((0x10u, 0.25f), (0x30u, 0.75f))).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B7_3_2_RefrAfterLoad_NormalizesLockLevelZeroToNovice1OnRefrOnlyNotAchr()
    {
        var comparator = CreateComparator();

        PlacedObject MakeRefr(LockLevel level) => new(BaseKey, Fallout4Release.Fallout4)
        {
            Lock = new LockData { Level = level }
        };

        // REFR: LockLevel.None (0) normalizes to LockLevel.Novice1 (1) => ITM
        EvaluatePair(comparator, MakeRefr(LockLevel.None), MakeRefr(LockLevel.Novice1)).IsItm.ShouldBeTrue();

        // REFR: Upper 3 wbUnused(3) bytes masked => ITM
        EvaluatePair(comparator, MakeRefr(LockLevel.Novice1), MakeRefr(unchecked((LockLevel)0xABCD0001))).IsItm.ShouldBeTrue();

        // REFR: Distinct lock levels => NOT ITM
        EvaluatePair(comparator, MakeRefr(LockLevel.Novice1), MakeRefr(LockLevel.Expert)).IsItm.ShouldBeFalse();

        // NEGATIVE TEST: Verify ContainingRecord guard — non-REFR context does NOT normalize 0 -> 1,
        // while still masking upper 3 wbUnused(3) bytes.
        var registry = new SemanticRuleRegistryBuilder();
        Fallout4NormalizationAndWorkaroundRules.Register(registry);
        var extractor = (Func<ILockDataGetter, LockLevel, SemanticEvaluationContext, string?>)
            registry.Build().GetPropertyRule(typeof(ILockDataGetter), nameof(ILockDataGetter.Level)).CustomKeyExtractor!;
        var lockData = new LockData { Level = LockLevel.None };
        var achrCtx = new SemanticEvaluationContext(Fallout4Esm, containingRecord: new PlacedNpc(BaseKey, Fallout4Release.Fallout4));
        var refrCtx = new SemanticEvaluationContext(Fallout4Esm, containingRecord: new PlacedObject(BaseKey, Fallout4Release.Fallout4));
        extractor(lockData, LockLevel.None, refrCtx).ShouldBe("01");
        extractor(lockData, LockLevel.None, achrCtx).ShouldBe("00");
        extractor(lockData, unchecked((LockLevel)0xBEEF0001), achrCtx).ShouldBe("01");
    }

    [Fact]
    public void B7_3_3_LeveledListAfterLoad_ZeroesEntryChanceNoneBelowFormVersion69Only()
    {
        var comparator = CreateComparator();

        LeveledItem MakeLvli(ushort formVersion, double chanceNone) => new(BaseKey, Fallout4Release.Fallout4)
        {
            FormVersion = formVersion,
            Entries =
            [
                new LeveledItemEntry
                {
                    Data = new LeveledItemEntryData { Level = 1, Count = 1, ChanceNone = new Percent(chanceNone) }
                }
            ]
        };

        LeveledNpc MakeLvln(ushort formVersion, double chanceNone) => new(BaseKey, Fallout4Release.Fallout4)
        {
            FormVersion = formVersion,
            Entries =
            [
                new LeveledNpcEntry
                {
                    Data = new LeveledNpcEntryData { Level = 1, Count = 1, ChanceNone = new Percent(chanceNone) }
                }
            ]
        };

        // FormVersion < 69 zeroes LVLO.ChanceNone on both LVLI and LVLN => ITM
        EvaluatePair(comparator, MakeLvli(68, 0.0), MakeLvli(68, 0.5)).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, MakeLvln(68, 0.0), MakeLvln(68, 0.75)).IsItm.ShouldBeTrue();

        // FormVersion >= 69 preserves LVLO.ChanceNone => NOT ITM
        EvaluatePair(comparator, MakeLvli(69, 0.0), MakeLvli(69, 0.5)).IsItm.ShouldBeFalse();
        EvaluatePair(comparator, MakeLvln(131, 0.0), MakeLvln(131, 0.75)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B7_3_4_SceneVnam_ClampsPlayerDialogueAndObserveCombatAboveThreeToThree()
    {
        var comparator = CreateComparator();

        Scene MakeScen(uint death, uint combat, uint playerDialogue, uint observeCombat)
        {
            var bytes = new byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0, 4), death);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), combat);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8, 4), playerDialogue);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12, 4), observeCombat);
            return new Scene(BaseKey, Fallout4Release.Fallout4) { VNAM = bytes };
        }

        // Values > 3 at offsets +8 and +12 clamp to 3 => ITM
        EvaluatePair(comparator, MakeScen(0, 1, 3, 3), MakeScen(0, 1, 99, 0xFFFF_FFFFu)).IsItm.ShouldBeTrue();

        // Values <= 3 at +8 or +12 differ => NOT ITM
        EvaluatePair(comparator, MakeScen(0, 1, 2, 3), MakeScen(0, 1, 3, 3)).IsItm.ShouldBeFalse();

        // Offsets +0 (Death) and +4 (Combat) are NOT clamped => NOT ITM
        EvaluatePair(comparator, MakeScen(3, 1, 3, 3), MakeScen(4, 1, 3, 3)).IsItm.ShouldBeFalse();
        EvaluatePair(comparator, MakeScen(0, 3, 3, 3), MakeScen(0, 4, 3, 3)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B7_3_6_PackageScheduleDate_ClampsToMaxDayForNormalizedMonth()
    {
        var comparator = CreateComparator();

        Package MakePack(ushort formVersion, sbyte month, byte date) => new(BaseKey, Fallout4Release.Fallout4)
        {
            FormVersion = formVersion,
            ScheduleMonth = month,
            ScheduleDate = date
        };

        // Feb (month 2 at FormVersion 131, month 1 at FormVersion 121): day 31 clamps to 28 => ITM
        EvaluatePair(comparator, MakePack(131, 2, 28), MakePack(131, 2, 31)).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, MakePack(121, 1, 28), MakePack(121, 1, 30)).IsItm.ShouldBeTrue();

        // April (month 4 at v131): day 31 clamps to 30 => ITM
        EvaluatePair(comparator, MakePack(131, 4, 30), MakePack(131, 4, 31)).IsItm.ShouldBeTrue();

        // Distinct valid days => NOT ITM
        EvaluatePair(comparator, MakePack(131, 2, 27), MakePack(131, 2, 28)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B7_3_8_PerkNumRanks_NormalizesZeroToOne()
    {
        var comparator = CreateComparator();

        Perk MakePerk(byte ranks) => new(BaseKey, Fallout4Release.Fallout4) { NumRanks = ranks };

        EvaluatePair(comparator, MakePerk(0), MakePerk(1)).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, MakePerk(1), MakePerk(2)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B7_3_9_MessageDisplayTime_IgnoredWhenMessageBoxFlagIsSet()
    {
        var comparator = CreateComparator();

        Message MakeMesg(Message.Flag flags, uint? displayTime) => new(BaseKey, Fallout4Release.Fallout4)
        {
            Flags = flags,
            DisplayTime = displayTime
        };

        EvaluatePair(comparator, MakeMesg(Message.Flag.MessageBox, null), MakeMesg(Message.Flag.MessageBox, 5)).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, MakeMesg(default, 2), MakeMesg(default, 5)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B7_3_10_DefaultObjectManager_DropsZeroUseEntries()
    {
        var comparator = CreateComparator(b =>
            b.ForRecord<IDefaultObjectManagerGetter>(r => r.SortedArray(static x => x.Objects)));

        DefaultObjectManager MakeDobj(params (RecordType Use, FormKey Obj)[] entries)
        {
            var dobj = new DefaultObjectManager(BaseKey, Fallout4Release.Fallout4) { Objects = [] };
            foreach (var (use, obj) in entries)
            {
                dobj.Objects.Add(new DefaultObjectUse
                {
                    Use = use,
                    Object = new FormLink<IFallout4MajorRecordGetter>(obj)
                });
            }

            return dobj;
        }

        var liveObj = new FormKey(Fallout4Esm, 0x001000);
        var zeroEntry = (new RecordType(0), new FormKey(Fallout4Esm, 0x009999));
        var liveEntry = (new RecordType("DFOB"), liveObj);

        // Extra Use == 0 entry dropped by wbDOBJObjectsAfterLoad => ITM
        EvaluatePair(comparator, MakeDobj(liveEntry), MakeDobj(liveEntry, zeroEntry)).IsItm.ShouldBeTrue();

        // Different live entry => NOT ITM
        EvaluatePair(comparator, MakeDobj(liveEntry), MakeDobj((new RecordType("DFOB"), new FormKey(Fallout4Esm, 0x002000)))).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B7_3_11_NaviMapInfos_DropsDanglingNavmeshReferencesWhenLinkCacheProvided()
    {
        var comparator = CreateComparator();
        var validNavmKey = new FormKey(Fallout4Esm, 0x001100);
        var danglingNavmKey = new FormKey(Fallout4Esm, 0x009999);

        var mod = new Fallout4Mod(Fallout4Esm, Fallout4Release.Fallout4);
        var cell = new Cell(new FormKey(Fallout4Esm, 0x000100), Fallout4Release.Fallout4);
        cell.NavigationMeshes.Add(new NavigationMesh(validNavmKey, Fallout4Release.Fallout4));
        mod.Cells.Records.Add(new CellBlock
        {
            SubBlocks =
            [
                new CellSubBlock { Cells = [cell] }
            ]
        });
        var linkCache = mod.ToImmutableLinkCache();

        NavigationMeshInfoMap MakeNavi(params FormKey[] navmKeys)
        {
            var navi = new NavigationMeshInfoMap(BaseKey, Fallout4Release.Fallout4);
            foreach (var key in navmKeys)
            {
                navi.MapInfos.Add(new NavigationMapInfo
                {
                    NavigationMesh = key.ToLink<INavigationMeshGetter>(),
                    Point = new P3Float(1f, 2f, 3f)
                });
            }

            return navi;
        }

        // Dangling NVMI stripped by wbNAVINavmeshInfosAfterLoad => ITM
        EvaluatePair(
            comparator,
            MakeNavi(validNavmKey),
            MakeNavi(validNavmKey, danglingNavmKey),
            scopedLinkCache: linkCache).IsItm.ShouldBeTrue();

        // Without LinkCache, extra entry is kept => NOT ITM
        EvaluatePair(
            comparator,
            MakeNavi(validNavmKey),
            MakeNavi(validNavmKey, danglingNavmKey)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B7_3_12_RegionAreaPoints_CanonicalizesPolygonWindingOrder()
    {
        var comparator = CreateComparator();

        Region MakeRegn(params P2Float[] pts)
        {
            var area = new RegionArea { EdgeFallOff = 10 };
            area.RegionPointListData = [.. pts];
            return new Region(BaseKey, Fallout4Release.Fallout4) { RegionAreas = [area] };
        }

        var forward = MakeRegn(new P2Float(0f, 0f), new P2Float(5f, 10f), new P2Float(10f, 0f));
        var reversed = MakeRegn(new P2Float(10f, 0f), new P2Float(5f, 10f), new P2Float(0f, 0f));
        var changed = MakeRegn(new P2Float(0f, 0f), new P2Float(6f, 10f), new P2Float(10f, 0f));

        EvaluatePair(comparator, forward, reversed).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, forward, changed).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B7_3_13_WorldspaceParentFlags_PrunesInheritedSubrecordsWhenParentSet()
    {
        var comparator = CreateComparator();
        var parentWrldKey = new FormKey(Fallout4Esm, 0x00003C);

        Worldspace MakeWrld(FormKey parentKey, WorldspaceParent.Flag parentFlags, float lodWaterHeight, string? mapImage) =>
            new(BaseKey, Fallout4Release.Fallout4)
            {
                Parent = new WorldspaceParent
                {
                    Worldspace = parentKey.ToLink<IWorldspaceGetter>(),
                    Flags = parentFlags
                },
                LodWaterHeight = lodWaterHeight,
                MapImage = mapImage
            };

        // Inherited LodWaterHeight & MapImage pruned when UseLodData | UseMapData set on non-null Parent => ITM
        EvaluatePair(
            comparator,
            MakeWrld(parentWrldKey, WorldspaceParent.Flag.UseLodData | WorldspaceParent.Flag.UseMapData, 10f, "mapA.dds"),
            MakeWrld(parentWrldKey, WorldspaceParent.Flag.UseLodData | WorldspaceParent.Flag.UseMapData, 99f, "mapB.dds"))
            .IsItm.ShouldBeTrue();

        // Flag clear => NOT ITM
        EvaluatePair(
            comparator,
            MakeWrld(parentWrldKey, default, 10f, "mapA.dds"),
            MakeWrld(parentWrldKey, default, 99f, "mapA.dds")).IsItm.ShouldBeFalse();

        // Null Parent.Worldspace => flags do NOT prune => NOT ITM
        EvaluatePair(
            comparator,
            MakeWrld(FormKey.Null, WorldspaceParent.Flag.UseLodData, 10f, null),
            MakeWrld(FormKey.Null, WorldspaceParent.Flag.UseLodData, 99f, null)).IsItm.ShouldBeFalse();
    }

    // =========================================================================
    // Part B.7.4: SetOptionalFrom (esOptionalAndMissing)
    // =========================================================================

    [Fact]
    public void B7_4_SetOptionalFrom_TreatsOmittedTrailingFieldsEqualToExplicitZeroValues()
    {
        var comparator = CreateComparator();

        // 1. IQuestAdapterGetter (VMAD fragmented from 3): null Script/Fragments vs empty
        var qustNullFragments = new Quest(BaseKey, Fallout4Release.Fallout4)
        {
            VirtualMachineAdapter = new QuestAdapter { ExtraBindDataVersion = 0 }
        };
        var qustExplicitZero = new Quest(BaseKey, Fallout4Release.Fallout4)
        {
            VirtualMachineAdapter = new QuestAdapter { ExtraBindDataVersion = 0, Fragments = [], Aliases = [] }
        };
        EvaluatePair(comparator, qustNullFragments, qustExplicitZero).IsItm.ShouldBeTrue();

        // 2. IStaticGetter (STAT.DNAM from 2): LeafAmplitude / LeafFrequency optional
        var statZero = new Static(BaseKey, Fallout4Release.Fallout4) { MaxAngle = 45f, LeafAmplitude = 0f, LeafFrequency = 0f };
        var statNonZero = new Static(BaseKey, Fallout4Release.Fallout4) { MaxAngle = 45f, LeafAmplitude = 1.5f, LeafFrequency = 0f };
        EvaluatePair(comparator, statZero, statNonZero).IsItm.ShouldBeFalse();

        // 3. ITransformGetter (TRNS.DATA from 2): ZoomMin / ZoomMax optional
        var trnsA = new Transform(BaseKey, Fallout4Release.Fallout4) { Scale = 1f, ZoomMin = 0f, ZoomMax = 0f };
        var trnsB = new Transform(BaseKey, Fallout4Release.Fallout4) { Scale = 1f, ZoomMin = -0.0f, ZoomMax = 0f };
        var trnsC = new Transform(BaseKey, Fallout4Release.Fallout4) { Scale = 1f, ZoomMin = 2.5f, ZoomMax = 0f };
        EvaluatePair(comparator, trnsA, trnsB).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, trnsA, trnsC).IsItm.ShouldBeFalse();

        // 4. IWaterReflectionGetter (XPWR from 1) & ILinkedReferencesGetter (XLKR from 1)
        var trapA = new PlacedArrow(BaseKey, Fallout4Release.Fallout4)
        {
            Reflections = [new WaterReflection { Water = new FormKey(Fallout4Esm, 0x100).ToLink<IPlacedObjectGetter>(), Type = default }]
        };
        var trapB = new PlacedArrow(BaseKey, Fallout4Release.Fallout4)
        {
            Reflections = [new WaterReflection { Water = new FormKey(Fallout4Esm, 0x100).ToLink<IPlacedObjectGetter>(), Type = WaterReflection.Flag.Reflection }]
        };
        EvaluatePair(comparator, trapA, trapB).IsItm.ShouldBeFalse();
    }

    // =========================================================================
    // Part B.8.1 & B.8.4: Empty DUAL Stub + All 5 Unremapped <ByteArray> FormIDs
    // + Masked/Float <ByteArray>s
    // =========================================================================

    [Fact]
    public void B8_1_DualCastDataEmptyStub_IsNeverItm()
    {
        var comparator = CreateComparator();
        var master = new DualCastData(BaseKey, Fallout4Release.Fallout4) { EditorID = "TestDual" };
        var target = new DualCastData(BaseKey, Fallout4Release.Fallout4) { EditorID = "TestDual" };

        var result = EvaluatePair(comparator, master, target);
        result.IsItm.ShouldBeFalse();
        result.Reason.ShouldBe(SemanticItmDecisionReason.ProtectedRecordType);
    }

    [Fact]
    public void B8_4_1_AllFiveByteArrayFormIds_RemapAcrossDifferingMasterIndices()
    {
        var comparator = CreateComparator();

        // Master plugin has masters: [Fallout4.esm (0x00), DLCRobot.esm (0x01)]
        // Target plugin has masters: [Fallout4.esm (0x00), MasterPlugin.esp (0x01), DLCRobot.esm (0x02)]
        // So the SAME FormKey (DLCRobot.esm:0x000ABC) is 0x01000ABC in Master and 0x02000ABC in Target!
        var masterRefs = CreateMasterPackage(MasterPluginEsp, Fallout4Esm, DlcRobotEsm);
        var targetRefs = CreateMasterPackage(PatchEsp, Fallout4Esm, MasterPluginEsp, DlcRobotEsm);

        const uint dlcFormInMaster = 0x01000ABCu;
        const uint dlcFormInTarget = 0x02000ABCu;
        const uint dlcForm2InMaster = 0x01000DEFu;
        const uint dlcForm2InTarget = 0x02000DEFu;
        const uint differentFormInTarget = 0x02000999u;

        // #1: NAVI.NVSI (SORTED + remapped)
        var naviMaster = new NavigationMeshInfoMap(BaseKey, Fallout4Release.Fallout4)
        {
            NVSI = PackFormIds(dlcFormInMaster, dlcForm2InMaster)
        };
        var naviTargetReorderedRemapped = new NavigationMeshInfoMap(BaseKey, Fallout4Release.Fallout4)
        {
            NVSI = PackFormIds(dlcForm2InTarget, dlcFormInTarget)
        };
        var naviTargetDiff = new NavigationMeshInfoMap(BaseKey, Fallout4Release.Fallout4)
        {
            NVSI = PackFormIds(dlcFormInTarget, differentFormInTarget)
        };
        EvaluatePair(comparator, naviMaster, naviTargetReorderedRemapped, masterRefs, targetRefs).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, naviMaster, naviTargetDiff, masterRefs, targetRefs).IsItm.ShouldBeFalse();

        // #2: REFR.XORD (UNSORTED + remapped)
        var refrMaster = new PlacedObject(BaseKey, Fallout4Release.Fallout4)
        {
            XORD = PackFormIds(dlcFormInMaster, dlcForm2InMaster, 0, 0)
        };
        var refrTargetRemapped = new PlacedObject(BaseKey, Fallout4Release.Fallout4)
        {
            XORD = PackFormIds(dlcFormInTarget, dlcForm2InTarget, 0, 0)
        };
        var refrTargetSwapped = new PlacedObject(BaseKey, Fallout4Release.Fallout4)
        {
            XORD = PackFormIds(dlcForm2InTarget, dlcFormInTarget, 0, 0)
        };
        EvaluatePair(comparator, refrMaster, refrTargetRemapped, masterRefs, targetRefs).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, refrMaster, refrTargetSwapped, masterRefs, targetRefs).IsItm.ShouldBeFalse();

        // #3: RFGP.PNAM (remapped)
        var rfgpMaster = new ReferenceGroup(BaseKey, Fallout4Release.Fallout4) { PNAM = PackFormIds(dlcFormInMaster) };
        var rfgpTargetRemapped = new ReferenceGroup(BaseKey, Fallout4Release.Fallout4) { PNAM = PackFormIds(dlcFormInTarget) };
        var rfgpTargetDiff = new ReferenceGroup(BaseKey, Fallout4Release.Fallout4) { PNAM = PackFormIds(differentFormInTarget) };
        EvaluatePair(comparator, rfgpMaster, rfgpTargetRemapped, masterRefs, targetRefs).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, rfgpMaster, rfgpTargetDiff, masterRefs, targetRefs).IsItm.ShouldBeFalse();

        // #4: SCEN.STSC (remapped)
        Scene MakeScenStsc(uint rawId) => new(BaseKey, Fallout4Release.Fallout4)
        {
            Actions = [new SceneAction { STSC = PackFormIds(rawId) }]
        };
        EvaluatePair(comparator, MakeScenStsc(dlcFormInMaster), MakeScenStsc(dlcFormInTarget), masterRefs, targetRefs).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, MakeScenStsc(dlcFormInMaster), MakeScenStsc(differentFormInTarget), masterRefs, targetRefs).IsItm.ShouldBeFalse();

        // #5: PACK.TPIC (remapped)
        Package MakePackTpic(uint rawId)
        {
            var pack = new Package(BaseKey, Fallout4Release.Fallout4);
            pack.Data[0] = new PackageDataTopic { TPIC = PackFormIds(rawId) };
            return pack;
        }

        EvaluatePair(comparator, MakePackTpic(dlcFormInMaster), MakePackTpic(dlcFormInTarget), masterRefs, targetRefs).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, MakePackTpic(dlcFormInMaster), MakePackTpic(differentFormInTarget), masterRefs, targetRefs).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B8_4_Bucket4And5_LandscapeDataFlagMaskAndFloatByteArraysNormalizeProperly()
    {
        var comparator = CreateComparator();

        // Bucket 4 #11: LAND.DATA masks u32 & 0xFF
        byte[] PackU32(uint v)
        {
            var buf = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(buf, v);
            return buf;
        }

        var landA = new Landscape(BaseKey, Fallout4Release.Fallout4) { DATA = PackU32(0x0000_0015u) };
        var landB = new Landscape(BaseKey, Fallout4Release.Fallout4) { DATA = PackU32(0xDEAD_BE15u) };
        var landC = new Landscape(BaseKey, Fallout4Release.Fallout4) { DATA = PackU32(0x0000_0014u) };
        EvaluatePair(comparator, landA, landB).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, landA, landC).IsItm.ShouldBeFalse();

        // Bucket 5: REFR.XCVR / XCVL, APlacedTrap.XCVR, WaterVelocity.Unknown2/3 normalize -0.0f == +0.0f
        var refrNegZero = new PlacedObject(BaseKey, Fallout4Release.Fallout4)
        {
            XCVR = PackFloats(-0.0f, 1.0f, 2.0f),
            XCVL = PackFloats(3.0f, -0.0f, 4.0f),
            WaterVelocity = new WaterVelocity
            {
                Unknown2 = PackFloats(-0.0f, 0f, 0f, 0f, 0f),
                Unknown3 = PackFloats(-0.0f, 1f, 2f, 3f)
            }
        };
        var refrPosZero = new PlacedObject(BaseKey, Fallout4Release.Fallout4)
        {
            XCVR = PackFloats(+0.0f, 1.0f, 2.0f),
            XCVL = PackFloats(3.0f, +0.0f, 4.0f),
            WaterVelocity = new WaterVelocity
            {
                Unknown2 = PackFloats(+0.0f, 0f, 0f, 0f, 0f),
                Unknown3 = PackFloats(+0.0f, 1f, 2f, 3f)
            }
        };
        var refrChanged = new PlacedObject(BaseKey, Fallout4Release.Fallout4)
        {
            XCVR = PackFloats(0.5f, 1.0f, 2.0f),
            XCVL = PackFloats(3.0f, 0.0f, 4.0f),
            WaterVelocity = new WaterVelocity
            {
                Unknown2 = PackFloats(0f, 0f, 0f, 0f, 0f),
                Unknown3 = PackFloats(0f, 1f, 2f, 3f)
            }
        };
        EvaluatePair(comparator, refrNegZero, refrPosZero).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, refrNegZero, refrChanged).IsItm.ShouldBeFalse();

        var trapNegZero = new PlacedArrow(BaseKey, Fallout4Release.Fallout4) { XCVR = PackFloats(-0.0f, 2.0f, 3.0f) };
        var trapPosZero = new PlacedArrow(BaseKey, Fallout4Release.Fallout4) { XCVR = PackFloats(+0.0f, 2.0f, 3.0f) };
        var trapChanged = new PlacedArrow(BaseKey, Fallout4Release.Fallout4) { XCVR = PackFloats(1.0f, 2.0f, 3.0f) };
        EvaluatePair(comparator, trapNegZero, trapPosZero).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, trapNegZero, trapChanged).IsItm.ShouldBeFalse();
    }

    // =========================================================================
    // Part B.8.3: All 15 Confirmed Mutagen 0.54.4 FO4 Schema/Parser Workarounds
    // =========================================================================

    [Fact]
    public void B8_3_Workaround01_ObjectModStringProperty_DecodesRawFourBytePayloadFromBinarySlice()
    {
        var comparator = CreateComparator();

        static (WeaponModification Overlay, byte[] RawBytes) BuildBinaryWeaponMod(string fourCharValue)
        {
            // Build raw OMOD.DATA with 1 String property holding fourCharValue at bytes [12..15]
            var dataPayload = new byte[28 + 24];
            BinaryPrimitives.WriteUInt32LittleEndian(dataPayload.AsSpan(0, 4), 0u);  // includeCount
            BinaryPrimitives.WriteUInt32LittleEndian(dataPayload.AsSpan(4, 4), 1u);  // propertyCount
            BinaryPrimitives.WriteUInt16LittleEndian(dataPayload.AsSpan(8, 2), 0);   // unknown
            Encoding.ASCII.GetBytes("WEAP", dataPayload.AsSpan(10, 4));              // formType
            BinaryPrimitives.WriteUInt32LittleEndian(dataPayload.AsSpan(20, 4), 0u); // attachParentSlotsCount
            BinaryPrimitives.WriteUInt32LittleEndian(dataPayload.AsSpan(24, 4), 0u); // itemsCount

            var prop = dataPayload.AsSpan(28, 24);
            prop[0] = (byte)ObjectModProperty.ValueType.String;
            prop[4] = (byte)ObjectModProperty.FloatFunctionType.Set;
            BinaryPrimitives.WriteUInt16LittleEndian(prop.Slice(8, 2), (ushort)Weapon.Property.AttackDamage);
            Encoding.ASCII.GetBytes(fourCharValue, prop.Slice(12, 4));
            BinaryPrimitives.WriteUInt32LittleEndian(prop.Slice(16, 4), 0u);
            BinaryPrimitives.WriteSingleLittleEndian(prop.Slice(20, 4), 1.0f);

            var rawRecord = BuildMajorRecordBytes("OMOD", BaseKey.ID, 0u, 131, BuildSubrecord("DATA", dataPayload));
            var meta = new ParsingMeta(GameConstants.Get(GameRelease.Fallout4), Fallout4Esm, CreateMasterPackage(Fallout4Esm));
            using var stream = new MutagenMemoryReadStream(rawRecord, meta);
            var parsed = (WeaponModification)AObjectModification.CreateFromBinary(new MutagenFrame(stream), default);
            return (parsed, rawRecord);
        }

        var (modA, bytesA) = BuildBinaryWeaponMod("ABCD");
        var (modA2, bytesA2) = BuildBinaryWeaponMod("ABCD");
        var (modB, bytesB) = BuildBinaryWeaponMod("WXYZ");

        // Confirm Mutagen 0.54.4 bug actually occurred on both parsed records
        var strPropA = modA.Properties[0].ShouldBeOfType<ObjectModStringProperty<Weapon.Property>>();
        var strPropB = modB.Properties[0].ShouldBeOfType<ObjectModStringProperty<Weapon.Property>>();
        strPropA.Value.ShouldBe(Fallout4NormalizationAndWorkaroundRules.MutagenCorruptedStringPropertySentinel);
        strPropB.Value.ShouldBe(Fallout4NormalizationAndWorkaroundRules.MutagenCorruptedStringPropertySentinel);

        // WITH ValidationSlice: identical raw 4 bytes => ITM; differing raw 4 bytes => NOT ITM!
        EvaluatePair(
            comparator,
            modA,
            modA2,
            masterSlice: CreateSlice(Fallout4Esm, bytesA),
            targetSlice: CreateSlice(PatchEsp, bytesA2, Fallout4Esm)).IsItm.ShouldBeTrue();

        EvaluatePair(
            comparator,
            modA,
            modB,
            masterSlice: CreateSlice(Fallout4Esm, bytesA),
            targetSlice: CreateSlice(PatchEsp, bytesB, Fallout4Esm)).IsItm.ShouldBeFalse();

        // WITHOUT ValidationSlice: corrupted sentinel fails safe to NOT ITM (never falsely deletes!)
        EvaluatePair(comparator, modA, modB).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B8_3_Workaround02_BendableSplineDnam_DecodesUnshifted28ByteLayoutFromSlice()
    {
        var comparator = CreateComparator();

        static (BendableSpline Record, byte[] RawBytes) BuildBinaryBnds(
            float r,
            float g,
            float b,
            float windSensibility,
            float windFlexibility,
            bool compressed = false)
        {
            // Exact xEdit 28-byte BNDS.DNAM layout (FO4:12220-12227):
            // +0 Tiles(f32), +4 Slices(u16), +6 RelToLen(u16), +8 RGB(3*f32), +20 WindSensibility(f32), +24 WindFlexibility(f32)
            var dnam = new byte[28];
            BinaryPrimitives.WriteSingleLittleEndian(dnam.AsSpan(0, 4), 1.0f);
            BinaryPrimitives.WriteUInt16LittleEndian(dnam.AsSpan(4, 2), 4);
            BinaryPrimitives.WriteUInt16LittleEndian(dnam.AsSpan(6, 2), 1);
            BinaryPrimitives.WriteSingleLittleEndian(dnam.AsSpan(8, 4), r);
            BinaryPrimitives.WriteSingleLittleEndian(dnam.AsSpan(12, 4), g);
            BinaryPrimitives.WriteSingleLittleEndian(dnam.AsSpan(16, 4), b);
            BinaryPrimitives.WriteSingleLittleEndian(dnam.AsSpan(20, 4), windSensibility);
            BinaryPrimitives.WriteSingleLittleEndian(dnam.AsSpan(24, 4), windFlexibility);

            var flags = compressed ? 0x0004_0000u : 0u;
            var rawRecord = BuildMajorRecordBytes("BNDS", BaseKey.ID, flags, 131, BuildSubrecord("DNAM", dnam));

            var meta = new ParsingMeta(GameConstants.Get(GameRelease.Fallout4), Fallout4Esm, CreateMasterPackage(Fallout4Esm));
            using var stream = new MutagenMemoryReadStream(rawRecord, meta);
            var parsed = BendableSpline.CreateFromBinary(new MutagenFrame(stream));
            return (parsed, rawRecord);
        }

        var (master, masterBytes) = BuildBinaryBnds(0.5f, 0.25f, 1.0f, windSensibility: 0.75f, windFlexibility: 0.40f);
        var (sameCompressed, sameBytes) = BuildBinaryBnds(0.5f, 0.25f, 1.5f, windSensibility: 0.75f, windFlexibility: 0.40f, compressed: true);
        var (diffSensibility, diffSensBytes) = BuildBinaryBnds(0.5f, 0.25f, 1.0f, windSensibility: 0.85f, windFlexibility: 0.40f);
        var (diffFlex, diffFlexBytes) = BuildBinaryBnds(0.5f, 0.25f, 1.0f, windSensibility: 0.75f, windFlexibility: 0.90f);

        // Identical unshifted DNAM (including clamped HDR color 1.5f == 1.0f and zlib-compressed record) => ITM
        EvaluatePair(
            comparator,
            master,
            sameCompressed,
            masterSlice: CreateSlice(Fallout4Esm, masterBytes),
            targetSlice: CreateSlice(PatchEsp, sameBytes, Fallout4Esm)).IsItm.ShouldBeTrue();

        // Changed WindSensibility (+20, which Mutagen misreads as DefaultColor.A) => NOT ITM
        EvaluatePair(
            comparator,
            master,
            diffSensibility,
            masterSlice: CreateSlice(Fallout4Esm, masterBytes),
            targetSlice: CreateSlice(PatchEsp, diffSensBytes, Fallout4Esm)).IsItm.ShouldBeFalse();

        // Changed WindFlexibility (+24, which Mutagen misreads as WindSensibility) => NOT ITM
        EvaluatePair(
            comparator,
            master,
            diffFlex,
            masterSlice: CreateSlice(Fallout4Esm, masterBytes),
            targetSlice: CreateSlice(PatchEsp, diffFlexBytes, Fallout4Esm)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B8_3_Workaround03_ActionRecordName_IsCaseSensitive()
    {
        var comparator = CreateComparator();
        var master = new ActionRecord(BaseKey, Fallout4Release.Fallout4) { Name = "Attack" };
        var lower = new ActionRecord(BaseKey, Fallout4Release.Fallout4) { Name = "attack" };
        var exact = new ActionRecord(BaseKey, Fallout4Release.Fallout4) { Name = "Attack" };

        EvaluatePair(comparator, master, lower).IsItm.ShouldBeFalse();
        EvaluatePair(comparator, master, exact).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void B8_3_Workaround04_QuestDescription_IsCaseInsensitive()
    {
        var comparator = CreateComparator();
        var master = new Quest(BaseKey, Fallout4Release.Fallout4) { Description = new TranslatedString(Language.English, "Clear Corvega") };
        var lower = new Quest(BaseKey, Fallout4Release.Fallout4) { Description = new TranslatedString(Language.English, "clear corvega") };
        var diff = new Quest(BaseKey, Fallout4Release.Fallout4) { Description = new TranslatedString(Language.English, "Clear Lexington") };

        EvaluatePair(comparator, master, lower).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, master, diff).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B8_3_Workaround05_RaceExportingExtraNam2_IsIgnored()
    {
        var comparator = CreateComparator();
        var master = new Race(BaseKey, Fallout4Release.Fallout4) { ExportingExtraNam2 = false };
        var target = new Race(BaseKey, Fallout4Release.Fallout4) { ExportingExtraNam2 = true };

        EvaluatePair(comparator, master, target).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void B8_3_Workaround06_ScenePhaseFragment_ReconstructsSwappedPhaseIndexAndUnknown()
    {
        var comparator = CreateComparator();

        // Verify exact little-endian reconstruction of 5 bytes:
        // xEdit PhaseIndex = 0x12345678, xEdit Unknown = -5 (0xFB)
        // Bytes: [0x78, 0x56, 0x34, 0x12, 0xFB]
        // Mutagen reads: Index = 0x78, Unknown = 0xFB123456u
        var (phaseIndex, xeditUnknown) = Fallout4NormalizationAndWorkaroundRules
            .ReconstructScenePhaseFragmentFields(0x78, 0xFB123456u);
        phaseIndex.ShouldBe(0x12345678u);
        xeditUnknown.ShouldBe((sbyte)-5);

        Scene MakeScen(byte mutagenIndex, uint mutagenUnknown) => new(BaseKey, Fallout4Release.Fallout4)
        {
            VirtualMachineAdapter = new SceneAdapter
            {
                ScriptFragments = new SceneScriptFragments
                {
                    PhaseFragments =
                    [
                        new ScenePhaseFragment
                        {
                            Flags = ScenePhaseFragment.Flag.OnStart,
                            Index = mutagenIndex,
                            Unknown = mutagenUnknown,
                            ScriptName = "QF_Test",
                            FragmentName = "Fragment_0"
                        }
                    ]
                }
            }
        };

        // Identical reconstructed (PhaseIndex, Unknown) => ITM
        EvaluatePair(comparator, MakeScen(0x78, 0xFB123456u), MakeScen(0x78, 0xFB123456u)).IsItm.ShouldBeTrue();

        // Changed high byte of PhaseIndex (inside Mutagen's Unknown bits 0..23) => NOT ITM
        EvaluatePair(comparator, MakeScen(0x78, 0xFB123456u), MakeScen(0x78, 0xFB123457u)).IsItm.ShouldBeFalse();

        // Changed xEdit s8 Unknown (inside Mutagen's Unknown bits 24..31) => NOT ITM
        EvaluatePair(comparator, MakeScen(0x78, 0xFB123456u), MakeScen(0x78, 0xFC123456u)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B8_3_Workaround07_PackageIdlesTimerSetting_RecoversIdltFromRawSliceWhenOverlayDropsIt()
    {
        var comparator = CreateComparator();

        static (Package Record, byte[] RawBytes) BuildPackWithDroppedOverlayTimer(float idltValue)
        {
            // Simulate Mutagen PackageIdlesBinaryOverlay dropping IDLT (TimerSetting == null) when IDLA/IDLC absent
            var pack = new Package(BaseKey, Fallout4Release.Fallout4)
            {
                IdleAnimations = new PackageIdles
                {
                    Type = PackageIdles.Types.Random,
                    TimerSetting = null
                }
            };
            var rawRecord = BuildMajorRecordBytes(
                "PACK",
                BaseKey.ID,
                0u,
                131,
                BuildSubrecord("IDLF", [(byte)PackageIdles.Types.Random]),
                BuildSubrecord("IDLT", PackFloats(idltValue)));
            return (pack, rawRecord);
        }

        var (master, bytesA) = BuildPackWithDroppedOverlayTimer(5.0f);
        var (same, bytesA2) = BuildPackWithDroppedOverlayTimer(5.0f);
        var (diff, bytesB) = BuildPackWithDroppedOverlayTimer(12.5f);

        EvaluatePair(
            comparator,
            master,
            same,
            masterSlice: CreateSlice(Fallout4Esm, bytesA),
            targetSlice: CreateSlice(PatchEsp, bytesA2, Fallout4Esm)).IsItm.ShouldBeTrue();

        EvaluatePair(
            comparator,
            master,
            diff,
            masterSlice: CreateSlice(Fallout4Esm, bytesA),
            targetSlice: CreateSlice(PatchEsp, bytesB, Fallout4Esm)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B8_3_Workaround08_SoundOutputModelStaticAttenuation_ComparesBijectively()
    {
        var comparator = CreateComparator();
        var master = new SoundOutputModel(BaseKey, Fallout4Release.Fallout4) { StaticAttenuation = 1.50f };
        var same = new SoundOutputModel(BaseKey, Fallout4Release.Fallout4) { StaticAttenuation = 1.50f };
        var diff = new SoundOutputModel(BaseKey, Fallout4Release.Fallout4) { StaticAttenuation = 1.51f };

        EvaluatePair(comparator, master, same).IsItm.ShouldBeTrue();
        EvaluatePair(comparator, master, diff).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B8_3_Workaround09_NavmeshSignedP3Int16Vertices_CastsToUShortAbove32767AndParentCoordsBijective()
    {
        var comparator = CreateComparator();

        NavigationMesh MakeLargeNavm(P3Float highVertexCoord, P2Int16 parentCoord)
        {
            var navm = new NavigationMesh(BaseKey, Fallout4Release.Fallout4);
            var data = new NavmeshGeometry
            {
                Parent = new WorldspaceNavmeshParent
                {
                    Parent = new FormKey(Fallout4Esm, 0x00003C).ToLink<IWorldspaceGetter>(),
                    Coordinates = parentCoord
                }
            };

            // Populate 32769 vertices so index 32768 wraps to (short)-32768 in signed P3Int16!
            for (var i = 0; i < 32768; i++)
            {
                data.Vertices.Add(new P3Float(0f, 0f, 0f));
            }

            data.Vertices.Add(highVertexCoord);
            data.Triangles.Add(new NavmeshTriangle
            {
                Vertices = new P3Int16(unchecked((short)32768), 0, 1)
            });
            navm.NavmeshGeometry = data;
            return navm;
        }

        // Signed -32768 casts cleanly to ushort 32768 without IndexOutOfRangeException
        EvaluatePair(
            comparator,
            MakeLargeNavm(new P3Float(1f, 2f, 3f), new P2Int16(4, 5)),
            MakeLargeNavm(new P3Float(1f, 2f, 3f), new P2Int16(4, 5))).IsItm.ShouldBeTrue();

        // Changed coordinate at vertex 32768 => NOT ITM
        EvaluatePair(
            comparator,
            MakeLargeNavm(new P3Float(1f, 2f, 3f), new P2Int16(4, 5)),
            MakeLargeNavm(new P3Float(9f, 2f, 3f), new P2Int16(4, 5))).IsItm.ShouldBeFalse();

        // Changed WorldspaceNavmeshParent.Coordinates => NOT ITM
        EvaluatePair(
            comparator,
            MakeLargeNavm(new P3Float(1f, 2f, 3f), new P2Int16(4, 5)),
            MakeLargeNavm(new P3Float(1f, 2f, 3f), new P2Int16(5, 4))).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B8_3_Workaround10_EnableParentReferenceGrid_ComparesOnlyRawByte0FlagsAndIgnoresUnused3()
    {
        var comparator = CreateComparator();
        var actorKey = new FormKey(Fallout4Esm, 0x001001);
        var refKey = new FormKey(Fallout4Esm, 0x001002);

        Location MakeLctn(P2Int16 grid) => new(BaseKey, Fallout4Release.Fallout4)
        {
            EnableParentReferencesAdded =
            [
                new EnableParentReference
                {
                    Actor = actorKey.ToLink<IPlacedGetter>(),
                    Ref = refKey.ToLink<IPlacedGetter>(),
                    Grid = grid
                }
            ]
        };

        // Raw byte 0 = (Grid.Y & 0xFF) == 0x01; upper 3 bytes (high byte of Grid.Y + both bytes of Grid.X) are wbUnused(3) => ITM
        EvaluatePair(
            comparator,
            MakeLctn(new P2Int16(0x0000, 0x0001)),
            MakeLctn(new P2Int16(unchecked((short)0xBEEF), 0x7F01))).IsItm.ShouldBeTrue();

        // Different raw byte 0 flags (0x01 vs 0x02) => NOT ITM
        EvaluatePair(
            comparator,
            MakeLctn(new P2Int16(0x0000, 0x0001)),
            MakeLctn(new P2Int16(0x0000, 0x0002))).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B8_3_Workaround11_CellLightingForColorHighNearAndFarTypo_BindsStronglyAndIgnoresAlpha()
    {
        var comparator = CreateComparator();

        Cell MakeCell(Color nearColor, Color farColor) => new(BaseKey, Fallout4Release.Fallout4)
        {
            Lighting = new CellLighting
            {
                ForColorHighNear = nearColor,
                ForColorHighFar = farColor
            }
        };

        // Unused Alpha differs => ITM
        EvaluatePair(
            comparator,
            MakeCell(Color.FromArgb(0x00, 10, 20, 30), Color.FromArgb(0x00, 40, 50, 60)),
            MakeCell(Color.FromArgb(0xFF, 10, 20, 30), Color.FromArgb(0xFF, 40, 50, 60))).IsItm.ShouldBeTrue();

        // Live RGB differs => NOT ITM
        EvaluatePair(
            comparator,
            MakeCell(Color.FromArgb(0x00, 10, 20, 30), Color.FromArgb(0x00, 40, 50, 60)),
            MakeCell(Color.FromArgb(0x00, 11, 20, 30), Color.FromArgb(0x00, 40, 50, 60))).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B8_3_Workaround12_PartialForm_InheritsOmittedFieldsAcrossAllFiveEligibleFo4Signatures()
    {
        var comparator = CreateComparator();

        // CELL (missing partialForm="true" in Mutagen XML)
        var cellMaster = new Cell(BaseKey, Fallout4Release.Fallout4) { EditorID = "TestCell", WaterHeight = 128f };
        var cellPartial = new Cell(BaseKey, Fallout4Release.Fallout4) { EditorID = "TestCell", MajorRecordFlagsRaw = 0x0000_4000 };
        EvaluatePair(comparator, cellMaster, cellPartial).IsItm.ShouldBeTrue();

        // DIAL (missing partialForm="true" in Mutagen XML)
        var dialMaster = new DialogTopic(BaseKey, Fallout4Release.Fallout4) { EditorID = "TestDial", Priority = 50f };
        var dialPartial = new DialogTopic(BaseKey, Fallout4Release.Fallout4) { EditorID = "TestDial", MajorRecordFlagsRaw = 0x0000_4000 };
        EvaluatePair(comparator, dialMaster, dialPartial).IsItm.ShouldBeTrue();

        // WRLD (missing partialForm="true" in Mutagen XML)
        var wrldMaster = new Worldspace(BaseKey, Fallout4Release.Fallout4) { EditorID = "TestWrld", DistantLodMultiplier = 2.0f };
        var wrldPartial = new Worldspace(BaseKey, Fallout4Release.Fallout4) { EditorID = "TestWrld", MajorRecordFlagsRaw = 0x0000_4000 };
        EvaluatePair(comparator, wrldMaster, wrldPartial).IsItm.ShouldBeTrue();

        // LCTN
        var lctnMaster = new Location(BaseKey, Fallout4Release.Fallout4) { EditorID = "TestLctn", WorldLocationRadius = 500f };
        var lctnPartial = new Location(BaseKey, Fallout4Release.Fallout4) { EditorID = "TestLctn", MajorRecordFlagsRaw = 0x0000_4000 };
        EvaluatePair(comparator, lctnMaster, lctnPartial).IsItm.ShouldBeTrue();

        // QUST
        var qustMaster = new Quest(BaseKey, Fallout4Release.Fallout4) { EditorID = "TestQust", Filter = "Main" };
        var qustPartial = new Quest(BaseKey, Fallout4Release.Fallout4) { EditorID = "TestQust", MajorRecordFlagsRaw = 0x0000_4000 };
        EvaluatePair(comparator, qustMaster, qustPartial).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void B8_3_Workaround13_RaceBoneData_SortsMaleAndFemaleBonesByCaseInsensitiveName()
    {
        var comparator = CreateComparator();

        Race MakeRace(IEnumerable<Bone> maleBones, IEnumerable<Bone>? femaleBones = null) =>
            new(BaseKey, Fallout4Release.Fallout4)
            {
                BoneData = new GenderedItem<ExtendedList<Bone>?>(
                    [.. maleBones],
                    femaleBones is null ? null : [.. femaleBones])
            };

        var boneA = new Bone { Name = "NPC Spine", Values = [1.0f, 2.0f] };
        var boneALower = new Bone { Name = "npc spine", Values = [1.0f, 2.0f] };
        var boneB = new Bone { Name = "NPC Head", Values = [0.5f] };
        var boneBDiff = new Bone { Name = "NPC Head", Values = [0.75f] };

        // Reordered + case-insensitive bone names => ITM
        EvaluatePair(comparator, MakeRace([boneA, boneB]), MakeRace([boneB, boneALower])).IsItm.ShouldBeTrue();

        // Changed bone value => NOT ITM
        EvaluatePair(comparator, MakeRace([boneA, boneB]), MakeRace([boneA, boneBDiff])).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B8_3_Workaround14_ClimateTime_FoldsRawTnamBytesModulo143FixingByte144Divergence()
    {
        var comparator = CreateComparator();

        // Unit check of FoldClimateTimeByte
        Fallout4NormalizationAndWorkaroundRules.FoldClimateTimeByte(0).ShouldBe(0);
        Fallout4NormalizationAndWorkaroundRules.FoldClimateTimeByte(143).ShouldBe(143);
        Fallout4NormalizationAndWorkaroundRules.FoldClimateTimeByte(144).ShouldBe(1);   // xEdit: 144 - 143 = 1 (00:10), NOT 00:00!
        Fallout4NormalizationAndWorkaroundRules.FoldClimateTimeByte(287).ShouldBe(1);

        static (Climate Record, byte[] RawBytes) BuildClimateWithRawTnam(byte sunriseBegin, byte sunriseEnd, byte sunsetBegin, byte sunsetEnd)
        {
            // Mutagen Climate.cs maps raw 144 -> 00:00 (wrong!), so put default TimeOnly on record and supply raw TNAM bytes in slice
            var clmt = new Climate(BaseKey, Fallout4Release.Fallout4);
            var tnam = new byte[] { sunriseBegin, sunriseEnd, sunsetBegin, sunsetEnd, 0, 0 };
            var raw = BuildMajorRecordBytes("CLMT", BaseKey.ID, 0u, 131, BuildSubrecord("TNAM", tnam));
            return (clmt, raw);
        }

        var (clmt1, raw1) = BuildClimateWithRawTnam(1, 30, 100, 120);
        var (clmt144, raw144) = BuildClimateWithRawTnam(144, 30, 100, 120); // folds 144 -> 1 (00:10)
        var (clmt0, raw0) = BuildClimateWithRawTnam(0, 30, 100, 120);       // 00:00 (distinct from 144!)

        // Raw byte 144 folds to 1 (00:10), matching raw byte 1 => ITM
        EvaluatePair(
            comparator,
            clmt1,
            clmt144,
            masterSlice: CreateSlice(Fallout4Esm, raw1),
            targetSlice: CreateSlice(PatchEsp, raw144, Fallout4Esm)).IsItm.ShouldBeTrue();

        // Raw byte 144 (00:10) MUST NOT match raw byte 0 (00:00) despite Mutagen mapping 144 -> 00:00!
        EvaluatePair(
            comparator,
            clmt0,
            clmt144,
            masterSlice: CreateSlice(Fallout4Esm, raw0),
            targetSlice: CreateSlice(PatchEsp, raw144, Fallout4Esm)).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void B8_3_Workaround15_FloatColorClamp_AvoidsMutagenGetColorByteOverflowWrap()
    {
        var comparator = CreateComparator();

        // 1. IPlacedPrimitiveGetter.Unknown (raw float Alpha): 1.5f clamps to 255 == 1.0f => ITM; 0.5f != 1.0f => NOT ITM
        PlacedObject MakeRefrXprm(float r, float g, float b, float alpha) => new(BaseKey, Fallout4Release.Fallout4)
        {
            Primitive = new PlacedPrimitive
            {
                Bounds = new P3Float(10f, 10f, 10f),
                Color = Color.FromArgb(255, 255, 128, 0),
                Unknown = alpha
            }
        };

        byte[] BuildRefrXprmBytes(float r, float g, float b, float alpha)
        {
            var xprm = new byte[32];
            BinaryPrimitives.WriteSingleLittleEndian(xprm.AsSpan(0, 4), 5f);
            BinaryPrimitives.WriteSingleLittleEndian(xprm.AsSpan(4, 4), 5f);
            BinaryPrimitives.WriteSingleLittleEndian(xprm.AsSpan(8, 4), 5f);
            BinaryPrimitives.WriteSingleLittleEndian(xprm.AsSpan(12, 4), r);
            BinaryPrimitives.WriteSingleLittleEndian(xprm.AsSpan(16, 4), g);
            BinaryPrimitives.WriteSingleLittleEndian(xprm.AsSpan(20, 4), b);
            BinaryPrimitives.WriteSingleLittleEndian(xprm.AsSpan(24, 4), alpha);
            BinaryPrimitives.WriteUInt32LittleEndian(xprm.AsSpan(28, 4), 0u);
            return BuildMajorRecordBytes("REFR", BaseKey.ID, 0u, 131, BuildSubrecord("XPRM", xprm));
        }

        // Raw float RGB > 1.0f (1.5f) clamps to 255 matching 1.0f (Mutagen's GetColorByte would wrap 1.5f*255=382 -> 126!)
        EvaluatePair(
            comparator,
            MakeRefrXprm(1.0f, 0.5f, 0.0f, 1.0f),
            MakeRefrXprm(1.5f, 0.5f, 0.0f, 1.5f),
            masterSlice: CreateSlice(Fallout4Esm, BuildRefrXprmBytes(1.0f, 0.5f, 0.0f, 1.0f)),
            targetSlice: CreateSlice(PatchEsp, BuildRefrXprmBytes(1.5f, 0.5f, 0.0f, 1.5f), Fallout4Esm)).IsItm.ShouldBeTrue();

        EvaluatePair(
            comparator,
            MakeRefrXprm(1.0f, 0.5f, 0.0f, 1.0f),
            MakeRefrXprm(0.5f, 0.5f, 0.0f, 1.0f),
            masterSlice: CreateSlice(Fallout4Esm, BuildRefrXprmBytes(1.0f, 0.5f, 0.0f, 1.0f)),
            targetSlice: CreateSlice(PatchEsp, BuildRefrXprmBytes(0.5f, 0.5f, 0.0f, 1.0f), Fallout4Esm)).IsItm.ShouldBeFalse();

        // 2. NPC_.TextureLighting (QNAM 4x f32 RGBA) HDR clamp via ValidationSlice
        var npcA = new Npc(BaseKey, Fallout4Release.Fallout4) { TextureLighting = Color.White };
        var npcB = new Npc(BaseKey, Fallout4Release.Fallout4) { TextureLighting = Color.Black };
        var qnamClampedA = BuildMajorRecordBytes("NPC_", BaseKey.ID, 0u, 131, BuildSubrecord("QNAM", PackFloats(1.0f, 1.0f, 1.0f, 1.0f)));
        var qnamClampedB = BuildMajorRecordBytes("NPC_", BaseKey.ID, 0u, 131, BuildSubrecord("QNAM", PackFloats(2.0f, 1.5f, 1.0f, 1.2f)));
        var qnamDiff = BuildMajorRecordBytes("NPC_", BaseKey.ID, 0u, 131, BuildSubrecord("QNAM", PackFloats(0.5f, 1.0f, 1.0f, 1.0f)));

        EvaluatePair(
            comparator,
            npcA,
            npcB,
            masterSlice: CreateSlice(Fallout4Esm, qnamClampedA),
            targetSlice: CreateSlice(PatchEsp, qnamClampedB, Fallout4Esm)).IsItm.ShouldBeTrue();

        EvaluatePair(
            comparator,
            npcA,
            npcB,
            masterSlice: CreateSlice(Fallout4Esm, qnamClampedA),
            targetSlice: CreateSlice(PatchEsp, qnamDiff, Fallout4Esm)).IsItm.ShouldBeFalse();
    }

    // =========================================================================
    // Part B.8.5: Embedded GRUP Child Collection Exclusions (CELL, WRLD, DIAL, QUST)
    // =========================================================================

    [Fact]
    public void B8_5_GrupChildCollections_AreExcludedFromParentMajorRecordComparison()
    {
        var comparator = CreateComparator();

        // CELL
        var cellMaster = new Cell(BaseKey, Fallout4Release.Fallout4) { EditorID = "C", Timestamp = 1 };
        var cellTarget = new Cell(BaseKey, Fallout4Release.Fallout4) { EditorID = "C", Timestamp = 99 };
        cellTarget.Persistent.Add(new PlacedObject(new FormKey(Fallout4Esm, 0x009001), Fallout4Release.Fallout4));
        cellTarget.NavigationMeshes.Add(new NavigationMesh(new FormKey(Fallout4Esm, 0x009002), Fallout4Release.Fallout4));
        EvaluatePair(comparator, cellMaster, cellTarget).IsItm.ShouldBeTrue();

        // WRLD
        var wrldMaster = new Worldspace(BaseKey, Fallout4Release.Fallout4) { EditorID = "W", SubCellsTimestamp = 1 };
        var wrldTarget = new Worldspace(BaseKey, Fallout4Release.Fallout4) { EditorID = "W", SubCellsTimestamp = 99 };
        wrldTarget.TopCell = new Cell(new FormKey(Fallout4Esm, 0x009003), Fallout4Release.Fallout4);
        EvaluatePair(comparator, wrldMaster, wrldTarget).IsItm.ShouldBeTrue();

        // DIAL
        var dialMaster = new DialogTopic(BaseKey, Fallout4Release.Fallout4) { EditorID = "D", Timestamp = 1 };
        var dialTarget = new DialogTopic(BaseKey, Fallout4Release.Fallout4) { EditorID = "D", Timestamp = 99 };
        dialTarget.Responses.Add(new DialogResponses(new FormKey(Fallout4Esm, 0x009004), Fallout4Release.Fallout4));
        EvaluatePair(comparator, dialMaster, dialTarget).IsItm.ShouldBeTrue();

        // QUST (FO4-specific GroupType 10 children: DialogBranches, DialogTopics, Scenes)
        var qustMaster = new Quest(BaseKey, Fallout4Release.Fallout4) { EditorID = "Q", Timestamp = 1, Unknown = 0 };
        var qustTarget = new Quest(BaseKey, Fallout4Release.Fallout4) { EditorID = "Q", Timestamp = 99, Unknown = 42 };
        qustTarget.DialogTopics.Add(new DialogTopic(new FormKey(Fallout4Esm, 0x009005), Fallout4Release.Fallout4));
        qustTarget.Scenes.Add(new Scene(new FormKey(Fallout4Esm, 0x009006), Fallout4Release.Fallout4));
        EvaluatePair(comparator, qustMaster, qustTarget).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void B8_3_Workaround16_NpcAidtUnknownBytes_PreservesNonItmWhenRawBytes7Or21Differ()
    {
        var comparator = CreateComparator();

        static byte[] BuildNpcWithAidt(byte aggroUnknownByte7, byte unknownByte21)
        {
            var aidt = new byte[24];
            aidt[0] = 1; // Aggression
            aidt[1] = 3; // Confidence
            aidt[2] = 50; // EnergyLevel
            aidt[3] = 3; // Morality
            aidt[6] = 1; // AggroRadiusBehaviorEnabled
            aidt[7] = aggroUnknownByte7;
            aidt[20] = 0; // NoSlowApproach
            aidt[21] = unknownByte21; // wbFromVersion(29, wbByteArray('Unknown', 3))
            return BuildMajorRecordBytes("NPC_", BaseKey.ID, 0u, 131, BuildSubrecord("AIDT", aidt));
        }

        var npcMaster = new Npc(BaseKey, Fallout4Release.Fallout4) { FormVersion = 131, AggroRadiusBehaviorEnabled = true, NoSlowApproach = false };
        var npcTarget = new Npc(BaseKey, Fallout4Release.Fallout4) { FormVersion = 131, AggroRadiusBehaviorEnabled = true, NoSlowApproach = false };

        // Identical raw AIDT bytes => ITM
        EvaluatePair(
            comparator,
            npcMaster,
            npcTarget,
            masterSlice: CreateSlice(Fallout4Esm, BuildNpcWithAidt(0x00, 0x01)),
            targetSlice: CreateSlice(PatchEsp, BuildNpcWithAidt(0x00, 0x01), Fallout4Esm)).IsItm.ShouldBeTrue();

        // Differing byte 21 (DLCRobot NPC_ 0179FF regression: 0x01 vs 0x02) => NOT ITM
        EvaluatePair(
            comparator,
            npcMaster,
            npcTarget,
            masterSlice: CreateSlice(Fallout4Esm, BuildNpcWithAidt(0x00, 0x01)),
            targetSlice: CreateSlice(PatchEsp, BuildNpcWithAidt(0x00, 0x02), Fallout4Esm)).IsItm.ShouldBeFalse();

        // Differing byte 7 (Aggro\Unknown itU8) => NOT ITM
        EvaluatePair(
            comparator,
            npcMaster,
            npcTarget,
            masterSlice: CreateSlice(Fallout4Esm, BuildNpcWithAidt(0x00, 0x01)),
            targetSlice: CreateSlice(PatchEsp, BuildNpcWithAidt(0x05, 0x01), Fallout4Esm)).IsItm.ShouldBeFalse();
    }
}
