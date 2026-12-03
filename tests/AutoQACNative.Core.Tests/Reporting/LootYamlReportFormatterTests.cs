using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Loot;
using AutoQACNative.Core.Reporting;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Reporting;

public sealed class LootYamlReportFormatterTests
{
    private const string MinimalMasterlistPrelude =
        "prelude:\n" +
        "  common:\n" +
        "    - &quickClean\n" +
        "      detail: 'Quick clean guide'\n" +
        "    - &reqManualFix\n" +
        "      detail: 'Manual navmesh fix required'\n";

    private readonly LootYamlReportFormatter _formatter = new();
    private readonly LootYamlParser _parser = new();

    [Fact]
    public void FormatPlugin_LiveCleanedWithoutNavOrUnrepairedUdr_EmitsMasterlistPrDirtyAndClean()
    {
        var result = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("JK's Skyrim.esp"),
            Status = CleaningStatus.Cleaned,
            ItmCount = 14,
            UdrCount = 3,
            DeletedNavmeshCount = 0,
            PreCleanCrc32 = 0x17AB5E20u,
            PostCleanCrc32 = 0x00C0FFEEu
        };

        var formatted = _formatter.FormatPlugin(
            result,
            CleaningMode.LiveClean,
            new LootYamlReportOptions
            {
                Flavor = LootYamlFlavor.MasterlistPr,
                AppVersion = "1.0.0"
            });

        formatted.IsEligible.ShouldBeTrue();
        formatted.IneligibleReason.ShouldBeNull();
        formatted.Yaml.ShouldBe(
            "- name: 'JK''s Skyrim.esp'\n" +
            "  dirty:\n" +
            "    - <<: *quickClean\n" +
            "      crc: 0x17AB5E20\n" +
            "      util: '[AutoQACNative v1.0.0](https://github.com/evildarkarchon/AutoQACNative)'\n" +
            "      itm: 14\n" +
            "      udr: 3\n" +
            "  clean:\n" +
            "    - crc: 0x00C0FFEE\n" +
            "      util: 'AutoQACNative v1.0.0'\n");

        formatted.Yaml!.ShouldNotContain("SSEEdit");
        formatted.Yaml!.ShouldNotContain("FO4Edit");
    }

    [Fact]
    public void FormatPlugin_UserlistSafeFlavor_OmitsMergeAnchorsAndOmitsZeroCounts()
    {
        var result = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("OnlyItms.esp"),
            Status = CleaningStatus.Cleaned,
            ItmCount = 7,
            UdrCount = 0,
            DeletedNavmeshCount = 0,
            PreCleanCrc32 = 0x01020304u,
            PostCleanCrc32 = 0x05060708u
        };

        var formatted = _formatter.FormatPlugin(
            result,
            CleaningMode.LiveClean,
            new LootYamlReportOptions
            {
                Flavor = LootYamlFlavor.UserlistSafe,
                AppVersion = "v1.2.0"
            });

        formatted.IsEligible.ShouldBeTrue();
        formatted.Yaml.ShouldBe(
            "- name: 'OnlyItms.esp'\n" +
            "  dirty:\n" +
            "    - crc: 0x01020304\n" +
            "      util: '[AutoQACNative v1.2.0](https://github.com/evildarkarchon/AutoQACNative)'\n" +
            "      itm: 7\n" +
            "  clean:\n" +
            "    - crc: 0x05060708\n" +
            "      util: 'AutoQACNative v1.2.0'\n");

        formatted.Yaml!.ShouldNotContain("*quickClean");
        formatted.Yaml!.ShouldNotContain("*reqManualFix");
        formatted.Yaml!.ShouldNotContain("udr:");
        formatted.Yaml!.ShouldNotContain("nav:");
    }

    [Fact]
    public void FormatPlugin_LiveCleanedWithResidualNav_EmitsPreAndPostDirtyAndNeverClean()
    {
        var result = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("NavmeshMod.esp"),
            Status = CleaningStatus.Cleaned,
            ItmCount = 10,
            UdrCount = 2,
            DeletedNavmeshCount = 4,
            PreCleanCrc32 = 0xAABBCCDDu,
            PostCleanCrc32 = 0x11223344u
        };

        var masterlist = _formatter.FormatPlugin(
            result,
            CleaningMode.LiveClean,
            new LootYamlReportOptions { Flavor = LootYamlFlavor.MasterlistPr, AppVersion = "1.0.0" });

        masterlist.IsEligible.ShouldBeTrue();
        masterlist.Yaml.ShouldBe(
            "- name: 'NavmeshMod.esp'\n" +
            "  dirty:\n" +
            "    - <<: *reqManualFix\n" +
            "      crc: 0xAABBCCDD\n" +
            "      util: '[AutoQACNative v1.0.0](https://github.com/evildarkarchon/AutoQACNative)'\n" +
            "      itm: 10\n" +
            "      udr: 2\n" +
            "      nav: 4\n" +
            "    - <<: *reqManualFix\n" +
            "      crc: 0x11223344\n" +
            "      util: '[AutoQACNative v1.0.0](https://github.com/evildarkarchon/AutoQACNative)'\n" +
            "      nav: 4\n");
        masterlist.Yaml!.ShouldNotContain("clean:");

        var userlist = _formatter.FormatPlugin(
            result,
            CleaningMode.LiveClean,
            new LootYamlReportOptions { Flavor = LootYamlFlavor.UserlistSafe, AppVersion = "1.0.0" });

        userlist.IsEligible.ShouldBeTrue();
        userlist.Yaml!.ShouldNotContain("*reqManualFix");
        userlist.Yaml!.ShouldNotContain("clean:");
        userlist.Yaml!.ShouldContain("crc: 0xAABBCCDD");
        userlist.Yaml!.ShouldContain("crc: 0x11223344");
    }

    [Theory]
    [InlineData(CleaningWarningCategory.UnundeletableUdr)]
    [InlineData(CleaningWarningCategory.LocalizedMapMarkerSkipped)]
    public void FormatPlugin_LiveCleanedWithUnrepairedUdrWarning_OmitsCleanAndAddsComment(
        CleaningWarningCategory blockingCategory)
    {
        var result = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("MapMarkers.esp"),
            Status = CleaningStatus.Cleaned,
            ItmCount = 5,
            UdrCount = 1,
            DeletedNavmeshCount = 0,
            PreCleanCrc32 = 0x12345678u,
            PostCleanCrc32 = 0x87654321u,
            Warnings =
            [
                new CleaningWarning(blockingCategory, "UDR could not be repaired safely.")
            ]
        };

        var formatted = _formatter.FormatPlugin(
            result,
            CleaningMode.LiveClean,
            new LootYamlReportOptions { Flavor = LootYamlFlavor.MasterlistPr, AppVersion = "1.0.0" });

        formatted.IsEligible.ShouldBeTrue();
        formatted.Yaml!.ShouldContain("dirty:");
        formatted.Yaml!.ShouldContain("crc: 0x12345678");
        formatted.Yaml!.ShouldNotContain("clean:");
        formatted.Yaml!.ShouldNotContain("0x87654321");
        formatted.Yaml!.ShouldContain("# Clean entry omitted: un-repaired UDR warnings remain");
    }

    [Fact]
    public void FormatPlugin_LiveCleanedWithBothResidualNavAndUnrepairedUdr_EmitsBothDirtyEntriesAndComment()
    {
        var result = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("ComplexMod.esp"),
            Status = CleaningStatus.Cleaned,
            ItmCount = 3,
            UdrCount = 1,
            DeletedNavmeshCount = 2,
            PreCleanCrc32 = 0x10203040u,
            PostCleanCrc32 = 0x50607080u,
            Warnings =
            [
                new CleaningWarning(CleaningWarningCategory.LocalizedMapMarkerSkipped, "Localized map marker skipped.")
            ]
        };

        var formatted = _formatter.FormatPlugin(
            result,
            CleaningMode.LiveClean,
            new LootYamlReportOptions { Flavor = LootYamlFlavor.MasterlistPr, AppVersion = "1.0.0" });

        formatted.IsEligible.ShouldBeTrue();
        formatted.Yaml!.ShouldContain("crc: 0x10203040");
        formatted.Yaml!.ShouldContain("crc: 0x50607080");
        formatted.Yaml!.ShouldContain("<<: *reqManualFix");
        formatted.Yaml!.ShouldContain("# Clean entry omitted: un-repaired UDR warnings remain");
        formatted.Yaml!.ShouldNotContain("clean:");
    }

    [Fact]
    public void FormatPlugin_LiveCleanedWithNonBlockingWarning_StillEmitsClean()
    {
        var result = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("BenignWarning.esp"),
            Status = CleaningStatus.Cleaned,
            ItmCount = 1,
            PreCleanCrc32 = 0x11111111u,
            PostCleanCrc32 = 0x22222222u,
            Warnings =
            [
                new CleaningWarning(CleaningWarningCategory.UnknownSubrecordPreserved, "Preserved unknown subrecord.")
            ]
        };

        var formatted = _formatter.FormatPlugin(
            result,
            CleaningMode.LiveClean,
            new LootYamlReportOptions { AppVersion = "1.0.0" });

        formatted.IsEligible.ShouldBeTrue();
        formatted.Yaml!.ShouldContain("clean:");
        formatted.Yaml!.ShouldContain("crc: 0x22222222");
    }

    [Fact]
    public void FormatPlugin_LiveAlreadyClean_EmitsCleanWhenCertifiableOrDirtyWhenBlocked()
    {
        var cleanPlugin = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("Pure.esp"),
            Status = CleaningStatus.AlreadyClean,
            PreCleanCrc32 = 0xCAFEBABEu
        };

        var cleanFormatted = _formatter.FormatPlugin(
            cleanPlugin,
            CleaningMode.LiveClean,
            new LootYamlReportOptions { AppVersion = "1.0.0" });

        cleanFormatted.IsEligible.ShouldBeTrue();
        cleanFormatted.Yaml.ShouldBe(
            "- name: 'Pure.esp'\n" +
            "  clean:\n" +
            "    - crc: 0xCAFEBABE\n" +
            "      util: 'AutoQACNative v1.0.0'\n");

        var navBlocked = cleanPlugin with
        {
            Plugin = PluginKey.Parse("NavOnly.esp"),
            DeletedNavmeshCount = 2
        };

        var navFormatted = _formatter.FormatPlugin(
            navBlocked,
            CleaningMode.LiveClean,
            new LootYamlReportOptions { Flavor = LootYamlFlavor.MasterlistPr, AppVersion = "1.0.0" });

        navFormatted.IsEligible.ShouldBeTrue();
        navFormatted.Yaml!.ShouldNotContain("clean:");
        navFormatted.Yaml!.ShouldContain("<<: *reqManualFix");
        navFormatted.Yaml!.ShouldContain("nav: 2");

        var udrBlocked = cleanPlugin with
        {
            Plugin = PluginKey.Parse("UnrepairedUdr.esp"),
            Warnings = [new CleaningWarning(CleaningWarningCategory.UnundeletableUdr, "Skipped UDR")]
        };

        var udrFormatted = _formatter.FormatPlugin(
            udrBlocked,
            CleaningMode.LiveClean,
            new LootYamlReportOptions { Flavor = LootYamlFlavor.MasterlistPr, AppVersion = "1.0.0" });

        udrFormatted.IsEligible.ShouldBeTrue();
        udrFormatted.Yaml!.ShouldNotContain("clean:");
        udrFormatted.Yaml!.ShouldContain("dirty:");
        udrFormatted.Yaml!.ShouldContain("# Clean entry omitted: un-repaired UDR warnings remain");
    }

    [Fact]
    public void FormatPlugin_DryRun_NeverEmitsCleanAndAnnotatesDirtyEntries()
    {
        var wouldClean = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("Preview.esp"),
            Status = CleaningStatus.WouldClean,
            ItmCount = 4,
            UdrCount = 1,
            PreCleanCrc32 = 0x0F0E0D0Cu
        };

        var wouldCleanFormatted = _formatter.FormatPlugin(
            wouldClean,
            CleaningMode.DryRun,
            new LootYamlReportOptions { Flavor = LootYamlFlavor.MasterlistPr, AppVersion = "1.0.0" });

        wouldCleanFormatted.IsEligible.ShouldBeTrue();
        wouldCleanFormatted.Yaml.ShouldBe(
            "- name: 'Preview.esp'\n" +
            "  # Dry Run — run Live Clean for post-clean CRC\n" +
            "  dirty:\n" +
            "    - <<: *quickClean\n" +
            "      crc: 0x0F0E0D0C\n" +
            "      util: '[AutoQACNative v1.0.0](https://github.com/evildarkarchon/AutoQACNative)'\n" +
            "      itm: 4\n" +
            "      udr: 1\n");
        wouldCleanFormatted.Yaml!.ShouldNotContain("clean:");

        var dryRunAlreadyCleanWithNav = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("PreviewNav.esp"),
            Status = CleaningStatus.AlreadyClean,
            DeletedNavmeshCount = 3,
            PreCleanCrc32 = 0x33333333u
        };

        var navFormatted = _formatter.FormatPlugin(
            dryRunAlreadyCleanWithNav,
            CleaningMode.DryRun,
            new LootYamlReportOptions { Flavor = LootYamlFlavor.MasterlistPr, AppVersion = "1.0.0" });

        navFormatted.IsEligible.ShouldBeTrue();
        navFormatted.Yaml!.ShouldContain("# Dry Run — run Live Clean for post-clean CRC");
        navFormatted.Yaml!.ShouldContain("<<: *reqManualFix");
        navFormatted.Yaml!.ShouldContain("nav: 3");
        navFormatted.Yaml!.ShouldNotContain("clean:");

        var dryRunClean = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("PreviewClean.esp"),
            Status = CleaningStatus.AlreadyClean,
            PreCleanCrc32 = 0x44444444u
        };

        var dryRunCleanFormatted = _formatter.FormatPlugin(
            dryRunClean,
            CleaningMode.DryRun,
            new LootYamlReportOptions { AppVersion = "1.0.0" });

        dryRunCleanFormatted.IsEligible.ShouldBeFalse();
        dryRunCleanFormatted.Yaml.ShouldBeNull();
        dryRunCleanFormatted.IneligibleReason.ShouldNotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(CleaningStatus.Skipped)]
    [InlineData(CleaningStatus.Failed)]
    [InlineData(CleaningStatus.Cancelled)]
    [InlineData(CleaningStatus.NotRun)]
    public void FormatPlugin_IneligibleStatuses_ReturnIneligibleWithReason(CleaningStatus status)
    {
        var result = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("Excluded.esp"),
            Status = status,
            PreCleanCrc32 = 0x12345678u,
            PostCleanCrc32 = 0x87654321u
        };

        var formatted = _formatter.FormatPlugin(result, CleaningMode.LiveClean);

        formatted.IsEligible.ShouldBeFalse();
        formatted.Yaml.ShouldBeNull();
        formatted.IneligibleReason.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void FormatPlugin_MissingRequiredCrcs_ReturnIneligibleWithReason()
    {
        var missingPre = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("NoPreCrc.esp"),
            Status = CleaningStatus.Cleaned,
            ItmCount = 1,
            PreCleanCrc32 = null,
            PostCleanCrc32 = 0x12345678u
        };

        var missingPost = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("NoPostCrc.esp"),
            Status = CleaningStatus.Cleaned,
            ItmCount = 1,
            PreCleanCrc32 = 0x12345678u,
            PostCleanCrc32 = null
        };

        var preResult = _formatter.FormatPlugin(missingPre, CleaningMode.LiveClean);
        preResult.IsEligible.ShouldBeFalse();
        preResult.IneligibleReason.ShouldNotBeNullOrWhiteSpace();

        var postResult = _formatter.FormatPlugin(missingPost, CleaningMode.LiveClean);
        postResult.IsEligible.ShouldBeFalse();
        postResult.IneligibleReason.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void FormatRun_WrapsEligiblePluginsUnderPluginsKeyAndRoundTripsThroughLootYamlParser()
    {
        var report = new CleaningRunReport
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\Skyrim\Data",
            StartedAtUtc = DateTimeOffset.UtcNow,
            CompletedAtUtc = DateTimeOffset.UtcNow.AddSeconds(5),
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("JK's Whiterun.esp"),
                    Status = CleaningStatus.Cleaned,
                    ItmCount = 12,
                    UdrCount = 4,
                    PreCleanCrc32 = 0x11111111u,
                    PostCleanCrc32 = 0x22222222u
                },
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("Skyrim.esm"),
                    Status = CleaningStatus.Skipped,
                    SkipReason = "Hard-Blocked Master"
                },
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("Broken.esp"),
                    Status = CleaningStatus.Failed,
                    ErrorMessage = "Missing master"
                },
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("NavIssue.esp"),
                    Status = CleaningStatus.Cleaned,
                    ItmCount = 2,
                    DeletedNavmeshCount = 1,
                    PreCleanCrc32 = 0x33333333u,
                    PostCleanCrc32 = 0x44444444u
                },
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("CleanAlready.esp"),
                    Status = CleaningStatus.AlreadyClean,
                    PreCleanCrc32 = 0x55555555u
                }
            ]
        };

        var userlistRun = _formatter.FormatRun(
            report,
            new LootYamlReportOptions { Flavor = LootYamlFlavor.UserlistSafe, AppVersion = "1.3.0" });

        userlistRun.HasEntries.ShouldBeTrue();
        userlistRun.IncludedPlugins.Select(static p => p.FileName)
            .ShouldBe(["JK's Whiterun.esp", "NavIssue.esp", "CleanAlready.esp"]);
        userlistRun.OmittedPlugins.Select(static p => p.Plugin.FileName)
            .ShouldBe(["Skyrim.esm", "Broken.esp"]);
        userlistRun.Yaml.ShouldStartWith("plugins:\n");

        // Userlist-safe YAML must parse standalone with zero prelude anchors.
        var parsedUserlist = _parser.Parse(userlistRun.Yaml);
        parsedUserlist.Plugins.Count.ShouldBe(3);

        var whiterun = parsedUserlist.Plugins[0];
        whiterun.Name.ShouldBe("JK's Whiterun.esp");
        whiterun.DirtyEntries.Count.ShouldBe(1);
        whiterun.DirtyEntries[0].Crc32.ShouldBe(0x11111111u);
        whiterun.DirtyEntries[0].ItmCount.ShouldBe(12u);
        whiterun.DirtyEntries[0].UdrCount.ShouldBe(4u);
        whiterun.DirtyEntries[0].NavCount.ShouldBe(0u);
        whiterun.DirtyEntries[0].Utility.ShouldBe("[AutoQACNative v1.3.0](https://github.com/evildarkarchon/AutoQACNative)");
        whiterun.CleanEntries.Count.ShouldBe(1);
        whiterun.CleanEntries[0].Crc32.ShouldBe(0x22222222u);
        whiterun.CleanEntries[0].Utility.ShouldBe("AutoQACNative v1.3.0");

        var navIssue = parsedUserlist.Plugins[1];
        navIssue.Name.ShouldBe("NavIssue.esp");
        navIssue.DirtyEntries.Count.ShouldBe(2);
        navIssue.DirtyEntries[0].Crc32.ShouldBe(0x33333333u);
        navIssue.DirtyEntries[0].NavCount.ShouldBe(1u);
        navIssue.DirtyEntries[1].Crc32.ShouldBe(0x44444444u);
        navIssue.DirtyEntries[1].NavCount.ShouldBe(1u);
        navIssue.CleanEntries.ShouldBeEmpty();

        var cleanAlready = parsedUserlist.Plugins[2];
        cleanAlready.Name.ShouldBe("CleanAlready.esp");
        cleanAlready.DirtyEntries.ShouldBeEmpty();
        cleanAlready.CleanEntries.Count.ShouldBe(1);
        cleanAlready.CleanEntries[0].Crc32.ShouldBe(0x55555555u);

        // Masterlist PR flavor parses cleanly when combined with the LOOT prelude anchors.
        var masterlistRun = _formatter.FormatRun(
            report,
            new LootYamlReportOptions { Flavor = LootYamlFlavor.MasterlistPr, AppVersion = "1.3.0" });

        var parsedMasterlist = _parser.Parse(MinimalMasterlistPrelude + masterlistRun.Yaml);
        parsedMasterlist.Plugins.Count.ShouldBe(3);
        parsedMasterlist.Plugins[0].DirtyEntries[0].RequiresManualFix.ShouldBeFalse();
        parsedMasterlist.Plugins[1].DirtyEntries[0].RequiresManualFix.ShouldBeTrue();
        parsedMasterlist.Plugins[1].DirtyEntries[1].RequiresManualFix.ShouldBeTrue();
    }

    [Fact]
    public void FormatRun_DryRunWithOnlyAlreadyCleanOrSkipped_EmitsEmptyPluginsAndNeverClean()
    {
        var report = new CleaningRunReport
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.Fallout4,
            Mode = CleaningMode.DryRun,
            DataDirectory = @"C:\Games\Fallout4\Data",
            StartedAtUtc = DateTimeOffset.UtcNow,
            CompletedAtUtc = DateTimeOffset.UtcNow,
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("CleanMod.esp"),
                    Status = CleaningStatus.AlreadyClean,
                    PreCleanCrc32 = 0x99999999u
                },
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("Fallout4.esm"),
                    Status = CleaningStatus.Skipped,
                    SkipReason = "Hard-Blocked Master"
                }
            ]
        };

        var formatted = _formatter.FormatRun(report);

        formatted.HasEntries.ShouldBeFalse();
        formatted.IncludedPlugins.ShouldBeEmpty();
        formatted.OmittedPlugins.Count.ShouldBe(2);
        formatted.Yaml.ShouldBe("plugins: []\n");
        formatted.Yaml.ShouldNotContain("clean:");

        var parsed = _parser.Parse(formatted.Yaml);
        parsed.Plugins.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(CleaningMode.LiveClean, CleaningWarningCategory.UnundeletableUdr)]
    [InlineData(CleaningMode.LiveClean, CleaningWarningCategory.LocalizedMapMarkerSkipped)]
    [InlineData(CleaningMode.DryRun, CleaningWarningCategory.UnundeletableUdr)]
    [InlineData(CleaningMode.DryRun, CleaningWarningCategory.LocalizedMapMarkerSkipped)]
    public void FormatPlugin_AlreadyCleanWithUnrepairedUdrOnly_UsesReqManualFixAnchorInMasterlistFlavor(
        CleaningMode mode,
        CleaningWarningCategory warningCategory)
    {
        var result = new PluginCleaningResult
        {
            Plugin = PluginKey.Parse("UnrepairedOnly.esp"),
            Status = CleaningStatus.AlreadyClean,
            ItmCount = 0,
            UdrCount = 0,
            DeletedNavmeshCount = 0,
            PreCleanCrc32 = 0xCAFEBABEu,
            Warnings = [new CleaningWarning(warningCategory, "Manual review required for UDR.")]
        };

        var formatted = _formatter.FormatPlugin(
            result,
            mode,
            new LootYamlReportOptions { Flavor = LootYamlFlavor.MasterlistPr, AppVersion = "1.0.0" });

        formatted.IsEligible.ShouldBeTrue();
        formatted.Yaml!.ShouldContain("dirty:");
        formatted.Yaml!.ShouldContain("<<: *reqManualFix");
        formatted.Yaml!.ShouldNotContain("<<: *quickClean");
        formatted.Yaml!.ShouldNotContain("clean:");
        formatted.Yaml!.ShouldContain("# Clean entry omitted: un-repaired UDR warnings remain; manual review required");

        var runReport = new CleaningRunReport
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            Mode = mode,
            DataDirectory = @"C:\Games\Skyrim\Data",
            StartedAtUtc = DateTimeOffset.UtcNow,
            CompletedAtUtc = DateTimeOffset.UtcNow,
            Results = [result]
        };
        var runYaml = _formatter.FormatRun(
            runReport,
            new LootYamlReportOptions { Flavor = LootYamlFlavor.MasterlistPr, AppVersion = "1.0.0" });
        var parsed = _parser.Parse(MinimalMasterlistPrelude + runYaml.Yaml);
        parsed.Plugins.Count.ShouldBe(1);
        parsed.Plugins[0].DirtyEntries.Count.ShouldBe(1);
        parsed.Plugins[0].DirtyEntries[0].RequiresManualFix.ShouldBeTrue();
    }

    [Fact]
    public void Format_ThrowsOnNullInputs()
    {
        Should.Throw<ArgumentNullException>(() => _formatter.FormatPlugin(null!, CleaningMode.LiveClean));
        Should.Throw<ArgumentNullException>(() => _formatter.FormatRun(null!));
    }
}
