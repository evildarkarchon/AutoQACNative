using AutoQACNative.App.Logging;
using AutoQACNative.App.Services;
using AutoQACNative.App.Tests.ViewModels;
using AutoQACNative.App.ViewModels;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.App.Views.Pages;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using FluentIcons.Avalonia.Fluent;
using NSubstitute;
using Serilog.Events;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.PageViews;

[Collection("HeadlessMainWindow")]
public sealed class SettingsViewHeadlessTests : IDisposable
{
    private readonly string _sandboxRoot;

    public SettingsViewHeadlessTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"SettingsView_{Guid.NewGuid():N}");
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
    public void SettingsView_RendersAllSixOrderedSections_AttachesDefaultInteractionService_AndFocusesPrimaryControl()
    {
        var settingsService = new InMemorySettingsService();
        using var defaultVm = new SettingsViewModel(settingsService);
        defaultVm.InteractionService.ShouldBeNull();

        var (window1, view1) = CreateHostWindow(defaultVm);
        window1.Show();
        try
        {
            FlushLayout(window1);

            defaultVm.InteractionService.ShouldBeSameAs(view1.DefaultInteractionService);

            // Verify all 6 sections exist and appear in exact canonical order.
            var stack = view1.FindControl<StackPanel>("SettingsSectionsStack")!;
            var sectionHeadings = stack.Children
                .OfType<Border>()
                .SelectMany(static b => b.GetVisualDescendants().OfType<TextBlock>())
                .Where(static tb => AutomationProperties.GetHeadingLevel(tb) == 2)
                .Select(static tb => tb.Text)
                .ToArray();

            sectionHeadings.ShouldBe(
            [
                "Appearance",
                "Paths & Output",
                "Backups",
                "Execution & LOOT",
                "Diagnostics & Logging",
                "About & Licenses"
            ]);

            view1.FocusPrimaryControl().ShouldBeTrue();
            view1.FindControl<ComboBox>("ThemeModeComboBox")!.IsFocused.ShouldBeTrue();
        }
        finally
        {
            window1.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }

        // Detached -> default interaction service detaches cleanly.
        defaultVm.InteractionService.ShouldBeNull();

        // Pre-injected InteractionService double is never overwritten by the view.
        var injectedDouble = Substitute.For<ISettingsInteractionService>();
        using var injectedVm = new SettingsViewModel(settingsService, interactionService: injectedDouble);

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
    public async Task SettingsView_InteractiveFlows_MicaNote_BackupWarnings_RetentionStepper_LiveLoggingSwitch_LicenseViewer_AndUpdateCheck()
    {
        var ct = TestContext.Current.CancellationToken;
        var appDir = Path.Combine(_sandboxRoot, "app");
        var cfgDir = Path.Combine(_sandboxRoot, "cfg");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(cfgDir);
        await File.WriteAllTextAsync(Path.Combine(appDir, "LICENSE"), "GNU GENERAL PUBLIC LICENSE Version 3", ct);

        var appPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = cfgDir,
            LocalAppDataDirectory = Path.Combine(_sandboxRoot, "local"),
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });

        var settingsService = new InMemorySettingsService();
        var levelController = new SerilogLoggingLevelController(initialVerboseDiagnosticLogging: false);
        var shell = Substitute.For<IPlatformShellService>();
        var bundleService = Substitute.For<IDiagnosticBundleService>();
        bundleService.PreviewBundleAsync(Arg.Any<DiagnosticBundleRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new DiagnosticBundlePreview(
                TargetGame.SkyrimSE,
                "AutoQACNative_Diagnostics_Test.zip",
                RedactPaths: true,
                Entries: [new DiagnosticBundleEntryPreview("diagnostics.json", DiagnosticBundleEntryKind.Metadata, "Metadata", 256, true)],
                PrivacyNotes: ["Plugin filenames remain unredacted."],
                ExcludedCategories: ["Plugin binaries", "Backups"],
                ExcludesPluginBinariesAndBackups: true,
                LatestReportIncluded: false,
                LatestReportTruncated: false)));

        var updateHandler = new DelegateSettingsUpdateCheckHandler(_ =>
            Task.FromResult(SettingsUpdateCheckOutcome.UpdateAvailable(
                "1.4.0",
                new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.4.0"),
                "Fixes and improvements")));

        using var vm = new SettingsViewModel(
            settingsService,
            gameRegistry: ViewModelTestHarness.CreateGameRegistry(out _, out _),
            loggingLevelController: levelController,
            appPaths: appPaths,
            platformShellService: shell,
            diagnosticBundleService: bundleService,
            updateCheckHandler: updateHandler,
            appVersionOverride: "1.3.0");
        vm.UpdateContext(TargetGame.SkyrimSE, "Skyrim SE/AE", @"C:\Games\SkyrimSE\Data");

        var (window, view) = CreateHostWindow(vm);
        var modalStates = new List<bool>();
        view.ModalDialogStateChanged += (_, isOpen) => modalStates.Add(isOpen);

        var presentedLicenseDocs = new List<SettingsLicenseViewerDialogViewModel>();
        view.DefaultInteractionService.LicenseDocumentDialogPresenter = (docVm, _) =>
        {
            presentedLicenseDocs.Add(docVm);
            return Task.CompletedTask;
        };
        view.DefaultInteractionService.DiagnosticBundleDialogPresenter = (_, _) => Task.FromResult(false);

        window.Show();
        try
        {
            FlushLayout(window);

            // 1. Appearance: High Contrast disables Mica checkbox and reveals explanatory note.
            var useMicaBox = view.FindControl<CheckBox>("UseMicaCheckBox")!;
            var micaNote = view.FindControl<TextBlock>("MicaBackdropStatusNoteText")!;
            useMicaBox.IsEffectivelyEnabled.ShouldBeTrue();
            micaNote.IsVisible.ShouldBeFalse();

            vm.UpdatePlatformBackdropCapabilities(isHighContrastActive: true, isMicaAvailable: true);
            FlushLayout(window);
            useMicaBox.IsEffectivelyEnabled.ShouldBeFalse();
            micaNote.IsVisible.ShouldBeTrue();
            micaNote.Text!.ShouldContain("High Contrast");

            // 2. Paths & Output: Alternate Output inside Data/ shows validation error banner.
            vm.AlternateOutputEnabled = true;
            vm.AlternateOutputDir = @"C:\Games\SkyrimSE\Data\NestedOut";
            FlushLayout(window);
            view.FindControl<Border>("AlternateOutputValidationErrorBanner")!.IsVisible.ShouldBeTrue();

            // 3. Backups: Disable Backups reveals inline safety warning; Unlimited disables retention stepper.
            vm.BackupEnabled = false;
            FlushLayout(window);
            view.FindControl<Border>("BackupDisabledWarningBanner")!.IsVisible.ShouldBeTrue();

            var retentionBox = view.FindControl<TextBox>("BackupRetentionCountTextBox")!;
            var incButton = view.FindControl<Button>("IncrementBackupRetentionButton")!;
            retentionBox.IsEffectivelyEnabled.ShouldBeTrue();
            incButton.Command!.Execute(null);
            FlushLayout(window);
            retentionBox.Text.ShouldBe("6");

            vm.IsBackupRetentionUnlimited = true;
            FlushLayout(window);
            retentionBox.IsEffectivelyEnabled.ShouldBeFalse();
            view.FindControl<TextBlock>("BackupRetentionSummaryText")!.Text!.ShouldContain("Unlimited");

            // 4. Diagnostics & Logging: toggling verbose logging updates live Serilog LoggingLevelSwitch immediately.
            var verboseBox = view.FindControl<CheckBox>("VerboseDiagnosticLoggingCheckBox")!;
            verboseBox.IsChecked = true;
            FlushLayout(window);
            levelController.LevelSwitch.MinimumLevel.ShouldBe(LogEventLevel.Debug);
            view.FindControl<TextBlock>("LoggingLevelStatusTextBlock")!.Text!.ShouldContain("Debug");
            view.FindControl<SelectableTextBlock>("LogsDirectoryPathText")!.Text.ShouldBe(appPaths.LogsDirectory);
            view.FindControl<SelectableTextBlock>("ReportsDirectoryPathText")!.Text.ShouldBe(appPaths.ReportsDirectory);

            // Diagnostic bundle export raises ModalDialogStateChanged(true, false).
            await vm.ExportDiagnosticBundleCommand.ExecuteAsync(null);
            FlushLayout(window);
            modalStates.ShouldBe([true, false]);

            // 5. About & Licenses: GPLv3 §6(d) URL, LICENSE & missing THIRD-PARTY-NOTICES viewer, manual update check.
            view.FindControl<TextBlock>("AppVersionDisplayText")!.Text.ShouldBe("v1.3.0");
            view.FindControl<TextBlock>("LicenseBadgeText")!.Text.ShouldBe("GPL-3.0-only");
            view.FindControl<SelectableTextBlock>("CorrespondingSourceUrlText")!.Text
                .ShouldBe("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.3.0");

            await vm.ViewLicenseCommand.ExecuteAsync(null);
            await vm.ViewThirdPartyNoticesCommand.ExecuteAsync(null);
            FlushLayout(window);
            presentedLicenseDocs.Count.ShouldBe(2);
            presentedLicenseDocs[0].FileExistsOnDisk.ShouldBeTrue();
            presentedLicenseDocs[1].FileExistsOnDisk.ShouldBeFalse();
            modalStates.ShouldBe([true, false, true, false, true, false]);

            await vm.CheckForUpdatesCommand.ExecuteAsync(null);
            FlushLayout(window);
            view.FindControl<Border>("AvailableUpdateCard")!.IsVisible.ShouldBeTrue();
            view.FindControl<TextBlock>("AvailableUpdateVersionText")!.Text!.ShouldContain("1.4.0");

            // 6. Active-run locking displays RunActiveLockBanner and locks run-config controls while keeping diagnostics/about active.
            vm.SetRunActive(true);
            FlushLayout(window);
            view.FindControl<Border>("RunActiveLockBanner")!.IsVisible.ShouldBeTrue();
            view.FindControl<TextBox>("CustomDataPathTextBox")!.IsEffectivelyEnabled.ShouldBeFalse();
            view.FindControl<CheckBox>("BackupEnabledCheckBox")!.IsEffectivelyEnabled.ShouldBeFalse();
            view.FindControl<CheckBox>("StopOnFirstErrorCheckBox")!.IsEffectivelyEnabled.ShouldBeFalse();
            view.FindControl<CheckBox>("VerboseDiagnosticLoggingCheckBox")!.IsEffectivelyEnabled.ShouldBeTrue();
            view.FindControl<Button>("OpenLogsFolderButton")!.IsEffectivelyEnabled.ShouldBeTrue();
            view.FindControl<Button>("CheckForUpdatesButton")!.IsEffectivelyEnabled.ShouldBeTrue();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public void SettingsView_AndLicenseViewerDialog_RenderAcrossLightDarkHighContrast_AndPassAccessibilityAudit()
    {
        var settingsService = new InMemorySettingsService();
        using var vm = new SettingsViewModel(
            settingsService,
            gameRegistry: ViewModelTestHarness.CreateGameRegistry(out _, out _),
            appVersionOverride: "1.0.0");
        vm.UpdateContext(TargetGame.SkyrimSE, "Skyrim SE/AE", @"C:\Games\SkyrimSE\Data");
        vm.BackupEnabled = false;
        vm.BackupRootOverride = @"C:\Games\SkyrimSE\Data\Backups";
        vm.AlternateOutputEnabled = true;
        vm.AlternateOutputDir = @"C:\Games\SkyrimSE\Data\Out";
        vm.UpdatePlatformBackdropCapabilities(isHighContrastActive: false, isMicaAvailable: false);
        vm.ApplyAvailableUpdate(new AppUpdateNotification("1.1.0", new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.1.0"), "Release notes"));
        vm.SetRunActive(true);

        var licenseDialogView = new SettingsLicenseViewerDialogView
        {
            DataContext = new SettingsLicenseViewerDialogViewModel(
                documentTitle: "Third-Party Notices",
                expectedFilePath: @"C:\Tools\AutoQACNative\THIRD-PARTY-NOTICES.txt",
                content: "Fallback notice text",
                fileExistsOnDisk: false,
                fallbackUrl: vm.CorrespondingSourceUrl,
                openFallbackUrl: _ => { },
                copyTextAsync: (_, _) => Task.FromResult(true))
        };

        var settingsView = new SettingsView { DataContext = vm };
        var app = Application.Current!;
        var originalVariant = app.RequestedThemeVariant;

        var window = new Window
        {
            Width = 1000,
            Height = 900,
            Content = new Grid
            {
                RowDefinitions = RowDefinitions.Parse("*,Auto"),
                Children = { settingsView, licenseDialogView }
            }
        };
        Grid.SetRow(licenseDialogView, 1);

        window.Show();
        try
        {
            ThemeVariant[] variants = [ThemeVariant.Light, ThemeVariant.Dark, FluentAvaloniaTheme.HighContrastTheme];
            foreach (var variant in variants)
            {
                app.RequestedThemeVariant = variant;
                FlushLayout(window);

                AssertVisualTreeAccessibility(settingsView);
                AssertVisualTreeAccessibility(licenseDialogView);
            }
        }
        finally
        {
            app.RequestedThemeVariant = originalVariant;
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    private static (Window Window, SettingsView View) CreateHostWindow(SettingsViewModel vm)
    {
        var view = new SettingsView { DataContext = vm };
        var window = new Window
        {
            Width = 960,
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
}
