using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Adapters.Udr;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Games.Skyrim;
using AutoQACNative.Games.Skyrim.SemanticRules;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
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

public sealed class SkyrimCleaningAdapterTests
{
    private static readonly ModKey SkyrimEsm = ModKey.FromNameAndExtension("Skyrim.esm");
    private static readonly ModKey MidMasterEsm = ModKey.FromNameAndExtension("MidMaster.esm");
    private static readonly ModKey TargetEsp = ModKey.FromNameAndExtension("TargetPatch.esp");

    private static IAppPaths CreateIsolatedAppPaths(string tempDir)
        => AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = AppContext.BaseDirectory,
            CliConfigDir = Path.Combine(tempDir, "config"),
            LocalAppDataDirectory = Path.Combine(tempDir, "localappdata"),
            TempDirectory = Path.Combine(tempDir, "temp")
        });

    private static IGameCleaningAdapter CreateAdapter()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IGameAdapterRegistry>().GetAdapter(TargetGame.SkyrimSE);
    }

    private static IReadOnlySeparatedMasterPackage CreateMasterPackage(ModKey currentMod, params ModKey[] masters)
    {
        var collection = new MasterReferenceCollection(
            currentMod,
            masters.Select(static m => (IMasterReferenceGetter)new MasterReference { Master = m }));
        return SeparatedMasterPackage.Factory(
            GameRelease.SkyrimSE,
            currentMod,
            MasterStyle.Full,
            collection,
            masterFlagLookup: null);
    }

    private static byte[] SerializeSingleRecord(MajorRecord record, IReadOnlySeparatedMasterPackage masterPackage)
    {
        var bundle = new WritingBundle(GameConstants.Get(GameRelease.SkyrimSE))
        {
            MasterReferences = masterPackage.Raw
        };
        WritingBundleMasterAccessor.SetSeparatedMasterPackage(bundle, masterPackage);

        using var ms = new MemoryStream();
        using (var writer = new MutagenWriter(ms, bundle, dispose: false))
        {
            record.WriteToBinary(writer);
        }

        return ms.ToArray();
    }

    private static byte[] CompressMajorRecordBytes(byte[] uncompressedRecord)
    {
        var headerLength = 24;
        var payload = uncompressedRecord.AsSpan(headerLength);

        using var compressedPayload = new MemoryStream();
        Span<byte> decompressedLen = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(decompressedLen, (uint)payload.Length);
        compressedPayload.Write(decompressedLen);
        using (var zlib = new ZLibStream(compressedPayload, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(payload);
        }

        var compressedBytes = compressedPayload.ToArray();
        var result = new byte[headerLength + compressedBytes.Length];
        Buffer.BlockCopy(uncompressedRecord, 0, result, 0, headerLength);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), (uint)compressedBytes.Length);
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(8, 4)) | UdrConstants.CompressedFlag;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), flags);
        Buffer.BlockCopy(compressedBytes, 0, result, headerLength, compressedBytes.Length);
        return result;
    }

    private static byte[] AppendUnknownSubrecord(byte[] uncompressedRecord, string subrecordSig, ReadOnlySpan<byte> content)
    {
        var existingLength = BinaryPrimitives.ReadUInt32LittleEndian(uncompressedRecord.AsSpan(4, 4));
        var addedLength = 6 + content.Length;
        var result = new byte[uncompressedRecord.Length + addedLength];
        Buffer.BlockCopy(uncompressedRecord, 0, result, 0, uncompressedRecord.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), existingLength + (uint)addedLength);

        var offset = uncompressedRecord.Length;
        Encoding.ASCII.GetBytes(subrecordSig).CopyTo(result, offset);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 4, 2), (ushort)content.Length);
        content.CopyTo(result.AsSpan(offset + 6));
        return result;
    }

    [Fact]
    public void SkyrimSemanticRules_ExposesStableSingletonAndValidBuilderAggregator()
    {
        var first = SkyrimSemanticRules.Instance;
        var second = SkyrimSemanticRules.Instance;

        first.ShouldNotBeNull();
        first.ShouldBeSameAs(second);

        var created = SkyrimSemanticRules.CreateRegistry();
        created.ShouldNotBeNull();

        Should.Throw<ArgumentNullException>(() => SkyrimSemanticRules.RegisterAll(null!));
    }

    [Fact]
    public void IsSemanticItm_ClassifiesIdenticalModifiedItpoRevertingAndEmptyChains()
    {
        var adapter = CreateAdapter();
        var linkCache = new SkyrimMod(SkyrimEsm, SkyrimRelease.SkyrimSE).ToImmutableLinkCache();
        var weaponKey = new FormKey(SkyrimEsm, 0x001234);

        var originating = new Weapon(weaponKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "IronSword",
            BasicStats = new WeaponBasicStats { Damage = 7, Value = 25, Weight = 9f }
        };
        var identicalTarget = new Weapon(weaponKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "IronSword",
            BasicStats = new WeaponBasicStats { Damage = 7, Value = 25, Weight = 9f }
        };
        var modifiedTarget = new Weapon(weaponKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "IronSword",
            BasicStats = new WeaponBasicStats { Damage = 12, Value = 25, Weight = 9f }
        };

        // 1. Identical override -> ITM
        adapter.IsSemanticItm(identicalTarget, [originating], linkCache).ShouldBeTrue();

        // 2. Modified override -> NOT ITM
        adapter.IsSemanticItm(modifiedTarget, [originating], linkCache).ShouldBeFalse();

        // 3. ITPO ([M0, M1(modified), Target(matches M1)]) -> preserved (NOT ITM)
        var intermediate = new Weapon(weaponKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "IronSword",
            BasicStats = new WeaponBasicStats { Damage = 12, Value = 25, Weight = 9f }
        };
        adapter.IsSemanticItm(modifiedTarget, [originating, intermediate], linkCache).ShouldBeFalse();

        // 4. Reverting override ([M0, M1(modified), Target(matches M0)]) -> preserved (NOT ITM)
        adapter.IsSemanticItm(identicalTarget, [originating, intermediate], linkCache).ShouldBeFalse();

        // 5. Empty Master override chain -> NOT ITM
        adapter.IsSemanticItm(identicalTarget, [], linkCache).ShouldBeFalse();

        // 6. Null argument validation
        Should.Throw<ArgumentNullException>(() => adapter.IsSemanticItm(null!, [originating], linkCache));
        Should.Throw<ArgumentNullException>(() => adapter.IsSemanticItm(identicalTarget, null!, linkCache));
        Should.Throw<ArgumentNullException>(() => adapter.IsSemanticItm(identicalTarget, [originating], null!));
    }

    [Fact]
    public void EvaluateSemanticItm_PreservesChainMetadataInjectedGuardAndDualSideUnknownSubrecordValidation()
    {
        var adapter = CreateAdapter();
        var linkCache = new SkyrimMod(SkyrimEsm, SkyrimRelease.SkyrimSE).ToImmutableLinkCache();
        var targetPackage = CreateMasterPackage(TargetEsp, SkyrimEsm);
        var masterPackage = CreateMasterPackage(SkyrimEsm);
        var weaponKey = new FormKey(SkyrimEsm, 0x001300);

        var masterWeapon = new Weapon(weaponKey, SkyrimRelease.SkyrimSE) { EditorID = "TestDagger" };
        var targetWeapon = new Weapon(weaponKey, SkyrimRelease.SkyrimSE) { EditorID = "TestDagger" };

        // 1. Clean ITM with valid slices -> IsItm = true
        var validMasterSlice = new RawRecordValidationSlice(
            SkyrimEsm,
            SerializeSingleRecord(masterWeapon, masterPackage),
            GameRelease.SkyrimSE,
            masterPackage,
            SliceRole: ValidationSliceRole.OriginatingMaster);
        var validTargetSlice = new RawRecordValidationSlice(
            TargetEsp,
            SerializeSingleRecord(targetWeapon, targetPackage),
            GameRelease.SkyrimSE,
            targetPackage,
            SliceRole: ValidationSliceRole.Target);

        var cleanResult = adapter.EvaluateSemanticItm(
            new SemanticChainEntry(targetWeapon, TargetEsp, targetPackage, validTargetSlice),
            [new SemanticChainEntry(masterWeapon, SkyrimEsm, masterPackage, validMasterSlice)],
            linkCache);
        cleanResult.IsItm.ShouldBeTrue();
        cleanResult.ConflictAll.ShouldBe(SemanticConflictAll.NoConflict);
        cleanResult.ConflictThis.ShouldBe(SemanticConflictThis.IdenticalToMaster);
        cleanResult.Reason.ShouldBe(SemanticItmDecisionReason.IdenticalToOriginatingMaster);
        cleanResult.Warning.ShouldBeNull();

        // 2. Candidate ITM with unknown subrecord on target slice -> demoted safely with warning!
        var unknownTargetBytes = AppendUnknownSubrecord(
            SerializeSingleRecord(targetWeapon, targetPackage),
            "QXYZ",
            [0xDE, 0xAD, 0xBE, 0xEF]);
        var unknownTargetSlice = validTargetSlice with { RawRecordBytes = unknownTargetBytes };

        var demotedResult = adapter.EvaluateSemanticItm(
            new SemanticChainEntry(targetWeapon, TargetEsp, targetPackage, unknownTargetSlice),
            [new SemanticChainEntry(masterWeapon, SkyrimEsm, masterPackage, validMasterSlice)],
            linkCache);
        demotedResult.IsItm.ShouldBeFalse();
        demotedResult.Reason.ShouldBe(SemanticItmDecisionReason.UnknownSubrecordPreserved);
        demotedResult.Warning.ShouldNotBeNull();
        demotedResult.Warning.Category.ShouldBe(CleaningWarningCategory.UnknownSubrecordPreserved);

        // 3. Injected record (originating Master ModKey != FormKey.ModKey) -> preserved as InjectedRecord
        var injectedResult = adapter.EvaluateSemanticItm(
            new SemanticChainEntry(targetWeapon, TargetEsp, targetPackage),
            [new SemanticChainEntry(masterWeapon, MidMasterEsm, CreateMasterPackage(MidMasterEsm, SkyrimEsm))],
            linkCache);
        injectedResult.IsItm.ShouldBeFalse();
        injectedResult.Reason.ShouldBe(SemanticItmDecisionReason.InjectedRecord);

        // 4. ITPO -> ItpoPreserved
        var changedMid = new Weapon(weaponKey, SkyrimRelease.SkyrimSE) { EditorID = "ChangedDagger" };
        var matchingTarget = new Weapon(weaponKey, SkyrimRelease.SkyrimSE) { EditorID = "ChangedDagger" };
        var itpoResult = adapter.EvaluateSemanticItm(
            new SemanticChainEntry(matchingTarget, TargetEsp, targetPackage),
            [
                new SemanticChainEntry(masterWeapon, SkyrimEsm, masterPackage),
                new SemanticChainEntry(changedMid, MidMasterEsm)
            ],
            linkCache);
        itpoResult.IsItm.ShouldBeFalse();
        itpoResult.Reason.ShouldBe(SemanticItmDecisionReason.ItpoPreserved);
    }

    [Fact]
    public void TryMaterializeRecordFromSlice_Navm_DirectlyMaterializesRichCompressedDeletedAndUnknownSlices()
    {
        var adapter = CreateAdapter();
        var masterPackage = CreateMasterPackage(SkyrimEsm);
        var targetPackage = CreateMasterPackage(TargetEsp, SkyrimEsm);

        var cellKey = new FormKey(SkyrimEsm, 0x000900);
        var doorKey = new FormKey(SkyrimEsm, 0x000901);
        var navmKey = new FormKey(SkyrimEsm, 0x000910);

        var navm = new NavigationMesh(navmKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "TestCellNavmesh",
            Data = new NavigationMeshData
            {
                NavmeshVersion = 12,
                CrcHash = 0x12345678u,
                Parent = new CellNavmeshParent
                {
                    Parent = new FormLink<ICellGetter>(cellKey)
                },
                Vertices =
                [
                    new P3Float(0f, 0f, 0f),
                    new P3Float(100f, 0f, 0f),
                    new P3Float(0f, 100f, 0f)
                ],
                Triangles =
                [
                    new NavmeshTriangle
                    {
                        Vertices = new P3Int16(0, 1, 2),
                        EdgeLink_0_1 = -1,
                        EdgeLink_1_2 = -1,
                        EdgeLink_2_0 = -1
                    }
                ],
                DoorTriangles =
                [
                    new DoorTriangle
                    {
                        TriangleBeforeDoor = 0,
                        Door = new FormLink<IPlacedObjectGetter>(doorKey)
                    }
                ],
                NavmeshGridDivisor = 1,
                MaxDistanceX = 100f,
                MaxDistanceY = 100f,
                Min = new P3Float(0f, 0f, 0f),
                Max = new P3Float(100f, 100f, 0f),
                NavmeshGrid = new byte[4]
            }
        };

        var rawMasterBytes = SerializeSingleRecord(navm, masterPackage);
        var rawTargetBytes = SerializeSingleRecord(navm, targetPackage);

        // 1. Uncompressed Master NAVM slice
        var masterSlice = new RawRecordValidationSlice(
            SkyrimEsm,
            rawMasterBytes,
            GameRelease.SkyrimSE,
            masterPackage,
            SliceRole: ValidationSliceRole.OriginatingMaster);
        adapter.TryMaterializeRecordFromSlice("NAVM", masterSlice, out var materializedMaster, throwOnUnknown: true)
            .ShouldBeTrue();
        var masterNavm = materializedMaster.ShouldBeAssignableTo<INavigationMeshGetter>();
        masterNavm.FormKey.ShouldBe(navmKey);
        masterNavm.EditorID.ShouldBe("TestCellNavmesh");
        masterNavm.Data.ShouldNotBeNull();
        masterNavm.Data.Vertices.Count.ShouldBe(3);
        masterNavm.Data.Triangles.Count.ShouldBe(1);
        masterNavm.Data.DoorTriangles.Count.ShouldBe(1);
        masterNavm.Data.DoorTriangles[0].Door.FormKey.ShouldBe(doorKey);
        var parentCell = masterNavm.Data.Parent.ShouldBeAssignableTo<ICellNavmeshParentGetter>();
        parentCell.Parent.FormKey.ShouldBe(cellKey);

        // 2. Compressed Target NAVM slice
        var compressedTargetBytes = CompressMajorRecordBytes(rawTargetBytes);
        var compressedSlice = new RawRecordValidationSlice(
            TargetEsp,
            compressedTargetBytes,
            GameRelease.SkyrimSE,
            targetPackage,
            SliceRole: ValidationSliceRole.Target);
        adapter.TryMaterializeRecordFromSlice("NAVM", compressedSlice, out var materializedCompressed, throwOnUnknown: true)
            .ShouldBeTrue();
        var compressedNavm = materializedCompressed.ShouldBeAssignableTo<INavigationMeshGetter>();
        compressedNavm.FormKey.ShouldBe(navmKey);
        compressedNavm.IsCompressed.ShouldBeTrue();
        compressedNavm.Data.ShouldNotBeNull();
        compressedNavm.Data.Vertices.Count.ShouldBe(3);
        compressedNavm.Data.DoorTriangles[0].Door.FormKey.ShouldBe(doorKey);

        // 3. Deleted NAVM slice (NVNM stripped)
        var deletedNavm = new NavigationMesh(navmKey, SkyrimRelease.SkyrimSE) { IsDeleted = true };
        var deletedSlice = new RawRecordValidationSlice(
            TargetEsp,
            SerializeSingleRecord(deletedNavm, targetPackage),
            GameRelease.SkyrimSE,
            targetPackage);
        adapter.TryMaterializeRecordFromSlice("NAVM", deletedSlice, out var materializedDeleted, throwOnUnknown: true)
            .ShouldBeTrue();
        var parsedDeletedNavm = materializedDeleted.ShouldBeAssignableTo<INavigationMeshGetter>();
        parsedDeletedNavm.FormKey.ShouldBe(navmKey);
        parsedDeletedNavm.IsDeleted.ShouldBeTrue();

        // 4. Unknown subrecord inside NAVM: throwOnUnknown=true throws SubrecordException; throwOnUnknown=false succeeds
        var unknownNavmBytes = AppendUnknownSubrecord(rawTargetBytes, "QXYZ", [0x01, 0x02, 0x03, 0x04]);
        var unknownSlice = new RawRecordValidationSlice(
            TargetEsp,
            unknownNavmBytes,
            GameRelease.SkyrimSE,
            targetPackage);
        Should.Throw<SubrecordException>(() =>
            adapter.TryMaterializeRecordFromSlice("NAVM", unknownSlice, out _, throwOnUnknown: true));
        adapter.TryMaterializeRecordFromSlice("NAVM", unknownSlice, out var lenientNavm, throwOnUnknown: false)
            .ShouldBeTrue();
        lenientNavm.FormKey.ShouldBe(navmKey);

        // 5. Null slice validation
        Should.Throw<ArgumentNullException>(() =>
            adapter.TryMaterializeRecordFromSlice("NAVM", null!, out _));
    }

    [Fact]
    public void TryMaterializeRecordFromSlice_Navm_BypassesInterleavedCellNavmOverwriteOnBothMasterAndTarget()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        using var provider = services.BuildServiceProvider();

        var adapter = provider.GetRequiredService<IGameAdapterRegistry>().GetAdapter(TargetGame.SkyrimSE);
        var scanner = provider.GetRequiredService<IPluginFrameScanner>();
        var ct = TestContext.Current.CancellationToken;

        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_skyrim_navm_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var masterPath = Path.Combine(tempDir, SkyrimEsm.FileName);
            var cellKey = new FormKey(SkyrimEsm, 0x000A00);
            var navmKey1 = new FormKey(SkyrimEsm, 0x000A01);
            var navmKey2 = new FormKey(SkyrimEsm, 0x000A02);

            var mod = new SkyrimMod(SkyrimEsm, SkyrimRelease.SkyrimSE);
            var cell = new Cell(cellKey, SkyrimRelease.SkyrimSE);
            cell.NavigationMeshes.Add(new NavigationMesh(navmKey1, SkyrimRelease.SkyrimSE) { EditorID = "NavMeshOne" });
            cell.NavigationMeshes.Add(new NavigationMesh(navmKey2, SkyrimRelease.SkyrimSE) { EditorID = "NavMeshTwo" });
            var subBlock = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
            subBlock.Cells.Add(cell);
            var block = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
            block.SubBlocks.Add(subBlock);
            mod.Cells.Records.Add(block);
            mod.WriteToBinary(masterPath);

            var frameIndex = scanner.ScanFile(masterPath, SkyrimEsm.ToPluginKey(), TargetGame.SkyrimSE, ct);
            var masterPackage = SeparatedMasterPackage.Factory(
                GameRelease.SkyrimSE,
                new ModPath(SkyrimEsm, masterPath),
                masterFlagLookup: null);

            var fileBytes = File.ReadAllBytes(masterPath);
            foreach (var (navmKey, expectedEdid) in new[] { (navmKey1, "NavMeshOne"), (navmKey2, "NavMeshTwo") })
            {
                frameIndex.TryGetRecord(SkyrimEsm.ToPluginKey(), navmKey.ID, out var framed).ShouldBeTrue();
                var rawSlice = new ReadOnlyMemory<byte>(fileBytes, (int)framed.StartOffset, (int)(framed.EndOffsetExclusive - framed.StartOffset));
                var slice = new RawRecordValidationSlice(SkyrimEsm, rawSlice, GameRelease.SkyrimSE, masterPackage);

                adapter.TryMaterializeRecordFromSlice("NAVM", slice, out var record, throwOnUnknown: true).ShouldBeTrue();
                var navm = record.ShouldBeAssignableTo<INavigationMeshGetter>();
                navm.FormKey.ShouldBe(navmKey);
                navm.EditorID.ShouldBe(expectedEdid);
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void OpenMasterOverlayAndCreateLinkCache_ResolvesSkyrimRecordsAndRejectsNonSkyrimMods()
    {
        var adapter = CreateAdapter();
        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_skyrim_overlay_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var modPath = Path.Combine(tempDir, SkyrimEsm.FileName);
            var weaponKey = new FormKey(SkyrimEsm, 0x000B01);
            var mod = new SkyrimMod(SkyrimEsm, SkyrimRelease.SkyrimSE);
            mod.Weapons.AddNew(weaponKey).EditorID = "OverlaySword";
            mod.WriteToBinary(modPath);

            using var overlay = adapter.OpenMasterOverlay(new ModPath(SkyrimEsm, modPath));
            var linkCache = adapter.CreateLinkCache(overlay);
            linkCache.TryResolve<IWeaponGetter>(weaponKey, out var resolved).ShouldBeTrue();
            resolved.EditorID.ShouldBe("OverlaySword");

            var foreignMod = Substitute.For<IModGetter>();
            Should.Throw<ArgumentException>(() => adapter.CreateLinkCache(foreignMod));
            Should.Throw<ArgumentNullException>(() => adapter.CreateLinkCache(null!));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SignatureMetadata_MatchesSkyrimSeRules()
    {
        var adapter = CreateAdapter();

        // EditorID chaining: GMST only in Skyrim SE (DFOB is Fallout 4 only)
        adapter.UsesEditorIdChaining("GMST").ShouldBeTrue();
        adapter.UsesEditorIdChaining("DFOB").ShouldBeFalse();
        adapter.UsesEditorIdChaining("WEAP").ShouldBeFalse();
        adapter.UsesEditorIdChaining("").ShouldBeFalse();

        // Repairable placed-ref signatures vs NAVM / non-placed
        foreach (var sig in new[] { "REFR", "ACHR", "ACRE", "PGRE", "PMIS", "PARW", "PBAR", "PBEA", "PCON", "PFLA", "PHZD" })
        {
            adapter.IsUdrEligibleSignature(sig).ShouldBeTrue($"Expected {sig} to be UDR-eligible.");
        }

        adapter.IsUdrEligibleSignature("NAVM").ShouldBeFalse();
        adapter.IsUdrEligibleSignature("CELL").ShouldBeFalse();
        adapter.IsUdrEligibleSignature("WEAP").ShouldBeFalse();
    }

    [Fact]
    public void DirectConstructionAndWarmup_WorkWithoutExternalComparatorFactory()
    {
        var adapter = new SkyrimCleaningAdapter(SkyrimTargetGameDescriptor.Instance);
        adapter.Warmup();
        adapter.Game.ShouldBe(TargetGame.SkyrimSE);
        adapter.DefaultGameRelease.ShouldBe(GameRelease.SkyrimSE);
        adapter.Descriptor.ShouldBeSameAs(SkyrimTargetGameDescriptor.Instance);

        var linkCache = new SkyrimMod(SkyrimEsm, SkyrimRelease.SkyrimSE).ToImmutableLinkCache();
        var key = new FormKey(SkyrimEsm, 0x001555);
        var master = new Weapon(key, SkyrimRelease.SkyrimSE) { EditorID = "DirectSword" };
        var target = new Weapon(key, SkyrimRelease.SkyrimSE) { EditorID = "DirectSword" };

        adapter.IsSemanticItm(target, [master], linkCache).ShouldBeTrue();
    }

    [Fact]
    public async Task CleaningEngine_WithAddAutoQACSkyrim_CleansItmRepairsUdrAndReportsDeletedNavmEndToEnd()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_skyrim_e2e_{Guid.NewGuid():N}");
        var dataDir = Path.Combine(tempDir, "Data");
        Directory.CreateDirectory(dataDir);
        try
        {
            var masterPath = Path.Combine(dataDir, SkyrimEsm.FileName);
            var targetPath = Path.Combine(dataDir, TargetEsp.FileName);

            var staticKey = new FormKey(SkyrimEsm, 0x000801);
            var itmWeaponKey = new FormKey(SkyrimEsm, 0x000802);
            var keptWeaponKey = new FormKey(SkyrimEsm, 0x000803);
            var cellKey = new FormKey(SkyrimEsm, 0x000810);
            var udrRefKey = new FormKey(SkyrimEsm, 0x000811);
            var navmKey = new FormKey(SkyrimEsm, 0x000812);

            var masterMod = new SkyrimMod(SkyrimEsm, SkyrimRelease.SkyrimSE);
            masterMod.Statics.AddNew(staticKey).EditorID = "E2EStatic";
            masterMod.Weapons.AddNew(itmWeaponKey).EditorID = "ItmSword";
            masterMod.Weapons.AddNew(keptWeaponKey).EditorID = "KeptSword";

            var masterRef = new PlacedObject(udrRefKey, SkyrimRelease.SkyrimSE)
            {
                Placement = new Placement
                {
                    Position = new P3Float(10f, 20f, 150f),
                    Rotation = new P3Float(0f, 0f, 0f)
                }
            };
            masterRef.Base.FormKey = staticKey;

            var masterCell = new Cell(cellKey, SkyrimRelease.SkyrimSE);
            masterCell.Temporary.Add(masterRef);
            masterCell.NavigationMeshes.Add(new NavigationMesh(navmKey, SkyrimRelease.SkyrimSE) { EditorID = "E2ENavm" });
            AddInteriorCell(masterMod, masterCell);
            masterMod.WriteToBinary(masterPath);

            var targetMod = new SkyrimMod(TargetEsp, SkyrimRelease.SkyrimSE);
            targetMod.Weapons.Add(new Weapon(itmWeaponKey, SkyrimRelease.SkyrimSE) { EditorID = "ItmSword" });
            targetMod.Weapons.Add(new Weapon(keptWeaponKey, SkyrimRelease.SkyrimSE) { EditorID = "ModifiedKeptSword" });

            var targetCell = new Cell(cellKey, SkyrimRelease.SkyrimSE);
            targetCell.Temporary.Add(new PlacedObject(udrRefKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
            targetCell.NavigationMeshes.Add(new NavigationMesh(navmKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
            AddInteriorCell(targetMod, targetCell);
            targetMod.WriteToBinary(targetPath);

            var services = new ServiceCollection();
            services.AddSingleton<IAppPaths>(CreateIsolatedAppPaths(tempDir));
            services.AddAutoQACCore();
            services.AddAutoQACSkyrim();
            using var provider = services.BuildServiceProvider();

            var engine = provider.GetRequiredService<ICleaningEngine>();
            var report = await engine.ExecuteAsync(
                new CleaningQueueRequest
                {
                    TargetGame = TargetGame.SkyrimSE,
                    DataDirectory = dataDir,
                    Plugins = [TargetEsp.ToPluginKey()],
                    Mode = CleaningMode.LiveClean,
                    CreateBackup = false
                },
                cancellationToken: TestContext.Current.CancellationToken);

            report.FatalError.ShouldBeNull();
            report.WasCancelled.ShouldBeFalse();
            report.CleanedCount.ShouldBe(1);

            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
            result.ItmCount.ShouldBe(1);
            result.UdrCount.ShouldBe(1);
            result.DeletedNavmeshCount.ShouldBe(1);
            result.Warnings.Count(static w => w.Category == CleaningWarningCategory.DeletedNavmesh).ShouldBe(1);

            using var cleanedOverlay = SkyrimMod.CreateFromBinaryOverlay(new ModPath(TargetEsp, targetPath), SkyrimRelease.SkyrimSE);
            cleanedOverlay.Weapons.Count.ShouldBe(1);
            cleanedOverlay.Weapons.Single().EditorID.ShouldBe("ModifiedKeptSword");
            cleanedOverlay.ModHeader.OverriddenForms.ShouldBeNull(); // Plain .esp omits ONAM per SSE EsmAndEslOnly policy

            var cleanedCell = cleanedOverlay.Cells.Records.Single().SubBlocks.Single().Cells.Single();
            var repairedRef = cleanedCell.Temporary.OfType<IPlacedObjectGetter>().Single();
            repairedRef.IsDeleted.ShouldBeFalse();
            repairedRef.Placement!.Position.Z.ShouldBe(UdrConstants.DefaultTemporaryUdrZ);
            repairedRef.EnableParent!.Reference.FormKey.ShouldBe(new FormKey(SkyrimEsm, UdrConstants.PlayerRefFormId));
            cleanedCell.NavigationMeshes.Single().IsDeleted.ShouldBeTrue();
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void AddInteriorCell(SkyrimMod mod, Cell cell)
    {
        var subBlock = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        subBlock.Cells.Add(cell);
        var block = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        block.SubBlocks.Add(subBlock);
        mod.Cells.Records.Add(block);
    }
}
