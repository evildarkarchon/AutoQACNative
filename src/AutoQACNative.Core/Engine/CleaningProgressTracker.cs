using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Engine;

/// <summary>
/// Emits strictly ordered, synchronous <see cref="CleaningProgressEvent"/> notifications with
/// immediate coarse phase transitions, ~100 ms throttled intra-phase ticks, smooth fractional
/// <c>OverallProgress</c>, <c>IsIndeterminate</c>, and <c>IsNonCancellable</c> flags.
/// </summary>
internal sealed class CleaningProgressTracker
{
    public static readonly TimeSpan DefaultThrottleInterval = TimeSpan.FromMilliseconds(100);

    private readonly Guid _runId;
    private readonly TargetGame _targetGame;
    private readonly IProgress<CleaningProgressEvent>? _progress;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _throttleInterval;

    private int _totalPlugins;
    private int _completedPlugins;
    private long _lastIntraPhaseTickTimestamp;
    private bool _hasLastIntraPhaseTick;

    public CleaningProgressTracker(
        Guid runId,
        TargetGame targetGame,
        int initialTotalPlugins,
        IProgress<CleaningProgressEvent>? progress,
        TimeProvider? timeProvider = null,
        TimeSpan? throttleInterval = null)
    {
        _runId = runId;
        _targetGame = targetGame;
        _totalPlugins = Math.Max(0, initialTotalPlugins);
        _progress = progress;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _throttleInterval = throttleInterval ?? DefaultThrottleInterval;
    }

    public int TotalPlugins
    {
        get => _totalPlugins;
        set => _totalPlugins = Math.Max(0, value);
    }

    public int CompletedPlugins => _completedPlugins;

    public void ReportPreFlight(string message, int inspectedHeaders = 0, int totalHeadersToInspect = 0)
    {
        if (_progress is null)
        {
            return;
        }

        _progress.Report(new PreFlightProgressEvent
        {
            RunId = _runId,
            TargetGame = _targetGame,
            CompletedPlugins = _completedPlugins,
            TotalPlugins = _totalPlugins,
            OverallProgress = 0.0,
            TimestampUtc = _timeProvider.GetUtcNow(),
            Message = message,
            InspectedHeaders = inspectedHeaders,
            TotalHeadersToInspect = totalHeadersToInspect
        });
    }

    public void ReportRunStarted(IReadOnlyList<PluginKey> executionOrder, bool wasReordered)
    {
        _totalPlugins = Math.Max(_totalPlugins, executionOrder.Count);
        if (_progress is null)
        {
            return;
        }

        _progress.Report(new RunStartedProgressEvent
        {
            RunId = _runId,
            TargetGame = _targetGame,
            CompletedPlugins = 0,
            TotalPlugins = _totalPlugins,
            OverallProgress = 0.0,
            TimestampUtc = _timeProvider.GetUtcNow(),
            ExecutionOrder = executionOrder,
            WasReordered = wasReordered
        });
    }

    public void ReportPluginStarted(PluginKey plugin, int pluginIndex)
    {
        _hasLastIntraPhaseTick = false;
        if (_progress is null)
        {
            return;
        }

        _progress.Report(new PluginStartedProgressEvent
        {
            RunId = _runId,
            TargetGame = _targetGame,
            CompletedPlugins = _completedPlugins,
            TotalPlugins = _totalPlugins,
            OverallProgress = ComputeOverallProgress(0.0),
            TimestampUtc = _timeProvider.GetUtcNow(),
            Plugin = plugin,
            PluginIndex = pluginIndex
        });
    }

    public void ReportPhaseTransition(
        PluginKey plugin,
        int pluginIndex,
        CleaningPhase phase,
        int? passNumber = null,
        int processed = 0,
        int total = 0,
        bool isIndeterminate = false,
        bool isNonCancellable = false,
        string? detail = null)
    {
        _lastIntraPhaseTickTimestamp = _timeProvider.GetTimestamp();
        _hasLastIntraPhaseTick = true;

        if (_progress is null)
        {
            return;
        }

        var fraction = ComputePluginFraction(phase, passNumber, processed, total);
        _progress.Report(new PluginPhaseProgressEvent
        {
            RunId = _runId,
            TargetGame = _targetGame,
            CompletedPlugins = _completedPlugins,
            TotalPlugins = _totalPlugins,
            OverallProgress = ComputeOverallProgress(fraction),
            Phase = phase,
            TimestampUtc = _timeProvider.GetUtcNow(),
            Plugin = plugin,
            PluginIndex = pluginIndex,
            PassNumber = passNumber,
            Processed = processed,
            Total = total,
            IsIndeterminate = isIndeterminate,
            IsNonCancellable = isNonCancellable,
            Detail = detail
        });
    }

    public void ReportIntraPhaseProgress(
        PluginKey plugin,
        int pluginIndex,
        CleaningPhase phase,
        int? passNumber,
        int processed,
        int total,
        bool forceFinalTick = false,
        string? detail = null)
    {
        if (_progress is null)
        {
            return;
        }

        var nowTimestamp = _timeProvider.GetTimestamp();
        if (!forceFinalTick && _hasLastIntraPhaseTick)
        {
            var elapsed = _timeProvider.GetElapsedTime(_lastIntraPhaseTickTimestamp, nowTimestamp);
            if (elapsed < _throttleInterval)
            {
                return;
            }
        }

        _lastIntraPhaseTickTimestamp = nowTimestamp;
        _hasLastIntraPhaseTick = true;

        var fraction = ComputePluginFraction(phase, passNumber, processed, total);
        _progress.Report(new PluginPhaseProgressEvent
        {
            RunId = _runId,
            TargetGame = _targetGame,
            CompletedPlugins = _completedPlugins,
            TotalPlugins = _totalPlugins,
            OverallProgress = ComputeOverallProgress(fraction),
            Phase = phase,
            TimestampUtc = _timeProvider.GetUtcNow(),
            Plugin = plugin,
            PluginIndex = pluginIndex,
            PassNumber = passNumber,
            Processed = processed,
            Total = total,
            Detail = detail
        });
    }

    public void ReportPluginCompleted(PluginCleaningResult result, int pluginIndex, bool incrementCompleted = true)
    {
        if (incrementCompleted)
        {
            _completedPlugins++;
        }

        _hasLastIntraPhaseTick = false;

        if (_progress is null)
        {
            return;
        }

        _progress.Report(new PluginCompletedProgressEvent
        {
            RunId = _runId,
            TargetGame = _targetGame,
            CompletedPlugins = _completedPlugins,
            TotalPlugins = _totalPlugins,
            OverallProgress = ComputeOverallProgress(0.0),
            TimestampUtc = _timeProvider.GetUtcNow(),
            Result = result,
            PluginIndex = pluginIndex
        });
    }

    public void ReportRunCompleted(CleaningRunReport report)
    {
        if (_progress is null)
        {
            return;
        }

        var overall = _totalPlugins == 0
            ? 1.0
            : report.WasCancelled || !string.IsNullOrWhiteSpace(report.FatalError)
                ? ComputeOverallProgress(0.0)
                : 1.0;

        _progress.Report(new RunCompletedProgressEvent
        {
            RunId = _runId,
            TargetGame = _targetGame,
            CompletedPlugins = _completedPlugins,
            TotalPlugins = _totalPlugins,
            OverallProgress = overall,
            TimestampUtc = _timeProvider.GetUtcNow(),
            Report = report
        });
    }

    private double ComputeOverallProgress(double currentPluginFraction)
    {
        if (_totalPlugins <= 0)
        {
            return 0.0;
        }

        var clampedFraction = Math.Clamp(currentPluginFraction, 0.0, 1.0);
        return Math.Clamp((_completedPlugins + clampedFraction) / _totalPlugins, 0.0, 1.0);
    }

    private static double ComputePluginFraction(
        CleaningPhase phase,
        int? passNumber,
        int processed,
        int total)
    {
        var intra = total > 0 ? Math.Clamp((double)processed / total, 0.0, 1.0) : 0.0;

        return phase switch
        {
            CleaningPhase.PreFlight => 0.0,
            CleaningPhase.ScanningFrame => 0.05 + (0.05 * intra),
            CleaningPhase.LoadingMasters => 0.12 + (0.08 * intra),
            CleaningPhase.AnalyzingPass => ComputeAnalyzingPassFraction(passNumber ?? 1, intra),
            CleaningPhase.Patching => 0.80 + (0.08 * intra),
            CleaningPhase.BackingUp => 0.88 + (0.06 * intra),
            CleaningPhase.Committing => 0.94 + (0.05 * intra),
            CleaningPhase.Completed => 1.0,
            _ => 0.0
        };
    }

    private static double ComputeAnalyzingPassFraction(int passNumber, double intra)
    {
        // Distribute AnalyzingPass smoothly across [0.20, 0.80] (0.20 per pass up to 3 passes).
        var clampedPass = Math.Clamp(passNumber, 1, 3);
        var passStart = 0.20 + ((clampedPass - 1) * 0.20);
        return passStart + (0.20 * intra);
    }
}
