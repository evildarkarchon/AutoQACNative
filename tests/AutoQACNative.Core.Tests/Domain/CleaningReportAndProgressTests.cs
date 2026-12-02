using AutoQACNative.Core.Domain;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Domain;

public sealed class CleaningReportAndProgressTests
{
    [Fact]
    public void CleaningRunReport_AggregatesCountsAcrossAllCanonicalStatuses()
    {
        var started = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        var completed = started.AddSeconds(42);
        var warning = new CleaningWarning(
            CleaningWarningCategory.DeletedNavmesh,
            "Deleted navmesh detected.",
            new RecordIdentity(PluginKey.Parse("Skyrim.esm"), 0x001234u, "NAVM"));

        var report = new CleaningRunReport
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\Skyrim\Data",
            StartedAtUtc = started,
            CompletedAtUtc = completed,
            WasCancelled = true,
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("ModA.esp"),
                    Status = CleaningStatus.Cleaned,
                    ItmCount = 5,
                    UdrCount = 2,
                    DeletedNavmeshCount = 1,
                    PassesExecuted = 2,
                    Warnings = [warning]
                },
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("ModB.esp"),
                    Status = CleaningStatus.WouldClean,
                    ItmCount = 3,
                    UdrCount = 1
                },
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("ModC.esp"),
                    Status = CleaningStatus.AlreadyClean
                },
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("Skyrim.esm"),
                    Status = CleaningStatus.Skipped,
                    SkipReason = "Hard-Blocked Master"
                },
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("Broken.esp"),
                    Status = CleaningStatus.Failed,
                    ErrorMessage = "Missing master"
                },
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("Interrupted.esp"),
                    Status = CleaningStatus.Cancelled
                },
                new PluginCleaningResult
                {
                    Plugin = PluginKey.Parse("Pending.esp"),
                    Status = CleaningStatus.NotRun
                }
            ]
        };

        report.Duration.ShouldBe(TimeSpan.FromSeconds(42));
        report.TotalItms.ShouldBe(8);
        report.TotalUdrs.ShouldBe(3);
        report.TotalDeletedNavmeshes.ShouldBe(1);
        report.CleanedCount.ShouldBe(1);
        report.WouldCleanCount.ShouldBe(1);
        report.AlreadyCleanCount.ShouldBe(1);
        report.SkippedCount.ShouldBe(1);
        report.FailedCount.ShouldBe(1);
        report.CancelledCount.ShouldBe(1);
        report.NotRunCount.ShouldBe(1);
        report.Results[0].Warnings.Count.ShouldBe(1);
        report.Results[2].Warnings.ShouldBeEmpty();
        report.Results[2].Findings.ShouldBeEmpty();
    }

    [Fact]
    public void CleaningQueueRequest_ReflectsDryRunMode()
    {
        var liveRequest = new CleaningQueueRequest
        {
            TargetGame = TargetGame.Fallout4,
            DataDirectory = @"C:\Games\Fallout4\Data",
            Plugins = [PluginKey.Parse("MyPatch.esp")],
            Mode = CleaningMode.LiveClean
        };

        var dryRunRequest = liveRequest with { Mode = CleaningMode.DryRun };

        liveRequest.IsDryRun.ShouldBeFalse();
        dryRunRequest.IsDryRun.ShouldBeTrue();
    }

    [Fact]
    public void CleaningProgressEvent_HierarchySupportsTypedEventsAndClampsOverallProgress()
    {
        var runId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var plugin = PluginKey.Parse("Example.esp");

        CleaningProgressEvent[] events =
        [
            new RunStartedProgressEvent
            {
                RunId = runId,
                TargetGame = TargetGame.SkyrimSE,
                CompletedPlugins = 0,
                TotalPlugins = 2,
                OverallProgress = -0.5,
                TimestampUtc = now,
                ExecutionOrder = [plugin],
                WasReordered = false
            },
            new PreFlightProgressEvent
            {
                RunId = runId,
                TargetGame = TargetGame.SkyrimSE,
                CompletedPlugins = 0,
                TotalPlugins = 2,
                OverallProgress = 0.05,
                TimestampUtc = now,
                Message = "Inspecting headers",
                InspectedHeaders = 1,
                TotalHeadersToInspect = 2
            },
            new PluginStartedProgressEvent
            {
                RunId = runId,
                TargetGame = TargetGame.SkyrimSE,
                CompletedPlugins = 0,
                TotalPlugins = 2,
                OverallProgress = 0.1,
                TimestampUtc = now,
                Plugin = plugin,
                PluginIndex = 0
            },
            new PluginPhaseProgressEvent
            {
                RunId = runId,
                TargetGame = TargetGame.SkyrimSE,
                CompletedPlugins = 0,
                TotalPlugins = 2,
                OverallProgress = 0.4,
                Phase = CleaningPhase.LoadingMasters,
                TimestampUtc = now,
                Plugin = plugin,
                PluginIndex = 0,
                PassNumber = 1,
                Processed = 10,
                Total = 100,
                IsIndeterminate = true
            },
            new PluginPhaseProgressEvent
            {
                RunId = runId,
                TargetGame = TargetGame.SkyrimSE,
                CompletedPlugins = 0,
                TotalPlugins = 2,
                OverallProgress = 0.9,
                Phase = CleaningPhase.Committing,
                TimestampUtc = now,
                Plugin = plugin,
                PluginIndex = 0,
                PassNumber = 1,
                Processed = 100,
                Total = 100,
                IsNonCancellable = true
            },
            new PluginCompletedProgressEvent
            {
                RunId = runId,
                TargetGame = TargetGame.SkyrimSE,
                CompletedPlugins = 1,
                TotalPlugins = 2,
                OverallProgress = 0.5,
                TimestampUtc = now,
                Result = new PluginCleaningResult { Plugin = plugin, Status = CleaningStatus.AlreadyClean },
                PluginIndex = 0
            },
            new RunCompletedProgressEvent
            {
                RunId = runId,
                TargetGame = TargetGame.SkyrimSE,
                CompletedPlugins = 2,
                TotalPlugins = 2,
                OverallProgress = 1.5,
                TimestampUtc = now,
                Report = new CleaningRunReport
                {
                    RunId = runId,
                    TargetGame = TargetGame.SkyrimSE,
                    Mode = CleaningMode.DryRun,
                    DataDirectory = @"C:\Data",
                    StartedAtUtc = now,
                    CompletedAtUtc = now
                }
            }
        ];

        events[0].OverallProgress.ShouldBe(0.0);
        events[0].Phase.ShouldBe(CleaningPhase.PreFlight);
        events[3].IsIndeterminate.ShouldBeTrue();
        events[4].IsNonCancellable.ShouldBeTrue();
        events[6].OverallProgress.ShouldBe(1.0);
        events[6].Phase.ShouldBe(CleaningPhase.Completed);
    }
}
