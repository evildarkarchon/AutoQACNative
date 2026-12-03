using System.Drawing;
using System.Globalization;
using System.Linq.Expressions;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Strings;
using Noggog;

namespace AutoQACNative.Core.Adapters.SemanticComparison;

/// <summary>
/// Strongly-typed leaf value adapter resolved once per property at expression-compilation time,
/// eliminating per-record runtime type switching and value-type boxing.
/// </summary>
internal interface ISemanticLeafAdapter<T>
{
    bool IsPresent(T value);
    string FormatKey(T value, SemanticEvaluationContext context);
    bool IsAllZero(T value);
}

internal static class SemanticLeafAdapterFactory
{
    public static bool TryCreate<T>(
        SemanticPropertyRule rule,
        bool isEditorIdProperty,
        out ISemanticLeafAdapter<T>? adapter)
    {
        var raw = TryCreateObject(typeof(T), rule, isEditorIdProperty);
        if (raw is ISemanticLeafAdapter<T> typed)
        {
            adapter = typed;
            return true;
        }

        adapter = null;
        return false;
    }

    private static object? TryCreateObject(Type type, SemanticPropertyRule rule, bool isEditorIdProperty)
    {
        var nullableUnderlying = Nullable.GetUnderlyingType(type);
        if (nullableUnderlying is not null)
        {
            var inner = TryCreateObject(nullableUnderlying, rule, isEditorIdProperty);
            if (inner is null)
            {
                return null;
            }

            var wrapperType = typeof(NullableLeafAdapter<>).MakeGenericType(nullableUnderlying);
            return Activator.CreateInstance(wrapperType, inner);
        }

        if (type == typeof(bool)) return BoolLeafAdapter.Instance;
        if (type == typeof(byte)) return new IntegralLeafAdapter<byte>(static v => v, rule.DivRule, rule.FlagLiveBitMask);
        if (type == typeof(sbyte)) return new IntegralLeafAdapter<sbyte>(static v => v, rule.DivRule, rule.FlagLiveBitMask);
        if (type == typeof(short)) return new IntegralLeafAdapter<short>(static v => v, rule.DivRule, rule.FlagLiveBitMask);
        if (type == typeof(ushort)) return new IntegralLeafAdapter<ushort>(static v => v, rule.DivRule, rule.FlagLiveBitMask);
        if (type == typeof(int)) return new IntegralLeafAdapter<int>(static v => v, rule.DivRule, rule.FlagLiveBitMask);
        if (type == typeof(uint)) return new IntegralLeafAdapter<uint>(static v => v, rule.DivRule, rule.FlagLiveBitMask);
        if (type == typeof(long)) return new IntegralLeafAdapter<long>(static v => v, rule.DivRule, rule.FlagLiveBitMask);
        if (type == typeof(ulong)) return new UInt64LeafAdapter(rule.FlagLiveBitMask);
        if (type == typeof(char)) return CharLeafAdapter.Instance;
        if (type.IsEnum) return Activator.CreateInstance(typeof(EnumLeafAdapter<>).MakeGenericType(type), rule.FlagLiveBitMask);
        if (type == typeof(float)) return new FloatLeafAdapter(rule.FloatRule, rule.DivRule);
        if (type == typeof(double)) return new DoubleLeafAdapter(rule.FloatRule);
        if (type == typeof(Half)) return new HalfLeafAdapter(rule.FloatRule);
        if (type == typeof(decimal)) return DecimalLeafAdapter.Instance;
        if (type == typeof(string)) return new StringLeafAdapter(rule.StringRule, defaultCaseSensitive: isEditorIdProperty);
        if (typeof(ITranslatedStringGetter).IsAssignableFrom(type)) return Activator.CreateInstance(typeof(TranslatedStringLeafAdapter<>).MakeGenericType(type), rule.StringRule);
        if (typeof(IAssetLinkGetter).IsAssignableFrom(type)) return Activator.CreateInstance(typeof(AssetLinkLeafAdapter<>).MakeGenericType(type));
        if (type == typeof(FormKey)) return FormKeyLeafAdapter.Instance;
        if (type == typeof(ModKey)) return ModKeyLeafAdapter.Instance;
        if (type == typeof(RecordType)) return RecordTypeLeafAdapter.Instance;
        if (typeof(IFormLinkGetter).IsAssignableFrom(type)) return Activator.CreateInstance(typeof(FormLinkLeafAdapter<>).MakeGenericType(type));
        if (CompiledSemanticWalkerFactory.TryGetGenericInterfaceArg(type, typeof(IFormLinkOrIndexGetter<>), out var majorArg))
            return Activator.CreateInstance(typeof(FormLinkOrIndexLeafAdapter<,>).MakeGenericType(type, majorArg));
        if (type == typeof(Color)) return new ColorLeafAdapter(rule.ColorRule);
        if (type == typeof(P2Float)) return new P2FloatLeafAdapter(rule.FloatRule);
        if (type == typeof(P3Float)) return new P3FloatLeafAdapter(rule.FloatRule);
        if (type == typeof(P2Double)) return new P2DoubleLeafAdapter(rule.FloatRule);
        if (type == typeof(P3Double)) return new P3DoubleLeafAdapter(rule.FloatRule);
        if (type == typeof(P2Int)) return P2IntLeafAdapter.Instance;
        if (type == typeof(P3Int)) return P3IntLeafAdapter.Instance;
        if (type == typeof(P2Int16)) return P2Int16LeafAdapter.Instance;
        if (type == typeof(P3Int16)) return P3Int16LeafAdapter.Instance;
        if (type == typeof(P2UInt8)) return P2UInt8LeafAdapter.Instance;
        if (type == typeof(P3UInt8)) return P3UInt8LeafAdapter.Instance;
        if (type == typeof(P3UInt16)) return P3UInt16LeafAdapter.Instance;
        if (type == typeof(Percent)) return new PercentLeafAdapter(rule.FloatRule);
        if (type == typeof(UDouble)) return new UDoubleLeafAdapter(rule.FloatRule);
        if (type == typeof(RangeFloat)) return new RangeFloatLeafAdapter(rule.FloatRule);
        if (type == typeof(RangeDouble)) return new RangeDoubleLeafAdapter(rule.FloatRule);
        if (type == typeof(RangeInt8)) return RangeInt8LeafAdapter.Instance;
        if (type == typeof(RangeUInt8)) return RangeUInt8LeafAdapter.Instance;
        if (type == typeof(RangeInt16)) return RangeInt16LeafAdapter.Instance;
        if (type == typeof(RangeUInt16)) return RangeUInt16LeafAdapter.Instance;
        if (type == typeof(RangeInt32)) return RangeInt32LeafAdapter.Instance;
        if (type == typeof(RangeUInt32)) return RangeUInt32LeafAdapter.Instance;
        if (type == typeof(RangeInt64)) return RangeInt64LeafAdapter.Instance;
        if (type == typeof(ReadOnlyMemorySlice<byte>)) return new ReadOnlyMemorySliceByteLeafAdapter(rule.ByteArrayRule);
        if (type == typeof(MemorySlice<byte>)) return new MemorySliceByteLeafAdapter(rule.ByteArrayRule);
        if (type == typeof(byte[])) return new ByteArrayLeafAdapter(rule.ByteArrayRule);
        if (type == typeof(ReadOnlyMemory<byte>)) return new ReadOnlyMemoryByteLeafAdapter(rule.ByteArrayRule);
        if (type == typeof(Guid)) return GuidLeafAdapter.Instance;
        if (type == typeof(DateTime)) return DateTimeLeafAdapter.Instance;

        return null;
    }

    private sealed class NullableLeafAdapter<TValue>(ISemanticLeafAdapter<TValue> inner) : ISemanticLeafAdapter<TValue?>
        where TValue : struct
    {
        public bool IsPresent(TValue? value) => value.HasValue && inner.IsPresent(value.Value);
        public string FormatKey(TValue? value, SemanticEvaluationContext context) => value.HasValue ? inner.FormatKey(value.Value, context) : string.Empty;
        public bool IsAllZero(TValue? value) => !value.HasValue || inner.IsAllZero(value.Value);
    }

    private sealed class BoolLeafAdapter : ISemanticLeafAdapter<bool>
    {
        public static BoolLeafAdapter Instance { get; } = new();
        public bool IsPresent(bool value) => true;
        public string FormatKey(bool value, SemanticEvaluationContext context) => value ? "1" : "0";
        public bool IsAllZero(bool value) => !value;
    }

    private sealed class CharLeafAdapter : ISemanticLeafAdapter<char>
    {
        public static CharLeafAdapter Instance { get; } = new();
        public bool IsPresent(char value) => true;
        public string FormatKey(char value, SemanticEvaluationContext context) => ((int)value).ToString("X4", CultureInfo.InvariantCulture);
        public bool IsAllZero(char value) => value == '\0';
    }

    private sealed class IntegralLeafAdapter<T>(
        Func<T, long> toInt64,
        SemanticDivRule? divRule,
        ulong? flagLiveBitMask) : ISemanticLeafAdapter<T>
        where T : struct
    {
        public bool IsPresent(T value) => true;

        public string FormatKey(T value, SemanticEvaluationContext context)
        {
            var raw = toInt64(value);
            if (flagLiveBitMask.HasValue)
            {
                return (unchecked((ulong)raw) & flagLiveBitMask.Value).ToString("X16", CultureInfo.InvariantCulture);
            }

            if (divRule is not null)
            {
                return SemanticValueNormalizers.NormalizeDivIntegerKey(raw, divRule);
            }

            if (raw == 0)
            {
                return "+0000000000000000";
            }

            var sign = raw < 0 ? '-' : '+';
            var magnitude = raw == long.MinValue ? (ulong)long.MaxValue + 1UL : (ulong)Math.Abs(raw);
            return string.Create(CultureInfo.InvariantCulture, $"{sign}{magnitude:X16}");
        }

        public bool IsAllZero(T value)
        {
            var raw = toInt64(value);
            return flagLiveBitMask.HasValue
                ? (unchecked((ulong)raw) & flagLiveBitMask.Value) == 0UL
                : raw == 0;
        }
    }

    private sealed class UInt64LeafAdapter(ulong? flagLiveBitMask) : ISemanticLeafAdapter<ulong>
    {
        public bool IsPresent(ulong value) => true;
        public string FormatKey(ulong value, SemanticEvaluationContext context)
            => string.Create(CultureInfo.InvariantCulture, $"+{(flagLiveBitMask.HasValue ? value & flagLiveBitMask.Value : value):X16}");
        public bool IsAllZero(ulong value)
            => (flagLiveBitMask.HasValue ? value & flagLiveBitMask.Value : value) == 0UL;
    }

    private sealed class EnumLeafAdapter<TEnum>(ulong? liveBitMask) : ISemanticLeafAdapter<TEnum>
        where TEnum : struct, Enum
    {
        private static readonly Func<TEnum, ulong> ToUInt64 = CompileToUInt64();

        public bool IsPresent(TEnum value) => true;

        public string FormatKey(TEnum value, SemanticEvaluationContext context)
        {
            var raw = ToUInt64(value);
            return (liveBitMask.HasValue ? raw & liveBitMask.Value : raw).ToString("X16", CultureInfo.InvariantCulture);
        }

        public bool IsAllZero(TEnum value)
        {
            var raw = ToUInt64(value);
            return (liveBitMask.HasValue ? raw & liveBitMask.Value : raw) == 0UL;
        }

        private static Func<TEnum, ulong> CompileToUInt64()
        {
            var param = Expression.Parameter(typeof(TEnum), "value");
            var underlying = Enum.GetUnderlyingType(typeof(TEnum));
            var asUInt64 = Expression.Convert(Expression.Convert(param, underlying), typeof(ulong));
            return Expression.Lambda<Func<TEnum, ulong>>(asUInt64, param).Compile();
        }
    }

    private sealed class FloatLeafAdapter(SemanticFloatRule floatRule, SemanticDivRule? divRule) : ISemanticLeafAdapter<float>
    {
        public bool IsPresent(float value) => true;
        public string FormatKey(float value, SemanticEvaluationContext context)
            => divRule is not null
                ? SemanticValueNormalizers.NormalizeDivFloatKey(value, divRule)
                : SemanticValueNormalizers.NormalizeFloatKey(value, floatRule);
        public bool IsAllZero(float value)
            => value == 0.0f || (float.IsFinite(value) && SemanticValueNormalizers.DoSingleSameValue(value, 0.0f));
    }

    private sealed class DoubleLeafAdapter(SemanticFloatRule floatRule) : ISemanticLeafAdapter<double>
    {
        public bool IsPresent(double value) => true;
        public string FormatKey(double value, SemanticEvaluationContext context) => SemanticValueNormalizers.NormalizeDoubleKey(value, floatRule);
        public bool IsAllZero(double value) => value == 0.0 || (double.IsFinite(value) && Math.Abs(value) <= 1e-12);
    }

    private sealed class HalfLeafAdapter(SemanticFloatRule floatRule) : ISemanticLeafAdapter<Half>
    {
        public bool IsPresent(Half value) => true;
        public string FormatKey(Half value, SemanticEvaluationContext context) => SemanticValueNormalizers.NormalizeFloatKey((float)value, floatRule);
        public bool IsAllZero(Half value) => (float)value == 0.0f;
    }

    private sealed class DecimalLeafAdapter : ISemanticLeafAdapter<decimal>
    {
        public static DecimalLeafAdapter Instance { get; } = new();
        public bool IsPresent(decimal value) => true;
        public string FormatKey(decimal value, SemanticEvaluationContext context) => value.ToString("G", CultureInfo.InvariantCulture);
        public bool IsAllZero(decimal value) => value == 0m;
    }

    private sealed class StringLeafAdapter(SemanticStringRule rule, bool defaultCaseSensitive) : ISemanticLeafAdapter<string?>
    {
        public bool IsPresent(string? value) => value is not null;
        public string FormatKey(string? value, SemanticEvaluationContext context)
            => value is null ? string.Empty : SemanticValueNormalizers.NormalizeStringKey(value, rule, defaultCaseSensitive);
        public bool IsAllZero(string? value) => string.IsNullOrEmpty(value);
    }

    private sealed class TranslatedStringLeafAdapter<T>(SemanticStringRule rule) : ISemanticLeafAdapter<T?>
        where T : class, ITranslatedStringGetter
    {
        public bool IsPresent(T? value) => value is not null;
        public string FormatKey(T? value, SemanticEvaluationContext context)
            => value is null ? string.Empty : SemanticValueNormalizers.NormalizeTranslatedStringKey(value, rule);
        public bool IsAllZero(T? value) => SemanticValueNormalizers.IsTranslatedStringAllZero(value);
    }

    private sealed class AssetLinkLeafAdapter<T> : ISemanticLeafAdapter<T?>
        where T : class, IAssetLinkGetter
    {
        public bool IsPresent(T? value) => value is not null;
        public string FormatKey(T? value, SemanticEvaluationContext context)
            => value is null ? string.Empty : SemanticValueNormalizers.NormalizeAssetLinkKey(value);
        public bool IsAllZero(T? value) => value is null || value.IsNull || string.IsNullOrEmpty(value.GivenPath);
    }

    private sealed class FormKeyLeafAdapter : ISemanticLeafAdapter<FormKey>
    {
        public static FormKeyLeafAdapter Instance { get; } = new();
        public bool IsPresent(FormKey value) => true;
        public string FormatKey(FormKey value, SemanticEvaluationContext context) => SemanticValueNormalizers.FormatFormKey(value);
        public bool IsAllZero(FormKey value) => value.IsNull;
    }

    private sealed class ModKeyLeafAdapter : ISemanticLeafAdapter<ModKey>
    {
        public static ModKeyLeafAdapter Instance { get; } = new();
        public bool IsPresent(ModKey value) => true;
        public string FormatKey(ModKey value, SemanticEvaluationContext context) => value.IsNull ? string.Empty : value.FileName.String.ToUpperInvariant();
        public bool IsAllZero(ModKey value) => value.IsNull;
    }

    private sealed class RecordTypeLeafAdapter : ISemanticLeafAdapter<RecordType>
    {
        public static RecordTypeLeafAdapter Instance { get; } = new();
        public bool IsPresent(RecordType value) => true;
        public string FormatKey(RecordType value, SemanticEvaluationContext context) => value.Type;
        public bool IsAllZero(RecordType value) => value.TypeInt == 0;
    }

    private sealed class FormLinkLeafAdapter<T> : ISemanticLeafAdapter<T?>
        where T : class, IFormLinkGetter
    {
        public bool IsPresent(T? value) => value is not null && value.FormKeyNullable.HasValue;
        public string FormatKey(T? value, SemanticEvaluationContext context)
            => value?.FormKeyNullable is { } fk ? SemanticValueNormalizers.FormatFormKey(fk) : string.Empty;
        public bool IsAllZero(T? value)
            => value?.FormKeyNullable is not { } fk || fk.IsNull;
    }

    private sealed class FormLinkOrIndexLeafAdapter<T, TMajor> : ISemanticLeafAdapter<T?>
        where T : class, IFormLinkOrIndexGetter<TMajor>
        where TMajor : class, Mutagen.Bethesda.Plugins.Records.IMajorRecordGetter
    {
        public bool IsPresent(T? value) => value is not null;

        public string FormatKey(T? value, SemanticEvaluationContext context)
        {
            if (value is null)
            {
                return string.Empty;
            }

            if (value.UsesLink())
            {
                var fk = value.Link.FormKeyNullable;
                return fk.HasValue ? "L:" + SemanticValueNormalizers.FormatFormKey(fk.Value) : "L:ABSENT";
            }

            var kind = value.UsesAlias() ? "A:" : value.UsesPackageData() ? "P:" : "I:";
            return string.Create(CultureInfo.InvariantCulture, $"{kind}{value.Index ?? 0:X8}");
        }

        public bool IsAllZero(T? value)
        {
            if (value is null)
            {
                return true;
            }

            return value.UsesLink()
                ? value.Link.FormKeyNullable is not { } fk || fk.IsNull
                : (value.Index ?? 0u) == 0u;
        }
    }

    private sealed class ColorLeafAdapter(SemanticColorRuleKind colorRule) : ISemanticLeafAdapter<Color>
    {
        public bool IsPresent(Color value) => true;
        public string FormatKey(Color value, SemanticEvaluationContext context) => SemanticValueNormalizers.NormalizeColorKey(value, colorRule);
        public bool IsAllZero(Color value) => colorRule == SemanticColorRuleKind.RgbIgnoreAlpha
            ? value.R == 0 && value.G == 0 && value.B == 0
            : value.R == 0 && value.G == 0 && value.B == 0 && value.A == 0;
    }

    private sealed class P2FloatLeafAdapter(SemanticFloatRule rule) : ISemanticLeafAdapter<P2Float>
    {
        public bool IsPresent(P2Float value) => true;
        public string FormatKey(P2Float value, SemanticEvaluationContext context) => SemanticValueNormalizers.NormalizeP2FloatKey(value, rule);
        public bool IsAllZero(P2Float value) => SemanticValueNormalizers.DoSingleSameValue(value.X, 0f) && SemanticValueNormalizers.DoSingleSameValue(value.Y, 0f);
    }

    private sealed class P3FloatLeafAdapter(SemanticFloatRule rule) : ISemanticLeafAdapter<P3Float>
    {
        public bool IsPresent(P3Float value) => true;
        public string FormatKey(P3Float value, SemanticEvaluationContext context) => SemanticValueNormalizers.NormalizeP3FloatKey(value, rule);
        public bool IsAllZero(P3Float value)
            => SemanticValueNormalizers.DoSingleSameValue(value.X, 0f)
                && SemanticValueNormalizers.DoSingleSameValue(value.Y, 0f)
                && SemanticValueNormalizers.DoSingleSameValue(value.Z, 0f);
    }

    private sealed class P2DoubleLeafAdapter(SemanticFloatRule rule) : ISemanticLeafAdapter<P2Double>
    {
        public bool IsPresent(P2Double value) => true;
        public string FormatKey(P2Double value, SemanticEvaluationContext context)
            => string.Concat(SemanticValueNormalizers.NormalizeDoubleKey(value.X, rule), "|", SemanticValueNormalizers.NormalizeDoubleKey(value.Y, rule));
        public bool IsAllZero(P2Double value) => value.X == 0.0 && value.Y == 0.0;
    }

    private sealed class P3DoubleLeafAdapter(SemanticFloatRule rule) : ISemanticLeafAdapter<P3Double>
    {
        public bool IsPresent(P3Double value) => true;
        public string FormatKey(P3Double value, SemanticEvaluationContext context)
            => string.Concat(
                SemanticValueNormalizers.NormalizeDoubleKey(value.X, rule), "|",
                SemanticValueNormalizers.NormalizeDoubleKey(value.Y, rule), "|",
                SemanticValueNormalizers.NormalizeDoubleKey(value.Z, rule));
        public bool IsAllZero(P3Double value) => value.X == 0.0 && value.Y == 0.0 && value.Z == 0.0;
    }

    private sealed class P2IntLeafAdapter : ISemanticLeafAdapter<P2Int>
    {
        public static P2IntLeafAdapter Instance { get; } = new();
        public bool IsPresent(P2Int value) => true;
        public string FormatKey(P2Int value, SemanticEvaluationContext context) => string.Create(CultureInfo.InvariantCulture, $"{value.X}|{value.Y}");
        public bool IsAllZero(P2Int value) => value.X == 0 && value.Y == 0;
    }

    private sealed class P3IntLeafAdapter : ISemanticLeafAdapter<P3Int>
    {
        public static P3IntLeafAdapter Instance { get; } = new();
        public bool IsPresent(P3Int value) => true;
        public string FormatKey(P3Int value, SemanticEvaluationContext context) => string.Create(CultureInfo.InvariantCulture, $"{value.X}|{value.Y}|{value.Z}");
        public bool IsAllZero(P3Int value) => value.X == 0 && value.Y == 0 && value.Z == 0;
    }

    private sealed class P2Int16LeafAdapter : ISemanticLeafAdapter<P2Int16>
    {
        public static P2Int16LeafAdapter Instance { get; } = new();
        public bool IsPresent(P2Int16 value) => true;
        public string FormatKey(P2Int16 value, SemanticEvaluationContext context) => string.Create(CultureInfo.InvariantCulture, $"{value.X}|{value.Y}");
        public bool IsAllZero(P2Int16 value) => value.X == 0 && value.Y == 0;
    }

    private sealed class P3Int16LeafAdapter : ISemanticLeafAdapter<P3Int16>
    {
        public static P3Int16LeafAdapter Instance { get; } = new();
        public bool IsPresent(P3Int16 value) => true;
        public string FormatKey(P3Int16 value, SemanticEvaluationContext context) => string.Create(CultureInfo.InvariantCulture, $"{value.X}|{value.Y}|{value.Z}");
        public bool IsAllZero(P3Int16 value) => value.X == 0 && value.Y == 0 && value.Z == 0;
    }

    private sealed class P2UInt8LeafAdapter : ISemanticLeafAdapter<P2UInt8>
    {
        public static P2UInt8LeafAdapter Instance { get; } = new();
        public bool IsPresent(P2UInt8 value) => true;
        public string FormatKey(P2UInt8 value, SemanticEvaluationContext context) => string.Create(CultureInfo.InvariantCulture, $"{value.X}|{value.Y}");
        public bool IsAllZero(P2UInt8 value) => value.X == 0 && value.Y == 0;
    }

    private sealed class P3UInt8LeafAdapter : ISemanticLeafAdapter<P3UInt8>
    {
        public static P3UInt8LeafAdapter Instance { get; } = new();
        public bool IsPresent(P3UInt8 value) => true;
        public string FormatKey(P3UInt8 value, SemanticEvaluationContext context) => string.Create(CultureInfo.InvariantCulture, $"{value.X}|{value.Y}|{value.Z}");
        public bool IsAllZero(P3UInt8 value) => value.X == 0 && value.Y == 0 && value.Z == 0;
    }

    private sealed class P3UInt16LeafAdapter : ISemanticLeafAdapter<P3UInt16>
    {
        public static P3UInt16LeafAdapter Instance { get; } = new();
        public bool IsPresent(P3UInt16 value) => true;
        public string FormatKey(P3UInt16 value, SemanticEvaluationContext context) => string.Create(CultureInfo.InvariantCulture, $"{value.X}|{value.Y}|{value.Z}");
        public bool IsAllZero(P3UInt16 value) => value.X == 0 && value.Y == 0 && value.Z == 0;
    }

    private sealed class PercentLeafAdapter(SemanticFloatRule rule) : ISemanticLeafAdapter<Percent>
    {
        public bool IsPresent(Percent value) => true;
        public string FormatKey(Percent value, SemanticEvaluationContext context) => SemanticValueNormalizers.NormalizeDoubleKey(value.Value, rule);
        public bool IsAllZero(Percent value) => value.Value == 0.0;
    }

    private sealed class UDoubleLeafAdapter(SemanticFloatRule rule) : ISemanticLeafAdapter<UDouble>
    {
        public bool IsPresent(UDouble value) => true;
        public string FormatKey(UDouble value, SemanticEvaluationContext context) => SemanticValueNormalizers.NormalizeDoubleKey(value.Value, rule);
        public bool IsAllZero(UDouble value) => value.Value == 0.0;
    }

    private sealed class RangeFloatLeafAdapter(SemanticFloatRule rule) : ISemanticLeafAdapter<RangeFloat>
    {
        public bool IsPresent(RangeFloat value) => true;
        public string FormatKey(RangeFloat value, SemanticEvaluationContext context)
            => string.Concat(SemanticValueNormalizers.NormalizeFloatKey(value.Min, rule), "|", SemanticValueNormalizers.NormalizeFloatKey(value.Max, rule));
        public bool IsAllZero(RangeFloat value) => SemanticValueNormalizers.DoSingleSameValue(value.Min, 0f) && SemanticValueNormalizers.DoSingleSameValue(value.Max, 0f);
    }

    private sealed class RangeDoubleLeafAdapter(SemanticFloatRule rule) : ISemanticLeafAdapter<RangeDouble>
    {
        public bool IsPresent(RangeDouble value) => true;
        public string FormatKey(RangeDouble value, SemanticEvaluationContext context)
            => string.Concat(SemanticValueNormalizers.NormalizeDoubleKey(value.Min, rule), "|", SemanticValueNormalizers.NormalizeDoubleKey(value.Max, rule));
        public bool IsAllZero(RangeDouble value) => value.Min == 0.0 && value.Max == 0.0;
    }

    private sealed class RangeInt8LeafAdapter : ISemanticLeafAdapter<RangeInt8>
    {
        public static RangeInt8LeafAdapter Instance { get; } = new();
        public bool IsPresent(RangeInt8 value) => true;
        public string FormatKey(RangeInt8 value, SemanticEvaluationContext context) => string.Create(CultureInfo.InvariantCulture, $"{value.Min}|{value.Max}");
        public bool IsAllZero(RangeInt8 value) => value.Min == 0 && value.Max == 0;
    }

    private sealed class RangeUInt8LeafAdapter : ISemanticLeafAdapter<RangeUInt8>
    {
        public static RangeUInt8LeafAdapter Instance { get; } = new();
        public bool IsPresent(RangeUInt8 value) => true;
        public string FormatKey(RangeUInt8 value, SemanticEvaluationContext context) => string.Create(CultureInfo.InvariantCulture, $"{value.Min}|{value.Max}");
        public bool IsAllZero(RangeUInt8 value) => value.Min == 0 && value.Max == 0;
    }

    private sealed class RangeInt16LeafAdapter : ISemanticLeafAdapter<RangeInt16>
    {
        public static RangeInt16LeafAdapter Instance { get; } = new();
        public bool IsPresent(RangeInt16 value) => true;
        public string FormatKey(RangeInt16 value, SemanticEvaluationContext context) => string.Create(CultureInfo.InvariantCulture, $"{value.Min}|{value.Max}");
        public bool IsAllZero(RangeInt16 value) => value.Min == 0 && value.Max == 0;
    }

    private sealed class RangeUInt16LeafAdapter : ISemanticLeafAdapter<RangeUInt16>
    {
        public static RangeUInt16LeafAdapter Instance { get; } = new();
        public bool IsPresent(RangeUInt16 value) => true;
        public string FormatKey(RangeUInt16 value, SemanticEvaluationContext context) => string.Create(CultureInfo.InvariantCulture, $"{value.Min}|{value.Max}");
        public bool IsAllZero(RangeUInt16 value) => value.Min == 0 && value.Max == 0;
    }

    private sealed class RangeInt32LeafAdapter : ISemanticLeafAdapter<RangeInt32>
    {
        public static RangeInt32LeafAdapter Instance { get; } = new();
        public bool IsPresent(RangeInt32 value) => true;
        public string FormatKey(RangeInt32 value, SemanticEvaluationContext context) => string.Create(CultureInfo.InvariantCulture, $"{value.Min}|{value.Max}");
        public bool IsAllZero(RangeInt32 value) => value.Min == 0 && value.Max == 0;
    }

    private sealed class RangeUInt32LeafAdapter : ISemanticLeafAdapter<RangeUInt32>
    {
        public static RangeUInt32LeafAdapter Instance { get; } = new();
        public bool IsPresent(RangeUInt32 value) => true;
        public string FormatKey(RangeUInt32 value, SemanticEvaluationContext context) => string.Create(CultureInfo.InvariantCulture, $"{value.Min}|{value.Max}");
        public bool IsAllZero(RangeUInt32 value) => value.Min == 0 && value.Max == 0;
    }

    private sealed class RangeInt64LeafAdapter : ISemanticLeafAdapter<RangeInt64>
    {
        public static RangeInt64LeafAdapter Instance { get; } = new();
        public bool IsPresent(RangeInt64 value) => true;
        public string FormatKey(RangeInt64 value, SemanticEvaluationContext context) => string.Create(CultureInfo.InvariantCulture, $"{value.Min}|{value.Max}");
        public bool IsAllZero(RangeInt64 value) => value.Min == 0 && value.Max == 0;
    }

    private sealed class ReadOnlyMemorySliceByteLeafAdapter(SemanticByteArrayRule rule) : ISemanticLeafAdapter<ReadOnlyMemorySlice<byte>>
    {
        public bool IsPresent(ReadOnlyMemorySlice<byte> value) => true;
        public string FormatKey(ReadOnlyMemorySlice<byte> value, SemanticEvaluationContext context) => SemanticValueNormalizers.NormalizeByteArrayKey(value.Span, rule, context);
        public bool IsAllZero(ReadOnlyMemorySlice<byte> value) => SemanticValueNormalizers.IsByteSpanAllZero(value.Span);
    }

    private sealed class MemorySliceByteLeafAdapter(SemanticByteArrayRule rule) : ISemanticLeafAdapter<MemorySlice<byte>>
    {
        public bool IsPresent(MemorySlice<byte> value) => true;
        public string FormatKey(MemorySlice<byte> value, SemanticEvaluationContext context) => SemanticValueNormalizers.NormalizeByteArrayKey(value.Span, rule, context);
        public bool IsAllZero(MemorySlice<byte> value) => SemanticValueNormalizers.IsByteSpanAllZero(value.Span);
    }

    private sealed class ByteArrayLeafAdapter(SemanticByteArrayRule rule) : ISemanticLeafAdapter<byte[]?>
    {
        public bool IsPresent(byte[]? value) => value is not null;
        public string FormatKey(byte[]? value, SemanticEvaluationContext context) => value is null ? string.Empty : SemanticValueNormalizers.NormalizeByteArrayKey(value, rule, context);
        public bool IsAllZero(byte[]? value) => value is null || SemanticValueNormalizers.IsByteSpanAllZero(value);
    }

    private sealed class ReadOnlyMemoryByteLeafAdapter(SemanticByteArrayRule rule) : ISemanticLeafAdapter<ReadOnlyMemory<byte>>
    {
        public bool IsPresent(ReadOnlyMemory<byte> value) => true;
        public string FormatKey(ReadOnlyMemory<byte> value, SemanticEvaluationContext context) => SemanticValueNormalizers.NormalizeByteArrayKey(value.Span, rule, context);
        public bool IsAllZero(ReadOnlyMemory<byte> value) => SemanticValueNormalizers.IsByteSpanAllZero(value.Span);
    }

    private sealed class GuidLeafAdapter : ISemanticLeafAdapter<Guid>
    {
        public static GuidLeafAdapter Instance { get; } = new();
        public bool IsPresent(Guid value) => true;
        public string FormatKey(Guid value, SemanticEvaluationContext context) => value.ToString("N");
        public bool IsAllZero(Guid value) => value == Guid.Empty;
    }

    private sealed class DateTimeLeafAdapter : ISemanticLeafAdapter<DateTime>
    {
        public static DateTimeLeafAdapter Instance { get; } = new();
        public bool IsPresent(DateTime value) => true;
        public string FormatKey(DateTime value, SemanticEvaluationContext context) => value.Ticks.ToString("X16", CultureInfo.InvariantCulture);
        public bool IsAllZero(DateTime value) => value.Ticks == 0;
    }
}
