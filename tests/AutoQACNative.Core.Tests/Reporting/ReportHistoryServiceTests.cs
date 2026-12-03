using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Loot;
using AutoQACNative.Core.Reporting;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Storage;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Reporting;

public sealed class ReportHistoryServiceTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly string _dataDir;
    private readonly IAppPaths _appPaths;
    private readonly JsonReportFormatter _jsonFormatter = new();
    private readonly PluginCrc32Hasher _crc32Hasher = new();
    private readonly BackupService _backupService;

    public ReportHistoryServiceTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"ReportHistory_{Guid.NewGuid():N}");
        var appDir = Path.Combine(_sandboxRoot, "app");
        _dataDir = Path.Combine(_sandboxRoot, "Skyrim", "Data");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(_dataDir);

        _appPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = Path.Combine(_sandboxRoot, "config"),
            LocalAppDataDirectory = Path.Combine(_sandboxRoot, "localappdata"),
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });

        _backupService = new BackupService(_appPaths, _crc32Hasher);
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    private ReportHistoryService CreateService(ILogger<ReportHistoryService>? logger = null)
        => new(_appPaths, _jsonFormatter, _backupService, logger);

    [Fact]
    public async Task PersistListAndGetLatest_PersistsCompletedAndCancelledRunsAtomicallyWithCanonicalFilename()
    {
        var service = CreateService();
        var ct = TestContext.Current.CancellationToken;

        var run1Id = Guid.Parse("a1b2c3d4-1111-2222-3333-444455556666");
        var run2Id = Guid.Parse("e5f6a7b8-1111-2222-3333-444455556666");
        var falloutId = Guid.Parse("99887766-1111-2222-3333-444455556666");

        var completedReport = CreateReport(
            run1Id,
            TargetGame.SkyrimSE,
            completedAtUtc: new DateTimeOffset(2026, 12, 2, 14, 30, 45, TimeSpan.Zero),
            wasCancelled: false);

        var cancelledReport = CreateReport(
            run2Id,
            TargetGame.SkyrimSE,
            completedAtUtc: new DateTimeOffset(2026, 12, 2, 15, 0, 10, TimeSpan.Zero),
            wasCancelled: true);

        var falloutReport = CreateReport(
            falloutId,
            TargetGame.Fallout4,
            completedAtUtc: new DateTimeOffset(2026, 12, 2, 16, 0, 0, TimeSpan.Zero),
            wasCancelled: false);

        var firstPersist = await service.PersistReportAsync(
            completedReport,
            new ReportHistoryPersistOptions
            {
                AppVersion = "1.0.0",
                EnvironmentBadge = "Native"
            },
            ct);

        firstPersist.PrunedReportCount.ShouldBe(0);
        firstPersist.PersistedReport.FileName.ShouldBe("2026-12-02_14-30-45_a1b2c3d4.json");
        firstPersist.PersistedReport.FilePath.ShouldBe(
            Path.Combine(_appPaths.GetTargetGameReportsDirectory(TargetGame.SkyrimSE), "2026-12-02_14-30-45_a1b2c3d4.json"));
        File.Exists(firstPersist.PersistedReport.FilePath).ShouldBeTrue();
        firstPersist.PersistedReport.AppVersion.ShouldBe("1.0.0");

        var secondPersist = await service.PersistReportAsync(cancelledReport, cancellationToken: ct);
        secondPersist.PersistedReport.FileName.ShouldBe("2026-12-02_15-00-10_e5f6a7b8.json");
        secondPersist.PersistedReport.Report.WasCancelled.ShouldBeTrue();

        await service.PersistReportAsync(falloutReport, cancellationToken: ct);

        // Verify SkyrimSE listing is newest-first and isolated from Fallout4.
        var skyrimList = await service.ListReportsAsync(TargetGame.SkyrimSE, ct);
        skyrimList.Warnings.ShouldBeEmpty();
        skyrimList.Reports.Count.ShouldBe(2);
        skyrimList.Reports[0].Report.RunId.ShouldBe(run2Id);
        skyrimList.Reports[1].Report.RunId.ShouldBe(run1Id);

        var latestSkyrim = await service.GetLatestReportAsync(TargetGame.SkyrimSE, ct);
        latestSkyrim.ShouldNotBeNull();
        latestSkyrim.Report.RunId.ShouldBe(run2Id);
        latestSkyrim.FilePath.ShouldBe(secondPersist.PersistedReport.FilePath);

        var loadedByPath = await service.LoadReportAsync(firstPersist.PersistedReport.FilePath, ct);
        loadedByPath.ShouldNotBeNull();
        loadedByPath.Report.RunId.ShouldBe(run1Id);

        var falloutList = await service.ListReportsAsync(TargetGame.Fallout4, ct);
        falloutList.Reports.Count.ShouldBe(1);
        falloutList.Reports[0].Report.RunId.ShouldBe(falloutId);
    }

    [Fact]
    public async Task PersistReportAsync_RetainsNewest10PerTargetGame_PrunesOldestFirstAndPreservesBackupsAndUnrelatedFiles()
    {
        var service = CreateService();
        var ct = TestContext.Current.CancellationToken;
        var skyrimReportsDir = _appPaths.GetTargetGameReportsDirectory(TargetGame.SkyrimSE);
        Directory.CreateDirectory(skyrimReportsDir);

        // Create an unrelated file and subfolder in reports dir + a Backup file to verify neither is touched.
        var unrelatedNotePath = Path.Combine(skyrimReportsDir, "readme.txt");
        await File.WriteAllTextAsync(unrelatedNotePath, "keep me", ct);
        var unrelatedSubdir = Path.Combine(skyrimReportsDir, "custom-folder");
        Directory.CreateDirectory(unrelatedSubdir);

        var backupDir = _appPaths.GetTargetGameBackupsDirectory(TargetGame.SkyrimSE);
        Directory.CreateDirectory(backupDir);
        var backupSentinelPath = Path.Combine(backupDir, "sentinel.esm");
        await File.WriteAllBytesAsync(backupSentinelPath, [1, 2, 3, 4], ct);

        var runIds = new List<Guid>(13);
        var baseTime = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var totalPruned = 0;

        for (var i = 0; i < 13; i++)
        {
            var id = Guid.Parse($"{i + 1:x8}-1111-2222-3333-444455556666");
            runIds.Add(id);
            var result = await service.PersistReportAsync(
                CreateReport(id, TargetGame.SkyrimSE, baseTime.AddMinutes(i)),
                cancellationToken: ct);
            totalPruned += result.PrunedReportCount;
        }

        totalPruned.ShouldBe(3);

        var listed = await service.ListReportsAsync(TargetGame.SkyrimSE, ct);
        listed.Warnings.ShouldBeEmpty();
        listed.Reports.Count.ShouldBe(10);

        // Retained must be the newest 10 (indices 12 down to 3); oldest 3 (indices 0, 1, 2) must be pruned.
        listed.Reports.Select(static r => r.Report.RunId).ShouldBe(runIds.Skip(3).Reverse());

        File.Exists(unrelatedNotePath).ShouldBeTrue();
        Directory.Exists(unrelatedSubdir).ShouldBeTrue();
        File.Exists(backupSentinelPath).ShouldBeTrue();
    }

    [Fact]
    public async Task ListAndGetLatest_CorruptAndUnreadableReportFiles_FailOpenLogsWarningAndSkips()
    {
        var logger = new CapturingLogger<ReportHistoryService>();
        var service = CreateService(logger);
        var ct = TestContext.Current.CancellationToken;

        var validId = Guid.Parse("11223344-1111-2222-3333-444455556666");
        await service.PersistReportAsync(
            CreateReport(validId, TargetGame.SkyrimSE, new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero)),
            cancellationToken: ct);

        var reportsDir = _appPaths.GetTargetGameReportsDirectory(TargetGame.SkyrimSE);
        var malformedPath = Path.Combine(reportsDir, "2026-12-02_12-00-00_deadbeef.json");
        await File.WriteAllTextAsync(malformedPath, "{ not valid json !!!", ct);

        var wrongVersionPath = Path.Combine(reportsDir, "2026-12-02_13-00-00_cafebabe.json");
        await File.WriteAllTextAsync(wrongVersionPath, "{\"schemaVersion\":99,\"plugins\":[]}", ct);

        var lockedPath = Path.Combine(reportsDir, "2026-12-02_14-00-00_feedface.json");
        await File.WriteAllTextAsync(lockedPath, "{}", ct);

        await using var exclusiveLock = new FileStream(
            lockedPath,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None);

        var listed = await service.ListReportsAsync(TargetGame.SkyrimSE, ct);

        listed.Reports.Count.ShouldBe(1);
        listed.Reports[0].Report.RunId.ShouldBe(validId);
        listed.Warnings.Count.ShouldBe(3);
        listed.Warnings.Select(static w => w.FileName).ShouldBe(
            [
                "2026-12-02_12-00-00_deadbeef.json",
                "2026-12-02_13-00-00_cafebabe.json",
                "2026-12-02_14-00-00_feedface.json"
            ],
            ignoreOrder: true);
        logger.WarningCount.ShouldBeGreaterThanOrEqualTo(3);

        var latest = await service.GetLatestReportAsync(TargetGame.SkyrimSE, ct);
        latest.ShouldNotBeNull();
        latest.Report.RunId.ShouldBe(validId);

        var loadedCorrupt = await service.LoadReportAsync(malformedPath, ct);
        loadedCorrupt.ShouldBeNull();
    }

    [Fact]
    public async Task ClearHistoryAsync_DeletesOnlyTargetGameReportJsonFiles_NeverTouchesBackupsUnrelatedFilesOrOtherGames()
    {
        var service = CreateService();
        var ct = TestContext.Current.CancellationToken;

        var skyrimId = Guid.Parse("aaaa1111-1111-2222-3333-444455556666");
        var falloutId = Guid.Parse("bbbb2222-1111-2222-3333-444455556666");

        await service.PersistReportAsync(
            CreateReport(skyrimId, TargetGame.SkyrimSE, new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero)),
            cancellationToken: ct);
        await service.PersistReportAsync(
            CreateReport(falloutId, TargetGame.Fallout4, new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero)),
            cancellationToken: ct);

        var skyrimReportsDir = _appPaths.GetTargetGameReportsDirectory(TargetGame.SkyrimSE);
        var corruptJsonPath = Path.Combine(skyrimReportsDir, "corrupt.json");
        await File.WriteAllTextAsync(corruptJsonPath, "{broken", ct);
        var nonJsonPath = Path.Combine(skyrimReportsDir, "notes.txt");
        await File.WriteAllTextAsync(nonJsonPath, "do not delete", ct);

        var skyrimBackupDir = _appPaths.GetTargetGameBackupsDirectory(TargetGame.SkyrimSE);
        Directory.CreateDirectory(skyrimBackupDir);
        var backupFile = Path.Combine(skyrimBackupDir, "Dawnguard.esm");
        await File.WriteAllBytesAsync(backupFile, Encoding.UTF8.GetBytes("BACKUP-BYTES"), ct);

        var clearResult = await service.ClearHistoryAsync(TargetGame.SkyrimSE, ct);
        clearResult.DeletedReportCount.ShouldBe(2);
        clearResult.BytesFreed.ShouldBeGreaterThan(0);

        (await service.ListReportsAsync(TargetGame.SkyrimSE, ct)).Reports.ShouldBeEmpty();
        File.Exists(corruptJsonPath).ShouldBeFalse();
        File.Exists(nonJsonPath).ShouldBeTrue();
        File.Exists(backupFile).ShouldBeTrue();
        (await service.ListReportsAsync(TargetGame.Fallout4, ct)).Reports.Count.ShouldBe(1);
    }

    [Fact]
    public async Task VerifyHistoricalActionsAsync_InPlaceBackup_EnablesActionsWhileBackupExistsAndDisablesWhenDeleted()
    {
        var service = CreateService();
        var ct = TestContext.Current.CancellationToken;
        var runId = Guid.Parse("cccc3333-1111-2222-3333-444455556666");

        var originalBytes = Encoding.UTF8.GetBytes("ORIGINAL-PLUGIN-CONTENT");
        var cleanedBytes = Encoding.UTF8.GetBytes("CLEANED-PLUGIN-CONTENT");
        var pluginPath = Path.Combine(_dataDir, "Dawnguard.esm");
        await File.WriteAllBytesAsync(pluginPath, originalBytes, ct);
        var preCrc = _crc32Hasher.ComputeCrc32(originalBytes);
        var postCrc = _crc32Hasher.ComputeCrc32(cleanedBytes);

        var backupSession = _backupService.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, runId);
        await backupSession.CopyPluginForBackupAsync(PluginKey.Parse("Dawnguard.esm"), pluginPath, preCrc, ct);
        await backupSession.RecordCommittedPluginAsync(new BackupPluginEntry
        {
            PluginFileName = "Dawnguard.esm",
            PreCleanCrc32 = preCrc,
            PostCleanCrc32 = postCrc,
            PreCleanFileSize = originalBytes.Length,
            PostCleanFileSize = cleanedBytes.Length,
            ItmRemoved = 2,
            UdrRepaired = 1
        }, ct);

        var persisted = (await service.PersistReportAsync(
            CreateReport(
                runId,
                TargetGame.SkyrimSE,
                new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero),
                backupDirectory: backupSession.RunDirectoryPath),
            new ReportHistoryPersistOptions { BackupRunId = runId },
            ct)).PersistedReport;

        var available = await service.VerifyHistoricalActionsAsync(persisted, _dataDir, cancellationToken: ct);
        available.HasBackup.ShouldBeTrue();
        available.BackupExists.ShouldBeTrue();
        available.CanUndoWholeRun.ShouldBeTrue();
        available.CanOpenBackupFolder.ShouldBeTrue();
        available.ResolvedBackupDirectory.ShouldBe(Path.TrimEndingDirectorySeparator(Path.GetFullPath(backupSession.RunDirectoryPath)));
        available.BackupDisabledReason.ShouldBeNull();

        await _backupService.DeleteRunAsync(TargetGame.SkyrimSE, backupSession.RunDirectoryPath, cancellationToken: ct);

        var afterDelete = await service.VerifyHistoricalActionsAsync(persisted, _dataDir, cancellationToken: ct);
        afterDelete.HasBackup.ShouldBeTrue();
        afterDelete.BackupExists.ShouldBeFalse();
        afterDelete.CanUndoWholeRun.ShouldBeFalse();
        afterDelete.CanOpenBackupFolder.ShouldBeFalse();
        afterDelete.BackupDisabledReason.ShouldBe("Backup no longer exists");
    }

    [Fact]
    public async Task VerifyHistoricalActionsAsync_AlternateOutput_ChecksFolderAndZipArchiveOnDisk()
    {
        var service = CreateService();
        var ct = TestContext.Current.CancellationToken;
        var outDir = Path.Combine(_sandboxRoot, "AltOutput");
        Directory.CreateDirectory(outDir);
        var zipPath = Path.Combine(outDir, "SkyrimSE_Cleaned.zip");
        await File.WriteAllBytesAsync(zipPath, [0x50, 0x4B, 0x05, 0x06], ct);

        var persisted = (await service.PersistReportAsync(
            CreateReport(
                Guid.Parse("dddd4444-1111-2222-3333-444455556666"),
                TargetGame.SkyrimSE,
                new DateTimeOffset(2026, 12, 2, 12, 5, 0, TimeSpan.Zero),
                alternateOutputPath: zipPath),
            cancellationToken: ct)).PersistedReport;

        var bothPresent = await service.VerifyHistoricalActionsAsync(persisted, _dataDir, cancellationToken: ct);
        bothPresent.HasAlternateOutput.ShouldBeTrue();
        bothPresent.CanOpenOutputFolder.ShouldBeTrue();
        bothPresent.OutputDirectoryExists.ShouldBeTrue();
        bothPresent.CanRevealOutputArchive.ShouldBeTrue();
        bothPresent.OutputArchiveExists.ShouldBeTrue();
        bothPresent.OutputFolderDisabledReason.ShouldBeNull();
        bothPresent.OutputArchiveDisabledReason.ShouldBeNull();

        File.Delete(zipPath);
        var zipMissing = await service.VerifyHistoricalActionsAsync(persisted, _dataDir, cancellationToken: ct);
        zipMissing.CanOpenOutputFolder.ShouldBeTrue();
        zipMissing.CanRevealOutputArchive.ShouldBeFalse();
        zipMissing.OutputArchiveExists.ShouldBeFalse();
        zipMissing.OutputArchiveDisabledReason.ShouldNotBeNullOrWhiteSpace();

        Directory.Delete(outDir, recursive: true);
        var folderMissing = await service.VerifyHistoricalActionsAsync(persisted, _dataDir, cancellationToken: ct);
        folderMissing.CanOpenOutputFolder.ShouldBeFalse();
        folderMissing.CanRevealOutputArchive.ShouldBeFalse();
        folderMissing.OutputFolderDisabledReason.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task VerifyHistoricalActionsAsync_DryRun_VerifiesQueuedPluginsAndActiveDataDirectoryMismatch()
    {
        var service = CreateService();
        var ct = TestContext.Current.CancellationToken;

        var dawnguard = PluginKey.Parse("Dawnguard.esm");
        var hearthFires = PluginKey.Parse("HearthFires.esm");
        var dragonborn = PluginKey.Parse("Dragonborn.esm");

        await File.WriteAllBytesAsync(Path.Combine(_dataDir, dawnguard.FileName), [1], ct);
        await File.WriteAllBytesAsync(Path.Combine(_dataDir, hearthFires.FileName), [2], ct);
        await File.WriteAllBytesAsync(Path.Combine(_dataDir, dragonborn.FileName), [3], ct);

        var dryRunReport = CreateReport(
            Guid.Parse("eeee5555-1111-2222-3333-444455556666"),
            TargetGame.SkyrimSE,
            new DateTimeOffset(2026, 12, 2, 12, 10, 0, TimeSpan.Zero),
            mode: CleaningMode.DryRun,
            results:
            [
                new PluginCleaningResult { Plugin = dawnguard, Status = CleaningStatus.WouldClean, ItmCount = 5 },
                new PluginCleaningResult { Plugin = hearthFires, Status = CleaningStatus.AlreadyClean },
                new PluginCleaningResult { Plugin = dragonborn, Status = CleaningStatus.WouldClean, UdrCount = 2 }
            ]);

        var persisted = (await service.PersistReportAsync(dryRunReport, cancellationToken: ct)).PersistedReport;

        var allPresent = await service.VerifyHistoricalActionsAsync(persisted, _dataDir, cancellationToken: ct);
        allPresent.IsDryRun.ShouldBeTrue();
        allPresent.CanRunLiveCleanWithSameQueue.ShouldBeTrue();
        allPresent.IsDataDirectoryChanged.ShouldBeFalse();
        allPresent.AvailableQueuePlugins.ShouldBe([dawnguard, hearthFires, dragonborn]);
        allPresent.MissingQueuePlugins.ShouldBeEmpty();
        allPresent.DryRunQueueNotice.ShouldBeNull();

        File.Delete(Path.Combine(_dataDir, hearthFires.FileName));
        var partial = await service.VerifyHistoricalActionsAsync(persisted, _dataDir, cancellationToken: ct);
        partial.CanRunLiveCleanWithSameQueue.ShouldBeTrue();
        partial.IsDataDirectoryChanged.ShouldBeFalse();
        partial.AvailableQueuePlugins.ShouldBe([dawnguard, dragonborn]);
        partial.MissingQueuePlugins.ShouldBe([hearthFires]);
        partial.DryRunQueueNotice.ShouldNotBeNullOrWhiteSpace();

        var alternateDataDir = Path.Combine(_sandboxRoot, "OtherProfile", "Data");
        Directory.CreateDirectory(alternateDataDir);
        var differentDir = await service.VerifyHistoricalActionsAsync(persisted, alternateDataDir, cancellationToken: ct);
        differentDir.IsDataDirectoryChanged.ShouldBeTrue();
        differentDir.CanRunLiveCleanWithSameQueue.ShouldBeFalse();
        differentDir.AvailableQueuePlugins.ShouldBeEmpty();
        differentDir.MissingQueuePlugins.ShouldBe([dawnguard, hearthFires, dragonborn]);
        differentDir.DryRunQueueNotice.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task PersistReportAsync_AppliesTruncationCapAndReloadsTruncatedReportCleanly()
    {
        var service = CreateService();
        var ct = TestContext.Current.CancellationToken;
        var skyrim = PluginKey.Parse("Skyrim.esm");

        var findings = Enumerable.Range(0, 60)
            .Select(i => new CleaningFinding(
                CleaningFindingCategory.Itm,
                PassNumber: 1,
                Record: new RecordIdentity(skyrim, (uint)(0x00010000 + i), "REFR", $"Ref_{i:D4}"),
                Action: CleaningFindingAction.Removed,
                Detail: "Identical to Skyrim.esm"))
            .ToArray();

        var report = CreateReport(
            Guid.Parse("ffff6666-1111-2222-3333-444455556666"),
            TargetGame.SkyrimSE,
            new DateTimeOffset(2026, 12, 2, 13, 0, 0, TimeSpan.Zero),
            results:
            [
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("BigMod.esp"),
                    Status = CleaningStatus.Cleaned,
                    ItmCount = 60,
                    PreCleanCrc32 = 0xAABBCCDDu,
                    PostCleanCrc32 = 0x11223344u,
                    Findings = findings
                }
            ]);

        var defaultOptions = new ReportHistoryPersistOptions();
        defaultOptions.MaxUncompressedBytes.ShouldBe(10 * 1024 * 1024);
        defaultOptions.MaxRetainedReports.ShouldBe(10);

        var persisted = await service.PersistReportAsync(
            report,
            new ReportHistoryPersistOptions { MaxUncompressedBytes = 4096 },
            ct);

        persisted.PersistedReport.FileSizeBytes.ShouldBeLessThanOrEqualTo(4096);
        persisted.PersistedReport.RecordsTruncated.ShouldBeTrue();
        persisted.PersistedReport.TotalRecordCount.ShouldBe(60);
        persisted.PersistedReport.IncludedRecordCount.ShouldBeGreaterThan(0);
        persisted.PersistedReport.IncludedRecordCount.ShouldBeLessThan(60);

        var reloaded = await service.GetLatestReportAsync(TargetGame.SkyrimSE, ct);
        reloaded.ShouldNotBeNull();
        reloaded.RecordsTruncated.ShouldBeTrue();
        reloaded.TotalRecordCount.ShouldBe(60);
        reloaded.IncludedRecordCount.ShouldBe(persisted.PersistedReport.IncludedRecordCount);
    }

    [Fact]
    public async Task VerifyHistoricalActionsAsync_LooseAlternateOutputAndCustomBackupRootOverride_WorkAccurately()
    {
        var service = CreateService();
        var ct = TestContext.Current.CancellationToken;

        // Loose alternate output directory (no .zip).
        var looseOutDir = Path.Combine(_sandboxRoot, "LooseOutput");
        Directory.CreateDirectory(looseOutDir);

        var loosePersisted = (await service.PersistReportAsync(
            CreateReport(
                Guid.Parse("12121212-1111-2222-3333-444455556666"),
                TargetGame.SkyrimSE,
                new DateTimeOffset(2026, 12, 2, 13, 10, 0, TimeSpan.Zero),
                alternateOutputPath: looseOutDir),
            cancellationToken: ct)).PersistedReport;

        var looseAvail = await service.VerifyHistoricalActionsAsync(loosePersisted, _dataDir, cancellationToken: ct);
        looseAvail.HasAlternateOutput.ShouldBeTrue();
        looseAvail.CanOpenOutputFolder.ShouldBeTrue();
        looseAvail.CanRevealOutputArchive.ShouldBeFalse();
        looseAvail.OutputArchiveDisabledReason.ShouldBeNull();

        Directory.Delete(looseOutDir);
        var looseAfterDelete = await service.VerifyHistoricalActionsAsync(loosePersisted, _dataDir, cancellationToken: ct);
        looseAfterDelete.CanOpenOutputFolder.ShouldBeFalse();
        looseAfterDelete.OutputFolderDisabledReason.ShouldBe(HistoricalReportActionAvailability.OutputFolderMissingReason);

        // Custom backupRootOverride verification.
        var customBackupRoot = Path.Combine(_sandboxRoot, "CustomBackups");
        var runId = Guid.Parse("34343434-1111-2222-3333-444455556666");
        var pluginBytes = Encoding.UTF8.GetBytes("PLUGIN-BYTES-FOR-CUSTOM-ROOT");
        var pluginPath = Path.Combine(_dataDir, "Custom.esp");
        await File.WriteAllBytesAsync(pluginPath, pluginBytes, ct);
        var preCrc = _crc32Hasher.ComputeCrc32(pluginBytes);

        var session = _backupService.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, runId, customBackupRoot);
        await session.CopyPluginForBackupAsync(PluginKey.Parse("Custom.esp"), pluginPath, preCrc, ct);
        await session.RecordCommittedPluginAsync(new BackupPluginEntry
        {
            PluginFileName = "Custom.esp",
            PreCleanCrc32 = preCrc,
            PostCleanCrc32 = preCrc ^ 0xFFu,
            PreCleanFileSize = pluginBytes.Length,
            PostCleanFileSize = pluginBytes.Length
        }, ct);

        var backupPersisted = (await service.PersistReportAsync(
            CreateReport(
                runId,
                TargetGame.SkyrimSE,
                new DateTimeOffset(2026, 12, 2, 13, 15, 0, TimeSpan.Zero),
                backupDirectory: session.RunDirectoryPath),
            cancellationToken: ct)).PersistedReport;

        var withoutOverride = await service.VerifyHistoricalActionsAsync(backupPersisted, _dataDir, cancellationToken: ct);
        withoutOverride.BackupExists.ShouldBeFalse();
        withoutOverride.BackupDisabledReason.ShouldBe("Backup no longer exists");

        var withOverride = await service.VerifyHistoricalActionsAsync(backupPersisted, _dataDir, customBackupRoot, ct);
        withOverride.BackupExists.ShouldBeTrue();
        withOverride.CanUndoWholeRun.ShouldBeTrue();
        withOverride.CanOpenBackupFolder.ShouldBeTrue();
        withOverride.BackupDisabledReason.ShouldBeNull();
    }

    [Fact]
    public async Task EmptyReportsDirectory_ListGetLatestAndClear_SucceedCleanly()
    {
        var service = CreateService();
        var ct = TestContext.Current.CancellationToken;

        var listed = await service.ListReportsAsync(TargetGame.Fallout4, ct);
        listed.Reports.ShouldBeEmpty();
        listed.Warnings.ShouldBeEmpty();

        (await service.GetLatestReportAsync(TargetGame.Fallout4, ct)).ShouldBeNull();

        var cleared = await service.ClearHistoryAsync(TargetGame.Fallout4, ct);
        cleared.DeletedReportCount.ShouldBe(0);
        cleared.BytesFreed.ShouldBe(0);
    }

    [Fact]
    public async Task PersistReportAsync_EmptyDataDirectoryFatalRun_RoundTripsCleanlyWithoutCorruptHistoryWarnings()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();
        var fatalReport = CreateReport(
            Guid.Parse("deadbeef-1111-2222-3333-444455556666"),
            TargetGame.SkyrimSE,
            new DateTimeOffset(2026, 12, 2, 16, 0, 0, TimeSpan.Zero),
            dataDirectory: string.Empty) with
        {
            FatalError = "Active Data directory '' does not exist or is invalid."
        };

        var persisted = await service.PersistReportAsync(fatalReport, cancellationToken: ct);
        persisted.PersistedReport.Report.DataDirectory.ShouldBe(string.Empty);
        persisted.PersistedReport.Report.FatalError.ShouldBe(fatalReport.FatalError);

        var listed = await service.ListReportsAsync(TargetGame.SkyrimSE, ct);
        listed.Warnings.ShouldBeEmpty();
        listed.Reports.Count.ShouldBe(1);
        listed.Reports[0].Report.RunId.ShouldBe(fatalReport.RunId);
        listed.Reports[0].Report.DataDirectory.ShouldBe(string.Empty);
    }

    [Fact]
    public async Task PersistReportAsync_WhenValidationFails_DoesNotWriteCorruptFileToDisk()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = new ReportHistoryService(_appPaths, new FailingDeserializeJsonReportFormatter(), _backupService);
        var report = CreateReport(
            Guid.NewGuid(),
            TargetGame.Fallout4,
            new DateTimeOffset(2026, 12, 2, 16, 5, 0, TimeSpan.Zero));

        await Should.ThrowAsync<InvalidDataException>(() => service.PersistReportAsync(report, cancellationToken: ct));

        var reportsDir = service.GetReportsDirectory(TargetGame.Fallout4);
        if (Directory.Exists(reportsDir))
        {
            Directory.GetFiles(reportsDir, "*", SearchOption.AllDirectories).ShouldBeEmpty();
        }
    }

    private sealed class FailingDeserializeJsonReportFormatter : IJsonReportFormatter
    {
        public JsonReportFormatResult Format(CleaningRunReport report, JsonReportFormatOptions? options = null)
            => new()
            {
                Json = "{}",
                Utf8Bytes = "{}"u8.ToArray(),
                UncompressedByteCount = 2,
                RecordsTruncated = false,
                TotalRecordCount = 0,
                IncludedRecordCount = 0
            };

        public JsonReportFormatResult FormatDocument(JsonCleaningReportDocument document, int? maxUncompressedBytes = null)
            => throw new NotSupportedException();

        public string FormatToString(CleaningRunReport report, JsonReportFormatOptions? options = null) => "{}";

        public JsonCleaningReportDocument Deserialize(string json)
            => throw new InvalidDataException("Simulated validation failure before write");

        public JsonCleaningReportDocument Deserialize(ReadOnlySpan<byte> utf8Json)
            => throw new InvalidDataException("Simulated validation failure before write");

        public JsonReportFormatResult TruncateExistingJson(string json, int maxUncompressedBytes)
            => throw new NotSupportedException();

        public JsonReportFormatResult TruncateExistingJson(ReadOnlySpan<byte> utf8Json, int maxUncompressedBytes)
            => throw new NotSupportedException();
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public int WarningCount { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                WarningCount++;
            }
        }
    }

    private CleaningRunReport CreateReport(
        Guid runId,
        TargetGame game,
        DateTimeOffset completedAtUtc,
        bool wasCancelled = false,
        CleaningMode mode = CleaningMode.LiveClean,
        string? dataDirectory = null,
        string? backupDirectory = null,
        string? alternateOutputPath = null,
        IReadOnlyList<PluginCleaningResult>? results = null)
        => new()
        {
            RunId = runId,
            TargetGame = game,
            Mode = mode,
            DataDirectory = dataDirectory ?? _dataDir,
            StartedAtUtc = completedAtUtc.AddSeconds(-30),
            CompletedAtUtc = completedAtUtc,
            WasCancelled = wasCancelled,
            BackupDirectory = backupDirectory,
            AlternateOutputPath = alternateOutputPath,
            Results = results ??
            [
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("Dawnguard.esm"),
                    Status = wasCancelled ? CleaningStatus.Cancelled : CleaningStatus.Cleaned,
                    ItmCount = 3,
                    UdrCount = 1,
                    PreCleanCrc32 = 0x11111111u,
                    PostCleanCrc32 = 0x22222222u
                }
            ]
        };
}
