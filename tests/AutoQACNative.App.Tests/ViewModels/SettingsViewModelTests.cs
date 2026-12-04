using AutoQACNative.App.Execution;
using AutoQACNative.App.Logging;
using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using Avalonia.Threading;
using NSubstitute;
using Serilog.Events;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.ViewModels;

public sealed class SettingsViewModelTests
{
    [Fact]
    public void SettingsViewModel_ExposesAllSixOrderedSections_AndLocksRunConfigWithoutBlockingAppearance()
    {
        var settingsService = new InMemorySettingsService();
        using var sut = new SettingsViewModel(settingsService);

        sut.OrderedSectionTitles.ShouldBe(
        [
            "Appearance",
            "Paths & Output",
            "Backups",
            "Execution & LOOT",
            "Diagnostics & Logging",
            "About & Licenses"
        ]);

        sut.IsRunActive.ShouldBeFalse();
        sut.CanEditRunConfiguration.ShouldBeTrue();

        sut.SetRunActive(true);
        sut.IsRunActive.ShouldBeTrue();
        sut.CanEditRunConfiguration.ShouldBeFalse();

        // Appearance preferences remain editable mid-run.
        sut.ThemeMode = AppThemeMode.Dark;
        settingsService.Current.Ui.ThemeMode.ShouldBe(AppThemeMode.Dark);

        sut.SetRunActive(false);
        sut.IsRunActive.ShouldBeFalse();
        sut.CanEditRunConfiguration.ShouldBeTrue();
    }

    [Fact]
    public async Task PathsAndOutput_PersistsPerTargetGame_SupportsBrowseClear_ValidatesAlternateOutput_AndLocksDuringRun()
    {
        var ct = TestContext.Current.CancellationToken;
        var registry = ViewModelTestHarness.CreateGameRegistry(out _, out _);
        var settingsService = new InMemorySettingsService(new AppSettings
        {
            LastSelectedGame = TargetGame.SkyrimSE
        });
        var interaction = Substitute.For<ISettingsInteractionService>();
        var shell = Substitute.For<IPlatformShellService>();
        var altOutputValidator = Substitute.For<IAlternateOutputService>();
        altOutputValidator.ValidateOutputDirectory(Arg.Any<string>(), Arg.Any<string?>())
            .Returns(call =>
            {
                var dataDir = call.ArgAt<string>(0);
                var outDir = call.ArgAt<string?>(1);
                if (string.IsNullOrWhiteSpace(outDir))
                {
                    return new AlternateOutputValidationResult(false, null, "Choose an Alternate Output Directory.");
                }

                if (outDir.StartsWith(dataDir, StringComparison.OrdinalIgnoreCase))
                {
                    return new AlternateOutputValidationResult(false, null, "Alternate Output Directory cannot be inside Data/.");
                }

                return new AlternateOutputValidationResult(true, outDir);
            });

        interaction.PickFolderAsync(
                Arg.Is<SettingsFolderPickerRequest>(r => r.Title.Contains("Data", StringComparison.OrdinalIgnoreCase)),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>(@"D:\Games\SkyrimSE\Data"));
        interaction.PickOpenFileAsync(
                Arg.Is<SettingsOpenFilePickerRequest>(r => r.Title.Contains("Plugins.txt", StringComparison.OrdinalIgnoreCase)),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>(@"D:\Profiles\SkyrimSE\Plugins.txt"));
        interaction.PickFolderAsync(
                Arg.Is<SettingsFolderPickerRequest>(r => r.Title.Contains("Alternate Output", StringComparison.OrdinalIgnoreCase)),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>(@"D:\Games\SkyrimSE\Data\Subfolder"), Task.FromResult<string?>(@"D:\CleanOutput\SkyrimSE"));
        interaction.PickOpenFileAsync(
                Arg.Is<SettingsOpenFilePickerRequest>(r => r.Title.Contains("userlist", StringComparison.OrdinalIgnoreCase)),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>(@"D:\LOOT\skyrim-userlist.yaml"));

        using var sut = new SettingsViewModel(
            settingsService,
            gameRegistry: registry,
            platformShellService: shell,
            alternateOutputService: altOutputValidator,
            interactionService: interaction);

        var pathsChangedCount = 0;
        var lootChangedCount = 0;
        sut.PathsOrBackupSettingsChanged += (_, _) => pathsChangedCount++;
        sut.LootSettingsChanged += (_, _) => lootChangedCount++;

        sut.AvailableTargetGames.Select(static g => g.Game).ShouldBe([TargetGame.SkyrimSE, TargetGame.Fallout4]);
        sut.SelectedTargetGame!.Game.ShouldBe(TargetGame.SkyrimSE);

        // Browse Data/, Plugins.txt, Alternate Output (invalid inside Data/ then valid), and userlist.yaml for SkyrimSE.
        await sut.BrowseCustomDataPathCommand.ExecuteAsync(null);
        await sut.BrowseCustomPluginsTxtPathCommand.ExecuteAsync(null);
        sut.AlternateOutputEnabled = true;
        await sut.BrowseAlternateOutputDirCommand.ExecuteAsync(null);
        sut.HasAlternateOutputValidationError.ShouldBeTrue();
        sut.AlternateOutputValidationError!.ShouldContain("Data/");

        await sut.BrowseAlternateOutputDirCommand.ExecuteAsync(null);
        sut.HasAlternateOutputValidationError.ShouldBeFalse();
        sut.AlternateOutputZip = true;

        await sut.BrowseCustomLootUserlistPathCommand.ExecuteAsync(null);

        var skyrimSettings = settingsService.Current.GetGameSettings(TargetGame.SkyrimSE);
        skyrimSettings.CustomDataPath.ShouldBe(@"D:\Games\SkyrimSE\Data");
        skyrimSettings.SelectedInstallSource.ShouldBe(StoreEdition.Manual);
        skyrimSettings.CustomPluginsTxtPath.ShouldBe(@"D:\Profiles\SkyrimSE\Plugins.txt");
        skyrimSettings.AlternateOutputEnabled.ShouldBeTrue();
        skyrimSettings.AlternateOutputDir.ShouldBe(@"D:\CleanOutput\SkyrimSE");
        skyrimSettings.AlternateOutputZip.ShouldBeTrue();
        skyrimSettings.CustomLootUserlistPath.ShouldBe(@"D:\LOOT\skyrim-userlist.yaml");
        pathsChangedCount.ShouldBeGreaterThan(0);
        lootChangedCount.ShouldBeGreaterThan(0);

        // Switching to Fallout 4 isolates its per-Target Game settings.
        sut.SelectedTargetGame = sut.AvailableTargetGames.Single(static g => g.Game == TargetGame.Fallout4);
        sut.CustomDataPath.ShouldBeEmpty();
        sut.AlternateOutputEnabled.ShouldBeFalse();
        sut.CustomDataPath = @"E:\Games\Fallout4\Data";
        settingsService.Current.GetGameSettings(TargetGame.Fallout4).CustomDataPath.ShouldBe(@"E:\Games\Fallout4\Data");
        settingsService.Current.GetGameSettings(TargetGame.SkyrimSE).CustomDataPath.ShouldBe(@"D:\Games\SkyrimSE\Data");

        // Switch back to SkyrimSE and test Clear actions.
        sut.SelectedTargetGame = sut.AvailableTargetGames.Single(static g => g.Game == TargetGame.SkyrimSE);
        sut.CustomDataPath.ShouldBe(@"D:\Games\SkyrimSE\Data");
        await sut.ClearCustomDataPathCommand.ExecuteAsync(null);
        await sut.ClearCustomPluginsTxtPathCommand.ExecuteAsync(null);
        await sut.ClearAlternateOutputDirCommand.ExecuteAsync(null);
        await sut.ClearCustomLootUserlistPathCommand.ExecuteAsync(null);

        var clearedSkyrim = settingsService.Current.GetGameSettings(TargetGame.SkyrimSE);
        clearedSkyrim.CustomDataPath.ShouldBeNull();
        clearedSkyrim.SelectedInstallSource.ShouldBeNull();
        clearedSkyrim.CustomPluginsTxtPath.ShouldBeNull();
        clearedSkyrim.AlternateOutputDir.ShouldBeNull();
        clearedSkyrim.CustomLootUserlistPath.ShouldBeNull();

        // Active-run locking prevents mutating path/output commands and properties.
        sut.SetRunActive(true);
        sut.BrowseCustomDataPathCommand.CanExecute(null).ShouldBeFalse();
        sut.ClearCustomDataPathCommand.CanExecute(null).ShouldBeFalse();
        sut.CustomDataPath = @"C:\Blocked\Data";
        settingsService.Current.GetGameSettings(TargetGame.SkyrimSE).CustomDataPath.ShouldBeNull();

        // MO2 & Vortex setup guidance link remains usable even during an active run.
        sut.Mo2SetupGuidanceSummary.ShouldContain("Create files in mod instead of overwrite");
        sut.VortexSetupGuidanceSummary.ShouldContain("Deploy Mods");
        sut.OpenModManagerSetupGuideCommand.CanExecute(null).ShouldBeTrue();
        sut.OpenModManagerSetupGuideCommand.Execute(null);
        shell.Received(1).OpenUrl(Arg.Is<Uri>(u => u.AbsoluteUri.Contains("evildarkarchon/AutoQACNative", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task BackupsSection_PersistsRootOverrideWarning_DisabledSafetyWarning_AndRetentionUnlimitedVsFinite()
    {
        var settingsService = new InMemorySettingsService();
        var interaction = Substitute.For<ISettingsInteractionService>();
        interaction.PickFolderAsync(
                Arg.Is<SettingsFolderPickerRequest>(r => r.Title.Contains("Backup", StringComparison.OrdinalIgnoreCase)),
                Arg.Any<CancellationToken>())
            .Returns(
                Task.FromResult<string?>(@"C:\Games\SkyrimSE\Data\MyBackups"),
                Task.FromResult<string?>(@"D:\AutoQACBackups"));

        var backupService = Substitute.For<IBackupService>();
        backupService.ResolveBackupRoot(Arg.Any<string?>())
            .Returns(call => call.ArgAt<string?>(0) ?? @"C:\LocalAppData\AutoQACNative\backups");
        backupService.IsBackupRootInsideDataDirectory(Arg.Any<string>(), Arg.Any<string?>())
            .Returns(call =>
            {
                var dataDir = call.ArgAt<string>(0);
                var root = call.ArgAt<string?>(1) ?? @"C:\LocalAppData\AutoQACNative\backups";
                return root.StartsWith(dataDir, StringComparison.OrdinalIgnoreCase);
            });

        using var sut = new SettingsViewModel(
            settingsService,
            backupService: backupService,
            interactionService: interaction);
        sut.UpdateContext(TargetGame.SkyrimSE, "Skyrim SE/AE", @"C:\Games\SkyrimSE\Data");

        var changeCount = 0;
        sut.PathsOrBackupSettingsChanged += (_, _) => changeCount++;

        // Defaults
        sut.BackupEnabled.ShouldBeTrue();
        sut.IsBackupDisabledWarning.ShouldBeFalse();
        sut.IsBackupRetentionUnlimited.ShouldBeFalse();
        sut.BackupRetentionCountValue.ShouldBe(AppSettings.DefaultBackupRetentionCount);
        sut.EffectiveBackupRootDisplay.ShouldBe(@"C:\LocalAppData\AutoQACNative\backups");

        // Disable Backups -> prominent inline safety warning
        sut.BackupEnabled = false;
        sut.IsBackupDisabledWarning.ShouldBeTrue();
        sut.BackupDisabledWarningMessage.ShouldContain("Backup");
        settingsService.Current.BackupEnabled.ShouldBeFalse();

        // Browse Backup root inside Data/ -> warns visibly
        await sut.BrowseBackupRootOverrideCommand.ExecuteAsync(null);
        sut.BackupRootOverride.ShouldBe(@"C:\Games\SkyrimSE\Data\MyBackups");
        sut.IsBackupRootInsideDataWarning.ShouldBeTrue();

        // Browse Backup root outside Data/ -> clears warning
        await sut.BrowseBackupRootOverrideCommand.ExecuteAsync(null);
        sut.BackupRootOverride.ShouldBe(@"D:\AutoQACBackups");
        sut.IsBackupRootInsideDataWarning.ShouldBeFalse();
        sut.EffectiveBackupRootDisplay.ShouldBe(@"D:\AutoQACBackups");

        // Clear Backup root override
        await sut.ClearBackupRootOverrideCommand.ExecuteAsync(null);
        sut.BackupRootOverride.ShouldBeEmpty();
        settingsService.Current.BackupRootOverride.ShouldBeNull();

        // Retention: 1..N and Unlimited
        sut.BackupRetentionCountValue = 12;
        settingsService.Current.BackupRetentionCount.ShouldBe(12);
        sut.BackupRetentionSummary.ShouldContain("12");

        sut.IsBackupRetentionUnlimited = true;
        sut.CanEditBackupRetentionCount.ShouldBeFalse();
        settingsService.Current.BackupRetentionCount.ShouldBeNull();
        sut.BackupRetentionSummary.ShouldContain("Unlimited");

        sut.IsBackupRetentionUnlimited = false;
        sut.CanEditBackupRetentionCount.ShouldBeTrue();
        settingsService.Current.BackupRetentionCount.ShouldBe(12);

        // Zero or negative clamps to 1
        sut.BackupRetentionCountValue = 0;
        sut.BackupRetentionCountValue.ShouldBe(1);
        settingsService.Current.BackupRetentionCount.ShouldBe(1);

        changeCount.ShouldBeGreaterThan(0);

        // Active-run locking prevents Backup edits
        sut.SetRunActive(true);
        sut.BrowseBackupRootOverrideCommand.CanExecute(null).ShouldBeFalse();
        sut.BackupEnabled = true;
        settingsService.Current.BackupEnabled.ShouldBeFalse();
    }

    [Fact]
    public void ExecutionAndLootSection_PersistsToggles_RaisesLootChanged_AndLocksDuringRun()
    {
        var settingsService = new InMemorySettingsService();
        using var sut = new SettingsViewModel(settingsService);

        var lootChangedCount = 0;
        sut.LootSettingsChanged += (_, _) => lootChangedCount++;

        sut.SkipLootVerifiedClean.ShouldBeFalse();
        sut.StopOnFirstError.ShouldBeFalse();
        sut.LootAutoCheckOnLaunch.ShouldBeTrue();
        sut.EnableLootUserlist.ShouldBeTrue();

        sut.SkipLootVerifiedClean = true;
        sut.StopOnFirstError = true;
        sut.LootAutoCheckOnLaunch = false;
        sut.EnableLootUserlist = false;

        settingsService.Current.SkipLootVerifiedClean.ShouldBeTrue();
        settingsService.Current.StopOnFirstError.ShouldBeTrue();
        settingsService.Current.LootAutoCheckOnLaunch.ShouldBeFalse();
        settingsService.Current.EnableLootUserlist.ShouldBeFalse();
        lootChangedCount.ShouldBe(2);

        // Active-run locking blocks execution/LOOT mutations
        sut.SetRunActive(true);
        sut.StopOnFirstError = false;
        sut.EnableLootUserlist = true;
        settingsService.Current.StopOnFirstError.ShouldBeTrue();
        settingsService.Current.EnableLootUserlist.ShouldBeFalse();
    }

    [Fact]
    public async Task DiagnosticsAndLogging_TogglesLiveSerilogLevelSwitch_OpensLogs_ExportsBundle_AndShowsReadOnlySummary()
    {
        var sandbox = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"SettingsDiag_{Guid.NewGuid():N}");
        var appDir = Path.Combine(sandbox, "app");
        var cfgDir = Path.Combine(sandbox, "config");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(cfgDir);

        try
        {
            var appPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
            {
                AppBaseDirectory = appDir,
                CliConfigDir = cfgDir,
                LocalAppDataDirectory = Path.Combine(sandbox, "local"),
                TempDirectory = Path.Combine(sandbox, "temp")
            });

            var settingsService = new InMemorySettingsService();
            var levelController = new SerilogLoggingLevelController(initialVerboseDiagnosticLogging: false);
            var healthMonitor = Substitute.For<ILogSinkHealthMonitor>();
            healthMonitor.IsFileSinkDegraded.Returns(true);
            healthMonitor.DegradationReason.Returns("Disk full");

            var shell = Substitute.For<IPlatformShellService>();
            var bundleService = Substitute.For<IDiagnosticBundleService>();
            bundleService.PreviewBundleAsync(Arg.Any<DiagnosticBundleRequest>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    var req = call.ArgAt<DiagnosticBundleRequest>(0);
                    return Task.FromResult(new DiagnosticBundlePreview(
                        TargetGame: req.TargetGame,
                        SuggestedArchiveFileName: "AutoQACNative_Diagnostics_2026-12-03_12-00-00.zip",
                        RedactPaths: req.RedactPaths,
                        Entries:
                        [
                            new DiagnosticBundleEntryPreview("diagnostics.json", DiagnosticBundleEntryKind.Metadata, "Metadata", 512, req.RedactPaths)
                        ],
                        PrivacyNotes: ["Plugin filenames remain unredacted."],
                        ExcludedCategories: ["Plugin binaries", "Backups"],
                        ExcludesPluginBinariesAndBackups: true,
                        LatestReportIncluded: false,
                        LatestReportTruncated: false));
                });

            var outputZipPath = Path.Combine(sandbox, "out.zip");
            DiagnosticBundleRequest? capturedCreateRequest = null;
            bundleService.CreateBundleAsync(Arg.Any<DiagnosticBundleRequest>(), outputZipPath, Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    capturedCreateRequest = call.ArgAt<DiagnosticBundleRequest>(0);
                    return Task.FromResult(new DiagnosticBundleResult(
                        ArchiveFilePath: outputZipPath,
                        ArchiveSizeBytes: 2048,
                        TotalUncompressedBytes: 4096,
                        RedactPaths: capturedCreateRequest.RedactPaths,
                        ExceedsTargetSizeLimit: false,
                        Entries: [new DiagnosticBundleEntrySummary("diagnostics.json", DiagnosticBundleEntryKind.Metadata, 512, capturedCreateRequest.RedactPaths)],
                        Warnings: []));
                });

            DiagnosticBundleExportDialogViewModel? presentedDialogVm = null;
            var interaction = Substitute.For<ISettingsInteractionService>();
            interaction.ConfirmDiagnosticBundleExportAsync(Arg.Any<DiagnosticBundleExportDialogViewModel>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    presentedDialogVm = call.ArgAt<DiagnosticBundleExportDialogViewModel>(0);
                    presentedDialogVm.RedactPaths = false;
                    return Task.FromResult(true);
                });
            interaction.PickSaveFileAsync(Arg.Any<SettingsSaveFilePickerRequest>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<string?>(outputZipPath));

            using var sut = new SettingsViewModel(
                settingsService,
                loggingLevelController: levelController,
                appPaths: appPaths,
                platformShellService: shell,
                diagnosticBundleService: bundleService,
                logSinkHealthMonitor: healthMonitor,
                interactionService: interaction,
                uiDispatcher: InlineUiDispatcher.Instance);

            // Read-only path & retention summary
            sut.LogsDirectoryPath.ShouldBe(appPaths.LogsDirectory);
            sut.ReportsDirectoryPath.ShouldBe(appPaths.ReportsDirectory);
            sut.LogRetentionSummary.ShouldContain("20 MiB");
            sut.LogRetentionSummary.ShouldContain("14");
            sut.ReportRetentionSummary.ShouldContain("10");

            // Live Serilog LoggingLevelSwitch toggles immediately without restart, even mid-run!
            sut.SetRunActive(true);
            levelController.LevelSwitch.MinimumLevel.ShouldBe(LogEventLevel.Information);
            sut.VerboseDiagnosticLogging = true;
            levelController.VerboseDiagnosticLogging.ShouldBeTrue();
            levelController.LevelSwitch.MinimumLevel.ShouldBe(LogEventLevel.Debug);
            settingsService.Current.VerboseDiagnosticLogging.ShouldBeTrue();
            sut.LoggingLevelStatusText.ShouldContain("Debug");

            // External toggle on controller syncs back cleanly
            levelController.VerboseDiagnosticLogging = false;
            sut.VerboseDiagnosticLogging.ShouldBeFalse();
            levelController.LevelSwitch.MinimumLevel.ShouldBe(LogEventLevel.Information);

            // External settings reload also syncs live Serilog LoggingLevelSwitch
            sut.LoadFromSettings(settingsService.Current with { VerboseDiagnosticLogging = true });
            sut.VerboseDiagnosticLogging.ShouldBeTrue();
            levelController.LevelSwitch.MinimumLevel.ShouldBe(LogEventLevel.Debug);

            // Open Logs Folder works mid-run
            sut.OpenLogsFolderCommand.CanExecute(null).ShouldBeTrue();
            sut.OpenLogsFolderCommand.Execute(null);
            shell.Received(1).OpenFolder(appPaths.LogsDirectory);

            // Export Diagnostic Bundle launches confirmation dialog, honors opt-out redaction, creates bundle, and allows reveal
            sut.UpdateDiagnosticContext(TargetGame.Fallout4);
            sut.ExportDiagnosticBundleCommand.CanExecute(null).ShouldBeTrue();
            await sut.ExportDiagnosticBundleCommand.ExecuteAsync(null);

            presentedDialogVm.ShouldNotBeNull();
            presentedDialogVm!.IsFileSinkDegraded.ShouldBeTrue();
            capturedCreateRequest.ShouldNotBeNull();
            capturedCreateRequest!.TargetGame.ShouldBe(TargetGame.Fallout4);
            capturedCreateRequest.RedactPaths.ShouldBeFalse();
            sut.LastExportedBundlePath.ShouldBe(outputZipPath);
            sut.HasLastExportedBundle.ShouldBeTrue();
            sut.StatusFeedbackMessage!.ShouldContain("out.zip");

            sut.RevealLastExportedBundleCommand.Execute(null);
            shell.Received(1).RevealFileInExplorer(outputZipPath);
        }
        finally
        {
            if (Directory.Exists(sandbox))
            {
                Directory.Delete(sandbox, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AboutAndLicenses_ExposesGplCorrespondingSourceUrl_ViewsLicenseAndMissingNoticesFallback_AndHandlesManualUpdateCheck()
    {
        var sandbox = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"SettingsAbout_{Guid.NewGuid():N}");
        var appDir = Path.Combine(sandbox, "app");
        var cfgDir = Path.Combine(sandbox, "config");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(cfgDir);

        try
        {
            var licensePath = Path.Combine(appDir, "LICENSE");
            await File.WriteAllTextAsync(licensePath, "GNU GENERAL PUBLIC LICENSE Version 3", TestContext.Current.CancellationToken);

            var appPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
            {
                AppBaseDirectory = appDir,
                CliConfigDir = cfgDir,
                LocalAppDataDirectory = Path.Combine(sandbox, "local"),
                TempDirectory = Path.Combine(sandbox, "temp")
            });

            var settingsService = new InMemorySettingsService();
            var shell = Substitute.For<IPlatformShellService>();
            var shownDocs = new List<SettingsLicenseViewerDialogViewModel>();
            var interaction = Substitute.For<ISettingsInteractionService>();
            interaction.ShowLicenseDocumentAsync(Arg.Any<SettingsLicenseViewerDialogViewModel>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    shownDocs.Add(call.ArgAt<SettingsLicenseViewerDialogViewModel>(0));
                    return Task.CompletedTask;
                });

            var outcomes = new Queue<SettingsUpdateCheckOutcome>(
            [
                SettingsUpdateCheckOutcome.UpToDate("1.2.3"),
                SettingsUpdateCheckOutcome.UpdateAvailable(
                    "1.3.0",
                    new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.3.0"),
                    "Bug fixes and performance improvements"),
                SettingsUpdateCheckOutcome.Error("GitHub API rate limit exceeded. Try again later.")
            ]);

            var updateHandler = new DelegateSettingsUpdateCheckHandler(_ => Task.FromResult(outcomes.Dequeue()));

            using var sut = new SettingsViewModel(
                settingsService,
                appPaths: appPaths,
                platformShellService: shell,
                interactionService: interaction,
                updateCheckHandler: updateHandler,
                appVersionOverride: "1.2.3",
                appInformationalVersionOverride: "1.2.3+abcdef123456");

            // Version & GPLv3 §6(d) corresponding-source GitHub Release tag URL
            sut.AppVersionDisplay.ShouldBe("v1.2.3");
            sut.AppBuildMetadata.ShouldContain("abcdef1");
            sut.LicenseName.ShouldBe("GPL-3.0-only");
            sut.CorrespondingSourceUrl.AbsoluteUri.ShouldBe("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.2.3");

            sut.OpenCorrespondingSourceCommand.Execute(null);
            shell.Received(1).OpenUrl(new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.2.3"));

            // Embedded LICENSE viewer reads actual file from AppBaseDirectory
            await sut.ViewLicenseCommand.ExecuteAsync(null);
            shownDocs.Count.ShouldBe(1);
            shownDocs[0].FileExistsOnDisk.ShouldBeTrue();
            shownDocs[0].Content.ShouldContain("GNU GENERAL PUBLIC LICENSE");
            shownDocs[0].ExpectedFilePath.ShouldBe(licensePath);

            // Embedded THIRD-PARTY-NOTICES.txt gracefully falls back when absent alongside dev binary
            await sut.ViewThirdPartyNoticesCommand.ExecuteAsync(null);
            shownDocs.Count.ShouldBe(2);
            shownDocs[1].FileExistsOnDisk.ShouldBeFalse();
            shownDocs[1].IsFallbackContent.ShouldBeTrue();
            shownDocs[1].Content.ShouldContain("THIRD-PARTY-NOTICES.txt");
            shownDocs[1].FallbackUrl.ShouldBe(sut.CorrespondingSourceUrl);

            // Manual Check for Updates: 1) Up-to-date
            var completedOutcomes = new List<SettingsUpdateCheckOutcome>();
            sut.UpdateCheckCompleted += (_, o) => completedOutcomes.Add(o);

            await sut.CheckForUpdatesCommand.ExecuteAsync(null);
            sut.UpdateCheckStatus.ShouldBe(SettingsUpdateCheckStatus.UpToDate);
            sut.UpdateCheckStatusMessage.ShouldContain("up to date");
            sut.HasAvailableUpdate.ShouldBeFalse();

            // 2) Update available -> Open Release Page + Dismiss this version
            string? dismissedVersion = null;
            sut.UpdateDismissed += (_, v) => dismissedVersion = v;

            await sut.CheckForUpdatesCommand.ExecuteAsync(null);
            sut.UpdateCheckStatus.ShouldBe(SettingsUpdateCheckStatus.UpdateAvailable);
            sut.HasAvailableUpdate.ShouldBeTrue();
            sut.AvailableUpdateVersionLabel.ShouldContain("1.3.0");

            sut.OpenAvailableUpdateReleaseCommand.Execute(null);
            shell.Received(1).OpenUrl(new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.3.0"));

            await sut.DismissAvailableUpdateCommand.ExecuteAsync(null);
            settingsService.Current.DismissedUpdateVersion.ShouldBe("1.3.0");
            sut.IsAvailableUpdateDismissed.ShouldBeTrue();
            dismissedVersion.ShouldBe("1.3.0");

            // 3) Error / rate-limit inline status
            await sut.CheckForUpdatesCommand.ExecuteAsync(null);
            sut.UpdateCheckStatus.ShouldBe(SettingsUpdateCheckStatus.Error);
            sut.UpdateCheckStatusMessage.ShouldContain("rate limit");

            completedOutcomes.Count.ShouldBe(3);

            // Check for updates on launch toggle persists
            sut.CheckForAppUpdatesOnLaunch = false;
            settingsService.Current.CheckForAppUpdatesOnLaunch.ShouldBeFalse();
        }
        finally
        {
            if (Directory.Exists(sandbox))
            {
                Directory.Delete(sandbox, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AboutAndUpdates_PreventsConcurrentChecks_HandlesExceptions_RespectsPreDismissedVersion_AndIsWorkingDirectoryImmune()
    {
        var sandbox = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"SettingsEdge_{Guid.NewGuid():N}");
        var appDir = Path.Combine(sandbox, "app");
        var otherDir = Path.Combine(sandbox, "other_cwd");
        var cfgDir = Path.Combine(sandbox, "config");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(otherDir);
        Directory.CreateDirectory(cfgDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(appDir, "LICENSE"), "APP_BASE_LICENSE_CONTENT", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(otherDir, "LICENSE"), "WRONG_CWD_LICENSE_CONTENT", TestContext.Current.CancellationToken);

            var appPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
            {
                AppBaseDirectory = appDir,
                CliConfigDir = cfgDir,
                LocalAppDataDirectory = Path.Combine(sandbox, "local"),
                TempDirectory = Path.Combine(sandbox, "temp")
            });

            var settingsService = new InMemorySettingsService(new AppSettings
            {
                DismissedUpdateVersion = "2.0.0"
            });

            var shownDocs = new List<SettingsLicenseViewerDialogViewModel>();
            var interaction = Substitute.For<ISettingsInteractionService>();
            interaction.ShowLicenseDocumentAsync(Arg.Any<SettingsLicenseViewerDialogViewModel>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    shownDocs.Add(call.ArgAt<SettingsLicenseViewerDialogViewModel>(0));
                    return Task.CompletedTask;
                });
            interaction.CopyTextAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(true));

            var gate = new TaskCompletionSource<SettingsUpdateCheckOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            var callCount = 0;
            var handler = new DelegateSettingsUpdateCheckHandler(async ct =>
            {
                callCount++;
                if (callCount == 1)
                {
                    return await gate.Task.WaitAsync(ct);
                }

                throw new HttpRequestException("Simulated network timeout");
            });

            var shell = Substitute.For<IPlatformShellService>();
            using var sut = new SettingsViewModel(
                settingsService,
                appPaths: appPaths,
                platformShellService: shell,
                interactionService: interaction,
                updateCheckHandler: handler,
                appVersionOverride: "1.0.0");

            // Launch-discovered update already dismissed in settings.json stays dismissed
            sut.ApplyAvailableUpdate(new AppUpdateNotification("v2.0.0", new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v2.0.0")));
            sut.HasAvailableUpdate.ShouldBeTrue();
            sut.IsAvailableUpdateDismissed.ShouldBeTrue();
            sut.DismissAvailableUpdateCommand.CanExecute(null).ShouldBeFalse();

            // In-flight manual check sets IsCheckingForUpdates and blocks concurrent check
            var inFlight = sut.CheckForUpdatesCommand.ExecuteAsync(null);
            sut.IsCheckingForUpdates.ShouldBeTrue();
            sut.UpdateCheckStatus.ShouldBe(SettingsUpdateCheckStatus.Checking);
            sut.CheckForUpdatesCommand.CanExecute(null).ShouldBeFalse();

            gate.SetResult(SettingsUpdateCheckOutcome.UpToDate("1.0.0"));
            await inFlight;
            sut.IsCheckingForUpdates.ShouldBeFalse();
            sut.UpdateCheckStatus.ShouldBe(SettingsUpdateCheckStatus.UpToDate);

            // Exception from handler surfaces concise inline error status without throwing
            await sut.CheckForUpdatesCommand.ExecuteAsync(null);
            sut.UpdateCheckStatus.ShouldBe(SettingsUpdateCheckStatus.Error);
            sut.IsUpdateCheckError.ShouldBeTrue();
            sut.UpdateCheckStatusMessage.ShouldContain("Simulated network timeout");

            // LICENSE always resolves from AppBaseDirectory (working-directory immune), and viewer Copy/Open work
            await sut.ViewLicenseCommand.ExecuteAsync(null);
            shownDocs.Count.ShouldBe(1);
            shownDocs[0].Content.ShouldBe("APP_BASE_LICENSE_CONTENT");
            await shownDocs[0].CopyContentCommand.ExecuteAsync(null);
            shownDocs[0].ActionStatusMessage!.ShouldContain("Copied");
            shownDocs[0].OpenExternallyCommand.Execute(null);
            shell.Received(1).OpenFile(Path.Combine(appDir, "LICENSE"));
        }
        finally
        {
            if (Directory.Exists(sandbox))
            {
                Directory.Delete(sandbox, recursive: true);
            }
        }
    }

    private sealed class InlineUiDispatcher : IUiDispatcher
    {
        public static InlineUiDispatcher Instance { get; } = new();
        public bool CheckAccess() => true;
        public void Post(Action action, DispatcherPriority priority) => action();
    }
}
