using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.App.Services;

/// <summary>
/// Parameters describing a confirmation dialog initiated from the Backups view
/// (for example, deleting a single Backup run or clearing all Backups).
/// </summary>
public sealed record BackupsConfirmationRequest(
    string Title,
    string Message,
    string ConfirmButtonText = "Confirm",
    string CancelButtonText = "Cancel",
    bool IsDestructive = false);

/// <summary>
/// Parameters describing a Backup restore pre-flight confirmation dialog initiated
/// from the Backups view for either a single Plugin or a whole run.
/// </summary>
public sealed record BackupRestoreDialogRequest(
    BackupRestorePlan PrimaryPlan,
    bool IsSinglePluginRestore,
    BackupRestorePlan? ExpandedDependentsPlan = null)
{
    public bool HasMasterDependentAdvisories
        => IsSinglePluginRestore && PrimaryPlan.MasterDependentAdvisories.Count > 0;

    public IReadOnlyList<PluginKey> DependentPlugins
        => PrimaryPlan.MasterDependentAdvisories
            .SelectMany(static advisory => advisory.DependentPlugins)
            .Distinct()
            .ToArray();
}

/// <summary>
/// Confirmed user decision returned by <see cref="IBackupsInteractionService.ConfirmBackupRestoreAsync"/>.
/// </summary>
public sealed record BackupRestoreDialogResult(
    BackupRestoreConfirmationOptions ConfirmationOptions,
    bool IncludeMasterDependents = false,
    IReadOnlyList<PluginKey>? SelectedPlugins = null);

/// <summary>
/// UI interaction port isolating Backup restore, delete, and clear-all confirmation dialogs
/// from <see cref="ViewModels.Pages.BackupsViewModel"/> so Backups workflows remain deterministic
/// and unit-testable.
/// </summary>
public interface IBackupsInteractionService
{
    Task<bool> ConfirmAsync(
        BackupsConfirmationRequest request,
        CancellationToken cancellationToken = default);

    Task<BackupRestoreDialogResult?> ConfirmBackupRestoreAsync(
        BackupRestoreDialogRequest request,
        CancellationToken cancellationToken = default);
}
