using AutoQACNative.App.Execution;
using AutoQACNative.Core.Domain;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Execution;

public sealed class CleaningRunFormattingTests
{
    private static readonly Guid SampleRunId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(CleaningPhase.PreFlight, null, false, "Pre-flight")]
    [InlineData(CleaningPhase.ScanningFrame, null, false, "Scanning frame")]
    [InlineData(CleaningPhase.ScanningFrame, 1, false, "Scanning frame")]
    [InlineData(CleaningPhase.ScanningFrame, 2, false, "Pass 2/3 — Scanning frame")]
    [InlineData(CleaningPhase.ScanningFrame, 3, false, "Pass 3/3 — Scanning frame")]
    [InlineData(CleaningPhase.LoadingMasters, null, false, "Loading Masters")]
    [InlineData(CleaningPhase.LoadingMasters, 1, false, "Loading Masters")]
    [InlineData(CleaningPhase.AnalyzingPass, null, false, "Analyzing records")]
    [InlineData(CleaningPhase.AnalyzingPass, 1, false, "Pass 1/3 — Analyzing records")]
    [InlineData(CleaningPhase.AnalyzingPass, 2, false, "Pass 2/3 — Analyzing records")]
    [InlineData(CleaningPhase.AnalyzingPass, 3, false, "Pass 3/3 — Analyzing records")]
    [InlineData(CleaningPhase.AnalyzingPass, 0, false, "Pass 1/3 — Analyzing records")]
    [InlineData(CleaningPhase.AnalyzingPass, 5, false, "Pass 3/3 — Analyzing records")]
    [InlineData(CleaningPhase.Patching, null, false, "Patching")]
    [InlineData(CleaningPhase.Patching, 1, false, "Pass 1/3 — Patching")]
    [InlineData(CleaningPhase.Patching, 2, false, "Pass 2/3 — Patching")]
    [InlineData(CleaningPhase.Patching, 3, false, "Pass 3/3 — Patching")]
    [InlineData(CleaningPhase.BackingUp, null, false, "Backing up")]
    [InlineData(CleaningPhase.Patching, null, true, "Patching (non-cancellable)")]
    [InlineData(CleaningPhase.Committing, null, false, "Committing…")]
    [InlineData(CleaningPhase.Committing, null, true, "Committing… (non-cancellable)")]
    [InlineData(CleaningPhase.Completed, null, false, "Completed")]
    public void FormatPhaseLabel_FormatsEveryCleaningPhaseAndPassUsingCanonicalTerms(
        CleaningPhase phase,
        int? passNumber,
        bool isNonCancellable,
        string expected)
    {
        CleaningRunFormatting.FormatPhaseLabel(phase, passNumber, isNonCancellable)
            .ShouldBe(expected);
    }

    [Fact]
    public void FormatPhaseLabel_ForProgressEvent_ExtractsPhasePassAndNonCancellableState()
    {
        var phaseEvent = new PluginPhaseProgressEvent
        {
            RunId = SampleRunId,
            TargetGame = TargetGame.SkyrimSE,
            CompletedPlugins = 0,
            TotalPlugins = 2,
            OverallProgress = 0.5,
            Phase = CleaningPhase.AnalyzingPass,
            PassNumber = 2,
            TimestampUtc = BaseTime,
            Plugin = PluginKey.Parse("Dawnguard.esm"),
            PluginIndex = 0
        };

        var commitEvent = phaseEvent with
        {
            Phase = CleaningPhase.Committing,
            PassNumber = null,
            IsNonCancellable = true
        };

        CleaningRunFormatting.FormatPhaseLabel(phaseEvent).ShouldBe("Pass 2/3 — Analyzing records");
        CleaningRunFormatting.FormatPhaseLabel(commitEvent).ShouldBe("Committing… (non-cancellable)");
        Should.Throw<ArgumentNullException>(() => CleaningRunFormatting.FormatPhaseLabel(null!));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData(0, "Pass 1/3")]
    [InlineData(1, "Pass 1/3")]
    [InlineData(2, "Pass 2/3")]
    [InlineData(3, "Pass 3/3")]
    [InlineData(9, "Pass 3/3")]
    public void FormatPassLabel_FormatsAndClampsPassNumber(int? passNumber, string expected)
    {
        CleaningRunFormatting.FormatPassLabel(passNumber).ShouldBe(expected);
    }

    [Theory]
    [InlineData(1, 5, "1 / 5")]
    [InlineData(0, 5, "0 / 5")]
    [InlineData(-2, 5, "0 / 5")]
    [InlineData(8, 5, "5 / 5")]
    [InlineData(3, 0, "0 / 0")]
    [InlineData(2, -4, "0 / 0")]
    public void FormatBatchCounter_ClampsCleanly(int current, int total, string expected)
    {
        CleaningRunFormatting.FormatBatchCounter(current, total).ShouldBe(expected);
    }

    [Theory]
    [InlineData(-0.25, 0.0, "0%")]
    [InlineData(0.0, 0.0, "0%")]
    [InlineData(0.376, 0.376, "38%")]
    [InlineData(1.0, 1.0, "100%")]
    [InlineData(1.5, 1.0, "100%")]
    [InlineData(double.NaN, 0.0, "0%")]
    [InlineData(double.NegativeInfinity, 0.0, "0%")]
    [InlineData(double.PositiveInfinity, 1.0, "100%")]
    public void ClampProgressFraction_AndFormatProgressPercentage_HandleAllEdgeValues(
        double input,
        double expectedFraction,
        string expectedPercent)
    {
        CleaningRunFormatting.ClampProgressFraction(input).ShouldBe(expectedFraction);
        CleaningRunFormatting.FormatProgressPercentage(input).ShouldBe(expectedPercent);
    }

    [Theory]
    [InlineData(CleaningMode.DryRun, 1, 5, "[Dry Run 1/5]")]
    [InlineData(CleaningMode.LiveClean, 3, 5, "[Cleaning 3/5]")]
    [InlineData(CleaningMode.DryRun, 9, 5, "[Dry Run 5/5]")]
    [InlineData(CleaningMode.LiveClean, -1, 5, "[Cleaning 0/5]")]
    [InlineData(CleaningMode.LiveClean, 2, 0, "[Cleaning 0/0]")]
    public void FormatWindowTitleLiveSuffix_MatchesWorkbenchFormatAndClamps(
        CleaningMode mode,
        int current,
        int total,
        string expected)
    {
        CleaningRunFormatting.FormatWindowTitleLiveSuffix(mode, current, total).ShouldBe(expected);
    }

    [Theory]
    [InlineData(CleaningStatus.Cleaned, "Cleaned")]
    [InlineData(CleaningStatus.WouldClean, "Would Clean")]
    [InlineData(CleaningStatus.AlreadyClean, "Already Clean")]
    [InlineData(CleaningStatus.Skipped, "Skipped")]
    [InlineData(CleaningStatus.Failed, "Failed")]
    [InlineData(CleaningStatus.Cancelled, "Cancelled")]
    [InlineData(CleaningStatus.NotRun, "Not Run")]
    public void FormatStatusLabel_ReturnsCanonicalStatusName(CleaningStatus status, string expected)
    {
        CleaningRunFormatting.FormatStatusLabel(status).ShouldBe(expected);
    }

    [Fact]
    public void FormatRunOutcomeUiaSummary_CompletedLiveCleanWithWarnings_EmitsSingleCanonicalSummary()
    {
        var report = CreateReport(
            CleaningMode.LiveClean,
            results:
            [
                CreateResult("Dawnguard.esm", CleaningStatus.Cleaned, warnings: 2),
                CreateResult("HearthFires.esm", CleaningStatus.Cleaned),
                CreateResult("Update.esm", CleaningStatus.AlreadyClean),
                CreateResult("DLCRobot.esm", CleaningStatus.Skipped),
                CreateResult("Broken.esp", CleaningStatus.Failed)
            ],
            runWarnings: 1);

        var summary = CleaningRunFormatting.FormatRunOutcomeUiaSummary(report, "Skyrim Special Edition");

        summary.ShouldBe(
            "Quick Auto Clean complete for Skyrim Special Edition: 2 Cleaned, 1 Already Clean, 1 Skipped, 1 Failed, 3 warnings.");
    }

    [Fact]
    public void FormatRunOutcomeUiaSummary_CompletedDryRunWithoutWarnings_OmitsZeroCountsAndWarnings()
    {
        var report = CreateReport(
            CleaningMode.DryRun,
            results:
            [
                CreateResult("Dawnguard.esm", CleaningStatus.WouldClean),
                CreateResult("Update.esm", CleaningStatus.AlreadyClean)
            ]);

        var summary = CleaningRunFormatting.FormatRunOutcomeUiaSummary(report);

        summary.ShouldBe("Dry Run complete: 1 Would Clean, 1 Already Clean.");
    }

    [Fact]
    public void FormatRunOutcomeUiaSummary_PartialCancellation_IncludesCancelledNotRunAndSingularWarning()
    {
        var report = CreateReport(
            CleaningMode.LiveClean,
            wasCancelled: true,
            results:
            [
                CreateResult("Dawnguard.esm", CleaningStatus.Cleaned, warnings: 1),
                CreateResult("HearthFires.esm", CleaningStatus.Cancelled),
                CreateResult("Dragonborn.esm", CleaningStatus.NotRun),
                CreateResult("MyMod.esp", CleaningStatus.NotRun)
            ]);

        var summary = CleaningRunFormatting.FormatRunOutcomeUiaSummary(report, "Skyrim Special Edition");

        summary.ShouldBe(
            "Quick Auto Clean cancelled for Skyrim Special Edition: 1 Cleaned, 1 Cancelled, 2 Not Run, 1 warning.");
    }

    [Fact]
    public void FormatRunOutcomeUiaSummary_PartialCancellationDryRun_UsesDryRunModeAndWouldClean()
    {
        var report = CreateReport(
            CleaningMode.DryRun,
            wasCancelled: true,
            results:
            [
                CreateResult("Dawnguard.esm", CleaningStatus.WouldClean),
                CreateResult("HearthFires.esm", CleaningStatus.Cancelled),
                CreateResult("Dragonborn.esm", CleaningStatus.NotRun)
            ]);

        var summary = CleaningRunFormatting.FormatRunOutcomeUiaSummary(report);

        summary.ShouldBe("Dry Run cancelled: 1 Would Clean, 1 Cancelled, 1 Not Run.");
    }

    [Fact]
    public void FormatRunOutcomeUiaSummary_FatalError_IncludesErrorAndAnyCounts()
    {
        var emptyFatalReport = CreateReport(
            CleaningMode.LiveClean,
            fatalError: "Skip List file is corrupt.");

        CleaningRunFormatting.FormatRunOutcomeUiaSummary(emptyFatalReport, "Fallout 4")
            .ShouldBe("Quick Auto Clean failed for Fallout 4: Skip List file is corrupt.");

        var fatalWithNotRun = CreateReport(
            CleaningMode.DryRun,
            fatalError: "Data directory does not exist",
            results:
            [
                CreateResult("A.esp", CleaningStatus.NotRun),
                CreateResult("B.esp", CleaningStatus.NotRun)
            ]);

        CleaningRunFormatting.FormatRunOutcomeUiaSummary(fatalWithNotRun)
            .ShouldBe("Dry Run failed: Data directory does not exist (2 Not Run).");
    }

    [Fact]
    public void FormatRunOutcomeUiaSummary_EmptyCompletedRun_HandlesZeroPluginsAndRunWarningsCleanly()
    {
        var report = CreateReport(CleaningMode.DryRun);

        CleaningRunFormatting.FormatRunOutcomeUiaSummary(report)
            .ShouldBe("Dry Run complete: 0 Plugins processed.");

        var reportWithWarning = CreateReport(CleaningMode.DryRun, runWarnings: 1);

        CleaningRunFormatting.FormatRunOutcomeUiaSummary(reportWithWarning)
            .ShouldBe("Dry Run complete: 0 Plugins processed, 1 warning.");
    }

    [Fact]
    public void FormatRunOutcomeUiaSummary_ThrowsWhenReportIsNull()
    {
        Should.Throw<ArgumentNullException>(() => CleaningRunFormatting.FormatRunOutcomeUiaSummary(null!));
        Should.Throw<ArgumentNullException>(() => CleaningRunFormatting.CountTotalWarnings(null!));
    }

    private static CleaningRunReport CreateReport(
        CleaningMode mode,
        bool wasCancelled = false,
        string? fatalError = null,
        IReadOnlyList<PluginCleaningResult>? results = null,
        int runWarnings = 0)
    {
        var warnings = Enumerable.Range(0, runWarnings)
            .Select(i => new CleaningWarning(CleaningWarningCategory.General, $"Run warning {i + 1}"))
            .ToArray();

        return new CleaningRunReport
        {
            RunId = SampleRunId,
            TargetGame = TargetGame.SkyrimSE,
            Mode = mode,
            DataDirectory = @"C:\Games\SkyrimSE\Data",
            StartedAtUtc = BaseTime,
            CompletedAtUtc = BaseTime.AddSeconds(10),
            WasCancelled = wasCancelled,
            FatalError = fatalError,
            Results = results ?? [],
            RunWarnings = warnings
        };
    }

    private static PluginCleaningResult CreateResult(string fileName, CleaningStatus status, int warnings = 0) => new()
    {
        Plugin = PluginKey.Parse(fileName),
        Status = status,
        Warnings = Enumerable.Range(0, warnings)
            .Select(i => new CleaningWarning(CleaningWarningCategory.DeletedNavmesh, $"Warning {i + 1}"))
            .ToArray()
    };
}
