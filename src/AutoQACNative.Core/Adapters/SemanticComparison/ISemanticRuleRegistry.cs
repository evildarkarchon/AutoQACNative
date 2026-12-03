using System.Collections.Frozen;

namespace AutoQACNative.Core.Adapters.SemanticComparison;

/// <summary>
/// Ordering semantics for collection properties (<c>wbArrayS</c>/<c>wbRArrayS</c> vs. order-sensitive arrays).
/// </summary>
public enum SemanticArrayOrdering
{
    Default = 0,
    Sorted = 1,
    Unsorted = 2
}

/// <summary>
/// Floating-point normalization mode corresponding to TES5Edit <c>wbFloat</c>, <c>wbFloatAngle</c>,
/// Mutagen pre-degreed rotations, scaled/clamped floats, and <c>wbFloatColors</c>.
/// </summary>
public enum SemanticFloatRuleKind
{
    Default = 0,
    FloatAngle = 1,
    DegreeAngle = 2,
    Scaled = 3,
    ColorChannel = 4
}

/// <summary>
/// Immutable float normalization parameters for a property.
/// </summary>
public readonly record struct SemanticFloatRule(
    SemanticFloatRuleKind Kind,
    double Scale = 1.0,
    int Digits = -1,
    double? Min = null,
    double? Max = null)
{
    public static SemanticFloatRule Default => new(SemanticFloatRuleKind.Default);
}

/// <summary>
/// Lossy <c>wbDiv</c>/<c>wbDivF</c> quantization parameters (<c>TwbDivDef.ToSortKey</c>).
/// </summary>
public sealed record SemanticDivRule(double Divisor, int Precision = 2);

/// <summary>
/// Color channel comparison semantics (<c>wbByteColors</c> 3-byte RGB + unused Alpha vs. live 4-byte RGBA).
/// </summary>
public enum SemanticColorRuleKind
{
    Default = 0,
    RgbIgnoreAlpha = 1,
    LiveRgba = 2
}

/// <summary>
/// String case-sensitivity and <c>dfStringTrim</c> normalization rules.
/// </summary>
public readonly record struct SemanticStringRule(
    bool? CaseSensitive = null,
    bool Trim = false)
{
    public static SemanticStringRule Default => new();
}

/// <summary>
/// Binary slice comparison strategy: exact bytes, <c>dfZeroSortKey</c> (length-only), or unremapped FormIDs.
/// </summary>
public enum SemanticByteArrayRuleKind
{
    Default = 0,
    ZeroSortKey = 1,
    FormIdArray = 2
}

/// <summary>
/// Immutable binary slice rule configuration.
/// </summary>
public readonly record struct SemanticByteArrayRule(
    SemanticByteArrayRuleKind Kind,
    bool IsSorted = false,
    int Stride = 4,
    int FormIdOffset = 0)
{
    public static SemanticByteArrayRule Default => new(SemanticByteArrayRuleKind.Default);
}

/// <summary>
/// Composable, immutable semantic comparison rule for a single property on a Loqui getter interface.
/// </summary>
public sealed record SemanticPropertyRule(
    SemanticConflictPriority? Priority = null,
    Delegate? ConflictPrioritySelector = null,
    Delegate? IgnorePredicate = null,
    Delegate? DontShowPredicate = null,
    SemanticArrayOrdering ArrayOrdering = SemanticArrayOrdering.Default,
    Delegate? CustomElementSortKeySelector = null,
    SemanticFloatRule FloatRule = default,
    SemanticDivRule? DivRule = null,
    SemanticColorRuleKind ColorRule = SemanticColorRuleKind.Default,
    SemanticStringRule StringRule = default,
    SemanticByteArrayRule ByteArrayRule = default,
    ulong? FlagLiveBitMask = null,
    bool IsOptionalAndMissing = false,
    bool KeepInPartialForm = false,
    Delegate? CustomKeyExtractor = null)
{
    public static SemanticPropertyRule Default { get; } = new();

    public bool IsUnconditionallyIgnored
        => Priority == SemanticConflictPriority.Ignore
            && ConflictPrioritySelector is null
            && IgnorePredicate is null;

    /// <summary>
    /// Merges a more-specific derived rule over a less-specific base-interface rule.
    /// Explicit settings on <paramref name="derived"/> override <paramref name="baseRule"/>.
    /// </summary>
    public static SemanticPropertyRule Merge(SemanticPropertyRule baseRule, SemanticPropertyRule derived)
        => new(
            Priority: derived.Priority ?? baseRule.Priority,
            ConflictPrioritySelector: derived.ConflictPrioritySelector ?? baseRule.ConflictPrioritySelector,
            IgnorePredicate: derived.IgnorePredicate ?? baseRule.IgnorePredicate,
            DontShowPredicate: derived.DontShowPredicate ?? baseRule.DontShowPredicate,
            ArrayOrdering: derived.ArrayOrdering != SemanticArrayOrdering.Default ? derived.ArrayOrdering : baseRule.ArrayOrdering,
            CustomElementSortKeySelector: derived.ArrayOrdering == SemanticArrayOrdering.Unsorted
                ? null
                : (derived.CustomElementSortKeySelector ?? baseRule.CustomElementSortKeySelector),
            FloatRule: derived.FloatRule.Kind != SemanticFloatRuleKind.Default ? derived.FloatRule : baseRule.FloatRule,
            DivRule: derived.DivRule ?? baseRule.DivRule,
            ColorRule: derived.ColorRule != SemanticColorRuleKind.Default ? derived.ColorRule : baseRule.ColorRule,
            StringRule: new SemanticStringRule(
                CaseSensitive: derived.StringRule.CaseSensitive ?? baseRule.StringRule.CaseSensitive,
                Trim: derived.StringRule.Trim || baseRule.StringRule.Trim),
            ByteArrayRule: derived.ByteArrayRule.Kind != SemanticByteArrayRuleKind.Default ? derived.ByteArrayRule : baseRule.ByteArrayRule,
            FlagLiveBitMask: derived.FlagLiveBitMask ?? baseRule.FlagLiveBitMask,
            IsOptionalAndMissing: derived.IsOptionalAndMissing || baseRule.IsOptionalAndMissing,
            KeepInPartialForm: derived.KeepInPartialForm || baseRule.KeepInPartialForm,
            CustomKeyExtractor: derived.CustomKeyExtractor ?? baseRule.CustomKeyExtractor);
}

/// <summary>
/// Record-level xEdit semantic policies (PartialForm eligibility, header flag masks, EditorID chaining,
/// benign-conflict removal, and protected non-ITM record types).
/// </summary>
public sealed record SemanticRecordRule(
    bool NeverItm = false,
    bool AllowBenignConflictRemoval = false,
    bool UseEditorIdChaining = false,
    bool SupportsPartialForm = false,
    uint IgnoredHeaderFlagsMask = 0,
    Delegate? DontShowHeaderFlagsSelector = null,
    IReadOnlySet<string>? KeepInPartialFormProperties = null)
{
    private static readonly FrozenSet<string> EmptySet = FrozenSet<string>.Empty;

    public static SemanticRecordRule Default { get; } = new(KeepInPartialFormProperties: EmptySet);

    public IReadOnlySet<string> KeepInPartialFormProperties { get; init; } = KeepInPartialFormProperties ?? EmptySet;

    public static SemanticRecordRule Merge(SemanticRecordRule baseRule, SemanticRecordRule derived)
    {
        IReadOnlySet<string> keepProps;
        if (baseRule.KeepInPartialFormProperties.Count == 0)
        {
            keepProps = derived.KeepInPartialFormProperties;
        }
        else if (derived.KeepInPartialFormProperties.Count == 0)
        {
            keepProps = baseRule.KeepInPartialFormProperties;
        }
        else
        {
            var union = new HashSet<string>(baseRule.KeepInPartialFormProperties, StringComparer.Ordinal);
            union.UnionWith(derived.KeepInPartialFormProperties);
            keepProps = union.ToFrozenSet(StringComparer.Ordinal);
        }

        return new SemanticRecordRule(
            NeverItm: baseRule.NeverItm || derived.NeverItm,
            AllowBenignConflictRemoval: baseRule.AllowBenignConflictRemoval || derived.AllowBenignConflictRemoval,
            UseEditorIdChaining: baseRule.UseEditorIdChaining || derived.UseEditorIdChaining,
            SupportsPartialForm: baseRule.SupportsPartialForm || derived.SupportsPartialForm,
            IgnoredHeaderFlagsMask: baseRule.IgnoredHeaderFlagsMask | derived.IgnoredHeaderFlagsMask,
            DontShowHeaderFlagsSelector: derived.DontShowHeaderFlagsSelector ?? baseRule.DontShowHeaderFlagsSelector,
            KeepInPartialFormProperties: keepProps);
    }
}

/// <summary>
/// Immutable per-game registry of compile-time-checked xEdit semantic ITM comparison rules.
/// </summary>
public interface ISemanticRuleRegistry
{
    /// <summary>
    /// Resolves the effective record-level semantic rules for <paramref name="getterType"/>,
    /// combining inherited base-interface rules with exact-type precedence.
    /// </summary>
    SemanticRecordRule GetRecordRule(Type getterType);

    /// <summary>
    /// Resolves the effective property-level semantic rule for <paramref name="propertyName"/> on
    /// <paramref name="getterType"/>, combining inherited base-interface rules with exact-type precedence.
    /// </summary>
    SemanticPropertyRule GetPropertyRule(Type getterType, string propertyName);
}
