using System.ComponentModel;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.App.Views.Pages;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;

namespace AutoQACNative.App.Services;

/// <summary>
/// Avalonia <see cref="TopLevel"/>-backed implementation of <see cref="IBackupsInteractionService"/>
/// presenting FluentAvalonia <see cref="FAContentDialog"/> confirmations for Clear All, per-run
/// Delete, and Backup restore (with integrity checks, batched warnings, and optional Master-dependent
/// advisory checkbox).
/// </summary>
public sealed class AvaloniaBackupsInteractionService : IBackupsInteractionService
{
    private readonly Func<TopLevel?> _topLevelProvider;
    private readonly Action<bool>? _modalDialogStateChanged;

    public AvaloniaBackupsInteractionService(
        Func<TopLevel?> topLevelProvider,
        Action<bool>? modalDialogStateChanged = null)
    {
        _topLevelProvider = topLevelProvider ?? throw new ArgumentNullException(nameof(topLevelProvider));
        _modalDialogStateChanged = modalDialogStateChanged;
    }

    public AvaloniaBackupsInteractionService(
        Visual owner,
        Action<bool>? modalDialogStateChanged = null)
        : this(
            () => TopLevel.GetTopLevel(owner ?? throw new ArgumentNullException(nameof(owner))),
            modalDialogStateChanged)
    {
    }

    /// <summary>
    /// Optional test/host override for destructive confirmation dialogs (Delete Run / Clear All).
    /// </summary>
    public Func<BackupsConfirmationRequest, CancellationToken, Task<bool>>? ConfirmationDialogPresenter { get; set; }

    /// <summary>
    /// Optional test/host override for Backup restore pre-flight confirmation dialogs.
    /// </summary>
    public Func<BackupRestoreDialogRequest, CancellationToken, Task<BackupRestoreDialogResult?>>? BackupRestoreDialogPresenter { get; set; }

    public async Task<bool> ConfirmAsync(
        BackupsConfirmationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        _modalDialogStateChanged?.Invoke(true);
        try
        {
            if (ConfirmationDialogPresenter is { } presenter)
            {
                return await presenter(request, cancellationToken);
            }

            var dialog = BuildConfirmationDialog(request);
            var topLevel = _topLevelProvider();
            var result = topLevel is not null
                ? await dialog.ShowAsync(topLevel)
                : await dialog.ShowAsync();

            return result == FAContentDialogResult.Primary;
        }
        finally
        {
            _modalDialogStateChanged?.Invoke(false);
        }
    }

    public async Task<BackupRestoreDialogResult?> ConfirmBackupRestoreAsync(
        BackupRestoreDialogRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        _modalDialogStateChanged?.Invoke(true);
        try
        {
            if (BackupRestoreDialogPresenter is { } presenter)
            {
                return await presenter(request, cancellationToken);
            }

            var dialog = BuildBackupRestoreDialog(request, out var dialogViewModel);
            PropertyChangedEventHandler syncHandler = (_, _) => ApplyDialogPresentation(dialog, dialogViewModel);
            dialogViewModel.PropertyChanged += syncHandler;
            try
            {
                var topLevel = _topLevelProvider();
                var result = topLevel is not null
                    ? await dialog.ShowAsync(topLevel)
                    : await dialog.ShowAsync();

                if (!dialogViewModel.CanRestoreAny || result != FAContentDialogResult.Primary)
                {
                    return null;
                }

                return dialogViewModel.BuildConfirmedResult();
            }
            finally
            {
                dialogViewModel.PropertyChanged -= syncHandler;
            }
        }
        finally
        {
            _modalDialogStateChanged?.Invoke(false);
        }
    }

    public static FAContentDialog BuildConfirmationDialog(BackupsConfirmationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new FAContentDialog
        {
            Title = request.Title,
            Content = new TextBlock
            {
                Text = request.Message,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 440
            },
            PrimaryButtonText = request.ConfirmButtonText,
            CloseButtonText = request.CancelButtonText,
            DefaultButton = request.IsDestructive
                ? FAContentDialogButton.Close
                : FAContentDialogButton.Primary
        };
    }

    public static FAContentDialog BuildBackupRestoreDialog(
        BackupRestoreDialogRequest request,
        out BackupRestoreDialogViewModel dialogViewModel)
    {
        ArgumentNullException.ThrowIfNull(request);

        dialogViewModel = new BackupRestoreDialogViewModel(request);
        var dialogView = new BackupRestoreDialogView
        {
            DataContext = dialogViewModel
        };

        var dialog = new FAContentDialog
        {
            Content = dialogView
        };

        ApplyDialogPresentation(dialog, dialogViewModel);
        return dialog;
    }

    public static void ApplyDialogPresentation(
        FAContentDialog dialog,
        BackupRestoreDialogViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        ArgumentNullException.ThrowIfNull(viewModel);

        dialog.Title = viewModel.DialogTitle;

        if (!viewModel.CanRestoreAny)
        {
            dialog.PrimaryButtonText = string.Empty;
            dialog.IsPrimaryButtonEnabled = false;
            dialog.CloseButtonText = "OK";
            dialog.DefaultButton = FAContentDialogButton.Close;
            return;
        }

        dialog.PrimaryButtonText = viewModel.PrimaryButtonText;
        dialog.IsPrimaryButtonEnabled = true;
        dialog.CloseButtonText = "Cancel";
        dialog.DefaultButton = viewModel.RequiresWarningConfirmation
            ? FAContentDialogButton.Close
            : FAContentDialogButton.Primary;
    }
}
