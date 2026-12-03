using System.Buffers.Binary;
using System.Drawing;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Games.Fallout4.SemanticRules;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Noggog;
using Shouldly;
using Xunit;

namespace AutoQACNative.Games.Fallout4.Tests.SemanticRules;

public sealed class Fallout4FloatColorAndUnusedRulesTests
{
    private static readonly ModKey MasterMod = ModKey.FromNameAndExtension("Fallout4.esm");
    private static readonly ModKey TargetMod = ModKey.FromNameAndExtension("Patch.esp");

    private static ISemanticRuleRegistry BuildRegistry()
    {
        var builder = new SemanticRuleRegistryBuilder();
        Fallout4FloatColorAndUnusedRules.Register(builder);
        return builder.Build();
    }

    private static CompiledSemanticItmComparator CreateComparator()
        => new(BuildRegistry());

    private static SemanticItmEvaluationResult Compare(
        IFallout4MajorRecordGetter master,
        IFallout4MajorRecordGetter target,
        CompiledSemanticItmComparator? comparator = null)
    {
        comparator ??= CreateComparator();
        return comparator.Evaluate(
            new SemanticChainEntry(target, TargetMod),
            [new SemanticChainEntry(master, MasterMod)]);
    }

    private static FormKey MasterForm(uint id) => new(MasterMod, id);

    // -------------------------------------------------------------------------
    // 1. Registry Integrity & Exhaustive Inventory Audits
    // -------------------------------------------------------------------------

    [Fact]
    public void Register_BuildsCleanlyWithZeroConflicts()
    {
        var registry = BuildRegistry();
        registry.ShouldNotBeNull();
    }

    [Fact]
    public void Register_CoversAll7RawRadianP3FloatAngles_AndAll17PreDegreedAngles()
    {
        var registry = BuildRegistry();

        (Type GetterType, string PropertyName)[] expectedScaledDataRotations =
        [
            (typeof(IAPlacedTrapGetter), nameof(IAPlacedTrapGetter.Rotation)),
            (typeof(IPlacedNpcGetter), nameof(IPlacedNpcGetter.Rotation)),
            (typeof(IPlacedObjectGetter), nameof(IPlacedObjectGetter.Rotation)),
        ];

        foreach (var (type, prop) in expectedScaledDataRotations)
        {
            var floatRule = registry.GetPropertyRule(type, prop).FloatRule;
            floatRule.Kind.ShouldBe(SemanticFloatRuleKind.Scaled, $"{type.Name}.{prop} must match xEdit 4.1.5s ScaledFloat (AfterClone bug)");
            floatRule.Digits.ShouldBe(4);
        }

        (Type GetterType, string PropertyName)[] expectedRawRadianAngles =
        [
            (typeof(ITransformGetter), nameof(ITransformGetter.Rotation)),
            (typeof(ITeleportDestinationGetter), nameof(ITeleportDestinationGetter.Rotation)),
            (typeof(IRagdollDataGetter), nameof(IRagdollDataGetter.Rotation)),
            (typeof(IStaticPlacementGetter), nameof(IStaticPlacementGetter.Rotation)),
        ];

        expectedRawRadianAngles.Length.ShouldBe(4);
        foreach (var (type, prop) in expectedRawRadianAngles)
        {
            registry.GetPropertyRule(type, prop).FloatRule.Kind
                .ShouldBe(SemanticFloatRuleKind.FloatAngle, $"{type.Name}.{prop} must be FloatAngle");
        }

        // Verify inherited trap interface applies to concrete trap getter interfaces (PARW/PBAR/PBEA/PCON/PFLA/PGRE/PHZD/PMIS).
        registry.GetPropertyRule(typeof(IPlacedArrowGetter), nameof(IPlacedArrowGetter.Rotation)).FloatRule.Kind
            .ShouldBe(SemanticFloatRuleKind.Scaled);
        registry.GetPropertyRule(typeof(IPlacedHazardGetter), nameof(IPlacedHazardGetter.Rotation)).FloatRule.Kind
            .ShouldBe(SemanticFloatRuleKind.Scaled);
        registry.GetPropertyRule(typeof(IPlacedMissileGetter), nameof(IPlacedMissileGetter.Rotation)).FloatRule.Kind
            .ShouldBe(SemanticFloatRuleKind.Scaled);

        (Type GetterType, string PropertyName)[] expectedPreDegreedAngles =
        [
            (typeof(IFurnitureMarkerParametersGetter), nameof(IFurnitureMarkerParametersGetter.RotationZ)),
            (typeof(IBodyPartGetter), nameof(IBodyPartGetter.GoreEffectsLocalRotateX)),
            (typeof(IBodyPartGetter), nameof(IBodyPartGetter.GoreEffectsLocalRotateY)),
            (typeof(IMovementTypeGetter), nameof(IMovementTypeGetter.PitchStanding)),
            (typeof(IMovementTypeGetter), nameof(IMovementTypeGetter.PitchWalk)),
            (typeof(IMovementTypeGetter), nameof(IMovementTypeGetter.PitchRun)),
            (typeof(IMovementTypeGetter), nameof(IMovementTypeGetter.PitchSprint)),
            (typeof(IMovementTypeGetter), nameof(IMovementTypeGetter.RollStanding)),
            (typeof(IMovementTypeGetter), nameof(IMovementTypeGetter.RollWalk)),
            (typeof(IMovementTypeGetter), nameof(IMovementTypeGetter.RollRun)),
            (typeof(IMovementTypeGetter), nameof(IMovementTypeGetter.RollSprint)),
            (typeof(IMovementTypeGetter), nameof(IMovementTypeGetter.YawStanding)),
            (typeof(IMovementTypeGetter), nameof(IMovementTypeGetter.YawWalk)),
            (typeof(IMovementTypeGetter), nameof(IMovementTypeGetter.YawRun)),
            (typeof(IMovementTypeGetter), nameof(IMovementTypeGetter.YawSprint)),
            (typeof(IMovementRotationDataGetter), nameof(IMovementRotationDataGetter.Walk)),
            (typeof(IMovementRotationDataGetter), nameof(IMovementRotationDataGetter.Run)),
        ];

        expectedPreDegreedAngles.Length.ShouldBe(17);
        foreach (var (type, prop) in expectedPreDegreedAngles)
        {
            registry.GetPropertyRule(type, prop).FloatRule.Kind
                .ShouldBe(SemanticFloatRuleKind.DegreeAngle, $"{type.Name}.{prop} must be DegreeAngle");
        }

        // Negative guard: IBoundingGetter.RotationQ1..Q4 is a quaternion, NOT wbFloatAngle!
        registry.GetPropertyRule(typeof(IBoundingGetter), nameof(IBoundingGetter.RotationQ1)).FloatRule.Kind
            .ShouldBe(SemanticFloatRuleKind.Default);
        registry.GetPropertyRule(typeof(IBoundingGetter), nameof(IBoundingGetter.RotationQ4)).FloatRule.Kind
            .ShouldBe(SemanticFloatRuleKind.Default);
    }

    [Fact]
    public void Register_CoversAll43WbByteColors_All5LiveWbByteRgba_And2LiveWbFloatRgba()
    {
        var registry = BuildRegistry();

        (Type GetterType, string PropertyName)[] expectedRgbIgnoreAlpha =
        [
            // IAmbientColorsGetter (7)
            (typeof(IAmbientColorsGetter), nameof(IAmbientColorsGetter.DirectionalXPlus)),
            (typeof(IAmbientColorsGetter), nameof(IAmbientColorsGetter.DirectionalXMinus)),
            (typeof(IAmbientColorsGetter), nameof(IAmbientColorsGetter.DirectionalYPlus)),
            (typeof(IAmbientColorsGetter), nameof(IAmbientColorsGetter.DirectionalYMinus)),
            (typeof(IAmbientColorsGetter), nameof(IAmbientColorsGetter.DirectionalZPlus)),
            (typeof(IAmbientColorsGetter), nameof(IAmbientColorsGetter.DirectionalZMinus)),
            (typeof(IAmbientColorsGetter), nameof(IAmbientColorsGetter.Specular)),
            // IDecalGetter (1)
            (typeof(IDecalGetter), nameof(IDecalGetter.Color)),
            // IActivatorGetter (1)
            (typeof(IActivatorGetter), nameof(IActivatorGetter.MarkerColor)),
            // ICellLightingGetter (6, incl. Mutagen XML typo ForColorHighNear/ForColorHighFar)
            (typeof(ICellLightingGetter), nameof(ICellLightingGetter.AmbientColor)),
            (typeof(ICellLightingGetter), nameof(ICellLightingGetter.DirectionalColor)),
            (typeof(ICellLightingGetter), nameof(ICellLightingGetter.FogNearColor)),
            (typeof(ICellLightingGetter), nameof(ICellLightingGetter.FogFarColor)),
            (typeof(ICellLightingGetter), nameof(ICellLightingGetter.ForColorHighNear)),
            (typeof(ICellLightingGetter), nameof(ICellLightingGetter.ForColorHighFar)),
            // ICollisionLayerGetter (1)
            (typeof(ICollisionLayerGetter), nameof(ICollisionLayerGetter.DebugColor)),
            // IEffectShaderGetter (4)
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.FillColorKey1)),
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.EdgeEffectColor)),
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.FillColorKey2)),
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.FillColorKey3)),
            // ILightGetter (1)
            (typeof(ILightGetter), nameof(ILightGetter.Color)),
            // ILightingTemplateGetter (6)
            (typeof(ILightingTemplateGetter), nameof(ILightingTemplateGetter.AmbientColor)),
            (typeof(ILightingTemplateGetter), nameof(ILightingTemplateGetter.DirectionalColor)),
            (typeof(ILightingTemplateGetter), nameof(ILightingTemplateGetter.FogNearColor)),
            (typeof(ILightingTemplateGetter), nameof(ILightingTemplateGetter.FogFarColor)),
            (typeof(ILightingTemplateGetter), nameof(ILightingTemplateGetter.FogColorHighNear)),
            (typeof(ILightingTemplateGetter), nameof(ILightingTemplateGetter.FogColorHighFar)),
            // INpcFaceTintingLayerGetter (1)
            (typeof(INpcFaceTintingLayerGetter), nameof(INpcFaceTintingLayerGetter.Color)),
            // IRegionGetter (1)
            (typeof(IRegionGetter), nameof(IRegionGetter.MapColor)),
            // IWaterGetter (6)
            (typeof(IWaterGetter), nameof(IWaterGetter.FogShallowColor)),
            (typeof(IWaterGetter), nameof(IWaterGetter.FogDeepColor)),
            (typeof(IWaterGetter), nameof(IWaterGetter.FogUnderwaterColor)),
            (typeof(IWaterGetter), nameof(IWaterGetter.PhysicalReflectionColor)),
            (typeof(IWaterGetter), nameof(IWaterGetter.SiltLightColor)),
            (typeof(IWaterGetter), nameof(IWaterGetter.SiltDarkColor)),
            // IWeatherColorGetter (8)
            (typeof(IWeatherColorGetter), nameof(IWeatherColorGetter.Sunrise)),
            (typeof(IWeatherColorGetter), nameof(IWeatherColorGetter.Day)),
            (typeof(IWeatherColorGetter), nameof(IWeatherColorGetter.Sunset)),
            (typeof(IWeatherColorGetter), nameof(IWeatherColorGetter.Night)),
            (typeof(IWeatherColorGetter), nameof(IWeatherColorGetter.EarlySunrise)),
            (typeof(IWeatherColorGetter), nameof(IWeatherColorGetter.LateSunrise)),
            (typeof(IWeatherColorGetter), nameof(IWeatherColorGetter.EarlySunset)),
            (typeof(IWeatherColorGetter), nameof(IWeatherColorGetter.LateSunset)),
        ];

        expectedRgbIgnoreAlpha.Length.ShouldBe(43);
        foreach (var (type, prop) in expectedRgbIgnoreAlpha)
        {
            registry.GetPropertyRule(type, prop).ColorRule
                .ShouldBe(SemanticColorRuleKind.RgbIgnoreAlpha, $"{type.Name}.{prop} must be RgbIgnoreAlpha");
        }

        // All 5 live wbByteRGBA + 2 live wbFloatRGBA
        (Type GetterType, string PropertyName)[] expectedLiveRgba =
        [
            (typeof(IKeywordGetter), nameof(IKeywordGetter.Color)),
            (typeof(ILocationReferenceTypeGetter), nameof(ILocationReferenceTypeGetter.Color)),
            (typeof(IActionRecordGetter), nameof(IActionRecordGetter.Color)),
            (typeof(ILocationGetter), nameof(ILocationGetter.Color)),
            (typeof(IColorDataGetter), nameof(IColorDataGetter.Color)),
            (typeof(INpcGetter), nameof(INpcGetter.TextureLighting)),
            (typeof(IColorFrameGetter), nameof(IColorFrameGetter.Color)),
        ];

        expectedLiveRgba.Length.ShouldBe(7);
        foreach (var (type, prop) in expectedLiveRgba)
        {
            registry.GetPropertyRule(type, prop).ColorRule
                .ShouldBe(SemanticColorRuleKind.LiveRgba, $"{type.Name}.{prop} must be LiveRgba");
        }
    }

    [Fact]
    public void Register_NeverBlindsAnyLiveCategoryDProperty()
    {
        var registry = BuildRegistry();

        // Exhaustive audit of ALL live Category D Unknown*/Unused*/Break* properties from Part B.3.5
        // (plus fail-safe live IIdleMarkerGetter.Unknown from Category B).
        (Type GetterType, string PropertyName)[] mustRemainLive =
        [
            (typeof(IConditionDataGetter), nameof(IConditionDataGetter.Unknown3)),
            (typeof(IDestructableDataGetter), nameof(IDestructableDataGetter.Unknown)),
            (typeof(IDoorTriangleGetter), nameof(IDoorTriangleGetter.Unknown)),
            (typeof(INavmeshTriangleGetter), nameof(INavmeshTriangleGetter.Unknown)),
            (typeof(INavmeshWaypointGetter), nameof(INavmeshWaypointGetter.Unknown)),
            (typeof(IScriptFragmentIndexedGetter), nameof(IScriptFragmentIndexedGetter.Unknown)),
            (typeof(IScriptFragmentIndexedGetter), nameof(IScriptFragmentIndexedGetter.Unknown2)),
            (typeof(ISplineConnectionGetter), nameof(ISplineConnectionGetter.Unknown)),
            (typeof(ISplineLinkGetter), nameof(ISplineLinkGetter.Unknown)),
            (typeof(IAObjectModificationGetter), nameof(IAObjectModificationGetter.Unknown)),
            (typeof(IAPlacedTrapGetter), nameof(IAPlacedTrapGetter.UnknownReference)),
            (typeof(IArmorAddonGetter), nameof(IArmorAddonGetter.Unknown)),
            (typeof(IArmorAddonGetter), nameof(IArmorAddonGetter.Unknown2)),
            (typeof(ICellWaterVelocityGetter), nameof(ICellWaterVelocityGetter.Unknown)),
            (typeof(ICellWaterVelocityGetter), nameof(ICellWaterVelocityGetter.Unknown2)),
            (typeof(IClassGetter), nameof(IClassGetter.Unknown)),
            (typeof(ICrimeValuesGetter), nameof(ICrimeValuesGetter.Unknown)),
            (typeof(ICrimeValuesGetter), nameof(ICrimeValuesGetter.WerewolfUnused)),
            (typeof(IDialogResponseGetter), nameof(IDialogResponseGetter.Unknown)),
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.Unknown)),
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.Unknown2)),
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.Unknown3)),
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.Unknown4)),
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.Unknown5)),
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.Unknown6)),
            (typeof(IFaceFxPhonemesGetter), nameof(IFaceFxPhonemesGetter.Unknowns)),
            (typeof(IFurnitureMarkerParametersGetter), nameof(IFurnitureMarkerParametersGetter.Unknown)),
            (typeof(IIdleMarkerGetter), nameof(IIdleMarkerGetter.Unknown)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown)),
            (typeof(IImpactGetter), nameof(IImpactGetter.Unknown)),
            (typeof(ILinkedDoorGetter), nameof(ILinkedDoorGetter.Unknown)),
            (typeof(ILockDataGetter), nameof(ILockDataGetter.Unused)),
            (typeof(IMaterialTypeGetter), nameof(IMaterialTypeGetter.BreakableFX)),
            (typeof(IMorphGroupGetter), nameof(IMorphGroupGetter.UnknownMPPK)),
            (typeof(IMorphGroupGetter), nameof(IMorphGroupGetter.UnknownMPGS)),
            (typeof(IMorphPresetGetter), nameof(IMorphPresetGetter.UnknownMPPM)),
            (typeof(IMorphPresetGetter), nameof(IMorphPresetGetter.UnknownMPPF)),
            (typeof(INavigationMapInfoGetter), nameof(INavigationMapInfoGetter.Unknown)),
            (typeof(INavigationMapInfoGetter), nameof(INavigationMapInfoGetter.UnknownFloat)),
            (typeof(INavigationMapInfoGetter), nameof(INavigationMapInfoGetter.Unknown2)),
            (typeof(INeckFatAdjustmentsScaleGetter), nameof(INeckFatAdjustmentsScaleGetter.Unknown)),
            (typeof(INpcFaceMorphGetter), nameof(INpcFaceMorphGetter.Unknown1)),
            (typeof(INpcFaceMorphGetter), nameof(INpcFaceMorphGetter.Unknown2)),
            (typeof(IPackageGetter), nameof(IPackageGetter.Unknown)),
            (typeof(IPackageGetter), nameof(IPackageGetter.Unknown2)),
            (typeof(IPackageBranchGetter), nameof(IPackageBranchGetter.FlagsOverrideUnused)),
            (typeof(IPackageFlagsOverrideGetter), nameof(IPackageFlagsOverrideGetter.Unknown)),
            (typeof(IPerkScriptFragmentGetter), nameof(IPerkScriptFragmentGetter.Unknown)),
            (typeof(IPerkScriptFragmentGetter), nameof(IPerkScriptFragmentGetter.Unknown2)),
            (typeof(IPlacedObjectGetter), nameof(IPlacedObjectGetter.Unknown)),
            (typeof(IPlacedPrimitiveGetter), nameof(IPlacedPrimitiveGetter.Unknown)),
            (typeof(IQuestGetter), nameof(IQuestGetter.UnusedConditions)),
            (typeof(IQuestScriptFragmentGetter), nameof(IQuestScriptFragmentGetter.Unknown)),
            (typeof(IQuestScriptFragmentGetter), nameof(IQuestScriptFragmentGetter.Unknown2)),
            (typeof(IQuestStageGetter), nameof(IQuestStageGetter.Unknown)),
            (typeof(IRaceGetter), nameof(IRaceGetter.Unknown)),
            (typeof(IRaceGetter), nameof(IRaceGetter.Unknown2)),
            (typeof(IRegionAreaGetter), nameof(IRegionAreaGetter.Unknown)),
            (typeof(IRegionGrassGetter), nameof(IRegionGrassGetter.Unknown)),
            (typeof(IRegionObjectGetter), nameof(IRegionObjectGetter.Unknown)),
            (typeof(IRegionObjectGetter), nameof(IRegionObjectGetter.Unknown2)),
            (typeof(IRelationshipGetter), nameof(IRelationshipGetter.Unknown)),
            (typeof(IReverbParametersGetter), nameof(IReverbParametersGetter.Unknown)),
            (typeof(IScenePhaseFragmentGetter), nameof(IScenePhaseFragmentGetter.Unknown)),
            (typeof(ISoundLoopAndRumbleGetter), nameof(ISoundLoopAndRumbleGetter.Unknown)),
            (typeof(ISoundOutputDataGetter), nameof(ISoundOutputDataGetter.Unknown)),
            (typeof(IVendorValuesGetter), nameof(IVendorValuesGetter.Unknown)),
            (typeof(IVendorValuesGetter), nameof(IVendorValuesGetter.Unknown2)),
            (typeof(IWaterVelocityGetter), nameof(IWaterVelocityGetter.Unknown)),
            (typeof(IWaterVelocityGetter), nameof(IWaterVelocityGetter.Unknown2)),
            (typeof(IWaterVelocityGetter), nameof(IWaterVelocityGetter.Unknown3)),
            (typeof(IWeaponGetter), nameof(IWeaponGetter.Unknown2)),
            (typeof(IWeaponGetter), nameof(IWeaponGetter.Unknown3)),
            (typeof(IWeatherGetter), nameof(IWeatherGetter.UnknownColor)),
        ];

        foreach (var (type, prop) in mustRemainLive)
        {
            registry.GetPropertyRule(type, prop).IsUnconditionallyIgnored
                .ShouldBeFalse($"{type.Name}.{prop} is LIVE in xEdit and must NOT be ignored");
        }
    }

    [Fact]
    public void Register_IgnoresAllCategoryA_LiteralUnused_AndConcreteCategoryCMetadataProperties()
    {
        var registry = BuildRegistry();

        (Type GetterType, string PropertyName)[] expectedIgnored =
        [
            // Non-suspect wbUnused & literal 'Unused' (12)
            (typeof(IUntypedOwnerGetter), nameof(IUntypedOwnerGetter.VariableData)),
            (typeof(IBookTeachesNothingGetter), nameof(IBookTeachesNothingGetter.RawContent)),
            (typeof(IFurnitureGetter), nameof(IFurnitureGetter.UsesSkill)),
            (typeof(IConstructibleObjectGetter), nameof(IConstructibleObjectGetter.NAM1)),
            (typeof(IConstructibleObjectGetter), nameof(IConstructibleObjectGetter.NAM2)),
            (typeof(IConstructibleObjectGetter), nameof(IConstructibleObjectGetter.NAM3)),
            (typeof(IDialogViewGetter), nameof(IDialogViewGetter.ENAM)),
            (typeof(IDialogViewGetter), nameof(IDialogViewGetter.DNAM)),
            (typeof(IMagicEffectGetter), nameof(IMagicEffectGetter.MagicSkill)),
            (typeof(INpcGetter), nameof(INpcGetter.NAM7)),
            (typeof(IWaterGetter), nameof(IWaterGetter.DATA)),
            (typeof(IWaterGetter), nameof(IWaterGetter.GNAM)),
            // Category A (54 + 8 extra closed generic instantiations for OMOD Enum/String) + 22 literal 'Unused'
            (typeof(IConditionGetter), nameof(IConditionGetter.Unknown1)),
            (typeof(IFunctionConditionDataGetter), nameof(IFunctionConditionDataGetter.Unknown2)),
            (typeof(IEnableParentGetter), nameof(IEnableParentGetter.Unknown)),
            (typeof(IObjectModEnumPropertyGetter<Armor.Property>), nameof(IObjectModEnumPropertyGetter<Armor.Property>.Unused)),
            (typeof(IObjectModEnumPropertyGetter<Furniture.Property>), nameof(IObjectModEnumPropertyGetter<Furniture.Property>.Unused)),
            (typeof(IObjectModEnumPropertyGetter<Npc.Property>), nameof(IObjectModEnumPropertyGetter<Npc.Property>.Unused)),
            (typeof(IObjectModEnumPropertyGetter<Weapon.Property>), nameof(IObjectModEnumPropertyGetter<Weapon.Property>.Unused)),
            (typeof(IObjectModEnumPropertyGetter<AObjectModification.NoneProperty>), nameof(IObjectModEnumPropertyGetter<AObjectModification.NoneProperty>.Unused)),
            (typeof(IObjectModStringPropertyGetter<Armor.Property>), nameof(IObjectModStringPropertyGetter<Armor.Property>.Unused)),
            (typeof(IObjectModStringPropertyGetter<Furniture.Property>), nameof(IObjectModStringPropertyGetter<Furniture.Property>.Unused)),
            (typeof(IObjectModStringPropertyGetter<Npc.Property>), nameof(IObjectModStringPropertyGetter<Npc.Property>.Unused)),
            (typeof(IObjectModStringPropertyGetter<Weapon.Property>), nameof(IObjectModStringPropertyGetter<Weapon.Property>.Unused)),
            (typeof(IObjectModStringPropertyGetter<AObjectModification.NoneProperty>), nameof(IObjectModStringPropertyGetter<AObjectModification.NoneProperty>.Unused)),
            (typeof(IOwnershipGetter), nameof(IOwnershipGetter.Unknown)),
            (typeof(IRagdollDataGetter), nameof(IRagdollDataGetter.Unused)),
            (typeof(IScriptObjectPropertyGetter), nameof(IScriptObjectPropertyGetter.Unused)),
            (typeof(IEdgeLinkGetter), nameof(IEdgeLinkGetter.Unknown)),
            (typeof(IEdgeLinkGetter), nameof(IEdgeLinkGetter.Unknown2)),
            (typeof(IArmorGetter), nameof(IArmorGetter.Unused)),
            (typeof(IAttractionRuleGetter), nameof(IAttractionRuleGetter.Unused)),
            (typeof(IGrassGetter), nameof(IGrassGetter.Unknown)),
            (typeof(IGrassGetter), nameof(IGrassGetter.Unknown2)),
            (typeof(IGrassGetter), nameof(IGrassGetter.Unknown3)),
            (typeof(IImageSpaceGetter), nameof(IImageSpaceGetter.DepthOfFieldUnused)),
            (typeof(ILandscapeVertexHeightMapGetter), nameof(ILandscapeVertexHeightMapGetter.Unknown)),
            (typeof(ILayerHeaderGetter), nameof(ILayerHeaderGetter.Unused)),
            (typeof(ILeveledItemEntryDataGetter), nameof(ILeveledItemEntryDataGetter.Unused)),
            (typeof(ILeveledItemEntryDataGetter), nameof(ILeveledItemEntryDataGetter.Unused2)),
            (typeof(ILeveledNpcEntryDataGetter), nameof(ILeveledNpcEntryDataGetter.Unused)),
            (typeof(ILeveledNpcEntryDataGetter), nameof(ILeveledNpcEntryDataGetter.Unused2)),
            (typeof(ILightingTemplateGetter), nameof(ILightingTemplateGetter.Unused)),
            (typeof(ILightingTemplateGetter), nameof(ILightingTemplateGetter.Unknown)),
            (typeof(IMagicEffectGetter), nameof(IMagicEffectGetter.Unknown1)),
            (typeof(INavigationDoorLinkGetter), nameof(INavigationDoorLinkGetter.Unused)),
            (typeof(INpcGetter), nameof(INpcGetter.Unknown)),
            (typeof(INpcGetter), nameof(INpcGetter.Unused)),
            (typeof(IPackageGetter), nameof(IPackageGetter.Unknown3)),
            (typeof(IPackageBranchGetter), nameof(IPackageBranchGetter.Unknown)),
            (typeof(IPlacedObjectMapMarkerGetter), nameof(IPlacedObjectMapMarkerGetter.Unknown)),
            (typeof(IPlacedObjectSplineGetter), nameof(IPlacedObjectSplineGetter.Unknown)),
            (typeof(IProjectileGetter), nameof(IProjectileGetter.Unused)),
            (typeof(IQuestDataGetter), nameof(IQuestDataGetter.Unused)),
            (typeof(IShaderParticleGeometryGetter), nameof(IShaderParticleGeometryGetter.Unknown1)),
            (typeof(IShaderParticleGeometryGetter), nameof(IShaderParticleGeometryGetter.Unknown2)),
            (typeof(IShaderParticleGeometryGetter), nameof(IShaderParticleGeometryGetter.Unknown3)),
            (typeof(IShaderParticleGeometryGetter), nameof(IShaderParticleGeometryGetter.Unknown4)),
            (typeof(IShaderParticleGeometryGetter), nameof(IShaderParticleGeometryGetter.Unknown5)),
            (typeof(IShaderParticleGeometryGetter), nameof(IShaderParticleGeometryGetter.Unknown6)),
            (typeof(IShaderParticleGeometryGetter), nameof(IShaderParticleGeometryGetter.Unknown7)),
            (typeof(IShaderParticleGeometryGetter), nameof(IShaderParticleGeometryGetter.Unknown8)),
            (typeof(IShaderParticleGeometryGetter), nameof(IShaderParticleGeometryGetter.Unknown9)),
            (typeof(IShaderParticleGeometryGetter), nameof(IShaderParticleGeometryGetter.Unknown10)),
            (typeof(IShaderParticleGeometryGetter), nameof(IShaderParticleGeometryGetter.Unknown11)),
            (typeof(IShaderParticleGeometryGetter), nameof(IShaderParticleGeometryGetter.Unknown12)),
            (typeof(IWeatherGetter), nameof(IWeatherGetter.Unknown)),
            (typeof(IWeatherMagicGetter), nameof(IWeatherMagicGetter.Unknown)),
            (typeof(IFallout4MajorRecordGetter), nameof(IFallout4MajorRecordGetter.FormVersion)),
            (typeof(IFallout4MajorRecordGetter), nameof(IFallout4MajorRecordGetter.Version2)),
            (typeof(IFallout4ModHeaderGetter), nameof(IFallout4ModHeaderGetter.FormVersion)),
            (typeof(IFallout4ModHeaderGetter), nameof(IFallout4ModHeaderGetter.Version2)),
            (typeof(ICellNavmeshParentGetter), nameof(ICellNavmeshParentGetter.UnusedWorldspaceParent)),
            (typeof(ISceneGetter), nameof(ISceneGetter.Unused)),
            (typeof(ISceneGetter), nameof(ISceneGetter.Unused2)),
            (typeof(ISceneActionGetter), nameof(ISceneActionGetter.Unused)),
            (typeof(IWeaponGetter), nameof(IWeaponGetter.Unknown)),
            // 20 IMAD literal 'Unused' curves
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown08)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown09)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown0A)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown0B)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown0C)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown0D)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown0E)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown0F)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown10)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown14)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown48)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown49)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown4A)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown4B)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown4C)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown4D)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown4E)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown4F)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown50)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.Unknown54)),
            // Category C: 18 Versioning + 22 *DataTypeState + 10 concrete GRUP Header Unknown* = 50
            (typeof(IEnableParentGetter), nameof(IEnableParentGetter.Versioning)),
            (typeof(ILinkedReferencesGetter), nameof(ILinkedReferencesGetter.Versioning)),
            (typeof(ILocationTargetRadiusGetter), nameof(ILocationTargetRadiusGetter.Versioning)),
            (typeof(ISplineConnectionGetter), nameof(ISplineConnectionGetter.Versioning)),
            (typeof(IWaterReflectionGetter), nameof(IWaterReflectionGetter.Versioning)),
            (typeof(ICellLightingGetter), nameof(ICellLightingGetter.Versioning)),
            (typeof(IConstructibleCreatedObjectCountGetter), nameof(IConstructibleCreatedObjectCountGetter.Versioning)),
            (typeof(ICrimeValuesGetter), nameof(ICrimeValuesGetter.Versioning)),
            (typeof(IFurnitureMarkerParametersGetter), nameof(IFurnitureMarkerParametersGetter.Versioning)),
            (typeof(IMovementDataGetter), nameof(IMovementDataGetter.Versioning)),
            (typeof(IPlacedObjectLightingGetter), nameof(IPlacedObjectLightingGetter.Versioning)),
            (typeof(IPlacedObjectSplineGetter), nameof(IPlacedObjectSplineGetter.Versioning)),
            (typeof(IQuestAdapterGetter), nameof(IQuestAdapterGetter.Versioning)),
            (typeof(IRadioReceiverGetter), nameof(IRadioReceiverGetter.Versioning)),
            (typeof(ISoundRepeatGetter), nameof(ISoundRepeatGetter.Versioning)),
            (typeof(ISplineLinkGetter), nameof(ISplineLinkGetter.Versioning)),
            (typeof(IWeatherColorGetter), nameof(IWeatherColorGetter.Versioning)),
            (typeof(IWeatherMagicGetter), nameof(IWeatherMagicGetter.Versioning)),
            (typeof(IBendableSplineGetter), nameof(IBendableSplineGetter.DNAMDataTypeState)),
            (typeof(ICameraShotGetter), nameof(ICameraShotGetter.DATADataTypeState)),
            (typeof(ICombatStyleGetter), nameof(ICombatStyleGetter.CSMEDataTypeState)),
            (typeof(ICombatStyleGetter), nameof(ICombatStyleGetter.CSLRDataTypeState)),
            (typeof(IDebrisModelGetter), nameof(IDebrisModelGetter.DATADataTypeState)),
            (typeof(IFurnitureGetter), nameof(IFurnitureGetter.WBDTDataTypeState)),
            (typeof(IImageSpaceGetter), nameof(IImageSpaceGetter.DNAMDataTypeState)),
            (typeof(IImageSpaceAdapterGetter), nameof(IImageSpaceAdapterGetter.DNAMDataTypeState)),
            (typeof(ILightGetter), nameof(ILightGetter.DATADataTypeState)),
            (typeof(ILightingTemplateGetter), nameof(ILightingTemplateGetter.DATADataTypeState)),
            (typeof(IMaterialObjectGetter), nameof(IMaterialObjectGetter.DATADataTypeState)),
            (typeof(IMovementTypeGetter), nameof(IMovementTypeGetter.SPEDDataTypeState)),
            (typeof(INpcFaceTintingLayerGetter), nameof(INpcFaceTintingLayerGetter.TENDDataTypeState)),
            (typeof(IObjectEffectGetter), nameof(IObjectEffectGetter.ENITDataTypeState)),
            (typeof(IQuestObjectiveTargetGetter), nameof(IQuestObjectiveTargetGetter.QSTADataTypeState)),
            (typeof(IStaticGetter), nameof(IStaticGetter.DNAMDataTypeState)),
            (typeof(ITransformGetter), nameof(ITransformGetter.DATADataTypeState)),
            (typeof(IWaterGetter), nameof(IWaterGetter.DNAMDataTypeState)),
            (typeof(IWeatherGetter), nameof(IWeatherGetter.NAM0DataTypeState)),
            (typeof(IWeatherGetter), nameof(IWeatherGetter.FNAMDataTypeState)),
            (typeof(IWeatherGetter), nameof(IWeatherGetter.DATADataTypeState)),
            (typeof(IWeatherGetter), nameof(IWeatherGetter.IMSPDataTypeState)),
            (typeof(ICellGetter), nameof(ICellGetter.UnknownGroupData)),
            (typeof(ICellGetter), nameof(ICellGetter.PersistentUnknownGroupData)),
            (typeof(ICellGetter), nameof(ICellGetter.TemporaryUnknownGroupData)),
            (typeof(ICellBlockGetter), nameof(ICellBlockGetter.Unknown)),
            (typeof(ICellSubBlockGetter), nameof(ICellSubBlockGetter.Unknown)),
            (typeof(IDialogTopicGetter), nameof(IDialogTopicGetter.Unknown)),
            (typeof(IQuestGetter), nameof(IQuestGetter.Unknown)),
            (typeof(IWorldspaceGetter), nameof(IWorldspaceGetter.SubCellsUnknown)),
            (typeof(IWorldspaceBlockGetter), nameof(IWorldspaceBlockGetter.Unknown)),
            (typeof(IWorldspaceSubBlockGetter), nameof(IWorldspaceSubBlockGetter.Unknown)),
        ];

        foreach (var (type, prop) in expectedIgnored)
        {
            registry.GetPropertyRule(type, prop).IsUnconditionallyIgnored
                .ShouldBeTrue($"{type.Name}.{prop} must be unconditionally ignored");
        }
    }

    // -------------------------------------------------------------------------
    // 2. Part B.2.1 & B.2.2: Angle Floats (6 common + 29 FO4 wbFloatAngle)
    // -------------------------------------------------------------------------

    [Fact]
    public void PlacedObject_PlacedNpc_And_PlacedTrap_Rotations_DegreeRoundingAndSignedZero_MatchesXEdit415s()
    {
        var comparator = CreateComparator();
        var refrKey = MasterForm(0x000801);
        var npcKey = MasterForm(0x000802);
        var trapKey = MasterForm(0x000803);

        var masterRefr = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            Position = new P3Float(10f, 20f, 30f),
            Rotation = new P3Float(0.0f, -0.0f, (float)(45.0 * Math.PI / 180.0))
        };
        var equivRefr = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            Position = new P3Float(10f, 20f, 30f),
            Rotation = new P3Float(0.0000001f, +0.0f, (float)(45.00002 * Math.PI / 180.0))
        };
        // In live FO4Edit 4.1.5s, wbVec3PosRot(DATA) loses wbNormalizeRadians due to TwbFloatDef.AfterClone,
        // so 2*Pi (360.0000°) != 0.0000° and is NOT an ITM.
        var wrapped2PiRefr = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            Position = new P3Float(10f, 20f, 30f),
            Rotation = new P3Float(2.0f * MathF.PI, +0.0f, (float)(45.0 * Math.PI / 180.0))
        };
        var diffRefr = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            Position = new P3Float(10f, 20f, 30f),
            Rotation = new P3Float(0.25f, 0.0f, (float)(45.0 * Math.PI / 180.0))
        };
        Compare(masterRefr, equivRefr, comparator).IsItm.ShouldBeTrue();
        Compare(masterRefr, wrapped2PiRefr, comparator).IsItm.ShouldBeFalse();
        Compare(masterRefr, diffRefr, comparator).IsItm.ShouldBeFalse();

        var masterNpc = new PlacedNpc(npcKey, Fallout4Release.Fallout4)
        {
            Rotation = new P3Float(0f, 0f, 0f)
        };
        var equivNpc = new PlacedNpc(npcKey, Fallout4Release.Fallout4)
        {
            Rotation = new P3Float(0.0000001f, -0.0f, 0.0000004f)
        };
        Compare(masterNpc, equivNpc, comparator).IsItm.ShouldBeTrue();

        var masterArrow = new PlacedArrow(trapKey, Fallout4Release.Fallout4)
        {
            Rotation = new P3Float(MathF.PI, 0f, 0f)
        };
        var equivArrow = new PlacedArrow(trapKey, Fallout4Release.Fallout4)
        {
            Rotation = new P3Float(MathF.PI + 0.0000001f, 0.0000001f, -0.0f)
        };
        Compare(masterArrow, equivArrow, comparator).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void Transform_TeleportDestination_RagdollData_And_StaticPlacement_Rotations_WrapAround_IsItm()
    {
        var comparator = CreateComparator();

        // TRNS
        var trnsKey = MasterForm(0x000804);
        var masterTrns = new Transform(trnsKey, Fallout4Release.Fallout4) { Rotation = new P3Float(0f, -MathF.PI / 2f, MathF.PI) };
        var equivTrns = new Transform(trnsKey, Fallout4Release.Fallout4) { Rotation = new P3Float(2f * MathF.PI, 1.5f * MathF.PI, -MathF.PI) };
        var diffTrns = new Transform(trnsKey, Fallout4Release.Fallout4) { Rotation = new P3Float(0.5f, -MathF.PI / 2f, MathF.PI) };
        Compare(masterTrns, equivTrns, comparator).IsItm.ShouldBeTrue();
        Compare(masterTrns, diffTrns, comparator).IsItm.ShouldBeFalse();

        // REFR XTEL & XRGD (including RagdollData.Unused padding ignored!)
        var refrKey = MasterForm(0x000805);
        var masterRefr = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            TeleportDestination = new TeleportDestination { Position = new P3Float(1, 2, 3), Rotation = new P3Float(0f, -0.0f, MathF.PI) },
            RagdollData =
            [
                new RagdollData { BoneId = 5, Unused = new byte[] { 0x00, 0x00, 0x00 }, Position = new P3Float(1, 2, 3), Rotation = new P3Float(0f, -MathF.PI, 0f) }
            ]
        };
        var equivRefr = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            TeleportDestination = new TeleportDestination { Position = new P3Float(1, 2, 3), Rotation = new P3Float(2f * MathF.PI, +0.0f, -MathF.PI) },
            RagdollData =
            [
                new RagdollData { BoneId = 5, Unused = new byte[] { 0xDE, 0xAD, 0xBE }, Position = new P3Float(1, 2, 3), Rotation = new P3Float(2f * MathF.PI, MathF.PI, -0.0f) }
            ]
        };
        var diffRagdollBone = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            TeleportDestination = new TeleportDestination { Position = new P3Float(1, 2, 3), Rotation = new P3Float(0f, 0f, MathF.PI) },
            RagdollData =
            [
                new RagdollData { BoneId = 6, Unused = new byte[] { 0x00, 0x00, 0x00 }, Position = new P3Float(1, 2, 3), Rotation = new P3Float(0f, -MathF.PI, 0f) }
            ]
        };
        Compare(masterRefr, equivRefr, comparator).IsItm.ShouldBeTrue();
        Compare(masterRefr, diffRagdollBone, comparator).IsItm.ShouldBeFalse();

        // SCOL StaticPlacement.Rotation
        var scolKey = MasterForm(0x000806);
        var masterScol = new StaticCollection(scolKey, Fallout4Release.Fallout4);
        masterScol.Parts.Add(new StaticPart { Placements = [new StaticPlacement { Rotation = new P3Float(0f, MathF.PI / 2f, 0f) }] });
        var equivScol = new StaticCollection(scolKey, Fallout4Release.Fallout4);
        equivScol.Parts.Add(new StaticPart { Placements = [new StaticPlacement { Rotation = new P3Float(2f * MathF.PI, -1.5f * MathF.PI, -0.0f) }] });
        var diffScol = new StaticCollection(scolKey, Fallout4Release.Fallout4);
        diffScol.Parts.Add(new StaticPart { Placements = [new StaticPlacement { Rotation = new P3Float(0.1f, MathF.PI / 2f, 0f) }] });
        Compare(masterScol, equivScol, comparator).IsItm.ShouldBeTrue();
        Compare(masterScol, diffScol, comparator).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void FurnitureMarker_BodyPartGore_And_MovementType_PreDegreedAngles_WrapMod360AndRound4Digits()
    {
        var comparator = CreateComparator();

        // FURN SNAM RotationZ (pre-degreed isRotation="true")
        var furnKey = MasterForm(0x000807);
        var masterFurn = new Furniture(furnKey, Fallout4Release.Fallout4)
        {
            MarkerParameters = [new FurnitureMarkerParameters { RotationZ = -90.0f }]
        };
        var equivFurn = new Furniture(furnKey, Fallout4Release.Fallout4)
        {
            MarkerParameters = [new FurnitureMarkerParameters { RotationZ = 270.00001f }]
        };
        var diffFurn = new Furniture(furnKey, Fallout4Release.Fallout4)
        {
            MarkerParameters = [new FurnitureMarkerParameters { RotationZ = 90.0f }]
        };
        Compare(masterFurn, equivFurn, comparator).IsItm.ShouldBeTrue();
        Compare(masterFurn, diffFurn, comparator).IsItm.ShouldBeFalse();

        // BPTD GoreEffectsLocalRotateX / Y (pre-degreed isRotation="true")
        var bptdKey = MasterForm(0x000808);
        var masterBptd = new BodyPartData(bptdKey, Fallout4Release.Fallout4);
        masterBptd.Parts.Add(new BodyPart { GoreEffectsLocalRotateX = 0.0f, GoreEffectsLocalRotateY = -45.0f });
        var equivBptd = new BodyPartData(bptdKey, Fallout4Release.Fallout4);
        equivBptd.Parts.Add(new BodyPart { GoreEffectsLocalRotateX = 360.0f, GoreEffectsLocalRotateY = 315.0f });
        var diffBptd = new BodyPartData(bptdKey, Fallout4Release.Fallout4);
        diffBptd.Parts.Add(new BodyPart { GoreEffectsLocalRotateX = 10.0f, GoreEffectsLocalRotateY = -45.0f });
        Compare(masterBptd, equivBptd, comparator).IsItm.ShouldBeTrue();
        Compare(masterBptd, diffBptd, comparator).IsItm.ShouldBeFalse();

        // MOVT SPED all 12 pre-degreed angles at FormVersion >= 104
        var movtKey = MasterForm(0x000809);
        var masterMovt = new MovementType(movtKey, Fallout4Release.Fallout4)
        {
            FormVersion = 131,
            PitchStanding = 0f,
            PitchWalk = -90f,
            PitchRun = 180f,
            PitchSprint = -180f,
            RollStanding = 360f,
            RollWalk = -45f,
            RollRun = 90f,
            RollSprint = 0f,
            YawStanding = -0.0f,
            YawWalk = 720f,
            YawRun = -270f,
            YawSprint = 45.00001f
        };
        var equivMovt = new MovementType(movtKey, Fallout4Release.Fallout4)
        {
            FormVersion = 131,
            PitchStanding = 360f,
            PitchWalk = 270f,
            PitchRun = -180f,
            PitchSprint = 180f,
            RollStanding = 0f,
            RollWalk = 315f,
            RollRun = -270f,
            RollSprint = -360f,
            YawStanding = 0f,
            YawWalk = 0f,
            YawRun = 90f,
            YawSprint = 45.00004f
        };
        var diffMovt = new MovementType(movtKey, Fallout4Release.Fallout4)
        {
            FormVersion = 131,
            PitchStanding = 0f,
            PitchWalk = -90f,
            PitchRun = 180f,
            PitchSprint = -180f,
            RollStanding = 360f,
            RollWalk = -45f,
            RollRun = 90f,
            RollSprint = 0f,
            YawStanding = -0.0f,
            YawWalk = 720f,
            YawRun = -270f,
            YawSprint = 50.0f
        };
        Compare(masterMovt, equivMovt, comparator).IsItm.ShouldBeTrue();
        Compare(masterMovt, diffMovt, comparator).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void MovementType_FormVersionGating_IgnoresUnusedStandingSprintBelow104_AndRollYawBelow60()
    {
        var comparator = CreateComparator();
        var movtKey = MasterForm(0x00080A);

        // FormVersion 100 (< 104): Standing/Sprint fields are wbUnused(4) -> differences are ITM; RollWalk is live.
        var master100 = new MovementType(movtKey, Fallout4Release.Fallout4)
        {
            FormVersion = 100,
            LeftStanding = 1.0f,
            PitchSprint = 10.0f,
            RollWalk = 45.0f
        };
        var unusedDiff100 = new MovementType(movtKey, Fallout4Release.Fallout4)
        {
            FormVersion = 100,
            LeftStanding = 999.0f,
            PitchSprint = 123.0f,
            RollWalk = 45.0f
        };
        var liveDiff100 = new MovementType(movtKey, Fallout4Release.Fallout4)
        {
            FormVersion = 100,
            LeftStanding = 1.0f,
            PitchSprint = 10.0f,
            RollWalk = 90.0f
        };
        Compare(master100, unusedDiff100, comparator).IsItm.ShouldBeTrue();
        Compare(master100, liveDiff100, comparator).IsItm.ShouldBeFalse();

        // FormVersion 50 (< 60): RollWalk/YawRun are also wbUnused(4) -> ignored.
        var master50 = new MovementType(movtKey, Fallout4Release.Fallout4) { FormVersion = 50, RollWalk = 10f, YawRun = 20f };
        var unusedDiff50 = new MovementType(movtKey, Fallout4Release.Fallout4) { FormVersion = 50, RollWalk = 80f, YawRun = 200f };
        Compare(master50, unusedDiff50, comparator).IsItm.ShouldBeTrue();

        // FormVersion 131 (>= 104): LeftStanding is LIVE -> difference is non-ITM.
        var master131 = new MovementType(movtKey, Fallout4Release.Fallout4) { FormVersion = 131, LeftStanding = 1.0f };
        var diff131 = new MovementType(movtKey, Fallout4Release.Fallout4) { FormVersion = 131, LeftStanding = 2.0f };
        Compare(master131, diff131, comparator).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Race_MovementDataOverrides_HandlesFormVersionBranches_Int32RadianAngles_AndMtypSorting()
    {
        var comparator = CreateComparator();
        var raceKey = MasterForm(0x00080B);
        var movtA = MasterForm(0x000901);
        var movtB = MasterForm(0x000902);

        static byte[] ThreeFloats(float a, float b, float c)
        {
            var buf = new byte[12];
            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(0, 4), a);
            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(4, 4), b);
            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(8, 4), c);
            return buf;
        }

        // Branch {3} (FormVersion >= 104):
        // - Direction.Unused1/2 are live Standing/Sprint floats (Int32 bits)
        // - Rotation.Unused1/2 are live Standing/Sprint raw-radian wbFloatAngles (Int32 bits)
        // - MovementData.Unused (12B) is 3x wbUnused(4) -> IGNORED
        // - Entries sorted by MovementType FormKey
        var master131 = new Race(raceKey, Fallout4Release.Fallout4) { FormVersion = 131 };
        master131.MovementDataOverrides.Add(new MovementDataOverride
        {
            MovementType = new FormLinkNullable<IMovementTypeGetter>(movtA),
            MovementData = new MovementData
            {
                Left = new MovementDirectionData { Unused1 = BitConverter.SingleToInt32Bits(-0.0f), Walk = 10f, Run = 20f, Unused2 = BitConverter.SingleToInt32Bits(30f) },
                Pitch = new MovementRotationData { Unused1 = BitConverter.SingleToInt32Bits(-MathF.PI / 2f), Walk = -90f, Run = 0f, Unused2 = BitConverter.SingleToInt32Bits(0f) },
                Unused = ThreeFloats(1f, 2f, 3f)
            }
        });
        master131.MovementDataOverrides.Add(new MovementDataOverride
        {
            MovementType = new FormLinkNullable<IMovementTypeGetter>(movtB),
            MovementData = new MovementData()
        });

        var equiv131 = new Race(raceKey, Fallout4Release.Fallout4) { FormVersion = 131 };
        // Reversed order (wbRArrayS sorted by MTYP!) + wrapped angles + different ignored trailing 12B
        equiv131.MovementDataOverrides.Add(new MovementDataOverride
        {
            MovementType = new FormLinkNullable<IMovementTypeGetter>(movtB),
            MovementData = new MovementData()
        });
        equiv131.MovementDataOverrides.Add(new MovementDataOverride
        {
            MovementType = new FormLinkNullable<IMovementTypeGetter>(movtA),
            MovementData = new MovementData
            {
                Left = new MovementDirectionData { Unused1 = BitConverter.SingleToInt32Bits(+0.0f), Walk = 10f, Run = 20f, Unused2 = BitConverter.SingleToInt32Bits(30f) },
                Pitch = new MovementRotationData { Unused1 = BitConverter.SingleToInt32Bits(1.5f * MathF.PI), Walk = 270f, Run = 360f, Unused2 = BitConverter.SingleToInt32Bits(2f * MathF.PI) },
                Unused = ThreeFloats(99f, 88f, 77f)
            }
        });

        var diffStanding131 = new Race(raceKey, Fallout4Release.Fallout4) { FormVersion = 131 };
        diffStanding131.MovementDataOverrides.Add(new MovementDataOverride
        {
            MovementType = new FormLinkNullable<IMovementTypeGetter>(movtA),
            MovementData = new MovementData
            {
                Left = new MovementDirectionData { Unused1 = BitConverter.SingleToInt32Bits(5.0f), Walk = 10f, Run = 20f, Unused2 = BitConverter.SingleToInt32Bits(30f) },
                Pitch = new MovementRotationData { Unused1 = BitConverter.SingleToInt32Bits(-MathF.PI / 2f), Walk = -90f, Run = 0f, Unused2 = BitConverter.SingleToInt32Bits(0f) },
                Unused = ThreeFloats(1f, 2f, 3f)
            }
        });
        diffStanding131.MovementDataOverrides.Add(new MovementDataOverride
        {
            MovementType = new FormLinkNullable<IMovementTypeGetter>(movtB),
            MovementData = new MovementData()
        });

        Compare(master131, equiv131, comparator).IsItm.ShouldBeTrue();
        Compare(master131, diffStanding131, comparator).IsItm.ShouldBeFalse();

        // Branch {2} (60 <= FormVersion < 104):
        // - Unused1/2 are IGNORED; MovementData.Unused (12B) is 3 LIVE raw-radian wbFloatAngles!
        var master80 = new Race(raceKey, Fallout4Release.Fallout4) { FormVersion = 80 };
        master80.MovementDataOverrides.Add(new MovementDataOverride
        {
            MovementType = new FormLinkNullable<IMovementTypeGetter>(movtA),
            MovementData = new MovementData
            {
                Left = new MovementDirectionData { Unused1 = 111, Walk = 10f, Run = 20f, Unused2 = 222 },
                Unused = ThreeFloats(0f, -MathF.PI / 2f, MathF.PI)
            }
        });
        var equiv80 = new Race(raceKey, Fallout4Release.Fallout4) { FormVersion = 80 };
        equiv80.MovementDataOverrides.Add(new MovementDataOverride
        {
            MovementType = new FormLinkNullable<IMovementTypeGetter>(movtA),
            MovementData = new MovementData
            {
                Left = new MovementDirectionData { Unused1 = 999, Walk = 10f, Run = 20f, Unused2 = 888 },
                Unused = ThreeFloats(2f * MathF.PI, 1.5f * MathF.PI, -MathF.PI)
            }
        });
        var diffTail80 = new Race(raceKey, Fallout4Release.Fallout4) { FormVersion = 80 };
        diffTail80.MovementDataOverrides.Add(new MovementDataOverride
        {
            MovementType = new FormLinkNullable<IMovementTypeGetter>(movtA),
            MovementData = new MovementData
            {
                Left = new MovementDirectionData { Unused1 = 111, Walk = 10f, Run = 20f, Unused2 = 222 },
                Unused = ThreeFloats(0.5f, -MathF.PI / 2f, MathF.PI)
            }
        });

        Compare(master80, equiv80, comparator).IsItm.ShouldBeTrue();
        Compare(master80, diffTail80, comparator).IsItm.ShouldBeFalse();

        // Branch {1} (28 <= FormVersion < 60): Roll/Yaw ignored; Unused[0..3] is 1 LIVE raw-radian wbFloatAngle, Unused[4..11] ignored!
        var master40 = new Race(raceKey, Fallout4Release.Fallout4) { FormVersion = 40 };
        master40.MovementDataOverrides.Add(new MovementDataOverride
        {
            MovementType = new FormLinkNullable<IMovementTypeGetter>(movtA),
            MovementData = new MovementData
            {
                Roll = new MovementRotationData { Walk = 10f },
                Unused = ThreeFloats(-MathF.PI / 2f, 1.0f, 2.0f)
            }
        });
        var equiv40 = new Race(raceKey, Fallout4Release.Fallout4) { FormVersion = 40 };
        equiv40.MovementDataOverrides.Add(new MovementDataOverride
        {
            MovementType = new FormLinkNullable<IMovementTypeGetter>(movtA),
            MovementData = new MovementData
            {
                Roll = new MovementRotationData { Walk = 99f },
                Unused = ThreeFloats(1.5f * MathF.PI, 88.0f, 99.0f)
            }
        });
        var diff40 = new Race(raceKey, Fallout4Release.Fallout4) { FormVersion = 40 };
        diff40.MovementDataOverrides.Add(new MovementDataOverride
        {
            MovementType = new FormLinkNullable<IMovementTypeGetter>(movtA),
            MovementData = new MovementData
            {
                Roll = new MovementRotationData { Walk = 10f },
                Unused = ThreeFloats(0.25f, 1.0f, 2.0f)
            }
        });
        Compare(master40, equiv40, comparator).IsItm.ShouldBeTrue();
        Compare(master40, diff40, comparator).IsItm.ShouldBeFalse();

        // Branch {0} (FormVersion < 28): Roll/Yaw AND entire Unused[0..11] ignored!
        var master20 = new Race(raceKey, Fallout4Release.Fallout4) { FormVersion = 20 };
        master20.MovementDataOverrides.Add(new MovementDataOverride
        {
            MovementType = new FormLinkNullable<IMovementTypeGetter>(movtA),
            MovementData = new MovementData { Unused = ThreeFloats(0f, 0f, 0f) }
        });
        var equiv20 = new Race(raceKey, Fallout4Release.Fallout4) { FormVersion = 20 };
        equiv20.MovementDataOverrides.Add(new MovementDataOverride
        {
            MovementType = new FormLinkNullable<IMovementTypeGetter>(movtA),
            MovementData = new MovementData { Unused = ThreeFloats(1f, 2f, 3f) }
        });
        Compare(master20, equiv20, comparator).IsItm.ShouldBeTrue();
    }

    // -------------------------------------------------------------------------
    // 3. Part B.2.3: Scaled, Rounded, & Color-Channel Floats (GetColorByte clamp)
    // -------------------------------------------------------------------------

    [Fact]
    public void PlacedPrimitive_UnknownAlphaChannel_ClampsAboveOneAvoidingGetColorByteWrapAround_AndBoundsRounds4Digits()
    {
        var comparator = CreateComparator();
        var formKey = MasterForm(0x000810);

        var master = new PlacedObject(formKey, Fallout4Release.Fallout4)
        {
            Primitive = new PlacedPrimitive
            {
                Bounds = new P3Float(2.00001f, 4.0f, 6.0f),
                Color = Color.FromArgb(255, 100, 150, 200),
                Unknown = 1.0f
            }
        };

        // 1.5f, 2.0f, 254.0f, 255.0f must ALL clamp to 255 (avoiding Mutagen GetColorByte f >= 255 modulo-256 wrap).
        foreach (var clampedAlpha in new[] { 1.5f, 2.0f, 254.0f, 255.0f, 500.0f })
        {
            var equivalent = new PlacedObject(formKey, Fallout4Release.Fallout4)
            {
                Primitive = new PlacedPrimitive
                {
                    Bounds = new P3Float(2.00004f, 4.0f, 6.0f),
                    Color = Color.FromArgb(255, 100, 150, 200),
                    Unknown = clampedAlpha
                }
            };
            Compare(master, equivalent, comparator).IsItm.ShouldBeTrue($"Unknown={clampedAlpha} should clamp to 255");
        }

        // Negative values clamp to 0 (identical to 0.0f).
        var zeroMaster = new PlacedObject(formKey, Fallout4Release.Fallout4)
        {
            Primitive = new PlacedPrimitive { Unknown = 0.0f }
        };
        var negTarget = new PlacedObject(formKey, Fallout4Release.Fallout4)
        {
            Primitive = new PlacedPrimitive { Unknown = -0.25f }
        };
        Compare(zeroMaster, negTarget, comparator).IsItm.ShouldBeTrue();

        // Live alpha difference (0.5f vs 1.0f) is non-ITM.
        var differentAlpha = new PlacedObject(formKey, Fallout4Release.Fallout4)
        {
            Primitive = new PlacedPrimitive
            {
                Bounds = new P3Float(2.00001f, 4.0f, 6.0f),
                Color = Color.FromArgb(255, 100, 150, 200),
                Unknown = 0.5f
            }
        };
        Compare(master, differentAlpha, comparator).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void RadiusRounding_BoundingScaling_WorldMapOffsetScaling_And_MovtInamScalingWithoutWrap()
    {
        var comparator = CreateComparator();

        // REFR & ACHR XRDS Radius: 2 decimal digits
        var refrKey = MasterForm(0x000811);
        var masterRefr = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            Radius = 5.121f,
            OcclusionPlane = new Bounding { Width = 1.0f, Height = 2.0f }
        };
        var roundedRefr = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            Radius = 5.124f,
            OcclusionPlane = new Bounding { Width = 1.0f, Height = 2.0f }
        };
        var diffRadiusRefr = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            Radius = 5.13f,
            OcclusionPlane = new Bounding { Width = 1.0f, Height = 2.0f }
        };
        Compare(masterRefr, roundedRefr, comparator).IsItm.ShouldBeTrue();
        Compare(masterRefr, diffRadiusRefr, comparator).IsItm.ShouldBeFalse();

        var npcKey = MasterForm(0x000812);
        Compare(
            new PlacedNpc(npcKey, Fallout4Release.Fallout4) { Radius = 3.451f },
            new PlacedNpc(npcKey, Fallout4Release.Fallout4) { Radius = 3.454f },
            comparator).IsItm.ShouldBeTrue();

        // MOVT INAM Directional & RotationSpeed scale * (180/Pi) WITHOUT [0, 360) wrap (0 vs 2*Pi is NOT ITM!)
        var movtKey = MasterForm(0x000813);
        var masterMovt = new MovementType(movtKey, Fallout4Release.Fallout4)
        {
            FormVersion = 131,
            AnimationChangeThresholds = new AnimationChangeThresholds { Directional = 0.0f, RotationSpeed = 0.0f }
        };
        var twoPiMovt = new MovementType(movtKey, Fallout4Release.Fallout4)
        {
            FormVersion = 131,
            AnimationChangeThresholds = new AnimationChangeThresholds { Directional = 2.0f * MathF.PI, RotationSpeed = 0.0f }
        };
        Compare(masterMovt, twoPiMovt, comparator).IsItm.ShouldBeFalse();

        // WRLD ONAM WorldMapCellOffset scaled * 0.01 (verified in registry & behavior)
        var registry = BuildRegistry();
        var onamRule = registry.GetPropertyRule(typeof(IWorldspaceGetter), nameof(IWorldspaceGetter.WorldMapCellOffset)).FloatRule;
        onamRule.Kind.ShouldBe(SemanticFloatRuleKind.Scaled);
        onamRule.Scale.ShouldBe(0.01);

        var boundingWidthRule = registry.GetPropertyRule(typeof(IBoundingGetter), nameof(IBoundingGetter.Width)).FloatRule;
        boundingWidthRule.Kind.ShouldBe(SemanticFloatRuleKind.Scaled);
        boundingWidthRule.Scale.ShouldBe(2.0);
    }

    // -------------------------------------------------------------------------
    // 4. Part B.3.2: 43 wbByteColors + 3 <ByteArray> vs 5 Live wbByteRGBA
    // -------------------------------------------------------------------------

    [Fact]
    public void WbByteColors_DifferingOnlyInAlpha_IsItm_WhileDifferingInRgb_IsNotItm()
    {
        var comparator = CreateComparator();

        // Light.Color
        var lightKey = MasterForm(0x000820);
        Compare(
            new Light(lightKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0x00, 0x11, 0x22, 0x33) },
            new Light(lightKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0xFF, 0x11, 0x22, 0x33) },
            comparator).IsItm.ShouldBeTrue();
        Compare(
            new Light(lightKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0x00, 0x11, 0x22, 0x33) },
            new Light(lightKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0x00, 0x11, 0x22, 0x34) },
            comparator).IsItm.ShouldBeFalse();

        // Cell.Lighting (incl. Mutagen typo ForColorHighNear / ForColorHighFar)
        var cellKey = MasterForm(0x000821);
        var masterCell = new Cell(cellKey, Fallout4Release.Fallout4)
        {
            Lighting = new CellLighting
            {
                AmbientColor = Color.FromArgb(0x00, 1, 2, 3),
                ForColorHighNear = Color.FromArgb(0x00, 4, 5, 6),
                ForColorHighFar = Color.FromArgb(0x00, 7, 8, 9)
            }
        };
        var alphaCell = new Cell(cellKey, Fallout4Release.Fallout4)
        {
            Lighting = new CellLighting
            {
                AmbientColor = Color.FromArgb(0xFF, 1, 2, 3),
                ForColorHighNear = Color.FromArgb(0xAA, 4, 5, 6),
                ForColorHighFar = Color.FromArgb(0x55, 7, 8, 9)
            }
        };
        var rgbCell = new Cell(cellKey, Fallout4Release.Fallout4)
        {
            Lighting = new CellLighting
            {
                AmbientColor = Color.FromArgb(0x00, 1, 2, 3),
                ForColorHighNear = Color.FromArgb(0x00, 4, 5, 99),
                ForColorHighFar = Color.FromArgb(0x00, 7, 8, 9)
            }
        };
        Compare(masterCell, alphaCell, comparator).IsItm.ShouldBeTrue();
        Compare(masterCell, rgbCell, comparator).IsItm.ShouldBeFalse();

        // Water (all 6 wbByteColors)
        var watrKey = MasterForm(0x000822);
        var masterWater = new Water(watrKey, Fallout4Release.Fallout4)
        {
            FogShallowColor = Color.FromArgb(0x00, 10, 20, 30),
            FogDeepColor = Color.FromArgb(0x00, 40, 50, 60),
            FogUnderwaterColor = Color.FromArgb(0x00, 70, 80, 90),
            PhysicalReflectionColor = Color.FromArgb(0x00, 11, 22, 33),
            SiltLightColor = Color.FromArgb(0x00, 44, 55, 66),
            SiltDarkColor = Color.FromArgb(0x00, 77, 88, 99)
        };
        var alphaWater = new Water(watrKey, Fallout4Release.Fallout4)
        {
            FogShallowColor = Color.FromArgb(0xFF, 10, 20, 30),
            FogDeepColor = Color.FromArgb(0xEE, 40, 50, 60),
            FogUnderwaterColor = Color.FromArgb(0xDD, 70, 80, 90),
            PhysicalReflectionColor = Color.FromArgb(0xCC, 11, 22, 33),
            SiltLightColor = Color.FromArgb(0xBB, 44, 55, 66),
            SiltDarkColor = Color.FromArgb(0xAA, 77, 88, 99)
        };
        Compare(masterWater, alphaWater, comparator).IsItm.ShouldBeTrue();

        // Npc.FaceTintingLayers (INpcFaceTintingLayerGetter.Color — wbByteColors in FO4, unlike Skyrim!)
        var npcKey = MasterForm(0x000823);
        var masterNpc = new Npc(npcKey, Fallout4Release.Fallout4);
        masterNpc.FaceTintingLayers.Add(new NpcFaceTintingLayer { Color = Color.FromArgb(0x00, 12, 34, 56) });
        var alphaNpc = new Npc(npcKey, Fallout4Release.Fallout4);
        alphaNpc.FaceTintingLayers.Add(new NpcFaceTintingLayer { Color = Color.FromArgb(0xFF, 12, 34, 56) });
        var rgbNpc = new Npc(npcKey, Fallout4Release.Fallout4);
        rgbNpc.FaceTintingLayers.Add(new NpcFaceTintingLayer { Color = Color.FromArgb(0x00, 13, 34, 56) });
        Compare(masterNpc, alphaNpc, comparator).IsItm.ShouldBeTrue();
        Compare(masterNpc, rgbNpc, comparator).IsItm.ShouldBeFalse();

        // LightingTemplate.DirectionalAmbientColors (DALC -> IAmbientColorsGetter)
        var lgtmKey = MasterForm(0x000824);
        var masterLgtm = new LightingTemplate(lgtmKey, Fallout4Release.Fallout4)
        {
            DirectionalAmbientColors = new AmbientColors
            {
                DirectionalXPlus = Color.FromArgb(0x00, 1, 2, 3),
                Specular = Color.FromArgb(0x00, 4, 5, 6)
            }
        };
        var alphaLgtm = new LightingTemplate(lgtmKey, Fallout4Release.Fallout4)
        {
            DirectionalAmbientColors = new AmbientColors
            {
                DirectionalXPlus = Color.FromArgb(0xFF, 1, 2, 3),
                Specular = Color.FromArgb(0xAA, 4, 5, 6)
            }
        };
        Compare(masterLgtm, alphaLgtm, comparator).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void FloraFurnitureAndTerminal_PnamByteColors_IgnoreByte3_AndCompareRgb()
    {
        var comparator = CreateComparator();

        var florKey = MasterForm(0x000825);
        Compare(
            new Flora(florKey, Fallout4Release.Fallout4) { PNAM = new byte[] { 0x10, 0x20, 0x30, 0x00 } },
            new Flora(florKey, Fallout4Release.Fallout4) { PNAM = new byte[] { 0x10, 0x20, 0x30, 0xFF } },
            comparator).IsItm.ShouldBeTrue();
        Compare(
            new Flora(florKey, Fallout4Release.Fallout4) { PNAM = new byte[] { 0x10, 0x20, 0x30, 0x00 } },
            new Flora(florKey, Fallout4Release.Fallout4) { PNAM = new byte[] { 0x11, 0x20, 0x30, 0x00 } },
            comparator).IsItm.ShouldBeFalse();

        var furnKey = MasterForm(0x000826);
        Compare(
            new Furniture(furnKey, Fallout4Release.Fallout4) { PNAM = new byte[] { 0x40, 0x50, 0x60, 0x00 } },
            new Furniture(furnKey, Fallout4Release.Fallout4) { PNAM = new byte[] { 0x40, 0x50, 0x60, 0xEE } },
            comparator).IsItm.ShouldBeTrue();
        Compare(
            new Furniture(furnKey, Fallout4Release.Fallout4) { PNAM = new byte[] { 0x40, 0x50, 0x60, 0x00 } },
            new Furniture(furnKey, Fallout4Release.Fallout4) { PNAM = new byte[] { 0x40, 0x51, 0x60, 0x00 } },
            comparator).IsItm.ShouldBeFalse();

        var termKey = MasterForm(0x000827);
        Compare(
            new Terminal(termKey, Fallout4Release.Fallout4) { PNAM = new byte[] { 0x70, 0x80, 0x90, 0x00 } },
            new Terminal(termKey, Fallout4Release.Fallout4) { PNAM = new byte[] { 0x70, 0x80, 0x90, 0xDD } },
            comparator).IsItm.ShouldBeTrue();
        Compare(
            new Terminal(termKey, Fallout4Release.Fallout4) { PNAM = new byte[] { 0x70, 0x80, 0x90, 0x00 } },
            new Terminal(termKey, Fallout4Release.Fallout4) { PNAM = new byte[] { 0x70, 0x80, 0x91, 0x00 } },
            comparator).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void All5LiveWbByteRgba_And2LiveWbFloatRgba_DifferingOnlyInAlpha_AreNotItm()
    {
        var comparator = CreateComparator();

        // 1. KYWD (IKeywordGetter.Color)
        var kwKey = MasterForm(0x000830);
        Compare(
            new Keyword(kwKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0x00, 10, 20, 30) },
            new Keyword(kwKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0xFF, 10, 20, 30) },
            comparator).IsItm.ShouldBeFalse();

        // 2. LCRT (ILocationReferenceTypeGetter.Color)
        var lcrtKey = MasterForm(0x000831);
        Compare(
            new LocationReferenceType(lcrtKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0x00, 10, 20, 30) },
            new LocationReferenceType(lcrtKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0xFF, 10, 20, 30) },
            comparator).IsItm.ShouldBeFalse();

        // 3. AACT (IActionRecordGetter.Color)
        var aactKey = MasterForm(0x000832);
        Compare(
            new ActionRecord(aactKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0x00, 10, 20, 30) },
            new ActionRecord(aactKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0xFF, 10, 20, 30) },
            comparator).IsItm.ShouldBeFalse();

        // 4. LCTN (ILocationGetter.Color)
        var lctnKey = MasterForm(0x000833);
        Compare(
            new Location(lctnKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0x00, 10, 20, 30) },
            new Location(lctnKey, Fallout4Release.Fallout4) { Color = Color.FromArgb(0xFF, 10, 20, 30) },
            comparator).IsItm.ShouldBeFalse();

        // 5. CLFM (IColorDataGetter.Color)
        var clfmKey = MasterForm(0x000834);
        Compare(
            new ColorRecord(clfmKey, Fallout4Release.Fallout4) { Data = new ColorData { Color = Color.FromArgb(0x00, 10, 20, 30) } },
            new ColorRecord(clfmKey, Fallout4Release.Fallout4) { Data = new ColorData { Color = Color.FromArgb(0xFF, 10, 20, 30) } },
            comparator).IsItm.ShouldBeFalse();

        // 6. NPC_.QNAM (INpcGetter.TextureLighting wbFloatRGBA)
        var npcKey = MasterForm(0x000835);
        Compare(
            new Npc(npcKey, Fallout4Release.Fallout4) { TextureLighting = Color.FromArgb(0x00, 10, 20, 30) },
            new Npc(npcKey, Fallout4Release.Fallout4) { TextureLighting = Color.FromArgb(0xFF, 10, 20, 30) },
            comparator).IsItm.ShouldBeFalse();

        // 7. IMAD TintColor (IColorFrameGetter.Color wbFloatRGBA)
        var imadKey = MasterForm(0x000836);
        Compare(
            new ImageSpaceAdapter(imadKey, Fallout4Release.Fallout4) { TintColor = [new ColorFrame { Time = 0f, Color = Color.FromArgb(0x00, 10, 20, 30) }] },
            new ImageSpaceAdapter(imadKey, Fallout4Release.Fallout4) { TintColor = [new ColorFrame { Time = 0f, Color = Color.FromArgb(0xFF, 10, 20, 30) }] },
            comparator).IsItm.ShouldBeFalse();
    }

    // -------------------------------------------------------------------------
    // 5. Part B.3.3 & B.4.5C: Embedded wbUnused & aUnknownIsUnused FlagMasks
    // -------------------------------------------------------------------------

    [Fact]
    public void FlagMasks_IgnoreEmbeddedUnusedAndUnnamedBits_WhileComparingLiveBits()
    {
        var comparator = CreateComparator();

        // XLOC LockData.Level & Flags (low byte live, upper 3 bytes wbUnused(3)), while LockData.Unused is LIVE!
        var refrKey = MasterForm(0x000840);
        var masterRefr = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            Lock = new LockData { Level = LockLevel.Novice1, Flags = LockData.Flag.LeveledLock, Unused = 7 }
        };
        var padRefr = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            Lock = new LockData
            {
                Level = unchecked((LockLevel)0xAB00_0001),
                Flags = unchecked((LockData.Flag)0xCD00_0001),
                Unused = 7
            }
        };
        var diffLockUnusedRefr = new PlacedObject(refrKey, Fallout4Release.Fallout4)
        {
            Lock = new LockData { Level = LockLevel.Novice1, Flags = LockData.Flag.LeveledLock, Unused = 8 }
        };
        Compare(masterRefr, padRefr, comparator).IsItm.ShouldBeTrue();
        Compare(masterRefr, diffLockUnusedRefr, comparator).IsItm.ShouldBeFalse();

        // AMMO.DNAM Flags (low byte live, upper 3 bytes wbUnused(3))
        var ammoKey = MasterForm(0x000841);
        Compare(
            new Ammunition(ammoKey, Fallout4Release.Fallout4) { Flags = Ammunition.Flag.NonPlayable },
            new Ammunition(ammoKey, Fallout4Release.Fallout4) { Flags = unchecked((Ammunition.Flag)0xEE00_0002) },
            comparator).IsItm.ShouldBeTrue();
        Compare(
            new Ammunition(ammoKey, Fallout4Release.Fallout4) { Flags = Ammunition.Flag.NonPlayable },
            new Ammunition(ammoKey, Fallout4Release.Fallout4) { Flags = Ammunition.Flag.IgnoresNormalWeaponResistance },
            comparator).IsItm.ShouldBeFalse();

        // QUST.DNAM Type (low byte live, upper 3 bytes wbUnused(3)) & Unused (wbUnused(1))
        var qustKey = MasterForm(0x000842);
        Compare(
            new Quest(qustKey, Fallout4Release.Fallout4) { Data = new QuestData { Type = Quest.TypeEnum.MainQuest, Unused = 0 } },
            new Quest(qustKey, Fallout4Release.Fallout4) { Data = new QuestData { Type = unchecked((Quest.TypeEnum)0xFF00_0001), Unused = 0xAA } },
            comparator).IsItm.ShouldBeTrue();

        // WRLD.PNAM (0x5F: bit 5 ignored, bit 6 live) & WRLD.DATA (0xFB: bit 2 ignored)
        var wrldKey = MasterForm(0x000843);
        var masterWrld = new Worldspace(wrldKey, Fallout4Release.Fallout4)
        {
            Flags = Worldspace.Flag.SmallWorld,
            Parent = new WorldspaceParent { Flags = WorldspaceParent.Flag.UseLandData }
        };
        var padWrld = new Worldspace(wrldKey, Fallout4Release.Fallout4)
        {
            Flags = (Worldspace.Flag)((byte)Worldspace.Flag.SmallWorld | 0x04),
            Parent = new WorldspaceParent { Flags = (WorldspaceParent.Flag)((ushort)WorldspaceParent.Flag.UseLandData | 0xFF20) }
        };
        var liveDiffWrld = new Worldspace(wrldKey, Fallout4Release.Fallout4)
        {
            Flags = Worldspace.Flag.SmallWorld,
            Parent = new WorldspaceParent { Flags = WorldspaceParent.Flag.UseLandData | WorldspaceParent.Flag.UseSkyCell }
        };
        Compare(masterWrld, padWrld, comparator).IsItm.ShouldBeTrue();
        Compare(masterWrld, liveDiffWrld, comparator).IsItm.ShouldBeFalse();

        // PACK.PKDT Flags (0x28B6_37DD: bit 1/5/11/14/15/16/19/22/24/25/26/28/30/31 ignored; bit 29 WearSleepOutfit live)
        // AND negative check: FO4 PACK.InterruptFlags is NOT masked (all 16 bits named in wbPKDTInterruptFlags).
        var packKey = MasterForm(0x000844);
        var masterPack = new Package(packKey, Fallout4Release.Fallout4)
        {
            Flags = Package.Flag.OffersServices,
            InterruptFlags = Package.InterruptFlag.HellosToPlayer
        };
        var padPack = new Package(packKey, Fallout4Release.Fallout4)
        {
            Flags = (Package.Flag)((uint)Package.Flag.OffersServices | 0xD749_C822u),
            InterruptFlags = Package.InterruptFlag.HellosToPlayer
        };
        var diffInterruptPack = new Package(packKey, Fallout4Release.Fallout4)
        {
            Flags = Package.Flag.OffersServices,
            InterruptFlags = (Package.InterruptFlag)((ushort)Package.InterruptFlag.HellosToPlayer | 0x0100)
        };
        Compare(masterPack, padPack, comparator).IsItm.ShouldBeTrue();
        Compare(masterPack, diffInterruptPack, comparator).IsItm.ShouldBeFalse();

        // RACE.VNAM EquipmentFlags (0x7FFF: bit 15+ ignored, bit 14 live)
        var raceKey = MasterForm(0x000845);
        Compare(
            new Race(raceKey, Fallout4Release.Fallout4) { EquipmentFlags = (EquipTypeFlag)0x0001u },
            new Race(raceKey, Fallout4Release.Fallout4) { EquipmentFlags = unchecked((EquipTypeFlag)0xFFFF_8001u) },
            comparator).IsItm.ShouldBeTrue();
        Compare(
            new Race(raceKey, Fallout4Release.Fallout4) { EquipmentFlags = (EquipTypeFlag)0x0001u },
            new Race(raceKey, Fallout4Release.Fallout4) { EquipmentFlags = (EquipTypeFlag)0x0000_4001u },
            comparator).IsItm.ShouldBeFalse();
    }

    // -------------------------------------------------------------------------
    // 6. Part B.3.3 & B.3.5: Hidden 'Unused' (ndUnused) vs Live Category D Unknown*
    // -------------------------------------------------------------------------

    [Fact]
    public void HiddenUnusedAndWbUnused_AreIgnored_WhileLiveUnknownFieldsRemainNonItm()
    {
        var comparator = CreateComparator();

        // LGTM: BOTH .Unused (ndUnused=True, FO4:8579) AND .Unknown (wbUnused(4), FO4:8584) ignored
        var lgtmKey = MasterForm(0x000850);
        Compare(
            new LightingTemplate(lgtmKey, Fallout4Release.Fallout4) { Unused = new byte[32], Unknown = 0 },
            new LightingTemplate(lgtmKey, Fallout4Release.Fallout4) { Unused = Enumerable.Repeat((byte)0xFF, 32).ToArray(), Unknown = 12345 },
            comparator).IsItm.ShouldBeTrue();

        // WEAP: .Unknown (wbFloat('Unused'), FO4:12856) IGNORED, while .Unknown2 & .Unknown3 are LIVE!
        var weapKey = MasterForm(0x000851);
        Compare(
            new Weapon(weapKey, Fallout4Release.Fallout4) { Unknown = 0.0f, Unknown2 = 1, Unknown3 = 2 },
            new Weapon(weapKey, Fallout4Release.Fallout4) { Unknown = 99.0f, Unknown2 = 1, Unknown3 = 2 },
            comparator).IsItm.ShouldBeTrue();
        Compare(
            new Weapon(weapKey, Fallout4Release.Fallout4) { Unknown = 0.0f, Unknown2 = 1, Unknown3 = 2 },
            new Weapon(weapKey, Fallout4Release.Fallout4) { Unknown = 0.0f, Unknown2 = 9, Unknown3 = 2 },
            comparator).IsItm.ShouldBeFalse();

        // IMAD: Unknown08/48..14/54 (ndUnused=True) IGNORED, while IMAD.Unknown (UInt64 Vignette counts) is LIVE!
        var imadKey = MasterForm(0x000852);
        var masterImad = new ImageSpaceAdapter(imadKey, Fallout4Release.Fallout4) { Unknown = 10UL };
        var unusedDiffImad = new ImageSpaceAdapter(imadKey, Fallout4Release.Fallout4)
        {
            Unknown = 10UL,
            Unknown08 = [new KeyFrame { Time = 1f, Value = 2f }],
            Unknown54 = [new KeyFrame { Time = 3f, Value = 4f }]
        };
        var liveDiffImad = new ImageSpaceAdapter(imadKey, Fallout4Release.Fallout4) { Unknown = 11UL };
        Compare(masterImad, unusedDiffImad, comparator).IsItm.ShouldBeTrue();
        Compare(masterImad, liveDiffImad, comparator).IsItm.ShouldBeFalse();

        // NPC_.NAM7 (ndUnused=True), NPC_.Unknown, NPC_.Unused IGNORED
        var npcKey = MasterForm(0x000853);
        Compare(
            new Npc(npcKey, Fallout4Release.Fallout4) { NAM7 = 1.0f, Unknown = 1, Unused = 2 },
            new Npc(npcKey, Fallout4Release.Fallout4) { NAM7 = 99.0f, Unknown = 99, Unused = 99 },
            comparator).IsItm.ShouldBeTrue();

        // WATR.DATA & WATR.GNAM (ndUnused=True) IGNORED
        var watrKey = MasterForm(0x000854);
        Compare(
            new Water(watrKey, Fallout4Release.Fallout4) { DATA = new byte[] { 1, 2 }, GNAM = new byte[] { 3, 4 } },
            new Water(watrKey, Fallout4Release.Fallout4) { DATA = new byte[] { 9, 8 }, GNAM = new byte[] { 7, 6 } },
            comparator).IsItm.ShouldBeTrue();

        // FURN.UsesSkill (wbUnused(1), FO4:6834) IGNORED
        var furnKey = MasterForm(0x000855);
        Compare(
            new Furniture(furnKey, Fallout4Release.Fallout4) { UsesSkill = null },
            new Furniture(furnKey, Fallout4Release.Fallout4) { UsesSkill = Skill.Alchemy },
            comparator).IsItm.ShouldBeTrue();

        // MGEF: MagicSkill (wbUnused(4), FO4:10045) & Unknown1 (wbUnused(2)) IGNORED;
        // Archetype.Association ignored for ValueModifier (no assoc item), LIVE for Damage (45)!
        var mgefKey = MasterForm(0x000856);
        var assocA = MasterForm(0x000910);
        var assocB = MasterForm(0x000911);
        Compare(
            new MagicEffect(mgefKey, Fallout4Release.Fallout4)
            {
                MagicSkill = assocA.ToLink<IActorValueInformationGetter>(),
                Unknown1 = 1,
                Archetype = new MagicEffectArchetype(MagicEffectArchetype.TypeEnum.ValueModifier) { Association = assocA.ToLink<IFallout4MajorRecordGetter>() }
            },
            new MagicEffect(mgefKey, Fallout4Release.Fallout4)
            {
                MagicSkill = assocB.ToLink<IActorValueInformationGetter>(),
                Unknown1 = 99,
                Archetype = new MagicEffectArchetype(MagicEffectArchetype.TypeEnum.ValueModifier) { Association = assocB.ToLink<IFallout4MajorRecordGetter>() }
            },
            comparator).IsItm.ShouldBeTrue();

        Compare(
            new MagicEffect(mgefKey, Fallout4Release.Fallout4)
            {
                Archetype = new MagicEffectArchetype(MagicEffectArchetype.TypeEnum.Damage) { Association = assocA.ToLink<IFallout4MajorRecordGetter>() }
            },
            new MagicEffect(mgefKey, Fallout4Release.Fallout4)
            {
                Archetype = new MagicEffectArchetype(MagicEffectArchetype.TypeEnum.Damage) { Association = assocB.ToLink<IFallout4MajorRecordGetter>() }
            },
            comparator).IsItm.ShouldBeFalse();

        // OMOD generic EnumProperty / StringProperty .Unused ignored across concrete enum instantiations
        var omodKey = MasterForm(0x000857);
        var masterOmod = new WeaponModification(omodKey, Fallout4Release.Fallout4);
        masterOmod.Properties.Add(new ObjectModEnumProperty<Weapon.Property> { Property = Weapon.Property.AttackDamage, EnumIntValue = 1, Unused = 0 });
        masterOmod.Properties.Add(new ObjectModStringProperty<Weapon.Property> { Property = Weapon.Property.AttackDamage, Value = "A", Unused = 0 });
        var targetOmod = new WeaponModification(omodKey, Fallout4Release.Fallout4);
        targetOmod.Properties.Add(new ObjectModEnumProperty<Weapon.Property> { Property = Weapon.Property.AttackDamage, EnumIntValue = 1, Unused = 0xDEADBEEF });
        targetOmod.Properties.Add(new ObjectModStringProperty<Weapon.Property> { Property = Weapon.Property.AttackDamage, Value = "A", Unused = 0xCAFEBABE });
        Compare(masterOmod, targetOmod, comparator).IsItm.ShouldBeTrue();

        // Live Category D negative checks: FACT.CrimeValues.WerewolfUnused, WTHR.UnknownColor, REFR.XBSD.Unknown (ignored!) vs REFR.Unknown (live!)
        var factKey = MasterForm(0x000858);
        Compare(
            new Faction(factKey, Fallout4Release.Fallout4) { CrimeValues = new CrimeValues { WerewolfUnused = 1 } },
            new Faction(factKey, Fallout4Release.Fallout4) { CrimeValues = new CrimeValues { WerewolfUnused = 2 } },
            comparator).IsItm.ShouldBeFalse();

        var refrKey = MasterForm(0x000859);
        Compare(
            new PlacedObject(refrKey, Fallout4Release.Fallout4) { Spline = new PlacedObjectSpline { Slack = 1f, Unknown = new byte[] { 1, 2 } } },
            new PlacedObject(refrKey, Fallout4Release.Fallout4) { Spline = new PlacedObjectSpline { Slack = 1f, Unknown = new byte[] { 9, 8 } } },
            comparator).IsItm.ShouldBeTrue();
        Compare(
            new PlacedObject(refrKey, Fallout4Release.Fallout4) { Unknown = 1 },
            new PlacedObject(refrKey, Fallout4Release.Fallout4) { Unknown = 2 },
            comparator).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void SyntheticVersioningAndDataTypeState_DifferingOnlyInMetadata_IsItm()
    {
        var comparator = CreateComparator();

        var lgtmKey = MasterForm(0x000860);
        Compare(
            new LightingTemplate(lgtmKey, Fallout4Release.Fallout4) { DATADataTypeState = LightingTemplate.DATADataType.Break0 },
            new LightingTemplate(lgtmKey, Fallout4Release.Fallout4) { DATADataTypeState = default },
            comparator).IsItm.ShouldBeTrue();

        var cellKey = MasterForm(0x000861);
        Compare(
            new Cell(cellKey, Fallout4Release.Fallout4) { Lighting = new CellLighting { Versioning = CellLighting.VersioningBreaks.Break0 } },
            new Cell(cellKey, Fallout4Release.Fallout4) { Lighting = new CellLighting { Versioning = default } },
            comparator).IsItm.ShouldBeTrue();
    }

    // -------------------------------------------------------------------------
    // 7. Part B.3.1: dfZeroSortKey CTDA Condition Parameter Slots
    // -------------------------------------------------------------------------

    [Fact]
    public void ConditionData_ZeroSortKeyAndDualViewSlots_IgnoreUnusedAndRedundantViews_WhileComparingLiveParams()
    {
        var comparator = CreateComparator();
        var perkKey = MasterForm(0x000870);
        var questA = MasterForm(0x000920);
        var questB = MasterForm(0x000921);

        // 1. ptNone function (GetWantBlocking): both slots are dfZeroSortKey + cpIgnore -> ignore *Number and *Record!
        var masterNone = new Perk(perkKey, Fallout4Release.Fallout4);
        masterNone.Conditions.Add(new ConditionFloat
        {
            Unknown1 = new byte[] { 0x00, 0x00, 0x00 },
            Data = new FunctionConditionData
            {
                Function = Condition.Function.GetWantBlocking,
                Unknown2 = 0,
                ParameterOneNumber = 0,
                ParameterOneRecord = FormKey.Null.ToLink<IFallout4MajorRecordGetter>(),
                ParameterTwoNumber = 0,
                ParameterTwoRecord = FormKey.Null.ToLink<IFallout4MajorRecordGetter>()
            }
        });
        var targetNone = new Perk(perkKey, Fallout4Release.Fallout4);
        targetNone.Conditions.Add(new ConditionFloat
        {
            Unknown1 = new byte[] { 0xAA, 0xBB, 0xCC },
            Data = new FunctionConditionData
            {
                Function = Condition.Function.GetWantBlocking,
                Unknown2 = 0x1234,
                ParameterOneNumber = 0x11223344,
                ParameterOneRecord = questA.ToLink<IFallout4MajorRecordGetter>(),
                ParameterTwoNumber = 0x55667788,
                ParameterTwoRecord = questB.ToLink<IFallout4MajorRecordGetter>()
            }
        });
        Compare(masterNone, targetNone, comparator).IsItm.ShouldBeTrue();

        // 2. ptString function (HasVMScript): raw int/record slots ignored, CIS1 ParameterOneString LIVE!
        var masterStr = new Perk(perkKey, Fallout4Release.Fallout4);
        masterStr.Conditions.Add(new ConditionFloat
        {
            Data = new FunctionConditionData
            {
                Function = Condition.Function.HasVMScript,
                ParameterOneNumber = 1,
                ParameterOneRecord = questA.ToLink<IFallout4MajorRecordGetter>(),
                ParameterOneString = "MyScript"
            }
        });
        var equivStr = new Perk(perkKey, Fallout4Release.Fallout4);
        equivStr.Conditions.Add(new ConditionFloat
        {
            Data = new FunctionConditionData
            {
                Function = Condition.Function.HasVMScript,
                ParameterOneNumber = 999,
                ParameterOneRecord = questB.ToLink<IFallout4MajorRecordGetter>(),
                ParameterOneString = "myscript"
            }
        });
        var diffStr = new Perk(perkKey, Fallout4Release.Fallout4);
        diffStr.Conditions.Add(new ConditionFloat
        {
            Data = new FunctionConditionData
            {
                Function = Condition.Function.HasVMScript,
                ParameterOneNumber = 1,
                ParameterOneString = "OtherScript"
            }
        });
        Compare(masterStr, equivStr, comparator).IsItm.ShouldBeTrue();
        Compare(masterStr, diffStr, comparator).IsItm.ShouldBeFalse();

        // 3. Dual-view FormID + Numeric function (GetStageDone: Param1=Quest [FormID], Param2=QuestStage [Integer]):
        //    - Differing raw ParameterOneNumber (different local master index) with SAME ParameterOneRecord -> ITM!
        //    - Differing bogus ParameterTwoRecord with SAME ParameterTwoNumber -> ITM!
        //    - Differing live ParameterOneRecord or live ParameterTwoNumber -> NON-ITM!
        var masterStage = new Perk(perkKey, Fallout4Release.Fallout4);
        masterStage.Conditions.Add(new ConditionFloat
        {
            Data = new FunctionConditionData
            {
                Function = Condition.Function.GetStageDone,
                ParameterOneNumber = 0x01000920,
                ParameterOneRecord = questA.ToLink<IFallout4MajorRecordGetter>(),
                ParameterTwoNumber = 10,
                ParameterTwoRecord = FormKey.Null.ToLink<IFallout4MajorRecordGetter>()
            }
        });
        var equivStage = new Perk(perkKey, Fallout4Release.Fallout4);
        equivStage.Conditions.Add(new ConditionFloat
        {
            Data = new FunctionConditionData
            {
                Function = Condition.Function.GetStageDone,
                ParameterOneNumber = 0x05000920, // Different raw local master index, SAME FormKey!
                ParameterOneRecord = questA.ToLink<IFallout4MajorRecordGetter>(),
                ParameterTwoNumber = 10,
                ParameterTwoRecord = questB.ToLink<IFallout4MajorRecordGetter>() // Bogus FormKey view ignored!
            }
        });
        var diffQuestStage = new Perk(perkKey, Fallout4Release.Fallout4);
        diffQuestStage.Conditions.Add(new ConditionFloat
        {
            Data = new FunctionConditionData
            {
                Function = Condition.Function.GetStageDone,
                ParameterOneRecord = questB.ToLink<IFallout4MajorRecordGetter>(),
                ParameterTwoNumber = 10
            }
        });
        var diffStageNum = new Perk(perkKey, Fallout4Release.Fallout4);
        diffStageNum.Conditions.Add(new ConditionFloat
        {
            Data = new FunctionConditionData
            {
                Function = Condition.Function.GetStageDone,
                ParameterOneRecord = questA.ToLink<IFallout4MajorRecordGetter>(),
                ParameterTwoNumber = 20
            }
        });
        Compare(masterStage, equivStage, comparator).IsItm.ShouldBeTrue();
        Compare(masterStage, diffQuestStage, comparator).IsItm.ShouldBeFalse();
        Compare(masterStage, diffStageNum, comparator).IsItm.ShouldBeFalse();
    }
}
