using AutoQACNative.Core.Abstractions;
using Microsoft.Extensions.Logging;

namespace AutoQACNative.Core.Logging;

/// <summary>
/// Immutable log event captured in the in-memory live log drawer ring buffer.
/// </summary>
public sealed record LogEntry(
    long SequenceId,
    DateTimeOffset TimestampUtc,
    LogLevel Level,
    string Category,
    string Message,
    string? Exception = null);

/// <summary>
/// Distinguishes append vs. clear mutations on <see cref="ILogRingBuffer"/>.
/// </summary>
public enum LogRingBufferChangeKind
{
    Added = 0,
    Cleared = 1
}

/// <summary>
/// Change notification payload for <see cref="ILogRingBuffer.Changed"/>.
/// </summary>
public sealed class LogRingBufferChangedEventArgs(
    LogRingBufferChangeKind changeKind,
    LogEntry? entry,
    int count) : EventArgs
{
    public LogRingBufferChangeKind ChangeKind { get; } = changeKind;
    public LogEntry? Entry { get; } = entry;
    public int Count { get; } = count;
}

/// <summary>
/// Thread-safe bounded FIFO in-memory ring buffer (default 2,000 entries).
/// </summary>
public sealed class LogRingBuffer : ILogRingBuffer
{
    public const int DefaultCapacity = 2_000;

    private readonly Lock _lock = new();
    private readonly LogEntry[] _entries;
    private int _start;
    private int _count;
    private long _nextSequenceId;

    public LogRingBuffer(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        Capacity = capacity;
        _entries = new LogEntry[capacity];
    }

    public int Capacity { get; }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _count;
            }
        }
    }

    public event EventHandler<LogRingBufferChangedEventArgs>? Changed;

    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (_lock)
        {
            if (_count == 0)
            {
                return Array.Empty<LogEntry>();
            }

            var result = new LogEntry[_count];
            var firstSpanLength = Math.Min(_count, Capacity - _start);
            Array.Copy(_entries, _start, result, 0, firstSpanLength);

            var remaining = _count - firstSpanLength;
            if (remaining > 0)
            {
                Array.Copy(_entries, 0, result, firstSpanLength, remaining);
            }

            return result;
        }
    }

    public LogEntry Append(
        DateTimeOffset timestampUtc,
        LogLevel level,
        string category,
        string message,
        string? exception = null)
    {
        LogEntry entry;
        int currentCount;

        lock (_lock)
        {
            var sequenceId = ++_nextSequenceId;
            entry = new LogEntry(
                sequenceId,
                timestampUtc.ToUniversalTime(),
                level,
                string.IsNullOrWhiteSpace(category) ? "AutoQACNative" : category,
                message ?? string.Empty,
                exception);

            if (_count < Capacity)
            {
                var writeIndex = (_start + _count) % Capacity;
                _entries[writeIndex] = entry;
                _count++;
            }
            else
            {
                // FIFO eviction: overwrite oldest slot at _start and advance _start.
                _entries[_start] = entry;
                _start = (_start + 1) % Capacity;
            }

            currentCount = _count;
        }

        Changed?.Invoke(this, new LogRingBufferChangedEventArgs(LogRingBufferChangeKind.Added, entry, currentCount));
        return entry;
    }

    public void Clear()
    {
        lock (_lock)
        {
            if (_count == 0)
            {
                return;
            }

            Array.Clear(_entries, 0, _entries.Length);
            _start = 0;
            _count = 0;
        }

        Changed?.Invoke(this, new LogRingBufferChangedEventArgs(LogRingBufferChangeKind.Cleared, entry: null, count: 0));
    }
}

/// <summary>
/// Thread-safe tracker for file-sink health degradation notices.
/// </summary>
public sealed class LogSinkHealthMonitor : ILogSinkHealthMonitor
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private bool _isDegraded;
    private string? _degradationReason;

    public LogSinkHealthMonitor(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool IsFileSinkDegraded
    {
        get
        {
            lock (_lock)
            {
                return _isDegraded;
            }
        }
    }

    public string? DegradationReason
    {
        get
        {
            lock (_lock)
            {
                return _degradationReason;
            }
        }
    }

    public event EventHandler<FileSinkDegradedEventArgs>? FileSinkDegraded;

    public void ReportFileSinkDegraded(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        DateTimeOffset occurredAt;
        lock (_lock)
        {
            if (_isDegraded)
            {
                return;
            }

            _isDegraded = true;
            _degradationReason = reason;
            occurredAt = _timeProvider.GetUtcNow();
        }

        FileSinkDegraded?.Invoke(this, new FileSinkDegradedEventArgs(reason, occurredAt));
    }
}
