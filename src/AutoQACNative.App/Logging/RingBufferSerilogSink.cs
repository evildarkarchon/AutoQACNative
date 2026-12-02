using AutoQACNative.Core.Abstractions;
using Microsoft.Extensions.Logging;
using Serilog.Core;
using Serilog.Events;

namespace AutoQACNative.App.Logging;

/// <summary>
/// Serilog sink forwarding log events into the Core bounded FIFO <see cref="ILogRingBuffer"/>.
/// </summary>
public sealed class RingBufferSerilogSink : ILogEventSink
{
    private readonly ILogRingBuffer _ringBuffer;

    public RingBufferSerilogSink(ILogRingBuffer ringBuffer)
    {
        _ringBuffer = ringBuffer ?? throw new ArgumentNullException(nameof(ringBuffer));
    }

    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);

        var category = ExtractSourceContext(logEvent);
        var message = logEvent.RenderMessage();
        var exception = logEvent.Exception?.ToString();

        _ringBuffer.Append(
            logEvent.Timestamp,
            MapLevel(logEvent.Level),
            category,
            message,
            exception);
    }

    private static string ExtractSourceContext(LogEvent logEvent)
    {
        if (logEvent.Properties.TryGetValue(Constants.SourceContextPropertyName, out var value)
            && value is ScalarValue { Value: string sourceContext }
            && !string.IsNullOrWhiteSpace(sourceContext))
        {
            return sourceContext;
        }

        return "AutoQACNative";
    }

    private static LogLevel MapLevel(LogEventLevel level) => level switch
    {
        LogEventLevel.Verbose => LogLevel.Trace,
        LogEventLevel.Debug => LogLevel.Debug,
        LogEventLevel.Information => LogLevel.Information,
        LogEventLevel.Warning => LogLevel.Warning,
        LogEventLevel.Error => LogLevel.Error,
        LogEventLevel.Fatal => LogLevel.Critical,
        _ => LogLevel.Information
    };
}
