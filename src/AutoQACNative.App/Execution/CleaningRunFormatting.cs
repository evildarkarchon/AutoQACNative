using System.Globalization;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.App.Execution;

/// <summary>
/// Pure, deterministic formatting helpers for live Quick Auto Clean (QAC) progress labels,
/// batch progress counters, window title suffixes, and canonical Polite UIA outcome summaries.
/// All strings strictly follow <c>GLOSSARY.md</c> domain terminology.
/// </summary>
public static class CleaningRunFormatting
{
    public const int MaxConvergencePasses = 3;

    public static string FormatPassLabel(int? passNumber)
    {
        if (passNumber is not { } pass)
        {
            return string.Empty;
        }

        var clampedPass = Math.Clamp(pass, 1, MaxConvergencePasses);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Pass {clampedPass}/{MaxConvergencePasses}");
    }

    public static string FormatPhaseLabel(CleaningProgressEvent progressEvent)
    {
        ArgumentNullException.ThrowIfNull(progressEvent);

        var passNumber = progressEvent is PluginPhaseProgressEvent phaseEvent
            ? phaseEvent.PassNumber
            : null;

        return FormatPhaseLabel(progressEvent.Phase, passNumber, progressEvent.IsNonCancellable);
    }

    public static string FormatPhaseLabel(
        CleaningPhase phase,
        int? passNumber = null,
        bool isNonCancellable = false)
    {
        var label = phase switch
        {
            CleaningPhase.PreFlight => "Pre-flight",
            CleaningPhase.ScanningFrame => passNumber is { } scanPass && scanPass > 1
                ? $"{FormatPassLabel(scanPass)} — Scanning frame"
                : "Scanning frame",
            CleaningPhase.LoadingMasters => "Loading Masters",
            CleaningPhase.AnalyzingPass => passNumber is { } analyzePass
                ? $"{FormatPassLabel(analyzePass)} — Analyzing records"
                : "Analyzing records",
            CleaningPhase.Patching => passNumber is { } patchPass
                ? $"{FormatPassLabel(patchPass)} — Patching"
                : "Patching",
            CleaningPhase.BackingUp => "Backing up",
            CleaningPhase.Committing => isNonCancellable
                ? "Committing… (non-cancellable)"
                : "Committing…",
            CleaningPhase.Completed => "Completed",
            _ => phase.ToString()
        };

        if (isNonCancellable && phase != CleaningPhase.Committing)
        {
            return $"{label} (non-cancellable)";
        }

        return label;
    }

    public static int ClampPluginCounter(int current, int total)
    {
        var safeTotal = Math.Max(0, total);
        return safeTotal == 0 ? 0 : Math.Clamp(current, 0, safeTotal);
    }

    public static string FormatBatchCounter(int current, int total)
    {
        var safeTotal = Math.Max(0, total);
        var safeCurrent = ClampPluginCounter(current, safeTotal);
        return string.Create(CultureInfo.InvariantCulture, $"{safeCurrent} / {safeTotal}");
    }

    public static double ClampProgressFraction(double fraction)
    {
        if (double.IsNaN(fraction) || double.IsNegativeInfinity(fraction))
        {
            return 0.0;
        }

        return Math.Clamp(fraction, 0.0, 1.0);
    }

    public static string FormatProgressPercentage(double fraction)
    {
        var clamped = ClampProgressFraction(fraction);
        var percent = (int)Math.Round(clamped * 100.0, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"{percent}%");
    }

    public static string FormatLiveModeLabel(CleaningMode mode)
        => mode == CleaningMode.DryRun ? "Dry Run" : "Cleaning";

    public static string FormatWindowTitleLiveSuffix(CleaningMode mode, int current, int total)
    {
        var safeTotal = Math.Max(0, total);
        var safeCurrent = ClampPluginCounter(current, safeTotal);
        var modeLabel = FormatLiveModeLabel(mode);
        return string.Create(CultureInfo.InvariantCulture, $"[{modeLabel} {safeCurrent}/{safeTotal}]");
    }

    public static string FormatModeLabel(CleaningMode mode) => mode switch
    {
        CleaningMode.DryRun => "Dry Run",
        CleaningMode.LiveClean => "Quick Auto Clean",
        _ => "Quick Auto Clean"
    };

    public static string FormatStatusLabel(CleaningStatus status) => status switch
    {
        CleaningStatus.Cleaned => "Cleaned",
        CleaningStatus.WouldClean => "Would Clean",
        CleaningStatus.AlreadyClean => "Already Clean",
        CleaningStatus.Skipped => "Skipped",
        CleaningStatus.Failed => "Failed",
        CleaningStatus.Cancelled => "Cancelled",
        CleaningStatus.NotRun => "Not Run",
        _ => status.ToString()
    };

    public static int CountTotalWarnings(CleaningRunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var total = report.RunWarnings.Count;
        foreach (var result in report.Results)
        {
            total += result.Warnings.Count;
        }

        return total;
    }

    /// <summary>
    /// Formats the single canonical <c>Polite</c> UIA outcome summary string for a completed,
    /// partially cancelled, or fatally halted <see cref="CleaningRunReport"/>.
    /// </summary>
    public static string FormatRunOutcomeUiaSummary(
        CleaningRunReport report,
        string? targetGameDisplayName = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        var modeLabel = FormatModeLabel(report.Mode);
        var gameScope = string.IsNullOrWhiteSpace(targetGameDisplayName)
            ? string.Empty
            : $" for {targetGameDisplayName.Trim()}";

        var segments = BuildOutcomeSegments(report);

        if (!report.WasCancelled && !string.IsNullOrWhiteSpace(report.FatalError))
        {
            var errorText = report.FatalError.Trim().TrimEnd('.');
            return segments.Count > 0
                ? $"{modeLabel} failed{gameScope}: {errorText} ({string.Join(", ", segments)})."
                : $"{modeLabel} failed{gameScope}: {errorText}.";
        }

        var outcomeVerb = report.WasCancelled ? "cancelled" : "complete";
        if (report.Results.Count == 0)
        {
            segments.Insert(0, "0 Plugins processed");
        }

        var summaryBody = segments.Count > 0
            ? string.Join(", ", segments)
            : "0 Plugins processed";

        return $"{modeLabel} {outcomeVerb}{gameScope}: {summaryBody}.";
    }

    private static List<string> BuildOutcomeSegments(CleaningRunReport report)
    {
        var segments = new List<string>(8);

        AppendStatusCount(segments, report.CleanedCount, CleaningStatus.Cleaned);
        AppendStatusCount(segments, report.WouldCleanCount, CleaningStatus.WouldClean);
        AppendStatusCount(segments, report.AlreadyCleanCount, CleaningStatus.AlreadyClean);
        AppendStatusCount(segments, report.SkippedCount, CleaningStatus.Skipped);
        AppendStatusCount(segments, report.FailedCount, CleaningStatus.Failed);
        AppendStatusCount(segments, report.CancelledCount, CleaningStatus.Cancelled);
        AppendStatusCount(segments, report.NotRunCount, CleaningStatus.NotRun);

        var totalWarnings = CountTotalWarnings(report);
        if (totalWarnings > 0)
        {
            segments.Add(totalWarnings == 1
                ? "1 warning"
                : string.Create(CultureInfo.InvariantCulture, $"{totalWarnings} warnings"));
        }

        return segments;
    }

    private static void AppendStatusCount(List<string> segments, int count, CleaningStatus status)
    {
        if (count > 0)
        {
            segments.Add(string.Create(CultureInfo.InvariantCulture, $"{count} {FormatStatusLabel(status)}"));
        }
    }
}
