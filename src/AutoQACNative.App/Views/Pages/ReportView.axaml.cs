using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels.Pages;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace AutoQACNative.App.Views.Pages;

public partial class ReportView : UserControl
{
    private readonly AvaloniaReportInteractionService _defaultInteractionService;
    private ReportViewModel? _attachedViewModel;
    private ContextMenu? _recordContextMenu;
    private bool _isModalDialogOpen;

    public ReportView()
    {
        InitializeComponent();

        _defaultInteractionService = new AvaloniaReportInteractionService(
            owner: this,
            modalDialogStateChanged: OnInteractionModalDialogStateChanged);

        if (RecordsSearchBox is not null)
        {
            RecordsSearchBox.AddHandler(KeyDownEvent, OnRecordsSearchBoxKeyDown, RoutingStrategies.Tunnel);
        }

        if (RecordsDataGrid is not null)
        {
            RecordsDataGrid.AddHandler(KeyDownEvent, OnRecordsDataGridKeyDown, RoutingStrategies.Tunnel);
            RecordsDataGrid.ContextRequested += OnRecordsDataGridContextRequested;
        }
    }

    /// <summary>
    /// Exposes the complementary Plugin detail pane for workbench <c>F6</c> / <c>Shift+F6</c> landmark cycling.
    /// </summary>
    public Control? DetailPaneContainer => PluginDetailPane;

    /// <summary>
    /// Exposes the default <see cref="AvaloniaReportInteractionService"/> attached to this view
    /// so host windows or headless tests can inspect or customize its dialog/picker hooks.
    /// </summary>
    public AvaloniaReportInteractionService DefaultInteractionService => _defaultInteractionService;

    /// <summary>
    /// Exposes the most recently constructed affected-record <see cref="ContextMenu"/> for inspection and testing.
    /// </summary>
    public ContextMenu? ActiveRecordContextMenu => _recordContextMenu;

    /// <summary>
    /// Indicates whether any transient dropdown flyout (such as Export ▾ or LOOT YAML copy formats)
    /// is currently open on the Report view.
    /// </summary>
    public bool HasOpenFlyout =>
        ExportMenuButton?.Flyout?.IsOpen == true
        || CopyPluginLootYamlDropdownButton?.Flyout?.IsOpen == true;

    /// <summary>
    /// Closes any currently open transient dropdown flyout on the Report view.
    /// </summary>
    public bool TryDismissOpenFlyout()
    {
        if (ExportMenuButton?.Flyout is { IsOpen: true } exportFlyout)
        {
            exportFlyout.Hide();
            return true;
        }

        if (CopyPluginLootYamlDropdownButton?.Flyout is { IsOpen: true } lootFlyout)
        {
            lootFlyout.Hide();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Raised with <see langword="true"/> before opening a modal dialog (for example, Clear History
    /// or Undo Whole Run confirmation) and <see langword="false"/> once dismissed, allowing host
    /// windows to suppress global shortcuts and guard modal focus.
    /// </summary>
    public event EventHandler<bool>? ModalDialogStateChanged;

    public bool FocusSearchBox()
    {
        if (_attachedViewModel is not { HasContent: true })
        {
            return false;
        }

        if (_attachedViewModel.SelectedDetailTab != ReportDetailTab.Records)
        {
            _attachedViewModel.SelectedDetailTab = ReportDetailTab.Records;
        }

        if (RecordsSearchBox is null)
        {
            return false;
        }

        if (!RecordsSearchBox.IsEffectivelyVisible)
        {
            ReportDetailTabControl?.UpdateLayout();
            UpdateLayout();
        }

        if (RecordsSearchBox.IsEffectivelyVisible && RecordsSearchBox.Focus())
        {
            if (!string.IsNullOrEmpty(RecordsSearchBox.Text))
            {
                RecordsSearchBox.SelectAll();
            }

            return true;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (RecordsSearchBox is { IsEffectivelyVisible: true } && RecordsSearchBox.Focus())
                {
                    if (!string.IsNullOrEmpty(RecordsSearchBox.Text))
                    {
                        RecordsSearchBox.SelectAll();
                    }
                }
            },
            DispatcherPriority.Loaded);

        return true;
    }

    public bool FocusSummaryHeading() => ReportSummaryFocusHost?.Focus() == true;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        AttachViewModel(DataContext as ReportViewModel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AttachViewModel(DataContext as ReportViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        AttachViewModel(null);
    }

    private void AttachViewModel(ReportViewModel? next)
    {
        if (ReferenceEquals(_attachedViewModel, next))
        {
            if (_attachedViewModel is not null && _attachedViewModel.InteractionService is null)
            {
                _attachedViewModel.InteractionService = _defaultInteractionService;
            }

            return;
        }

        if (_attachedViewModel is not null)
        {
            _attachedViewModel.FocusRecordsSearchRequested -= OnFocusRecordsSearchRequested;
            if (ReferenceEquals(_attachedViewModel.InteractionService, _defaultInteractionService))
            {
                _attachedViewModel.InteractionService = null;
            }
        }

        _attachedViewModel = next;

        if (_attachedViewModel is not null)
        {
            _attachedViewModel.FocusRecordsSearchRequested += OnFocusRecordsSearchRequested;
            _attachedViewModel.InteractionService ??= _defaultInteractionService;
        }
    }

    private void OnInteractionModalDialogStateChanged(bool isOpen)
    {
        _isModalDialogOpen = isOpen;
        ModalDialogStateChanged?.Invoke(this, isOpen);
    }

    private void OnFocusRecordsSearchRequested(object? sender, EventArgs e)
    {
        FocusSearchBox();
    }

    private void OnRecordsSearchBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || _isModalDialogOpen)
        {
            return;
        }

        if (_attachedViewModel is not null && !string.IsNullOrWhiteSpace(_attachedViewModel.RecordsSearchText))
        {
            _attachedViewModel.ClearRecordsSearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnRecordsDataGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (_attachedViewModel is null || RecordsDataGrid is null)
        {
            return;
        }

        if (e.Key == Key.C && e.KeyModifiers == KeyModifiers.Control)
        {
            if (IsSourceInsideTextInput(e.Source))
            {
                return;
            }

            var row = ResolveSelectedRecordRow();
            if (row is not null && _attachedViewModel.CopyRecordFormIdCommand.CanExecute(row))
            {
                _attachedViewModel.CopyRecordFormIdCommand.Execute(row);
                e.Handled = true;
            }

            return;
        }

        if ((e.Key == Key.F10 && e.KeyModifiers.HasFlag(KeyModifiers.Shift)) || e.Key == Key.Apps)
        {
            var row = ResolveSelectedRecordRow();
            if (row is not null)
            {
                var anchor = FindRecordRowVisual(row) ?? (Control)RecordsDataGrid;
                OpenRecordContextMenu(row, anchor);
                e.Handled = true;
            }
        }
    }

    private void OnRecordsDataGridContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_attachedViewModel is null || RecordsDataGrid is null)
        {
            return;
        }

        var rowVisual = (e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true);
        var row = rowVisual?.DataContext as ReportRecordRowViewModel ?? ResolveSelectedRecordRow();
        if (row is null)
        {
            return;
        }

        if (!ReferenceEquals(_attachedViewModel.SelectedRecord, row))
        {
            _attachedViewModel.SelectedRecord = row;
        }

        OpenRecordContextMenu(row, rowVisual ?? (Control)RecordsDataGrid);
        e.Handled = true;
    }

    private void OnCopyRecordFormIdButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ReportRecordRowViewModel row }
            && _attachedViewModel?.CopyRecordFormIdCommand.CanExecute(row) == true)
        {
            _attachedViewModel.CopyRecordFormIdCommand.Execute(row);
            e.Handled = true;
        }
    }

    private void OnCopyWarningFormIdButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ReportWarningItemViewModel warning }
            && _attachedViewModel?.CopyWarningFormIdCommand.CanExecute(warning) == true)
        {
            _attachedViewModel.CopyWarningFormIdCommand.Execute(warning);
            e.Handled = true;
        }
    }

    private void OnClearRecordFiltersClick(object? sender, RoutedEventArgs e)
    {
        if (_attachedViewModel is null)
        {
            return;
        }

        _attachedViewModel.ClearRecordsSearchCommand.Execute(null);
        _attachedViewModel.SetRecordFilterCommand.Execute(ReportRecordFilterKind.All);
    }

    private void OnDismissStatusMessageClick(object? sender, RoutedEventArgs e)
    {
        if (_attachedViewModel is not null)
        {
            _attachedViewModel.StatusMessage = null;
        }
    }

    private ReportRecordRowViewModel? ResolveSelectedRecordRow()
    {
        if (RecordsDataGrid?.SelectedItem is ReportRecordRowViewModel selected)
        {
            return selected;
        }

        return _attachedViewModel?.SelectedRecord;
    }

    private DataGridRow? FindRecordRowVisual(ReportRecordRowViewModel row)
    {
        if (RecordsDataGrid is null)
        {
            return null;
        }

        foreach (var candidate in RecordsDataGrid.GetVisualDescendants().OfType<DataGridRow>())
        {
            if (ReferenceEquals(candidate.DataContext, row))
            {
                return candidate;
            }
        }

        return null;
    }

    private void OpenRecordContextMenu(ReportRecordRowViewModel row, Control anchor)
    {
        if (_attachedViewModel is null)
        {
            return;
        }

        if (_recordContextMenu?.IsOpen == true)
        {
            _recordContextMenu.Close();
        }

        var copyIcon = new SymbolIcon
        {
            Symbol = Symbol.Copy,
            IconVariant = IconVariant.Regular,
            FontSize = 14
        };
        AutomationProperties.SetAccessibilityView(copyIcon, AccessibilityView.Raw);

        var copyItem = new MenuItem
        {
            Header = "Copy FormID",
            Icon = copyIcon,
            InputGesture = new KeyGesture(Key.C, KeyModifiers.Control),
            Command = _attachedViewModel.CopyRecordFormIdCommand,
            CommandParameter = row,
            IsEnabled = _attachedViewModel.CopyRecordFormIdCommand.CanExecute(row)
        };

        var menu = new ContextMenu
        {
            ItemsSource = new object[] { copyItem }
        };

        _recordContextMenu = menu;
        menu.PlacementTarget = anchor;
        menu.Open(anchor);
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
