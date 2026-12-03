using System.Buffers.Binary;
using System.Drawing;
using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Fallout4;
using AutoQACNative.Games.Fallout4.SemanticRules;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Strings;
using Noggog;
using Shouldly;
using Xunit;

namespace AutoQACNative.Games.Fallout4.Tests.SemanticRules;

public sealed class Fallout4SemanticRulesIntegrationTests
{
    private static readonly ModKey Fallout4Esm = ModKey.FromNameAndExtension("Fallout4.esm");

    private static (IGameCleaningAdapter Adapter, ILinkCache LinkCache) CreateAdapterAndLinkCache()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACFallout4();
        using var provider = services.BuildServiceProvider();
        var adapter = provider.GetRequiredService<IGameAdapterRegistry>().GetAdapter(TargetGame.Fallout4);
        var linkCache = new Fallout4Mod(Fallout4Esm, Fallout4Release.Fallout4).ToImmutableLinkCache();
        return (adapter, linkCache);
    }

    [Fact]
    public void Fallout4SemanticRules_BuildsCombinedRegistryAcrossAllFourModulesWithZeroConflicts()
    {
        var fresh = Fallout4SemanticRules.CreateRegistry();
        fresh.ShouldNotBeNull();

        var singleton = Fallout4SemanticRules.Instance;
        singleton.ShouldNotBeNull();
        singleton.ShouldBeSameAs(Fallout4SemanticRules.Instance);
    }

    [Fact]
    public void CombinedRules_SortedArraysVsUnsortedTraps_MatchXEdit()
    {
        var (adapter, linkCache) = CreateAdapterAndLinkCache();
        var kwA = new FormKey(Fallout4Esm, 0x000801);
        var kwB = new FormKey(Fallout4Esm, 0x000802);

        // 1. Sorted array (WEAP.KWDA): reordered => ITM
        var weapKey = new FormKey(Fallout4Esm, 0x001010);
        var masterWeap = new Weapon(weapKey, Fallout4Release.Fallout4)
        {
            Keywords = [kwA.ToLink<IKeywordGetter>(), kwB.ToLink<IKeywordGetter>()]
        };
        var targetWeap = new Weapon(weapKey, Fallout4Release.Fallout4)
        {
            Keywords = [kwB.ToLink<IKeywordGetter>(), kwA.ToLink<IKeywordGetter>()]
        };
        adapter.IsSemanticItm(targetWeap, [masterWeap], linkCache).ShouldBeTrue();

        // 2. Unsorted FLST.LNAM (FormList.Items): reordered => NOT ITM
        var flstKey = new FormKey(Fallout4Esm, 0x001011);
        var masterFlst = new FormList(flstKey, Fallout4Release.Fallout4)
        {
            Items = [kwA.ToLink<IFallout4MajorRecordGetter>(), kwB.ToLink<IFallout4MajorRecordGetter>()]
        };
        var targetFlst = new FormList(flstKey, Fallout4Release.Fallout4)
        {
            Items = [kwB.ToLink<IFallout4MajorRecordGetter>(), kwA.ToLink<IFallout4MajorRecordGetter>()]
        };
        adapter.IsSemanticItm(targetFlst, [masterFlst], linkCache).ShouldBeFalse();

        // 3. Unsorted REFR.XLKR (PlacedObject.LinkedReferences): reordered => NOT ITM
        var refrKey = new FormKey(Fallout4Esm, 0x001012);
        var refA = new FormKey(Fallout4Esm, 0x000803);
        var refB = new FormKey(Fallout4Esm, 0x000804);
        var masterRefr = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            LinkedReferences =
            [
                new LinkedReferences { Reference = refA.ToLink<IPlacedGetter>() },
                new LinkedReferences { Reference = refB.ToLink<IPlacedGetter>() }
            ]
        };
        var targetRefr = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            LinkedReferences =
            [
                new LinkedReferences { Reference = refB.ToLink<IPlacedGetter>() },
                new LinkedReferences { Reference = refA.ToLink<IPlacedGetter>() }
            ]
        };
        adapter.IsSemanticItm(targetRefr, [masterRefr], linkCache).ShouldBeFalse();

        // 4. Unsorted KSSM.KNAM (SoundKeywordMapping.Keywords): reordered => NOT ITM
        var kssmKey = new FormKey(Fallout4Esm, 0x001013);
        var masterKssm = new SoundKeywordMapping(kssmKey, Fallout4Release.Fallout4)
        {
            Keywords = [kwA.ToLink<IKeywordGetter>(), kwB.ToLink<IKeywordGetter>()]
        };
        var targetKssm = new SoundKeywordMapping(kssmKey, Fallout4Release.Fallout4)
        {
            Keywords = [kwB.ToLink<IKeywordGetter>(), kwA.ToLink<IKeywordGetter>()]
        };
        adapter.IsSemanticItm(targetKssm, [masterKssm], linkCache).ShouldBeFalse();

        // 5. Unsorted OBTS.Keywords (Weapon ObjectTemplate.Keywords): reordered => NOT ITM
        var obtsWeapKey = new FormKey(Fallout4Esm, 0x001014);
        var masterObtsWeap = new Weapon(obtsWeapKey, Fallout4Release.Fallout4)
        {
            ObjectTemplates =
            [
                new ObjectTemplate<Weapon.Property>
                {
                    Keywords = [kwA.ToLink<IKeywordGetter>(), kwB.ToLink<IKeywordGetter>()]
                }
            ]
        };
        var targetObtsWeap = new Weapon(obtsWeapKey, Fallout4Release.Fallout4)
        {
            ObjectTemplates =
            [
                new ObjectTemplate<Weapon.Property>
                {
                    Keywords = [kwB.ToLink<IKeywordGetter>(), kwA.ToLink<IKeywordGetter>()]
                }
            ]
        };
        adapter.IsSemanticItm(targetObtsWeap, [masterObtsWeap], linkCache).ShouldBeFalse();
    }

    [Fact]
    public void CombinedRules_FloatAnglesAndWbByteColorsVsLiveRgba_MatchXEdit()
    {
        var (adapter, linkCache) = CreateAdapterAndLinkCache();

        // 1. FO4 wbVec3PosRot(DATA) degree rounding & signed zero (PlacedObject.Rotation: 0 vs 1e-7 rad => ITM;
        //    2*Pi => NOT ITM matching live FO4Edit 4.1.5s; distinct angle => NOT ITM)
        var refrKey = new FormKey(Fallout4Esm, 0x001020);
        var masterRef = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            Rotation = new P3Float(0f, 0f, 0f)
        };
        var roundedRef = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            Rotation = new P3Float(-0.0f, 0.0000001f, 0.0000004f)
        };
        var wrappedRef = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            Rotation = new P3Float(0f, 0f, MathF.Tau)
        };
        var rotatedRef = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            Rotation = new P3Float(0f, 0f, 1.0f)
        };
        adapter.IsSemanticItm(roundedRef, [masterRef], linkCache).ShouldBeTrue();
        adapter.IsSemanticItm(wrappedRef, [masterRef], linkCache).ShouldBeFalse();
        adapter.IsSemanticItm(rotatedRef, [masterRef], linkCache).ShouldBeFalse();

        // 2. wbByteColors (LIGH.Color): unused Alpha ignored => ITM; differing RGB => NOT ITM
        var lightKey = new FormKey(Fallout4Esm, 0x001021);
        var masterLight = new Light(lightKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0x00, 120, 180, 240) };
        var diffAlphaLight = new Light(lightKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0xFF, 120, 180, 240) };
        var diffRgbLight = new Light(lightKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0x00, 121, 180, 240) };
        adapter.IsSemanticItm(diffAlphaLight, [masterLight], linkCache).ShouldBeTrue();
        adapter.IsSemanticItm(diffRgbLight, [masterLight], linkCache).ShouldBeFalse();

        // 3. Live wbByteRGBA (KYWD.Color and AACT.Color): differing Alpha is LIVE => NOT ITM
        var kywdKey = new FormKey(Fallout4Esm, 0x001022);
        var masterKywd = new Keyword(kywdKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0x00, 10, 20, 30) };
        var diffAlphaKywd = new Keyword(kywdKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0xFF, 10, 20, 30) };
        adapter.IsSemanticItm(diffAlphaKywd, [masterKywd], linkCache).ShouldBeFalse();

        var aactKey = new FormKey(Fallout4Esm, 0x001023);
        var masterAact = new ActionRecord(aactKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0x00, 10, 20, 30) };
        var diffAlphaAact = new ActionRecord(aactKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0xFF, 10, 20, 30) };
        adapter.IsSemanticItm(diffAlphaAact, [masterAact], linkCache).ShouldBeFalse();
    }

    [Fact]
    public void CombinedRules_ActionRecordNameQuestDescriptionAndDialTrim_MatchXEdit()
    {
        var (adapter, linkCache) = CreateAdapterAndLinkCache();

        // 1. FO4 AACT.FULL (ActionRecord.Name): case-sensitive in Fallout 4 (Workaround #3 + B.6)
        var aactKey = new FormKey(Fallout4Esm, 0x001030);
        var masterAact = new ActionRecord(aactKey, Fallout4Release.Fallout4) { Name = "Attack" };
        var lowerAact = new ActionRecord(aactKey, Fallout4Release.Fallout4) { Name = "attack" };
        var exactAact = new ActionRecord(aactKey, Fallout4Release.Fallout4) { Name = "Attack" };
        adapter.IsSemanticItm(lowerAact, [masterAact], linkCache).ShouldBeFalse();
        adapter.IsSemanticItm(exactAact, [masterAact], linkCache).ShouldBeTrue();

        // 2. QUST.SWFIG / Description (IQuestGetter.Description): case-insensitive ITranslatedStringGetter exception
        var qustKey = new FormKey(Fallout4Esm, 0x001031);
        var masterQuest = new Quest(qustKey, Fallout4Release.Fallout4)
        {
            Description = new TranslatedString(Language.English, "Clear Corvega")
        };
        var lowerQuest = new Quest(qustKey, Fallout4Release.Fallout4)
        {
            Description = new TranslatedString(Language.English, "clear corvega")
        };
        adapter.IsSemanticItm(lowerQuest, [masterQuest], linkCache).ShouldBeTrue();

        // 3. DIAL.FULL dfStringTrim: trailing whitespace trimmed => ITM
        var dialKey = new FormKey(Fallout4Esm, 0x001032);
        var masterDial = new DialogTopic(dialKey, Fallout4Release.Fallout4)
        {
            Name = new TranslatedString(Language.English, "Hello")
        };
        var paddedDial = new DialogTopic(dialKey, Fallout4Release.Fallout4)
        {
            Name = new TranslatedString(Language.English, "  Hello  ")
        };
        adapter.IsSemanticItm(paddedDial, [masterDial], linkCache).ShouldBeTrue();
    }

    [Fact]
    public void CombinedRules_XlrlBenignIfAddedPartialFormAndQuestGroupType10ChildExclusions_MatchXEdit()
    {
        var (adapter, linkCache) = CreateAdapterAndLinkCache();

        // 1. XLRL cpBenignIfAdded (REFR.LocationReference): added in override => ITM; modified or removed => NOT ITM
        var refrKey = new FormKey(Fallout4Esm, 0x001040);
        var lctnA = new FormKey(Fallout4Esm, 0x000901);
        var lctnB = new FormKey(Fallout4Esm, 0x000902);

        var masterWithoutXlrl = new PlacedObject(refrKey, Fallout4Release.Fallout4);
        var targetWithAddedXlrl = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            LocationReference = lctnA.ToNullableLink<ILocationGetter>()
        };
        adapter.IsSemanticItm(targetWithAddedXlrl, [masterWithoutXlrl], linkCache).ShouldBeTrue();

        var masterWithXlrl = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            LocationReference = lctnA.ToNullableLink<ILocationGetter>()
        };
        var targetModifiedXlrl = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            LocationReference = lctnB.ToNullableLink<ILocationGetter>()
        };
        var targetRemovedXlrl = new PlacedObject(refrKey, Fallout4Release.Fallout4);
        adapter.IsSemanticItm(targetModifiedXlrl, [masterWithXlrl], linkCache).ShouldBeFalse();
        adapter.IsSemanticItm(targetRemovedXlrl, [masterWithXlrl], linkCache).ShouldBeFalse();

        // 2. PartialForm (0x4000) QUST: omitted non-kept subrecords inherit from Master; GroupType 10 children ignored => ITM
        var qustKey = new FormKey(Fallout4Esm, 0x001041);
        var masterQuest = new Quest(qustKey, Fallout4Release.Fallout4)
        {
            EditorID = "MainQuest",
            Name = new TranslatedString(Language.English, "Out of Time"),
            Filter = "MQ\\"
        };
        masterQuest.DialogTopics.Add(new DialogTopic(new FormKey(Fallout4Esm, 0x001042), Fallout4Release.Fallout4));

        var partialTargetQuest = new Quest(qustKey, Fallout4Release.Fallout4)
        {
            MajorRecordFlagsRaw = unchecked((int)FramedRecord.PartialFormFlagMask),
            EditorID = "MainQuest"
        };
        adapter.IsSemanticItm(partialTargetQuest, [masterQuest], linkCache).ShouldBeTrue();

        // Modifying a kept property (EditorID) on a PartialForm QUST => NOT ITM
        var modifiedPartialQuest = new Quest(qustKey, Fallout4Release.Fallout4)
        {
            MajorRecordFlagsRaw = unchecked((int)FramedRecord.PartialFormFlagMask),
            EditorID = "RenamedMainQuest"
        };
        adapter.IsSemanticItm(modifiedPartialQuest, [masterQuest], linkCache).ShouldBeFalse();
    }

    [Fact]
    public void CombinedRules_CellWaterHeightContainerItemsAlphaLayerVtxtAndDobjWorkarounds_ComposeCleanly()
    {
        var (adapter, linkCache) = CreateAdapterAndLinkCache();

        // 1. CELL.WaterHeight: interior ignored (B.4.3); exterior is LIVE in FO4 (wbCELLAfterLoad is unattached in FO4)
        var cellKey = new FormKey(Fallout4Esm, 0x001050);
        var masterInterior = new Cell(cellKey, Fallout4Release.Fallout4) { Flags = Cell.Flag.IsInteriorCell, WaterHeight = 0f };
        var targetInterior = new Cell(cellKey, Fallout4Release.Fallout4) { Flags = Cell.Flag.IsInteriorCell, WaterHeight = 512.5f };
        adapter.IsSemanticItm(targetInterior, [masterInterior], linkCache).ShouldBeTrue();

        var masterExtMin = new Cell(cellKey, Fallout4Release.Fallout4) { Flags = 0, WaterHeight = float.MinValue };
        var targetExtZero = new Cell(cellKey, Fallout4Release.Fallout4) { Flags = 0, WaterHeight = 0f };
        adapter.IsSemanticItm(targetExtZero, [masterExtMin], linkCache).ShouldBeFalse();

        var masterExtWater = new Cell(cellKey, Fallout4Release.Fallout4) { Flags = Cell.Flag.HasWater, WaterHeight = 100f };
        var targetExtWater = new Cell(cellKey, Fallout4Release.Fallout4) { Flags = Cell.Flag.HasWater, WaterHeight = 250f };
        adapter.IsSemanticItm(targetExtWater, [masterExtWater], linkCache).ShouldBeFalse();

        // 1b. Cross-module DontShowWhen (B.4.3) + IgnoreWhen (B.7.3) composition on MESG.DisplayTime & WRLD parent-inherited fields
        var mesgKey = new FormKey(Fallout4Esm, 0x001055);
        var masterMsg = new Message(mesgKey, Fallout4Release.Fallout4) { Flags = Message.Flag.MessageBox, DisplayTime = 0 };
        var targetMsg = new Message(mesgKey, Fallout4Release.Fallout4) { Flags = Message.Flag.MessageBox, DisplayTime = 10 };
        adapter.IsSemanticItm(targetMsg, [masterMsg], linkCache).ShouldBeTrue();

        var parentWrldKey = new FormKey(Fallout4Esm, 0x001056);
        var wrldKey = new FormKey(Fallout4Esm, 0x001057);
        var masterWrld = new Worldspace(wrldKey, Fallout4Release.Fallout4)
        {
            Parent = new WorldspaceParent
            {
                Worldspace = parentWrldKey.ToLink<IWorldspaceGetter>(),
                Flags = WorldspaceParent.Flag.UseLodData
            },
            LodWaterHeight = 0f
        };
        var targetWrld = new Worldspace(wrldKey, Fallout4Release.Fallout4)
        {
            Parent = new WorldspaceParent
            {
                Worldspace = parentWrldKey.ToLink<IWorldspaceGetter>(),
                Flags = WorldspaceParent.Flag.UseLodData
            },
            LodWaterHeight = 999f
        };
        adapter.IsSemanticItm(targetWrld, [masterWrld], linkCache).ShouldBeTrue();

        // 2. CONT.Items: sorted CNTO (B.1) + ignored UntypedOwner.VariableData (B.3)
        var contKey = new FormKey(Fallout4Esm, 0x001051);
        var itemKey = new FormKey(Fallout4Esm, 0x000600);
        var ownerA = new FormKey(Fallout4Esm, 0x000601);
        var ownerB = new FormKey(Fallout4Esm, 0x000602);
        var junkVar1 = new FormKey(Fallout4Esm, 0x000603);
        var junkVar2 = new FormKey(Fallout4Esm, 0x000604);

        ContainerEntry MakeEntry(FormKey owner, FormKey variableData) => new()
        {
            Item = new ContainerItem { Item = itemKey.ToLink<IItemGetter>(), Count = 1 },
            Data = new ExtraData
            {
                Owner = new UntypedOwner
                {
                    OwnerData = owner.ToLink<IOwnerGetter>(),
                    VariableData = variableData.ToLink<IFallout4MajorRecordGetter>()
                },
                ItemCondition = 1.0f
            }
        };

        var masterCont = new Container(contKey, Fallout4Release.Fallout4)
        {
            EditorID = "Fo4IntegrationFootlocker",
            Items = [MakeEntry(ownerA, junkVar1), MakeEntry(ownerB, junkVar1)]
        };
        var reorderedCont = new Container(contKey, Fallout4Release.Fallout4)
        {
            EditorID = "Fo4IntegrationFootlocker",
            Items = [MakeEntry(ownerB, junkVar2), MakeEntry(ownerA, junkVar2)]
        };
        adapter.IsSemanticItm(reorderedCont, [masterCont], linkCache).ShouldBeTrue();

        // 3. LAND.VTXT (AlphaLayerData <ByteArray> sorted by position + unused pad ignored + -0.0f normalized)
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

        var landKey = new FormKey(Fallout4Esm, 0x001052);
        var masterLand = new Landscape(landKey, Fallout4Release.Fallout4);
        masterLand.Layers.Add(new AlphaLayer { AlphaLayerData = PackVtxt((19, 0x0000, -0.0f), (5, 0x1234, 0.75f)) });
        var reorderedLand = new Landscape(landKey, Fallout4Release.Fallout4);
        reorderedLand.Layers.Add(new AlphaLayer { AlphaLayerData = PackVtxt((5, 0xBEEF, 0.75f), (19, 0xCAFE, +0.0f)) });
        adapter.IsSemanticItm(reorderedLand, [masterLand], linkCache).ShouldBeTrue();

        // 4. DOBJ (DefaultObjectManager): sorted Objects (B.1) + zero-Use drop (B.7.3)
        var dobjKey = new FormKey(Fallout4Esm, 0x000031);
        var objA = new FormKey(Fallout4Esm, 0x000701);
        var objB = new FormKey(Fallout4Esm, 0x000702);

        DefaultObjectManager MakeDobj(params (RecordType Use, FormKey Obj)[] entries)
        {
            var dobj = new DefaultObjectManager(dobjKey, Fallout4Release.Fallout4) { Objects = [] };
            foreach (var (use, obj) in entries)
            {
                dobj.Objects.Add(new DefaultObjectUse { Use = use, Object = obj.ToLink<IFallout4MajorRecordGetter>() });
            }

            return dobj;
        }

        var masterDobj = MakeDobj((new RecordType("AACT"), objA), (new RecordType("KYWD"), objB));
        var targetDobj = MakeDobj((new RecordType("KYWD"), objB), (new RecordType(0), objA), (new RecordType("AACT"), objA));
        adapter.IsSemanticItm(targetDobj, [masterDobj], linkCache).ShouldBeTrue();

        // 5. DFOB EditorID chaining (B.0 / B.5): same FormID + same case-sensitive EDID => ITM; case mismatch => NOT ITM;
        //    different FormID with same EDID => benign conflict preserved (NOT ITM).
        var dfobKeyA = new FormKey(Fallout4Esm, 0x001060);
        var dfobKeyB = new FormKey(Fallout4Esm, 0x001061);
        var masterDfob = new DefaultObject(dfobKeyA, Fallout4Release.Fallout4) { EditorID = "ActionActivate_DO", Object = objA.ToNullableLink<IFallout4MajorRecordGetter>() };
        var sameDfob = new DefaultObject(dfobKeyA, Fallout4Release.Fallout4) { EditorID = "ActionActivate_DO", Object = objA.ToNullableLink<IFallout4MajorRecordGetter>() };
        var caseDiffDfob = new DefaultObject(dfobKeyA, Fallout4Release.Fallout4) { EditorID = "actionactivate_do", Object = objA.ToNullableLink<IFallout4MajorRecordGetter>() };
        var diffFormIdDfob = new DefaultObject(dfobKeyB, Fallout4Release.Fallout4) { EditorID = "ActionActivate_DO", Object = objA.ToNullableLink<IFallout4MajorRecordGetter>() };

        adapter.IsSemanticItm(sameDfob, [masterDfob], linkCache).ShouldBeTrue();
        adapter.IsSemanticItm(caseDiffDfob, [masterDfob], linkCache).ShouldBeFalse();
        var diffFormIdEval = adapter.EvaluateSemanticItm(
            new SemanticChainEntry(diffFormIdDfob, ModKey.FromNameAndExtension("Patch.esp")),
            [new SemanticChainEntry(masterDfob, Fallout4Esm)],
            linkCache);
        diffFormIdEval.IsItm.ShouldBeFalse();
        diffFormIdEval.Reason.ShouldBe(SemanticItmDecisionReason.DifferentFormIdBenignPreserved);
    }

    [Fact]
    public void CombinedGamesFallout4Assembly_HasZeroSkyrimMutagenReferences()
    {
        var referencedAssemblies = typeof(Fallout4SemanticRules).Assembly
            .GetReferencedAssemblies()
            .Select(static a => a.Name)
            .ToArray();

        referencedAssemblies.ShouldNotContain("Mutagen.Bethesda.Skyrim");
        referencedAssemblies.ShouldNotContain("Mutagen.Bethesda");
    }
}
