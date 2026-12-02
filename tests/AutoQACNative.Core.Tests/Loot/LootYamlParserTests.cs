using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Loot;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Loot;

public sealed class LootYamlParserTests
{
    private readonly LootYamlParser _parser = new();

    [Fact]
    public void Parse_ResolvesQuickCleanAndReqManualFixMergeAnchorsAndLocalizedDetails()
    {
        const string yaml =
            """
            prelude:
              common:
                - &quickClean
                  util: '[SSEEdit](https://www.nexusmods.com/skyrimspecialedition/mods/164)'
                  detail: 'A guide to cleaning plugins using xEdit can be found [here](https://tes5edit.github.io/docs/7-mod-cleaning-and-error-checking.html#ThreeEasyStepstocleanMods).'
                - &reqManualFix
                  util: '[SSEEdit](https://www.nexusmods.com/skyrimspecialedition/mods/164)'
                  detail:
                    - lang: de
                      text: 'Deutscher Hinweis.'
                    - lang: en
                      text: 'Deleted navmeshes must be corrected manually.'
            plugins:
              - name: 'Update.esm'
                dirty:
                  - <<: *quickClean
                    crc: 0x17AB5E20
                    util: '[SSEEdit v4.0.4](https://www.nexusmods.com/skyrimspecialedition/mods/164)'
                    itm: 334
                    udr: 92
                    nav: 3
              - name: 'NavBroken.esp'
                dirty:
                  - <<: *reqManualFix
                    crc: 0xAABBCCDD
                    util: '[SSEEdit v4.1.5q](https://www.nexusmods.com/skyrimspecialedition/mods/164)'
                    nav: 4
              - name: 'CleanMod.esp'
                clean:
                  - crc: 0x11223344
                    util: 'SSEEdit v4.1.5q'
                  - crc: 12345678
                    util: 'Decimal CRC utility'
              - name: 'BolarsOathReplacer\.es(l|p)'
                clean:
                  - crc: 0x55667788
                    util: 'SSEEdit v4.1.5q'
              - name: 'NoCleaningInfo.esp'
                group: 'default'
            """;

        var doc = _parser.Parse(yaml, "synthetic.yaml");

        doc.SkippedConditionalEntryCount.ShouldBe(0);
        doc.Warnings.ShouldBeEmpty();
        doc.Plugins.Count.ShouldBe(4);

        var update = doc.Plugins.Single(static p => p.Name == "Update.esm");
        update.IsRegex.ShouldBeFalse();
        update.DirtyEntries.Count.ShouldBe(1);
        var updateDirty = update.DirtyEntries[0];
        updateDirty.Crc32.ShouldBe(0x17AB5E20u);
        updateDirty.ItmCount.ShouldBe(334u);
        updateDirty.UdrCount.ShouldBe(92u);
        updateDirty.NavCount.ShouldBe(3u);
        updateDirty.Utility.ShouldBe("[SSEEdit v4.0.4](https://www.nexusmods.com/skyrimspecialedition/mods/164)");
        updateDirty.Detail.ShouldNotBeNull();
        updateDirty.Detail.ShouldContain("ThreeEasyStepstocleanMods");
        updateDirty.RequiresManualFix.ShouldBeFalse();
        updateDirty.HasDeletedNavmeshes.ShouldBeTrue();
        updateDirty.IsNavOnly.ShouldBeFalse();

        var navBroken = doc.Plugins.Single(static p => p.Name == "NavBroken.esp");
        navBroken.DirtyEntries.Count.ShouldBe(1);
        var navDirty = navBroken.DirtyEntries[0];
        navDirty.Crc32.ShouldBe(0xAABBCCDDu);
        navDirty.ItmCount.ShouldBe(0u);
        navDirty.UdrCount.ShouldBe(0u);
        navDirty.NavCount.ShouldBe(4u);
        navDirty.Detail.ShouldBe("Deleted navmeshes must be corrected manually.");
        navDirty.RequiresManualFix.ShouldBeTrue();
        navDirty.IsNavOnly.ShouldBeTrue();

        var cleanMod = doc.Plugins.Single(static p => p.Name == "CleanMod.esp");
        cleanMod.CleanEntries.Count.ShouldBe(2);
        cleanMod.CleanEntries[0].Crc32.ShouldBe(0x11223344u);
        cleanMod.CleanEntries[0].Utility.ShouldBe("SSEEdit v4.1.5q");
        cleanMod.CleanEntries[1].Crc32.ShouldBe(12345678u);

        var regexPlugin = doc.Plugins.Single(static p => p.Name == @"BolarsOathReplacer\.es(l|p)");
        regexPlugin.IsRegex.ShouldBeTrue();
        regexPlugin.CleanEntries.Single().Crc32.ShouldBe(0x55667788u);
    }

    [Fact]
    public void Parse_ConservativelyIgnoresConditionalDirtyAndCleanEntriesWithDiagnosticWarning()
    {
        const string yaml =
            """
            plugins:
              - name: 'ConditionalMod.esp'
                dirty:
                  - crc: 0x01020304
                    itm: 5
                    util: 'SSEEdit v4.1.5q'
                    condition: 'active("Other.esp")'
                  - crc: 0x05060708
                    itm: 2
                    util: 'SSEEdit v4.1.5q'
                clean:
                  - crc: 0x090A0B0C
                    util: 'SSEEdit v4.1.5q'
                    condition: 'file("Patch.esp")'
            """;

        var logEntries = new List<string>();
        var parserWithLogger = new LootYamlParser(new CapturingLogger<LootYamlParser>(logEntries));

        var doc = parserWithLogger.Parse(yaml, "conditional.yaml");

        doc.SkippedConditionalEntryCount.ShouldBe(2);
        doc.Warnings.Count.ShouldBe(2);
        doc.Warnings.All(static w => w.Code == LootDiagnosticCodes.ConditionalEntrySkipped).ShouldBeTrue();
        logEntries.Count.ShouldBe(2);
        logEntries.ShouldContain(static msg => msg.Contains("ConditionalMod.esp", StringComparison.Ordinal));

        var plugin = doc.Plugins.Single(static p => p.Name == "ConditionalMod.esp");
        plugin.DirtyEntries.Count.ShouldBe(1);
        plugin.DirtyEntries[0].Crc32.ShouldBe(0x05060708u);
        plugin.CleanEntries.ShouldBeEmpty();
    }

    [Fact]
    public async Task ParseFileAsync_ParsesRealBundledLootV029SkyrimAndFallout4MasterlistsCleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        var ssePath = Path.Combine(AppContext.BaseDirectory, "assets", "loot", "v0.29", "skyrimse", "masterlist.yaml");
        var fo4Path = Path.Combine(AppContext.BaseDirectory, "assets", "loot", "v0.29", "fallout4", "masterlist.yaml");

        File.Exists(ssePath).ShouldBeTrue($"Expected bundled SSE masterlist at '{ssePath}'.");
        File.Exists(fo4Path).ShouldBeTrue($"Expected bundled FO4 masterlist at '{fo4Path}'.");

        var sseDoc = await _parser.ParseFileAsync(ssePath, ct);
        var fo4Doc = await _parser.ParseFileAsync(fo4Path, ct);

        // Verify empirical v0.29 counts & known official entries from research #4.
        sseDoc.SkippedConditionalEntryCount.ShouldBe(0);
        sseDoc.Warnings.ShouldBeEmpty();
        sseDoc.Plugins.Sum(static p => p.DirtyEntries.Count).ShouldBeGreaterThan(800);
        sseDoc.Plugins.Sum(static p => p.CleanEntries.Count).ShouldBeGreaterThan(1300);

        var update = sseDoc.Plugins.Single(static p => p.Name.Equals("Update.esm", StringComparison.OrdinalIgnoreCase));
        update.DirtyEntries.ShouldContain(static d => d.Crc32 == 0x17AB5E20u && d.ItmCount == 334 && d.UdrCount == 92 && d.NavCount == 3);
        update.DirtyEntries.All(static d => !string.IsNullOrWhiteSpace(d.Detail)).ShouldBeTrue();

        var dawnguard = sseDoc.Plugins.Single(static p => p.Name.Equals("Dawnguard.esm", StringComparison.OrdinalIgnoreCase));
        dawnguard.DirtyEntries.ShouldContain(static d => d.Crc32 == 0xCC81E5D8u && d.HasDeletedNavmeshes);

        // Verify real *reqManualFix entries exist in both masterlists.
        sseDoc.Plugins.SelectMany(static p => p.DirtyEntries).ShouldContain(static d => d.RequiresManualFix);

        fo4Doc.SkippedConditionalEntryCount.ShouldBe(0);
        fo4Doc.Warnings.ShouldBeEmpty();
        fo4Doc.Plugins.Sum(static p => p.DirtyEntries.Count).ShouldBeGreaterThan(250);
        fo4Doc.Plugins.Sum(static p => p.CleanEntries.Count).ShouldBeGreaterThan(500);

        var dlcRobot = fo4Doc.Plugins.Single(static p => p.Name.Equals("DLCRobot.esm", StringComparison.OrdinalIgnoreCase));
        dlcRobot.DirtyEntries.ShouldContain(static d => d.Crc32 == 0x6462841Au && d.ItmCount == 51 && d.UdrCount == 38 && d.NavCount == 1);

        var dlcWorkshop02 = fo4Doc.Plugins.Single(static p => p.Name.Equals("DLCworkshop02.esm", StringComparison.OrdinalIgnoreCase));
        dlcWorkshop02.CleanEntries.ShouldContain(static c => c.Crc32 == 0x83ABC821u);
        dlcWorkshop02.DirtyEntries.ShouldBeEmpty();

        fo4Doc.Plugins.SelectMany(static p => p.DirtyEntries).ShouldContain(static d => d.RequiresManualFix);
    }

    [Fact]
    public void Parse_ExplicitFieldOverridesMergeAnchorEvenWhenDeclaredBeforeMergeKey()
    {
        const string yaml =
            """
            prelude:
              common:
                - &quickClean
                  util: 'DefaultUtil'
                  detail: 'DefaultDetail'
                - &reqManualFix
                  util: 'ManualUtil'
                  detail: 'ManualDetail'
            plugins:
              - name: 'BeforeMerge.esp'
                dirty:
                  - util: 'ExplicitBeforeMerge'
                    crc: 0x00000001
                    <<: *quickClean
                    itm: 7
              - name: 'SequenceMerge.esp'
                dirty:
                  - <<: [ *quickClean, *reqManualFix ]
                    crc: 0x00000002
                    nav: 2
            """;

        var doc = _parser.Parse(yaml);

        var beforeMerge = doc.Plugins.Single(static p => p.Name == "BeforeMerge.esp").DirtyEntries.Single();
        beforeMerge.Utility.ShouldBe("ExplicitBeforeMerge");
        beforeMerge.Detail.ShouldBe("DefaultDetail");
        beforeMerge.ItmCount.ShouldBe(7u);

        var seqMerge = doc.Plugins.Single(static p => p.Name == "SequenceMerge.esp").DirtyEntries.Single();
        seqMerge.RequiresManualFix.ShouldBeTrue();
        seqMerge.Utility.ShouldBe("DefaultUtil");
        seqMerge.Detail.ShouldBe("DefaultDetail");
        seqMerge.NavCount.ShouldBe(2u);
    }

    [Theory]
    [InlineData("")]
    [InlineData("# comment-only userlist.yaml\n")]
    [InlineData("plugins:\n")]
    [InlineData("plugins: []\n")]
    public void Parse_HandlesEmptyOrCommentOnlyUserlistsGracefully(string yaml)
    {
        var doc = _parser.Parse(yaml, "userlist.yaml");

        doc.Plugins.ShouldBeEmpty();
        doc.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public void Parse_ThrowsOnMalformedYamlOrInvalidCrc()
    {
        Should.Throw<Exception>(() => _parser.Parse("plugins:\n  - name: [unterminated"));
        Should.Throw<InvalidDataException>(() => _parser.Parse(
            """
            plugins:
              - name: 'BadCrc.esp'
                dirty:
                  - crc: 'NOT_A_HEX_CRC'
                    util: 'SSEEdit'
            """));
    }

    private sealed class CapturingLogger<T>(List<string> messages) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            messages.Add(formatter(state, exception));
        }
    }
}
