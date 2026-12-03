using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters.MasterCache;
using AutoQACNative.Core.Diagnostics;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Patching;
using AutoQACNative.Core.Reporting;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Diagnostics;

public sealed class DiagnosticBundleServiceTests : IDisposable
{
    private readonly string _rootDir;
    private readonly IAppPaths _paths;
    private readonly PrivacyRedactionContext _redactionContext;
    private readonly PrivacyRedactor _redactor;
    private readonly TestTimeProvider _timeProvider;

    public DiagnosticBundleServiceTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"autoqac-diag-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_rootDir);

        var configRoot = Path.Combine(_rootDir, "Users", "Alice", "AppData", "Local", "AutoQACNative");
        var appBase = Path.Combine(_rootDir, "App");
        var tempRoot = Path.Combine(_rootDir, "Users", "Alice", "AppData", "Local", "Temp");
        Directory.CreateDirectory(configRoot);
        Directory.CreateDirectory(appBase);
        Directory.CreateDirectory(tempRoot);

        _paths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appBase,
            CliConfigDir = configRoot,
            LocalAppDataDirectory = Path.Combine(_rootDir, "Users", "Alice", "AppData", "Local"),
            TempDirectory = tempRoot
        });

        _redactionContext = new PrivacyRedactionContext
        {
            UserProfile = Path.Combine(_rootDir, "Users", "Alice"),
            LocalAppData = Path.Combine(_rootDir, "Users", "Alice", "AppData", "Local"),
            AppData = Path.Combine(_rootDir, "Users", "Alice", "AppData", "Roaming"),
            Temp = tempRoot,
            UserName = "Alice",
            MachineName = "TEST-BOX"
        };
        _redactor = new PrivacyRedactor(_redactionContext);
        _timeProvider = new TestTimeProvider(new DateTimeOffset(2026, 4, 15, 18, 30, 45, TimeSpan.Zero));
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            try
            {
                Directory.Delete(_rootDir, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort temp test directory cleanup.
            }
            catch (UnauthorizedAccessException)
            {
                // Best-effort temp test directory cleanup.
            }
        }
    }

    [Fact]
    public void GetDefaultArchiveFileName_UsesCanonicalUtcTimestampFormat()
    {
        var service = CreateService();

        service.GetDefaultArchiveFileName()
            .ShouldBe("AutoQACNative_Diagnostics_2026-04-15_18-30-45.zip");

        var offsetTimestamp = new DateTimeOffset(2026, 4, 15, 14, 0, 5, TimeSpan.FromHours(-4));
        service.GetDefaultArchiveFileName(offsetTimestamp)
            .ShouldBe("AutoQACNative_Diagnostics_2026-04-15_18-00-05.zip");
    }

    [Fact]
    public async Task PreviewBundleAsync_ListsBundledEntriesRedactionNotesAndExclusionGuarantees()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_paths.LogsDirectory);
        for (var i = 1; i <= 6; i++)
        {
            var logPath = Path.Combine(_paths.LogsDirectory, $"autoqac-2026040{i}.log");
            await File.WriteAllTextAsync(logPath, $"Log entry {i}", ct);
            File.SetLastWriteTimeUtc(logPath, new DateTime(2026, 4, i, 12, 0, 0, DateTimeKind.Utc));
        }

        await File.WriteAllTextAsync(_paths.SettingsFilePath, """{"schemaVersion":1}""", ct);
        await File.WriteAllTextAsync(_paths.SkipListFilePath, """{"schemaVersion":1}""", ct);
        await File.WriteAllTextAsync(Path.Combine(_paths.AppConfigRoot, "settings.json.corrupt.20260410"), "{bad", ct);

        var reportProvider = Substitute.For<IDiagnosticLatestReportProvider>();
        reportProvider.GetLatestReportJsonAsync(
                TargetGame.SkyrimSE,
                DiagnosticBundleService.MaxLatestReportUncompressedBytes,
                Arg.Any<CancellationToken>())
            .Returns(new DiagnosticLatestReportPayload(
                "2026-04-15_18-00-00_abcd1234.json",
                """{"schemaVersion":1}""",
                RecordsTruncated: true));

        var service = CreateService(latestReportProvider: reportProvider);

        var preview = await service.PreviewBundleAsync(new DiagnosticBundleRequest
        {
            TargetGame = TargetGame.SkyrimSE
        }, ct);

        preview.TargetGame.ShouldBe(TargetGame.SkyrimSE);
        preview.SuggestedArchiveFileName.ShouldBe("AutoQACNative_Diagnostics_2026-04-15_18-30-45.zip");
        preview.RedactPaths.ShouldBeTrue();
        preview.ExcludesPluginBinariesAndBackups.ShouldBeTrue();
        preview.LatestReportIncluded.ShouldBeTrue();
        preview.LatestReportTruncated.ShouldBeTrue();

        var paths = preview.Entries.Select(e => e.ArchivePath).ToArray();
        paths.ShouldContain("diagnostics.json");
        paths.ShouldContain("config/settings.json");
        paths.ShouldContain("config/skiplist.json");
        paths.ShouldContain("config/settings.json.corrupt.20260410");
        paths.ShouldContain("report/2026-04-15_18-00-00_abcd1234.json");

        var logEntries = preview.Entries.Where(e => e.Kind == DiagnosticBundleEntryKind.Log).ToArray();
        logEntries.Length.ShouldBe(4);
        logEntries.Select(e => e.ArchivePath).ShouldBe([
            "logs/autoqac-20260406.log",
            "logs/autoqac-20260405.log",
            "logs/autoqac-20260404.log",
            "logs/autoqac-20260403.log"
        ]);

        preview.PrivacyNotes.ShouldContain(n => n.Contains("Plugin filenames", StringComparison.OrdinalIgnoreCase));
        preview.ExcludedCategories.ShouldContain(c => c.Contains(".esm", StringComparison.OrdinalIgnoreCase));
        preview.ExcludedCategories.ShouldContain(c => c.Contains(".STRINGS", StringComparison.OrdinalIgnoreCase));
        preview.ExcludedCategories.ShouldContain(c => c.Contains("Backup", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CreateBundleAsync_WritesAtomically_CapsLogsAtFour_ReadsActivelyLockedLog_AndRedactsByDefault()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_paths.LogsDirectory);

        for (var i = 1; i <= 5; i++)
        {
            var path = Path.Combine(_paths.LogsDirectory, $"autoqac-2026040{i}.log");
            await File.WriteAllTextAsync(path, $"Older log {i} at {_redactionContext.LocalAppData}\\logs on TEST-BOX", ct);
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 4, i, 12, 0, 0, DateTimeKind.Utc));
        }

        // Hold an active write lock (matching Serilog's FileShare.Read writer) on the newest log file.
        var activeLogPath = Path.Combine(_paths.LogsDirectory, "autoqac-20260406.log");
        await using var activeWriter = new FileStream(
            activeLogPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: true);
        var activeLogBytes = Encoding.UTF8.GetBytes(
            $"Active log for Dawnguard.esm at {_redactionContext.LocalAppData}\\AutoQACNative on TEST-BOX");
        await activeWriter.WriteAsync(activeLogBytes, ct);
        await activeWriter.FlushAsync(ct);
        File.SetLastWriteTimeUtc(activeLogPath, new DateTime(2026, 4, 6, 12, 0, 0, DateTimeKind.Utc));

        var recordedMoves = new List<(string Source, string Destination)>();
        var atomicMover = Substitute.For<IAtomicFileMover>();
        atomicMover
            .When(m => m.MoveOverwrite(Arg.Any<string>(), Arg.Any<string>()))
            .Do(call =>
            {
                var src = call.ArgAt<string>(0);
                var dst = call.ArgAt<string>(1);
                recordedMoves.Add((src, dst));
                File.Move(src, dst, overwrite: true);
            });

        var outputZip = Path.Combine(_rootDir, "exports", "bundle.zip");
        var service = CreateService(atomicFileMover: atomicMover);

        var result = await service.CreateBundleAsync(
            new DiagnosticBundleRequest { TargetGame = TargetGame.SkyrimSE },
            outputZip,
            ct);

        File.Exists(outputZip).ShouldBeTrue();
        result.ArchiveFilePath.ShouldBe(Path.GetFullPath(outputZip));
        result.ArchiveSizeBytes.ShouldBeGreaterThan(0);
        result.ArchiveSizeBytes.ShouldBeLessThan(DiagnosticBundleService.TargetMaxArchiveBytes);
        result.ExceedsTargetSizeLimit.ShouldBeFalse();
        result.RedactPaths.ShouldBeTrue();

        recordedMoves.Count.ShouldBe(1);
        recordedMoves[0].Source.ShouldContain(".zip.tmp.");
        recordedMoves[0].Destination.ShouldBe(Path.GetFullPath(outputZip));
        File.Exists(recordedMoves[0].Source).ShouldBeFalse();

        using var archive = ZipFile.OpenRead(outputZip);
        var logNames = archive.Entries
            .Select(e => e.FullName)
            .Where(name => name.StartsWith("logs/", StringComparison.Ordinal))
            .ToArray();

        logNames.ShouldBe([
            "logs/autoqac-20260406.log",
            "logs/autoqac-20260405.log",
            "logs/autoqac-20260404.log",
            "logs/autoqac-20260403.log"
        ]);

        var activeEntryText = ReadZipEntryText(archive, "logs/autoqac-20260406.log");
        activeEntryText.ShouldContain("Dawnguard.esm");
        activeEntryText.ShouldContain(@"<LOCALAPPDATA>\AutoQACNative");
        activeEntryText.ShouldContain("<MACHINE>");
        activeEntryText.ShouldNotContain("Alice");
        activeEntryText.ShouldNotContain("TEST-BOX");
    }

    [Fact]
    public async Task CreateBundleAsync_BundlesConfigAndQuarantineFiles_RedactedOrRawAccordingToOptOut()
    {
        var ct = TestContext.Current.CancellationToken;
        var escapedLocalAppData = _redactionContext.LocalAppData!.Replace(@"\", @"\\");
        var settingsJson = $$"""
            {
              "schemaVersion": 1,
              "backupRootOverride": "{{escapedLocalAppData}}\\CustomBackups",
              "hostNote": "TEST-BOX"
            }
            """;
        var skipListJson = """
            {
              "schemaVersion": 1,
              "global": { "skip": [ { "pattern": "MyCustomMod.esp", "match": "Exact" } ] }
            }
            """;
        var corruptSettings = $"corrupt from {_redactionContext.UserProfile}\\settings.json on TEST-BOX";
        var corruptSkipList = $"corrupt from {_redactionContext.AppData}\\skiplist.json";

        await File.WriteAllTextAsync(_paths.SettingsFilePath, settingsJson, ct);
        await File.WriteAllTextAsync(_paths.SkipListFilePath, skipListJson, ct);
        await File.WriteAllTextAsync(Path.Combine(_paths.AppConfigRoot, "settings.json.corrupt.20260410_120000"), corruptSettings, ct);
        await File.WriteAllTextAsync(Path.Combine(_paths.AppConfigRoot, "skiplist.json.corrupt.20260411_120000"), corruptSkipList, ct);

        var service = CreateService();

        var redactedZip = Path.Combine(_rootDir, "exports", "redacted.zip");
        await service.CreateBundleAsync(
            new DiagnosticBundleRequest { TargetGame = TargetGame.SkyrimSE, RedactPaths = true },
            redactedZip,
            ct);

        using (var archive = ZipFile.OpenRead(redactedZip))
        {
            var bundledSettings = ReadZipEntryText(archive, "config/settings.json");
            using var parsedSettings = JsonDocument.Parse(bundledSettings);
            parsedSettings.RootElement.GetProperty("backupRootOverride").GetString().ShouldBe(@"<LOCALAPPDATA>\CustomBackups");
            parsedSettings.RootElement.GetProperty("hostNote").GetString().ShouldBe("<MACHINE>");

            var bundledSkipList = ReadZipEntryText(archive, "config/skiplist.json");
            bundledSkipList.ShouldContain("MyCustomMod.esp");

            var bundledCorruptSettings = ReadZipEntryText(archive, "config/settings.json.corrupt.20260410_120000");
            bundledCorruptSettings.ShouldBe(@"corrupt from <USERPROFILE>\settings.json on <MACHINE>");

            var bundledCorruptSkipList = ReadZipEntryText(archive, "config/skiplist.json.corrupt.20260411_120000");
            bundledCorruptSkipList.ShouldBe(@"corrupt from <APPDATA>\skiplist.json");
        }

        var unredactedZip = Path.Combine(_rootDir, "exports", "unredacted.zip");
        await service.CreateBundleAsync(
            new DiagnosticBundleRequest { TargetGame = TargetGame.SkyrimSE, RedactPaths = false },
            unredactedZip,
            ct);

        using (var archive = ZipFile.OpenRead(unredactedZip))
        {
            var rawSettings = ReadZipEntryText(archive, "config/settings.json");
            rawSettings.ShouldContain("Alice");
            rawSettings.ShouldContain("TEST-BOX");
        }
    }

    [Fact]
    public async Task CreateBundleAsync_GeneratesRedactedDiagnosticsJson_WithVersionsEnvironmentLootEngineOptionsAndBackupSummaries()
    {
        var ct = TestContext.Current.CancellationToken;
        var dataPath = Path.Combine(_redactionContext.UserProfile!, "Games", "SkyrimSE", "Data");
        var customUserlistPath = Path.Combine(_redactionContext.AppData!, "Vortex", "skyrimse", "userlist.yaml");
        Directory.CreateDirectory(Path.GetDirectoryName(customUserlistPath)!);
        await File.WriteAllTextAsync(customUserlistPath, "plugins: []\n", ct);

        // Build a real LootMetadataSnapshot using the bundled v0.29 snapshot + custom userlist.
        var lootAppPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = AppContext.BaseDirectory,
            CliConfigDir = _paths.AppConfigRoot,
            LocalAppDataDirectory = _redactionContext.LocalAppData,
            TempDirectory = _redactionContext.Temp
        });
        var descriptor = Substitute.For<ITargetGameDescriptor>();
        descriptor.Game.Returns(TargetGame.SkyrimSE);
        descriptor.HardBlockedMasters.Returns([PluginKey.Parse("Skyrim.esm")]);
        descriptor.BundledSkipListPlugins.Returns(Array.Empty<PluginKey>());
        descriptor.LootCoordinates.Returns(new LootGameCoordinates(
            RepositoryName: "skyrimse",
            MasterlistBranch: "v0.29",
            BundledRelativePath: @"assets\loot\v0.29\skyrimse\masterlist.yaml",
            LootAppDataFolderName: "Skyrim Special Edition"));
        var gameRegistry = Substitute.For<IGameRegistry>();
        gameRegistry.GetDescriptor(TargetGame.SkyrimSE).Returns(descriptor);
        gameRegistry.SupportedGames.Returns([TargetGame.SkyrimSE]);

        var skipListService = new AutoQACNative.Core.SkipList.SkipListService(lootAppPaths, gameRegistry);
        var httpClient = Substitute.For<ILootMasterlistHttpClient>();
        var externalPaths = Substitute.For<ILootExternalPathsProvider>();
        var lootService = new AutoQACNative.Core.Loot.LootMetadataService(
            lootAppPaths,
            gameRegistry,
            skipListService,
            new AutoQACNative.Core.Loot.LootYamlParser(),
            new AutoQACNative.Core.Loot.PluginCrc32Hasher(),
            httpClient,
            externalPaths);

        var lootSnapshot = await lootService.LoadAsync(
            TargetGame.SkyrimSE,
            new LootLoadOptions { CustomUserlistPath = customUserlistPath, EnableUserlist = true },
            ct);

        var env = new ResolvedGameEnvironment(
            Game: TargetGame.SkyrimSE,
            DetectedInstallations: Array.Empty<DetectedGameInstallation>(),
            SelectedInstallation: null,
            ActiveDataDirectory: dataPath,
            ActivePluginsTxtPath: Path.Combine(_redactionContext.LocalAppData!, "Skyrim Special Edition", "Plugins.txt"),
            IsManualDataOverride: false,
            RuntimeEnvironment: new RuntimeEnvironmentInfo(
                RuntimeEnvironmentKind.Mo2Usvfs,
                DisplayLabel: "MO2 USVFS",
                LoadedUsvfsModule: @"C:\Tools\MO2\usvfs_x64.dll"),
            IsUnsafeInstallLocation: false,
            UnsafeInstallLocationWarning: null);

        var runId = Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00");
        var createdUtc = new DateTimeOffset(2026, 4, 14, 9, 15, 0, TimeSpan.Zero);
        var restoredUtc = new DateTimeOffset(2026, 4, 14, 10, 0, 0, TimeSpan.Zero);
        var backupManifest = new BackupManifest
        {
            RunId = runId,
            CreatedAtUtc = createdUtc,
            TargetGame = TargetGame.SkyrimSE,
            DataPath = dataPath,
            Plugins =
            [
                new BackupPluginEntry
                {
                    PluginFileName = "Dawnguard.esm",
                    PreCleanCrc32 = 0x1234ABCDu,
                    PostCleanCrc32 = 0xDEADBEEFu,
                    PreCleanFileSize = 25_000_000,
                    PostCleanFileSize = 24_990_000,
                    ItmRemoved = 619,
                    UdrRepaired = 82,
                    RestoredAtUtc = restoredUtc
                }
            ]
        };

        var backupService = Substitute.For<IBackupService>();
        backupService.ResolveBackupRoot(Arg.Any<string?>()).Returns(_paths.BackupsDirectory);
        backupService.ListRunsAsync(
                TargetGame.SkyrimSE,
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(new BackupRunListResult(
                TargetGame.SkyrimSE,
                _paths.GetTargetGameBackupsDirectory(TargetGame.SkyrimSE),
                Runs:
                [
                    new BackupRunInfo(
                        RunDirectoryPath: Path.Combine(_paths.GetTargetGameBackupsDirectory(TargetGame.SkyrimSE), "2026-04-14_09-15-00_11223344"),
                        FolderName: "2026-04-14_09-15-00_11223344",
                        Manifest: backupManifest,
                        TotalSizeBytes: 25_000_000,
                        Plugins:
                        [
                            new BackupPluginStatus(
                                backupManifest.Plugins[0],
                                BackupFilePath: Path.Combine(_paths.GetTargetGameBackupsDirectory(TargetGame.SkyrimSE), "2026-04-14_09-15-00_11223344", "Dawnguard.esm"),
                                BackupFileExists: true)
                        ])
                ],
                TotalDiskUsageBytes: 25_000_000,
                Warnings: Array.Empty<BackupRunWarning>()));

        var engineOptions = new CleaningEngineOptions
        {
            MasterCacheSoftCeilingBytes = 512L * 1024 * 1024,
            MaxOpenMasterHandles = 12,
            PassSpillThresholdBytes = 128L * 1024 * 1024,
            DryRunTotalRamBudgetBytes = 2L * 1024 * 1024 * 1024
        };

        var service = CreateService(backupService: backupService);
        var outputZip = Path.Combine(_rootDir, "exports", "diagnostics-meta.zip");

        await service.CreateBundleAsync(
            new DiagnosticBundleRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                RedactPaths = true,
                AppVersion = "0.9.0-beta.1",
                AppCommit = "abcdef123456",
                GameEnvironment = env,
                LootSnapshot = lootSnapshot,
                EngineOptions = engineOptions
            },
            outputZip,
            ct);

        using var archive = ZipFile.OpenRead(outputZip);
        var diagnosticsText = ReadZipEntryText(archive, "diagnostics.json");

        // Must be indented, camelCase, valid JSON, and redacted
        diagnosticsText.ShouldContain("\n  ");
        diagnosticsText.ShouldNotContain("Alice");
        diagnosticsText.ShouldNotContain("TEST-BOX");

        using var doc = JsonDocument.Parse(diagnosticsText);
        var root = doc.RootElement;

        root.GetProperty("schemaVersion").GetInt32().ShouldBe(1);
        root.GetProperty("targetGame").GetString().ShouldBe("SkyrimSE");

        var app = root.GetProperty("application");
        app.GetProperty("version").GetString().ShouldBe("0.9.0-beta.1");
        app.GetProperty("commit").GetString().ShouldBe("abcdef123456");

        var runtime = root.GetProperty("runtime");
        runtime.GetProperty("osDescription").GetString().ShouldNotBeNullOrWhiteSpace();
        runtime.GetProperty("osArchitecture").GetString().ShouldNotBeNullOrWhiteSpace();
        runtime.GetProperty("dotnetVersion").GetString().ShouldNotBeNullOrWhiteSpace();
        runtime.GetProperty("mutagenVersion").GetString().ShouldNotBeNullOrWhiteSpace();

        var environment = root.GetProperty("environment");
        environment.GetProperty("kind").GetString().ShouldBe("Mo2Usvfs");
        environment.GetProperty("badge").GetString().ShouldBe("MO2 USVFS");
        environment.GetProperty("activeDataDirectory").GetString().ShouldBe(@"<USERPROFILE>\Games\SkyrimSE\Data");

        var loot = root.GetProperty("loot");
        loot.GetProperty("masterlist").GetProperty("kind").GetString().ShouldBe("BundledSnapshot");
        loot.GetProperty("masterlist").GetProperty("bundledCommitSha").GetString().ShouldNotBeNullOrWhiteSpace();
        loot.GetProperty("userlist").GetProperty("kind").GetString().ShouldBe("CustomOverride");
        loot.GetProperty("userlist").GetProperty("loaded").GetBoolean().ShouldBeTrue();
        loot.GetProperty("userlist").GetProperty("filePath").GetString().ShouldBe(@"<APPDATA>\Vortex\skyrimse\userlist.yaml");

        var limits = root.GetProperty("engineOptions");
        limits.GetProperty("masterCacheSoftCeilingBytes").GetInt64().ShouldBe(512L * 1024 * 1024);
        limits.GetProperty("maxOpenMasterHandles").GetInt32().ShouldBe(12);
        limits.GetProperty("passSpillThresholdBytes").GetInt64().ShouldBe(128L * 1024 * 1024);
        limits.GetProperty("dryRunTotalRamBudgetBytes").GetInt64().ShouldBe(2L * 1024 * 1024 * 1024);

        var backups = root.GetProperty("backups");
        backups.GetProperty("totalDiskUsageBytes").GetInt64().ShouldBe(25_000_000);
        var runs = backups.GetProperty("runs");
        runs.GetArrayLength().ShouldBe(1);

        var run0 = runs[0];
        run0.GetProperty("runId").GetGuid().ShouldBe(runId);
        run0.GetProperty("createdAtUtc").GetDateTimeOffset().ShouldBe(createdUtc);
        run0.GetProperty("targetGame").GetString().ShouldBe("SkyrimSE");
        run0.GetProperty("dataPath").GetString().ShouldBe(@"<USERPROFILE>\Games\SkyrimSE\Data");
        run0.GetProperty("pluginCount").GetInt32().ShouldBe(1);

        var plugin0 = run0.GetProperty("plugins")[0];
        plugin0.GetProperty("pluginFileName").GetString().ShouldBe("Dawnguard.esm");
        plugin0.GetProperty("preCleanCrc32").GetString().ShouldBe("0x1234ABCD");
        plugin0.GetProperty("postCleanCrc32").GetString().ShouldBe("0xDEADBEEF");
        plugin0.GetProperty("preCleanFileSize").GetInt64().ShouldBe(25_000_000);
        plugin0.GetProperty("postCleanFileSize").GetInt64().ShouldBe(24_990_000);
        plugin0.GetProperty("restoredAtUtc").GetDateTimeOffset().ShouldBe(restoredUtc);
    }

    [Fact]
    public async Task CreateBundleAsync_IncludesLatestCleaningReportWithFiveMiBCap_AndRedactsIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var escapedProfile = _redactionContext.UserProfile!.Replace(@"\", @"\\");
        var reportJson = $$"""
            {
              "schemaVersion": 1,
              "dataDirectory": "{{escapedProfile}}\\Games\\SkyrimSE\\Data",
              "plugin": "HearthFires.esm",
              "machine": "TEST-BOX"
            }
            """;

        var reportProvider = Substitute.For<IDiagnosticLatestReportProvider>();
        reportProvider.GetLatestReportJsonAsync(
                TargetGame.SkyrimSE,
                5 * 1024 * 1024,
                Arg.Any<CancellationToken>())
            .Returns(new DiagnosticLatestReportPayload(
                "2026-04-15_18-00-00_abcd1234.json",
                reportJson,
                RecordsTruncated: false));

        var service = CreateService(latestReportProvider: reportProvider);
        var outputZip = Path.Combine(_rootDir, "exports", "with-report.zip");

        var result = await service.CreateBundleAsync(
            new DiagnosticBundleRequest { TargetGame = TargetGame.SkyrimSE },
            outputZip,
            ct);

        await reportProvider.Received(1).GetLatestReportJsonAsync(
            TargetGame.SkyrimSE,
            5 * 1024 * 1024,
            Arg.Any<CancellationToken>());

        result.Entries.ShouldContain(e =>
            e.ArchivePath == "report/2026-04-15_18-00-00_abcd1234.json"
            && e.Kind == DiagnosticBundleEntryKind.LatestReport
            && e.IsRedacted);

        using var archive = ZipFile.OpenRead(outputZip);
        var bundledReport = ReadZipEntryText(archive, "report/2026-04-15_18-00-00_abcd1234.json");
        using var parsed = JsonDocument.Parse(bundledReport);
        parsed.RootElement.GetProperty("dataDirectory").GetString().ShouldBe(@"<USERPROFILE>\Games\SkyrimSE\Data");
        parsed.RootElement.GetProperty("plugin").GetString().ShouldBe("HearthFires.esm");
        parsed.RootElement.GetProperty("machine").GetString().ShouldBe("<MACHINE>");
    }

    [Fact]
    public async Task CreateBundleAsync_WhenLatestReportProviderThrows_FailsOpenWithWarning()
    {
        var ct = TestContext.Current.CancellationToken;
        var reportProvider = Substitute.For<IDiagnosticLatestReportProvider>();
        reportProvider.GetLatestReportJsonAsync(
                Arg.Any<TargetGame>(),
                Arg.Any<int>(),
                Arg.Any<CancellationToken>())
            .Returns<Task<DiagnosticLatestReportPayload?>>(_ => throw new IOException("Report disk fault"));

        var service = CreateService(latestReportProvider: reportProvider);
        var outputZip = Path.Combine(_rootDir, "exports", "report-error.zip");

        var result = await service.CreateBundleAsync(
            new DiagnosticBundleRequest { TargetGame = TargetGame.SkyrimSE },
            outputZip,
            ct);

        File.Exists(outputZip).ShouldBeTrue();
        result.Warnings.ShouldContain(w => w.Contains("Report disk fault", StringComparison.Ordinal));
        result.Entries.ShouldNotContain(e => e.Kind == DiagnosticBundleEntryKind.LatestReport);
    }

    [Fact]
    public async Task StrictExclusions_NeverBundlePluginBinariesStringTablesOrBackupFiles()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_paths.LogsDirectory);
        Directory.CreateDirectory(_paths.AppConfigRoot);

        // Place valid files alongside forbidden Plugin binaries and string tables in LogsDirectory and AppConfigRoot.
        await File.WriteAllTextAsync(Path.Combine(_paths.LogsDirectory, "autoqac-valid.log"), "ok", ct);
        await File.WriteAllBytesAsync(Path.Combine(_paths.LogsDirectory, "Skyrim.esm"), [0x54, 0x45, 0x53, 0x34], ct);
        await File.WriteAllBytesAsync(Path.Combine(_paths.LogsDirectory, "MyMod.ESP"), [0x54, 0x45, 0x53, 0x34], ct);
        await File.WriteAllBytesAsync(Path.Combine(_paths.LogsDirectory, "Light.esl"), [0x54, 0x45, 0x53, 0x34], ct);
        await File.WriteAllBytesAsync(Path.Combine(_paths.LogsDirectory, "Skyrim_English.STRINGS"), [1, 2, 3], ct);
        await File.WriteAllBytesAsync(Path.Combine(_paths.LogsDirectory, "Skyrim_English.DLSTRINGS"), [1, 2, 3], ct);
        await File.WriteAllBytesAsync(Path.Combine(_paths.LogsDirectory, "Skyrim_English.ILSTRINGS"), [1, 2, 3], ct);

        await File.WriteAllTextAsync(_paths.SettingsFilePath, """{"schemaVersion":1}""", ct);
        await File.WriteAllBytesAsync(Path.Combine(_paths.AppConfigRoot, "settings.json.corrupt.esp"), [0x54, 0x45, 0x53, 0x34], ct);
        await File.WriteAllBytesAsync(Path.Combine(_paths.AppConfigRoot, "skiplist.json.corrupt.ESM"), [0x54, 0x45, 0x53, 0x34], ct);
        await File.WriteAllBytesAsync(Path.Combine(_paths.AppConfigRoot, "settings.json.corrupt.esl"), [0x54, 0x45, 0x53, 0x34], ct);
        await File.WriteAllBytesAsync(Path.Combine(_paths.AppConfigRoot, "settings.json.corrupt.STRINGS"), [1, 2, 3], ct);
        await File.WriteAllBytesAsync(Path.Combine(_paths.AppConfigRoot, "settings.json.corrupt.dlstrings"), [1, 2, 3], ct);
        await File.WriteAllBytesAsync(Path.Combine(_paths.AppConfigRoot, "skiplist.json.corrupt.ILSTRINGS"), [1, 2, 3], ct);

        // Create real files inside BackupsDirectory (both plugin binaries and log/json files).
        var backupRunDir = Path.Combine(_paths.GetTargetGameBackupsDirectory(TargetGame.SkyrimSE), "2026-04-15_10-00-00_deadbeef");
        Directory.CreateDirectory(backupRunDir);
        await File.WriteAllBytesAsync(Path.Combine(backupRunDir, "Dawnguard.esm"), [0x54, 0x45, 0x53, 0x34], ct);
        await File.WriteAllTextAsync(Path.Combine(backupRunDir, "manifest.json"), """{"schemaVersion":1}""", ct);
        await File.WriteAllTextAsync(Path.Combine(backupRunDir, "backup.log"), "backup log", ct);

        // Also test a rogue report filename with a Plugin extension: must be sanitized away from .esm.
        var reportProvider = Substitute.For<IDiagnosticLatestReportProvider>();
        reportProvider.GetLatestReportJsonAsync(
                TargetGame.SkyrimSE,
                DiagnosticBundleService.MaxLatestReportUncompressedBytes,
                Arg.Any<CancellationToken>())
            .Returns(new DiagnosticLatestReportPayload("Dawnguard.esm", """{"schemaVersion":1}""", false));

        var service = CreateService(latestReportProvider: reportProvider);
        var request = new DiagnosticBundleRequest { TargetGame = TargetGame.SkyrimSE };

        var preview = await service.PreviewBundleAsync(request, ct);
        AssertNoForbiddenEntries(preview.Entries.Select(e => e.ArchivePath));

        var outputZip = Path.Combine(_rootDir, "exports", "excluded-check.zip");
        var result = await service.CreateBundleAsync(request, outputZip, ct);
        AssertNoForbiddenEntries(result.Entries.Select(e => e.ArchivePath));

        using var archive = ZipFile.OpenRead(outputZip);
        var actualEntries = archive.Entries.Select(e => e.FullName).ToArray();
        AssertNoForbiddenEntries(actualEntries);

        actualEntries.ShouldContain("diagnostics.json");
        actualEntries.ShouldContain("logs/autoqac-valid.log");
        actualEntries.ShouldContain("config/settings.json");
        actualEntries.ShouldContain("report/latest-report.json");
        actualEntries.ShouldNotContain(e => e.Contains("backup", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task StrictExclusions_CentralizedFilterRejectsFilesUnderDefaultOrCustomBackupRoot()
    {
        var ct = TestContext.Current.CancellationToken;
        var customBackupRoot = Path.Combine(_rootDir, "CustomBackups");
        Directory.CreateDirectory(customBackupRoot);

        // Configure an AppPaths whose LogsDirectory overlaps with customBackupRoot to prove the centralized filter blocks it.
        var customPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = _paths.AppBaseDirectory,
            CliConfigDir = customBackupRoot,
            LocalAppDataDirectory = _redactionContext.LocalAppData,
            TempDirectory = _redactionContext.Temp
        });
        Directory.CreateDirectory(customPaths.LogsDirectory);
        await File.WriteAllTextAsync(Path.Combine(customPaths.LogsDirectory, "inside-backup-root.log"), "secret", ct);
        await File.WriteAllTextAsync(customPaths.SettingsFilePath, """{"schemaVersion":1}""", ct);

        var settingsService = Substitute.For<ISettingsService>();
        settingsService.Current.Returns(AppSettings.Default with { BackupRootOverride = customBackupRoot });

        var service = new DiagnosticBundleService(
            customPaths,
            _redactor,
            settingsService: settingsService,
            timeProvider: _timeProvider);

        var outputZip = Path.Combine(_rootDir, "exports", "backup-root-exclusion.zip");
        var result = await service.CreateBundleAsync(
            new DiagnosticBundleRequest { TargetGame = TargetGame.SkyrimSE },
            outputZip,
            ct);

        result.Entries.ShouldNotContain(e => e.ArchivePath.Contains("inside-backup-root.log", StringComparison.OrdinalIgnoreCase));
        result.Entries.ShouldNotContain(e => e.ArchivePath.Contains("settings.json", StringComparison.OrdinalIgnoreCase));
        result.Entries.Select(e => e.ArchivePath).ShouldBe(["diagnostics.json"]);
    }

    [Fact]
    public async Task CreateBundleAsync_ResolvesCollaboratorsFromServicesWhenNotSpecifiedInRequest()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = AppSettings.Default with
        {
            MasterCacheSoftCeilingBytes = 256L * 1024 * 1024,
            MaxOpenMasterHandles = 8
        };
        var settingsService = Substitute.For<ISettingsService>();
        settingsService.Current.Returns(settings);

        var discoveryService = Substitute.For<IGameDiscoveryService>();
        discoveryService.ResolveEnvironment(TargetGame.Fallout4, Arg.Any<TargetGameSettings?>())
            .Returns(new ResolvedGameEnvironment(
                Game: TargetGame.Fallout4,
                DetectedInstallations: Array.Empty<DetectedGameInstallation>(),
                SelectedInstallation: null,
                ActiveDataDirectory: Path.Combine(_redactionContext.UserProfile!, "Games", "Fallout4", "Data"),
                ActivePluginsTxtPath: null,
                IsManualDataOverride: true,
                RuntimeEnvironment: new RuntimeEnvironmentInfo(
                    RuntimeEnvironmentKind.ManualOverride,
                    DisplayLabel: "Manual Override"),
                IsUnsafeInstallLocation: false,
                UnsafeInstallLocationWarning: null));

        var service = CreateService(
            settingsService: settingsService,
            gameDiscoveryService: discoveryService);

        var outputZip = Path.Combine(_rootDir, "exports", "auto-resolved.zip");
        await service.CreateBundleAsync(
            new DiagnosticBundleRequest { TargetGame = TargetGame.Fallout4 },
            outputZip,
            ct);

        using var archive = ZipFile.OpenRead(outputZip);
        using var doc = JsonDocument.Parse(ReadZipEntryText(archive, "diagnostics.json"));
        var root = doc.RootElement;

        root.GetProperty("targetGame").GetString().ShouldBe("Fallout4");
        root.GetProperty("environment").GetProperty("badge").GetString().ShouldBe("Manual Override");
        root.GetProperty("environment").GetProperty("activeDataDirectory").GetString().ShouldBe(@"<USERPROFILE>\Games\Fallout4\Data");
        root.GetProperty("engineOptions").GetProperty("masterCacheSoftCeilingBytes").GetInt64().ShouldBe(256L * 1024 * 1024);
        root.GetProperty("engineOptions").GetProperty("maxOpenMasterHandles").GetInt32().ShouldBe(8);
    }

    [Fact]
    public async Task CreateBundleAsync_WhenAtomicMoveFails_CleansUpTemporaryArchive()
    {
        var ct = TestContext.Current.CancellationToken;
        var exportsDir = Path.Combine(_rootDir, "exports-fail");
        var outputZip = Path.Combine(exportsDir, "bundle.zip");

        var atomicMover = Substitute.For<IAtomicFileMover>();
        atomicMover
            .When(m => m.MoveOverwrite(Arg.Any<string>(), Arg.Any<string>()))
            .Do(_ => throw new IOException("Simulated atomic move failure"));

        var service = CreateService(atomicFileMover: atomicMover);

        await Should.ThrowAsync<IOException>(() => service.CreateBundleAsync(
            new DiagnosticBundleRequest { TargetGame = TargetGame.SkyrimSE },
            outputZip,
            ct));

        File.Exists(outputZip).ShouldBeFalse();
        Directory.GetFiles(exportsDir, "*.tmp*").ShouldBeEmpty();
    }

    [Fact]
    public async Task CreateBundleAsync_WithFiveMiBReportPayload_StaysComfortablyUnderTenMiBArchiveLimit()
    {
        var ct = TestContext.Current.CancellationToken;
        var repeatedLine = """  { "formId": "00012345", "signature": "REFR", "action": "RemovedItm" },""" + "\n";
        var sb = new StringBuilder(5 * 1024 * 1024);
        sb.AppendLine("{ \"schemaVersion\": 1, \"records\": [");
        while (sb.Length + repeatedLine.Length + 128 < DiagnosticBundleService.MaxLatestReportUncompressedBytes)
        {
            sb.Append(repeatedLine);
        }

        sb.AppendLine("""  { "formId": "00012346", "signature": "REFR", "action": "RemovedItm" }""");
        sb.AppendLine("] }");

        var reportProvider = Substitute.For<IDiagnosticLatestReportProvider>();
        reportProvider.GetLatestReportJsonAsync(
                TargetGame.SkyrimSE,
                DiagnosticBundleService.MaxLatestReportUncompressedBytes,
                Arg.Any<CancellationToken>())
            .Returns(new DiagnosticLatestReportPayload("large-report.json", sb.ToString(), RecordsTruncated: true));

        var service = CreateService(latestReportProvider: reportProvider);
        var outputZip = Path.Combine(_rootDir, "exports", "five-mib-report.zip");

        var result = await service.CreateBundleAsync(
            new DiagnosticBundleRequest { TargetGame = TargetGame.SkyrimSE },
            outputZip,
            ct);

        result.TotalUncompressedBytes.ShouldBeGreaterThan(4 * 1024 * 1024);
        result.ArchiveSizeBytes.ShouldBeLessThan(DiagnosticBundleService.TargetMaxArchiveBytes);
        result.ExceedsTargetSizeLimit.ShouldBeFalse();
        result.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task CreateBundleAsync_WithDefaultAndPartialSettings_ReportsEffectiveMergedEngineOptionsNeverNull()
    {
        var ct = TestContext.Current.CancellationToken;

        // 1. Default settings (all nullable overrides null) -> must emit effective runtime defaults, never null.
        var defaultSettingsService = Substitute.For<ISettingsService>();
        defaultSettingsService.Current.Returns(AppSettings.Default);
        var defaultService = CreateService(settingsService: defaultSettingsService);
        var defaultZip = Path.Combine(_rootDir, "exports", "default-engine-options.zip");

        await defaultService.CreateBundleAsync(
            new DiagnosticBundleRequest { TargetGame = TargetGame.SkyrimSE },
            defaultZip,
            ct);

        using (var archive = ZipFile.OpenRead(defaultZip))
        using (var doc = JsonDocument.Parse(ReadZipEntryText(archive, "diagnostics.json")))
        {
            var opts = doc.RootElement.GetProperty("engineOptions");
            var softCeiling = opts.GetProperty("masterCacheSoftCeilingBytes").GetInt64();
            softCeiling.ShouldBeGreaterThanOrEqualTo(MasterCachePolicyDefaults.MinSoftMemoryCeilingBytes);
            softCeiling.ShouldBeLessThanOrEqualTo(MasterCachePolicyDefaults.MaxSoftMemoryCeilingBytes);
            opts.GetProperty("maxOpenMasterHandles").GetInt32().ShouldBe(MasterCachePolicyDefaults.DefaultMaxOpenMasterHandles);
            opts.GetProperty("passSpillThresholdBytes").GetInt64().ShouldBe(RunSpillBufferManager.DefaultPassSpillThresholdBytes);
            opts.GetProperty("dryRunTotalRamBudgetBytes").GetInt64().ShouldBe(RunSpillBufferManager.DefaultDryRunTotalRamBudgetBytes);
        }

        // 2. Partial AppSettings override + DI defaultEngineOptions + partial Request override -> per-field merge!
        var partialSettingsService = Substitute.For<ISettingsService>();
        partialSettingsService.Current.Returns(AppSettings.Default with { MaxOpenMasterHandles = 24 });

        var diDefaults = new CleaningEngineOptions
        {
            PassSpillThresholdBytes = 96L * 1024 * 1024,
            MaxOpenMasterHandles = 16 // Overridden by AppSettings (24)
        };

        var mergedService = CreateService(
            settingsService: partialSettingsService,
            defaultEngineOptions: diDefaults);
        var mergedZip = Path.Combine(_rootDir, "exports", "merged-engine-options.zip");

        await mergedService.CreateBundleAsync(
            new DiagnosticBundleRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                EngineOptions = new CleaningEngineOptions { DryRunTotalRamBudgetBytes = 512L * 1024 * 1024 }
            },
            mergedZip,
            ct);

        using (var archive = ZipFile.OpenRead(mergedZip))
        using (var doc = JsonDocument.Parse(ReadZipEntryText(archive, "diagnostics.json")))
        {
            var opts = doc.RootElement.GetProperty("engineOptions");
            opts.GetProperty("masterCacheSoftCeilingBytes").GetInt64()
                .ShouldBeGreaterThanOrEqualTo(MasterCachePolicyDefaults.MinSoftMemoryCeilingBytes);
            opts.GetProperty("maxOpenMasterHandles").GetInt32().ShouldBe(24);
            opts.GetProperty("passSpillThresholdBytes").GetInt64().ShouldBe(96L * 1024 * 1024);
            opts.GetProperty("dryRunTotalRamBudgetBytes").GetInt64().ShouldBe(512L * 1024 * 1024);
        }
    }

    [Fact]
    public async Task CreateBundleAsync_WhenPrivacyRedactionExpandsLatestReportPast5MiB_ReTruncatesTo5MiB()
    {
        var ct = TestContext.Current.CancellationToken;
        var jsonFormatter = new JsonReportFormatter();

        // Short MachineName ("PC", 2 bytes) expands to "<MACHINE>" (9 bytes) on every finding,
        // pushing a ~4.8 MiB pre-redaction report over the 5 MiB cap!
        var expandingRedactor = new PrivacyRedactor(new PrivacyRedactionContext
        {
            UserProfile = @"C:\Users\Alice",
            LocalAppData = @"C:\Users\Alice\AppData\Local",
            AppData = @"C:\Users\Alice\AppData\Roaming",
            Temp = @"C:\Users\Alice\AppData\Local\Temp",
            UserName = "Alice",
            MachineName = "PC"
        });

        const int totalFindings = 13_500;
        var findings = new List<CleaningFinding>(totalFindings);
        var master = PluginKey.Parse("Skyrim.esm");
        for (var i = 0; i < totalFindings; i++)
        {
            findings.Add(new CleaningFinding(
                CleaningFindingCategory.Itm,
                PassNumber: 1,
                Record: new RecordIdentity(master, 0x00010000u + (uint)i, "WEAP", $"Wep_{i:D5}"),
                Action: CleaningFindingAction.Removed,
                Detail: $"Host PC PC PC PC PC PC PC PC PC PC record {i:D5}"));
        }

        var report = new CleaningRunReport
        {
            RunId = Guid.Parse("77889900-1122-3344-5566-aabbccddeeff"),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Users\Alice\Games\Skyrim\Data",
            StartedAtUtc = new DateTimeOffset(2026, 12, 2, 11, 55, 0, TimeSpan.Zero),
            CompletedAtUtc = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero),
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("ExpandTest.esp"),
                    Status = CleaningStatus.Cleaned,
                    ItmCount = totalFindings,
                    PassesExecuted = 1,
                    Findings = findings
                }
            ]
        };

        var formattedBeforeRedaction = jsonFormatter.Format(report, JsonReportFormatOptions.DiagnosticBundle);
        formattedBeforeRedaction.UncompressedByteCount.ShouldBeLessThanOrEqualTo(DiagnosticBundleService.MaxLatestReportUncompressedBytes);
        formattedBeforeRedaction.RecordsTruncated.ShouldBeFalse();

        // Confirm redaction alone WOULD exceed 5 MiB.
        var expandedBytes = Encoding.UTF8.GetByteCount(expandingRedactor.Redact(formattedBeforeRedaction.Json, redactPaths: true));
        expandedBytes.ShouldBeGreaterThan(DiagnosticBundleService.MaxLatestReportUncompressedBytes);

        var reportProvider = Substitute.For<IDiagnosticLatestReportProvider>();
        reportProvider.GetLatestReportJsonAsync(
                TargetGame.SkyrimSE,
                DiagnosticBundleService.MaxLatestReportUncompressedBytes,
                Arg.Any<CancellationToken>())
            .Returns(new DiagnosticLatestReportPayload(
                "2026-12-02_12-00-00_77889900.json",
                formattedBeforeRedaction.Json,
                RecordsTruncated: false));

        var service = new DiagnosticBundleService(
            _paths,
            expandingRedactor,
            latestReportProvider: reportProvider,
            timeProvider: _timeProvider,
            jsonReportFormatter: jsonFormatter);

        var request = new DiagnosticBundleRequest { TargetGame = TargetGame.SkyrimSE, RedactPaths = true };

        var preview = await service.PreviewBundleAsync(request, ct);
        preview.LatestReportIncluded.ShouldBeTrue();
        preview.LatestReportTruncated.ShouldBeTrue();
        var previewEntry = preview.Entries.Single(e => e.Kind == DiagnosticBundleEntryKind.LatestReport);
        previewEntry.EstimatedBytes.ShouldNotBeNull();
        previewEntry.EstimatedBytes.Value.ShouldBeLessThanOrEqualTo(DiagnosticBundleService.MaxLatestReportUncompressedBytes);

        var outputZip = Path.Combine(_rootDir, "exports", "post-redaction-cap.zip");
        var result = await service.CreateBundleAsync(request, outputZip, ct);

        var reportSummary = result.Entries.Single(e => e.Kind == DiagnosticBundleEntryKind.LatestReport);
        reportSummary.UncompressedBytes.ShouldBeLessThanOrEqualTo(DiagnosticBundleService.MaxLatestReportUncompressedBytes);

        using var archive = ZipFile.OpenRead(outputZip);
        var bundledReportText = ReadZipEntryText(archive, reportSummary.ArchivePath);
        Encoding.UTF8.GetByteCount(bundledReportText).ShouldBeLessThanOrEqualTo(DiagnosticBundleService.MaxLatestReportUncompressedBytes);
        bundledReportText.ShouldContain("<MACHINE>");
        bundledReportText.ShouldContain("<USERPROFILE>");
        bundledReportText.ShouldNotContain("Alice");

        var deserialized = jsonFormatter.Deserialize(bundledReportText);
        deserialized.RecordsTruncated.ShouldBeTrue();
        deserialized.TotalRecordCount.ShouldBe(totalFindings);
        deserialized.IncludedRecordCount.ShouldBeLessThan(totalFindings);
        deserialized.IncludedRecordCount.ShouldBeGreaterThan(0);

        using var diagDoc = JsonDocument.Parse(ReadZipEntryText(archive, "diagnostics.json"));
        diagDoc.RootElement.GetProperty("latestReport").GetProperty("recordsTruncated").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task CreateBundleAsync_PassesNullActiveDataDirectoryToBackupService_AvoidingDataBinaryHashing()
    {
        var ct = TestContext.Current.CancellationToken;
        var backupService = Substitute.For<IBackupService>();
        backupService.ResolveBackupRoot(Arg.Any<string?>()).Returns(_paths.BackupsDirectory);
        backupService.ListRunsAsync(
                TargetGame.SkyrimSE,
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(new BackupRunListResult(
                TargetGame.SkyrimSE,
                _paths.GetTargetGameBackupsDirectory(TargetGame.SkyrimSE),
                Runs: Array.Empty<BackupRunInfo>(),
                TotalDiskUsageBytes: 0,
                Warnings: Array.Empty<BackupRunWarning>()));

        var env = new ResolvedGameEnvironment(
            Game: TargetGame.SkyrimSE,
            DetectedInstallations: Array.Empty<DetectedGameInstallation>(),
            SelectedInstallation: null,
            ActiveDataDirectory: @"C:\Users\Alice\Games\SkyrimSE\Data",
            ActivePluginsTxtPath: null,
            IsManualDataOverride: false,
            RuntimeEnvironment: new RuntimeEnvironmentInfo(
                RuntimeEnvironmentKind.Mo2Usvfs,
                DisplayLabel: "MO2 USVFS",
                LoadedUsvfsModule: null,
                VortexDeploymentMarkerPath: null),
            IsUnsafeInstallLocation: false,
            UnsafeInstallLocationWarning: null);

        var service = CreateService(backupService: backupService);
        var outputZip = Path.Combine(_rootDir, "exports", "backup-null-datadir.zip");

        await service.CreateBundleAsync(
            new DiagnosticBundleRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                GameEnvironment = env
            },
            outputZip,
            ct);

        await backupService.Received(1).ListRunsAsync(
            TargetGame.SkyrimSE,
            activeDataDirectory: null,
            Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
    }

    private static void AssertNoForbiddenEntries(IEnumerable<string> archivePaths)
    {
        string[] forbiddenExtensions = [".esm", ".esp", ".esl", ".strings", ".dlstrings", ".ilstrings"];
        foreach (var path in archivePaths)
        {
            foreach (var ext in forbiddenExtensions)
            {
                path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)
                    .ShouldBeFalse($"Archive entry '{path}' must never be bundled (forbidden extension '{ext}').");
            }

            path.StartsWith("backups/", StringComparison.OrdinalIgnoreCase)
                .ShouldBeFalse($"Archive entry '{path}' must never come from backups/.");
        }
    }

    private static string ReadZipEntryText(ZipArchive archive, string entryName)
    {
        var entry = archive.GetEntry(entryName);
        entry.ShouldNotBeNull($"Expected archive entry '{entryName}' to exist.");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private DiagnosticBundleService CreateService(
        ISettingsService? settingsService = null,
        IGameDiscoveryService? gameDiscoveryService = null,
        ILootMetadataService? lootMetadataService = null,
        IBackupService? backupService = null,
        IDiagnosticLatestReportProvider? latestReportProvider = null,
        CleaningEngineOptions? defaultEngineOptions = null,
        IAtomicFileMover? atomicFileMover = null)
        => new(
            _paths,
            _redactor,
            settingsService,
            gameDiscoveryService,
            lootMetadataService,
            backupService,
            latestReportProvider,
            defaultEngineOptions,
            atomicFileMover,
            _timeProvider);

    private sealed class TestTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
