using System.ComponentModel;
using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Controls;
using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.App.Views.Pages;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Loot;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using AutoQACNative.Core.Storage;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.PageViews;

[Collection("HeadlessMainWindow")]
public sealed class BackupsViewHeadlessTests : IDisposable
{
    private readonly string _sandboxRoot;

    public BackupsViewHeadlessTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"BackupsView_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_sandboxRoot);
    }

    public void Dispose()
    {
        HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    [AvaloniaFact]
    public void BackupsView_EmptyState_AttachesDefaultInteractionService_PreservesInjectedDouble_AndFocusesPrimaryControl()
    {
        // 1. Null InteractionService -> view attaches DefaultInteractionService on mount and detaches on close.
        var defaultVm = new BackupsViewModel();
        defaultVm.InteractionService.ShouldBeNull();

        var (window1, view1) = CreateHostWindow(defaultVm);
        window1.Show();
        try
        {
            FlushLayout(window1);

            defaultVm.InteractionService.ShouldBeSameAs(view1.DefaultInteractionService);
            view1.FindControl<Border>("EmptyBackupsStateContainer")!.IsVisible.ShouldBeTrue();
            view1.FindControl<ScrollViewer>("BackupRunsListContainer")!.IsVisible.ShouldBeFalse();
            view1.FindControl<Button>("ClearAllBackupsButton")!.IsEffectivelyEnabled.ShouldBeFalse();

            view1.FocusPrimaryControl().ShouldBeTrue();
            view1.FindControl<Button>("BackupsRefreshButton")!.IsFocused.ShouldBeTrue();
        }
        finally
        {
            window1.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }

        defaultVm.InteractionService.ShouldBeNull();

        // 2. Pre-injected InteractionService double -> view NEVER overwrites it.
        var injectedDouble = Substitute.For<IBackupsInteractionService>();
        var injectedVm = new BackupsViewModel(interactionService: injectedDouble);

        var (window2, _) = CreateHostWindow(injectedVm);
        window2.Show();
        try
        {
            FlushLayout(window2);
            injectedVm.InteractionService.ShouldBeSameAs(injectedDouble);
        }
        finally
        {
            window2.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }

        injectedVm.InteractionService.ShouldBeSameAs(injectedDouble);
    }

    [AvaloniaFact]
    public async Task BackupsView_RendersSummaryRunCardsAllFourDiskStateBadges_AndRaisesModalDialogStateChangedOnConfirmations()
    {
        var ct = TestContext.Current.CancellationToken;
        var backupService = Substitute.For<IBackupService>();
        var shellService = Substitute.For<IPlatformShellService>();
        var settingsService = new ViewModels.InMemorySettingsService(new AppSettings
        {
            BackupEnabled = true,
            BackupRetentionCount = 5
        });

        var dataDir = @"C:\Games\SkyrimSE\Data";
        var runDir = @"C:\Backups\SkyrimSE\2026-12-03_12-00-00_12345678";
        var entries = new[]
        {
            CreatePluginEntry("Pre.esp", 0x10000001, 0x10000002),
            CreatePluginEntry("Post.esp", 0x20000001, 0x20000002),
            CreatePluginEntry("Drift.esp", 0x30000001, 0x30000002),
            CreatePluginEntry("Missing.esp", 0x40000001, 0x40000002)
        };
        var runInfo = new BackupRunInfo(
            runDir,
            "2026-12-03_12-00-00_12345678",
            CreateManifest(entries, dataDir),
            TotalSizeBytes: 1_048_576,
            Plugins:
            [
                new BackupPluginStatus(entries[0], Path.Combine(runDir, "Pre.esp"), true, BackupDiskState.MatchesPreClean, 0x10000001),
                new BackupPluginStatus(entries[1], Path.Combine(runDir, "Post.esp"), true, BackupDiskState.MatchesPostClean, 0x20000002),
                new BackupPluginStatus(entries[2], Path.Combine(runDir, "Drift.esp"), true, BackupDiskState.Crc32Drift, 0x99999999),
                new BackupPluginStatus(entries[3], Path.Combine(runDir, "Missing.esp"), true, BackupDiskState.FileMissing, null)
            ]);

        var listedRuns = new List<BackupRunInfo> { runInfo };
        backupService.ListRunsAsync(TargetGame.SkyrimSE, dataDir, null, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(new BackupRunListResult(
                TargetGame.SkyrimSE,
                @"C:\Backups\SkyrimSE",
                listedRuns.ToArray(),
                listedRuns.Sum(static r => r.TotalSizeBytes),
                [])));
        backupService.ClearAllBackupsAsync(TargetGame.SkyrimSE, null, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                var freed = listedRuns.Sum(static r => r.TotalSizeBytes);
                var count = listedRuns.Count;
                listedRuns.Clear();
                return Task.FromResult(new BackupDeleteResult(count, freed));
            });

        var vm = new BackupsViewModel(
            backupService: backupService,
            platformShellService: shellService,
            settingsService: settingsService);

        await vm.LoadBackupsAsync(TargetGame.SkyrimSE, dataDir, cancellationToken: ct);

        var (window, view) = CreateHostWindow(vm);
        var modalStates = new List<bool>();
        view.ModalDialogStateChanged += (_, isOpen) => modalStates.Add(isOpen);

        var confirmDecisions = new Queue<bool>([false, true]);
        view.DefaultInteractionService.ConfirmationDialogPresenter = (_, _) =>
            Task.FromResult(confirmDecisions.Dequeue());

        window.Show();
        try
        {
            FlushLayout(window);

            view.FindControl<SelectableTextBlock>("BackupDirectoryPathText")!.Text.ShouldBe(@"C:\Backups\SkyrimSE");
            view.FindControl<TextBlock>("RetentionPolicySummaryText")!.Text.ShouldBe("Keep last 5 Backups per Plugin");
            view.FindControl<TextBlock>("TotalDiskUsageText")!.Text.ShouldBe("1 MB");
            view.FindControl<ScrollViewer>("BackupRunsListContainer")!.IsVisible.ShouldBeTrue();

            // Verify all 4 BackupDiskStateBadge pills render with canonical labels
            var diskBadges = view.GetVisualDescendants().OfType<BackupDiskStateBadge>().ToList();
            diskBadges.Select(static b => b.Label).ShouldBe(
            [
                "Matches Pre-Clean",
                "Matches Post-Clean",
                "CRC-32 Drift",
                "File Missing"
            ]);

            // Open Backup Folder invokes platform shell
            var openFolderBtn = view.FindControl<Button>("OpenBackupFolderButton")!;
            openFolderBtn.IsEffectivelyEnabled.ShouldBeTrue();
            vm.OpenBackupFolderCommand.Execute(null);
            shellService.Received(1).OpenFolder(@"C:\Backups\SkyrimSE");

            // Active-run locking disables destructive and restore buttons across the visual tree
            vm.SetRunActive(true);
            FlushLayout(window);

            view.FindControl<Button>("ClearAllBackupsButton")!.IsEffectivelyEnabled.ShouldBeFalse();
            view.FindControl<Button>("BackupsRefreshButton")!.IsEffectivelyEnabled.ShouldBeFalse();
            var undoButton = view.GetVisualDescendants().OfType<Button>()
                .Single(static b => (AutomationProperties.GetName(b) ?? string.Empty).StartsWith("Undo Whole Run", StringComparison.Ordinal));
            var deleteButton = view.GetVisualDescendants().OfType<Button>()
                .Single(static b => (AutomationProperties.GetName(b) ?? string.Empty).StartsWith("Delete Backup Run", StringComparison.Ordinal));
            var restoreButtons = view.GetVisualDescendants().OfType<Button>()
                .Where(static b => (AutomationProperties.GetName(b) ?? string.Empty).StartsWith("Restore ", StringComparison.Ordinal))
                .ToList();

            undoButton.IsEffectivelyEnabled.ShouldBeFalse();
            deleteButton.IsEffectivelyEnabled.ShouldBeFalse();
            restoreButtons.Count.ShouldBe(4);
            restoreButtons.ShouldAllBe(static b => !b.IsEffectivelyEnabled);

            vm.SetRunActive(false);
            FlushLayout(window);

            undoButton.IsEffectivelyEnabled.ShouldBeTrue();
            deleteButton.IsEffectivelyEnabled.ShouldBeTrue();
            restoreButtons.ShouldAllBe(static b => b.IsEffectivelyEnabled);

            // Clear All: first cancelled, second confirmed -> ModalDialogStateChanged fires cleanly
            await vm.ClearAllCommand.ExecuteAsync(null);
            FlushLayout(window);
            modalStates.ShouldBe([true, false]);
            vm.Runs.Count.ShouldBe(1);

            await vm.ClearAllCommand.ExecuteAsync(null);
            FlushLayout(window);
            modalStates.ShouldBe([true, false, true, false]);
            vm.Runs.ShouldBeEmpty();
            view.FindControl<Border>("EmptyBackupsStateContainer")!.IsVisible.ShouldBeTrue();
            view.FindControl<Border>("StatusInfoBanner")!.IsVisible.ShouldBeTrue();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public void BackupRestoreDialogView_InteractiveCheckboxAndIntegrityBlock_SyncContentDialogButtonsAndWarnings()
    {
        var masterKey = PluginKey.Parse("MasterA.esm");
        var depKey = PluginKey.Parse("ChildB.esp");
        var masterEntry = CreatePluginEntry("MasterA.esm", 0x11110001, 0x11110002);
        var depEntry = CreatePluginEntry("ChildB.esp", 0x22220001, 0x22220002, cleanedMasters: ["MasterA.esm"]);
        var manifest = CreateManifest([masterEntry, depEntry], @"C:\Games\SkyrimSE\Data");

        var masterItem = new BackupRestorePlanItem(
            masterEntry,
            @"C:\Backups\Run1\MasterA.esm",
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
            @"C:\Backups\Run1\ChildB.esp",
            @"C:\Games\SkyrimSE\Data\ChildB.esp",
            BackupIntegrityValid: true,
            ActualBackupCrc32: 0x22220001,
            DiskState: BackupDiskState.Crc32Drift,
            CurrentDiskCrc32: 0x99999999,
            Warnings: [depDriftWarning]);

        var primaryPlan = new BackupRestorePlan(
            @"C:\Backups\Run1",
            manifest,
            @"C:\Games\SkyrimSE\Data",
            IsDataPathMismatch: false,
            Items: [masterItem],
            Warnings: [],
            MasterDependentAdvisories:
            [
                new BackupMasterDependentAdvisory(masterKey, [depKey], "Restoring MasterA.esm may affect dependent ChildB.esp.")
            ]);
        var expandedPlan = new BackupRestorePlan(
            @"C:\Backups\Run1",
            manifest,
            @"C:\Games\SkyrimSE\Data",
            IsDataPathMismatch: false,
            Items: [masterItem, depItem],
            Warnings: [depDriftWarning],
            MasterDependentAdvisories: []);

        var dialog = AvaloniaBackupsInteractionService.BuildBackupRestoreDialog(
            new BackupRestoreDialogRequest(primaryPlan, IsSinglePluginRestore: true, ExpandedDependentsPlan: expandedPlan),
            out var dialogVm);
        PropertyChangedEventHandler sync = (_, _) => AvaloniaBackupsInteractionService.ApplyDialogPresentation(dialog, dialogVm);
        dialogVm.PropertyChanged += sync;

        var dialogView = dialog.Content.ShouldBeOfType<BackupRestoreDialogView>();
        var window = new Window { Width = 620, Height = 520, Content = dialogView };
        window.Show();
        try
        {
            FlushLayout(window);

            // Initially unchecked: Restore Backup, Primary default, warnings hidden, advisory checkbox visible
            dialog.IsPrimaryButtonEnabled.ShouldBeTrue();
            dialog.PrimaryButtonText.ShouldBe("Restore Backup");
            dialog.DefaultButton.ShouldBe(FAContentDialogButton.Primary);
            dialogView.FindControl<Border>("BatchedWarningsBlock")!.IsVisible.ShouldBeFalse();
            dialogView.FindControl<Border>("MasterDependentAdvisoryBlock")!.IsVisible.ShouldBeTrue();

            var checkbox = dialogView.FindControl<CheckBox>("IncludeMasterDependentsCheckBox")!;
            checkbox.IsChecked.ShouldBe(false);

            // Toggle checkbox in UI -> switches to expanded plan with ChildB.esp drift warning & "Restore Anyway"
            checkbox.IsChecked = true;
            FlushLayout(window);

            dialogVm.IncludeMasterDependents.ShouldBeTrue();
            dialogView.FindControl<Border>("BatchedWarningsBlock")!.IsVisible.ShouldBeTrue();
            dialog.PrimaryButtonText.ShouldBe("Restore Anyway");
            dialog.DefaultButton.ShouldBe(FAContentDialogButton.Close);

            var result = dialogVm.BuildConfirmedResult();
            result.IncludeMasterDependents.ShouldBeTrue();
            result.SelectedPlugins.ShouldBe([masterKey, depKey]);
            result.ConfirmationOptions.AllowOverwriteDrifted.ShouldBeTrue();

            // Integrity-failed plan -> dialog strictly disables Primary button ("Backup Restore Blocked")
            var corruptWarning = new BackupRestoreWarning(
                BackupRestoreWarningKind.BackupIntegrityFailed,
                masterKey,
                "Backup pre-clean CRC-32 verification failed.");
            var corruptPlan = new BackupRestorePlan(
                @"C:\Backups\Run1",
                manifest,
                @"C:\Games\SkyrimSE\Data",
                IsDataPathMismatch: false,
                Items:
                [
                    new BackupRestorePlanItem(
                        masterEntry,
                        @"C:\Backups\Run1\MasterA.esm",
                        @"C:\Games\SkyrimSE\Data\MasterA.esm",
                        BackupIntegrityValid: false,
                        ActualBackupCrc32: 0xDEAD0000,
                        DiskState: BackupDiskState.MatchesPostClean,
                        CurrentDiskCrc32: 0x11110002,
                        Warnings: [corruptWarning])
                ],
                Warnings: [corruptWarning],
                MasterDependentAdvisories: []);

            var blockedDialog = AvaloniaBackupsInteractionService.BuildBackupRestoreDialog(
                new BackupRestoreDialogRequest(corruptPlan, IsSinglePluginRestore: true),
                out var blockedVm);

            blockedVm.CanRestoreAny.ShouldBeFalse();
            blockedDialog.Title.ShouldBe("Backup Restore Blocked");
            blockedDialog.IsPrimaryButtonEnabled.ShouldBeFalse();
            blockedDialog.CloseButtonText.ShouldBe("OK");
        }
        finally
        {
            dialogVm.PropertyChanged -= sync;
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task BackupsView_AndRestoreDialogView_RenderAcrossLightDarkHighContrast_AndPassAccessibilityAudit()
    {
        var ct = TestContext.Current.CancellationToken;
        var backupService = Substitute.For<IBackupService>();
        var dataDir = @"C:\Games\SkyrimSE\Data";
        var runDir = @"C:\Backups\SkyrimSE\2026-12-03_12-00-00_aabbccdd";
        var entry = CreatePluginEntry("MasterA.esm", 0x11111111, 0x22222222, restoredAtUtc: DateTimeOffset.UtcNow);
        var runInfo = new BackupRunInfo(
            runDir,
            "2026-12-03_12-00-00_aabbccdd",
            CreateManifest([entry], @"C:\OldInstall\Data"),
            TotalSizeBytes: 8192,
            Plugins:
            [
                new BackupPluginStatus(entry, Path.Combine(runDir, "MasterA.esm"), false, BackupDiskState.Crc32Drift, 0x99999999)
            ]);
        var warning = new BackupRunWarning(
            @"C:\Backups\SkyrimSE\broken_run",
            "broken_run",
            "manifest.json is missing");

        backupService.ListRunsAsync(TargetGame.SkyrimSE, dataDir, null, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new BackupRunListResult(
                TargetGame.SkyrimSE,
                @"C:\Backups\SkyrimSE",
                [runInfo],
                8192,
                [warning])));
        backupService.IsBackupRootInsideDataDirectory(dataDir, null).Returns(true);

        var vm = new BackupsViewModel(backupService: backupService);
        await vm.LoadBackupsAsync(TargetGame.SkyrimSE, dataDir, cancellationToken: ct);
        vm.StatusMessage = "Restored 1 Plugin.";

        var dialogPlan = new BackupRestorePlan(
            runDir,
            CreateManifest([entry], @"C:\OldInstall\Data"),
            dataDir,
            IsDataPathMismatch: true,
            Items:
            [
                new BackupRestorePlanItem(
                    entry,
                    Path.Combine(runDir, "MasterA.esm"),
                    Path.Combine(dataDir, "MasterA.esm"),
                    BackupIntegrityValid: true,
                    ActualBackupCrc32: 0x11111111,
                    DiskState: BackupDiskState.Crc32Drift,
                    CurrentDiskCrc32: 0x99999999,
                    Warnings:
                    [
                        new BackupRestoreWarning(BackupRestoreWarningKind.Crc32Drift, entry.Plugin, "CRC-32 drift detected.")
                    ])
            ],
            Warnings:
            [
                new BackupRestoreWarning(BackupRestoreWarningKind.DataPathMismatch, null, "Active Data path differs from Backup path.")
            ],
            MasterDependentAdvisories:
            [
                new BackupMasterDependentAdvisory(entry.Plugin, [PluginKey.Parse("ChildB.esp")], "ChildB.esp was also cleaned in this run.")
            ]);

        var dialogView = new BackupRestoreDialogView
        {
            DataContext = new BackupRestoreDialogViewModel(
                new BackupRestoreDialogRequest(dialogPlan, IsSinglePluginRestore: true))
        };
        var backupsView = new BackupsView { DataContext = vm };

        var app = Application.Current!;
        var originalVariant = app.RequestedThemeVariant;
        var window = new Window
        {
            Width = 1240,
            Height = 860,
            Content = new Grid
            {
                RowDefinitions = RowDefinitions.Parse("*,Auto"),
                Children = { backupsView, dialogView }
            }
        };
        Grid.SetRow(dialogView, 1);

        window.Show();
        try
        {
            ThemeVariant[] variants = [ThemeVariant.Light, ThemeVariant.Dark, FluentAvaloniaTheme.HighContrastTheme];
            foreach (var variant in variants)
            {
                app.RequestedThemeVariant = variant;
                FlushLayout(window);

                AssertVisualTreeAccessibility(backupsView);
                AssertVisualTreeAccessibility(dialogView);
            }
        }
        finally
        {
            app.RequestedThemeVariant = originalVariant;
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    private static (Window Window, BackupsView View) CreateHostWindow(BackupsViewModel vm)
    {
        var view = new BackupsView { DataContext = vm };
        var window = new Window
        {
            Width = 1240,
            Height = 760,
            Content = view
        };
        return (window, view);
    }

    private static void FlushLayout(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void AssertVisualTreeAccessibility(Visual root)
    {
        foreach (var descendant in root.GetVisualDescendants())
        {
            if (descendant is SymbolIcon icon)
            {
                AutomationProperties.GetAccessibilityView(icon).ShouldBe(
                    AccessibilityView.Raw,
                    $"Decorative SymbolIcon ({icon.Symbol}) must use AccessibilityView.Raw.");
            }

            if (descendant is Button button && button.IsVisible && button.IsEffectivelyVisible && button.Focusable)
            {
                var hasVisibleText = button.Content is string s && !string.IsNullOrWhiteSpace(s)
                    || button.GetVisualDescendants().OfType<TextBlock>().Any(static tb => tb.IsVisible && !string.IsNullOrWhiteSpace(tb.Text));
                var autoName = AutomationProperties.GetName(button);
                var labeledBy = AutomationProperties.GetLabeledBy(button);

                if (!hasVisibleText)
                {
                    (string.IsNullOrWhiteSpace(autoName) && labeledBy is null).ShouldBeFalse(
                        $"Icon-only {button.GetType().Name} '{button.Name ?? "(unnamed)"}' must expose AutomationProperties.Name or LabeledBy.");
                }
            }

            if (descendant is TextBox textBox && textBox.IsVisible)
            {
                var autoName = AutomationProperties.GetName(textBox);
                var labeledBy = AutomationProperties.GetLabeledBy(textBox);
                (string.IsNullOrWhiteSpace(autoName) && labeledBy is null).ShouldBeFalse(
                    $"TextBox '{textBox.Name ?? "(unnamed)"}' must expose AutomationProperties.Name or LabeledBy.");
            }
        }
    }

    private static BackupPluginEntry CreatePluginEntry(
        string fileName,
        uint preCrc,
        uint postCrc,
        DateTimeOffset? restoredAtUtc = null,
        IReadOnlyList<string>? cleanedMasters = null)
        => new()
        {
            PluginFileName = fileName,
            PreCleanCrc32 = preCrc,
            PostCleanCrc32 = postCrc,
            PreCleanFileSize = 4096,
            PostCleanFileSize = 3900,
            ItmRemoved = 2,
            UdrRepaired = 1,
            RestoredAtUtc = restoredAtUtc,
            CleanedMasterDependencies = cleanedMasters ?? Array.Empty<string>()
        };

    private static BackupManifest CreateManifest(
        IReadOnlyList<BackupPluginEntry> plugins,
        string dataPath)
        => new()
        {
            SchemaVersion = BackupManifest.CurrentSchemaVersion,
            RunId = Guid.NewGuid(),
            CreatedAtUtc = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero),
            TargetGame = TargetGame.SkyrimSE,
            DataPath = dataPath,
            Plugins = plugins
        };
}
