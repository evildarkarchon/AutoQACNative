using AutoQACNative.Core.Domain;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Domain;

public sealed class DomainContractTests
{
    [Theory]
    [InlineData("Skyrim.esm", "Skyrim", PluginType.Master, "Skyrim.esm")]
    [InlineData("MyMod.esp", "MyMod", PluginType.Plugin, "MyMod.esp")]
    [InlineData("Creation.ESL", "Creation", PluginType.Light, "Creation.esl")]
    [InlineData("Dot.In.Name.EsM", "Dot.In.Name", PluginType.Master, "Dot.In.Name.esm")]
    public void PluginKey_Parse_ParsesValidPluginFileNames(
        string input,
        string expectedName,
        PluginType expectedType,
        string expectedFileName)
    {
        var key = PluginKey.Parse(input);

        key.Name.ShouldBe(expectedName);
        key.Type.ShouldBe(expectedType);
        key.FileName.ShouldBe(expectedFileName);
        key.ToString().ShouldBe(expectedFileName);
        key.IsNull.ShouldBeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".esm")]
    [InlineData("MyMod.ghost")]
    [InlineData("MyMod.txt")]
    [InlineData("NoExtension")]
    [InlineData(@"Data\Skyrim.esm")]
    [InlineData("Data/Skyrim.esm")]
    public void PluginKey_TryParse_RejectsInvalidFileNames(string? input)
    {
        PluginKey.TryParse(input, out var parsed).ShouldBeFalse();
        parsed.IsNull.ShouldBeTrue();
    }

    [Fact]
    public void PluginKey_EqualityAndHashing_AreCaseInsensitive()
    {
        var lower = PluginKey.Parse("skyrim.esm");
        var upper = PluginKey.Parse("SKYRIM.ESM");
        var differentType = PluginKey.Parse("Skyrim.esp");

        lower.ShouldBe(upper);
        (lower == upper).ShouldBeTrue();
        lower.GetHashCode().ShouldBe(upper.GetHashCode());
        lower.ShouldNotBe(differentType);
    }

    [Fact]
    public void RecordIdentity_FormatsCanonicalLabelWithOptionalEditorId()
    {
        var plugin = PluginKey.Parse("Skyrim.esm");
        var withEditorId = new RecordIdentity(plugin, 0x000123u, "REFR", "WhiterunMarker");
        var withoutEditorId = new RecordIdentity(plugin, 0x00ABCDEFu, "NAVM");

        withEditorId.DisplayLabel.ShouldBe("[REFR:000123:Skyrim.esm] WhiterunMarker");
        withoutEditorId.DisplayLabel.ShouldBe("[NAVM:ABCDEF:Skyrim.esm]");
    }

    [Fact]
    public void RecordIdentity_RejectsNullOriginatingPluginOrInvalidSignature()
    {
        Should.Throw<ArgumentException>(() => new RecordIdentity(default, 0x1u, "REFR"));
        Should.Throw<ArgumentException>(() => new RecordIdentity(PluginKey.Parse("Skyrim.esm"), 0x1u, "   "));
    }

    [Fact]
    public void CanonicalEnums_ExposeExactSpecifiedMembers()
    {
        Enum.GetNames<TargetGame>().ShouldBe(["SkyrimSE", "Fallout4"]);
        Enum.GetNames<CleaningStatus>().ShouldBe(
        [
            "Cleaned",
            "WouldClean",
            "AlreadyClean",
            "Skipped",
            "Failed",
            "Cancelled",
            "NotRun"
        ]);
        Enum.GetNames<LootCleaningStatus>().ShouldBe(["KnownDirty", "KnownClean", "Unknown"]);
    }
}
