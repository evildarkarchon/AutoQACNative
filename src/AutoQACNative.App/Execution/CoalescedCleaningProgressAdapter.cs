using System.Diagnostics.CodeAnalysis;
using AutoQACNative.Core.Domain;
using Avalonia.Threading;

namespace AutoQACNative.App.Execution;

/// <summary>
/// Thread-safe, re-entrancy-safe <see cref="IProgress{T}"/> adapter that marshals
/// <see cref="CleaningProgressEvent"/> notifications onto the UI thread while coalescing
/// redundant intra-phase <see cref="PluginPhaseProgressEvent"/> ticks.
/// Coarse lifecycle events, phase/pass transitions, indeterminate toggles, and
/// non-cancellable atomic commit transitions are never dropped and preserve strict ordering.
/// </summary>
public sealed class CoalescedCleaningProgressAdapter : IProgress<CleaningProgressEvent>, IDisposable
{
    private readonly Action<CleaningProgressEvent> _onProgress;
    private readonly IUiDispatcher _dispatcher;
    private readonly DispatcherPriority _priority;
    private readonly Lock _sync = new();
    private readonly CoalescingEventQueue _pending = new();

    private bool _drainScheduled;
    private bool _isDraining;
    private bool _disposed;

    public CoalescedCleaningProgressAdapter(
        Action<CleaningProgressEvent> onProgress,
        IUiDispatcher? dispatcher = null,
        DispatcherPriority? priority = null)
    {
        _onProgress = onProgress ?? throw new ArgumentNullException(nameof(onProgress));
        _dispatcher = dispatcher ?? AvaloniaUiDispatcher.Instance;
        _priority = priority ?? DispatcherPriority.Background;
    }

    public void Report(CleaningProgressEvent value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var needsPost = false;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _pending.EnqueueOrCoalesce(value);

            if (!_drainScheduled && !_isDraining)
            {
                _drainScheduled = true;
                needsPost = true;
            }
        }

        if (needsPost)
        {
            ScheduleDrain();
        }
    }

    /// <summary>
    /// Synchronously drains all queued progress events in FIFO order on the caller's thread.
    /// Call on the UI thread immediately before <see cref="Dispose"/> when a run finishes,
    /// cancels, or fails so background-priority callbacks are never dropped before completion.
    /// </summary>
    public void Flush()
    {
        DrainPending();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _pending.Clear();
            _drainScheduled = false;
        }
    }

    private void ScheduleDrain()
    {
        try
        {
            _dispatcher.Post(DrainPending, _priority);
        }
        catch
        {
            lock (_sync)
            {
                _drainScheduled = false;
            }

            throw;
        }
    }

    private void DrainPending()
    {
        lock (_sync)
        {
            _drainScheduled = false;
            if (_disposed || _isDraining || _pending.Count == 0)
            {
                return;
            }

            _isDraining = true;
        }

        try
        {
            while (true)
            {
                CleaningProgressEvent? next;
                lock (_sync)
                {
                    if (_disposed || !_pending.TryDequeue(out next))
                    {
                        _isDraining = false;
                        return;
                    }
                }

                _onProgress(next);
            }
        }
        catch
        {
            var needsReschedule = false;
            lock (_sync)
            {
                _isDraining = false;
                if (!_disposed && _pending.Count > 0 && !_drainScheduled)
                {
                    _drainScheduled = true;
                    needsReschedule = true;
                }
            }

            if (needsReschedule)
            {
                ScheduleDrain();
            }

            throw;
        }
    }

    private static bool CanCoalesce(CleaningProgressEvent previous, CleaningProgressEvent next)
    {
        if (previous is not PluginPhaseProgressEvent prevPhase || next is not PluginPhaseProgressEvent nextPhase)
        {
            return false;
        }

        return prevPhase.RunId == nextPhase.RunId
            && prevPhase.TargetGame == nextPhase.TargetGame
            && prevPhase.Plugin.Equals(nextPhase.Plugin)
            && prevPhase.PluginIndex == nextPhase.PluginIndex
            && prevPhase.Phase == nextPhase.Phase
            && prevPhase.PassNumber == nextPhase.PassNumber
            && prevPhase.IsNonCancellable == nextPhase.IsNonCancellable
            && prevPhase.IsIndeterminate == nextPhase.IsIndeterminate;
    }

    private sealed class CoalescingEventQueue
    {
        private CleaningProgressEvent?[] _buffer = new CleaningProgressEvent?[8];
        private int _head;
        private int _count;

        public int Count => _count;

        public void EnqueueOrCoalesce(CleaningProgressEvent value)
        {
            if (_count > 0)
            {
                var tailIndex = (_head + _count - 1) % _buffer.Length;
                var tail = _buffer[tailIndex]!;
                if (CanCoalesce(tail, value))
                {
                    _buffer[tailIndex] = value;
                    return;
                }
            }

            if (_count == _buffer.Length)
            {
                Grow();
            }

            var writeIndex = (_head + _count) % _buffer.Length;
            _buffer[writeIndex] = value;
            _count++;
        }

        public bool TryDequeue([NotNullWhen(true)] out CleaningProgressEvent? value)
        {
            if (_count == 0)
            {
                value = null;
                return false;
            }

            value = _buffer[_head]!;
            _buffer[_head] = null;
            _head = (_head + 1) % _buffer.Length;
            _count--;

            if (_count == 0)
            {
                _head = 0;
            }

            return true;
        }

        public void Clear()
        {
            Array.Clear(_buffer);
            _head = 0;
            _count = 0;
        }

        private void Grow()
        {
            var nextBuffer = new CleaningProgressEvent?[_buffer.Length * 2];
            for (var i = 0; i < _count; i++)
            {
                nextBuffer[i] = _buffer[(_head + i) % _buffer.Length];
            }

            _buffer = nextBuffer;
            _head = 0;
        }
    }
}
