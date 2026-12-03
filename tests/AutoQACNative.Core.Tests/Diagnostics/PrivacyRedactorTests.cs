using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Diagnostics;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Diagnostics;

public sealed class PrivacyRedactorTests
{
    private static PrivacyRedactionContext CreateContext() => new()
    {
        UserProfile = @"C:\Users\Alice",
        AppData = @"C:\Users\Alice\AppData\Roaming",
        LocalAppData = @"C:\Users\Alice\AppData\Local",
        Temp = @"C:\Users\Alice\AppData\Local\Temp\",
        UserName = "Alice",
        MachineName = "GAMING-RIG"
    };

    [Fact]
    public void Redact_ReplacesKnownFolderRootsLongestPrefixFirst_CaseInsensitive()
    {
        var redactor = new PrivacyRedactor(CreateContext());

        var input = string.Join(
            Environment.NewLine,
            @"Temp: c:\users\alice\appdata\local\temp\run-1\spill.tmp",
            @"Local: C:\Users\Alice\AppData\Local\AutoQACNative\settings.json",
            @"Roaming: C:\USERS\ALICE\APPDATA\ROAMING\Vortex\masterlist.yaml",
            @"Profile: C:\Users\Alice\Documents\My Games\Skyrim Special Edition\Skyrim.ini");

        var redacted = redactor.Redact(input);

        redacted.ShouldBe(string.Join(
            Environment.NewLine,
            @"Temp: <TEMP>\run-1\spill.tmp",
            @"Local: <LOCALAPPDATA>\AutoQACNative\settings.json",
            @"Roaming: <APPDATA>\Vortex\masterlist.yaml",
            @"Profile: <USERPROFILE>\Documents\My Games\Skyrim Special Edition\Skyrim.ini"));
    }

    [Fact]
    public void Redact_WhenRedactPathsIsFalse_ReturnsInputUnchanged()
    {
        var redactor = new PrivacyRedactor(CreateContext());
        var input = @"C:\Users\Alice\AppData\Local\AutoQACNative on GAMING-RIG";

        var result = redactor.Redact(input, redactPaths: false);

        result.ShouldBe(input);
    }

    [Fact]
    public void Redact_HandlesBackslashForwardSlashAndJsonEscapedPaths_WithoutBreakingJson()
    {
        var redactor = new PrivacyRedactor(CreateContext());

        var json = """
            {
              "local": "C:\\Users\\Alice\\AppData\\Local\\AutoQACNative\\settings.json",
              "roaming": "C:/Users/Alice/AppData/Roaming/Vortex/userlist.yaml",
              "temp": "C:\\Users\\Alice\\AppData\\Local\\Temp\\run.tmp",
              "profile": "C:\\Users\\Alice",
              "similarUser": "C:\\Users\\AliceSmith\\Mods"
            }
            """;

        var redacted = redactor.Redact(json);

        using var doc = System.Text.Json.JsonDocument.Parse(redacted);
        doc.RootElement.GetProperty("local").GetString().ShouldBe(@"<LOCALAPPDATA>\AutoQACNative\settings.json");
        doc.RootElement.GetProperty("roaming").GetString().ShouldBe("<APPDATA>/Vortex/userlist.yaml");
        doc.RootElement.GetProperty("temp").GetString().ShouldBe(@"<TEMP>\run.tmp");
        doc.RootElement.GetProperty("profile").GetString().ShouldBe("<USERPROFILE>");
        doc.RootElement.GetProperty("similarUser").GetString().ShouldBe(@"C:\Users\AliceSmith\Mods");
    }

    [Fact]
    public void Redact_ReplacesRemainingUsersSegments_PreservingSlashAndJsonEscapeStyle()
    {
        var redactor = new PrivacyRedactor(CreateContext());

        var input = string.Join(
            Environment.NewLine,
            @"D:\Users\Alice\Games\Skyrim\Data\MyMod.esp",
            "D:/Users/Alice/Games/Skyrim/Data/MyMod.esp",
            @"""path"": ""D:\\Users\\Alice\\Games\\Skyrim""",
            @"""root"": ""D:\\Users\\Alice""",
            @"Already redacted: <USERPROFILE>\Docs and D:\Users\<USER>\Docs");

        var redacted = redactor.Redact(input);

        redacted.ShouldBe(string.Join(
            Environment.NewLine,
            @"D:\Users\<USER>\Games\Skyrim\Data\MyMod.esp",
            "D:/Users/<USER>/Games/Skyrim/Data/MyMod.esp",
            @"""path"": ""D:\\Users\\<USER>\\Games\\Skyrim""",
            @"""root"": ""D:\\Users\\<USER>""",
            @"Already redacted: <USERPROFILE>\Docs and D:\Users\<USER>\Docs"));
    }

    [Fact]
    public void Redact_ReplacesMachineNameWithBoundaries_WhilePreservingPluginFilenamesAndUnrelatedWords()
    {
        var context = CreateContext() with { MachineName = "SKY" };
        var redactor = new PrivacyRedactor(context);

        var input = string.Join(
            Environment.NewLine,
            @"Host=SKY (sky.local) \\SKY\Share\Data\Skyrim.esm",
            @"Cleaned Plugin SKY.esp, SKY.v2.esm, My-SKY-Patch.esl, Dawnguard.esm",
            @"""machineName"": ""sky"", ""status"": ""blue-skyline""");

        var redacted = redactor.Redact(input);

        redacted.ShouldBe(string.Join(
            Environment.NewLine,
            @"Host=<MACHINE> (<MACHINE>.local) \\<MACHINE>\Share\Data\Skyrim.esm",
            @"Cleaned Plugin SKY.esp, SKY.v2.esm, My-SKY-Patch.esl, Dawnguard.esm",
            @"""machineName"": ""<MACHINE>"", ""status"": ""blue-skyline"""));
    }

    [Fact]
    public void Redact_WhenMachineNameMatchesRedactionTokenWord_DoesNotCorruptExistingTokens()
    {
        var context = CreateContext() with { MachineName = "TEMP", UserName = "Alice" };
        var redactor = new PrivacyRedactor(context);

        var input = @"C:\Users\Alice\AppData\Local\Temp\run.log on host TEMP and C:\Users\Alice\Data\TEMP.esp";

        var redacted = redactor.Redact(input);

        redacted.ShouldBe(@"<TEMP>\run.log on host <MACHINE> and <USERPROFILE>\Data\TEMP.esp");
    }

    [Fact]
    public void Redact_PreservesPluginFilenamesAcrossAllExtensions_WhenInsideRedactedPaths()
    {
        var redactor = new PrivacyRedactor(CreateContext());

        var input = string.Join(
            Environment.NewLine,
            @"C:\Users\Alice\AppData\Local\AutoQACNative\backups\SkyrimSE\Dawnguard.esm",
            @"C:\Users\Alice\Mods\Unofficial Skyrim Special Edition Patch.esp",
            @"C:\Users\Alice\Mods\CC_Light.ESL");

        var redacted = redactor.Redact(input);

        redacted.ShouldContain("Dawnguard.esm");
        redacted.ShouldContain("Unofficial Skyrim Special Edition Patch.esp");
        redacted.ShouldContain("CC_Light.ESL");
        redacted.ShouldNotContain("Alice");
    }

    [Fact]
    public void Redact_HandlesRegexMetacharactersInUserAndFolderPaths_AndEmptyContext()
    {
        var context = new PrivacyRedactionContext
        {
            UserProfile = @"C:\Users\Alice.Smith+1",
            LocalAppData = @"C:\Users\Alice.Smith+1\AppData\Local",
            UserName = "Alice.Smith+1",
            MachineName = "DEV-PC.01"
        };
        var redactor = new PrivacyRedactor(context);

        var input = @"C:\Users\Alice.Smith+1\AppData\Local\logs\app.log D:\Users\Alice.Smith+1\foo DEV-PC.01";
        redactor.Redact(input).ShouldBe(@"<LOCALAPPDATA>\logs\app.log D:\Users\<USER>\foo <MACHINE>");

        var emptyRedactor = new PrivacyRedactor(new PrivacyRedactionContext());
        emptyRedactor.Redact(input).ShouldBe(input);
        emptyRedactor.Redact(string.Empty).ShouldBe(string.Empty);
    }

    [Fact]
    public void Redact_PreservesDelimitedSpacedPluginFilenames_WhileRedactingMachineNameInUnquotedProse()
    {
        var skyrimRedactor = new PrivacyRedactor(CreateContext() with { MachineName = "Skyrim" });

        var input = string.Join(
            Environment.NewLine,
            @"""plugin"": ""Unofficial Skyrim Patch.esp""",
            @"- name: 'Unofficial Skyrim Special Edition Patch.esp'",
            @"C:\Users\Alice\Mods\Unofficial Skyrim Patch.esp",
            @"C:\Game\Data\Unofficial Skyrim Patch.esp",
            @"Cleaned 'Unofficial Skyrim Patch.esp' on host Skyrim",
            @"Host=Skyrim cleaned MyMod.esp",
            @"Host Skyrim cleaned 'MyMod.esp' on Skyrim");

        var redacted = skyrimRedactor.Redact(input);

        redacted.ShouldBe(string.Join(
            Environment.NewLine,
            @"""plugin"": ""Unofficial Skyrim Patch.esp""",
            @"- name: 'Unofficial Skyrim Special Edition Patch.esp'",
            @"<USERPROFILE>\Mods\Unofficial Skyrim Patch.esp",
            @"C:\Game\Data\Unofficial Skyrim Patch.esp",
            @"Cleaned 'Unofficial Skyrim Patch.esp' on host <MACHINE>",
            @"Host=<MACHINE> cleaned MyMod.esp",
            @"Host <MACHINE> cleaned 'MyMod.esp' on <MACHINE>"));

        var desktopRedactor = new PrivacyRedactor(CreateContext() with { MachineName = "DESKTOP-XYZ" });
        desktopRedactor.Redact("Host DESKTOP-XYZ cleaning MyMod.esp")
            .ShouldBe("Host <MACHINE> cleaning MyMod.esp");
    }
}
