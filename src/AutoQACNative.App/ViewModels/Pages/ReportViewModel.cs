using AutoQACNative.Core.Abstractions;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// View host ViewModel for the Cleaning Report view (ready for Slice 15).
/// </summary>
public sealed partial class ReportViewModel : PageViewModelBase
{
    public ReportViewModel()
        : base(
            NavigationSection.Report,
            title: "Cleaning Report",
            emptyStateTitle: "No Cleaning Report Yet",
            emptyStateDescription: "Run a Dry Run or Quick Auto Clean session to inspect authoritative ITM, UDR, and deleted navmesh findings.",
            emptyStateActionLabel: "Go to Clean")
    {
    }

    [ObservableProperty]
    private PersistedCleaningReport? _latestReport;

    [ObservableProperty]
    private int _recentReportCount;

    partial void OnLatestReportChanged(PersistedCleaningReport? value)
    {
        HasContent = value is not null;
    }

    protected override void OnEmptyStateAction()
    {
        RequestNavigation(NavigationSection.Clean);
    }
}
