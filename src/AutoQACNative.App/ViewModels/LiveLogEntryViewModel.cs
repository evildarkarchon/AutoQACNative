using System.Globalization;
using System.Text;
using AutoQACNative.Core.Logging;
using Microsoft.Extensions.Logging;

namespace AutoQACNative.App.ViewModels;

/// <summary>
/// Immutable presentation projection of a <see cref="LogEntry"/> for the virtualized
/// monospace live log drawer feed and clipboard export.
/// </summary>
public sealed class LiveLogEntryViewModel
{
    public LiveLogEntryViewModel(LogEntry entry)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));

        var localTime = entry.TimestampUtc.ToLocalTime();
        TimestampText = localTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        FullTimestampText = localTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
        LevelTag = FormatShortLevel(entry.Level);
        LevelAccessibleName = FormatAccessibleLevel(entry.Level);
        ShortCategory = ExtractShortCategory(entry.Category);
        SingleLineMessage = CollapseToSingleLine(entry.Message);
        FormattedLine = BuildFormattedLine(FullTimestampText, LevelTag, entry.Category, entry.Message, entry.Exception);
        AccessibleSummary = $"{TimestampText} {LevelAccessibleName} {ShortCategory}: {SingleLineMessage}";
    }

    public LogEntry Entry { get; }

    public long SequenceId => Entry.SequenceId;

    public DateTimeOffset TimestampUtc => Entry.TimestampUtc;

    public LogLevel Level => Entry.Level;

    public string Category => Entry.Category;

    public string ShortCategory { get; }

    public string Message => Entry.Message;

    public string SingleLineMessage { get; }

    public string? Exception => Entry.Exception;

    public bool HasException => !string.IsNullOrWhiteSpace(Entry.Exception);

    public string TimestampText { get; }

    public string FullTimestampText { get; }

    public string LevelTag { get; }

    public string LevelAccessibleName { get; }

    public string FormattedLine { get; }

    public string AccessibleSummary { get; }

    public bool IsWarning => Entry.Level == LogLevel.Warning;

    public bool IsError => Entry.Level >= LogLevel.Error;

    public bool IsInfo => Entry.Level == LogLevel.Information;

    public bool IsDebugOrTrace => Entry.Level <= LogLevel.Debug;

    public static string FormatShortLevel(LogLevel level) => level switch
    {
        LogLevel.Trace => "VRB",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "FTL",
        _ => "INF"
    };

    public static string FormatPreviewLine(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var localTime = entry.TimestampUtc.ToLocalTime();
        var singleLine = CollapseToSingleLine(entry.Message);
        return $"[{localTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}] [{FormatShortLevel(entry.Level)}] {singleLine}";
    }

    public static string CollapseToSingleLine(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        var lastWasWhitespace = false;

        foreach (var ch in text)
        {
            if (ch is '\r' or '\n' or '\t')
            {
                if (!lastWasWhitespace && builder.Length > 0)
                {
                    builder.Append(' ');
                    lastWasWhitespace = true;
                }
            }
            else if (ch == ' ')
            {
                if (!lastWasWhitespace && builder.Length > 0)
                {
                    builder.Append(' ');
                    lastWasWhitespace = true;
                }
            }
            else
            {
                builder.Append(ch);
                lastWasWhitespace = false;
            }
        }

        return builder.ToString().TrimEnd();
    }

    private static string FormatAccessibleLevel(LogLevel level) => level switch
    {
        LogLevel.Trace => "Verbose",
        LogLevel.Debug => "Debug",
        LogLevel.Information => "Information",
        LogLevel.Warning => "Warning",
        LogLevel.Error => "Error",
        LogLevel.Critical => "Critical",
        _ => "Information"
    };

    private static string ExtractShortCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category))
        {
            return "AutoQACNative";
        }

        var trimmed = category.Trim();
        var lastDot = trimmed.LastIndexOf('.');
        return lastDot >= 0 && lastDot + 1 < trimmed.Length
            ? trimmed[(lastDot + 1)..]
            : trimmed;
    }

    private static string BuildFormattedLine(
        string fullTimestamp,
        string levelTag,
        string category,
        string message,
        string? exception)
    {
        var header = $"[{fullTimestamp}] [{levelTag}] [{category}] {message}";
        return string.IsNullOrWhiteSpace(exception)
            ? header
            : $"{header}{Environment.NewLine}{exception}";
    }
}
