using System.IO.Compression;
using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Tests.ViewModels;
using AutoQACNative.App.ViewModels;
using AutoQACNative.App.Views.Shell;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Diagnostics;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Logging;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using FluentIcons.Avalonia.Fluent;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.ShellViews;

[Collection("HeadlessMainWindow")]
public sealed class LiveLogDrawerHeadlessTests : IDisposable
{
    private readonly string _sandboxRoot;

    public LiveLogDrawerHeadlessTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"LiveLogDrawer_{Guid.NewGuid():N}");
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
    public void LiveLogDrawerView_CollapsedBadgesPreviewAndToggleExpand_ResetUnreadCountsAndUseVirtualizingFeed()
    {
        var fixture = CreateFixture();
        using var _ = fixture.ViewModel;

        var (window, view) = CreateHostWindow(fixture.ViewModel);
        window.Show();
        try
        {
            FlushLayout(window);

            var expandedBody = view.FindControl<Grid>("ExpandedDrawerBody")!;
            var resizeThumb = view.FindControl<Thumb>("DrawerResizeThumb")!;
            var warnBadge = view.FindControl<Border>("UnreadWarningsBadge")!;
            var errBadge = view.FindControl<Border>("UnreadErrorsBadge")!;
            var previewText = view.FindControl<TextBlock>("LatestPreviewTextBlock")!;
            var toggleButton = view.FindControl<Button>("ToggleLogDrawerButton")!;
            var listBox = view.FindControl<ListBox>("LogEntriesListBox")!;

            expandedBody.IsVisible.ShouldBeFalse();
            resizeThumb.IsVisible.ShouldBeFalse();
            warnBadge.IsVisible.ShouldBeFalse();
            errBadge.IsVisible.ShouldBeFalse();
            previewText.Text.ShouldBe("Ready");

            // Append entries while collapsed -> unread badges appear and latest significant preview updates.
            var now = DateTimeOffset.UtcNow;
            fixture.RingBuffer.Append(now, LogLevel.Information, "AutoQACNative.Engine", "Started QAC run");
            fixture.RingBuffer.Append(now.AddSeconds(1), LogLevel.Warning, "AutoQACNative.Engine", "Deleted NAVM warning");
            fixture.RingBuffer.Append(now.AddSeconds(2), LogLevel.Error, "AutoQACNative.Engine", "Failed to save plugin");
            fixture.RingBuffer.Append(now.AddSeconds(3), LogLevel.Debug, "AutoQACNative.Engine", "Per-record debug trace");
            FlushLayout(window);

            warnBadge.IsVisible.ShouldBeTrue();
            errBadge.IsVisible.ShouldBeTrue();
            view.FindControl<TextBlock>("UnreadWarningsText")!.Text.ShouldBe("Warn: 1");
            view.FindControl<TextBlock>("UnreadErrorsText")!.Text.ShouldBe("Err: 1");
            previewText.Text.ShouldNotBeNull();
            previewText.Text!.ShouldContain("[ERR]");
            previewText.Text!.ShouldContain("Failed to save plugin");

            // Click Logs toggle button -> expands drawer and resets unread badges.
            toggleButton.Command!.Execute(null);
            FlushLayout(window);

            expandedBody.IsVisible.ShouldBeTrue();
            resizeThumb.IsVisible.ShouldBeTrue();
            warnBadge.IsVisible.ShouldBeFalse();
            errBadge.IsVisible.ShouldBeFalse();
            fixture.ViewModel.UnreadWarningCount.ShouldBe(0);
            fixture.ViewModel.UnreadErrorCount.ShouldBe(0);

            // Verify virtualization panel & monospace typography.
            listBox.ItemsPanelRoot.ShouldBeOfType<VirtualizingStackPanel>();
            var realizedMono = listBox.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(tb => tb.Classes.Contains("tabular-mono"));
            realizedMono.ShouldNotBeNull();
            realizedMono!.FontFamily.Name.ShouldContain("Cascadia Mono");
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task LiveLogDrawerView_AndDiagnosticBundleDialog_RenderAcrossLightDarkHighContrast_AndPassAccessibilityAudit()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = CreateFixture(withRealFiles: true);
        using var _ = fixture.ViewModel;

        fixture.RingBuffer.Append(DateTimeOffset.UtcNow, LogLevel.Information, "AutoQACNative.Core", "Info log");
        fixture.RingBuffer.Append(DateTimeOffset.UtcNow, LogLevel.Warning, "AutoQACNative.Core", "Warn log");
        fixture.RingBuffer.Append(DateTimeOffset.UtcNow, LogLevel.Error, "AutoQACNative.Core", "Error log", "System.IO.IOException: locked");
        fixture.HealthMonitor.ReportFileSinkDegraded("Disk full on AppConfigRoot");
        fixture.ViewModel.IsExpanded = true;
        fixture.ViewModel.SearchQuery = "log";

        var preview = await fixture.BundleService.PreviewBundleAsync(
            new DiagnosticBundleRequest { TargetGame = TargetGame.SkyrimSE, RedactPaths = true },
            ct);
        var dialogVm = new DiagnosticBundleExportDialogViewModel(
            preview,
            isFileSinkDegraded: true,
            fileSinkDegradedReason: "Disk full on AppConfigRoot");

        var app = Application.Current!;
        var originalVariant = app.RequestedThemeVariant;

        var drawerView = new LiveLogDrawerView { DataContext = fixture.ViewModel };
        var dialogView = new DiagnosticBundleExportDialogView { DataContext = dialogVm };

        var window = new Window
        {
            Width = 1100,
            Height = 760,
            Content = new StackPanel
            {
                Spacing = 12,
                Children = { dialogView, drawerView }
            }
        };

        window.Show();
        try
        {
            ThemeVariant[] variants =
            [
                ThemeVariant.Light,
                ThemeVariant.Dark,
                FluentAvaloniaTheme.HighContrastTheme
            ];

            foreach (var variant in variants)
            {
                app.RequestedThemeVariant = variant;
                FlushLayout(window);

                var searchBox = drawerView.FindControl<TextBox>("LogSearchBox")!;
                AutomationProperties.GetLandmarkType(searchBox).ShouldBe(AutomationLandmarkType.Search);
                AutomationProperties.GetAccessibilityView(searchBox).ShouldBe(AccessibilityView.Control);
                AutomationProperties.GetName(searchBox).ShouldBe("Search live logs");

                AssertVisualTreeAccessibility(drawerView);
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

    [AvaloniaFact]
    public async Task LiveLogDrawerView_ResizeThumbDragAndKeyboardArrows_ClampAndPersistDrawerHeight()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = CreateFixture();
        using var _ = fixture.ViewModel;
        fixture.ViewModel.IsExpanded = true;

        var (window, view) = CreateHostWindow(fixture.ViewModel);
        window.Show();
        try
        {
            FlushLayout(window);

            var thumb = view.FindControl<Thumb>("DrawerResizeThumb")!;
            var expandedBody = view.FindControl<Grid>("ExpandedDrawerBody")!;

            expandedBody.Height.ShouldBe(UiPreferences.DefaultLogDrawerHeight);

            // Drag upward by 100 DIPs -> grows from 220 to 320 and persists to settings.
            thumb.RaiseEvent(new VectorEventArgs
            {
                RoutedEvent = Thumb.DragDeltaEvent,
                Vector = new Vector(0, -100),
                Source = thumb
            });
            thumb.RaiseEvent(new VectorEventArgs
            {
                RoutedEvent = Thumb.DragCompletedEvent,
                Vector = new Vector(0, -100),
                Source = thumb
            });
            await Task.Delay(30, ct);
            FlushLayout(window);

            fixture.ViewModel.DrawerHeight.ShouldBe(320);
            expandedBody.Height.ShouldBe(320);
            fixture.Settings.Current.Ui.LogDrawerHeight.ShouldBe(320);

            // Drag far upward -> clamps cleanly at MaxLogDrawerHeight (480).
            thumb.RaiseEvent(new VectorEventArgs
            {
                RoutedEvent = Thumb.DragDeltaEvent,
                Vector = new Vector(0, -600),
                Source = thumb
            });
            thumb.RaiseEvent(new VectorEventArgs
            {
                RoutedEvent = Thumb.DragCompletedEvent,
                Vector = new Vector(0, -600),
                Source = thumb
            });
            await Task.Delay(30, ct);
            FlushLayout(window);

            fixture.ViewModel.DrawerHeight.ShouldBe(UiPreferences.MaxLogDrawerHeight);
            expandedBody.Height.ShouldBe(UiPreferences.MaxLogDrawerHeight);
            fixture.Settings.Current.Ui.LogDrawerHeight.ShouldBe(UiPreferences.MaxLogDrawerHeight);

            // Keyboard Down arrow shrinks by 16 DIPs and persists.
            var downArgs = RaiseKeyDown(thumb, Key.Down, KeyModifiers.None);
            await Task.Delay(30, ct);
            FlushLayout(window);

            downArgs.Handled.ShouldBeTrue();
            fixture.ViewModel.DrawerHeight.ShouldBe(UiPreferences.MaxLogDrawerHeight - 16);
            fixture.Settings.Current.Ui.LogDrawerHeight.ShouldBe(UiPreferences.MaxLogDrawerHeight - 16);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task LiveLogDrawerView_SearchFocusEscClear_CopyVisible_OpenLogsFolder_AndAutoScrollPause()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = CreateFixture();
        using var _ = fixture.ViewModel;
        fixture.ViewModel.IsExpanded = true;

        var copiedPayloads = new List<string>();
        var (window, view) = CreateHostWindow(fixture.ViewModel);
        view.ClipboardTextSetter = text =>
        {
            copiedPayloads.Add(text);
            return Task.CompletedTask;
        };

        window.Show();
        try
        {
            var baseTime = DateTimeOffset.UtcNow;
            for (var i = 1; i <= 80; i++)
            {
                var level = i % 10 == 0 ? LogLevel.Warning : LogLevel.Information;
                fixture.RingBuffer.Append(baseTime.AddMilliseconds(i), level, "AutoQACNative.Engine", $"Entry #{i}");
            }

            FlushLayout(window);

            var searchBox = view.FindControl<TextBox>("LogSearchBox")!;
            var clearSearchButton = view.FindControl<Button>("ClearSearchButton")!;
            var copyVisibleButton = view.FindControl<Button>("CopyVisibleButton")!;
            var openLogsButton = view.FindControl<Button>("OpenLogsFolderButton")!;
            var exportBundleButton = view.FindControl<Button>("ExportDiagnosticBundleButton")!;
            var listBox = view.FindControl<ListBox>("LogEntriesListBox")!;

            ToolTip.GetShowOnDisabled(copyVisibleButton).ShouldBeTrue();
            ToolTip.GetShowOnDisabled(exportBundleButton).ShouldBeTrue();

            // Contextual Ctrl+F focus hook focuses LogSearchBox.
            fixture.ViewModel.RequestFocusSearch();
            FlushLayout(window);
            searchBox.IsFocused.ShouldBeTrue();

            // Filtering reveals ClearSearchButton; Esc clears query cleanly.
            fixture.ViewModel.SearchQuery = "Entry #80";
            FlushLayout(window);
            clearSearchButton.IsVisible.ShouldBeTrue();
            fixture.ViewModel.FilteredEntries.Count.ShouldBe(1);

            // Copy Visible copies ONLY the filtered visible entry via ClipboardTextSetter.
            await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)copyVisibleButton.Command!).ExecuteAsync(null);
            FlushLayout(window);
            copiedPayloads.Count.ShouldBe(1);
            copiedPayloads[0].ShouldContain("Entry #80");
            copiedPayloads[0].ShouldNotContain("Entry #79");

            var esc = RaiseKeyDown(searchBox, Key.Escape, KeyModifiers.None);
            FlushLayout(window);
            esc.Handled.ShouldBeTrue();
            fixture.ViewModel.SearchQuery.ShouldBeEmpty();
            clearSearchButton.IsVisible.ShouldBeFalse();
            fixture.ViewModel.FilteredEntries.Count.ShouldBe(80);

            // Manual scroll-up on the ListBox's ScrollViewer pauses AutoScroll.
            var scrollViewer = listBox.Scroll as ScrollViewer
                ?? listBox.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            scrollViewer.ShouldNotBeNull();

            // Move to bottom first, then manually scroll up away from bottom.
            var maxOffset = Math.Max(0, scrollViewer!.Extent.Height - scrollViewer.Viewport.Height);
            maxOffset.ShouldBeGreaterThan(20);
            scrollViewer.Offset = new Vector(0, maxOffset);
            FlushLayout(window);
            fixture.ViewModel.AutoScroll = true;
            FlushLayout(window);

            scrollViewer.Offset = new Vector(0, 0);
            FlushLayout(window);

            fixture.ViewModel.AutoScroll.ShouldBeFalse();
            fixture.ViewModel.IsAutoScrollPausedByUserScroll.ShouldBeTrue();

            // Re-enabling AutoScroll toggles back ON and scrolls back toward bottom.
            fixture.ViewModel.AutoScroll = true;
            FlushLayout(window);
            scrollViewer.Offset.Y.ShouldBeGreaterThan(0);

            // Open Logs Folder invokes IPlatformShellService.
            openLogsButton.Command!.Execute(null);
            fixture.ShellService.Received(1).OpenFolder(fixture.AppPaths.LogsDirectory);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task LiveLogDrawerView_ExportDiagnosticBundle_ShowsBundledFilesRedactionOptOutAndDegradedNotice_AndWritesRealZip()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = CreateFixture(withRealFiles: true);
        using var _ = fixture.ViewModel;

        fixture.HealthMonitor.ReportFileSinkDegraded("Antivirus lock during rollover");
        fixture.ViewModel.IsExpanded = true;

        var modalTransitions = new List<bool>();
        var outputZipPath = Path.Combine(_sandboxRoot, "out", "bundle-test.zip");

        DiagnosticBundleExportDialogViewModel? presentedDialogVm = null;
        bool? initialCheckboxState = null;
        bool? degradedNoticeVisible = null;
        int? renderedEntryCount = null;

        var (window, view) = CreateHostWindow(fixture.ViewModel);
        view.ModalDialogStateChanged += (_, isOpen) => modalTransitions.Add(isOpen);
        view.DiagnosticBundleDialogPresenter = async dialogVm =>
        {
            presentedDialogVm = dialogVm;

            // Mount the actual DiagnosticBundleExportDialogView in a headless window to verify bindings & controls.
            var dialogControl = new DiagnosticBundleExportDialogView { DataContext = dialogVm };
            var dialogHost = new Window
            {
                Width = 640,
                Height = 600,
                Content = dialogControl
            };
            dialogHost.Show();
            try
            {
                FlushLayout(dialogHost);

                var redactCheckBox = dialogControl.FindControl<CheckBox>("RedactPathsCheckBox")!;
                var degradedBanner = dialogControl.FindControl<Border>("DegradedFileSinkNoticeBanner")!;
                var degradedText = dialogControl.FindControl<TextBlock>("DegradedFileSinkNoticeText")!;
                var bundledList = dialogControl.FindControl<ItemsControl>("BundledFilesList")!;

                initialCheckboxState = redactCheckBox.IsChecked;
                degradedNoticeVisible = degradedBanner.IsVisible;
                degradedText.Text.ShouldNotBeNullOrWhiteSpace();
                degradedText.Text!.ShouldContain("Antivirus lock during rollover");
                renderedEntryCount = bundledList.ItemCount;

                // User opts out of privacy redaction via checkbox.
                redactCheckBox.IsChecked = false;
                await dialogVm.RefreshPreviewAsync(ct);
                FlushLayout(dialogHost);

                dialogVm.RedactPaths.ShouldBeFalse();
                return true;
            }
            finally
            {
                dialogHost.Close();
            }
        };
        view.SaveBundleFilePathPicker = _ => Task.FromResult<string?>(outputZipPath);

        window.Show();
        try
        {
            FlushLayout(window);

            var exportButton = view.FindControl<Button>("ExportDiagnosticBundleButton")!;
            exportButton.IsEnabled.ShouldBeTrue();

            await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)exportButton.Command!).ExecuteAsync(null);
            FlushLayout(window);

            presentedDialogVm.ShouldNotBeNull();
            initialCheckboxState.ShouldBe(true);
            degradedNoticeVisible.ShouldBe(true);
            renderedEntryCount.ShouldNotBeNull();
            renderedEntryCount!.Value.ShouldBeGreaterThanOrEqualTo(3);
            modalTransitions.ShouldBe([true, false]);

            // Verify real .zip archive was created on disk with expected entries and unredacted path per opt-out.
            File.Exists(outputZipPath).ShouldBeTrue();
            using var archive = ZipFile.OpenRead(outputZipPath);
            var entryNames = archive.Entries.Select(e => e.FullName).ToList();
            entryNames.ShouldContain("diagnostics.json");
            entryNames.ShouldContain("logs/autoqac-20261203.log");
            entryNames.ShouldContain("config/settings.json");

            using var logReader = new StreamReader(archive.GetEntry("logs/autoqac-20261203.log")!.Open());
            var bundledLogText = await logReader.ReadToEndAsync(ct);
            bundledLogText.ShouldContain(@"C:\Users\Alice\Documents");

            var feedbackBanner = view.FindControl<Border>("StatusFeedbackBanner")!;
            feedbackBanner.IsVisible.ShouldBeTrue();
            view.FindControl<TextBlock>("StatusFeedbackText")!.Text!.ShouldContain("bundle-test.zip");
            view.FindControl<Button>("RevealBundleButton")!.IsVisible.ShouldBeTrue();

            // Second export leaving privacy redaction at default ON -> writes redacted <USERPROFILE> into zip.
            var redactedZipPath = Path.Combine(_sandboxRoot, "out", "bundle-redacted.zip");
            view.DiagnosticBundleDialogPresenter = dialogVm =>
            {
                dialogVm.RedactPaths.ShouldBeTrue();
                return Task.FromResult(true);
            };
            view.SaveBundleFilePathPicker = _ => Task.FromResult<string?>(redactedZipPath);

            await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)exportButton.Command!).ExecuteAsync(null);
            FlushLayout(window);

            File.Exists(redactedZipPath).ShouldBeTrue();
            using var redactedArchive = ZipFile.OpenRead(redactedZipPath);
            using var redactedLogReader = new StreamReader(redactedArchive.GetEntry("logs/autoqac-20261203.log")!.Open());
            var redactedLogText = await redactedLogReader.ReadToEndAsync(ct);
            redactedLogText.ShouldContain("<USERPROFILE>");
            redactedLogText.ShouldNotContain(@"C:\Users\Alice");
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public void LiveLogDrawerView_2000EntryCapVirtualizesListItems_LevelFilterAndClearWorkThroughControls()
    {
        var fixture = CreateFixture();
        using var _ = fixture.ViewModel;
        fixture.ViewModel.IsExpanded = true;

        var (window, view) = CreateHostWindow(fixture.ViewModel);
        window.Show();
        try
        {
            var baseTime = DateTimeOffset.UtcNow;
            for (var i = 1; i <= 2_050; i++)
            {
                var level = (i % 4) switch
                {
                    0 => LogLevel.Error,
                    1 => LogLevel.Warning,
                    2 => LogLevel.Information,
                    _ => LogLevel.Debug
                };
                fixture.RingBuffer.Append(baseTime.AddMilliseconds(i), level, "AutoQACNative.Core", $"Bulk line #{i}");
            }

            FlushLayout(window);

            var listBox = view.FindControl<ListBox>("LogEntriesListBox")!;
            var levelCombo = view.FindControl<ComboBox>("LevelFilterComboBox")!;
            var clearButton = view.FindControl<Button>("ClearLogsButton")!;
            var copyButton = view.FindControl<Button>("CopyVisibleButton")!;

            fixture.ViewModel.FilteredEntries.Count.ShouldBe(2_000);
            listBox.ItemCount.ShouldBe(2_000);

            // VirtualizingStackPanel must realize only a small visible window, far below 2,000 containers.
            var realizedContainers = listBox.GetVisualDescendants().OfType<ListBoxItem>().Count();
            realizedContainers.ShouldBeGreaterThan(0);
            realizedContainers.ShouldBeLessThan(200);

            // Level filter ComboBox switches between All, Info+, Warn+, Error.
            levelCombo.SelectedItem = "Error";
            FlushLayout(window);
            fixture.ViewModel.FilteredEntries.Count.ShouldBe(500);
            fixture.ViewModel.FilteredEntries.ShouldAllBe(e => e.Level >= LogLevel.Error);

            levelCombo.SelectedItem = "Warn+";
            FlushLayout(window);
            fixture.ViewModel.FilteredEntries.Count.ShouldBe(1_000);

            // Clear button empties list, resets preview, and disables Copy Visible.
            copyButton.IsEnabled.ShouldBeTrue();
            clearButton.Command!.Execute(null);
            FlushLayout(window);

            fixture.ViewModel.FilteredEntries.ShouldBeEmpty();
            listBox.ItemCount.ShouldBe(0);
            copyButton.IsEnabled.ShouldBeFalse();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    private DrawerTestFixture CreateFixture(bool withRealFiles = false)
    {
        var appDir = Path.Combine(_sandboxRoot, $"app_{Guid.NewGuid():N}");
        var configDir = Path.Combine(_sandboxRoot, $"cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(configDir);

        var paths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = configDir,
            LocalAppDataDirectory = Path.Combine(_sandboxRoot, "localappdata"),
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });

        Directory.CreateDirectory(paths.LogsDirectory);

        if (withRealFiles)
        {
            File.WriteAllText(
                Path.Combine(paths.LogsDirectory, "autoqac-20261203.log"),
                @"[2026-12-03 14:00:00.000] [INF] Loaded profile C:\Users\Alice\Documents\Skyrim");
            File.WriteAllText(
                paths.SettingsFilePath,
                """{"schemaVersion":1,"lastSelectedGame":"SkyrimSE"}""");
        }

        var ringBuffer = new LogRingBuffer();
        var healthMonitor = new LogSinkHealthMonitor();
        var shellService = Substitute.For<IPlatformShellService>();
        var settings = new InMemorySettingsService();
        var uia = new UiaAnnouncementService();
        var redactor = new PrivacyRedactor(new PrivacyRedactionContext
        {
            UserProfile = @"C:\Users\Alice",
            UserName = "Alice",
            MachineName = "TEST-PC"
        });
        var bundleService = new DiagnosticBundleService(
            paths,
            privacyRedactor: redactor,
            settingsService: settings);

        var vm = new LiveLogDrawerViewModel(
            ringBuffer,
            healthMonitor,
            paths,
            shellService,
            diagnosticBundleService: bundleService,
            settingsService: settings,
            uiaAnnouncements: uia);

        return new DrawerTestFixture(vm, ringBuffer, healthMonitor, paths, shellService, bundleService, settings, uia);
    }

    private static (Window Window, LiveLogDrawerView View) CreateHostWindow(LiveLogDrawerViewModel vm)
    {
        var view = new LiveLogDrawerView { DataContext = vm };
        var window = new Window
        {
            Width = 1100,
            Height = 680,
            Content = new Grid
            {
                RowDefinitions = RowDefinitions.Parse("*,Auto"),
                Children = { view }
            }
        };
        Grid.SetRow(view, 1);
        return (window, view);
    }

    private static void FlushLayout(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static KeyEventArgs RaiseKeyDown(Control target, Key key, KeyModifiers modifiers)
    {
        var args = new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = key,
            KeyModifiers = modifiers,
            Source = target
        };

        target.RaiseEvent(args);
        Dispatcher.UIThread.RunJobs();
        return args;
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

    private sealed record DrawerTestFixture(
        LiveLogDrawerViewModel ViewModel,
        LogRingBuffer RingBuffer,
        LogSinkHealthMonitor HealthMonitor,
        IAppPaths AppPaths,
        IPlatformShellService ShellService,
        IDiagnosticBundleService BundleService,
        InMemorySettingsService Settings,
        UiaAnnouncementService Uia);
}
