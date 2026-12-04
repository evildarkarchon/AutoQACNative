using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels.Pages;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AutoQACNative.App.Views.Pages;

public partial class SkipListView : UserControl
{
    private readonly AvaloniaSkipListInteractionService _defaultInteractionService;
    private SkipListViewModel? _attachedViewModel;
    private bool _isModalDialogOpen;

    public SkipListView()
    {
        InitializeComponent();

        _defaultInteractionService = new AvaloniaSkipListInteractionService(
            owner: this,
            modalDialogStateChanged: OnInteractionModalDialogStateChanged);

        if (SkipListSearchBox is not null)
        {
            SkipListSearchBox.AddHandler(KeyDownEvent, OnSearchBoxKeyDown, RoutingStrategies.Tunnel);
        }

        if (RulePatternTextBox is not null)
        {
            RulePatternTextBox.AddHandler(KeyDownEvent, OnComposerInputKeyDown, RoutingStrategies.Tunnel);
        }

        if (RuleReasonTextBox is not null)
        {
            RuleReasonTextBox.AddHandler(KeyDownEvent, OnComposerInputKeyDown, RoutingStrategies.Tunnel);
        }

        if (SkipListRulesDataGrid is not null)
        {
            SkipListRulesDataGrid.LoadingRow += OnDataGridLoadingRow;
        }
    }

    /// <summary>
    /// Exposes the default <see cref="AvaloniaSkipListInteractionService"/> attached to this view
    /// so host windows or headless tests can inspect or customize its confirmation dialog hooks.
    /// </summary>
    public AvaloniaSkipListInteractionService DefaultInteractionService => _defaultInteractionService;

    /// <summary>
    /// Raised with <see langword="true"/> before opening a modal confirmation dialog (override,
    /// rule removal, or corrupt <c>skiplist.json</c> reset) and <see langword="false"/> once dismissed,
    /// allowing host windows to suppress global shortcuts and guard modal focus.
    /// </summary>
    public event EventHandler<bool>? ModalDialogStateChanged;

    public bool FocusSearchBox()
    {
        if (SkipListSearchBox is null || !SkipListSearchBox.Focus())
        {
            return false;
        }

        if (!string.IsNullOrEmpty(SkipListSearchBox.Text))
        {
            SkipListSearchBox.SelectAll();
        }

        return true;
    }

    public bool FocusPrimaryControl() => SkipListSearchBox?.Focus() == true;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        AttachViewModel(DataContext as SkipListViewModel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AttachViewModel(DataContext as SkipListViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        AttachViewModel(null);
    }

    private void AttachViewModel(SkipListViewModel? next)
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
            if (ReferenceEquals(_attachedViewModel.InteractionService, _defaultInteractionService))
            {
                _attachedViewModel.InteractionService = null;
            }
        }

        _attachedViewModel = next;

        if (_attachedViewModel is not null)
        {
            _attachedViewModel.InteractionService ??= _defaultInteractionService;
        }
    }

    private void OnInteractionModalDialogStateChanged(bool isOpen)
    {
        _isModalDialogOpen = isOpen;
        ModalDialogStateChanged?.Invoke(this, isOpen);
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

    private void OnComposerInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || _isModalDialogOpen)
        {
            return;
        }

        if (_attachedViewModel?.AddRuleCommand.CanExecute(null) == true)
        {
            _attachedViewModel.AddRuleCommand.Execute(null);
            e.Handled = true;
        }
    }

    private static void OnDataGridLoadingRow(object? sender, DataGridRowEventArgs e)
    {
        if (e.Row.DataContext is not SkipListRuleItemViewModel rowVm)
        {
            e.Row.Classes.Set("subdued-row", false);
            return;
        }

        e.Row.Classes.Set("subdued-row", rowVm.IsSubduedRow);
        AutomationProperties.SetName(e.Row, rowVm.RowAutomationName);
    }

    private void OnRowOverrideButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SkipListRuleItemViewModel row }
            && _attachedViewModel?.OverrideRuleCommand.CanExecute(row) == true)
        {
            _attachedViewModel.OverrideRuleCommand.Execute(row);
            e.Handled = true;
        }
    }

    private void OnRowRestoreDefaultButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SkipListRuleItemViewModel row }
            && _attachedViewModel?.RestoreDefaultCommand.CanExecute(row) == true)
        {
            _attachedViewModel.RestoreDefaultCommand.Execute(row);
            e.Handled = true;
        }
    }

    private void OnRowRemoveButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SkipListRuleItemViewModel row }
            && _attachedViewModel?.RemoveRuleCommand.CanExecute(row) == true)
        {
            _attachedViewModel.RemoveRuleCommand.Execute(row);
            e.Handled = true;
        }
    }
}
