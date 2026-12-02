using AutoQACNative.Core.Logging;
using Microsoft.Extensions.Logging;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Thread-safe bounded FIFO ring buffer capturing recent log entries for the UI live log drawer.
/// </summary>
public interface ILogRingBuffer
{
    int Capacity { get; }
    int Count { get; }

    IReadOnlyList<LogEntry> Snapshot();

    LogEntry Append(
        DateTimeOffset timestampUtc,
        LogLevel level,
        string category,
        string message,
        string? exception = null);

    void Clear();

    event EventHandler<LogRingBufferChangedEventArgs>? Changed;
}

/// <summary>
/// Controls live runtime diagnostic logging verbosity (Information vs. Debug) without requiring restart.
/// </summary>
public interface ILoggingLevelController
{
    bool VerboseDiagnosticLogging { get; set; }
    LogLevel MinimumLevel { get; }

    event EventHandler<bool>? VerboseDiagnosticLoggingChanged;
}

/// <summary>
/// Event payload emitted when the file log sink degrades gracefully after a mid-run I/O error.
/// </summary>
public sealed class FileSinkDegradedEventArgs(string reason, DateTimeOffset occurredAtUtc) : EventArgs
{
    public string Reason { get; } = reason;
    public DateTimeOffset OccurredAtUtc { get; } = occurredAtUtc;
}

/// <summary>
/// Tracks file-sink health so mid-run log I/O failures surface as non-fatal notices in the live log drawer.
/// </summary>
public interface ILogSinkHealthMonitor
{
    bool IsFileSinkDegraded { get; }
    string? DegradationReason { get; }

    event EventHandler<FileSinkDegradedEventArgs>? FileSinkDegraded;

    void ReportFileSinkDegraded(string reason);
}
