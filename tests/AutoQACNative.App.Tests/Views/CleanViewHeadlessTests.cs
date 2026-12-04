using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Controls;
using AutoQACNative.App.Tests.ViewModels;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.App.Views.Pages;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.LoadOrder;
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
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.PageViews;

[Collection("HeadlessMainWindow")]
public sealed class CleanViewHeadlessTests : IDisposable
{
    private readonly string _sandboxRoot;

    public CleanViewHeadlessTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"CleanView_{Guid.NewGuid():N}");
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
    public async Task CleanView_RendersPopulatedDataGridAndInspectorAcrossLightDarkHighContrast_AndPassesAccessibilityAudit()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = await CreatePopulatedCleanFixtureAsync(ct);

        var app = Application.Current!;
        var originalVariant = app.RequestedThemeVariant;

        var (window, view) = CreateHostWindow(fixture.ViewModel);
        window.Show();
        try
        {
            var grid = view.FindControl<DataGrid>("CleaningQueueDataGrid")!;
            grid.IsVisible.ShouldBeTrue();
            grid.IsReadOnly.ShouldBeTrue();
            grid.Columns.Count.ShouldBe(5);
            grid.RowHeight.ShouldBeInRange(32, 34);

            // Select the bundled Skip List row so Inspector shows full Masters, LOOT dirty counts, CRC-32, and Override button.
            fixture.ViewModel.SelectedPlugin = fixture.BundledSkipRow;

            // Also surface topological preview strip and live execution bar + non-cancellable cue during audit.
            fixture.DependentRow.IsQueued = true;
            fixture.DawnguardRow.IsQueued = true;
            fixture.ViewModel.ShowTopologicalOrderPreview.ShouldBeTrue();

            var runId = Guid.NewGuid();
            fixture.ViewModel.BeginRun(CleaningMode.LiveClean, [fixture.DawnguardRow.Plugin, fixture.DependentRow.Plugin]);
            fixture.ViewModel.ApplyProgressEvent(new PluginPhaseProgressEvent
            {
                RunId = runId,
                TargetGame = TargetGame.SkyrimSE,
                TimestampUtc = DateTimeOffset.UtcNow,
                CompletedPlugins = 0,
                TotalPlugins = 2,
                OverallProgress = 0.45,
                Phase = CleaningPhase.Committing,
                Plugin = fixture.DawnguardRow.Plugin,
                PluginIndex = 0,
                IsNonCancellable = true
            });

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

                // Verify DataGrid realizes actual rows (FluentAvalonia DataGrid ControlTheme resolved cleanly).
                var realizedRows = grid.GetVisualDescendants().OfType<DataGridRow>().ToList();
                realizedRows.Count.ShouldBeGreaterThan(0);

                // Verify subdued Skip List row uses subdued-row class and NEVER low Opacity.
                var skippedVisualRow = realizedRows.FirstOrDefault(r => ReferenceEquals(r.DataContext, fixture.BundledSkipRow));
                if (skippedVisualRow is not null)
                {
                    skippedVisualRow.Classes.Contains("subdued-row").ShouldBeTrue();
                    skippedVisualRow.Opacity.ShouldBe(1.0);
                }

                // Verify landmarks & column AutomationProperties.Name.
                var searchBox = view.FindControl<TextBox>("QueueSearchBox")!;
                AutomationProperties.GetLandmarkType(searchBox).ShouldBe(AutomationLandmarkType.Search);
                AutomationProperties.GetAccessibilityView(searchBox).ShouldBe(AccessibilityView.Control);
                AutomationProperties.GetName(searchBox).ShouldBe("Filter Cleaning Queue");

                var inspector = view.InspectorContainer!;
                AutomationProperties.GetLandmarkType(inspector).ShouldBe(AutomationLandmarkType.Complementary);
                AutomationProperties.GetAccessibilityView(inspector).ShouldBe(AccessibilityView.Control);

                foreach (var column in grid.Columns)
                {
                    var headerControl = column.Header as Control;
                    headerControl.ShouldNotBeNull();
                    AutomationProperties.GetName(headerControl!).ShouldNotBeNullOrWhiteSpace();
                }

                // Visual-tree accessibility audit across the entire populated CleanView.
                AssertVisualTreeAccessibility(view);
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
    public async Task CleanView_SpaceKeyTogglesSelectedRows_SkipsProtectedRows_AndAnnouncesPoliteSkippedCount()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = await CreatePopulatedCleanFixtureAsync(ct);

        var (window, view) = CreateHostWindow(fixture.ViewModel);
        window.Show();
        try
        {
            FlushLayout(window);
            var grid = view.FindControl<DataGrid>("CleaningQueueDataGrid")!;
            grid.SelectedItems.Clear();
            grid.SelectedItems.Add(fixture.SkyrimRow);      // Hard-Blocked
            grid.SelectedItems.Add(fixture.BundledSkipRow); // Skip List (Bundled)
            grid.SelectedItems.Add(fixture.DawnguardRow);   // Cleanable
            grid.SelectedItems.Add(fixture.DependentRow);   // Cleanable

            var visibleRebuilds = 0;
            fixture.ViewModel.VisiblePlugins.CollectionChanged += (_, _) => visibleRebuilds++;

            var args = RaiseKeyDown(grid, Key.Space, KeyModifiers.None);
            FlushLayout(window);

            args.Handled.ShouldBeTrue();
            visibleRebuilds.ShouldBe(0);
            grid.SelectedItems.Count.ShouldBe(4);
            fixture.DawnguardRow.IsQueued.ShouldBeTrue();
            fixture.DependentRow.IsQueued.ShouldBeTrue();
            fixture.SkyrimRow.IsQueued.ShouldBeFalse();
            fixture.BundledSkipRow.IsQueued.ShouldBeFalse();
            fixture.ViewModel.QueuedPluginCount.ShouldBe(2);

            fixture.Uia.CurrentPoliteText.ShouldNotBeNullOrWhiteSpace();
            fixture.Uia.CurrentPoliteText!.ShouldContain("Skipped 2");

            // Pressing Space a second time toggles the same preserved multi-row selection OFF.
            var secondArgs = RaiseKeyDown(grid, Key.Space, KeyModifiers.None);
            FlushLayout(window);

            secondArgs.Handled.ShouldBeTrue();
            visibleRebuilds.ShouldBe(0);
            grid.SelectedItems.Count.ShouldBe(4);
            fixture.DawnguardRow.IsQueued.ShouldBeFalse();
            fixture.DependentRow.IsQueued.ShouldBeFalse();
            fixture.ViewModel.QueuedPluginCount.ShouldBe(0);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task CleanView_ShiftF10AndAppsOpenContextMenu_WithProtectionAwareActions_AndCtrlCCopiesFileName()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = await CreatePopulatedCleanFixtureAsync(ct);

        var copiedNames = new List<string>();
        var (window, view) = CreateHostWindow(fixture.ViewModel);
        view.ClipboardTextSetter = text =>
        {
            copiedNames.Add(text);
            return Task.CompletedTask;
        };

        window.Show();
        try
        {
            FlushLayout(window);
            var grid = view.FindControl<DataGrid>("CleaningQueueDataGrid")!;

            // 1. Cleanable row: Shift+F10 opens menu with enabled Dry Run / Clean, no Override/Restore.
            grid.SelectedItem = fixture.DawnguardRow;
            FlushLayout(window);

            var shiftF10 = RaiseKeyDown(grid, Key.F10, KeyModifiers.Shift);
            FlushLayout(window);

            shiftF10.Handled.ShouldBeTrue();
            view.ActiveRowContextMenu.ShouldNotBeNull();
            var cleanableItems = GetMenuItems(view.ActiveRowContextMenu!);
            cleanableItems.Single(m => (string?)m.Header == "Dry Run this Plugin").IsEnabled.ShouldBeTrue();
            cleanableItems.Single(m => (string?)m.Header == "Clean this Plugin").IsEnabled.ShouldBeTrue();
            cleanableItems.ShouldNotContain(m => (string?)m.Header == "Allow cleaning (override Skip List)…");
            cleanableItems.ShouldNotContain(m => (string?)m.Header == "Restore default protection");
            cleanableItems.ShouldContain(m => (string?)m.Header == "Copy Plugin filename");

            // 2. Hard-Blocked Master: Apps key opens menu with disabled quick actions and NEVER offers Override.
            grid.SelectedItem = fixture.SkyrimRow;
            FlushLayout(window);

            var appsHardBlocked = RaiseKeyDown(grid, Key.Apps, KeyModifiers.None);
            FlushLayout(window);

            appsHardBlocked.Handled.ShouldBeTrue();
            var hardBlockedItems = GetMenuItems(view.ActiveRowContextMenu!);
            hardBlockedItems.Single(m => (string?)m.Header == "Dry Run this Plugin").IsEnabled.ShouldBeFalse();
            hardBlockedItems.Single(m => (string?)m.Header == "Clean this Plugin").IsEnabled.ShouldBeFalse();
            hardBlockedItems.ShouldNotContain(m => (string?)m.Header == "Allow cleaning (override Skip List)…");

            // 3. Bundled Skip List row: Apps key offers enabled Override action.
            grid.SelectedItem = fixture.BundledSkipRow;
            FlushLayout(window);

            var appsSkipped = RaiseKeyDown(grid, Key.Apps, KeyModifiers.None);
            FlushLayout(window);

            appsSkipped.Handled.ShouldBeTrue();
            var skippedItems = GetMenuItems(view.ActiveRowContextMenu!);
            skippedItems.Single(m => (string?)m.Header == "Allow cleaning (override Skip List)…").IsEnabled.ShouldBeTrue();

            // 4. Ctrl+C copies focused Plugin filename.
            grid.SelectedItem = fixture.DawnguardRow;
            FlushLayout(window);

            var ctrlC = RaiseKeyDown(grid, Key.C, KeyModifiers.Control);
            await Task.Delay(20, ct);
            FlushLayout(window);

            ctrlC.Handled.ShouldBeTrue();
            copiedNames.ShouldBe(["Dawnguard.esm"]);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task CleanView_FocusSearchBox_EscClearsSearchWithoutCancellingRun_AndNoMatchesEmptyStateClearsFilters()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = await CreatePopulatedCleanFixtureAsync(ct);

        var (window, view) = CreateHostWindow(fixture.ViewModel);
        window.Show();
        try
        {
            FlushLayout(window);
            var searchBox = view.FindControl<TextBox>("QueueSearchBox")!;
            var grid = view.FindControl<DataGrid>("CleaningQueueDataGrid")!;
            var noMatches = view.FindControl<EmptyStateView>("NoFilterMatchesStateView")!;

            view.FocusSearchBox().ShouldBeTrue();
            searchBox.IsFocused.ShouldBeTrue();

            // Filter to a query with no matches -> shows filter-no-matches EmptyStateView.
            fixture.ViewModel.SearchQuery = "DoesNotExistAnywhere";
            FlushLayout(window);

            grid.IsVisible.ShouldBeFalse();
            noMatches.IsVisible.ShouldBeTrue();

            // Start an active run and press Esc inside QueueSearchBox: clears search, NEVER cancels run.
            var cancelRequested = false;
            fixture.ViewModel.CancelRunRequested += (_, _) => cancelRequested = true;
            fixture.ViewModel.BeginRun(CleaningMode.DryRun, [fixture.DawnguardRow.Plugin]);
            FlushLayout(window);

            var esc = RaiseKeyDown(searchBox, Key.Escape, KeyModifiers.None);
            FlushLayout(window);

            esc.Handled.ShouldBeTrue();
            fixture.ViewModel.SearchQuery.ShouldBeEmpty();
            grid.IsVisible.ShouldBeTrue();
            noMatches.IsVisible.ShouldBeFalse();
            fixture.ViewModel.IsRunActive.ShouldBeTrue();
            cancelRequested.ShouldBeFalse();

            fixture.ViewModel.CompleteRun(null);
            FlushLayout(window);

            // Click Clear Filters CTA on NoFilterMatchesStateView when filter+search yield 0 rows.
            fixture.ViewModel.SetFilterCommand.Execute(CleanQueueFilterKind.Queued);
            fixture.ViewModel.SearchQuery = "NothingQueued";
            FlushLayout(window);

            noMatches.IsVisible.ShouldBeTrue();
            var clearButton = noMatches.GetVisualDescendants().OfType<Button>().Single();
            clearButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            FlushLayout(window);

            fixture.ViewModel.SearchQuery.ShouldBeEmpty();
            fixture.ViewModel.SelectedFilterKind.ShouldBe(CleanQueueFilterKind.All);
            grid.IsVisible.ShouldBeTrue();
            noMatches.IsVisible.ShouldBeFalse();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task CleanView_TopologicalOrderPreviewStrip_ShowsWhenMasterRunsAheadOfDependent()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = await CreatePopulatedCleanFixtureAsync(ct);

        var (window, view) = CreateHostWindow(fixture.ViewModel);
        window.Show();
        try
        {
            FlushLayout(window);
            var previewStrip = view.FindControl<Border>("TopologicalOrderPreviewStrip")!;
            var summaryText = view.FindControl<TextBlock>("TopologicalOrderSummaryText")!;

            previewStrip.IsVisible.ShouldBeFalse();

            // Queue dependent first, then its Master -> triggers topological reordering preview strip.
            fixture.DependentRow.IsQueued = true;
            FlushLayout(window);
            previewStrip.IsVisible.ShouldBeFalse();

            fixture.DawnguardRow.IsQueued = true;
            FlushLayout(window);

            previewStrip.IsVisible.ShouldBeTrue();
            summaryText.Text.ShouldNotBeNull();
            summaryText.Text!.ShouldContain("Dawnguard.esm");
            summaryText.Text!.ShouldContain("DependentMod.esp");
            summaryText.Text!.ShouldContain("live Clean");
            summaryText.Text!.ShouldContain("Dry Run");

            // Reset and queue in top-to-bottom Load Order (Master first, then Dependent):
            // preview strip must STILL show even when IsReordered == false.
            fixture.DependentRow.IsQueued = false;
            fixture.DawnguardRow.IsQueued = false;
            FlushLayout(window);
            previewStrip.IsVisible.ShouldBeFalse();

            fixture.DawnguardRow.IsQueued = true;
            fixture.DependentRow.IsQueued = true;
            FlushLayout(window);

            fixture.ViewModel.CurrentQueuePlan!.IsReordered.ShouldBeFalse();
            previewStrip.IsVisible.ShouldBeTrue();
            summaryText.Text!.ShouldContain("Dawnguard.esm");
            summaryText.Text!.ShouldContain("DependentMod.esp");

            // StatusMessageBanner renders CleanViewModel.StatusMessage when non-empty (e.g., Dry Run handoff notice) and dismisses cleanly.
            var statusBanner = view.FindControl<Border>("StatusMessageBanner")!;
            var statusText = view.FindControl<TextBlock>("StatusMessageText")!;
            var dismissButton = view.FindControl<Button>("DismissStatusMessageButton")!;

            fixture.ViewModel.StatusMessage = null;
            FlushLayout(window);
            statusBanner.IsVisible.ShouldBeFalse();

            fixture.ViewModel.SelectPluginsByKeys(
                [fixture.DawnguardRow.Plugin, fixture.BundledSkipRow.Plugin, PluginKey.Parse("MissingFromData.esp")],
                notice: "1 Plugin was missing from Data/.");
            FlushLayout(window);

            statusBanner.IsVisible.ShouldBeTrue();
            statusText.Text.ShouldNotBeNull();
            statusText.Text!.ShouldContain("Skipped 1 protected Plugin");
            statusText.Text!.ShouldContain("1 Plugin was missing from Data/.");

            dismissButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            FlushLayout(window);
            fixture.ViewModel.StatusMessage.ShouldBeNull();
            statusBanner.IsVisible.ShouldBeFalse();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task CleanView_SinglePluginQuickAction_RunsWithoutMutatingMultiPluginCheckboxes()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = await CreatePopulatedCleanFixtureAsync(ct);

        var requests = new List<SinglePluginRunRequestedEventArgs>();
        fixture.ViewModel.SinglePluginRunRequested += (_, e) => requests.Add(e);

        var (window, view) = CreateHostWindow(fixture.ViewModel);
        window.Show();
        try
        {
            FlushLayout(window);
            var grid = view.FindControl<DataGrid>("CleaningQueueDataGrid")!;

            // User queues Dawnguard.esm in multi-Plugin batch checkboxes.
            fixture.DawnguardRow.IsQueued = true;
            fixture.ViewModel.QueuedPluginCount.ShouldBe(1);

            // Open context menu on DependentMod.esp and execute "Dry Run this Plugin" & "Clean this Plugin".
            grid.SelectedItem = fixture.DependentRow;
            FlushLayout(window);
            RaiseKeyDown(grid, Key.F10, KeyModifiers.Shift);
            FlushLayout(window);

            var dryRunItem = GetMenuItems(view.ActiveRowContextMenu!).Single(m => (string?)m.Header == "Dry Run this Plugin");
            dryRunItem.Command!.Execute(dryRunItem.CommandParameter);

            var cleanItem = GetMenuItems(view.ActiveRowContextMenu!).Single(m => (string?)m.Header == "Clean this Plugin");
            cleanItem.Command!.Execute(cleanItem.CommandParameter);

            requests.Count.ShouldBe(2);
            requests[0].Plugin.ShouldBe(fixture.DependentRow.Plugin);
            requests[0].Mode.ShouldBe(CleaningMode.DryRun);
            requests[1].Plugin.ShouldBe(fixture.DependentRow.Plugin);
            requests[1].Mode.ShouldBe(CleaningMode.LiveClean);

            // Multi-Plugin checkboxes MUST remain untouched.
            fixture.DawnguardRow.IsQueued.ShouldBeTrue();
            fixture.DependentRow.IsQueued.ShouldBeFalse();
            fixture.ViewModel.QueuedPluginCount.ShouldBe(1);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task CleanView_ConfirmationGatedSkipListOverrideAndRestoreDefault_RespectsDialogDecisionAndEmitsModalEvents()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = await CreatePopulatedCleanFixtureAsync(ct);

        var modalStates = new List<bool>();
        var allowConfirmation = false;
        SkipListOverrideConfirmationRequestedEventArgs? lastPrompt = null;

        var (window, view) = CreateHostWindow(fixture.ViewModel);
        view.ModalDialogStateChanged += (_, isOpen) => modalStates.Add(isOpen);
        view.OverrideConfirmationPresenter = args =>
        {
            lastPrompt = args;
            return Task.FromResult(allowConfirmation);
        };

        window.Show();
        try
        {
            FlushLayout(window);
            var inspectorView = view.FindControl<PluginInspectorView>("PluginInspectorContent")!;
            var requestOverrideButton = inspectorView.FindControl<Button>("RequestOverrideButton")!;
            var restoreDefaultButton = inspectorView.FindControl<Button>("RestoreDefaultProtectionButton")!;

            // Hard-Blocked Master NEVER shows override button.
            fixture.ViewModel.SelectedPlugin = fixture.SkyrimRow;
            FlushLayout(window);
            requestOverrideButton.IsVisible.ShouldBeFalse();
            restoreDefaultButton.IsVisible.ShouldBeFalse();

            // Select Bundled Skip List row: shows Override button, CRC-32, LOOT counts, and missing Master diagnostic.
            fixture.ViewModel.SelectedPlugin = fixture.BundledSkipRow;
            FlushLayout(window);
            requestOverrideButton.IsVisible.ShouldBeTrue();
            restoreDefaultButton.IsVisible.ShouldBeFalse();
            inspectorView.FindControl<TextBlock>("InspectorCrc32Text")!.Text.ShouldBe("0xDEADBEEF");
            var countsText = inspectorView.FindControl<TextBlock>("InspectorLootCountsText")!.Text;
            countsText.ShouldNotBeNull();
            countsText!.ShouldContain("ITM: 14");

            // 1. Declining confirmation dialog does NOT persist override.
            allowConfirmation = false;
            requestOverrideButton.Command!.Execute(null);
            await Task.Delay(30, ct);
            FlushLayout(window);

            lastPrompt.ShouldNotBeNull();
            lastPrompt!.Plugin.ShouldBe(fixture.BundledSkipRow.Plugin);
            modalStates.ShouldBe([true, false]);
            fixture.BundledSkipRow.IsOverrideActive.ShouldBeFalse();
            fixture.BundledSkipRow.IsSkipListBlocked.ShouldBeTrue();

            // 2. Confirming persists allow override -> Override Active + Restore default visible + row queueable.
            allowConfirmation = true;
            requestOverrideButton.Command!.Execute(null);
            await Task.Delay(30, ct);
            FlushLayout(window);

            modalStates.ShouldBe([true, false, true, false]);
            fixture.BundledSkipRow.IsOverrideActive.ShouldBeTrue();
            fixture.BundledSkipRow.IsSubduedRow.ShouldBeFalse();
            fixture.BundledSkipRow.CanToggleQueue.ShouldBeTrue();
            requestOverrideButton.IsVisible.ShouldBeFalse();
            restoreDefaultButton.IsVisible.ShouldBeTrue();
            restoreDefaultButton.IsEnabled.ShouldBeTrue();

            // Queue the overridden row, then click one-click Restore default -> reverts and auto-unqueues.
            fixture.BundledSkipRow.IsQueued = true;
            fixture.ViewModel.QueuedPluginCount.ShouldBe(1);

            await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)restoreDefaultButton.Command!).ExecuteAsync(null);
            FlushLayout(window);

            fixture.BundledSkipRow.IsOverrideActive.ShouldBeFalse();
            fixture.BundledSkipRow.IsSkipListBlocked.ShouldBeTrue();
            fixture.BundledSkipRow.IsSubduedRow.ShouldBeTrue();
            fixture.BundledSkipRow.IsQueued.ShouldBeFalse();
            fixture.ViewModel.QueuedPluginCount.ShouldBe(0);
            requestOverrideButton.IsVisible.ShouldBeTrue();
            restoreDefaultButton.IsVisible.ShouldBeFalse();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task CleanView_InspectorCollapseAndGridSplitterResize_PersistsClampedWidthAndRestoresState()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = await CreatePopulatedCleanFixtureAsync(ct);

        var (window, view) = CreateHostWindow(fixture.ViewModel);
        window.Show();
        try
        {
            FlushLayout(window);
            var rootGrid = view.FindControl<Grid>("CleanRootGrid")!;
            var inspectorPane = view.InspectorContainer!;
            var splitter = view.FindControl<GridSplitter>("InspectorGridSplitter")!;

            inspectorPane.IsVisible.ShouldBeTrue();
            splitter.IsVisible.ShouldBeTrue();
            rootGrid.ColumnDefinitions[2].Width.Value.ShouldBe(UiPreferences.DefaultInspectorWidth);

            // Simulate user dragging splitter to 440 DIPs -> commits & persists to ISettingsService.
            rootGrid.ColumnDefinitions[2].Width = new GridLength(440, GridUnitType.Pixel);
            splitter.RaiseEvent(new VectorEventArgs
            {
                RoutedEvent = Thumb.DragCompletedEvent,
                Vector = new Vector(-80, 0),
                Source = splitter
            });
            await Task.Delay(30, ct);
            FlushLayout(window);

            fixture.ViewModel.InspectorWidth.ShouldBe(440);
            fixture.Settings.Current.Ui.InspectorWidth.ShouldBe(440);

            // Out-of-range drag (> 520 DIPs) clamps cleanly to 520 DIPs.
            rootGrid.ColumnDefinitions[2].Width = new GridLength(800, GridUnitType.Pixel);
            splitter.RaiseEvent(new VectorEventArgs
            {
                RoutedEvent = Thumb.DragCompletedEvent,
                Vector = new Vector(-300, 0),
                Source = splitter
            });
            await Task.Delay(30, ct);
            FlushLayout(window);

            fixture.ViewModel.InspectorWidth.ShouldBe(UiPreferences.MaxInspectorWidth);
            fixture.Settings.Current.Ui.InspectorWidth.ShouldBe(UiPreferences.MaxInspectorWidth);
            rootGrid.ColumnDefinitions[2].Width.Value.ShouldBe(UiPreferences.MaxInspectorWidth);

            // Toggle Inspector collapse hides both pane and splitter and collapses column width.
            fixture.ViewModel.ToggleInspectorCommand.Execute(null);
            await Task.Delay(30, ct);
            FlushLayout(window);

            inspectorPane.IsVisible.ShouldBeFalse();
            splitter.IsVisible.ShouldBeFalse();
            rootGrid.ColumnDefinitions[2].Width.IsAuto.ShouldBeTrue();
            fixture.Settings.Current.Ui.InspectorExpanded.ShouldBeFalse();

            // Re-expanding restores the persisted 520 DIP width.
            fixture.ViewModel.ToggleInspectorCommand.Execute(null);
            await Task.Delay(30, ct);
            FlushLayout(window);

            inspectorPane.IsVisible.ShouldBeTrue();
            rootGrid.ColumnDefinitions[2].Width.Value.ShouldBe(UiPreferences.MaxInspectorWidth);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task CleanView_LiveProgressBar_DisplaysPassPhaseNonCancellableCommitIndicatorAndCancelState()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = await CreatePopulatedCleanFixtureAsync(ct);

        var cancelRequestedCount = 0;
        fixture.ViewModel.CancelRunRequested += (_, _) => cancelRequestedCount++;

        var (window, view) = CreateHostWindow(fixture.ViewModel);
        window.Show();
        try
        {
            FlushLayout(window);

            var progressContainer = view.FindControl<Border>("LiveExecutionProgressBar")!;
            var counterText = view.FindControl<TextBlock>("ExecutionCounterText")!;
            var pluginText = view.FindControl<TextBlock>("ExecutionActivePluginText")!;
            var passText = view.FindControl<TextBlock>("ExecutionPassText")!;
            var phaseText = view.FindControl<TextBlock>("ExecutionPhaseText")!;
            var progressBar = view.FindControl<ProgressBar>("ExecutionBatchProgressBar")!;
            var commitLock = view.FindControl<Border>("NonCancellableCommitIndicator")!;
            var commitNotice = view.FindControl<TextBlock>("NonCancellableNoticeText")!;
            var cancelButton = view.FindControl<Button>("CancelRunButton")!;

            progressContainer.IsVisible.ShouldBeFalse();

            var runId = Guid.NewGuid();
            fixture.ViewModel.BeginRun(CleaningMode.LiveClean, [fixture.DawnguardRow.Plugin, fixture.DependentRow.Plugin]);
            FlushLayout(window);

            progressContainer.IsVisible.ShouldBeTrue();
            counterText.Text.ShouldBe("1 / 2");
            commitLock.IsVisible.ShouldBeFalse();
            cancelButton.IsEnabled.ShouldBeTrue();
            cancelButton.Content.ShouldBe("Cancel Run");
            AutomationProperties.GetName(cancelButton).ShouldBe("Cancel Run");

            // Loading Masters -> indeterminate progress (unless Reduced Motion / High Contrast is active).
            fixture.ViewModel.ApplyProgressEvent(new PluginPhaseProgressEvent
            {
                RunId = runId,
                TargetGame = TargetGame.SkyrimSE,
                TimestampUtc = DateTimeOffset.UtcNow,
                CompletedPlugins = 0,
                TotalPlugins = 2,
                OverallProgress = 0.1,
                Phase = CleaningPhase.LoadingMasters,
                Plugin = fixture.DawnguardRow.Plugin,
                PluginIndex = 0,
                IsIndeterminate = true
            });
            FlushLayout(window);

            pluginText.Text.ShouldBe("Dawnguard.esm");
            progressBar.IsIndeterminate.ShouldBeTrue();
            phaseText.Text.ShouldBe("Loading Masters");

            // Enabling Reduced Motion suppresses indeterminate animation while preserving deterministic value & status text.
            fixture.ViewModel.ApplyReducedMotion(true);
            FlushLayout(window);
            progressBar.IsIndeterminate.ShouldBeFalse();
            progressBar.Value.ShouldBe(10.0, tolerance: 0.01);
            phaseText.Text.ShouldBe("Loading Masters");

            fixture.ViewModel.ApplyReducedMotion(false);
            FlushLayout(window);
            progressBar.IsIndeterminate.ShouldBeTrue();

            // Analyzing Pass 2 -> determinate progress + Pass 2/3.
            fixture.ViewModel.ApplyProgressEvent(new PluginPhaseProgressEvent
            {
                RunId = runId,
                TargetGame = TargetGame.SkyrimSE,
                TimestampUtc = DateTimeOffset.UtcNow,
                CompletedPlugins = 0,
                TotalPlugins = 2,
                OverallProgress = 0.35,
                Phase = CleaningPhase.AnalyzingPass,
                PassNumber = 2,
                Plugin = fixture.DawnguardRow.Plugin,
                PluginIndex = 0,
                IsIndeterminate = false
            });
            FlushLayout(window);

            progressBar.IsIndeterminate.ShouldBeFalse();
            progressBar.Value.ShouldBe(35.0, tolerance: 0.01);
            passText.IsVisible.ShouldBeTrue();
            passText.Text.ShouldBe("Pass 2/3");

            // Committing -> non-cancellable atomic commit lock indicator appears.
            fixture.ViewModel.ApplyProgressEvent(new PluginPhaseProgressEvent
            {
                RunId = runId,
                TargetGame = TargetGame.SkyrimSE,
                TimestampUtc = DateTimeOffset.UtcNow,
                CompletedPlugins = 0,
                TotalPlugins = 2,
                OverallProgress = 0.48,
                Phase = CleaningPhase.Committing,
                Plugin = fixture.DawnguardRow.Plugin,
                PluginIndex = 0,
                IsNonCancellable = true
            });
            FlushLayout(window);

            commitLock.IsVisible.ShouldBeTrue();
            commitNotice.Text.ShouldNotBeNullOrWhiteSpace();
            commitNotice.Text!.ShouldContain("Committing");
            cancelButton.Content.ShouldBe("Committing…");
            AutomationProperties.GetName(cancelButton).ShouldBe("Committing…");

            // Moving to second plugin + cooperative Cancel Run -> disabled "Cancelling…".
            fixture.ViewModel.ApplyProgressEvent(new PluginStartedProgressEvent
            {
                RunId = runId,
                TargetGame = TargetGame.SkyrimSE,
                TimestampUtc = DateTimeOffset.UtcNow,
                CompletedPlugins = 1,
                TotalPlugins = 2,
                OverallProgress = 0.5,
                Phase = CleaningPhase.ScanningFrame,
                Plugin = fixture.DependentRow.Plugin,
                PluginIndex = 1
            });
            FlushLayout(window);

            commitLock.IsVisible.ShouldBeFalse();
            counterText.Text.ShouldBe("2 / 2");
            cancelButton.Command!.Execute(null);
            fixture.ViewModel.MarkCancelling();
            FlushLayout(window);

            cancelRequestedCount.ShouldBe(1);
            cancelButton.IsEnabled.ShouldBeFalse();
            cancelButton.Content.ShouldBe("Cancelling…");
            AutomationProperties.GetName(cancelButton).ShouldBe("Cancelling…");

            // Complete run -> progress bar hides while inline per-row results remain visible.
            fixture.ViewModel.CompleteRun(new CleaningRunReport
            {
                RunId = runId,
                TargetGame = TargetGame.SkyrimSE,
                Mode = CleaningMode.LiveClean,
                DataDirectory = @"C:\Games\SkyrimSE\Data",
                StartedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-2),
                CompletedAtUtc = DateTimeOffset.UtcNow,
                WasCancelled = true,
                Results =
                [
                    new PluginCleaningResult
                    {
                        Plugin = fixture.DawnguardRow.Plugin,
                        Status = CleaningStatus.Cleaned,
                        ItmCount = 12,
                        UdrCount = 3,
                        PassesExecuted = 1,
                        Warnings = [new CleaningWarning(CleaningWarningCategory.DeletedNavmesh, "Deleted navmesh detected")]
                    },
                    new PluginCleaningResult
                    {
                        Plugin = fixture.DependentRow.Plugin,
                        Status = CleaningStatus.Cancelled
                    }
                ]
            });
            FlushLayout(window);

            progressContainer.IsVisible.ShouldBeFalse();
            fixture.DawnguardRow.RunStatus.ShouldBe(CleaningStatus.Cleaned);
            fixture.DawnguardRow.WarningCount.ShouldBe(1);
            fixture.DependentRow.RunStatus.ShouldBe(CleaningStatus.Cancelled);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task CleanView_FilterChipsExposeUiaToggleState_AndInspectorAvoidsRedundantProtectionLabel()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = await CreatePopulatedCleanFixtureAsync(ct);

        var (window, view) = CreateHostWindow(fixture.ViewModel);
        window.Show();
        try
        {
            FlushLayout(window);

            var allChip = view.FindControl<ToggleButton>("FilterAllChip")!;
            var queuedChip = view.FindControl<ToggleButton>("FilterQueuedChip")!;

            allChip.IsChecked.ShouldBe(true);
            queuedChip.IsChecked.ShouldBe(false);

            var allPeer = ControlAutomationPeer.CreatePeerForElement(allChip).ShouldBeAssignableTo<Avalonia.Automation.Provider.IToggleProvider>()!;
            var queuedPeer = ControlAutomationPeer.CreatePeerForElement(queuedChip).ShouldBeAssignableTo<Avalonia.Automation.Provider.IToggleProvider>()!;
            allPeer.ToggleState.ShouldBe(Avalonia.Automation.Provider.ToggleState.On);
            queuedPeer.ToggleState.ShouldBe(Avalonia.Automation.Provider.ToggleState.Off);

            // Clicking the already-active filter chip keeps it checked (ToggleState.On).
            allChip.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            FlushLayout(window);
            allChip.IsChecked.ShouldBe(true);
            allPeer.ToggleState.ShouldBe(Avalonia.Automation.Provider.ToggleState.On);

            // Selecting Queued switches ToggleState cleanly.
            fixture.ViewModel.SetFilterCommand.Execute(CleanQueueFilterKind.Queued);
            FlushLayout(window);
            allPeer.ToggleState.ShouldBe(Avalonia.Automation.Provider.ToggleState.Off);
            queuedPeer.ToggleState.ShouldBe(Avalonia.Automation.Provider.ToggleState.On);

            // PluginInspector avoids duplicating ProtectionBadge label with adjacent TextBlock.
            var inspectorView = view.FindControl<PluginInspectorView>("PluginInspectorContent")!;
            var badge = inspectorView.FindControl<ProtectionBadge>("InspectorProtectionBadge")!;
            var cleanableLabel = inspectorView.FindControl<TextBlock>("InspectorCleanableStatusText")!;

            fixture.ViewModel.SelectedPlugin = fixture.BundledSkipRow;
            FlushLayout(window);
            badge.IsVisible.ShouldBeTrue();
            cleanableLabel.IsVisible.ShouldBeFalse();

            fixture.ViewModel.SelectedPlugin = fixture.DawnguardRow;
            FlushLayout(window);
            badge.IsVisible.ShouldBeFalse();
            cleanableLabel.IsVisible.ShouldBeTrue();
            cleanableLabel.Text.ShouldBe("Cleanable");
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    private static (Window Window, CleanView View) CreateHostWindow(CleanViewModel viewModel)
    {
        var view = new CleanView
        {
            DataContext = viewModel
        };

        var window = new Window
        {
            Width = 1280,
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

    private static List<MenuItem> GetMenuItems(ContextMenu menu)
        => menu.ItemsSource?.OfType<MenuItem>().ToList() ?? [];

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

    private async Task<CleanViewFixture> CreatePopulatedCleanFixtureAsync(CancellationToken ct)
    {
        var skyrim = MakeEntry("Skyrim.esm", 0, PluginActivationState.ImplicitOfficial);
        var dawnguard = MakeEntry("Dawnguard.esm", 1, PluginActivationState.ImplicitOfficial, "Skyrim.esm");
        var bundledSkip = MakeEntry("BundledProtected.esp", 2, PluginActivationState.Active, "Skyrim.esm", "MissingDep.esm");
        var dependent = MakeEntry("DependentMod.esp", 3, PluginActivationState.Active, "Skyrim.esm", "Dawnguard.esm");
        var navOnly = MakeEntry("NavOnlyMod.esp", 4, PluginActivationState.Active, "Skyrim.esm");

        var loadOrder = new ResolvedLoadOrder(
            TargetGame.SkyrimSE,
            @"C:\Games\SkyrimSE\Data",
            creationClubFilePath: null,
            pluginsTxtPath: null,
            plugins: [skyrim, dawnguard, bundledSkip, dependent, navOnly],
            unreadablePlugins: []);

        var closures = new Dictionary<PluginKey, TransitiveMasterClosure>
        {
            [skyrim.Plugin] = TransitiveMasterClosure.Success(skyrim.Plugin, [], [skyrim]),
            [dawnguard.Plugin] = TransitiveMasterClosure.Success(dawnguard.Plugin, [skyrim], [skyrim, dawnguard]),
            [bundledSkip.Plugin] = TransitiveMasterClosure.DependencyFailure(
                bundledSkip.Plugin,
                [new MissingMasterDiagnostic(bundledSkip.Plugin, PluginKey.Parse("MissingDep.esm"), IsDirect: true)],
                [],
                [],
                "Missing required Master: MissingDep.esm"),
            [dependent.Plugin] = TransitiveMasterClosure.Success(dependent.Plugin, [skyrim, dawnguard], [skyrim, dawnguard, dependent]),
            [navOnly.Plugin] = TransitiveMasterClosure.Success(navOnly.Plugin, [skyrim], [skyrim, navOnly])
        };

        var resolver = Substitute.For<ILoadOrderResolver>();
        resolver.Resolve(Arg.Any<LoadOrderResolutionRequest>()).Returns(loadOrder);
        resolver.ResolveTransitiveMasters(loadOrder, Arg.Any<PluginKey>())
            .Returns(call => closures[call.ArgAt<PluginKey>(1)]);

        var sorter = new CleaningQueueSorter(resolver);

        var overrideActive = false;
        var bundledRule = new BundledSkipRule("bundled:test", TargetGame.SkyrimSE, bundledSkip.Plugin, "Excluded by bundled test rule.");
        var skipList = Substitute.For<ISkipListService>();
        skipList.Evaluate(TargetGame.SkyrimSE, skyrim.Plugin)
            .Returns(_ => new SkipListEvaluation
            {
                TargetGame = TargetGame.SkyrimSE,
                Plugin = skyrim.Plugin,
                Decision = SkipListDecision.HardBlockedMaster,
                Reason = SkipListEvaluation.HardBlockedMasterReason
            });
        skipList.Evaluate(TargetGame.SkyrimSE, bundledSkip.Plugin)
            .Returns(_ => overrideActive
                ? new SkipListEvaluation
                {
                    TargetGame = TargetGame.SkyrimSE,
                    Plugin = bundledSkip.Plugin,
                    Decision = SkipListDecision.AllowedByUserOverride,
                    Reason = "Overridden from Clean view",
                    MatchedBundledRule = bundledRule,
                    MatchedAllowOverride = new UserAllowOverride(bundledSkip.Plugin, "Overridden from Clean view")
                }
                : new SkipListEvaluation
                {
                    TargetGame = TargetGame.SkyrimSE,
                    Plugin = bundledSkip.Plugin,
                    Decision = SkipListDecision.SkippedByBundledRule,
                    Reason = bundledRule.Reason,
                    MatchedBundledRule = bundledRule
                });
        skipList.Evaluate(TargetGame.SkyrimSE, dawnguard.Plugin)
            .Returns(_ => new SkipListEvaluation { TargetGame = TargetGame.SkyrimSE, Plugin = dawnguard.Plugin, Decision = SkipListDecision.Cleanable });
        skipList.Evaluate(TargetGame.SkyrimSE, dependent.Plugin)
            .Returns(_ => new SkipListEvaluation { TargetGame = TargetGame.SkyrimSE, Plugin = dependent.Plugin, Decision = SkipListDecision.Cleanable });
        skipList.Evaluate(TargetGame.SkyrimSE, navOnly.Plugin)
            .Returns(_ => new SkipListEvaluation { TargetGame = TargetGame.SkyrimSE, Plugin = navOnly.Plugin, Decision = SkipListDecision.Cleanable });

        skipList.AddAllowOverrideAsync(TargetGame.SkyrimSE, bundledSkip.Plugin, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                overrideActive = true;
                return Task.FromResult(new UserAllowOverride(bundledSkip.Plugin, call.ArgAt<string?>(2)));
            });
        skipList.RemoveAllowOverrideAsync(TargetGame.SkyrimSE, bundledSkip.Plugin, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                overrideActive = false;
                return Task.FromResult(true);
            });

        var snapshot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(_sandboxRoot, TargetGame.SkyrimSE);
        var lootService = Substitute.For<ILootMetadataService>();
        lootService.EvaluatePluginsAsync(snapshot, Arg.Any<IReadOnlyList<(PluginKey, string)>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PluginLootEvaluation>>(
            [
                new PluginLootEvaluation { Plugin = skyrim.Plugin, Status = LootCleaningStatus.Unknown, UnknownReason = LootUnknownReason.NotInLoot },
                new PluginLootEvaluation
                {
                    Plugin = dawnguard.Plugin,
                    Status = LootCleaningStatus.KnownDirty,
                    ComputedCrc32 = 0x22222222,
                    MatchedDirtyEntry = new LootDirtyEntry(0x22222222, 619, 82, 57, "SSEEdit 4.0.4", "Official DLC")
                },
                new PluginLootEvaluation
                {
                    Plugin = bundledSkip.Plugin,
                    Status = LootCleaningStatus.KnownDirty,
                    ComputedCrc32 = 0xDEADBEEF,
                    MatchedDirtyEntry = new LootDirtyEntry(0xDEADBEEF, 14, 2, 1, "SSEEdit 4.0.4", "Bundled test detail")
                },
                new PluginLootEvaluation
                {
                    Plugin = dependent.Plugin,
                    Status = LootCleaningStatus.KnownClean,
                    ComputedCrc32 = 0xCAFEBABE,
                    MatchedCleanEntry = new LootCleanEntry(0xCAFEBABE, "SSEEdit 4.0.4")
                },
                new PluginLootEvaluation
                {
                    Plugin = navOnly.Plugin,
                    Status = LootCleaningStatus.KnownDirty,
                    ComputedCrc32 = 0x33333333,
                    MatchedDirtyEntry = new LootDirtyEntry(0x33333333, 0, 0, 3, "SSEEdit 4.0.4")
                }
            ]));

        var settings = new InMemorySettingsService();
        var uia = new UiaAnnouncementService();
        var vm = new CleanViewModel(resolver, sorter, skipList, lootService, settings, uia);

        await vm.LoadQueueAsync(TargetGame.SkyrimSE, @"C:\Games\SkyrimSE\Data", lootSnapshot: snapshot, cancellationToken: ct);

        return new CleanViewFixture(
            vm,
            settings,
            uia,
            vm.AllPlugins.Single(r => r.Plugin == skyrim.Plugin),
            vm.AllPlugins.Single(r => r.Plugin == dawnguard.Plugin),
            vm.AllPlugins.Single(r => r.Plugin == bundledSkip.Plugin),
            vm.AllPlugins.Single(r => r.Plugin == dependent.Plugin),
            vm.AllPlugins.Single(r => r.Plugin == navOnly.Plugin));
    }

    private static ResolvedLoadOrderEntry MakeEntry(
        string fileName,
        int index,
        PluginActivationState state = PluginActivationState.Active,
        params string[] declaredMasters)
    {
        var key = PluginKey.Parse(fileName);
        var path = $@"C:\Games\SkyrimSE\Data\{key.FileName}";
        var masters = declaredMasters.Select(PluginKey.Parse).ToArray();
        var header = new PluginHeaderInfo(
            Plugin: key,
            FilePath: path,
            RawFlags: key.Type == PluginType.Master ? 0x0000_0001u : 0u,
            HasEsmFlag: key.Type == PluginType.Master,
            HasEslFlag: key.Type == PluginType.Light,
            IsLocalized: false,
            HeaderVersion: 1.7f,
            FormVersion: 44,
            DeclaredMasters: masters,
            LastWriteTimeUtc: DateTimeOffset.UtcNow);

        return new ResolvedLoadOrderEntry(
            Plugin: key,
            FilePath: path,
            GlobalLoadOrderIndex: index,
            Header: header,
            ActivationState: state,
            OfficialIndex: state == PluginActivationState.ImplicitOfficial ? index : null,
            CreationClubIndex: state == PluginActivationState.ImplicitCreationClub ? index : null,
            PluginsTxtIndex: state is PluginActivationState.Active or PluginActivationState.Inactive ? index : null);
    }

    private sealed record CleanViewFixture(
        CleanViewModel ViewModel,
        InMemorySettingsService Settings,
        UiaAnnouncementService Uia,
        CleanQueuePluginRowViewModel SkyrimRow,
        CleanQueuePluginRowViewModel DawnguardRow,
        CleanQueuePluginRowViewModel BundledSkipRow,
        CleanQueuePluginRowViewModel DependentRow,
        CleanQueuePluginRowViewModel NavOnlyRow);
}
