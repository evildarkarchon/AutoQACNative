using System.Text;
using System.Text.Json;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Loot;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Storage;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Storage;

public sealed class BackupServiceTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly string _dataDir;
    private readonly IAppPaths _appPaths;
    private readonly PluginCrc32Hasher _crc32Hasher = new();
    private readonly FixedTimeProvider _timeProvider = new(new DateTimeOffset(2026, 12, 2, 14, 30, 45, TimeSpan.Zero));

    public BackupServiceTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"BackupSvc_{Guid.NewGuid():N}");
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
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            StorageTestHelpers.ClearReadOnlyAttributes(_sandboxRoot);
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    private BackupService CreateService(IAtomicFileMover? atomicFileMover = null)
        => new(_appPaths, _crc32Hasher, atomicFileMover, logger: null, timeProvider: _timeProvider);

    private string WritePluginFile(string directory, string fileName, byte[] content)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        File.WriteAllBytes(path, content);
        return path;
    }

    [Fact]
    public async Task RunBackupSession_CreatesTimestampedRunFolderWithExactFileNameAndRoundTripsManifestV1()
    {
        var service = CreateService();
        var runId = Guid.Parse("a1b2c3d4-1111-2222-3333-444455556666");
        var originalBytes = Encoding.UTF8.GetBytes("ORIGINAL-DAWNGUARD-PLUGIN-BYTES");
        var cleanedBytes = Encoding.UTF8.GetBytes("CLEANED-DAWNGUARD-BYTES");
        var pluginPath = WritePluginFile(_dataDir, "Dawnguard.esm", originalBytes);
        var preCleanCrc = _crc32Hasher.ComputeCrc32(originalBytes);
        var postCleanCrc = _crc32Hasher.ComputeCrc32(cleanedBytes);

        // Verify default backup root resolution and Data/ containment detection.
        service.ResolveBackupRoot().ShouldBe(_appPaths.BackupsDirectory);
        service.ResolveTargetGameBackupDirectory(TargetGame.SkyrimSE)
            .ShouldBe(Path.Combine(_appPaths.BackupsDirectory, "SkyrimSE"));
        service.IsBackupRootInsideDataDirectory(_dataDir).ShouldBeFalse();
        service.IsBackupRootInsideDataDirectory(_dataDir, Path.Combine(_dataDir, "Backups")).ShouldBeTrue();

        var session = service.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, runId);

        // Run folder is created lazily (does not exist before the first Plugin is backed up).
        Directory.Exists(session.RunDirectoryPath).ShouldBeFalse();
        Path.GetFileName(session.RunDirectoryPath).ShouldBe("2026-12-02_14-30-45_a1b2c3d4");

        var ct = TestContext.Current.CancellationToken;
        var copyResult = await session.CopyPluginForBackupAsync(
            PluginKey.Parse("Dawnguard.esm"),
            pluginPath,
            preCleanCrc,
            ct);

        copyResult.BackupFilePath.ShouldBe(Path.Combine(session.RunDirectoryPath, "Dawnguard.esm"));
        copyResult.BytesCopied.ShouldBe(originalBytes.Length);
        copyResult.VerifiedPreCleanCrc32.ShouldBe(preCleanCrc);
        File.ReadAllBytes(copyResult.BackupFilePath).ShouldBe(originalBytes);

        await session.RecordCommittedPluginAsync(new BackupPluginEntry
        {
            PluginFileName = "Dawnguard.esm",
            PreCleanCrc32 = preCleanCrc,
            PostCleanCrc32 = postCleanCrc,
            PreCleanFileSize = originalBytes.Length,
            PostCleanFileSize = cleanedBytes.Length,
            ItmRemoved = 12,
            UdrRepaired = 3,
            CleanedMasterDependencies = ["Update.esm"]
        }, ct);

        session.HasCommittedBackups.ShouldBeTrue();

        // Inspect persisted manifest.json directly to assert schemaVersion: 1 contract and zero extra computed fields.
        var manifestPath = Path.Combine(session.RunDirectoryPath, BackupManifest.ManifestFileName);
        File.Exists(manifestPath).ShouldBeTrue();
        using (var doc = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath, ct)))
        {
            doc.RootElement.GetProperty("schemaVersion").GetInt32().ShouldBe(1);
            doc.RootElement.GetProperty("targetGame").GetString().ShouldBe("SkyrimSE");
            doc.RootElement.GetProperty("runId").GetGuid().ShouldBe(runId);

            var pluginElement = doc.RootElement.GetProperty("plugins")[0];
            var propertyNames = pluginElement.EnumerateObject().Select(static p => p.Name).ToArray();
            propertyNames.ShouldNotContain("plugin");
            propertyNames.ShouldNotContain("formattedPreCleanCrc32");
            propertyNames.ShouldNotContain("formattedPostCleanCrc32");
        }

        // Round-trip through ListRunsAsync.
        var listed = await service.ListRunsAsync(TargetGame.SkyrimSE, cancellationToken: ct);
        listed.Warnings.ShouldBeEmpty();
        listed.Runs.Count.ShouldBe(1);
        listed.TotalDiskUsageBytes.ShouldBeGreaterThanOrEqualTo(originalBytes.Length);

        var run = listed.Runs[0];
        run.RunDirectoryPath.ShouldBe(session.RunDirectoryPath);
        run.Manifest.SchemaVersion.ShouldBe(1);
        run.Manifest.RunId.ShouldBe(runId);
        run.Manifest.CreatedAtUtc.ShouldBe(_timeProvider.GetUtcNow());
        run.Manifest.TargetGame.ShouldBe(TargetGame.SkyrimSE);
        run.Manifest.DataPath.ShouldBe(Path.TrimEndingDirectorySeparator(Path.GetFullPath(_dataDir)));
        run.Manifest.Plugins.Count.ShouldBe(1);

        var entry = run.Manifest.Plugins[0];
        entry.PluginFileName.ShouldBe("Dawnguard.esm");
        entry.PreCleanCrc32.ShouldBe(preCleanCrc);
        entry.PostCleanCrc32.ShouldBe(postCleanCrc);
        entry.PreCleanFileSize.ShouldBe(originalBytes.Length);
        entry.PostCleanFileSize.ShouldBe(cleanedBytes.Length);
        entry.ItmRemoved.ShouldBe(12);
        entry.UdrRepaired.ShouldBe(3);
        entry.RestoredAtUtc.ShouldBeNull();
        entry.CleanedMasterDependencies.ShouldBe(["Update.esm"]);
    }

    [Fact]
    public async Task ClassifyPluginDiskStateAsync_ClassifiesPreCleanPostCleanDriftAndMissing()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();

        var preBytes = Encoding.UTF8.GetBytes("PRE-CLEAN-PLUGIN-V1");
        var postBytes = Encoding.UTF8.GetBytes("POST-CLEAN-PLUGIN-V1");
        var driftedBytes = Encoding.UTF8.GetBytes("EXTERNALLY-EDITED-IN-CK");

        var entry = new BackupPluginEntry
        {
            PluginFileName = "MyMod.esp",
            PreCleanCrc32 = _crc32Hasher.ComputeCrc32(preBytes),
            PostCleanCrc32 = _crc32Hasher.ComputeCrc32(postBytes),
            PreCleanFileSize = preBytes.Length,
            PostCleanFileSize = postBytes.Length
        };

        // 1. Missing file
        var missingResult = await service.ClassifyPluginDiskStateAsync(entry, _dataDir, ct);
        missingResult.State.ShouldBe(BackupDiskState.FileMissing);
        missingResult.DisplayText.ShouldBe("File Missing");
        missingResult.CurrentDiskCrc32.ShouldBeNull();

        // 2. Matches Pre-Clean
        WritePluginFile(_dataDir, "MyMod.esp", preBytes);
        var preResult = await service.ClassifyPluginDiskStateAsync(entry, _dataDir, ct);
        preResult.State.ShouldBe(BackupDiskState.MatchesPreClean);
        preResult.DisplayText.ShouldBe("Matches Pre-Clean");
        preResult.CurrentDiskCrc32.ShouldBe(entry.PreCleanCrc32);

        // 3. Matches Post-Clean
        WritePluginFile(_dataDir, "MyMod.esp", postBytes);
        var postResult = await service.ClassifyPluginDiskStateAsync(entry, _dataDir, ct);
        postResult.State.ShouldBe(BackupDiskState.MatchesPostClean);
        postResult.DisplayText.ShouldBe("Matches Post-Clean");
        postResult.CurrentDiskCrc32.ShouldBe(entry.PostCleanCrc32);

        // 4. External edit -> CRC-32 Drift
        WritePluginFile(_dataDir, "MyMod.esp", driftedBytes);
        var driftResult = await service.ClassifyPluginDiskStateAsync(entry, _dataDir, ct);
        driftResult.State.ShouldBe(BackupDiskState.Crc32Drift);
        driftResult.DisplayText.ShouldBe("CRC-32 Drift");
        driftResult.CurrentDiskCrc32.ShouldBe(_crc32Hasher.ComputeCrc32(driftedBytes));
    }

    [Fact]
    public async Task ListRunsAsync_PreservesUnindexedAndCorruptManifestFoldersWithNonFatalWarnings()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();
        var gameDir = service.ResolveTargetGameBackupDirectory(TargetGame.SkyrimSE);

        // Create one folder with missing manifest.json and one with corrupt manifest.json.
        var missingManifestDir = Path.Combine(gameDir, "2026-12-01_10-00-00_deadbeef");
        var strayPlugin = WritePluginFile(missingManifestDir, "Orphan.esp", Encoding.UTF8.GetBytes("ORPHAN-DATA"));

        var corruptManifestDir = Path.Combine(gameDir, "2026-12-01_11-00-00_cafebabe");
        Directory.CreateDirectory(corruptManifestDir);
        await File.WriteAllTextAsync(Path.Combine(corruptManifestDir, BackupManifest.ManifestFileName), "{not-valid-json", ct);
        var preservedPlugin = WritePluginFile(corruptManifestDir, "ManualRecover.esp", Encoding.UTF8.GetBytes("PRESERVED-DATA"));

        // Also create one valid run with active disk classification.
        var preBytes = Encoding.UTF8.GetBytes("VALID-PRE");
        var postBytes = Encoding.UTF8.GetBytes("VALID-POST");
        var pluginPath = WritePluginFile(_dataDir, "Valid.esp", preBytes);
        var preCrc = _crc32Hasher.ComputeCrc32(preBytes);
        var postCrc = _crc32Hasher.ComputeCrc32(postBytes);
        var session = service.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, Guid.NewGuid());
        await session.CopyPluginForBackupAsync(PluginKey.Parse("Valid.esp"), pluginPath, preCrc, ct);
        await session.RecordCommittedPluginAsync(new BackupPluginEntry
        {
            PluginFileName = "Valid.esp",
            PreCleanCrc32 = preCrc,
            PostCleanCrc32 = postCrc,
            PreCleanFileSize = preBytes.Length,
            PostCleanFileSize = postBytes.Length
        }, ct);
        WritePluginFile(_dataDir, "Valid.esp", postBytes);

        var listed = await service.ListRunsAsync(TargetGame.SkyrimSE, activeDataDirectory: _dataDir, cancellationToken: ct);

        listed.Runs.Count.ShouldBe(1);
        listed.Runs[0].Plugins[0].DiskState.ShouldBe(BackupDiskState.MatchesPostClean);
        listed.Warnings.Count.ShouldBe(2);
        File.Exists(strayPlugin).ShouldBeTrue();
        File.Exists(preservedPlugin).ShouldBeTrue();
        listed.TotalDiskUsageBytes.ShouldBeGreaterThanOrEqualTo(
            new FileInfo(strayPlugin).Length + new FileInfo(preservedPlugin).Length + preBytes.Length);
    }

    [Fact]
    public async Task PruneRetentionAsync_PrunesPerPluginScopedByDataPathAndRemovesEmptyRunFoldersOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();
        var secondDataDir = Path.Combine(_sandboxRoot, "MO2InstanceB", "Data");
        Directory.CreateDirectory(secondDataDir);

        // Helper to record a synthetic backup run for one or more plugins.
        async Task<string> CreateRunAsync(string dataDir, params string[] pluginNames)
        {
            _timeProvider.Advance(TimeSpan.FromMinutes(1));
            var session = service.BeginRunBackupSession(TargetGame.SkyrimSE, dataDir, Guid.NewGuid());
            foreach (var name in pluginNames)
            {
                var pre = Encoding.UTF8.GetBytes($"PRE-{name}-{_timeProvider.GetUtcNow().Ticks}");
                var post = Encoding.UTF8.GetBytes($"POST-{name}-{_timeProvider.GetUtcNow().Ticks}");
                var path = WritePluginFile(dataDir, name, pre);
                var preCrc = _crc32Hasher.ComputeCrc32(pre);
                var postCrc = _crc32Hasher.ComputeCrc32(post);
                await session.CopyPluginForBackupAsync(PluginKey.Parse(name), path, preCrc, ct);
                await session.RecordCommittedPluginAsync(new BackupPluginEntry
                {
                    PluginFileName = name,
                    PreCleanCrc32 = preCrc,
                    PostCleanCrc32 = postCrc,
                    PreCleanFileSize = pre.Length,
                    PostCleanFileSize = post.Length
                }, ct);
            }

            return session.RunDirectoryPath;
        }

        // Run 1 (DataA): RareMod.esp + SmallMod.esp -> RareMod must survive, SmallMod pruned
        var run1 = await CreateRunAsync(_dataDir, "RareMod.esp", "SmallMod.esp");
        // Run 2 (DataA): SmallMod.esp only -> entire run pruned & folder removed
        var run2 = await CreateRunAsync(_dataDir, "SmallMod.esp");
        // Run 3 (DataA): SmallMod.esp -> kept (2nd newest for DataA)
        var run3 = await CreateRunAsync(_dataDir, "SmallMod.esp");
        // Run 4 (DataA): SmallMod.esp -> kept (newest for DataA)
        var run4 = await CreateRunAsync(_dataDir, "SmallMod.esp");
        // Run 5 (DataB): SmallMod.esp -> separate DataPath, must NOT be cross-pruned or evict DataA
        var run5OtherData = await CreateRunAsync(secondDataDir, "SmallMod.esp");

        // Unlimited (null) prunes nothing.
        var unlimitedResult = await service.PruneRetentionAsync(TargetGame.SkyrimSE, retentionCount: null, cancellationToken: ct);
        unlimitedResult.PrunedPluginBackupCount.ShouldBe(0);
        unlimitedResult.RemovedRunFolderCount.ShouldBe(0);

        // Keep 2 most recent per (TargetGame, DataPath, PluginKey).
        var pruneResult = await service.PruneRetentionAsync(TargetGame.SkyrimSE, retentionCount: 2, cancellationToken: ct);

        pruneResult.PrunedPluginBackupCount.ShouldBe(2);
        pruneResult.RemovedRunFolderCount.ShouldBe(1);
        pruneResult.BytesFreed.ShouldBeGreaterThan(0);

        // Run 1 survives with ONLY RareMod.esp remaining.
        Directory.Exists(run1).ShouldBeTrue();
        File.Exists(Path.Combine(run1, "RareMod.esp")).ShouldBeTrue();
        File.Exists(Path.Combine(run1, "SmallMod.esp")).ShouldBeFalse();

        // Run 2 had all plugins pruned -> folder removed cleanly.
        Directory.Exists(run2).ShouldBeFalse();

        // Run 3, Run 4, and Run 5 (separate DataPath) all survive intact.
        Directory.Exists(run3).ShouldBeTrue();
        Directory.Exists(run4).ShouldBeTrue();
        Directory.Exists(run5OtherData).ShouldBeTrue();

        var listed = await service.ListRunsAsync(TargetGame.SkyrimSE, cancellationToken: ct);
        listed.Runs.Count.ShouldBe(4);
        var listedRun1 = listed.Runs.Single(r => r.RunDirectoryPath == run1);
        listedRun1.Manifest.Plugins.Select(static p => p.PluginFileName).ShouldBe(["RareMod.esp"]);
    }

    [Fact]
    public async Task DeleteRunAsync_AndClearAllBackupsAsync_DeleteOnlyWithinTargetGameBackupRoot()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();

        async Task<string> CreateSinglePluginRunAsync(string pluginName)
        {
            _timeProvider.Advance(TimeSpan.FromSeconds(5));
            var pre = Encoding.UTF8.GetBytes($"DATA-{pluginName}");
            var path = WritePluginFile(_dataDir, pluginName, pre);
            var preCrc = _crc32Hasher.ComputeCrc32(pre);
            var session = service.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, Guid.NewGuid());
            await session.CopyPluginForBackupAsync(PluginKey.Parse(pluginName), path, preCrc, ct);
            await session.RecordCommittedPluginAsync(new BackupPluginEntry
            {
                PluginFileName = pluginName,
                PreCleanCrc32 = preCrc,
                PostCleanCrc32 = preCrc ^ 1u,
                PreCleanFileSize = pre.Length,
                PostCleanFileSize = pre.Length
            }, ct);
            return session.RunDirectoryPath;
        }

        var runA = await CreateSinglePluginRunAsync("ModA.esp");
        var runB = await CreateSinglePluginRunAsync("ModB.esp");
        var runC = await CreateSinglePluginRunAsync("ModC.esp");

        // Reject deleting a path outside the Target Game's backup directory.
        await Should.ThrowAsync<ArgumentException>(() =>
            service.DeleteRunAsync(TargetGame.SkyrimSE, _dataDir, cancellationToken: ct));

        var deleteOne = await service.DeleteRunAsync(TargetGame.SkyrimSE, runA, cancellationToken: ct);
        deleteOne.DeletedRunCount.ShouldBe(1);
        deleteOne.BytesFreed.ShouldBeGreaterThan(0);
        Directory.Exists(runA).ShouldBeFalse();
        Directory.Exists(runB).ShouldBeTrue();
        Directory.Exists(runC).ShouldBeTrue();

        var clearAll = await service.ClearAllBackupsAsync(TargetGame.SkyrimSE, cancellationToken: ct);
        clearAll.DeletedRunCount.ShouldBe(2);
        clearAll.BytesFreed.ShouldBeGreaterThan(0);
        Directory.Exists(runB).ShouldBeFalse();
        Directory.Exists(runC).ShouldBeFalse();
    }

    [Fact]
    public async Task RestorePluginAsync_NonDestructivelyRestoresPostCleanFileStampsManifestAndNoOpsWhenAlreadyPreClean()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();
        var preBytes = Encoding.UTF8.GetBytes("ORIGINAL-MOD-CONTENT");
        var postBytes = Encoding.UTF8.GetBytes("CLEANED-MOD-CONTENT");
        var preCrc = _crc32Hasher.ComputeCrc32(preBytes);
        var postCrc = _crc32Hasher.ComputeCrc32(postBytes);
        var plugin = PluginKey.Parse("MyMod.esp");

        var pluginPath = WritePluginFile(_dataDir, plugin.FileName, preBytes);
        var session = service.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, Guid.NewGuid());
        var copy = await session.CopyPluginForBackupAsync(plugin, pluginPath, preCrc, ct);
        await session.RecordCommittedPluginAsync(new BackupPluginEntry
        {
            PluginFileName = plugin.FileName,
            PreCleanCrc32 = preCrc,
            PostCleanCrc32 = postCrc,
            PreCleanFileSize = preBytes.Length,
            PostCleanFileSize = postBytes.Length
        }, ct);

        // Simulate post-clean file sitting in Data/
        WritePluginFile(_dataDir, plugin.FileName, postBytes);

        // Plan should require no confirmation for clean post-clean match.
        var plan = await service.PlanPluginRestoreAsync(session.RunDirectoryPath, plugin, _dataDir, ct);
        plan.HasIntegrityFailures.ShouldBeFalse();
        plan.RequiresConfirmation.ShouldBeFalse();
        plan.CanRestoreAny.ShouldBeTrue();
        plan.Items.Count.ShouldBe(1);
        plan.Items[0].DiskState.ShouldBe(BackupDiskState.MatchesPostClean);

        // Execute restore at a later timestamp.
        _timeProvider.Advance(TimeSpan.FromHours(1));
        var restoredAt = _timeProvider.GetUtcNow();
        var restoreResult = await service.RestorePluginAsync(session.RunDirectoryPath, plugin, _dataDir, cancellationToken: ct);

        restoreResult.Succeeded.ShouldBeTrue();
        restoreResult.RestoredCount.ShouldBe(1);
        restoreResult.Outcomes[0].Status.ShouldBe(BackupRestoreItemStatus.Restored);
        restoreResult.Outcomes[0].RestoredAtUtc.ShouldBe(restoredAt);

        // Data/ now has pre-clean bytes, Backup file is preserved intact, manifest stamped restoredAtUtc.
        File.ReadAllBytes(pluginPath).ShouldBe(preBytes);
        File.Exists(copy.BackupFilePath).ShouldBeTrue();
        File.ReadAllBytes(copy.BackupFilePath).ShouldBe(preBytes);

        var listed = await service.ListRunsAsync(TargetGame.SkyrimSE, _dataDir, cancellationToken: ct);
        listed.Runs[0].Manifest.Plugins[0].RestoredAtUtc.ShouldBe(restoredAt);
        listed.Runs[0].Plugins[0].DiskState.ShouldBe(BackupDiskState.MatchesPreClean);

        // Restoring again returns informational no-op without failing or prompting.
        var secondRestore = await service.RestorePluginAsync(session.RunDirectoryPath, plugin, _dataDir, cancellationToken: ct);
        secondRestore.Succeeded.ShouldBeTrue();
        secondRestore.AlreadyMatchesPreCleanCount.ShouldBe(1);
        secondRestore.Outcomes[0].Status.ShouldBe(BackupRestoreItemStatus.AlreadyMatchesPreClean);
    }

    [Fact]
    public async Task RestorePluginAsync_RejectsTamperedBackupWithoutTouchingDataDirectory()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();
        var preBytes = Encoding.UTF8.GetBytes("TRUSTED-PRE-CLEAN");
        var postBytes = Encoding.UTF8.GetBytes("CLEANED-ON-DISK");
        var preCrc = _crc32Hasher.ComputeCrc32(preBytes);
        var postCrc = _crc32Hasher.ComputeCrc32(postBytes);
        var plugin = PluginKey.Parse("TamperTarget.esp");

        var pluginPath = WritePluginFile(_dataDir, plugin.FileName, preBytes);
        var session = service.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, Guid.NewGuid());
        var copy = await session.CopyPluginForBackupAsync(plugin, pluginPath, preCrc, ct);
        await session.RecordCommittedPluginAsync(new BackupPluginEntry
        {
            PluginFileName = plugin.FileName,
            PreCleanCrc32 = preCrc,
            PostCleanCrc32 = postCrc,
            PreCleanFileSize = preBytes.Length,
            PostCleanFileSize = postBytes.Length
        }, ct);

        WritePluginFile(_dataDir, plugin.FileName, postBytes);

        // Tamper with the backup file on disk.
        await File.WriteAllBytesAsync(copy.BackupFilePath, Encoding.UTF8.GetBytes("CORRUPTED-BACKUP-BYTES"), ct);

        var plan = await service.PlanPluginRestoreAsync(session.RunDirectoryPath, plugin, _dataDir, ct);
        plan.HasIntegrityFailures.ShouldBeTrue();
        plan.CanRestoreAny.ShouldBeFalse();
        plan.Warnings.ShouldContain(w => w.Kind == BackupRestoreWarningKind.BackupIntegrityFailed);

        // Even with ConfirmAll, tampered backup MUST be rejected and Data/ left untouched.
        var result = await service.RestorePluginAsync(
            session.RunDirectoryPath,
            plugin,
            _dataDir,
            BackupRestoreConfirmationOptions.ConfirmAll,
            ct);

        result.Succeeded.ShouldBeFalse();
        result.IntegrityFailureCount.ShouldBe(1);
        result.Outcomes[0].Status.ShouldBe(BackupRestoreItemStatus.IntegrityCheckFailed);
        File.ReadAllBytes(pluginPath).ShouldBe(postBytes);
    }

    [Fact]
    public async Task RestorePluginAsync_GatesOnDriftMissingTargetAndDataPathMismatchUntilConfirmed()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();
        var preBytes = Encoding.UTF8.GetBytes("ORIGINAL-BYTES");
        var postBytes = Encoding.UTF8.GetBytes("POST-CLEAN-BYTES");
        var driftedBytes = Encoding.UTF8.GetBytes("DRIFTED-BY-USER");
        var preCrc = _crc32Hasher.ComputeCrc32(preBytes);
        var postCrc = _crc32Hasher.ComputeCrc32(postBytes);
        var plugin = PluginKey.Parse("DriftMod.esp");

        var pluginPath = WritePluginFile(_dataDir, plugin.FileName, preBytes);
        var session = service.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, Guid.NewGuid());
        await session.CopyPluginForBackupAsync(plugin, pluginPath, preCrc, ct);
        await session.RecordCommittedPluginAsync(new BackupPluginEntry
        {
            PluginFileName = plugin.FileName,
            PreCleanCrc32 = preCrc,
            PostCleanCrc32 = postCrc,
            PreCleanFileSize = preBytes.Length,
            PostCleanFileSize = postBytes.Length
        }, ct);

        // 1. CRC-32 drift blocks unconfirmed restore, succeeds when AllowOverwriteDrifted = true.
        WritePluginFile(_dataDir, plugin.FileName, driftedBytes);
        var unconfirmedDrift = await service.RestorePluginAsync(session.RunDirectoryPath, plugin, _dataDir, cancellationToken: ct);
        unconfirmedDrift.ConfirmationRequiredCount.ShouldBe(1);
        unconfirmedDrift.Outcomes[0].EffectiveWarnings.ShouldContain(w => w.Kind == BackupRestoreWarningKind.Crc32Drift);
        File.ReadAllBytes(pluginPath).ShouldBe(driftedBytes);

        var confirmedDrift = await service.RestorePluginAsync(
            session.RunDirectoryPath,
            plugin,
            _dataDir,
            new BackupRestoreConfirmationOptions { AllowOverwriteDrifted = true },
            ct);
        confirmedDrift.Succeeded.ShouldBeTrue();
        File.ReadAllBytes(pluginPath).ShouldBe(preBytes);

        // 2. Different active Data/ directory + missing target requires both AllowDataPathMismatch and AllowMissingTarget.
        var otherDataDir = Path.Combine(_sandboxRoot, "OtherProfile", "Data");
        Directory.CreateDirectory(otherDataDir);

        var mismatchPlan = await service.PlanPluginRestoreAsync(session.RunDirectoryPath, plugin, otherDataDir, ct);
        mismatchPlan.IsDataPathMismatch.ShouldBeTrue();
        mismatchPlan.RequiresConfirmation.ShouldBeTrue();
        mismatchPlan.Warnings.ShouldContain(w => w.Kind == BackupRestoreWarningKind.DataPathMismatch);
        mismatchPlan.Warnings.ShouldContain(w => w.Kind == BackupRestoreWarningKind.TargetFileMissing);

        var onlyMismatchConfirmed = await service.RestorePluginAsync(
            session.RunDirectoryPath,
            plugin,
            otherDataDir,
            new BackupRestoreConfirmationOptions { AllowDataPathMismatch = true },
            ct);
        onlyMismatchConfirmed.ConfirmationRequiredCount.ShouldBe(1);
        File.Exists(Path.Combine(otherDataDir, plugin.FileName)).ShouldBeFalse();

        var fullyConfirmed = await service.RestorePluginAsync(
            session.RunDirectoryPath,
            plugin,
            otherDataDir,
            BackupRestoreConfirmationOptions.ConfirmAll,
            ct);
        fullyConfirmed.Succeeded.ShouldBeTrue();
        File.ReadAllBytes(Path.Combine(otherDataDir, plugin.FileName)).ShouldBe(preBytes);
    }

    [Fact]
    public async Task PlanAndRestore_ComputesTransitiveMasterDependentAdvisoriesAndContinuesOnErrorInWholeRunRestore()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();

        var masterA = PluginKey.Parse("MasterA.esm");
        var depB = PluginKey.Parse("DepB.esp");
        var depC = PluginKey.Parse("DepC.esp");
        var otherD = PluginKey.Parse("OtherD.esp");

        var session = service.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, Guid.NewGuid());

        async Task AddPluginAsync(PluginKey key, params string[] masterDeps)
        {
            var pre = Encoding.UTF8.GetBytes($"PRE-{key.FileName}");
            var post = Encoding.UTF8.GetBytes($"POST-{key.FileName}");
            var preCrc = _crc32Hasher.ComputeCrc32(pre);
            var postCrc = _crc32Hasher.ComputeCrc32(post);
            var path = WritePluginFile(_dataDir, key.FileName, pre);
            await session.CopyPluginForBackupAsync(key, path, preCrc, ct);
            await session.RecordCommittedPluginAsync(new BackupPluginEntry
            {
                PluginFileName = key.FileName,
                PreCleanCrc32 = preCrc,
                PostCleanCrc32 = postCrc,
                PreCleanFileSize = pre.Length,
                PostCleanFileSize = post.Length,
                CleanedMasterDependencies = masterDeps
            }, ct);
            WritePluginFile(_dataDir, key.FileName, post);
        }

        await AddPluginAsync(masterA);
        await AddPluginAsync(depB, masterA.FileName);
        await AddPluginAsync(depC, depB.FileName); // transitive dependent of MasterA via DepB
        await AddPluginAsync(otherD);

        // Single-plugin restore plan for MasterA should advise restoring both DepB and DepC (not OtherD).
        var singlePlan = await service.PlanPluginRestoreAsync(session.RunDirectoryPath, masterA, _dataDir, ct);
        singlePlan.MasterDependentAdvisories.Count.ShouldBe(1);
        singlePlan.MasterDependentAdvisories[0].MasterPlugin.ShouldBe(masterA);
        singlePlan.MasterDependentAdvisories[0].DependentPlugins.ShouldBe([depB, depC]);

        // Whole-run restore plan includes all dependents -> zero Master-dependent advisories.
        var wholeRunPlan = await service.PlanRunRestoreAsync(session.RunDirectoryPath, _dataDir, cancellationToken: ct);
        wholeRunPlan.MasterDependentAdvisories.ShouldBeEmpty();
        wholeRunPlan.Items.Count.ShouldBe(4);

        // Mark DepB.esp ReadOnly on disk to verify continue-on-error in whole-run restore.
        var depBPath = Path.Combine(_dataDir, depB.FileName);
        File.SetAttributes(depBPath, File.GetAttributes(depBPath) | FileAttributes.ReadOnly);

        var wholeRunResult = await service.RestoreRunAsync(
            session.RunDirectoryPath,
            _dataDir,
            BackupRestoreConfirmationOptions.Default,
            cancellationToken: ct);

        wholeRunResult.Succeeded.ShouldBeFalse();
        wholeRunResult.RestoredCount.ShouldBe(3);
        wholeRunResult.FailedCount.ShouldBe(1);
        wholeRunResult.Outcomes.Single(o => o.Plugin == depB).Status.ShouldBe(BackupRestoreItemStatus.Failed);
        File.ReadAllBytes(Path.Combine(_dataDir, masterA.FileName)).ShouldBe(Encoding.UTF8.GetBytes("PRE-MasterA.esm"));
        File.ReadAllBytes(Path.Combine(_dataDir, depB.FileName)).ShouldBe(Encoding.UTF8.GetBytes("POST-DepB.esp"));
        File.ReadAllBytes(Path.Combine(_dataDir, depC.FileName)).ShouldBe(Encoding.UTF8.GetBytes("PRE-DepC.esp"));
        File.ReadAllBytes(Path.Combine(_dataDir, otherD.FileName)).ShouldBe(Encoding.UTF8.GetBytes("PRE-OtherD.esp"));
    }

    [Fact]
    public async Task RestoreRunAsync_ContinuesOnErrorWhenOneTargetFileIsExclusivelyLocked()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();

        var lockedPlugin = PluginKey.Parse("LockedFile.esp");
        var healthyPlugin = PluginKey.Parse("HealthyFile.esp");
        var session = service.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, Guid.NewGuid());

        foreach (var plugin in new[] { lockedPlugin, healthyPlugin })
        {
            var pre = Encoding.UTF8.GetBytes($"PRE-{plugin.FileName}");
            var post = Encoding.UTF8.GetBytes($"POST-{plugin.FileName}");
            var preCrc = _crc32Hasher.ComputeCrc32(pre);
            var postCrc = _crc32Hasher.ComputeCrc32(post);
            var path = WritePluginFile(_dataDir, plugin.FileName, pre);
            await session.CopyPluginForBackupAsync(plugin, path, preCrc, ct);
            await session.RecordCommittedPluginAsync(new BackupPluginEntry
            {
                PluginFileName = plugin.FileName,
                PreCleanCrc32 = preCrc,
                PostCleanCrc32 = postCrc,
                PreCleanFileSize = pre.Length,
                PostCleanFileSize = post.Length
            }, ct);
            WritePluginFile(_dataDir, plugin.FileName, post);
        }

        // Hold an exclusive OS file lock on LockedFile.esp.
        await using var exclusiveLock = new FileStream(
            Path.Combine(_dataDir, lockedPlugin.FileName),
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None);

        // ListRunsAsync should remain non-fatal even with an exclusively locked file.
        var listed = await service.ListRunsAsync(TargetGame.SkyrimSE, _dataDir, cancellationToken: ct);
        listed.Runs.Count.ShouldBe(1);
        listed.Runs[0].Plugins.Single(p => p.Entry.Plugin == lockedPlugin).DiskState.ShouldBeNull();
        listed.Runs[0].Plugins.Single(p => p.Entry.Plugin == healthyPlugin).DiskState.ShouldBe(BackupDiskState.MatchesPostClean);

        // Whole-run restore fails cleanly on LockedFile.esp and still restores HealthyFile.esp.
        var restoreResult = await service.RestoreRunAsync(session.RunDirectoryPath, _dataDir, cancellationToken: ct);
        restoreResult.Succeeded.ShouldBeFalse();
        restoreResult.RestoredCount.ShouldBe(1);
        restoreResult.FailedCount.ShouldBe(1);
        restoreResult.Outcomes.Single(o => o.Plugin == lockedPlugin).Status.ShouldBe(BackupRestoreItemStatus.Failed);
        restoreResult.Outcomes.Single(o => o.Plugin == healthyPlugin).Status.ShouldBe(BackupRestoreItemStatus.Restored);
        File.ReadAllBytes(Path.Combine(_dataDir, healthyPlugin.FileName)).ShouldBe(Encoding.UTF8.GetBytes("PRE-HealthyFile.esp"));
    }

    [Fact]
    public async Task RestoreRunAsync_StampsRestoredAtUtcForAlreadyRestoredPluginsWhenCancelledMidRun()
    {
        var ct = TestContext.Current.CancellationToken;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var first = PluginKey.Parse("First.esp");
        var second = PluginKey.Parse("Second.esp");

        var firstRestored = false;
        var cancellingMover = new DelegateAtomicFileMover((src, dst) =>
        {
            File.Move(src, dst, overwrite: true);
            if (!firstRestored && Path.GetFileName(dst).Equals(first.FileName, StringComparison.OrdinalIgnoreCase))
            {
                firstRestored = true;
                cts.Cancel();
            }
        });

        var setupService = CreateService();
        var session = setupService.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, Guid.NewGuid());
        foreach (var plugin in new[] { first, second })
        {
            var pre = Encoding.UTF8.GetBytes($"PRE-{plugin.FileName}");
            var post = Encoding.UTF8.GetBytes($"POST-{plugin.FileName}");
            var preCrc = _crc32Hasher.ComputeCrc32(pre);
            var postCrc = _crc32Hasher.ComputeCrc32(post);
            var path = WritePluginFile(_dataDir, plugin.FileName, pre);
            await session.CopyPluginForBackupAsync(plugin, path, preCrc, ct);
            await session.RecordCommittedPluginAsync(new BackupPluginEntry
            {
                PluginFileName = plugin.FileName,
                PreCleanCrc32 = preCrc,
                PostCleanCrc32 = postCrc,
                PreCleanFileSize = pre.Length,
                PostCleanFileSize = post.Length
            }, ct);
            WritePluginFile(_dataDir, plugin.FileName, post);
        }

        _timeProvider.Advance(TimeSpan.FromMinutes(15));
        var expectedStamp = _timeProvider.GetUtcNow();

        var restoreService = CreateService(atomicFileMover: cancellingMover);
        await Should.ThrowAsync<OperationCanceledException>(() =>
            restoreService.RestoreRunAsync(session.RunDirectoryPath, _dataDir, cancellationToken: cts.Token));

        var listed = await setupService.ListRunsAsync(TargetGame.SkyrimSE, _dataDir, cancellationToken: ct);
        listed.Runs[0].Manifest.Plugins.Single(p => p.Plugin == first).RestoredAtUtc.ShouldBe(expectedStamp);
        listed.Runs[0].Manifest.Plugins.Single(p => p.Plugin == second).RestoredAtUtc.ShouldBeNull();
    }

    private sealed class DelegateAtomicFileMover(Action<string, string> onMove) : IAtomicFileMover
    {
        public void MoveOverwrite(string sourceFilePath, string destinationFilePath) => onMove(sourceFilePath, destinationFilePath);
    }
}
