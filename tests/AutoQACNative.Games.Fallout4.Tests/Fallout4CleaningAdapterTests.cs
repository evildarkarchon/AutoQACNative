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
using AutoQACNative.Games.Fallout4;
using AutoQACNative.Games.Fallout4.SemanticRules;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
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

public sealed class Fallout4CleaningAdapterTests
{
    private static readonly ModKey Fallout4Esm = ModKey.FromNameAndExtension("Fallout4.esm");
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
        services.AddAutoQACFallout4();
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IGameAdapterRegistry>().GetAdapter(TargetGame.Fallout4);
    }

    private static IReadOnlySeparatedMasterPackage CreateMasterPackage(ModKey currentMod, params ModKey[] masters)
    {
        var collection = new MasterReferenceCollection(
            currentMod,
            masters.Select(static m => (IMasterReferenceGetter)new MasterReference { Master = m }));
        return SeparatedMasterPackage.Factory(
            GameRelease.Fallout4,
            currentMod,
            MasterStyle.Full,
            collection,
            masterFlagLookup: null);
    }

    private static byte[] SerializeSingleRecord(MajorRecord record, IReadOnlySeparatedMasterPackage masterPackage)
    {
        var bundle = new WritingBundle(GameConstants.Get(GameRelease.Fallout4))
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
        const int headerLength = 24;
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
    public void Fallout4SemanticRules_ExposesStableSingletonAndValidBuilderAggregator()
    {
        var first = Fallout4SemanticRules.Instance;
        var second = Fallout4SemanticRules.Instance;

        first.ShouldNotBeNull();
        first.ShouldBeSameAs(second);

        var created = Fallout4SemanticRules.CreateRegistry();
        created.ShouldNotBeNull();

        Should.Throw<ArgumentNullException>(() => Fallout4SemanticRules.RegisterAll(null!));
    }

    [Fact]
    public void IsSemanticItm_ClassifiesIdenticalModifiedItpoRevertingAndEmptyChains()
    {
        var adapter = CreateAdapter();
        var linkCache = new Fallout4Mod(Fallout4Esm, Fallout4Release.Fallout4).ToImmutableLinkCache();
        var weaponKey = new FormKey(Fallout4Esm, 0x001234);

        var originating = new Weapon(weaponKey, Fallout4Release.Fallout4)
        {
            EditorID = "PipePistol",
            BaseDamage = 13,
            Value = 20,
            Weight = 2.3f
        };
        var identicalTarget = new Weapon(weaponKey, Fallout4Release.Fallout4)
        {
            EditorID = "PipePistol",
            BaseDamage = 13,
            Value = 20,
            Weight = 2.3f
        };
        var modifiedTarget = new Weapon(weaponKey, Fallout4Release.Fallout4)
        {
            EditorID = "PipePistol",
            BaseDamage = 25,
            Value = 20,
            Weight = 2.3f
        };

        // 1. Identical override -> ITM
        adapter.IsSemanticItm(identicalTarget, [originating], linkCache).ShouldBeTrue();

        // 2. Modified override -> NOT ITM
        adapter.IsSemanticItm(modifiedTarget, [originating], linkCache).ShouldBeFalse();

        // 3. ITPO ([M0, M1(modified), Target(matches M1)]) -> preserved (NOT ITM)
        var intermediate = new Weapon(weaponKey, Fallout4Release.Fallout4)
        {
            EditorID = "PipePistol",
            BaseDamage = 25,
            Value = 20,
            Weight = 2.3f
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
        var linkCache = new Fallout4Mod(Fallout4Esm, Fallout4Release.Fallout4).ToImmutableLinkCache();
        var targetPackage = CreateMasterPackage(TargetEsp, Fallout4Esm);
        var masterPackage = CreateMasterPackage(Fallout4Esm);
        var weaponKey = new FormKey(Fallout4Esm, 0x001300);

        var masterWeapon = new Weapon(weaponKey, Fallout4Release.Fallout4) { EditorID = "TestLaserRifle" };
        var targetWeapon = new Weapon(weaponKey, Fallout4Release.Fallout4) { EditorID = "TestLaserRifle" };

        // 1. Clean ITM with valid slices -> IsItm = true
        var validMasterSlice = new RawRecordValidationSlice(
            Fallout4Esm,
            SerializeSingleRecord(masterWeapon, masterPackage),
            GameRelease.Fallout4,
            masterPackage,
            SliceRole: ValidationSliceRole.OriginatingMaster);
        var validTargetSlice = new RawRecordValidationSlice(
            TargetEsp,
            SerializeSingleRecord(targetWeapon, targetPackage),
            GameRelease.Fallout4,
            targetPackage,
            SliceRole: ValidationSliceRole.Target);

        var cleanResult = adapter.EvaluateSemanticItm(
            new SemanticChainEntry(targetWeapon, TargetEsp, targetPackage, validTargetSlice),
            [new SemanticChainEntry(masterWeapon, Fallout4Esm, masterPackage, validMasterSlice)],
            linkCache);
        cleanResult.IsItm.ShouldBeTrue();
        cleanResult.ConflictAll.ShouldBe(SemanticConflictAll.NoConflict);
        cleanResult.ConflictThis.ShouldBe(SemanticConflictThis.IdenticalToMaster);
        cleanResult.Reason.ShouldBe(SemanticItmDecisionReason.IdenticalToOriginatingMaster);
        cleanResult.Warning.ShouldBeNull();

        // 2. Candidate ITM with unknown subrecord on target slice -> demoted safely with warning
        var unknownTargetBytes = AppendUnknownSubrecord(
            SerializeSingleRecord(targetWeapon, targetPackage),
            "QXYZ",
            [0xDE, 0xAD, 0xBE, 0xEF]);
        var unknownTargetSlice = validTargetSlice with { RawRecordBytes = unknownTargetBytes };

        var demotedResult = adapter.EvaluateSemanticItm(
            new SemanticChainEntry(targetWeapon, TargetEsp, targetPackage, unknownTargetSlice),
            [new SemanticChainEntry(masterWeapon, Fallout4Esm, masterPackage, validMasterSlice)],
            linkCache);
        demotedResult.IsItm.ShouldBeFalse();
        demotedResult.Reason.ShouldBe(SemanticItmDecisionReason.UnknownSubrecordPreserved);
        demotedResult.Warning.ShouldNotBeNull();
        demotedResult.Warning.Category.ShouldBe(CleaningWarningCategory.UnknownSubrecordPreserved);

        // 3. Injected record (originating Master ModKey != FormKey.ModKey) -> preserved as InjectedRecord
        var injectedResult = adapter.EvaluateSemanticItm(
            new SemanticChainEntry(targetWeapon, TargetEsp, targetPackage),
            [new SemanticChainEntry(masterWeapon, MidMasterEsm, CreateMasterPackage(MidMasterEsm, Fallout4Esm))],
            linkCache);
        injectedResult.IsItm.ShouldBeFalse();
        injectedResult.Reason.ShouldBe(SemanticItmDecisionReason.InjectedRecord);

        // 4. ITPO -> ItpoPreserved
        var changedMid = new Weapon(weaponKey, Fallout4Release.Fallout4) { EditorID = "ChangedLaserRifle" };
        var matchingTarget = new Weapon(weaponKey, Fallout4Release.Fallout4) { EditorID = "ChangedLaserRifle" };
        var itpoResult = adapter.EvaluateSemanticItm(
            new SemanticChainEntry(matchingTarget, TargetEsp, targetPackage),
            [
                new SemanticChainEntry(masterWeapon, Fallout4Esm, masterPackage),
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
        var masterPackage = CreateMasterPackage(Fallout4Esm);
        var targetPackage = CreateMasterPackage(TargetEsp, Fallout4Esm);

        var cellKey = new FormKey(Fallout4Esm, 0x000900);
        var doorKey = new FormKey(Fallout4Esm, 0x000901);
        var navmKey = new FormKey(Fallout4Esm, 0x000910);

        var navm = new NavigationMesh(navmKey, Fallout4Release.Fallout4)
        {
            EditorID = "Fo4TestCellNavmesh",
            NavmeshGeometry = new NavmeshGeometry
            {
                NavmeshVersion = 15,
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
                GridSize = 1,
                GridMaxDistance = new P2Float(100f, 100f),
                GridMin = new P3Float(0f, 0f, 0f),
                GridMax = new P3Float(100f, 100f, 0f),
                GridArrays = new NavmeshGridArray()
            }
        };

        var rawMasterBytes = SerializeSingleRecord(navm, masterPackage);
        var rawTargetBytes = SerializeSingleRecord(navm, targetPackage);

        // 1. Uncompressed Master NAVM slice
        var masterSlice = new RawRecordValidationSlice(
            Fallout4Esm,
            rawMasterBytes,
            GameRelease.Fallout4,
            masterPackage,
            SliceRole: ValidationSliceRole.OriginatingMaster);
        adapter.TryMaterializeRecordFromSlice("NAVM", masterSlice, out var materializedMaster, throwOnUnknown: true)
            .ShouldBeTrue();
        var masterNavm = materializedMaster.ShouldBeAssignableTo<INavigationMeshGetter>();
        masterNavm.FormKey.ShouldBe(navmKey);
        masterNavm.EditorID.ShouldBe("Fo4TestCellNavmesh");
        masterNavm.NavmeshGeometry.ShouldNotBeNull();
        masterNavm.NavmeshGeometry.Vertices.Count.ShouldBe(3);
        masterNavm.NavmeshGeometry.Triangles.Count.ShouldBe(1);
        masterNavm.NavmeshGeometry.DoorTriangles.Count.ShouldBe(1);
        masterNavm.NavmeshGeometry.DoorTriangles[0].Door.FormKey.ShouldBe(doorKey);
        var parentCell = masterNavm.NavmeshGeometry.Parent.ShouldBeAssignableTo<ICellNavmeshParentGetter>();
        parentCell.Parent.FormKey.ShouldBe(cellKey);

        // 2. Compressed Target NAVM slice
        var compressedTargetBytes = CompressMajorRecordBytes(rawTargetBytes);
        var compressedSlice = new RawRecordValidationSlice(
            TargetEsp,
            compressedTargetBytes,
            GameRelease.Fallout4,
            targetPackage,
            SliceRole: ValidationSliceRole.Target);
        adapter.TryMaterializeRecordFromSlice("NAVM", compressedSlice, out var materializedCompressed, throwOnUnknown: true)
            .ShouldBeTrue();
        var compressedNavm = materializedCompressed.ShouldBeAssignableTo<INavigationMeshGetter>();
        compressedNavm.FormKey.ShouldBe(navmKey);
        compressedNavm.IsCompressed.ShouldBeTrue();
        compressedNavm.NavmeshGeometry.ShouldNotBeNull();
        compressedNavm.NavmeshGeometry.Vertices.Count.ShouldBe(3);
        compressedNavm.NavmeshGeometry.DoorTriangles[0].Door.FormKey.ShouldBe(doorKey);

        // 3. Deleted NAVM slice (NVNM stripped)
        var deletedNavm = new NavigationMesh(navmKey, Fallout4Release.Fallout4) { IsDeleted = true };
        var deletedSlice = new RawRecordValidationSlice(
            TargetEsp,
            SerializeSingleRecord(deletedNavm, targetPackage),
            GameRelease.Fallout4,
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
            GameRelease.Fallout4,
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
    public void TryMaterializeRecordFromSlice_Navm_BypassesInterleavedCellNavmOverwriteOnRawPlugin()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACFallout4();
        using var provider = services.BuildServiceProvider();

        var adapter = provider.GetRequiredService<IGameAdapterRegistry>().GetAdapter(TargetGame.Fallout4);
        var scanner = provider.GetRequiredService<IPluginFrameScanner>();
        var ct = TestContext.Current.CancellationToken;

        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_fo4_navm_interleaved_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // Construct raw binary plugin with interleaved NAVM -> REFR -> NAVM inside CellTemporaryChildren (GRUP 9)
            // which triggers Mutagen's CellBinaryOverlay.CustomEnd overwrite bug (dropping NavMeshOne from cell.NavigationMeshes).
            var masterPath = Path.Combine(tempDir, Fallout4Esm.FileName);
            var masterPackage = CreateMasterPackage(Fallout4Esm);

            const uint cellId = 0x0000_0A00u;
            var navmKey1 = new FormKey(Fallout4Esm, 0x000A01);
            var refKey = new FormKey(Fallout4Esm, 0x000A02);
            var navmKey2 = new FormKey(Fallout4Esm, 0x000A03);

            var navm1Bytes = SerializeSingleRecord(new NavigationMesh(navmKey1, Fallout4Release.Fallout4) { EditorID = "NavMeshOne" }, masterPackage);
            var refBytes = SerializeSingleRecord(new PlacedObject(refKey, Fallout4Release.Fallout4), masterPackage);
            var navm2Bytes = SerializeSingleRecord(new NavigationMesh(navmKey2, Fallout4Release.Fallout4) { EditorID = "NavMeshTwo" }, masterPackage);

            var cellBytes = BuildMajorRecord("CELL", cellId);
            var tempGrup = BuildGrup(9, cellId, navm1Bytes, refBytes, navm2Bytes);
            var cellChildren = BuildGrup(6, cellId, tempGrup);
            var subBlock = BuildGrup(3, 0u, cellBytes, cellChildren);
            var block = BuildGrup(2, 0u, subBlock);
            var cellTop = BuildTopLevelGrup("CELL", block);

            var tes4 = BuildTes4(flags: 0x0000_0001u, numRecords: 8u);
            var rawPlugin = Combine(tes4, cellTop);
            File.WriteAllBytes(masterPath, rawPlugin);

            // Prove Mutagen's CellBinaryOverlay drops NavMeshOne while RecordLocator + TryMaterializeRecordFromSlice recovers BOTH!
            using (var overlay = Fallout4Mod.CreateFromBinaryOverlay(new ModPath(Fallout4Esm, masterPath), Fallout4Release.Fallout4))
            {
                var overlayCell = overlay.Cells.Records.Single().SubBlocks.Single().Cells.Single();
                overlayCell.NavigationMeshes.Count.ShouldBe(1);
                overlayCell.NavigationMeshes[0].FormKey.ShouldBe(navmKey2);
            }

            var frameIndex = scanner.ScanFile(masterPath, Fallout4Esm.ToPluginKey(), TargetGame.Fallout4, ct);
            var filePackage = SeparatedMasterPackage.Factory(
                GameRelease.Fallout4,
                new ModPath(Fallout4Esm, masterPath),
                masterFlagLookup: null);

            foreach (var (navmKey, expectedEdid) in new[] { (navmKey1, "NavMeshOne"), (navmKey2, "NavMeshTwo") })
            {
                frameIndex.TryGetRecord(Fallout4Esm.ToPluginKey(), navmKey.ID, out var framed).ShouldBeTrue();
                var rawSlice = new ReadOnlyMemory<byte>(rawPlugin, (int)framed.StartOffset, (int)(framed.EndOffsetExclusive - framed.StartOffset));
                var slice = new RawRecordValidationSlice(Fallout4Esm, rawSlice, GameRelease.Fallout4, filePackage);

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
    public void OpenMasterOverlayAndCreateLinkCache_ResolvesFallout4RecordsAndRejectsNonFallout4Mods()
    {
        var adapter = CreateAdapter();
        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_fo4_overlay_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var modPath = Path.Combine(tempDir, Fallout4Esm.FileName);
            var weaponKey = new FormKey(Fallout4Esm, 0x000B01);
            var mod = new Fallout4Mod(Fallout4Esm, Fallout4Release.Fallout4);
            mod.Weapons.AddNew(weaponKey).EditorID = "OverlayPipeRifle";
            mod.WriteToBinary(modPath);

            using var overlay = adapter.OpenMasterOverlay(new ModPath(Fallout4Esm, modPath));
            var linkCache = adapter.CreateLinkCache(overlay);
            linkCache.TryResolve<IWeaponGetter>(weaponKey, out var resolved).ShouldBeTrue();
            resolved.EditorID.ShouldBe("OverlayPipeRifle");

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
    public void SignatureMetadata_MatchesFallout4Rules()
    {
        var adapter = CreateAdapter();

        // EditorID chaining: both GMST and DFOB in Fallout 4
        adapter.UsesEditorIdChaining("GMST").ShouldBeTrue();
        adapter.UsesEditorIdChaining("DFOB").ShouldBeTrue();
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
        adapter.IsUdrEligibleSignature("QUST").ShouldBeFalse();
    }

    [Fact]
    public void DirectConstructionAndWarmup_WorkWithoutExternalComparatorFactory()
    {
        var adapter = new Fallout4CleaningAdapter(Fallout4TargetGameDescriptor.Instance);
        adapter.Warmup();
        adapter.Game.ShouldBe(TargetGame.Fallout4);
        adapter.DefaultGameRelease.ShouldBe(GameRelease.Fallout4);
        adapter.Descriptor.ShouldBeSameAs(Fallout4TargetGameDescriptor.Instance);

        var linkCache = new Fallout4Mod(Fallout4Esm, Fallout4Release.Fallout4).ToImmutableLinkCache();
        var key = new FormKey(Fallout4Esm, 0x001555);
        var master = new Weapon(key, Fallout4Release.Fallout4) { EditorID = "DirectPistol" };
        var target = new Weapon(key, Fallout4Release.Fallout4) { EditorID = "DirectPistol" };

        adapter.IsSemanticItm(target, [master], linkCache).ShouldBeTrue();
    }

    [Fact]
    public void OrphanedQuestChildren_SuppressesSyntheticQuestInEnumerationAndLinkCacheWhilePreservingRealQuestsAndChildren()
    {
        var adapter = CreateAdapter();
        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_fo4_orphan_qust_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var pluginPath = Path.Combine(tempDir, TargetEsp.FileName);
            var targetPackage = CreateMasterPackage(TargetEsp, Fallout4Esm);

            var orphanQuestKey = new FormKey(Fallout4Esm, 0x000802);
            var orphanDialKey = new FormKey(Fallout4Esm, 0x000810);
            var realQuestKey = new FormKey(Fallout4Esm, 0x000801);
            var realEmptyQuestKey = new FormKey(Fallout4Esm, 0x000803);
            var realCompressedQuestKey = new FormKey(Fallout4Esm, 0x000804);
            var realPartialQuestKey = new FormKey(Fallout4Esm, 0x000805);

            var orphanDialBytes = SerializeSingleRecord(
                new DialogTopic(orphanDialKey, Fallout4Release.Fallout4) { EditorID = "OrphanChildTopic" },
                targetPackage);
            var orphanQuestChildren = BuildGrup(10, orphanQuestKey.ID, orphanDialBytes);

            var realQuestBytes = SerializeSingleRecord(
                new Quest(realQuestKey, Fallout4Release.Fallout4) { EditorID = "RealQuest" },
                targetPackage);
            var realEmptyQuestBytes = BuildMajorRecord("QUST", realEmptyQuestKey.ID);
            var realCompressedQuestBytes = CompressMajorRecordBytes(
                SerializeSingleRecord(
                    new Quest(realCompressedQuestKey, Fallout4Release.Fallout4) { EditorID = "CompressedQuest" },
                    targetPackage));
            var realPartialQuestBytes = BuildMajorRecord(
                "QUST",
                realPartialQuestKey.ID,
                flags: FramedRecord.PartialFormFlagMask);

            // Orphaned QuestChildren placed before genuine QUST records so Mutagen materializes both.
            var qustTop = BuildTopLevelGrup(
                "QUST",
                orphanQuestChildren,
                realQuestBytes,
                realEmptyQuestBytes,
                realCompressedQuestBytes,
                realPartialQuestBytes);
            var tes4 = BuildTes4(flags: 0u, numRecords: 7u, Fallout4Esm.FileName);
            File.WriteAllBytes(pluginPath, Combine(tes4, qustTop));

            using var overlay = adapter.OpenMasterOverlay(new ModPath(TargetEsp, pluginPath));

            // Confirm upstream Mutagen indeed synthesizes a phantom Quest for the orphaned QuestChildren GRUP.
            var rawFo4Overlay = overlay.ShouldBeAssignableTo<IFallout4ModGetter>();
            rawFo4Overlay.Quests.Select(static q => q.FormKey).ShouldContain(orphanQuestKey);

            // 1. Adapter enumeration must suppress the synthetic QUST while keeping all genuine QUSTs AND child DIALs.
            var enumerated = adapter.EnumerateTopLevelGroupRecords(overlay, "QUST").ToList();
            var enumeratedQuests = enumerated.OfType<IQuestGetter>().Select(static q => q.FormKey).ToList();
            enumeratedQuests.ShouldNotContain(orphanQuestKey);
            enumeratedQuests.ShouldContain(realQuestKey);
            enumeratedQuests.ShouldContain(realEmptyQuestKey);
            enumeratedQuests.ShouldContain(realCompressedQuestKey);
            enumeratedQuests.ShouldContain(realPartialQuestKey);

            var enumeratedTopics = enumerated.OfType<IDialogTopicGetter>().Select(static d => d.FormKey).ToList();
            enumeratedTopics.ShouldContain(orphanDialKey);

            // 2. Adapter LinkCache must suppress the synthetic QUST across generic, typed, ResolveAll, and SimpleContext APIs,
            //    while resolving all genuine QUSTs (including empty, compressed, and PartialForm) and orphaned child DIALs.
            var linkCache = adapter.CreateLinkCache(overlay);
            linkCache.TryResolve<IQuestGetter>(orphanQuestKey, out _).ShouldBeFalse();
            linkCache.TryResolve(orphanQuestKey, typeof(IQuestGetter), out _).ShouldBeFalse();
            linkCache.TryResolveSimpleContext<IQuestGetter>(orphanQuestKey, out _).ShouldBeFalse();
            linkCache.TryResolveSimpleContext(orphanQuestKey, typeof(IQuestGetter), out _).ShouldBeFalse();
            linkCache.ResolveAll<IQuestGetter>(orphanQuestKey).ShouldBeEmpty();
            linkCache.ResolveAll(orphanQuestKey, typeof(IQuestGetter)).ShouldBeEmpty();
            linkCache.TryResolveIdentifier<IQuestGetter>(orphanQuestKey, out _).ShouldBeFalse();
            linkCache.TryResolveIdentifier(orphanQuestKey, typeof(IQuestGetter), out _).ShouldBeFalse();
            linkCache.WinningOverrides<IQuestGetter>().Select(static q => q.FormKey).ShouldNotContain(orphanQuestKey);
            linkCache.WinningOverrides(typeof(IQuestGetter)).Select(static q => q.FormKey).ShouldNotContain(orphanQuestKey);
            linkCache.AllIdentifiers<IQuestGetter>().Select(static id => id.FormKey).ShouldNotContain(orphanQuestKey);
            linkCache.AllIdentifiers(typeof(IQuestGetter)).Select(static id => id.FormKey).ShouldNotContain(orphanQuestKey);

            linkCache.TryResolve<IQuestGetter>(realQuestKey, out var resolvedReal).ShouldBeTrue();
            resolvedReal.EditorID.ShouldBe("RealQuest");
            linkCache.TryResolve<IQuestGetter>(realEmptyQuestKey, out _).ShouldBeTrue();
            linkCache.TryResolve<IQuestGetter>(realCompressedQuestKey, out var resolvedCompressed).ShouldBeTrue();
            resolvedCompressed.EditorID.ShouldBe("CompressedQuest");
            linkCache.TryResolve<IQuestGetter>(realPartialQuestKey, out var resolvedPartial).ShouldBeTrue();
            ((uint)resolvedPartial.MajorRecordFlagsRaw & FramedRecord.PartialFormFlagMask).ShouldNotBe(0u);

            linkCache.TryResolve<IDialogTopicGetter>(orphanDialKey, out var resolvedChild).ShouldBeTrue();
            resolvedChild.EditorID.ShouldBe("OrphanChildTopic");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CleaningEngine_OrphanedQuestChildren_CleansItmChildAndPreservesGroupType10WithoutSynthesizingEmptyQuest()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_fo4_q10_partial_{Guid.NewGuid():N}");
        var dataDir = Path.Combine(tempDir, "Data");
        Directory.CreateDirectory(dataDir);
        try
        {
            var masterPath = Path.Combine(dataDir, Fallout4Esm.FileName);
            var targetPath = Path.Combine(dataDir, TargetEsp.FileName);

            var questKey = new FormKey(Fallout4Esm, 0x000802);
            var itmDialKey = new FormKey(Fallout4Esm, 0x000810);
            var keptDialKey = new FormKey(Fallout4Esm, 0x000811);

            var masterMod = new Fallout4Mod(Fallout4Esm, Fallout4Release.Fallout4);
            var masterQuest = masterMod.Quests.AddNew(questKey);
            masterQuest.EditorID = "BaseMainQuest";
            masterQuest.DialogTopics.Add(new DialogTopic(itmDialKey, Fallout4Release.Fallout4) { EditorID = "ItmQuestTopic" });
            masterQuest.DialogTopics.Add(new DialogTopic(keptDialKey, Fallout4Release.Fallout4) { EditorID = "KeptQuestTopic" });
            masterMod.WriteToBinary(masterPath);

            // Target has ONLY an orphaned QuestChildren GRUP(10, label=0x000802) with 1 ITM DIAL + 1 modified DIAL and NO QUST record!
            var targetPackage = CreateMasterPackage(TargetEsp, Fallout4Esm);
            var itmDialBytes = SerializeSingleRecord(
                new DialogTopic(itmDialKey, Fallout4Release.Fallout4) { EditorID = "ItmQuestTopic" },
                targetPackage);
            var keptDialBytes = SerializeSingleRecord(
                new DialogTopic(keptDialKey, Fallout4Release.Fallout4) { EditorID = "ModifiedQuestTopic" },
                targetPackage);
            var orphanChildren = BuildGrup(10, questKey.ID, itmDialBytes, keptDialBytes);
            var qustTop = BuildTopLevelGrup("QUST", orphanChildren);
            var tes4 = BuildTes4(flags: 0u, numRecords: 4u, Fallout4Esm.FileName);
            File.WriteAllBytes(targetPath, Combine(tes4, qustTop));

            var services = new ServiceCollection();
            services.AddSingleton<IAppPaths>(CreateIsolatedAppPaths(tempDir));
            services.AddAutoQACCore();
            services.AddAutoQACFallout4();
            using var provider = services.BuildServiceProvider();

            var engine = provider.GetRequiredService<ICleaningEngine>();
            var scanner = provider.GetRequiredService<IPluginFrameScanner>();
            var ct = TestContext.Current.CancellationToken;

            var report = await engine.ExecuteAsync(
                new CleaningQueueRequest
                {
                    TargetGame = TargetGame.Fallout4,
                    DataDirectory = dataDir,
                    Plugins = [TargetEsp.ToPluginKey()],
                    Mode = CleaningMode.LiveClean,
                    CreateBackup = false
                },
                cancellationToken: ct);

            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
            result.ItmCount.ShouldBe(1);
            result.UdrCount.ShouldBe(0);

            // Rescan cleaned bytes with RecordLocatorFrameScanner: ZERO synthetic QUST synthesized on disk!
            var cleanedFrame = scanner.ScanFile(targetPath, TargetEsp.ToPluginKey(), TargetGame.Fallout4, ct);
            cleanedFrame.Records.Count.ShouldBe(1);
            cleanedFrame.Records[0].Identity.Signature.ShouldBe("DIAL");
            cleanedFrame.Records[0].Identity.FormId.ShouldBe(keptDialKey.ID);
            cleanedFrame.Records.Any(static r => r.Identity.Signature == "QUST").ShouldBeFalse();

            var orphanGroup = cleanedFrame.Groups.Single(static g => g.GroupType == PluginGroupType.QuestChildren);
            orphanGroup.IsOrphanedQuestChildren.ShouldBeTrue();
            orphanGroup.ParentRecordIndex.ShouldBeNull();
            orphanGroup.ParentFormKey.ShouldBe(new PluginFormKey(Fallout4Esm.ToPluginKey(), questKey.ID));
            orphanGroup.DirectChildRecordIndices.Count.ShouldBe(1);

            // Always-on FO4 ONAM includes surviving DIAL override and drops removed ITM DIAL.
            using var cleanedOverlay = Fallout4Mod.CreateFromBinaryOverlay(new ModPath(TargetEsp, targetPath), Fallout4Release.Fallout4);
            cleanedOverlay.ModHeader.OverriddenForms.ShouldNotBeNull();
            cleanedOverlay.ModHeader.OverriddenForms.Select(static f => f.FormKey.ID).ShouldBe([keptDialKey.ID]);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CleaningEngine_OrphanedQuestChildren_PrunesEmptyGroupType10AndTopLevelQustWhenAllChildrenAreItms()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_fo4_q10_prune_{Guid.NewGuid():N}");
        var dataDir = Path.Combine(tempDir, "Data");
        Directory.CreateDirectory(dataDir);
        try
        {
            var masterPath = Path.Combine(dataDir, Fallout4Esm.FileName);
            var targetPath = Path.Combine(dataDir, TargetEsp.FileName);

            var questKey = new FormKey(Fallout4Esm, 0x000802);
            var itmDialKey = new FormKey(Fallout4Esm, 0x000810);

            var masterMod = new Fallout4Mod(Fallout4Esm, Fallout4Release.Fallout4);
            var masterQuest = masterMod.Quests.AddNew(questKey);
            masterQuest.EditorID = "BaseMainQuest";
            masterQuest.DialogTopics.Add(new DialogTopic(itmDialKey, Fallout4Release.Fallout4) { EditorID = "OnlyItmTopic" });
            masterMod.WriteToBinary(masterPath);

            var targetPackage = CreateMasterPackage(TargetEsp, Fallout4Esm);
            var itmDialBytes = SerializeSingleRecord(
                new DialogTopic(itmDialKey, Fallout4Release.Fallout4) { EditorID = "OnlyItmTopic" },
                targetPackage);
            var orphanChildren = BuildGrup(10, questKey.ID, itmDialBytes);
            var qustTop = BuildTopLevelGrup("QUST", orphanChildren);
            var tes4 = BuildTes4(flags: 0u, numRecords: 3u, Fallout4Esm.FileName);
            File.WriteAllBytes(targetPath, Combine(tes4, qustTop));

            var services = new ServiceCollection();
            services.AddSingleton<IAppPaths>(CreateIsolatedAppPaths(tempDir));
            services.AddAutoQACCore();
            services.AddAutoQACFallout4();
            using var provider = services.BuildServiceProvider();

            var engine = provider.GetRequiredService<ICleaningEngine>();
            var scanner = provider.GetRequiredService<IPluginFrameScanner>();
            var ct = TestContext.Current.CancellationToken;

            var report = await engine.ExecuteAsync(
                new CleaningQueueRequest
                {
                    TargetGame = TargetGame.Fallout4,
                    DataDirectory = dataDir,
                    Plugins = [TargetEsp.ToPluginKey()],
                    Mode = CleaningMode.LiveClean,
                    CreateBackup = false
                },
                cancellationToken: ct);

            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
            result.ItmCount.ShouldBe(1);
            result.EmptyGroupsRemoved.ShouldBe(2); // Orphaned QuestChildren(10) + top-level GRUP(QUST)

            var cleanedFrame = scanner.ScanFile(targetPath, TargetEsp.ToPluginKey(), TargetGame.Fallout4, ct);
            cleanedFrame.Records.ShouldBeEmpty();
            cleanedFrame.Groups.ShouldBeEmpty();
            cleanedFrame.Header.OriginalHedrNumRecords.ShouldBe(0u);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CleaningEngine_IntermediateMasterWithOrphanedQuestChildren_DoesNotPolluteQuestItmOverrideChain()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_fo4_q10_midmaster_{Guid.NewGuid():N}");
        var dataDir = Path.Combine(tempDir, "Data");
        Directory.CreateDirectory(dataDir);
        try
        {
            var basePath = Path.Combine(dataDir, Fallout4Esm.FileName);
            var midPath = Path.Combine(dataDir, MidMasterEsm.FileName);
            var targetPath = Path.Combine(dataDir, TargetEsp.FileName);

            var questKey = new FormKey(Fallout4Esm, 0x000802);
            var dialKey = new FormKey(Fallout4Esm, 0x000810);

            // Base Master defines real QUST 0x000802 (no children in base so QUST comparison stays purely on QUST fields).
            var baseMod = new Fallout4Mod(Fallout4Esm, Fallout4Release.Fallout4);
            baseMod.Quests.AddNew(questKey).EditorID = "BaseQuestWithOrphanedMidMaster";
            baseMod.WriteToBinary(basePath);

            // Intermediate Master has ONLY an orphaned QuestChildren GRUP(10, label=0x000802) modifying a child DIAL,
            // with NO QUST major record on disk. Without synthetic-QUST suppression in CreateLinkCache, Mutagen would
            // inject a fake empty QUST into MidMaster.esm's override chain and misclassify Target's ITM QUST as a conflict!
            var midPackage = CreateMasterPackage(MidMasterEsm, Fallout4Esm);
            var midDialBytes = SerializeSingleRecord(
                new DialogTopic(dialKey, Fallout4Release.Fallout4) { EditorID = "MidMasterOrphanDial" },
                midPackage);
            var midOrphanChildren = BuildGrup(10, questKey.ID, midDialBytes);
            var midQustTop = BuildTopLevelGrup("QUST", midOrphanChildren);
            var midTes4 = BuildTes4(flags: 0x0000_0001u, numRecords: 3u, Fallout4Esm.FileName);
            File.WriteAllBytes(midPath, Combine(midTes4, midQustTop));

            // Target depends on Fallout4.esm + MidMaster.esm and contains an identical QUST 0x000802 override (true ITM!).
            var targetPackage = CreateMasterPackage(TargetEsp, Fallout4Esm, MidMasterEsm);
            var targetQuestBytes = SerializeSingleRecord(
                new Quest(questKey, Fallout4Release.Fallout4) { EditorID = "BaseQuestWithOrphanedMidMaster" },
                targetPackage);
            var targetQustTop = BuildTopLevelGrup("QUST", targetQuestBytes);
            var targetTes4 = BuildTes4(flags: 0u, numRecords: 2u, Fallout4Esm.FileName, MidMasterEsm.FileName);
            File.WriteAllBytes(targetPath, Combine(targetTes4, targetQustTop));

            var services = new ServiceCollection();
            services.AddSingleton<IAppPaths>(CreateIsolatedAppPaths(tempDir));
            services.AddAutoQACCore();
            services.AddAutoQACFallout4();
            using var provider = services.BuildServiceProvider();

            var engine = provider.GetRequiredService<ICleaningEngine>();
            var scanner = provider.GetRequiredService<IPluginFrameScanner>();
            var ct = TestContext.Current.CancellationToken;

            var report = await engine.ExecuteAsync(
                new CleaningQueueRequest
                {
                    TargetGame = TargetGame.Fallout4,
                    DataDirectory = dataDir,
                    Plugins = [TargetEsp.ToPluginKey()],
                    Mode = CleaningMode.LiveClean,
                    CreateBackup = false
                },
                cancellationToken: ct);

            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
            result.ItmCount.ShouldBe(1);

            var cleanedFrame = scanner.ScanFile(targetPath, TargetEsp.ToPluginKey(), TargetGame.Fallout4, ct);
            cleanedFrame.Records.ShouldBeEmpty();
            cleanedFrame.Groups.ShouldBeEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CleaningEngine_RealQuestFollowedImmediatelyByMismatchedOrphanedQuestChildren_RecoversCleanlyWithoutSynthesis()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_fo4_q10_mismatched_{Guid.NewGuid():N}");
        var dataDir = Path.Combine(tempDir, "Data");
        Directory.CreateDirectory(dataDir);
        try
        {
            var basePath = Path.Combine(dataDir, Fallout4Esm.FileName);
            var targetPath = Path.Combine(dataDir, TargetEsp.FileName);

            var realQuestKey = new FormKey(Fallout4Esm, 0x000801);
            var orphanQuestKey = new FormKey(Fallout4Esm, 0x000802);
            var itmDialKey = new FormKey(Fallout4Esm, 0x000810);

            var baseMod = new Fallout4Mod(Fallout4Esm, Fallout4Release.Fallout4);
            baseMod.Quests.AddNew(realQuestKey).EditorID = "FirstQuest";
            var secondQuest = baseMod.Quests.AddNew(orphanQuestKey);
            secondQuest.EditorID = "SecondQuest";
            secondQuest.DialogTopics.Add(new DialogTopic(itmDialKey, Fallout4Release.Fallout4) { EditorID = "MismatchedOrphanTopic" });
            baseMod.WriteToBinary(basePath);

            // Layout B: real modified QUST(0x801) immediately followed by orphaned GRUP(10, label=0x802) with ITM DIAL(0x810).
            // Mutagen's QuestBinaryOverlay throws RecordException on this layout; CleaningEngine falls back to slice
            // materialization, removes ITM DIAL(0x810), prunes empty GRUP(10, 0x802), and preserves modified QUST(0x801).
            var targetPackage = CreateMasterPackage(TargetEsp, Fallout4Esm);
            var modifiedRealQuestBytes = SerializeSingleRecord(
                new Quest(realQuestKey, Fallout4Release.Fallout4) { EditorID = "ModifiedFirstQuest" },
                targetPackage);
            var itmDialBytes = SerializeSingleRecord(
                new DialogTopic(itmDialKey, Fallout4Release.Fallout4) { EditorID = "MismatchedOrphanTopic" },
                targetPackage);
            var orphanChildren = BuildGrup(10, orphanQuestKey.ID, itmDialBytes);
            var qustTop = BuildTopLevelGrup("QUST", modifiedRealQuestBytes, orphanChildren);
            var tes4 = BuildTes4(flags: 0u, numRecords: 4u, Fallout4Esm.FileName);
            File.WriteAllBytes(targetPath, Combine(tes4, qustTop));

            var services = new ServiceCollection();
            services.AddSingleton<IAppPaths>(CreateIsolatedAppPaths(tempDir));
            services.AddAutoQACCore();
            services.AddAutoQACFallout4();
            using var provider = services.BuildServiceProvider();

            var engine = provider.GetRequiredService<ICleaningEngine>();
            var scanner = provider.GetRequiredService<IPluginFrameScanner>();
            var ct = TestContext.Current.CancellationToken;

            var report = await engine.ExecuteAsync(
                new CleaningQueueRequest
                {
                    TargetGame = TargetGame.Fallout4,
                    DataDirectory = dataDir,
                    Plugins = [TargetEsp.ToPluginKey()],
                    Mode = CleaningMode.LiveClean,
                    CreateBackup = false
                },
                cancellationToken: ct);

            report.FatalError.ShouldBeNull();
            var result = report.Results.Single();
            result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
            result.ItmCount.ShouldBe(1);
            result.EmptyGroupsRemoved.ShouldBe(1); // Orphaned QuestChildren(10) pruned while top-level GRUP(QUST) survives

            var cleanedFrame = scanner.ScanFile(targetPath, TargetEsp.ToPluginKey(), TargetGame.Fallout4, ct);
            cleanedFrame.Records.Count.ShouldBe(1);
            cleanedFrame.Records[0].Identity.Signature.ShouldBe("QUST");
            cleanedFrame.Records[0].Identity.FormId.ShouldBe(realQuestKey.ID);
            cleanedFrame.Groups.Any(static g => g.GroupType == PluginGroupType.QuestChildren).ShouldBeFalse();
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CleaningEngine_WithAddAutoQACFallout4_CleansItmRepairsUdrReportsDeletedNavmAndEmitsOnamEndToEnd()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_fo4_e2e_{Guid.NewGuid():N}");
        var dataDir = Path.Combine(tempDir, "Data");
        Directory.CreateDirectory(dataDir);
        try
        {
            var masterPath = Path.Combine(dataDir, Fallout4Esm.FileName);
            var targetPath = Path.Combine(dataDir, TargetEsp.FileName);

            var staticKey = new FormKey(Fallout4Esm, 0x000801);
            var itmWeaponKey = new FormKey(Fallout4Esm, 0x000802);
            var keptWeaponKey = new FormKey(Fallout4Esm, 0x000803);
            var cellKey = new FormKey(Fallout4Esm, 0x000810);
            var udrRefKey = new FormKey(Fallout4Esm, 0x000811);
            var navmKey = new FormKey(Fallout4Esm, 0x000812);

            var masterMod = new Fallout4Mod(Fallout4Esm, Fallout4Release.Fallout4);
            masterMod.Statics.AddNew(staticKey).EditorID = "Fo4E2EStatic";
            masterMod.Weapons.AddNew(itmWeaponKey).EditorID = "ItmPipeGun";
            masterMod.Weapons.AddNew(keptWeaponKey).EditorID = "KeptPipeGun";

            var masterRef = new PlacedObject(udrRefKey, Fallout4Release.Fallout4)
            {
                Position = new P3Float(10f, 20f, 150f),
                Rotation = new P3Float(0f, 0f, 0f)
            };
            masterRef.Base.FormKey = staticKey;

            var masterCell = new Cell(cellKey, Fallout4Release.Fallout4);
            masterCell.Temporary.Add(masterRef);
            masterCell.NavigationMeshes.Add(new NavigationMesh(navmKey, Fallout4Release.Fallout4) { EditorID = "Fo4E2ENavm" });
            AddInteriorCell(masterMod, masterCell);
            masterMod.WriteToBinary(masterPath);

            var targetMod = new Fallout4Mod(TargetEsp, Fallout4Release.Fallout4);
            targetMod.Weapons.Add(new Weapon(itmWeaponKey, Fallout4Release.Fallout4) { EditorID = "ItmPipeGun" });
            targetMod.Weapons.Add(new Weapon(keptWeaponKey, Fallout4Release.Fallout4) { EditorID = "ModifiedKeptPipeGun" });

            var targetCell = new Cell(cellKey, Fallout4Release.Fallout4);
            targetCell.Temporary.Add(new PlacedObject(udrRefKey, Fallout4Release.Fallout4) { IsDeleted = true });
            targetCell.NavigationMeshes.Add(new NavigationMesh(navmKey, Fallout4Release.Fallout4) { IsDeleted = true });
            AddInteriorCell(targetMod, targetCell);
            targetMod.WriteToBinary(targetPath);

            var services = new ServiceCollection();
            services.AddSingleton<IAppPaths>(CreateIsolatedAppPaths(tempDir));
            services.AddAutoQACCore();
            services.AddAutoQACFallout4();
            using var provider = services.BuildServiceProvider();

            var engine = provider.GetRequiredService<ICleaningEngine>();
            var report = await engine.ExecuteAsync(
                new CleaningQueueRequest
                {
                    TargetGame = TargetGame.Fallout4,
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

            using var cleanedOverlay = Fallout4Mod.CreateFromBinaryOverlay(new ModPath(TargetEsp, targetPath), Fallout4Release.Fallout4);
            cleanedOverlay.Weapons.Count.ShouldBe(1);
            cleanedOverlay.Weapons.Single().EditorID.ShouldBe("ModifiedKeptPipeGun");

            // Plain .esp MUST emit canonical ONAM under Fallout 4's OnamPolicy.Always (UDR REFR + deleted NAVM)!
            cleanedOverlay.ModHeader.OverriddenForms.ShouldNotBeNull();
            cleanedOverlay.ModHeader.OverriddenForms.Select(static f => f.FormKey.ID)
                .ShouldBe([udrRefKey.ID, navmKey.ID]);

            var cleanedCell = cleanedOverlay.Cells.Records.Single().SubBlocks.Single().Cells.Single();
            var repairedRef = cleanedCell.Temporary.OfType<IPlacedObjectGetter>().Single();
            repairedRef.IsDeleted.ShouldBeFalse();
            repairedRef.Position.Z.ShouldBe(UdrConstants.DefaultTemporaryUdrZ);
            repairedRef.EnableParent!.Reference.FormKey.ShouldBe(new FormKey(Fallout4Esm, UdrConstants.PlayerRefFormId));
            cleanedCell.NavigationMeshes.Single().IsDeleted.ShouldBeTrue();
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void AddInteriorCell(Fallout4Mod mod, Cell cell)
    {
        var subBlock = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        subBlock.Cells.Add(cell);
        var block = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        block.SubBlocks.Add(subBlock);
        mod.Cells.Records.Add(block);
    }

    private static byte[] BuildTes4(uint flags, uint numRecords, params string[] masters)
    {
        using var content = new MemoryStream();
        var hedr = new byte[12];
        BinaryPrimitives.WriteSingleLittleEndian(hedr.AsSpan(0, 4), 1.0f);
        BinaryPrimitives.WriteUInt32LittleEndian(hedr.AsSpan(4, 4), numRecords);
        BinaryPrimitives.WriteUInt32LittleEndian(hedr.AsSpan(8, 4), 0x800u);
        WriteSubrecord(content, "HEDR", hedr);

        foreach (var master in masters)
        {
            WriteSubrecord(content, "MAST", Encoding.ASCII.GetBytes(master + "\0"));
            WriteSubrecord(content, "DATA", new byte[8]);
        }

        return BuildMajorRecord("TES4", 0u, flags, content.ToArray());
    }

    private static byte[] BuildMajorRecord(string sig, uint formId, uint flags = 0u, byte[]? payload = null)
    {
        payload ??= [];
        var buf = new byte[24 + payload.Length];
        Encoding.ASCII.GetBytes(sig).CopyTo(buf, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12, 4), formId);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(20, 2), 131);
        if (payload.Length > 0)
        {
            Buffer.BlockCopy(payload, 0, buf, 24, payload.Length);
        }

        return buf;
    }

    private static byte[] BuildTopLevelGrup(string labelSig, params byte[][] children)
    {
        var label = BinaryPrimitives.ReadUInt32LittleEndian(Encoding.ASCII.GetBytes(labelSig));
        return BuildGrup(0, label, children);
    }

    private static byte[] BuildGrup(int groupType, uint label, params byte[][] children)
    {
        var totalSize = 24;
        foreach (var child in children)
        {
            totalSize += child.Length;
        }

        var buf = new byte[totalSize];
        Encoding.ASCII.GetBytes("GRUP").CopyTo(buf, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), (uint)totalSize);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), label);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(12, 4), groupType);

        var offset = 24;
        foreach (var child in children)
        {
            Buffer.BlockCopy(child, 0, buf, offset, child.Length);
            offset += child.Length;
        }

        return buf;
    }

    private static byte[] Combine(params byte[][] parts)
    {
        var total = 0;
        foreach (var part in parts)
        {
            total += part.Length;
        }

        var buf = new byte[total];
        var offset = 0;
        foreach (var part in parts)
        {
            Buffer.BlockCopy(part, 0, buf, offset, part.Length);
            offset += part.Length;
        }

        return buf;
    }

    private static void WriteSubrecord(Stream stream, string sig, ReadOnlySpan<byte> data)
    {
        stream.Write(Encoding.ASCII.GetBytes(sig));
        Span<byte> len = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(len, (ushort)data.Length);
        stream.Write(len);
        stream.Write(data);
    }
}
