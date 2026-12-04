using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Loot;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using AutoQACNative.Core.Storage;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.ViewModels;

public sealed class BackupsViewModelTests : IDisposable
{
    private readonly string _sandboxRoot;

    public BackupsViewModelTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"BackupsVm_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_sandboxRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }
    [Fact]
    public void RestoreDialogViewModel_IntegrityFailure_BlocksRestoreAndListsCorruptBackupDetails()
    {
        var plugin = PluginKey.Parse("BrokenMod.esp");
        var entry = CreatePluginEntry("BrokenMod.esp", preCrc: 0x11111111, postCrc: 0x22222222);
        var integrityWarning = new BackupRestoreWarning(
            BackupRestoreWarningKind.BackupIntegrityFailed,
            plugin,
            "Backup file 'BrokenMod.esp' failed CRC-32 integrity verification (expected 0x11111111, found 0xDEADBEEF). Restore aborted to protect Data/.",
            ExpectedCrc32: 0x11111111,
            ActualCrc32: 0xDEADBEEF);

        var plan = new BackupRestorePlan(
            RunDirectoryPath: @"C:\Backups\SkyrimSE\2026-12-03_10-00-00_abcd1234",
            Manifest: CreateManifest([entry]),
            ActiveDataDirectory: @"C:\Games\SkyrimSE\Data",
            IsDataPathMismatch: false,
            Items:
            [
                new BackupRestorePlanItem(
                    entry,
                    @"C:\Backups\SkyrimSE\2026-12-03_10-00-00_abcd1234\BrokenMod.esp",
                    @"C:\Games\SkyrimSE\Data\BrokenMod.esp",
                    BackupIntegrityValid: false,
                    ActualBackupCrc32: 0xDEADBEEF,
                    DiskState: BackupDiskState.MatchesPostClean,
                    CurrentDiskCrc32: 0x22222222,
                    Warnings: [integrityWarning])
            ],
            Warnings: [integrityWarning],
            MasterDependentAdvisories: []);

        var dialogVm = new BackupRestoreDialogViewModel(new BackupRestoreDialogRequest(plan, IsSinglePluginRestore: true));

        dialogVm.CanRestoreAny.ShouldBeFalse();
        dialogVm.HasIntegrityFailures.ShouldBeTrue();
        dialogVm.DialogTitle.ShouldBe("Backup Restore Blocked");
        dialogVm.IntegrityFailureMessages.Count.ShouldBe(1);
        dialogVm.IntegrityFailureMessages[0].ShouldContain("0x11111111");
        dialogVm.IntegrityFailureMessages[0].ShouldContain("0xDEADBEEF");
        dialogVm.HasBatchedWarnings.ShouldBeFalse();
    }

    [Fact]
    public void RestoreDialogViewModel_BatchesPathMismatchMissingTargetAndCrcDriftWarningsIntoSingleDialog()
    {
        var driftedPlugin = PluginKey.Parse("Drifted.esp");
        var missingPlugin = PluginKey.Parse("Missing.esp");
        var driftedEntry = CreatePluginEntry("Drifted.esp", preCrc: 0x10000001, postCrc: 0x10000002);
        var missingEntry = CreatePluginEntry("Missing.esp", preCrc: 0x20000001, postCrc: 0x20000002);

        var pathMismatch = new BackupRestoreWarning(
            BackupRestoreWarningKind.DataPathMismatch,
            Plugin: null,
            Message: @"Active Data directory 'D:\Other\Data' differs from Backup source 'C:\Games\SkyrimSE\Data'.");
        var driftWarning = new BackupRestoreWarning(
            BackupRestoreWarningKind.Crc32Drift,
            driftedPlugin,
            "Target Plugin 'Drifted.esp' has been externally modified on disk.");
        var missingWarning = new BackupRestoreWarning(
            BackupRestoreWarningKind.TargetFileMissing,
            missingPlugin,
            @"Target Plugin 'Missing.esp' does not currently exist in 'D:\Other\Data'.");

        var plan = new BackupRestorePlan(
            RunDirectoryPath: @"C:\Backups\SkyrimSE\Run1",
            Manifest: CreateManifest([driftedEntry, missingEntry]),
            ActiveDataDirectory: @"D:\Other\Data",
            IsDataPathMismatch: true,
            Items:
            [
                new BackupRestorePlanItem(
                    driftedEntry,
                    @"C:\Backups\SkyrimSE\Run1\Drifted.esp",
                    @"D:\Other\Data\Drifted.esp",
                    BackupIntegrityValid: true,
                    ActualBackupCrc32: 0x10000001,
                    DiskState: BackupDiskState.Crc32Drift,
                    CurrentDiskCrc32: 0x99999999,
                    Warnings: [pathMismatch with { Plugin = driftedPlugin }, driftWarning]),
                new BackupRestorePlanItem(
                    missingEntry,
                    @"C:\Backups\SkyrimSE\Run1\Missing.esp",
                    @"D:\Other\Data\Missing.esp",
                    BackupIntegrityValid: true,
                    ActualBackupCrc32: 0x20000001,
                    DiskState: BackupDiskState.FileMissing,
                    CurrentDiskCrc32: null,
                    Warnings: [pathMismatch with { Plugin = missingPlugin }, missingWarning])
            ],
            Warnings: [pathMismatch, driftWarning, missingWarning],
            MasterDependentAdvisories: []);

        var dialogVm = new BackupRestoreDialogViewModel(new BackupRestoreDialogRequest(plan, IsSinglePluginRestore: false));

        dialogVm.CanRestoreAny.ShouldBeTrue();
        dialogVm.RequiresWarningConfirmation.ShouldBeTrue();
        dialogVm.HasBatchedWarnings.ShouldBeTrue();
        dialogVm.BatchedWarningMessages.Count.ShouldBe(3); // Path mismatch deduplicated + drift + missing
        dialogVm.PrimaryButtonText.ShouldBe("Restore Anyway");

        var options = dialogVm.BuildConfirmationOptions();
        options.AllowDataPathMismatch.ShouldBeTrue();
        options.AllowMissingTarget.ShouldBeTrue();
        options.AllowOverwriteDrifted.ShouldBeTrue();
    }

    [Fact]
    public void RestoreDialogViewModel_MasterDependentCheckbox_TogglesEffectivePlanWarningsAndSelectedPlugins()
    {
        var masterKey = PluginKey.Parse("MasterA.esm");
        var depKey = PluginKey.Parse("ChildB.esp");
        var masterEntry = CreatePluginEntry("MasterA.esm", preCrc: 0x11110001, postCrc: 0x11110002);
        var depEntry = CreatePluginEntry(
            "ChildB.esp",
            preCrc: 0x22220001,
            postCrc: 0x22220002,
            cleanedMasters: ["MasterA.esm"]);
        var manifest = CreateManifest([masterEntry, depEntry]);

        var masterItem = new BackupRestorePlanItem(
            masterEntry,
            @"C:\Backups\SkyrimSE\Run1\MasterA.esm",
            @"C:\Games\SkyrimSE\Data\MasterA.esm",
            BackupIntegrityValid: true,
            ActualBackupCrc32: 0x11110001,
            DiskState: BackupDiskState.MatchesPostClean,
            CurrentDiskCrc32: 0x11110002,
            Warnings: []);

        var depDriftWarning = new BackupRestoreWarning(
            BackupRestoreWarningKind.Crc32Drift,
            depKey,
            "Target Plugin 'ChildB.esp' has been externally modified on disk.");

        var depItem = new BackupRestorePlanItem(
            depEntry,
            @"C:\Backups\SkyrimSE\Run1\ChildB.esp",
            @"C:\Games\SkyrimSE\Data\ChildB.esp",
            BackupIntegrityValid: true,
            ActualBackupCrc32: 0x22220001,
            DiskState: BackupDiskState.Crc32Drift,
            CurrentDiskCrc32: 0x99999999,
            Warnings: [depDriftWarning]);

        var advisory = new BackupMasterDependentAdvisory(
            masterKey,
            [depKey],
            "Restoring Master 'MasterA.esm' may affect same-run cleaned dependent Plugin(s): ChildB.esp.");

        var primaryPlan = new BackupRestorePlan(
            @"C:\Backups\SkyrimSE\Run1",
            manifest,
            @"C:\Games\SkyrimSE\Data",
            IsDataPathMismatch: false,
            Items: [masterItem],
            Warnings: [],
            MasterDependentAdvisories: [advisory]);

        var expandedPlan = new BackupRestorePlan(
            @"C:\Backups\SkyrimSE\Run1",
            manifest,
            @"C:\Games\SkyrimSE\Data",
            IsDataPathMismatch: false,
            Items: [masterItem, depItem],
            Warnings: [depDriftWarning],
            MasterDependentAdvisories: []);

        var dialogVm = new BackupRestoreDialogViewModel(
            new BackupRestoreDialogRequest(primaryPlan, IsSinglePluginRestore: true, ExpandedDependentsPlan: expandedPlan));

        // Default: checkbox unchecked (non-blocking), restores only MasterA.esm with no drift warnings
        dialogVm.HasMasterDependentAdvisory.ShouldBeTrue();
        dialogVm.IncludeMasterDependents.ShouldBeFalse();
        dialogVm.MasterDependentCheckboxLabel.ShouldContain("ChildB.esp");
        dialogVm.RequiresWarningConfirmation.ShouldBeFalse();
        dialogVm.HasBatchedWarnings.ShouldBeFalse();
        dialogVm.PrimaryButtonText.ShouldBe("Restore Backup");
        dialogVm.BuildSelectedPlugins().ShouldBe([masterKey]);
        dialogVm.BuildConfirmationOptions().AllowOverwriteDrifted.ShouldBeFalse();

        // Check the Master-dependent checkbox: live-switches to expandedPlan and surfaces ChildB.esp drift warning
        dialogVm.IncludeMasterDependents = true;

        dialogVm.EffectivePlan.ShouldBeSameAs(expandedPlan);
        dialogVm.RequiresWarningConfirmation.ShouldBeTrue();
        dialogVm.HasBatchedWarnings.ShouldBeTrue();
        dialogVm.BatchedWarningMessages.Single().ShouldContain("ChildB.esp");
        dialogVm.PrimaryButtonText.ShouldBe("Restore Anyway");

        var confirmed = dialogVm.BuildConfirmedResult();
        confirmed.IncludeMasterDependents.ShouldBeTrue();
        confirmed.SelectedPlugins.ShouldBe([masterKey, depKey]);
        confirmed.ConfirmationOptions.AllowOverwriteDrifted.ShouldBeTrue();
    }

    [Fact]
    public async Task LoadBackupsAsync_PopulatesDirectoryRetentionDiskUsageDiskStatesAndWarnings()
    {
        var ct = TestContext.Current.CancellationToken;
        var backupService = Substitute.For<IBackupService>();
        var shellService = Substitute.For<IPlatformShellService>();
        var settingsService = new InMemorySettingsService(new AppSettings
        {
            BackupEnabled = true,
            BackupRetentionCount = 5
        });

        var runDir = @"C:\Backups\SkyrimSE\2026-12-03_10-00-00_abcd1234";
        var dataDir = @"C:\Games\SkyrimSE\Data";
        var entries = new[]
        {
            CreatePluginEntry("PreClean.esp", 0x10000001, 0x10000002),
            CreatePluginEntry("PostClean.esp", 0x20000001, 0x20000002),
            CreatePluginEntry("Drifted.esp", 0x30000001, 0x30000002),
            CreatePluginEntry("Missing.esp", 0x40000001, 0x40000002)
        };
        var runInfo = new BackupRunInfo(
            RunDirectoryPath: runDir,
            FolderName: "2026-12-03_10-00-00_abcd1234",
            Manifest: CreateManifest(entries, dataPath: dataDir),
            TotalSizeBytes: 2_500_000,
            Plugins:
            [
                new BackupPluginStatus(entries[0], Path.Combine(runDir, "PreClean.esp"), true, BackupDiskState.MatchesPreClean, 0x10000001),
                new BackupPluginStatus(entries[1], Path.Combine(runDir, "PostClean.esp"), true, BackupDiskState.MatchesPostClean, 0x20000002),
                new BackupPluginStatus(entries[2], Path.Combine(runDir, "Drifted.esp"), true, BackupDiskState.Crc32Drift, 0x99999999),
                new BackupPluginStatus(entries[3], Path.Combine(runDir, "Missing.esp"), true, BackupDiskState.FileMissing, null)
            ]);
        var warning = new BackupRunWarning(
            @"C:\Backups\SkyrimSE\corrupt_folder",
            "corrupt_folder",
            "manifest.json is corrupt");

        backupService.ListRunsAsync(TargetGame.SkyrimSE, dataDir, null, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BackupRunListResult(
                TargetGame.SkyrimSE,
                @"C:\Backups\SkyrimSE",
                [runInfo],
                TotalDiskUsageBytes: 2_621_440,
                Warnings: [warning])));
        backupService.IsBackupRootInsideDataDirectory(dataDir, null).Returns(false);

        var sut = new BackupsViewModel(
            backupService: backupService,
            platformShellService: shellService,
            settingsService: settingsService);

        await sut.LoadBackupsAsync(TargetGame.SkyrimSE, dataDir, cancellationToken: ct);

        sut.HasContent.ShouldBeTrue();
        sut.ShowEmptyState.ShouldBeFalse();
        sut.BackupDirectoryPath.ShouldBe(@"C:\Backups\SkyrimSE");
        sut.RunCount.ShouldBe(1);
        sut.TotalPluginBackupCount.ShouldBe(4);
        sut.TotalDiskUsageBytes.ShouldBe(2_621_440);
        sut.FormattedTotalDiskUsage.ShouldBe("2.5 MB");
        sut.RetentionPolicySummary.ShouldBe("Keep last 5 Backups per Plugin");
        sut.HasWarnings.ShouldBeTrue();
        sut.Warnings.Single().FolderName.ShouldBe("corrupt_folder");
        sut.Runs.Single().Plugins.Select(static p => p.DiskState).ShouldBe(
        [
            BackupDiskState.MatchesPreClean,
            BackupDiskState.MatchesPostClean,
            BackupDiskState.Crc32Drift,
            BackupDiskState.FileMissing
        ]);

        // Open Backup Folder delegates to IPlatformShellService
        sut.OpenBackupFolderCommand.CanExecute(null).ShouldBeTrue();
        sut.OpenBackupFolderCommand.Execute(null);
        shellService.Received(1).OpenFolder(@"C:\Backups\SkyrimSE");

        // Unlimited & disabled retention summaries
        sut.ApplySettings(new AppSettings { BackupEnabled = true, BackupRetentionCount = null });
        sut.RetentionPolicySummary.ShouldBe("Keep Unlimited Backups per Plugin");

        sut.ApplySettings(new AppSettings { BackupEnabled = false, BackupRetentionCount = 5 });
        sut.RetentionPolicySummary.ShouldBe("In-place Backups disabled");
    }

    [Fact]
    public async Task SetRunActive_LocksDestructiveAndRestoreCommandsWhileRunIsActive()
    {
        var ct = TestContext.Current.CancellationToken;
        var backupService = Substitute.For<IBackupService>();
        var dataDir = @"C:\Games\SkyrimSE\Data";
        var runDir = @"C:\Backups\SkyrimSE\Run1";
        var entry = CreatePluginEntry("ModA.esp", 0x11111111, 0x22222222);
        var runInfo = new BackupRunInfo(
            runDir,
            "Run1",
            CreateManifest([entry], dataPath: dataDir),
            TotalSizeBytes: 4096,
            Plugins: [new BackupPluginStatus(entry, Path.Combine(runDir, "ModA.esp"), true, BackupDiskState.MatchesPostClean, 0x22222222)]);

        backupService.ListRunsAsync(TargetGame.SkyrimSE, dataDir, null, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BackupRunListResult(TargetGame.SkyrimSE, @"C:\Backups\SkyrimSE", [runInfo], 4096, [])));

        var sut = new BackupsViewModel(backupService: backupService);
        await sut.LoadBackupsAsync(TargetGame.SkyrimSE, dataDir, cancellationToken: ct);

        var runVm = sut.Runs.Single();
        var pluginVm = runVm.Plugins.Single();

        // Enabled while idle
        sut.ClearAllCommand.CanExecute(null).ShouldBeTrue();
        sut.DeleteRunCommand.CanExecute(runVm).ShouldBeTrue();
        sut.UndoRunCommand.CanExecute(runVm).ShouldBeTrue();
        sut.RestorePluginCommand.CanExecute(pluginVm).ShouldBeTrue();
        sut.RefreshCommand.CanExecute(null).ShouldBeTrue();

        // Active run locks all destructive/restore actions
        sut.SetRunActive(true);
        sut.IsRunActive.ShouldBeTrue();
        sut.ClearAllCommand.CanExecute(null).ShouldBeFalse();
        sut.DeleteRunCommand.CanExecute(runVm).ShouldBeFalse();
        sut.UndoRunCommand.CanExecute(runVm).ShouldBeFalse();
        sut.RestorePluginCommand.CanExecute(pluginVm).ShouldBeFalse();
        sut.RefreshCommand.CanExecute(null).ShouldBeFalse();

        // Completing run re-enables actions
        sut.SetRunActive(false);
        sut.IsRunActive.ShouldBeFalse();
        sut.ClearAllCommand.CanExecute(null).ShouldBeTrue();
        sut.DeleteRunCommand.CanExecute(runVm).ShouldBeTrue();
        sut.UndoRunCommand.CanExecute(runVm).ShouldBeTrue();
        sut.RestorePluginCommand.CanExecute(pluginVm).ShouldBeTrue();
        sut.RefreshCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public async Task DeleteRunAndClearAll_AreConfirmationGatedAndReloadStateAndRaiseBackupsChanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var (backupService, hasher, dataDir) = CreateRealBackupSandbox();
        await SeedBackupRunAsync(backupService, hasher, dataDir, TargetGame.SkyrimSE,
            [("ModA.esp", "pre-A", "post-A", [])], ct);
        await SeedBackupRunAsync(backupService, hasher, dataDir, TargetGame.SkyrimSE,
            [("ModB.esp", "pre-B", "post-B", [])], ct);

        var confirmDecisions = new Queue<bool>([false, true, false, true]);
        var confirmRequests = new List<BackupsConfirmationRequest>();
        var interaction = Substitute.For<IBackupsInteractionService>();
        interaction.ConfirmAsync(Arg.Any<BackupsConfirmationRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                confirmRequests.Add(call.ArgAt<BackupsConfirmationRequest>(0));
                return Task.FromResult(confirmDecisions.Dequeue());
            });

        var uia = new UiaAnnouncementService(TimeSpan.Zero);
        var sut = new BackupsViewModel(
            backupService: backupService,
            uiaAnnouncementService: uia,
            interactionService: interaction);
        var changedEvents = new List<BackupsChangedEventArgs>();
        sut.BackupsChanged += (_, e) => changedEvents.Add(e);

        await sut.LoadBackupsAsync(TargetGame.SkyrimSE, dataDir, cancellationToken: ct);
        sut.Runs.Count.ShouldBe(2);

        // 1. DeleteRun cancelled -> no deletion
        await sut.DeleteRunCommand.ExecuteAsync(sut.Runs[0]);
        confirmRequests.Count.ShouldBe(1);
        confirmRequests[0].IsDestructive.ShouldBeTrue();
        sut.Runs.Count.ShouldBe(2);
        changedEvents.ShouldBeEmpty();

        // 2. DeleteRun confirmed -> deletes 1 run, reloads, emits BackupsChanged(RunDeleted)
        await sut.DeleteRunCommand.ExecuteAsync(sut.Runs[0]);
        confirmRequests.Count.ShouldBe(2);
        sut.Runs.Count.ShouldBe(1);
        changedEvents.Count.ShouldBe(1);
        changedEvents[0].ChangeKind.ShouldBe(BackupsChangeKind.RunDeleted);

        // 3. ClearAll cancelled -> keeps remaining run
        await sut.ClearAllCommand.ExecuteAsync(null);
        confirmRequests.Count.ShouldBe(3);
        confirmRequests[2].IsDestructive.ShouldBeTrue();
        sut.Runs.Count.ShouldBe(1);

        // 4. ClearAll confirmed -> deletes all runs, shows empty state, emits BackupsChanged(ClearedAll)
        await sut.ClearAllCommand.ExecuteAsync(null);
        confirmRequests.Count.ShouldBe(4);
        sut.Runs.ShouldBeEmpty();
        sut.ShowEmptyState.ShouldBeTrue();
        changedEvents.Count.ShouldBe(2);
        changedEvents[1].ChangeKind.ShouldBe(BackupsChangeKind.ClearedAll);
    }

    [Fact]
    public async Task RestorePlugin_IntegrityFailure_RefusesRestoreWithoutTouchingDataAndAnnouncesAssertive()
    {
        var ct = TestContext.Current.CancellationToken;
        var (backupService, hasher, dataDir) = CreateRealBackupSandbox();
        var runDir = await SeedBackupRunAsync(backupService, hasher, dataDir, TargetGame.SkyrimSE,
            [("CorruptMod.esp", "original-bytes", "cleaned-bytes", [])], ct);

        // Corrupt the preserved Backup file on disk so preCleanCrc32 verification fails
        await File.WriteAllTextAsync(Path.Combine(runDir, "CorruptMod.esp"), "tampered-corrupt-backup", ct);

        BackupRestoreDialogRequest? capturedRequest = null;
        var interaction = Substitute.For<IBackupsInteractionService>();
        interaction.ConfirmBackupRestoreAsync(Arg.Any<BackupRestoreDialogRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedRequest = call.ArgAt<BackupRestoreDialogRequest>(0);
                // Even if caller returned a non-null result, integrity failure MUST refuse restore!
                return Task.FromResult<BackupRestoreDialogResult?>(null);
            });

        var uia = new UiaAnnouncementService(TimeSpan.Zero);
        var sut = new BackupsViewModel(
            backupService: backupService,
            uiaAnnouncementService: uia,
            interactionService: interaction);
        var changedRaised = false;
        sut.BackupsChanged += (_, _) => changedRaised = true;

        await sut.LoadBackupsAsync(TargetGame.SkyrimSE, dataDir, cancellationToken: ct);
        var pluginVm = sut.Runs.Single().Plugins.Single();

        await sut.RestorePluginCommand.ExecuteAsync(pluginVm);

        capturedRequest.ShouldNotBeNull();
        capturedRequest!.PrimaryPlan.HasIntegrityFailures.ShouldBeTrue();
        capturedRequest.PrimaryPlan.CanRestoreAny.ShouldBeFalse();
        sut.IsStatusError.ShouldBeTrue();
        sut.StatusMessage.ShouldNotBeNull();
        sut.StatusMessage!.ShouldContain("integrity", Case.Insensitive);
        uia.CurrentAssertiveText.ShouldNotBeNullOrWhiteSpace();
        changedRaised.ShouldBeFalse();

        // Active Data/ plugin was NEVER overwritten
        (await File.ReadAllTextAsync(Path.Combine(dataDir, "CorruptMod.esp"), ct)).ShouldBe("cleaned-bytes");
    }

    [Fact]
    public async Task UndoRun_BatchesPathMismatchMissingAndCrcDriftWarningsIntoSingleDialogAndRestoresAll()
    {
        var ct = TestContext.Current.CancellationToken;
        var (backupService, hasher, originalDataDir) = CreateRealBackupSandbox();
        await SeedBackupRunAsync(backupService, hasher, originalDataDir, TargetGame.SkyrimSE,
            [
                ("Drifted.esp", "pre-drifted", "post-drifted", []),
                ("Missing.esp", "pre-missing", "post-missing", [])
            ], ct);

        // Point active Data/ to a DIFFERENT folder (Path Mismatch) with one drifted file and one missing file
        var alternateDataDir = Path.Combine(_sandboxRoot, "OtherData");
        Directory.CreateDirectory(alternateDataDir);
        await File.WriteAllTextAsync(Path.Combine(alternateDataDir, "Drifted.esp"), "externally-edited-content", ct);
        // Missing.esp intentionally absent in alternateDataDir

        var dialogCalls = 0;
        BackupRestoreDialogRequest? capturedRequest = null;
        var interaction = Substitute.For<IBackupsInteractionService>();
        interaction.ConfirmBackupRestoreAsync(Arg.Any<BackupRestoreDialogRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                dialogCalls++;
                capturedRequest = call.ArgAt<BackupRestoreDialogRequest>(0);
                var dialogVm = new BackupRestoreDialogViewModel(capturedRequest);
                return Task.FromResult<BackupRestoreDialogResult?>(dialogVm.BuildConfirmedResult());
            });

        var sut = new BackupsViewModel(
            backupService: backupService,
            interactionService: interaction);
        var changedEvents = new List<BackupsChangedEventArgs>();
        sut.BackupsChanged += (_, e) => changedEvents.Add(e);

        await sut.LoadBackupsAsync(TargetGame.SkyrimSE, alternateDataDir, cancellationToken: ct);
        var runVm = sut.Runs.Single();
        runVm.IsDataPathMismatch.ShouldBeTrue();
        runVm.Plugins.Select(static p => p.DiskState).ShouldBe([BackupDiskState.Crc32Drift, BackupDiskState.FileMissing]);

        await sut.UndoRunCommand.ExecuteAsync(runVm);

        // All 3 warning categories batched into ONE confirmation dialog
        dialogCalls.ShouldBe(1);
        capturedRequest.ShouldNotBeNull();
        capturedRequest!.IsSinglePluginRestore.ShouldBeFalse();
        var dialogVmCheck = new BackupRestoreDialogViewModel(capturedRequest);
        dialogVmCheck.BatchedWarningMessages.Count.ShouldBe(3);

        // Both files restored to pre-clean contents and live disk states refreshed to MatchesPreClean
        (await File.ReadAllTextAsync(Path.Combine(alternateDataDir, "Drifted.esp"), ct)).ShouldBe("pre-drifted");
        (await File.ReadAllTextAsync(Path.Combine(alternateDataDir, "Missing.esp"), ct)).ShouldBe("pre-missing");
        sut.Runs.Single().Plugins.Select(static p => p.DiskState).ShouldBe([BackupDiskState.MatchesPreClean, BackupDiskState.MatchesPreClean]);
        sut.IsStatusError.ShouldBeFalse();
        changedEvents.Count.ShouldBe(1);
        changedEvents[0].ChangeKind.ShouldBe(BackupsChangeKind.Restored);
    }

    [Fact]
    public async Task RestorePlugin_MasterWithSameRunDependents_CheckboxControlsOptionalDependentRestore()
    {
        var ct = TestContext.Current.CancellationToken;
        var (backupService, hasher, dataDir) = CreateRealBackupSandbox();
        await SeedBackupRunAsync(backupService, hasher, dataDir, TargetGame.SkyrimSE,
            [
                ("MasterA.esm", "pre-master", "post-master", []),
                ("ChildB.esp", "pre-child", "post-child", ["MasterA.esm"])
            ], ct);

        var includeDependentsToggle = false;
        BackupRestoreDialogRequest? capturedRequest = null;
        var interaction = Substitute.For<IBackupsInteractionService>();
        interaction.ConfirmBackupRestoreAsync(Arg.Any<BackupRestoreDialogRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedRequest = call.ArgAt<BackupRestoreDialogRequest>(0);
                var dialogVm = new BackupRestoreDialogViewModel(capturedRequest)
                {
                    IncludeMasterDependents = includeDependentsToggle
                };
                return Task.FromResult<BackupRestoreDialogResult?>(dialogVm.BuildConfirmedResult());
            });

        var sut = new BackupsViewModel(
            backupService: backupService,
            interactionService: interaction);

        await sut.LoadBackupsAsync(TargetGame.SkyrimSE, dataDir, cancellationToken: ct);
        var masterVm = sut.Runs.Single().Plugins.Single(static p => p.PluginFileName == "MasterA.esm");

        // 1. Checkbox UNCHECKED -> restores ONLY MasterA.esm; ChildB.esp remains post-clean
        includeDependentsToggle = false;
        await sut.RestorePluginCommand.ExecuteAsync(masterVm);

        capturedRequest.ShouldNotBeNull();
        capturedRequest!.HasMasterDependentAdvisories.ShouldBeTrue();
        capturedRequest.DependentPlugins.ShouldBe([PluginKey.Parse("ChildB.esp")]);
        capturedRequest.ExpandedDependentsPlan.ShouldNotBeNull();
        (await File.ReadAllTextAsync(Path.Combine(dataDir, "MasterA.esm"), ct)).ShouldBe("pre-master");
        (await File.ReadAllTextAsync(Path.Combine(dataDir, "ChildB.esp"), ct)).ShouldBe("post-child");
        sut.Runs.Single().Plugins.Single(static p => p.PluginFileName == "MasterA.esm").DiskState.ShouldBe(BackupDiskState.MatchesPreClean);
        sut.Runs.Single().Plugins.Single(static p => p.PluginFileName == "ChildB.esp").DiskState.ShouldBe(BackupDiskState.MatchesPostClean);

        // Put MasterA.esm back to post-clean, reload, then check the Master-dependent checkbox
        await File.WriteAllTextAsync(Path.Combine(dataDir, "MasterA.esm"), "post-master", ct);
        await sut.LoadBackupsAsync(TargetGame.SkyrimSE, dataDir, cancellationToken: ct);
        masterVm = sut.Runs.Single().Plugins.Single(static p => p.PluginFileName == "MasterA.esm");

        // 2. Checkbox CHECKED -> restores BOTH MasterA.esm AND ChildB.esp
        includeDependentsToggle = true;
        await sut.RestorePluginCommand.ExecuteAsync(masterVm);

        (await File.ReadAllTextAsync(Path.Combine(dataDir, "MasterA.esm"), ct)).ShouldBe("pre-master");
        (await File.ReadAllTextAsync(Path.Combine(dataDir, "ChildB.esp"), ct)).ShouldBe("pre-child");
        sut.Runs.Single().Plugins.Select(static p => p.DiskState).ShouldBe([BackupDiskState.MatchesPreClean, BackupDiskState.MatchesPreClean]);
    }

    [Fact]
    public async Task RestorePlugin_AlreadyMatchesPreClean_ReportsInformationalNoOpWithoutMutatingDisk()
    {
        var ct = TestContext.Current.CancellationToken;
        var (backupService, hasher, dataDir) = CreateRealBackupSandbox();
        await SeedBackupRunAsync(backupService, hasher, dataDir, TargetGame.SkyrimSE,
            [("AlreadyPre.esp", "pre-content", "post-content", [])], ct);

        // Disk already matches pre-clean original
        await File.WriteAllTextAsync(Path.Combine(dataDir, "AlreadyPre.esp"), "pre-content", ct);

        BackupRestoreDialogRequest? capturedRequest = null;
        var interaction = Substitute.For<IBackupsInteractionService>();
        interaction.ConfirmBackupRestoreAsync(Arg.Any<BackupRestoreDialogRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedRequest = call.ArgAt<BackupRestoreDialogRequest>(0);
                return Task.FromResult<BackupRestoreDialogResult?>(null);
            });

        var sut = new BackupsViewModel(
            backupService: backupService,
            interactionService: interaction);
        var changedRaised = false;
        sut.BackupsChanged += (_, _) => changedRaised = true;

        await sut.LoadBackupsAsync(TargetGame.SkyrimSE, dataDir, cancellationToken: ct);
        var pluginVm = sut.Runs.Single().Plugins.Single();
        pluginVm.DiskState.ShouldBe(BackupDiskState.MatchesPreClean);

        await sut.RestorePluginCommand.ExecuteAsync(pluginVm);

        capturedRequest.ShouldNotBeNull();
        capturedRequest!.PrimaryPlan.CanRestoreAny.ShouldBeFalse();
        capturedRequest.PrimaryPlan.HasIntegrityFailures.ShouldBeFalse();
        sut.IsStatusError.ShouldBeFalse();
        sut.StatusMessage.ShouldNotBeNull();
        sut.StatusMessage!.ShouldContain("already matches", Case.Insensitive);
        changedRaised.ShouldBeFalse();
    }

    [Fact]
    public async Task LoadBackupsAsync_FlagsWarningWhenBackupRootIsInsideActiveDataDirectory()
    {
        var ct = TestContext.Current.CancellationToken;
        var (backupService, _, dataDir) = CreateRealBackupSandbox();
        var insideDataBackupRoot = Path.Combine(dataDir, "MyBackups");
        var settingsService = new InMemorySettingsService(new AppSettings
        {
            BackupEnabled = true,
            BackupRootOverride = insideDataBackupRoot
        });

        var sut = new BackupsViewModel(
            backupService: backupService,
            settingsService: settingsService);

        await sut.LoadBackupsAsync(TargetGame.SkyrimSE, dataDir, cancellationToken: ct);

        sut.IsBackupRootInsideDataDirectory.ShouldBeTrue();
        sut.BackupRootInsideDataWarning.ShouldNotBeNullOrWhiteSpace();
        sut.BackupRootInsideDataWarning!.ShouldContain("outside Data/", Case.Insensitive);
    }

    [Fact]
    public async Task ApplySettingsAndLoadBackupsAsync_ClearingBackupRootOverrideResetsBackToDefaultDirectory()
    {
        var ct = TestContext.Current.CancellationToken;
        var (backupService, hasher, dataDir) = CreateRealBackupSandbox();
        var defaultGameBackupDir = backupService.ResolveTargetGameBackupDirectory(TargetGame.SkyrimSE);
        var customBackupRoot = Path.Combine(_sandboxRoot, "CustomBackupsRoot");
        var customGameBackupDir = backupService.ResolveTargetGameBackupDirectory(TargetGame.SkyrimSE, customBackupRoot);

        // Seed one Backup run in the default backup root and another in the custom backup root
        await SeedBackupRunAsync(backupService, hasher, dataDir, TargetGame.SkyrimSE,
            [("DefaultMod.esp", "pre-def", "post-def", [])], ct);

        var customSession = backupService.BeginRunBackupSession(TargetGame.SkyrimSE, dataDir, Guid.NewGuid(), customBackupRoot);
        var customPluginPath = Path.Combine(dataDir, "CustomMod.esp");
        await File.WriteAllTextAsync(customPluginPath, "pre-custom", ct);
        var preCrc = await hasher.ComputeCrc32Async(customPluginPath, bypassCache: true, ct);
        await customSession.CopyPluginForBackupAsync(PluginKey.Parse("CustomMod.esp"), customPluginPath, preCrc, ct);
        await File.WriteAllTextAsync(customPluginPath, "post-custom", ct);
        var postCrc = await hasher.ComputeCrc32Async(customPluginPath, bypassCache: true, ct);
        await customSession.RecordCommittedPluginAsync(
            new BackupPluginEntry
            {
                PluginFileName = "CustomMod.esp",
                PreCleanCrc32 = preCrc,
                PostCleanCrc32 = postCrc,
                PreCleanFileSize = 10,
                PostCleanFileSize = 11
            },
            ct);

        var settingsService = new InMemorySettingsService(new AppSettings
        {
            BackupEnabled = true,
            BackupRootOverride = customBackupRoot
        });

        var sut = new BackupsViewModel(
            backupService: backupService,
            settingsService: settingsService);

        // 1. Load with explicit custom BackupRootOverride -> shows CustomMod.esp under customBackupRoot
        await sut.LoadBackupsAsync(TargetGame.SkyrimSE, dataDir, customBackupRoot, ct);
        sut.BackupDirectoryPath.ShouldBe(customGameBackupDir);
        sut.Runs.Single().Plugins.Single().PluginFileName.ShouldBe("CustomMod.esp");

        // 2. Clear BackupRootOverride in Settings -> ApplySettings immediately resets path to default
        await settingsService.UpdateAsync(static s => s with { BackupRootOverride = null }, ct);
        sut.ApplySettings(settingsService.Current);
        sut.BackupDirectoryPath.ShouldBe(defaultGameBackupDir);

        // 3. Reloading with backupRootOverride: null lists default root (DefaultMod.esp), not stale custom root
        await sut.LoadBackupsAsync(TargetGame.SkyrimSE, dataDir, backupRootOverride: null, cancellationToken: ct);
        sut.BackupDirectoryPath.ShouldBe(defaultGameBackupDir);
        sut.Runs.Single().Plugins.Single().PluginFileName.ShouldBe("DefaultMod.esp");
    }

    [Fact]
    public async Task RestorePlugin_MasterWithCorruptDependentBackup_SurfacesDependentIntegrityFailureInExpandedDialogAndSkipsCorruptDependent()
    {
        var ct = TestContext.Current.CancellationToken;
        var (backupService, hasher, dataDir) = CreateRealBackupSandbox();
        var runDir = await SeedBackupRunAsync(backupService, hasher, dataDir, TargetGame.SkyrimSE,
            [
                ("MasterA.esm", "pre-master", "post-master", []),
                ("ChildB.esp", "pre-child", "post-child", ["MasterA.esm"])
            ], ct);

        // Corrupt ChildB.esp's backup copy while keeping MasterA.esm valid
        await File.WriteAllTextAsync(Path.Combine(runDir, "ChildB.esp"), "corrupted-dependent-backup", ct);

        BackupRestoreDialogViewModel? inspectedDialogVm = null;
        var interaction = Substitute.For<IBackupsInteractionService>();
        interaction.ConfirmBackupRestoreAsync(Arg.Any<BackupRestoreDialogRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var req = call.ArgAt<BackupRestoreDialogRequest>(0);
                var dialogVm = new BackupRestoreDialogViewModel(req)
                {
                    IncludeMasterDependents = true
                };
                inspectedDialogVm = dialogVm;
                return Task.FromResult<BackupRestoreDialogResult?>(dialogVm.BuildConfirmedResult());
            });

        var uia = new UiaAnnouncementService(TimeSpan.Zero);
        var sut = new BackupsViewModel(
            backupService: backupService,
            uiaAnnouncementService: uia,
            interactionService: interaction);

        await sut.LoadBackupsAsync(TargetGame.SkyrimSE, dataDir, cancellationToken: ct);
        var masterVm = sut.Runs.Single().Plugins.Single(static p => p.PluginFileName == "MasterA.esm");

        await sut.RestorePluginCommand.ExecuteAsync(masterVm);

        // Checking the advisory checkbox immediately surfaced ChildB.esp's integrity failure in the single dialog
        inspectedDialogVm.ShouldNotBeNull();
        inspectedDialogVm!.HasIntegrityFailures.ShouldBeTrue();
        inspectedDialogVm.IntegrityFailureMessages.Single().ShouldContain("ChildB.esp");
        inspectedDialogVm.CanRestoreAny.ShouldBeTrue();

        // MasterA.esm restored safely; corrupt ChildB.esp backup was NOT written to Data/
        (await File.ReadAllTextAsync(Path.Combine(dataDir, "MasterA.esm"), ct)).ShouldBe("pre-master");
        (await File.ReadAllTextAsync(Path.Combine(dataDir, "ChildB.esp"), ct)).ShouldBe("post-child");
        sut.IsStatusError.ShouldBeTrue();
        sut.StatusMessage.ShouldNotBeNull();
        sut.StatusMessage!.ShouldContain("1 failed integrity check");
        uia.CurrentAssertiveText.ShouldNotBeNullOrWhiteSpace();
    }

    private (BackupService Service, PluginCrc32Hasher Hasher, string DataDir) CreateRealBackupSandbox()
    {
        var caseRoot = Path.Combine(_sandboxRoot, $"case_{Guid.NewGuid():N}");
        var appDir = Path.Combine(caseRoot, "app");
        var cfgDir = Path.Combine(caseRoot, "config");
        var dataDir = Path.Combine(caseRoot, "Data");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(cfgDir);
        Directory.CreateDirectory(dataDir);

        var paths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = cfgDir,
            LocalAppDataDirectory = Path.Combine(caseRoot, "localappdata"),
            TempDirectory = Path.Combine(caseRoot, "temp")
        });

        var hasher = new PluginCrc32Hasher();
        var service = new BackupService(paths, hasher);
        return (service, hasher, dataDir);
    }

    private static async Task<string> SeedBackupRunAsync(
        BackupService backupService,
        PluginCrc32Hasher hasher,
        string dataDir,
        TargetGame game,
        IReadOnlyList<(string FileName, string PreContent, string PostContent, IReadOnlyList<string> CleanedMasters)> plugins,
        CancellationToken cancellationToken)
    {
        var session = backupService.BeginRunBackupSession(game, dataDir, Guid.NewGuid());
        foreach (var (fileName, preContent, postContent, cleanedMasters) in plugins)
        {
            var dataFilePath = Path.Combine(dataDir, fileName);
            await File.WriteAllTextAsync(dataFilePath, preContent, cancellationToken);
            var preCrc = await hasher.ComputeCrc32Async(dataFilePath, bypassCache: true, cancellationToken);
            var preSize = new FileInfo(dataFilePath).Length;

            await session.CopyPluginForBackupAsync(PluginKey.Parse(fileName), dataFilePath, preCrc, cancellationToken);

            await File.WriteAllTextAsync(dataFilePath, postContent, cancellationToken);
            var postCrc = await hasher.ComputeCrc32Async(dataFilePath, bypassCache: true, cancellationToken);
            var postSize = new FileInfo(dataFilePath).Length;

            await session.RecordCommittedPluginAsync(
                new BackupPluginEntry
                {
                    PluginFileName = fileName,
                    PreCleanCrc32 = preCrc,
                    PostCleanCrc32 = postCrc,
                    PreCleanFileSize = preSize,
                    PostCleanFileSize = postSize,
                    ItmRemoved = 3,
                    UdrRepaired = 1,
                    CleanedMasterDependencies = cleanedMasters
                },
                cancellationToken);
        }

        return session.RunDirectoryPath;
    }

    private static BackupPluginEntry CreatePluginEntry(
        string fileName,
        uint preCrc,
        uint postCrc,
        int itm = 2,
        int udr = 1,
        long preSize = 4096,
        long postSize = 3900,
        DateTimeOffset? restoredAtUtc = null,
        IReadOnlyList<string>? cleanedMasters = null)
        => new()
        {
            PluginFileName = fileName,
            PreCleanCrc32 = preCrc,
            PostCleanCrc32 = postCrc,
            PreCleanFileSize = preSize,
            PostCleanFileSize = postSize,
            ItmRemoved = itm,
            UdrRepaired = udr,
            RestoredAtUtc = restoredAtUtc,
            CleanedMasterDependencies = cleanedMasters ?? Array.Empty<string>()
        };

    private static BackupManifest CreateManifest(
        IReadOnlyList<BackupPluginEntry> plugins,
        string dataPath = @"C:\Games\SkyrimSE\Data",
        TargetGame game = TargetGame.SkyrimSE,
        DateTimeOffset? createdAtUtc = null,
        Guid? runId = null)
        => new()
        {
            SchemaVersion = BackupManifest.CurrentSchemaVersion,
            RunId = runId ?? Guid.NewGuid(),
            CreatedAtUtc = createdAtUtc ?? new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero),
            TargetGame = game,
            DataPath = dataPath,
            Plugins = plugins
        };
}
