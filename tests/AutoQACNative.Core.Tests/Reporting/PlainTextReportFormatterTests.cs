using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Reporting;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Reporting;

public sealed class PlainTextReportFormatterTests
{
    private readonly PlainTextReportFormatter _formatter = new();

    [Fact]
    public void Format_IncludesHeaderKpisAndAlignedPluginTable()
    {
        var runId = Guid.Parse("12345678-9abc-def0-1234-56789abcdef0");
        var started = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        var completed = started.AddSeconds(15);

        var report = new CleaningRunReport
        {
            RunId = runId,
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\Skyrim\Data",
            BackupDirectory = @"C:\Users\Player\AppData\Local\AutoQACNative\backups\run1",
            StartedAtUtc = started,
            CompletedAtUtc = completed,
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("ExampleMod.esp"),
                    Status = CleaningStatus.Cleaned,
                    ItmCount = 12,
                    UdrCount = 3,
                    DeletedNavmeshCount = 0,
                    PassesExecuted = 2,
                    PreCleanCrc32 = 0x0A1B2C3Du,
                    PostCleanCrc32 = 0xDEADBEEFu,
                    LootStatus = LootCleaningStatus.KnownDirty,
                    LootComparison = new LootCleaningComparison
                    {
                        PreCleanStatus = LootCleaningStatus.KnownDirty,
                        PostCleanStatus = LootCleaningStatus.KnownClean,
                        InformationalNote = "Matches LOOT known-clean CRC"
                    }
                },
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("Skyrim.esm"),
                    Status = CleaningStatus.Skipped,
                    SkipReason = "Hard-Blocked Master"
                }
            ]
        };

        var options = new PlainTextReportOptions
        {
            Mode = PlainTextReportMode.Compact,
            AppVersion = "1.2.3",
            EnvironmentBadge = "MO2 USVFS"
        };

        var text = _formatter.Format(report, options);

        text.ShouldContain("AutoQACNative v1.2.3");
        text.ShouldContain("Skyrim Special Edition / AE");
        text.ShouldContain("Live Clean");
        text.ShouldContain("MO2 USVFS");
        text.ShouldContain("2026-12-02T10:00:15Z");
        text.ShouldContain(runId.ToString("D"));
        text.ShouldContain(@"C:\Users\Player\AppData\Local\AutoQACNative\backups\run1");
        text.ShouldContain("ITMs: 12");
        text.ShouldContain("UDRs: 3");
        text.ShouldContain("Deleted NAVM: 0");
        text.ShouldContain("ExampleMod.esp");
        text.ShouldContain("0x0A1B2C3D");
        text.ShouldContain("0xDEADBEEF");
        text.ShouldContain("Matches LOOT known-clean CRC");
        text.ShouldContain("Skyrim.esm");
        text.ShouldContain("Hard-Blocked Master");
    }

    [Fact]
    public void Format_CompactModeOmitsAffectedRecordsWhileFullModeIncludesRecordNotation()
    {
        var plugin = PluginKey.Parse("TownOverhaul.esp");
        var skyrim = PluginKey.Parse("Skyrim.esm");

        var report = new CleaningRunReport
        {
            RunId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\Skyrim\Data",
            StartedAtUtc = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero),
            CompletedAtUtc = new DateTimeOffset(2026, 12, 2, 12, 0, 5, TimeSpan.Zero),
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = plugin,
                    Status = CleaningStatus.Cleaned,
                    ItmCount = 1,
                    UdrCount = 1,
                    EmptyGroupsRemoved = 1,
                    PassesExecuted = 1,
                    PreCleanCrc32 = 0x11223344u,
                    PostCleanCrc32 = 0x55667788u,
                    Findings =
                    [
                        new CleaningFinding(
                            CleaningFindingCategory.Itm,
                            1,
                            new RecordIdentity(skyrim, 0x00012345u, "REFR", "MyRef"),
                            CleaningFindingAction.Removed),
                        new CleaningFinding(
                            CleaningFindingCategory.Udr,
                            1,
                            new RecordIdentity(skyrim, 0x000ABCDEu, "ACHR", null),
                            CleaningFindingAction.UndeletedAndDisabled),
                        new CleaningFinding(
                            CleaningFindingCategory.EmptyGroup,
                            1,
                            null,
                            CleaningFindingAction.Pruned,
                            "GRUP CELL")
                    ]
                }
            ]
        };

        var compact = _formatter.Format(report, new PlainTextReportOptions { Mode = PlainTextReportMode.Compact });
        var full = _formatter.Format(report, new PlainTextReportOptions { Mode = PlainTextReportMode.Full });

        compact.ShouldNotContain("Affected Records");
        compact.ShouldNotContain("[REFR:00012345] MyRef");
        compact.ShouldNotContain("[ACHR:000ABCDE]");

        full.ShouldContain("Affected Records (3)");
        full.ShouldContain("TownOverhaul.esp (3 findings)");
        full.ShouldContain("Pass 1 | Itm | Removed | [REFR:00012345] MyRef");
        full.ShouldContain("Pass 1 | Udr | UndeletedAndDisabled | [ACHR:000ABCDE]" + Environment.NewLine);
        full.ShouldContain("Pass 1 | EmptyGroup | Pruned | (Group) | GRUP CELL");
    }

    [Fact]
    public void Format_RendersRunLevelAndPerPluginWarnings()
    {
        var report = new CleaningRunReport
        {
            RunId = Guid.Parse("bbbbbbbb-1111-2222-3333-cccccccccccc"),
            TargetGame = TargetGame.Fallout4,
            Mode = CleaningMode.DryRun,
            DataDirectory = @"C:\Games\Fallout4\Data",
            StartedAtUtc = new DateTimeOffset(2026, 12, 2, 14, 30, 0, TimeSpan.FromHours(-5)),
            CompletedAtUtc = new DateTimeOffset(2026, 12, 2, 14, 30, 12, TimeSpan.FromHours(-5)),
            RunWarnings =
            [
                new CleaningWarning(
                    CleaningWarningCategory.MasterMetadata,
                    "LOOT masterlist snapshot is older than 30 days.")
            ],
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("SettlementFix.esp"),
                    Status = CleaningStatus.WouldClean,
                    ItmCount = 2,
                    DeletedNavmeshCount = 1,
                    PassesExecuted = 1,
                    PreCleanCrc32 = 0x00112233u,
                    Warnings =
                    [
                        new CleaningWarning(
                            CleaningWarningCategory.DeletedNavmesh,
                            "Deleted navmesh detected.",
                            new RecordIdentity(PluginKey.Parse("Fallout4.esm"), 0x00045678u, "NAVM"),
                            PassNumber: 1),
                        new CleaningWarning(
                            CleaningWarningCategory.LocalizedMapMarkerSkipped,
                            "Localized map marker UDR skipped.",
                            new RecordIdentity(PluginKey.Parse("Fallout4.esm"), 0x00099999u, "REFR", "SanctuaryMarker"),
                            PassNumber: 1,
                            Detail: "Localized FULL subrecord")
                    ]
                }
            ]
        };

        var text = _formatter.Format(report, new PlainTextReportOptions { Mode = PlainTextReportMode.Compact });

        text.ShouldContain("Fallout 4");
        text.ShouldContain("Dry Run");
        text.ShouldContain("2026-12-02T19:30:12Z");
        text.ShouldContain("Output:      None (Dry Run)");
        text.ShouldContain("Would Clean: 1");
        text.ShouldContain("Warnings (3)");
        text.ShouldContain("[Run] [MasterMetadata] LOOT masterlist snapshot is older than 30 days.");
        text.ShouldContain("[SettlementFix.esp] [DeletedNavmesh] [Pass 1] [NAVM:00045678] Deleted navmesh detected.");
        text.ShouldContain("[SettlementFix.esp] [LocalizedMapMarkerSkipped] [Pass 1] [REFR:00099999] SanctuaryMarker Localized map marker UDR skipped. (Localized FULL subrecord)");
    }

    [Fact]
    public void Format_SupportsNullOptionsDefaultsAndOutputArchiveAndCancellationDetails()
    {
        var report = new CleaningRunReport
        {
            RunId = Guid.Parse("cccccccc-2222-3333-4444-dddddddddddd"),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\Skyrim\Data",
            AlternateOutputPath = @"C:\Staging\CleanedOutput",
            StartedAtUtc = new DateTimeOffset(2026, 12, 2, 16, 0, 0, TimeSpan.Zero),
            CompletedAtUtc = new DateTimeOffset(2026, 12, 2, 16, 1, 0, TimeSpan.Zero),
            WasCancelled = true,
            FatalError = "Disk full while staging output."
        };

        var defaultFormatted = _formatter.Format(report);
        defaultFormatted.ShouldContain("AutoQACNative v");
        defaultFormatted.ShouldContain("Environment: Unknown");
        defaultFormatted.ShouldContain(@"Output:      Alternate Output (C:\Staging\CleanedOutput)");
        defaultFormatted.ShouldContain("Cancelled:   Yes");
        defaultFormatted.ShouldContain("Fatal Error: Disk full while staging output.");
        defaultFormatted.ShouldContain("Warnings (0)");
        defaultFormatted.ShouldContain("Affected Records (0)");

        var archiveFormatted = _formatter.Format(
            report,
            new PlainTextReportOptions
            {
                Mode = PlainTextReportMode.Compact,
                AppVersion = "v2.0.0",
                OutputArchivePath = @"C:\Staging\CleanedMods.zip"
            });

        archiveFormatted.ShouldContain("AutoQACNative v2.0.0");
        archiveFormatted.ShouldNotContain("AutoQACNative vv");
        archiveFormatted.ShouldContain(@"Output:      Archive (C:\Staging\CleanedMods.zip)");
    }

    [Fact]
    public void Format_AlignsPluginTableColumnsConsistentlyAcrossVariedPluginLengths()
    {
        var report = new CleaningRunReport
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\Skyrim\Data",
            StartedAtUtc = DateTimeOffset.UtcNow,
            CompletedAtUtc = DateTimeOffset.UtcNow.AddSeconds(1),
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("A.esp"),
                    Status = CleaningStatus.Cleaned,
                    ItmCount = 1,
                    UdrCount = 0,
                    DeletedNavmeshCount = 0,
                    PassesExecuted = 1,
                    PreCleanCrc32 = 0x00000001u,
                    PostCleanCrc32 = 0x00000002u
                },
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("VeryLongDescriptiveModName.esp"),
                    Status = CleaningStatus.AlreadyClean,
                    ItmCount = 1234,
                    UdrCount = 56,
                    DeletedNavmeshCount = 7,
                    PassesExecuted = 3,
                    PreCleanCrc32 = 0xABCDEF01u,
                    PostCleanCrc32 = null
                }
            ]
        };

        var text = _formatter.Format(report, new PlainTextReportOptions { Mode = PlainTextReportMode.Compact });
        var lines = text.Split(["\r\n", "\n"], StringSplitOptions.None);
        var headerIndex = Array.FindIndex(lines, static l => l.StartsWith("Plugin", StringComparison.Ordinal) && l.Contains("Pre-CRC", StringComparison.Ordinal));
        headerIndex.ShouldBeGreaterThan(0);

        var headerLine = lines[headerIndex];
        var row1 = lines[headerIndex + 2];
        var row2 = lines[headerIndex + 3];

        // Pre-CRC column starts at the same index across header and both data rows.
        var preCrcCol = headerLine.IndexOf("Pre-CRC", StringComparison.Ordinal);
        row1.IndexOf("0x00000001", StringComparison.Ordinal).ShouldBe(preCrcCol);
        row2.IndexOf("0xABCDEF01", StringComparison.Ordinal).ShouldBe(preCrcCol);
    }

    [Fact]
    public void Format_ThrowsOnNullReport()
    {
        Should.Throw<ArgumentNullException>(() => _formatter.Format(null!));
    }
}
