using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Runtime;

public sealed class LaunchArgumentsParserTests
{
    [Fact]
    public void Parse_EmptyArguments_ReturnsSuccessWithNoOverrides()
    {
        var result = LaunchArgumentsParser.Parse(Array.Empty<string>());

        result.IsSuccess.ShouldBeTrue();
        result.Error.ShouldBeNull();
        result.Options.ShouldNotBeNull();
        result.Options.InitialGameOverride.ShouldBeNull();
        result.Options.ConfigDirectoryOverride.ShouldBeNull();
    }

    [Theory]
    [InlineData("SkyrimSE", TargetGame.SkyrimSE)]
    [InlineData("skyrimse", TargetGame.SkyrimSE)]
    [InlineData("FALLOUT4", TargetGame.Fallout4)]
    public void Parse_GameFlag_ParsesTargetGameCaseInsensitively(string rawGame, TargetGame expectedGame)
    {
        var result = LaunchArgumentsParser.Parse(["--game", rawGame]);

        result.IsSuccess.ShouldBeTrue();
        result.Options.ShouldNotBeNull();
        result.Options.InitialGameOverride.ShouldBe(expectedGame);
        result.Options.ConfigDirectoryOverride.ShouldBeNull();
    }

    [Fact]
    public void Parse_ConfigDirAndGameWithEqualsSyntax_ParsesBothOverrides()
    {
        var result = LaunchArgumentsParser.Parse([@"--config-dir=C:\Tools\AutoQACConfig", "--game=Fallout4"]);

        result.IsSuccess.ShouldBeTrue();
        result.Options.ShouldNotBeNull();
        result.Options.InitialGameOverride.ShouldBe(TargetGame.Fallout4);
        result.Options.ConfigDirectoryOverride.ShouldBe(@"C:\Tools\AutoQACConfig");
    }

    [Theory]
    [InlineData("--headless")]
    [InlineData("--clean")]
    [InlineData("-g")]
    [InlineData("MyMod.esp")]
    public void Parse_UnrecognizedArgument_ReturnsStructuredUsageError(string unknownArg)
    {
        var result = LaunchArgumentsParser.Parse([unknownArg]);

        result.IsSuccess.ShouldBeFalse();
        result.Options.ShouldBeNull();
        result.Error.ShouldNotBeNull();
        result.Error.Kind.ShouldBe(LaunchArgumentsErrorKind.UnrecognizedArgument);
        result.Error.OffendingArgument.ShouldBe(unknownArg);
        result.Error.SupportedOptions.Select(static o => o.Syntax)
            .ShouldBe(["--game <SkyrimSE|Fallout4>", "--config-dir <path>"]);
        result.Error.UsageText.ShouldContain("--game");
        result.Error.UsageText.ShouldContain("--config-dir");
        result.Error.UsageText.ShouldContain("GUI");
    }

    [Theory]
    [InlineData("--game")]
    [InlineData("--game=")]
    [InlineData("--config-dir")]
    [InlineData("--config-dir=   ")]
    public void Parse_MissingOptionValue_ReturnsMissingValueError(string optionArg)
    {
        var result = LaunchArgumentsParser.Parse([optionArg]);

        result.IsSuccess.ShouldBeFalse();
        result.Error.ShouldNotBeNull();
        result.Error.Kind.ShouldBe(LaunchArgumentsErrorKind.MissingValue);
    }

    [Fact]
    public void Parse_OptionFollowedDirectlyByAnotherFlag_ReturnsMissingValueError()
    {
        var result = LaunchArgumentsParser.Parse(["--config-dir", "--game", "SkyrimSE"]);

        result.IsSuccess.ShouldBeFalse();
        result.Error.ShouldNotBeNull();
        result.Error.Kind.ShouldBe(LaunchArgumentsErrorKind.MissingValue);
    }

    [Theory]
    [InlineData("Oblivion")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("SkyrimSE,Fallout4")]
    [InlineData("SkyrimSE, Fallout4")]
    public void Parse_InvalidGameValue_ReturnsInvalidGameValueError(string badGame)
    {
        var result = LaunchArgumentsParser.Parse(["--game", badGame]);

        result.IsSuccess.ShouldBeFalse();
        result.Error.ShouldNotBeNull();
        result.Error.Kind.ShouldBe(LaunchArgumentsErrorKind.InvalidGameValue);
        result.Error.OffendingArgument.ShouldBe(badGame);
    }

    [Fact]
    public void Parse_DuplicateOption_ReturnsDuplicateOptionError()
    {
        var result = LaunchArgumentsParser.Parse(["--game", "SkyrimSE", "--game", "Fallout4"]);

        result.IsSuccess.ShouldBeFalse();
        result.Error.ShouldNotBeNull();
        result.Error.Kind.ShouldBe(LaunchArgumentsErrorKind.DuplicateOption);
    }
}
