using System.Buffers.Binary;
using System.Drawing;
using System.Globalization;
using System.Text;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Strings;
using Noggog;

namespace AutoQACNative.Core.Adapters.SemanticComparison;

/// <summary>
/// Canonical value normalizers implementing exact TES5Edit <c>ToSortKey</c> parity for floats,
/// <c>wbFloatAngle</c>, scaled/clamped floats, <c>wbDiv</c>/<c>wbDivF</c>, <c>wbByteColors</c>,
/// <c>wbFloatColors</c>, strings, <c>dfStringTrim</c>, all-language <see cref="ITranslatedStringGetter"/>
/// (+ <see cref="IOptionalStringsKeyGetter.StringsKey"/> fallback), <see cref="IAssetLinkGetter.GivenPath"/>,
/// <c>dfZeroSortKey</c>, and unremapped <c>&lt;ByteArray&gt;</c> FormIDs.
/// </summary>
public static class SemanticValueNormalizers
{
    /// <summary>
    /// Exact <c>SingleResolution</c> constant from <c>TES5Edit/Core/wbInterface.pas:6636</c>.
    /// </summary>
    public const float SingleResolution = 0.000000499999999999999999999f;

    /// <summary>
    /// Exact <c>OnePi</c> / <c>TwoPi</c> constants from <c>TES5Edit/Core/wbInterface.pas:6623, 30864</c>.
    /// </summary>
    private const float OnePi = 3.1415927f;
    private const double TwoPi = 2.0 * OnePi;
    private const double RadiansToDegreesScale = 180.0 / Math.PI;
    private const int AngleDigits = 4;

    // Exact TES5Edit/Core/wbInterface.pas:75, 20641-20645 defaults:
    // fkSingle uses wbFloatDigits = 6; fkDouble uses wbFloatDigits * 2 = 12.
    private const int DefaultSingleDigits = 6;
    private const int DefaultDoubleDigits = 12;

    private const string NanKey = "__NAN__";
    private const string PosInfKey = "__+INF__";
    private const string NegInfKey = "__-INF__";
    private const string PosMaxKey = "__+MAX__";
    private const string NegMaxKey = "__-MAX__";

    /// <summary>
    /// Exact port of <c>DoSingleSameValue</c> (<c>TES5Edit/Core/wbInterface.pas:6634-6639</c>).
    /// </summary>
    public static bool DoSingleSameValue(float a, float b)
        => MathF.Abs(a - b) <= MathF.Max(MathF.Min(MathF.Abs(a), MathF.Abs(b)) * SingleResolution, SingleResolution);

    /// <summary>
    /// Normalizes a 32-bit float into a canonical TES5Edit sort-key string according to <paramref name="rule"/>.
    /// </summary>
    public static string NormalizeFloatKey(float value, SemanticFloatRule rule)
    {
        if (float.IsNaN(value))
        {
            return NanKey;
        }

        if (float.IsPositiveInfinity(value))
        {
            return PosInfKey;
        }

        if (float.IsNegativeInfinity(value))
        {
            return NegInfKey;
        }

        if (rule.Kind == SemanticFloatRuleKind.Default)
        {
            if (value == float.MaxValue)
            {
                return PosMaxKey;
            }

            if (value == -float.MaxValue)
            {
                return NegMaxKey;
            }
        }

        double normalized = value;
        if (normalized != 0.0 && (float.IsSubnormal(value) || DoSingleSameValue(value, 0.0f)))
        {
            normalized = 0.0;
        }

        switch (rule.Kind)
        {
            case SemanticFloatRuleKind.FloatAngle:
                normalized = NormalizeRadiansToDegrees(normalized);
                if (double.IsNaN(normalized))
                {
                    return NanKey;
                }

                return FormatFiniteDoubleKey(normalized, AngleDigits);

            case SemanticFloatRuleKind.DegreeAngle:
                normalized = NormalizeDegrees(normalized);
                if (double.IsNaN(normalized))
                {
                    return NanKey;
                }

                return FormatFiniteDoubleKey(normalized, AngleDigits);

            case SemanticFloatRuleKind.ColorChannel:
            {
                // xEdit wbFloatColors clamps raw channel * 255 to [0, 255] rounded to 0 decimal digits,
                // avoiding Mutagen IBinaryStreamExt.GetColorByte's (f >= 255) modulo-256 wrap bug.
                var byteValue = NormalizeColorFloatChannelToByte(value);
                return FormatFiniteDoubleKey(byteValue, 0);
            }

            case SemanticFloatRuleKind.Scaled:
                return NormalizeScaledDouble(normalized, rule, DefaultSingleDigits);

            default:
                return FormatFiniteDoubleKey(normalized, DefaultSingleDigits);
        }
    }

    public static string NormalizeDoubleKey(double value, SemanticFloatRule rule)
    {
        if (double.IsNaN(value))
        {
            return NanKey;
        }

        if (double.IsPositiveInfinity(value))
        {
            return PosInfKey;
        }

        if (double.IsNegativeInfinity(value))
        {
            return NegInfKey;
        }

        if (rule.Kind == SemanticFloatRuleKind.Default)
        {
            if (value == double.MaxValue)
            {
                return PosMaxKey;
            }

            if (value == -double.MaxValue)
            {
                return NegMaxKey;
            }
        }

        var normalized = value;
        if (normalized != 0.0 && (double.IsSubnormal(value) || Math.Abs(value) <= 1e-12))
        {
            normalized = 0.0;
        }

        return rule.Kind switch
        {
            SemanticFloatRuleKind.FloatAngle => FormatFiniteDoubleKey(NormalizeRadiansToDegrees(normalized), AngleDigits),
            SemanticFloatRuleKind.DegreeAngle => FormatFiniteDoubleKey(NormalizeDegrees(normalized), AngleDigits),
            SemanticFloatRuleKind.ColorChannel => FormatFiniteDoubleKey(NormalizeColorFloatChannelToByte((float)normalized), 0),
            SemanticFloatRuleKind.Scaled => NormalizeScaledDouble(normalized, rule, DefaultDoubleDigits),
            _ => FormatFiniteDoubleKey(normalized, DefaultDoubleDigits)
        };
    }

    /// <summary>
    /// Converts a raw <c>wbFloatColors</c> float channel into a clamped byte <c>[0, 255]</c>
    /// matching TES5Edit (<c>Clamp(v * 255, 0, 255)</c> rounded to 0 digits) rather than Mutagen's
    /// buggy <c>GetColorByte</c> (<c>f &gt;= 255</c>).
    /// </summary>
    public static byte NormalizeColorFloatChannelToByte(float rawFloat)
    {
        if (float.IsNaN(rawFloat) || rawFloat <= 0.0f)
        {
            return 0;
        }

        if (float.IsPositiveInfinity(rawFloat) || rawFloat >= 1.0f)
        {
            return byte.MaxValue;
        }

        var scaled = Math.Round(rawFloat * 255.0, 0, MidpointRounding.ToEven);
        return (byte)Math.Clamp(scaled, 0.0, 255.0);
    }

    public static string NormalizeP2FloatKey(P2Float value, SemanticFloatRule rule)
        => string.Concat(NormalizeFloatKey(value.X, rule), "|", NormalizeFloatKey(value.Y, rule));

    public static string NormalizeP3FloatKey(P3Float value, SemanticFloatRule rule)
        => string.Concat(
            NormalizeFloatKey(value.X, rule),
            "|",
            NormalizeFloatKey(value.Y, rule),
            "|",
            NormalizeFloatKey(value.Z, rule));

    /// <summary>
    /// Exact port of <c>TwbDivDef.ToSortKey</c> / <c>TwbDivFDef.ToSortKey</c>
    /// (<c>TES5Edit/Core/wbInterface.pas:23343-23407</c>) for raw integer properties.
    /// </summary>
    public static string NormalizeDivIntegerKey(long rawValue, SemanticDivRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var rounded = Math.Round(rawValue / rule.Divisor, rule.Precision, MidpointRounding.ToEven);
        return FormatQuantizedDivKey(rounded, rule.Divisor);
    }

    /// <summary>
    /// Lossy <c>wbDiv</c>/<c>wbDivF</c> quantization for properties that Mutagen already pre-divided
    /// into a <see cref="float"/> (e.g., <c>INFO.ENAM.ResetHours</c>, <c>NPC_.ACBS.LevelMult</c>).
    /// </summary>
    public static string NormalizeDivFloatKey(float preDividedValue, SemanticDivRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        if (float.IsNaN(preDividedValue))
        {
            return NanKey;
        }

        if (float.IsPositiveInfinity(preDividedValue))
        {
            return PosInfKey;
        }

        if (float.IsNegativeInfinity(preDividedValue))
        {
            return NegInfKey;
        }

        var rounded = Math.Round(preDividedValue, rule.Precision, MidpointRounding.ToEven);
        return FormatQuantizedDivKey(rounded, rule.Divisor);
    }

    private static string FormatQuantizedDivKey(double roundedValue, double divisor)
    {
        var reEncoded = (long)Math.Round(roundedValue * divisor, 0, MidpointRounding.ToEven);
        if (reEncoded == 0)
        {
            return "+0000000000000000";
        }

        var sign = reEncoded < 0 ? '-' : '+';
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{Math.Abs(reEncoded):X16}");
    }

    public static string NormalizeColorKey(Color color, SemanticColorRuleKind rule)
        => rule == SemanticColorRuleKind.RgbIgnoreAlpha
            ? string.Create(CultureInfo.InvariantCulture, $"{color.R:X2}{color.G:X2}{color.B:X2}")
            : string.Create(CultureInfo.InvariantCulture, $"{color.R:X2}{color.G:X2}{color.B:X2}{color.A:X2}");

    /// <summary>
    /// Normalizes a plain string according to case-sensitivity and <c>dfStringTrim</c>.
    /// When <see cref="SemanticStringRule.CaseSensitive"/> is null, uses <paramref name="defaultCaseSensitive"/>.
    /// </summary>
    public static string NormalizeStringKey(
        string value,
        SemanticStringRule rule,
        bool defaultCaseSensitive = false)
    {
        ArgumentNullException.ThrowIfNull(value);

        var processed = rule.Trim ? TrimDelphiAscii(value) : value;
        var caseSensitive = rule.CaseSensitive ?? defaultCaseSensitive;
        return caseSensitive ? processed : processed.ToUpperInvariant();
    }

    /// <summary>
    /// Normalizes an <see cref="ITranslatedStringGetter"/> across ALL registered languages,
    /// defaulting to case-sensitive (<c>wbLStringKC</c>) and falling back to
    /// <see cref="IOptionalStringsKeyGetter.StringsKey"/> when <c>.STRINGS</c> lookups are absent.
    /// </summary>
    public static string NormalizeTranslatedStringKey(
        ITranslatedStringGetter value,
        SemanticStringRule rule)
    {
        ArgumentNullException.ThrowIfNull(value);

        var entries = new List<KeyValuePair<Language, string>>();
        foreach (var pair in value)
        {
            entries.Add(pair);
        }

        if (entries.Count == 0)
        {
            if (value is IOptionalStringsKeyGetter { StringsKey: { } stringsKey })
            {
                return string.Create(CultureInfo.InvariantCulture, $"__STRINGS_KEY__:{stringsKey:X8}");
            }

            return rule.Trim ? " " : string.Empty;
        }

        entries.Sort(static (a, b) => ((int)a.Key).CompareTo((int)b.Key));

        var sb = new StringBuilder(entries.Count * 16);
        for (var i = 0; i < entries.Count; i++)
        {
            if (i > 0)
            {
                sb.Append('\u001E');
            }

            var normalized = NormalizeStringKey(entries[i].Value, rule, defaultCaseSensitive: true);
            sb.Append((int)entries[i].Key);
            sb.Append('\u001F');
            sb.Append(normalized);
        }

        return sb.ToString();
    }

    public static bool IsTranslatedStringAllZero(ITranslatedStringGetter? value)
    {
        if (value is null)
        {
            return true;
        }

        var hadAny = false;
        foreach (var pair in value)
        {
            hadAny = true;
            if (!string.IsNullOrEmpty(pair.Value))
            {
                return false;
            }
        }

        if (!hadAny && value is IOptionalStringsKeyGetter { StringsKey: { } key })
        {
            return key == 0;
        }

        return true;
    }

    /// <summary>
    /// Normalizes an <see cref="IAssetLinkGetter"/> using <see cref="IAssetLinkGetter.GivenPath"/>
    /// with ordinal case-insensitivity (never <see cref="IAssetLinkGetter.DataRelativePath"/>).
    /// </summary>
    public static string NormalizeAssetLinkKey(IAssetLinkGetter value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return (value.GivenPath ?? string.Empty).ToUpperInvariant();
    }

    /// <summary>
    /// Normalizes a binary slice according to <see cref="SemanticByteArrayRule"/>:
    /// exact bytes, <c>dfZeroSortKey</c> (length-only), or remapped <c>FormID</c> chunks (sorted or unsorted).
    /// </summary>
    public static string NormalizeByteArrayKey(
        ReadOnlySpan<byte> bytes,
        SemanticByteArrayRule rule,
        SemanticEvaluationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        switch (rule.Kind)
        {
            case SemanticByteArrayRuleKind.ZeroSortKey:
                return string.Create(CultureInfo.InvariantCulture, $"__ZERO_BYTES__:{bytes.Length}");

            case SemanticByteArrayRuleKind.FormIdArray:
                return NormalizeFormIdByteArray(bytes, rule, context);

            default:
                return Convert.ToHexString(bytes);
        }
    }

    public static bool IsByteSpanAllZero(ReadOnlySpan<byte> bytes)
    {
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] != 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Exact port of Delphi <c>SysUtils.Trim</c> + <c>dfStringTrim</c> empty-to-space replacement
    /// (<c>TES5Edit/Core/wbInterface.pas:20545-20551</c>): trims leading and trailing characters
    /// with code point <c>&lt;= 0x20</c>, and replaces an empty result with <c>" "</c>.
    /// </summary>
    public static string TrimDelphiAscii(string value)
    {
        var start = 0;
        var end = value.Length - 1;

        while (start <= end && value[start] <= '\u0020')
        {
            start++;
        }

        while (end >= start && value[end] <= '\u0020')
        {
            end--;
        }

        if (start > end)
        {
            return " ";
        }

        return start == 0 && end == value.Length - 1
            ? value
            : value.Substring(start, end - start + 1);
    }

    private static double NormalizeRadiansToDegrees(double radians)
    {
        var r = radians;

        if (Math.Abs(r / TwoPi) > 100.0)
        {
            r -= Math.Sign(r) * TwoPi * Math.Truncate(Math.Abs(r / TwoPi) - 100.0);
            if (Math.Abs(r / TwoPi) > 101.0)
            {
                return double.NaN;
            }
        }

        while (r < 0.0)
        {
            r += TwoPi;
        }

        while (r > TwoPi)
        {
            r -= TwoPi;
        }

        if (DoSingleSameValue((float)r, 0.0f) || r < 0.0)
        {
            r = 0.0;
        }

        if (DoSingleSameValue((float)r, (float)TwoPi) || r > TwoPi)
        {
            r = 0.0;
        }

        var degrees = Math.Round(r * RadiansToDegreesScale, AngleDigits, MidpointRounding.ToEven);
        if (degrees >= 360.0 || degrees == 0.0)
        {
            degrees = 0.0;
        }

        return degrees;
    }

    private static double NormalizeDegrees(double degrees)
    {
        var d = degrees;

        if (Math.Abs(d / 360.0) > 100.0)
        {
            d -= Math.Sign(d) * 360.0 * Math.Truncate(Math.Abs(d / 360.0) - 100.0);
            if (Math.Abs(d / 360.0) > 101.0)
            {
                return double.NaN;
            }
        }

        while (d < 0.0)
        {
            d += 360.0;
        }

        while (d >= 360.0)
        {
            d -= 360.0;
        }

        var asRad = (float)(d * (Math.PI / 180.0));
        if (DoSingleSameValue(asRad, 0.0f) || DoSingleSameValue(asRad, (float)TwoPi))
        {
            d = 0.0;
        }

        var rounded = Math.Round(d, AngleDigits, MidpointRounding.ToEven);
        if (rounded >= 360.0 || rounded == 0.0)
        {
            rounded = 0.0;
        }

        return rounded;
    }

    private static string NormalizeScaledDouble(double value, SemanticFloatRule rule, int defaultDigits)
    {
        var normalized = value;
        if (rule.Min.HasValue && normalized < rule.Min.Value)
        {
            normalized = rule.Min.Value;
        }

        if (rule.Max.HasValue && normalized > rule.Max.Value)
        {
            normalized = rule.Max.Value;
        }

        if (rule.Scale != 1.0)
        {
            normalized *= rule.Scale;
        }

        if (double.IsNaN(normalized))
        {
            return NanKey;
        }

        if (double.IsPositiveInfinity(normalized))
        {
            return PosInfKey;
        }

        if (double.IsNegativeInfinity(normalized))
        {
            return NegInfKey;
        }

        var effectiveDigits = rule.Digits >= 0 ? rule.Digits : defaultDigits;
        return FormatFiniteDoubleKey(normalized, effectiveDigits);
    }

    private static string FormatFiniteDoubleKey(double value, int digits)
    {
        if (double.IsNaN(value))
        {
            return NanKey;
        }

        if (double.IsPositiveInfinity(value))
        {
            return PosInfKey;
        }

        if (double.IsNegativeInfinity(value))
        {
            return NegInfKey;
        }

        double rounded;
        string formattedAbs;

        if (digits >= 0)
        {
            rounded = Math.Round(value, digits, MidpointRounding.ToEven);
            if (rounded == 0.0)
            {
                rounded = 0.0;
            }

            formattedAbs = Math.Abs(rounded).ToString($"F{digits}", CultureInfo.InvariantCulture);
        }
        else
        {
            rounded = value == 0.0 ? 0.0 : value;
            formattedAbs = Math.Abs(rounded).ToString("F19", CultureInfo.InvariantCulture);
        }

        if (formattedAbs.Length < 39)
        {
            formattedAbs = formattedAbs.PadLeft(39, '0');
        }

        var sign = rounded < 0.0 ? '-' : '+';
        return sign + formattedAbs;
    }

    private static string NormalizeFormIdByteArray(
        ReadOnlySpan<byte> bytes,
        SemanticByteArrayRule rule,
        SemanticEvaluationContext context)
    {
        if (bytes.IsEmpty)
        {
            return string.Empty;
        }

        var stride = rule.Stride;
        var formIdOffset = rule.FormIdOffset;
        var chunkCount = bytes.Length / stride;
        var remainderCount = bytes.Length % stride;
        var chunkKeys = new string[chunkCount];

        for (var i = 0; i < chunkCount; i++)
        {
            var chunk = bytes.Slice(i * stride, stride);
            var rawFormId = BinaryPrimitives.ReadUInt32LittleEndian(chunk.Slice(formIdOffset, 4));
            var formKeyToken = FormatRemappedFormId(rawFormId, context);

            if (stride == 4)
            {
                chunkKeys[i] = formKeyToken;
            }
            else
            {
                var prefixHex = formIdOffset > 0 ? Convert.ToHexString(chunk.Slice(0, formIdOffset)) : string.Empty;
                var suffixStart = formIdOffset + 4;
                var suffixHex = suffixStart < stride ? Convert.ToHexString(chunk.Slice(suffixStart)) : string.Empty;
                chunkKeys[i] = string.Concat(prefixHex, "|", formKeyToken, "|", suffixHex);
            }
        }

        if (rule.IsSorted && chunkCount > 1)
        {
            Array.Sort(chunkKeys, StringComparer.Ordinal);
        }

        var sb = new StringBuilder(chunkCount * 24 + remainderCount * 2 + 8);
        for (var i = 0; i < chunkCount; i++)
        {
            if (i > 0)
            {
                sb.Append(';');
            }

            sb.Append(chunkKeys[i]);
        }

        if (remainderCount > 0)
        {
            sb.Append("|REM:");
            sb.Append(Convert.ToHexString(bytes.Slice(chunkCount * stride, remainderCount)));
        }

        return sb.ToString();
    }

    private static string FormatRemappedFormId(uint rawFormId, SemanticEvaluationContext context)
    {
        if (rawFormId == 0)
        {
            return "000000:Null";
        }

        if (context.MasterReferences is not null)
        {
            var formKey = context.MasterReferences.GetFormKey(new FormID(rawFormId), reference: true);
            return FormatFormKey(formKey);
        }

        return string.Create(CultureInfo.InvariantCulture, $"RAW:{rawFormId:X8}");
    }

    public static string FormatFormKey(FormKey formKey)
        => formKey.IsNull
            ? "000000:Null"
            : string.Create(CultureInfo.InvariantCulture, $"{formKey.ID:X6}:{formKey.ModKey.FileName.String.ToUpperInvariant()}");
}
