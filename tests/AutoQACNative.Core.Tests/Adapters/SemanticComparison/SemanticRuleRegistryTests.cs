using System.Drawing;
using AutoQACNative.Core.Adapters.SemanticComparison;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Strings;
using Noggog;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Adapters.SemanticComparison;

public sealed class SemanticRuleRegistryTests
{
    private interface IBaseTestGetter
    {
        IReadOnlyList<string>? Items { get; }
        string? Name { get; }
    }

    private interface IDerivedTestGetter : IBaseTestGetter
    {
        float Angle { get; }
        Color Tint { get; }
        ushort ResetHoursRaw { get; }
        ReadOnlyMemorySlice<byte>? RawFormIds { get; }
    }

    [Fact]
    public void Build_RegistersAndResolvesPropertyAndRecordRulesWithDerivedPrecedence()
    {
        var registry = new SemanticRuleRegistryBuilder()
            .ForRecord<IBaseTestGetter>(r => r
                .SortedArray(x => x.Items)
                .CaseSensitiveString(x => x.Name))
            .ForRecord<IDerivedTestGetter>(r => r
                .UnsortedArray(x => x.Items)
                .FloatAngle(x => x.Angle)
                .RgbIgnoreAlpha(x => x.Tint)
                .DivQuantized(x => x.ResetHoursRaw, divisor: 2730.625, precision: 2)
                .FormIdByteArray(x => x.RawFormIds, isSorted: true))
            .ForRecord<IPlacedObjectGetter>(r => r
                .BenignIfAdded(x => x.LocationReference)
                .UnsortedArray(x => x.LinkedReferences))
            .ForRecord<IGameSettingGetter>(r => r
                .UseEditorIdChaining(caseInsensitiveEditorId: true))
            .ForRecord<ICellGetter>(r => r
                .SupportsPartialForm(x => x.EditorID, x => x.Flags)
                .IgnoreHeaderFlags(0x0000_4000u)
                .ExcludeChildGroups(x => x.Persistent, x => x.Temporary, x => x.Landscape, x => x.NavigationMeshes))
            .ForRecord<INavigationMeshGetter>(r => r
                .AllowBenignConflictRemoval())
            .ForRecord<INavigationMeshInfoMapGetter>(r => r
                .NeverItm())
            .Build();

        // Derived interface overrides base SortedArray with UnsortedArray, while inheriting Name rule
        var baseItemsRule = registry.GetPropertyRule(typeof(IBaseTestGetter), nameof(IBaseTestGetter.Items));
        baseItemsRule.ArrayOrdering.ShouldBe(SemanticArrayOrdering.Sorted);

        var derivedItemsRule = registry.GetPropertyRule(typeof(IDerivedTestGetter), nameof(IBaseTestGetter.Items));
        derivedItemsRule.ArrayOrdering.ShouldBe(SemanticArrayOrdering.Unsorted);

        var derivedNameRule = registry.GetPropertyRule(typeof(IDerivedTestGetter), nameof(IBaseTestGetter.Name));
        derivedNameRule.StringRule.CaseSensitive.ShouldBe(true);

        var angleRule = registry.GetPropertyRule(typeof(IDerivedTestGetter), nameof(IDerivedTestGetter.Angle));
        angleRule.FloatRule.Kind.ShouldBe(SemanticFloatRuleKind.FloatAngle);

        var tintRule = registry.GetPropertyRule(typeof(IDerivedTestGetter), nameof(IDerivedTestGetter.Tint));
        tintRule.ColorRule.ShouldBe(SemanticColorRuleKind.RgbIgnoreAlpha);

        var divRule = registry.GetPropertyRule(typeof(IDerivedTestGetter), nameof(IDerivedTestGetter.ResetHoursRaw));
        divRule.DivRule.ShouldNotBeNull();
        divRule.DivRule.Divisor.ShouldBe(2730.625);
        divRule.DivRule.Precision.ShouldBe(2);

        var formIdBytesRule = registry.GetPropertyRule(typeof(IDerivedTestGetter), nameof(IDerivedTestGetter.RawFormIds));
        formIdBytesRule.ByteArrayRule.Kind.ShouldBe(SemanticByteArrayRuleKind.FormIdArray);
        formIdBytesRule.ByteArrayRule.IsSorted.ShouldBeTrue();

        var xlrlRule = registry.GetPropertyRule(typeof(IPlacedObjectGetter), nameof(IPlacedObjectGetter.LocationReference));
        xlrlRule.Priority.ShouldBe(SemanticConflictPriority.BenignIfAdded);

        var gmstRecordRule = registry.GetRecordRule(typeof(IGameSettingGetter));
        gmstRecordRule.UseEditorIdChaining.ShouldBeTrue();
        registry.GetPropertyRule(typeof(IGameSettingGetter), nameof(IGameSettingGetter.EditorID))
            .StringRule.CaseSensitive.ShouldBe(false);

        var cellRecordRule = registry.GetRecordRule(typeof(ICellGetter));
        cellRecordRule.SupportsPartialForm.ShouldBeTrue();
        cellRecordRule.KeepInPartialFormProperties.ShouldContain(nameof(ICellGetter.EditorID));
        cellRecordRule.KeepInPartialFormProperties.ShouldContain(nameof(ICellGetter.Flags));
        registry.GetPropertyRule(typeof(ICellGetter), nameof(ICellGetter.Persistent))
            .Priority.ShouldBe(SemanticConflictPriority.Ignore);

        registry.GetRecordRule(typeof(INavigationMeshGetter)).AllowBenignConflictRemoval.ShouldBeTrue();
        registry.GetRecordRule(typeof(INavigationMeshInfoMapGetter)).NeverItm.ShouldBeTrue();
    }

    [Fact]
    public void RuleBuilder_ComposesOrthogonalModifiersOnSameProperty()
    {
        var registry = new SemanticRuleRegistryBuilder()
            .ForRecord<ILightGetter>(r => r
                .ScaledFloat(x => x.FOV, scale: 1.0, digits: 4, min: 0.001, max: 160.0)
                .DontShowWhen(x => x.FOV, light => (light.Flags & Light.Flag.SpotLight) == 0)
                .OptionalAndMissing(x => x.FOV))
            .Build();

        var rule = registry.GetPropertyRule(typeof(ILightGetter), nameof(ILightGetter.FOV));
        rule.FloatRule.Kind.ShouldBe(SemanticFloatRuleKind.Scaled);
        rule.FloatRule.Digits.ShouldBe(4);
        rule.FloatRule.Min.ShouldBe(0.001);
        rule.FloatRule.Max.ShouldBe(160.0);
        rule.DontShowPredicate.ShouldNotBeNull();
        rule.IsOptionalAndMissing.ShouldBeTrue();
    }

    [Fact]
    public void RuleBuilder_RejectsConflictingRulesOnSameProperty()
    {
        Should.Throw<InvalidOperationException>(() =>
            new SemanticRuleRegistryBuilder()
                .ForRecord<IPlacedObjectGetter>(r => r
                    .SortedArray(x => x.LinkedReferences)
                    .UnsortedArray(x => x.LinkedReferences)));

        Should.Throw<InvalidOperationException>(() =>
            new SemanticRuleRegistryBuilder()
                .ForRecord<ILightGetter>(r => r
                    .RgbIgnoreAlpha(x => x.Color)
                    .LiveRgba(x => x.Color)));

        Should.Throw<InvalidOperationException>(() =>
            new SemanticRuleRegistryBuilder()
                .ForRecord<IWeaponGetter>(r => r
                    .CaseSensitiveString(x => x.EditorID)
                    .CaseInsensitiveString(x => x.EditorID)));
    }

    [Fact]
    public void RuleBuilder_RejectsMismatchedOrInvalidPropertyExpressions()
    {
        var externalWeapon = new Weapon(Mutagen.Bethesda.Plugins.FormKey.Null, SkyrimRelease.SkyrimSE);

        // Non-member expression (computed concatenation)
        Should.Throw<ArgumentException>(() =>
            new SemanticRuleRegistryBuilder()
                .ForRecord<IWeaponGetter>(r => r.Ignore(w => w.EditorID + "_suffix")));

        // Method call expression
        Should.Throw<ArgumentException>(() =>
            new SemanticRuleRegistryBuilder()
                .ForRecord<IWeaponGetter>(r => r.Ignore(w => w.ToString())));

        // Member accessed on captured external instance rather than lambda parameter
        Should.Throw<ArgumentException>(() =>
            new SemanticRuleRegistryBuilder()
                .ForRecord<IWeaponGetter>(r => r.Ignore(_ => externalWeapon.EditorID)));

        // Unrelated type cast inside expression (mismatched declaring type)
        Should.Throw<ArgumentException>(() =>
            new SemanticRuleRegistryBuilder()
                .ForRecord<IWeaponGetter>(r => r.Ignore(w => ((ICellGetter)w).WaterHeight)));

        // Nested property chain instead of registering directly on subrecord interface
        Should.Throw<ArgumentException>(() =>
            new SemanticRuleRegistryBuilder()
                .ForRecord<IWeaponGetter>(r => r.Ignore(w => w.BasicStats!.Damage)));

        // Non-Loqui-schema helper property on Loqui getter interface (MajorFlags / IsCompressed)
        Should.Throw<ArgumentException>(() =>
            new SemanticRuleRegistryBuilder()
                .ForRecord<ICellGetter>(r => r.Ignore(c => c.MajorFlags)));

        Should.Throw<ArgumentException>(() =>
            new SemanticRuleRegistryBuilder()
                .ForRecord<IWeaponGetter>(r => r.Ignore(w => w.IsCompressed)));

        // FlagMask on non-enum/non-integer property
        Should.Throw<ArgumentException>(() =>
            new SemanticRuleRegistryBuilder()
                .ForRecord<IWeaponGetter>(r => r.FlagMask(w => w.EditorID, 0xFF)));

        // Invalid DivQuantized parameters
        Should.Throw<ArgumentOutOfRangeException>(() =>
            new SemanticRuleRegistryBuilder()
                .ForRecord<IDerivedTestGetter>(r => r.DivQuantized(x => x.ResetHoursRaw, divisor: 0.0)));

        Should.Throw<ArgumentOutOfRangeException>(() =>
            new SemanticRuleRegistryBuilder()
                .ForRecord<IDerivedTestGetter>(r => r.DivQuantized(x => x.ResetHoursRaw, divisor: 100.0, precision: -1)));

        // Invalid FormIdByteArray parameters
        Should.Throw<ArgumentOutOfRangeException>(() =>
            new SemanticRuleRegistryBuilder()
                .ForRecord<IDerivedTestGetter>(r => r.FormIdByteArray(x => x.RawFormIds, stride: 2)));

        Should.Throw<ArgumentOutOfRangeException>(() =>
            new SemanticRuleRegistryBuilder()
                .ForRecord<IDerivedTestGetter>(r => r.FormIdByteArray(x => x.RawFormIds, stride: 4, formIdOffset: 1)));
    }
}
