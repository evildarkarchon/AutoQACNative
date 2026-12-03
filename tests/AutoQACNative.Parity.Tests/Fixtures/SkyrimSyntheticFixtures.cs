using System.Buffers.Binary;
using AutoQACNative.Core.Adapters.Udr;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Strings;
using Noggog;

namespace AutoQACNative.Parity.Tests.Fixtures;

/// <summary>
/// Programmatic, byte-deterministic synthetic fixture suite for Skyrim SE/AE
/// (<see cref="TargetGame.SkyrimSE"/>) covering all shared QAC scenarios plus Skyrim-specific rules.
/// </summary>
public static class SkyrimSyntheticFixtures
{
    private static readonly ModKey SkyrimEsm = ModKey.FromNameAndExtension("Skyrim.esm");
    private static readonly FormKey PlayerRefKey = new(SkyrimEsm, UdrConstants.PlayerRefFormId);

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
        BuildSseDialInfoPnam(),
        BuildSseWrldRnamAndLegacySubrecords(),
        BuildSseOnamEsmVsEsp()
    ];

    // -------------------------------------------------------------------------
    // 1. already-clean
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildAlreadyClean()
    {
        const string targetName = "SseAlreadyClean.esp";
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "already-clean",
            TargetGame = TargetGame.SkyrimSE,
            Description = "Zero-change Skyrim SE plugin (only genuine override + new record; byte-identical no-rewrite).",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [SkyrimEsm.FileName],
            LoadOrderPluginFileNames = [SkyrimEsm.FileName, targetName],
            BuildFiles = () =>
            {
                var weapKey = new FormKey(SkyrimEsm, 0x000801);
                var master = CreateBaseSkyrimMod();
                master.Weapons.Add(new Weapon(weapKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "CleanBaseSword",
                    BasicStats = new WeaponBasicStats { Damage = 10, Value = 50, Weight = 8.0f }
                });

                var target = CreateTargetMod(targetKey, SkyrimEsm);
                target.Weapons.Add(new Weapon(weapKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "CleanBaseSword",
                    BasicStats = new WeaponBasicStats { Damage = 18, Value = 75, Weight = 8.0f }
                });
                target.MiscItems.Add(new MiscItem(new FormKey(targetKey, 0x000810), SkyrimRelease.SkyrimSE)
                {
                    EditorID = "CleanNewMiscItem",
                    Value = 12,
                    Weight = 0.5f
                });

                return
                [
                    new MaterializedFixtureFile(SkyrimEsm.FileName, RawBinaryFixtureHelpers.SerializeSkyrimMod(master)),
                    new MaterializedFixtureFile(targetName, RawBinaryFixtureHelpers.SerializeSkyrimMod(target))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 2. top-level-itm-override-new
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildTopLevelItmOverrideNew()
    {
        const string targetName = "SseTopLevelItmOverrideNew.esp";
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "top-level-itm-override-new",
            TargetGame = TargetGame.SkyrimSE,
            Description = "Top-level ITM removal alongside genuine override, untouched override, and new record (HEDR.NumRecords & MAST preserved).",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [SkyrimEsm.FileName],
            LoadOrderPluginFileNames = [SkyrimEsm.FileName, targetName],
            BuildFiles = () =>
            {
                var itmWeapKey = new FormKey(SkyrimEsm, 0x000801);
                var modWeapKey = new FormKey(SkyrimEsm, 0x000802);
                var armorKey = new FormKey(SkyrimEsm, 0x000803);

                var master = CreateBaseSkyrimMod();
                master.Weapons.Add(new Weapon(itmWeapKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "ItmIronDagger",
                    BasicStats = new WeaponBasicStats { Damage = 4, Value = 10, Weight = 2.0f }
                });
                master.Weapons.Add(new Weapon(modWeapKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "ModifiedSteelSword",
                    BasicStats = new WeaponBasicStats { Damage = 8, Value = 45, Weight = 10.0f }
                });
                master.Armors.Add(new Armor(armorKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "ModifiedIronCuirass",
                    BodyTemplate = new BodyTemplate { FirstPersonFlags = BipedObjectFlag.Body, ArmorType = ArmorType.HeavyArmor },
                    Description = "",
                    ArmorRating = 25f
                });

                var target = CreateTargetMod(targetKey, SkyrimEsm);
                target.Weapons.Add(new Weapon(itmWeapKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "ItmIronDagger",
                    BasicStats = new WeaponBasicStats { Damage = 4, Value = 10, Weight = 2.0f }
                });
                target.Weapons.Add(new Weapon(modWeapKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "ModifiedSteelSword",
                    BasicStats = new WeaponBasicStats { Damage = 14, Value = 60, Weight = 10.0f }
                });
                target.Armors.Add(new Armor(armorKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "ModifiedIronCuirass",
                    BodyTemplate = new BodyTemplate { FirstPersonFlags = BipedObjectFlag.Body, ArmorType = ArmorType.HeavyArmor },
                    Description = "",
                    ArmorRating = 32f
                });
                target.MiscItems.Add(new MiscItem(new FormKey(targetKey, 0x000820), SkyrimRelease.SkyrimSE)
                {
                    EditorID = "BrandNewTrinket",
                    Value = 25,
                    Weight = 1.0f
                });

                return
                [
                    new MaterializedFixtureFile(SkyrimEsm.FileName, RawBinaryFixtureHelpers.SerializeSkyrimMod(master)),
                    new MaterializedFixtureFile(targetName, RawBinaryFixtureHelpers.SerializeSkyrimMod(target))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 3. multi-master-chain
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildMultiMasterChain()
    {
        const string midMasterName = "SseChainMasterB.esm";
        const string targetName = "SseMultiMasterTarget.esp";
        var midKey = ModKey.FromNameAndExtension(midMasterName);
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "multi-master-chain",
            TargetGame = TargetGame.SkyrimSE,
            Description = "3-plugin MasterA -> MasterB -> Target chain covering originating-Master ITM removal, ITPO preservation, and reverting-override preservation.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [SkyrimEsm.FileName, midMasterName],
            LoadOrderPluginFileNames = [SkyrimEsm.FileName, midMasterName, targetName],
            BuildFiles = () =>
            {
                var itmKey = new FormKey(SkyrimEsm, 0x000801);
                var itpoKey = new FormKey(SkyrimEsm, 0x000802);
                var revertKey = new FormKey(SkyrimEsm, 0x000803);

                var masterA = CreateBaseSkyrimMod();
                masterA.Weapons.Add(new Weapon(itmKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "ChainOriginItmSword",
                    BasicStats = new WeaponBasicStats { Damage = 10, Value = 50, Weight = 8f }
                });
                masterA.Weapons.Add(new Weapon(itpoKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "ChainItpoAxe",
                    BasicStats = new WeaponBasicStats { Damage = 12, Value = 60, Weight = 12f }
                });
                masterA.Weapons.Add(new Weapon(revertKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "ChainRevertMace",
                    BasicStats = new WeaponBasicStats { Damage = 14, Value = 70, Weight = 14f }
                });

                var masterB = CreateTargetMod(midKey, SkyrimEsm);
                masterB.ModHeader.Flags |= SkyrimModHeader.HeaderFlag.Master;
                // Modifies itpoKey & revertKey, leaves itmKey untouched.
                masterB.Weapons.Add(new Weapon(itpoKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "ChainItpoAxe",
                    BasicStats = new WeaponBasicStats { Damage = 22, Value = 90, Weight = 12f }
                });
                masterB.Weapons.Add(new Weapon(revertKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "ChainRevertMace",
                    BasicStats = new WeaponBasicStats { Damage = 24, Value = 95, Weight = 14f }
                });

                var target = CreateTargetMod(targetKey, SkyrimEsm, midKey);
                // 1. Originating-Master ITM (identical to MasterA, not in MasterB) -> REMOVED
                target.Weapons.Add(new Weapon(itmKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "ChainOriginItmSword",
                    BasicStats = new WeaponBasicStats { Damage = 10, Value = 50, Weight = 8f }
                });
                // 2. ITPO (identical to MasterB's modified value) -> PRESERVED
                target.Weapons.Add(new Weapon(itpoKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "ChainItpoAxe",
                    BasicStats = new WeaponBasicStats { Damage = 22, Value = 90, Weight = 12f }
                });
                // 3. Reverting override (reverts MasterB back to MasterA) -> PRESERVED
                target.Weapons.Add(new Weapon(revertKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "ChainRevertMace",
                    BasicStats = new WeaponBasicStats { Damage = 14, Value = 70, Weight = 14f }
                });

                return
                [
                    new MaterializedFixtureFile(SkyrimEsm.FileName, RawBinaryFixtureHelpers.SerializeSkyrimMod(masterA)),
                    new MaterializedFixtureFile(midMasterName, RawBinaryFixtureHelpers.SerializeSkyrimMod(masterB, explicitMasterOrder: [SkyrimEsm])),
                    new MaterializedFixtureFile(targetName, RawBinaryFixtureHelpers.SerializeSkyrimMod(target, explicitMasterOrder: [SkyrimEsm, midKey]))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 4. udr-all-signatures-and-rules
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildUdrAllSignaturesAndRules()
    {
        const string midMasterName = "SseUdrMidMaster.esm";
        const string targetName = "SseUdrAllRules.esp";
        var midKey = ModKey.FromNameAndExtension(midMasterName);
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "udr-all-signatures-and-rules",
            TargetGame = TargetGame.SkyrimSE,
            Description = "All 10 Skyrim repairable UDR signatures + non-persistent/persistent rules, XTEL removal, XESP PlayerRef replacement, multi-Master latest non-deleted restore, injected & dangling-base warnings, and deleted NAVM.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [SkyrimEsm.FileName, midMasterName],
            LoadOrderPluginFileNames = [SkyrimEsm.FileName, midMasterName, targetName],
            BuildFiles = () =>
            {
                var staticKey = new FormKey(SkyrimEsm, 0x000801);
                var npcKey = new FormKey(SkyrimEsm, 0x000802);
                var projKey = new FormKey(SkyrimEsm, 0x000803);
                var hazardKey = new FormKey(SkyrimEsm, 0x000804);
                var factionKey = new FormKey(SkyrimEsm, 0x000805);
                var priorParentKey = new FormKey(SkyrimEsm, 0x000806);
                var teleportDoorKey = new FormKey(SkyrimEsm, 0x000807);
                var linkedRefKey = new FormKey(SkyrimEsm, 0x000808);
                var danglingBaseKey = new FormKey(SkyrimEsm, 0x000FEF); // Never defined!

                var cellKey = new FormKey(SkyrimEsm, 0x000900);
                var tempRefrKey = new FormKey(SkyrimEsm, 0x000901);
                var persistRefrKey = new FormKey(SkyrimEsm, 0x000902);
                var multiMasterRefrKey = new FormKey(SkyrimEsm, 0x000903);
                var achrKey = new FormKey(SkyrimEsm, 0x000904);
                var pgreKey = new FormKey(SkyrimEsm, 0x000905);
                var pmisKey = new FormKey(SkyrimEsm, 0x000906);
                var phzdKey = new FormKey(SkyrimEsm, 0x000907);
                var parwKey = new FormKey(SkyrimEsm, 0x000908);
                var pbarKey = new FormKey(SkyrimEsm, 0x000909);
                var pbeaKey = new FormKey(SkyrimEsm, 0x00090A);
                var pconKey = new FormKey(SkyrimEsm, 0x00090B);
                var pflaKey = new FormKey(SkyrimEsm, 0x00090C);
                var danglingRefrKey = new FormKey(SkyrimEsm, 0x00090D);
                var navmKey = new FormKey(SkyrimEsm, 0x00090E);
                var injectedDeletedRefrKey = new FormKey(targetKey, 0x000950);

                var master = CreateBaseSkyrimMod();
                master.Statics.AddNew(staticKey).EditorID = "UdrTestStatic";
                master.Npcs.AddNew(npcKey).EditorID = "UdrTestNpc";
                master.Projectiles.AddNew(projKey).EditorID = "UdrTestProjectile";
                master.Hazards.AddNew(hazardKey).EditorID = "UdrTestHazard";
                master.Factions.AddNew(factionKey).EditorID = "UdrTestFaction";

                var masterCell = new Cell(cellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "UdrTestInteriorCell",
                    Flags = Cell.Flag.IsInteriorCell
                };

                // Helper references for XTEL / XESP / XLKR
                var priorParentRef = new PlacedObject(priorParentKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(0f, 0f, 0f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                priorParentRef.Base.FormKey = staticKey;
                masterCell.Persistent.Add(priorParentRef);

                var teleportDoorRef = new PlacedObject(teleportDoorKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(10f, 0f, 0f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                teleportDoorRef.Base.FormKey = staticKey;
                masterCell.Persistent.Add(teleportDoorRef);

                var linkedRef = new PlacedObject(linkedRefKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(20f, 0f, 0f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                linkedRef.Base.FormKey = staticKey;
                masterCell.Persistent.Add(linkedRef);

                // 1. Non-persistent REFR with XTEL, prior XESP, Scale, Owner, LinkedReferences
                var tempRefr = new PlacedObject(tempRefrKey, SkyrimRelease.SkyrimSE)
                {
                    Scale = 1.25f,
                    Placement = new Placement { Position = new P3Float(100f, 200f, 350f), Rotation = new P3Float(0.1f, 0.2f, 0.3f) },
                    EnableParent = new EnableParent
                    {
                        Reference = new FormLink<IPlacedGetter>(priorParentKey),
                        Flags = EnableParent.Flag.PopIn
                    },
                    TeleportDestination = new TeleportDestination
                    {
                        Door = new FormLink<IPlacedObjectGetter>(teleportDoorKey),
                        Position = new P3Float(1f, 2f, 3f),
                        Rotation = new P3Float(0f, 0f, 0f)
                    }
                };
                tempRefr.Base.FormKey = staticKey;
                tempRefr.Owner.FormKey = factionKey;
                tempRefr.LinkedReferences.Add(new LinkedReferences { Reference = new FormLink<IPlacedGetter>(linkedRefKey) });
                masterCell.Temporary.Add(tempRefr);

                // 2. Persistent REFR (Master Z must be preserved!)
                var persistRefr = new PlacedObject(persistRefrKey, SkyrimRelease.SkyrimSE)
                {
                    MajorRecordFlagsRaw = unchecked((int)RawBinaryFixtureHelpers.PersistentFlag),
                    Placement = new Placement { Position = new P3Float(50f, 60f, 777.5f), Rotation = new P3Float(0f, 0f, 0.5f) },
                    TeleportDestination = new TeleportDestination
                    {
                        Door = new FormLink<IPlacedObjectGetter>(teleportDoorKey),
                        Position = new P3Float(0f, 0f, 0f),
                        Rotation = new P3Float(0f, 0f, 0f)
                    }
                };
                persistRefr.Base.FormKey = staticKey;
                masterCell.Persistent.Add(persistRefr);

                // 3. Multi-master REFR (overridden in MidMaster.esm with new Scale & X/Y)
                var baseMultiRefr = new PlacedObject(multiMasterRefrKey, SkyrimRelease.SkyrimSE)
                {
                    Scale = 1.0f,
                    Placement = new Placement { Position = new P3Float(10f, 20f, 30f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                baseMultiRefr.Base.FormKey = staticKey;
                masterCell.Temporary.Add(baseMultiRefr);

                // 4..12. Remaining 9 Skyrim repairable signatures
                var achr = new PlacedNpc(achrKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(11f, 22f, 33f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                achr.Base.FormKey = npcKey;
                masterCell.Temporary.Add(achr);

                var pgre = new PlacedTrap(pgreKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(12f, 22f, 33f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                pgre.Projectile.FormKey = projKey;
                masterCell.Temporary.Add(pgre);

                var pmis = new PlacedMissile(pmisKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(13f, 22f, 33f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                pmis.Projectile.FormKey = projKey;
                masterCell.Temporary.Add(pmis);

                var phzd = new PlacedHazard(phzdKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(14f, 22f, 33f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                phzd.Hazard.FormKey = hazardKey;
                masterCell.Temporary.Add(phzd);

                var parw = new PlacedArrow(parwKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(15f, 22f, 33f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                parw.Projectile.FormKey = projKey;
                masterCell.Temporary.Add(parw);

                var pbar = new PlacedBarrier(pbarKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(16f, 22f, 33f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                pbar.Projectile.FormKey = projKey;
                masterCell.Temporary.Add(pbar);

                var pbea = new PlacedBeam(pbeaKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(17f, 22f, 33f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                pbea.Projectile.FormKey = projKey;
                masterCell.Temporary.Add(pbea);

                var pcon = new PlacedCone(pconKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(18f, 22f, 33f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                pcon.Projectile.FormKey = projKey;
                masterCell.Temporary.Add(pcon);

                var pfla = new PlacedFlame(pflaKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(19f, 22f, 33f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                pfla.Projectile.FormKey = projKey;
                masterCell.Temporary.Add(pfla);

                // Dangling-base REFR in Master (points to unresolved danglingBaseKey)
                var danglingRefr = new PlacedObject(danglingRefrKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(40f, 50f, 60f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                danglingRefr.Base.FormKey = danglingBaseKey;
                masterCell.Temporary.Add(danglingRefr);

                // NAVM in Master
                masterCell.NavigationMeshes.Add(CreateSimpleSkyrimNavmesh(navmKey, cellKey, "UdrTestNavmesh"));
                AddInteriorCell(master, masterCell);

                // MidMaster overrides multiMasterRefrKey with updated X/Y/Scale (non-deleted!)
                var midMaster = CreateTargetMod(midKey, SkyrimEsm);
                midMaster.ModHeader.Flags |= SkyrimModHeader.HeaderFlag.Master;
                var midCell = new Cell(cellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "UdrTestInteriorCell",
                    Flags = Cell.Flag.IsInteriorCell
                };
                var midMultiRefr = new PlacedObject(multiMasterRefrKey, SkyrimRelease.SkyrimSE)
                {
                    Scale = 2.25f,
                    Placement = new Placement { Position = new P3Float(555f, 666f, 777f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                midMultiRefr.Base.FormKey = staticKey;
                midCell.Temporary.Add(midMultiRefr);
                AddInteriorCell(midMaster, midCell);

                // Target deletes all 12 repairable placed refs + dangling-base ref + injected ref + NAVM
                var target = CreateTargetMod(targetKey, SkyrimEsm, midKey);
                var targetCell = new Cell(cellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "UdrTestInteriorCell",
                    Flags = Cell.Flag.IsInteriorCell
                };

                targetCell.Temporary.Add(new PlacedObject(tempRefrKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
                targetCell.Persistent.Add(new PlacedObject(persistRefrKey, SkyrimRelease.SkyrimSE)
                {
                    IsDeleted = true,
                    MajorRecordFlagsRaw = unchecked((int)(RawBinaryFixtureHelpers.DeletedFlag | RawBinaryFixtureHelpers.PersistentFlag))
                });
                targetCell.Temporary.Add(new PlacedObject(multiMasterRefrKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedNpc(achrKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedTrap(pgreKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedMissile(pmisKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedHazard(phzdKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedArrow(parwKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedBarrier(pbarKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedBeam(pbeaKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedCone(pconKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedFlame(pflaKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedObject(danglingRefrKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
                targetCell.Temporary.Add(new PlacedObject(injectedDeletedRefrKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
                targetCell.NavigationMeshes.Add(new NavigationMesh(navmKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
                AddInteriorCell(target, targetCell);

                return
                [
                    new MaterializedFixtureFile(SkyrimEsm.FileName, RawBinaryFixtureHelpers.SerializeSkyrimMod(master)),
                    new MaterializedFixtureFile(midMasterName, RawBinaryFixtureHelpers.SerializeSkyrimMod(midMaster, explicitMasterOrder: [SkyrimEsm])),
                    new MaterializedFixtureFile(targetName, RawBinaryFixtureHelpers.SerializeSkyrimMod(target, explicitMasterOrder: [SkyrimEsm, midKey]))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 5. multi-pass-convergence
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildMultiPassConvergence()
    {
        const string targetName = "SseMultiPassConvergence.esp";
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "multi-pass-convergence",
            TargetGame = TargetGame.SkyrimSE,
            Description = "Passes 1 -> 2 -> 3 cascading parent container (CELL/WRLD/DIAL) ITM removal and bottom-up empty GRUP/Block/SubBlock pruning.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [SkyrimEsm.FileName],
            LoadOrderPluginFileNames = [SkyrimEsm.FileName, targetName],
            BuildFiles = () =>
            {
                var staticKey = new FormKey(SkyrimEsm, 0x000801);
                var intCellKey = new FormKey(SkyrimEsm, 0x000900);
                var intRefKey = new FormKey(SkyrimEsm, 0x000901);
                var wrldKey = new FormKey(SkyrimEsm, 0x000910);
                var extCellKey = new FormKey(SkyrimEsm, 0x000911);
                var extRefKey = new FormKey(SkyrimEsm, 0x000912);
                var dialKey = new FormKey(SkyrimEsm, 0x000920);
                var infoKey = new FormKey(SkyrimEsm, 0x000921);

                var master = CreateBaseSkyrimMod();
                master.Statics.AddNew(staticKey).EditorID = "MultiPassStatic";

                // Interior CELL -> REFR
                var masterIntCell = new Cell(intCellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "MultiPassIntCell",
                    Flags = Cell.Flag.IsInteriorCell
                };
                var masterIntRef = new PlacedObject(intRefKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(1f, 2f, 3f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                masterIntRef.Base.FormKey = staticKey;
                masterIntCell.Temporary.Add(masterIntRef);
                AddInteriorCell(master, masterIntCell);

                // WRLD -> Exterior CELL -> REFR (3-level cascade: Pass 1 REFR, Pass 2 Ext CELL, Pass 3 WRLD!)
                var masterExtCell = new Cell(extCellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "MultiPassExtCell",
                    Grid = new CellGrid { Point = new P2Int(0, 0) }
                };
                var masterExtRef = new PlacedObject(extRefKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(100f, 200f, 50f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                masterExtRef.Base.FormKey = staticKey;
                masterExtCell.Temporary.Add(masterExtRef);
                AddWorldspaceWithExteriorCell(master, wrldKey, "MultiPassWorld", masterExtCell);

                // DIAL -> INFO
                var masterDial = new DialogTopic(dialKey, SkyrimRelease.SkyrimSE) { EditorID = "MultiPassTopic" };
                masterDial.Responses.Add(new DialogResponses(infoKey, SkyrimRelease.SkyrimSE) { EditorID = "MultiPassInfo" });
                master.DialogTopics.Add(masterDial);

                // Target has identical copies of all 3 hierarchies + 1 kept new MISC so plugin isn't empty
                var target = CreateTargetMod(targetKey, SkyrimEsm);
                var targetIntCell = new Cell(intCellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "MultiPassIntCell",
                    Flags = Cell.Flag.IsInteriorCell
                };
                var targetIntRef = new PlacedObject(intRefKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(1f, 2f, 3f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                targetIntRef.Base.FormKey = staticKey;
                targetIntCell.Temporary.Add(targetIntRef);
                AddInteriorCell(target, targetIntCell);

                var targetExtCell = new Cell(extCellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "MultiPassExtCell",
                    Grid = new CellGrid { Point = new P2Int(0, 0) }
                };
                var targetExtRef = new PlacedObject(extRefKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(100f, 200f, 50f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                targetExtRef.Base.FormKey = staticKey;
                targetExtCell.Temporary.Add(targetExtRef);
                AddWorldspaceWithExteriorCell(target, wrldKey, "MultiPassWorld", targetExtCell);

                var targetDial = new DialogTopic(dialKey, SkyrimRelease.SkyrimSE) { EditorID = "MultiPassTopic" };
                targetDial.Responses.Add(new DialogResponses(infoKey, SkyrimRelease.SkyrimSE) { EditorID = "MultiPassInfo" });
                target.DialogTopics.Add(targetDial);

                target.MiscItems.Add(new MiscItem(new FormKey(targetKey, 0x000999), SkyrimRelease.SkyrimSE)
                {
                    EditorID = "MultiPassKeptRecord",
                    Value = 5
                });

                return
                [
                    new MaterializedFixtureFile(SkyrimEsm.FileName, RawBinaryFixtureHelpers.SerializeSkyrimMod(master)),
                    new MaterializedFixtureFile(targetName, RawBinaryFixtureHelpers.SerializeSkyrimMod(target))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 6. nested-cell-wrld-navm-navi
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildNestedCellWrldNavmNavi()
    {
        const string targetName = "SseNestedCellWrldNavmNavi.esp";
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "nested-cell-wrld-navm-navi",
            TargetGame = TargetGame.SkyrimSE,
            Description = "TES4.INCC recount, WRLD\\OFST stripping on modified compressed/uncompressed worldspaces & preservation on untouched worldspace, interior CELL\\XCLW ignore, XLRL cpBenignIfAdded, NAVM EdgeLinks ignore, NAVI never removed, and PartialForm (0x4000) inheritance.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [SkyrimEsm.FileName],
            LoadOrderPluginFileNames = [SkyrimEsm.FileName, targetName],
            BuildFiles = () =>
            {
                var staticKey = new FormKey(SkyrimEsm, 0x000801);
                var locKey = new FormKey(SkyrimEsm, 0x000802);
                var xclwCellKey = new FormKey(SkyrimEsm, 0x000900);
                var keptCellKey = new FormKey(SkyrimEsm, 0x000901);
                var partialCellKey = new FormKey(SkyrimEsm, 0x000902);
                var xlrlRefKey = new FormKey(SkyrimEsm, 0x000903);
                var xlrlChangedRefKey = new FormKey(SkyrimEsm, 0x000906);
                var navmEdgeKey = new FormKey(SkyrimEsm, 0x000904);
                var naviKey = new FormKey(SkyrimEsm, 0x000905);

                var wrldUncompKey = new FormKey(SkyrimEsm, 0x000910);
                var extUncompItmCellKey = new FormKey(SkyrimEsm, 0x000911);
                var extUncompKeptCellKey = new FormKey(SkyrimEsm, 0x000912);

                var wrldCompKey = new FormKey(SkyrimEsm, 0x000920);
                var extCompItmCellKey = new FormKey(SkyrimEsm, 0x000921);
                var extCompKeptCellKey = new FormKey(SkyrimEsm, 0x000922);

                var wrldUntouchedKey = new FormKey(SkyrimEsm, 0x000930);

                var master = CreateBaseSkyrimMod();
                master.Statics.AddNew(staticKey).EditorID = "NestedStatic";
                master.Locations.AddNew(locKey).EditorID = "NestedLocation";

                // 1. Interior cell for XCLW (WaterHeight) ignore -> ITM!
                AddInteriorCell(master, new Cell(xclwCellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "InteriorXclwCell",
                    Flags = Cell.Flag.IsInteriorCell,
                    WaterHeight = 0f
                });

                // 2. Interior cell with XLRL REFR + EdgeLinks NAVM
                var masterKeptCell = new Cell(keptCellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "InteriorNestedKeptCell",
                    Flags = Cell.Flag.IsInteriorCell
                };
                var masterXlrlRef = new PlacedObject(xlrlRefKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(10f, 10f, 10f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                masterXlrlRef.Base.FormKey = staticKey;
                masterKeptCell.Temporary.Add(masterXlrlRef);
                var masterXlrlChangedRef = new PlacedObject(xlrlChangedRefKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(20f, 20f, 20f), Rotation = new P3Float(0f, 0f, 0f) },
                    LocationReference = new FormLinkNullable<ILocationGetter>(locKey)
                };
                masterXlrlChangedRef.Base.FormKey = staticKey;
                masterKeptCell.Temporary.Add(masterXlrlChangedRef);
                masterKeptCell.NavigationMeshes.Add(CreateSimpleSkyrimNavmesh(navmEdgeKey, keptCellKey, "EdgeLinkNavm", includeEdgeLink: false));
                AddInteriorCell(master, masterKeptCell);

                // 3. PartialForm interior cell (Master has WaterHeight + Location; Target sets PartialForm 0x4000 and omits Location -> inherits -> ITM!)
                AddInteriorCell(master, new Cell(partialCellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "PartialFormMasterCell",
                    Flags = Cell.Flag.IsInteriorCell,
                    Location = new FormLinkNullable<ILocationGetter>(locKey)
                });

                // 4. NAVI (NavigationMeshInfoMap) -> NEVER ITM!
                master.NavigationMeshInfoMaps.Add(new NavigationMeshInfoMap(naviKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "NavMeshInfoMapBase",
                    NavMeshVersion = 12
                });

                // 5. Three Worldspaces: uncompressed-modified, compressed-modified, untouched
                AddWorldspaceWithTwoExteriorCells(
                    master,
                    wrldUncompKey,
                    "WrldUncompressedOfst",
                    new Cell(extUncompItmCellKey, SkyrimRelease.SkyrimSE) { EditorID = "ExtUncompItm", Grid = new CellGrid { Point = new P2Int(0, 0) } },
                    new Cell(extUncompKeptCellKey, SkyrimRelease.SkyrimSE) { EditorID = "ExtUncompKept", Grid = new CellGrid { Point = new P2Int(1, 0) } });

                AddWorldspaceWithTwoExteriorCells(
                    master,
                    wrldCompKey,
                    "WrldCompressedOfst",
                    new Cell(extCompItmCellKey, SkyrimRelease.SkyrimSE) { EditorID = "ExtCompItm", Grid = new CellGrid { Point = new P2Int(0, 0) } },
                    new Cell(extCompKeptCellKey, SkyrimRelease.SkyrimSE) { EditorID = "ExtCompKept", Grid = new CellGrid { Point = new P2Int(1, 0) } });

                master.Worldspaces.Add(CreateCompleteSkyrimWorldspace(wrldUntouchedKey, "WrldUntouchedOfst"));

                // Build Target
                var target = CreateTargetMod(targetKey, SkyrimEsm);

                // Interior cell 1: differs ONLY in WaterHeight (XCLW) -> ITM removed, INCC decrements!
                AddInteriorCell(target, new Cell(xclwCellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "InteriorXclwCell",
                    Flags = Cell.Flag.IsInteriorCell,
                    WaterHeight = 123.45f
                });

                // Interior cell 2: kept cell containing XLRL-added REFR (cpBenignIfAdded -> ITM removed!) + XLRL-removed REFR (preserved!) + EdgeLinks-only NAVM (removed as ITM!)
                var targetKeptCell = new Cell(keptCellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "InteriorNestedKeptCell",
                    Flags = Cell.Flag.IsInteriorCell | Cell.Flag.HasWater
                };
                var targetXlrlRef = new PlacedObject(xlrlRefKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(10f, 10f, 10f), Rotation = new P3Float(0f, 0f, 0f) },
                    LocationReference = new FormLinkNullable<ILocationGetter>(locKey) // Added XLRL -> cpBenignIfAdded -> ITM REMOVED!
                };
                targetXlrlRef.Base.FormKey = staticKey;
                targetKeptCell.Temporary.Add(targetXlrlRef);
                var targetXlrlChangedRef = new PlacedObject(xlrlChangedRefKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(20f, 20f, 20f), Rotation = new P3Float(0f, 0f, 0f) }
                    // Removed Master's XLRL -> cpNormal -> PRESERVED!
                };
                targetXlrlChangedRef.Base.FormKey = staticKey;
                targetKeptCell.Temporary.Add(targetXlrlChangedRef);
                targetKeptCell.NavigationMeshes.Add(CreateSimpleSkyrimNavmesh(navmEdgeKey, keptCellKey, "EdgeLinkNavm", includeEdgeLink: true));
                AddInteriorCell(target, targetKeptCell);

                // Interior cell 3: pre-existing PartialForm (0x4000) omitting Location -> inherits Master's Location -> ITM!
                AddInteriorCell(target, new Cell(partialCellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "PartialFormMasterCell",
                    Flags = Cell.Flag.IsInteriorCell,
                    MajorRecordFlagsRaw = unchecked((int)RawBinaryFixtureHelpers.PartialFormFlag)
                });

                // Identical NAVI -> NEVER removed!
                target.NavigationMeshInfoMaps.Add(new NavigationMeshInfoMap(naviKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "NavMeshInfoMapBase",
                    NavMeshVersion = 12
                });

                // Worldspace 1 (uncompressed) & Worldspace 2 (compressed): each has 1 ITM exterior cell + 1 modified exterior cell
                AddWorldspaceWithTwoExteriorCells(
                    target,
                    wrldUncompKey,
                    "WrldUncompressedOfst",
                    new Cell(extUncompItmCellKey, SkyrimRelease.SkyrimSE) { EditorID = "ExtUncompItm", Grid = new CellGrid { Point = new P2Int(0, 0) } },
                    new Cell(extUncompKeptCellKey, SkyrimRelease.SkyrimSE) { EditorID = "ExtUncompKeptModified", Grid = new CellGrid { Point = new P2Int(1, 0) } });

                AddWorldspaceWithTwoExteriorCells(
                    target,
                    wrldCompKey,
                    "WrldCompressedOfst",
                    new Cell(extCompItmCellKey, SkyrimRelease.SkyrimSE) { EditorID = "ExtCompItm", Grid = new CellGrid { Point = new P2Int(0, 0) } },
                    new Cell(extCompKeptCellKey, SkyrimRelease.SkyrimSE) { EditorID = "ExtCompKeptModified", Grid = new CellGrid { Point = new P2Int(1, 0) } });

                // Worldspace 3 (untouched modified WRLD with OFST, no child removed) -> OFST preserved!
                target.Worldspaces.Add(CreateCompleteSkyrimWorldspace(wrldUntouchedKey, "WrldUntouchedOfstModified"));

                var targetBytes = RawBinaryFixtureHelpers.SerializeSkyrimMod(target);
                byte[] staleOfst = [0x10, 0x00, 0x00, 0x00, 0x20, 0x00, 0x00, 0x00];

                // Inject stale OFST on all 3 WRLDs, and compress wrldCompKey!
                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes,
                    GameRelease.SkyrimSE,
                    targetKey,
                    wrldUncompKey,
                    "WRLD",
                    raw => RawBinaryFixtureHelpers.AppendSubrecord(raw, "OFST", staleOfst));

                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes,
                    GameRelease.SkyrimSE,
                    targetKey,
                    wrldCompKey,
                    "WRLD",
                    raw => RawBinaryFixtureHelpers.CompressMajorRecordBytes(
                        RawBinaryFixtureHelpers.AppendSubrecord(raw, "OFST", staleOfst)));

                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes,
                    GameRelease.SkyrimSE,
                    targetKey,
                    wrldUntouchedKey,
                    "WRLD",
                    raw => RawBinaryFixtureHelpers.AppendSubrecord(raw, "OFST", staleOfst));

                return
                [
                    new MaterializedFixtureFile(SkyrimEsm.FileName, RawBinaryFixtureHelpers.SerializeSkyrimMod(master)),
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
        const string targetName = "SseSemanticNormalizations.esp";
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "semantic-normalizations",
            TargetGame = TargetGame.SkyrimSE,
            Description = "Float ±0.0/near-zero, angle [0,2π) & degree rounding, case-insensitive normal strings vs case-sensitive EDID, subrecord reordering, sorted KWDA arrays, VCS1/VCS2/FormVersion ignore, and uniform Compressed flag ignore (with Compressed-only WEAP ITM divergence).",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [SkyrimEsm.FileName],
            LoadOrderPluginFileNames = [SkyrimEsm.FileName, targetName],
            ExpectedDeliberateDivergences =
            [
                new FixtureDeliberateDivergence(
                    FixtureDeliberateDivergenceReason.CompressedOnlyItm,
                    "WEAP 0x000807 differs from Skyrim.esm solely in the Compressed (0x00040000) header flag; AutoQACNative ignores Compressed uniformly across all record types and removes it as ITM.",
                    "WEAP [00000807]",
                    "Skyrim.esm:000807")
            ],
            BuildFiles = () =>
            {
                var kw1Key = new FormKey(SkyrimEsm, 0x000701);
                var kw2Key = new FormKey(SkyrimEsm, 0x000702);
                var staticKey = new FormKey(SkyrimEsm, 0x000703);
                var cellKey = new FormKey(SkyrimEsm, 0x000710);

                var floatWeapKey = new FormKey(SkyrimEsm, 0x000801);
                var angleRefKey = new FormKey(SkyrimEsm, 0x000802);
                var ciActiKey = new FormKey(SkyrimEsm, 0x000803);
                var csEdidWeapKey = new FormKey(SkyrimEsm, 0x000804);
                var reorderRefKey = new FormKey(SkyrimEsm, 0x000805);
                var sortedKwWeapKey = new FormKey(SkyrimEsm, 0x000806);
                var compWeapKey = new FormKey(SkyrimEsm, 0x000807);
                var compNpcKey = new FormKey(SkyrimEsm, 0x000808);
                var vcsMiscKey = new FormKey(SkyrimEsm, 0x000809);

                var master = CreateBaseSkyrimMod();
                master.Keywords.AddNew(kw1Key).EditorID = "KwAlpha";
                master.Keywords.AddNew(kw2Key).EditorID = "KwBeta";
                master.Statics.AddNew(staticKey).EditorID = "NormStatic";

                // 1. Float ±0.0
                master.Weapons.Add(new Weapon(floatWeapKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "FloatZeroSword",
                    BasicStats = new WeaponBasicStats { Damage = 5, Value = 10, Weight = 0.0f }
                });

                // 2. Angle degree rounding & ±0.0/near-zero on REFR rotation + 5. Unordered REFR subrecord reordering
                var masterCell = new Cell(cellKey, SkyrimRelease.SkyrimSE) { EditorID = "NormAngleCell", Flags = Cell.Flag.IsInteriorCell };
                var masterAngleRef = new PlacedObject(angleRefKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement
                    {
                        Position = new P3Float(0.0f, 10.0f, 20.0f),
                        Rotation = new P3Float(0.0f, 0.0f, (float)(45.0 * Math.PI / 180.0))
                    }
                };
                masterAngleRef.Base.FormKey = staticKey;
                masterCell.Temporary.Add(masterAngleRef);

                var masterReorderRef = new PlacedObject(reorderRefKey, SkyrimRelease.SkyrimSE)
                {
                    Scale = 1.25f,
                    Placement = new Placement { Position = new P3Float(30.0f, 40.0f, 50.0f), Rotation = new P3Float(0.0f, 0.0f, 0.0f) }
                };
                masterReorderRef.Base.FormKey = staticKey;
                masterCell.Temporary.Add(masterReorderRef);
                AddInteriorCell(master, masterCell);

                // 3. Case-insensitive ACTI.ActivateTextOverride (RNAM)
                master.Activators.Add(new Mutagen.Bethesda.Skyrim.Activator(ciActiKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "CaseInsensitiveActi",
                    ActivateTextOverride = "Activate Lever"
                });

                // 4. Case-sensitive EDID on WEAP (NOT ITM!)
                master.Weapons.Add(new Weapon(csEdidWeapKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "CaseSensitiveSword",
                    BasicStats = new WeaponBasicStats { Damage = 7, Value = 20, Weight = 3f }
                });

                // 6. Sorted KWDA array on WEAP
                master.Weapons.Add(new Weapon(sortedKwWeapKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "SortedKwdaSword",
                    Keywords = [kw1Key.ToLink<IKeywordGetter>(), kw2Key.ToLink<IKeywordGetter>()],
                    BasicStats = new WeaponBasicStats { Damage = 11, Value = 40, Weight = 6f }
                });

                // 7. Compressed-only WEAP (deliberate divergence) + Compressed-only NPC_ (parity)
                master.Weapons.Add(new Weapon(compWeapKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "CompressedOnlyWeap",
                    BasicStats = new WeaponBasicStats { Damage = 6, Value = 15, Weight = 4f }
                });
                master.Npcs.Add(new Npc(compNpcKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "CompressedOnlyNpc"
                });

                // 8. VCS1/VCS2/FormVersion ignored
                master.MiscItems.Add(new MiscItem(vcsMiscKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "VcsHeaderMisc",
                    Value = 8,
                    Weight = 1f
                });

                // Build Target
                var target = CreateTargetMod(targetKey, SkyrimEsm);

                // 1. Float -0.0f -> ITM
                target.Weapons.Add(new Weapon(floatWeapKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "FloatZeroSword",
                    BasicStats = new WeaponBasicStats { Damage = 5, Value = 10, Weight = -0.0f }
                });

                // 2. Angle 4-decimal degree rounding & ±0.0/near-zero + 5. Reordered unordered REFR subrecords -> both ITM
                var targetCell = new Cell(cellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "NormAngleCell",
                    Flags = Cell.Flag.IsInteriorCell | Cell.Flag.HasWater
                };
                var targetAngleRef = new PlacedObject(angleRefKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement
                    {
                        Position = new P3Float(-0.0f, 10.0f, 20.0f),
                        Rotation = new P3Float(-0.0f, 0.0000001f, (float)(45.00002 * Math.PI / 180.0))
                    }
                };
                targetAngleRef.Base.FormKey = staticKey;
                targetCell.Temporary.Add(targetAngleRef);

                var targetReorderRef = new PlacedObject(reorderRefKey, SkyrimRelease.SkyrimSE)
                {
                    Scale = 1.25f,
                    Placement = new Placement { Position = new P3Float(30.0f, 40.0f, 50.0f), Rotation = new P3Float(0.0f, 0.0f, 0.0f) }
                };
                targetReorderRef.Base.FormKey = staticKey;
                targetCell.Temporary.Add(targetReorderRef);
                AddInteriorCell(target, targetCell);

                // 3. Case-insensitive ACTI.RNAM ("ACTIVATE LEVER" vs "Activate Lever") -> ITM
                target.Activators.Add(new Mutagen.Bethesda.Skyrim.Activator(ciActiKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "CaseInsensitiveActi",
                    ActivateTextOverride = "ACTIVATE LEVER"
                });

                // 4. Case-sensitive EDID ("casesensitivesword" vs "CaseSensitiveSword") -> PRESERVED (NOT ITM!)
                target.Weapons.Add(new Weapon(csEdidWeapKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "casesensitivesword",
                    BasicStats = new WeaponBasicStats { Damage = 7, Value = 20, Weight = 3f }
                });

                // 6. Reversed KWDA order -> ITM
                target.Weapons.Add(new Weapon(sortedKwWeapKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "SortedKwdaSword",
                    Keywords = [kw2Key.ToLink<IKeywordGetter>(), kw1Key.ToLink<IKeywordGetter>()],
                    BasicStats = new WeaponBasicStats { Damage = 11, Value = 40, Weight = 6f }
                });

                // 7. Compressed WEAP & NPC_
                target.Weapons.Add(new Weapon(compWeapKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "CompressedOnlyWeap",
                    BasicStats = new WeaponBasicStats { Damage = 6, Value = 15, Weight = 4f }
                });
                target.Npcs.Add(new Npc(compNpcKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "CompressedOnlyNpc"
                });

                // 8. VCS1/VCS2/FormVersion difference -> ITM
                target.MiscItems.Add(new MiscItem(vcsMiscKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "VcsHeaderMisc",
                    Value = 8,
                    Weight = 1f
                });

                var targetBytes = RawBinaryFixtureHelpers.SerializeSkyrimMod(target);

                // Reorder subrecords inside unordered REFR reorderRefKey (NAME, XSCL, DATA -> DATA, XSCL, NAME)
                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes,
                    GameRelease.SkyrimSE,
                    targetKey,
                    reorderRefKey,
                    "REFR",
                    raw => RawBinaryFixtureHelpers.ReplaceSubrecords(raw, subs => subs.Reverse()));

                // Compress compWeapKey and compNpcKey
                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes, GameRelease.SkyrimSE, targetKey, compWeapKey, "WEAP",
                    RawBinaryFixtureHelpers.CompressMajorRecordBytes);
                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes, GameRelease.SkyrimSE, targetKey, compNpcKey, "NPC_",
                    RawBinaryFixtureHelpers.CompressMajorRecordBytes);

                // Stamp non-zero VCS1, Version2, and older FormVersion on vcsMiscKey
                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes, GameRelease.SkyrimSE, targetKey, vcsMiscKey, "MISC",
                    raw => RawBinaryFixtureHelpers.SetRecordHeaderFields(raw, versionControl: 0x0102_0304u, formVersion: 43, version2: 7));

                return
                [
                    new MaterializedFixtureFile(SkyrimEsm.FileName, RawBinaryFixtureHelpers.SerializeSkyrimMod(master)),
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
        const string esmName = "SseHeaderFlagMaster.esm";
        const string eslName = "SseHeaderFlagLight.esl";
        const string lightEspName = "SseLightFlagged.esp";
        var esmKey = ModKey.FromNameAndExtension(esmName);
        var eslKey = ModKey.FromNameAndExtension(eslName);
        var lightEspKey = ModKey.FromNameAndExtension(lightEspName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "header-flags-and-esl-bounds",
            TargetGame = TargetGame.SkyrimSE,
            Description = "Header flag enforcement for .esm (Master bit), .esl (Master + Light bits), and light-flagged .esp (Light bit only) plus Light (0x000..0xFFF) FormID bounds.",
            TargetPluginFileName = lightEspName,
            QueuePlugins = [esmName, eslName, lightEspName],
            MasterPluginFileNames = [SkyrimEsm.FileName],
            LoadOrderPluginFileNames = [SkyrimEsm.FileName, esmName, eslName, lightEspName],
            BuildFiles = () =>
            {
                var weapKey = new FormKey(SkyrimEsm, 0x000801);
                var master = CreateBaseSkyrimMod();
                master.Weapons.Add(new Weapon(weapKey, SkyrimRelease.SkyrimSE) { EditorID = "FlagBaseSword" });

                // 1. .esm initially missing Master flag -> AutoQACNative enforces 0x0001 upon save!
                var esm = CreateTargetMod(esmKey, SkyrimEsm);
                esm.Weapons.Add(new Weapon(weapKey, SkyrimRelease.SkyrimSE) { EditorID = "FlagBaseSword" }); // ITM triggers save
                esm.MiscItems.Add(new MiscItem(new FormKey(esmKey, 0x000810), SkyrimRelease.SkyrimSE) { EditorID = "EsmKeptMisc" });
                var esmBytes = RawBinaryFixtureHelpers.SetTes4HeaderFlags(RawBinaryFixtureHelpers.SerializeSkyrimMod(esm), 0u);

                // 2. .esl initially missing Master + Light flags, with valid Light-range new FormID 0x000820 -> enforces 0x0201!
                var esl = CreateTargetMod(eslKey, SkyrimEsm);
                esl.Weapons.Add(new Weapon(weapKey, SkyrimRelease.SkyrimSE) { EditorID = "FlagBaseSword" }); // ITM triggers save
                esl.MiscItems.Add(new MiscItem(new FormKey(eslKey, 0x000820), SkyrimRelease.SkyrimSE) { EditorID = "EslValidBoundsMisc" });
                var eslBytes = RawBinaryFixtureHelpers.SetTes4HeaderFlags(RawBinaryFixtureHelpers.SerializeSkyrimMod(esl), 0u);

                // 3. Light-flagged .esp (0x0200, no 0x0001) with valid Light-range new FormID 0x000830
                var lightEsp = CreateTargetMod(lightEspKey, SkyrimEsm);
                lightEsp.ModHeader.Flags |= SkyrimModHeader.HeaderFlag.Small;
                lightEsp.Weapons.Add(new Weapon(weapKey, SkyrimRelease.SkyrimSE) { EditorID = "FlagBaseSword" }); // ITM triggers save
                lightEsp.MiscItems.Add(new MiscItem(new FormKey(lightEspKey, 0x000830), SkyrimRelease.SkyrimSE) { EditorID = "LightEspValidBoundsMisc" });
                var lightEspBytes = RawBinaryFixtureHelpers.SerializeSkyrimMod(lightEsp);

                return
                [
                    new MaterializedFixtureFile(SkyrimEsm.FileName, RawBinaryFixtureHelpers.SerializeSkyrimMod(master)),
                    new MaterializedFixtureFile(esmName, esmBytes),
                    new MaterializedFixtureFile(eslName, eslBytes),
                    new MaterializedFixtureFile(lightEspName, lightEspBytes)
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 9. localized-strings-and-mapmarker
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildLocalizedStringsAndMapMarker()
    {
        const string locMasterName = "SseLocMaster.esm";
        const string locMasterBsa = "SseLocMaster.bsa";
        const string targetName = "SseLocTarget.esp";
        var locMasterKey = ModKey.FromNameAndExtension(locMasterName);
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "localized-strings-and-mapmarker",
            TargetGame = TargetGame.SkyrimSE,
            Description = "Localized TES4 with multi-language .STRINGS in both packed Skyrim SE BSA v105 and loose Strings/, non-English ITM detection, byte-for-byte .STRINGS ID preservation, and localized REFR.FULL MapMarker UDR skip guard.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [SkyrimEsm.FileName, locMasterName],
            LoadOrderPluginFileNames = [SkyrimEsm.FileName, locMasterName, targetName],
            UsesArchives = true,
            ArchiveFileNames = [locMasterBsa],
            ExpectedDeliberateDivergences =
            [
                new FixtureDeliberateDivergence(
                    FixtureDeliberateDivergenceReason.LocalizedMapMarkerUdrGuard,
                    "Deleted PlacedObject 0x01000902 carries a localized MapMarker.Name (REFR.FULL); AutoQACNative skips UDR repair with LocalizedMapMarkerSkipped warning to avoid emitting an invalid .STRINGS ID.",
                    "REFR [01000902]",
                    $"{locMasterName}:000902"),
                new FixtureDeliberateDivergence(
                    FixtureDeliberateDivergenceReason.LocalizedMultiLanguageItmPreserved,
                    "WEAP 0x01000802 has identical English .STRINGS text but differs in German .STRINGS; AutoQACNative inspects all languages and preserves it, whereas single-language SSEEdit 4.1.5s removes it as ITM.",
                    "WEAP [01000802]",
                    $"{locMasterName}:000802")
            ],
            BuildFiles = () =>
            {
                var baseSkyrim = CreateBaseSkyrimMod();
                var staticKey = new FormKey(SkyrimEsm, 0x000801);
                baseSkyrim.Statics.AddNew(staticKey).EditorID = "LocBaseStatic";

                // Localized Master: SseLocMaster.esm (strings packed in SseLocMaster.bsa!)
                var itmWeapKey = new FormKey(locMasterKey, 0x000801);
                var germanDiffWeapKey = new FormKey(locMasterKey, 0x000802);
                var cellKey = new FormKey(locMasterKey, 0x000900);
                var normalUdrKey = new FormKey(locMasterKey, 0x000901);
                var mapMarkerUdrKey = new FormKey(locMasterKey, 0x000902);

                var masterPkg = RawBinaryFixtureHelpers.CreateMasterPackage(GameRelease.SkyrimSE, locMasterKey, MasterStyle.Full, SkyrimEsm);
                var targetPkg = RawBinaryFixtureHelpers.CreateMasterPackage(GameRelease.SkyrimSE, targetKey, MasterStyle.Full, SkyrimEsm, locMasterKey);

                // Master weapons with localized FULL uint32 string IDs (101 and 102)
                var masterItmWeap = ReplaceFullWithStringId(
                    RawBinaryFixtureHelpers.SerializeSingleRecord(
                        new Weapon(itmWeapKey, SkyrimRelease.SkyrimSE)
                        {
                            EditorID = "LocItmWeapon",
                            Name = "placeholder",
                            BasicStats = new WeaponBasicStats { Damage = 10, Value = 50, Weight = 5f }
                        },
                        GameRelease.SkyrimSE,
                        masterPkg),
                    stringId: 101u);

                var masterGermanWeap = ReplaceFullWithStringId(
                    RawBinaryFixtureHelpers.SerializeSingleRecord(
                        new Weapon(germanDiffWeapKey, SkyrimRelease.SkyrimSE)
                        {
                            EditorID = "LocGermanDiffWeapon",
                            Name = "placeholder",
                            BasicStats = new WeaponBasicStats { Damage = 12, Value = 60, Weight = 6f }
                        },
                        GameRelease.SkyrimSE,
                        masterPkg),
                    stringId: 102u);

                // Master cell + normal REFR + MapMarker REFR (with localized FULL string ID 103)
                var masterCellBytes = RawBinaryFixtureHelpers.SerializeSingleRecord(
                    new Cell(cellKey, SkyrimRelease.SkyrimSE) { EditorID = "LocTestCell", Flags = Cell.Flag.IsInteriorCell },
                    GameRelease.SkyrimSE,
                    masterPkg);

                var masterNormalRef = new PlacedObject(normalUdrKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(10f, 20f, 30f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                masterNormalRef.Base.FormKey = staticKey;
                var masterNormalRefBytes = RawBinaryFixtureHelpers.SerializeSingleRecord(masterNormalRef, GameRelease.SkyrimSE, masterPkg);

                var masterMapMarkerRef = new PlacedObject(mapMarkerUdrKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(50f, 60f, 70f), Rotation = new P3Float(0f, 0f, 0f) },
                    MapMarker = new MapMarker { Name = "placeholder", Type = MapMarker.MarkerType.City }
                };
                masterMapMarkerRef.Base.FormKey = staticKey;
                var masterMapMarkerRefBytes = ReplaceFullWithStringId(
                    RawBinaryFixtureHelpers.SerializeSingleRecord(masterMapMarkerRef, GameRelease.SkyrimSE, masterPkg),
                    stringId: 103u);

                var masterCellTempGrup = RawBinaryFixtureHelpers.BuildGrup(9, 0x0100_0900u, masterNormalRefBytes, masterMapMarkerRefBytes);
                var masterCellChildrenGrup = RawBinaryFixtureHelpers.BuildGrup(6, 0x0100_0900u, masterCellTempGrup);
                var masterCellSubBlock = RawBinaryFixtureHelpers.BuildGrup(3, 0u, masterCellBytes, masterCellChildrenGrup);
                var masterCellBlock = RawBinaryFixtureHelpers.BuildGrup(2, 0u, masterCellSubBlock);
                var masterCellTop = RawBinaryFixtureHelpers.BuildTopLevelGrup("CELL", masterCellBlock);
                var masterWeapTop = RawBinaryFixtureHelpers.BuildTopLevelGrup("WEAP", masterItmWeap, masterGermanWeap);
                var masterTes4 = RawBinaryFixtureHelpers.BuildTes4(
                    flags: RawBinaryFixtureHelpers.EsmFlag | RawBinaryFixtureHelpers.LocalizedFlag,
                    headerVersion: RawBinaryFixtureHelpers.SkyrimSeHeaderVersion,
                    formVersion: RawBinaryFixtureHelpers.SkyrimSeFormVersion,
                    numRecords: 11u,
                    masters: [SkyrimEsm.FileName],
                    incc: 1u);
                var locMasterBytes = RawBinaryFixtureHelpers.Combine(masterTes4, masterWeapTop, masterCellTop);

                // Target weapons use DIFFERENT string IDs (201 & 202)!
                // ID 201 resolves to identical English + German -> ITM REMOVED!
                // ID 202 resolves to identical English, DIFFERENT German -> PRESERVED with raw string ID 202 intact!
                var targetItmWeap = ReplaceFullWithStringId(
                    RawBinaryFixtureHelpers.SerializeSingleRecord(
                        new Weapon(itmWeapKey, SkyrimRelease.SkyrimSE)
                        {
                            EditorID = "LocItmWeapon",
                            Name = "placeholder",
                            BasicStats = new WeaponBasicStats { Damage = 10, Value = 50, Weight = 5f }
                        },
                        GameRelease.SkyrimSE,
                        targetPkg),
                    stringId: 201u);

                var targetGermanWeap = ReplaceFullWithStringId(
                    RawBinaryFixtureHelpers.SerializeSingleRecord(
                        new Weapon(germanDiffWeapKey, SkyrimRelease.SkyrimSE)
                        {
                            EditorID = "LocGermanDiffWeapon",
                            Name = "placeholder",
                            BasicStats = new WeaponBasicStats { Damage = 12, Value = 60, Weight = 6f }
                        },
                        GameRelease.SkyrimSE,
                        targetPkg),
                    stringId: 202u);

                var targetCellBytes = RawBinaryFixtureHelpers.SerializeSingleRecord(
                    new Cell(cellKey, SkyrimRelease.SkyrimSE) { EditorID = "LocTestCell", Flags = Cell.Flag.IsInteriorCell },
                    GameRelease.SkyrimSE,
                    targetPkg);
                var targetDelNormalBytes = RawBinaryFixtureHelpers.SerializeSingleRecord(
                    new PlacedObject(normalUdrKey, SkyrimRelease.SkyrimSE) { IsDeleted = true },
                    GameRelease.SkyrimSE,
                    targetPkg);
                var targetDelMapMarkerBytes = RawBinaryFixtureHelpers.SerializeSingleRecord(
                    new PlacedObject(mapMarkerUdrKey, SkyrimRelease.SkyrimSE) { IsDeleted = true },
                    GameRelease.SkyrimSE,
                    targetPkg);

                var targetCellTempGrup = RawBinaryFixtureHelpers.BuildGrup(9, 0x0100_0900u, targetDelNormalBytes, targetDelMapMarkerBytes);
                var targetCellChildrenGrup = RawBinaryFixtureHelpers.BuildGrup(6, 0x0100_0900u, targetCellTempGrup);
                var targetCellSubBlock = RawBinaryFixtureHelpers.BuildGrup(3, 0u, targetCellBytes, targetCellChildrenGrup);
                var targetCellBlock = RawBinaryFixtureHelpers.BuildGrup(2, 0u, targetCellSubBlock);
                var targetCellTop = RawBinaryFixtureHelpers.BuildTopLevelGrup("CELL", targetCellBlock);
                var targetWeapTop = RawBinaryFixtureHelpers.BuildTopLevelGrup("WEAP", targetItmWeap, targetGermanWeap);
                var targetTes4 = RawBinaryFixtureHelpers.BuildTes4(
                    flags: RawBinaryFixtureHelpers.LocalizedFlag,
                    headerVersion: RawBinaryFixtureHelpers.SkyrimSeHeaderVersion,
                    formVersion: RawBinaryFixtureHelpers.SkyrimSeFormVersion,
                    numRecords: 11u,
                    masters: [SkyrimEsm.FileName, locMasterName],
                    incc: 1u);
                var targetBytes = RawBinaryFixtureHelpers.Combine(targetTes4, targetWeapTop, targetCellTop);

                // Master strings packed inside SseLocMaster.bsa (Skyrim SE BSA v105)
                var masterEnStrings = SyntheticArchiveAndStringsBuilder.BuildStringsTable(
                    [(101u, "Ancient Blade"), (102u, "Silver Edge"), (103u, "Whiterun Watch")],
                    StringsSource.Normal);
                var masterDeStrings = SyntheticArchiveAndStringsBuilder.BuildStringsTable(
                    [(101u, "Alte Klinge"), (102u, "Silberklinge"), (103u, "Weisslauf Wacht")],
                    StringsSource.Normal);
                var emptyDl = SyntheticArchiveAndStringsBuilder.BuildStringsTable([], StringsSource.DL);
                var emptyIl = SyntheticArchiveAndStringsBuilder.BuildStringsTable([], StringsSource.IL);

                var bsaBytes = SyntheticArchiveAndStringsBuilder.BuildSkyrimSeBsa(
                [
                    (SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("SseLocMaster", "English", StringsSource.Normal), masterEnStrings),
                    (SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("SseLocMaster", "English", StringsSource.DL), emptyDl),
                    (SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("SseLocMaster", "English", StringsSource.IL), emptyIl),
                    (SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("SseLocMaster", "German", StringsSource.Normal), masterDeStrings),
                    (SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("SseLocMaster", "German", StringsSource.DL), emptyDl),
                    (SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("SseLocMaster", "German", StringsSource.IL), emptyIl)
                ]);

                // Target strings placed loose in Data/Strings/
                var targetEnStrings = SyntheticArchiveAndStringsBuilder.BuildStringsTable(
                    [(201u, "Ancient Blade"), (202u, "Silver Edge")],
                    StringsSource.Normal);
                var targetDeStrings = SyntheticArchiveAndStringsBuilder.BuildStringsTable(
                    [(201u, "Alte Klinge"), (202u, "Silberschwert Neu")], // 202 differs in German!
                    StringsSource.Normal);

                return
                [
                    new MaterializedFixtureFile(SkyrimEsm.FileName, RawBinaryFixtureHelpers.SerializeSkyrimMod(baseSkyrim)),
                    new MaterializedFixtureFile(locMasterName, locMasterBytes),
                    new MaterializedFixtureFile(locMasterBsa, bsaBytes),
                    new MaterializedFixtureFile(targetName, targetBytes),
                    new MaterializedFixtureFile(SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("SseLocTarget", "English", StringsSource.Normal), targetEnStrings),
                    new MaterializedFixtureFile(SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("SseLocTarget", "English", StringsSource.DL), emptyDl),
                    new MaterializedFixtureFile(SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("SseLocTarget", "English", StringsSource.IL), emptyIl),
                    new MaterializedFixtureFile(SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("SseLocTarget", "German", StringsSource.Normal), targetDeStrings),
                    new MaterializedFixtureFile(SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("SseLocTarget", "German", StringsSource.DL), emptyDl),
                    new MaterializedFixtureFile(SyntheticArchiveAndStringsBuilder.GetStringsRelativePath("SseLocTarget", "German", StringsSource.IL), emptyIl)
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 10. unknown-subrecord-and-corruption
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildUnknownSubrecordAndCorruption()
    {
        const string targetName = "SseUnknownAndCorruptBody.esp";
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "unknown-subrecord-and-corruption",
            TargetGame = TargetGame.SkyrimSE,
            Description = "Unknown subrecord (never ITM, preserved verbatim + warning) and isolated malformed record body (preserved verbatim + RecordParseSkipped warning) alongside a normal ITM.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [SkyrimEsm.FileName],
            LoadOrderPluginFileNames = [SkyrimEsm.FileName, targetName],
            ExpectedDeliberateDivergences =
            [
                new FixtureDeliberateDivergence(
                    FixtureDeliberateDivergenceReason.UnknownSubrecordPreserved,
                    "WEAP 0x000802 carries an unknown QXYZ subrecord; AutoQACNative demotes it from ITM and preserves its bytes verbatim with UnknownSubrecordPreserved warning.",
                    "WEAP [00000802]",
                    "Skyrim.esm:000802"),
                new FixtureDeliberateDivergence(
                    FixtureDeliberateDivergenceReason.MalformedRecordBodyRecovered,
                    "MISC 0x000803 has a truncated inner subrecord body; AutoQACNative recovers cleanly by preserving the record verbatim with RecordParseSkipped warning.",
                    "MISC [00000803]",
                    "Skyrim.esm:000803")
            ],
            BuildFiles = () =>
            {
                var normalItmKey = new FormKey(SkyrimEsm, 0x000801);
                var unknownSubKey = new FormKey(SkyrimEsm, 0x000802);
                var corruptBodyKey = new FormKey(SkyrimEsm, 0x000803);

                var master = CreateBaseSkyrimMod();
                master.Weapons.Add(new Weapon(normalItmKey, SkyrimRelease.SkyrimSE) { EditorID = "CleanableItmSword" });
                master.Weapons.Add(new Weapon(unknownSubKey, SkyrimRelease.SkyrimSE) { EditorID = "UnknownSubSword" });
                master.MiscItems.Add(new MiscItem(corruptBodyKey, SkyrimRelease.SkyrimSE) { EditorID = "CorruptBodyMisc", Value = 10 });

                var target = CreateTargetMod(targetKey, SkyrimEsm);
                target.Weapons.Add(new Weapon(normalItmKey, SkyrimRelease.SkyrimSE) { EditorID = "CleanableItmSword" });
                target.Weapons.Add(new Weapon(unknownSubKey, SkyrimRelease.SkyrimSE) { EditorID = "UnknownSubSword" });
                target.MiscItems.Add(new MiscItem(corruptBodyKey, SkyrimRelease.SkyrimSE) { EditorID = "CorruptBodyMisc", Value = 10 });

                var targetBytes = RawBinaryFixtureHelpers.SerializeSkyrimMod(target);
                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes,
                    GameRelease.SkyrimSE,
                    targetKey,
                    unknownSubKey,
                    "WEAP",
                    raw => RawBinaryFixtureHelpers.AppendSubrecord(raw, "QXYZ", [0xDE, 0xAD, 0xBE, 0xEF]));

                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes,
                    GameRelease.SkyrimSE,
                    targetKey,
                    corruptBodyKey,
                    "MISC",
                    raw => RawBinaryFixtureHelpers.CorruptIsolatedRecordBody(raw, "DATA"));

                return
                [
                    new MaterializedFixtureFile(SkyrimEsm.FileName, RawBinaryFixtureHelpers.SerializeSkyrimMod(master)),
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
        const string targetName = "SseStructuralCorruption.esp";

        return new SyntheticFixtureDefinition
        {
            FixtureId = "structural-corruption-abort",
            TargetGame = TargetGame.SkyrimSE,
            Description = "Structural GRUP framing corruption (declared GRUP size exceeds EOF) exercising fail-closed abort without modifying disk bytes.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [SkyrimEsm.FileName],
            LoadOrderPluginFileNames = [SkyrimEsm.FileName, targetName],
            ExpectAutoQacAbort = true,
            ExpectedDeliberateDivergences =
            [
                new FixtureDeliberateDivergence(
                    FixtureDeliberateDivergenceReason.StructuralCorruptionFailClosed,
                    "Target plugin has a truncated top-level GRUP header whose declared length exceeds EOF; AutoQACNative must fail closed and leave bytes untouched.")
            ],
            BuildFiles = () =>
            {
                var master = CreateBaseSkyrimMod();
                var tes4 = RawBinaryFixtureHelpers.BuildTes4(
                    flags: 0u,
                    headerVersion: RawBinaryFixtureHelpers.SkyrimSeHeaderVersion,
                    formVersion: RawBinaryFixtureHelpers.SkyrimSeFormVersion,
                    numRecords: 1u,
                    masters: [SkyrimEsm.FileName]);

                // Valid-looking GRUP header claiming 4096 bytes, truncated immediately after header!
                var truncatedGrup = new byte[24];
                System.Text.Encoding.ASCII.GetBytes("GRUP", truncatedGrup.AsSpan(0, 4));
                BinaryPrimitives.WriteUInt32LittleEndian(truncatedGrup.AsSpan(4, 4), 4096u);
                System.Text.Encoding.ASCII.GetBytes("WEAP", truncatedGrup.AsSpan(8, 4));

                return
                [
                    new MaterializedFixtureFile(SkyrimEsm.FileName, RawBinaryFixtureHelpers.SerializeSkyrimMod(master)),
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
        const string chainMasterName = "SseQueueMaster.esm";
        const string dependentName = "SseQueueDependent.esp";
        var chainMasterKey = ModKey.FromNameAndExtension(chainMasterName);
        var dependentKey = ModKey.FromNameAndExtension(dependentName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "chained-queue-propagation",
            TargetGame = TargetGame.SkyrimSE,
            Description = "Single Cleaning Queue run [Dependent.esp, Master.esm] where cleaning Master.esm (UDR -> ITM cascade) propagates so Dependent.esp cleanly removes its own ITMs.",
            TargetPluginFileName = dependentName,
            QueuePlugins = [dependentName, chainMasterName],
            MasterPluginFileNames = [SkyrimEsm.FileName, chainMasterName],
            LoadOrderPluginFileNames = [SkyrimEsm.FileName, chainMasterName, dependentName],
            BuildFiles = () =>
            {
                var staticKey = new FormKey(SkyrimEsm, 0x000801);
                var cellKey = new FormKey(SkyrimEsm, 0x000900);
                var refKey = new FormKey(SkyrimEsm, 0x000901);

                // Base Skyrim.esm defines CELL + PlacedObject already matching post-UDR disabled state
                var baseMod = CreateBaseSkyrimMod();
                baseMod.Statics.AddNew(staticKey).EditorID = "QueuePropStatic";
                var baseCell = new Cell(cellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "QueuePropCell",
                    Flags = Cell.Flag.IsInteriorCell
                };
                var baseRef = new PlacedObject(refKey, SkyrimRelease.SkyrimSE)
                {
                    MajorRecordFlagsRaw = unchecked((int)RawBinaryFixtureHelpers.InitiallyDisabledFlag),
                    Placement = new Placement
                    {
                        Position = new P3Float(10f, 20f, UdrConstants.DefaultTemporaryUdrZ),
                        Rotation = new P3Float(0f, 0f, 0f)
                    },
                    EnableParent = new EnableParent
                    {
                        Reference = new FormLink<IPlacedGetter>(PlayerRefKey),
                        Flags = EnableParent.Flag.SetEnableStateToOppositeOfParent
                    }
                };
                baseRef.Base.FormKey = staticKey;
                baseCell.Temporary.Add(baseRef);
                AddInteriorCell(baseMod, baseCell);

                // ChainMaster.esm deletes refKey (UDR Pass 1 -> ITM Pass 2 -> CELL ITM Pass 3!) + keeps 1 new MISC
                var chainMaster = CreateTargetMod(chainMasterKey, SkyrimEsm);
                chainMaster.ModHeader.Flags |= SkyrimModHeader.HeaderFlag.Master;
                var masterCell = new Cell(cellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "QueuePropCell",
                    Flags = Cell.Flag.IsInteriorCell
                };
                masterCell.Temporary.Add(new PlacedObject(refKey, SkyrimRelease.SkyrimSE) { IsDeleted = true });
                AddInteriorCell(chainMaster, masterCell);
                chainMaster.MiscItems.Add(new MiscItem(new FormKey(chainMasterKey, 0x000810), SkyrimRelease.SkyrimSE)
                {
                    EditorID = "QueueMasterKeptMisc"
                });

                // Dependent.esp overrides CELL + refKey identical to baseMod!
                // Against stale pre-clean ChainMaster.esm, Dependent.esp's refKey would be a reverting override (0 ITMs).
                // Once ChainMaster.esm is cleaned first and propagated, Dependent.esp removes BOTH refKey and CELL!
                var dependent = CreateTargetMod(dependentKey, SkyrimEsm, chainMasterKey);
                var depCell = new Cell(cellKey, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "QueuePropCell",
                    Flags = Cell.Flag.IsInteriorCell
                };
                var depRef = new PlacedObject(refKey, SkyrimRelease.SkyrimSE)
                {
                    MajorRecordFlagsRaw = unchecked((int)RawBinaryFixtureHelpers.InitiallyDisabledFlag),
                    Placement = new Placement
                    {
                        Position = new P3Float(10f, 20f, UdrConstants.DefaultTemporaryUdrZ),
                        Rotation = new P3Float(0f, 0f, 0f)
                    },
                    EnableParent = new EnableParent
                    {
                        Reference = new FormLink<IPlacedGetter>(PlayerRefKey),
                        Flags = EnableParent.Flag.SetEnableStateToOppositeOfParent
                    }
                };
                depRef.Base.FormKey = staticKey;
                depCell.Temporary.Add(depRef);
                AddInteriorCell(dependent, depCell);
                dependent.MiscItems.Add(new MiscItem(new FormKey(dependentKey, 0x000820), SkyrimRelease.SkyrimSE)
                {
                    EditorID = "QueueDependentKeptMisc"
                });

                return
                [
                    new MaterializedFixtureFile(SkyrimEsm.FileName, RawBinaryFixtureHelpers.SerializeSkyrimMod(baseMod)),
                    new MaterializedFixtureFile(chainMasterName, RawBinaryFixtureHelpers.SerializeSkyrimMod(chainMaster, explicitMasterOrder: [SkyrimEsm])),
                    new MaterializedFixtureFile(dependentName, RawBinaryFixtureHelpers.SerializeSkyrimMod(dependent, explicitMasterOrder: [SkyrimEsm, chainMasterKey]))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 13. sse-dial-info-pnam (Skyrim SE-specific)
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildSseDialInfoPnam()
    {
        const string targetName = "SseDialInfoPnam.esp";
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "sse-dial-info-pnam",
            TargetGame = TargetGame.SkyrimSE,
            Description = "Skyrim SE DIAL->INFO PNAM chain: removes ITM INFO while preserving untouched modified/benign-PNAM INFO bytes verbatim vs xEdit FillPNAM/sort.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [SkyrimEsm.FileName],
            LoadOrderPluginFileNames = [SkyrimEsm.FileName, targetName],
            BuildFiles = () =>
            {
                var dialKey = new FormKey(SkyrimEsm, 0x000850);
                var info1Key = new FormKey(SkyrimEsm, 0x000851);
                var info2Key = new FormKey(SkyrimEsm, 0x000852);
                var info3Key = new FormKey(SkyrimEsm, 0x000853);

                var master = CreateBaseSkyrimMod();
                var masterDial = new DialogTopic(dialKey, SkyrimRelease.SkyrimSE) { EditorID = "PnamTestTopic" };
                masterDial.Responses.Add(new DialogResponses(info1Key, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "PnamInfo1",
                    PreviousDialog = new FormLinkNullable<IDialogResponsesGetter>(FormKey.Null),
                    FavorLevel = FavorLevel.None
                });
                masterDial.Responses.Add(new DialogResponses(info2Key, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "PnamInfo2",
                    PreviousDialog = new FormLinkNullable<IDialogResponsesGetter>(info1Key),
                    FavorLevel = FavorLevel.None
                });
                masterDial.Responses.Add(new DialogResponses(info3Key, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "PnamInfo3",
                    PreviousDialog = new FormLinkNullable<IDialogResponsesGetter>(info2Key),
                    FavorLevel = FavorLevel.None
                });
                master.DialogTopics.Add(masterDial);

                var target = CreateTargetMod(targetKey, SkyrimEsm);
                var targetDial = new DialogTopic(dialKey, SkyrimRelease.SkyrimSE) { EditorID = "PnamTestTopic" };
                // INFO 1: identical (explicit PNAM=00000000 head of topic) -> ITM removed!
                targetDial.Responses.Add(new DialogResponses(info1Key, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "PnamInfo1",
                    PreviousDialog = new FormLinkNullable<IDialogResponsesGetter>(FormKey.Null),
                    FavorLevel = FavorLevel.None
                });
                // INFO 2: differs ONLY in PNAM (cpBenign -> preserved non-ITM on INFO!)
                targetDial.Responses.Add(new DialogResponses(info2Key, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "PnamInfo2",
                    PreviousDialog = new FormLinkNullable<IDialogResponsesGetter>(FormKey.Null),
                    FavorLevel = FavorLevel.None
                });
                // INFO 3: modified Prompt with original PNAM preserved verbatim
                targetDial.Responses.Add(new DialogResponses(info3Key, SkyrimRelease.SkyrimSE)
                {
                    EditorID = "PnamInfo3",
                    PreviousDialog = new FormLinkNullable<IDialogResponsesGetter>(info2Key),
                    FavorLevel = FavorLevel.None,
                    Prompt = "Updated Prompt"
                });
                target.DialogTopics.Add(targetDial);

                return
                [
                    new MaterializedFixtureFile(SkyrimEsm.FileName, RawBinaryFixtureHelpers.SerializeSkyrimMod(master)),
                    new MaterializedFixtureFile(targetName, RawBinaryFixtureHelpers.SerializeSkyrimMod(target))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 14. sse-wrld-rnam-and-legacy-subrecords (Skyrim SE-specific)
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildSseWrldRnamAndLegacySubrecords()
    {
        const string targetName = "SseWrldRnamLegacy.esp";
        var targetKey = ModKey.FromNameAndExtension(targetName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "sse-wrld-rnam-and-legacy-subrecords",
            TargetGame = TargetGame.SkyrimSE,
            Description = "Skyrim SE WRLD\\RNAM Large References ignore + untouched preservation of legacy RACE BODT and REFR XPTL subrecords.",
            TargetPluginFileName = targetName,
            QueuePlugins = [targetName],
            MasterPluginFileNames = [SkyrimEsm.FileName],
            LoadOrderPluginFileNames = [SkyrimEsm.FileName, targetName],
            BuildFiles = () =>
            {
                var staticKey = new FormKey(SkyrimEsm, 0x000801);
                var weapItmKey = new FormKey(SkyrimEsm, 0x000802);
                var wrldItmKey = new FormKey(SkyrimEsm, 0x000810);
                var raceKey = new FormKey(SkyrimEsm, 0x000820);
                var cellKey = new FormKey(SkyrimEsm, 0x000830);
                var refrKey = new FormKey(SkyrimEsm, 0x000831);

                var master = CreateBaseSkyrimMod();
                master.Statics.AddNew(staticKey).EditorID = "LegacyStatic";
                master.Weapons.Add(new Weapon(weapItmKey, SkyrimRelease.SkyrimSE) { EditorID = "LegacyItmWeap" });

                var masterWrld = new Worldspace(wrldItmKey, SkyrimRelease.SkyrimSE) { EditorID = "RnamIgnoreWorld" };
                masterWrld.LargeReferences.Add(new WorldspaceGridReference
                {
                    GridPosition = new P2Int16(0, 0),
                    References = [new WorldspaceReference { Reference = new FormLink<IPlacedObjectGetter>(refrKey), Position = new P2Int16(0, 0) }]
                });
                master.Worldspaces.Add(masterWrld);

                master.Races.Add(CreateCompleteSkyrimRace(raceKey, "LegacyBodtRace", name: null));

                var masterCell = new Cell(cellKey, SkyrimRelease.SkyrimSE) { EditorID = "LegacyXptlCell", Flags = Cell.Flag.IsInteriorCell };
                var masterRef = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(1f, 2f, 3f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                masterRef.Base.FormKey = staticKey;
                masterCell.Temporary.Add(masterRef);
                AddInteriorCell(master, masterCell);

                // Target
                var target = CreateTargetMod(targetKey, SkyrimEsm);
                target.Weapons.Add(new Weapon(weapItmKey, SkyrimRelease.SkyrimSE) { EditorID = "LegacyItmWeap" }); // ITM!
                // WRLD differing ONLY in RNAM -> ITM (RNAM is cpIgnore)!
                target.Worldspaces.Add(new Worldspace(wrldItmKey, SkyrimRelease.SkyrimSE) { EditorID = "RnamIgnoreWorld" });
                // Modified RACE (will get legacy BODT subrecord injected in the exact wbBODTBOD2 schema slot before DATA)
                target.Races.Add(CreateCompleteSkyrimRace(raceKey, "LegacyBodtRace", name: "Modified Legacy Race"));
                // Modified REFR with Lock (XLOC) + legacy XPTL subrecord injected verbatim so live SSEEdit removes XPTL
                var targetCell = new Cell(cellKey, SkyrimRelease.SkyrimSE) { EditorID = "LegacyXptlCell", Flags = Cell.Flag.IsInteriorCell };
                var targetRef = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
                {
                    Scale = 1.5f,
                    Lock = new LockData { Level = LockLevel.Novice },
                    Placement = new Placement { Position = new P3Float(1f, 2f, 3f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                targetRef.Base.FormKey = staticKey;
                targetCell.Temporary.Add(targetRef);
                AddInteriorCell(target, targetCell);

                var targetBytes = RawBinaryFixtureHelpers.SerializeSkyrimMod(target);
                // Insert legacy 12-byte BODT on RACE right before DATA (exact wbBODTBOD2 schema position, replacing any BOD2)
                byte[] legacyBodt = [0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes, GameRelease.SkyrimSE, targetKey, raceKey, "RACE",
                    raw => RawBinaryFixtureHelpers.ReplaceSubrecords(raw, subs =>
                    {
                        var result = new List<(string Signature, byte[] RawBytes)>();
                        var inserted = false;
                        foreach (var sub in subs)
                        {
                            if (sub.Signature == "BOD2" || sub.Signature == "BODT")
                            {
                                continue;
                            }

                            if (!inserted && sub.Signature == "DATA")
                            {
                                result.Add(("BODT", RawBinaryFixtureHelpers.BuildSubrecord("BODT", legacyBodt)));
                                inserted = true;
                            }

                            result.Add(sub);
                        }

                        if (!inserted)
                        {
                            result.Add(("BODT", RawBinaryFixtureHelpers.BuildSubrecord("BODT", legacyBodt)));
                        }

                        return result;
                    }));

                // Append legacy 36-byte XPTL (Room Portal) on REFR
                var legacyXptl = new byte[36];
                BinaryPrimitives.WriteSingleLittleEndian(legacyXptl.AsSpan(0, 4), 100f);
                BinaryPrimitives.WriteSingleLittleEndian(legacyXptl.AsSpan(4, 4), 200f);
                targetBytes = RawBinaryFixtureHelpers.TransformSingleRecordInPlugin(
                    targetBytes, GameRelease.SkyrimSE, targetKey, refrKey, "REFR",
                    raw => RawBinaryFixtureHelpers.AppendSubrecord(raw, "XPTL", legacyXptl));

                return
                [
                    new MaterializedFixtureFile(SkyrimEsm.FileName, RawBinaryFixtureHelpers.SerializeSkyrimMod(master)),
                    new MaterializedFixtureFile(targetName, targetBytes)
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // 15. sse-onam-esm-vs-esp (Skyrim SE-specific)
    // -------------------------------------------------------------------------
    private static SyntheticFixtureDefinition BuildSseOnamEsmVsEsp()
    {
        const string esmName = "SseOnamMaster.esm";
        const string eslName = "SseOnamLight.esl";
        const string espName = "SseOnamPlugin.esp";
        var esmKey = ModKey.FromNameAndExtension(esmName);
        var eslKey = ModKey.FromNameAndExtension(eslName);
        var espKey = ModKey.FromNameAndExtension(espName);

        return new SyntheticFixtureDefinition
        {
            FixtureId = "sse-onam-esm-vs-esp",
            TargetGame = TargetGame.SkyrimSE,
            Description = "Skyrim SE OnamPolicy.EsmAndEslOnly: emits canonical ONAM on .esm/.esl while stripping stale ONAM from plain .esp.",
            TargetPluginFileName = espName,
            QueuePlugins = [esmName, eslName, espName],
            MasterPluginFileNames = [SkyrimEsm.FileName],
            LoadOrderPluginFileNames = [SkyrimEsm.FileName, esmName, eslName, espName],
            BuildFiles = () =>
            {
                var staticKey = new FormKey(SkyrimEsm, 0x000801);
                var itmWeapKey = new FormKey(SkyrimEsm, 0x000802);
                var cellKey = new FormKey(SkyrimEsm, 0x000900);
                var refrKey = new FormKey(SkyrimEsm, 0x000901);

                var master = CreateBaseSkyrimMod();
                master.Statics.AddNew(staticKey).EditorID = "OnamStatic";
                master.Weapons.Add(new Weapon(itmWeapKey, SkyrimRelease.SkyrimSE) { EditorID = "OnamItmWeap" });
                var masterCell = new Cell(cellKey, SkyrimRelease.SkyrimSE) { EditorID = "OnamCell", Flags = Cell.Flag.IsInteriorCell };
                var masterRef = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
                {
                    Placement = new Placement { Position = new P3Float(1f, 2f, 3f), Rotation = new P3Float(0f, 0f, 0f) }
                };
                masterRef.Base.FormKey = staticKey;
                masterCell.Temporary.Add(masterRef);
                AddInteriorCell(master, masterCell);

                byte[] BuildOnamCandidate(ModKey key, SkyrimModHeader.HeaderFlag flags, bool seedStaleOnam)
                {
                    var mod = CreateTargetMod(key, SkyrimEsm);
                    mod.ModHeader.Flags |= flags;
                    mod.Weapons.Add(new Weapon(itmWeapKey, SkyrimRelease.SkyrimSE) { EditorID = "OnamItmWeap" }); // ITM triggers save!
                    var cell = new Cell(cellKey, SkyrimRelease.SkyrimSE) { EditorID = "OnamCell", Flags = Cell.Flag.IsInteriorCell };
                    var overriddenRef = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
                    {
                        Scale = 1.75f,
                        Placement = new Placement { Position = new P3Float(1f, 2f, 3f), Rotation = new P3Float(0f, 0f, 0f) }
                    };
                    overriddenRef.Base.FormKey = staticKey;
                    cell.Temporary.Add(overriddenRef);
                    AddInteriorCell(mod, cell);

                    var bytes = RawBinaryFixtureHelpers.SerializeSkyrimMod(mod);
                    if (seedStaleOnam)
                    {
                        bytes = RawBinaryFixtureHelpers.TransformTes4InPlugin(
                            bytes,
                            tes4 => RawBinaryFixtureHelpers.AppendSubrecord(tes4, "ONAM", BitConverter.GetBytes(refrKey.ID)));
                    }

                    return bytes;
                }

                return
                [
                    new MaterializedFixtureFile(SkyrimEsm.FileName, RawBinaryFixtureHelpers.SerializeSkyrimMod(master)),
                    new MaterializedFixtureFile(esmName, BuildOnamCandidate(esmKey, SkyrimModHeader.HeaderFlag.Master, seedStaleOnam: false)),
                    new MaterializedFixtureFile(eslName, BuildOnamCandidate(eslKey, SkyrimModHeader.HeaderFlag.Master | SkyrimModHeader.HeaderFlag.Small, seedStaleOnam: false)),
                    new MaterializedFixtureFile(espName, BuildOnamCandidate(espKey, 0, seedStaleOnam: true))
                ];
            }
        };
    }

    // -------------------------------------------------------------------------
    // Shared Skyrim SE Builder Helpers
    // -------------------------------------------------------------------------
    private static SkyrimMod CreateBaseSkyrimMod()
    {
        var mod = new SkyrimMod(SkyrimEsm, SkyrimRelease.SkyrimSE);
        mod.ModHeader.Flags |= SkyrimModHeader.HeaderFlag.Master;
        mod.ModHeader.Stats.Version = RawBinaryFixtureHelpers.SkyrimSeHeaderVersion;
        // Define Player [NPC_:00000007] in base Skyrim.esm (xEdit synthesizes PlayerRef [PLYR:00000014]
        // automatically in SkyrimSE.exe; placing an ACHR at 0x000014 here conflicts with xEdit's PLYR).
        var playerNpcKey = new FormKey(SkyrimEsm, 0x000007);
        mod.Npcs.AddNew(playerNpcKey).EditorID = "Player";
        return mod;
    }

    private static SkyrimMod CreateTargetMod(ModKey key, params ModKey[] masters)
    {
        var mod = new SkyrimMod(key, SkyrimRelease.SkyrimSE);
        mod.ModHeader.Stats.Version = RawBinaryFixtureHelpers.SkyrimSeHeaderVersion;
        foreach (var master in masters)
        {
            mod.ModHeader.MasterReferences.Add(new MasterReference { Master = master });
        }

        return mod;
    }

    private static void AddInteriorCell(SkyrimMod mod, Cell cell)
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

    private static void AddWorldspaceWithExteriorCell(SkyrimMod mod, FormKey wrldKey, string editorId, Cell extCell)
    {
        var wrld = new Worldspace(wrldKey, SkyrimRelease.SkyrimSE) { EditorID = editorId };
        var subBlock = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
        subBlock.Items.Add(extCell);
        var block = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
        block.Items.Add(subBlock);
        wrld.SubCells.Add(block);
        mod.Worldspaces.Add(wrld);
    }

    private static Race CreateCompleteSkyrimRace(FormKey raceKey, string editorId, string? name)
    {
        var race = new Race(raceKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = editorId,
            SkeletalModel = new GenderedItem<SimpleModel?>(new SimpleModel(), new SimpleModel()),
            BodyPartData = new FormLinkNullable<IBodyPartDataGetter>(new FormKey(SkyrimEsm, 0x00001D)),
            EquipmentFlags = (EquipTypeFlag)0
        };
        race.MovementTypeNames.AddRange(["BLDO", "RUN1", "SNEK", "SWIM", "WALK"]);
        if (name is not null)
        {
            race.Name = name;
        }

        return race;
    }

    private static Worldspace CreateCompleteSkyrimWorldspace(FormKey wrldKey, string editorId)
    {
        return new Worldspace(wrldKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = editorId,
            Climate = new FormLinkNullable<IClimateGetter>(new FormKey(SkyrimEsm, 0x00015F)),
            Water = new FormLinkNullable<IWaterGetter>(new FormKey(SkyrimEsm, 0x000018)),
            LodWater = new FormLinkNullable<IWaterGetter>(new FormKey(SkyrimEsm, 0x000018)),
            LodWaterHeight = 0f,
            LandDefaults = new WorldspaceLandDefaults { DefaultLandHeight = 0f, DefaultWaterHeight = 0f },
            MapData = new WorldspaceMap(),
            DistantLodMultiplier = 1f
        };
    }

    private static void AddWorldspaceWithTwoExteriorCells(SkyrimMod mod, FormKey wrldKey, string editorId, Cell cell1, Cell cell2)
    {
        var wrld = CreateCompleteSkyrimWorldspace(wrldKey, editorId);
        var subBlock = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
        subBlock.Items.Add(cell1);
        subBlock.Items.Add(cell2);
        var block = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
        block.Items.Add(subBlock);
        wrld.SubCells.Add(block);
        mod.Worldspaces.Add(wrld);
    }

    private static NavigationMesh CreateSimpleSkyrimNavmesh(FormKey navmKey, FormKey cellKey, string editorId, bool includeEdgeLink = false)
    {
        var data = new NavigationMeshData
        {
            NavmeshVersion = 12,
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
            NavmeshGridDivisor = 1,
            MaxDistanceX = 100f,
            MaxDistanceY = 100f,
            Min = new P3Float(0f, 0f, 0f),
            Max = new P3Float(100f, 100f, 0f),
            NavmeshGrid = new byte[4]
        };

        if (includeEdgeLink)
        {
            data.EdgeLinks.Add(new EdgeLink
            {
                Mesh = new FormLink<INavigationMeshGetter>(navmKey),
                TriangleIndex = 0
            });
        }

        return new NavigationMesh(navmKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = editorId,
            Data = data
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
