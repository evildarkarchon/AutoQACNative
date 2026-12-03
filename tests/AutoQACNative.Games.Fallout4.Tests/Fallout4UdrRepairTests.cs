using System.Buffers.Binary;
using System.Text;
using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Adapters.Udr;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Fallout4;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Headers;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Exceptions;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Noggog;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.Games.Fallout4.Tests;

public sealed class Fallout4UdrRepairTests
{
    private static readonly ModKey Fallout4Esm = ModKey.FromNameAndExtension("Fallout4.esm");
    private static readonly ModKey MidMasterEsm = ModKey.FromNameAndExtension("MidMaster.esm");
    private static readonly ModKey TransitiveOnlyEsm = ModKey.FromNameAndExtension("TransitiveOnly.esm");
    private static readonly ModKey TargetEsp = ModKey.FromNameAndExtension("TargetPatch.esp");

    private static readonly FormKey StaticBaseKey = new(Fallout4Esm, 0x000801);
    private static readonly FormKey NpcBaseKey = new(Fallout4Esm, 0x000802);
    private static readonly FormKey ProjectileBaseKey = new(Fallout4Esm, 0x000803);
    private static readonly FormKey HazardBaseKey = new(Fallout4Esm, 0x000804);
    private static readonly FormKey LinkedRefKey = new(Fallout4Esm, 0x000810);
    private static readonly FormKey PriorEnableParentKey = new(Fallout4Esm, 0x000811);
    private static readonly FormKey TeleportDoorKey = new(Fallout4Esm, 0x000812);
    private static readonly FormKey OwnerFactionKey = new(Fallout4Esm, 0x000813);

    private static IGameCleaningAdapter CreateAdapter()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACFallout4();
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IGameAdapterRegistry>().GetAdapter(TargetGame.Fallout4);
    }

    private static (Fallout4Mod MasterMod, ILinkCache LinkCache, IReadOnlySeparatedMasterPackage TargetPackage) CreateFallout4TestFixture(
        params ModKey[] targetMasters)
    {
        var masterMod = new Fallout4Mod(Fallout4Esm, Fallout4Release.Fallout4);
        masterMod.Statics.AddNew(StaticBaseKey).EditorID = "Fo4TestStatic";
        masterMod.Npcs.AddNew(NpcBaseKey).EditorID = "Fo4TestNpc";
        masterMod.Projectiles.AddNew(ProjectileBaseKey).EditorID = "Fo4TestProj";
        masterMod.Hazards.AddNew(HazardBaseKey).EditorID = "Fo4TestHazard";
        masterMod.Factions.AddNew(OwnerFactionKey).EditorID = "Fo4TestFaction";

        var linkCache = masterMod.ToImmutableLinkCache();
        var effectiveMasters = targetMasters.Length == 0 ? [Fallout4Esm] : targetMasters;
        var collection = new MasterReferenceCollection(
            TargetEsp,
            effectiveMasters.Select(static m => (IMasterReferenceGetter)new MasterReference { Master = m }));
        var targetPackage = SeparatedMasterPackage.Factory(
            GameRelease.Fallout4,
            TargetEsp,
            MasterStyle.Full,
            collection,
            masterFlagLookup: null);

        return (masterMod, linkCache, targetPackage);
    }

    [Fact]
    public void TryRepairUdr_TemporaryPlacedObject_RepairsFlagsZEnableParentRemovesXtelAndPreservesOtherSubrecords()
    {
        var adapter = CreateAdapter();
        var (_, linkCache, targetPackage) = CreateFallout4TestFixture(Fallout4Esm, MidMasterEsm);

        var refKey = new FormKey(Fallout4Esm, 0x001001);
        var deletedRef = new PlacedObject(refKey, Fallout4Release.Fallout4) { IsDeleted = true };

        var masterRef = new PlacedObject(refKey, Fallout4Release.Fallout4)
        {
            IsCompressed = true,
            Scale = 1.4f,
            Position = new P3Float(200.5f, -350.25f, 640.0f),
            Rotation = new P3Float(0.2f, 0.4f, 0.6f),
            EnableParent = new EnableParent
            {
                Reference = new FormLink<IPlacedGetter>(PriorEnableParentKey),
                Flags = EnableParent.Flag.PopIn
            },
            TeleportDestination = new TeleportDestination
            {
                Door = new FormLink<IPlacedObjectGetter>(TeleportDoorKey),
                Position = new P3Float(5f, 6f, 7f),
                Rotation = new P3Float(0f, 0f, 0f)
            },
            Ownership = new Ownership
            {
                Owner = new FormLinkNullable<IOwnerGetter>(OwnerFactionKey)
            }
        };
        masterRef.Base.FormKey = StaticBaseKey;
        masterRef.LinkedReferences.Add(new LinkedReferences
        {
            Reference = new FormLink<IPlacedGetter>(LinkedRefKey)
        });

        var context = new UdrRepairContext(
            TargetModKey: TargetEsp,
            TargetMasterReferences: targetPackage,
            IsTargetLocalized: false,
            IsDeletedRecordPersistent: false,
            PassNumber: 1);

        var outcome = adapter.TryRepairUdr(deletedRef, masterRef, linkCache, context, out var bytes);

        outcome.Status.ShouldBe(UdrRepairStatus.Repaired);
        outcome.Warning.ShouldBeNull();
        bytes.IsEmpty.ShouldBeFalse();

        var constants = GameConstants.Get(GameRelease.Fallout4);
        var frame = new MajorRecordFrame(constants, new ReadOnlyMemorySlice<byte>(bytes.ToArray()));
        frame.RecordType.ShouldBe(new RecordType("REFR"));
        frame.IsCompressed.ShouldBeFalse();
        frame.IsDeleted.ShouldBeFalse();

        var parseMeta = new ParsingMeta(constants, TargetEsp, targetPackage) { ThrowOnUnknown = true };
        using var stream = new MutagenMemoryReadStream(bytes.ToArray(), parseMeta);
        var repaired = PlacedObject.CreateFromBinary(new MutagenFrame(stream));

        repaired.FormKey.ShouldBe(refKey);
        repaired.IsDeleted.ShouldBeFalse();
        repaired.IsCompressed.ShouldBeFalse();
        ((uint)repaired.MajorRecordFlagsRaw & UdrConstants.InitiallyDisabledFlag).ShouldNotBe(0u);
        ((uint)repaired.MajorRecordFlagsRaw & UdrConstants.PersistentFlag).ShouldBe(0u);

        repaired.Position.X.ShouldBe(200.5f);
        repaired.Position.Y.ShouldBe(-350.25f);
        repaired.Position.Z.ShouldBe(UdrConstants.DefaultTemporaryUdrZ);
        repaired.Rotation.ShouldBe(new P3Float(0.2f, 0.4f, 0.6f));

        repaired.TeleportDestination.ShouldBeNull();
        repaired.EnableParent.ShouldNotBeNull();
        repaired.EnableParent.Reference.FormKey.ShouldBe(new FormKey(Fallout4Esm, UdrConstants.PlayerRefFormId));
        repaired.EnableParent.Flags.ShouldBe(EnableParent.Flag.SetEnableStateToOppositeOfParent);

        repaired.Base.FormKey.ShouldBe(StaticBaseKey);
        repaired.Scale.ShouldBe(1.4f);
        repaired.Ownership.ShouldNotBeNull();
        repaired.Ownership.Owner.FormKey.ShouldBe(OwnerFactionKey);
        repaired.LinkedReferences.Count.ShouldBe(1);
        repaired.LinkedReferences[0].Reference.FormKey.ShouldBe(LinkedRefKey);
    }

    [Fact]
    public void TryRepairUdr_PersistentPlacedObject_PreservesMasterZCoordinateAndPersistentFlag()
    {
        var adapter = CreateAdapter();
        var (_, linkCache, targetPackage) = CreateFallout4TestFixture(Fallout4Esm);

        var refKey = new FormKey(Fallout4Esm, 0x001002);
        var deletedRef = new PlacedObject(refKey, Fallout4Release.Fallout4) { IsDeleted = true };

        var masterRef = new PlacedObject(refKey, Fallout4Release.Fallout4)
        {
            MajorRecordFlagsRaw = unchecked((int)UdrConstants.PersistentFlag),
            Position = new P3Float(10f, 20f, 888.25f),
            Rotation = new P3Float(0f, 0f, 1.0f),
            TeleportDestination = new TeleportDestination
            {
                Door = new FormLink<IPlacedObjectGetter>(TeleportDoorKey)
            }
        };
        masterRef.Base.FormKey = StaticBaseKey;

        var context = new UdrRepairContext(
            TargetModKey: TargetEsp,
            TargetMasterReferences: targetPackage,
            IsTargetLocalized: false,
            IsDeletedRecordPersistent: true,
            PassNumber: 1);

        var outcome = adapter.TryRepairUdr(deletedRef, masterRef, linkCache, context, out var bytes);

        outcome.Status.ShouldBe(UdrRepairStatus.Repaired);
        var constants = GameConstants.Get(GameRelease.Fallout4);
        var parseMeta = new ParsingMeta(constants, TargetEsp, targetPackage) { ThrowOnUnknown = true };
        using var stream = new MutagenMemoryReadStream(bytes.ToArray(), parseMeta);
        var repaired = PlacedObject.CreateFromBinary(new MutagenFrame(stream));

        repaired.IsDeleted.ShouldBeFalse();
        ((uint)repaired.MajorRecordFlagsRaw & UdrConstants.InitiallyDisabledFlag).ShouldNotBe(0u);
        ((uint)repaired.MajorRecordFlagsRaw & UdrConstants.PersistentFlag).ShouldNotBe(0u);
        repaired.Position.Z.ShouldBe(888.25f);
        repaired.TeleportDestination.ShouldBeNull();
        repaired.EnableParent.ShouldNotBeNull();
        repaired.EnableParent.Reference.FormKey.ShouldBe(new FormKey(Fallout4Esm, UdrConstants.PlayerRefFormId));
        repaired.EnableParent.Flags.ShouldBe(EnableParent.Flag.SetEnableStateToOppositeOfParent);
    }

    [Theory]
    [InlineData("REFR")]
    [InlineData("ACHR")]
    [InlineData("PGRE")]
    [InlineData("PMIS")]
    [InlineData("PARW")]
    [InlineData("PBAR")]
    [InlineData("PBEA")]
    [InlineData("PCON")]
    [InlineData("PFLA")]
    [InlineData("PHZD")]
    public void TryRepairUdr_RepairsAllTenFallout4PlacedReferenceSignatures_TemporaryAndPersistent(string signature)
    {
        var adapter = CreateAdapter();
        var (_, linkCache, targetPackage) = CreateFallout4TestFixture(Fallout4Esm);
        var constants = GameConstants.Get(GameRelease.Fallout4);

        foreach (var isPersistent in new[] { false, true })
        {
            var refKey = new FormKey(Fallout4Esm, isPersistent ? 0x002100u : 0x002000u);
            var (deleted, master) = CreateFallout4PlacedPair(signature, refKey, isPersistent, initialZ: 512.0f);

            var context = new UdrRepairContext(
                TargetModKey: TargetEsp,
                TargetMasterReferences: targetPackage,
                IsTargetLocalized: false,
                IsDeletedRecordPersistent: isPersistent,
                PassNumber: 1);

            var outcome = adapter.TryRepairUdr(deleted, master, linkCache, context, out var bytes);

            outcome.Status.ShouldBe(UdrRepairStatus.Repaired, $"Expected Repaired for FO4 {signature} (persistent={isPersistent}): {outcome.Warning?.Message}");
            outcome.Warning.ShouldBeNull();
            bytes.IsEmpty.ShouldBeFalse();

            var frame = new MajorRecordFrame(constants, new ReadOnlyMemorySlice<byte>(bytes.ToArray()));
            frame.RecordType.ShouldBe(new RecordType(signature));
            frame.IsDeleted.ShouldBeFalse();
            frame.IsCompressed.ShouldBeFalse();
            ((uint)frame.MajorRecordFlags & UdrConstants.InitiallyDisabledFlag).ShouldNotBe(0u);

            var slice = new RawRecordValidationSlice(
                TargetEsp,
                bytes,
                GameRelease.Fallout4,
                targetPackage);
            adapter.TryMaterializeRecordFromSlice(signature, slice, out var parsed, throwOnUnknown: true).ShouldBeTrue();
            parsed.IsDeleted.ShouldBeFalse();

            var (z, enableParent) = ExtractPositionZAndEnableParent(parsed);
            z.ShouldBe(isPersistent ? 512.0f : UdrConstants.DefaultTemporaryUdrZ);
            enableParent.ShouldNotBeNull();
            enableParent.Reference.FormKey.ShouldBe(new FormKey(Fallout4Esm, UdrConstants.PlayerRefFormId));
            enableParent.Flags.ShouldBe(EnableParent.Flag.SetEnableStateToOppositeOfParent);
        }
    }

    [Fact]
    public void TryRepairUdr_LocalizedMapMarkerGuard_SkipsWheneverMapMarkerNonNullOnLocalizedPlugin()
    {
        var adapter = CreateAdapter();
        var (_, linkCache, targetPackage) = CreateFallout4TestFixture(Fallout4Esm);
        var refKey = new FormKey(Fallout4Esm, 0x003001);
        var deletedRef = new PlacedObject(refKey, Fallout4Release.Fallout4) { IsDeleted = true };

        // In Fallout 4, PlacedObjectMapMarker.Name is non-nullable (always writes FULL when MapMarker != null)
        var masterWithEmptyMarker = new PlacedObject(refKey, Fallout4Release.Fallout4)
        {
            MapMarker = new PlacedObjectMapMarker { Name = string.Empty }
        };
        masterWithEmptyMarker.Base.FormKey = StaticBaseKey;

        // 1. Localized target + MapMarker != null => SkippedWithWarning (LocalizedMapMarkerSkipped)
        var localizedCtx = new UdrRepairContext(TargetEsp, targetPackage, IsTargetLocalized: true, IsDeletedRecordPersistent: false);
        var skippedOutcome = adapter.TryRepairUdr(deletedRef, masterWithEmptyMarker, linkCache, localizedCtx, out var skippedBytes);
        skippedOutcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        skippedBytes.IsEmpty.ShouldBeTrue();
        skippedOutcome.Warning.ShouldNotBeNull();
        skippedOutcome.Warning.Category.ShouldBe(CleaningWarningCategory.LocalizedMapMarkerSkipped);

        // 2. Non-localized target + MapMarker != null => Repaired safely!
        var nonLocalizedCtx = new UdrRepairContext(TargetEsp, targetPackage, IsTargetLocalized: false, IsDeletedRecordPersistent: false);
        var okOutcome = adapter.TryRepairUdr(deletedRef, masterWithEmptyMarker, linkCache, nonLocalizedCtx, out var okBytes);
        okOutcome.Status.ShouldBe(UdrRepairStatus.Repaired);
        okBytes.IsEmpty.ShouldBeFalse();

        // 3. Localized target + MapMarker == null => Repaired safely (no FULL subrecord emitted)!
        var masterWithoutMarker = new PlacedObject(refKey, Fallout4Release.Fallout4);
        masterWithoutMarker.Base.FormKey = StaticBaseKey;
        var localizedNoMarkerOutcome = adapter.TryRepairUdr(deletedRef, masterWithoutMarker, linkCache, localizedCtx, out var localizedNoMarkerBytes);
        localizedNoMarkerOutcome.Status.ShouldBe(UdrRepairStatus.Repaired);
        localizedNoMarkerBytes.IsEmpty.ShouldBeFalse();
    }

    [Fact]
    public void TryRepairUdr_Guards_RejectUnknownSubrecordUnmappableFormKeyDanglingBaseInjectedAndNavm()
    {
        var adapter = CreateAdapter();
        var (_, linkCache, targetPackage) = CreateFallout4TestFixture(Fallout4Esm);
        var baseCtx = new UdrRepairContext(TargetEsp, targetPackage, IsTargetLocalized: false, IsDeletedRecordPersistent: false);

        // 1. Deleted NAVM => SkippedWithWarning(DeletedNavmesh), record untouched
        var deletedNavm = new NavigationMesh(new FormKey(Fallout4Esm, 0x004001), Fallout4Release.Fallout4) { IsDeleted = true };
        var navmOutcome = adapter.TryRepairUdr(deletedNavm, null, linkCache, baseCtx, out var navmBytes);
        navmOutcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        navmBytes.IsEmpty.ShouldBeTrue();
        navmOutcome.Warning!.Category.ShouldBe(CleaningWarningCategory.DeletedNavmesh);
        deletedNavm.IsDeleted.ShouldBeTrue();

        // 2. Injected deleted ref => SkippedWithWarning(UnundeletableUdr)
        var injectedRef = new PlacedObject(new FormKey(TargetEsp, 0x004002), Fallout4Release.Fallout4) { IsDeleted = true };
        var injectedOutcome = adapter.TryRepairUdr(injectedRef, null, linkCache, baseCtx, out var injectedBytes);
        injectedOutcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        injectedBytes.IsEmpty.ShouldBeTrue();
        injectedOutcome.Warning!.Category.ShouldBe(CleaningWarningCategory.UnundeletableUdr);

        // 3. Dangling Base FormKey => SkippedWithWarning(UnundeletableUdr)
        var danglingKey = new FormKey(Fallout4Esm, 0x004003);
        var deletedDangling = new PlacedObject(danglingKey, Fallout4Release.Fallout4) { IsDeleted = true };
        var masterDangling = new PlacedObject(danglingKey, Fallout4Release.Fallout4);
        masterDangling.Base.FormKey = new FormKey(Fallout4Esm, 0x00FFFF);
        var danglingOutcome = adapter.TryRepairUdr(deletedDangling, masterDangling, linkCache, baseCtx, out var danglingBytes);
        danglingOutcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        danglingBytes.IsEmpty.ShouldBeTrue();
        danglingOutcome.Warning!.Category.ShouldBe(CleaningWarningCategory.UnundeletableUdr);

        // 4. Unmappable transitive FormKey => SkippedWithWarning(UnundeletableUdr)
        var transitiveKey = new FormKey(Fallout4Esm, 0x004004);
        var deletedTrans = new PlacedObject(transitiveKey, Fallout4Release.Fallout4) { IsDeleted = true };
        var masterTrans = new PlacedObject(transitiveKey, Fallout4Release.Fallout4);
        masterTrans.Base.FormKey = StaticBaseKey;
        masterTrans.EncounterZone.FormKey = new FormKey(TransitiveOnlyEsm, 0x000900);
        var transOutcome = adapter.TryRepairUdr(deletedTrans, masterTrans, linkCache, baseCtx, out var transBytes);
        transOutcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        transBytes.IsEmpty.ShouldBeTrue();
        transOutcome.Warning!.Category.ShouldBe(CleaningWarningCategory.UnundeletableUdr);

        // 5. Unknown subrecord in winning Master slice => SkippedWithWarning(UnknownSubrecordPreserved)
        var unknownKey = new FormKey(Fallout4Esm, 0x004005);
        var deletedUnknown = new PlacedObject(unknownKey, Fallout4Release.Fallout4) { IsDeleted = true };
        var masterUnknown = new PlacedObject(unknownKey, Fallout4Release.Fallout4);
        masterUnknown.Base.FormKey = StaticBaseKey;
        var fo4OnlyPackage = SeparatedMasterPackage.Factory(
            GameRelease.Fallout4,
            Fallout4Esm,
            MasterStyle.Full,
            new MasterReferenceCollection(Fallout4Esm),
            masterFlagLookup: null);
        var unknownSlice = BuildUnknownSubrecordSlice(Fallout4Esm, fo4OnlyPackage, unknownKey, StaticBaseKey.ID, "QXYZ");
        var unknownCtx = baseCtx with { WinningMasterValidationSlice = unknownSlice };
        var unknownOutcome = adapter.TryRepairUdr(deletedUnknown, masterUnknown, linkCache, unknownCtx, out var unknownBytes);
        unknownOutcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        unknownBytes.IsEmpty.ShouldBeTrue();
        unknownOutcome.Warning!.Category.ShouldBe(CleaningWarningCategory.UnknownSubrecordPreserved);

        // 6. Non-QAC signature (deleted Weapon) => NotApplicable
        var deletedWeap = new Weapon(new FormKey(Fallout4Esm, 0x004006), Fallout4Release.Fallout4) { IsDeleted = true };
        var masterWeap = new Weapon(new FormKey(Fallout4Esm, 0x004006), Fallout4Release.Fallout4);
        var weapOutcome = adapter.TryRepairUdr(deletedWeap, masterWeap, linkCache, baseCtx, out var weapBytes);
        weapOutcome.Status.ShouldBe(UdrRepairStatus.NotApplicable);
        weapBytes.IsEmpty.ShouldBeTrue();
        weapOutcome.Warning.ShouldBeNull();
    }

    [Fact]
    public void TryRepairUdr_CorruptWinningMasterOverlayParseException_ReturnsSkippedWithWarningInsteadOfThrowing()
    {
        var adapter = CreateAdapter();
        var (_, linkCache, targetPackage) = CreateFallout4TestFixture(Fallout4Esm);
        var refKey = new FormKey(Fallout4Esm, 0x004099);
        var deletedRef = new PlacedObject(refKey, Fallout4Release.Fallout4) { IsDeleted = true };

        // Case A: Lazy winning Master overlay throws MalformedDataException when Base is accessed (WinningMasterValidationSlice == null)
        var corruptBaseMaster = Substitute.For<IPlacedObjectGetter>();
        corruptBaseMaster.FormKey.Returns(refKey);
        corruptBaseMaster.IsDeleted.Returns(false);
        corruptBaseMaster.MajorRecordFlagsRaw.Returns(0);
        corruptBaseMaster.Registration.Returns(((IMajorRecordGetter)deletedRef).Registration);
        corruptBaseMaster.Base.Returns(_ => throw new MalformedDataException("Corrupt FO4 NAME subrecord"));

        var ctxNoSlice = new UdrRepairContext(TargetEsp, targetPackage, IsTargetLocalized: false, IsDeletedRecordPersistent: false, PassNumber: 1);
        var outcomeA = adapter.TryRepairUdr(deletedRef, corruptBaseMaster, linkCache, ctxNoSlice, out var bytesA);
        outcomeA.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        bytesA.IsEmpty.ShouldBeTrue();
        outcomeA.Warning.ShouldNotBeNull();
        outcomeA.Warning.Category.ShouldBe(CleaningWarningCategory.RecordParseSkipped);
        outcomeA.Warning.Message.ShouldContain("004099");

        // Case B: Pre-validation of WinningMasterValidationSlice runs BEFORE lazy Master overlay properties are touched!
        var fo4OnlyPackage = SeparatedMasterPackage.Factory(
            GameRelease.Fallout4,
            Fallout4Esm,
            MasterStyle.Full,
            new MasterReferenceCollection(Fallout4Esm),
            masterFlagLookup: null);
        var unknownSlice = BuildUnknownSubrecordSlice(Fallout4Esm, fo4OnlyPackage, refKey, StaticBaseKey.ID, "QXYZ");
        var outcomeB = adapter.TryRepairUdr(
            deletedRef,
            corruptBaseMaster,
            linkCache,
            ctxNoSlice with { WinningMasterValidationSlice = unknownSlice },
            out var bytesB);
        outcomeB.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        bytesB.IsEmpty.ShouldBeTrue();
        outcomeB.Warning.ShouldNotBeNull();
        outcomeB.Warning.Category.ShouldBe(CleaningWarningCategory.UnknownSubrecordPreserved);
    }

    [Fact]
    public async Task TryRepairUdr_SplicedIntoRealFallout4PluginViaSurgicalPatcher_ParsesCleanlyViaMutagenOverlay()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACFallout4();
        using var provider = services.BuildServiceProvider();

        var adapter = provider.GetRequiredService<IGameAdapterRegistry>().GetAdapter(TargetGame.Fallout4);
        var scanner = provider.GetRequiredService<IPluginFrameScanner>();
        var patcher = provider.GetRequiredService<ISurgicalPluginPatcher>();

        // Verify FO4-specific adapter metadata
        adapter.UsesEditorIdChaining("GMST").ShouldBeTrue();
        adapter.UsesEditorIdChaining("DFOB").ShouldBeTrue();
        adapter.TryGetMajorRecordGetterType("GMST", out var gmstType).ShouldBeTrue();
        gmstType.ShouldBe(typeof(IGameSettingGetter));
        adapter.TryGetMajorRecordGetterType("DMGT", out var dmgtType).ShouldBeTrue();
        dmgtType.ShouldBe(typeof(IADamageTypeGetter));

        // Direct orthogonal deleted NAVM reporting via FO4 adapter
        var navmIdentity = new FormKey(Fallout4Esm, 0x007777).ToRecordIdentity("NAVM", "Fo4DeletedNav");
        adapter.TryReportDeletedNavmesh(navmIdentity, isDeleted: true, passNumber: 1, out var navmFinding, out var navmWarning)
            .ShouldBeTrue();
        navmFinding!.Category.ShouldBe(CleaningFindingCategory.DeletedNavmesh);
        navmFinding.Action.ShouldBe(CleaningFindingAction.Reported);
        navmWarning!.Category.ShouldBe(CleaningWarningCategory.DeletedNavmesh);

        // Direct FO4 NAVM binary slice materialization via TryMaterializeRecordFromSlice
        var navmKey = new FormKey(Fallout4Esm, 0x007778);
        var navmRecord = new NavigationMesh(navmKey, Fallout4Release.Fallout4) { IsDeleted = true };
        var (_, _, navmPkg) = CreateFallout4TestFixture(Fallout4Esm);
        var navmBundle = new WritingBundle(GameConstants.Get(GameRelease.Fallout4))
        {
            MasterReferences = navmPkg.Raw
        };
        WritingBundleMasterAccessor.SetSeparatedMasterPackage(navmBundle, navmPkg);
        byte[] navmBytes;
        using (var ms = new MemoryStream())
        {
            using (var writer = new MutagenWriter(ms, navmBundle, dispose: false))
            {
                navmRecord.WriteToBinary(writer);
            }
            navmBytes = ms.ToArray();
        }

        var navmSlice = new RawRecordValidationSlice(TargetEsp, navmBytes, GameRelease.Fallout4, navmPkg);
        adapter.TryMaterializeRecordFromSlice("NAVM", navmSlice, out var materializedNavm, throwOnUnknown: true)
            .ShouldBeTrue();
        materializedNavm.ShouldBeAssignableTo<INavigationMeshGetter>();
        materializedNavm.FormKey.ShouldBe(navmKey);
        materializedNavm.IsDeleted.ShouldBeTrue();

        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_fo4_splice_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var masterPath = Path.Combine(tempDir, Fallout4Esm.FileName);
            var targetPath = Path.Combine(tempDir, TargetEsp.FileName);
            var patchedPath = Path.Combine(tempDir, "TargetPatch_Cleaned.esp");

            var masterMod = new Fallout4Mod(Fallout4Esm, Fallout4Release.Fallout4);
            masterMod.Statics.AddNew(StaticBaseKey).EditorID = "Fo4SplicedStatic";
            var cellKey = new FormKey(Fallout4Esm, 0x000900);
            var refKey = new FormKey(Fallout4Esm, 0x000901);

            var masterRef = new PlacedObject(refKey, Fallout4Release.Fallout4)
            {
                IsCompressed = true,
                Scale = 1.5f,
                Position = new P3Float(33f, 44f, 555f),
                Rotation = new P3Float(0f, 0f, 0.25f),
                TeleportDestination = new TeleportDestination
                {
                    Door = new FormLink<IPlacedObjectGetter>(TeleportDoorKey)
                }
            };
            masterRef.Base.FormKey = StaticBaseKey;

            var masterCell = new Cell(cellKey, Fallout4Release.Fallout4);
            masterCell.Temporary.Add(masterRef);
            var masterSub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
            masterSub.Cells.Add(masterCell);
            var masterBlock = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
            masterBlock.SubBlocks.Add(masterSub);
            masterMod.Cells.Records.Add(masterBlock);
            masterMod.WriteToBinary(masterPath);

            var targetMod = new Fallout4Mod(TargetEsp, Fallout4Release.Fallout4);
            var targetCell = new Cell(cellKey, Fallout4Release.Fallout4);
            var deletedRef = new PlacedObject(refKey, Fallout4Release.Fallout4) { IsDeleted = true };
            targetCell.Temporary.Add(deletedRef);
            var targetSub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
            targetSub.Cells.Add(targetCell);
            var targetBlock = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
            targetBlock.SubBlocks.Add(targetSub);
            targetMod.Cells.Records.Add(targetBlock);
            targetMod.WriteToBinary(targetPath);

            using var masterOverlay = adapter.OpenMasterOverlay(new ModPath(Fallout4Esm, masterPath));
            using var targetOverlay = adapter.OpenMasterOverlay(new ModPath(TargetEsp, targetPath));
            var linkCache = adapter.CreateLinkCache(masterOverlay);

            var masterPlaced = adapter.EnumerateTopLevelGroupRecords(masterOverlay, "CELL")
                .OfType<IPlacedObjectGetter>()
                .Single(r => r.FormKey == refKey);
            var targetDeleted = adapter.EnumerateTopLevelGroupRecords(targetOverlay, "CELL")
                .OfType<IPlacedObjectGetter>()
                .Single(r => r.FormKey == refKey);

            var targetPackage = SeparatedMasterPackage.Factory(
                GameRelease.Fallout4,
                new ModPath(TargetEsp, targetPath),
                masterFlagLookup: null);

            var context = new UdrRepairContext(
                TargetModKey: TargetEsp,
                TargetMasterReferences: targetPackage,
                IsTargetLocalized: false,
                IsDeletedRecordPersistent: false,
                PassNumber: 1);

            var outcome = adapter.TryRepairUdr(targetDeleted, masterPlaced, linkCache, context, out var repairedBytes);
            outcome.Status.ShouldBe(UdrRepairStatus.Repaired);

            var ct = TestContext.Current.CancellationToken;
            var frameIndex = scanner.ScanFile(targetPath, TargetEsp.ToPluginKey(), TargetGame.Fallout4, ct);
            frameIndex.TryGetRecord(Fallout4Esm.ToPluginKey(), refKey.ID, out var framedRef).ShouldBeTrue();

            using (var sourceStream = File.OpenRead(targetPath))
            using (var destStream = File.Create(patchedPath))
            {
                var plan = patcher.BuildPlan(
                    sourceStream,
                    frameIndex,
                    new SurgicalPatchRequest
                    {
                        ReplacedRecords = new Dictionary<int, ReadOnlyMemory<byte>> { [framedRef.Index] = repairedBytes },
                        FinalizeHeaders = true
                    },
                    ct);
                plan.HasEffectiveChanges.ShouldBeTrue();
                await patcher.ApplyPlanAsync(sourceStream, destStream, plan, ct);
            }

            using var patchedOverlay = Fallout4Mod.CreateFromBinaryOverlay(new ModPath(TargetEsp, patchedPath), Fallout4Release.Fallout4);
            var overlayRef = adapter.EnumerateTopLevelGroupRecords(patchedOverlay, "CELL")
                .OfType<IPlacedObjectGetter>()
                .Single(r => r.FormKey == refKey);

            overlayRef.IsDeleted.ShouldBeFalse();
            overlayRef.IsCompressed.ShouldBeFalse();
            ((uint)overlayRef.MajorRecordFlagsRaw & UdrConstants.InitiallyDisabledFlag).ShouldNotBe(0u);
            overlayRef.Position.Z.ShouldBe(UdrConstants.DefaultTemporaryUdrZ);
            overlayRef.TeleportDestination.ShouldBeNull();
            overlayRef.EnableParent.ShouldNotBeNull();
            overlayRef.EnableParent.Reference.FormKey.ShouldBe(new FormKey(Fallout4Esm, UdrConstants.PlayerRefFormId));
            overlayRef.EnableParent.Flags.ShouldBe(EnableParent.Flag.SetEnableStateToOppositeOfParent);
            overlayRef.Scale.ShouldBe(1.5f);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static (float Z, IEnableParentGetter? EnableParent) ExtractPositionZAndEnableParent(IMajorRecordGetter record)
        => record switch
        {
            IPlacedObjectGetter obj => (obj.Position.Z, obj.EnableParent),
            IPlacedNpcGetter npc => (npc.Position.Z, npc.EnableParent),
            IAPlacedTrapGetter trap => (trap.Position.Z, trap.EnableParent),
            _ => throw new InvalidOperationException($"Unexpected FO4 placed record type: {record.GetType().FullName}")
        };

    private static (IMajorRecordGetter Deleted, IMajorRecordGetter Master) CreateFallout4PlacedPair(
        string signature,
        FormKey formKey,
        bool isPersistent,
        float initialZ)
    {
        var flags = isPersistent ? unchecked((int)UdrConstants.PersistentFlag) : 0;
        var pos = new P3Float(1f, 2f, initialZ);

        switch (signature)
        {
            case "REFR":
            {
                var del = new PlacedObject(formKey, Fallout4Release.Fallout4) { IsDeleted = true };
                var mst = new PlacedObject(formKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = flags, Position = pos };
                mst.Base.FormKey = StaticBaseKey;
                return (del, mst);
            }
            case "ACHR":
            {
                var del = new PlacedNpc(formKey, Fallout4Release.Fallout4) { IsDeleted = true };
                var mst = new PlacedNpc(formKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = flags, Position = pos };
                mst.Base.FormKey = NpcBaseKey;
                return (del, mst);
            }
            case "PGRE":
            {
                var del = new PlacedTrap(formKey, Fallout4Release.Fallout4) { IsDeleted = true };
                var mst = new PlacedTrap(formKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = flags, Position = pos };
                mst.Projectile.FormKey = ProjectileBaseKey;
                return (del, mst);
            }
            case "PMIS":
            {
                var del = new PlacedMissile(formKey, Fallout4Release.Fallout4) { IsDeleted = true };
                var mst = new PlacedMissile(formKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = flags, Position = pos };
                mst.Projectile.FormKey = ProjectileBaseKey;
                return (del, mst);
            }
            case "PARW":
            {
                var del = new PlacedArrow(formKey, Fallout4Release.Fallout4) { IsDeleted = true };
                var mst = new PlacedArrow(formKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = flags, Position = pos };
                mst.Projectile.FormKey = ProjectileBaseKey;
                return (del, mst);
            }
            case "PBAR":
            {
                var del = new PlacedBarrier(formKey, Fallout4Release.Fallout4) { IsDeleted = true };
                var mst = new PlacedBarrier(formKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = flags, Position = pos };
                mst.Projectile.FormKey = ProjectileBaseKey;
                return (del, mst);
            }
            case "PBEA":
            {
                var del = new PlacedBeam(formKey, Fallout4Release.Fallout4) { IsDeleted = true };
                var mst = new PlacedBeam(formKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = flags, Position = pos };
                mst.Projectile.FormKey = ProjectileBaseKey;
                return (del, mst);
            }
            case "PCON":
            {
                var del = new PlacedCone(formKey, Fallout4Release.Fallout4) { IsDeleted = true };
                var mst = new PlacedCone(formKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = flags, Position = pos };
                mst.Projectile.FormKey = ProjectileBaseKey;
                return (del, mst);
            }
            case "PFLA":
            {
                var del = new PlacedFlame(formKey, Fallout4Release.Fallout4) { IsDeleted = true };
                var mst = new PlacedFlame(formKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = flags, Position = pos };
                mst.Projectile.FormKey = ProjectileBaseKey;
                return (del, mst);
            }
            case "PHZD":
            {
                var del = new PlacedHazard(formKey, Fallout4Release.Fallout4) { IsDeleted = true };
                var mst = new PlacedHazard(formKey, Fallout4Release.Fallout4) { MajorRecordFlagsRaw = flags, Position = pos };
                mst.Hazard.FormKey = HazardBaseKey;
                return (del, mst);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(signature), signature, "Unsupported Fallout 4 placed-ref signature.");
        }
    }

    private static RawRecordValidationSlice BuildUnknownSubrecordSlice(
        ModKey sourceMod,
        IReadOnlySeparatedMasterPackage masterPackage,
        FormKey refKey,
        uint baseFormIdRaw,
        string unknownSig)
    {
        using var subStream = new MemoryStream();
        WriteSubrecord(subStream, "NAME", BitConverter.GetBytes(baseFormIdRaw));
        WriteSubrecord(subStream, unknownSig, [0x01, 0x02, 0x03, 0x04]);
        var payload = subStream.ToArray();

        var rawRecord = new byte[24 + payload.Length];
        Encoding.ASCII.GetBytes("REFR").CopyTo(rawRecord, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(rawRecord.AsSpan(4, 4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(rawRecord.AsSpan(12, 4), masterPackage.GetFormID(refKey).Raw);
        BinaryPrimitives.WriteUInt16LittleEndian(rawRecord.AsSpan(20, 2), 131);
        payload.CopyTo(rawRecord, 24);

        return new RawRecordValidationSlice(
            sourceMod,
            rawRecord,
            GameRelease.Fallout4,
            masterPackage,
            SliceRole: ValidationSliceRole.OriginatingMaster);
    }

    private static void WriteSubrecord(Stream stream, string signature, ReadOnlySpan<byte> content)
    {
        stream.Write(Encoding.ASCII.GetBytes(signature));
        Span<byte> lenBuf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(lenBuf, (ushort)content.Length);
        stream.Write(lenBuf);
        stream.Write(content);
    }
}
