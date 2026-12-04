using AutoQACNative.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;

namespace AutoQACNative.App.Views.Shell;

public partial class LiveLogDrawerView : UserControl
{
    private const double KeyboardResizeStepDips = 16.0;

    private LiveLogDrawerViewModel? _attachedViewModel;
    private ScrollViewer? _logScrollViewer;
    private bool _isProgrammaticScroll;
    private bool _isModalDialogOpen;

    public LiveLogDrawerView()
    {
        InitializeComponent();

        if (LogSearchBox is not null)
        {
            LogSearchBox.AddHandler(KeyDownEvent, OnSearchBoxKeyDown, RoutingStrategies.Tunnel);
        }

        if (DrawerResizeThumb is not null)
        {
            DrawerResizeThumb.DragDelta += OnResizeThumbDragDelta;
            DrawerResizeThumb.DragCompleted += OnResizeThumbDragCompleted;
            DrawerResizeThumb.KeyDown += OnResizeThumbKeyDown;
        }

        if (LogEntriesListBox is not null)
        {
            LogEntriesListBox.TemplateApplied += OnLogListTemplateApplied;
            LogEntriesListBox.Loaded += OnLogListLoaded;
        }
    }

    /// <summary>
    /// Optional test/host override for clipboard writes invoked by Copy Visible.
    /// Defaults to <see cref="TopLevel.Clipboard"/> when unset.
    /// </summary>
    public Func<string, Task>? ClipboardTextSetter { get; set; }

    /// <summary>
    /// Optional test/host override for presenting the Diagnostic Bundle pre-export confirmation dialog.
    /// Defaults to a FluentAvalonia <see cref="FAContentDialog"/> hosting <see cref="DiagnosticBundleExportDialogView"/>.
    /// </summary>
    public Func<DiagnosticBundleExportDialogViewModel, Task<bool>>? DiagnosticBundleDialogPresenter { get; set; }

    /// <summary>
    /// Optional test/host override for choosing the Diagnostic Bundle output <c>.zip</c> path.
    /// Defaults to <see cref="TopLevel.StorageProvider"/> <c>SaveFilePickerAsync</c>.
    /// </summary>
    public Func<string, Task<string?>>? SaveBundleFilePathPicker { get; set; }

    /// <summary>
    /// Raised with <see langword="true"/> before opening a modal dialog and <see langword="false"/> once dismissed,
    /// allowing host windows to guard modal focus handling and shortcut trapping.
    /// </summary>
    public event EventHandler<bool>? ModalDialogStateChanged;

    public bool FocusSearchBox()
    {
        if (LogSearchBox is not null && LogSearchBox.IsVisible && LogSearchBox.IsEffectivelyVisible)
        {
            var focused = LogSearchBox.Focus();
            if (focused && !string.IsNullOrEmpty(LogSearchBox.Text))
            {
                LogSearchBox.SelectAll();
            }

            return focused;
        }

        return false;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        AttachViewModel(DataContext as LiveLogDrawerViewModel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AttachViewModel(DataContext as LiveLogDrawerViewModel);
        TryAttachScrollViewer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        DetachScrollViewer();
        AttachViewModel(null);
    }

    private void AttachViewModel(LiveLogDrawerViewModel? next)
    {
        if (ReferenceEquals(_attachedViewModel, next))
        {
            return;
        }

        if (_attachedViewModel is not null)
        {
            _attachedViewModel.FocusSearchRequested -= OnFocusSearchRequested;
            _attachedViewModel.ScrollToBottomRequested -= OnScrollToBottomRequested;

            if (_attachedViewModel.ClipboardWriter == WriteClipboardTextAsync)
            {
                _attachedViewModel.ClipboardWriter = null;
            }

            if (_attachedViewModel.DiagnosticBundleConfirmationHandler == PresentDiagnosticBundleDialogAsync)
            {
                _attachedViewModel.DiagnosticBundleConfirmationHandler = null;
            }

            if (_attachedViewModel.DiagnosticBundleSavePathPicker == PickSaveBundlePathAsync)
            {
                _attachedViewModel.DiagnosticBundleSavePathPicker = null;
            }
        }

        _attachedViewModel = next;

        if (_attachedViewModel is not null)
        {
            _attachedViewModel.FocusSearchRequested += OnFocusSearchRequested;
            _attachedViewModel.ScrollToBottomRequested += OnScrollToBottomRequested;

            _attachedViewModel.ClipboardWriter ??= WriteClipboardTextAsync;
            _attachedViewModel.DiagnosticBundleConfirmationHandler ??= PresentDiagnosticBundleDialogAsync;
            _attachedViewModel.DiagnosticBundleSavePathPicker ??= PickSaveBundlePathAsync;
        }
    }

    private void OnFocusSearchRequested(object? sender, EventArgs e)
    {
        FocusSearchBox();
    }

    private void OnScrollToBottomRequested(object? sender, EventArgs e)
    {
        ScrollLogsToBottom();
    }

    private void OnLogListTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        TryAttachScrollViewer(e.NameScope.Find<ScrollViewer>("PART_ScrollViewer"));
    }

    private void OnLogListLoaded(object? sender, RoutedEventArgs e)
    {
        TryAttachScrollViewer();
    }

    private void TryAttachScrollViewer(ScrollViewer? candidate = null)
    {
        var scrollViewer = candidate
            ?? LogEntriesListBox?.Scroll as ScrollViewer
            ?? LogEntriesListBox?.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

        if (ReferenceEquals(_logScrollViewer, scrollViewer))
        {
            return;
        }

        DetachScrollViewer();
        _logScrollViewer = scrollViewer;
        if (_logScrollViewer is not null)
        {
            _logScrollViewer.ScrollChanged += OnLogScrollChanged;
        }
    }

    private void DetachScrollViewer()
    {
        if (_logScrollViewer is not null)
        {
            _logScrollViewer.ScrollChanged -= OnLogScrollChanged;
            _logScrollViewer = null;
        }
    }

    private void OnLogScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_isProgrammaticScroll || _attachedViewModel is null || !_attachedViewModel.IsExpanded || _logScrollViewer is null)
        {
            return;
        }

        _attachedViewModel.HandleViewportScrolled(
            e.OffsetDelta.Y,
            _logScrollViewer.Offset.Y,
            _logScrollViewer.Viewport.Height,
            _logScrollViewer.Extent.Height);
    }

    private void ScrollLogsToBottom()
    {
        if (LogEntriesListBox is null || _attachedViewModel is null || _attachedViewModel.FilteredEntries.Count == 0)
        {
            return;
        }

        TryAttachScrollViewer();

        void PerformScroll()
        {
            if (LogEntriesListBox is null || _attachedViewModel is null || _attachedViewModel.FilteredEntries.Count == 0)
            {
                return;
            }

            _isProgrammaticScroll = true;
            try
            {
                if (_logScrollViewer is not null)
                {
                    var targetY = Math.Max(0, _logScrollViewer.Extent.Height - _logScrollViewer.Viewport.Height);
                    _logScrollViewer.Offset = new Vector(_logScrollViewer.Offset.X, targetY);
                }

                var lastItem = _attachedViewModel.FilteredEntries[^1];
                LogEntriesListBox.ScrollIntoView(lastItem);
            }
            finally
            {
                _isProgrammaticScroll = false;
            }
        }

        PerformScroll();
        Dispatcher.UIThread.Post(PerformScroll, DispatcherPriority.Render);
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

    private void OnResizeThumbDragDelta(object? sender, VectorEventArgs e)
    {
        if (_attachedViewModel is null || !_attachedViewModel.IsExpanded)
        {
            return;
        }

        // Dragging upward (negative Y delta) grows the bottom drawer height.
        _attachedViewModel.DrawerHeight -= e.Vector.Y;
    }

    private void OnResizeThumbDragCompleted(object? sender, VectorEventArgs e)
    {
        if (_attachedViewModel is null || !_attachedViewModel.IsExpanded)
        {
            return;
        }

        var committedHeight = _attachedViewModel.DrawerHeight;
        ViewModelTaskHelpers.FireAndForgetSafe(() => _attachedViewModel.CommitDrawerHeightAsync(committedHeight));
    }

    private void OnResizeThumbKeyDown(object? sender, KeyEventArgs e)
    {
        if (_attachedViewModel is null || !_attachedViewModel.IsExpanded || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        double? delta = e.Key switch
        {
            Key.Up => KeyboardResizeStepDips,
            Key.Down => -KeyboardResizeStepDips,
            _ => null
        };

        if (delta is null)
        {
            return;
        }

        var nextHeight = _attachedViewModel.DrawerHeight + delta.Value;
        ViewModelTaskHelpers.FireAndForgetSafe(() => _attachedViewModel.CommitDrawerHeightAsync(nextHeight));
        e.Handled = true;
    }

    private async Task WriteClipboardTextAsync(string text)
    {
        if (ClipboardTextSetter is { } customSetter)
        {
            await customSetter(text);
            return;
        }

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
            {
                await clipboard.SetTextAsync(text);
            }
        }
        catch
        {
            // Headless or restricted desktop environments may not provide a system clipboard.
        }
    }

    private async Task<bool> PresentDiagnosticBundleDialogAsync(DiagnosticBundleExportDialogViewModel dialogVm)
    {
        _isModalDialogOpen = true;
        ModalDialogStateChanged?.Invoke(this, true);
        try
        {
            if (DiagnosticBundleDialogPresenter is { } presenter)
            {
                return await presenter(dialogVm);
            }

            var dialog = new FAContentDialog
            {
                Title = dialogVm.DialogTitle,
                Content = new DiagnosticBundleExportDialogView
                {
                    DataContext = dialogVm
                },
                PrimaryButtonText = "Export Bundle…",
                CloseButtonText = "Cancel",
                DefaultButton = FAContentDialogButton.Primary
            };

            var topLevel = TopLevel.GetTopLevel(this);
            var result = topLevel is not null
                ? await dialog.ShowAsync(topLevel)
                : await dialog.ShowAsync();

            return result == FAContentDialogResult.Primary;
        }
        finally
        {
            _isModalDialogOpen = false;
            ModalDialogStateChanged?.Invoke(this, false);
        }
    }

    private async Task<string?> PickSaveBundlePathAsync(string suggestedFileName)
    {
        if (SaveBundleFilePathPicker is { } customPicker)
        {
            return await customPicker(suggestedFileName);
        }

        var storageProvider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storageProvider is null || !storageProvider.CanSave)
        {
            return null;
        }

        var file = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Diagnostic Bundle",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = "zip",
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                new FilePickerFileType("ZIP Archive")
                {
                    Patterns = ["*.zip"]
                }
            ]
        });

        return file?.TryGetLocalPath();
    }
}
