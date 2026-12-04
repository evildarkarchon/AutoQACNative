using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels.Pages;
using Avalonia;
using Avalonia.Controls;

namespace AutoQACNative.App.Views.Pages;

public partial class BackupsView : UserControl
{
    private readonly AvaloniaBackupsInteractionService _defaultInteractionService;
    private BackupsViewModel? _attachedViewModel;

    public BackupsView()
    {
        InitializeComponent();

        _defaultInteractionService = new AvaloniaBackupsInteractionService(
            owner: this,
            modalDialogStateChanged: OnInteractionModalDialogStateChanged);
    }

    /// <summary>
    /// Exposes the default <see cref="AvaloniaBackupsInteractionService"/> attached to this view
    /// so host windows or headless tests can inspect or customize its confirmation dialog hooks.
    /// </summary>
    public AvaloniaBackupsInteractionService DefaultInteractionService => _defaultInteractionService;

    /// <summary>
    /// Raised with <see langword="true"/> before opening a modal dialog (Clear All, Delete Run, or
    /// Backup Restore confirmation) and <see langword="false"/> once dismissed, allowing host windows
    /// to suppress global shortcuts and guard modal focus.
    /// </summary>
    public event EventHandler<bool>? ModalDialogStateChanged;

    public bool FocusPrimaryControl() => BackupsRefreshButton?.Focus() == true;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        AttachViewModel(DataContext as BackupsViewModel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AttachViewModel(DataContext as BackupsViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        AttachViewModel(null);
    }

    private void AttachViewModel(BackupsViewModel? next)
    {
        if (ReferenceEquals(_attachedViewModel, next))
        {
            if (_attachedViewModel is not null && _attachedViewModel.InteractionService is null)
            {
                _attachedViewModel.InteractionService = _defaultInteractionService;
            }

            return;
        }

        if (_attachedViewModel is not null
            && ReferenceEquals(_attachedViewModel.InteractionService, _defaultInteractionService))
        {
            _attachedViewModel.InteractionService = null;
        }

        _attachedViewModel = next;

        if (_attachedViewModel is not null)
        {
            _attachedViewModel.InteractionService ??= _defaultInteractionService;
        }
    }

    private void OnInteractionModalDialogStateChanged(bool isOpen)
    {
        ModalDialogStateChanged?.Invoke(this, isOpen);
    }
}
