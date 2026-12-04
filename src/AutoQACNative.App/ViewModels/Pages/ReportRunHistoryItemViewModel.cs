using System.Globalization;
using AutoQACNative.App.Execution;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Presentation ViewModel for a single entry in the Report view's Recent Runs selector.
/// </summary>
public sealed class ReportRunHistoryItemViewModel
{
    public ReportRunHistoryItemViewModel(
        CleaningRunReport report,
        PersistedCleaningReport? persistedReport = null)
    {
        Report = report ?? throw new ArgumentNullException(nameof(report));
        PersistedReport = persistedReport;
        RunId = report.RunId;
        TargetGame = report.TargetGame;
        Mode = report.Mode;
        CompletedAtUtc = report.CompletedAtUtc;
        IsPersisted = persistedReport is not null;
        RunStatus = ResolveAggregateRunStatus(report);
        ModeLabel = report.Mode == CleaningMode.DryRun ? "Dry Run" : "Live Clean";
        TimestampDisplay = report.CompletedAtUtc
            .ToLocalTime()
            .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        SummaryText = BuildCompactSummary(report);
        DisplayLabel = $"{TimestampDisplay} · {ModeLabel} · {SummaryText}";
        AutomationName = $"{ModeLabel} on {TimestampDisplay}, {SummaryText}";
    }

    public Guid RunId { get; }

    public TargetGame TargetGame { get; }

    public CleaningMode Mode { get; }

    public DateTimeOffset CompletedAtUtc { get; }

    public CleaningStatus RunStatus { get; }

    public string RunStatusLabel => CleaningRunFormatting.FormatStatusLabel(RunStatus);

    public PersistedCleaningReport? PersistedReport { get; }

    public CleaningRunReport Report { get; }

    public bool IsPersisted { get; }

    public string ModeLabel { get; }

    public string TimestampDisplay { get; }

    public string SummaryText { get; }

    public string DisplayLabel { get; }

    public string AutomationName { get; }

    public override string ToString() => DisplayLabel;

    public static CleaningStatus ResolveAggregateRunStatus(CleaningRunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (!string.IsNullOrWhiteSpace(report.FatalError) || report.FailedCount > 0)
        {
            return CleaningStatus.Failed;
        }

        if (report.WasCancelled || report.CancelledCount > 0)
        {
            return CleaningStatus.Cancelled;
        }

        if (report.Mode == CleaningMode.DryRun)
        {
            if (report.WouldCleanCount > 0)
            {
                return CleaningStatus.WouldClean;
            }

            if (report.AlreadyCleanCount > 0)
            {
                return CleaningStatus.AlreadyClean;
            }

            if (report.SkippedCount > 0)
            {
                return CleaningStatus.Skipped;
            }

            return CleaningStatus.NotRun;
        }

        if (report.CleanedCount > 0)
        {
            return CleaningStatus.Cleaned;
        }

        if (report.AlreadyCleanCount > 0)
        {
            return CleaningStatus.AlreadyClean;
        }

        if (report.SkippedCount > 0)
        {
            return CleaningStatus.Skipped;
        }

        return CleaningStatus.NotRun;
    }

    private static string BuildCompactSummary(CleaningRunReport report)
    {
        var parts = new List<string>(4);

        if (report.Mode == CleaningMode.DryRun)
        {
            if (report.WouldCleanCount > 0)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{report.WouldCleanCount} Would Clean"));
            }
        }
        else if (report.CleanedCount > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{report.CleanedCount} Cleaned"));
        }

        if (report.TotalItms > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{report.TotalItms} ITM"));
        }

        if (report.TotalUdrs > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{report.TotalUdrs} UDR"));
        }

        if (report.TotalDeletedNavmeshes > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{report.TotalDeletedNavmeshes} NAVM"));
        }

        if (report.FailedCount > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{report.FailedCount} Failed"));
        }
        else if (report.WasCancelled)
        {
            parts.Add("Cancelled");
        }

        if (parts.Count == 0)
        {
            if (report.AlreadyCleanCount > 0)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{report.AlreadyCleanCount} Already Clean"));
            }
            else if (report.SkippedCount > 0)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{report.SkippedCount} Skipped"));
            }
            else
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{report.Results.Count} Plugins"));
            }
        }

        return string.Join(", ", parts);
    }
}
