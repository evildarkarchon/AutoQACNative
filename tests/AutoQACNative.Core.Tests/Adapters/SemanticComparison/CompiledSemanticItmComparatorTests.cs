using System.Buffers.Binary;
using System.Drawing;
using AutoQACNative.Core.Adapters.SemanticComparison;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Strings;
using Noggog;
using Shouldly;
using Xunit;
using Fallout4 = Mutagen.Bethesda.Fallout4;

namespace AutoQACNative.Core.Tests.Adapters.SemanticComparison;

public sealed class CompiledSemanticItmComparatorTests
{
    private static readonly ModKey SkyrimEsm = ModKey.FromNameAndExtension("Skyrim.esm");
    private static readonly ModKey UpdateEsm = ModKey.FromNameAndExtension("Update.esm");
    private static readonly ModKey PatchEsp = ModKey.FromNameAndExtension("Patch.esp");
    private static readonly FormKey BaseRecordKey = new(SkyrimEsm, 0x000800);

    [Fact]
    public void ThreeModMasterChain_DetectsOriginatingMasterItmAndPreservesItpoAndRevertingOverrides()
    {
        var comparator = new CompiledSemanticItmComparator(new SemanticRuleRegistryBuilder().Build());

        Weapon MakeWeapon(string editorId, uint value) => new(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = editorId,
            BasicStats = new WeaponBasicStats { Value = value, Weight = 5.0f, Damage = 10 }
        };

        // Case 1: Origin(100) -> Intermediate(100) -> Target(100) => True ITM
        var itmResult = comparator.Evaluate(
            new SemanticChainEntry(MakeWeapon("IronSword", 100), PatchEsp),
            [
                new SemanticChainEntry(MakeWeapon("IronSword", 100), SkyrimEsm),
                new SemanticChainEntry(MakeWeapon("IronSword", 100), UpdateEsm)
            ]);
        itmResult.IsItm.ShouldBeTrue();
        itmResult.ConflictThis.ShouldBe(SemanticConflictThis.IdenticalToMaster);
        itmResult.Reason.ShouldBe(SemanticItmDecisionReason.IdenticalToOriginatingMaster);

        // Case 2: Origin(100) -> Intermediate(200) -> Target(200) => ITPO MUST BE PRESERVED
        var itpoResult = comparator.Evaluate(
            new SemanticChainEntry(MakeWeapon("IronSword", 200), PatchEsp),
            [
                new SemanticChainEntry(MakeWeapon("IronSword", 100), SkyrimEsm),
                new SemanticChainEntry(MakeWeapon("IronSword", 200), UpdateEsm)
            ]);
        itpoResult.IsItm.ShouldBeFalse();
        itpoResult.ConflictThis.ShouldBe(SemanticConflictThis.Override);
        itpoResult.Reason.ShouldBe(SemanticItmDecisionReason.ItpoPreserved);

        // Case 3: Origin(100) -> Intermediate(200) -> Target(100) => Reverting override MUST BE PRESERVED
        var revertResult = comparator.Evaluate(
            new SemanticChainEntry(MakeWeapon("IronSword", 100), PatchEsp),
            [
                new SemanticChainEntry(MakeWeapon("IronSword", 100), SkyrimEsm),
                new SemanticChainEntry(MakeWeapon("IronSword", 200), UpdateEsm)
            ]);
        revertResult.IsItm.ShouldBeFalse();
        revertResult.ConflictThis.ShouldBe(SemanticConflictThis.IdenticalToMasterWinsConflict);
        revertResult.Reason.ShouldBe(SemanticItmDecisionReason.RevertingOverridePreserved);

        // Case 4: Origin(100) -> Intermediate(200) -> Target(300) => 3-way conflict preserved
        var conflictResult = comparator.Evaluate(
            new SemanticChainEntry(MakeWeapon("IronSword", 300), PatchEsp),
            [
                new SemanticChainEntry(MakeWeapon("IronSword", 100), SkyrimEsm),
                new SemanticChainEntry(MakeWeapon("IronSword", 200), UpdateEsm)
            ]);
        conflictResult.IsItm.ShouldBeFalse();
        conflictResult.ConflictThis.ShouldBe(SemanticConflictThis.ConflictWins);
        conflictResult.Reason.ShouldBe(SemanticItmDecisionReason.ConflictPreserved);
    }

    [Fact]
    public void GuardRules_PreserveNewInjectedAndNeverItmRecords()
    {
        var rules = new SemanticRuleRegistryBuilder()
            .ForRecord<INavigationMeshInfoMapGetter>(r => r.NeverItm())
            .Build();
        var comparator = new CompiledSemanticItmComparator(rules);

        var weapon = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "NewWeap" };

        // New record (empty master chain)
        var newResult = comparator.Evaluate(new SemanticChainEntry(weapon, PatchEsp), []);
        newResult.IsItm.ShouldBeFalse();
        newResult.Reason.ShouldBe(SemanticItmDecisionReason.SingleRecordOnly);

        // Injected record: FormKey belongs to Skyrim.esm, but OriginatingMaster is Update.esm (injected!)
        var injectedResult = comparator.Evaluate(
            new SemanticChainEntry(weapon, PatchEsp),
            [new SemanticChainEntry(weapon, UpdateEsm)]);
        injectedResult.IsItm.ShouldBeFalse();
        injectedResult.Reason.ShouldBe(SemanticItmDecisionReason.InjectedRecord);

        // Protected NeverItm record (NAVI)
        var navi = new NavigationMeshInfoMap(BaseRecordKey, SkyrimRelease.SkyrimSE);
        var naviResult = comparator.Evaluate(
            new SemanticChainEntry(navi, PatchEsp),
            [new SemanticChainEntry(navi, SkyrimEsm)]);
        naviResult.IsItm.ShouldBeFalse();
        naviResult.Reason.ShouldBe(SemanticItmDecisionReason.ProtectedRecordType);
    }

    [Fact]
    public void SortedVsUnsortedArrays_HandlesOrderInsensitiveMultisetAndOrderSensitiveInequality()
    {
        var kwA = new FormKey(SkyrimEsm, 0x1001);
        var kwB = new FormKey(SkyrimEsm, 0x1002);
        var kwC = new FormKey(SkyrimEsm, 0x1003);

        var rules = new SemanticRuleRegistryBuilder()
            .ForRecord<IWeaponGetter>(r => r.SortedArray(x => x.Keywords))
            .ForRecord<IFormListGetter>(r => r.UnsortedArray(x => x.Items))
            .Build();
        var comparator = new CompiledSemanticItmComparator(rules);

        // Sorted array (Weapon.Keywords): [A, B, C] == [C, A, B]
        var masterWeapon = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Keywords = [kwA.ToLink<IKeywordGetter>(), kwB.ToLink<IKeywordGetter>(), kwC.ToLink<IKeywordGetter>()]
        };
        var reorderedWeapon = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Keywords = [kwC.ToLink<IKeywordGetter>(), kwA.ToLink<IKeywordGetter>(), kwB.ToLink<IKeywordGetter>()]
        };
        comparator.Evaluate(reorderedWeapon, [masterWeapon]).IsItm.ShouldBeTrue();

        // Multiset duplicate counts MUST still be enforced: [A, A, B] != [A, B, B]
        var dupMaster = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Keywords = [kwA.ToLink<IKeywordGetter>(), kwA.ToLink<IKeywordGetter>(), kwB.ToLink<IKeywordGetter>()]
        };
        var dupTarget = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Keywords = [kwA.ToLink<IKeywordGetter>(), kwB.ToLink<IKeywordGetter>(), kwB.ToLink<IKeywordGetter>()]
        };
        comparator.Evaluate(dupTarget, [dupMaster]).IsItm.ShouldBeFalse();

        // Unsorted array (FLST.Items): [A, B] != [B, A]
        var masterFlst = new FormList(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Items = [kwA.ToLink<ISkyrimMajorRecordGetter>(), kwB.ToLink<ISkyrimMajorRecordGetter>()]
        };
        var reorderedFlst = new FormList(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Items = [kwB.ToLink<ISkyrimMajorRecordGetter>(), kwA.ToLink<ISkyrimMajorRecordGetter>()]
        };
        comparator.Evaluate(reorderedFlst, [masterFlst]).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void FloatAngle_UnusedAlphaColor_LiveUnknown_StringCase_AndDfStringTrim_WorkEndToEnd()
    {
        var rules = new SemanticRuleRegistryBuilder()
            .ForRecord<IPlacementGetter>(r => r.FloatAngle(x => x.Rotation))
            .ForRecord<ILightGetter>(r => r.RgbIgnoreAlpha(x => x.Color))
            .ForRecord<IKeywordGetter>(r => r.LiveRgba(x => x.Color))
            .ForRecord<IDialogTopicGetter>(r => r.TrimTranslatedString(x => x.Name))
            .ForRecord<IWeaponDataGetter>(r => r.Ignore(x => x.Unused))
            .Build();
        var comparator = new CompiledSemanticItmComparator(rules);

        // 1. wbFloatAngle on Placement.Rotation (P3Float): 0 == 2*pi, -pi/2 == 3*pi/2, 4-decimal degree rounding
        var masterRef = new PlacedObject(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Placement = new Placement
            {
                Position = new P3Float(10f, 20f, 30f),
                Rotation = new P3Float(0.0f, -MathF.PI / 2.0f, (float)(45.00001 * Math.PI / 180.0))
            }
        };
        var targetRef = new PlacedObject(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Placement = new Placement
            {
                Position = new P3Float(10f, 20f, 30f),
                Rotation = new P3Float(2.0f * MathF.PI, 3.0f * MathF.PI / 2.0f, (float)(45.00002 * Math.PI / 180.0))
            }
        };
        comparator.Evaluate(targetRef, [masterRef]).IsItm.ShouldBeTrue();

        // Distinct angle beyond 4-decimal degree tolerance is NOT ITM
        var rotatedRef = new PlacedObject(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Placement = new Placement
            {
                Position = new P3Float(10f, 20f, 30f),
                Rotation = new P3Float(0.0f, -MathF.PI / 2.0f, (float)(45.01 * Math.PI / 180.0))
            }
        };
        comparator.Evaluate(rotatedRef, [masterRef]).IsItm.ShouldBeFalse();

        // 2. wbByteColors unused-Alpha masking on Light.Color vs live RGBA on Keyword.Color
        var masterLight = new Light(BaseRecordKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0x00, 0x80, 0x40, 0x20) };
        var alphaDiffLight = new Light(BaseRecordKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0xFF, 0x80, 0x40, 0x20) };
        comparator.Evaluate(alphaDiffLight, [masterLight]).IsItm.ShouldBeTrue();

        var masterKw = new Keyword(BaseRecordKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0x00, 0x80, 0x40, 0x20) };
        var alphaDiffKw = new Keyword(BaseRecordKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0xFF, 0x80, 0x40, 0x20) };
        comparator.Evaluate(alphaDiffKw, [masterKw]).IsItm.ShouldBeFalse();

        // 3. Explicit Ignore on Unused vs. NEVER auto-ignoring live Unknown* fields!
        var masterWeap = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Data = new WeaponData { Unused = new byte[] { 0x01, 0x02, 0x03 }, Unknown = 1 }
        };
        var ignoredPadWeap = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Data = new WeaponData { Unused = new byte[] { 0xFF, 0xFE, 0xFD }, Unknown = 1 }
        };
        var liveUnknownDiffWeap = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Data = new WeaponData { Unused = new byte[] { 0x01, 0x02, 0x03 }, Unknown = 2 }
        };
        comparator.Evaluate(ignoredPadWeap, [masterWeap]).IsItm.ShouldBeTrue();
        comparator.Evaluate(liveUnknownDiffWeap, [masterWeap]).IsItm.ShouldBeFalse();

        // 4. Case-sensitive EditorID vs case-insensitive plain string vs dfStringTrim TranslatedString
        var edidMaster = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "IronSword" };
        var edidLower = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "ironsword" };
        comparator.Evaluate(edidLower, [edidMaster]).IsItm.ShouldBeFalse();

        var dialMaster = new DialogTopic(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Name = new TranslatedString(Language.English, "Hello there")
        };
        var dialPadded = new DialogTopic(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Name = new TranslatedString(Language.English, "  Hello there \t\r\n")
        };
        var dialLower = new DialogTopic(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Name = new TranslatedString(Language.English, "hello there")
        };
        comparator.Evaluate(dialPadded, [dialMaster]).IsItm.ShouldBeTrue();
        comparator.Evaluate(dialLower, [dialMaster]).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void BenignIfAdded_Xlrl_BenignNavm_AndGmstEditorIdSemantics_MatchXEdit()
    {
        var locRefKey = new FormKey(SkyrimEsm, 0x002222);
        var locRefKey2 = new FormKey(SkyrimEsm, 0x003333);

        var rules = new SemanticRuleRegistryBuilder()
            .ForRecord<IPlacedObjectGetter>(r => r.BenignIfAdded(x => x.LocationReference))
            .ForRecord<IGameSettingGetter>(r => r.UseEditorIdChaining(caseInsensitiveEditorId: true))
            .ForRecord<INavigationMeshGetter>(r => r
                .AllowBenignConflictRemoval()
                .Benign(x => x.EditorID))
            .Build();
        var comparator = new CompiledSemanticItmComparator(rules);

        // XLRL cpBenignIfAdded: added on override when Master lacked it => ITM
        var masterRef = new PlacedObject(BaseRecordKey, SkyrimRelease.SkyrimSE);
        var addedXlrlRef = new PlacedObject(BaseRecordKey, SkyrimRelease.SkyrimSE);
        addedXlrlRef.LocationReference.SetTo(locRefKey);
        comparator.Evaluate(addedXlrlRef, [masterRef]).IsItm.ShouldBeTrue();

        // XLRL cpBenignIfAdded: modified when Master ALREADY had XLRL => NOT ITM
        var masterWithXlrl = new PlacedObject(BaseRecordKey, SkyrimRelease.SkyrimSE);
        masterWithXlrl.LocationReference.SetTo(locRefKey);
        var changedXlrl = new PlacedObject(BaseRecordKey, SkyrimRelease.SkyrimSE);
        changedXlrl.LocationReference.SetTo(locRefKey2);
        comparator.Evaluate(changedXlrl, [masterWithXlrl]).IsItm.ShouldBeFalse();

        // GMST EditorID chaining: same FormKey + case-insensitive EDID + identical data => ITM
        var masterGmst = new GameSettingInt(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "iCrimeGold", Data = 40 };
        var sameFormKeyGmst = new GameSettingInt(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "icrimegold", Data = 40 };
        comparator.Evaluate(
            new SemanticChainEntry(sameFormKeyGmst, PatchEsp),
            [new SemanticChainEntry(masterGmst, SkyrimEsm)]).IsItm.ShouldBeTrue();

        // GMST with DIFFERENT FormKey => ctConflictBenign => PRESERVED (non-ITM)
        var diffFormKeyGmst = new GameSettingInt(new FormKey(PatchEsp, 0x000999), SkyrimRelease.SkyrimSE)
        {
            EditorID = "iCrimeGold",
            Data = 40
        };
        var gmstDiffResult = comparator.Evaluate(
            new SemanticChainEntry(diffFormKeyGmst, PatchEsp),
            [new SemanticChainEntry(masterGmst, SkyrimEsm)]);
        gmstDiffResult.IsItm.ShouldBeFalse();
        gmstDiffResult.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);
        gmstDiffResult.Reason.ShouldBe(SemanticItmDecisionReason.DifferentFormIdBenignPreserved);

        // NAVM AllowBenignConflictRemoval => ctConflictBenign IS removed as ITM
        var masterNavm = new NavigationMesh(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "NavA" };
        var targetNavm = new NavigationMesh(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "NavB" };
        var navmResult = comparator.Evaluate(targetNavm, [masterNavm]);
        navmResult.IsItm.ShouldBeTrue();
        navmResult.ConflictThis.ShouldBe(SemanticConflictThis.ConflictBenign);
        navmResult.Reason.ShouldBe(SemanticItmDecisionReason.BenignConflictRemovable);
    }

    [Fact]
    public void PartialForm_HeaderFlagMasking_ConditionalIgnore_AndOptionalAndMissing_MatchXEdit()
    {
        var rules = new SemanticRuleRegistryBuilder()
            .ForRecord<ICellGetter>(r => r
                .SupportsPartialForm(x => x.EditorID, x => x.Flags)
                .IgnoreWhen(x => x.WaterHeight, cell => (cell.Flags & Cell.Flag.IsInteriorCell) != 0)
                .DontShowWhen(x => x.Lighting, cell => (cell.Flags & Cell.Flag.IsInteriorCell) == 0)
                .OptionalAndMissing(x => x.WaterVelocity)
                .ExcludeChildGroups(x => x.Persistent, x => x.Temporary, x => x.Landscape, x => x.NavigationMeshes))
            .Build();
        var comparator = new CompiledSemanticItmComparator(rules);

        // 1. Universal Compressed flag (0x40000) ignored on ALL record types
        var masterWeap = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "Sword", IsCompressed = true };
        var uncompressedWeap = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "Sword", IsCompressed = false };
        comparator.Evaluate(uncompressedWeap, [masterWeap]).IsItm.ShouldBeTrue();

        // Non-ignored record flag difference is NOT ITM (and PartialForm 0x4000 is NOT ignored on ineligible Weapon!)
        var flaggedWeap = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "Sword", MajorRecordFlagsRaw = 0x0000_4000 };
        comparator.Evaluate(flaggedWeap, [uncompressedWeap]).IsItm.ShouldBeFalse();

        // 2. PartialForm (0x4000) on eligible CELL: omitted optional fields & other header flags inherit from Master => ITM
        var masterCell = new Cell(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "WhiterunBreezehome",
            Flags = Cell.Flag.IsInteriorCell,
            MajorRecordFlagsRaw = 0x0000_0400, // Persistent flag set on master
            WaterHeight = 123.0f,
            Lighting = new CellLighting { FogNear = 10f }
        };
        var partialCell = new Cell(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "WhiterunBreezehome",
            Flags = Cell.Flag.IsInteriorCell,
            MajorRecordFlagsRaw = 0x0000_4000 // PartialForm set, Persistent omitted, WaterHeight & Lighting omitted
        };
        comparator.Evaluate(partialCell, [masterCell]).IsItm.ShouldBeTrue();

        // PartialForm modifying a KeepInPartialForm or explicitly present field => NOT ITM
        var modifiedPartialCell = new Cell(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "WhiterunBreezehome",
            Flags = Cell.Flag.IsInteriorCell,
            MajorRecordFlagsRaw = 0x0000_4000,
            Lighting = new CellLighting { FogNear = 999f }
        };
        comparator.Evaluate(modifiedPartialCell, [masterCell]).IsItm.ShouldBeFalse();

        // 3. Conditional IgnoreWhen: interior CELL.WaterHeight ignored, exterior CELL.WaterHeight compared
        var interiorCellTarget = new Cell(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "WhiterunBreezehome",
            Flags = Cell.Flag.IsInteriorCell,
            MajorRecordFlagsRaw = 0x0000_0400,
            WaterHeight = 9999.0f, // Ignored because IsInteriorCell
            Lighting = new CellLighting { FogNear = 10f }
        };
        comparator.Evaluate(interiorCellTarget, [masterCell]).IsItm.ShouldBeTrue();

        // 4. Conditional DontShowWhen: exterior CELL.Lighting hidden
        var extMaster = new Cell(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "Wilderness", Flags = 0, Lighting = new CellLighting { FogNear = 1f } };
        var extTarget = new Cell(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "Wilderness", Flags = 0, Lighting = new CellLighting { FogNear = 500f } };
        comparator.Evaluate(extTarget, [extMaster]).IsItm.ShouldBeTrue();

        // 5. esOptionalAndMissing: null struct vs present all-zero struct => ITM; non-zero struct => NOT ITM
        var optMaster = new Cell(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "Wilderness", WaterVelocity = null };
        var optZeroTarget = new Cell(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "Wilderness", WaterVelocity = new CellWaterVelocity() };
        var optNonZeroTarget = new Cell(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "Wilderness",
            WaterVelocity = new CellWaterVelocity { Offset = new P3Float(1f, 0f, 0f) }
        };
        comparator.Evaluate(optZeroTarget, [optMaster]).IsItm.ShouldBeTrue();
        comparator.Evaluate(optNonZeroTarget, [optMaster]).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void ByteArrayUnremappedFormIds_AndAllLanguageTranslatedString_CompareSemantically()
    {
        var rules = new SemanticRuleRegistryBuilder()
            .ForRecord<IPlacedObjectGetter>(r => r.FormIdByteArray(x => x.XORD, isSorted: false))
            .Build();
        var comparator = new CompiledSemanticItmComparator(rules);

        var modA = ModKey.FromNameAndExtension("ModA.esp");
        var modB = ModKey.FromNameAndExtension("ModB.esp");
        var mastersA = SeparatedMasterPackage.Factory(
            GameRelease.SkyrimSE,
            modA,
            MasterStyle.Full,
            new MasterReferenceCollection(modA, [new MasterReference { Master = SkyrimEsm }, new MasterReference { Master = UpdateEsm }]),
            masterFlagLookup: null);
        var mastersB = SeparatedMasterPackage.Factory(
            GameRelease.SkyrimSE,
            modB,
            MasterStyle.Full,
            new MasterReferenceCollection(modB, [new MasterReference { Master = UpdateEsm }, new MasterReference { Master = SkyrimEsm }]),
            masterFlagLookup: null);

        byte[] xordMaster = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(xordMaster, 0x0000_1234u); // index 0 = Skyrim.esm
        byte[] xordTarget = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(xordTarget, 0x0100_1234u); // index 1 = Skyrim.esm

        var refMaster = new PlacedObject(new FormKey(modA, 0x800), SkyrimRelease.SkyrimSE) { XORD = xordMaster };
        var refTarget = new PlacedObject(new FormKey(modA, 0x800), SkyrimRelease.SkyrimSE) { XORD = xordTarget };

        comparator.Evaluate(
            new SemanticChainEntry(refTarget, modB, mastersB),
            [new SemanticChainEntry(refMaster, modA, mastersA)]).IsItm.ShouldBeTrue();

        // All-language TranslatedString: English matches, German differs => NOT ITM
        var bookMaster = new Book(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Name = new TranslatedString(Language.English,
                new KeyValuePair<Language, string>(Language.English, "Book"),
                new KeyValuePair<Language, string>(Language.German, "Buch"))
        };
        var bookTarget = new Book(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Name = new TranslatedString(Language.English,
                new KeyValuePair<Language, string>(Language.English, "Book"),
                new KeyValuePair<Language, string>(Language.German, "Buecher"))
        };
        comparator.Evaluate(bookTarget, [bookMaster]).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void CompiledDelegates_AreCachedByLoquiGetterInterfaceType()
    {
        var comparator = new CompiledSemanticItmComparator(new SemanticRuleRegistryBuilder().Build());

        var w1 = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "W1" };
        var w2 = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "W1" };

        comparator.Evaluate(w2, [w1]).IsItm.ShouldBeTrue();
        var compiledAfterFirst = comparator.CompiledTypeCount;
        compiledAfterFirst.ShouldBeGreaterThan(0);

        // Evaluating additional Weapon instances must reuse cached compiled delegates
        for (var i = 0; i < 20; i++)
        {
            var a = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = $"W_{i}" };
            var b = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = $"W_{i}" };
            comparator.Evaluate(b, [a]).IsItm.ShouldBeTrue();
        }

        comparator.CompiledTypeCount.ShouldBe(compiledAfterFirst);
    }

    [Fact]
    public void ThreeModPartialFormChain_HandlesIntermediateAndTargetPartialFormInheritance()
    {
        var rules = new SemanticRuleRegistryBuilder()
            .ForRecord<ICellGetter>(r => r
                .SupportsPartialForm(x => x.EditorID, x => x.Flags)
                .ExcludeChildGroups(x => x.Persistent, x => x.Temporary, x => x.Landscape, x => x.NavigationMeshes))
            .Build();
        var comparator = new CompiledSemanticItmComparator(rules);

        Cell MakeFullCell(float fogNear) => new(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestInterior",
            Flags = Cell.Flag.IsInteriorCell,
            Lighting = new CellLighting { FogNear = fogNear }
        };

        Cell MakePartialCell(float? fogNear = null) => new(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestInterior",
            Flags = Cell.Flag.IsInteriorCell,
            MajorRecordFlagsRaw = 0x0000_4000,
            Lighting = fogNear.HasValue ? new CellLighting { FogNear = fogNear.Value } : null
        };

        // Origin(50) -> Intermediate(PartialForm omitting Lighting) -> Target(50) => ITM
        comparator.Evaluate(
            new SemanticChainEntry(MakeFullCell(50f), PatchEsp),
            [
                new SemanticChainEntry(MakeFullCell(50f), SkyrimEsm),
                new SemanticChainEntry(MakePartialCell(), UpdateEsm)
            ]).IsItm.ShouldBeTrue();

        // Origin(50) -> Intermediate(99) -> Target(PartialForm omitting Lighting) => NOT ITM (Intermediate changed it!)
        comparator.Evaluate(
            new SemanticChainEntry(MakePartialCell(), PatchEsp),
            [
                new SemanticChainEntry(MakeFullCell(50f), SkyrimEsm),
                new SemanticChainEntry(MakeFullCell(99f), UpdateEsm)
            ]).IsItm.ShouldBeFalse();

        // Origin(50) -> Intermediate(PartialForm setting Lighting=99) -> Target(99) => ITPO preserved
        var itpoResult = comparator.Evaluate(
            new SemanticChainEntry(MakeFullCell(99f), PatchEsp),
            [
                new SemanticChainEntry(MakeFullCell(50f), SkyrimEsm),
                new SemanticChainEntry(MakePartialCell(99f), UpdateEsm)
            ]);
        itpoResult.IsItm.ShouldBeFalse();
        itpoResult.Reason.ShouldBe(SemanticItmDecisionReason.ItpoPreserved);
    }

    [Fact]
    public void SortedComplexStructArrays_AndThreeModArrayItpo_RespectSortKeysAndElementRules()
    {
        var kwA = new FormKey(SkyrimEsm, 0x2001);
        var kwB = new FormKey(SkyrimEsm, 0x2002);
        var kwC = new FormKey(SkyrimEsm, 0x2003);
        var refA = new FormKey(SkyrimEsm, 0x3001);
        var refB = new FormKey(SkyrimEsm, 0x3002);
        var refC = new FormKey(SkyrimEsm, 0x3003);

        var rules = new SemanticRuleRegistryBuilder()
            .ForRecord<IPlacedNpcGetter>(r => r.SortedArray(x => x.LinkedReferences))
            .ForRecord<IPlacedObjectGetter>(r => r.UnsortedArray(x => x.LinkedReferences))
            .Build();
        var comparator = new CompiledSemanticItmComparator(rules);

        LinkedReferences Link(FormKey kw, FormKey target) => new()
        {
            KeywordOrReference = kw.ToLink<IKeywordLinkedReferenceGetter>(),
            Reference = target.ToLink<IPlacedGetter>()
        };

        // ACHR.LinkedReferences is SORTED: [A, B] == [B, A]
        var achrMaster = new PlacedNpc(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            LinkedReferences = { Link(kwA, refA), Link(kwB, refB) }
        };
        var achrReordered = new PlacedNpc(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            LinkedReferences = { Link(kwB, refB), Link(kwA, refA) }
        };
        comparator.Evaluate(achrReordered, [achrMaster]).IsItm.ShouldBeTrue();

        // 3-mod ITPO inside sorted array: Origin:[A, B] -> Intermediate:[B, C] -> Target:[C, B] => ITPO preserved
        var achrIntermediate = new PlacedNpc(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            LinkedReferences = { Link(kwB, refB), Link(kwC, refC) }
        };
        var achrTargetItpo = new PlacedNpc(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            LinkedReferences = { Link(kwC, refC), Link(kwB, refB) }
        };
        var itpoResult = comparator.Evaluate(
            new SemanticChainEntry(achrTargetItpo, PatchEsp),
            [
                new SemanticChainEntry(achrMaster, SkyrimEsm),
                new SemanticChainEntry(achrIntermediate, UpdateEsm)
            ]);
        itpoResult.IsItm.ShouldBeFalse();
        itpoResult.Reason.ShouldBe(SemanticItmDecisionReason.ItpoPreserved);

        // REFR.LinkedReferences is UNSORTED: [A, B] != [B, A]
        var refrMaster = new PlacedObject(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            LinkedReferences = { Link(kwA, refA), Link(kwB, refB) }
        };
        var refrReordered = new PlacedObject(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            LinkedReferences = { Link(kwB, refB), Link(kwA, refA) }
        };
        comparator.Evaluate(refrReordered, [refrMaster]).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void HeaderFlags_DeletedSuppression_IgnoreHeaderFlags_DontShowFlags_AndFlagItpo_MatchXEdit()
    {
        const uint bit17 = 0x0002_0000u;
        const uint bit26 = 0x0400_0000u;
        const uint bit27 = 0x0800_0000u;

        var rules = new SemanticRuleRegistryBuilder()
            .ForRecord<IStaticGetter>(r => r
                .IgnoreHeaderFlags(bit17)
                .DontShowHeaderFlagsWhen(s =>
                {
                    var flags = unchecked((uint)s.MajorRecordFlagsRaw);
                    uint hidden = 0;
                    if ((flags & bit27) != 0) hidden |= bit26;
                    if ((flags & bit26) != 0) hidden |= bit27;
                    return hidden;
                }))
            .Build();
        var comparator = new CompiledSemanticItmComparator(rules);

        // Per-record IgnoreHeaderFlags ignores bit 17
        var sMaster = new Static(BaseRecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = unchecked((int)bit17) };
        var sTarget = new Static(BaseRecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = 0 };
        comparator.Evaluate(sTarget, [sMaster]).IsItm.ShouldBeTrue();

        // Both records Deleted (0x20): other flag bits (e.g. Persistent 0x400) suppressed => ITM
        var deletedMaster = new Static(BaseRecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = 0x0000_0420 };
        var deletedTarget = new Static(BaseRecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = 0x0000_0020 };
        comparator.Evaluate(deletedTarget, [deletedMaster]).IsItm.ShouldBeTrue();

        // Master NOT Deleted, Target Deleted => NOT ITM (bit 5 differs!)
        var liveMaster = new Static(BaseRecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = 0x0000_0400 };
        comparator.Evaluate(deletedTarget, [liveMaster]).IsItm.ShouldBeFalse();

        // 3-mod flag ITPO: Origin(0) -> Intermediate(Persistent) -> Target(Persistent) => ITPO preserved
        var f0 = new Static(BaseRecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = 0 };
        var f1 = new Static(BaseRecordKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = 0x0000_0400 };
        var flagItpo = comparator.Evaluate(
            new SemanticChainEntry(f1, PatchEsp),
            [new SemanticChainEntry(f0, SkyrimEsm), new SemanticChainEntry(f1, UpdateEsm)]);
        flagItpo.IsItm.ShouldBeFalse();
        flagItpo.Reason.ShouldBe(SemanticItmDecisionReason.ItpoPreserved);

        // 3-mod reverting flag override: Origin(0) -> Intermediate(Persistent) -> Target(0) => Reverting preserved
        var flagRevert = comparator.Evaluate(
            new SemanticChainEntry(f0, PatchEsp),
            [new SemanticChainEntry(f0, SkyrimEsm), new SemanticChainEntry(f1, UpdateEsm)]);
        flagRevert.IsItm.ShouldBeFalse();
        flagRevert.Reason.ShouldBe(SemanticItmDecisionReason.RevertingOverridePreserved);
    }

    [Fact]
    public void IgnoreWhenEmpty_FlagMask_DivQuantized_AssetLinkGivenPath_AndBinaryOverlay_CompareConsistently()
    {
        var rules = new SemanticRuleRegistryBuilder()
            .ForRecord<IWeaponDataGetter>(r => r.FlagMask(x => x.Flags, ~0x0040UL)) // CK random iron-sights flag bit
            .ForRecord<IDialogResponseFlagsGetter>(r => r.DivQuantized(x => x.ResetHours, divisor: 2730.625, precision: 2))
            .ForRecord<IDialogResponsesGetter>(r => r.IgnoreWhenEmpty(x => x.Prompt))
            .Build();
        var comparator = new CompiledSemanticItmComparator(rules);

        // 1. FlagMask on WEAP.DNAM.Flags (~0x0040) ignores random CK bit while keeping live bits
        var wMaster = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Data = new WeaponData { Flags = (WeaponData.Flag)0x0041 }
        };
        var wMasked = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Data = new WeaponData { Flags = (WeaponData.Flag)0x0001 }
        };
        var wOtherBit = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Data = new WeaponData { Flags = (WeaponData.Flag)0x0003 }
        };
        comparator.Evaluate(wMasked, [wMaster]).IsItm.ShouldBeTrue();
        comparator.Evaluate(wOtherBit, [wMaster]).IsItm.ShouldBeFalse();

        // 2. DivQuantized (2-decimal lossy wbDivF) & IgnoreWhenEmpty (cpNormalIgnoreEmpty)
        var infoMaster = new DialogResponses(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Flags = new DialogResponseFlags { ResetHours = 2730f / 2730.625f }, // 0.99977 -> 1.00
            Prompt = new TranslatedString(Language.English, "Ask")
        };
        var infoQuantizedSameAndEmpty = new DialogResponses(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            Flags = new DialogResponseFlags { ResetHours = 2731f / 2730.625f }, // 1.00014 -> 1.00
            Prompt = null // cpNormalIgnoreEmpty -> ignored when absent in target
        };
        comparator.Evaluate(infoQuantizedSameAndEmpty, [infoMaster]).IsItm.ShouldBeTrue();

        // 3. IAssetLinkGetter.GivenPath case-insensitive comparison on Model.File
        var modelMaster = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestSword",
            Model = new Model { File = "Weapons\\Iron\\IronSword.nif" }
        };
        var modelLower = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestSword",
            Model = new Model { File = "weapons\\iron\\ironsword.nif" }
        };
        comparator.Evaluate(modelLower, [modelMaster]).IsItm.ShouldBeTrue();

        // 4. Real Mutagen BinaryOverlay vs mutable record shares the same compiled IWeaponGetter delegate
        var mod = new SkyrimMod(SkyrimEsm, SkyrimRelease.SkyrimSE);
        var writtenWeapon = mod.Weapons.AddNew("OverlaySword");
        writtenWeapon.BasicStats = new WeaponBasicStats { Value = 50, Weight = 4.5f, Damage = 9 };
        writtenWeapon.Model = new Model { File = "Weapons\\Iron\\IronSword.nif" };

        using var ms = new MemoryStream();
        mod.WriteToBinary(ms);
        ms.Position = 0;

        using var overlay = SkyrimMod.CreateFromBinaryOverlay(ms, SkyrimRelease.SkyrimSE, SkyrimEsm);
        var overlayWeapon = overlay.Weapons.Single();

        var mutableClone = new Weapon(writtenWeapon.FormKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "OverlaySword",
            BasicStats = new WeaponBasicStats { Value = 50, Weight = 4.5f, Damage = 9 },
            Model = new Model { File = "weapons\\iron\\ironsword.nif" }
        };

        comparator.Evaluate(mutableClone, [overlayWeapon]).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void LiveTypeProperty_OnLoquiRecords_IsNotExcludedAsInfrastructure()
    {
        var comparator = new CompiledSemanticItmComparator(new SemanticRuleRegistryBuilder().Build());

        // Regression: ISpellGetter.Type is a live schema property and MUST NOT be skipped by IFormLinkIdentifier.Type exclusion.
        var masterSpell = new Spell(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "TestSpell", Type = SpellType.Spell };
        var changedTypeSpell = new Spell(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "TestSpell", Type = SpellType.Ability };
        var identicalSpell = new Spell(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "TestSpell", Type = SpellType.Spell };

        comparator.Evaluate(changedTypeSpell, [masterSpell]).IsItm.ShouldBeFalse();
        comparator.Evaluate(identicalSpell, [masterSpell]).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void Dictionary_Array2d_NonByteMemorySlice_AndGenderedList_CompareContentsSemantically()
    {
        var comparator = new CompiledSemanticItmComparator(new SemanticRuleRegistryBuilder().Build());

        // 1. IReadOnlyDictionary<Skill, byte> (Class.SkillWeights)
        var masterClass = new Class(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "Warrior" };
        masterClass.SkillWeights[Skill.OneHanded] = 3;
        var modifiedClass = new Class(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "Warrior" };
        modifiedClass.SkillWeights[Skill.OneHanded] = 5;
        var identicalClass = new Class(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "Warrior" };
        identicalClass.SkillWeights[Skill.OneHanded] = 3;

        comparator.Evaluate(modifiedClass, [masterClass]).IsItm.ShouldBeFalse();
        comparator.Evaluate(identicalClass, [masterClass]).IsItm.ShouldBeTrue();

        // 2. IReadOnlyArray2d<P3UInt8> (Landscape.VertexNormals)
        var gridA = new Array2d<P3UInt8>(2, 2, new P3UInt8(1, 2, 3));
        var gridB = new Array2d<P3UInt8>(2, 2, new P3UInt8(1, 2, 3));
        gridB[1, 1] = new P3UInt8(9, 8, 7);
        var gridC = new Array2d<P3UInt8>(2, 2, new P3UInt8(1, 2, 3));

        var masterLand = new Landscape(BaseRecordKey, SkyrimRelease.SkyrimSE) { VertexNormals = gridA };
        var modifiedLand = new Landscape(BaseRecordKey, SkyrimRelease.SkyrimSE) { VertexNormals = gridB };
        var identicalLand = new Landscape(BaseRecordKey, SkyrimRelease.SkyrimSE) { VertexNormals = gridC };

        comparator.Evaluate(modifiedLand, [masterLand]).IsItm.ShouldBeFalse();
        comparator.Evaluate(identicalLand, [masterLand]).IsItm.ShouldBeTrue();

        // 3. Fallout 4 non-byte ReadOnlyMemorySlice<string?> (Weather.CloudTextures) and ReadOnlyMemorySlice<float>? (Weather.NAM4)
        var fo4Esm = ModKey.FromNameAndExtension("Fallout4.esm");
        var fo4Key = new FormKey(fo4Esm, 0x000800);

        var wMaster = new Fallout4.Weather(fo4Key, Fallout4.Fallout4Release.Fallout4) { EditorID = "Clear" };
        wMaster.CloudTextures[0] = "Sky\\CloudA.dds";
        wMaster.NAM4 = new float[] { 1.0f, 2.0f };

        var wDiffCloud = new Fallout4.Weather(fo4Key, Fallout4.Fallout4Release.Fallout4) { EditorID = "Clear" };
        wDiffCloud.CloudTextures[0] = "Sky\\CloudB.dds";
        wDiffCloud.NAM4 = new float[] { 1.0f, 2.0f };

        var wSameCaseInsensitive = new Fallout4.Weather(fo4Key, Fallout4.Fallout4Release.Fallout4) { EditorID = "Clear" };
        wSameCaseInsensitive.CloudTextures[0] = "sky\\clouda.dds";
        wSameCaseInsensitive.NAM4 = new float[] { 1.0f, 2.0f };

        comparator.Evaluate(wDiffCloud, [wMaster]).IsItm.ShouldBeFalse();
        comparator.Evaluate(wSameCaseInsensitive, [wMaster]).IsItm.ShouldBeTrue();

        // 4. Fallout 4 IGenderedItemGetter<IReadOnlyList<IBoneGetter>?> (ArmorAddon.BoneData)
        var aaMaster = new Fallout4.ArmorAddon(fo4Key, Fallout4.Fallout4Release.Fallout4)
        {
            BoneData = new GenderedItem<ExtendedList<Fallout4.Bone>?>(
                [new Fallout4.Bone { Name = "NPC Spine" }],
                null)
        };
        var aaModified = new Fallout4.ArmorAddon(fo4Key, Fallout4.Fallout4Release.Fallout4)
        {
            BoneData = new GenderedItem<ExtendedList<Fallout4.Bone>?>(
                [new Fallout4.Bone { Name = "NPC Head" }],
                null)
        };
        var aaIdentical = new Fallout4.ArmorAddon(fo4Key, Fallout4.Fallout4Release.Fallout4)
        {
            BoneData = new GenderedItem<ExtendedList<Fallout4.Bone>?>(
                [new Fallout4.Bone { Name = "npc spine" }],
                null)
        };

        comparator.Evaluate(aaModified, [aaMaster]).IsItm.ShouldBeFalse();
        comparator.Evaluate(aaIdentical, [aaMaster]).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void DontShowInThreeModChain_PreservesItpo_AndPartialFormInheritsOmittedValueTypes()
    {
        var rules = new SemanticRuleRegistryBuilder()
            .ForRecord<ILightGetter>(r => r
                .DontShowWhen(x => x.FOV, light => (light.Flags & Light.Flag.SpotLight) == 0))
            .ForRecord<IDialogTopicGetter>(r => r
                .SupportsPartialForm(x => x.EditorID)
                .ExcludeChildGroups(x => x.Responses))
            .Build();
        var comparator = new CompiledSemanticItmComparator(rules);

        // 1. 3-mod DontShow ITPO: Origin(DontShow: non-spot) -> Inter(SpotLight, FOV=45) -> Target(SpotLight, FOV=45)
        // Note: Flags also differ from Origin, and even if tested directly on FOV via FormVersion-gated DontShow:
        // Use FormVersion-gated DontShowWhen (FormVersion is excluded from comparison!) so ONLY FOV differs via DontShow!
        var fvRules = new SemanticRuleRegistryBuilder()
            .ForRecord<IWeaponGetter>(r => r
                .DontShowWhen(x => x.Unused, w => w.FormVersion < 44))
            .Build();
        var fvComparator = new CompiledSemanticItmComparator(fvRules);

        var fvOrigin = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "W", FormVersion = 43, Unused = new byte[] { 0x01 } };
        var fvInter = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "W", FormVersion = 44, Unused = new byte[] { 0x02 } };
        var fvTarget = new Weapon(BaseRecordKey, SkyrimRelease.SkyrimSE) { EditorID = "W", FormVersion = 44, Unused = new byte[] { 0x02 } };

        // Origin(DontShow) -> Inter("Visible") -> Target("Visible") MUST preserve Target (NOT false ITM)!
        var dontShowItpo = fvComparator.Evaluate(
            new SemanticChainEntry(fvTarget, PatchEsp),
            [new SemanticChainEntry(fvOrigin, SkyrimEsm), new SemanticChainEntry(fvInter, UpdateEsm)]);
        dontShowItpo.IsItm.ShouldBeFalse();

        // 2. PartialForm DIAL omitting non-nullable value-type subrecords (Priority=0f, Category=0, SubtypeName=0)
        //    must inherit Master values rather than causing false conflicts.
        var dialMaster = new DialogTopic(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "HelloTopic",
            Priority = 50.0f,
            Category = DialogTopic.CategoryEnum.Misc,
            SubtypeName = new RecordType("HELO")
        };
        var dialPartialOmitted = new DialogTopic(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "HelloTopic",
            MajorRecordFlagsRaw = 0x0000_4000 // PartialForm: Priority=0f, Category=default, SubtypeName=default
        };
        var dialPartialModified = new DialogTopic(BaseRecordKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "HelloTopic",
            MajorRecordFlagsRaw = 0x0000_4000,
            Priority = 75.0f // Explicitly non-zero modified value -> NOT ITM!
        };

        comparator.Evaluate(dialPartialOmitted, [dialMaster]).IsItm.ShouldBeTrue();
        comparator.Evaluate(dialPartialModified, [dialMaster]).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void PropertyRulesOnPrimitiveLists_ApplyToListElements()
    {
        var fo4Esm = ModKey.FromNameAndExtension("Fallout4.esm");
        var fo4Key = new FormKey(fo4Esm, 0x000900);

        var rules = new SemanticRuleRegistryBuilder()
            .ForRecord<Fallout4.IWeatherGetter>(r => r
                .CaseSensitiveString(x => x.CloudTextures)
                .FloatAngle(x => x.NAM4)
                .OptionalAndMissing(x => x.NAM4))
            .Build();

        var comparator = new CompiledSemanticItmComparator(rules);

        // CaseSensitiveString forwarded to ReadOnlyMemorySlice<string?> elements
        var wCloudA = new Fallout4.Weather(fo4Key, Fallout4.Fallout4Release.Fallout4);
        wCloudA.CloudTextures[0] = "Sky\\CloudA.dds";
        var wCloudLower = new Fallout4.Weather(fo4Key, Fallout4.Fallout4Release.Fallout4);
        wCloudLower.CloudTextures[0] = "sky\\clouda.dds";
        comparator.Evaluate(wCloudLower, [wCloudA]).IsItm.ShouldBeFalse();

        // FloatAngle forwarded to ReadOnlyMemorySlice<float>? elements (0 == 2*pi)
        var wAngle0 = new Fallout4.Weather(fo4Key, Fallout4.Fallout4Release.Fallout4) { NAM4 = new float[] { 0.0f, -MathF.PI / 2.0f } };
        var wAngle2Pi = new Fallout4.Weather(fo4Key, Fallout4.Fallout4Release.Fallout4) { NAM4 = new float[] { 2.0f * MathF.PI, 3.0f * MathF.PI / 2.0f } };
        comparator.Evaluate(wAngle2Pi, [wAngle0]).IsItm.ShouldBeTrue();

        // OptionalAndMissing on ReadOnlyMemorySlice<float>? (null == all-zero slice; non-zero != null)
        var wMaster = new Fallout4.Weather(fo4Key, Fallout4.Fallout4Release.Fallout4) { NAM4 = null };
        var wZeroNam4 = new Fallout4.Weather(fo4Key, Fallout4.Fallout4Release.Fallout4) { NAM4 = new float[] { 0.0f, 0.0f } };
        var wNonZeroNam4 = new Fallout4.Weather(fo4Key, Fallout4.Fallout4Release.Fallout4) { NAM4 = new float[] { 1.0f, 0.0f } };

        comparator.Evaluate(wZeroNam4, [wMaster]).IsItm.ShouldBeTrue();
        comparator.Evaluate(wNonZeroNam4, [wMaster]).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void EvaluationContext_FlowsContainingRecordValidationSliceAndParentRecordToNestedCustomKey()
    {
        var masterSeen = new List<(IMajorRecordGetter? Containing, RawRecordValidationSlice? Slice, IMajorRecordGetter? Parent)>();

        var rules = new SemanticRuleRegistryBuilder()
            .ForRecord<Fallout4.ILeveledItemEntryDataGetter>(r => r
                .CustomKey(static x => x.ChanceNone, (entry, chanceNone, ctx) =>
                {
                    masterSeen.Add((ctx.ContainingRecord, ctx.ValidationSlice, ctx.ParentRecord));
                    return ctx.ContainingRecord?.FormVersion < 69 ? "0" : chanceNone.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                }))
            .Build();

        var comparator = new CompiledSemanticItmComparator(rules);
        var fo4Esm = ModKey.FromNameAndExtension("Fallout4.esm");
        var fo4Patch = ModKey.FromNameAndExtension("Patch.esp");
        var fo4Key = new FormKey(fo4Esm, 0x000A00);
        var parentRecord = new Fallout4.DialogTopic(new FormKey(fo4Esm, 0x000A01), Fallout4.Fallout4Release.Fallout4);

        var masterLvli = new Fallout4.LeveledItem(fo4Key, Fallout4.Fallout4Release.Fallout4)
        {
            FormVersion = 68,
            Entries =
            [
                new Fallout4.LeveledItemEntry
                {
                    Data = new Fallout4.LeveledItemEntryData { Level = 1, Count = 1, ChanceNone = new Percent(0.0) }
                }
            ]
        };

        var targetLvli = new Fallout4.LeveledItem(fo4Key, Fallout4.Fallout4Release.Fallout4)
        {
            FormVersion = 68,
            Entries =
            [
                new Fallout4.LeveledItemEntry
                {
                    Data = new Fallout4.LeveledItemEntryData { Level = 1, Count = 1, ChanceNone = new Percent(0.5) }
                }
            ]
        };

        var masterSlice = new RawRecordValidationSlice(
            fo4Esm,
            new byte[] { 0x4C, 0x56, 0x4C, 0x49 },
            GameRelease.Fallout4,
            SeparatedMasterPackage.Factory(GameRelease.Fallout4, fo4Esm, MasterStyle.Full, new MasterReferenceCollection(fo4Esm), null));
        var targetSlice = new RawRecordValidationSlice(
            fo4Patch,
            new byte[] { 0x4C, 0x56, 0x4C, 0x49 },
            GameRelease.Fallout4,
            SeparatedMasterPackage.Factory(GameRelease.Fallout4, fo4Patch, MasterStyle.Full, new MasterReferenceCollection(fo4Patch), null));

        var result = comparator.Evaluate(
            new SemanticChainEntry(targetLvli, fo4Patch, ValidationSlice: targetSlice, ParentRecord: parentRecord),
            [new SemanticChainEntry(masterLvli, fo4Esm, ValidationSlice: masterSlice, ParentRecord: parentRecord)]);

        result.IsItm.ShouldBeTrue();
        masterSeen.Count.ShouldBe(2);
        masterSeen[0].Containing.ShouldBeSameAs(masterLvli);
        masterSeen[0].Slice.ShouldBeSameAs(masterSlice);
        masterSeen[0].Parent.ShouldBeSameAs(parentRecord);
        masterSeen[1].Containing.ShouldBeSameAs(targetLvli);
        masterSeen[1].Slice.ShouldBeSameAs(targetSlice);
        masterSeen[1].Parent.ShouldBeSameAs(parentRecord);
    }
}
