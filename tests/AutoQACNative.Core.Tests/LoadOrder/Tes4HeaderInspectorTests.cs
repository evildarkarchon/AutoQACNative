using System.Buffers.Binary;
using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.LoadOrder;

public sealed class Tes4HeaderInspectorTests : IDisposable
{
    private readonly LoadOrderTestHarness _harness = new("Tes4Header");

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void Inspect_ParsesFlagsVersionAndDeclaredMastersWithoutReadingPluginBody()
    {
        var timestamp = new DateTimeOffset(2025, 3, 14, 10, 30, 0, TimeSpan.Zero);
        var corruptTrailingBody = new byte[] { 0xFF, 0xFE, 0x00, 0xDE, 0xAD, 0xBE, 0xEF, 0x42 };

        var path = SyntheticPluginBuilder.WritePlugin(
            _harness.SandboxRoot,
            "SampleMod.esp",
            flags: SyntheticPluginBuilder.EsmFlag | SyntheticPluginBuilder.EslFlag | SyntheticPluginBuilder.LocalizedFlag,
            headerVersion: 1.71f,
            formVersion: 44,
            masters: ["Skyrim.esm", "Update.esm", "Dawnguard.esm"],
            lastWriteTimeUtc: timestamp,
            trailingBodyBytes: corruptTrailingBody);

        var result = _harness.HeaderInspector.Inspect(path, TargetGame.SkyrimSE);

        result.IsValid.ShouldBeTrue();
        result.ErrorMessage.ShouldBeNull();
        result.Header.ShouldNotBeNull();
        result.Header.Plugin.ShouldBe(PluginKey.Parse("SampleMod.esp"));
        result.Header.FilePath.ShouldBe(Path.GetFullPath(path));
        result.Header.HasEsmFlag.ShouldBeTrue();
        result.Header.HasEslFlag.ShouldBeTrue();
        result.Header.IsLocalized.ShouldBeTrue();
        result.Header.IsMasterForLoadOrder.ShouldBeTrue();
        result.Header.IsLightPlugin.ShouldBeTrue();
        result.Header.HeaderVersion.ShouldBe(1.71f);
        result.Header.FormVersion.ShouldBe((ushort)44);
        result.Header.DeclaredMasters.ShouldBe(
        [
            PluginKey.Parse("Skyrim.esm"),
            PluginKey.Parse("Update.esm"),
            PluginKey.Parse("Dawnguard.esm")
        ]);
        result.Header.LastWriteTimeUtc.ShouldBe(timestamp);
    }

    [Theory]
    [InlineData("PlainMaster.esm", 0u, false, false, true, false)]
    [InlineData("PlainLight.esl", 0u, false, false, true, true)]
    [InlineData("Regular.esp", 0u, false, false, false, false)]
    [InlineData("EsmFlagged.esp", SyntheticPluginBuilder.EsmFlag, true, false, true, false)]
    [InlineData("EslFlagged.esp", SyntheticPluginBuilder.EslFlag, false, true, false, true)]
    public void Inspect_ClassifiesEffectiveMasterAndLightStatusPerXEditExtensionAndFlagRules(
        string fileName,
        uint flags,
        bool expectedHasEsmFlag,
        bool expectedHasEslFlag,
        bool expectedIsMasterForLoadOrder,
        bool expectedIsLightPlugin)
    {
        var path = SyntheticPluginBuilder.WritePlugin(_harness.SandboxRoot, fileName, flags: flags);

        var result = _harness.HeaderInspector.Inspect(path, TargetGame.SkyrimSE);

        result.IsValid.ShouldBeTrue();
        result.Header.ShouldNotBeNull();
        result.Header.HasEsmFlag.ShouldBe(expectedHasEsmFlag);
        result.Header.HasEslFlag.ShouldBe(expectedHasEslFlag);
        result.Header.IsMasterForLoadOrder.ShouldBe(expectedIsMasterForLoadOrder);
        result.Header.IsLightPlugin.ShouldBe(expectedIsLightPlugin);
    }

    [Fact]
    public void Inspect_SupportsFallout4HeadersAndOverflowSubrecords()
    {
        var path = SyntheticPluginBuilder.WritePlugin(
            _harness.SandboxRoot,
            "FalloutPatch.esl",
            flags: SyntheticPluginBuilder.EslFlag | SyntheticPluginBuilder.LocalizedFlag,
            headerVersion: 1.0f,
            formVersion: 131,
            masters: ["Fallout4.esm", "DLCRobot.esm"],
            useOverflowForFirstMaster: true);

        var result = _harness.HeaderInspector.Inspect(path, TargetGame.Fallout4);

        result.IsValid.ShouldBeTrue();
        result.Header.ShouldNotBeNull();
        result.Header.HasEslFlag.ShouldBeTrue();
        result.Header.IsLocalized.ShouldBeTrue();
        result.Header.IsMasterForLoadOrder.ShouldBeTrue();
        result.Header.HeaderVersion.ShouldBe(1.0f);
        result.Header.FormVersion.ShouldBe((ushort)131);
        result.Header.DeclaredMasters.ShouldBe(
        [
            PluginKey.Parse("Fallout4.esm"),
            PluginKey.Parse("DLCRobot.esm")
        ]);
    }

    [Fact]
    public void Inspect_PreservesSelfReferencingMasterSoGraphValidatorCanReportCycle()
    {
        var path = SyntheticPluginBuilder.WritePlugin(
            _harness.SandboxRoot,
            "SelfLoop.esp",
            masters: ["Skyrim.esm", "SelfLoop.esp"]);

        var result = _harness.HeaderInspector.Inspect(path, TargetGame.SkyrimSE);

        result.IsValid.ShouldBeTrue();
        result.Header.ShouldNotBeNull();
        result.Header.DeclaredMasters.ShouldBe(
        [
            PluginKey.Parse("Skyrim.esm"),
            PluginKey.Parse("SelfLoop.esp")
        ]);
    }

    [Fact]
    public void Inspect_ReturnsStructuredErrorForMissingOrNonPluginFiles()
    {
        var missingPath = Path.Combine(_harness.SandboxRoot, "Missing.esp");
        var missingResult = _harness.HeaderInspector.Inspect(missingPath, TargetGame.SkyrimSE);
        missingResult.IsValid.ShouldBeFalse();
        missingResult.Plugin.ShouldBe(PluginKey.Parse("Missing.esp"));
        missingResult.ErrorMessage.ShouldNotBeNullOrWhiteSpace();

        var ghostPath = Path.Combine(_harness.SandboxRoot, "Disabled.esp.ghost");
        File.WriteAllBytes(ghostPath, [1, 2, 3]);
        var ghostResult = _harness.HeaderInspector.Inspect(ghostPath, TargetGame.SkyrimSE);
        ghostResult.IsValid.ShouldBeFalse();
        ghostResult.Plugin.ShouldBe(PluginKey.Null);
        ghostResult.ErrorMessage.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Inspect_ReturnsStructuredErrorForCorruptTruncatedOrInvalidMastHeaders()
    {
        // 1. Truncated (< 24 bytes)
        var shortPath = Path.Combine(_harness.SandboxRoot, "Truncated.esp");
        File.WriteAllBytes(shortPath, Encoding.ASCII.GetBytes("TES4short"));
        var shortResult = _harness.HeaderInspector.Inspect(shortPath, TargetGame.SkyrimSE);
        shortResult.IsValid.ShouldBeFalse();
        shortResult.ErrorMessage.ShouldNotBeNull();
        shortResult.ErrorMessage.ShouldContain("truncated");

        // 2. Non-TES4 signature
        var wrongSigPath = Path.Combine(_harness.SandboxRoot, "WrongSig.esp");
        var wrongSigBytes = new byte[24];
        Encoding.ASCII.GetBytes("GRUP", wrongSigBytes.AsSpan(0, 4));
        File.WriteAllBytes(wrongSigPath, wrongSigBytes);
        var wrongSigResult = _harness.HeaderInspector.Inspect(wrongSigPath, TargetGame.SkyrimSE);
        wrongSigResult.IsValid.ShouldBeFalse();
        wrongSigResult.ErrorMessage.ShouldNotBeNull();
        wrongSigResult.ErrorMessage.ShouldContain("TES4");

        // 3. Declared content length exceeds file size
        var oversizedPath = Path.Combine(_harness.SandboxRoot, "Oversized.esp");
        var oversizedBytes = new byte[24];
        Encoding.ASCII.GetBytes("TES4", oversizedBytes.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(oversizedBytes.AsSpan(4, 4), 1024u);
        File.WriteAllBytes(oversizedPath, oversizedBytes);
        var oversizedResult = _harness.HeaderInspector.Inspect(oversizedPath, TargetGame.SkyrimSE);
        oversizedResult.IsValid.ShouldBeFalse();
        oversizedResult.ErrorMessage.ShouldNotBeNull();
        oversizedResult.ErrorMessage.ShouldContain("exceeding file length");

        // 4. Truncated subrecord inside TES4 content
        var badSubPath = Path.Combine(_harness.SandboxRoot, "BadSubrecord.esp");
        var badSubBytes = new byte[24 + 8];
        Encoding.ASCII.GetBytes("TES4", badSubBytes.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(badSubBytes.AsSpan(4, 4), 8u);
        Encoding.ASCII.GetBytes("MAST", badSubBytes.AsSpan(24, 4));
        BinaryPrimitives.WriteUInt16LittleEndian(badSubBytes.AsSpan(28, 2), 99);
        File.WriteAllBytes(badSubPath, badSubBytes);
        var badSubResult = _harness.HeaderInspector.Inspect(badSubPath, TargetGame.SkyrimSE);
        badSubResult.IsValid.ShouldBeFalse();
        badSubResult.ErrorMessage.ShouldNotBeNullOrWhiteSpace();

        // 5. Invalid MAST filename (not .esm/.esp/.esl)
        var badMastPath = SyntheticPluginBuilder.WritePlugin(
            _harness.SandboxRoot,
            "BadMast.esp",
            masters: ["NotAPlugin.txt"]);
        var badMastResult = _harness.HeaderInspector.Inspect(badMastPath, TargetGame.SkyrimSE);
        badMastResult.IsValid.ShouldBeFalse();
        badMastResult.ErrorMessage.ShouldNotBeNull();
        badMastResult.ErrorMessage.ShouldContain("MAST");
    }
}
