using System.Buffers.Binary;
using System.Drawing;
using AutoQACNative.Core.Adapters.SemanticComparison;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Assets;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Strings;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Adapters.SemanticComparison;

public sealed class SemanticValueNormalizersTests
{
    private sealed class FakeUnresolvedTranslatedString : ITranslatedStringGetter, IOptionalStringsKeyGetter
    {
        public FakeUnresolvedTranslatedString(uint? stringsKey) => StringsKey = stringsKey;

        public uint? StringsKey { get; }
        public Language TargetLanguage => Language.English;
        public string? String { get => null; set => throw new NotSupportedException(); }
        public int NumLanguages => 0;
        public bool TryLookup(Language language, out string str) { str = null!; return false; }
        public TranslatedString DeepCopy() => new(Language.English);
        public IEnumerator<KeyValuePair<Language, string>> GetEnumerator() { yield break; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class TestAssetType : IAssetType
    {
        public static TestAssetType Instance { get; } = new();
        public string BaseFolder => "Meshes";
        public IEnumerable<string> FileExtensions => [".nif"];
    }

    private sealed class RawGivenPathAssetLink : IAssetLinkGetter
    {
        public RawGivenPathAssetLink(string givenPath)
        {
            GivenPath = givenPath;
            DataRelativePath = new DataRelativePath("Meshes\\Fallback.nif");
        }

        public IAssetType AssetTypeInstance => TestAssetType.Instance;
        public string GivenPath { get; }
        public DataRelativePath DataRelativePath { get; }
        public string Extension => ".nif";
        public IAssetType Type => TestAssetType.Instance;
        public bool IsNull => string.IsNullOrEmpty(GivenPath);
    }

    [Fact]
    public void NormalizeFloat_HandlesZeroDenormalsSingleResolutionNaNAndInfinities()
    {
        var zeroKey = SemanticValueNormalizers.NormalizeFloatKey(0.0f, SemanticFloatRule.Default);
        SemanticValueNormalizers.NormalizeFloatKey(-0.0f, SemanticFloatRule.Default).ShouldBe(zeroKey);
        SemanticValueNormalizers.NormalizeFloatKey(float.Epsilon, SemanticFloatRule.Default).ShouldBe(zeroKey);
        SemanticValueNormalizers.NormalizeFloatKey(4e-7f, SemanticFloatRule.Default).ShouldBe(zeroKey);
        SemanticValueNormalizers.NormalizeFloatKey(-4e-7f, SemanticFloatRule.Default).ShouldBe(zeroKey);
        SemanticValueNormalizers.NormalizeFloatKey(1e-5f, SemanticFloatRule.Default).ShouldNotBe(zeroKey);

        var nan1 = SemanticValueNormalizers.NormalizeFloatKey(float.NaN, SemanticFloatRule.Default);
        var nan2 = SemanticValueNormalizers.NormalizeFloatKey(BitConverter.Int32BitsToSingle(0x7FC0_1234), SemanticFloatRule.Default);
        var nan3 = SemanticValueNormalizers.NormalizeFloatKey(BitConverter.Int32BitsToSingle(unchecked((int)0xFFC0_0001)), SemanticFloatRule.Default);
        nan2.ShouldBe(nan1);
        nan3.ShouldBe(nan1);
        nan1.ShouldNotBe(zeroKey);

        var posInf = SemanticValueNormalizers.NormalizeFloatKey(float.PositiveInfinity, SemanticFloatRule.Default);
        var negInf = SemanticValueNormalizers.NormalizeFloatKey(float.NegativeInfinity, SemanticFloatRule.Default);
        posInf.ShouldNotBe(negInf);
        posInf.ShouldNotBe(nan1);
    }

    [Fact]
    public void NormalizeFloatAngle_WrapsRadiansTo0To2PiAndRoundsDegreesTo4Decimals()
    {
        var angleRule = new SemanticFloatRule(SemanticFloatRuleKind.FloatAngle);
        var zeroKey = SemanticValueNormalizers.NormalizeFloatKey(0.0f, angleRule);

        // 0, -0, 2*pi, -2*pi, 4*pi, and values within SingleResolution of 0 or 2*pi all collapse to 0.0000 deg
        SemanticValueNormalizers.NormalizeFloatKey(-0.0f, angleRule).ShouldBe(zeroKey);
        SemanticValueNormalizers.NormalizeFloatKey(2.0f * MathF.PI, angleRule).ShouldBe(zeroKey);
        SemanticValueNormalizers.NormalizeFloatKey(-2.0f * MathF.PI, angleRule).ShouldBe(zeroKey);
        SemanticValueNormalizers.NormalizeFloatKey(4.0f * MathF.PI, angleRule).ShouldBe(zeroKey);
        SemanticValueNormalizers.NormalizeFloatKey(2.0f * 3.1415927f, angleRule).ShouldBe(zeroKey);
        SemanticValueNormalizers.NormalizeFloatKey(2.0f * 3.1415927f - 1e-7f, angleRule).ShouldBe(zeroKey);

        // Negative radians wrap into [0, 2*pi): -pi/2 == 3*pi/2 (270.0000 deg), -pi == +pi (180.0000 deg)
        SemanticValueNormalizers.NormalizeFloatKey(-MathF.PI / 2.0f, angleRule)
            .ShouldBe(SemanticValueNormalizers.NormalizeFloatKey(3.0f * MathF.PI / 2.0f, angleRule));

        SemanticValueNormalizers.NormalizeFloatKey(-MathF.PI, angleRule)
            .ShouldBe(SemanticValueNormalizers.NormalizeFloatKey(MathF.PI, angleRule));

        // 4-decimal degree rounding: 45.00001 deg vs 45.00002 deg both round to 45.0000
        var rad45A = (float)(45.00001 * Math.PI / 180.0);
        var rad45B = (float)(45.00002 * Math.PI / 180.0);
        var rad45Diff = (float)(45.0010 * Math.PI / 180.0);

        SemanticValueNormalizers.NormalizeFloatKey(rad45A, angleRule)
            .ShouldBe(SemanticValueNormalizers.NormalizeFloatKey(rad45B, angleRule));
        SemanticValueNormalizers.NormalizeFloatKey(rad45A, angleRule)
            .ShouldNotBe(SemanticValueNormalizers.NormalizeFloatKey(rad45Diff, angleRule));
    }

    [Fact]
    public void NormalizeDegreeAngle_WrapsPreDegreedRotationsTo0To360And4Decimals()
    {
        var degRule = new SemanticFloatRule(SemanticFloatRuleKind.DegreeAngle);
        var zeroKey = SemanticValueNormalizers.NormalizeFloatKey(0.0f, degRule);

        SemanticValueNormalizers.NormalizeFloatKey(360.0f, degRule).ShouldBe(zeroKey);
        SemanticValueNormalizers.NormalizeFloatKey(-360.0f, degRule).ShouldBe(zeroKey);
        SemanticValueNormalizers.NormalizeFloatKey(-90.0f, degRule)
            .ShouldBe(SemanticValueNormalizers.NormalizeFloatKey(270.0f, degRule));
        SemanticValueNormalizers.NormalizeFloatKey(45.00001f, degRule)
            .ShouldBe(SemanticValueNormalizers.NormalizeFloatKey(45.00004f, degRule));
        SemanticValueNormalizers.NormalizeFloatKey(45.0000f, degRule)
            .ShouldNotBe(SemanticValueNormalizers.NormalizeFloatKey(45.0002f, degRule));
    }

    [Fact]
    public void NormalizeFloat_ScaledClampedAndColorChannelAvoidsGetColorByteWrapBug()
    {
        // Clamped + rounded scaled float (e.g., LIGH.FOV [0.001, 160], 4 digits)
        var fovRule = new SemanticFloatRule(SemanticFloatRuleKind.Scaled, Scale: 1.0, Digits: 4, Min: 0.001, Max: 160.0);
        SemanticValueNormalizers.NormalizeFloatKey(0.0f, fovRule)
            .ShouldBe(SemanticValueNormalizers.NormalizeFloatKey(0.001f, fovRule));
        SemanticValueNormalizers.NormalizeFloatKey(200.0f, fovRule)
            .ShouldBe(SemanticValueNormalizers.NormalizeFloatKey(160.0f, fovRule));

        // wbFloatColors channel: clamps v*255 to [0, 255] rounded to 0 digits
        // Mutagen's IBinaryStreamExt.GetColorByte(1.5f) checks f >= 255 and wraps (byte)382 == 126;
        // xEdit wbFloatColors clamps 1.0f, 1.5f, and 200.0f all to 255!
        var colorChanRule = new SemanticFloatRule(SemanticFloatRuleKind.ColorChannel, Scale: 255.0, Digits: 0, Min: 0.0, Max: 255.0);
        var maxKey = SemanticValueNormalizers.NormalizeFloatKey(1.0f, colorChanRule);
        SemanticValueNormalizers.NormalizeFloatKey(1.5f, colorChanRule).ShouldBe(maxKey);
        SemanticValueNormalizers.NormalizeFloatKey(200.0f, colorChanRule).ShouldBe(maxKey);
        SemanticValueNormalizers.NormalizeFloatKey(300.0f, colorChanRule).ShouldBe(maxKey);
        SemanticValueNormalizers.NormalizeFloatKey(0.5f, colorChanRule).ShouldNotBe(maxKey);

        var minKey = SemanticValueNormalizers.NormalizeFloatKey(0.0f, colorChanRule);
        SemanticValueNormalizers.NormalizeFloatKey(-0.25f, colorChanRule).ShouldBe(minKey);
    }

    [Fact]
    public void NormalizeDiv_AppliesLossy2DecimalWbDivAndWbDivFQuantization()
    {
        // INFO.ENAM.ResetHours uses wbDivF(2730.625, 2) -> raw uint16 2730 (0.99977) and 2731 (1.00014) both round to 1.00
        var resetHoursRule = new SemanticDivRule(2730.625, Precision: 2);
        SemanticValueNormalizers.NormalizeDivIntegerKey(2730, resetHoursRule)
            .ShouldBe(SemanticValueNormalizers.NormalizeDivIntegerKey(2731, resetHoursRule));
        SemanticValueNormalizers.NormalizeDivIntegerKey(2730, resetHoursRule)
            .ShouldNotBe(SemanticValueNormalizers.NormalizeDivIntegerKey(2758, resetHoursRule));

        // Float pre-divided form (e.g., NPC_.ACBS.LevelMult = raw / 100f)
        var levelMultRule = new SemanticDivRule(100.0, Precision: 2);
        SemanticValueNormalizers.NormalizeDivFloatKey(1.004f, levelMultRule)
            .ShouldBe(SemanticValueNormalizers.NormalizeDivFloatKey(0.996f, levelMultRule));
        SemanticValueNormalizers.NormalizeDivFloatKey(1.004f, levelMultRule)
            .ShouldNotBe(SemanticValueNormalizers.NormalizeDivFloatKey(1.01f, levelMultRule));
    }

    [Fact]
    public void NormalizeColor_MasksUnusedAlphaForWbByteColorsAndPreservesLiveRgba()
    {
        var c1 = Color.FromArgb(0x00, 0x10, 0x20, 0x30);
        var c2 = Color.FromArgb(0xFF, 0x10, 0x20, 0x30);
        var c3 = Color.FromArgb(0x00, 0x10, 0x20, 0x31);

        // wbByteColors (unused alpha byte ignored)
        SemanticValueNormalizers.NormalizeColorKey(c1, SemanticColorRuleKind.RgbIgnoreAlpha)
            .ShouldBe(SemanticValueNormalizers.NormalizeColorKey(c2, SemanticColorRuleKind.RgbIgnoreAlpha));
        SemanticValueNormalizers.NormalizeColorKey(c1, SemanticColorRuleKind.RgbIgnoreAlpha)
            .ShouldNotBe(SemanticValueNormalizers.NormalizeColorKey(c3, SemanticColorRuleKind.RgbIgnoreAlpha));

        // Live RGBA (default and explicit)
        SemanticValueNormalizers.NormalizeColorKey(c1, SemanticColorRuleKind.Default)
            .ShouldNotBe(SemanticValueNormalizers.NormalizeColorKey(c2, SemanticColorRuleKind.Default));
        SemanticValueNormalizers.NormalizeColorKey(c1, SemanticColorRuleKind.LiveRgba)
            .ShouldNotBe(SemanticValueNormalizers.NormalizeColorKey(c2, SemanticColorRuleKind.LiveRgba));
    }

    [Fact]
    public void NormalizeString_SupportsCaseInsensitiveCaseSensitiveAndDfStringTrim()
    {
        // Default plain string: case-insensitive
        var ciRule = new SemanticStringRule(CaseSensitive: false, Trim: false);
        SemanticValueNormalizers.NormalizeStringKey("IronSword", ciRule)
            .ShouldBe(SemanticValueNormalizers.NormalizeStringKey("ironsword", ciRule));

        // Case-sensitive (wbStringKC / EDID)
        var csRule = new SemanticStringRule(CaseSensitive: true, Trim: false);
        SemanticValueNormalizers.NormalizeStringKey("IronSword", csRule)
            .ShouldNotBe(SemanticValueNormalizers.NormalizeStringKey("ironsword", csRule));

        // dfStringTrim: trims ASCII <= 0x20; empty becomes single space " "; case-sensitive after trim
        var trimCsRule = new SemanticStringRule(CaseSensitive: true, Trim: true);
        SemanticValueNormalizers.NormalizeStringKey("  Hello World \t\r\n", trimCsRule)
            .ShouldBe(SemanticValueNormalizers.NormalizeStringKey("Hello World", trimCsRule));
        SemanticValueNormalizers.NormalizeStringKey("  Hello  ", trimCsRule)
            .ShouldNotBe(SemanticValueNormalizers.NormalizeStringKey("hello", trimCsRule));

        var emptySpaceKey = SemanticValueNormalizers.NormalizeStringKey(" ", trimCsRule);
        SemanticValueNormalizers.NormalizeStringKey("", trimCsRule).ShouldBe(emptySpaceKey);
        SemanticValueNormalizers.NormalizeStringKey("   \t\r\n  ", trimCsRule).ShouldBe(emptySpaceKey);
    }

    [Fact]
    public void NormalizeTranslatedString_ComparesAllLanguagesAndFallsBackToStringsKey()
    {
        var enFrA = new TranslatedString(Language.English,
            new KeyValuePair<Language, string>(Language.English, "Iron Sword"),
            new KeyValuePair<Language, string>(Language.French, "Epee de fer"));
        var enFrB = new TranslatedString(Language.English,
            new KeyValuePair<Language, string>(Language.English, "Iron Sword"),
            new KeyValuePair<Language, string>(Language.French, "Epee en fer"));
        var enFrLower = new TranslatedString(Language.English,
            new KeyValuePair<Language, string>(Language.English, "iron sword"),
            new KeyValuePair<Language, string>(Language.French, "epee de fer"));

        // Default wbLStringKC: case-sensitive across ALL languages
        var defaultRule = SemanticStringRule.Default;
        SemanticValueNormalizers.NormalizeTranslatedStringKey(enFrA, defaultRule)
            .ShouldNotBe(SemanticValueNormalizers.NormalizeTranslatedStringKey(enFrB, defaultRule));
        SemanticValueNormalizers.NormalizeTranslatedStringKey(enFrA, defaultRule)
            .ShouldNotBe(SemanticValueNormalizers.NormalizeTranslatedStringKey(enFrLower, defaultRule));

        // Case-insensitive wbLString exception
        var ciRule = new SemanticStringRule(CaseSensitive: false);
        SemanticValueNormalizers.NormalizeTranslatedStringKey(enFrA, ciRule)
            .ShouldBe(SemanticValueNormalizers.NormalizeTranslatedStringKey(enFrLower, ciRule));

        // Missing .STRINGS fallback via IOptionalStringsKeyGetter.StringsKey
        var unresolved1A = new FakeUnresolvedTranslatedString(0x0000_1234u);
        var unresolved1B = new FakeUnresolvedTranslatedString(0x0000_1234u);
        var unresolved2 = new FakeUnresolvedTranslatedString(0x0000_5678u);

        SemanticValueNormalizers.NormalizeTranslatedStringKey(unresolved1A, defaultRule)
            .ShouldBe(SemanticValueNormalizers.NormalizeTranslatedStringKey(unresolved1B, defaultRule));
        SemanticValueNormalizers.NormalizeTranslatedStringKey(unresolved1A, defaultRule)
            .ShouldNotBe(SemanticValueNormalizers.NormalizeTranslatedStringKey(unresolved2, defaultRule));
    }

    [Fact]
    public void NormalizeAssetLink_UsesGivenPathOrdinalIgnoreCaseNotDataRelativePath()
    {
        var a = new RawGivenPathAssetLink("Meshes\\Weapons\\IronSword.nif");
        var b = new RawGivenPathAssetLink("meshes\\weapons\\ironsword.nif");
        var c = new RawGivenPathAssetLink("Data\\Meshes\\Weapons\\IronSword.nif");

        SemanticValueNormalizers.NormalizeAssetLinkKey(a)
            .ShouldBe(SemanticValueNormalizers.NormalizeAssetLinkKey(b));
        SemanticValueNormalizers.NormalizeAssetLinkKey(a)
            .ShouldNotBe(SemanticValueNormalizers.NormalizeAssetLinkKey(c));
    }

    [Fact]
    public void NormalizeByteArray_SupportsZeroSortKeyAndUnremappedFormIdRemapping()
    {
        // dfZeroSortKey: length-only equality
        var zeroRule = new SemanticByteArrayRule(SemanticByteArrayRuleKind.ZeroSortKey);
        SemanticValueNormalizers.NormalizeByteArrayKey([0x01, 0x02, 0x03], zeroRule, SemanticEvaluationContext.Empty)
            .ShouldBe(SemanticValueNormalizers.NormalizeByteArrayKey([0xAA, 0xBB, 0xCC], zeroRule, SemanticEvaluationContext.Empty));
        SemanticValueNormalizers.NormalizeByteArrayKey([0x01, 0x02, 0x03], zeroRule, SemanticEvaluationContext.Empty)
            .ShouldNotBe(SemanticValueNormalizers.NormalizeByteArrayKey([0x01, 0x02], zeroRule, SemanticEvaluationContext.Empty));

        // Unremapped FormIDs in <ByteArray> across two Plugins with DIFFERENT master indices
        var skyrim = ModKey.FromNameAndExtension("Skyrim.esm");
        var update = ModKey.FromNameAndExtension("Update.esm");
        var modA = ModKey.FromNameAndExtension("ModA.esp");
        var modB = ModKey.FromNameAndExtension("ModB.esp");

        // ModA masters: [0]=Skyrim.esm, [1]=Update.esm
        var mastersA = SeparatedMasterPackage.Factory(
            GameRelease.SkyrimSE,
            modA,
            MasterStyle.Full,
            new MasterReferenceCollection(modA, [new MasterReference { Master = skyrim }, new MasterReference { Master = update }]),
            masterFlagLookup: null);

        // ModB masters: [0]=Update.esm, [1]=Skyrim.esm (swapped order!)
        var mastersB = SeparatedMasterPackage.Factory(
            GameRelease.SkyrimSE,
            modB,
            MasterStyle.Full,
            new MasterReferenceCollection(modB, [new MasterReference { Master = update }, new MasterReference { Master = skyrim }]),
            masterFlagLookup: null);

        var ctxA = new SemanticEvaluationContext(modA, mastersA);
        var ctxB = new SemanticEvaluationContext(modB, mastersB);

        // Two FormIDs: 0x00001234 (Skyrim.esm) and 0x01005678 (Update.esm) in ModA
        // Same FormIDs in ModB: 0x01001234 (Skyrim.esm) and 0x00005678 (Update.esm)
        byte[] bytesA = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(bytesA.AsSpan(0, 4), 0x0000_1234u);
        BinaryPrimitives.WriteUInt32LittleEndian(bytesA.AsSpan(4, 4), 0x0100_5678u);

        byte[] bytesBSameOrder = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(bytesBSameOrder.AsSpan(0, 4), 0x0100_1234u);
        BinaryPrimitives.WriteUInt32LittleEndian(bytesBSameOrder.AsSpan(4, 4), 0x0000_5678u);

        byte[] bytesBSwappedOrder = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(bytesBSwappedOrder.AsSpan(0, 4), 0x0000_5678u);
        BinaryPrimitives.WriteUInt32LittleEndian(bytesBSwappedOrder.AsSpan(4, 4), 0x0100_1234u);

        var unsortedFormIdRule = new SemanticByteArrayRule(SemanticByteArrayRuleKind.FormIdArray, IsSorted: false);
        SemanticValueNormalizers.NormalizeByteArrayKey(bytesA, unsortedFormIdRule, ctxA)
            .ShouldBe(SemanticValueNormalizers.NormalizeByteArrayKey(bytesBSameOrder, unsortedFormIdRule, ctxB));
        SemanticValueNormalizers.NormalizeByteArrayKey(bytesA, unsortedFormIdRule, ctxA)
            .ShouldNotBe(SemanticValueNormalizers.NormalizeByteArrayKey(bytesBSwappedOrder, unsortedFormIdRule, ctxB));

        // Sorted FormIdByteArray (e.g., NAVI.NVSI) ignores element order while preserving multiset counts
        var sortedFormIdRule = new SemanticByteArrayRule(SemanticByteArrayRuleKind.FormIdArray, IsSorted: true);
        SemanticValueNormalizers.NormalizeByteArrayKey(bytesA, sortedFormIdRule, ctxA)
            .ShouldBe(SemanticValueNormalizers.NormalizeByteArrayKey(bytesBSwappedOrder, sortedFormIdRule, ctxB));
    }

    [Fact]
    public void NormalizeFloat_AppliesDefaultWbFloatDigits6RoundingForSinglePrecision()
    {
        // TES5Edit/Core/wbInterface.pas:75, 20641, 20970: default fkSingle uses wbFloatDigits = 6.
        // 1-ULP IEEE-754 float differences on real official DLCs (e.g. REFR.Scale, TREE.CNAM) match at 6 decimals.
        SemanticValueNormalizers.NormalizeFloatKey(0.79999995f, SemanticFloatRule.Default)
            .ShouldBe(SemanticValueNormalizers.NormalizeFloatKey(0.8f, SemanticFloatRule.Default));
        SemanticValueNormalizers.NormalizeFloatKey(0.39999998f, SemanticFloatRule.Default)
            .ShouldBe(SemanticValueNormalizers.NormalizeFloatKey(0.4f, SemanticFloatRule.Default));
        SemanticValueNormalizers.NormalizeFloatKey(2.1699998f, SemanticFloatRule.Default)
            .ShouldBe(SemanticValueNormalizers.NormalizeFloatKey(2.17f, SemanticFloatRule.Default));

        // Clamped Scaled float with default digits (-1) also rounds to 6 decimals (e.g. Skyrim wbXSCL [0, 10])
        var scaleRule = new SemanticFloatRule(SemanticFloatRuleKind.Scaled, Scale: 1.0, Digits: -1, Min: 0.0, Max: 10.0);
        SemanticValueNormalizers.NormalizeFloatKey(0.79999995f, scaleRule)
            .ShouldBe(SemanticValueNormalizers.NormalizeFloatKey(0.8f, scaleRule));

        // Differences >= 1e-6 remain distinct
        SemanticValueNormalizers.NormalizeFloatKey(0.800001f, SemanticFloatRule.Default)
            .ShouldNotBe(SemanticValueNormalizers.NormalizeFloatKey(0.800002f, SemanticFloatRule.Default));
    }
}
