using System.Collections.ObjectModel;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Logging;
using AutoQACNative.Core.Settings;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace AutoQACNative.App.ViewModels;

/// <summary>
/// Workbench-wide collapsible bottom live log drawer ViewModel backed by the bounded FIFO
/// <see cref="ILogRingBuffer"/>. Always starts collapsed per #16/#17.
/// </summary>
public sealed partial class LiveLogDrawerViewModel : ObservableObject, IDisposable
{
    private readonly ILogRingBuffer _ringBuffer;
    private readonly ILogSinkHealthMonitor _healthMonitor;
    private readonly IAppPaths _appPaths;
    private readonly IPlatformShellService _platformShellService;
    private bool _disposed;

    public LiveLogDrawerViewModel(
        ILogRingBuffer ringBuffer,
        ILogSinkHealthMonitor healthMonitor,
        IAppPaths appPaths,
        IPlatformShellService platformShellService)
    {
        _ringBuffer = ringBuffer ?? throw new ArgumentNullException(nameof(ringBuffer));
        _healthMonitor = healthMonitor ?? throw new ArgumentNullException(nameof(healthMonitor));
        _appPaths = appPaths ?? throw new ArgumentNullException(nameof(appPaths));
        _platformShellService = platformShellService ?? throw new ArgumentNullException(nameof(platformShellService));

        FilteredEntries = new ObservableCollection<LogEntry>();

        _ringBuffer.Changed += OnRingBufferChanged;
        _healthMonitor.FileSinkDegraded += OnFileSinkDegraded;

        IsFileSinkDegraded = _healthMonitor.IsFileSinkDegraded;
        FileSinkDegradedMessage = _healthMonitor.DegradationReason;

        RebuildFilteredEntries();
    }

    public IReadOnlyList<string> LevelFilterOptions { get; } = ["All", "Info+", "Warn+", "Error"];

    public ObservableCollection<LogEntry> FilteredEntries { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleButtonTooltip))]
    private bool _isExpanded;

    [ObservableProperty]
    private double _drawerHeight = UiPreferences.DefaultLogDrawerHeight;

    [ObservableProperty]
    private string _selectedLevelFilter = "All";

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private bool _autoScroll = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnreadWarnings))]
    private int _unreadWarningCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnreadErrors))]
    private int _unreadErrorCount;

    [ObservableProperty]
    private string _latestPreviewLine = "Ready";

    [ObservableProperty]
    private bool _isFileSinkDegraded;

    [ObservableProperty]
    private string? _fileSinkDegradedMessage;

    public bool HasUnreadWarnings => UnreadWarningCount > 0;

    public bool HasUnreadErrors => UnreadErrorCount > 0;

    public string ToggleButtonTooltip => IsExpanded
        ? "Collapse Live Log Drawer (Ctrl+L)"
        : "Expand Live Log Drawer (Ctrl+L)";

    partial void OnIsExpandedChanged(bool value)
    {
        if (value)
        {
            UnreadWarningCount = 0;
            UnreadErrorCount = 0;
        }
    }

    partial void OnDrawerHeightChanged(double value)
    {
        var clamped = double.IsFinite(value)
            ? Math.Clamp(value, UiPreferences.MinLogDrawerHeight, UiPreferences.MaxLogDrawerHeight)
            : UiPreferences.DefaultLogDrawerHeight;

        if (!clamped.Equals(value))
        {
            DrawerHeight = clamped;
        }
    }

    partial void OnSelectedLevelFilterChanged(string value)
    {
        RebuildFilteredEntries();
    }

    partial void OnSearchQueryChanged(string value)
    {
        RebuildFilteredEntries();
    }

    [RelayCommand]
    private void ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
    }

    [RelayCommand]
    private void ClearLogs()
    {
        _ringBuffer.Clear();
        UnreadWarningCount = 0;
        UnreadErrorCount = 0;
        LatestPreviewLine = "Logs cleared";
        RebuildFilteredEntries();
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        _platformShellService.OpenFolder(_appPaths.LogsDirectory);
    }

    public void ClearSearch()
    {
        SearchQuery = string.Empty;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _ringBuffer.Changed -= OnRingBufferChanged;
        _healthMonitor.FileSinkDegraded -= OnFileSinkDegraded;
    }

    private void OnRingBufferChanged(object? sender, LogRingBufferChangedEventArgs e)
    {
        DispatchToUi(() =>
        {
            if (e.ChangeKind == LogRingBufferChangeKind.Cleared)
            {
                FilteredEntries.Clear();
                UnreadWarningCount = 0;
                UnreadErrorCount = 0;
                return;
            }

            if (e.Entry is { } added)
            {
                LatestPreviewLine = $"[{added.TimestampUtc.ToLocalTime():HH:mm:ss}] [{FormatShortLevel(added.Level)}] {added.Message}";

                if (!IsExpanded)
                {
                    if (added.Level == LogLevel.Warning)
                    {
                        UnreadWarningCount++;
                    }
                    else if (added.Level >= LogLevel.Error)
                    {
                        UnreadErrorCount++;
                    }
                }
            }

            RebuildFilteredEntries();
        });
    }

    private void OnFileSinkDegraded(object? sender, FileSinkDegradedEventArgs e)
    {
        DispatchToUi(() =>
        {
            IsFileSinkDegraded = true;
            FileSinkDegradedMessage = $"File logging degraded (in-memory log buffer active): {e.Reason}";
        });
    }

    private void RebuildFilteredEntries()
    {
        var snapshot = _ringBuffer.Snapshot();
        var minLevel = SelectedLevelFilter switch
        {
            "Info+" => LogLevel.Information,
            "Warn+" => LogLevel.Warning,
            "Error" => LogLevel.Error,
            _ => LogLevel.Trace
        };

        var query = SearchQuery?.Trim();
        var hasQuery = !string.IsNullOrEmpty(query);

        FilteredEntries.Clear();
        foreach (var entry in snapshot)
        {
            if (entry.Level < minLevel)
            {
                continue;
            }

            if (hasQuery
                && !entry.Message.Contains(query!, StringComparison.OrdinalIgnoreCase)
                && !entry.Category.Contains(query!, StringComparison.OrdinalIgnoreCase)
                && (entry.Exception is null || !entry.Exception.Contains(query!, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            FilteredEntries.Add(entry);
        }

        if (snapshot.Count > 0)
        {
            var latest = snapshot[^1];
            LatestPreviewLine = $"[{latest.TimestampUtc.ToLocalTime():HH:mm:ss}] [{FormatShortLevel(latest.Level)}] {latest.Message}";
        }
    }

    private static string FormatShortLevel(LogLevel level) => level switch
    {
        LogLevel.Trace => "VRB",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "FTL",
        _ => "INF"
    };

    private static void DispatchToUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }
}
