using AutoQACNative.App.ViewModels;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.App.Views.Pages;
using AutoQACNative.App.Views.Shell;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using FluentAvalonia.UI.Controls;

namespace AutoQACNative.App.Services;

/// <summary>
/// Avalonia <see cref="TopLevel"/>-backed implementation of <see cref="ISettingsInteractionService"/>
/// providing folder/file pickers, embedded LICENSE / THIRD-PARTY-NOTICES.txt dialog viewing,
/// clipboard copy, and the Diagnostic Bundle export confirmation dialog.
/// </summary>
public sealed class AvaloniaSettingsInteractionService : ISettingsInteractionService
{
    private readonly Func<TopLevel?> _topLevelProvider;
    private readonly Action<bool>? _modalDialogStateChanged;

    public AvaloniaSettingsInteractionService(
        Func<TopLevel?> topLevelProvider,
        Action<bool>? modalDialogStateChanged = null)
    {
        _topLevelProvider = topLevelProvider ?? throw new ArgumentNullException(nameof(topLevelProvider));
        _modalDialogStateChanged = modalDialogStateChanged;
    }

    public AvaloniaSettingsInteractionService(
        Visual owner,
        Action<bool>? modalDialogStateChanged = null)
        : this(
            () => TopLevel.GetTopLevel(owner ?? throw new ArgumentNullException(nameof(owner))),
            modalDialogStateChanged)
    {
    }

    /// <summary>
    /// Optional test/host override for folder picking. Defaults to <see cref="IStorageProvider.OpenFolderPickerAsync"/>.
    /// </summary>
    public Func<SettingsFolderPickerRequest, CancellationToken, Task<string?>>? FolderPicker { get; set; }

    /// <summary>
    /// Optional test/host override for open-file picking. Defaults to <see cref="IStorageProvider.OpenFilePickerAsync"/>.
    /// </summary>
    public Func<SettingsOpenFilePickerRequest, CancellationToken, Task<string?>>? OpenFilePicker { get; set; }

    /// <summary>
    /// Optional test/host override for save-file picking. Defaults to <see cref="IStorageProvider.SaveFilePickerAsync"/>.
    /// </summary>
    public Func<SettingsSaveFilePickerRequest, CancellationToken, Task<string?>>? SaveFilePicker { get; set; }

    /// <summary>
    /// Optional test/host override for clipboard writes. Defaults to <see cref="TopLevel.Clipboard"/>.
    /// </summary>
    public Func<string, CancellationToken, Task<bool>>? ClipboardTextSetter { get; set; }

    /// <summary>
    /// Optional test/host override for the Diagnostic Bundle confirmation dialog.
    /// Defaults to a FluentAvalonia <see cref="FAContentDialog"/> hosting <see cref="DiagnosticBundleExportDialogView"/>.
    /// </summary>
    public Func<DiagnosticBundleExportDialogViewModel, CancellationToken, Task<bool>>? DiagnosticBundleDialogPresenter { get; set; }

    /// <summary>
    /// Optional test/host override for the embedded LICENSE / THIRD-PARTY-NOTICES.txt viewer dialog.
    /// Defaults to a FluentAvalonia <see cref="FAContentDialog"/> hosting <see cref="SettingsLicenseViewerDialogView"/>.
    /// </summary>
    public Func<SettingsLicenseViewerDialogViewModel, CancellationToken, Task>? LicenseDocumentDialogPresenter { get; set; }

    public async Task<string?> PickFolderAsync(
        SettingsFolderPickerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (FolderPicker is { } customPicker)
        {
            return await customPicker(request, cancellationToken);
        }

        var storageProvider = _topLevelProvider()?.StorageProvider;
        if (storageProvider is null || !storageProvider.CanPickFolder)
        {
            return null;
        }

        IStorageFolder? startFolder = null;
        if (!string.IsNullOrWhiteSpace(request.SuggestedStartDirectory))
        {
            try
            {
                startFolder = await storageProvider.TryGetFolderFromPathAsync(request.SuggestedStartDirectory);
            }
            catch
            {
                startFolder = null;
            }
        }

        var folders = await storageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = request.Title,
            AllowMultiple = false,
            SuggestedStartLocation = startFolder
        });

        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    public async Task<string?> PickOpenFileAsync(
        SettingsOpenFilePickerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (OpenFilePicker is { } customPicker)
        {
            return await customPicker(request, cancellationToken);
        }

        var storageProvider = _topLevelProvider()?.StorageProvider;
        if (storageProvider is null || !storageProvider.CanOpen)
        {
            return null;
        }

        IStorageFolder? startFolder = null;
        if (!string.IsNullOrWhiteSpace(request.SuggestedStartDirectory))
        {
            try
            {
                startFolder = await storageProvider.TryGetFolderFromPathAsync(request.SuggestedStartDirectory);
            }
            catch
            {
                startFolder = null;
            }
        }

        var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = request.Title,
            AllowMultiple = false,
            SuggestedStartLocation = startFolder,
            FileTypeFilter =
            [
                new FilePickerFileType(request.FileTypeFilterName)
                {
                    Patterns = request.FileTypePatterns
                }
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    public async Task<string?> PickSaveFileAsync(
        SettingsSaveFilePickerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (SaveFilePicker is { } customPicker)
        {
            return await customPicker(request, cancellationToken);
        }

        var storageProvider = _topLevelProvider()?.StorageProvider;
        if (storageProvider is null || !storageProvider.CanSave)
        {
            return null;
        }

        var defaultExt = string.IsNullOrWhiteSpace(request.DefaultExtension)
            ? null
            : request.DefaultExtension.Trim().TrimStart('.');

        var file = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = request.Title,
            SuggestedFileName = request.SuggestedFileName,
            DefaultExtension = defaultExt,
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                new FilePickerFileType(request.FileTypeFilterName)
                {
                    Patterns = request.FileTypePatterns
                }
            ]
        });

        return file?.TryGetLocalPath();
    }

    public async Task<bool> CopyTextAsync(string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (ClipboardTextSetter is { } customSetter)
        {
            return await customSetter(text, cancellationToken);
        }

        try
        {
            var clipboard = _topLevelProvider()?.Clipboard;
            if (clipboard is null)
            {
                return false;
            }

            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> ConfirmDiagnosticBundleExportAsync(
        DiagnosticBundleExportDialogViewModel dialogViewModel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dialogViewModel);
        cancellationToken.ThrowIfCancellationRequested();

        _modalDialogStateChanged?.Invoke(true);
        try
        {
            if (DiagnosticBundleDialogPresenter is { } presenter)
            {
                return await presenter(dialogViewModel, cancellationToken);
            }

            var dialog = BuildDiagnosticBundleDialog(dialogViewModel);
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

    public async Task ShowLicenseDocumentAsync(
        SettingsLicenseViewerDialogViewModel dialogViewModel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dialogViewModel);
        cancellationToken.ThrowIfCancellationRequested();

        _modalDialogStateChanged?.Invoke(true);
        try
        {
            if (LicenseDocumentDialogPresenter is { } presenter)
            {
                await presenter(dialogViewModel, cancellationToken);
                return;
            }

            var dialog = BuildLicenseViewerDialog(dialogViewModel);
            var topLevel = _topLevelProvider();
            if (topLevel is not null)
            {
                await dialog.ShowAsync(topLevel);
            }
            else
            {
                await dialog.ShowAsync();
            }
        }
        finally
        {
            _modalDialogStateChanged?.Invoke(false);
        }
    }

    public static FAContentDialog BuildDiagnosticBundleDialog(DiagnosticBundleExportDialogViewModel dialogViewModel)
    {
        ArgumentNullException.ThrowIfNull(dialogViewModel);
        return new FAContentDialog
        {
            Title = dialogViewModel.DialogTitle,
            Content = new DiagnosticBundleExportDialogView
            {
                DataContext = dialogViewModel
            },
            PrimaryButtonText = "Export Bundle…",
            CloseButtonText = "Cancel",
            DefaultButton = FAContentDialogButton.Primary
        };
    }

    public static FAContentDialog BuildLicenseViewerDialog(SettingsLicenseViewerDialogViewModel dialogViewModel)
    {
        ArgumentNullException.ThrowIfNull(dialogViewModel);
        return new FAContentDialog
        {
            Title = dialogViewModel.DocumentTitle,
            Content = new SettingsLicenseViewerDialogView
            {
                DataContext = dialogViewModel
            },
            CloseButtonText = "Close",
            DefaultButton = FAContentDialogButton.Close
        };
    }
}
