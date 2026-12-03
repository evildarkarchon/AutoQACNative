using CommunityToolkit.Mvvm.ComponentModel;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// View host ViewModel for the Skip List rules and overrides view (ready for Slice 16).
/// </summary>
public sealed partial class SkipListViewModel : PageViewModelBase
{
    public SkipListViewModel()
        : base(
            NavigationSection.SkipList,
            title: "Skip List",
            emptyStateTitle: "No Custom Skip List Rules",
            emptyStateDescription: "Hard-Blocked Masters and bundled rules are always protected. Add custom exact or wildcard rules here when needed.",
            emptyStateActionLabel: "Refresh Skip List")
    {
    }

    [ObservableProperty]
    private bool _isSkipListCorrupt;

    [ObservableProperty]
    private string? _corruptReason;

    [ObservableProperty]
    private int _hardBlockedMasterCount;

    [ObservableProperty]
    private int _bundledRuleCount;

    [ObservableProperty]
    private int _userRuleCount;

    partial void OnBundledRuleCountChanged(int value) => UpdateHasContent();

    partial void OnUserRuleCountChanged(int value) => UpdateHasContent();

    partial void OnHardBlockedMasterCountChanged(int value) => UpdateHasContent();

    private void UpdateHasContent()
    {
        HasContent = HardBlockedMasterCount > 0 || BundledRuleCount > 0 || UserRuleCount > 0;
    }

    protected override void OnEmptyStateAction()
    {
        RefreshCommand.Execute(null);
    }
}
