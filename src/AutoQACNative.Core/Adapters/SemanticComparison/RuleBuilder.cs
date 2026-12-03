using System.Collections.Frozen;
using System.Drawing;
using System.Linq.Expressions;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Strings;
using Noggog;

namespace AutoQACNative.Core.Adapters.SemanticComparison;

/// <summary>
/// Compile-time-checked fluent rule builder for a single Loqui getter interface <typeparamref name="TRecord"/>.
/// </summary>
public sealed class RuleBuilder<TRecord>
    where TRecord : class
{
    private readonly MutableRecordRuleEntry _recordEntry;

    internal RuleBuilder(MutableRecordRuleEntry recordEntry)
    {
        _recordEntry = recordEntry;
    }

    // -------------------------------------------------------------------------
    // Record-level policies
    // -------------------------------------------------------------------------

    public RuleBuilder<TRecord> NeverItm()
    {
        _recordEntry.NeverItm = true;
        return this;
    }

    public RuleBuilder<TRecord> AllowBenignConflictRemoval()
    {
        _recordEntry.AllowBenignConflictRemoval = true;
        return this;
    }

    public RuleBuilder<TRecord> UseEditorIdChaining(bool caseInsensitiveEditorId = true)
    {
        _recordEntry.UseEditorIdChaining = true;
        if (caseInsensitiveEditorId && typeof(IMajorRecordGetter).IsAssignableFrom(typeof(TRecord)))
        {
            var entry = _recordEntry.GetOrCreateProperty(nameof(IMajorRecordGetter.EditorID));
            SetStringCaseSensitivity(entry, nameof(IMajorRecordGetter.EditorID), caseSensitive: false);
        }

        return this;
    }

    public RuleBuilder<TRecord> SupportsPartialForm(params Expression<Func<TRecord, object?>>[] keepInPartialFormProperties)
    {
        ArgumentNullException.ThrowIfNull(keepInPartialFormProperties);

        _recordEntry.SupportsPartialForm = true;
        foreach (var expr in keepInPartialFormProperties)
        {
            var prop = PropertyExpressionValidator.ExtractAndValidateProperty(expr);
            _recordEntry.KeepInPartialFormProperties.Add(prop.Name);
            _recordEntry.GetOrCreateProperty(prop.Name).KeepInPartialForm = true;
        }

        return this;
    }

    public RuleBuilder<TRecord> IgnoreHeaderFlags(uint ignoredFlagMask)
    {
        _recordEntry.IgnoredHeaderFlagsMask |= ignoredFlagMask;
        return this;
    }

    public RuleBuilder<TRecord> DontShowHeaderFlagsWhen(Func<TRecord, uint> hiddenFlagMaskSelector)
    {
        ArgumentNullException.ThrowIfNull(hiddenFlagMaskSelector);
        if (_recordEntry.DontShowHeaderFlagsSelector is not null)
        {
            throw new InvalidOperationException(
                $"DontShowHeaderFlagsWhen is already registered for '{typeof(TRecord).Name}'.");
        }

        _recordEntry.DontShowHeaderFlagsSelector = hiddenFlagMaskSelector;
        return this;
    }

    public RuleBuilder<TRecord> ExcludeChildGroups(params Expression<Func<TRecord, object?>>[] childGroupProperties)
    {
        ArgumentNullException.ThrowIfNull(childGroupProperties);

        foreach (var expr in childGroupProperties)
        {
            var prop = PropertyExpressionValidator.ExtractAndValidateProperty(expr);
            var entry = _recordEntry.GetOrCreateProperty(prop.Name);
            SetPriority(entry, prop.Name, SemanticConflictPriority.Ignore);
        }

        return this;
    }

    // -------------------------------------------------------------------------
    // Sorted vs. Unsorted arrays (wbArrayS / wbRArrayS / SetIsSorted)
    // -------------------------------------------------------------------------

    public RuleBuilder<TRecord> SortedArray<TElement>(
        Expression<Func<TRecord, IReadOnlyList<TElement>?>> property)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        SetArrayOrdering(entry, prop.Name, SemanticArrayOrdering.Sorted, customSortKeySelector: null);
        return this;
    }

    public RuleBuilder<TRecord> SortedArray<TElement>(
        Expression<Func<TRecord, IReadOnlyList<TElement>?>> property,
        Func<TElement, SemanticEvaluationContext, string> customElementSortKeySelector)
    {
        ArgumentNullException.ThrowIfNull(customElementSortKeySelector);
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        SetArrayOrdering(entry, prop.Name, SemanticArrayOrdering.Sorted, customElementSortKeySelector);
        return this;
    }

    public RuleBuilder<TRecord> UnsortedArray<TElement>(
        Expression<Func<TRecord, IReadOnlyList<TElement>?>> property)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        SetArrayOrdering(entry, prop.Name, SemanticArrayOrdering.Unsorted, customSortKeySelector: null);
        return this;
    }

    // -------------------------------------------------------------------------
    // Float angles, degree angles, scaled/clamped floats, float color channels
    // -------------------------------------------------------------------------

    public RuleBuilder<TRecord> FloatAngle(Expression<Func<TRecord, float>> property)
        => SetFloatRuleCore(property, new SemanticFloatRule(SemanticFloatRuleKind.FloatAngle));

    public RuleBuilder<TRecord> FloatAngle(Expression<Func<TRecord, float?>> property)
        => SetFloatRuleCore(property, new SemanticFloatRule(SemanticFloatRuleKind.FloatAngle));

    public RuleBuilder<TRecord> FloatAngle(Expression<Func<TRecord, P3Float>> property)
        => SetFloatRuleCore(property, new SemanticFloatRule(SemanticFloatRuleKind.FloatAngle));

    public RuleBuilder<TRecord> FloatAngle(Expression<Func<TRecord, P3Float?>> property)
        => SetFloatRuleCore(property, new SemanticFloatRule(SemanticFloatRuleKind.FloatAngle));

    public RuleBuilder<TRecord> FloatAngle(Expression<Func<TRecord, IReadOnlyList<float>?>> property)
        => SetFloatRuleCore(property, new SemanticFloatRule(SemanticFloatRuleKind.FloatAngle));

    public RuleBuilder<TRecord> FloatAngle(Expression<Func<TRecord, ReadOnlyMemorySlice<float>?>> property)
        => SetFloatRuleCore(property, new SemanticFloatRule(SemanticFloatRuleKind.FloatAngle));

    public RuleBuilder<TRecord> DegreeAngle(Expression<Func<TRecord, float>> property)
        => SetFloatRuleCore(property, new SemanticFloatRule(SemanticFloatRuleKind.DegreeAngle));

    public RuleBuilder<TRecord> DegreeAngle(Expression<Func<TRecord, float?>> property)
        => SetFloatRuleCore(property, new SemanticFloatRule(SemanticFloatRuleKind.DegreeAngle));

    public RuleBuilder<TRecord> DegreeAngle(Expression<Func<TRecord, P3Float>> property)
        => SetFloatRuleCore(property, new SemanticFloatRule(SemanticFloatRuleKind.DegreeAngle));

    public RuleBuilder<TRecord> DegreeAngle(Expression<Func<TRecord, P3Float?>> property)
        => SetFloatRuleCore(property, new SemanticFloatRule(SemanticFloatRuleKind.DegreeAngle));

    public RuleBuilder<TRecord> ScaledFloat(
        Expression<Func<TRecord, float>> property,
        double scale = 1.0,
        int digits = -1,
        double? min = null,
        double? max = null)
        => SetFloatRuleCore(property, CreateValidatedScaledFloatRule(scale, digits, min, max));

    public RuleBuilder<TRecord> ScaledFloat(
        Expression<Func<TRecord, float?>> property,
        double scale = 1.0,
        int digits = -1,
        double? min = null,
        double? max = null)
        => SetFloatRuleCore(property, CreateValidatedScaledFloatRule(scale, digits, min, max));

    public RuleBuilder<TRecord> ScaledFloat(
        Expression<Func<TRecord, P3Float>> property,
        double scale = 1.0,
        int digits = -1,
        double? min = null,
        double? max = null)
        => SetFloatRuleCore(property, CreateValidatedScaledFloatRule(scale, digits, min, max));

    public RuleBuilder<TRecord> ScaledFloat(
        Expression<Func<TRecord, P3Float?>> property,
        double scale = 1.0,
        int digits = -1,
        double? min = null,
        double? max = null)
        => SetFloatRuleCore(property, CreateValidatedScaledFloatRule(scale, digits, min, max));

    public RuleBuilder<TRecord> ScaledFloat(
        Expression<Func<TRecord, P2Float>> property,
        double scale = 1.0,
        int digits = -1,
        double? min = null,
        double? max = null)
        => SetFloatRuleCore(property, CreateValidatedScaledFloatRule(scale, digits, min, max));

    public RuleBuilder<TRecord> ScaledFloat(
        Expression<Func<TRecord, P2Float?>> property,
        double scale = 1.0,
        int digits = -1,
        double? min = null,
        double? max = null)
        => SetFloatRuleCore(property, CreateValidatedScaledFloatRule(scale, digits, min, max));

    public RuleBuilder<TRecord> FloatColorChannel(Expression<Func<TRecord, float>> property)
        => SetFloatRuleCore(property, new SemanticFloatRule(SemanticFloatRuleKind.ColorChannel, Scale: 255.0, Digits: 0, Min: 0.0, Max: 255.0));

    public RuleBuilder<TRecord> FloatColorChannel(Expression<Func<TRecord, float?>> property)
        => SetFloatRuleCore(property, new SemanticFloatRule(SemanticFloatRuleKind.ColorChannel, Scale: 255.0, Digits: 0, Min: 0.0, Max: 255.0));

    // -------------------------------------------------------------------------
    // Lossy wbDiv / wbDivF quantization
    // -------------------------------------------------------------------------

    public RuleBuilder<TRecord> DivQuantized(Expression<Func<TRecord, ushort>> property, double divisor, int precision = 2)
        => SetDivRuleCore(property, divisor, precision);

    public RuleBuilder<TRecord> DivQuantized(Expression<Func<TRecord, ushort?>> property, double divisor, int precision = 2)
        => SetDivRuleCore(property, divisor, precision);

    public RuleBuilder<TRecord> DivQuantized(Expression<Func<TRecord, short>> property, double divisor, int precision = 2)
        => SetDivRuleCore(property, divisor, precision);

    public RuleBuilder<TRecord> DivQuantized(Expression<Func<TRecord, short?>> property, double divisor, int precision = 2)
        => SetDivRuleCore(property, divisor, precision);

    public RuleBuilder<TRecord> DivQuantized(Expression<Func<TRecord, int>> property, double divisor, int precision = 2)
        => SetDivRuleCore(property, divisor, precision);

    public RuleBuilder<TRecord> DivQuantized(Expression<Func<TRecord, int?>> property, double divisor, int precision = 2)
        => SetDivRuleCore(property, divisor, precision);

    public RuleBuilder<TRecord> DivQuantized(Expression<Func<TRecord, uint>> property, double divisor, int precision = 2)
        => SetDivRuleCore(property, divisor, precision);

    public RuleBuilder<TRecord> DivQuantized(Expression<Func<TRecord, uint?>> property, double divisor, int precision = 2)
        => SetDivRuleCore(property, divisor, precision);

    public RuleBuilder<TRecord> DivQuantized(Expression<Func<TRecord, byte>> property, double divisor, int precision = 2)
        => SetDivRuleCore(property, divisor, precision);

    public RuleBuilder<TRecord> DivQuantized(Expression<Func<TRecord, byte?>> property, double divisor, int precision = 2)
        => SetDivRuleCore(property, divisor, precision);

    public RuleBuilder<TRecord> DivQuantized(Expression<Func<TRecord, float>> property, double divisor, int precision = 2)
        => SetDivRuleCore(property, divisor, precision);

    public RuleBuilder<TRecord> DivQuantized(Expression<Func<TRecord, float?>> property, double divisor, int precision = 2)
        => SetDivRuleCore(property, divisor, precision);

    // -------------------------------------------------------------------------
    // Color channel semantics (wbByteColors vs live RGBA)
    // -------------------------------------------------------------------------

    public RuleBuilder<TRecord> RgbIgnoreAlpha(Expression<Func<TRecord, Color>> property)
        => SetColorRuleCore(property, SemanticColorRuleKind.RgbIgnoreAlpha);

    public RuleBuilder<TRecord> RgbIgnoreAlpha(Expression<Func<TRecord, Color?>> property)
        => SetColorRuleCore(property, SemanticColorRuleKind.RgbIgnoreAlpha);

    public RuleBuilder<TRecord> RgbIgnoreAlpha(Expression<Func<TRecord, IReadOnlyList<Color>?>> property)
        => SetColorRuleCore(property, SemanticColorRuleKind.RgbIgnoreAlpha);

    public RuleBuilder<TRecord> LiveRgba(Expression<Func<TRecord, Color>> property)
        => SetColorRuleCore(property, SemanticColorRuleKind.LiveRgba);

    public RuleBuilder<TRecord> LiveRgba(Expression<Func<TRecord, Color?>> property)
        => SetColorRuleCore(property, SemanticColorRuleKind.LiveRgba);

    // -------------------------------------------------------------------------
    // Padding, cpIgnore, DontShow, cpBenign, cpBenignIfAdded, cpNormalIgnoreEmpty,
    // esOptionalAndMissing, FlagMask
    // -------------------------------------------------------------------------

    public RuleBuilder<TRecord> Ignore<TProp>(Expression<Func<TRecord, TProp>> property)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        SetPriority(entry, prop.Name, SemanticConflictPriority.Ignore);
        return this;
    }

    public RuleBuilder<TRecord> IgnoreWhen<TProp>(
        Expression<Func<TRecord, TProp>> property,
        Func<TRecord, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        if (entry.IgnorePredicate is not null)
        {
            throw new InvalidOperationException(
                $"IgnoreWhen is already registered for '{typeof(TRecord).Name}.{prop.Name}'.");
        }

        entry.IgnorePredicate = predicate;
        return this;
    }

    public RuleBuilder<TRecord> DontShowWhen<TProp>(
        Expression<Func<TRecord, TProp>> property,
        Func<TRecord, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        if (entry.DontShowPredicate is not null)
        {
            throw new InvalidOperationException(
                $"DontShowWhen is already registered for '{typeof(TRecord).Name}.{prop.Name}'.");
        }

        entry.DontShowPredicate = predicate;
        return this;
    }

    public RuleBuilder<TRecord> ConflictPriority<TProp>(
        Expression<Func<TRecord, TProp>> property,
        SemanticConflictPriority priority)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        SetPriority(entry, prop.Name, priority);
        return this;
    }

    public RuleBuilder<TRecord> ConflictPriorityWhen<TProp>(
        Expression<Func<TRecord, TProp>> property,
        Func<TRecord, SemanticConflictPriority> prioritySelector)
    {
        ArgumentNullException.ThrowIfNull(prioritySelector);
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        if (entry.ConflictPrioritySelector is not null)
        {
            throw new InvalidOperationException(
                $"ConflictPriorityWhen is already registered for '{typeof(TRecord).Name}.{prop.Name}'.");
        }

        entry.ConflictPrioritySelector = prioritySelector;
        return this;
    }

    public RuleBuilder<TRecord> Benign<TProp>(Expression<Func<TRecord, TProp>> property)
        => ConflictPriority(property, SemanticConflictPriority.Benign);

    public RuleBuilder<TRecord> BenignIfAdded<TProp>(Expression<Func<TRecord, TProp>> property)
        => ConflictPriority(property, SemanticConflictPriority.BenignIfAdded);

    public RuleBuilder<TRecord> IgnoreWhenEmpty<TProp>(Expression<Func<TRecord, TProp>> property)
        => ConflictPriority(property, SemanticConflictPriority.NormalIgnoreEmpty);

    public RuleBuilder<TRecord> OptionalAndMissing<TProp>(Expression<Func<TRecord, TProp>> property)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        entry.IsOptionalAndMissing = true;
        return this;
    }

    public RuleBuilder<TRecord> FlagMask<TProp>(Expression<Func<TRecord, TProp>> property, ulong liveBitMask)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        PropertyExpressionValidator.ValidateFlagMaskPropertyType(prop);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        if (entry.FlagLiveBitMask.HasValue && entry.FlagLiveBitMask.Value != liveBitMask)
        {
            throw new InvalidOperationException(
                $"Conflicting FlagMask rules registered for '{typeof(TRecord).Name}.{prop.Name}'.");
        }

        entry.FlagLiveBitMask = liveBitMask;
        return this;
    }

    // -------------------------------------------------------------------------
    // Strings & dfStringTrim
    // -------------------------------------------------------------------------

    public RuleBuilder<TRecord> CaseSensitiveString(Expression<Func<TRecord, string?>> property)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        SetStringCaseSensitivity(_recordEntry.GetOrCreateProperty(prop.Name), prop.Name, caseSensitive: true);
        return this;
    }

    public RuleBuilder<TRecord> CaseSensitiveString(Expression<Func<TRecord, IReadOnlyList<string?>?>> property)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        SetStringCaseSensitivity(_recordEntry.GetOrCreateProperty(prop.Name), prop.Name, caseSensitive: true);
        return this;
    }

    public RuleBuilder<TRecord> CaseSensitiveString(Expression<Func<TRecord, ReadOnlyMemorySlice<string?>>> property)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        SetStringCaseSensitivity(_recordEntry.GetOrCreateProperty(prop.Name), prop.Name, caseSensitive: true);
        return this;
    }

    public RuleBuilder<TRecord> CaseInsensitiveString(Expression<Func<TRecord, string?>> property)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        SetStringCaseSensitivity(_recordEntry.GetOrCreateProperty(prop.Name), prop.Name, caseSensitive: false);
        return this;
    }

    public RuleBuilder<TRecord> CaseSensitiveTranslatedString(Expression<Func<TRecord, ITranslatedStringGetter?>> property)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        SetStringCaseSensitivity(_recordEntry.GetOrCreateProperty(prop.Name), prop.Name, caseSensitive: true);
        return this;
    }

    public RuleBuilder<TRecord> CaseInsensitiveTranslatedString(Expression<Func<TRecord, ITranslatedStringGetter?>> property)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        SetStringCaseSensitivity(_recordEntry.GetOrCreateProperty(prop.Name), prop.Name, caseSensitive: false);
        return this;
    }

    public RuleBuilder<TRecord> CaseInsensitiveGenderedTranslatedString(
        Expression<Func<TRecord, IGenderedItemGetter<ITranslatedStringGetter?>?>> property)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        SetStringCaseSensitivity(_recordEntry.GetOrCreateProperty(prop.Name), prop.Name, caseSensitive: false);
        return this;
    }

    public RuleBuilder<TRecord> TrimString(Expression<Func<TRecord, string?>> property, bool? caseSensitive = null)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        entry.StringTrim = true;
        if (caseSensitive.HasValue)
        {
            SetStringCaseSensitivity(entry, prop.Name, caseSensitive.Value);
        }

        return this;
    }

    public RuleBuilder<TRecord> TrimTranslatedString(
        Expression<Func<TRecord, ITranslatedStringGetter?>> property,
        bool? caseSensitive = null)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        entry.StringTrim = true;
        if (caseSensitive.HasValue)
        {
            SetStringCaseSensitivity(entry, prop.Name, caseSensitive.Value);
        }

        return this;
    }

    // -------------------------------------------------------------------------
    // <ByteArray> rules: dfZeroSortKey & unremapped FormIDs
    // -------------------------------------------------------------------------

    public RuleBuilder<TRecord> ZeroSortKeyBytes(Expression<Func<TRecord, ReadOnlyMemorySlice<byte>>> property)
        => SetByteArrayRuleCore(property, new SemanticByteArrayRule(SemanticByteArrayRuleKind.ZeroSortKey));

    public RuleBuilder<TRecord> ZeroSortKeyBytes(Expression<Func<TRecord, ReadOnlyMemorySlice<byte>?>> property)
        => SetByteArrayRuleCore(property, new SemanticByteArrayRule(SemanticByteArrayRuleKind.ZeroSortKey));

    public RuleBuilder<TRecord> ZeroSortKeyBytes(Expression<Func<TRecord, byte[]?>> property)
        => SetByteArrayRuleCore(property, new SemanticByteArrayRule(SemanticByteArrayRuleKind.ZeroSortKey));

    public RuleBuilder<TRecord> FormIdByteArray(
        Expression<Func<TRecord, ReadOnlyMemorySlice<byte>?>> property,
        bool isSorted = false,
        int stride = 4,
        int formIdOffset = 0)
        => SetByteArrayRuleCore(property, CreateValidatedFormIdByteArrayRule(isSorted, stride, formIdOffset));

    public RuleBuilder<TRecord> FormIdByteArray(
        Expression<Func<TRecord, ReadOnlyMemorySlice<byte>>> property,
        bool isSorted = false,
        int stride = 4,
        int formIdOffset = 0)
        => SetByteArrayRuleCore(property, CreateValidatedFormIdByteArrayRule(isSorted, stride, formIdOffset));

    public RuleBuilder<TRecord> FormIdByteArray(
        Expression<Func<TRecord, byte[]?>> property,
        bool isSorted = false,
        int stride = 4,
        int formIdOffset = 0)
        => SetByteArrayRuleCore(property, CreateValidatedFormIdByteArrayRule(isSorted, stride, formIdOffset));

    // -------------------------------------------------------------------------
    // Custom property key extractor (for SetAfterLoad / Mutagen 0.54.4 workarounds)
    // -------------------------------------------------------------------------

    public RuleBuilder<TRecord> CustomKey<TProp>(
        Expression<Func<TRecord, TProp>> property,
        Func<TRecord, TProp, SemanticEvaluationContext, string?> keyExtractor)
    {
        ArgumentNullException.ThrowIfNull(keyExtractor);
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        if (entry.CustomKeyExtractor is not null)
        {
            throw new InvalidOperationException(
                $"CustomKey is already registered for '{typeof(TRecord).Name}.{prop.Name}'.");
        }

        entry.CustomKeyExtractor = keyExtractor;
        return this;
    }

    // -------------------------------------------------------------------------
    // Private validation & conflict-detection helpers
    // -------------------------------------------------------------------------

    private RuleBuilder<TRecord> SetFloatRuleCore<TProp>(
        Expression<Func<TRecord, TProp>> property,
        SemanticFloatRule floatRule)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        if (entry.FloatRule.Kind != SemanticFloatRuleKind.Default && entry.FloatRule != floatRule)
        {
            throw new InvalidOperationException(
                $"Conflicting float normalization rules registered for '{typeof(TRecord).Name}.{prop.Name}'.");
        }

        entry.FloatRule = floatRule;
        return this;
    }

    private RuleBuilder<TRecord> SetDivRuleCore<TProp>(
        Expression<Func<TRecord, TProp>> property,
        double divisor,
        int precision)
    {
        if (!double.IsFinite(divisor) || divisor <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(divisor), divisor, "DivQuantized divisor must be a positive finite number.");
        }

        if (precision < 0 || precision > 15)
        {
            throw new ArgumentOutOfRangeException(nameof(precision), precision, "DivQuantized precision must be between 0 and 15.");
        }

        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        var rule = new SemanticDivRule(divisor, precision);
        if (entry.DivRule is not null && entry.DivRule != rule)
        {
            throw new InvalidOperationException(
                $"Conflicting DivQuantized rules registered for '{typeof(TRecord).Name}.{prop.Name}'.");
        }

        entry.DivRule = rule;
        return this;
    }

    private RuleBuilder<TRecord> SetColorRuleCore<TProp>(
        Expression<Func<TRecord, TProp>> property,
        SemanticColorRuleKind colorRule)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        if (entry.ColorRule != SemanticColorRuleKind.Default && entry.ColorRule != colorRule)
        {
            throw new InvalidOperationException(
                $"Conflicting Color rules ({entry.ColorRule} vs. {colorRule}) registered for '{typeof(TRecord).Name}.{prop.Name}'.");
        }

        entry.ColorRule = colorRule;
        return this;
    }

    private RuleBuilder<TRecord> SetByteArrayRuleCore<TProp>(
        Expression<Func<TRecord, TProp>> property,
        SemanticByteArrayRule byteArrayRule)
    {
        var prop = PropertyExpressionValidator.ExtractAndValidateProperty(property);
        var entry = _recordEntry.GetOrCreateProperty(prop.Name);
        if (entry.ByteArrayRule.Kind != SemanticByteArrayRuleKind.Default && entry.ByteArrayRule != byteArrayRule)
        {
            throw new InvalidOperationException(
                $"Conflicting ByteArray rules registered for '{typeof(TRecord).Name}.{prop.Name}'.");
        }

        entry.ByteArrayRule = byteArrayRule;
        return this;
    }

    private static SemanticFloatRule CreateValidatedScaledFloatRule(
        double scale,
        int digits,
        double? min,
        double? max)
    {
        if (!double.IsFinite(scale) || scale == 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "Float scale must be a non-zero finite number.");
        }

        if (digits < -1 || digits > 15)
        {
            throw new ArgumentOutOfRangeException(nameof(digits), digits, "Float digits must be -1 (default) or between 0 and 15.");
        }

        if (min.HasValue && max.HasValue && min.Value > max.Value)
        {
            throw new ArgumentOutOfRangeException(nameof(min), min, $"Float clamp min ({min}) must not exceed max ({max}).");
        }

        return new SemanticFloatRule(SemanticFloatRuleKind.Scaled, scale, digits, min, max);
    }

    private static SemanticByteArrayRule CreateValidatedFormIdByteArrayRule(bool isSorted, int stride, int formIdOffset)
    {
        if (stride < 4)
        {
            throw new ArgumentOutOfRangeException(nameof(stride), stride, "FormIdByteArray stride must be at least 4 bytes.");
        }

        if (formIdOffset < 0 || formIdOffset + 4 > stride)
        {
            throw new ArgumentOutOfRangeException(
                nameof(formIdOffset),
                formIdOffset,
                $"FormIdByteArray formIdOffset ({formIdOffset}) + 4 must fit within stride ({stride}).");
        }

        return new SemanticByteArrayRule(SemanticByteArrayRuleKind.FormIdArray, isSorted, stride, formIdOffset);
    }

    private void SetPriority(MutablePropertyRuleEntry entry, string propName, SemanticConflictPriority priority)
    {
        if (entry.Priority.HasValue && entry.Priority.Value != priority)
        {
            throw new InvalidOperationException(
                $"Conflicting ConflictPriority rules ({entry.Priority.Value} vs. {priority}) registered for '{typeof(TRecord).Name}.{propName}'.");
        }

        entry.Priority = priority;
    }

    private void SetArrayOrdering(
        MutablePropertyRuleEntry entry,
        string propName,
        SemanticArrayOrdering ordering,
        Delegate? customSortKeySelector)
    {
        if (entry.ArrayOrdering != SemanticArrayOrdering.Default && entry.ArrayOrdering != ordering)
        {
            throw new InvalidOperationException(
                $"Conflicting array ordering rules ({entry.ArrayOrdering} vs. {ordering}) registered for '{typeof(TRecord).Name}.{propName}'.");
        }

        entry.ArrayOrdering = ordering;
        if (customSortKeySelector is not null)
        {
            if (entry.CustomElementSortKeySelector is not null)
            {
                throw new InvalidOperationException(
                    $"Custom sorted-array key selector is already registered for '{typeof(TRecord).Name}.{propName}'.");
            }

            entry.CustomElementSortKeySelector = customSortKeySelector;
        }
    }

    private void SetStringCaseSensitivity(MutablePropertyRuleEntry entry, string propName, bool caseSensitive)
    {
        if (entry.StringCaseSensitive.HasValue && entry.StringCaseSensitive.Value != caseSensitive)
        {
            throw new InvalidOperationException(
                $"Conflicting string case-sensitivity rules registered for '{typeof(TRecord).Name}.{propName}'.");
        }

        entry.StringCaseSensitive = caseSensitive;
    }
}

internal sealed class MutableRecordRuleEntry
{
    public bool NeverItm { get; set; }
    public bool AllowBenignConflictRemoval { get; set; }
    public bool UseEditorIdChaining { get; set; }
    public bool SupportsPartialForm { get; set; }
    public uint IgnoredHeaderFlagsMask { get; set; }
    public Delegate? DontShowHeaderFlagsSelector { get; set; }
    public HashSet<string> KeepInPartialFormProperties { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, MutablePropertyRuleEntry> Properties { get; } = new(StringComparer.Ordinal);

    public MutablePropertyRuleEntry GetOrCreateProperty(string propertyName)
    {
        if (!Properties.TryGetValue(propertyName, out var entry))
        {
            entry = new MutablePropertyRuleEntry();
            Properties[propertyName] = entry;
        }

        return entry;
    }

    public SemanticRecordRule ToImmutableRecordRule()
        => new(
            NeverItm: NeverItm,
            AllowBenignConflictRemoval: AllowBenignConflictRemoval,
            UseEditorIdChaining: UseEditorIdChaining,
            SupportsPartialForm: SupportsPartialForm,
            IgnoredHeaderFlagsMask: IgnoredHeaderFlagsMask,
            DontShowHeaderFlagsSelector: DontShowHeaderFlagsSelector,
            KeepInPartialFormProperties: KeepInPartialFormProperties.Count == 0
                ? FrozenSet<string>.Empty
                : KeepInPartialFormProperties.ToFrozenSet(StringComparer.Ordinal));

    public FrozenDictionary<string, SemanticPropertyRule> ToImmutablePropertyRules()
    {
        var dict = new Dictionary<string, SemanticPropertyRule>(Properties.Count, StringComparer.Ordinal);
        foreach (var (name, prop) in Properties)
        {
            dict[name] = prop.ToImmutable();
        }

        return dict.ToFrozenDictionary(StringComparer.Ordinal);
    }
}

internal sealed class MutablePropertyRuleEntry
{
    public SemanticConflictPriority? Priority { get; set; }
    public Delegate? ConflictPrioritySelector { get; set; }
    public Delegate? IgnorePredicate { get; set; }
    public Delegate? DontShowPredicate { get; set; }
    public SemanticArrayOrdering ArrayOrdering { get; set; }
    public Delegate? CustomElementSortKeySelector { get; set; }
    public SemanticFloatRule FloatRule { get; set; }
    public SemanticDivRule? DivRule { get; set; }
    public SemanticColorRuleKind ColorRule { get; set; }
    public bool? StringCaseSensitive { get; set; }
    public bool StringTrim { get; set; }
    public SemanticByteArrayRule ByteArrayRule { get; set; }
    public ulong? FlagLiveBitMask { get; set; }
    public bool IsOptionalAndMissing { get; set; }
    public bool KeepInPartialForm { get; set; }
    public Delegate? CustomKeyExtractor { get; set; }

    public SemanticPropertyRule ToImmutable()
        => new(
            Priority: Priority,
            ConflictPrioritySelector: ConflictPrioritySelector,
            IgnorePredicate: IgnorePredicate,
            DontShowPredicate: DontShowPredicate,
            ArrayOrdering: ArrayOrdering,
            CustomElementSortKeySelector: CustomElementSortKeySelector,
            FloatRule: FloatRule,
            DivRule: DivRule,
            ColorRule: ColorRule,
            StringRule: new SemanticStringRule(StringCaseSensitive, StringTrim),
            ByteArrayRule: ByteArrayRule,
            FlagLiveBitMask: FlagLiveBitMask,
            IsOptionalAndMissing: IsOptionalAndMissing,
            KeepInPartialForm: KeepInPartialForm,
            CustomKeyExtractor: CustomKeyExtractor);
}
