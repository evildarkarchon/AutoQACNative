using System.ComponentModel;
using AutoQACNative.App.ViewModels;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.Core.Settings;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace AutoQACNative.App.Views.Pages;

public partial class CleanView : UserControl
{
    private readonly Dictionary<DataGridRow, (CleanQueuePluginRowViewModel Row, PropertyChangedEventHandler Handler)> _rowSubscriptions = new();

    private CleanViewModel? _attachedViewModel;
    private ContextMenu? _rowContextMenu;
    private bool _isModalDialogOpen;
    private bool _isSyncingInspectorLayout;
    private bool _isSyncingGridSelection;

    public CleanView()
    {
        InitializeComponent();

        if (QueueSearchBox is not null)
        {
            QueueSearchBox.AddHandler(KeyDownEvent, OnSearchBoxKeyDown, RoutingStrategies.Tunnel);
        }

        if (CleaningQueueDataGrid is not null)
        {
            CleaningQueueDataGrid.AddHandler(KeyDownEvent, OnDataGridKeyDown, RoutingStrategies.Tunnel);
            CleaningQueueDataGrid.SelectionChanged += OnDataGridSelectionChanged;
            CleaningQueueDataGrid.ContextRequested += OnDataGridContextRequested;
            CleaningQueueDataGrid.LoadingRow += OnDataGridLoadingRow;
            CleaningQueueDataGrid.UnloadingRow += OnDataGridUnloadingRow;
        }

        if (InspectorGridSplitter is not null)
        {
            InspectorGridSplitter.DragCompleted += OnInspectorSplitterDragCompleted;
        }
    }

    public Control? InspectorContainer => PluginInspectorPane;

    private ColumnDefinition? InspectorColumn =>
        CleanRootGrid is { ColumnDefinitions.Count: >= 3 }
            ? CleanRootGrid.ColumnDefinitions[2]
            : null;

    /// <summary>
    /// Optional test/host hook for confirmation-gated Skip List overrides.
    /// Defaults to a FluentAvalonia <see cref="FAContentDialog"/> on desktop windows.
    /// </summary>
    public Func<SkipListOverrideConfirmationRequestedEventArgs, Task<bool>>? OverrideConfirmationPresenter { get; set; }

    /// <summary>
    /// Optional test/host hook for clipboard filename copy (<c>Ctrl+C</c> or context menu).
    /// Defaults to <see cref="TopLevel.Clipboard"/> when unset.
    /// </summary>
    public Func<string, Task>? ClipboardTextSetter { get; set; }

    /// <summary>
    /// Exposes the most recently constructed row <see cref="ContextMenu"/> for inspection and testing.
    /// </summary>
    public ContextMenu? ActiveRowContextMenu => _rowContextMenu;

    /// <summary>
    /// Raised with <see langword="true"/> before opening a modal dialog and <see langword="false"/> once dismissed,
    /// allowing host windows to guard modal focus handling.
    /// </summary>
    public event EventHandler<bool>? ModalDialogStateChanged;

    public bool FocusSearchBox() => QueueSearchBox?.Focus() == true;

    public bool FocusPrimaryControl()
    {
        if (CleaningQueueDataGrid is { IsVisible: true, IsEffectivelyVisible: true }
            && _attachedViewModel?.HasVisiblePlugins == true)
        {
            return CleaningQueueDataGrid.Focus();
        }

        return QueueSearchBox?.Focus() == true;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        AttachViewModel(DataContext as CleanViewModel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AttachViewModel(DataContext as CleanViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        DetachAllRowSubscriptions();
        AttachViewModel(null);
    }

    private void AttachViewModel(CleanViewModel? next)
    {
        if (ReferenceEquals(_attachedViewModel, next))
        {
            SyncInspectorColumnLayout();
            return;
        }

        if (_attachedViewModel is not null)
        {
            _attachedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _attachedViewModel.SkipListOverrideConfirmationRequested -= OnSkipListOverrideConfirmationRequested;
        }

        _attachedViewModel = next;

        if (_attachedViewModel is not null)
        {
            _attachedViewModel.PropertyChanged += OnViewModelPropertyChanged;
            _attachedViewModel.SkipListOverrideConfirmationRequested += OnSkipListOverrideConfirmationRequested;
            SyncInspectorColumnLayout();
            SyncGridSelectionFromViewModel();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CleanViewModel.InspectorWidth)
            or nameof(CleanViewModel.IsInspectorEffectivelyVisible)
            or nameof(CleanViewModel.IsInspectorExpanded)
            or nameof(CleanViewModel.IsInspectorCollapsedByWidth))
        {
            SyncInspectorColumnLayout();
        }
        else if (e.PropertyName is nameof(CleanViewModel.SelectedPlugin)
            or nameof(CleanViewModel.HasVisiblePlugins))
        {
            SyncGridSelectionFromViewModel();
        }
    }

    private void OnDataGridSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingGridSelection || _attachedViewModel is null || CleaningQueueDataGrid is null)
        {
            return;
        }

        if (CleaningQueueDataGrid.SelectedItem is CleanQueuePluginRowViewModel selectedRow)
        {
            _isSyncingGridSelection = true;
            try
            {
                _attachedViewModel.SelectedPlugin = selectedRow;
            }
            finally
            {
                _isSyncingGridSelection = false;
            }

            return;
        }

        // Preserve SelectedPlugin across VisiblePlugins.Clear() rebuilds (e.g. Skip List override/restore
        // or filter count refreshes); only clear when the user explicitly clears selection in a populated grid.
        if (_attachedViewModel.VisiblePlugins.Count > 0)
        {
            _isSyncingGridSelection = true;
            try
            {
                _attachedViewModel.SelectedPlugin = null;
            }
            finally
            {
                _isSyncingGridSelection = false;
            }
        }
    }

    private void SyncGridSelectionFromViewModel()
    {
        if (_isSyncingGridSelection || _attachedViewModel is null || CleaningQueueDataGrid is null)
        {
            return;
        }

        _isSyncingGridSelection = true;
        try
        {
            var desired = _attachedViewModel.SelectedPlugin;
            if (desired is not null && _attachedViewModel.VisiblePlugins.Contains(desired))
            {
                if (!ReferenceEquals(CleaningQueueDataGrid.SelectedItem, desired))
                {
                    CleaningQueueDataGrid.SelectedItem = desired;
                }
            }
            else if (CleaningQueueDataGrid.SelectedItem is not null)
            {
                CleaningQueueDataGrid.SelectedItem = null;
            }
        }
        finally
        {
            _isSyncingGridSelection = false;
        }
    }

    private void SyncInspectorColumnLayout()
    {
        if (InspectorColumn is null || _attachedViewModel is null || _isSyncingInspectorLayout)
        {
            return;
        }

        _isSyncingInspectorLayout = true;
        try
        {
            if (_attachedViewModel.IsInspectorEffectivelyVisible)
            {
                var clamped = Math.Clamp(
                    _attachedViewModel.InspectorWidth,
                    UiPreferences.MinInspectorWidth,
                    UiPreferences.MaxInspectorWidth);

                InspectorColumn.MinWidth = UiPreferences.MinInspectorWidth;
                InspectorColumn.MaxWidth = UiPreferences.MaxInspectorWidth;
                InspectorColumn.Width = new GridLength(clamped, GridUnitType.Pixel);
            }
            else
            {
                InspectorColumn.MinWidth = 0;
                InspectorColumn.MaxWidth = double.PositiveInfinity;
                InspectorColumn.Width = GridLength.Auto;
            }
        }
        finally
        {
            _isSyncingInspectorLayout = false;
        }
    }

    private void OnInspectorSplitterDragCompleted(object? sender, VectorEventArgs e)
    {
        if (_attachedViewModel is null || !_attachedViewModel.IsInspectorEffectivelyVisible)
        {
            return;
        }

        double candidateWidth;
        if (InspectorColumn is not null && InspectorColumn.Width.IsAbsolute && InspectorColumn.Width.Value > 0)
        {
            candidateWidth = InspectorColumn.Width.Value;
        }
        else if (PluginInspectorPane is not null && PluginInspectorPane.Bounds.Width > 0)
        {
            candidateWidth = PluginInspectorPane.Bounds.Width;
        }
        else
        {
            candidateWidth = _attachedViewModel.InspectorWidth;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => _attachedViewModel.CommitInspectorWidthAsync(candidateWidth));
    }

    private void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || _isModalDialogOpen)
        {
            return;
        }

        if (_attachedViewModel is not null && !string.IsNullOrWhiteSpace(_attachedViewModel.SearchQuery))
        {
            _attachedViewModel.ClearSearch();
            e.Handled = true;
        }
    }

    private void OnDataGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (_attachedViewModel is null || CleaningQueueDataGrid is null)
        {
            return;
        }

        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None)
        {
            if (IsSourceInsideInteractiveButtonOrTextInput(e.Source))
            {
                return;
            }

            var selectedRows = CollectSelectedRows();
            if (selectedRows.Count > 0)
            {
                _attachedViewModel.ToggleQueueSelectionForRows(selectedRows);
                e.Handled = true;
            }

            return;
        }

        if ((e.Key == Key.F10 && e.KeyModifiers.HasFlag(KeyModifiers.Shift)) || e.Key == Key.Apps)
        {
            var row = ResolveFocusedOrSelectedRow();
            if (row is not null)
            {
                var anchor = FindRowVisual(row) ?? (Control)CleaningQueueDataGrid;
                OpenRowContextMenu(row, anchor);
                e.Handled = true;
            }

            return;
        }

        if (e.Key == Key.C && e.KeyModifiers == KeyModifiers.Control)
        {
            if (IsSourceInsideTextInput(e.Source))
            {
                return;
            }

            var row = ResolveFocusedOrSelectedRow();
            if (row is not null)
            {
                ViewModelTaskHelpers.FireAndForgetSafe(() => CopyPluginFileNameAsync(row.FileName));
                e.Handled = true;
            }
        }
    }

    private void OnDataGridContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_attachedViewModel is null || CleaningQueueDataGrid is null)
        {
            return;
        }

        var rowVisual = (e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true);
        var row = rowVisual?.DataContext as CleanQueuePluginRowViewModel ?? ResolveFocusedOrSelectedRow();
        if (row is null)
        {
            return;
        }

        if (!ReferenceEquals(_attachedViewModel.SelectedPlugin, row))
        {
            _attachedViewModel.SelectedPlugin = row;
        }

        OpenRowContextMenu(row, rowVisual ?? (Control)CleaningQueueDataGrid);
        e.Handled = true;
    }

    private void OnRowQuickActionsButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: CleanQueuePluginRowViewModel row } button)
        {
            OpenRowContextMenu(row, button);
            e.Handled = true;
        }
    }

    private void OnClearFiltersClick(object? sender, RoutedEventArgs e)
    {
        if (_attachedViewModel is null)
        {
            return;
        }

        _attachedViewModel.ClearSearch();
        _attachedViewModel.SetFilterCommand.Execute(CleanQueueFilterKind.All);
    }

    private void OnDataGridLoadingRow(object? sender, DataGridRowEventArgs e)
    {
        DetachRowSubscription(e.Row);

        if (e.Row.DataContext is not CleanQueuePluginRowViewModel rowVm)
        {
            e.Row.Classes.Set("subdued-row", false);
            return;
        }

        ApplyRowAccessibilityAndStyle(e.Row, rowVm);

        PropertyChangedEventHandler handler = (_, args) =>
        {
            if (args.PropertyName is nameof(CleanQueuePluginRowViewModel.IsSubduedRow)
                or nameof(CleanQueuePluginRowViewModel.RowAutomationName)
                or "")
            {
                ApplyRowAccessibilityAndStyle(e.Row, rowVm);
            }
        };

        rowVm.PropertyChanged += handler;
        _rowSubscriptions[e.Row] = (rowVm, handler);
    }

    private void OnDataGridUnloadingRow(object? sender, DataGridRowEventArgs e)
    {
        DetachRowSubscription(e.Row);
    }

    private void DetachRowSubscription(DataGridRow row)
    {
        if (_rowSubscriptions.Remove(row, out var entry))
        {
            entry.Row.PropertyChanged -= entry.Handler;
        }
    }

    private void DetachAllRowSubscriptions()
    {
        foreach (var (_, entry) in _rowSubscriptions)
        {
            entry.Row.PropertyChanged -= entry.Handler;
        }

        _rowSubscriptions.Clear();
    }

    private static void ApplyRowAccessibilityAndStyle(DataGridRow visualRow, CleanQueuePluginRowViewModel rowVm)
    {
        visualRow.Classes.Set("subdued-row", rowVm.IsSubduedRow);
        AutomationProperties.SetName(visualRow, rowVm.RowAutomationName);
    }

    private List<CleanQueuePluginRowViewModel> CollectSelectedRows()
    {
        var result = new List<CleanQueuePluginRowViewModel>();
        if (CleaningQueueDataGrid?.SelectedItems is { Count: > 0 } selectedItems)
        {
            foreach (var item in selectedItems)
            {
                if (item is CleanQueuePluginRowViewModel row && !result.Contains(row))
                {
                    result.Add(row);
                }
            }
        }

        if (result.Count == 0 && ResolveFocusedOrSelectedRow() is { } fallback)
        {
            result.Add(fallback);
        }

        return result;
    }

    private CleanQueuePluginRowViewModel? ResolveFocusedOrSelectedRow()
    {
        if (CleaningQueueDataGrid?.SelectedItem is CleanQueuePluginRowViewModel selected)
        {
            return selected;
        }

        return _attachedViewModel?.SelectedPlugin;
    }

    private DataGridRow? FindRowVisual(CleanQueuePluginRowViewModel row)
    {
        if (CleaningQueueDataGrid is null)
        {
            return null;
        }

        foreach (var candidate in CleaningQueueDataGrid.GetVisualDescendants().OfType<DataGridRow>())
        {
            if (ReferenceEquals(candidate.DataContext, row))
            {
                return candidate;
            }
        }

        return null;
    }

    private void OpenRowContextMenu(CleanQueuePluginRowViewModel row, Control anchor)
    {
        if (_attachedViewModel is null)
        {
            return;
        }

        if (_rowContextMenu?.IsOpen == true)
        {
            _rowContextMenu.Close();
        }

        var menu = BuildRowContextMenu(row, _attachedViewModel);
        _rowContextMenu = menu;
        menu.PlacementTarget = anchor;
        menu.Open(anchor);
    }

    private ContextMenu BuildRowContextMenu(CleanQueuePluginRowViewModel row, CleanViewModel vm)
    {
        var items = new List<object>();

        var dryRunItem = new MenuItem
        {
            Header = "Dry Run this Plugin",
            Icon = CreateDecorativeMenuIcon(Symbol.Beaker),
            Command = vm.DryRunPluginCommand,
            CommandParameter = row,
            IsEnabled = vm.DryRunPluginCommand.CanExecute(row)
        };
        items.Add(dryRunItem);

        var cleanItem = new MenuItem
        {
            Header = "Clean this Plugin",
            Icon = CreateDecorativeMenuIcon(Symbol.Play),
            Command = vm.CleanPluginCommand,
            CommandParameter = row,
            IsEnabled = vm.CleanPluginCommand.CanExecute(row)
        };
        items.Add(cleanItem);

        var showOverride = row.CanRequestSkipListOverride;
        var showRestore = row.IsOverrideActive;

        if (showOverride || showRestore)
        {
            items.Add(new Separator());
        }

        if (showOverride)
        {
            var overrideItem = new MenuItem
            {
                Header = "Allow cleaning (override Skip List)…",
                Icon = CreateDecorativeMenuIcon(Symbol.ShieldTask),
                Command = vm.RequestOverrideCommand,
                CommandParameter = row,
                IsEnabled = vm.RequestOverrideCommand.CanExecute(row)
            };
            items.Add(overrideItem);
        }

        if (showRestore)
        {
            var restoreItem = new MenuItem
            {
                Header = "Restore default protection",
                Icon = CreateDecorativeMenuIcon(Symbol.ArrowSync),
                Command = vm.RestoreDefaultProtectionCommand,
                CommandParameter = row,
                IsEnabled = vm.RestoreDefaultProtectionCommand.CanExecute(row)
            };
            items.Add(restoreItem);
        }

        items.Add(new Separator());

        var copyItem = new MenuItem
        {
            Header = "Copy Plugin filename",
            Icon = CreateDecorativeMenuIcon(Symbol.Copy),
            InputGesture = new KeyGesture(Key.C, KeyModifiers.Control)
        };
        copyItem.Click += (_, _) => ViewModelTaskHelpers.FireAndForgetSafe(() => CopyPluginFileNameAsync(row.FileName));
        items.Add(copyItem);

        return new ContextMenu
        {
            ItemsSource = items
        };
    }

    private static SymbolIcon CreateDecorativeMenuIcon(Symbol symbol)
    {
        var icon = new SymbolIcon
        {
            Symbol = symbol,
            IconVariant = IconVariant.Regular,
            FontSize = 14
        };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        return icon;
    }

    private async Task CopyPluginFileNameAsync(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return;
        }

        if (ClipboardTextSetter is { } customSetter)
        {
            await customSetter(fileName);
            return;
        }

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
            {
                await clipboard.SetTextAsync(fileName);
            }
        }
        catch
        {
            // Headless or restricted desktop environments may not provide a system clipboard.
        }
    }

    private void OnSkipListOverrideConfirmationRequested(
        object? sender,
        SkipListOverrideConfirmationRequestedEventArgs e)
    {
        if (_attachedViewModel is null)
        {
            return;
        }

        ViewModelTaskHelpers.FireAndForgetSafe(() => HandleSkipListOverrideConfirmationAsync(_attachedViewModel, e));
    }

    private async Task HandleSkipListOverrideConfirmationAsync(
        CleanViewModel vm,
        SkipListOverrideConfirmationRequestedEventArgs e)
    {
        _isModalDialogOpen = true;
        ModalDialogStateChanged?.Invoke(this, true);
        try
        {
            bool confirmed;
            if (OverrideConfirmationPresenter is { } presenter)
            {
                confirmed = await presenter(e);
            }
            else
            {
                var dialog = new FAContentDialog
                {
                    Title = e.ConfirmationTitle,
                    Content = e.ConfirmationMessage,
                    PrimaryButtonText = "Allow Cleaning (Override)",
                    CloseButtonText = "Keep Protected",
                    DefaultButton = FAContentDialogButton.Close
                };

                var topLevel = TopLevel.GetTopLevel(this);
                var result = topLevel is not null
                    ? await dialog.ShowAsync(topLevel)
                    : await dialog.ShowAsync();
                confirmed = result == FAContentDialogResult.Primary;
            }

            if (confirmed)
            {
                await vm.ConfirmAllowOverrideAsync(e.Row);
            }
        }
        finally
        {
            _isModalDialogOpen = false;
            ModalDialogStateChanged?.Invoke(this, false);
        }
    }

    private void OnDismissStatusMessageClick(object? sender, RoutedEventArgs e)
    {
        if (_attachedViewModel is not null)
        {
            _attachedViewModel.StatusMessage = null;
        }
    }

    private static bool IsSourceInsideInteractiveButtonOrTextInput(object? source)
    {
        if (source is not Visual visual)
        {
            return false;
        }

        return visual.FindAncestorOfType<Button>(includeSelf: true) is not null
            || visual.FindAncestorOfType<TextBox>(includeSelf: true) is not null;
    }

    private static bool IsSourceInsideTextInput(object? source)
    {
        if (source is not Visual visual)
        {
            return false;
        }

        return visual.FindAncestorOfType<TextBox>(includeSelf: true) is not null
            || visual.FindAncestorOfType<SelectableTextBlock>(includeSelf: true) is not null;
    }
}
