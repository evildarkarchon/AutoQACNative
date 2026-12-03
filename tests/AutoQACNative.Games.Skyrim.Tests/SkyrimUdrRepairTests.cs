using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Adapters.Udr;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Skyrim;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Headers;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Exceptions;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.Games.Skyrim.Tests;

public sealed class SkyrimUdrRepairTests
{
    private static readonly ModKey SkyrimEsm = ModKey.FromNameAndExtension("Skyrim.esm");
    private static readonly ModKey MidMasterEsm = ModKey.FromNameAndExtension("MidMaster.esm");
    private static readonly ModKey TransitiveOnlyEsm = ModKey.FromNameAndExtension("TransitiveOnly.esm");
    private static readonly ModKey TargetEsp = ModKey.FromNameAndExtension("TargetPatch.esp");

    private static readonly FormKey StaticBaseKey = new(SkyrimEsm, 0x000801);
    private static readonly FormKey NpcBaseKey = new(SkyrimEsm, 0x000802);
    private static readonly FormKey ProjectileBaseKey = new(SkyrimEsm, 0x000803);
    private static readonly FormKey HazardBaseKey = new(SkyrimEsm, 0x000804);
    private static readonly FormKey LinkedRefKey = new(SkyrimEsm, 0x000810);
    private static readonly FormKey PriorEnableParentKey = new(SkyrimEsm, 0x000811);
    private static readonly FormKey TeleportDoorKey = new(SkyrimEsm, 0x000812);
    private static readonly FormKey OwnerFactionKey = new(SkyrimEsm, 0x000813);

    private static IGameCleaningAdapter CreateAdapter()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IGameAdapterRegistry>().GetAdapter(TargetGame.SkyrimSE);
    }

    private static (SkyrimMod MasterMod, ILinkCache LinkCache, IReadOnlySeparatedMasterPackage TargetPackage) CreateSkyrimTestFixture(
        params ModKey[] targetMasters)
    {
        var masterMod = new SkyrimMod(SkyrimEsm, SkyrimRelease.SkyrimSE);
        masterMod.Statics.AddNew(StaticBaseKey).EditorID = "TestStatic";
        masterMod.Npcs.AddNew(NpcBaseKey).EditorID = "TestNpc";
        masterMod.Projectiles.AddNew(ProjectileBaseKey).EditorID = "TestProj";
        masterMod.Hazards.AddNew(HazardBaseKey).EditorID = "TestHazard";
        masterMod.Factions.AddNew(OwnerFactionKey).EditorID = "TestFaction";

        var linkCache = masterMod.ToImmutableLinkCache();
        var effectiveMasters = targetMasters.Length == 0 ? [SkyrimEsm] : targetMasters;
        var collection = new MasterReferenceCollection(
            TargetEsp,
            effectiveMasters.Select(static m => (IMasterReferenceGetter)new MasterReference { Master = m }));
        var targetPackage = SeparatedMasterPackage.Factory(
            GameRelease.SkyrimSE,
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
        var (_, linkCache, targetPackage) = CreateSkyrimTestFixture(SkyrimEsm, MidMasterEsm);

        var refKey = new FormKey(SkyrimEsm, 0x001001);
        var deletedRef = new PlacedObject(refKey, SkyrimRelease.SkyrimSE)
        {
            IsDeleted = true
        };

        var masterRef = new PlacedObject(refKey, SkyrimRelease.SkyrimSE)
        {
            IsCompressed = true,
            Scale = 1.35f,
            Placement = new Placement
            {
                Position = new P3Float(125.5f, -400.25f, 512.0f),
                Rotation = new P3Float(0.1f, 0.2f, 0.3f)
            },
            EnableParent = new EnableParent
            {
                Reference = new FormLink<IPlacedGetter>(PriorEnableParentKey),
                Flags = EnableParent.Flag.PopIn
            },
            TeleportDestination = new TeleportDestination
            {
                Door = new FormLink<IPlacedObjectGetter>(TeleportDoorKey),
                Position = new P3Float(1f, 2f, 3f),
                Rotation = new P3Float(0f, 0f, 0f)
            }
        };
        masterRef.Base.FormKey = StaticBaseKey;
        masterRef.Owner.FormKey = OwnerFactionKey;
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

        // Parse back via Mutagen binary reader with ThrowOnUnknown=true
        var constants = GameConstants.Get(GameRelease.SkyrimSE);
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

        repaired.Placement.ShouldNotBeNull();
        repaired.Placement.Position.X.ShouldBe(125.5f);
        repaired.Placement.Position.Y.ShouldBe(-400.25f);
        repaired.Placement.Position.Z.ShouldBe(UdrConstants.DefaultTemporaryUdrZ);
        repaired.Placement.Rotation.ShouldBe(new P3Float(0.1f, 0.2f, 0.3f));

        repaired.TeleportDestination.ShouldBeNull();
        repaired.EnableParent.ShouldNotBeNull();
        repaired.EnableParent.Reference.FormKey.ShouldBe(new FormKey(SkyrimEsm, UdrConstants.PlayerRefFormId));
        repaired.EnableParent.Flags.ShouldBe(EnableParent.Flag.SetEnableStateToOppositeOfParent);

        // Other subrecords preserved untouched!
        repaired.Base.FormKey.ShouldBe(StaticBaseKey);
        repaired.Scale.ShouldBe(1.35f);
        repaired.Owner.FormKey.ShouldBe(OwnerFactionKey);
        repaired.LinkedReferences.Count.ShouldBe(1);
        repaired.LinkedReferences[0].Reference.FormKey.ShouldBe(LinkedRefKey);
    }

    [Fact]
    public void TryRepairUdr_PersistentPlacedObject_PreservesMasterZCoordinateAndPersistentFlag()
    {
        var adapter = CreateAdapter();
        var (_, linkCache, targetPackage) = CreateSkyrimTestFixture(SkyrimEsm);

        var refKey = new FormKey(SkyrimEsm, 0x001002);
        var deletedRef = new PlacedObject(refKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };

        var masterRef = new PlacedObject(refKey, SkyrimRelease.SkyrimSE)
        {
            MajorRecordFlagsRaw = unchecked((int)UdrConstants.PersistentFlag),
            Placement = new Placement
            {
                Position = new P3Float(50f, 60f, 777.5f),
                Rotation = new P3Float(0f, 0f, 1.5f)
            },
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
        var constants = GameConstants.Get(GameRelease.SkyrimSE);
        var parseMeta = new ParsingMeta(constants, TargetEsp, targetPackage) { ThrowOnUnknown = true };
        using var stream = new MutagenMemoryReadStream(bytes.ToArray(), parseMeta);
        var repaired = PlacedObject.CreateFromBinary(new MutagenFrame(stream));

        repaired.IsDeleted.ShouldBeFalse();
        ((uint)repaired.MajorRecordFlagsRaw & UdrConstants.InitiallyDisabledFlag).ShouldNotBe(0u);
        ((uint)repaired.MajorRecordFlagsRaw & UdrConstants.PersistentFlag).ShouldNotBe(0u);
        repaired.Placement.ShouldNotBeNull();
        repaired.Placement.Position.Z.ShouldBe(777.5f); // Persistent Z MUST be preserved!
        repaired.TeleportDestination.ShouldBeNull();
        repaired.EnableParent.ShouldNotBeNull();
        repaired.EnableParent.Reference.FormKey.ShouldBe(new FormKey(SkyrimEsm, UdrConstants.PlayerRefFormId));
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
    public void TryRepairUdr_RepairsAllTenSkyrimPlacedReferenceSignatures_TemporaryAndPersistent(string signature)
    {
        var adapter = CreateAdapter();
        var (_, linkCache, targetPackage) = CreateSkyrimTestFixture(SkyrimEsm);
        var constants = GameConstants.Get(GameRelease.SkyrimSE);

        foreach (var isPersistent in new[] { false, true })
        {
            var refKey = new FormKey(SkyrimEsm, isPersistent ? 0x002100u : 0x002000u);
            var (deleted, master) = CreateSkyrimPlacedPair(signature, refKey, isPersistent, initialZ: 420.0f);

            var context = new UdrRepairContext(
                TargetModKey: TargetEsp,
                TargetMasterReferences: targetPackage,
                IsTargetLocalized: false,
                IsDeletedRecordPersistent: isPersistent,
                PassNumber: 1);

            var outcome = adapter.TryRepairUdr(deleted, master, linkCache, context, out var bytes);

            outcome.Status.ShouldBe(UdrRepairStatus.Repaired, $"Expected Repaired for {signature} (persistent={isPersistent}): {outcome.Warning?.Message}");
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
                GameRelease.SkyrimSE,
                targetPackage);
            adapter.TryMaterializeRecordFromSlice(signature, slice, out var parsed, throwOnUnknown: true).ShouldBeTrue();
            var placed = parsed.ShouldBeAssignableTo<IPlacedGetter>();
            placed.IsDeleted.ShouldBeFalse();
            placed.Placement.ShouldNotBeNull();
            placed.Placement.Position.Z.ShouldBe(isPersistent ? 420.0f : UdrConstants.DefaultTemporaryUdrZ);
            placed.EnableParent.ShouldNotBeNull();
            placed.EnableParent.Reference.FormKey.ShouldBe(new FormKey(SkyrimEsm, UdrConstants.PlayerRefFormId));
            placed.EnableParent.Flags.ShouldBe(EnableParent.Flag.SetEnableStateToOppositeOfParent);
        }
    }

    [Fact]
    public void TryRepairUdr_LocalizedMapMarkerGuard_SkipsOnlyWhenTargetLocalizedAndNameNonNull()
    {
        var adapter = CreateAdapter();
        var (_, linkCache, targetPackage) = CreateSkyrimTestFixture(SkyrimEsm);
        var refKey = new FormKey(SkyrimEsm, 0x003001);
        var deletedRef = new PlacedObject(refKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };

        var masterWithNamedMarker = new PlacedObject(refKey, SkyrimRelease.SkyrimSE)
        {
            MapMarker = new MapMarker { Name = "Whiterun" }
        };
        masterWithNamedMarker.Base.FormKey = StaticBaseKey;

        // 1. Localized target + MapMarker.Name != null => SkippedWithWarning (LocalizedMapMarkerSkipped)
        var localizedCtx = new UdrRepairContext(TargetEsp, targetPackage, IsTargetLocalized: true, IsDeletedRecordPersistent: false);
        var skippedOutcome = adapter.TryRepairUdr(deletedRef, masterWithNamedMarker, linkCache, localizedCtx, out var skippedBytes);
        skippedOutcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        skippedBytes.IsEmpty.ShouldBeTrue();
        skippedOutcome.Warning.ShouldNotBeNull();
        skippedOutcome.Warning.Category.ShouldBe(CleaningWarningCategory.LocalizedMapMarkerSkipped);

        // 2. Localized target + MapMarker != null with Name == null => Repaired safely!
        var masterWithUnnamedMarker = new PlacedObject(refKey, SkyrimRelease.SkyrimSE)
        {
            MapMarker = new MapMarker { Name = null }
        };
        masterWithUnnamedMarker.Base.FormKey = StaticBaseKey;
        var unnamedOutcome = adapter.TryRepairUdr(deletedRef, masterWithUnnamedMarker, linkCache, localizedCtx, out var unnamedBytes);
        unnamedOutcome.Status.ShouldBe(UdrRepairStatus.Repaired);
        unnamedBytes.IsEmpty.ShouldBeFalse();

        // 3. Non-localized target + MapMarker.Name != null => Repaired safely!
        var nonLocalizedCtx = new UdrRepairContext(TargetEsp, targetPackage, IsTargetLocalized: false, IsDeletedRecordPersistent: false);
        var nonLocOutcome = adapter.TryRepairUdr(deletedRef, masterWithNamedMarker, linkCache, nonLocalizedCtx, out var nonLocBytes);
        nonLocOutcome.Status.ShouldBe(UdrRepairStatus.Repaired);
        nonLocBytes.IsEmpty.ShouldBeFalse();
    }

    [Fact]
    public void TryRepairUdr_Guards_RejectUnknownSubrecordUnmappableFormKeyDanglingBaseInjectedAndNavm()
    {
        var adapter = CreateAdapter();
        var (_, linkCache, targetPackage) = CreateSkyrimTestFixture(SkyrimEsm);
        var baseCtx = new UdrRepairContext(TargetEsp, targetPackage, IsTargetLocalized: false, IsDeletedRecordPersistent: false);

        // 1. Deleted NAVM => SkippedWithWarning(DeletedNavmesh), record untouched
        var deletedNavm = new NavigationMesh(new FormKey(SkyrimEsm, 0x004001), SkyrimRelease.SkyrimSE) { IsDeleted = true };
        var navmOutcome = adapter.TryRepairUdr(deletedNavm, null, linkCache, baseCtx, out var navmBytes);
        navmOutcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        navmBytes.IsEmpty.ShouldBeTrue();
        navmOutcome.Warning.ShouldNotBeNull();
        navmOutcome.Warning.Category.ShouldBe(CleaningWarningCategory.DeletedNavmesh);
        deletedNavm.IsDeleted.ShouldBeTrue();

        // 2. Injected / target-originating deleted ref => SkippedWithWarning(UnundeletableUdr)
        var injectedRef = new PlacedObject(new FormKey(TargetEsp, 0x004002), SkyrimRelease.SkyrimSE) { IsDeleted = true };
        var injectedOutcome = adapter.TryRepairUdr(injectedRef, null, linkCache, baseCtx, out var injectedBytes);
        injectedOutcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        injectedBytes.IsEmpty.ShouldBeTrue();
        injectedOutcome.Warning!.Category.ShouldBe(CleaningWarningCategory.UnundeletableUdr);

        // 3. Dangling Base FormKey not in scopedLinkCache => SkippedWithWarning(UnundeletableUdr)
        var danglingKey = new FormKey(SkyrimEsm, 0x004003);
        var deletedDangling = new PlacedObject(danglingKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
        var masterDangling = new PlacedObject(danglingKey, SkyrimRelease.SkyrimSE);
        masterDangling.Base.FormKey = new FormKey(SkyrimEsm, 0x00FFFF); // Not in MasterMod!
        var danglingOutcome = adapter.TryRepairUdr(deletedDangling, masterDangling, linkCache, baseCtx, out var danglingBytes);
        danglingOutcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        danglingBytes.IsEmpty.ShouldBeTrue();
        danglingOutcome.Warning!.Category.ShouldBe(CleaningWarningCategory.UnundeletableUdr);

        // 4. Unmappable transitive FormKey => SkippedWithWarning(UnundeletableUdr)
        var transitiveKey = new FormKey(SkyrimEsm, 0x004004);
        var deletedTrans = new PlacedObject(transitiveKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
        var masterTrans = new PlacedObject(transitiveKey, SkyrimRelease.SkyrimSE);
        masterTrans.Base.FormKey = StaticBaseKey;
        masterTrans.EncounterZone.FormKey = new FormKey(TransitiveOnlyEsm, 0x000900);
        var transOutcome = adapter.TryRepairUdr(deletedTrans, masterTrans, linkCache, baseCtx, out var transBytes);
        transOutcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        transBytes.IsEmpty.ShouldBeTrue();
        transOutcome.Warning!.Category.ShouldBe(CleaningWarningCategory.UnundeletableUdr);

        // 5. Unknown subrecord in winning Master slice => SkippedWithWarning(UnknownSubrecordPreserved)
        var unknownKey = new FormKey(SkyrimEsm, 0x004005);
        var deletedUnknown = new PlacedObject(unknownKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
        var masterUnknown = new PlacedObject(unknownKey, SkyrimRelease.SkyrimSE);
        masterUnknown.Base.FormKey = StaticBaseKey;
        var skyrimOnlyPackage = SeparatedMasterPackage.Factory(
            GameRelease.SkyrimSE,
            SkyrimEsm,
            MasterStyle.Full,
            new MasterReferenceCollection(SkyrimEsm),
            masterFlagLookup: null);
        var unknownSlice = BuildUnknownSubrecordSlice(SkyrimEsm, skyrimOnlyPackage, unknownKey, StaticBaseKey.ID, "QXYZ");
        var unknownCtx = baseCtx with { WinningMasterValidationSlice = unknownSlice };
        var unknownOutcome = adapter.TryRepairUdr(deletedUnknown, masterUnknown, linkCache, unknownCtx, out var unknownBytes);
        unknownOutcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        unknownBytes.IsEmpty.ShouldBeTrue();
        unknownOutcome.Warning!.Category.ShouldBe(CleaningWarningCategory.UnknownSubrecordPreserved);

        // 6. Non-QAC signature (deleted Weapon) => NotApplicable
        var deletedWeap = new Weapon(new FormKey(SkyrimEsm, 0x004006), SkyrimRelease.SkyrimSE) { IsDeleted = true };
        var masterWeap = new Weapon(new FormKey(SkyrimEsm, 0x004006), SkyrimRelease.SkyrimSE);
        var weapOutcome = adapter.TryRepairUdr(deletedWeap, masterWeap, linkCache, baseCtx, out var weapBytes);
        weapOutcome.Status.ShouldBe(UdrRepairStatus.NotApplicable);
        weapBytes.IsEmpty.ShouldBeTrue();
        weapOutcome.Warning.ShouldBeNull();

        // 7. Non-deleted record => NotApplicable
        var liveRef = new PlacedObject(new FormKey(SkyrimEsm, 0x004007), SkyrimRelease.SkyrimSE) { IsDeleted = false };
        var liveOutcome = adapter.TryRepairUdr(liveRef, liveRef, linkCache, baseCtx, out var liveBytes);
        liveOutcome.Status.ShouldBe(UdrRepairStatus.NotApplicable);
        liveBytes.IsEmpty.ShouldBeTrue();
        liveOutcome.Warning.ShouldBeNull();

        // 8. Deleted or PartialForm winning Master => SkippedWithWarning(UnundeletableUdr)
        var deletedMasterRef = new PlacedObject(new FormKey(SkyrimEsm, 0x004008), SkyrimRelease.SkyrimSE) { IsDeleted = true };
        var delMasterOutcome = adapter.TryRepairUdr(deletedMasterRef, deletedMasterRef, linkCache, baseCtx, out var delMasterBytes);
        delMasterOutcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        delMasterBytes.IsEmpty.ShouldBeTrue();
        delMasterOutcome.Warning!.Category.ShouldBe(CleaningWarningCategory.UnundeletableUdr);

        var partialMasterRef = new PlacedObject(new FormKey(SkyrimEsm, 0x004009), SkyrimRelease.SkyrimSE)
        {
            MajorRecordFlagsRaw = unchecked((int)UdrConstants.PartialFormFlag)
        };
        var deletedForPartial = new PlacedObject(new FormKey(SkyrimEsm, 0x004009), SkyrimRelease.SkyrimSE) { IsDeleted = true };
        var partialOutcome = adapter.TryRepairUdr(deletedForPartial, partialMasterRef, linkCache, baseCtx, out var partialBytes);
        partialOutcome.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        partialBytes.IsEmpty.ShouldBeTrue();
        partialOutcome.Warning!.Category.ShouldBe(CleaningWarningCategory.UnundeletableUdr);

        // 9. Context-less TryRepairUdr overload throws NotSupportedException
        Should.Throw<NotSupportedException>(() => adapter.TryRepairUdr(deletedUnknown, masterUnknown, linkCache, out _));
    }

    [Fact]
    public void TryRepairUdr_TemporaryPlacedObjectWithoutPlacement_RepairsWithoutFabricatingPlacement()
    {
        var adapter = CreateAdapter();
        var (_, linkCache, targetPackage) = CreateSkyrimTestFixture(SkyrimEsm);

        var refKey = new FormKey(SkyrimEsm, 0x004050);
        var deletedRef = new PlacedObject(refKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
        var masterRef = new PlacedObject(refKey, SkyrimRelease.SkyrimSE) { Placement = null };
        masterRef.Base.FormKey = StaticBaseKey;

        var ctx = new UdrRepairContext(TargetEsp, targetPackage, IsTargetLocalized: false, IsDeletedRecordPersistent: false);
        var outcome = adapter.TryRepairUdr(deletedRef, masterRef, linkCache, ctx, out var bytes);

        outcome.Status.ShouldBe(UdrRepairStatus.Repaired);
        outcome.Warning.ShouldBeNull();

        var slice = new RawRecordValidationSlice(TargetEsp, bytes, GameRelease.SkyrimSE, targetPackage);
        adapter.TryMaterializeRecordFromSlice("REFR", slice, out var parsed, throwOnUnknown: true).ShouldBeTrue();
        var repaired = parsed.ShouldBeAssignableTo<IPlacedObjectGetter>();
        repaired.IsDeleted.ShouldBeFalse();
        ((uint)repaired.MajorRecordFlagsRaw & UdrConstants.InitiallyDisabledFlag).ShouldNotBe(0u);
        repaired.Placement.ShouldBeNull();
        repaired.EnableParent.ShouldNotBeNull();
        repaired.EnableParent.Reference.FormKey.ShouldBe(new FormKey(SkyrimEsm, UdrConstants.PlayerRefFormId));
        repaired.EnableParent.Flags.ShouldBe(EnableParent.Flag.SetEnableStateToOppositeOfParent);
    }

    [Fact]
    public void TryRepairUdr_CorruptWinningMasterOverlayParseException_ReturnsSkippedWithWarningInsteadOfThrowing()
    {
        var adapter = CreateAdapter();
        var (_, linkCache, targetPackage) = CreateSkyrimTestFixture(SkyrimEsm);
        var refKey = new FormKey(SkyrimEsm, 0x004099);
        var deletedRef = new PlacedObject(refKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };

        // Case A: Lazy winning Master overlay throws MalformedDataException when Base is accessed (even when WinningMasterValidationSlice is null)
        var registration = ((IMajorRecordGetter)deletedRef).Registration;
        var corruptBaseMaster = Substitute.For<IPlacedObjectGetter>();
        corruptBaseMaster.FormKey.Returns(refKey);
        corruptBaseMaster.IsDeleted.Returns(false);
        corruptBaseMaster.MajorRecordFlagsRaw.Returns(0);
        corruptBaseMaster.Registration.Returns(registration);
        corruptBaseMaster.Base.Returns(_ => throw new MalformedDataException("Corrupt NAME subrecord length"));

        var ctxNoSlice = new UdrRepairContext(TargetEsp, targetPackage, IsTargetLocalized: false, IsDeletedRecordPersistent: false, PassNumber: 1);
        var outcomeA = adapter.TryRepairUdr(deletedRef, corruptBaseMaster, linkCache, ctxNoSlice, out var bytesA);
        outcomeA.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        bytesA.IsEmpty.ShouldBeTrue();
        outcomeA.Warning.ShouldNotBeNull();
        outcomeA.Warning.Category.ShouldBe(CleaningWarningCategory.RecordParseSkipped);
        outcomeA.Warning.Message.ShouldContain("004099");

        // Case B: Lazy winning Master overlay throws SubrecordException during MapMarker/DeepCopy (even when Base succeeds)
        var corruptDeepCopyMaster = Substitute.For<IPlacedObjectGetter>();
        corruptDeepCopyMaster.FormKey.Returns(refKey);
        corruptDeepCopyMaster.IsDeleted.Returns(false);
        corruptDeepCopyMaster.MajorRecordFlagsRaw.Returns(0);
        corruptDeepCopyMaster.Registration.Returns(registration);
        corruptDeepCopyMaster.Base.Returns(new FormLinkNullable<IPlaceableObjectGetter>(StaticBaseKey));
        corruptDeepCopyMaster.MapMarker.Returns(_ => throw new SubrecordException(
            new RecordType("XMRK"),
            refKey,
            typeof(PlacedObject),
            SkyrimEsm,
            null,
            "Truncated XMRK subrecord"));

        var outcomeB = adapter.TryRepairUdr(deletedRef, corruptDeepCopyMaster, linkCache, ctxNoSlice with { IsTargetLocalized = true }, out var bytesB);
        outcomeB.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        bytesB.IsEmpty.ShouldBeTrue();
        outcomeB.Warning.ShouldNotBeNull();
        outcomeB.Warning.Category.ShouldBe(CleaningWarningCategory.RecordParseSkipped);

        // Case C: Pre-validation of WinningMasterValidationSlice runs BEFORE lazy Master overlay properties are touched!
        var skyrimOnlyPackage = SeparatedMasterPackage.Factory(
            GameRelease.SkyrimSE,
            SkyrimEsm,
            MasterStyle.Full,
            new MasterReferenceCollection(SkyrimEsm),
            masterFlagLookup: null);
        var unknownSlice = BuildUnknownSubrecordSlice(SkyrimEsm, skyrimOnlyPackage, refKey, StaticBaseKey.ID, "QXYZ");
        var outcomeC = adapter.TryRepairUdr(
            deletedRef,
            corruptBaseMaster,
            linkCache,
            ctxNoSlice with { WinningMasterValidationSlice = unknownSlice },
            out var bytesC);
        outcomeC.Status.ShouldBe(UdrRepairStatus.SkippedWithWarning);
        bytesC.IsEmpty.ShouldBeTrue();
        outcomeC.Warning.ShouldNotBeNull();
        outcomeC.Warning.Category.ShouldBe(CleaningWarningCategory.UnknownSubrecordPreserved);
    }

    [Fact]
    public void AdapterMetadataAndOverlayEnumeration_ResolvesPolymorphicTypesAndWalksCellChildren()
    {
        var adapter = CreateAdapter();

        adapter.IsUdrEligibleSignature("REFR").ShouldBeTrue();
        adapter.IsUdrEligibleSignature("PHZD").ShouldBeTrue();
        adapter.IsUdrEligibleSignature("NAVM").ShouldBeFalse();
        adapter.UsesEditorIdChaining("GMST").ShouldBeTrue();
        adapter.UsesEditorIdChaining("DFOB").ShouldBeFalse();

        // Polymorphic GMST MUST resolve to base IGameSettingGetter, not a leaf subclass!
        adapter.TryGetMajorRecordGetterType("GMST", out var gmstType).ShouldBeTrue();
        gmstType.ShouldBe(typeof(IGameSettingGetter));
        adapter.TryGetMajorRecordGetterType("NAVM", out var navmType).ShouldBeTrue();
        navmType.ShouldBe(typeof(INavigationMeshGetter));

        // Direct orthogonal deleted NAVM reporting via adapter
        var navmIdentity = new FormKey(SkyrimEsm, 0x007777).ToRecordIdentity("NAVM", "BrokenNav");
        adapter.TryReportDeletedNavmesh(navmIdentity, isDeleted: true, passNumber: 1, out var navmFinding, out var navmWarning)
            .ShouldBeTrue();
        navmFinding!.Category.ShouldBe(CleaningFindingCategory.DeletedNavmesh);
        navmFinding.Action.ShouldBe(CleaningFindingAction.Reported);
        navmWarning!.Category.ShouldBe(CleaningWarningCategory.DeletedNavmesh);
        adapter.TryReportDeletedNavmesh(navmIdentity, isDeleted: false, passNumber: 1, out _, out _)
            .ShouldBeFalse();

        // Direct NAVM binary slice materialization via TryMaterializeRecordFromSlice
        var navmKey = new FormKey(SkyrimEsm, 0x007778);
        var navmRecord = new NavigationMesh(navmKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
        var (_, _, navmPkg) = CreateSkyrimTestFixture(SkyrimEsm);
        var navmBundle = new WritingBundle(GameConstants.Get(GameRelease.SkyrimSE))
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

        var navmSlice = new RawRecordValidationSlice(TargetEsp, navmBytes, GameRelease.SkyrimSE, navmPkg);
        adapter.TryMaterializeRecordFromSlice("NAVM", navmSlice, out var materializedNavm, throwOnUnknown: true)
            .ShouldBeTrue();
        materializedNavm.ShouldBeAssignableTo<INavigationMeshGetter>();
        materializedNavm.FormKey.ShouldBe(navmKey);
        materializedNavm.IsDeleted.ShouldBeTrue();

        // Real Mutagen binary overlay CELL enumeration must walk nested placed refs!
        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_skyrim_udr_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var modPath = Path.Combine(tempDir, "CellWalkTest.esp");
            var mod = new SkyrimMod(ModKey.FromNameAndExtension("CellWalkTest.esp"), SkyrimRelease.SkyrimSE);
            var cell = new Cell(new FormKey(mod.ModKey, 0x000800), SkyrimRelease.SkyrimSE);
            var refr = new PlacedObject(new FormKey(mod.ModKey, 0x000801), SkyrimRelease.SkyrimSE);
            cell.Temporary.Add(refr);
            var subBlock = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
            subBlock.Cells.Add(cell);
            var block = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
            block.SubBlocks.Add(subBlock);
            mod.Cells.Records.Add(block);
            mod.WriteToBinary(modPath);

            using var overlay = adapter.OpenMasterOverlay(new ModPath(mod.ModKey, modPath));
            var cellGroupRecords = adapter.EnumerateTopLevelGroupRecords(overlay, "CELL").ToList();
            cellGroupRecords.Select(static r => r.FormKey).ShouldContain(cell.FormKey);
            cellGroupRecords.Select(static r => r.FormKey).ShouldContain(refr.FormKey);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task TryRepairUdr_SplicedIntoRealPluginViaSurgicalPatcher_ParsesCleanlyViaMutagenOverlay()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        using var provider = services.BuildServiceProvider();

        var adapter = provider.GetRequiredService<IGameAdapterRegistry>().GetAdapter(TargetGame.SkyrimSE);
        var scanner = provider.GetRequiredService<IPluginFrameScanner>();
        var patcher = provider.GetRequiredService<ISurgicalPluginPatcher>();

        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_skyrim_splice_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var masterPath = Path.Combine(tempDir, SkyrimEsm.FileName);
            var targetPath = Path.Combine(tempDir, TargetEsp.FileName);
            var patchedPath = Path.Combine(tempDir, "TargetPatch_Cleaned.esp");

            var masterMod = new SkyrimMod(SkyrimEsm, SkyrimRelease.SkyrimSE);
            masterMod.Statics.AddNew(StaticBaseKey).EditorID = "SplicedStatic";
            var cellKey = new FormKey(SkyrimEsm, 0x000900);
            var refKey = new FormKey(SkyrimEsm, 0x000901);

            var masterRef = new PlacedObject(refKey, SkyrimRelease.SkyrimSE)
            {
                IsCompressed = true,
                Scale = 1.25f,
                Placement = new Placement
                {
                    Position = new P3Float(11f, 22f, 333f),
                    Rotation = new P3Float(0f, 0f, 0.5f)
                },
                TeleportDestination = new TeleportDestination
                {
                    Door = new FormLink<IPlacedObjectGetter>(TeleportDoorKey)
                }
            };
            masterRef.Base.FormKey = StaticBaseKey;

            var masterCell = new Cell(cellKey, SkyrimRelease.SkyrimSE);
            masterCell.Temporary.Add(masterRef);
            var masterSub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
            masterSub.Cells.Add(masterCell);
            var masterBlock = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
            masterBlock.SubBlocks.Add(masterSub);
            masterMod.Cells.Records.Add(masterBlock);
            masterMod.WriteToBinary(masterPath);

            // Target ESP deletes the placed reference
            var targetMod = new SkyrimMod(TargetEsp, SkyrimRelease.SkyrimSE);
            var targetCell = new Cell(cellKey, SkyrimRelease.SkyrimSE);
            var deletedRef = new PlacedObject(refKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
            targetCell.Temporary.Add(deletedRef);
            var targetSub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
            targetSub.Cells.Add(targetCell);
            var targetBlock = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
            targetBlock.SubBlocks.Add(targetSub);
            targetMod.Cells.Records.Add(targetBlock);
            targetMod.WriteToBinary(targetPath);

            using var masterOverlay = adapter.OpenMasterOverlay(new ModPath(SkyrimEsm, masterPath));
            using var targetOverlay = adapter.OpenMasterOverlay(new ModPath(TargetEsp, targetPath));
            var linkCache = adapter.CreateLinkCache(masterOverlay);

            var masterPlaced = adapter.EnumerateTopLevelGroupRecords(masterOverlay, "CELL")
                .OfType<IPlacedObjectGetter>()
                .Single(r => r.FormKey == refKey);
            var targetDeleted = adapter.EnumerateTopLevelGroupRecords(targetOverlay, "CELL")
                .OfType<IPlacedObjectGetter>()
                .Single(r => r.FormKey == refKey);

            var targetPackage = SeparatedMasterPackage.Factory(
                GameRelease.SkyrimSE,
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
            var frameIndex = scanner.ScanFile(targetPath, TargetEsp.ToPluginKey(), TargetGame.SkyrimSE, ct);
            frameIndex.TryGetRecord(SkyrimEsm.ToPluginKey(), refKey.ID, out var framedRef).ShouldBeTrue();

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

            // Re-open the surgically patched ESP via Mutagen binary overlay!
            using var patchedOverlay = SkyrimMod.CreateFromBinaryOverlay(new ModPath(TargetEsp, patchedPath), SkyrimRelease.SkyrimSE);
            var overlayRef = adapter.EnumerateTopLevelGroupRecords(patchedOverlay, "CELL")
                .OfType<IPlacedObjectGetter>()
                .Single(r => r.FormKey == refKey);

            overlayRef.IsDeleted.ShouldBeFalse();
            overlayRef.IsCompressed.ShouldBeFalse();
            ((uint)overlayRef.MajorRecordFlagsRaw & UdrConstants.InitiallyDisabledFlag).ShouldNotBe(0u);
            overlayRef.Placement.ShouldNotBeNull();
            overlayRef.Placement.Position.Z.ShouldBe(UdrConstants.DefaultTemporaryUdrZ);
            overlayRef.TeleportDestination.ShouldBeNull();
            overlayRef.EnableParent.ShouldNotBeNull();
            overlayRef.EnableParent.Reference.FormKey.ShouldBe(new FormKey(SkyrimEsm, UdrConstants.PlayerRefFormId));
            overlayRef.EnableParent.Flags.ShouldBe(EnableParent.Flag.SetEnableStateToOppositeOfParent);
            overlayRef.Scale.ShouldBe(1.25f);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static (IMajorRecordGetter Deleted, IMajorRecordGetter Master) CreateSkyrimPlacedPair(
        string signature,
        FormKey formKey,
        bool isPersistent,
        float initialZ)
    {
        var flags = isPersistent ? unchecked((int)UdrConstants.PersistentFlag) : 0;
        var placement = new Placement
        {
            Position = new P3Float(1f, 2f, initialZ),
            Rotation = new P3Float(0f, 0f, 0f)
        };

        switch (signature)
        {
            case "REFR":
            {
                var del = new PlacedObject(formKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
                var mst = new PlacedObject(formKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = flags, Placement = placement };
                mst.Base.FormKey = StaticBaseKey;
                return (del, mst);
            }
            case "ACHR":
            {
                var del = new PlacedNpc(formKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
                var mst = new PlacedNpc(formKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = flags, Placement = placement };
                mst.Base.FormKey = NpcBaseKey;
                return (del, mst);
            }
            case "PGRE":
            {
                var del = new PlacedTrap(formKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
                var mst = new PlacedTrap(formKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = flags, Placement = placement };
                mst.Projectile.FormKey = ProjectileBaseKey;
                return (del, mst);
            }
            case "PMIS":
            {
                var del = new PlacedMissile(formKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
                var mst = new PlacedMissile(formKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = flags, Placement = placement };
                mst.Projectile.FormKey = ProjectileBaseKey;
                return (del, mst);
            }
            case "PARW":
            {
                var del = new PlacedArrow(formKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
                var mst = new PlacedArrow(formKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = flags, Placement = placement };
                mst.Projectile.FormKey = ProjectileBaseKey;
                return (del, mst);
            }
            case "PBAR":
            {
                var del = new PlacedBarrier(formKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
                var mst = new PlacedBarrier(formKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = flags, Placement = placement };
                mst.Projectile.FormKey = ProjectileBaseKey;
                return (del, mst);
            }
            case "PBEA":
            {
                var del = new PlacedBeam(formKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
                var mst = new PlacedBeam(formKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = flags, Placement = placement };
                mst.Projectile.FormKey = ProjectileBaseKey;
                return (del, mst);
            }
            case "PCON":
            {
                var del = new PlacedCone(formKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
                var mst = new PlacedCone(formKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = flags, Placement = placement };
                mst.Projectile.FormKey = ProjectileBaseKey;
                return (del, mst);
            }
            case "PFLA":
            {
                var del = new PlacedFlame(formKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
                var mst = new PlacedFlame(formKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = flags, Placement = placement };
                mst.Projectile.FormKey = ProjectileBaseKey;
                return (del, mst);
            }
            case "PHZD":
            {
                var del = new PlacedHazard(formKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
                var mst = new PlacedHazard(formKey, SkyrimRelease.SkyrimSE) { MajorRecordFlagsRaw = flags, Placement = placement };
                mst.Hazard.FormKey = HazardBaseKey;
                return (del, mst);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(signature), signature, "Unsupported Skyrim placed-ref signature.");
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
        BinaryPrimitives.WriteUInt16LittleEndian(rawRecord.AsSpan(20, 2), 44);
        payload.CopyTo(rawRecord, 24);

        return new RawRecordValidationSlice(
            sourceMod,
            rawRecord,
            GameRelease.SkyrimSE,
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
