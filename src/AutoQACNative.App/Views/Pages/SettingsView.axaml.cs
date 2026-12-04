using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels.Pages;
using Avalonia;
using Avalonia.Controls;

namespace AutoQACNative.App.Views.Pages;

public partial class SettingsView : UserControl
{
    private readonly AvaloniaSettingsInteractionService _defaultInteractionService;
    private SettingsViewModel? _attachedViewModel;

    public SettingsView()
    {
        InitializeComponent();

        _defaultInteractionService = new AvaloniaSettingsInteractionService(
            owner: this,
            modalDialogStateChanged: OnInteractionModalDialogStateChanged);
    }

    /// <summary>
    /// Exposes the default <see cref="AvaloniaSettingsInteractionService"/> attached to this view
    /// so host windows or headless tests can inspect or customize its picker/dialog hooks.
    /// </summary>
    public AvaloniaSettingsInteractionService DefaultInteractionService => _defaultInteractionService;

    /// <summary>
    /// Raised with <see langword="true"/> before opening a modal dialog (for example, Export
    /// Diagnostic Bundle or the LICENSE / THIRD-PARTY-NOTICES.txt viewer) and <see langword="false"/>
    /// once dismissed, allowing host windows to guard modal focus and suppress global shortcuts.
    /// </summary>
    public event EventHandler<bool>? ModalDialogStateChanged;

    public bool FocusPrimaryControl() => ThemeModeComboBox?.Focus() == true;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        AttachViewModel(DataContext as SettingsViewModel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AttachViewModel(DataContext as SettingsViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        AttachViewModel(null);
    }

    private void AttachViewModel(SettingsViewModel? next)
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
