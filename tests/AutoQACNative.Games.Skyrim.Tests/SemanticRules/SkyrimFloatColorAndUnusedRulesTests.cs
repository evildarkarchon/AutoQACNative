using System.Buffers.Binary;
using System.Drawing;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Games.Skyrim.SemanticRules;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Shouldly;
using Xunit;

namespace AutoQACNative.Games.Skyrim.Tests.SemanticRules;

public sealed class SkyrimFloatColorAndUnusedRulesTests
{
    private static readonly ModKey MasterMod = ModKey.FromNameAndExtension("Skyrim.esm");
    private static readonly ModKey TargetMod = ModKey.FromNameAndExtension("Patch.esp");

    private static ISemanticRuleRegistry BuildRegistry()
    {
        var builder = new SemanticRuleRegistryBuilder();
        SkyrimFloatColorAndUnusedRules.Register(builder);
        return builder.Build();
    }

    private static CompiledSemanticItmComparator CreateComparator()
        => new(BuildRegistry());

    private static SemanticItmEvaluationResult Compare(
        ISkyrimMajorRecordGetter master,
        ISkyrimMajorRecordGetter target,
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
    public void Register_CoversAll37WbByteColors_AndAll6LiveWbByteRgba()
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
            // ICellLightingGetter (4)
            (typeof(ICellLightingGetter), nameof(ICellLightingGetter.AmbientColor)),
            (typeof(ICellLightingGetter), nameof(ICellLightingGetter.DirectionalColor)),
            (typeof(ICellLightingGetter), nameof(ICellLightingGetter.FogNearColor)),
            (typeof(ICellLightingGetter), nameof(ICellLightingGetter.FogFarColor)),
            // ICollisionLayerGetter (1)
            (typeof(ICollisionLayerGetter), nameof(ICollisionLayerGetter.DebugColor)),
            // IEffectShaderGetter (8)
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.FillColorKey1)),
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.FillColorKey2)),
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.FillColorKey3)),
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.EdgeEffectColor)),
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.ColorKey1)),
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.ColorKey2)),
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.ColorKey3)),
            (typeof(IEffectShaderGetter), nameof(IEffectShaderGetter.EdgeColor)),
            // ILightGetter (1)
            (typeof(ILightGetter), nameof(ILightGetter.Color)),
            // ILightingTemplateGetter (4)
            (typeof(ILightingTemplateGetter), nameof(ILightingTemplateGetter.AmbientColor)),
            (typeof(ILightingTemplateGetter), nameof(ILightingTemplateGetter.DirectionalColor)),
            (typeof(ILightingTemplateGetter), nameof(ILightingTemplateGetter.FogNearColor)),
            (typeof(ILightingTemplateGetter), nameof(ILightingTemplateGetter.FogFarColor)),
            // ILinkedReferenceColorGetter (2)
            (typeof(ILinkedReferenceColorGetter), nameof(ILinkedReferenceColorGetter.Start)),
            (typeof(ILinkedReferenceColorGetter), nameof(ILinkedReferenceColorGetter.End)),
            // IRegionGetter (1)
            (typeof(IRegionGetter), nameof(IRegionGetter.MapColor)),
            // IWaterGetter (3)
            (typeof(IWaterGetter), nameof(IWaterGetter.ShallowColor)),
            (typeof(IWaterGetter), nameof(IWaterGetter.DeepColor)),
            (typeof(IWaterGetter), nameof(IWaterGetter.ReflectionColor)),
            // IWeatherColorGetter (4)
            (typeof(IWeatherColorGetter), nameof(IWeatherColorGetter.Sunrise)),
            (typeof(IWeatherColorGetter), nameof(IWeatherColorGetter.Day)),
            (typeof(IWeatherColorGetter), nameof(IWeatherColorGetter.Sunset)),
            (typeof(IWeatherColorGetter), nameof(IWeatherColorGetter.Night)),
        ];

        expectedRgbIgnoreAlpha.Length.ShouldBe(37);
        foreach (var (type, prop) in expectedRgbIgnoreAlpha)
        {
            registry.GetPropertyRule(type, prop).ColorRule
                .ShouldBe(SemanticColorRuleKind.RgbIgnoreAlpha, $"{type.Name}.{prop} must be RgbIgnoreAlpha");
        }

        (Type GetterType, string PropertyName)[] expectedLiveRgba =
        [
            (typeof(IKeywordGetter), nameof(IKeywordGetter.Color)),
            (typeof(ILocationReferenceTypeGetter), nameof(ILocationReferenceTypeGetter.Color)),
            (typeof(IActionRecordGetter), nameof(IActionRecordGetter.Color)),
            (typeof(ILocationGetter), nameof(ILocationGetter.Color)),
            (typeof(IColorRecordGetter), nameof(IColorRecordGetter.Color)),
            (typeof(ITintLayerGetter), nameof(ITintLayerGetter.Color)),
            (typeof(IColorFrameGetter), nameof(IColorFrameGetter.Color)),
        ];

        foreach (var (type, prop) in expectedLiveRgba)
        {
            registry.GetPropertyRule(type, prop).ColorRule
                .ShouldBe(SemanticColorRuleKind.LiveRgba, $"{type.Name}.{prop} must be LiveRgba");
        }
    }

    [Fact]
    public void Register_NeverBlindsLiveUnusedOrLiveUnknownProperties()
    {
        var registry = BuildRegistry();

        // All 4 live *Unused* properties + live GetVATSBackTargetVisible FirstUnusedIntParameter
        // + all 58 live *Unknown* properties from Part A.3.5.1 / A.3.5.2.
        (Type GetterType, string PropertyName)[] mustRemainLive =
        [
            // 4 LIVE *Unused*
            (typeof(ICellNavmeshParentGetter), nameof(ICellNavmeshParentGetter.UnusedWorldspaceParent)),
            (typeof(INavigationMapInfoCellParentGetter), nameof(INavigationMapInfoCellParentGetter.Unused)),
            (typeof(IWaterGetter), nameof(IWaterGetter.UnusedNoisemaps)),
            (typeof(IWeaponGetter), nameof(IWeaponGetter.Unused)),
            // LIVE ConditionData ptReference misnamed FirstUnusedIntParameter
            (typeof(IGetVATSBackTargetVisibleConditionDataGetter), nameof(IGetVATSBackTargetVisibleConditionDataGetter.FirstUnusedIntParameter)),
            // 58 LIVE *Unknown*
            (typeof(IArmorAddonGetter), nameof(IArmorAddonGetter.Unknown)),
            (typeof(IArmorAddonGetter), nameof(IArmorAddonGetter.Unknown2)),
            (typeof(IBodyPartGetter), nameof(IBodyPartGetter.Unknown)),
            (typeof(ICellWaterVelocityGetter), nameof(ICellWaterVelocityGetter.Unknown)),
            (typeof(ICellWaterVelocityGetter), nameof(ICellWaterVelocityGetter.Unknown2)),
            (typeof(IClassGetter), nameof(IClassGetter.Unknown)),
            (typeof(IClassGetter), nameof(IClassGetter.Unknown2)),
            (typeof(ICrimeValuesGetter), nameof(ICrimeValuesGetter.Unknown)),
            (typeof(IDecalGetter), nameof(IDecalGetter.Unknown)),
            (typeof(IDestructableDataGetter), nameof(IDestructableDataGetter.Unknown)),
            (typeof(IDoorTriangleGetter), nameof(IDoorTriangleGetter.Unknown)),
            (typeof(IEdgeLinkGetter), nameof(IEdgeLinkGetter.Unknown)),
            (typeof(IImpactGetter), nameof(IImpactGetter.Unknown)),
            (typeof(IIndexedScriptFragmentGetter), nameof(IIndexedScriptFragmentGetter.Unknown)),
            (typeof(IIndexedScriptFragmentGetter), nameof(IIndexedScriptFragmentGetter.Unknown2)),
            (typeof(ILightDataGetter), nameof(ILightDataGetter.Unknown)),
            (typeof(ILinkedDoorGetter), nameof(ILinkedDoorGetter.Unknown)),
            (typeof(INavigationMapInfoGetter), nameof(INavigationMapInfoGetter.Unknown)),
            (typeof(INavigationMapInfoGetter), nameof(INavigationMapInfoGetter.Unknown2)),
            (typeof(INpcFaceMorphGetter), nameof(INpcFaceMorphGetter.Unknown)),
            (typeof(INpcFacePartsGetter), nameof(INpcFacePartsGetter.Unknown)),
            (typeof(IPackageGetter), nameof(IPackageGetter.Unknown)),
            (typeof(IPackageGetter), nameof(IPackageGetter.Unknown2)),
            (typeof(IPackageGetter), nameof(IPackageGetter.Unknown4)),
            (typeof(IPlacedObjectGetter), nameof(IPlacedObjectGetter.Unknown)),
            (typeof(IPlacedPrimitiveGetter), nameof(IPlacedPrimitiveGetter.Unknown)),
            (typeof(IQuestGetter), nameof(IQuestGetter.Unknown)),
            (typeof(IQuestScriptFragmentGetter), nameof(IQuestScriptFragmentGetter.Unknown)),
            (typeof(IQuestScriptFragmentGetter), nameof(IQuestScriptFragmentGetter.Unknown2)),
            (typeof(IQuestStageGetter), nameof(IQuestStageGetter.Unknown)),
            (typeof(IRaceGetter), nameof(IRaceGetter.Unknown)),
            (typeof(IRegionGrassGetter), nameof(IRegionGrassGetter.Unknown)),
            (typeof(IRegionObjectGetter), nameof(IRegionObjectGetter.Unknown)),
            (typeof(IRegionObjectGetter), nameof(IRegionObjectGetter.Unknown2)),
            (typeof(IRelationshipGetter), nameof(IRelationshipGetter.Unknown)),
            (typeof(IReverbParametersGetter), nameof(IReverbParametersGetter.Unknown)),
            (typeof(IScenePhaseFragmentGetter), nameof(IScenePhaseFragmentGetter.Unknown)),
            (typeof(ISoundLoopAndRumbleGetter), nameof(ISoundLoopAndRumbleGetter.Unknown)),
            (typeof(ISoundLoopAndRumbleGetter), nameof(ISoundLoopAndRumbleGetter.Unknown2)),
            (typeof(ISoundOutputAttenuationGetter), nameof(ISoundOutputAttenuationGetter.Unknown2)),
            (typeof(ISoundOutputDataGetter), nameof(ISoundOutputDataGetter.Unknown)),
            (typeof(ISpeedOverridesGetter), nameof(ISpeedOverridesGetter.Unknown)),
            (typeof(ITreeGetter), nameof(ITreeGetter.Unknown)),
            (typeof(IVendorValuesGetter), nameof(IVendorValuesGetter.Unknown)),
            (typeof(IVendorValuesGetter), nameof(IVendorValuesGetter.Unknown2)),
            (typeof(IWaterGetter), nameof(IWaterGetter.Unknown)),
            (typeof(IWaterGetter), nameof(IWaterGetter.Unknown2)),
            (typeof(IWaterGetter), nameof(IWaterGetter.Unknown4)),
            (typeof(IWaterGetter), nameof(IWaterGetter.Unknown5)),
            (typeof(IWaterGetter), nameof(IWaterGetter.Unknown6)),
            (typeof(IWaterGetter), nameof(IWaterGetter.Unknown7)),
            (typeof(IWaterVelocityGetter), nameof(IWaterVelocityGetter.Unknown)),
            (typeof(IWaterVelocityGetter), nameof(IWaterVelocityGetter.Unknown2)),
            (typeof(IWeaponDataGetter), nameof(IWeaponDataGetter.Unknown)),
            (typeof(IWeaponDataGetter), nameof(IWeaponDataGetter.Unknown2)),
            (typeof(IWeaponDataGetter), nameof(IWeaponDataGetter.Unknown3)),
            (typeof(IWeaponDataGetter), nameof(IWeaponDataGetter.Unknown4)),
            (typeof(IWeaponDataGetter), nameof(IWeaponDataGetter.Unknown5)),
        ];

        mustRemainLive.Length.ShouldBe(63);
        foreach (var (type, prop) in mustRemainLive)
        {
            registry.GetPropertyRule(type, prop).IsUnconditionallyIgnored
                .ShouldBeFalse($"{type.Name}.{prop} is LIVE in xEdit and must NOT be ignored");
        }
    }

    // -------------------------------------------------------------------------
    // 2. Part A.2.1: Angle Floats (wbFloatAngle)
    // -------------------------------------------------------------------------

    [Fact]
    public void PlacedObject_PlacementRotation_DegreeRoundingAndSignedZero_MatchesXEdit415s()
    {
        var comparator = CreateComparator();
        var formKey = MasterForm(0x000801);

        var master = new PlacedObject(formKey, SkyrimRelease.SkyrimSE)
        {
            Placement = new Placement
            {
                Position = new P3Float(10f, 20f, 30f),
                Rotation = new P3Float(0.0f, -0.0f, (float)(45.0 * Math.PI / 180.0))
            }
        };

        var equivalentTarget = new PlacedObject(formKey, SkyrimRelease.SkyrimSE)
        {
            Placement = new Placement
            {
                Position = new P3Float(10f, 20f, 30f),
                Rotation = new P3Float(0.0000001f, +0.0f, (float)(45.00002 * Math.PI / 180.0))
            }
        };

        // In live SSEEdit 4.1.5s, wbVec3PosRot(DATA) loses wbNormalizeRadians due to TwbFloatDef.AfterClone,
        // so 2*Pi (360.0000°) != 0.0000° and is NOT an ITM.
        var wrapped2PiTarget = new PlacedObject(formKey, SkyrimRelease.SkyrimSE)
        {
            Placement = new Placement
            {
                Position = new P3Float(10f, 20f, 30f),
                Rotation = new P3Float(2.0f * MathF.PI, +0.0f, (float)(45.0 * Math.PI / 180.0))
            }
        };

        var differentTarget = new PlacedObject(formKey, SkyrimRelease.SkyrimSE)
        {
            Placement = new Placement
            {
                Position = new P3Float(10f, 20f, 30f),
                Rotation = new P3Float(0.25f, 0.0f, (float)(45.0 * Math.PI / 180.0))
            }
        };

        Compare(master, equivalentTarget, comparator).IsItm.ShouldBeTrue();
        Compare(master, wrapped2PiTarget, comparator).IsItm.ShouldBeFalse();
        Compare(master, differentTarget, comparator).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void PlacedNpc_And_PlacedTrap_PlacementRotation_DegreeRounding_MatchesXEdit415s()
    {
        var comparator = CreateComparator();
        var npcKey = MasterForm(0x000802);
        var trapKey = MasterForm(0x000803);

        var masterNpc = new PlacedNpc(npcKey, SkyrimRelease.SkyrimSE)
        {
            Placement = new Placement { Rotation = new P3Float(0f, 0f, 0f) }
        };
        var targetNpc = new PlacedNpc(npcKey, SkyrimRelease.SkyrimSE)
        {
            Placement = new Placement { Rotation = new P3Float(0.0000001f, -0.0f, 0.0000004f) }
        };
        Compare(masterNpc, targetNpc, comparator).IsItm.ShouldBeTrue();

        var masterArrow = new PlacedArrow(trapKey, SkyrimRelease.SkyrimSE)
        {
            Placement = new Placement { Rotation = new P3Float(MathF.PI, 0f, 0f) }
        };
        var targetArrow = new PlacedArrow(trapKey, SkyrimRelease.SkyrimSE)
        {
            Placement = new Placement { Rotation = new P3Float(MathF.PI + 0.0000001f, 0.0000001f, -0.0f) }
        };
        Compare(masterArrow, targetArrow, comparator).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void PlacedObject_TeleportDestinationRotation_And_BodyPartGoreRotation_WrapAround_IsItm()
    {
        var comparator = CreateComparator();
        var refrKey = MasterForm(0x000804);
        var bptdKey = MasterForm(0x000805);

        var masterRefr = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
        {
            TeleportDestination = new TeleportDestination
            {
                Position = new P3Float(1f, 2f, 3f),
                Rotation = new P3Float(0f, -0.0f, MathF.PI)
            }
        };
        var targetRefr = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
        {
            TeleportDestination = new TeleportDestination
            {
                Position = new P3Float(1f, 2f, 3f),
                Rotation = new P3Float(2f * MathF.PI, +0.0f, -MathF.PI)
            }
        };
        Compare(masterRefr, targetRefr, comparator).IsItm.ShouldBeTrue();

        var masterBptd = new BodyPartData(bptdKey, SkyrimRelease.SkyrimSE);
        masterBptd.Parts.Add(new BodyPart { GoreRotation = new P3Float(0f, MathF.PI / 2f, 0f) });
        var targetBptd = new BodyPartData(bptdKey, SkyrimRelease.SkyrimSE);
        targetBptd.Parts.Add(new BodyPart { GoreRotation = new P3Float(2f * MathF.PI, -1.5f * MathF.PI, -0.0f) });
        Compare(masterBptd, targetBptd, comparator).IsItm.ShouldBeTrue();
    }

    [Fact]
    public void RagdollData_IgnoresUnusedPaddingBytes_AndNormalizesFloatAngles()
    {
        var comparator = CreateComparator();
        var formKey = MasterForm(0x000806);

        static byte[] BuildBone(byte boneId, byte pad1, byte pad2, byte pad3, float px, float py, float pz, float rx, float ry, float rz)
        {
            var buf = new byte[28];
            buf[0] = boneId;
            buf[1] = pad1;
            buf[2] = pad2;
            buf[3] = pad3;
            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(4, 4), px);
            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(8, 4), py);
            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(12, 4), pz);
            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(16, 4), rx);
            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(20, 4), ry);
            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(24, 4), rz);
            return buf;
        }

        var master = new PlacedObject(formKey, SkyrimRelease.SkyrimSE)
        {
            RagdollData = BuildBone(7, 0x00, 0x00, 0x00, 1.0f, 2.0f, 3.0f, 0.0f, -0.0f, MathF.PI)
        };
        var equivalent = new PlacedObject(formKey, SkyrimRelease.SkyrimSE)
        {
            RagdollData = BuildBone(7, 0xDE, 0xAD, 0xBE, 1.0f, 2.0f, 3.0f, 2f * MathF.PI, +0.0f, -MathF.PI)
        };
        var differentBone = new PlacedObject(formKey, SkyrimRelease.SkyrimSE)
        {
            RagdollData = BuildBone(8, 0x00, 0x00, 0x00, 1.0f, 2.0f, 3.0f, 0.0f, 0.0f, MathF.PI)
        };
        var differentRot = new PlacedObject(formKey, SkyrimRelease.SkyrimSE)
        {
            RagdollData = BuildBone(7, 0x00, 0x00, 0x00, 1.0f, 2.0f, 3.0f, 1.0f, 0.0f, MathF.PI)
        };

        Compare(master, equivalent, comparator).IsItm.ShouldBeTrue();
        Compare(master, differentBone, comparator).IsItm.ShouldBeFalse();
        Compare(master, differentRot, comparator).IsItm.ShouldBeFalse();
    }

    // -------------------------------------------------------------------------
    // 3. Part A.2.2 & A.2.3: Scaled/Clamped Floats & FloatColorChannel
    // -------------------------------------------------------------------------

    [Fact]
    public void VolumetricLighting_FloatColorChannel_ClampsValuesAboveOne_AvoidingWrapAround()
    {
        var comparator = CreateComparator();
        var formKey = MasterForm(0x000810);

        var master = new VolumetricLighting(formKey, SkyrimRelease.SkyrimSE)
        {
            ColorR = 1.0f,
            ColorG = 0.0f,
            ColorB = 0.5f
        };

        // 1.5f clamps to 255 (identical to 1.0f), -0.25f clamps to 0 (identical to 0.0f).
        var clampedEquivalent = new VolumetricLighting(formKey, SkyrimRelease.SkyrimSE)
        {
            ColorR = 1.5f,
            ColorG = -0.25f,
            ColorB = 0.5f
        };

        var differentChannel = new VolumetricLighting(formKey, SkyrimRelease.SkyrimSE)
        {
            ColorR = 0.8f,
            ColorG = 0.0f,
            ColorB = 0.5f
        };

        Compare(master, clampedEquivalent, comparator).IsItm.ShouldBeTrue();
        Compare(master, differentChannel, comparator).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void PlacedPrimitive_UnknownAlphaChannel_IsLiveFloatColorChannel_AndBoundsRoundsToFourDigits()
    {
        var comparator = CreateComparator();
        var formKey = MasterForm(0x000811);

        var master = new PlacedObject(formKey, SkyrimRelease.SkyrimSE)
        {
            Primitive = new PlacedPrimitive
            {
                Bounds = new P3Float(2.00001f, 4.0f, 6.0f),
                Color = Color.FromArgb(255, 100, 150, 200),
                Unknown = 1.0f
            }
        };

        var clampedEquivalent = new PlacedObject(formKey, SkyrimRelease.SkyrimSE)
        {
            Primitive = new PlacedPrimitive
            {
                Bounds = new P3Float(2.00004f, 4.0f, 6.0f),
                Color = Color.FromArgb(255, 100, 150, 200),
                Unknown = 1.5f
            }
        };

        var differentAlpha = new PlacedObject(formKey, SkyrimRelease.SkyrimSE)
        {
            Primitive = new PlacedPrimitive
            {
                Bounds = new P3Float(2.00001f, 4.0f, 6.0f),
                Color = Color.FromArgb(255, 100, 150, 200),
                Unknown = 0.5f
            }
        };

        Compare(master, clampedEquivalent, comparator).IsItm.ShouldBeTrue();
        Compare(master, differentAlpha, comparator).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void PlacedObject_ScaleClamping_RadiusRounding_And_ImageSpaceEnamColorClamping()
    {
        var comparator = CreateComparator();
        var refrKey = MasterForm(0x000812);
        var imgsKey = MasterForm(0x000813);

        var masterRefr = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
        {
            Scale = 10.0f,
            Radius = 5.121f
        };
        var clampedRefr = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
        {
            Scale = 15.0f,
            Radius = 5.124f
        };
        var differentScaleRefr = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
        {
            Scale = 9.0f,
            Radius = 5.121f
        };

        Compare(masterRefr, clampedRefr, comparator).IsItm.ShouldBeTrue();
        Compare(masterRefr, differentScaleRefr, comparator).IsItm.ShouldBeFalse();

        var enamA = new byte[56];
        var enamB = new byte[56];
        var enamDiffHdr = new byte[56];
        BinaryPrimitives.WriteSingleLittleEndian(enamA.AsSpan(0, 4), 1.5f);
        BinaryPrimitives.WriteSingleLittleEndian(enamB.AsSpan(0, 4), 1.5f);
        BinaryPrimitives.WriteSingleLittleEndian(enamDiffHdr.AsSpan(0, 4), 2.5f);
        // Float index 11 (offset 44) is Tint.Color.R (wbFloatColors)
        BinaryPrimitives.WriteSingleLittleEndian(enamA.AsSpan(44, 4), 1.0f);
        BinaryPrimitives.WriteSingleLittleEndian(enamB.AsSpan(44, 4), 1.75f);
        BinaryPrimitives.WriteSingleLittleEndian(enamDiffHdr.AsSpan(44, 4), 1.0f);

        var masterImgs = new ImageSpace(imgsKey, SkyrimRelease.SkyrimSE) { ENAM = enamA };
        var equivalentImgs = new ImageSpace(imgsKey, SkyrimRelease.SkyrimSE) { ENAM = enamB };
        var differentImgs = new ImageSpace(imgsKey, SkyrimRelease.SkyrimSE) { ENAM = enamDiffHdr };

        Compare(masterImgs, equivalentImgs, comparator).IsItm.ShouldBeTrue();
        Compare(masterImgs, differentImgs, comparator).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Light_And_MovementType_ScaledAndClampedFloats_FollowXEditRules()
    {
        var comparator = CreateComparator();
        var lightKey = MasterForm(0x000814);
        var movtKey = MasterForm(0x000815);

        var masterLight = new Light(lightKey, SkyrimRelease.SkyrimSE)
        {
            FOV = 160.0f,
            FadeValue = 10.0f,
            FlickerPeriod = 100.0001f,
            Weight = 1.23451f
        };
        var equivalentLight = new Light(lightKey, SkyrimRelease.SkyrimSE)
        {
            FOV = 180.0f,
            FadeValue = 12.5f,
            FlickerPeriod = 100.0004f,
            Weight = 1.23454f
        };
        var differentLight = new Light(lightKey, SkyrimRelease.SkyrimSE)
        {
            FOV = 90.0f,
            FadeValue = 10.0f,
            FlickerPeriod = 100.0001f,
            Weight = 1.23451f
        };

        Compare(masterLight, equivalentLight, comparator).IsItm.ShouldBeTrue();
        Compare(masterLight, differentLight, comparator).IsItm.ShouldBeFalse();

        // MOVT RotateInPlaceWalk uses scale 180/pi WITHOUT [0,360) wrap (0 vs 2*pi is NOT ITM in SSE!).
        var masterMovt = new MovementType(movtKey, SkyrimRelease.SkyrimSE)
        {
            LeftWalk = 10.121f,
            RotateInPlaceWalk = 0.0f
        };
        var roundedMovt = new MovementType(movtKey, SkyrimRelease.SkyrimSE)
        {
            LeftWalk = 10.124f,
            RotateInPlaceWalk = 0.0f
        };
        var twoPiMovt = new MovementType(movtKey, SkyrimRelease.SkyrimSE)
        {
            LeftWalk = 10.121f,
            RotateInPlaceWalk = 2.0f * MathF.PI
        };

        Compare(masterMovt, roundedMovt, comparator).IsItm.ShouldBeTrue();
        Compare(masterMovt, twoPiMovt, comparator).IsItm.ShouldBeFalse();
    }

    // -------------------------------------------------------------------------
    // 4. Part A.3.1.2 & A.8.2: wbByteColors (RgbIgnoreAlpha) vs Live RGBA
    // -------------------------------------------------------------------------

    [Fact]
    public void WbByteColors_DifferingOnlyInAlpha_IsItm_WhileDifferingInRgb_IsNotItm()
    {
        var comparator = CreateComparator();
        var lightKey = MasterForm(0x000820);
        var actiKey = MasterForm(0x000821);
        var watrKey = MasterForm(0x000822);
        var lgtmKey = MasterForm(0x000823);

        // Light.Color
        var masterLight = new Light(lightKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0x00, 0x11, 0x22, 0x33) };
        var alphaLight = new Light(lightKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0xFF, 0x11, 0x22, 0x33) };
        var rgbLight = new Light(lightKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0x00, 0x11, 0x22, 0x34) };
        Compare(masterLight, alphaLight, comparator).IsItm.ShouldBeTrue();
        Compare(masterLight, rgbLight, comparator).IsItm.ShouldBeFalse();

        // Activator.MarkerColor
        var masterActi = new Mutagen.Bethesda.Skyrim.Activator(actiKey, SkyrimRelease.SkyrimSE) { MarkerColor = Color.FromArgb(0x00, 0xAA, 0xBB, 0xCC) };
        var alphaActi = new Mutagen.Bethesda.Skyrim.Activator(actiKey, SkyrimRelease.SkyrimSE) { MarkerColor = Color.FromArgb(0x7F, 0xAA, 0xBB, 0xCC) };
        Compare(masterActi, alphaActi, comparator).IsItm.ShouldBeTrue();

        // Water.ShallowColor / DeepColor / ReflectionColor
        var masterWater = new Water(watrKey, SkyrimRelease.SkyrimSE)
        {
            ShallowColor = Color.FromArgb(0x00, 10, 20, 30),
            DeepColor = Color.FromArgb(0x00, 40, 50, 60),
            ReflectionColor = Color.FromArgb(0x00, 70, 80, 90)
        };
        var alphaWater = new Water(watrKey, SkyrimRelease.SkyrimSE)
        {
            ShallowColor = Color.FromArgb(0xFF, 10, 20, 30),
            DeepColor = Color.FromArgb(0xCC, 40, 50, 60),
            ReflectionColor = Color.FromArgb(0x55, 70, 80, 90)
        };
        Compare(masterWater, alphaWater, comparator).IsItm.ShouldBeTrue();

        // LightingTemplate.DirectionalAmbientColors (DALC -> IAmbientColorsGetter)
        var masterLgtm = new LightingTemplate(lgtmKey, SkyrimRelease.SkyrimSE)
        {
            DirectionalAmbientColors = new AmbientColors
            {
                DirectionalXPlus = Color.FromArgb(0x00, 1, 2, 3),
                Specular = Color.FromArgb(0x00, 4, 5, 6)
            }
        };
        var alphaLgtm = new LightingTemplate(lgtmKey, SkyrimRelease.SkyrimSE)
        {
            DirectionalAmbientColors = new AmbientColors
            {
                DirectionalXPlus = Color.FromArgb(0xFF, 1, 2, 3),
                Specular = Color.FromArgb(0xAA, 4, 5, 6)
            }
        };
        var rgbLgtm = new LightingTemplate(lgtmKey, SkyrimRelease.SkyrimSE)
        {
            DirectionalAmbientColors = new AmbientColors
            {
                DirectionalXPlus = Color.FromArgb(0x00, 9, 2, 3),
                Specular = Color.FromArgb(0x00, 4, 5, 6)
            }
        };
        Compare(masterLgtm, alphaLgtm, comparator).IsItm.ShouldBeTrue();
        Compare(masterLgtm, rgbLgtm, comparator).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void FloraAndFurniture_PnamByteColors_IgnoreByte3_AndCompareRgb()
    {
        var comparator = CreateComparator();
        var florKey = MasterForm(0x000824);
        var furnKey = MasterForm(0x000825);

        var masterFlor = new Flora(florKey, SkyrimRelease.SkyrimSE) { PNAM = new byte[] { 0x10, 0x20, 0x30, 0x00 } };
        var alphaFlor = new Flora(florKey, SkyrimRelease.SkyrimSE) { PNAM = new byte[] { 0x10, 0x20, 0x30, 0xFF } };
        var rgbFlor = new Flora(florKey, SkyrimRelease.SkyrimSE) { PNAM = new byte[] { 0x11, 0x20, 0x30, 0x00 } };

        Compare(masterFlor, alphaFlor, comparator).IsItm.ShouldBeTrue();
        Compare(masterFlor, rgbFlor, comparator).IsItm.ShouldBeFalse();

        var masterFurn = new Furniture(furnKey, SkyrimRelease.SkyrimSE) { PNAM = new byte[] { 0x40, 0x50, 0x60, 0x00 } };
        var alphaFurn = new Furniture(furnKey, SkyrimRelease.SkyrimSE) { PNAM = new byte[] { 0x40, 0x50, 0x60, 0xEE } };
        var rgbFurn = new Furniture(furnKey, SkyrimRelease.SkyrimSE) { PNAM = new byte[] { 0x40, 0x51, 0x60, 0x00 } };

        Compare(masterFurn, alphaFurn, comparator).IsItm.ShouldBeTrue();
        Compare(masterFurn, rgbFurn, comparator).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void LiveRgbaColors_DifferingOnlyInAlpha_AreNotItm()
    {
        var comparator = CreateComparator();

        // 1. KYWD
        var kwKey = MasterForm(0x000830);
        Compare(
            new Keyword(kwKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0x00, 10, 20, 30) },
            new Keyword(kwKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0xFF, 10, 20, 30) },
            comparator).IsItm.ShouldBeFalse();

        // 2. LCRT
        var lcrtKey = MasterForm(0x000831);
        Compare(
            new LocationReferenceType(lcrtKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0x00, 10, 20, 30) },
            new LocationReferenceType(lcrtKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0xFF, 10, 20, 30) },
            comparator).IsItm.ShouldBeFalse();

        // 3. AACT
        var aactKey = MasterForm(0x000832);
        Compare(
            new ActionRecord(aactKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0x00, 10, 20, 30) },
            new ActionRecord(aactKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0xFF, 10, 20, 30) },
            comparator).IsItm.ShouldBeFalse();

        // 4. LCTN
        var lctnKey = MasterForm(0x000833);
        Compare(
            new Location(lctnKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0x00, 10, 20, 30) },
            new Location(lctnKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0xFF, 10, 20, 30) },
            comparator).IsItm.ShouldBeFalse();

        // 5. CLFM
        var clfmKey = MasterForm(0x000834);
        Compare(
            new ColorRecord(clfmKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0x00, 10, 20, 30) },
            new ColorRecord(clfmKey, SkyrimRelease.SkyrimSE) { Color = Color.FromArgb(0xFF, 10, 20, 30) },
            comparator).IsItm.ShouldBeFalse();

        // 6. NPC_.TINC (ITintLayerGetter.Color)
        var npcKey = MasterForm(0x000835);
        var masterNpc = new Npc(npcKey, SkyrimRelease.SkyrimSE);
        masterNpc.TintLayers.Add(new TintLayer { Color = Color.FromArgb(0x00, 10, 20, 30) });
        var targetNpc = new Npc(npcKey, SkyrimRelease.SkyrimSE);
        targetNpc.TintLayers.Add(new TintLayer { Color = Color.FromArgb(0xFF, 10, 20, 30) });
        Compare(masterNpc, targetNpc, comparator).IsItm.ShouldBeFalse();

        // 7. IMAD TintColor (IColorFrameGetter.Color wbFloatRGBA)
        var imadKey = MasterForm(0x000836);
        var masterImad = new ImageSpaceAdapter(imadKey, SkyrimRelease.SkyrimSE)
        {
            TintColor = [new ColorFrame { Time = 0f, Color = Color.FromArgb(0x00, 10, 20, 30) }]
        };
        var targetImad = new ImageSpaceAdapter(imadKey, SkyrimRelease.SkyrimSE)
        {
            TintColor = [new ColorFrame { Time = 0f, Color = Color.FromArgb(0xFF, 10, 20, 30) }]
        };
        Compare(masterImad, targetImad, comparator).IsItm.ShouldBeFalse();
    }

    // -------------------------------------------------------------------------
    // 5. Part A.3.1.1 & A.3.4: FlagMask & Composite Byte Masks
    // -------------------------------------------------------------------------

    [Fact]
    public void FlagMask_IgnoresPaddingAndUnnamedBits_WhileComparingLiveBits()
    {
        var comparator = CreateComparator();

        // BodyTemplate.Flags (low 8 bits live, upper 24 bits wbUnused(3))
        var armoKey = MasterForm(0x000840);
        var masterArmo = new Armor(armoKey, SkyrimRelease.SkyrimSE)
        {
            BodyTemplate = new BodyTemplate { Flags = BodyTemplate.Flag.ModulatesVoice }
        };
        var padArmo = new Armor(armoKey, SkyrimRelease.SkyrimSE)
        {
            BodyTemplate = new BodyTemplate { Flags = unchecked((BodyTemplate.Flag)0xAB00_0001) }
        };
        var diffArmo = new Armor(armoKey, SkyrimRelease.SkyrimSE)
        {
            BodyTemplate = new BodyTemplate { Flags = BodyTemplate.Flag.NonPlayable }
        };
        Compare(masterArmo, padArmo, comparator).IsItm.ShouldBeTrue();
        Compare(masterArmo, diffArmo, comparator).IsItm.ShouldBeFalse();

        // WorldspaceParent.Flags (0x5F: bit 5 UseImageSpaceData ignored; bit 6 UseSkyCell live)
        var wrldKey = MasterForm(0x000841);
        var masterWrld = new Worldspace(wrldKey, SkyrimRelease.SkyrimSE)
        {
            Flags = Worldspace.Flag.SmallWorld,
            Parent = new WorldspaceParent { Flags = WorldspaceParent.Flag.UseLandData }
        };
        var padWrld = new Worldspace(wrldKey, SkyrimRelease.SkyrimSE)
        {
            // Bit 2 (0x04) unnamed on WRLD.DATA; bit 5 (0x20 UseImageSpaceData) unnamed in xEdit WRLD.PNAM
            Flags = (Worldspace.Flag)((byte)Worldspace.Flag.SmallWorld | 0x04),
            Parent = new WorldspaceParent { Flags = WorldspaceParent.Flag.UseLandData | WorldspaceParent.Flag.UseImageSpaceData }
        };
        var liveDiffWrld = new Worldspace(wrldKey, SkyrimRelease.SkyrimSE)
        {
            Flags = Worldspace.Flag.SmallWorld,
            Parent = new WorldspaceParent { Flags = WorldspaceParent.Flag.UseLandData | WorldspaceParent.Flag.UseSkyCell }
        };
        Compare(masterWrld, padWrld, comparator).IsItm.ShouldBeTrue();
        Compare(masterWrld, liveDiffWrld, comparator).IsItm.ShouldBeFalse();

        // Package.InterruptFlags (0x02FF: bit 8 ignored, bit 9 WorldInteractions live)
        var packKey = MasterForm(0x000842);
        var masterPack = new Package(packKey, SkyrimRelease.SkyrimSE)
        {
            InterruptFlags = Package.InterruptFlag.HellosToPlayer
        };
        var padPack = new Package(packKey, SkyrimRelease.SkyrimSE)
        {
            InterruptFlags = (Package.InterruptFlag)((ushort)Package.InterruptFlag.HellosToPlayer | 0x8500)
        };
        var liveDiffPack = new Package(packKey, SkyrimRelease.SkyrimSE)
        {
            InterruptFlags = Package.InterruptFlag.HellosToPlayer | Package.InterruptFlag.WorldInteractions
        };
        Compare(masterPack, padPack, comparator).IsItm.ShouldBeTrue();
        Compare(masterPack, liveDiffPack, comparator).IsItm.ShouldBeFalse();

        // EffectShader.Unknown (byte 0 live, bytes 1..3 wbUnused(3)) & SceneGraphEmitDepthLimit (low 16b live, upper 16b wbUnused(2))
        var efshKey = MasterForm(0x000843);
        var masterEfsh = new EffectShader(efshKey, SkyrimRelease.SkyrimSE)
        {
            Unknown = 0x0000_0005,
            SceneGraphEmitDepthLimit = 0x0000_0010u
        };
        var padEfsh = new EffectShader(efshKey, SkyrimRelease.SkyrimSE)
        {
            Unknown = unchecked((int)0xDEAD_BE05),
            SceneGraphEmitDepthLimit = 0xBEEF_0010u
        };
        var liveDiffEfsh = new EffectShader(efshKey, SkyrimRelease.SkyrimSE)
        {
            Unknown = 0x0000_0006,
            SceneGraphEmitDepthLimit = 0x0000_0010u
        };
        Compare(masterEfsh, padEfsh, comparator).IsItm.ShouldBeTrue();
        Compare(masterEfsh, liveDiffEfsh, comparator).IsItm.ShouldBeFalse();

        // CellGrid.Flags (0x0F: bits 4..31 ignored)
        var cellKey = MasterForm(0x000844);
        var masterCell = new Cell(cellKey, SkyrimRelease.SkyrimSE)
        {
            Grid = new CellGrid { Point = new P2Int(1, 2), Flags = (CellGrid.Flag)0x01 }
        };
        var padCell = new Cell(cellKey, SkyrimRelease.SkyrimSE)
        {
            Grid = new CellGrid { Point = new P2Int(1, 2), Flags = unchecked((CellGrid.Flag)0xFF00_00F1) }
        };
        var liveDiffCell = new Cell(cellKey, SkyrimRelease.SkyrimSE)
        {
            Grid = new CellGrid { Point = new P2Int(1, 2), Flags = (CellGrid.Flag)0x02 }
        };
        Compare(masterCell, padCell, comparator).IsItm.ShouldBeTrue();
        Compare(masterCell, liveDiffCell, comparator).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void CompositeMasks_WaterUnknown3_And_RaceAvailableMorphs_IgnoreUnusedBitsAndCompareLivePayload()
    {
        var comparator = CreateComparator();

        // Water.Unknown3: byte 0 (Texture Blend) LIVE, bytes 1..3 wbUnused(3) IGNORED, bytes 4..19 (4 floats) LIVE.
        var watrKey = MasterForm(0x000845);
        static byte[] BuildWaterUnknown3(byte blend, byte p1, byte p2, byte p3, float f0)
        {
            var buf = new byte[20];
            buf[0] = blend;
            buf[1] = p1;
            buf[2] = p2;
            buf[3] = p3;
            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(4, 4), f0);
            return buf;
        }

        var masterWater = new Water(watrKey, SkyrimRelease.SkyrimSE) { Unknown3 = BuildWaterUnknown3(0x0A, 0x00, 0x00, 0x00, 0.5f) };
        var padWater = new Water(watrKey, SkyrimRelease.SkyrimSE) { Unknown3 = BuildWaterUnknown3(0x0A, 0xDE, 0xAD, 0xBF, 0.5f) };
        var diffBlendWater = new Water(watrKey, SkyrimRelease.SkyrimSE) { Unknown3 = BuildWaterUnknown3(0x0B, 0x00, 0x00, 0x00, 0.5f) };
        var diffFloatWater = new Water(watrKey, SkyrimRelease.SkyrimSE) { Unknown3 = BuildWaterUnknown3(0x0A, 0x00, 0x00, 0x00, 0.75f) };

        Compare(masterWater, padWater, comparator).IsItm.ShouldBeTrue();
        Compare(masterWater, diffBlendWater, comparator).IsItm.ShouldBeFalse();
        Compare(masterWater, diffFloatWater, comparator).IsItm.ShouldBeFalse();

        // Race.HeadData.Male.AvailableMorphs: Brow masks u32 & 0x001FFFFF; Eye masks byte 4 & 0x7F.
        var raceKey = MasterForm(0x000846);
        var browMaster = new byte[32];
        var browPad = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(browMaster, 0x0010_0001u);
        BinaryPrimitives.WriteUInt32LittleEndian(browPad, 0xFFE0_0001u | 0x0010_0001u);

        var eyeMaster = new byte[32];
        var eyePad = new byte[32];
        eyeMaster[4] = 0x7F;
        eyePad[4] = 0xFF; // bit 7 is unnamed in wbEyesMorphFlags02

        var masterRace = new Race(raceKey, SkyrimRelease.SkyrimSE)
        {
            HeadData = new GenderedItem<HeadData?>(
                new HeadData
                {
                    AvailableMorphs = new AvailableMorphs
                    {
                        Brow = new Morph { Data = browMaster },
                        Eye = new Morph { Data = eyeMaster }
                    }
                },
                null)
        };
        var padRace = new Race(raceKey, SkyrimRelease.SkyrimSE)
        {
            HeadData = new GenderedItem<HeadData?>(
                new HeadData
                {
                    AvailableMorphs = new AvailableMorphs
                    {
                        Brow = new Morph { Data = browPad },
                        Eye = new Morph { Data = eyePad }
                    }
                },
                null)
        };
        Compare(masterRace, padRace, comparator).IsItm.ShouldBeTrue();
    }

    // -------------------------------------------------------------------------
    // 6. Part A.3.1.3, A.3.2, A.3.5: Unused Ignored vs Live Unknown* Preserved
    // -------------------------------------------------------------------------

    [Fact]
    public void UnusedAndLiteralUnused_Ignored_WhileLiveUnknownAndLiveUnused_PreventItm()
    {
        var comparator = CreateComparator();

        // Literal 'Unused': LGTM.AmbientColors (DATA) ignored, while LGTM.DirectionalAmbientColors (DALC) is LIVE.
        var lgtmKey = MasterForm(0x000850);
        var masterLgtm = new LightingTemplate(lgtmKey, SkyrimRelease.SkyrimSE)
        {
            AmbientColors = new AmbientColors { DirectionalXPlus = Color.FromArgb(255, 1, 2, 3) },
            Unknown = 100
        };
        var diffUnusedLgtm = new LightingTemplate(lgtmKey, SkyrimRelease.SkyrimSE)
        {
            AmbientColors = new AmbientColors { DirectionalXPlus = Color.FromArgb(255, 99, 88, 77) },
            Unknown = 999
        };
        Compare(masterLgtm, diffUnusedLgtm, comparator).IsItm.ShouldBeTrue();

        // SOPM: CNAM (wbUnused) ignored, while FNAM (wbUnknown) is LIVE;
        // SoundOutputAttenuation.Unknown (wbUnused(4)) ignored, while Unknown2 (wbByteArray(3)) is LIVE!
        var sopmKey = MasterForm(0x000851);
        var masterSopm = new SoundOutputModel(sopmKey, SkyrimRelease.SkyrimSE)
        {
            CNAM = new byte[] { 0x01, 0x02 },
            FNAM = new byte[] { 0xAA, 0xBB },
            Attenuation = new SoundOutputAttenuation { Unknown = 1, Unknown2 = new byte[] { 1, 2, 3 } }
        };
        var diffUnusedSopm = new SoundOutputModel(sopmKey, SkyrimRelease.SkyrimSE)
        {
            CNAM = new byte[] { 0xFF, 0xEE },
            FNAM = new byte[] { 0xAA, 0xBB },
            Attenuation = new SoundOutputAttenuation { Unknown = 9999, Unknown2 = new byte[] { 1, 2, 3 } }
        };
        var diffLiveUnknown2Sopm = new SoundOutputModel(sopmKey, SkyrimRelease.SkyrimSE)
        {
            CNAM = new byte[] { 0x01, 0x02 },
            FNAM = new byte[] { 0xAA, 0xBB },
            Attenuation = new SoundOutputAttenuation { Unknown = 1, Unknown2 = new byte[] { 1, 2, 4 } }
        };
        Compare(masterSopm, diffUnusedSopm, comparator).IsItm.ShouldBeTrue();
        Compare(masterSopm, diffLiveUnknown2Sopm, comparator).IsItm.ShouldBeFalse();

        // WEAP: WeaponData.Unused/Unused2 ignored, while Weapon.Unused (NNAM) and WeaponData.Unknown2 (Fire Rate) are LIVE!
        var weapKey = MasterForm(0x000852);
        var masterWeap = new Weapon(weapKey, SkyrimRelease.SkyrimSE)
        {
            Unused = new byte[] { (byte)'A', 0 },
            Data = new WeaponData { Unused = new byte[] { 0, 0, 0 }, Unused2 = 0, Unknown2 = 100 }
        };
        var diffUnusedWeap = new Weapon(weapKey, SkyrimRelease.SkyrimSE)
        {
            Unused = new byte[] { (byte)'A', 0 },
            Data = new WeaponData { Unused = new byte[] { 1, 2, 3 }, Unused2 = 42, Unknown2 = 100 }
        };
        var diffLiveNnamWeap = new Weapon(weapKey, SkyrimRelease.SkyrimSE)
        {
            Unused = new byte[] { (byte)'B', 0 },
            Data = new WeaponData { Unused = new byte[] { 0, 0, 0 }, Unused2 = 0, Unknown2 = 100 }
        };
        var diffLiveFireRateWeap = new Weapon(weapKey, SkyrimRelease.SkyrimSE)
        {
            Unused = new byte[] { (byte)'A', 0 },
            Data = new WeaponData { Unused = new byte[] { 0, 0, 0 }, Unused2 = 0, Unknown2 = 200 }
        };
        Compare(masterWeap, diffUnusedWeap, comparator).IsItm.ShouldBeTrue();
        Compare(masterWeap, diffLiveNnamWeap, comparator).IsItm.ShouldBeFalse();
        Compare(masterWeap, diffLiveFireRateWeap, comparator).IsItm.ShouldBeFalse();

        // MGEF Archetype Association: ignored when archetype has no associated item (ValueModifier), live on Light archetype.
        var mgefKey = MasterForm(0x000853);
        var masterMgefNoAssoc = new MagicEffect(mgefKey, SkyrimRelease.SkyrimSE)
        {
            Archetype = new MagicEffectArchetype(MagicEffectArchetype.TypeEnum.ValueModifier)
            {
                Association = MasterForm(0x000001).ToLink<ISkyrimMajorRecordGetter>()
            }
        };
        var targetMgefNoAssoc = new MagicEffect(mgefKey, SkyrimRelease.SkyrimSE)
        {
            Archetype = new MagicEffectArchetype(MagicEffectArchetype.TypeEnum.ValueModifier)
            {
                Association = MasterForm(0x000002).ToLink<ISkyrimMajorRecordGetter>()
            }
        };
        Compare(masterMgefNoAssoc, targetMgefNoAssoc, comparator).IsItm.ShouldBeTrue();

        var masterMgefLight = new MagicEffect(mgefKey, SkyrimRelease.SkyrimSE)
        {
            Archetype = new MagicEffectLightArchetype
            {
                Association = MasterForm(0x000001).ToLink<ILightGetter>()
            }
        };
        var targetMgefLight = new MagicEffect(mgefKey, SkyrimRelease.SkyrimSE)
        {
            Archetype = new MagicEffectLightArchetype
            {
                Association = MasterForm(0x000002).ToLink<ILightGetter>()
            }
        };
        Compare(masterMgefLight, targetMgefLight, comparator).IsItm.ShouldBeFalse();

        // Synthetic *DataTypeState ignored (esOptionalAndMissing)
        var statKey = MasterForm(0x000854);
        var masterStat = new Static(statKey, SkyrimRelease.SkyrimSE)
        {
            DNAMDataTypeState = Static.DNAMDataType.Break0,
            Unused = new byte[] { 0, 0, 0 }
        };
        var targetStat = new Static(statKey, SkyrimRelease.SkyrimSE)
        {
            DNAMDataTypeState = default,
            Unused = new byte[] { 9, 8, 7 }
        };
        Compare(masterStat, targetStat, comparator).IsItm.ShouldBeTrue();
    }

    // -------------------------------------------------------------------------
    // 7. Part A.3.3: dfZeroSortKey CTDA Unused Parameters & ZeroSortKeyBytes
    // -------------------------------------------------------------------------

    [Fact]
    public void ConditionData_ZeroSortKeyUnusedParameters_Ignored_WhileLiveGetVATSBackTargetVisible_IsCompared()
    {
        var comparator = CreateComparator();
        var perkKey = MasterForm(0x000860);

        // Standard CTDA unused int/string params + Condition.Unknown1/Unknown2 + VATS Unused -> ITM
        var masterPerk = new Perk(perkKey, SkyrimRelease.SkyrimSE);
        masterPerk.Conditions.Add(new ConditionFloat
        {
            Unknown1 = new byte[] { 0, 0, 0 },
            Unknown2 = 0,
            Data = new GetDeadConditionData
            {
                FirstUnusedIntParameter = 1,
                FirstUnusedStringParameter = "garbage-a",
                SecondUnusedIntParameter = 2,
                SecondUnusedStringParameter = "garbage-b"
            }
        });
        masterPerk.Conditions.Add(new ConditionFloat
        {
            Data = new GetVATSValueIsSuccessConditionData { Unused = 111 }
        });

        var targetPerk = new Perk(perkKey, SkyrimRelease.SkyrimSE);
        targetPerk.Conditions.Add(new ConditionFloat
        {
            Unknown1 = new byte[] { 0xDE, 0xAD, 0xBE },
            Unknown2 = 0xCAFE,
            Data = new GetDeadConditionData
            {
                FirstUnusedIntParameter = 999,
                FirstUnusedStringParameter = "different-garbage",
                SecondUnusedIntParameter = 888,
                SecondUnusedStringParameter = null
            }
        });
        targetPerk.Conditions.Add(new ConditionFloat
        {
            Data = new GetVATSValueIsSuccessConditionData { Unused = 222 }
        });

        Compare(masterPerk, targetPerk, comparator).IsItm.ShouldBeTrue();

        // Live ptReference on GetVATSBackTargetVisibleConditionData.FirstUnusedIntParameter MUST NOT be ignored!
        var vatsKey = MasterForm(0x000861);
        var masterVats = new Perk(vatsKey, SkyrimRelease.SkyrimSE);
        var masterVatsData = new GetVATSBackTargetVisibleConditionData();
        masterVatsData.FirstUnusedIntParameter.Link.SetTo(MasterForm(0x000900));
        masterVats.Conditions.Add(new ConditionFloat { Data = masterVatsData });

        var targetVats = new Perk(vatsKey, SkyrimRelease.SkyrimSE);
        var targetVatsData = new GetVATSBackTargetVisibleConditionData();
        targetVatsData.FirstUnusedIntParameter.Link.SetTo(MasterForm(0x000901));
        targetVats.Conditions.Add(new ConditionFloat { Data = targetVatsData });

        Compare(masterVats, targetVats, comparator).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void ZeroSortKeyBytes_IgnoresByteContent_ComparesLengthOnly()
    {
        // Verify Core's ZeroSortKeyBytes normalizer behavior end-to-end on a ReadOnlyMemorySlice<byte> property.
        var builder = new SemanticRuleRegistryBuilder();
        builder.ForRecord<ITreeGetter>(r => r.ZeroSortKeyBytes(x => x.Unknown));
        var comparator = new CompiledSemanticItmComparator(builder.Build());

        var treeKey = MasterForm(0x000870);
        var master = new Tree(treeKey, SkyrimRelease.SkyrimSE) { Unknown = new byte[] { 0x01, 0x02, 0x03, 0x04 } };
        var sameLengthDiffBytes = new Tree(treeKey, SkyrimRelease.SkyrimSE) { Unknown = new byte[] { 0xFF, 0xEE, 0xDD, 0xCC } };
        var diffLength = new Tree(treeKey, SkyrimRelease.SkyrimSE) { Unknown = new byte[] { 0x01, 0x02 } };

        Compare(master, sameLengthDiffBytes, comparator).IsItm.ShouldBeTrue();
        Compare(master, diffLength, comparator).IsItm.ShouldBeFalse();
    }

    [Fact]
    public void Register_IgnoresExactInventoryOfUnusedUnknownFluffVersioningAndConditionDataParams()
    {
        var registry = BuildRegistry();

        // 22 IGNORE *Unused* + 2 *Fluff* + 4 non-suspect wbUnused + 1 literal 'Unused' container
        (Type GetterType, string PropertyName)[] ignoredUnusedAndNonSuspect =
        [
            (typeof(IAIDataGetter), nameof(IAIDataGetter.Unused)),
            (typeof(IAlphaLayerDataGetter), nameof(IAlphaLayerDataGetter.Unused)),
            (typeof(IBookGetter), nameof(IBookGetter.Unused)),
            (typeof(ICriticalDataGetter), nameof(ICriticalDataGetter.Unused)),
            (typeof(ICriticalDataGetter), nameof(ICriticalDataGetter.Unused2)),
            (typeof(ICriticalDataGetter), nameof(ICriticalDataGetter.Unused3)),
            (typeof(ICriticalDataGetter), nameof(ICriticalDataGetter.Unused4)),
            (typeof(ILayerHeaderGetter), nameof(ILayerHeaderGetter.Unused)),
            (typeof(ILockDataGetter), nameof(ILockDataGetter.Unused)),
            (typeof(ILockDataGetter), nameof(ILockDataGetter.Unused2)),
            (typeof(INavigationDoorLinkGetter), nameof(INavigationDoorLinkGetter.Unused)),
            (typeof(IPlayerSkillsGetter), nameof(IPlayerSkillsGetter.Unused)),
            (typeof(IPlayerSkillsGetter), nameof(IPlayerSkillsGetter.Unused2)),
            (typeof(ISceneActionGetter), nameof(ISceneActionGetter.Unused)),
            (typeof(ISceneGetter), nameof(ISceneGetter.Unused)),
            (typeof(ISceneGetter), nameof(ISceneGetter.Unused2)),
            (typeof(IScenePhaseGetter), nameof(IScenePhaseGetter.Unused)),
            (typeof(IScenePhaseGetter), nameof(IScenePhaseGetter.Unused2)),
            (typeof(IScriptObjectPropertyGetter), nameof(IScriptObjectPropertyGetter.Unused)),
            (typeof(IStaticGetter), nameof(IStaticGetter.Unused)),
            (typeof(IWeaponDataGetter), nameof(IWeaponDataGetter.Unused)),
            (typeof(IWeaponDataGetter), nameof(IWeaponDataGetter.Unused2)),
            // 2 *Fluff*
            (typeof(IPerkPlacementGetter), nameof(IPerkPlacementGetter.Fluff)),
            (typeof(IRankPlacementGetter), nameof(IRankPlacementGetter.Fluff)),
            // Non-suspect wbUnused + literal 'Unused'
            (typeof(IUntypedOwnerGetter), nameof(IUntypedOwnerGetter.VariableData)),
            (typeof(IBookTeachesNothingGetter), nameof(IBookTeachesNothingGetter.RawContent)),
            (typeof(ISoundOutputModelGetter), nameof(ISoundOutputModelGetter.CNAM)),
            (typeof(IBodyDataGetter), nameof(IBodyDataGetter.Index)),
            (typeof(ILightingTemplateGetter), nameof(ILightingTemplateGetter.AmbientColors)),
        ];

        foreach (var (type, prop) in ignoredUnusedAndNonSuspect)
        {
            registry.GetPropertyRule(type, prop).IsUnconditionallyIgnored
                .ShouldBeTrue($"{type.Name}.{prop} must be unconditionally ignored");
        }

        // All 45 IGNORE *Unknown*
        (Type GetterType, string PropertyName)[] ignoredUnknown =
        [
            (typeof(IConditionGetter), nameof(IConditionGetter.Unknown1)),
            (typeof(IConditionGetter), nameof(IConditionGetter.Unknown2)),
            (typeof(IDialogResponseGetter), nameof(IDialogResponseGetter.Unknown)),
            (typeof(IDialogResponseGetter), nameof(IDialogResponseGetter.Unknown2)),
            (typeof(IDialogResponseGetter), nameof(IDialogResponseGetter.Unknown3)),
            (typeof(IDialogResponsesGetter), nameof(IDialogResponsesGetter.UnknownData)),
            (typeof(IEnableParentGetter), nameof(IEnableParentGetter.Unknown)),
            (typeof(IGrassGetter), nameof(IGrassGetter.Unknown)),
            (typeof(IGrassGetter), nameof(IGrassGetter.Unknown2)),
            (typeof(IGrassGetter), nameof(IGrassGetter.Unknown3)),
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
            (typeof(IImageSpaceDepthOfFieldGetter), nameof(IImageSpaceDepthOfFieldGetter.Unknown)),
            (typeof(ILandscapeVertexHeightMapGetter), nameof(ILandscapeVertexHeightMapGetter.Unknown)),
            (typeof(ILeveledItemEntryDataGetter), nameof(ILeveledItemEntryDataGetter.Unknown)),
            (typeof(ILeveledItemEntryDataGetter), nameof(ILeveledItemEntryDataGetter.Unknown2)),
            (typeof(ILeveledNpcEntryDataGetter), nameof(ILeveledNpcEntryDataGetter.Unknown)),
            (typeof(ILeveledNpcEntryDataGetter), nameof(ILeveledNpcEntryDataGetter.Unknown2)),
            (typeof(ILeveledSpellEntryDataGetter), nameof(ILeveledSpellEntryDataGetter.Unknown)),
            (typeof(ILeveledSpellEntryDataGetter), nameof(ILeveledSpellEntryDataGetter.Unknown2)),
            (typeof(ILightingTemplateGetter), nameof(ILightingTemplateGetter.Unknown)),
            (typeof(IMagicEffectGetter), nameof(IMagicEffectGetter.Unknown1)),
            (typeof(IPackageFlagsOverrideGetter), nameof(IPackageFlagsOverrideGetter.Unknown)),
            (typeof(IPackageGetter), nameof(IPackageGetter.Unknown3)),
            (typeof(ISoundOutputAttenuationGetter), nameof(ISoundOutputAttenuationGetter.Unknown)),
            (typeof(IWeatherGetter), nameof(IWeatherGetter.Unknown)),
            (typeof(IWeatherGetter), nameof(IWeatherGetter.UnknownColor)),
        ];

        ignoredUnknown.Length.ShouldBe(45);
        foreach (var (type, prop) in ignoredUnknown)
        {
            registry.GetPropertyRule(type, prop).IsUnconditionallyIgnored
                .ShouldBeTrue($"{type.Name}.{prop} must be unconditionally ignored");
        }

        // Count all ignored ConditionData unused parameters across Mutagen.Bethesda.Skyrim:
        // 211 FirstUnusedInt (int) + 401 FirstUnusedString + 373 SecondUnusedInt + 399 SecondUnusedString + 9 VATS Unused = 1,393
        var ignoredCondCount = 0;
        var condBase = typeof(IConditionDataGetter);
        foreach (var type in condBase.Assembly.GetTypes())
        {
            if (!type.IsInterface || type == condBase || !condBase.IsAssignableFrom(type) || !type.Name.EndsWith("Getter", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var prop in type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
            {
                if (prop.Name is "FirstUnusedIntParameter" or "FirstUnusedStringParameter" or "SecondUnusedIntParameter" or "SecondUnusedStringParameter" or "Unused")
                {
                    var isIgnored = registry.GetPropertyRule(type, prop.Name).IsUnconditionallyIgnored;
                    if (type == typeof(IGetVATSBackTargetVisibleConditionDataGetter) && prop.Name == "FirstUnusedIntParameter")
                    {
                        isIgnored.ShouldBeFalse();
                    }
                    else
                    {
                        isIgnored.ShouldBeTrue($"{type.Name}.{prop.Name} must be ignored");
                        ignoredCondCount++;
                    }
                }
            }
        }

        ignoredCondCount.ShouldBe(1393);
    }

    [Fact]
    public void AdditionalA2AndA3Rules_BoundingMapMarkerDepthOfFieldAndLiteralUnusedLists_BehaveEndToEnd()
    {
        var comparator = CreateComparator();

        // MapMarker.Type (FlagMask 0xFF: high byte wbUnused(1) ignored)
        var refrKey = MasterForm(0x000871);
        var masterMarker = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
        {
            MapMarker = new MapMarker { Type = MapMarker.MarkerType.City },
            OcclusionPlane = new Bounding { Width = 10.0f, Height = 20.0f }
        };
        var padMarker = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
        {
            MapMarker = new MapMarker { Type = (MapMarker.MarkerType)((ushort)MapMarker.MarkerType.City | 0xAA00) },
            OcclusionPlane = new Bounding { Width = 10.0f, Height = 20.0f }
        };
        var diffMarker = new PlacedObject(refrKey, SkyrimRelease.SkyrimSE)
        {
            MapMarker = new MapMarker { Type = MapMarker.MarkerType.Cave },
            OcclusionPlane = new Bounding { Width = 10.0f, Height = 20.0f }
        };
        Compare(masterMarker, padMarker, comparator).IsItm.ShouldBeTrue();
        Compare(masterMarker, diffMarker, comparator).IsItm.ShouldBeFalse();

        // IMAD DepthOfFieldFlags (FlagMask 0xFFFF: upper 16 bits wbUnused(2) ignored) & Unknown08..54 literal 'Unused' lists ignored
        var imadKey = MasterForm(0x000872);
        var masterImad = new ImageSpaceAdapter(imadKey, SkyrimRelease.SkyrimSE)
        {
            DepthOfFieldFlags = ImageSpaceAdapter.DepthOfFieldFlag.UseTarget | ImageSpaceAdapter.DepthOfFieldFlag.ModeFront,
            Unknown08 = [new KeyFrame { Time = 0f, Value = 1f }],
            Unknown54 = [new KeyFrame { Time = 1f, Value = 2f }]
        };
        var padImad = new ImageSpaceAdapter(imadKey, SkyrimRelease.SkyrimSE)
        {
            DepthOfFieldFlags = unchecked((ImageSpaceAdapter.DepthOfFieldFlag)(0xDEAD_0000u | (uint)(ImageSpaceAdapter.DepthOfFieldFlag.UseTarget | ImageSpaceAdapter.DepthOfFieldFlag.ModeFront))),
            Unknown08 = [new KeyFrame { Time = 99f, Value = 999f }],
            Unknown54 = null
        };
        Compare(masterImad, padImad, comparator).IsItm.ShouldBeTrue();

        // WTHR.UnknownColor (literal 'Unused') & WTHR.Unknown (wbUnused(2)) ignored
        var wthrKey = MasterForm(0x000873);
        var masterWthr = new Weather(wthrKey, SkyrimRelease.SkyrimSE)
        {
            Unknown = 1,
            UnknownColor = new WeatherColor { Day = Color.FromArgb(255, 1, 2, 3) }
        };
        var diffUnusedWthr = new Weather(wthrKey, SkyrimRelease.SkyrimSE)
        {
            Unknown = 65535,
            UnknownColor = new WeatherColor { Day = Color.FromArgb(255, 99, 88, 77) }
        };
        Compare(masterWthr, diffUnusedWthr, comparator).IsItm.ShouldBeTrue();

        // WRLD.WorldMapCellOffset (scale 0.01) & ObjectBoundsMin (pre-scaled /4096, no double scaling)
        var wrldKey = MasterForm(0x000874);
        var masterWrld = new Worldspace(wrldKey, SkyrimRelease.SkyrimSE)
        {
            WorldMapCellOffset = new P3Float(100f, 200f, 300f),
            ObjectBoundsMin = new P2Float(-10f, -10f)
        };
        var sameWrld = new Worldspace(wrldKey, SkyrimRelease.SkyrimSE)
        {
            WorldMapCellOffset = new P3Float(100f, 200f, 300f),
            ObjectBoundsMin = new P2Float(-10f, -10f)
        };
        var diffOffsetWrld = new Worldspace(wrldKey, SkyrimRelease.SkyrimSE)
        {
            WorldMapCellOffset = new P3Float(101f, 200f, 300f),
            ObjectBoundsMin = new P2Float(-10f, -10f)
        };
        Compare(masterWrld, sameWrld, comparator).IsItm.ShouldBeTrue();
        Compare(masterWrld, diffOffsetWrld, comparator).IsItm.ShouldBeFalse();
    }
}
