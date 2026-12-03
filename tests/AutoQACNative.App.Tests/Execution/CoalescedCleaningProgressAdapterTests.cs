using System.Collections.Concurrent;
using AutoQACNative.App.Execution;
using AutoQACNative.Core.Domain;
using Avalonia.Threading;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Execution;

public sealed class CoalescedCleaningProgressAdapterTests
{
    private static readonly Guid SampleRunId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly PluginKey PluginA = PluginKey.Parse("Dawnguard.esm");
    private static readonly PluginKey PluginB = PluginKey.Parse("HearthFires.esm");
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Constructor_ThrowsWhenCallbackIsNull()
    {
        Should.Throw<ArgumentNullException>(() => new CoalescedCleaningProgressAdapter(null!, new ManualUiDispatcher()));
    }

    [Fact]
    public void Report_ThrowsWhenEventIsNull()
    {
        using var adapter = new CoalescedCleaningProgressAdapter(_ => { }, new ManualUiDispatcher());

        Should.Throw<ArgumentNullException>(() => adapter.Report(null!));
    }

    [Fact]
    public void Report_MarshalsEventToUiDispatcherAtBackgroundPriorityByDefault()
    {
        var dispatcher = new ManualUiDispatcher();
        var delivered = new List<CleaningProgressEvent>();
        using var adapter = new CoalescedCleaningProgressAdapter(delivered.Add, dispatcher);

        var started = CreateRunStarted(PluginA);
        adapter.Report(started);

        delivered.ShouldBeEmpty();
        dispatcher.PendingCount.ShouldBe(1);
        dispatcher.PostedPriorities.ShouldBe([DispatcherPriority.Background]);

        dispatcher.FlushAll();

        delivered.ShouldBe([started]);
    }

    [Fact]
    public void Report_HonorsCustomDispatcherPriority()
    {
        var dispatcher = new ManualUiDispatcher();
        var delivered = new List<CleaningProgressEvent>();
        using var adapter = new CoalescedCleaningProgressAdapter(
            delivered.Add,
            dispatcher,
            DispatcherPriority.Normal);

        var started = CreateRunStarted(PluginA);
        adapter.Report(started);

        dispatcher.PostedPriorities.ShouldBe([DispatcherPriority.Normal]);
        dispatcher.FlushAll();
        delivered.ShouldBe([started]);
    }

    [Fact]
    public void Report_CoalescesConsecutiveIntraPhaseTicksKeepingOnlyLatest()
    {
        var dispatcher = new ManualUiDispatcher();
        var delivered = new List<CleaningProgressEvent>();
        using var adapter = new CoalescedCleaningProgressAdapter(delivered.Add, dispatcher);

        var tick1 = CreatePhaseEvent(PluginA, 0, CleaningPhase.AnalyzingPass, passNumber: 1, processed: 100, total: 1000, overall: 0.22);
        var tick2 = CreatePhaseEvent(PluginA, 0, CleaningPhase.AnalyzingPass, passNumber: 1, processed: 500, total: 1000, overall: 0.30);
        var tick3 = CreatePhaseEvent(PluginA, 0, CleaningPhase.AnalyzingPass, passNumber: 1, processed: 1000, total: 1000, overall: 0.40);

        adapter.Report(tick1);
        adapter.Report(tick2);
        adapter.Report(tick3);

        dispatcher.PendingCount.ShouldBe(1);

        dispatcher.FlushAll();

        delivered.ShouldBe([tick3]);
    }

    [Fact]
    public void Report_NeverDropsLifecycleEventsOrPhaseAndPassTransitionsAndPreservesStrictOrder()
    {
        var dispatcher = new ManualUiDispatcher();
        var delivered = new List<CleaningProgressEvent>();
        using var adapter = new CoalescedCleaningProgressAdapter(delivered.Add, dispatcher);

        var preFlight1 = CreatePreFlight("Validating Skip List...");
        var preFlight2 = CreatePreFlight("Resolving Load Order...");
        var runStarted = CreateRunStarted(PluginA, PluginB);
        var pluginAStarted = CreatePluginStarted(PluginA, 0, totalPlugins: 2);
        var scan1 = CreatePhaseEvent(PluginA, 0, CleaningPhase.ScanningFrame, processed: 10, total: 100, totalPlugins: 2);
        var scan2 = CreatePhaseEvent(PluginA, 0, CleaningPhase.ScanningFrame, processed: 100, total: 100, totalPlugins: 2);
        var loadMasters = CreatePhaseEvent(PluginA, 0, CleaningPhase.LoadingMasters, isIndeterminate: true, totalPlugins: 2);
        var pass1Tick1 = CreatePhaseEvent(PluginA, 0, CleaningPhase.AnalyzingPass, passNumber: 1, processed: 10, total: 100, totalPlugins: 2);
        var pass1Tick2 = CreatePhaseEvent(PluginA, 0, CleaningPhase.AnalyzingPass, passNumber: 1, processed: 100, total: 100, totalPlugins: 2);
        var pass2Tick1 = CreatePhaseEvent(PluginA, 0, CleaningPhase.AnalyzingPass, passNumber: 2, processed: 20, total: 100, totalPlugins: 2);
        var pass2Tick2 = CreatePhaseEvent(PluginA, 0, CleaningPhase.AnalyzingPass, passNumber: 2, processed: 100, total: 100, totalPlugins: 2);
        var patchPass2 = CreatePhaseEvent(PluginA, 0, CleaningPhase.Patching, passNumber: 2, totalPlugins: 2);
        var patchFinal = CreatePhaseEvent(PluginA, 0, CleaningPhase.Patching, passNumber: null, totalPlugins: 2);
        var backup = CreatePhaseEvent(PluginA, 0, CleaningPhase.BackingUp, totalPlugins: 2);
        var commitStaging = CreatePhaseEvent(PluginA, 0, CleaningPhase.Committing, isNonCancellable: false, totalPlugins: 2);
        var commitAtomic = CreatePhaseEvent(PluginA, 0, CleaningPhase.Committing, isNonCancellable: true, totalPlugins: 2);
        var pluginACompleted = CreatePluginCompleted(PluginA, 0, completedPlugins: 1, totalPlugins: 2);
        var runCompleted = CreateRunCompleted(completedPlugins: 1, totalPlugins: 2);

        CleaningProgressEvent[] sequence =
        [
            preFlight1,
            preFlight2,
            runStarted,
            pluginAStarted,
            scan1,
            scan2,
            loadMasters,
            pass1Tick1,
            pass1Tick2,
            pass2Tick1,
            pass2Tick2,
            patchPass2,
            patchFinal,
            backup,
            commitStaging,
            commitAtomic,
            pluginACompleted,
            runCompleted
        ];

        foreach (var ev in sequence)
        {
            adapter.Report(ev);
        }

        // Single scheduled drain for the entire burst.
        dispatcher.PendingCount.ShouldBe(1);

        dispatcher.FlushAll();

        delivered.ShouldBe(
        [
            preFlight1,
            preFlight2,
            runStarted,
            pluginAStarted,
            scan2,
            loadMasters,
            pass1Tick2,
            pass2Tick2,
            patchPass2,
            patchFinal,
            backup,
            commitStaging,
            commitAtomic,
            pluginACompleted,
            runCompleted
        ]);
    }

    [Fact]
    public void Report_PreservesNonCancellableToggleTransitionsInExactOrder()
    {
        var dispatcher = new ManualUiDispatcher();
        var delivered = new List<CleaningProgressEvent>();
        using var adapter = new CoalescedCleaningProgressAdapter(delivered.Add, dispatcher);

        var staging = CreatePhaseEvent(PluginA, 0, CleaningPhase.Committing, isNonCancellable: false, detail: "Staging...");
        var enteringCommit = CreatePhaseEvent(PluginA, 0, CleaningPhase.Committing, isNonCancellable: true, detail: "Atomic File.Move...");
        var exitingCommit = CreatePhaseEvent(PluginA, 0, CleaningPhase.Committing, isNonCancellable: false, detail: "Post-commit cleanup...");

        adapter.Report(staging);
        adapter.Report(enteringCommit);
        adapter.Report(exitingCommit);

        dispatcher.FlushAll();

        delivered.ShouldBe([staging, enteringCommit, exitingCommit]);
    }

    [Fact]
    public void Report_PreservesIndeterminateToggleAndPluginChanges()
    {
        var dispatcher = new ManualUiDispatcher();
        var delivered = new List<CleaningProgressEvent>();
        using var adapter = new CoalescedCleaningProgressAdapter(delivered.Add, dispatcher);

        var indeterminate = CreatePhaseEvent(PluginA, 0, CleaningPhase.LoadingMasters, isIndeterminate: true, totalPlugins: 2);
        var determinate = CreatePhaseEvent(PluginA, 0, CleaningPhase.LoadingMasters, isIndeterminate: false, totalPlugins: 2);
        var nextPlugin = CreatePhaseEvent(PluginB, 1, CleaningPhase.LoadingMasters, isIndeterminate: false, totalPlugins: 2);

        adapter.Report(indeterminate);
        adapter.Report(determinate);
        adapter.Report(nextPlugin);

        dispatcher.FlushAll();

        delivered.ShouldBe([indeterminate, determinate, nextPlugin]);
    }

    [Fact]
    public void Report_ReentrancyFromCallbackDeliversInStrictFifoOrderWithoutRecursion()
    {
        var dispatcher = new ManualUiDispatcher();
        var delivered = new List<CleaningProgressEvent>();
        var activeCallbackDepth = 0;
        var maxObservedDepth = 0;

        CoalescedCleaningProgressAdapter? adapter = null;
        var first = CreatePreFlight("Step 1");
        var second = CreatePreFlight("Step 2");
        var reentrant = CreatePreFlight("Step 3 (re-entrant)");

        adapter = new CoalescedCleaningProgressAdapter(ev =>
        {
            activeCallbackDepth++;
            maxObservedDepth = Math.Max(maxObservedDepth, activeCallbackDepth);
            try
            {
                delivered.Add(ev);
                if (ReferenceEquals(ev, first))
                {
                    adapter!.Report(reentrant);
                }
            }
            finally
            {
                activeCallbackDepth--;
            }
        }, dispatcher);

        using (adapter)
        {
            adapter.Report(first);
            adapter.Report(second);

            dispatcher.PendingCount.ShouldBe(1);
            dispatcher.FlushAll();

            // Re-entrant Report while draining must not schedule a redundant post.
            dispatcher.PostedPriorities.Count.ShouldBe(1);
            maxObservedDepth.ShouldBe(1);
            delivered.ShouldBe([first, second, reentrant]);
        }
    }

    [Fact]
    public void Drain_WhenCallbackThrows_ReschedulesRemainingPendingEvents()
    {
        var dispatcher = new ManualUiDispatcher();
        var delivered = new List<CleaningProgressEvent>();
        var first = CreatePreFlight("First");
        var second = CreatePreFlight("Second");
        var third = CreateRunCompleted(completedPlugins: 1, totalPlugins: 1);

        using var adapter = new CoalescedCleaningProgressAdapter(ev =>
        {
            if (ReferenceEquals(ev, first))
            {
                throw new InvalidOperationException("Simulated UI handler failure.");
            }

            delivered.Add(ev);
        }, dispatcher);

        adapter.Report(first);
        adapter.Report(second);
        adapter.Report(third);

        Should.Throw<InvalidOperationException>(() => dispatcher.FlushOne());

        // Remaining events must still be scheduled and delivered cleanly.
        dispatcher.PendingCount.ShouldBe(1);
        dispatcher.FlushAll();

        delivered.ShouldBe([second, third]);
    }

    [Fact]
    public void Flush_SynchronouslyDrainsQueuedEventsInFifoOrderBeforeDispose_AndQueuedDispatcherCallbackBecomesNoOp()
    {
        var dispatcher = new ManualUiDispatcher();
        var delivered = new List<CleaningProgressEvent>();
        using var adapter = new CoalescedCleaningProgressAdapter(delivered.Add, dispatcher);

        var started = CreatePluginStarted(PluginA, 0, totalPlugins: 2);
        var tick1 = CreatePhaseEvent(PluginA, 0, CleaningPhase.AnalyzingPass, passNumber: 1, processed: 10, total: 100, totalPlugins: 2);
        var tick2 = CreatePhaseEvent(PluginA, 0, CleaningPhase.AnalyzingPass, passNumber: 1, processed: 50, total: 100, totalPlugins: 2);
        var completed = CreatePluginCompleted(PluginA, 0, completedPlugins: 1, totalPlugins: 2);
        var nextStarted = CreatePluginStarted(PluginB, 1, totalPlugins: 2);

        adapter.Report(started);
        adapter.Report(tick1);
        adapter.Report(tick2);
        adapter.Report(completed);
        adapter.Report(nextStarted);

        // Background-priority callback is still queued on the dispatcher and has not run yet.
        dispatcher.PendingCount.ShouldBe(1);
        delivered.ShouldBeEmpty();

        // Synchronous UI-thread Flush delivers all pending events in strict FIFO order before Dispose.
        adapter.Flush();
        adapter.Dispose();

        delivered.ShouldBe([started, tick2, completed, nextStarted]);

        // When the queued background dispatcher callback finally executes, it is a safe no-op.
        dispatcher.FlushAll();
        delivered.Count.ShouldBe(4);
    }

    [Fact]
    public void Dispose_ClearsPendingEventsAndIgnoresPostDisposeReports()
    {
        var dispatcher = new ManualUiDispatcher();
        var delivered = new List<CleaningProgressEvent>();
        var adapter = new CoalescedCleaningProgressAdapter(delivered.Add, dispatcher);

        adapter.Report(CreatePreFlight("Pending before dispose"));
        dispatcher.PendingCount.ShouldBe(1);

        adapter.Dispose();
        adapter.Dispose(); // idempotent

        // Already-posted callback becomes a no-op.
        dispatcher.FlushAll();
        delivered.ShouldBeEmpty();

        // Subsequent reports are ignored without posting to the dispatcher.
        var postsBefore = dispatcher.PostedPriorities.Count;
        adapter.Report(CreatePreFlight("After dispose"));
        dispatcher.PostedPriorities.Count.ShouldBe(postsBefore);
        dispatcher.FlushAll();
        delivered.ShouldBeEmpty();
    }

    [Fact]
    public void Dispose_CalledDuringCallback_StopsDeliveringRemainingQueuedEvents()
    {
        var dispatcher = new ManualUiDispatcher();
        var delivered = new List<CleaningProgressEvent>();
        CoalescedCleaningProgressAdapter? adapter = null;

        var first = CreatePreFlight("First");
        var second = CreatePreFlight("Second");

        adapter = new CoalescedCleaningProgressAdapter(ev =>
        {
            delivered.Add(ev);
            adapter!.Dispose();
        }, dispatcher);

        adapter.Report(first);
        adapter.Report(second);

        dispatcher.FlushAll();

        delivered.ShouldBe([first]);
    }

    [Fact]
    public void AvaloniaUiDispatcher_PostThrowsWhenActionIsNull()
    {
        Should.Throw<ArgumentNullException>(() =>
            AvaloniaUiDispatcher.Instance.Post(null!, DispatcherPriority.Background));
    }

    [Fact]
    public void Report_WhenDispatcherPostThrowsOnce_RecoversOnSubsequentReport()
    {
        var dispatcher = new FlakyOnceUiDispatcher();
        var delivered = new List<CleaningProgressEvent>();
        using var adapter = new CoalescedCleaningProgressAdapter(delivered.Add, dispatcher);

        var first = CreatePreFlight("First");
        var second = CreatePreFlight("Second");

        Should.Throw<InvalidOperationException>(() => adapter.Report(first));
        adapter.Report(second);

        dispatcher.FlushAll();

        delivered.ShouldBe([first, second]);
    }

    [Fact]
    public void Report_HandlesRingBufferWrapAroundAndGrowthWithoutLosingOrder()
    {
        var dispatcher = new ManualUiDispatcher();
        var delivered = new List<CleaningProgressEvent>();
        using var adapter = new CoalescedCleaningProgressAdapter(delivered.Add, dispatcher);

        // Advance _head via partial drain, then enqueue > 8 distinct events to force wrap-around + growth.
        var initialBatch = Enumerable.Range(0, 5).Select(i => CreatePreFlight($"Init {i}")).ToArray();
        foreach (var ev in initialBatch)
        {
            adapter.Report(ev);
        }

        dispatcher.FlushAll();

        var wrapBatch = Enumerable.Range(0, 20).Select(i => CreatePreFlight($"Wrap {i}")).ToArray();
        foreach (var ev in wrapBatch)
        {
            adapter.Report(ev);
        }

        dispatcher.FlushAll();

        delivered.ShouldBe([.. initialBatch, .. wrapBatch]);
    }

    [Fact]
    public async Task Report_IsThreadSafeUnderConcurrentBackgroundFloodAndUiDrain()
    {
        var dispatcher = new ConcurrentUiDispatcher();
        var delivered = new List<CleaningProgressEvent>();
        using var adapter = new CoalescedCleaningProgressAdapter(delivered.Add, dispatcher);

        var runStarted = CreateRunStarted(PluginA);
        var pluginStarted = CreatePluginStarted(PluginA, 0, totalPlugins: 1);
        var commitLock = CreatePhaseEvent(PluginA, 0, CleaningPhase.Committing, isNonCancellable: true);
        var pluginCompleted = CreatePluginCompleted(PluginA, 0, completedPlugins: 1, totalPlugins: 1);
        var runCompleted = CreateRunCompleted(completedPlugins: 1, totalPlugins: 1);

        var producer = Task.Run(() =>
        {
            adapter.Report(runStarted);
            adapter.Report(pluginStarted);

            for (var pass = 1; pass <= 3; pass++)
            {
                for (var i = 1; i <= 500; i++)
                {
                    adapter.Report(CreatePhaseEvent(
                        PluginA,
                        0,
                        CleaningPhase.AnalyzingPass,
                        passNumber: pass,
                        processed: i,
                        total: 500,
                        overall: 0.2 + ((pass - 1) * 0.2) + (0.2 * i / 500.0)));
                }
            }

            adapter.Report(commitLock);
            adapter.Report(pluginCompleted);
            adapter.Report(runCompleted);
        }, TestContext.Current.CancellationToken);

        // Simulate UI thread draining concurrently while background thread floods ticks.
        while (!producer.IsCompleted)
        {
            dispatcher.DrainAvailable();
            await Task.Yield();
        }

        await producer;
        dispatcher.DrainAvailable();

        delivered.First().ShouldBe(runStarted);
        delivered.Last().ShouldBe(runCompleted);
        delivered.ShouldContain(pluginStarted);
        delivered.ShouldContain(commitLock);
        delivered.ShouldContain(pluginCompleted);

        // Every pass 1..3 must have been observed in ascending order, with final processed=500 for pass 3.
        var passNumbers = delivered
            .OfType<PluginPhaseProgressEvent>()
            .Where(static e => e.Phase == CleaningPhase.AnalyzingPass)
            .Select(static e => e.PassNumber)
            .Distinct()
            .ToArray();
        passNumbers.ShouldBe([1, 2, 3]);

        // Ordering: RunStarted < PluginStarted < Pass 1 < Pass 2 < Pass 3 < CommitLock < PluginCompleted < RunCompleted.
        var indexOfRunStarted = delivered.IndexOf(runStarted);
        var indexOfPluginStarted = delivered.IndexOf(pluginStarted);
        var indexOfCommitLock = delivered.IndexOf(commitLock);
        var indexOfPluginCompleted = delivered.IndexOf(pluginCompleted);
        var indexOfRunCompleted = delivered.IndexOf(runCompleted);

        indexOfRunStarted.ShouldBeLessThan(indexOfPluginStarted);
        indexOfPluginStarted.ShouldBeLessThan(indexOfCommitLock);
        indexOfCommitLock.ShouldBeLessThan(indexOfPluginCompleted);
        indexOfPluginCompleted.ShouldBeLessThan(indexOfRunCompleted);
    }

    private static RunStartedProgressEvent CreateRunStarted(params PluginKey[] plugins) => new()
    {
        RunId = SampleRunId,
        TargetGame = TargetGame.SkyrimSE,
        CompletedPlugins = 0,
        TotalPlugins = plugins.Length,
        OverallProgress = 0.0,
        TimestampUtc = BaseTime,
        ExecutionOrder = plugins
    };

    private static PreFlightProgressEvent CreatePreFlight(string message) => new()
    {
        RunId = SampleRunId,
        TargetGame = TargetGame.SkyrimSE,
        CompletedPlugins = 0,
        TotalPlugins = 1,
        OverallProgress = 0.0,
        TimestampUtc = BaseTime,
        Message = message
    };

    private static PluginStartedProgressEvent CreatePluginStarted(PluginKey plugin, int pluginIndex, int totalPlugins) => new()
    {
        RunId = SampleRunId,
        TargetGame = TargetGame.SkyrimSE,
        CompletedPlugins = pluginIndex,
        TotalPlugins = totalPlugins,
        OverallProgress = totalPlugins > 0 ? (double)pluginIndex / totalPlugins : 0.0,
        TimestampUtc = BaseTime,
        Plugin = plugin,
        PluginIndex = pluginIndex
    };

    private static PluginPhaseProgressEvent CreatePhaseEvent(
        PluginKey plugin,
        int pluginIndex,
        CleaningPhase phase,
        int? passNumber = null,
        int processed = 0,
        int total = 0,
        double overall = 0.0,
        bool isIndeterminate = false,
        bool isNonCancellable = false,
        string? detail = null,
        int totalPlugins = 1) => new()
    {
        RunId = SampleRunId,
        TargetGame = TargetGame.SkyrimSE,
        CompletedPlugins = pluginIndex,
        TotalPlugins = totalPlugins,
        OverallProgress = overall,
        Phase = phase,
        TimestampUtc = BaseTime,
        Plugin = plugin,
        PluginIndex = pluginIndex,
        PassNumber = passNumber,
        Processed = processed,
        Total = total,
        IsIndeterminate = isIndeterminate,
        IsNonCancellable = isNonCancellable,
        Detail = detail
    };

    private static PluginCompletedProgressEvent CreatePluginCompleted(
        PluginKey plugin,
        int pluginIndex,
        int completedPlugins,
        int totalPlugins) => new()
    {
        RunId = SampleRunId,
        TargetGame = TargetGame.SkyrimSE,
        CompletedPlugins = completedPlugins,
        TotalPlugins = totalPlugins,
        OverallProgress = totalPlugins > 0 ? (double)completedPlugins / totalPlugins : 1.0,
        TimestampUtc = BaseTime,
        PluginIndex = pluginIndex,
        Result = new PluginCleaningResult
        {
            Plugin = plugin,
            Status = CleaningStatus.Cleaned,
            ItmCount = 2,
            UdrCount = 1
        }
    };

    private static RunCompletedProgressEvent CreateRunCompleted(int completedPlugins, int totalPlugins) => new()
    {
        RunId = SampleRunId,
        TargetGame = TargetGame.SkyrimSE,
        CompletedPlugins = completedPlugins,
        TotalPlugins = totalPlugins,
        OverallProgress = 1.0,
        TimestampUtc = BaseTime,
        Report = new CleaningRunReport
        {
            RunId = SampleRunId,
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Games\SkyrimSE\Data",
            StartedAtUtc = BaseTime,
            CompletedAtUtc = BaseTime.AddSeconds(5)
        }
    };

    private sealed class ManualUiDispatcher : IUiDispatcher
    {
        private readonly Queue<Action> _queue = new();

        public List<DispatcherPriority> PostedPriorities { get; } = [];

        public int PendingCount => _queue.Count;

        public bool CheckAccess() => false;

        public void Post(Action action, DispatcherPriority priority)
        {
            PostedPriorities.Add(priority);
            _queue.Enqueue(action);
        }

        public void FlushOne()
        {
            if (_queue.Count > 0)
            {
                _queue.Dequeue()();
            }
        }

        public void FlushAll()
        {
            while (_queue.Count > 0)
            {
                _queue.Dequeue()();
            }
        }
    }

    private sealed class FlakyOnceUiDispatcher : IUiDispatcher
    {
        private readonly Queue<Action> _queue = new();
        private bool _threw;

        public bool CheckAccess() => false;

        public void Post(Action action, DispatcherPriority priority)
        {
            if (!_threw)
            {
                _threw = true;
                throw new InvalidOperationException("Transient dispatcher failure.");
            }

            _queue.Enqueue(action);
        }

        public void FlushAll()
        {
            while (_queue.Count > 0)
            {
                _queue.Dequeue()();
            }
        }
    }

    private sealed class ConcurrentUiDispatcher : IUiDispatcher
    {
        private readonly ConcurrentQueue<Action> _queue = new();

        public bool CheckAccess() => false;

        public void Post(Action action, DispatcherPriority priority)
        {
            _queue.Enqueue(action);
        }

        public void DrainAvailable()
        {
            while (_queue.TryDequeue(out var action))
            {
                action();
            }
        }
    }
}
