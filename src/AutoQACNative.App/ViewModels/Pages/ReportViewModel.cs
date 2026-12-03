using AutoQACNative.App.Execution;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// View host ViewModel for the Cleaning Report view (ready for Slice 15).
/// </summary>
public sealed partial class ReportViewModel : PageViewModelBase
{
    private bool _isUpdatingReportState;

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
    private CleaningRunReport? _latestRunReport;

    [ObservableProperty]
    private string _latestRunSummary = string.Empty;

    [ObservableProperty]
    private int _recentReportCount;

    public void SetLatestReport(PersistedCleaningReport? report)
    {
        SetCompletedRun(report?.Report, report);
    }

    public void SetCompletedRun(
        CleaningRunReport? report,
        PersistedCleaningReport? persistedReport = null,
        int? recentReportCount = null)
    {
        _isUpdatingReportState = true;
        try
        {
            LatestReport = persistedReport;
            LatestRunReport = report ?? persistedReport?.Report;

            if (recentReportCount is { } count)
            {
                RecentReportCount = Math.Max(0, count);
            }
        }
        finally
        {
            _isUpdatingReportState = false;
        }

        SyncDerivedReportState();
    }

    partial void OnLatestReportChanged(PersistedCleaningReport? value)
    {
        if (_isUpdatingReportState)
        {
            return;
        }

        _isUpdatingReportState = true;
        try
        {
            LatestRunReport = value?.Report;
        }
        finally
        {
            _isUpdatingReportState = false;
        }

        SyncDerivedReportState();
    }

    partial void OnLatestRunReportChanged(CleaningRunReport? value)
    {
        if (_isUpdatingReportState)
        {
            return;
        }

        SyncDerivedReportState();
    }

    protected override void OnEmptyStateAction()
    {
        RequestNavigation(NavigationSection.Clean);
    }

    private void SyncDerivedReportState()
    {
        var activeRunReport = LatestRunReport ?? LatestReport?.Report;
        HasContent = LatestReport is not null || activeRunReport is not null;
        LatestRunSummary = activeRunReport is not null
            ? CleaningRunFormatting.FormatRunOutcomeUiaSummary(
                activeRunReport,
                string.IsNullOrWhiteSpace(ActiveGameDisplayName) ? null : ActiveGameDisplayName)
            : string.Empty;
    }
}
