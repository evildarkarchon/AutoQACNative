using System.Text;
using AutoQACNative.Core.Abstractions;
using Microsoft.Extensions.Logging;
using Serilog.Core;
using Serilog.Events;
using Serilog.Sinks.File;

namespace AutoQACNative.App.Logging;

/// <summary>
/// Wraps a file <see cref="ILogEventSink"/> and listens to Serilog's <see cref="ILoggingFailureListener"/>
/// so mid-run open, rollover, or write I/O errors degrade gracefully to the in-memory ring buffer
/// without crashing an active cleaning run.
/// </summary>
public sealed class ResilientFileLogSink : ILogEventSink, ILoggingFailureListener, IDisposable
{
    private readonly ILogEventSink _innerSink;
    private readonly ILogSinkHealthMonitor _healthMonitor;
    private readonly ILogRingBuffer _ringBuffer;
    private readonly TimeProvider _timeProvider;
    private int _degraded;
    private int _disposed;

    public ResilientFileLogSink(
        ILogEventSink innerSink,
        ILogSinkHealthMonitor healthMonitor,
        ILogRingBuffer ringBuffer,
        TimeProvider? timeProvider = null)
    {
        _innerSink = innerSink ?? throw new ArgumentNullException(nameof(innerSink));
        _healthMonitor = healthMonitor ?? throw new ArgumentNullException(nameof(healthMonitor));
        _ringBuffer = ringBuffer ?? throw new ArgumentNullException(nameof(ringBuffer));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);

        if (Volatile.Read(ref _degraded) != 0 || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            _innerSink.Emit(logEvent);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TransitionToDegraded($"File logging degraded to in-memory ring buffer after an I/O error: {ex.Message}", ex);
        }
    }

    public void OnLoggingFailed(
        object sender,
        LoggingFailureKind kind,
        string message,
        IReadOnlyCollection<LogEvent>? events,
        Exception? exception)
    {
        var detail = exception?.Message ?? message;
        TransitionToDegraded(
            $"File logging degraded to in-memory ring buffer after a {kind} error: {detail}",
            exception);
    }

    internal void TransitionToDegraded(string reason, Exception? exception = null)
    {
        if (Interlocked.Exchange(ref _degraded, 1) != 0)
        {
            return;
        }

        _healthMonitor.ReportFileSinkDegraded(reason);
        _ringBuffer.Append(
            _timeProvider.GetUtcNow(),
            LogLevel.Warning,
            typeof(ResilientFileLogSink).FullName!,
            reason,
            exception?.ToString());
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            (_innerSink as IDisposable)?.Dispose();
        }
        catch (IOException)
        {
            // Never throw from log sink shutdown when disk is full or unavailable.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>
/// File lifecycle hook wrapping opened rolling-log streams so mid-run write/flush I/O errors
/// trigger graceful degradation rather than crashing callers.
/// </summary>
internal sealed class ResilientFileStreamHooks : FileLifecycleHooks
{
    private readonly Action<Exception> _onIoError;

    public ResilientFileStreamHooks(Action<Exception> onIoError)
    {
        _onIoError = onIoError ?? throw new ArgumentNullException(nameof(onIoError));
    }

    public override Stream OnFileOpened(string path, Stream underlyingStream, Encoding encoding)
        => new ResilientWriteStream(underlyingStream, _onIoError);

    private sealed class ResilientWriteStream(Stream inner, Action<Exception> onIoError) : Stream
    {
        private bool _degraded;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override void Flush()
            => ExecuteGuarded(() => inner.Flush());

        public override int Read(byte[] buffer, int offset, int count)
            => inner.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin)
            => inner.Seek(offset, origin);

        public override void SetLength(long value)
            => inner.SetLength(value);

        public override void Write(byte[] buffer, int offset, int count)
            => ExecuteGuarded(() => inner.Write(buffer, offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_degraded)
            {
                return;
            }

            try
            {
                inner.Write(buffer);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _degraded = true;
                onIoError(ex);
            }
        }

        private void ExecuteGuarded(Action operation)
        {
            if (_degraded)
            {
                return;
            }

            try
            {
                operation();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _degraded = true;
                onIoError(ex);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try
                {
                    inner.Dispose();
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            base.Dispose(disposing);
        }
    }
}
