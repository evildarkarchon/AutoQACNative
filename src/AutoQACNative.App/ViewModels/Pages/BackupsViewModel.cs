using CommunityToolkit.Mvvm.ComponentModel;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// View host ViewModel for the Backups management and restore view (ready for Slice 16).
/// </summary>
public sealed partial class BackupsViewModel : PageViewModelBase
{
    public BackupsViewModel()
        : base(
            NavigationSection.Backups,
            title: "Backups",
            emptyStateTitle: "No Backups Yet",
            emptyStateDescription: "Pre-clean Plugin Backups will appear here after an in-place Quick Auto Clean run with Backups enabled.",
            emptyStateActionLabel: "Go to Clean")
    {
    }

    [ObservableProperty]
    private string? _backupDirectoryPath;

    [ObservableProperty]
    private int _runCount;

    [ObservableProperty]
    private long _totalDiskUsageBytes;

    partial void OnRunCountChanged(int value)
    {
        HasContent = value > 0;
    }

    protected override void OnEmptyStateAction()
    {
        RequestNavigation(NavigationSection.Clean);
    }
}
