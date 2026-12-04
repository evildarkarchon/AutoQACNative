using AutoQACNative.Core.Abstractions;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Presentation ViewModel for a corrupt or unindexed Backup run folder warning.
/// </summary>
public sealed class BackupWarningItemViewModel
{
    public BackupWarningItemViewModel(BackupRunWarning warning)
    {
        ArgumentNullException.ThrowIfNull(warning);

        RunDirectoryPath = warning.RunDirectoryPath;
        FolderName = warning.FolderName;
        Reason = warning.Reason;
        DisplayMessage = $"{warning.FolderName}: {warning.Reason}";
    }

    public string RunDirectoryPath { get; }

    public string FolderName { get; }

    public string Reason { get; }

    public string DisplayMessage { get; }
}
