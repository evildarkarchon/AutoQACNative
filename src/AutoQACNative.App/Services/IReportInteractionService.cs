using AutoQACNative.Core.Abstractions;

namespace AutoQACNative.App.Services;

/// <summary>
/// Parameters describing a save-file picker request initiated from the Report view.
/// </summary>
public sealed record ReportSaveFileRequest(
    string Title,
    string SuggestedFileName,
    string DefaultExtension,
    string FileTypeFilterName,
    IReadOnlyList<string> FileTypePatterns);

/// <summary>
/// Parameters describing a confirmation dialog initiated from the Report view (for example, Clear History).
/// </summary>
public sealed record ReportConfirmationRequest(
    string Title,
    string Message,
    string ConfirmButtonText = "Confirm",
    string CancelButtonText = "Cancel",
    bool IsDestructive = false);

/// <summary>
/// UI interaction port isolating clipboard copy, save-file dialogs, and confirmation dialogs
/// from <see cref="ViewModels.Pages.ReportViewModel"/> so Report workflows remain deterministic and unit-testable.
/// </summary>
public interface IReportInteractionService
{
    Task<bool> CopyTextAsync(string text, CancellationToken cancellationToken = default);

    Task<string?> PickSaveFilePathAsync(ReportSaveFileRequest request, CancellationToken cancellationToken = default);

    Task<bool> ConfirmAsync(ReportConfirmationRequest request, CancellationToken cancellationToken = default);

    Task<BackupRestoreConfirmationOptions?> ConfirmBackupRestoreAsync(
        BackupRestorePlan plan,
        CancellationToken cancellationToken = default);
}
