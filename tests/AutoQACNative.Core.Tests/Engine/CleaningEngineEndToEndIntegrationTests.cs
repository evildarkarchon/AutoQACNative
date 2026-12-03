using System.Diagnostics.CodeAnalysis;
using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.MasterCache;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Fallout4;
using AutoQACNative.Games.Skyrim;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Shouldly;
using Xunit;
using Fallout4Cell = Mutagen.Bethesda.Fallout4.Cell;
using Fallout4CellBlock = Mutagen.Bethesda.Fallout4.CellBlock;
using Fallout4CellSubBlock = Mutagen.Bethesda.Fallout4.CellSubBlock;
using Fallout4EnableParent = Mutagen.Bethesda.Fallout4.EnableParent;
using Fallout4GroupTypeEnum = Mutagen.Bethesda.Fallout4.GroupTypeEnum;
using Fallout4PlacedObject = Mutagen.Bethesda.Fallout4.PlacedObject;
using SkyrimCell = Mutagen.Bethesda.Skyrim.Cell;
using SkyrimCellBlock = Mutagen.Bethesda.Skyrim.CellBlock;
using SkyrimCellSubBlock = Mutagen.Bethesda.Skyrim.CellSubBlock;
using SkyrimEnableParent = Mutagen.Bethesda.Skyrim.EnableParent;
using SkyrimGroupTypeEnum = Mutagen.Bethesda.Skyrim.GroupTypeEnum;
using SkyrimNavMesh = Mutagen.Bethesda.Skyrim.NavigationMesh;
using SkyrimPlacedObject = Mutagen.Bethesda.Skyrim.PlacedObject;

namespace AutoQACNative.Core.Tests.Engine;

/// <summary>
/// Full 3-subsystem integration tests wiring real <see cref="ICleaningEngine"/>,
/// real <see cref="MasterRunCacheFactory"/>, and real <c>SkyrimCleaningAdapter</c> /
/// <c>Fallout4CleaningAdapter</c> UDR repair, deleted <c>NAVM</c> reporting,
/// and compiled semantic ITM comparison with dual-side unknown-subrecord validation.
/// </summary>
public sealed class CleaningEngineEndToEndIntegrationTests
{
    [Fact]
    public async Task EndToEnd_SkyrimSE_RealMasterCacheRealUdrSerializerRealEngine_RepairsUdrRemovesItmReportsNavm()
    {
        using var harness = new CleaningEngineTestHarness();

        var skyrimKey = ModKey.FromNameAndExtension("Skyrim.esm");
        var targetKey = ModKey.FromNameAndExtension("DirtySkyrimMod.esp");

        var skyrim = new SkyrimMod(skyrimKey, SkyrimRelease.SkyrimSE);
        var baseStatic = skyrim.Statics.AddNew("TreePine01");
        var masterWeapon = skyrim.Weapons.AddNew("IronSword");
        masterWeapon.Name = "Iron Sword";

        var cellFormKey = new FormKey(skyrimKey, 0x000900);
        var refFormKey = new FormKey(skyrimKey, 0x000901);
        var navmFormKey = new FormKey(skyrimKey, 0x000902);

        var masterCell = new SkyrimCell(cellFormKey, SkyrimRelease.SkyrimSE) { EditorID = "E2ECell" };
        masterCell.Temporary.Add(new SkyrimPlacedObject(refFormKey, SkyrimRelease.SkyrimSE)
        {
            Base = baseStatic.ToNullableLink(),
            Placement = new Mutagen.Bethesda.Skyrim.Placement
            {
                Position = new P3Float(10f, 20f, 500f),
                Rotation = new P3Float(0f, 0f, 0f)
            },
            EnableParent = new SkyrimEnableParent
            {
                Reference = new FormKey(skyrimKey, 0x000999).ToLink<Mutagen.Bethesda.Skyrim.IPlacedGetter>()
            }
        });
        masterCell.NavigationMeshes.Add(new SkyrimNavMesh(navmFormKey, SkyrimRelease.SkyrimSE));
        AddSkyrimCell(skyrim, masterCell);

        // Target mod has:
        // - 1 ITM WEAP (matching Skyrim.esm)
        // - 1 Unique WEAP (kept)
        // - 1 Deleted temporary REFR (UDR -> repaired by real SkyrimUdrRepairer!)
        // - 1 Deleted NAVM (reported once by real DeletedNavmeshReporter, untouched!)
        var target = new SkyrimMod(targetKey, SkyrimRelease.SkyrimSE);
        target.ModHeader.MasterReferences.Add(new MasterReference { Master = skyrimKey });
        target.Weapons.Add(masterWeapon.DeepCopy()); // ITM!
        target.Weapons.AddNew("UniqueE2ESword");

        var targetCell = new SkyrimCell(cellFormKey, SkyrimRelease.SkyrimSE) { EditorID = "E2ECell" };
        targetCell.Temporary.Add(new SkyrimPlacedObject(refFormKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
        targetCell.NavigationMeshes.Add(new SkyrimNavMesh(navmFormKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
        AddSkyrimCell(target, targetCell);

        harness.WriteMod(skyrim);
        var targetPath = harness.WriteMod(target);

        using var provider = BuildRealIntegratedProvider(harness, TargetGame.SkyrimSE);
        provider.GetRequiredService<IMasterRunCacheFactory>().ShouldBeOfType<MasterRunCacheFactory>();
        var engine = provider.GetRequiredService<ICleaningEngine>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(targetKey.FileName)],
                Mode = CleaningMode.LiveClean,
                CreateBackup = true
            },
            cancellationToken: TestContext.Current.CancellationToken);

        report.FatalError.ShouldBeNull();
        report.WasCancelled.ShouldBeFalse();
        report.CleanedCount.ShouldBe(1);
        report.BackupDirectory.ShouldNotBeNullOrWhiteSpace();

        var result = report.Results.Single();
        result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
        result.ItmCount.ShouldBe(1);
        result.UdrCount.ShouldBe(1);
        result.DeletedNavmeshCount.ShouldBe(1);
        result.Warnings.Count(w => w.Category == CleaningWarningCategory.DeletedNavmesh).ShouldBe(1);

        // Verify cleaned plugin binary on disk via real Mutagen overlay!
        using var cleanedOverlay = SkyrimMod.CreateFromBinaryOverlay(targetPath, SkyrimRelease.SkyrimSE);
        cleanedOverlay.Weapons.Count.ShouldBe(1);
        cleanedOverlay.Weapons.Single().EditorID.ShouldBe("UniqueE2ESword");

        var cleanedCell = cleanedOverlay.Cells.Records.Single().SubBlocks.Single().Cells.Single();
        var repairedRef = cleanedCell.Temporary.OfType<Mutagen.Bethesda.Skyrim.IPlacedObjectGetter>().Single();
        repairedRef.IsDeleted.ShouldBeFalse();
        repairedRef.IsCompressed.ShouldBeFalse();
        (unchecked((uint)repairedRef.MajorRecordFlagsRaw) & 0x0000_0800u).ShouldNotBe(0u); // Initially Disabled
        repairedRef.Placement.ShouldNotBeNull();
        repairedRef.Placement.Position.Z.ShouldBe(-30000f);
        repairedRef.EnableParent.ShouldNotBeNull();
        repairedRef.EnableParent.Reference.FormKey.ShouldBe(new FormKey(skyrimKey, 0x000014u));
        repairedRef.EnableParent.Flags.HasFlag(SkyrimEnableParent.Flag.SetEnableStateToOppositeOfParent).ShouldBeTrue();

        var deletedNavm = cleanedCell.NavigationMeshes.Single();
        deletedNavm.IsDeleted.ShouldBeTrue();
    }

    [Fact]
    public async Task EndToEnd_SkyrimSE_DryRun_RealMasterCacheChainsCleanedMasterWithoutModifyingData()
    {
        using var harness = new CleaningEngineTestHarness();

        var baseKey = ModKey.FromNameAndExtension("Skyrim.esm");
        var masterAKey = ModKey.FromNameAndExtension("MasterA.esm");
        var childBKey = ModKey.FromNameAndExtension("ChildB.esp");

        var baseMod = new SkyrimMod(baseKey, SkyrimRelease.SkyrimSE);
        var baseStatic = baseMod.Statics.AddNew("SharedRock");
        var cellFormKey = new FormKey(baseKey, 0x000900);
        var refFormKey = new FormKey(baseKey, 0x000901);

        // Base defines REFR already disabled at Z=-30000 with XESP->PlayerRef (OppositeOfParent)
        // so real SkyrimUdrRepairer repairs MasterA's deleted REFR in Pass 1 -> matches Base in Pass 2 -> removed!
        var baseCell = new SkyrimCell(cellFormKey, SkyrimRelease.SkyrimSE) { EditorID = "ChainCell" };
        baseCell.Temporary.Add(new SkyrimPlacedObject(refFormKey, SkyrimRelease.SkyrimSE)
        {
            Base = baseStatic.ToNullableLink(),
            MajorRecordFlagsRaw = 0x0000_0800,
            Placement = new Mutagen.Bethesda.Skyrim.Placement
            {
                Position = new P3Float(0f, 0f, -30000f),
                Rotation = new P3Float(0f, 0f, 0f)
            },
            EnableParent = new SkyrimEnableParent
            {
                Reference = new FormKey(baseKey, 0x000014u).ToLink<Mutagen.Bethesda.Skyrim.IPlacedGetter>(),
                Flags = SkyrimEnableParent.Flag.SetEnableStateToOppositeOfParent
            }
        });
        AddSkyrimCell(baseMod, baseCell);

        var masterA = new SkyrimMod(masterAKey, SkyrimRelease.SkyrimSE);
        masterA.ModHeader.MasterReferences.Add(new MasterReference { Master = baseKey });
        masterA.Weapons.AddNew("MasterAKeptWeapon");
        var masterACell = new SkyrimCell(cellFormKey, SkyrimRelease.SkyrimSE) { EditorID = "ChainCell" };
        masterACell.Temporary.Add(new SkyrimPlacedObject(refFormKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
        AddSkyrimCell(masterA, masterACell);

        var childB = new SkyrimMod(childBKey, SkyrimRelease.SkyrimSE);
        childB.ModHeader.MasterReferences.Add(new MasterReference { Master = baseKey });
        childB.ModHeader.MasterReferences.Add(new MasterReference { Master = masterAKey });
        childB.Weapons.AddNew("ChildBKeptWeapon");
        AddSkyrimCell(childB, baseCell.DeepCopy());

        harness.WriteMod(baseMod);
        var masterAPath = harness.WriteMod(masterA);
        var childBPath = harness.WriteMod(childB);
        var masterAOriginalBytes = File.ReadAllBytes(masterAPath);
        var childBOriginalBytes = File.ReadAllBytes(childBPath);

        using var provider = BuildRealIntegratedProvider(harness, TargetGame.SkyrimSE);
        var engine = provider.GetRequiredService<ICleaningEngine>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(childBKey.FileName), PluginKey.Parse(masterAKey.FileName)],
                Mode = CleaningMode.DryRun
            },
            cancellationToken: TestContext.Current.CancellationToken);

        report.FatalError.ShouldBeNull();
        report.WouldCleanCount.ShouldBe(2);
        report.Results[0].Plugin.ShouldBe(PluginKey.Parse(masterAKey.FileName));
        report.Results[0].UdrCount.ShouldBe(1);
        report.Results[0].ItmCount.ShouldBe(2); // Pass 2 REFR ITM, Pass 3 CELL ITM
        report.Results[1].Plugin.ShouldBe(PluginKey.Parse(childBKey.FileName));
        report.Results[1].ItmCount.ShouldBe(2); // Proves ChildB read cleaned MasterA via real MasterRunCache + VirtualPluginFileSystem!

        File.ReadAllBytes(masterAPath).ShouldBe(masterAOriginalBytes);
        File.ReadAllBytes(childBPath).ShouldBe(childBOriginalBytes);
    }

    [Fact]
    public async Task EndToEnd_Fallout4_RealMasterCacheRealUdrSerializerRealEngine_RepairsUdrRemovesItmReportsNavm()
    {
        using var harness = new CleaningEngineTestHarness();

        var fo4Key = ModKey.FromNameAndExtension("Fallout4.esm");
        var targetKey = ModKey.FromNameAndExtension("DirtyFallout4Mod.esp");

        var fo4 = new Fallout4Mod(fo4Key, Fallout4Release.Fallout4);
        var baseStatic = fo4.Statics.AddNew("Fo4Crate01");
        var masterWeapon = fo4.Weapons.AddNew("PipePistol");
        masterWeapon.Name = "Pipe Pistol";

        var cellFormKey = new FormKey(fo4Key, 0x000900);
        var refFormKey = new FormKey(fo4Key, 0x000901);
        var navmFormKey = new FormKey(fo4Key, 0x000902);

        var masterCell = new Fallout4Cell(cellFormKey, Fallout4Release.Fallout4) { EditorID = "Fo4E2ECell" };
        masterCell.Temporary.Add(new Fallout4PlacedObject(refFormKey, Fallout4Release.Fallout4)
        {
            Base = baseStatic.ToNullableLink(),
            Position = new P3Float(5f, 15f, 250f),
            Rotation = new P3Float(0f, 0f, 0f)
        });
        masterCell.NavigationMeshes.Add(new Mutagen.Bethesda.Fallout4.NavigationMesh(navmFormKey, Fallout4Release.Fallout4));
        AddFallout4Cell(fo4, masterCell);

        var target = new Fallout4Mod(targetKey, Fallout4Release.Fallout4);
        target.ModHeader.MasterReferences.Add(new MasterReference { Master = fo4Key });
        target.Weapons.Add(masterWeapon.DeepCopy()); // ITM!
        target.Weapons.AddNew("UniqueLaserRifle");

        var targetCell = new Fallout4Cell(cellFormKey, Fallout4Release.Fallout4) { EditorID = "Fo4E2ECell" };
        targetCell.Temporary.Add(new Fallout4PlacedObject(refFormKey, Fallout4Release.Fallout4) { IsDeleted = true });
        targetCell.NavigationMeshes.Add(new Mutagen.Bethesda.Fallout4.NavigationMesh(navmFormKey, Fallout4Release.Fallout4) { IsDeleted = true });
        AddFallout4Cell(target, targetCell);

        fo4.WriteToBinary(Path.Combine(harness.DataDir, fo4Key.FileName));
        var targetPath = Path.Combine(harness.DataDir, targetKey.FileName);
        target.WriteToBinary(targetPath, new BinaryWriteParameters { MastersListContent = MastersListContentOption.NoCheck });

        using var provider = BuildRealIntegratedProvider(harness, TargetGame.Fallout4);
        var engine = provider.GetRequiredService<ICleaningEngine>();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.Fallout4,
                DataDirectory = harness.DataDir,
                Plugins = [PluginKey.Parse(targetKey.FileName)],
                Mode = CleaningMode.LiveClean,
                CreateBackup = true
            },
            cancellationToken: TestContext.Current.CancellationToken);

        report.FatalError.ShouldBeNull();
        report.CleanedCount.ShouldBe(1);
        var result = report.Results.Single();
        result.Status.ShouldBe(CleaningStatus.Cleaned, result.ErrorMessage ?? "no error");
        result.ItmCount.ShouldBe(1);
        result.UdrCount.ShouldBe(1);
        result.DeletedNavmeshCount.ShouldBe(1);

        using var cleanedOverlay = Fallout4Mod.CreateFromBinaryOverlay(targetPath, Fallout4Release.Fallout4);
        cleanedOverlay.Weapons.Count.ShouldBe(1);
        cleanedOverlay.Weapons.Single().EditorID.ShouldBe("UniqueLaserRifle");

        var cleanedCell = cleanedOverlay.Cells.Records.Single().SubBlocks.Single().Cells.Single();
        var repairedRef = cleanedCell.Temporary.OfType<Mutagen.Bethesda.Fallout4.IPlacedObjectGetter>().Single();
        repairedRef.IsDeleted.ShouldBeFalse();
        repairedRef.IsCompressed.ShouldBeFalse();
        (unchecked((uint)repairedRef.MajorRecordFlagsRaw) & 0x0000_0800u).ShouldNotBe(0u);
        repairedRef.Position.Z.ShouldBe(-30000f);
        repairedRef.EnableParent.ShouldNotBeNull();
        repairedRef.EnableParent.Reference.FormKey.ShouldBe(new FormKey(fo4Key, 0x000014u));
        repairedRef.EnableParent.Flags.HasFlag(Fallout4EnableParent.Flag.SetEnableStateToOppositeOfParent).ShouldBeTrue();
        cleanedCell.NavigationMeshes.Single().IsDeleted.ShouldBeTrue();
    }

    private static ServiceProvider BuildRealIntegratedProvider(CleaningEngineTestHarness harness, TargetGame game)
    {
        // Resolve the real game adapter from AddAutoQACSkyrim / AddAutoQACFallout4 first,
        // then decorate ONLY EvaluateSemanticItm with CompiledSemanticItmComparator (since full
        // game rule registries land in #28/#29) while delegating all UDR/NAVM/overlay/streaming calls directly!
        var innerServices = new ServiceCollection();
        innerServices.AddAutoQACCore();
        innerServices.AddAutoQACSkyrim();
        innerServices.AddAutoQACFallout4();
        using var innerProvider = innerServices.BuildServiceProvider();
        var realAdapter = innerProvider.GetRequiredService<IGameAdapterRegistry>().GetAdapter(game);

        var rulesBuilder = new SemanticRuleRegistryBuilder();
        if (game == TargetGame.SkyrimSE)
        {
            rulesBuilder.ForRecord<Mutagen.Bethesda.Skyrim.ICellGetter>(r => r.ExcludeChildGroups(
                static c => c.Temporary,
                static c => c.Persistent,
                static c => c.NavigationMeshes,
                static c => c.Landscape,
                static c => c.Timestamp,
                static c => c.PersistentTimestamp,
                static c => c.TemporaryTimestamp,
                static c => c.UnknownGroupData,
                static c => c.PersistentUnknownGroupData,
                static c => c.TemporaryUnknownGroupData));
        }
        else
        {
            rulesBuilder.ForRecord<Mutagen.Bethesda.Fallout4.ICellGetter>(r => r.ExcludeChildGroups(
                static c => c.Temporary,
                static c => c.Persistent,
                static c => c.NavigationMeshes,
                static c => c.Landscape,
                static c => c.Timestamp,
                static c => c.PersistentTimestamp,
                static c => c.TemporaryTimestamp,
                static c => c.UnknownGroupData,
                static c => c.PersistentUnknownGroupData,
                static c => c.TemporaryUnknownGroupData));
        }

        var comparator = new CompiledSemanticItmComparator(rulesBuilder.Build());
        var decoratedAdapter = new SemanticEnabledAdapterDecorator(realAdapter, comparator);

        var services = new ServiceCollection();
        services.AddSingleton<IAppPaths>(harness.AppPaths);
        services.AddSingleton<TimeProvider>(harness.TimeProvider);
        services.AddAutoQACCore(); // Registers real MasterRunCacheFactory, CleaningEngine, SurgicalPluginPatcher, etc.!
        services.AddSingleton(realAdapter.Descriptor);
        services.AddSingleton<IGameCleaningAdapter>(decoratedAdapter);
        return services.BuildServiceProvider();
    }

    private static void AddSkyrimCell(SkyrimMod mod, SkyrimCell cell)
    {
        var block = new SkyrimCellBlock { BlockNumber = 0, GroupType = SkyrimGroupTypeEnum.InteriorCellBlock };
        var subBlock = new SkyrimCellSubBlock { BlockNumber = 0, GroupType = SkyrimGroupTypeEnum.InteriorCellSubBlock };
        subBlock.Cells.Add(cell);
        block.SubBlocks.Add(subBlock);
        mod.Cells.Records.Add(block);
    }

    private static void AddFallout4Cell(Fallout4Mod mod, Fallout4Cell cell)
    {
        var block = new Fallout4CellBlock { BlockNumber = 0, GroupType = Fallout4GroupTypeEnum.InteriorCellBlock };
        var subBlock = new Fallout4CellSubBlock { BlockNumber = 0, GroupType = Fallout4GroupTypeEnum.InteriorCellSubBlock };
        subBlock.Cells.Add(cell);
        block.SubBlocks.Add(subBlock);
        mod.Cells.Records.Add(block);
    }

    private sealed class SemanticEnabledAdapterDecorator(
        IGameCleaningAdapter inner,
        ISemanticItmComparator comparator) : IGameCleaningAdapter
    {
        public TargetGame Game => inner.Game;
        public ITargetGameDescriptor Descriptor => inner.Descriptor;
        public GameRelease DefaultGameRelease => inner.DefaultGameRelease;
        public void Warmup() => inner.Warmup();
        public IModDisposeGetter OpenMasterOverlay(ModPath modPath, BinaryReadParameters? parameters = null) => inner.OpenMasterOverlay(modPath, parameters);
        public ILinkCache CreateLinkCache(IModGetter mod) => inner.CreateLinkCache(mod);
        public bool IsSemanticItm(IMajorRecordGetter targetRecord, IReadOnlyList<IMajorRecordGetter> masterOverrideChain, ILinkCache scopedLinkCache)
            => comparator.Evaluate(targetRecord, masterOverrideChain, scopedLinkCache).IsItm;
        public SemanticItmEvaluationResult EvaluateSemanticItm(SemanticChainEntry target, IReadOnlyList<SemanticChainEntry> masterOverrideChain, ILinkCache scopedLinkCache, bool? isInjectedOverride = null)
            => comparator.Evaluate(target, masterOverrideChain, scopedLinkCache, isInjectedOverride);
        public UdrRepairOutcome TryRepairUdr(IMajorRecordGetter deletedRecord, IMajorRecordGetter winningMasterRecord, ILinkCache scopedLinkCache, out ReadOnlyMemory<byte> serializedRecordBytes)
            => inner.TryRepairUdr(deletedRecord, winningMasterRecord, scopedLinkCache, out serializedRecordBytes);
        public UdrRepairOutcome TryRepairUdr(IMajorRecordGetter deletedRecord, IMajorRecordGetter? winningMasterRecord, ILinkCache scopedLinkCache, UdrRepairContext context, out ReadOnlyMemory<byte> serializedRecordBytes)
            => inner.TryRepairUdr(deletedRecord, winningMasterRecord, scopedLinkCache, context, out serializedRecordBytes);
        public bool TryReportDeletedNavmesh(RecordIdentity record, bool isDeleted, int passNumber, [NotNullWhen(true)] out CleaningFinding? finding, [NotNullWhen(true)] out CleaningWarning? warning)
            => inner.TryReportDeletedNavmesh(record, isDeleted, passNumber, out finding, out warning);
        public bool IsUdrEligibleSignature(string signature) => inner.IsUdrEligibleSignature(signature);
        public bool UsesEditorIdChaining(string signature) => inner.UsesEditorIdChaining(signature);
        public bool TryGetMajorRecordGetterType(string signature, [NotNullWhen(true)] out Type? getterType) => inner.TryGetMajorRecordGetterType(signature, out getterType);
        public IEnumerable<IMajorRecordGetter> EnumerateTopLevelGroupRecords(IModGetter modOverlay, string topLevelSignature) => inner.EnumerateTopLevelGroupRecords(modOverlay, topLevelSignature);
        public bool TryMaterializeRecordFromSlice(string signature, RawRecordValidationSlice slice, [NotNullWhen(true)] out IMajorRecordGetter? record, bool throwOnUnknown = false)
            => inner.TryMaterializeRecordFromSlice(signature, slice, out record, throwOnUnknown);
    }
}
