using System.Collections.ObjectModel;
using System.Collections.Specialized;
using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Execution;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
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
    private const double AutoScrollBottomToleranceDips = 4.0;
    private const double ScrollDirectionEpsilon = 0.5;

    private readonly ILogRingBuffer _ringBuffer;
    private readonly ILogSinkHealthMonitor _healthMonitor;
    private readonly IAppPaths _appPaths;
    private readonly IPlatformShellService _platformShellService;
    private readonly IDiagnosticBundleService? _diagnosticBundleService;
    private readonly ISettingsService? _settingsService;
    private readonly IUiaAnnouncementService? _uiaAnnouncements;
    private readonly IUiDispatcher _uiDispatcher;

    private int _ownSettingsUpdateDepth;
    private bool _isInternalAutoScrollUpdate;
    private bool _disposed;
    private TargetGame? _activeTargetGame;
    private ResolvedGameEnvironment? _activeGameEnvironment;
    private LootMetadataSnapshot? _activeLootSnapshot;
    private CleaningEngineOptions? _activeEngineOptions;

    public LiveLogDrawerViewModel(
        ILogRingBuffer ringBuffer,
        ILogSinkHealthMonitor healthMonitor,
        IAppPaths appPaths,
        IPlatformShellService platformShellService)
        : this(
            ringBuffer,
            healthMonitor,
            appPaths,
            platformShellService,
            diagnosticBundleService: null,
            settingsService: null,
            uiaAnnouncements: null,
            uiDispatcher: null)
    {
    }

    public LiveLogDrawerViewModel(
        ILogRingBuffer ringBuffer,
        ILogSinkHealthMonitor healthMonitor,
        IAppPaths appPaths,
        IPlatformShellService platformShellService,
        IDiagnosticBundleService? diagnosticBundleService = null,
        ISettingsService? settingsService = null,
        IUiaAnnouncementService? uiaAnnouncements = null,
        IUiDispatcher? uiDispatcher = null)
    {
        _ringBuffer = ringBuffer ?? throw new ArgumentNullException(nameof(ringBuffer));
        _healthMonitor = healthMonitor ?? throw new ArgumentNullException(nameof(healthMonitor));
        _appPaths = appPaths ?? throw new ArgumentNullException(nameof(appPaths));
        _platformShellService = platformShellService ?? throw new ArgumentNullException(nameof(platformShellService));
        _diagnosticBundleService = diagnosticBundleService;
        _settingsService = settingsService;
        _uiaAnnouncements = uiaAnnouncements;
        _uiDispatcher = uiDispatcher ?? AvaloniaUiDispatcher.Instance;

        FilteredEntries = new ObservableCollection<LiveLogEntryViewModel>();
        FilteredEntries.CollectionChanged += OnFilteredEntriesCollectionChanged;

        _ringBuffer.Changed += OnRingBufferChanged;
        _healthMonitor.FileSinkDegraded += OnFileSinkDegraded;

        IsFileSinkDegraded = _healthMonitor.IsFileSinkDegraded;
        if (IsFileSinkDegraded && !string.IsNullOrWhiteSpace(_healthMonitor.DegradationReason))
        {
            FileSinkDegradedMessage = FormatFileSinkDegradedNotice(_healthMonitor.DegradationReason);
        }

        if (_settingsService is not null)
        {
            ApplyUiPreferences(_settingsService.Current.Ui);
        }

        RebuildFilteredEntries();
    }

    public IReadOnlyList<string> LevelFilterOptions { get; } = ["All", "Info+", "Warn+", "Error"];

    public ObservableCollection<LiveLogEntryViewModel> FilteredEntries { get; }

    /// <summary>
    /// True while this ViewModel is persisting its own <see cref="UiPreferences.LogDrawerHeight"/>
    /// change to <see cref="ISettingsService"/> so host listeners can avoid echo loops.
    /// </summary>
    public bool IsPersistingOwnSettings => Volatile.Read(ref _ownSettingsUpdateDepth) > 0;

    /// <summary>
    /// Optional clipboard writer seam attached by <see cref="Views.Shell.LiveLogDrawerView"/>
    /// or supplied directly in unit tests.
    /// </summary>
    public Func<string, Task>? ClipboardWriter { get; set; }

    /// <summary>
    /// Optional pre-export confirmation dialog seam for Export Diagnostic Bundle.
    /// Attached by <see cref="Views.Shell.LiveLogDrawerView"/> or supplied directly in unit tests.
    /// </summary>
    public Func<DiagnosticBundleExportDialogViewModel, Task<bool>>? DiagnosticBundleConfirmationHandler { get; set; }

    /// <summary>
    /// Optional save file path picker seam taking the suggested <c>.zip</c> filename and returning
    /// the chosen destination path (or <see langword="null"/> when cancelled).
    /// </summary>
    public Func<string, Task<string?>>? DiagnosticBundleSavePathPicker { get; set; }

    /// <summary>
    /// Raised when contextual <c>Ctrl+F</c> should focus the drawer's search box.
    /// </summary>
    public event EventHandler? FocusSearchRequested;

    /// <summary>
    /// Raised when the log feed should scroll programmatically to the latest entry at the bottom.
    /// </summary>
    public event EventHandler? ScrollToBottomRequested;

    /// <summary>
    /// Raised after a vertical splitter drag or explicit resize commits a clamped drawer height.
    /// </summary>
    public event EventHandler<double>? DrawerHeightCommitted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleButtonTooltip))]
    private bool _isExpanded;

    [ObservableProperty]
    private double _drawerHeight = UiPreferences.DefaultLogDrawerHeight;

    [ObservableProperty]
    private string _selectedLevelFilter = "All";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchQuery))]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private bool _autoScroll = true;

    [ObservableProperty]
    private bool _isAutoScrollPausedByUserScroll;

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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusFeedback))]
    private string? _statusFeedbackMessage;

    [ObservableProperty]
    private bool _isStatusFeedbackError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExportDiagnosticBundle))]
    [NotifyCanExecuteChangedFor(nameof(ExportDiagnosticBundleCommand))]
    private bool _isExportingDiagnosticBundle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastExportedBundle))]
    [NotifyCanExecuteChangedFor(nameof(RevealLastExportedBundleCommand))]
    private string? _lastExportedBundlePath;

    public bool HasUnreadWarnings => UnreadWarningCount > 0;

    public bool HasUnreadErrors => UnreadErrorCount > 0;

    public bool HasSearchQuery => !string.IsNullOrWhiteSpace(SearchQuery);

    public bool HasFilteredEntries => FilteredEntries.Count > 0;

    public bool HasStatusFeedback => !string.IsNullOrWhiteSpace(StatusFeedbackMessage);

    public bool CanCopyVisible => FilteredEntries.Count > 0;

    public bool CanExportDiagnosticBundle => _diagnosticBundleService is not null && !IsExportingDiagnosticBundle;

    public bool HasLastExportedBundle => !string.IsNullOrWhiteSpace(LastExportedBundlePath);

    public string ToggleButtonTooltip => IsExpanded
        ? "Collapse Live Log Drawer (Ctrl+L)"
        : "Expand Live Log Drawer (Ctrl+L)";

    partial void OnIsExpandedChanged(bool value)
    {
        if (value)
        {
            UnreadWarningCount = 0;
            UnreadErrorCount = 0;

            if (AutoScroll && FilteredEntries.Count > 0)
            {
                ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    partial void OnDrawerHeightChanged(double value)
    {
        var clamped = ClampDrawerHeight(value);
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

    partial void OnAutoScrollChanged(bool value)
    {
        if (_isInternalAutoScrollUpdate)
        {
            return;
        }

        if (value)
        {
            IsAutoScrollPausedByUserScroll = false;
            ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            // Explicit user uncheck clears the auto-paused flag so downward scrolling won't override intent.
            IsAutoScrollPausedByUserScroll = false;
        }
    }

    public void ApplyUiPreferences(UiPreferences? preferences)
    {
        var normalized = (preferences ?? UiPreferences.Default).Normalize();
        DrawerHeight = normalized.LogDrawerHeight;
    }

    /// <summary>
    /// Updates the active Target Game, detected environment, LOOT snapshot, and optional engine
    /// overrides included in <c>diagnostics.json</c> when exporting a Diagnostic Bundle.
    /// </summary>
    public void UpdateDiagnosticContext(
        TargetGame targetGame,
        ResolvedGameEnvironment? gameEnvironment = null,
        LootMetadataSnapshot? lootSnapshot = null,
        CleaningEngineOptions? engineOptions = null)
    {
        _activeTargetGame = targetGame;
        _activeGameEnvironment = gameEnvironment;
        _activeLootSnapshot = lootSnapshot;
        _activeEngineOptions = engineOptions;
    }

    public DiagnosticBundleRequest BuildDiagnosticBundleRequest(bool redactPaths = true)
    {
        var targetGame = _activeTargetGame
            ?? _settingsService?.Current.LastSelectedGame
            ?? TargetGame.SkyrimSE;

        return new DiagnosticBundleRequest
        {
            TargetGame = targetGame,
            RedactPaths = redactPaths,
            GameEnvironment = _activeGameEnvironment,
            LootSnapshot = _activeLootSnapshot,
            EngineOptions = _activeEngineOptions
        };
    }

    public async Task CommitDrawerHeightAsync(double height, CancellationToken cancellationToken = default)
    {
        var clamped = ClampDrawerHeight(height);
        DrawerHeight = clamped;

        if (_settingsService is not null)
        {
            Interlocked.Increment(ref _ownSettingsUpdateDepth);
            try
            {
                await _settingsService.UpdateAsync(
                    s => s with
                    {
                        Ui = s.Ui with { LogDrawerHeight = clamped }
                    },
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                SetStatusFeedback($"Could not persist drawer height: {ex.Message}", isError: true);
            }
            finally
            {
                Interlocked.Decrement(ref _ownSettingsUpdateDepth);
            }
        }

        DrawerHeightCommitted?.Invoke(this, clamped);
    }

    /// <summary>
    /// Requests keyboard focus on the drawer's search input (contextual <c>Ctrl+F</c> hook).
    /// </summary>
    public void RequestFocusSearch()
    {
        FocusSearchRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Evaluates a scroll change from the virtualized log viewport to automatically pause
    /// <see cref="AutoScroll"/> on manual upward scroll and resume if the user scrolls back to bottom.
    /// </summary>
    public void HandleViewportScrolled(double offsetDeltaY, double offsetY, double viewportHeight, double extentHeight)
    {
        if (!double.IsFinite(offsetDeltaY)
            || !double.IsFinite(offsetY)
            || !double.IsFinite(viewportHeight)
            || !double.IsFinite(extentHeight))
        {
            return;
        }

        var maxOffset = Math.Max(0, extentHeight - viewportHeight);
        if (maxOffset <= AutoScrollBottomToleranceDips)
        {
            return;
        }

        var distanceFromBottom = maxOffset - offsetY;

        if (offsetDeltaY < -ScrollDirectionEpsilon
            && AutoScroll
            && distanceFromBottom > AutoScrollBottomToleranceDips)
        {
            SetAutoScrollInternal(enabled: false, pausedByUserScroll: true);
            return;
        }

        if (offsetDeltaY > ScrollDirectionEpsilon
            && !AutoScroll
            && IsAutoScrollPausedByUserScroll
            && distanceFromBottom <= AutoScrollBottomToleranceDips)
        {
            SetAutoScrollInternal(enabled: true, pausedByUserScroll: false);
        }
    }

    public string FormatVisibleLogsText()
        => string.Join(Environment.NewLine, FilteredEntries.Select(static e => e.FormattedLine));

    [RelayCommand]
    private void ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
    }

    [RelayCommand]
    public void ClearSearch()
    {
        SearchQuery = string.Empty;
    }

    [RelayCommand]
    private void ClearLogs()
    {
        _ringBuffer.Clear();
        FilteredEntries.Clear();
        UnreadWarningCount = 0;
        UnreadErrorCount = 0;
        LatestPreviewLine = "Logs cleared";
        ClearStatusFeedback();
    }

    [RelayCommand(CanExecute = nameof(CanCopyVisible))]
    private async Task CopyVisibleAsync()
    {
        if (FilteredEntries.Count == 0)
        {
            return;
        }

        var count = FilteredEntries.Count;
        var text = FormatVisibleLogsText();

        try
        {
            if (ClipboardWriter is not null)
            {
                await ClipboardWriter(text);
            }

            var noun = count == 1 ? "entry" : "entries";
            var feedback = $"Copied {count} visible log {noun} to clipboard.";
            SetStatusFeedback(feedback, isError: false);
            _uiaAnnouncements?.AnnouncePolite(feedback, category: "live-log-action", bypassThrottle: true);
        }
        catch (Exception ex)
        {
            var error = $"Failed to copy visible logs: {ex.Message}";
            SetStatusFeedback(error, isError: true);
            _uiaAnnouncements?.AnnouncePolite(error, category: "live-log-action", bypassThrottle: true);
        }
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        try
        {
            _platformShellService.OpenFolder(_appPaths.LogsDirectory);
        }
        catch (Exception ex)
        {
            var error = $"Could not open logs folder: {ex.Message}";
            SetStatusFeedback(error, isError: true);
            _uiaAnnouncements?.AnnouncePolite(error, category: "live-log-action", bypassThrottle: true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanExportDiagnosticBundle))]
    private async Task ExportDiagnosticBundleAsync(CancellationToken cancellationToken = default)
    {
        if (_diagnosticBundleService is null || IsExportingDiagnosticBundle)
        {
            return;
        }

        IsExportingDiagnosticBundle = true;
        try
        {
            var initialPreview = await _diagnosticBundleService.PreviewBundleAsync(
                BuildDiagnosticBundleRequest(redactPaths: true),
                cancellationToken);

            var dialogVm = new DiagnosticBundleExportDialogViewModel(
                initialPreview,
                isFileSinkDegraded: IsFileSinkDegraded,
                fileSinkDegradedReason: _healthMonitor.DegradationReason ?? FileSinkDegradedMessage,
                refreshPreviewAsync: (redact, ct) =>
                    _diagnosticBundleService.PreviewBundleAsync(BuildDiagnosticBundleRequest(redact), ct));

            var confirmationHandler = DiagnosticBundleConfirmationHandler;
            if (confirmationHandler is null)
            {
                return;
            }

            var confirmed = await confirmationHandler(dialogVm);
            if (!confirmed)
            {
                return;
            }

            var savePathPicker = DiagnosticBundleSavePathPicker;
            if (savePathPicker is null)
            {
                return;
            }

            var destinationPath = await savePathPicker(dialogVm.SuggestedArchiveFileName);
            if (string.IsNullOrWhiteSpace(destinationPath))
            {
                return;
            }

            var result = await _diagnosticBundleService.CreateBundleAsync(
                BuildDiagnosticBundleRequest(dialogVm.RedactPaths),
                destinationPath,
                cancellationToken);

            LastExportedBundlePath = result.ArchiveFilePath;
            var fileName = Path.GetFileName(result.ArchiveFilePath);
            var sizeText = DiagnosticBundleEntryItemViewModel.FormatByteSize(result.ArchiveSizeBytes);
            var fileCountNoun = result.Entries.Count == 1 ? "file" : "files";
            var feedback = $"Diagnostic Bundle exported: {fileName} ({sizeText}, {result.Entries.Count} {fileCountNoun}).";
            if (result.Warnings.Count > 0)
            {
                feedback = $"{feedback} {result.Warnings[0]}";
            }

            SetStatusFeedback(feedback, isError: false);
            _uiaAnnouncements?.AnnouncePolite(feedback, category: "diagnostic-bundle", bypassThrottle: true);
        }
        catch (OperationCanceledException)
        {
            // Expected when user cancels or window shuts down.
        }
        catch (Exception ex)
        {
            var error = $"Diagnostic Bundle export failed: {ex.Message}";
            SetStatusFeedback(error, isError: true);
            _uiaAnnouncements?.AnnouncePolite(error, category: "diagnostic-bundle", bypassThrottle: true);
        }
        finally
        {
            IsExportingDiagnosticBundle = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasLastExportedBundle))]
    private void RevealLastExportedBundle()
    {
        if (string.IsNullOrWhiteSpace(LastExportedBundlePath))
        {
            return;
        }

        try
        {
            _platformShellService.RevealFileInExplorer(LastExportedBundlePath);
        }
        catch (Exception ex)
        {
            var error = $"Could not reveal Diagnostic Bundle: {ex.Message}";
            SetStatusFeedback(error, isError: true);
            _uiaAnnouncements?.AnnouncePolite(error, category: "diagnostic-bundle", bypassThrottle: true);
        }
    }

    [RelayCommand]
    private void DismissStatusFeedback()
    {
        ClearStatusFeedback();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        FilteredEntries.CollectionChanged -= OnFilteredEntriesCollectionChanged;
        _ringBuffer.Changed -= OnRingBufferChanged;
        _healthMonitor.FileSinkDegraded -= OnFileSinkDegraded;
    }

    private void OnFilteredEntriesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasFilteredEntries));
        OnPropertyChanged(nameof(CanCopyVisible));
        CopyVisibleCommand.NotifyCanExecuteChanged();
    }

    private void OnRingBufferChanged(object? sender, LogRingBufferChangedEventArgs e)
    {
        DispatchToUi(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (e.ChangeKind == LogRingBufferChangeKind.Cleared)
            {
                FilteredEntries.Clear();
                UnreadWarningCount = 0;
                UnreadErrorCount = 0;
                LatestPreviewLine = "Logs cleared";
                return;
            }

            if (e.Entry is { } added)
            {
                if (IsSignificantPreviewEntry(added))
                {
                    LatestPreviewLine = LiveLogEntryViewModel.FormatPreviewLine(added);
                }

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

                var appended = false;
                if (MatchesCurrentFilter(added))
                {
                    FilteredEntries.Add(new LiveLogEntryViewModel(added));
                    appended = true;
                }

                TrimEvictedEntries(added.SequenceId);

                if (appended && IsExpanded && AutoScroll)
                {
                    ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);
                }
            }
        });
    }

    private void OnFileSinkDegraded(object? sender, FileSinkDegradedEventArgs e)
    {
        DispatchToUi(() =>
        {
            if (_disposed)
            {
                return;
            }

            IsFileSinkDegraded = true;
            FileSinkDegradedMessage = FormatFileSinkDegradedNotice(e.Reason);
            _uiaAnnouncements?.AnnouncePolite(
                FileSinkDegradedMessage,
                category: "log-sink-health",
                bypassThrottle: true);
        });
    }

    private void RebuildFilteredEntries()
    {
        var snapshot = _ringBuffer.Snapshot();

        FilteredEntries.Clear();
        LogEntry? latestSignificant = null;

        foreach (var entry in snapshot)
        {
            if (IsSignificantPreviewEntry(entry))
            {
                latestSignificant = entry;
            }

            if (MatchesCurrentFilter(entry))
            {
                FilteredEntries.Add(new LiveLogEntryViewModel(entry));
            }
        }

        if (latestSignificant is not null)
        {
            LatestPreviewLine = LiveLogEntryViewModel.FormatPreviewLine(latestSignificant);
        }

        if (IsExpanded && AutoScroll && FilteredEntries.Count > 0)
        {
            ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void TrimEvictedEntries(long latestSequenceId)
    {
        var capacity = _ringBuffer.Capacity;
        if (capacity <= 0 || FilteredEntries.Count == 0)
        {
            return;
        }

        var oldestRetainedSequenceId = latestSequenceId - capacity + 1;
        while (FilteredEntries.Count > 0
               && (FilteredEntries.Count > capacity || FilteredEntries[0].SequenceId < oldestRetainedSequenceId))
        {
            FilteredEntries.RemoveAt(0);
        }
    }

    private bool MatchesCurrentFilter(LogEntry entry)
    {
        var minLevel = SelectedLevelFilter switch
        {
            "Info+" => LogLevel.Information,
            "Warn+" => LogLevel.Warning,
            "Error" => LogLevel.Error,
            _ => LogLevel.Trace
        };

        if (entry.Level < minLevel)
        {
            return false;
        }

        var query = SearchQuery?.Trim();
        if (string.IsNullOrEmpty(query))
        {
            return true;
        }

        return entry.Message.Contains(query, StringComparison.OrdinalIgnoreCase)
            || entry.Category.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (entry.Exception is not null && entry.Exception.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private void SetAutoScrollInternal(bool enabled, bool pausedByUserScroll)
    {
        _isInternalAutoScrollUpdate = true;
        try
        {
            IsAutoScrollPausedByUserScroll = pausedByUserScroll;
            AutoScroll = enabled;
        }
        finally
        {
            _isInternalAutoScrollUpdate = false;
        }
    }

    private void SetStatusFeedback(string message, bool isError)
    {
        IsStatusFeedbackError = isError;
        StatusFeedbackMessage = message;
    }

    private void ClearStatusFeedback()
    {
        IsStatusFeedbackError = false;
        StatusFeedbackMessage = null;
    }

    private static bool IsSignificantPreviewEntry(LogEntry entry)
        => entry.Level >= LogLevel.Information;

    private static double ClampDrawerHeight(double value)
        => double.IsFinite(value)
            ? Math.Clamp(value, UiPreferences.MinLogDrawerHeight, UiPreferences.MaxLogDrawerHeight)
            : UiPreferences.DefaultLogDrawerHeight;

    private static string FormatFileSinkDegradedNotice(string reason)
        => $"File logging degraded (in-memory log buffer active): {reason}";

    private void DispatchToUi(Action action)
    {
        if (_uiDispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _uiDispatcher.Post(action, DispatcherPriority.Normal);
        }
    }
}
