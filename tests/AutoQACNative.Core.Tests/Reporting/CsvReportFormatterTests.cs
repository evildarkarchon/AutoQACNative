using System.Text;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Reporting;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Reporting;

public sealed class CsvReportFormatterTests
{
    private readonly CsvReportFormatter _formatter = new();

    [Fact]
    public void Format_SinglePlugin_EmitsExactHeaderAndRfc4180RowsWithCrLf()
    {
        var skyrim = PluginKey.Parse("Skyrim.esm");
        var result = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("Example.esp"),
            Status = CleaningStatus.Cleaned,
            Findings =
            [
                new CleaningFinding(
                    CleaningFindingCategory.Itm,
                    1,
                    new RecordIdentity(skyrim, 0x00012345u, "REFR", "MyRef"),
                    CleaningFindingAction.Removed),
                new CleaningFinding(
                    CleaningFindingCategory.EmptyGroup,
                    2,
                    null,
                    CleaningFindingAction.Pruned,
                    "Group \"CELL\", empty\nmultiline")
            ]
        };

        var csv = _formatter.Format(result);

        var expected =
            "Plugin,Status,Pass,Category,FormID,Signature,EditorID,Action,Detail\r\n" +
            "Example.esp,Cleaned,1,Itm,00012345,REFR,MyRef,Removed,\r\n" +
            "Example.esp,Cleaned,2,EmptyGroup,,,,Pruned,\"Group \"\"CELL\"\", empty\nmultiline\"\r\n";

        csv.ShouldBe(expected);
    }

    [Fact]
    public void Format_FullRun_AggregatesFindingsAcrossPluginsAndSkipsZeroFindingPlugins()
    {
        var skyrim = PluginKey.Parse("Skyrim.esm");
        var report = new CleaningRunReport
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\Skyrim\Data",
            StartedAtUtc = DateTimeOffset.UtcNow,
            CompletedAtUtc = DateTimeOffset.UtcNow.AddSeconds(2),
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("First.esp"),
                    Status = CleaningStatus.Cleaned,
                    Findings =
                    [
                        new CleaningFinding(
                            CleaningFindingCategory.Udr,
                            1,
                            new RecordIdentity(skyrim, 0x000000FFu, "REFR", "TreeRef"),
                            CleaningFindingAction.UndeletedAndDisabled,
                            "Z=-30000")
                    ]
                },
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("CleanPlugin.esp"),
                    Status = CleaningStatus.AlreadyClean
                },
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("Second.esp"),
                    Status = CleaningStatus.WouldClean,
                    Findings =
                    [
                        new CleaningFinding(
                            CleaningFindingCategory.DeletedNavmesh,
                            1,
                            new RecordIdentity(skyrim, 0x000ABC01u, "NAVM"),
                            CleaningFindingAction.Reported)
                    ]
                }
            ]
        };

        var csv = _formatter.Format(report);

        var expected =
            "Plugin,Status,Pass,Category,FormID,Signature,EditorID,Action,Detail\r\n" +
            "First.esp,Cleaned,1,Udr,000000FF,REFR,TreeRef,UndeletedAndDisabled,Z=-30000\r\n" +
            "Second.esp,WouldClean,1,DeletedNavmesh,000ABC01,NAVM,,Reported,\r\n";

        csv.ShouldBe(expected);
    }

    [Theory]
    [InlineData("=SUM(A1:A2)", "'=SUM(A1:A2)")]
    [InlineData("+1+1", "'+1+1")]
    [InlineData("@SUM(1,2)", "\"'@SUM(1,2)\"")]
    [InlineData("\t=cmd", "'\t=cmd")]
    [InlineData("\r=cmd", "\"'\r=cmd\"")]
    [InlineData("-foo", "'-foo")]
    [InlineData("-1+1", "'-1+1")]
    [InlineData("-", "'-")]
    [InlineData("-42.", "'-42.")]
    [InlineData("-1.2.3", "'-1.2.3")]
    [InlineData("-2+3*cmd|' /C calc'!A0", "'-2+3*cmd|' /C calc'!A0")]
    [InlineData("-42", "-42")]
    [InlineData("-3.14", "-3.14")]
    [InlineData("-.5", "-.5")]
    [InlineData("NormalText", "NormalText")]
    public void Format_NeutralizesSpreadsheetFormulaTriggersWhilePreservingNegativeNumbers(
        string rawDetail,
        string expectedCsvCell)
    {
        var skyrim = PluginKey.Parse("Skyrim.esm");
        var result = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("Mod.esp"),
            Status = CleaningStatus.Cleaned,
            Findings =
            [
                new CleaningFinding(
                    CleaningFindingCategory.Itm,
                    1,
                    new RecordIdentity(skyrim, 0x00000001u, "MISC", "SafeEdid"),
                    CleaningFindingAction.Removed,
                    rawDetail)
            ]
        };

        var csv = _formatter.Format(result);
        var expected =
            "Plugin,Status,Pass,Category,FormID,Signature,EditorID,Action,Detail\r\n" +
            $"Mod.esp,Cleaned,1,Itm,00000001,MISC,SafeEdid,Removed,{expectedCsvCell}\r\n";

        csv.ShouldBe(expected);
    }

    [Fact]
    public void Format_NeutralizesFormulaTriggersInEditorIdAndCraftedPluginName()
    {
        var skyrim = PluginKey.Parse("Skyrim.esm");
        var result = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("=SUM(A1,B1).esp"),
            Status = CleaningStatus.Cleaned,
            Findings =
            [
                new CleaningFinding(
                    CleaningFindingCategory.Itm,
                    1,
                    new RecordIdentity(skyrim, 0x0000000Au, "REFR", "=CMD(\"a,b\")"),
                    CleaningFindingAction.Removed,
                    "+42")
            ]
        };

        var csv = _formatter.Format(result);

        var expected =
            "Plugin,Status,Pass,Category,FormID,Signature,EditorID,Action,Detail\r\n" +
            "\"'=SUM(A1,B1).esp\",Cleaned,1,Itm,0000000A,REFR,\"'=CMD(\"\"a,b\"\")\",Removed,'+42\r\n";

        csv.ShouldBe(expected);
    }

    [Fact]
    public void FormatUtf8Bom_PrependsUtf8ByteOrderMarkAndPreservesUnicodeContent()
    {
        var skyrim = PluginKey.Parse("Skyrim.esm");
        var result = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("CaféMod.esp"),
            Status = CleaningStatus.Cleaned,
            Findings =
            [
                new CleaningFinding(
                    CleaningFindingCategory.Itm,
                    1,
                    new RecordIdentity(skyrim, 0x00000042u, "BOOK", "TomeOfÉlan"),
                    CleaningFindingAction.Removed,
                    "Note — UTF-8")
            ]
        };

        var report = new CleaningRunReport
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\Skyrim\Data",
            StartedAtUtc = DateTimeOffset.UtcNow,
            CompletedAtUtc = DateTimeOffset.UtcNow,
            Results = [result]
        };

        var pluginBytes = _formatter.FormatUtf8Bom(result);
        var runBytes = _formatter.FormatUtf8Bom(report);

        pluginBytes.ShouldBe(runBytes);
        pluginBytes.Length.ShouldBeGreaterThan(3);
        pluginBytes[0].ShouldBe((byte)0xEF);
        pluginBytes[1].ShouldBe((byte)0xBB);
        pluginBytes[2].ShouldBe((byte)0xBF);

        var decoded = Encoding.UTF8.GetString(pluginBytes, 3, pluginBytes.Length - 3);
        decoded.ShouldBe(_formatter.Format(result));
        decoded.ShouldContain("CaféMod.esp");
        decoded.ShouldContain("Note — UTF-8");
    }

    [Fact]
    public void Format_ThrowsOnNullInputs()
    {
        Should.Throw<ArgumentNullException>(() => _formatter.Format((CleaningRunReport)null!));
        Should.Throw<ArgumentNullException>(() => _formatter.Format((PluginCleaningResult)null!));
        Should.Throw<ArgumentNullException>(() => _formatter.FormatUtf8Bom((CleaningRunReport)null!));
        Should.Throw<ArgumentNullException>(() => _formatter.FormatUtf8Bom((PluginCleaningResult)null!));
    }
}
