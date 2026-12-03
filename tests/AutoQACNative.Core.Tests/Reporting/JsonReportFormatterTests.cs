using System.Text;
using System.Text.Json;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Reporting;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Reporting;

public sealed class JsonReportFormatterTests
{
    private readonly JsonReportFormatter _formatter = new();

    [Fact]
    public void FormatAndDeserialize_SchemaVersion1_PreservesAllFieldsAndCanonicalFormatting()
    {
        var runId = Guid.Parse("a1b2c3d4-1111-2222-3333-444455556666");
        var started = new DateTimeOffset(2026, 12, 2, 6, 30, 0, TimeSpan.FromHours(-8));
        var completed = new DateTimeOffset(2026, 12, 2, 6, 30, 45, 250, TimeSpan.FromHours(-8));
        var skyrim = PluginKey.Parse("Skyrim.esm");
        var dawnguard = PluginKey.Parse("Dawnguard.esm");
        var myMod = PluginKey.Parse("MyMod.esp");
        var refRecord = new RecordIdentity(skyrim, 0x00012345u, "REFR", "MyTestRef");
        var navmRecord = new RecordIdentity(dawnguard, 0x0000ABCDu, "NAVM");

        var report = new CleaningRunReport
        {
            RunId = runId,
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\Skyrim\Data",
            StartedAtUtc = started,
            CompletedAtUtc = completed,
            WasCancelled = false,
            FatalError = null,
            BackupDirectory = @"C:\Config\backups\SkyrimSE\2026-12-02_14-30-45_a1b2c3d4",
            AlternateOutputPath = null,
            RunWarnings =
            [
                new CleaningWarning(
                    CleaningWarningCategory.General,
                    "Low disk space notice",
                    Detail: "2.1 GiB remaining")
            ],
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = dawnguard,
                    Status = CleaningStatus.Cleaned,
                    ItmCount = 1,
                    UdrCount = 1,
                    DeletedNavmeshCount = 1,
                    EmptyGroupsRemoved = 2,
                    PassesExecuted = 2,
                    PreCleanCrc32 = 0x00ABCDEFu,
                    PostCleanCrc32 = 0xDEADBEEFu,
                    OverwroteExistingOutput = true,
                    LootStatus = LootCleaningStatus.KnownDirty,
                    LootComparison = new LootCleaningComparison
                    {
                        PreCleanCrc32 = 0x00ABCDEFu,
                        PostCleanCrc32 = 0xDEADBEEFu,
                        PreCleanStatus = LootCleaningStatus.KnownDirty,
                        ExpectedItmCount = 1,
                        ExpectedUdrCount = 1,
                        ExpectedNavCount = 1,
                        PreCleanUtility = "SSEEdit v4.1.5f",
                        PreCleanDetail = "Known dirty",
                        PreCleanRequiresManualFix = true,
                        PostCleanStatus = LootCleaningStatus.KnownClean,
                        PostCleanUtility = "AutoQACNative v1.0.0",
                        CountsDivergedFromLoot = false,
                        InformationalNote = "Matches LOOT"
                    },
                    Duration = TimeSpan.FromMilliseconds(1525),
                    Warnings =
                    [
                        new CleaningWarning(
                            CleaningWarningCategory.DeletedNavmesh,
                            "Deleted navmesh reported",
                            navmRecord,
                            PassNumber: 1,
                            Detail: "Manual fix required")
                    ],
                    Findings =
                    [
                        new CleaningFinding(
                            CleaningFindingCategory.Itm,
                            PassNumber: 1,
                            Record: refRecord,
                            Action: CleaningFindingAction.Removed,
                            Detail: "Identical to Skyrim.esm"),
                        new CleaningFinding(
                            CleaningFindingCategory.DeletedNavmesh,
                            PassNumber: 1,
                            Record: navmRecord,
                            Action: CleaningFindingAction.Reported)
                    ]
                },
                new PluginCleaningResult
                {
                    Plugin = myMod,
                    Status = CleaningStatus.Skipped,
                    SkipReason = "User Skip List",
                    LootStatus = LootCleaningStatus.Unknown,
                    PreCleanCrc32 = 0x00000001u,
                    PostCleanCrc32 = null,
                    Duration = TimeSpan.FromMilliseconds(12)
                }
            ]
        };

        var options = new JsonReportFormatOptions
        {
            AppVersion = "1.2.3",
            EnvironmentBadge = "MO2 USVFS",
            BackupRunId = runId,
            OutputArchivePath = @"C:\Out\SkyrimSE_Cleaned.zip"
        };

        var formatted = _formatter.Format(report, options);

        formatted.RecordsTruncated.ShouldBeFalse();
        formatted.TotalRecordCount.ShouldBe(2);
        formatted.IncludedRecordCount.ShouldBe(2);
        formatted.UncompressedByteCount.ShouldBe(formatted.Utf8Bytes.Length);
        Encoding.UTF8.GetString(formatted.Utf8Bytes).ShouldBe(formatted.Json);
        // Must be UTF-8 without BOM and indented.
        formatted.Utf8Bytes.Take(3).ShouldNotBe(new byte[] { 0xEF, 0xBB, 0xBF });
        formatted.Json.ShouldContain("\n  \"schemaVersion\": 1");

        using (var doc = JsonDocument.Parse(formatted.Json))
        {
            var root = doc.RootElement;
            root.GetProperty("schemaVersion").GetInt32().ShouldBe(1);
            root.GetProperty("runId").GetGuid().ShouldBe(runId);
            root.GetProperty("targetGame").GetString().ShouldBe("SkyrimSE");
            root.GetProperty("mode").GetString().ShouldBe("LiveClean");
            root.GetProperty("startedAtUtc").GetString().ShouldBe("2026-12-02T14:30:00Z");
            root.GetProperty("completedAtUtc").GetString().ShouldBe("2026-12-02T14:30:45.25Z");
            root.GetProperty("appVersion").GetString().ShouldBe("1.2.3");
            root.GetProperty("environmentBadge").GetString().ShouldBe("MO2 USVFS");
            root.GetProperty("backupRunId").GetGuid().ShouldBe(runId);
            root.GetProperty("outputArchivePath").GetString().ShouldBe(@"C:\Out\SkyrimSE_Cleaned.zip");
            root.GetProperty("recordsTruncated").GetBoolean().ShouldBeFalse();
            root.GetProperty("totalRecordCount").GetInt32().ShouldBe(2);
            root.GetProperty("includedRecordCount").GetInt32().ShouldBe(2);

            var summary = root.GetProperty("summary");
            summary.GetProperty("totalPlugins").GetInt32().ShouldBe(2);
            summary.GetProperty("cleanedCount").GetInt32().ShouldBe(1);
            summary.GetProperty("skippedCount").GetInt32().ShouldBe(1);
            summary.GetProperty("totalItms").GetInt32().ShouldBe(1);
            summary.GetProperty("totalUdrs").GetInt32().ShouldBe(1);
            summary.GetProperty("totalDeletedNavmeshes").GetInt32().ShouldBe(1);

            var firstPlugin = root.GetProperty("plugins")[0];
            firstPlugin.GetProperty("plugin").GetString().ShouldBe("Dawnguard.esm");
            firstPlugin.GetProperty("status").GetString().ShouldBe("Cleaned");
            firstPlugin.GetProperty("preCleanCrc32").GetString().ShouldBe("0x00ABCDEF");
            firstPlugin.GetProperty("postCleanCrc32").GetString().ShouldBe("0xDEADBEEF");
            firstPlugin.GetProperty("lootStatus").GetString().ShouldBe("KnownDirty");
            firstPlugin.GetProperty("lootComparison").GetProperty("preCleanCrc32").GetString().ShouldBe("0x00ABCDEF");
            firstPlugin.GetProperty("lootComparison").GetProperty("postCleanCrc32").GetString().ShouldBe("0xDEADBEEF");
            firstPlugin.GetProperty("records").GetArrayLength().ShouldBe(2);
            firstPlugin.GetProperty("records")[0].GetProperty("category").GetString().ShouldBe("Itm");
            firstPlugin.GetProperty("records")[0].GetProperty("action").GetString().ShouldBe("Removed");
            firstPlugin.GetProperty("records")[0].GetProperty("record").GetProperty("formId").GetString().ShouldBe("0x00012345");

            var secondPlugin = root.GetProperty("plugins")[1];
            secondPlugin.GetProperty("preCleanCrc32").GetString().ShouldBe("0x00000001");
            secondPlugin.GetProperty("postCleanCrc32").ValueKind.ShouldBe(JsonValueKind.Null);
        }

        var roundTripped = _formatter.Deserialize(formatted.Json);
        roundTripped.SchemaVersion.ShouldBe(1);
        roundTripped.AppVersion.ShouldBe("1.2.3");
        roundTripped.EnvironmentBadge.ShouldBe("MO2 USVFS");
        roundTripped.BackupRunId.ShouldBe(runId);
        roundTripped.OutputArchivePath.ShouldBe(@"C:\Out\SkyrimSE_Cleaned.zip");
        roundTripped.RecordsTruncated.ShouldBeFalse();
        roundTripped.TotalRecordCount.ShouldBe(2);
        roundTripped.IncludedRecordCount.ShouldBe(2);

        var restored = roundTripped.Report;
        restored.RunId.ShouldBe(runId);
        restored.TargetGame.ShouldBe(TargetGame.SkyrimSE);
        restored.Mode.ShouldBe(CleaningMode.LiveClean);
        restored.DataDirectory.ShouldBe(@"C:\Games\Skyrim\Data");
        restored.StartedAtUtc.ShouldBe(started.ToUniversalTime());
        restored.CompletedAtUtc.ShouldBe(completed.ToUniversalTime());
        restored.BackupDirectory.ShouldBe(report.BackupDirectory);
        restored.RunWarnings.ShouldBe(report.RunWarnings);
        restored.Results.Count.ShouldBe(2);

        var restoredFirst = restored.Results[0];
        restoredFirst.Plugin.ShouldBe(dawnguard);
        restoredFirst.Status.ShouldBe(CleaningStatus.Cleaned);
        restoredFirst.PreCleanCrc32.ShouldBe(0x00ABCDEFu);
        restoredFirst.PostCleanCrc32.ShouldBe(0xDEADBEEFu);
        restoredFirst.EmptyGroupsRemoved.ShouldBe(2);
        restoredFirst.PassesExecuted.ShouldBe(2);
        restoredFirst.OverwroteExistingOutput.ShouldBeTrue();
        restoredFirst.Duration.ShouldBe(TimeSpan.FromMilliseconds(1525));
        restoredFirst.LootComparison.ShouldBe(report.Results[0].LootComparison);
        restoredFirst.Warnings.ShouldBe(report.Results[0].Warnings);
        restoredFirst.Findings.ShouldBe(report.Results[0].Findings);

        var restoredSecond = restored.Results[1];
        restoredSecond.Plugin.ShouldBe(myMod);
        restoredSecond.Status.ShouldBe(CleaningStatus.Skipped);
        restoredSecond.SkipReason.ShouldBe("User Skip List");
        restoredSecond.PreCleanCrc32.ShouldBe(0x00000001u);
        restoredSecond.PostCleanCrc32.ShouldBeNull();
    }

    [Fact]
    public void Deserialize_RejectsUnsupportedSchemaVersionAndMissingRequiredFields()
    {
        var validJson = _formatter.FormatToString(CreateMinimalReport());

        var wrongVersion = validJson.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2", StringComparison.Ordinal);
        Should.Throw<InvalidDataException>(() => _formatter.Deserialize(wrongVersion));

        var missingVersion = "{\"runId\":\"a1b2c3d4-1111-2222-3333-444455556666\",\"plugins\":[]}";
        Should.Throw<InvalidDataException>(() => _formatter.Deserialize(missingVersion));

        var emptyRunId = validJson.Replace(
            "a1b2c3d4-1111-2222-3333-444455556666",
            Guid.Empty.ToString(),
            StringComparison.Ordinal);
        Should.Throw<InvalidDataException>(() => _formatter.Deserialize(emptyRunId));

        var nullDataDir = validJson.Replace("\"dataDirectory\": \"C:\\\\Games\\\\Skyrim\\\\Data\"", "\"dataDirectory\": null", StringComparison.Ordinal);
        Should.Throw<InvalidDataException>(() => _formatter.Deserialize(nullDataDir));

        var missingPlugins = "{\"schemaVersion\":1,\"runId\":\"a1b2c3d4-1111-2222-3333-444455556666\",\"targetGame\":\"SkyrimSE\",\"mode\":\"LiveClean\",\"dataDirectory\":\"C:\\\\Data\"}";
        Should.Throw<InvalidDataException>(() => _formatter.Deserialize(missingPlugins));

        var negativeCount = validJson.Replace("\"itmCount\": 0", "\"itmCount\": -1", StringComparison.Ordinal);
        Should.Throw<InvalidDataException>(() => _formatter.Deserialize(negativeCount));

        var invalidCrc = validJson.Replace("\"preCleanCrc32\": \"0x01020304\"", "\"preCleanCrc32\": \"not-hex\"", StringComparison.Ordinal);
        Should.Throw<JsonException>(() => _formatter.Deserialize(invalidCrc));
    }

    [Fact]
    public void Deserialize_AcceptsLowercaseHexCrc32AndNormalizesOnReformat()
    {
        var report = CreateMinimalReport(preCleanCrc32: 0x0A0B0C0Du, postCleanCrc32: 0xDEADBEEFu);
        var json = _formatter.FormatToString(report)
            .Replace("0x0A0B0C0D", "0x0a0b0c0d", StringComparison.Ordinal)
            .Replace("0xDEADBEEF", "0xdeadbeef", StringComparison.Ordinal);

        var deserialized = _formatter.Deserialize(json);
        deserialized.Report.Results[0].PreCleanCrc32.ShouldBe(0x0A0B0C0Du);
        deserialized.Report.Results[0].PostCleanCrc32.ShouldBe(0xDEADBEEFu);

        var reformatted = _formatter.FormatDocument(deserialized);
        reformatted.Json.ShouldContain("\"preCleanCrc32\": \"0x0A0B0C0D\"");
        reformatted.Json.ShouldContain("\"postCleanCrc32\": \"0xDEADBEEF\"");
    }

    [Fact]
    public void Format_CustomByteCap_TruncatesRecordsWhilePreservingMetadataCountsCrcsLootAndWarnings()
    {
        var report = CreateMultiPluginReportWithFindings(pluginCount: 2, findingsPerPlugin: 40);

        var unlimited = _formatter.Format(report, JsonReportFormatOptions.ExplicitExport);
        unlimited.RecordsTruncated.ShouldBeFalse();
        unlimited.TotalRecordCount.ShouldBe(80);
        unlimited.IncludedRecordCount.ShouldBe(80);

        var capBytes = unlimited.UncompressedByteCount / 2;
        var truncated = _formatter.Format(
            report,
            new JsonReportFormatOptions
            {
                MaxUncompressedBytes = capBytes,
                AppVersion = "2.0.0",
                EnvironmentBadge = "Native"
            });

        truncated.UncompressedByteCount.ShouldBeLessThanOrEqualTo(capBytes);
        truncated.Utf8Bytes.Length.ShouldBe(truncated.UncompressedByteCount);
        truncated.RecordsTruncated.ShouldBeTrue();
        truncated.TotalRecordCount.ShouldBe(80);
        truncated.IncludedRecordCount.ShouldBeGreaterThan(0);
        truncated.IncludedRecordCount.ShouldBeLessThan(80);

        var parsed = _formatter.Deserialize(truncated.Utf8Bytes);
        parsed.RecordsTruncated.ShouldBeTrue();
        parsed.TotalRecordCount.ShouldBe(80);
        parsed.IncludedRecordCount.ShouldBe(truncated.IncludedRecordCount);
        parsed.AppVersion.ShouldBe("2.0.0");
        parsed.EnvironmentBadge.ShouldBe("Native");

        // All per-Plugin metadata, statuses, counts, CRCs, LOOT comparisons, and warnings must be preserved intact.
        parsed.Report.Results.Count.ShouldBe(2);
        parsed.Report.RunWarnings.Count.ShouldBe(1);
        for (var i = 0; i < 2; i++)
        {
            var expected = report.Results[i];
            var actual = parsed.Report.Results[i];
            actual.Plugin.ShouldBe(expected.Plugin);
            actual.Status.ShouldBe(expected.Status);
            actual.ItmCount.ShouldBe(expected.ItmCount);
            actual.UdrCount.ShouldBe(expected.UdrCount);
            actual.DeletedNavmeshCount.ShouldBe(expected.DeletedNavmeshCount);
            actual.PreCleanCrc32.ShouldBe(expected.PreCleanCrc32);
            actual.PostCleanCrc32.ShouldBe(expected.PostCleanCrc32);
            actual.LootStatus.ShouldBe(expected.LootStatus);
            actual.LootComparison.ShouldBe(expected.LootComparison);
            actual.Warnings.ShouldBe(expected.Warnings);
        }

        parsed.Report.Results.Sum(static r => r.Findings.Count).ShouldBe(truncated.IncludedRecordCount);
    }

    [Fact]
    public void Format_TinyByteCapBelowMetadataSize_EmptiesAllRecordsAndMarksTruncated()
    {
        var report = CreateMultiPluginReportWithFindings(pluginCount: 2, findingsPerPlugin: 10);

        var truncated = _formatter.Format(
            report,
            new JsonReportFormatOptions { MaxUncompressedBytes = 64 });

        truncated.RecordsTruncated.ShouldBeTrue();
        truncated.TotalRecordCount.ShouldBe(20);
        truncated.IncludedRecordCount.ShouldBe(0);

        var parsed = _formatter.Deserialize(truncated.Json);
        parsed.RecordsTruncated.ShouldBeTrue();
        parsed.TotalRecordCount.ShouldBe(20);
        parsed.IncludedRecordCount.ShouldBe(0);
        parsed.Report.Results.ShouldAllBe(static r => r.Findings.Count == 0);
        parsed.Report.Results.Count.ShouldBe(2);
        parsed.Report.Results[0].ItmCount.ShouldBe(10);
        parsed.Report.Results[0].Warnings.Count.ShouldBe(1);
    }

    [Fact]
    public void Format_AndTruncateExistingJson_EnforcesTrue10MiBAnd5MiBCapsAndPreservesOriginalTotalRecordCount()
    {
        // Build a report whose unlimited JSON exceeds 10 MiB (~11-12 MiB with 40,000 detailed findings).
        var report = CreateMultiPluginReportWithFindings(pluginCount: 2, findingsPerPlugin: 20_000, detailPaddingLength: 110);
        const int originalTotal = 40_000;

        var explicitExport = _formatter.Format(report, JsonReportFormatOptions.ExplicitExport);
        explicitExport.UncompressedByteCount.ShouldBeGreaterThan(JsonReportFormatOptions.PersistedHistoryMaxBytes);
        explicitExport.RecordsTruncated.ShouldBeFalse();
        explicitExport.TotalRecordCount.ShouldBe(originalTotal);
        explicitExport.IncludedRecordCount.ShouldBe(originalTotal);

        var persisted10MiB = _formatter.Format(report, JsonReportFormatOptions.PersistedHistory);
        persisted10MiB.UncompressedByteCount.ShouldBeLessThanOrEqualTo(JsonReportFormatOptions.PersistedHistoryMaxBytes);
        persisted10MiB.RecordsTruncated.ShouldBeTrue();
        persisted10MiB.TotalRecordCount.ShouldBe(originalTotal);
        persisted10MiB.IncludedRecordCount.ShouldBeGreaterThan(0);
        persisted10MiB.IncludedRecordCount.ShouldBeLessThan(originalTotal);

        var bundle5MiBDirect = _formatter.Format(report, JsonReportFormatOptions.DiagnosticBundle);
        bundle5MiBDirect.UncompressedByteCount.ShouldBeLessThanOrEqualTo(JsonReportFormatOptions.DiagnosticBundleMaxBytes);
        bundle5MiBDirect.RecordsTruncated.ShouldBeTrue();
        bundle5MiBDirect.TotalRecordCount.ShouldBe(originalTotal);
        bundle5MiBDirect.IncludedRecordCount.ShouldBeGreaterThan(0);
        bundle5MiBDirect.IncludedRecordCount.ShouldBeLessThan(persisted10MiB.IncludedRecordCount);

        // Re-truncate the already-truncated 10 MiB persisted JSON down to the 5 MiB Diagnostic Bundle cap.
        var bundle5MiBReTruncated = _formatter.TruncateExistingJson(
            persisted10MiB.Utf8Bytes,
            JsonReportFormatOptions.DiagnosticBundleMaxBytes);

        bundle5MiBReTruncated.UncompressedByteCount.ShouldBeLessThanOrEqualTo(JsonReportFormatOptions.DiagnosticBundleMaxBytes);
        bundle5MiBReTruncated.RecordsTruncated.ShouldBeTrue();
        bundle5MiBReTruncated.TotalRecordCount.ShouldBe(originalTotal);
        bundle5MiBReTruncated.IncludedRecordCount.ShouldBe(bundle5MiBDirect.IncludedRecordCount);

        var deserializedBundle = _formatter.Deserialize(bundle5MiBReTruncated.Utf8Bytes);
        deserializedBundle.RecordsTruncated.ShouldBeTrue();
        deserializedBundle.TotalRecordCount.ShouldBe(originalTotal);
        deserializedBundle.IncludedRecordCount.ShouldBe(bundle5MiBReTruncated.IncludedRecordCount);
        deserializedBundle.Report.Results.Count.ShouldBe(2);
        deserializedBundle.Report.Results[0].ItmCount.ShouldBe(20_000);
        deserializedBundle.Report.Results[1].ItmCount.ShouldBe(20_000);
    }

    [Fact]
    public void TruncateExistingJson_WhenAlreadyWithinCap_PreservesOriginalTruncationFlagAndTotalCount()
    {
        var report = CreateMultiPluginReportWithFindings(pluginCount: 1, findingsPerPlugin: 20);
        var full = _formatter.Format(report);

        var preTruncated = _formatter.Format(report, new JsonReportFormatOptions
        {
            MaxUncompressedBytes = full.UncompressedByteCount / 2
        });
        preTruncated.RecordsTruncated.ShouldBeTrue();

        var reFormattedWithLargeCap = _formatter.TruncateExistingJson(
            preTruncated.Json,
            JsonReportFormatOptions.DiagnosticBundleMaxBytes);

        reFormattedWithLargeCap.RecordsTruncated.ShouldBeTrue();
        reFormattedWithLargeCap.TotalRecordCount.ShouldBe(20);
        reFormattedWithLargeCap.IncludedRecordCount.ShouldBe(preTruncated.IncludedRecordCount);
    }

    [Fact]
    public void Format_InfersBackupRunIdAndOutputArchivePath_WhenNotExplicitlyOverridden()
    {
        var runId = Guid.Parse("b2c3d4e5-1111-2222-3333-444455556666");
        var report = new CleaningRunReport
        {
            RunId = runId,
            TargetGame = TargetGame.Fallout4,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\Fallout4\Data",
            StartedAtUtc = new DateTimeOffset(2026, 12, 2, 15, 0, 0, TimeSpan.Zero),
            CompletedAtUtc = new DateTimeOffset(2026, 12, 2, 15, 1, 0, TimeSpan.Zero),
            BackupDirectory = @"C:\Config\backups\Fallout4\2026-12-02_15-01-00_b2c3d4e5",
            AlternateOutputPath = @"C:\Out\Fallout4_Cleaned.zip",
            Results = []
        };

        var formatted = _formatter.Format(report);
        var deserialized = _formatter.Deserialize(formatted.Json);

        deserialized.BackupRunId.ShouldBe(runId);
        deserialized.OutputArchivePath.ShouldBe(@"C:\Out\Fallout4_Cleaned.zip");
    }

    private static CleaningRunReport CreateMultiPluginReportWithFindings(
        int pluginCount,
        int findingsPerPlugin,
        int detailPaddingLength = 24)
    {
        var skyrim = PluginKey.Parse("Skyrim.esm");
        var detailPrefix = new string('X', detailPaddingLength);
        var results = new List<PluginCleaningResult>(pluginCount);

        for (var p = 0; p < pluginCount; p++)
        {
            var plugin = PluginKey.Parse($"Plugin_{p:D2}.esp");
            var findings = new List<CleaningFinding>(findingsPerPlugin);
            for (var i = 0; i < findingsPerPlugin; i++)
            {
                findings.Add(new CleaningFinding(
                    CleaningFindingCategory.Itm,
                    PassNumber: 1,
                    Record: new RecordIdentity(skyrim, (uint)(0x00010000 + i), "REFR", $"Ref_{p:D2}_{i:D6}"),
                    Action: CleaningFindingAction.Removed,
                    Detail: $"{detailPrefix}_{i:D6}"));
            }

            results.Add(new PluginCleaningResult
            {
                Plugin = plugin,
                Status = CleaningStatus.Cleaned,
                ItmCount = findingsPerPlugin,
                UdrCount = 1,
                DeletedNavmeshCount = 0,
                EmptyGroupsRemoved = 1,
                PassesExecuted = 2,
                PreCleanCrc32 = (uint)(0x10000000 + p),
                PostCleanCrc32 = (uint)(0x20000000 + p),
                LootStatus = LootCleaningStatus.KnownDirty,
                LootComparison = new LootCleaningComparison
                {
                    PreCleanCrc32 = (uint)(0x10000000 + p),
                    PostCleanCrc32 = (uint)(0x20000000 + p),
                    PreCleanStatus = LootCleaningStatus.KnownDirty,
                    PostCleanStatus = LootCleaningStatus.KnownClean,
                    ExpectedItmCount = (uint)findingsPerPlugin,
                    ExpectedUdrCount = 1
                },
                Duration = TimeSpan.FromSeconds(2),
                Warnings =
                [
                    new CleaningWarning(
                        CleaningWarningCategory.UnknownSubrecordPreserved,
                        $"Warning for {plugin.FileName}",
                        PassNumber: 1)
                ],
                Findings = findings
            });
        }

        return new CleaningRunReport
        {
            RunId = Guid.Parse("a1b2c3d4-1111-2222-3333-444455556666"),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\Skyrim\Data",
            StartedAtUtc = new DateTimeOffset(2026, 12, 2, 14, 30, 0, TimeSpan.Zero),
            CompletedAtUtc = new DateTimeOffset(2026, 12, 2, 14, 31, 0, TimeSpan.Zero),
            BackupDirectory = @"C:\Config\backups\SkyrimSE\2026-12-02_14-31-00_a1b2c3d4",
            RunWarnings =
            [
                new CleaningWarning(CleaningWarningCategory.General, "Run-level advisory")
            ],
            Results = results
        };
    }

    [Fact]
    public void Deserialize_AllowsEmptyStringDataDirectoryForFatalPreFlightRuns_WhileRejectingMissingProperty()
    {
        var fatalReport = new CleaningRunReport
        {
            RunId = Guid.Parse("a1b2c3d4-1111-2222-3333-444455556666"),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = string.Empty,
            StartedAtUtc = new DateTimeOffset(2026, 12, 2, 14, 30, 0, TimeSpan.Zero),
            CompletedAtUtc = new DateTimeOffset(2026, 12, 2, 14, 30, 1, TimeSpan.Zero),
            FatalError = "Active Data directory '' does not exist or is invalid.",
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("TestPlugin.esp"),
                    Status = CleaningStatus.NotRun
                }
            ]
        };

        var formatted = _formatter.Format(fatalReport);
        var restored = _formatter.Deserialize(formatted.Utf8Bytes);

        restored.Report.DataDirectory.ShouldBe(string.Empty);
        restored.Report.FatalError.ShouldBe(fatalReport.FatalError);
        restored.Report.NotRunCount.ShouldBe(1);

        var missingDataDir = "{\"schemaVersion\":1,\"runId\":\"a1b2c3d4-1111-2222-3333-444455556666\",\"targetGame\":\"SkyrimSE\",\"mode\":\"LiveClean\",\"plugins\":[]}";
        Should.Throw<InvalidDataException>(() => _formatter.Deserialize(missingDataDir));
    }

    private static CleaningRunReport CreateMinimalReport(
        uint? preCleanCrc32 = 0x01020304u,
        uint? postCleanCrc32 = 0x05060708u,
        IReadOnlyList<PluginCleaningResult>? results = null)
        => new()
        {
            RunId = Guid.Parse("a1b2c3d4-1111-2222-3333-444455556666"),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\Skyrim\Data",
            StartedAtUtc = new DateTimeOffset(2026, 12, 2, 14, 30, 0, TimeSpan.Zero),
            CompletedAtUtc = new DateTimeOffset(2026, 12, 2, 14, 31, 0, TimeSpan.Zero),
            Results = results ??
            [
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("TestPlugin.esp"),
                    Status = CleaningStatus.AlreadyClean,
                    PreCleanCrc32 = preCleanCrc32,
                    PostCleanCrc32 = postCleanCrc32
                }
            ]
        };
}
