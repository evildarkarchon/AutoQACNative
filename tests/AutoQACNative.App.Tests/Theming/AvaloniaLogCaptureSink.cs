using System.Collections.Concurrent;
using Avalonia.Logging;

namespace AutoQACNative.App.Tests.Theming;

internal sealed record CapturedAvaloniaLogEntry(
    LogEventLevel Level,
    string Area,
    string SourceType,
    string Message);

/// <summary>
/// Temporarily intercepts <see cref="Logger.Sink"/> during headless UI tests so Avalonia
/// binding, resource lookup, style, and template warnings/errors fail tests loudly.
/// </summary>
internal sealed class AvaloniaLogCaptureSink : ILogSink, IDisposable
{
    private readonly ILogSink? _previousSink;
    private readonly LogEventLevel _minimumLevel;
    private readonly ConcurrentQueue<CapturedAvaloniaLogEntry> _entries = new();
    private bool _disposed;

    public AvaloniaLogCaptureSink(LogEventLevel minimumLevel = LogEventLevel.Warning)
    {
        _minimumLevel = minimumLevel;
        _previousSink = Logger.Sink;
        Logger.Sink = this;
    }

    public IReadOnlyList<CapturedAvaloniaLogEntry> Entries => [.. _entries];

    public IReadOnlyList<CapturedAvaloniaLogEntry> Errors
        => [.. _entries.Where(static e => e.Level >= LogEventLevel.Error)];

    public IReadOnlyList<CapturedAvaloniaLogEntry> WarningsAndErrors
        => [.. _entries.Where(static e => e.Level >= LogEventLevel.Warning)];

    public void Clear()
    {
        while (_entries.TryDequeue(out _))
        {
        }
    }

    public bool IsEnabled(LogEventLevel level, string area)
        => level >= _minimumLevel || (_previousSink?.IsEnabled(level, area) ?? false);

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate)
    {
        if (level >= _minimumLevel)
        {
            _entries.Enqueue(new CapturedAvaloniaLogEntry(
                level,
                area,
                source?.GetType().Name ?? "(none)",
                messageTemplate));
        }

        _previousSink?.Log(level, area, source, messageTemplate);
    }

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
    {
        if (level >= _minimumLevel)
        {
            var rendered = FormatMessage(messageTemplate, propertyValues);
            _entries.Enqueue(new CapturedAvaloniaLogEntry(
                level,
                area,
                source?.GetType().Name ?? "(none)",
                rendered));
        }

        _previousSink?.Log(level, area, source, messageTemplate, propertyValues);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (ReferenceEquals(Logger.Sink, this))
        {
            Logger.Sink = _previousSink;
        }
    }

    private static string FormatMessage(string template, object?[] values)
    {
        if (values.Length == 0)
        {
            return template;
        }

        var parts = values.Select(static v => v?.ToString() ?? "null");
        return $"{template} [{string.Join(", ", parts)}]";
    }
}
