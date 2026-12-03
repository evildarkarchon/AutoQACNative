using System.Buffers.Binary;
using AutoQACNative.Core.Adapters.Udr;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Strings;
using Noggog;

namespace AutoQACNative.Parity.Tests.Fixtures;

/// <summary>
/// Programmatic, byte-deterministic synthetic fixture suite for Fallout 4
/// (<see cref="TargetGame.Fallout4"/>) covering all shared QAC scenarios plus Fallout 4-specific rules.
/// </summary>
public static class Fallout4SyntheticFixtures
{
    private static readonly ModKey Fallout4Esm = ModKey.FromNameAndExtension("Fallout4.esm");
    private static readonly FormKey PlayerRefKey = new(Fallout4Esm, UdrConstants.PlayerRefFormId);

    public static IReadOnlyList<SyntheticFixtureDefinition> All { get; } =
    [
        BuildAlreadyClean(),
        BuildTopLevelItmOverrideNew(),
        BuildMultiMasterChain(),
        BuildUdrAllSignaturesAndRules(),
        BuildMultiPassConvergence(),
        BuildNestedCellWrldNavmNavi(),
        BuildSemanticNormalizations(),
        BuildHeaderFlagsAndEslBounds(),
        BuildLocalizedStringsAndMapMarker(),
        BuildUnknownSubrecordAndCorruption(),
        BuildStructuralCorruptionAbort(),
        BuildChainedQueuePropagation(),
        BuildFo4QustGroup10AndOrphan(),
        BuildFo4OnamAlwaysOn(),
        BuildFo4PrecombineNavmMhdt()
    ];

    // -------------------------------------------------------------------------
    // 1. already-clean
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildAlreadyClean()
    {
        const string targetName = "Fo4AlreadyClean.esp";
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "already-clean",
            TargetGame = TargetGame.Fallout4,
            Description = "Zero-change Fallout 4 plugin (only genuine override + new record; byte-identical no-rewrite).",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [Fallout4Esm.FileName],
            LoadOrderPluginFileNames = [Fallout4Esm.FileName, targetName],
            BuildFiles = () =>
            {
                var weapKey = new FormKey(Fallout4Esm, 0x000801);
                var master = CreateBaseFallout4Mod();
                master.Weapons.Add(new Weapon(weapKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4CleanBasePistol",
                    BaseDamage = 13,
                    Value = 25,
                    Weight = 2.5f
                });

                var target = CreateTargetMod(targetKey, Fallout4Esm);
                target.Weapons.Add(new Weapon(weapKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4CleanBasePistol",
                    BaseDamage = 21,
                    Value = 40,
                    Weight = 2.5f
                });
                target.MiscItems.Add(new MiscItem(new FormKey(targetKey, 0x000810), Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4CleanNewJunk",
                    Value = 8,
                    Weight = 0.5f
                });

                return
                [
                    new MaterializedFixtureFile(Fallout4Esm.FileName, RawBinaryFixtureHelpers.SerializeFallout4Mod(master)),
                    new MaterializedFixtureFile(targetName, RawBinaryFixtureHelpers.SerializeFallout4Mod(target))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 2. top-level-itm-override-new
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildTopLevelItmOverrideNew()
    {
        const string targetName = "Fo4TopLevelItmOverrideNew.esp";
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "top-level-itm-override-new",
            TargetGame = TargetGame.Fallout4,
            Description = "Top-level ITM removal alongside genuine override, untouched override, and new record (HEDR.NumRecords & MAST preserved).",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [Fallout4Esm.FileName],
            LoadOrderPluginFileNames = [Fallout4Esm.FileName, targetName],
            BuildFiles = () =>
            {
                var itmWeapKey = new FormKey(Fallout4Esm, 0x000801);
                var modWeapKey = new FormKey(Fallout4Esm, 0x000802);
                var armorKey = new FormKey(Fallout4Esm, 0x000803);

                var master = CreateBaseFallout4Mod();
                master.Weapons.Add(new Weapon(itmWeapKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4ItmPipeGun",
                    BaseDamage = 13,
                    Value = 20,
                    Weight = 2.3f
                });
                master.Weapons.Add(new Weapon(modWeapKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4ModifiedLaserRifle",
                    BaseDamage = 24,
                    Value = 70,
                    Weight = 4.0f
                });
                master.Armors.Add(new Armor(armorKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4ModifiedLeatherArmor",
                    ArmorRating = 15
                });

                var target = CreateTargetMod(targetKey, Fallout4Esm);
                target.Weapons.Add(new Weapon(itmWeapKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4ItmPipeGun",
                    BaseDamage = 13,
                    Value = 20,
                    Weight = 2.3f
                });
                target.Weapons.Add(new Weapon(modWeapKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4ModifiedLaserRifle",
                    BaseDamage = 35,
                    Value = 90,
                    Weight = 4.0f
                });
                target.Armors.Add(new Armor(armorKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4ModifiedLeatherArmor",
                    ArmorRating = 25
                });
                target.MiscItems.Add(new MiscItem(new FormKey(targetKey, 0x000820), Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4NewCircuitry",
                    Value = 15,
                    Weight = 0.2f
                });

                return
                [
                    new MaterializedFixtureFile(Fallout4Esm.FileName, RawBinaryFixtureHelpers.SerializeFallout4Mod(master)),
                    new MaterializedFixtureFile(targetName, RawBinaryFixtureHelpers.SerializeFallout4Mod(target))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 3. multi-master-chain
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildMultiMasterChain()
    {
        const string midMasterName = "Fo4ChainMasterB.esm";
        const string targetName = "Fo4MultiMasterTarget.esp";
        var midKey = ModKey.FromNameAndExtension(midMasterName);
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "multi-master-chain",
            TargetGame = TargetGame.Fallout4,
            Description = "3-plugin MasterA -> MasterB -> Target chain covering originating-Master ITM removal, ITPO preservation, and reverting-override preservation.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [Fallout4Esm.FileName, midMasterName],
            LoadOrderPluginFileNames = [Fallout4Esm.FileName, midMasterName, targetName],
            BuildFiles = () =>
            {
                var itmKey = new FormKey(Fallout4Esm, 0x000801);
                var itpoKey = new FormKey(Fallout4Esm, 0x000802);
                var revertKey = new FormKey(Fallout4Esm, 0x000803);

                var masterA = CreateBaseFallout4Mod();
                masterA.Weapons.Add(new Weapon(itmKey, Fallout4Release.Fallout4) { EditorID = "Fo4ChainItmPistol", BaseDamage = 10 });
                masterA.Weapons.Add(new Weapon(itpoKey, Fallout4Release.Fallout4) { EditorID = "Fo4ChainItpoRifle", BaseDamage = 20 });
                masterA.Weapons.Add(new Weapon(revertKey, Fallout4Release.Fallout4) { EditorID = "Fo4ChainRevertShotgun", BaseDamage = 30 });

                var masterB = CreateTargetMod(midKey, Fallout4Esm);
                masterB.ModHeader.Flags |= Fallout4ModHeader.HeaderFlag.Master;
                masterB.Weapons.Add(new Weapon(itpoKey, Fallout4Release.Fallout4) { EditorID = "Fo4ChainItpoRifle", BaseDamage = 38 });
                masterB.Weapons.Add(new Weapon(revertKey, Fallout4Release.Fallout4) { EditorID = "Fo4ChainRevertShotgun", BaseDamage = 48 });

                var target = CreateTargetMod(targetKey, Fallout4Esm, midKey);
                target.Weapons.Add(new Weapon(itmKey, Fallout4Release.Fallout4) { EditorID = "Fo4ChainItmPistol", BaseDamage = 10 }); // ITM -> REMOVED
                target.Weapons.Add(new Weapon(itpoKey, Fallout4Release.Fallout4) { EditorID = "Fo4ChainItpoRifle", BaseDamage = 38 }); // ITPO -> PRESERVED
                target.Weapons.Add(new Weapon(revertKey, Fallout4Release.Fallout4) { EditorID = "Fo4ChainRevertShotgun", BaseDamage = 30 }); // Reverting -> PRESERVED

                return
                [
                    new MaterializedFixtureFile(Fallout4Esm.FileName, RawBinaryFixtureHelpers.SerializeFallout4Mod(masterA)),
                    new MaterializedFixtureFile(midMasterName, RawBinaryFixtureHelpers.SerializeFallout4Mod(masterB, explicitMasterOrder: [Fallout4Esm])),
                    new MaterializedFixtureFile(targetName, RawBinaryFixtureHelpers.SerializeFallout4Mod(target, explicitMasterOrder: [Fallout4Esm, midKey]))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 4. udr-all-signatures-and-rules
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildUdrAllSignaturesAndRules()
    {
        const string midMasterName = "Fo4UdrMidMaster.esm";
        const string targetName = "Fo4UdrAllRules.esp";
        var midKey = ModKey.FromNameAndExtension(midMasterName);
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "udr-all-signatures-and-rules",
            TargetGame = TargetGame.Fallout4,
            Description = "All 10 Fallout 4 repairable UDR signatures + non-persistent/persistent rules, XTEL removal, XESP PlayerRef replacement, multi-Master latest non-deleted restore, injected & dangling-base warnings, and deleted NAVM.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [Fallout4Esm.FileName, midMasterName],
            LoadOrderPluginFileNames = [Fallout4Esm.FileName, midMasterName, targetName],
            BuildFiles = () =>
            {
                var staticKey = new FormKey(Fallout4Esm, 0x000801);
                var npcKey = new FormKey(Fallout4Esm, 0x000802);
                var projKey = new FormKey(Fallout4Esm, 0x000803);
                var hazardKey = new FormKey(Fallout4Esm, 0x000804);
                var factionKey = new FormKey(Fallout4Esm, 0x000805);
                var priorParentKey = new FormKey(Fallout4Esm, 0x000806);
                var teleportDoorKey = new FormKey(Fallout4Esm, 0x000807);
                var linkedRefKey = new FormKey(Fallout4Esm, 0x000808);
                var danglingBaseKey = new FormKey(Fallout4Esm, 0x000FEF);

                var cellKey = new FormKey(Fallout4Esm, 0x000900);
                var tempRefrKey = new FormKey(Fallout4Esm, 0x000901);
                var persistRefrKey = new FormKey(Fallout4Esm, 0x000902);
                var multiMasterRefrKey = new FormKey(Fallout4Esm, 0x000903);
                var achrKey = new FormKey(Fallout4Esm, 0x000904);
                var pgreKey = new FormKey(Fallout4Esm, 0x000905);
                var pmisKey = new FormKey(Fallout4Esm, 0x000906);
                var phzdKey = new FormKey(Fallout4Esm, 0x000907);
                var parwKey = new FormKey(Fallout4Esm, 0x000908);
                var pbarKey = new FormKey(Fallout4Esm, 0x000909);
                var pbeaKey = new FormKey(Fallout4Esm, 0x00090A);
                var pconKey = new FormKey(Fallout4Esm, 0x00090B);
                var pflaKey = new FormKey(Fallout4Esm, 0x00090C);
                var danglingRefrKey = new FormKey(Fallout4Esm, 0x00090D);
                var navmKey = new FormKey(Fallout4Esm, 0x00090E);
                var injectedDeletedRefrKey = new FormKey(targetKey, 0x000950);

                var master = CreateBaseFallout4Mod();
                master.Statics.AddNew(staticKey).EditorID = "Fo4UdrStatic";
                master.Npcs.AddNew(npcKey).EditorID = "Fo4UdrNpc";
                master.Projectiles.AddNew(projKey).EditorID = "Fo4UdrProj";
                master.Hazards.AddNew(hazardKey).EditorID = "Fo4UdrHazard";
                master.Factions.AddNew(factionKey).EditorID = "Fo4UdrFaction";

                var masterCell = new Cell(cellKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4UdrInteriorCell",
                    Flags = Cell.Flag.IsInteriorCell
                };

                var priorParent = new PlacedObject(priorParentKey, Fallout4Release.Fallout4) { Position = new P3Float(0f, 0f, 0f) };
                priorParent.Base.FormKey = staticKey;
                masterCell.Persistent.Add(priorParent);

                var teleportDoor = new PlacedObject(teleportDoorKey, Fallout4Release.Fallout4) { Position = new P3Float(10f, 0f, 0f) };
                teleportDoor.Base.FormKey = staticKey;
                masterCell.Persistent.Add(teleportDoor);

                var linkedRef = new PlacedObject(linkedRefKey, Fallout4Release.Fallout4) { Position = new P3Float(20f, 0f, 0f) };
                linkedRef.Base.FormKey = staticKey;
                masterCell.Persistent.Add(linkedRef);

                // 1. Non-persistent REFR with XTEL, prior XESP, Scale, Ownership, LinkedReferences
                var tempRefr = new PlacedObject(tempRefrKey, Fallout4Release.Fallout4)
                {
                    Scale = 1.4f,
                    Position = new P3Float(200f, -350f, 640f),
                    Rotation = new P3Float(0.2f, 0.4f, 0.6f),
                    EnableParent = new EnableParent
                    {
                        Reference = new FormLink<IPlacedGetter>(priorParentKey),
                        Flags = EnableParent.Flag.PopIn
                    },
                    TeleportDestination = new TeleportDestination
                    {
                        Door = new FormLink<IPlacedObjectGetter>(teleportDoorKey),
                        Position = new P3Float(5f, 6f, 7f),
                        Rotation = new P3Float(0f, 0f, 0f)
                    },
                    Ownership = new Ownership { Owner = new FormLinkNullable<IOwnerGetter>(factionKey) }
                };
                tempRefr.Base.FormKey = staticKey;
                tempRefr.LinkedReferences.Add(new LinkedReferences { Reference = new FormLink<IPlacedGetter>(linkedRefKey) });
                masterCell.Temporary.Add(tempRefr);

                // 2. Persistent REFR
                var persistRefr = new PlacedObject(persistRefrKey, Fallout4Release.Fallout4)
                {
                    MajorRecordFlagsRaw = unchecked((int)RawBinaryFixtureHelpers.PersistentFlag),
                    Position = new P3Float(10f, 20f, 888.25f),
                    Rotation = new P3Float(0f, 0f, 1.0f),
                    TeleportDestination = new TeleportDestination { Door = new FormLink<IPlacedObjectGetter>(teleportDoorKey) }
                };
                persistRefr.Base.FormKey = staticKey;
                masterCell.Persistent.Add(persistRefr);

                // 3. Multi-master REFR
                var baseMultiRefr = new PlacedObject(multiMasterRefrKey, Fallout4Release.Fallout4)
                {
                    Scale = 1.0f,
                    Position = new P3Float(10f, 20f, 30f)
                };
                baseMultiRefr.Base.FormKey = staticKey;
                masterCell.Temporary.Add(baseMultiRefr);

                // 4..12. Remaining 9 FO4 repairable signatures
                var achr = new PlacedNpc(achrKey, Fallout4Release.Fallout4) { Position = new P3Float(11f, 22f, 33f) };
                achr.Base.FormKey = npcKey;
                masterCell.Temporary.Add(achr);

                var pgre = new PlacedTrap(pgreKey, Fallout4Release.Fallout4) { Position = new P3Float(12f, 22f, 33f) };
                pgre.Projectile.FormKey = projKey;
                masterCell.Temporary.Add(pgre);

                var pmis = new PlacedMissile(pmisKey, Fallout4Release.Fallout4) { Position = new P3Float(13f, 22f, 33f) };
                pmis.Projectile.FormKey = projKey;
                masterCell.Temporary.Add(pmis);

                var phzd = new PlacedHazard(phzdKey, Fallout4Release.Fallout4) { Position = new P3Float(14f, 22f, 33f) };
                phzd.Hazard.FormKey = hazardKey;
                masterCell.Temporary.Add(phzd);

                var parw = new PlacedArrow(parwKey, Fallout4Release.Fallout4) { Position = new P3Float(15f, 22f, 33f) };
                parw.Projectile.FormKey = projKey;
                masterCell.Temporary.Add(parw);

                var pbar = new PlacedBarrier(pbarKey, Fallout4Release.Fallout4) { Position = new P3Float(16f, 22f, 33f) };
                pbar.Projectile.FormKey = projKey;
                masterCell.Temporary.Add(pbar);

                var pbea = new PlacedBeam(pbeaKey, Fallout4Release.Fallout4) { Position = new P3Float(17f, 22f, 33f) };
                pbea.Projectile.FormKey = projKey;
                masterCell.Temporary.Add(pbea);

                var pcon = new PlacedCone(pconKey, Fallout4Release.Fallout4) { Position = new P3Float(18f, 22f, 33f) };
                pcon.Projectile.FormKey = projKey;
                masterCell.Temporary.Add(pcon);

                var pfla = new PlacedFlame(pflaKey, Fallout4Release.Fallout4) { Position = new P3Float(19f, 22f, 33f) };
                pfla.Projectile.FormKey = projKey;
                masterCell.Temporary.Add(pfla);

                var danglingRefr = new PlacedObject(danglingRefrKey, Fallout4Release.Fallout4) { Position = new P3Float(40f, 50f, 60f) };
                danglingRefr.Base.FormKey = danglingBaseKey;
                masterCell.Temporary.Add(danglingRefr);

                masterCell.NavigationMeshes.Add(CreateSimpleFo4Navmesh(navmKey, cellKey, "Fo4UdrNavmesh"));
                AddInteriorCell(master, masterCell);

                // MidMaster overrides multiMasterRefrKey non-deleted
                var midMaster = CreateTargetMod(midKey, Fallout4Esm);
                midMaster.ModHeader.Flags |= Fallout4ModHeader.HeaderFlag.Master;
                var midCell = new Cell(cellKey, Fallout4Release.Fallout4) { EditorID = "Fo4UdrInteriorCell", Flags = Cell.Flag.IsInteriorCell };
                var midMultiRefr = new PlacedObject(multiMasterRefrKey, Fallout4Release.Fallout4)
                {
                    Scale = 2.5f,
                    Position = new P3Float(555f, 666f, 777f)
                };
                midMultiRefr.Base.FormKey = staticKey;
                midCell.Temporary.Add(midMultiRefr);
                AddInteriorCell(midMaster, midCell);

                // Target deletes all 12 repairable placed refs + dangling + injected + NAVM
                var target = CreateTargetMod(targetKey, Fallout4Esm, midKey);
                var targetCell = new Cell(cellKey, Fallout4Release.Fallout4) { EditorID = "Fo4UdrInteriorCell", Flags = Cell.Flag.IsInteriorCell };
                targetCell.Temporary.Add(new PlacedObject(tempRefrKey, Fallout4Release.Fallout4) { IsDeleted = true });
                targetCell.Persistent.Add(new PlacedObject(persistRefrKey, Fallout4Release.Fallout4)
                {
                    IsDeleted = true,
                    MajorRecordFlagsRaw = unchecked((int)(RawBinaryFixtureHelpers.DeletedFlag | RawBinaryFixtureHelpers.PersistentFlag))
                });
                targetCell.Temporary.Add(new PlacedObject(multiMasterRefrKey, Fallout4Release.Fallout4) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedNpc(achrKey, Fallout4Release.Fallout4) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedTrap(pgreKey, Fallout4Release.Fallout4) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedMissile(pmisKey, Fallout4Release.Fallout4) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedHazard(phzdKey, Fallout4Release.Fallout4) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedArrow(parwKey, Fallout4Release.Fallout4) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedBarrier(pbarKey, Fallout4Release.Fallout4) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedBeam(pbeaKey, Fallout4Release.Fallout4) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedCone(pconKey, Fallout4Release.Fallout4) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedFlame(pflaKey, Fallout4Release.Fallout4) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedObject(danglingRefrKey, Fallout4Release.Fallout4) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedObject(injectedDeletedRefrKey, Fallout4Release.Fallout4) { IsDeleted = true });
                targetCell.NavigationMeshes.Add(new NavigationMesh(navmKey, Fallout4Release.Fallout4) { IsDeleted = true });
                AddInteriorCell(target, targetCell);

                return
                [
                    new MaterializedFixtureFile(Fallout4Esm.FileName, RawBinaryFixtureHelpers.SerializeFallout4Mod(master)),
                    new MaterializedFixtureFile(midMasterName, RawBinaryFixtureHelpers.SerializeFallout4Mod(midMaster, explicitMasterOrder: [Fallout4Esm])),
                    new MaterializedFixtureFile(targetName, RawBinaryFixtureHelpers.SerializeFallout4Mod(target, explicitMasterOrder: [Fallout4Esm, midKey]))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 5. multi-pass-convergence (includes QUST -> DIAL -> INFO + CELL + WRLD!)
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildMultiPassConvergence()
    {
        const string targetName = "Fo4MultiPassConvergence.esp";
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "multi-pass-convergence",
            TargetGame = TargetGame.Fallout4,
            Description = "Passes 1 -> 2 -> 3 cascading parent container (CELL/WRLD/DIAL/QUST) ITM removal and bottom-up empty GRUP/Block/SubBlock pruning.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [Fallout4Esm.FileName],
            LoadOrderPluginFileNames = [Fallout4Esm.FileName, targetName],
            BuildFiles = () =>
            {
                var staticKey = new FormKey(Fallout4Esm, 0x000801);
                var intCellKey = new FormKey(Fallout4Esm, 0x000900);
                var intRefKey = new FormKey(Fallout4Esm, 0x000901);
                var wrldKey = new FormKey(Fallout4Esm, 0x000910);
                var extCellKey = new FormKey(Fallout4Esm, 0x000911);
                var extRefKey = new FormKey(Fallout4Esm, 0x000912);
                var qustKey = new FormKey(Fallout4Esm, 0x000920);
                var dialKey = new FormKey(Fallout4Esm, 0x000921);
                var infoKey = new FormKey(Fallout4Esm, 0x000922);

                var master = CreateBaseFallout4Mod();
                master.Statics.AddNew(staticKey).EditorID = "Fo4MultiPassStatic";

                // Interior CELL -> REFR
                var masterIntCell = new Cell(intCellKey, Fallout4Release.Fallout4) { EditorID = "Fo4MultiPassIntCell", Flags = Cell.Flag.IsInteriorCell };
                var masterIntRef = new PlacedObject(intRefKey, Fallout4Release.Fallout4) { Position = new P3Float(1f, 2f, 3f) };
                masterIntRef.Base.FormKey = staticKey;
                masterIntCell.Temporary.Add(masterIntRef);
                AddInteriorCell(master, masterIntCell);

                // WRLD -> Exterior CELL -> REFR
                var masterExtCell = new Cell(extCellKey, Fallout4Release.Fallout4) { EditorID = "Fo4MultiPassExtCell", Grid = new CellGrid { Point = new P2Int(0, 0) } };
                var masterExtRef = new PlacedObject(extRefKey, Fallout4Release.Fallout4) { Position = new P3Float(100f, 200f, 50f) };
                masterExtRef.Base.FormKey = staticKey;
                masterExtCell.Temporary.Add(masterExtRef);
                AddWorldspaceWithExteriorCell(master, wrldKey, "Fo4MultiPassWorld", masterExtCell);

                // QUST -> DIAL -> INFO (3-level FO4 QuestChildren GRUP(10) cascade!)
                var masterQuest = master.Quests.AddNew(qustKey);
                masterQuest.EditorID = "Fo4MultiPassQuest";
                var masterDial = new DialogTopic(dialKey, Fallout4Release.Fallout4) { EditorID = "Fo4MultiPassTopic" };
                masterDial.Responses.Add(new DialogResponses(infoKey, Fallout4Release.Fallout4) { EditorID = "Fo4MultiPassInfo" });
                masterQuest.DialogTopics.Add(masterDial);

                // Target: identical copies of all 3 hierarchies + 1 kept new MISC
                var target = CreateTargetMod(targetKey, Fallout4Esm);
                var targetIntCell = new Cell(intCellKey, Fallout4Release.Fallout4) { EditorID = "Fo4MultiPassIntCell", Flags = Cell.Flag.IsInteriorCell };
                var targetIntRef = new PlacedObject(intRefKey, Fallout4Release.Fallout4) { Position = new P3Float(1f, 2f, 3f) };
                targetIntRef.Base.FormKey = staticKey;
                targetIntCell.Temporary.Add(targetIntRef);
                AddInteriorCell(target, targetIntCell);

                var targetExtCell = new Cell(extCellKey, Fallout4Release.Fallout4) { EditorID = "Fo4MultiPassExtCell", Grid = new CellGrid { Point = new P2Int(0, 0) } };
                var targetExtRef = new PlacedObject(extRefKey, Fallout4Release.Fallout4) { Position = new P3Float(100f, 200f, 50f) };
                targetExtRef.Base.FormKey = staticKey;
                targetExtCell.Temporary.Add(targetExtRef);
                AddWorldspaceWithExteriorCell(target, wrldKey, "Fo4MultiPassWorld", targetExtCell);

                var targetQuest = new Quest(qustKey, Fallout4Release.Fallout4) { EditorID = "Fo4MultiPassQuest" };
                var targetDial = new DialogTopic(dialKey, Fallout4Release.Fallout4) { EditorID = "Fo4MultiPassTopic" };
                targetDial.Responses.Add(new DialogResponses(infoKey, Fallout4Release.Fallout4) { EditorID = "Fo4MultiPassInfo" });
                targetQuest.DialogTopics.Add(targetDial);
                target.Quests.Add(targetQuest);

                target.MiscItems.Add(new MiscItem(new FormKey(targetKey, 0x000999), Fallout4Release.Fallout4) { EditorID = "Fo4MultiPassKeptRecord" });

                return
                [
                    new MaterializedFixtureFile(Fallout4Esm.FileName, RawBinaryFixtureHelpers.SerializeFallout4Mod(master)),
                    new MaterializedFixtureFile(targetName, RawBinaryFixtureHelpers.SerializeFallout4Mod(target))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 6. nested-cell-wrld-navm-navi
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildNestedCellWrldNavmNavi()
    {
        const string targetName = "Fo4NestedCellWrldNavmNavi.esp";
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "nested-cell-wrld-navm-navi",
            TargetGame = TargetGame.Fallout4,
            Description = "TES4.INCC recount, WRLD\\OFST stripping on modified compressed/uncompressed worldspaces & preservation on untouched worldspace, interior CELL\\XCLW ignore, XLRL cpBenignIfAdded, NAVM EdgeLinks ignore, NAVI never removed, and PartialForm (0x4000) inheritance.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [Fallout4Esm.FileName],
            LoadOrderPluginFileNames = [Fallout4Esm.FileName, targetName],
            BuildFiles = () =>
            {
                var staticKey = new FormKey(Fallout4Esm, 0x000801);
                var locKey = new FormKey(Fallout4Esm, 0x000802);
                var xclwCellKey = new FormKey(Fallout4Esm, 0x000900);
                var keptCellKey = new FormKey(Fallout4Esm, 0x000901);
                var partialCellKey = new FormKey(Fallout4Esm, 0x000902);
                var xlrlRefKey = new FormKey(Fallout4Esm, 0x000903);
                var xlrlChangedRefKey = new FormKey(Fallout4Esm, 0x000906);
                var navmEdgeKey = new FormKey(Fallout4Esm, 0x000904);
                var naviKey = new FormKey(Fallout4Esm, 0x000905);

                var wrldUncompKey = new FormKey(Fallout4Esm, 0x000910);
                var extUncompItmCellKey = new FormKey(Fallout4Esm, 0x000911);
                var extUncompKeptCellKey = new FormKey(Fallout4Esm, 0x000912);

                var wrldCompKey = new FormKey(Fallout4Esm, 0x000920);
                var extCompItmCellKey = new FormKey(Fallout4Esm, 0x000921);
                var extCompKeptCellKey = new FormKey(Fallout4Esm, 0x000922);

                var wrldUntouchedKey = new FormKey(Fallout4Esm, 0x000930);

                var master = CreateBaseFallout4Mod();
                master.Statics.AddNew(staticKey).EditorID = "Fo4NestedStatic";
                master.Locations.AddNew(locKey).EditorID = "Fo4NestedLocation";

                AddInteriorCell(master, new Cell(xclwCellKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4InteriorXclwCell",
                    Flags = Cell.Flag.IsInteriorCell,
                    WaterHeight = 0f
                });

                var masterKeptCell = new Cell(keptCellKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4InteriorNestedKeptCell",
                    Flags = Cell.Flag.IsInteriorCell
                };
                var masterXlrlRef = new PlacedObject(xlrlRefKey, Fallout4Release.Fallout4) { Position = new P3Float(10f, 10f, 10f) };
                masterXlrlRef.Base.FormKey = staticKey;
                masterKeptCell.Temporary.Add(masterXlrlRef);
                var masterXlrlChangedRef = new PlacedObject(xlrlChangedRefKey, Fallout4Release.Fallout4)
                {
                    Position = new P3Float(20f, 20f, 20f),
                    LocationReference = new FormLinkNullable<ILocationGetter>(locKey)
                };
                masterXlrlChangedRef.Base.FormKey = staticKey;
                masterKeptCell.Temporary.Add(masterXlrlChangedRef);
                masterKeptCell.NavigationMeshes.Add(CreateSimpleFo4Navmesh(navmEdgeKey, keptCellKey, "Fo4EdgeLinkNavm", includeEdgeLink: false));
                AddInteriorCell(master, masterKeptCell);

                AddInteriorCell(master, new Cell(partialCellKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4PartialFormCell",
                    Flags = Cell.Flag.IsInteriorCell,
                    Location = new FormLinkNullable<ILocationGetter>(locKey)
                });

                master.NavigationMeshInfoMaps.Add(new NavigationMeshInfoMap(naviKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4NavMeshInfoMapBase",
                    NavMeshVersion = 15
                });

                AddWorldspaceWithTwoExteriorCells(
                    master,
                    wrldUncompKey,
                    "Fo4WrldUncompOfst",
                    new Cell(extUncompItmCellKey, Fallout4Release.Fallout4) { EditorID = "Fo4ExtUncompItm", Grid = new CellGrid { Point = new P2Int(0, 0) } },
                    new Cell(extUncompKeptCellKey, Fallout4Release.Fallout4) { EditorID = "Fo4ExtUncompKept", Grid = new CellGrid { Point = new P2Int(1, 0) } });

                AddWorldspaceWithTwoExteriorCells(
                    master,
                    wrldCompKey,
                    "Fo4WrldCompOfst",
                    new Cell(extCompItmCellKey, Fallout4Release.Fallout4) { EditorID = "Fo4ExtCompItm", Grid = new CellGrid { Point = new P2Int(0, 0) } },
                    new Cell(extCompKeptCellKey, Fallout4Release.Fallout4) { EditorID = "Fo4ExtCompKept", Grid = new CellGrid { Point = new P2Int(1, 0) } });

                master.Worldspaces.Add(CreateCompleteFallout4Worldspace(wrldUntouchedKey, "Fo4WrldUntouchedOfst"));

                // Target
                var target = CreateTargetMod(targetKey, Fallout4Esm);

                AddInteriorCell(target, new Cell(xclwCellKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4InteriorXclwCell",
                    Flags = Cell.Flag.IsInteriorCell,
                    WaterHeight = 99.5f
                });

                var targetKeptCell = new Cell(keptCellKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4InteriorNestedKeptCell",
                    Flags = Cell.Flag.IsInteriorCell | Cell.Flag.HasWater
                };
                var targetXlrlRef = new PlacedObject(xlrlRefKey, Fallout4Release.Fallout4)
                {
                    Position = new P3Float(10f, 10f, 10f),
                    LocationReference = new FormLinkNullable<ILocationGetter>(locKey) // Added XLRL -> cpBenignIfAdded -> ITM REMOVED!
                };
                targetXlrlRef.Base.FormKey = staticKey;
                targetKeptCell.Temporary.Add(targetXlrlRef);
                var targetXlrlChangedRef = new PlacedObject(xlrlChangedRefKey, Fallout4Release.Fallout4)
                {
                    Position = new P3Float(20f, 20f, 20f) // Removed Master's XLRL -> cpNormal -> PRESERVED!
                };
                targetXlrlChangedRef.Base.FormKey = staticKey;
                targetKeptCell.Temporary.Add(targetXlrlChangedRef);
                targetKeptCell.NavigationMeshes.Add(CreateSimpleFo4Navmesh(navmEdgeKey, keptCellKey, "Fo4EdgeLinkNavm", includeEdgeLink: true));
                AddInteriorCell(target, targetKeptCell);

                AddInteriorCell(target, new Cell(partialCellKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4PartialFormCell",
                    Flags = Cell.Flag.IsInteriorCell,
                    MajorRecordFlagsRaw = unchecked((int)RawBinaryFixtureHelpers.PartialFormFlag)
                });

                target.NavigationMeshInfoMaps.Add(new NavigationMeshInfoMap(naviKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4NavMeshInfoMapBase",
                    NavMeshVersion = 15
                });

                AddWorldspaceWithTwoExteriorCells(
                    target,
                    wrldUncompKey,
                    "Fo4WrldUncompOfst",
                    new Cell(extUncompItmCellKey, Fallout4Release.Fallout4) { EditorID = "Fo4ExtUncompItm", Grid = new CellGrid { Point = new P2Int(0, 0) } },
                    new Cell(extUncompKeptCellKey, Fallout4Release.Fallout4) { EditorID = "Fo4ExtUncompKeptModified", Grid = new CellGrid { Point = new P2Int(1, 0) } });

                AddWorldspaceWithTwoExteriorCells(
                    target,
                    wrldCompKey,
                    "Fo4WrldCompOfst",
                    new Cell(extCompItmCellKey, Fallout4Release.Fallout4) { EditorID = "Fo4ExtCompItm", Grid = new CellGrid { Point = new P2Int(0, 0) } },
                    new Cell(extCompKeptCellKey, Fallout4Release.Fallout4) { EditorID = "Fo4ExtCompKeptModified", Grid = new CellGrid { Point = new P2Int(1, 0) } });

                target.Worldspaces.Add(CreateCompleteFallout4Worldspace(wrldUntouchedKey, "Fo4WrldUntouchedOfstModified"));

                var targetBytes = RawBinaryFixtureHelpers.SerializeFallout4Mod(target);
                byte[] staleOfst = [0x10, 0x00, 0x00, 0x00, 0x20, 0x00, 0x00, 0x00];

                // Insert OFST right before CLSZ (exact FO4 WRLD schema order: OFST precedes CLSZ).
                static byte[] InsertOfstBeforeClsz(byte[] raw, byte[] ofstPayload)
                    => RawBinaryFixtureHelpers.ReplaceSubrecords(raw, subs =>
                    {
                        var result = new List<(string Signature, byte[] RawBytes)>();
                        var inserted = false;
                        foreach (var sub in subs)
                        {
                            if (!inserted && sub.Signature == "CLSZ")
                            {
                                result.Add(("OFST", RawBinaryFixtureHelpers.BuildSubrecord("OFST", ofstPayload)));
                                inserted = true;
                            }

                            result.Add(sub);
                        }

                        if (!inserted)
                        {
                            result.Add(("OFST", RawBinaryFixtureHelpers.BuildSubrecord("OFST", ofstPayload)));
                        }

                        return result;
                    });

                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes, GameRelease.Fallout4, targetKey, wrldUncompKey, "WRLD",
                    raw => InsertOfstBeforeClsz(raw, staleOfst));
                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes, GameRelease.Fallout4, targetKey, wrldCompKey, "WRLD",
                    raw => RawBinaryFixtureHelpers.CompressMajorRecordBytes(
                        InsertOfstBeforeClsz(raw, staleOfst)));
                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes, GameRelease.Fallout4, targetKey, wrldUntouchedKey, "WRLD",
                    raw => InsertOfstBeforeClsz(raw, staleOfst));

                return
                [
                    new MaterializedFixtureFile(Fallout4Esm.FileName, RawBinaryFixtureHelpers.SerializeFallout4Mod(master)),
                    new MaterializedFixtureFile(targetName, targetBytes)
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 7. semantic-normalizations
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildSemanticNormalizations()
    {
        const string targetName = "Fo4SemanticNormalizations.esp";
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "semantic-normalizations",
            TargetGame = TargetGame.Fallout4,
            Description = "Float ±0.0/near-zero, angle [0,2π) & degree rounding, case-insensitive normal strings vs case-sensitive EDID, subrecord reordering, sorted KWDA arrays, VCS1/VCS2/FormVersion ignore, and uniform Compressed flag ignore (with Compressed-only WEAP ITM divergence).",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [Fallout4Esm.FileName],
            LoadOrderPluginFileNames = [Fallout4Esm.FileName, targetName],
            ExpectedDeliberateDivergences =
            [
                new FixtureDeliberateDivergence(
                    FixtureDeliberateDivergenceReason.CompressedOnlyItm,
                    "WEAP 0x000807 differs from Fallout4.esm solely in the Compressed (0x00040000) header flag; AutoQACNative ignores Compressed uniformly across all record types and removes it as ITM.",
                    "WEAP [00000807]",
                    "Fallout4.esm:000807")
            ],
            BuildFiles = () =>
            {
                var kw1Key = new FormKey(Fallout4Esm, 0x000701);
                var kw2Key = new FormKey(Fallout4Esm, 0x000702);
                var staticKey = new FormKey(Fallout4Esm, 0x000703);
                var cellKey = new FormKey(Fallout4Esm, 0x000710);

                var floatWeapKey = new FormKey(Fallout4Esm, 0x000801);
                var angleRefKey = new FormKey(Fallout4Esm, 0x000802);
                var ciMiscKey = new FormKey(Fallout4Esm, 0x000803);
                var csEdidWeapKey = new FormKey(Fallout4Esm, 0x000804);
                var reorderRefKey = new FormKey(Fallout4Esm, 0x000805);
                var sortedKwWeapKey = new FormKey(Fallout4Esm, 0x000806);
                var compWeapKey = new FormKey(Fallout4Esm, 0x000807);
                var compNpcKey = new FormKey(Fallout4Esm, 0x000808);
                var vcsMiscKey = new FormKey(Fallout4Esm, 0x000809);

                var master = CreateBaseFallout4Mod();
                master.Keywords.AddNew(kw1Key).EditorID = "Fo4KwAlpha";
                master.Keywords.AddNew(kw2Key).EditorID = "Fo4KwBeta";
                master.Statics.AddNew(staticKey).EditorID = "Fo4NormStatic";

                master.Weapons.Add(new Weapon(floatWeapKey, Fallout4Release.Fallout4) { EditorID = "Fo4FloatZeroGun", Weight = 0.0f });

                var masterCell = new Cell(cellKey, Fallout4Release.Fallout4) { EditorID = "Fo4NormAngleCell", Flags = Cell.Flag.IsInteriorCell };
                var masterAngleRef = new PlacedObject(angleRefKey, Fallout4Release.Fallout4)
                {
                    Position = new P3Float(0.0f, 10.0f, 20.0f),
                    Rotation = new P3Float(0.0f, 0.0f, (float)(45.0 * Math.PI / 180.0))
                };
                masterAngleRef.Base.FormKey = staticKey;
                masterCell.Temporary.Add(masterAngleRef);

                var masterReorderRef = new PlacedObject(reorderRefKey, Fallout4Release.Fallout4)
                {
                    Scale = 1.25f,
                    Position = new P3Float(30.0f, 40.0f, 50.0f),
                    Rotation = new P3Float(0.0f, 0.0f, 0.0f)
                };
                masterReorderRef.Base.FormKey = staticKey;
                masterCell.Temporary.Add(masterReorderRef);
                AddInteriorCell(master, masterCell);

                master.MiscItems.Add(new MiscItem(ciMiscKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4CaseInsensitiveModelMisc",
                    Model = new Model { File = "Props\\Test\\Wrench.nif" }
                });

                master.Weapons.Add(new Weapon(csEdidWeapKey, Fallout4Release.Fallout4) { EditorID = "Fo4CaseSensitiveRifle", BaseDamage = 15 });

                master.Weapons.Add(new Weapon(sortedKwWeapKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4SortedKwdaGun",
                    Keywords = [kw1Key.ToLink<IKeywordGetter>(), kw2Key.ToLink<IKeywordGetter>()],
                    BaseDamage = 20
                });

                master.Weapons.Add(new Weapon(compWeapKey, Fallout4Release.Fallout4) { EditorID = "Fo4CompressedOnlyWeap", BaseDamage = 12 });
                master.Npcs.Add(new Npc(compNpcKey, Fallout4Release.Fallout4) { EditorID = "Fo4CompressedOnlyNpc" });
                master.MiscItems.Add(new MiscItem(vcsMiscKey, Fallout4Release.Fallout4) { EditorID = "Fo4VcsHeaderMisc", Value = 10 });

                // Target
                var target = CreateTargetMod(targetKey, Fallout4Esm);
                target.Weapons.Add(new Weapon(floatWeapKey, Fallout4Release.Fallout4) { EditorID = "Fo4FloatZeroGun", Weight = -0.0f });

                var targetCell = new Cell(cellKey, Fallout4Release.Fallout4) { EditorID = "Fo4NormAngleCell", Flags = Cell.Flag.IsInteriorCell | Cell.Flag.HasWater };
                var targetAngleRef = new PlacedObject(angleRefKey, Fallout4Release.Fallout4)
                {
                    Position = new P3Float(-0.0f, 10.0f, 20.0f),
                    Rotation = new P3Float(-0.0f, 0.0000001f, (float)(45.00002 * Math.PI / 180.0))
                };
                targetAngleRef.Base.FormKey = staticKey;
                targetCell.Temporary.Add(targetAngleRef);

                var targetReorderRef = new PlacedObject(reorderRefKey, Fallout4Release.Fallout4)
                {
                    Scale = 1.25f,
                    Position = new P3Float(30.0f, 40.0f, 50.0f),
                    Rotation = new P3Float(0.0f, 0.0f, 0.0f)
                };
                targetReorderRef.Base.FormKey = staticKey;
                targetCell.Temporary.Add(targetReorderRef);
                AddInteriorCell(target, targetCell);

                target.MiscItems.Add(new MiscItem(ciMiscKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4CaseInsensitiveModelMisc",
                    Model = new Model { File = "PROPS\\TEST\\WRENCH.NIF" }
                });

                target.Weapons.Add(new Weapon(csEdidWeapKey, Fallout4Release.Fallout4) { EditorID = "fo4casesensitiverifle", BaseDamage = 15 });

                target.Weapons.Add(new Weapon(sortedKwWeapKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4SortedKwdaGun",
                    Keywords = [kw2Key.ToLink<IKeywordGetter>(), kw1Key.ToLink<IKeywordGetter>()],
                    BaseDamage = 20
                });

                target.Weapons.Add(new Weapon(compWeapKey, Fallout4Release.Fallout4) { EditorID = "Fo4CompressedOnlyWeap", BaseDamage = 12 });
                target.Npcs.Add(new Npc(compNpcKey, Fallout4Release.Fallout4) { EditorID = "Fo4CompressedOnlyNpc" });
                target.MiscItems.Add(new MiscItem(vcsMiscKey, Fallout4Release.Fallout4) { EditorID = "Fo4VcsHeaderMisc", Value = 10 });

                var targetBytes = RawBinaryFixtureHelpers.SerializeFallout4Mod(target);

                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes, GameRelease.Fallout4, targetKey, reorderRefKey, "REFR",
                    raw => RawBinaryFixtureHelpers.ReplaceSubrecords(raw, subs => subs.Reverse()));

                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes, GameRelease.Fallout4, targetKey, compWeapKey, "WEAP",
                    RawBinaryFixtureHelpers.CompressMajorRecordBytes);
                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes, GameRelease.Fallout4, targetKey, compNpcKey, "NPC_",
                    RawBinaryFixtureHelpers.CompressMajorRecordBytes);
                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes, GameRelease.Fallout4, targetKey, vcsMiscKey, "MISC",
                    raw => RawBinaryFixtureHelpers.SetRecordHeaderFields(raw, versionControl: 0x0506_0708u, formVersion: 130, version2: 9));

                return
                [
                    new MaterializedFixtureFile(Fallout4Esm.FileName, RawBinaryFixtureHelpers.SerializeFallout4Mod(master)),
                    new MaterializedFixtureFile(targetName, targetBytes)
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 8. header-flags-and-esl-bounds
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildHeaderFlagsAndEslBounds()
    {
        const string esmName = "Fo4HeaderFlagMaster.esm";
        const string eslName = "Fo4HeaderFlagLight.esl";
        const string lightEspName = "Fo4LightFlagged.esp";
        var esmKey = ModKey.FromNameAndExtension(esmName);
        var eslKey = ModKey.FromNameAndExtension(eslName);
        var lightEspKey = ModKey.FromNameAndExtension(lightEspName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "header-flags-and-esl-bounds",
            TargetGame = TargetGame.Fallout4,
            Description = "Header flag enforcement for .esm (Master bit), .esl (Master + Light bits), and light-flagged .esp (Light bit only) plus Light (0x000..0xFFF) FormID bounds.",
            TargetPluginFileName = lightEspName,
            QueuePlugins = [esmName, eslName, lightEspName],
            MasterPluginFileNames = [Fallout4Esm.FileName],
            LoadOrderPluginFileNames = [Fallout4Esm.FileName, esmName, eslName, lightEspName],
            BuildFiles = () =>
            {
                var weapKey = new FormKey(Fallout4Esm, 0x000801);
                var master = CreateBaseFallout4Mod();
                master.Weapons.Add(new Weapon(weapKey, Fallout4Release.Fallout4) { EditorID = "Fo4FlagBaseGun" });

                var esm = CreateTargetMod(esmKey, Fallout4Esm);
                esm.Weapons.Add(new Weapon(weapKey, Fallout4Release.Fallout4) { EditorID = "Fo4FlagBaseGun" });
                esm.MiscItems.Add(new MiscItem(new FormKey(esmKey, 0x000810), Fallout4Release.Fallout4) { EditorID = "Fo4EsmKeptMisc" });
                var esmBytes = RawBinaryFixtureHelpers.SetTes4HeaderFlags(RawBinaryFixtureHelpers.SerializeFallout4Mod(esm), 0u);

                var esl = CreateTargetMod(eslKey, Fallout4Esm);
                esl.Weapons.Add(new Weapon(weapKey, Fallout4Release.Fallout4) { EditorID = "Fo4FlagBaseGun" });
                esl.MiscItems.Add(new MiscItem(new FormKey(eslKey, 0x000820), Fallout4Release.Fallout4) { EditorID = "Fo4EslBoundsMisc" });
                var eslBytes = RawBinaryFixtureHelpers.SetTes4HeaderFlags(RawBinaryFixtureHelpers.SerializeFallout4Mod(esl), 0u);

                var lightEsp = CreateTargetMod(lightEspKey, Fallout4Esm);
                lightEsp.ModHeader.Flags |= Fallout4ModHeader.HeaderFlag.Small;
                lightEsp.Weapons.Add(new Weapon(weapKey, Fallout4Release.Fallout4) { EditorID = "Fo4FlagBaseGun" });
                lightEsp.MiscItems.Add(new MiscItem(new FormKey(lightEspKey, 0x000830), Fallout4Release.Fallout4) { EditorID = "Fo4LightEspBoundsMisc" });
                var lightEspBytes = RawBinaryFixtureHelpers.SerializeFallout4Mod(lightEsp);

                return
                [
                    new MaterializedFixtureFile(Fallout4Esm.FileName, RawBinaryFixtureHelpers.SerializeFallout4Mod(master)),
                    new MaterializedFixtureFile(esmName, esmBytes),
                    new MaterializedFixtureFile(eslName, eslBytes),
                    new MaterializedFixtureFile(lightEspName, lightEspBytes)
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 9. localized-strings-and-mapmarker (packed FO4 GNRL BA2 + loose Strings/)
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildLocalizedStringsAndMapMarker()
    {
        const string locMasterName = "Fo4LocMaster.esm";
        const string locMasterBa2 = "Fo4LocMaster - Main.ba2";
        const string targetName = "Fo4LocTarget.esp";
        var locMasterKey = ModKey.FromNameAndExtension(locMasterName);
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "localized-strings-and-mapmarker",
            TargetGame = TargetGame.Fallout4,
            Description = "Localized TES4 with multi-language ISO .STRINGS in both packed Fallout 4 GNRL BA2 and loose Strings/, non-English ITM detection, byte-for-byte .STRINGS ID preservation, and localized REFR.FULL MapMarker UDR skip guard.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [Fallout4Esm.FileName, locMasterName],
            LoadOrderPluginFileNames = [Fallout4Esm.FileName, locMasterName, targetName],
            UsesArchives = true,
            ArchiveFileNames = [locMasterBa2],
            ExpectedDeliberateDivergences =
            [
                new FixtureDeliberateDivergence(
                    FixtureDeliberateDivergenceReason.LocalizedMapMarkerUdrGuard,
                    "Deleted PlacedObject 0x01000902 carries a localized PlacedObjectMapMarker (REFR.FULL); AutoQACNative skips UDR repair with LocalizedMapMarkerSkipped warning to avoid emitting an invalid .STRINGS ID.",
                    "REFR [01000902]",
                    $"{locMasterName}:000902"),
                new FixtureDeliberateDivergence(
                    FixtureDeliberateDivergenceReason.LocalizedMultiLanguageItmPreserved,
                    "WEAP 0x01000802 has identical English (en) .STRINGS text but differs in German (de) .STRINGS; AutoQACNative inspects all languages and preserves it, whereas single-language FO4Edit 4.1.5s removes it as ITM.",
                    "WEAP [01000802]",
                    $"{locMasterName}:000802")
            ],
            BuildFiles = () =>
            {
                var baseFo4 = CreateBaseFallout4Mod();
                var staticKey = new FormKey(Fallout4Esm, 0x000801);
                baseFo4.Statics.AddNew(staticKey).EditorID = "Fo4LocStatic";

                var itmWeapKey = new FormKey(locMasterKey, 0x000801);
                var germanDiffWeapKey = new FormKey(locMasterKey, 0x000802);
                var cellKey = new FormKey(locMasterKey, 0x000900);
                var normalUdrKey = new FormKey(locMasterKey, 0x000901);
                var mapMarkerUdrKey = new FormKey(locMasterKey, 0x000902);

                var masterPkg = RawBinaryFixtureHelpers.CreateMasterPackage(GameRelease.Fallout4, locMasterKey, MasterStyle.Full, Fallout4Esm);
                var targetPkg = RawBinaryFixtureHelpers.CreateMasterPackage(GameRelease.Fallout4, targetKey, MasterStyle.Full, Fallout4Esm, locMasterKey);

                var masterItmWeap = ReplaceFullWithStringId(
                    RawBinaryFixtureHelpers.SerializeSingleRecord(
                        new Weapon(itmWeapKey, Fallout4Release.Fallout4) { EditorID = "Fo4LocItmWeap", Name = "placeholder", BaseDamage = 15 },
                        GameRelease.Fallout4,
                        masterPkg),
                    101u);
                var masterGermanWeap = ReplaceFullWithStringId(
                    RawBinaryFixtureHelpers.SerializeSingleRecord(
                        new Weapon(germanDiffWeapKey, Fallout4Release.Fallout4) { EditorID = "Fo4LocGermanDiffWeap", Name = "placeholder", BaseDamage = 20 },
                        GameRelease.Fallout4,
                        masterPkg),
                    102u);

                var masterCellBytes = RawBinaryFixtureHelpers.SerializeSingleRecord(
                    new Cell(cellKey, Fallout4Release.Fallout4) { EditorID = "Fo4LocTestCell", Flags = Cell.Flag.IsInteriorCell },
                    GameRelease.Fallout4,
                    masterPkg);
                var masterNormalRef = new PlacedObject(normalUdrKey, Fallout4Release.Fallout4) { Position = new P3Float(10f, 20f, 30f) };
                masterNormalRef.Base.FormKey = staticKey;
                var masterNormalRefBytes = RawBinaryFixtureHelpers.SerializeSingleRecord(masterNormalRef, GameRelease.Fallout4, masterPkg);

                var masterMapMarkerRef = new PlacedObject(mapMarkerUdrKey, Fallout4Release.Fallout4)
                {
                    Position = new P3Float(50f, 60f, 70f),
                    MapMarker = new PlacedObjectMapMarker
                    {
                        Name = "placeholder",
                        Type = PlacedObjectMapMarker.Types.City
                    }
                };
                masterMapMarkerRef.Base.FormKey = staticKey;
                var masterMapMarkerRefBytes = ReplaceFullWithStringId(
                    RawBinaryFixtureHelpers.SerializeSingleRecord(masterMapMarkerRef, GameRelease.Fallout4, masterPkg),
                    103u);

                var masterCellTemp = RawBinaryFixtureHelpers.BuildGrup(9, 0x0100_0900u, masterNormalRefBytes, masterMapMarkerRefBytes);
                var masterCellChildren = RawBinaryFixtureHelpers.BuildGrup(6, 0x0100_0900u, masterCellTemp);
                var masterCellSub = RawBinaryFixtureHelpers.BuildGrup(3, 0u, masterCellBytes, masterCellChildren);
                var masterCellBlock = RawBinaryFixtureHelpers.BuildGrup(2, 0u, masterCellSub);
                var masterCellTop = RawBinaryFixtureHelpers.BuildTopLevelGrup("CELL", masterCellBlock);
                var masterWeapTop = RawBinaryFixtureHelpers.BuildTopLevelGrup("WEAP", masterItmWeap, masterGermanWeap);
                var masterTes4 = RawBinaryFixtureHelpers.BuildTes4(
                    flags: RawBinaryFixtureHelpers.EsmFlag | RawBinaryFixtureHelpers.LocalizedFlag,
                    headerVersion: RawBinaryFixtureHelpers.Fallout4HeaderVersion,
                    formVersion: RawBinaryFixtureHelpers.Fallout4FormVersion,
                    numRecords: 11u,
                    masters: [Fallout4Esm.FileName],
                    incc: 1u);
                var locMasterBytes = RawBinaryFixtureHelpers.Combine(masterTes4, masterWeapTop, masterCellTop);

                // Target uses different string IDs (201 & 202)
                var targetItmWeap = ReplaceFullWithStringId(
                    RawBinaryFixtureHelpers.SerializeSingleRecord(
                        new Weapon(itmWeapKey, Fallout4Release.Fallout4) { EditorID = "Fo4LocItmWeap", Name = "placeholder", BaseDamage = 15 },
                        GameRelease.Fallout4,
                        targetPkg),
                    201u);
                var targetGermanWeap = ReplaceFullWithStringId(
                    RawBinaryFixtureHelpers.SerializeSingleRecord(
                        new Weapon(germanDiffWeapKey, Fallout4Release.Fallout4) { EditorID = "Fo4LocGermanDiffWeap", Name = "placeholder", BaseDamage = 20 },
                        GameRelease.Fallout4,
                        targetPkg),
                    202u);

                var targetCellBytes = RawBinaryFixtureHelpers.SerializeSingleRecord(
                    new Cell(cellKey, Fallout4Release.Fallout4) { EditorID = "Fo4LocTestCell", Flags = Cell.Flag.IsInteriorCell },
                    GameRelease.Fallout4,
                    targetPkg);
                var targetDelNormalBytes = RawBinaryFixtureHelpers.SerializeSingleRecord(
                    new PlacedObject(normalUdrKey, Fallout4Release.Fallout4) { IsDeleted = true },
                    GameRelease.Fallout4,
                    targetPkg);
                var targetDelMapMarkerBytes = RawBinaryFixtureHelpers.SerializeSingleRecord(
                    new PlacedObject(mapMarkerUdrKey, Fallout4Release.Fallout4) { IsDeleted = true },
                    GameRelease.Fallout4,
                    targetPkg);

                var targetCellTemp = RawBinaryFixtureHelpers.BuildGrup(9, 0x0100_0900u, targetDelNormalBytes, targetDelMapMarkerBytes);
                var targetCellChildren = RawBinaryFixtureHelpers.BuildGrup(6, 0x0100_0900u, targetCellTemp);
                var targetCellSub = RawBinaryFixtureHelpers.BuildGrup(3, 0u, targetCellBytes, targetCellChildren);
                var targetCellBlock = RawBinaryFixtureHelpers.BuildGrup(2, 0u, targetCellSub);
                var targetCellTop = RawBinaryFixtureHelpers.BuildTopLevelGrup("CELL", targetCellBlock);
                var targetWeapTop = RawBinaryFixtureHelpers.BuildTopLevelGrup("WEAP", targetItmWeap, targetGermanWeap);
                var targetTes4 = RawBinaryFixtureHelpers.BuildTes4(
                    flags: RawBinaryFixtureHelpers.LocalizedFlag,
                    headerVersion: RawBinaryFixtureHelpers.Fallout4HeaderVersion,
                    formVersion: RawBinaryFixtureHelpers.Fallout4FormVersion,
                    numRecords: 11u,
                    masters: [Fallout4Esm.FileName, locMasterName],
                    incc: 1u);
                var targetBytes = RawBinaryFixtureHelpers.Combine(targetTes4, targetWeapTop, targetCellTop);

                // Master strings packed inside Fo4LocMaster - Main.ba2 (ISO codes: en, de)
                var masterEn = SyntheticArchiveAndStringsBuilder.BuildStringsTable(
                    [(101u, "Institute Rifle"), (102u, "Commonwealth Pistol"), (103u, "Diamond City")],
                    StringsSource.Normal);
                var masterDe = SyntheticArchiveAndStringsBuilder.BuildStringsTable(
                    [(101u, "Institutsgewehr"), (102u, "Commonwealth-Pistole"), (103u, "Diamond City")],
                    StringsSource.Normal);
                var emptyDl = SyntheticArchiveAndStringsBuilder.BuildStringsTable([], StringsSource.DL);
                var emptyIl = SyntheticArchiveAndStringsBuilder.BuildStringsTable([], StringsSource.IL);

                var ba2Bytes = SyntheticArchiveAndStringsBuilder.BuildFallout4GnrlBa2(
                [
                    (SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("Fo4LocMaster", "en", StringsSource.Normal), masterEn),
                    (SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("Fo4LocMaster", "en", StringsSource.DL), emptyDl),
                    (SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("Fo4LocMaster", "en", StringsSource.IL), emptyIl),
                    (SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("Fo4LocMaster", "de", StringsSource.Normal), masterDe),
                    (SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("Fo4LocMaster", "de", StringsSource.DL), emptyDl),
                    (SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("Fo4LocMaster", "de", StringsSource.IL), emptyIl)
                ]);

                var targetEn = SyntheticArchiveAndStringsBuilder.BuildStringsTable(
                    [(201u, "Institute Rifle"), (202u, "Commonwealth Pistol")],
                    StringsSource.Normal);
                var targetDe = SyntheticArchiveAndStringsBuilder.BuildStringsTable(
                    [(201u, "Institutsgewehr"), (202u, "Geaenderte Pistole")],
                    StringsSource.Normal);

                return
                [
                    new MaterializedFixtureFile(Fallout4Esm.FileName, RawBinaryFixtureHelpers.SerializeFallout4Mod(baseFo4)),
                    new MaterializedFixtureFile(locMasterName, locMasterBytes),
                    new MaterializedFixtureFile(locMasterBa2, ba2Bytes),
                    new MaterializedFixtureFile(targetName, targetBytes),
                    new MaterializedFixtureFile(SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("Fo4LocTarget", "en", StringsSource.Normal), targetEn),
                    new MaterializedFixtureFile(SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("Fo4LocTarget", "en", StringsSource.DL), emptyDl),
                    new MaterializedFixtureFile(SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("Fo4LocTarget", "en", StringsSource.IL), emptyIl),
                    new MaterializedFixtureFile(SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("Fo4LocTarget", "de", StringsSource.Normal), targetDe),
                    new MaterializedFixtureFile(SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("Fo4LocTarget", "de", StringsSource.DL), emptyDl),
                    new MaterializedFixtureFile(SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("Fo4LocTarget", "de", StringsSource.IL), emptyIl)
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 10. unknown-subrecord-and-corruption
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildUnknownSubrecordAndCorruption()
    {
        const string targetName = "Fo4UnknownAndCorruptBody.esp";
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "unknown-subrecord-and-corruption",
            TargetGame = TargetGame.Fallout4,
            Description = "Unknown subrecord (never ITM, preserved verbatim + warning) and isolated malformed record body (preserved verbatim + RecordParseSkipped warning) alongside a normal ITM.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [Fallout4Esm.FileName],
            LoadOrderPluginFileNames = [Fallout4Esm.FileName, targetName],
            ExpectedDeliberateDivergences =
            [
                new FixtureDeliberateDivergence(
                    FixtureDeliberateDivergenceReason.UnknownSubrecordPreserved,
                    "WEAP 0x000802 carries an unknown QXYZ subrecord; AutoQACNative demotes it from ITM and preserves its bytes verbatim with UnknownSubrecordPreserved warning.",
                    "WEAP [00000802]",
                    "Fallout4.esm:000802"),
                new FixtureDeliberateDivergence(
                    FixtureDeliberateDivergenceReason.MalformedRecordBodyRecovered,
                    "MISC 0x000803 has a truncated inner subrecord body; AutoQACNative recovers cleanly by preserving the record verbatim with RecordParseSkipped warning.",
                    "MISC [00000803]",
                    "Fallout4.esm:000803")
            ],
            BuildFiles = () =>
            {
                var normalItmKey = new FormKey(Fallout4Esm, 0x000801);
                var unknownSubKey = new FormKey(Fallout4Esm, 0x000802);
                var corruptBodyKey = new FormKey(Fallout4Esm, 0x000803);

                var master = CreateBaseFallout4Mod();
                master.Weapons.Add(new Weapon(normalItmKey, Fallout4Release.Fallout4) { EditorID = "Fo4CleanableItmGun" });
                master.Weapons.Add(new Weapon(unknownSubKey, Fallout4Release.Fallout4) { EditorID = "Fo4UnknownSubGun" });
                master.MiscItems.Add(new MiscItem(corruptBodyKey, Fallout4Release.Fallout4) { EditorID = "Fo4CorruptBodyMisc", Value = 10 });

                var target = CreateTargetMod(targetKey, Fallout4Esm);
                target.Weapons.Add(new Weapon(normalItmKey, Fallout4Release.Fallout4) { EditorID = "Fo4CleanableItmGun" });
                target.Weapons.Add(new Weapon(unknownSubKey, Fallout4Release.Fallout4) { EditorID = "Fo4UnknownSubGun" });
                target.MiscItems.Add(new MiscItem(corruptBodyKey, Fallout4Release.Fallout4) { EditorID = "Fo4CorruptBodyMisc", Value = 10 });

                var targetBytes = RawBinaryFixtureHelpers.SerializeFallout4Mod(target);
                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes, GameRelease.Fallout4, targetKey, unknownSubKey, "WEAP",
                    raw => RawBinaryFixtureHelpers.AppendSubrecord(raw, "QXYZ", [0xDE, 0xAD, 0xBE, 0xEF]));
                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes, GameRelease.Fallout4, targetKey, corruptBodyKey, "MISC",
                    raw => RawBinaryFixtureHelpers.CorruptIsolatedRecordBody(raw, "DATA"));

                return
                [
                    new MaterializedFixtureFile(Fallout4Esm.FileName, RawBinaryFixtureHelpers.SerializeFallout4Mod(master)),
                    new MaterializedFixtureFile(targetName, targetBytes)
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 11. structural-corruption-abort
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildStructuralCorruptionAbort()
    {
        const string targetName = "Fo4StructuralCorruption.esp";

        return new SyntheticFixtureDefinition
        {
            FixtureId = "structural-corruption-abort",
            TargetGame = TargetGame.Fallout4,
            Description = "Structural GRUP framing corruption (declared GRUP size exceeds EOF) exercising fail-closed abort without modifying disk bytes.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [Fallout4Esm.FileName],
            LoadOrderPluginFileNames = [Fallout4Esm.FileName, targetName],
            ExpectAutoQacAbort = true,
            ExpectedDeliberateDivergences =
            [
                new FixtureDeliberateDivergence(
                    FixtureDeliberateDivergenceReason.StructuralCorruptionFailClosed,
                    "Target plugin has a truncated top-level GRUP header whose declared length exceeds EOF; AutoQACNative must fail closed and leave bytes untouched.")
            ],
            BuildFiles = () =>
            {
                var master = CreateBaseFallout4Mod();
                var tes4 = RawBinaryFixtureHelpers.BuildTes4(
                    flags: 0u,
                    headerVersion: RawBinaryFixtureHelpers.Fallout4HeaderVersion,
                    formVersion: RawBinaryFixtureHelpers.Fallout4FormVersion,
                    numRecords: 1u,
                    masters: [Fallout4Esm.FileName]);

                var truncatedGrup = new byte[24];
                System.Text.Encoding.ASCII.GetBytes("GRUP", truncatedGrup.AsSpan(0, 4));
                BinaryPrimitives.WriteUInt32LittleEndian(truncatedGrup.AsSpan(4, 4), 4096u);
                System.Text.Encoding.ASCII.GetBytes("WEAP", truncatedGrup.AsSpan(8, 4));

                return
                [
                    new MaterializedFixtureFile(Fallout4Esm.FileName, RawBinaryFixtureHelpers.SerializeFallout4Mod(master)),
                    new MaterializedFixtureFile(targetName, RawBinaryFixtureHelpers.Combine(tes4, truncatedGrup))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 12. chained-queue-propagation
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildChainedQueuePropagation()
    {
        const string chainMasterName = "Fo4QueueMaster.esm";
        const string dependentName = "Fo4QueueDependent.esp";
        var chainMasterKey = ModKey.FromNameAndExtension(chainMasterName);
        var dependentKey = ModKey.FromNameAndExtension(dependentName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "chained-queue-propagation",
            TargetGame = TargetGame.Fallout4,
            Description = "Single Cleaning Queue run [Dependent.esp, Master.esm] where cleaning Master.esm (UDR -> ITM cascade) propagates so Dependent.esp cleanly removes its own ITMs.",
            TargetPluginFileName = dependentName,
            QueuePlugins = [dependentName, chainMasterName],
            MasterPluginFileNames = [Fallout4Esm.FileName, chainMasterName],
            LoadOrderPluginFileNames = [Fallout4Esm.FileName, chainMasterName, dependentName],
            BuildFiles = () =>
            {
                var staticKey = new FormKey(Fallout4Esm, 0x000801);
                var cellKey = new FormKey(Fallout4Esm, 0x000900);
                var refKey = new FormKey(Fallout4Esm, 0x000901);

                var baseMod = CreateBaseFallout4Mod();
                baseMod.Statics.AddNew(staticKey).EditorID = "Fo4QueuePropStatic";
                var baseCell = new Cell(cellKey, Fallout4Release.Fallout4) { EditorID = "Fo4QueuePropCell", Flags = Cell.Flag.IsInteriorCell };
                var baseRef = new PlacedObject(refKey, Fallout4Release.Fallout4)
                {
                    MajorRecordFlagsRaw = unchecked((int)RawBinaryFixtureHelpers.InitiallyDisabledFlag),
                    Position = new P3Float(10f, 20f, UdrConstants.DefaultTemporaryUdrZ),
                    Rotation = new P3Float(0f, 0f, 0f),
                    EnableParent = new EnableParent
                    {
                        Reference = new FormLink<IPlacedGetter>(PlayerRefKey),
                        Flags = EnableParent.Flag.SetEnableStateToOppositeOfParent
                    }
                };
                baseRef.Base.FormKey = staticKey;
                baseCell.Temporary.Add(baseRef);
                AddInteriorCell(baseMod, baseCell);

                var chainMaster = CreateTargetMod(chainMasterKey, Fallout4Esm);
                chainMaster.ModHeader.Flags |= Fallout4ModHeader.HeaderFlag.Master;
                var masterCell = new Cell(cellKey, Fallout4Release.Fallout4) { EditorID = "Fo4QueuePropCell", Flags = Cell.Flag.IsInteriorCell };
                masterCell.Temporary.Add(new PlacedObject(refKey, Fallout4Release.Fallout4) { IsDeleted = true });
                AddInteriorCell(chainMaster, masterCell);
                chainMaster.MiscItems.Add(new MiscItem(new FormKey(chainMasterKey, 0x000810), Fallout4Release.Fallout4) { EditorID = "Fo4QueueMasterKept" });

                var dependent = CreateTargetMod(dependentKey, Fallout4Esm, chainMasterKey);
                var depCell = new Cell(cellKey, Fallout4Release.Fallout4) { EditorID = "Fo4QueuePropCell", Flags = Cell.Flag.IsInteriorCell };
                var depRef = new PlacedObject(refKey, Fallout4Release.Fallout4)
                {
                    MajorRecordFlagsRaw = unchecked((int)RawBinaryFixtureHelpers.InitiallyDisabledFlag),
                    Position = new P3Float(10f, 20f, UdrConstants.DefaultTemporaryUdrZ),
                    Rotation = new P3Float(0f, 0f, 0f),
                    EnableParent = new EnableParent
                    {
                        Reference = new FormLink<IPlacedGetter>(PlayerRefKey),
                        Flags = EnableParent.Flag.SetEnableStateToOppositeOfParent
                    }
                };
                depRef.Base.FormKey = staticKey;
                depCell.Temporary.Add(depRef);
                AddInteriorCell(dependent, depCell);
                dependent.MiscItems.Add(new MiscItem(new FormKey(dependentKey, 0x000820), Fallout4Release.Fallout4) { EditorID = "Fo4QueueDependentKept" });

                return
                [
                    new MaterializedFixtureFile(Fallout4Esm.FileName, RawBinaryFixtureHelpers.SerializeFallout4Mod(baseMod)),
                    new MaterializedFixtureFile(chainMasterName, RawBinaryFixtureHelpers.SerializeFallout4Mod(chainMaster, explicitMasterOrder: [Fallout4Esm])),
                    new MaterializedFixtureFile(dependentName, RawBinaryFixtureHelpers.SerializeFallout4Mod(dependent, explicitMasterOrder: [Fallout4Esm, chainMasterKey]))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 13. fo4-qust-group10-and-orphan (Fallout 4-specific)
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildFo4QustGroup10AndOrphan()
    {
        const string targetName = "Fo4QustGroup10AndOrphan.esp";
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "fo4-qust-group10-and-orphan",
            TargetGame = TargetGame.Fallout4,
            Description = "Fallout 4 QUST GroupType 10 (QuestChildren) normal cascade alongside orphaned QuestChildren GRUP(10) preservation without synthesizing an empty QUST record.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [Fallout4Esm.FileName],
            LoadOrderPluginFileNames = [Fallout4Esm.FileName, targetName],
            BuildFiles = () =>
            {
                var normalQuestKey = new FormKey(Fallout4Esm, 0x000801);
                var normalItmDialKey = new FormKey(Fallout4Esm, 0x000811);
                var orphanQuestKey = new FormKey(Fallout4Esm, 0x000802);
                var orphanItmDialKey = new FormKey(Fallout4Esm, 0x000812);
                var orphanKeptDialKey = new FormKey(Fallout4Esm, 0x000813);

                var master = CreateBaseFallout4Mod();
                var q1 = master.Quests.AddNew(normalQuestKey);
                q1.EditorID = "Fo4NormalCascadeQuest";
                q1.DialogTopics.Add(new DialogTopic(normalItmDialKey, Fallout4Release.Fallout4) { EditorID = "Fo4NormalItmTopic" });

                var q2 = master.Quests.AddNew(orphanQuestKey);
                q2.EditorID = "Fo4OrphanParentQuest";
                q2.DialogTopics.Add(new DialogTopic(orphanItmDialKey, Fallout4Release.Fallout4) { EditorID = "Fo4OrphanItmTopic" });
                q2.DialogTopics.Add(new DialogTopic(orphanKeptDialKey, Fallout4Release.Fallout4) { EditorID = "Fo4OrphanKeptTopic" });

                // Build Target raw binary so we have:
                // 1) Normal QUST(0x801) + GRUP(10, 0x801) containing ITM DIAL(0x811) -> Pass 1 removes DIAL, Pass 2 removes QUST + GRUP(10)!
                // 2) Orphaned GRUP(10, 0x802) with NO QUST(0x802) record, containing ITM DIAL(0x812) + modified DIAL(0x813) -> removes ITM DIAL, preserves GRUP(10) + modified DIAL with ZERO synthesized QUST!
                var targetPkg = RawBinaryFixtureHelpers.CreateMasterPackage(GameRelease.Fallout4, targetKey, MasterStyle.Full, Fallout4Esm);

                var normalQuestBytes = RawBinaryFixtureHelpers.SerializeSingleRecord(
                    new Quest(normalQuestKey, Fallout4Release.Fallout4) { EditorID = "Fo4NormalCascadeQuest" },
                    GameRelease.Fallout4, targetPkg);
                var normalDialBytes = RawBinaryFixtureHelpers.SerializeSingleRecord(
                    new DialogTopic(normalItmDialKey, Fallout4Release.Fallout4) { EditorID = "Fo4NormalItmTopic" },
                    GameRelease.Fallout4, targetPkg);
                var normalGroup10 = RawBinaryFixtureHelpers.BuildGrup(10, normalQuestKey.ID, normalDialBytes);

                var orphanItmDialBytes = RawBinaryFixtureHelpers.SerializeSingleRecord(
                    new DialogTopic(orphanItmDialKey, Fallout4Release.Fallout4) { EditorID = "Fo4OrphanItmTopic" },
                    GameRelease.Fallout4, targetPkg);
                var orphanKeptDialBytes = RawBinaryFixtureHelpers.SerializeSingleRecord(
                    new DialogTopic(orphanKeptDialKey, Fallout4Release.Fallout4) { EditorID = "Fo4OrphanKeptTopicModified" },
                    GameRelease.Fallout4, targetPkg);
                var orphanGroup10 = RawBinaryFixtureHelpers.BuildGrup(10, orphanQuestKey.ID, orphanItmDialBytes, orphanKeptDialBytes);

                var qustTop = RawBinaryFixtureHelpers.BuildTopLevelGrup("QUST", normalQuestBytes, normalGroup10, orphanGroup10);
                var tes4 = RawBinaryFixtureHelpers.BuildTes4(
                    flags: 0u,
                    headerVersion: RawBinaryFixtureHelpers.Fallout4HeaderVersion,
                    formVersion: RawBinaryFixtureHelpers.Fallout4FormVersion,
                    numRecords: 7u,
                    masters: [Fallout4Esm.FileName]);

                return
                [
                    new MaterializedFixtureFile(Fallout4Esm.FileName, RawBinaryFixtureHelpers.SerializeFallout4Mod(master)),
                    new MaterializedFixtureFile(targetName, RawBinaryFixtureHelpers.Combine(tes4, qustTop))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 14. fo4-onam-always-on (Fallout 4-specific)
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildFo4OnamAlwaysOn()
    {
        const string esmName = "Fo4OnamMaster.esm";
        const string eslName = "Fo4OnamLight.esl";
        const string espName = "Fo4OnamPlugin.esp";
        var esmKey = ModKey.FromNameAndExtension(esmName);
        var eslKey = ModKey.FromNameAndExtension(eslName);
        var espKey = ModKey.FromNameAndExtension(espName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "fo4-onam-always-on",
            TargetGame = TargetGame.Fallout4,
            Description = "Fallout 4 OnamPolicy.Always: emits canonical ONAM on .esp, .esm, and .esl for temporary (non-persistent) REFR overrides while excluding persistent REFRs.",
            TargetPluginFileName = espName,
            QueuePlugins = [esmName, eslName, espName],
            MasterPluginFileNames = [Fallout4Esm.FileName],
            LoadOrderPluginFileNames = [Fallout4Esm.FileName, esmName, eslName, espName],
            BuildFiles = () =>
            {
                var staticKey = new FormKey(Fallout4Esm, 0x000801);
                var itmWeapKey = new FormKey(Fallout4Esm, 0x000802);
                var cellKey = new FormKey(Fallout4Esm, 0x000900);
                var tempRefKey = new FormKey(Fallout4Esm, 0x000901);
                var persistRefKey = new FormKey(Fallout4Esm, 0x000902);

                var master = CreateBaseFallout4Mod();
                master.Statics.AddNew(staticKey).EditorID = "Fo4OnamStatic";
                master.Weapons.Add(new Weapon(itmWeapKey, Fallout4Release.Fallout4) { EditorID = "Fo4OnamItmWeap" });
                var masterCell = new Cell(cellKey, Fallout4Release.Fallout4) { EditorID = "Fo4OnamCell", Flags = Cell.Flag.IsInteriorCell };
                var tempRef = new PlacedObject(tempRefKey, Fallout4Release.Fallout4) { Position = new P3Float(1f, 2f, 3f) };
                tempRef.Base.FormKey = staticKey;
                masterCell.Temporary.Add(tempRef);
                var persistRef = new PlacedObject(persistRefKey, Fallout4Release.Fallout4)
                {
                    MajorRecordFlagsRaw = unchecked((int)RawBinaryFixtureHelpers.PersistentFlag),
                    Position = new P3Float(4f, 5f, 6f)
                };
                persistRef.Base.FormKey = staticKey;
                masterCell.Persistent.Add(persistRef);
                AddInteriorCell(master, masterCell);

                byte[] BuildOnamCandidate(ModKey key, Fallout4ModHeader.HeaderFlag flags)
                {
                    var mod = CreateTargetMod(key, Fallout4Esm);
                    mod.ModHeader.Flags |= flags;
                    mod.Weapons.Add(new Weapon(itmWeapKey, Fallout4Release.Fallout4) { EditorID = "Fo4OnamItmWeap" });
                    var cell = new Cell(cellKey, Fallout4Release.Fallout4) { EditorID = "Fo4OnamCell", Flags = Cell.Flag.IsInteriorCell };
                    var modTemp = new PlacedObject(tempRefKey, Fallout4Release.Fallout4) { Scale = 1.5f, Position = new P3Float(1f, 2f, 3f) };
                    modTemp.Base.FormKey = staticKey;
                    cell.Temporary.Add(modTemp);
                    var modPersist = new PlacedObject(persistRefKey, Fallout4Release.Fallout4)
                    {
                        MajorRecordFlagsRaw = unchecked((int)RawBinaryFixtureHelpers.PersistentFlag),
                        Scale = 1.75f,
                        Position = new P3Float(4f, 5f, 6f)
                    };
                    modPersist.Base.FormKey = staticKey;
                    cell.Persistent.Add(modPersist);
                    AddInteriorCell(mod, cell);
                    return RawBinaryFixtureHelpers.SerializeFallout4Mod(mod);
                }

                return
                [
                    new MaterializedFixtureFile(Fallout4Esm.FileName, RawBinaryFixtureHelpers.SerializeFallout4Mod(master)),
                    new MaterializedFixtureFile(esmName, BuildOnamCandidate(esmKey, Fallout4ModHeader.HeaderFlag.Master)),
                    new MaterializedFixtureFile(eslName, BuildOnamCandidate(eslKey, Fallout4ModHeader.HeaderFlag.Master | Fallout4ModHeader.HeaderFlag.Small)),
                    new MaterializedFixtureFile(espName, BuildOnamCandidate(espKey, 0))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 15. fo4-precombine-navm-mhdt (Fallout 4-specific)
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildFo4PrecombineNavmMhdt()
    {
        const string targetName = "Fo4PrecombineNavmMhdt.esp";
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "fo4-precombine-navm-mhdt",
            TargetGame = TargetGame.Fallout4,
            Description = "Fallout 4 precombine/previs CELL subrecords (VISI/RVIS/PCMB/CNAM/ZNAM/XPRI/XCRI) at cpNormal + sorted XPRI/XCRI, NAVM\\MNAM doubly-sorted PreCutMapEntries, and WRLD\\MHDT MaxHeight preservation.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [Fallout4Esm.FileName],
            LoadOrderPluginFileNames = [Fallout4Esm.FileName, targetName],
            BuildFiles = () =>
            {
                var staticKey = new FormKey(Fallout4Esm, 0x000801);
                var ref1Key = new FormKey(Fallout4Esm, 0x000811);
                var ref2Key = new FormKey(Fallout4Esm, 0x000812);
                var rvisCellKey = new FormKey(Fallout4Esm, 0x000900);
                var precombineKeptCellKey = new FormKey(Fallout4Esm, 0x000901);
                var precombineSortedItmCellKey = new FormKey(Fallout4Esm, 0x000902);
                var navmSortedItmKey = new FormKey(Fallout4Esm, 0x000903);
                var navmModifiedKey = new FormKey(Fallout4Esm, 0x000904);
                var wrldMhdtKey = new FormKey(Fallout4Esm, 0x000910);

                var master = CreateBaseFallout4Mod();
                master.Statics.AddNew(staticKey).EditorID = "Fo4PrecombineStatic";

                // Reference cell holding ref1 & ref2
                var masterRvisCell = new Cell(rvisCellKey, Fallout4Release.Fallout4) { EditorID = "Fo4RvisOwnerCell", Flags = Cell.Flag.IsInteriorCell };
                var r1 = new PlacedObject(ref1Key, Fallout4Release.Fallout4) { Position = new P3Float(1f, 0f, 0f) };
                r1.Base.FormKey = staticKey;
                var r2 = new PlacedObject(ref2Key, Fallout4Release.Fallout4) { Position = new P3Float(2f, 0f, 0f) };
                r2.Base.FormKey = staticKey;
                masterRvisCell.Temporary.Add(r1);
                masterRvisCell.Temporary.Add(r2);
                AddInteriorCell(master, masterRvisCell);

                // Cell 1: carries VISI, RVIS, PCMB, CNAM, ZNAM, XPRI, XCRI (Target changes VISI/PCMB -> cpNormal -> PRESERVED!)
                var masterPrecombineKept = new Cell(precombineKeptCellKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4PrecombineKeptCell",
                    Flags = Cell.Flag.IsInteriorCell,
                    PreVisFilesTimestamp = 100,
                    InPreVisFileOf = new FormLinkNullable<ICellGetter>(rvisCellKey),
                    PreCombinedFilesTimestamp = 200,
                    PrecombinedObjectLevelXY = 1,
                    PrecombinedObjectLevelZ = 2,
                    PhysicsReferences = [ref1Key.ToLink<IPlacedThingGetter>(), ref2Key.ToLink<IPlacedThingGetter>()],
                    CombinedMeshes = [0x1111_0001u, 0x2222_0002u],
                    CombinedMeshReferences =
                    [
                        new CellCombinedMeshReference { Reference = new FormLink<IPlacedThingGetter>(ref1Key), CombinedMesh = 0x1111_0001u },
                        new CellCombinedMeshReference { Reference = new FormLink<IPlacedThingGetter>(ref2Key), CombinedMesh = 0x2222_0002u }
                    ]
                };
                // Also attach 2 NAVMs with MNAM PreCutMapEntries: one reordered (ITM!), one modified (preserved!)
                var masterNavmItm = CreateSimpleFo4Navmesh(navmSortedItmKey, precombineKeptCellKey, "Fo4MnamSortedItmNavm");
                masterNavmItm.PreCutMapEntries =
                [
                    new PreCutMapEntry { Reference = new FormLink<IPreCutMapEntryReferenceGetter>(ref1Key), Triangles = [0, 1] },
                    new PreCutMapEntry { Reference = new FormLink<IPreCutMapEntryReferenceGetter>(ref2Key), Triangles = [2, 3] }
                ];
                var masterNavmMod = CreateSimpleFo4Navmesh(navmModifiedKey, precombineKeptCellKey, "Fo4MnamModifiedNavm");
                masterNavmMod.PreCutMapEntries =
                [
                    new PreCutMapEntry { Reference = new FormLink<IPreCutMapEntryReferenceGetter>(ref1Key), Triangles = [0] }
                ];
                masterPrecombineKept.NavigationMeshes.Add(masterNavmItm);
                masterPrecombineKept.NavigationMeshes.Add(masterNavmMod);
                AddInteriorCell(master, masterPrecombineKept);

                // Cell 2: identical VISI/RVIS/PCMB/CNAM/ZNAM with reordered XPRI/XCRI -> ITM REMOVED!
                var masterPrecombineSortedItm = new Cell(precombineSortedItmCellKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4PrecombineSortedItmCell",
                    Flags = Cell.Flag.IsInteriorCell,
                    PreVisFilesTimestamp = 100,
                    InPreVisFileOf = new FormLinkNullable<ICellGetter>(rvisCellKey),
                    PreCombinedFilesTimestamp = 200,
                    PrecombinedObjectLevelXY = 1,
                    PrecombinedObjectLevelZ = 2,
                    PhysicsReferences = [ref1Key.ToLink<IPlacedThingGetter>(), ref2Key.ToLink<IPlacedThingGetter>()],
                    CombinedMeshes = [0x1111_0001u, 0x2222_0002u],
                    CombinedMeshReferences =
                    [
                        new CellCombinedMeshReference { Reference = new FormLink<IPlacedThingGetter>(ref1Key), CombinedMesh = 0x1111_0001u },
                        new CellCombinedMeshReference { Reference = new FormLink<IPlacedThingGetter>(ref2Key), CombinedMesh = 0x2222_0002u }
                    ]
                };
                AddInteriorCell(master, masterPrecombineSortedItm);

                // WRLD with MHDT MaxHeight (Target modifies MHDT -> cpBenign -> PRESERVED non-ITM on WRLD!)
                var masterMhdtWrld = CreateCompleteFallout4Worldspace(wrldMhdtKey, "Fo4MhdtWorld");
                masterMhdtWrld.MaxHeight = new WorldspaceMaxHeight { Min = new P2Int16(0, 0), Max = new P2Int16(1, 1), CellData = new byte[] { 1, 2, 3, 4 } };
                master.Worldspaces.Add(masterMhdtWrld);

                // Target
                var target = CreateTargetMod(targetKey, Fallout4Esm);

                var targetPrecombineKept = new Cell(precombineKeptCellKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4PrecombineKeptCell",
                    Flags = Cell.Flag.IsInteriorCell,
                    PreVisFilesTimestamp = 105, // Changed VISI (cpNormal) -> PRESERVED!
                    InPreVisFileOf = new FormLinkNullable<ICellGetter>(rvisCellKey),
                    PreCombinedFilesTimestamp = 205, // Changed PCMB (cpNormal) -> PRESERVED!
                    PrecombinedObjectLevelXY = 1,
                    PrecombinedObjectLevelZ = 3, // Changed ZNAM (cpNormal) -> PRESERVED!
                    PhysicsReferences = [ref1Key.ToLink<IPlacedThingGetter>(), ref2Key.ToLink<IPlacedThingGetter>()],
                    CombinedMeshes = [0x1111_0001u, 0x2222_0002u],
                    CombinedMeshReferences =
                    [
                        new CellCombinedMeshReference { Reference = new FormLink<IPlacedThingGetter>(ref1Key), CombinedMesh = 0x1111_0001u },
                        new CellCombinedMeshReference { Reference = new FormLink<IPlacedThingGetter>(ref2Key), CombinedMesh = 0x2222_0002u }
                    ]
                };
                // Reordered outer PreCutMapEntries AND inner Triangles -> ITM REMOVED!
                var targetNavmItm = CreateSimpleFo4Navmesh(navmSortedItmKey, precombineKeptCellKey, "Fo4MnamSortedItmNavm");
                targetNavmItm.PreCutMapEntries =
                [
                    new PreCutMapEntry { Reference = new FormLink<IPreCutMapEntryReferenceGetter>(ref2Key), Triangles = [3, 2] },
                    new PreCutMapEntry { Reference = new FormLink<IPreCutMapEntryReferenceGetter>(ref1Key), Triangles = [1, 0] }
                ];
                // Modified PreCutMapEntries (cpNormal) -> PRESERVED!
                var targetNavmMod = CreateSimpleFo4Navmesh(navmModifiedKey, precombineKeptCellKey, "Fo4MnamModifiedNavm");
                targetNavmMod.PreCutMapEntries =
                [
                    new PreCutMapEntry { Reference = new FormLink<IPreCutMapEntryReferenceGetter>(ref1Key), Triangles = [0, 5] }
                ];
                targetPrecombineKept.NavigationMeshes.Add(targetNavmItm);
                targetPrecombineKept.NavigationMeshes.Add(targetNavmMod);
                AddInteriorCell(target, targetPrecombineKept);

                // Cell 2: reversed XPRI, CombinedMeshes, and CombinedMeshReferences -> ITM REMOVED!
                var targetPrecombineSortedItm = new Cell(precombineSortedItmCellKey, Fallout4Release.Fallout4)
                {
                    EditorID = "Fo4PrecombineSortedItmCell",
                    Flags = Cell.Flag.IsInteriorCell,
                    PreVisFilesTimestamp = 100,
                    InPreVisFileOf = new FormLinkNullable<ICellGetter>(rvisCellKey),
                    PreCombinedFilesTimestamp = 200,
                    PrecombinedObjectLevelXY = 1,
                    PrecombinedObjectLevelZ = 2,
                    PhysicsReferences = [ref2Key.ToLink<IPlacedThingGetter>(), ref1Key.ToLink<IPlacedThingGetter>()],
                    CombinedMeshes = [0x2222_0002u, 0x1111_0001u],
                    CombinedMeshReferences =
                    [
                        new CellCombinedMeshReference { Reference = new FormLink<IPlacedThingGetter>(ref2Key), CombinedMesh = 0x2222_0002u },
                        new CellCombinedMeshReference { Reference = new FormLink<IPlacedThingGetter>(ref1Key), CombinedMesh = 0x1111_0001u }
                    ]
                };
                AddInteriorCell(target, targetPrecombineSortedItm);

                // WRLD differing ONLY in MHDT -> PRESERVED (cpBenign on WRLD never removes)!
                var targetMhdtWrld = CreateCompleteFallout4Worldspace(wrldMhdtKey, "Fo4MhdtWorld");
                targetMhdtWrld.MaxHeight = new WorldspaceMaxHeight { Min = new P2Int16(0, 0), Max = new P2Int16(1, 1), CellData = new byte[] { 9, 8, 7, 6 } };
                target.Worldspaces.Add(targetMhdtWrld);

                return
                [
                    new MaterializedFixtureFile(Fallout4Esm.FileName, RawBinaryFixtureHelpers.SerializeFallout4Mod(master)),
                    new MaterializedFixtureFile(targetName, RawBinaryFixtureHelpers.SerializeFallout4Mod(target))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // Shared Fallout 4 Builder Helpers
    // -------------------------------------------------------------------------
    private static Fallout4Mod CreateBaseFallout4Mod()
    {
        var mod = new Fallout4Mod(Fallout4Esm, Fallout4Release.Fallout4);
        mod.ModHeader.Flags |= Fallout4ModHeader.HeaderFlag.Master;
        mod.ModHeader.Stats.Version = RawBinaryFixtureHelpers.Fallout4HeaderVersion;

        // Define Player [NPC_:00000007] in base Fallout4.esm (xEdit synthesizes PlayerRef [PLYR:00000014]
        // automatically in Fallout4.exe; placing an ACHR at 0x000014 here conflicts with xEdit's PLYR).
        var playerNpcKey = new FormKey(Fallout4Esm, 0x000007);
        mod.Npcs.AddNew(playerNpcKey).EditorID = "Player";
        return mod;
    }

    private static Fallout4Mod CreateTargetMod(ModKey key, params ModKey[] masters)
    {
        var mod = new Fallout4Mod(key, Fallout4Release.Fallout4);
        mod.ModHeader.Stats.Version = RawBinaryFixtureHelpers.Fallout4HeaderVersion;
        foreach (var master in masters)
        {
            mod.ModHeader.MasterReferences.Add(new MasterReference { Master = master });
        }

        return mod;
    }

    private static void AddInteriorCell(Fallout4Mod mod, Cell cell)
    {
        var blockNum = (int)(cell.FormKey.ID % 10);
        var subBlockNum = (int)((cell.FormKey.ID / 10) % 10);

        var block = mod.Cells.Records.FirstOrDefault(b => b.BlockNumber == blockNum);
        if (block is null)
        {
            block = new CellBlock { BlockNumber = blockNum, GroupType = GroupTypeEnum.InteriorCellBlock };
            mod.Cells.Records.Add(block);
        }

        var subBlock = block.SubBlocks.FirstOrDefault(sb => sb.BlockNumber == subBlockNum);
        if (subBlock is null)
        {
            subBlock = new CellSubBlock { BlockNumber = subBlockNum, GroupType = GroupTypeEnum.InteriorCellSubBlock };
            block.SubBlocks.Add(subBlock);
        }

        subBlock.Cells.Add(cell);
    }

    private static void AddWorldspaceWithExteriorCell(Fallout4Mod mod, FormKey wrldKey, string editorId, Cell extCell)
    {
        var wrld = new Worldspace(wrldKey, Fallout4Release.Fallout4) { EditorID = editorId };
        var subBlock = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
        subBlock.Items.Add(extCell);
        var block = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
        block.Items.Add(subBlock);
        wrld.SubCells.Add(block);
        mod.Worldspaces.Add(wrld);
    }

    private static Worldspace CreateCompleteFallout4Worldspace(FormKey wrldKey, string editorId)
    {
        return new Worldspace(wrldKey, Fallout4Release.Fallout4)
        {
            EditorID = editorId,
            Climate = new FormLinkNullable<IClimateGetter>(new FormKey(Fallout4Esm, 0x00015F)),
            Water = new FormLinkNullable<IWaterGetter>(new FormKey(Fallout4Esm, 0x000018)),
            LodWater = new FormLinkNullable<IWaterGetter>(new FormKey(Fallout4Esm, 0x000018)),
            LodWaterHeight = 0f,
            LandDefaults = new WorldspaceLandDefaults { DefaultLandHeight = 0f, DefaultWaterHeight = 0f },
            MapData = new WorldspaceMap(),
            DistantLodMultiplier = 1f,
            CellSizeData = new byte[4]
        };
    }

    private static void AddWorldspaceWithTwoExteriorCells(Fallout4Mod mod, FormKey wrldKey, string editorId, Cell cell1, Cell cell2)
    {
        var wrld = CreateCompleteFallout4Worldspace(wrldKey, editorId);
        var subBlock = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
        subBlock.Items.Add(cell1);
        subBlock.Items.Add(cell2);
        var block = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
        block.Items.Add(subBlock);
        wrld.SubCells.Add(block);
        mod.Worldspaces.Add(wrld);
    }

    private static NavigationMesh CreateSimpleFo4Navmesh(FormKey navmKey, FormKey cellKey, string editorId, bool includeEdgeLink = false)
    {
        var geometry = new NavmeshGeometry
        {
            NavmeshVersion = 15,
            CrcHash = 0x12345678u,
            Parent = new CellNavmeshParent { Parent = new FormLink<ICellGetter>(cellKey) },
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
            GridSize = 1,
            GridMaxDistance = new P2Float(100f, 100f),
            GridMin = new P3Float(0f, 0f, 0f),
            GridMax = new P3Float(100f, 100f, 0f),
            GridArrays = new NavmeshGridArray()
        };

        if (includeEdgeLink)
        {
            geometry.EdgeLinks.Add(new EdgeLink
            {
                Mesh = new FormLink<INavigationMeshGetter>(navmKey),
                TriangleIndex = 0
            });
        }

        return new NavigationMesh(navmKey, Fallout4Release.Fallout4)
        {
            EditorID = editorId,
            NavmeshGeometry = geometry
        };
    }

    private static byte[] ReplaceFullWithStringId(byte[] rawRecord, uint stringId)
    {
        return RawBinaryFixtureHelpers.ReplaceSubrecords(rawRecord, subs =>
        {
            return subs.Select(s => s.Signature == "FULL"
                ? ("FULL", RawBinaryFixtureHelpers.BuildUInt32Subrecord("FULL", stringId))
                : s);
        });
    }
}
