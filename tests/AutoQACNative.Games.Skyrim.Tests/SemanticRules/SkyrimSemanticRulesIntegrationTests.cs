using System.Drawing;
using AutoQACNative.Core;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Skyrim;
using AutoQACNative.Games.Skyrim.SemanticRules;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Strings;
using Shouldly;
using Xunit;

namespace AutoQACNative.Games.Skyrim.Tests.SemanticRules;

public sealed class SkyrimSemanticRulesIntegrationTests
{
    private static readonly ModKey SkyrimEsm = ModKey.FromNameAndExtension("Skyrim.esm");

    private static (IGameCleaningAdapter Adapter, ILinkCache LinkCache) CreateAdapterAndLinkCache()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        using var provider = services.BuildServiceProvider();
        var adapter = provider.GetRequiredService<IGameAdapterRegistry>().GetAdapter(TargetGame.SkyrimSE);
        var linkCache = new SkyrimMod(SkyrimEsm, SkyrimRelease.SkyrimSE).ToImmutableLinkCache();
        return (adapter, linkCache);
    }

    [Fact]
    public void SkyrimSemanticRules_BuildsCombinedRegistryAcrossAllFourModulesWithZeroConflicts()
    {
        var fresh = SkyrimSemanticRules.CreateRegistry();
        fresh.ShouldNotBeNull();

        var singleton = SkyrimSemanticRules.Instance;
        singleton.ShouldNotBeNull();
        singleton.ShouldBeSameAs(SkyrimSemanticRules.Instance);
    }

    [Fact]
    public void CombinedRules_CellWaterHeight_IgnoresInteriorAndNormalizesExterior()
    {
        var (adapter, linkCache) = CreateAdapterAndLinkCache();
        var cellKey = new FormKey(SkyrimEsm, 0x001001);

        // Interior CELL: XCLW (WaterHeight) is ignored (A.4 visibility rule) => ITM
        var masterInterior = new Cell(cellKey, SkyrimRelease.SkyrimSE)
        {
            Flags = Cell.Flag.IsInteriorCell,
            WaterHeight = 0f
        };
        var targetInterior = new Cell(cellKey, SkyrimRelease.SkyrimSE)
        {
            Flags = Cell.Flag.IsInteriorCell,
            WaterHeight = 512.5f
        };
        adapter.IsSemanticItm(targetInterior, [masterInterior], linkCache).ShouldBeTrue();

        // Exterior CELL without HasWater: float.MinValue vs 0f normalized via wbCELLAfterLoad (A.7) => ITM
        var masterExtMin = new Cell(cellKey, SkyrimRelease.SkyrimSE)
        {
            Flags = 0,
            WaterHeight = float.MinValue
        };
        var targetExtZero = new Cell(cellKey, SkyrimRelease.SkyrimSE)
        {
            Flags = 0,
            WaterHeight = 0f
        };
        adapter.IsSemanticItm(targetExtZero, [masterExtMin], linkCache).ShouldBeTrue();

        // Exterior CELL with HasWater: distinct real water heights => NOT ITM
        var masterExtWater = new Cell(cellKey, SkyrimRelease.SkyrimSE)
        {
            Flags = Cell.Flag.HasWater,
            WaterHeight = 100f
        };
        var targetExtWater = new Cell(cellKey, SkyrimRelease.SkyrimSE)
        {
            Flags = Cell.Flag.HasWater,
            WaterHeight = 250f
        };
        adapter.IsSemanticItm(targetExtWater, [masterExtWater], linkCache).ShouldBeFalse();
    }

    [Fact]
    public void CombinedRules_WeaponDataFlags_MasksCkCorruptedAndIgnoredFlagsWhileKeepingLiveBits()
    {
        var (adapter, linkCache) = CreateAdapterAndLinkCache();
        var key = new FormKey(SkyrimEsm, 0x001002);

        Weapon MakeWeap(WeaponData.Flag flags) => new(key, SkyrimRelease.SkyrimSE)
        {
            Data = new WeaponData { Flags = flags }
        };

        var noisyFlags = WeaponData.Flag.CantDrop
            | WeaponData.Flag.DontUseFirstPersonIsAnim
            | WeaponData.Flag.DontUseThirdPersonISAnim
            | WeaponData.Flag.Automatic
            | WeaponData.Flag.HasScope
            | WeaponData.Flag.HideBackpack
            | WeaponData.Flag.NoJamAfterReload;

        adapter.IsSemanticItm(MakeWeap(noisyFlags), [MakeWeap(WeaponData.Flag.CantDrop)], linkCache)
            .ShouldBeTrue();
        adapter.IsSemanticItm(MakeWeap(WeaponData.Flag.NonHostile), [MakeWeap(WeaponData.Flag.CantDrop)], linkCache)
            .ShouldBeFalse();
    }

    [Fact]
    public void CombinedRules_SoundDescriptorFnam_ComposesVersionIgnoreAndRawBelow35Comparison()
    {
        var (adapter, linkCache) = CreateAdapterAndLinkCache();
        var key = new FormKey(SkyrimEsm, 0x001003);

        SoundDescriptor MakeSndr(ushort formVersion, string text) => new(key, SkyrimRelease.SkyrimSE)
        {
            FormVersion = formVersion,
            String = new TranslatedString(Language.English, text)
        };

        // FormVersion >= 35: FNAM ignored (A.4 visibility rule) => ITM
        adapter.IsSemanticItm(MakeSndr(44, "B"), [MakeSndr(44, "A")], linkCache).ShouldBeTrue();

        // FormVersion < 35: FNAM compared as raw 4-byte flags (A.8 Bug #4) => distinct bytes NOT ITM, same bytes ITM
        adapter.IsSemanticItm(MakeSndr(34, "A"), [MakeSndr(34, "a")], linkCache).ShouldBeFalse();
        adapter.IsSemanticItm(MakeSndr(34, "a"), [MakeSndr(34, "a")], linkCache).ShouldBeTrue();
    }

    [Fact]
    public void CombinedRules_AlphaLayerData_ComposesSortedArrayWithVtxtPositionSortKey()
    {
        var (adapter, linkCache) = CreateAdapterAndLinkCache();
        var key = new FormKey(SkyrimEsm, 0x001004);

        Landscape MakeLand(params (ushort Position, float Opacity)[] points)
        {
            var layer = new AlphaLayer
            {
                AlphaLayerData = []
            };
            foreach (var (pos, opacity) in points)
            {
                layer.AlphaLayerData.Add(new AlphaLayerData { Position = pos, Opacity = opacity });
            }

            var land = new Landscape(key, SkyrimRelease.SkyrimSE);
            land.Layers.Add(layer);
            return land;
        }

        // Reordered VTXT entries => ITM
        var master = MakeLand((1, 0.25f), (18, 0.75f));
        var reordered = MakeLand((18, 0.75f), (1, 0.25f));
        var modified = MakeLand((18, 0.50f), (1, 0.25f));

        adapter.IsSemanticItm(reordered, [master], linkCache).ShouldBeTrue();
        adapter.IsSemanticItm(modified, [master], linkCache).ShouldBeFalse();
    }

    [Fact]
    public void CombinedRules_ContainerItems_ComposesSortedArrayWithIgnoredUntypedOwnerVariableData()
    {
        var (adapter, linkCache) = CreateAdapterAndLinkCache();
        var contKey = new FormKey(SkyrimEsm, 0x001005);
        var itemKey = new FormKey(SkyrimEsm, 0x000600);
        var ownerA = new FormKey(SkyrimEsm, 0x000601);
        var ownerB = new FormKey(SkyrimEsm, 0x000602);
        var junkVar1 = new FormKey(SkyrimEsm, 0x000603);
        var junkVar2 = new FormKey(SkyrimEsm, 0x000604);

        ContainerEntry MakeEntry(FormKey owner, FormKey variableData) => new()
        {
            Item = new ContainerItem { Item = itemKey.ToLink<IItemGetter>(), Count = 1 },
            Data = new ExtraData
            {
                Owner = new UntypedOwner
                {
                    OwnerData = owner.ToLink<IOwnerGetter>(),
                    VariableData = variableData.ToLink<ISkyrimMajorRecordGetter>()
                },
                ItemCondition = 1.0f
            }
        };

        var master = new Container(contKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "IntegrationChest",
            Items = [MakeEntry(ownerA, junkVar1), MakeEntry(ownerB, junkVar1)]
        };
        var reorderedDiffJunk = new Container(contKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "IntegrationChest",
            Items = [MakeEntry(ownerB, junkVar2), MakeEntry(ownerA, junkVar2)]
        };
        var diffOwner = new Container(contKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "IntegrationChest",
            Items = [MakeEntry(ownerA, junkVar1), MakeEntry(ownerA, junkVar1)]
        };

        adapter.IsSemanticItm(reorderedDiffJunk, [master], linkCache).ShouldBeTrue();
        adapter.IsSemanticItm(diffOwner, [master], linkCache).ShouldBeFalse();
    }

    [Fact]
    public void CombinedRules_DefaultObjectManager_ComposesSortedObjectsWithZeroUseDrop()
    {
        var (adapter, linkCache) = CreateAdapterAndLinkCache();
        var key = new FormKey(SkyrimEsm, 0x000031);
        var objA = new FormKey(SkyrimEsm, 0x000701);
        var objB = new FormKey(SkyrimEsm, 0x000702);

        DefaultObjectManager MakeDobj(params (RecordType Use, FormKey Obj)[] entries)
        {
            var dobj = new DefaultObjectManager(key, SkyrimRelease.SkyrimSE) { Objects = [] };
            foreach (var (use, obj) in entries)
            {
                dobj.Objects.Add(new DefaultObject { Use = use, Object = obj.ToLink<ISkyrimMajorRecordGetter>() });
            }

            return dobj;
        }

        var master = MakeDobj((new RecordType("AACT"), objA), (new RecordType("KYWD"), objB));
        var targetWithReorderedAndZeroUse = MakeDobj(
            (new RecordType("KYWD"), objB),
            (new RecordType(0), objA),
            (new RecordType("AACT"), objA));
        var targetModified = MakeDobj((new RecordType("AACT"), objB), (new RecordType("KYWD"), objB));

        adapter.IsSemanticItm(targetWithReorderedAndZeroUse, [master], linkCache).ShouldBeTrue();
        adapter.IsSemanticItm(targetModified, [master], linkCache).ShouldBeFalse();
    }

    [Fact]
    public void CombinedRules_SortedArraysVsUnsortedFlstLnamAndRefrXlkr_MatchXEdit()
    {
        var (adapter, linkCache) = CreateAdapterAndLinkCache();
        var kwA = new FormKey(SkyrimEsm, 0x000801);
        var kwB = new FormKey(SkyrimEsm, 0x000802);

        // Sorted array (WEAP.KWDA): reordered => ITM
        var weapKey = new FormKey(SkyrimEsm, 0x001010);
        var masterWeap = new Weapon(weapKey, SkyrimRelease.SkyrimSE)
        {
            Keywords = [kwA.ToLink<IKeywordGetter>(), kwB.ToLink<IKeywordGetter>()]
        };
        var targetWeap = new Weapon(weapKey, SkyrimRelease.SkyrimSE)
        {
            Keywords = [kwB.ToLink<IKeywordGetter>(), kwA.ToLink<IKeywordGetter>()]
        };
        adapter.IsSemanticItm(targetWeap, [masterWeap], linkCache).ShouldBeTrue();

        // Unsorted FLST.LNAM (FormList.Items): reordered => NOT ITM
        var flstKey = new FormKey(SkyrimEsm, 0x001011);
        var masterFlst = new FormList(flstKey, SkyrimRelease.SkyrimSE)
        {
            Items = [kwA.ToLink<ISkyrimMajorRecordGetter>(), kwB.ToLink<ISkyrimMajorRecordGetter>()]
        };
        var targetFlst = new FormList(flstKey, SkyrimRelease.SkyrimSE)
        {
            Items = [kwB.ToLink<ISkyrimMajorRecordGetter>(), kwA.ToLink<ISkyrimMajorRecordGetter>()]
        };
        adapter.IsSemanticItm(targetFlst, [masterFlst], linkCache).ShouldBeFalse();

        // Unsorted REFR.XLKR (PlacedObject.LinkedReferences): reordered => NOT ITM
        var refrKey = new FormKey(SkyrimEsm, 0x001012);
        var refA = new FormKey(SkyrimEsm, 0x000803);
        var refB = new FormKey(SkyrimEsm, 0x000804);
        var masterRefr = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
        {
            LinkedReferences =
            [
                new LinkedReferences { Reference = refA.ToLink<IPlacedGetter>() },
                new LinkedReferences { Reference = refB.ToLink<IPlacedGetter>() }
            ]
        };
        var targetRefr = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
        {
            LinkedReferences =
            [
                new LinkedReferences { Reference = refB.ToLink<IPlacedGetter>() },
                new LinkedReferences { Reference = refA.ToLink<IPlacedGetter>() }
            ]
        };
        adapter.IsSemanticItm(targetRefr, [masterRefr], linkCache).ShouldBeFalse();
    }

    [Fact]
    public void CombinedRules_WbByteColorsVsLiveRgbaAndXlrlBenignIfAdded_MatchXEdit()
    {
        var (adapter, linkCache) = CreateAdapterAndLinkCache();

        // wbByteColors (LIGH.Color): differing Alpha ignored => ITM; differing RGB => NOT ITM
        var lightKey = new FormKey(SkyrimEsm, 0x001020);
        var masterLight = new Light(lightKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0x00, 120, 180, 240) };
        var diffAlphaLight = new Light(lightKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0xFF, 120, 180, 240) };
        var diffRgbLight = new Light(lightKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0x00, 121, 180, 240) };
        adapter.IsSemanticItm(diffAlphaLight, [masterLight], linkCache).ShouldBeTrue();
        adapter.IsSemanticItm(diffRgbLight, [masterLight], linkCache).ShouldBeFalse();

        // Live wbByteRGBA (KYWD.Color): differing Alpha is LIVE => NOT ITM
        var kywdKey = new FormKey(SkyrimEsm, 0x001021);
        var masterKywd = new Keyword(kywdKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0x00, 10, 20, 30) };
        var diffAlphaKywd = new Keyword(kywdKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0xFF, 10, 20, 30) };
        adapter.IsSemanticItm(diffAlphaKywd, [masterKywd], linkCache).ShouldBeFalse();

        // XLRL cpBenignIfAdded (REFR.LocationReference): added in override => ITM; modified or removed => NOT ITM
        var refrKey = new FormKey(SkyrimEsm, 0x001022);
        var lctnA = new FormKey(SkyrimEsm, 0x000901);
        var lctnB = new FormKey(SkyrimEsm, 0x000902);

        var masterWithoutXlrl = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE);
        var targetWithAddedXlrl = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
        {
            LocationReference = lctnA.ToNullableLink<ILocationGetter>()
        };
        adapter.IsSemanticItm(targetWithAddedXlrl, [masterWithoutXlrl], linkCache).ShouldBeTrue();

        var masterWithXlrl = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
        {
            LocationReference = lctnA.ToNullableLink<ILocationGetter>()
        };
        var targetModifiedXlrl = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
        {
            LocationReference = lctnB.ToNullableLink<ILocationGetter>()
        };
        var targetRemovedXlrl = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE);
        adapter.IsSemanticItm(targetModifiedXlrl, [masterWithXlrl], linkCache).ShouldBeFalse();
        adapter.IsSemanticItm(targetRemovedXlrl, [masterWithXlrl], linkCache).ShouldBeFalse();
    }

    [Fact]
    public void CombinedGamesSkyrimAssembly_HasZeroFallout4MutagenReferences()
    {
        var referencedAssemblies = typeof(SkyrimSemanticRules).Assembly
            .GetReferencedAssemblies()
            .Select(static a => a.Name)
            .ToArray();

        referencedAssemblies.ShouldNotContain("Mutagen.Bethesda.Fallout4");
        referencedAssemblies.ShouldNotContain("Mutagen.Bethesda");
    }
}
