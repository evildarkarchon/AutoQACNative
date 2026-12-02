using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Loot;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Storage;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Storage;

public sealed class PluginCommitServiceTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly string _dataDir;
    private readonly IAppPaths _appPaths;
    private readonly PluginCrc32Hasher _crc32Hasher = new();
    private readonly FixedTimeProvider _timeProvider = new(new DateTimeOffset(2026, 12, 2, 16, 0, 0, TimeSpan.Zero));

    public PluginCommitServiceTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"CommitSvc_{Guid.NewGuid():N}");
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

    private BackupService CreateBackupService(IAtomicFileMover? atomicFileMover = null)
        => new(_appPaths, _crc32Hasher, atomicFileMover, logger: null, timeProvider: _timeProvider);

    private PluginCommitService CreateCommitService(
        IBackupService? backupService = null,
        IDiskSpaceProbe? diskSpaceProbe = null,
        IAtomicFileMover? atomicFileMover = null,
        IAppConfigRootWritabilityProbe? writabilityProbe = null)
        => new(
            _appPaths,
            backupService ?? CreateBackupService(),
            _crc32Hasher,
            diskSpaceProbe,
            atomicFileMover,
            writabilityProbe);

    [Fact]
    public async Task CommitInPlaceAsync_ExecutesStrictCopyFirstTempWriteDisposeHandlesAndAtomicMoveOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var steps = new List<string>();
        var backupService = CreateBackupService();

        var originalBytes = Encoding.UTF8.GetBytes("ORIGINAL-PLUGIN-BINARY-PAYLOAD");
        var cleanedBytes = Encoding.UTF8.GetBytes("CLEANED-PLUGIN-BINARY");
        var plugin = PluginKey.Parse("MyMod.esp");
        var targetPath = Path.Combine(_dataDir, plugin.FileName);
        await File.WriteAllBytesAsync(targetPath, originalBytes, ct);

        // Set an older pre-clean timestamp to verify natural LastWriteTime update (not restored).
        var oldTimestamp = new DateTime(2020, 1, 15, 8, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(targetPath, oldTimestamp);

        // Place an unrelated .tmp file in Data/ to ensure we never delete unrelated temp files.
        var unrelatedTmp = Path.Combine(_dataDir, "OtherTool.tmp");
        await File.WriteAllTextAsync(unrelatedTmp, "keep-me", ct);

        var session = backupService.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, Guid.NewGuid());
        var expectedBackupPath = Path.Combine(session.RunDirectoryPath, plugin.FileName);

        // Hold an active reader stream open on the target Plugin; on Windows, File.Move(overwrite: true)
        // requires the reader handle to be disposed first.
        var readerStream = new FileStream(targetPath, FileMode.Open, FileAccess.Read, FileShare.Read);

        var spyMover = new RecordingAtomicFileMover((src, dst) =>
        {
            if (dst.Equals(targetPath, StringComparison.OrdinalIgnoreCase))
            {
                File.Exists(expectedBackupPath).ShouldBeTrue();
                File.ReadAllBytes(expectedBackupPath).ShouldBe(originalBytes);
                Path.GetDirectoryName(src).ShouldBe(_dataDir);
                Path.GetFileName(src).ShouldStartWith("MyMod.esp.autoqac.tmp.");
                steps.Add("atomic-move");
            }

            File.Move(src, dst, overwrite: true);
        });

        var commitService = CreateCommitService(backupService: backupService, atomicFileMover: spyMover);

        try
        {
            var result = await commitService.CommitInPlaceAsync(
                new InPlacePluginCommitRequest
                {
                    DataDirectory = _dataDir,
                    Plugin = plugin,
                    PatchedPayload = PluginPayloadSource.FromBytes(cleanedBytes),
                    ItmRemoved = 4,
                    UdrRepaired = 1,
                    CreateBackup = true,
                    BackupSession = session,
                    SameRunCleanedMasterDependencies = [PluginKey.Parse("Dawnguard.esm")],
                    ReleaseReaderHandlesAsync = () =>
                    {
                        File.Exists(expectedBackupPath).ShouldBeTrue();
                        Directory.GetFiles(_dataDir, "MyMod.esp.autoqac.tmp.*").Length.ShouldBe(1);
                        steps.Add("release-handles");
                        readerStream.Dispose();
                        return ValueTask.CompletedTask;
                    },
                    OnEnteringNonCancellableCommit = () => steps.Add("non-cancellable-window")
                },
                ct);

            result.Status.ShouldBe(PluginCommitStatus.Committed);
            result.BackupCreated.ShouldBeTrue();
            result.BackupFilePath.ShouldBe(expectedBackupPath);
            result.PreCleanCrc32.ShouldBe(_crc32Hasher.ComputeCrc32(originalBytes));
            result.PostCleanCrc32.ShouldBe(_crc32Hasher.ComputeCrc32(cleanedBytes));
            result.PreCleanFileSize.ShouldBe(originalBytes.Length);
            result.PostCleanFileSize.ShouldBe(cleanedBytes.Length);

            steps.ShouldBe(["release-handles", "non-cancellable-window", "atomic-move"]);

            File.ReadAllBytes(targetPath).ShouldBe(cleanedBytes);
            File.GetLastWriteTimeUtc(targetPath).ShouldBeGreaterThan(oldTimestamp);
            File.ReadAllBytes(expectedBackupPath).ShouldBe(originalBytes);

            Directory.GetFiles(_dataDir, "*.autoqac.tmp.*").ShouldBeEmpty();
            File.Exists(unrelatedTmp).ShouldBeTrue();

            var listed = await backupService.ListRunsAsync(TargetGame.SkyrimSE, _dataDir, cancellationToken: ct);
            listed.Runs.Count.ShouldBe(1);
            listed.Runs[0].Manifest.Plugins.Count.ShouldBe(1);
            listed.Runs[0].Manifest.Plugins[0].ItmRemoved.ShouldBe(4);
            listed.Runs[0].Manifest.Plugins[0].UdrRepaired.ShouldBe(1);
            listed.Runs[0].Manifest.Plugins[0].CleanedMasterDependencies.ShouldBe(["Dawnguard.esm"]);
        }
        finally
        {
            readerStream.Dispose();
        }
    }

    [Fact]
    public async Task CommitInPlaceAsync_StreamsStagedFilePayloadAndPreservesExactOriginalFileNameCasing()
    {
        var ct = TestContext.Current.CancellationToken;
        var backupService = CreateBackupService();
        var commitService = CreateCommitService(backupService: backupService);

        var originalBytes = Encoding.UTF8.GetBytes("ORIGINAL-UPPER-EXT");
        var cleanedBytes = Encoding.UTF8.GetBytes("CLEANED-FROM-STAGED-FILE");
        var exactFileName = "UpperCaseMod.ESP";
        var targetPath = Path.Combine(_dataDir, exactFileName);
        await File.WriteAllBytesAsync(targetPath, originalBytes, ct);

        var stagedPayloadPath = Path.Combine(_sandboxRoot, "spilled-patched.bin");
        await File.WriteAllBytesAsync(stagedPayloadPath, cleanedBytes, ct);

        var session = backupService.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, Guid.NewGuid());

        var result = await commitService.CommitInPlaceAsync(
            new InPlacePluginCommitRequest
            {
                DataDirectory = _dataDir,
                Plugin = PluginKey.Parse(exactFileName),
                PatchedPayload = PluginPayloadSource.FromFile(stagedPayloadPath),
                ItmRemoved = 2,
                UdrRepaired = 1,
                CreateBackup = true,
                BackupSession = session
            },
            ct);

        result.Status.ShouldBe(PluginCommitStatus.Committed);
        File.ReadAllBytes(targetPath).ShouldBe(cleanedBytes);

        // Verify Backup filename and manifest.json preserve the exact original casing from disk.
        var backupFiles = Directory.GetFiles(session.RunDirectoryPath, "*.ESP");
        backupFiles.Select(Path.GetFileName).ShouldBe([exactFileName]);
        var listed = await backupService.ListRunsAsync(TargetGame.SkyrimSE, _dataDir, cancellationToken: ct);
        listed.Runs[0].Manifest.Plugins[0].PluginFileName.ShouldBe(exactFileName);
    }

    [Fact]
    public async Task CommitInPlaceAsync_SkipsBackupAndWriteWhenZeroChangesOrIdenticalCrc32()
    {
        var ct = TestContext.Current.CancellationToken;
        var backupService = CreateBackupService();
        var commitService = CreateCommitService(backupService: backupService);

        var originalBytes = Encoding.UTF8.GetBytes("CLEAN-PLUGIN-CONTENT");
        var plugin = PluginKey.Parse("AlreadyClean.esp");
        var targetPath = Path.Combine(_dataDir, plugin.FileName);
        await File.WriteAllBytesAsync(targetPath, originalBytes, ct);
        var originalTimestamp = new DateTime(2021, 5, 10, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(targetPath, originalTimestamp);

        var session = backupService.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, Guid.NewGuid());

        // Case 1: 0 ITMs and 0 UDRs -> AlreadyClean even if payload differs.
        var zeroChangeResult = await commitService.CommitInPlaceAsync(
            new InPlacePluginCommitRequest
            {
                DataDirectory = _dataDir,
                Plugin = plugin,
                PatchedPayload = PluginPayloadSource.FromBytes(Encoding.UTF8.GetBytes("DIFFERENT-BUT-ZERO-CHANGES")),
                ItmRemoved = 0,
                UdrRepaired = 0,
                CreateBackup = true,
                BackupSession = session
            },
            ct);

        zeroChangeResult.Status.ShouldBe(PluginCommitStatus.AlreadyClean);
        zeroChangeResult.BackupCreated.ShouldBeFalse();
        Directory.Exists(session.RunDirectoryPath).ShouldBeFalse();
        File.ReadAllBytes(targetPath).ShouldBe(originalBytes);
        File.GetLastWriteTimeUtc(targetPath).ShouldBe(originalTimestamp);

        // Case 2: Non-zero ITM/UDR counts, but patched bytes match original CRC-32 -> AlreadyClean.
        var identicalCrcResult = await commitService.CommitInPlaceAsync(
            new InPlacePluginCommitRequest
            {
                DataDirectory = _dataDir,
                Plugin = plugin,
                PatchedPayload = PluginPayloadSource.FromBytes(originalBytes),
                ItmRemoved = 2,
                UdrRepaired = 0,
                CreateBackup = true,
                BackupSession = session
            },
            ct);

        identicalCrcResult.Status.ShouldBe(PluginCommitStatus.AlreadyClean);
        identicalCrcResult.BackupCreated.ShouldBeFalse();
        identicalCrcResult.PreCleanCrc32.ShouldBe(identicalCrcResult.PostCleanCrc32);
        Directory.Exists(session.RunDirectoryPath).ShouldBeFalse();
        File.GetLastWriteTimeUtc(targetPath).ShouldBe(originalTimestamp);
    }

    [Fact]
    public async Task CommitInPlaceAsync_WhenBackupDisabled_CommitsWithoutCreatingBackup()
    {
        var ct = TestContext.Current.CancellationToken;
        var backupService = CreateBackupService();
        var commitService = CreateCommitService(backupService: backupService);

        var originalBytes = Encoding.UTF8.GetBytes("ORIGINAL-NO-BACKUP");
        var cleanedBytes = Encoding.UTF8.GetBytes("CLEANED-NO-BACKUP");
        var plugin = PluginKey.Parse("NoBackupMod.esp");
        var targetPath = Path.Combine(_dataDir, plugin.FileName);
        await File.WriteAllBytesAsync(targetPath, originalBytes, ct);

        var result = await commitService.CommitInPlaceAsync(
            new InPlacePluginCommitRequest
            {
                DataDirectory = _dataDir,
                Plugin = plugin,
                PatchedPayload = PluginPayloadSource.FromBytes(cleanedBytes),
                ItmRemoved = 1,
                UdrRepaired = 0,
                CreateBackup = false
            },
            ct);

        result.Status.ShouldBe(PluginCommitStatus.Committed);
        result.BackupCreated.ShouldBeFalse();
        result.BackupFilePath.ShouldBeNull();
        File.ReadAllBytes(targetPath).ShouldBe(cleanedBytes);
        (await backupService.ListRunsAsync(TargetGame.SkyrimSE, cancellationToken: ct)).Runs.ShouldBeEmpty();
    }

    [Fact]
    public async Task CommitInPlaceAsync_FailsCleanlyOnReadOnlyTargetWithoutClearingAttributeOrMutatingDisk()
    {
        var ct = TestContext.Current.CancellationToken;
        var backupService = CreateBackupService();
        var commitService = CreateCommitService(backupService: backupService);

        var originalBytes = Encoding.UTF8.GetBytes("READONLY-ORIGINAL");
        var cleanedBytes = Encoding.UTF8.GetBytes("READONLY-CLEANED");
        var plugin = PluginKey.Parse("Locked.esp");
        var targetPath = Path.Combine(_dataDir, plugin.FileName);
        await File.WriteAllBytesAsync(targetPath, originalBytes, ct);
        File.SetAttributes(targetPath, File.GetAttributes(targetPath) | FileAttributes.ReadOnly);

        var session = backupService.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, Guid.NewGuid());

        var result = await commitService.CommitInPlaceAsync(
            new InPlacePluginCommitRequest
            {
                DataDirectory = _dataDir,
                Plugin = plugin,
                PatchedPayload = PluginPayloadSource.FromBytes(cleanedBytes),
                ItmRemoved = 1,
                UdrRepaired = 0,
                CreateBackup = true,
                BackupSession = session
            },
            ct);

        result.Status.ShouldBe(PluginCommitStatus.Failed);
        result.ErrorMessage.ShouldNotBeNullOrWhiteSpace();
        result.ErrorMessage.ShouldContain("ReadOnly", Case.Insensitive);
        result.BackupCreated.ShouldBeFalse();

        (File.GetAttributes(targetPath) & FileAttributes.ReadOnly).ShouldNotBe(default(FileAttributes));
        File.ReadAllBytes(targetPath).ShouldBe(originalBytes);
        Directory.Exists(session.RunDirectoryPath).ShouldBeFalse();
        Directory.GetFiles(_dataDir, "*.autoqac.tmp.*").ShouldBeEmpty();
    }

    [Fact]
    public async Task CommitInPlaceAsync_FailsCleanlyWhenFreeDiskSpaceIsInsufficientForPluginWrite()
    {
        var ct = TestContext.Current.CancellationToken;
        var backupService = CreateBackupService();

        var originalBytes = new byte[4096];
        Array.Fill(originalBytes, (byte)0x11);
        var cleanedBytes = new byte[4096];
        Array.Fill(cleanedBytes, (byte)0x22);

        // Same volume holds Data/ and BackupRoot: needs 4096 (backup) + 4096 (temp) = 8192 bytes.
        var tightDiskProbe = new FakeDiskSpaceProbe(volumeKey: "VOL1:", freeBytes: 6000);
        var commitService = CreateCommitService(backupService: backupService, diskSpaceProbe: tightDiskProbe);

        var plugin = PluginKey.Parse("BigMod.esp");
        var targetPath = Path.Combine(_dataDir, plugin.FileName);
        await File.WriteAllBytesAsync(targetPath, originalBytes, ct);
        var session = backupService.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, Guid.NewGuid());

        var result = await commitService.CommitInPlaceAsync(
            new InPlacePluginCommitRequest
            {
                DataDirectory = _dataDir,
                Plugin = plugin,
                PatchedPayload = PluginPayloadSource.FromBytes(cleanedBytes),
                ItmRemoved = 1,
                UdrRepaired = 0,
                CreateBackup = true,
                BackupSession = session
            },
            ct);

        result.Status.ShouldBe(PluginCommitStatus.Failed);
        result.ErrorMessage.ShouldNotBeNullOrWhiteSpace();
        result.ErrorMessage.ShouldContain("disk space", Case.Insensitive);
        File.ReadAllBytes(targetPath).ShouldBe(originalBytes);
        Directory.Exists(session.RunDirectoryPath).ShouldBeFalse();
        Directory.GetFiles(_dataDir, "*.autoqac.tmp.*").ShouldBeEmpty();
    }

    [Fact]
    public async Task CommitInPlaceAsync_RecoversOriginalFromVerifiedBackupWhenAtomicReplaceCompromisesTarget()
    {
        var ct = TestContext.Current.CancellationToken;
        var backupService = CreateBackupService();

        var originalBytes = Encoding.UTF8.GetBytes("ORIGINAL-INTACT-DATA");
        var cleanedBytes = Encoding.UTF8.GetBytes("CLEANED-REPLACEMENT");
        var plugin = PluginKey.Parse("RecoverMe.esp");
        var targetPath = Path.Combine(_dataDir, plugin.FileName);
        await File.WriteAllBytesAsync(targetPath, originalBytes, ct);

        var session = backupService.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, Guid.NewGuid());
        var firstTargetMoveFailed = false;

        var faultInjectingMover = new RecordingAtomicFileMover((src, dst) =>
        {
            if (!firstTargetMoveFailed && dst.Equals(targetPath, StringComparison.OrdinalIgnoreCase))
            {
                firstTargetMoveFailed = true;
                File.WriteAllBytes(targetPath, Encoding.UTF8.GetBytes("CORRUPT"));
                throw new IOException("Simulated replace failure after target compromise.");
            }

            File.Move(src, dst, overwrite: true);
        });

        var commitService = CreateCommitService(backupService: backupService, atomicFileMover: faultInjectingMover);

        var result = await commitService.CommitInPlaceAsync(
            new InPlacePluginCommitRequest
            {
                DataDirectory = _dataDir,
                Plugin = plugin,
                PatchedPayload = PluginPayloadSource.FromBytes(cleanedBytes),
                ItmRemoved = 3,
                UdrRepaired = 0,
                CreateBackup = true,
                BackupSession = session
            },
            ct);

        result.Status.ShouldBe(PluginCommitStatus.Failed);
        result.RecoveredOriginalFromBackup.ShouldBeTrue();
        result.BackupCreated.ShouldBeFalse();
        result.ErrorMessage.ShouldNotBeNullOrWhiteSpace();

        // Target was automatically recovered from the verified Backup, with no stray temp files
        // and no orphaned unindexed backup folder causing false warnings in ListRunsAsync.
        File.ReadAllBytes(targetPath).ShouldBe(originalBytes);
        Directory.GetFiles(_dataDir, "*.autoqac.tmp.*").ShouldBeEmpty();
        Directory.GetFiles(_dataDir, "*.autoqac.recover.tmp.*").ShouldBeEmpty();
        Directory.Exists(session.RunDirectoryPath).ShouldBeFalse();

        var listed = await backupService.ListRunsAsync(TargetGame.SkyrimSE, _dataDir, cancellationToken: ct);
        listed.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task CommitInPlaceAsync_CleansTempFileAndDiscardsUncommittedBackupOnMidCommitCancellation()
    {
        var ct = TestContext.Current.CancellationToken;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var originalBytes = Encoding.UTF8.GetBytes("ORIGINAL-BEFORE-CANCEL");
        var cleanedBytes = Encoding.UTF8.GetBytes("CLEANED-CANCELLED");
        var plugin = PluginKey.Parse("CancelMe.esp");
        var targetPath = Path.Combine(_dataDir, plugin.FileName);
        await File.WriteAllBytesAsync(targetPath, originalBytes, ct);
        var unrelatedTmp = Path.Combine(_dataDir, "External.tmp");
        await File.WriteAllTextAsync(unrelatedTmp, "leave-intact", ct);

        var backupMoved = false;
        var cancellingMover = new RecordingAtomicFileMover((src, dst) =>
        {
            File.Move(src, dst, overwrite: true);
            if (!backupMoved)
            {
                backupMoved = true;
                cts.Cancel();
            }
        });

        var backupService = CreateBackupService(atomicFileMover: cancellingMover);
        var commitService = CreateCommitService(backupService: backupService, atomicFileMover: cancellingMover);
        var session = backupService.BeginRunBackupSession(TargetGame.SkyrimSE, _dataDir, Guid.NewGuid());

        await Should.ThrowAsync<OperationCanceledException>(() =>
            commitService.CommitInPlaceAsync(
                new InPlacePluginCommitRequest
                {
                    DataDirectory = _dataDir,
                    Plugin = plugin,
                    PatchedPayload = PluginPayloadSource.FromBytes(cleanedBytes),
                    ItmRemoved = 1,
                    UdrRepaired = 0,
                    CreateBackup = true,
                    BackupSession = session
                },
                cts.Token));

        backupMoved.ShouldBeTrue();
        File.ReadAllBytes(targetPath).ShouldBe(originalBytes);
        Directory.GetFiles(_dataDir, "*.autoqac.tmp.*").ShouldBeEmpty();
        Directory.Exists(session.RunDirectoryPath).ShouldBeFalse();
        File.Exists(unrelatedTmp).ShouldBeTrue();
    }

    [Fact]
    public void ValidateRunStoragePreFlight_EnforcesSinglePluginFloorContainmentWritabilityMissingDataAndBackupInsideDataWarning()
    {
        var modA = PluginKey.Parse("ModA.esp");
        var modB = PluginKey.Parse("ModB.esp");
        var modC = PluginKey.Parse("ModC.esp");
        File.WriteAllBytes(Path.Combine(_dataDir, modA.FileName), new byte[10 * 1024]);
        File.WriteAllBytes(Path.Combine(_dataDir, modB.FileName), new byte[20 * 1024]);
        File.WriteAllBytes(Path.Combine(_dataDir, modC.FileName), new byte[30 * 1024]);

        const long largest = 30 * 1024;
        const long total = 60 * 1024;
        const long floor = largest + PluginCommitService.SinglePluginFloorOverheadBytes;

        // 1. Below single-Plugin floor (largest + 64 MiB) -> hard-fail.
        var belowFloorService = CreateCommitService(
            diskSpaceProbe: new FakeDiskSpaceProbe("C:\\", floor - 1));
        var belowFloor = belowFloorService.ValidateRunStoragePreFlight(new RunStoragePreFlightRequest
        {
            TargetGame = TargetGame.SkyrimSE,
            DataDirectory = _dataDir,
            QueuedPlugins = [modA, modB, modC],
            CreateBackup = true
        });
        belowFloor.IsValid.ShouldBeFalse();
        belowFloor.HardErrors.ShouldContain(e => e.Contains("space", StringComparison.OrdinalIgnoreCase));
        belowFloor.LargestQueuedPluginBytes.ShouldBe(largest);
        belowFloor.TotalQueuedPluginBytes.ShouldBe(total);

        // 2. BackupRoot configured inside Data/ -> non-blocking warning.
        var backupInsideDataDir = Path.Combine(_dataDir, "MyBackups");
        var generousService = CreateCommitService(
            diskSpaceProbe: new FakeDiskSpaceProbe("C:\\", 10L * 1024 * 1024 * 1024));
        var insideDataResult = generousService.ValidateRunStoragePreFlight(new RunStoragePreFlightRequest
        {
            TargetGame = TargetGame.SkyrimSE,
            DataDirectory = _dataDir,
            QueuedPlugins = [modA, modB, modC],
            CreateBackup = true,
            BackupRootOverride = backupInsideDataDir
        });
        insideDataResult.IsValid.ShouldBeTrue();
        insideDataResult.Warnings.ShouldContain(w => w.Message.Contains("Data", StringComparison.OrdinalIgnoreCase));

        // 3. Alternate Output Directory equal to or inside Data/ -> hard-fail.
        var altInsideData = generousService.ValidateRunStoragePreFlight(new RunStoragePreFlightRequest
        {
            TargetGame = TargetGame.SkyrimSE,
            DataDirectory = _dataDir,
            QueuedPlugins = [modA],
            AlternateOutputDirectory = Path.Combine(_dataDir, "CleanedOut")
        });
        altInsideData.IsValid.ShouldBeFalse();
        altInsideData.HardErrors.ShouldContain(e => e.Contains("Alternate Output Directory", StringComparison.OrdinalIgnoreCase));

        // 4. Nonexistent Data/ directory -> hard-fail without silently creating the folder.
        var missingDataDir = Path.Combine(_sandboxRoot, "NonExistentGame", "Data");
        var missingDataResult = generousService.ValidateRunStoragePreFlight(new RunStoragePreFlightRequest
        {
            TargetGame = TargetGame.SkyrimSE,
            DataDirectory = missingDataDir,
            QueuedPlugins = [modA],
            CreateBackup = true
        });
        missingDataResult.IsValid.ShouldBeFalse();
        missingDataResult.HardErrors.ShouldContain(e => e.Contains("does not exist", StringComparison.OrdinalIgnoreCase));
        Directory.Exists(missingDataDir).ShouldBeFalse();

        // 5. Unwritable target root -> hard-fail.
        var unwritableService = CreateCommitService(
            diskSpaceProbe: new FakeDiskSpaceProbe("C:\\", 10L * 1024 * 1024 * 1024),
            writabilityProbe: new ThrowingWritabilityProbe(new UnauthorizedAccessException("Access denied.")));
        var unwritable = unwritableService.ValidateRunStoragePreFlight(new RunStoragePreFlightRequest
        {
            TargetGame = TargetGame.SkyrimSE,
            DataDirectory = _dataDir,
            QueuedPlugins = [modA],
            CreateBackup = true
        });
        unwritable.IsValid.ShouldBeFalse();
        unwritable.HardErrors.ShouldContain(e => e.Contains("writable", StringComparison.OrdinalIgnoreCase));

        // 6. Dry Run skips writability and free-space hard failures.
        var dryRunResult = unwritableService.ValidateRunStoragePreFlight(new RunStoragePreFlightRequest
        {
            TargetGame = TargetGame.SkyrimSE,
            DataDirectory = _dataDir,
            QueuedPlugins = [modA],
            IsDryRun = true
        });
        dryRunResult.IsValid.ShouldBeTrue();
    }

    [Fact]
    public void ValidateRunStoragePreFlight_EmitsNonBlockingWarningWhenFreeSpaceIsBetweenFloorAndWorstCaseTotal()
    {
        var plugins = new List<PluginKey>();
        for (var i = 0; i < 5; i++)
        {
            var plugin = PluginKey.Parse($"LargeMod{i}.esp");
            plugins.Add(plugin);
            var path = Path.Combine(_dataDir, plugin.FileName);
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            fs.SetLength(20L * 1024 * 1024); // 20 MiB each -> largest = 20 MiB, total = 100 MiB
        }

        // Single-Plugin floor = 20 MiB + 64 MiB = 84 MiB; worst-case same-volume total = 120 MiB.
        var service = CreateCommitService(
            diskSpaceProbe: new FakeDiskSpaceProbe("C:\\", 90L * 1024 * 1024));

        var result = service.ValidateRunStoragePreFlight(new RunStoragePreFlightRequest
        {
            TargetGame = TargetGame.SkyrimSE,
            DataDirectory = _dataDir,
            QueuedPlugins = plugins,
            CreateBackup = true
        });

        result.IsValid.ShouldBeTrue();
        result.HardErrors.ShouldBeEmpty();
        result.Warnings.ShouldContain(w => w.Message.Contains("space", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class FakeDiskSpaceProbe : IDiskSpaceProbe
    {
        private readonly Func<string, string?> _volumeResolver;
        private readonly Func<string, long?> _spaceResolver;

        public FakeDiskSpaceProbe(string volumeKey, long freeBytes)
            : this(_ => volumeKey, _ => freeBytes)
        {
        }

        public FakeDiskSpaceProbe(Func<string, string?> volumeResolver, Func<string, long?> spaceResolver)
        {
            _volumeResolver = volumeResolver;
            _spaceResolver = spaceResolver;
        }

        public string? GetVolumeKey(string path) => _volumeResolver(path);
        public long? TryGetAvailableFreeSpaceBytes(string path) => _spaceResolver(path);
    }

    private sealed class ThrowingWritabilityProbe(Exception exception) : IAppConfigRootWritabilityProbe
    {
        public void EnsureWritable(string directoryPath) => throw exception;
    }

    private sealed class RecordingAtomicFileMover(Action<string, string> onMove) : IAtomicFileMover
    {
        public void MoveOverwrite(string sourceFilePath, string destinationFilePath)
            => onMove(sourceFilePath, destinationFilePath);
    }
}
