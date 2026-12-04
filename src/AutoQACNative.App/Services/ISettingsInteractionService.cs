using AutoQACNative.App.ViewModels;
using AutoQACNative.App.ViewModels.Pages;

namespace AutoQACNative.App.Services;

/// <summary>
/// Parameters describing a folder-picker request initiated from Settings.
/// </summary>
public sealed record SettingsFolderPickerRequest(
    string Title,
    string? SuggestedStartDirectory = null);

/// <summary>
/// Parameters describing an open-file picker request initiated from Settings (for example,
/// Plugins.txt or LOOT userlist.yaml overrides).
/// </summary>
public sealed record SettingsOpenFilePickerRequest(
    string Title,
    string FileTypeFilterName,
    IReadOnlyList<string> FileTypePatterns,
    string? SuggestedStartDirectory = null);

/// <summary>
/// Parameters describing a save-file picker request initiated from Settings (for example,
/// Export Diagnostic Bundle .zip).
/// </summary>
public sealed record SettingsSaveFilePickerRequest(
    string Title,
    string SuggestedFileName,
    string DefaultExtension,
    string FileTypeFilterName,
    IReadOnlyList<string> FileTypePatterns);

/// <summary>
/// UI interaction port isolating Avalonia folder/file pickers, the embedded LICENSE /
/// THIRD-PARTY-NOTICES.txt viewer dialog, clipboard copy, and the Diagnostic Bundle export
/// confirmation dialog from <see cref="SettingsViewModel"/>.
/// </summary>
public interface ISettingsInteractionService
{
    Task<string?> PickFolderAsync(
        SettingsFolderPickerRequest request,
        CancellationToken cancellationToken = default);

    Task<string?> PickOpenFileAsync(
        SettingsOpenFilePickerRequest request,
        CancellationToken cancellationToken = default);

    Task<string?> PickSaveFileAsync(
        SettingsSaveFilePickerRequest request,
        CancellationToken cancellationToken = default);

    Task<bool> CopyTextAsync(
        string text,
        CancellationToken cancellationToken = default);

    Task<bool> ConfirmDiagnosticBundleExportAsync(
        DiagnosticBundleExportDialogViewModel dialogViewModel,
        CancellationToken cancellationToken = default);

    Task ShowLicenseDocumentAsync(
        SettingsLicenseViewerDialogViewModel dialogViewModel,
        CancellationToken cancellationToken = default);
}
