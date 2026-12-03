using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using AutoQACNative.Core.Adapters.MasterCache;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Exceptions;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Plugins.Utility;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Shouldly;
using Xunit;

#pragma warning disable CS0618 // Testing obsolete untyped ILinkCache overloads intentionally

namespace AutoQACNative.Core.Tests.Engine.MasterCache;

public sealed class ScopedMastersLinkCacheTests : IDisposable
{
    private readonly string _tempDir;

    public ScopedMastersLinkCacheTests()
    {
        Mutagen.Bethesda.Plugins.Warmup.Init();
        _tempDir = Path.Combine(Path.GetTempPath(), "AutoQACNative_ScopedLinkCacheTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public void TypedResolution_RespectsTransitiveMasterIsolationAndLoadOrderPriority()
    {
        var baseKey = ModKey.FromFileName("BaseMaster.esm");
        var overrideKey = ModKey.FromFileName("OverrideMaster.esp");
        var unrelatedKey = ModKey.FromFileName("Unrelated.esp");

        var baseMod = new SkyrimMod(baseKey, SkyrimRelease.SkyrimSE);
        var sword = baseMod.Weapons.AddNew("BaseSword");
        sword.Name = "Base Sword";
        var swordKey = sword.FormKey;

        var overrideMod = new SkyrimMod(overrideKey, SkyrimRelease.SkyrimSE);
        var swordOverride = overrideMod.Weapons.GetOrAddAsOverride(sword);
        swordOverride.Name = "Override Sword";

        var unrelatedMod = new SkyrimMod(unrelatedKey, SkyrimRelease.SkyrimSE);
        var unrelatedWeapon = unrelatedMod.Weapons.AddNew("UnrelatedAxe");
        var unrelatedWeaponKey = unrelatedWeapon.FormKey;

        var basePath = WriteMod(baseMod);
        var overridePath = WriteMod(overrideMod);

        using var baseOverlay = SkyrimMod.CreateFromBinaryOverlay(basePath, SkyrimRelease.SkyrimSE);
        using var overrideOverlay = SkyrimMod.CreateFromBinaryOverlay(overridePath, SkyrimRelease.SkyrimSE);
        using var baseLinkCache = baseOverlay.ToImmutableLinkCache();
        using var overrideLinkCache = overrideOverlay.ToImmutableLinkCache();

        var baseEntry = new TestScopedMasterEntry(baseOverlay, baseLinkCache, basePath);
        var overrideEntry = new TestScopedMasterEntry(overrideOverlay, overrideLinkCache, overridePath);

        using var facade = new ScopedMastersLinkCache(GameCategory.Skyrim, [baseEntry, overrideEntry]);

        facade.ListedOrder.Select(static m => m.ModKey).ShouldBe([baseKey, overrideKey]);
        facade.PriorityOrder.Select(static m => m.ModKey).ShouldBe([overrideKey, baseKey]);

        // Winner returns OverrideMaster.esp
        facade.TryResolve<IWeaponGetter>(swordKey, out var winner, ResolveTarget.Winner).ShouldBeTrue();
        winner.Name?.String.ShouldBe("Override Sword");

        // Origin returns BaseMaster.esm
        facade.TryResolve<IWeaponGetter>(swordKey, out var origin, ResolveTarget.Origin).ShouldBeTrue();
        origin.Name?.String.ShouldBe("Base Sword");

        // ResolveAll Winner yields priority order (Override -> Base); Origin yields load order (Base -> Override)
        var allWinner = facade.ResolveAll<IWeaponGetter>(swordKey, ResolveTarget.Winner).Select(static w => w.Name?.String).ToList();
        allWinner.ShouldBe(["Override Sword", "Base Sword"]);

        var allOrigin = facade.ResolveAll<IWeaponGetter>(swordKey, ResolveTarget.Origin).Select(static w => w.Name?.String).ToList();
        allOrigin.ShouldBe(["Base Sword", "Override Sword"]);

        // SimpleContext reports owning ModKey accurately via typed TryResolve only
        facade.TryResolveSimpleContext<IWeaponGetter>(swordKey, out var ctx, ResolveTarget.Winner).ShouldBeTrue();
        ctx.ModKey.ShouldBe(overrideKey);
        ctx.Record.Name?.String.ShouldBe("Override Sword");

        // Unrelated mod is strictly isolated / invisible
        facade.TryResolve<IWeaponGetter>(unrelatedWeaponKey, out _).ShouldBeFalse();
        facade.TryGetLinkCacheForMod(unrelatedKey, out _).ShouldBeFalse();
        facade.TryGetLinkCacheForMod(baseKey, out var singleBase).ShouldBeTrue();
        singleBase.ShouldBeSameAs(baseLinkCache);

        // Disposing facade must NOT dispose the underlying shared Master caches
        facade.Dispose();
        baseLinkCache.TryResolve<IWeaponGetter>(swordKey, out _).ShouldBeTrue();
    }

    [Fact]
    public void CoedFactionOwner_InterceptsUntypedProbeWithFactionFirstGuardAndNeverTriggersUntypedMajorRecords()
    {
        var masterKey = ModKey.FromFileName("CoedMaster.esm");
        var childKey = ModKey.FromFileName("CoedChild.esp");

        var masterMod = new SkyrimMod(masterKey, SkyrimRelease.SkyrimSE);
        var faction = masterMod.Factions.AddNew("GuardFaction");
        var npc = masterMod.Npcs.AddNew("GuardNpc");
        var weapon = masterMod.Weapons.AddNew("UntouchedSword");

        var childMod = new SkyrimMod(childKey, SkyrimRelease.SkyrimSE);
        var container = childMod.Containers.AddNew("OwnedChest");
        container.Items =
        [
            new ContainerEntry
            {
                Item = new ContainerItem
                {
                    Item = weapon.ToLink(),
                    Count = 1
                },
                Data = new ExtraData
                {
                    Owner = new FactionOwner
                    {
                        Faction = faction.ToLink(),
                        RequiredRank = 3
                    }
                }
            },
            new ContainerEntry
            {
                Item = new ContainerItem
                {
                    Item = weapon.ToLink(),
                    Count = 2
                },
                Data = new ExtraData
                {
                    Owner = new NpcOwner
                    {
                        Npc = npc.ToLink()
                    }
                }
            }
        ];

        var masterPath = WriteMod(masterMod);
        var childPath = WriteMod(childMod);

        using var masterOverlay = SkyrimMod.CreateFromBinaryOverlay(masterPath, SkyrimRelease.SkyrimSE);
        using var rawMasterLinkCache = masterOverlay.ToImmutableLinkCache();
        var untypedGuardSpy = new RejectUntypedLinkCacheSpy(rawMasterLinkCache);
        var masterEntry = new TestScopedMasterEntry(masterOverlay, untypedGuardSpy, masterPath);

        using var scopedFacade = new ScopedMastersLinkCache(GameCategory.Skyrim, [masterEntry]);

        // Open child overlay with our scoped facade — accessing COED ExtraData.Owner invokes Mutagen's
        // RecordTypeInfoCacheReader.IsOfRecordType<INpcGetter>(factionFormKey), which calls untyped TryResolve(FormKey, out _).
        using var childOverlay = SkyrimMod.CreateFromBinaryOverlay(
            childPath,
            SkyrimRelease.SkyrimSE,
            new BinaryReadParameters { LinkCache = scopedFacade });

        var loadedContainer = childOverlay.Containers.ShouldHaveSingleItem();
        loadedContainer.Items.ShouldNotBeNull();
        loadedContainer.Items.Count.ShouldBe(2);

        var factionOwner = loadedContainer.Items[0].Data?.Owner.ShouldBeAssignableTo<IFactionOwnerGetter>();
        factionOwner.ShouldNotBeNull();
        factionOwner.Faction.FormKey.ShouldBe(faction.FormKey);
        factionOwner.RequiredRank.ShouldBe(3);

        var npcOwner = loadedContainer.Items[1].Data?.Owner.ShouldBeAssignableTo<INpcOwnerGetter>();
        npcOwner.ShouldNotBeNull();
        npcOwner.Npc.FormKey.ShouldBe(npc.FormKey);

        // Verify the underlying single-mod ImmutableModLinkCache NEVER received any untyped TryResolve call
        untypedGuardSpy.UntypedCallCount.ShouldBe(0);
        // Verify Mutagen's internal _untypedMajorRecords Lazy was NEVER created!
        IsUntypedMajorRecordsInitialized(rawMasterLinkCache).ShouldBeFalse();
        // Verify header scan fallback wasn't even needed because IFactionGetter fast path hit immediately!
        masterEntry.HeaderScanFallbackCount.ShouldBe(0);

        // Verify non-Faction untyped lookup falls back to single-Master header scan -> typed WEAP lookup
        // and STILL never touches _untypedMajorRecords!
        scopedFacade.TryResolve(weapon.FormKey, out var resolvedWeapon).ShouldBeTrue();
        resolvedWeapon.ShouldBeAssignableTo<IWeaponGetter>();
        resolvedWeapon.EditorID.ShouldBe("UntouchedSword");
        masterEntry.HeaderScanFallbackCount.ShouldBe(1);
        untypedGuardSpy.UntypedCallCount.ShouldBe(0);
        IsUntypedMajorRecordsInitialized(rawMasterLinkCache).ShouldBeFalse();

        // Verify generic TryResolve<IMajorRecordGetter> is also guarded
        scopedFacade.TryResolve<IMajorRecordGetter>(faction.FormKey, out var resolvedFactionGeneric).ShouldBeTrue();
        resolvedFactionGeneric.ShouldBeAssignableTo<IFactionGetter>();
        untypedGuardSpy.UntypedCallCount.ShouldBe(0);
        IsUntypedMajorRecordsInitialized(rawMasterLinkCache).ShouldBeFalse();
    }

    [Fact]
    public void Fallout4CoedFactionOwner_InterceptsUntypedProbeWithoutEnumeratingUntypedMajorRecords()
    {
        var masterKey = ModKey.FromFileName("Fo4CoedMaster.esm");
        var childKey = ModKey.FromFileName("Fo4CoedChild.esp");

        var masterMod = new Mutagen.Bethesda.Fallout4.Fallout4Mod(masterKey, Mutagen.Bethesda.Fallout4.Fallout4Release.Fallout4);
        var faction = masterMod.Factions.AddNew("BoSFaction");
        var weapon = masterMod.Weapons.AddNew("LaserRifle");

        var childMod = new Mutagen.Bethesda.Fallout4.Fallout4Mod(childKey, Mutagen.Bethesda.Fallout4.Fallout4Release.Fallout4);
        var container = childMod.Containers.AddNew("BoSChest");
        container.Items =
        [
            new Mutagen.Bethesda.Fallout4.ContainerEntry
            {
                Item = new Mutagen.Bethesda.Fallout4.ContainerItem
                {
                    Item = weapon.ToLink(),
                    Count = 1
                },
                Data = new Mutagen.Bethesda.Fallout4.ExtraData
                {
                    Owner = new Mutagen.Bethesda.Fallout4.FactionOwner
                    {
                        Faction = faction.ToLink(),
                        RequiredRank = 2
                    }
                }
            }
        ];

        var masterPath = Path.Combine(_tempDir, masterKey.FileName);
        var childPath = Path.Combine(_tempDir, childKey.FileName);
        ((IModGetter)masterMod).WriteToBinary(masterPath);
        ((IModGetter)childMod).WriteToBinary(childPath);

        using var masterOverlay = Mutagen.Bethesda.Fallout4.Fallout4Mod.CreateFromBinaryOverlay(
            masterPath,
            Mutagen.Bethesda.Fallout4.Fallout4Release.Fallout4);
        using var rawMasterLinkCache = Mutagen.Bethesda.Fallout4.LinkCacheMixIns.ToImmutableLinkCache(masterOverlay);
        var untypedGuardSpy = new RejectUntypedLinkCacheSpy(rawMasterLinkCache);
        var masterEntry = new TestScopedMasterEntry(masterOverlay, untypedGuardSpy, masterPath);

        using var scopedFacade = new ScopedMastersLinkCache(GameCategory.Fallout4, [masterEntry]);

        using var childOverlay = Mutagen.Bethesda.Fallout4.Fallout4Mod.CreateFromBinaryOverlay(
            childPath,
            Mutagen.Bethesda.Fallout4.Fallout4Release.Fallout4,
            new BinaryReadParameters { LinkCache = scopedFacade });

        var loadedContainer = childOverlay.Containers.ShouldHaveSingleItem();
        loadedContainer.Items.ShouldNotBeNull();
        var factionOwner = loadedContainer.Items[0].Data?.Owner
            .ShouldBeAssignableTo<Mutagen.Bethesda.Fallout4.IFactionOwnerGetter>();
        factionOwner.ShouldNotBeNull();
        factionOwner.Faction.FormKey.ShouldBe(faction.FormKey);
        factionOwner.RequiredRank.ShouldBe(2);

        untypedGuardSpy.UntypedCallCount.ShouldBe(0);
        IsUntypedMajorRecordsInitialized(rawMasterLinkCache).ShouldBeFalse();
        masterEntry.HeaderScanFallbackCount.ShouldBe(0);
    }

    [Fact]
    public void RecordTypeInfoCacheReader_MissingFormKey_ThrowsMissingRecordExceptionWithoutUntypedEnumeration()
    {
        var masterKey = ModKey.FromFileName("MissingCheck.esm");
        var childKey = ModKey.FromFileName("MissingChild.esp");

        var masterMod = new SkyrimMod(masterKey, SkyrimRelease.SkyrimSE);
        _ = masterMod.Factions.AddNew("ExistingFaction");
        var masterPath = WriteMod(masterMod);

        var childMod = new SkyrimMod(childKey, SkyrimRelease.SkyrimSE);
        var childPath = WriteMod(childMod);

        using var masterOverlay = SkyrimMod.CreateFromBinaryOverlay(masterPath, SkyrimRelease.SkyrimSE);
        using var rawMasterLinkCache = masterOverlay.ToImmutableLinkCache();
        var untypedGuardSpy = new RejectUntypedLinkCacheSpy(rawMasterLinkCache);
        var masterEntry = new TestScopedMasterEntry(masterOverlay, untypedGuardSpy, masterPath);

        using var scopedFacade = new ScopedMastersLinkCache(GameCategory.Skyrim, [masterEntry]);

        var childModPath = new ModPath(childKey, childPath);
        var reader = new RecordTypeInfoCacheReader(
            () => new MutagenBinaryReadStream(
                childPath,
                ParsingMeta.Factory(BinaryReadParameters.Default, GameRelease.SkyrimSE, childModPath)),
            childKey,
            scopedFacade);

        var missingFormKey = new FormKey(masterKey, 0x00DEADu);
        Should.Throw<MissingRecordException>(() => reader.IsOfRecordType<INpcGetter>(missingFormKey));

        untypedGuardSpy.UntypedCallCount.ShouldBe(0);
        IsUntypedMajorRecordsInitialized(rawMasterLinkCache).ShouldBeFalse();
    }

    private string WriteMod(SkyrimMod mod)
    {
        var path = Path.Combine(_tempDir, mod.ModKey.FileName);
        mod.WriteToBinary(path);
        return path;
    }

    private static bool IsUntypedMajorRecordsInitialized(ILinkCache singleModLinkCache)
    {
        var cacheField = singleModLinkCache.GetType().GetField("_cache", BindingFlags.Instance | BindingFlags.NonPublic);
        cacheField.ShouldNotBeNull();
        var internalCache = cacheField.GetValue(singleModLinkCache);
        internalCache.ShouldNotBeNull();

        var formKeyCacheField = internalCache.GetType().GetField("_formKeyCache", BindingFlags.Instance | BindingFlags.NonPublic);
        formKeyCacheField.ShouldNotBeNull();
        var formKeyCategory = formKeyCacheField.GetValue(internalCache);
        formKeyCategory.ShouldNotBeNull();

        var untypedField = formKeyCategory.GetType().GetField("_untypedMajorRecords", BindingFlags.Instance | BindingFlags.NonPublic);
        untypedField.ShouldNotBeNull();
        var lazy = untypedField.GetValue(formKeyCategory);
        lazy.ShouldNotBeNull();

        var isValueCreatedProp = lazy.GetType().GetProperty("IsValueCreated", BindingFlags.Instance | BindingFlags.Public);
        isValueCreatedProp.ShouldNotBeNull();
        return (bool)isValueCreatedProp.GetValue(lazy)!;
    }

    private sealed class TestScopedMasterEntry : IScopedMasterEntry
    {
        private readonly string _filePath;
        private readonly MasterFileHeaderInfo _headerInfo;

        public TestScopedMasterEntry(IModGetter overlay, ILinkCache linkCache, string filePath)
        {
            ModOverlay = overlay;
            SingleModLinkCache = linkCache;
            _filePath = filePath;
            using var stream = File.OpenRead(filePath);
            _headerInfo = MasterTopLevelGrupScanner.ScanHeaderAndTopLevelGrups(stream, overlay.GameRelease, overlay.ModKey);
        }

        public ModKey ModKey => ModOverlay.ModKey;
        public IModGetter ModOverlay { get; }
        public ILinkCache SingleModLinkCache { get; }
        public int HeaderScanFallbackCount { get; private set; }
        public List<Type> TouchedTypes { get; } = [];

        public void NotifyTypeTouched(Type queryType) => TouchedTypes.Add(queryType);

        public bool TryFindRecordTypeByHeaderScan(
            FormKey formKey,
            IReadOnlySet<RecordType>? skipTopLevelGrups,
            out RecordType recordType)
        {
            HeaderScanFallbackCount++;
            using var stream = File.OpenRead(_filePath);
            if (MasterTopLevelGrupScanner.TryFindRecordHeaderInSingleMaster(
                stream,
                _headerInfo,
                formKey,
                out var loc,
                skipTopLevelGrups))
            {
                recordType = loc.RecordType;
                return true;
            }

            recordType = default;
            return false;
        }
    }

    /// <summary>
    /// Decorator around an ImmutableModLinkCache that fails loudly if any untyped TryResolve
    /// or IMajorRecordGetter full-mod enumeration is ever invoked.
    /// </summary>
    private sealed class RejectUntypedLinkCacheSpy(ILinkCache inner) : ILinkCache
    {
        public int UntypedCallCount { get; private set; }

        public IReadOnlyList<IModGetter> ListedOrder => inner.ListedOrder;
        public IReadOnlyList<IModGetter> PriorityOrder => inner.PriorityOrder;
        public void Dispose() => inner.Dispose();

        private void RecordUntypedViolation(string member)
        {
            UntypedCallCount++;
            throw new InvalidOperationException($"Forbidden untyped single-mod LinkCache call: {member}");
        }

        public bool TryResolve(FormKey formKey, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, ResolveTarget target = ResolveTarget.Winner)
        {
            RecordUntypedViolation(nameof(TryResolve) + "(FormKey)");
            majorRec = default;
            return false;
        }

        public bool TryResolve(string editorId, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec)
        {
            RecordUntypedViolation(nameof(TryResolve) + "(string)");
            majorRec = default;
            return false;
        }

        public bool TryResolve<TMajor>(FormKey formKey, [MaybeNullWhen(false)] out TMajor majorRec, ResolveTarget target = ResolveTarget.Winner)
            where TMajor : class, IMajorRecordQueryableGetter
        {
            if (typeof(TMajor) == typeof(IMajorRecordGetter) || typeof(TMajor) == typeof(IMajorRecord))
            {
                RecordUntypedViolation("TryResolve<IMajorRecordGetter>");
            }

            return inner.TryResolve(formKey, out majorRec, target);
        }

        public bool TryResolve(FormKey formKey, Type type, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, ResolveTarget target = ResolveTarget.Winner)
        {
            if (type == typeof(IMajorRecordGetter) || type == typeof(IMajorRecord))
            {
                RecordUntypedViolation("TryResolve(FormKey, IMajorRecordGetter)");
            }

            return inner.TryResolve(formKey, type, out majorRec, target);
        }

        public bool TryResolve<TMajor>(IFormLinkGetter<TMajor> formLink, [MaybeNullWhen(false)] out TMajor majorRec, ResolveTarget target = ResolveTarget.Winner) where TMajor : class, IMajorRecordGetter => inner.TryResolve(formLink, out majorRec, target);
        public bool TryResolve<TMajor>(TMajor record, [MaybeNullWhen(false)] out TMajor majorRec, ResolveTarget target = ResolveTarget.Winner) where TMajor : class, IMajorRecordGetter => inner.TryResolve(record, out majorRec, target);
        public bool TryResolve<TMajor>(string editorId, [MaybeNullWhen(false)] out TMajor majorRec) where TMajor : class, IMajorRecordQueryableGetter => inner.TryResolve(editorId, out majorRec);
        public bool TryResolve(IFormLinkIdentifier formLink, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, ResolveTarget target = ResolveTarget.Winner) => inner.TryResolve(formLink, out majorRec, target);
        public bool TryResolve(string editorId, Type type, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec) => inner.TryResolve(editorId, type, out majorRec);
        public bool TryResolve(FormKey formKey, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, params Type[] types) => inner.TryResolve(formKey, out majorRec, types);
        public bool TryResolve(string editorId, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, params Type[] types) => inner.TryResolve(editorId, out majorRec, types);
        public bool TryResolve(FormKey formKey, IEnumerable<Type> types, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, ResolveTarget target = ResolveTarget.Winner) => inner.TryResolve(formKey, types, out majorRec, target);
        public bool TryResolve(FormKey formKey, IEnumerable<Type> types, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, [MaybeNullWhen(false)] out Type matchedType, ResolveTarget target = ResolveTarget.Winner) => inner.TryResolve(formKey, types, out majorRec, out matchedType, target);
        public bool TryResolve(string editorId, IEnumerable<Type> types, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec) => inner.TryResolve(editorId, types, out majorRec);
        public bool TryResolve(string editorId, IEnumerable<Type> types, [MaybeNullWhen(false)] out IMajorRecordGetter majorRec, [MaybeNullWhen(false)] out Type matchedType) => inner.TryResolve(editorId, types, out majorRec, out matchedType);
        public IMajorRecordGetter Resolve(FormKey formKey, ResolveTarget target = ResolveTarget.Winner) { RecordUntypedViolation("Resolve(FormKey)"); return default!; }
        public IMajorRecordGetter Resolve(string editorId) { RecordUntypedViolation("Resolve(string)"); return default!; }
        public IMajorRecordGetter Resolve(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner) => inner.Resolve(formKey, type, target);
        public IMajorRecordGetter Resolve(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner) => inner.Resolve(formLink, target);
        public IMajorRecordGetter Resolve(string editorId, Type type) => inner.Resolve(editorId, type);
        public IMajorRecordGetter Resolve(FormKey formKey, params Type[] types) => inner.Resolve(formKey, types);
        public IMajorRecordGetter Resolve(string editorId, params Type[] types) => inner.Resolve(editorId, types);
        public IMajorRecordGetter Resolve(FormKey formKey, IEnumerable<Type> types, ResolveTarget target = ResolveTarget.Winner) => inner.Resolve(formKey, types, target);
        public IMajorRecordGetter Resolve(string editorId, IEnumerable<Type> types) => inner.Resolve(editorId, types);
        public TMajor Resolve<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner) where TMajor : class, IMajorRecordQueryableGetter => inner.Resolve<TMajor>(formKey, target);
        public TMajor Resolve<TMajor>(IFormLinkGetter<TMajor> formLink, ResolveTarget target = ResolveTarget.Winner) where TMajor : class, IMajorRecordGetter => inner.Resolve(formLink, target);
        public TMajor Resolve<TMajor>(TMajor record, ResolveTarget target = ResolveTarget.Winner) where TMajor : class, IMajorRecordGetter => inner.Resolve(record, target);
        public TMajor Resolve<TMajor>(string editorId) where TMajor : class, IMajorRecordQueryableGetter => inner.Resolve<TMajor>(editorId);
        public IEnumerable<TMajor> ResolveAll<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner) where TMajor : class, IMajorRecordQueryableGetter => inner.ResolveAll<TMajor>(formKey, target);
        public IEnumerable<TMajor> ResolveAll<TMajor>(TMajor record, ResolveTarget target = ResolveTarget.Winner) where TMajor : class, IMajorRecordGetter => inner.ResolveAll(record, target);
        public IEnumerable<IMajorRecordGetter> ResolveAll(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner) => inner.ResolveAll(formKey, type, target);
        public IEnumerable<IMajorRecordGetter> ResolveAll(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner) => inner.ResolveAll(formLink, target);
        public IEnumerable<IMajorRecordGetter> ResolveAll(FormKey formKey, ResolveTarget target = ResolveTarget.Winner) { RecordUntypedViolation("ResolveAll(FormKey)"); return []; }
        public bool TryResolveSimpleContext(FormKey formKey, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec, ResolveTarget target = ResolveTarget.Winner) { RecordUntypedViolation("TryResolveSimpleContext"); majorRec = default; return false; }
        public bool TryResolveSimpleContext(string editorId, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec) { RecordUntypedViolation("TryResolveSimpleContext"); majorRec = default; return false; }
        public bool TryResolveSimpleContext<TMajor>(FormKey formKey, [MaybeNullWhen(false)] out IModContext<TMajor> majorRec, ResolveTarget target = ResolveTarget.Winner) where TMajor : class, IMajorRecordQueryableGetter => inner.TryResolveSimpleContext(formKey, out majorRec, target);
        public bool TryResolveSimpleContext<TMajor>(IFormLinkGetter<TMajor> formLink, [MaybeNullWhen(false)] out IModContext<TMajor> majorRec, ResolveTarget target = ResolveTarget.Winner) where TMajor : class, IMajorRecordGetter => inner.TryResolveSimpleContext(formLink, out majorRec, target);
        public bool TryResolveSimpleContext<TMajor>(string editorId, [MaybeNullWhen(false)] out IModContext<TMajor> majorRec) where TMajor : class, IMajorRecordQueryableGetter => inner.TryResolveSimpleContext(editorId, out majorRec);
        public bool TryResolveSimpleContext(FormKey formKey, Type type, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec, ResolveTarget target = ResolveTarget.Winner) => inner.TryResolveSimpleContext(formKey, type, out majorRec, target);
        public bool TryResolveSimpleContext(IFormLinkIdentifier formLink, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec, ResolveTarget target = ResolveTarget.Winner) => inner.TryResolveSimpleContext(formLink, out majorRec, target);
        public bool TryResolveSimpleContext(string editorId, Type type, [MaybeNullWhen(false)] out IModContext<IMajorRecordGetter> majorRec) => inner.TryResolveSimpleContext(editorId, type, out majorRec);
        public IModContext<IMajorRecordGetter> ResolveSimpleContext(FormKey formKey, ResolveTarget target = ResolveTarget.Winner) { RecordUntypedViolation("ResolveSimpleContext"); return default!; }
        public IModContext<IMajorRecordGetter> ResolveSimpleContext(string editorId) { RecordUntypedViolation("ResolveSimpleContext"); return default!; }
        public IModContext<IMajorRecordGetter> ResolveSimpleContext(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner) => inner.ResolveSimpleContext(formKey, type, target);
        public IModContext<IMajorRecordGetter> ResolveSimpleContext(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner) => inner.ResolveSimpleContext(formLink, target);
        public IModContext<TMajor> ResolveSimpleContext<TMajor>(TMajor record, ResolveTarget target = ResolveTarget.Winner) where TMajor : class, IMajorRecordGetter => inner.ResolveSimpleContext(record, target);
        public IModContext<IMajorRecordGetter> ResolveSimpleContext(string editorId, Type type) => inner.ResolveSimpleContext(editorId, type);
        public IModContext<TMajor> ResolveSimpleContext<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner) where TMajor : class, IMajorRecordQueryableGetter => inner.ResolveSimpleContext<TMajor>(formKey, target);
        public IModContext<TMajor> ResolveSimpleContext<TMajor>(IFormLinkGetter<TMajor> formLink, ResolveTarget target = ResolveTarget.Winner) where TMajor : class, IMajorRecordGetter => inner.ResolveSimpleContext(formLink, target);
        public IModContext<TMajor> ResolveSimpleContext<TMajor>(string editorId) where TMajor : class, IMajorRecordQueryableGetter => inner.ResolveSimpleContext<TMajor>(editorId);
        public IEnumerable<IModContext<TMajor>> ResolveAllSimpleContexts<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner) where TMajor : class, IMajorRecordQueryableGetter => inner.ResolveAllSimpleContexts<TMajor>(formKey, target);
        public IEnumerable<IModContext<IMajorRecordGetter>> ResolveAllSimpleContexts(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner) => inner.ResolveAllSimpleContexts(formKey, type, target);
        public IEnumerable<IModContext<IMajorRecordGetter>> ResolveAllSimpleContexts(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner) => inner.ResolveAllSimpleContexts(formLink, target);
        public IEnumerable<IModContext<TMajor>> ResolveAllSimpleContexts<TMajor>(TMajor record, ResolveTarget target = ResolveTarget.Winner) where TMajor : class, IMajorRecordGetter => inner.ResolveAllSimpleContexts(record, target);
        public IEnumerable<IModContext<IMajorRecordGetter>> ResolveAllSimpleContexts(FormKey formKey, ResolveTarget target = ResolveTarget.Winner) { RecordUntypedViolation("ResolveAllSimpleContexts"); return []; }
        public void Warmup(Type type) => inner.Warmup(type);
        public void Warmup<TMajor>() => inner.Warmup<TMajor>();
        public void Warmup(params Type[] types) => inner.Warmup(types);
        public void Warmup(IEnumerable<Type> types) => inner.Warmup(types);
        public bool TryGetLinkCacheForMod(ModKey modKey, [MaybeNullWhen(false)] out ILinkCache cache) => inner.TryGetLinkCacheForMod(modKey, out cache);
        public bool TryResolveIdentifier(FormKey formKey, [MaybeNullWhen(false)] out string? editorId, ResolveTarget target = ResolveTarget.Winner) { RecordUntypedViolation("TryResolveIdentifier"); editorId = default; return false; }
        public string? ResolveIdentifier(FormKey formKey, ResolveTarget target = ResolveTarget.Winner) { RecordUntypedViolation("ResolveIdentifier"); return default; }
        public bool TryResolveIdentifier(string editorId, [MaybeNullWhen(false)] out FormKey formKey) { RecordUntypedViolation("TryResolveIdentifier"); formKey = default; return false; }
        public FormKey ResolveIdentifier(string editorId) { RecordUntypedViolation("ResolveIdentifier"); return default; }
        public bool TryResolveIdentifier(FormKey formKey, Type type, [MaybeNullWhen(false)] out string? editorId, ResolveTarget target = ResolveTarget.Winner) => inner.TryResolveIdentifier(formKey, type, out editorId, target);
        public string? ResolveIdentifier(FormKey formKey, Type type, ResolveTarget target = ResolveTarget.Winner) => inner.ResolveIdentifier(formKey, type, target);
        public bool TryResolveIdentifier(IFormLinkIdentifier formLink, out string? editorId, ResolveTarget target = ResolveTarget.Winner) => inner.TryResolveIdentifier(formLink, out editorId, target);
        public string? ResolveIdentifier(IFormLinkIdentifier formLink, ResolveTarget target = ResolveTarget.Winner) => inner.ResolveIdentifier(formLink, target);
        public bool TryResolveIdentifier(string editorId, Type type, [MaybeNullWhen(false)] out FormKey formKey) => inner.TryResolveIdentifier(editorId, type, out formKey);
        public FormKey ResolveIdentifier(string editorId, Type type) => inner.ResolveIdentifier(editorId, type);
        public bool TryResolveIdentifier<TMajor>(FormKey formKey, [MaybeNullWhen(false)] out string? editorId, ResolveTarget target = ResolveTarget.Winner) where TMajor : class, IMajorRecordQueryableGetter => inner.TryResolveIdentifier<TMajor>(formKey, out editorId, target);
        public string? ResolveIdentifier<TMajor>(FormKey formKey, ResolveTarget target = ResolveTarget.Winner) where TMajor : class, IMajorRecordQueryableGetter => inner.ResolveIdentifier<TMajor>(formKey, target);
        public bool TryResolveIdentifier<TMajor>(string editorId, [MaybeNullWhen(false)] out FormKey formKey) where TMajor : class, IMajorRecordQueryableGetter => inner.TryResolveIdentifier<TMajor>(editorId, out formKey);
        public FormKey ResolveIdentifier<TMajor>(string editorId) where TMajor : class, IMajorRecordQueryableGetter => inner.ResolveIdentifier<TMajor>(editorId);
        public bool TryResolveIdentifier(FormKey formKey, [MaybeNullWhen(false)] out string? editorId, params Type[] types) => inner.TryResolveIdentifier(formKey, out editorId, types);
        public string? ResolveIdentifier(FormKey formKey, params Type[] types) => inner.ResolveIdentifier(formKey, types);
        public bool TryResolveIdentifier(string editorId, [MaybeNullWhen(false)] out FormKey formKey, params Type[] types) => inner.TryResolveIdentifier(editorId, out formKey, types);
        public FormKey ResolveIdentifier(string editorId, params Type[] types) => inner.ResolveIdentifier(editorId, types);
        public bool TryResolveIdentifier(FormKey formKey, IEnumerable<Type> types, [MaybeNullWhen(false)] out string? editorId, ResolveTarget target = ResolveTarget.Winner) => inner.TryResolveIdentifier(formKey, types, out editorId, target);
        public bool TryResolveIdentifier(FormKey formKey, IEnumerable<Type> types, [MaybeNullWhen(false)] out string? editorId, [MaybeNullWhen(false)] out Type matchedType, ResolveTarget target = ResolveTarget.Winner) => inner.TryResolveIdentifier(formKey, types, out editorId, out matchedType, target);
        public string? ResolveIdentifier(FormKey formKey, IEnumerable<Type> types, ResolveTarget target = ResolveTarget.Winner) => inner.ResolveIdentifier(formKey, types, target);
        public bool TryResolveIdentifier(string editorId, IEnumerable<Type> types, [MaybeNullWhen(false)] out FormKey formKey) => inner.TryResolveIdentifier(editorId, types, out formKey);
        public bool TryResolveIdentifier(string editorId, IEnumerable<Type> types, [MaybeNullWhen(false)] out FormKey formKey, [MaybeNullWhen(false)] out Type matchedType) => inner.TryResolveIdentifier(editorId, types, out formKey, out matchedType);
        public FormKey ResolveIdentifier(string editorId, IEnumerable<Type> types) => inner.ResolveIdentifier(editorId, types);
        public IEnumerable<IMajorRecordIdentifierGetter> AllIdentifiers(Type type, CancellationToken? cancel = null) => inner.AllIdentifiers(type, cancel);
        public IEnumerable<IMajorRecordIdentifierGetter> AllIdentifiers<TMajor>(CancellationToken? cancel = null) where TMajor : class, IMajorRecordQueryableGetter => inner.AllIdentifiers<TMajor>(cancel);
        public IEnumerable<IMajorRecordIdentifierGetter> AllIdentifiers(IEnumerable<Type> types, CancellationToken? cancel = null) => inner.AllIdentifiers(types, cancel);
        public IEnumerable<IMajorRecordIdentifierGetter> AllIdentifiers(params Type[] types) => inner.AllIdentifiers(types);
        public IEnumerable<TMajor> WinningOverrides<TMajor>(bool includeDeletedRecords = false) where TMajor : class, IMajorRecordQueryableGetter => inner.WinningOverrides<TMajor>(includeDeletedRecords);
        public IEnumerable<IMajorRecordGetter> WinningOverrides(Type type, bool includeDeletedRecords = false) => inner.WinningOverrides(type, includeDeletedRecords);
    }
}
