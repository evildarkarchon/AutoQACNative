using System.Collections.ObjectModel;
using System.ComponentModel;
using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Controls;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Event arguments emitted when the user triggers a single-Plugin quick action ("Dry Run this Plugin" or
/// "Clean this Plugin") without modifying multi-Plugin Cleaning Queue checkboxes.
/// </summary>
public sealed class SinglePluginRunRequestedEventArgs(PluginKey plugin, CleaningMode mode) : EventArgs
{
    public PluginKey Plugin { get; } = plugin;

    public CleaningMode Mode { get; } = mode;
}

/// <summary>
/// Summary returned by <see cref="CleanViewModel.ToggleQueueSelectionForRows"/> (keyboard Space multi-row toggle).
/// </summary>
public sealed record QueueMultiToggleResult(
    int ToggledCount,
    int SkippedProtectedCount,
    bool NewQueuedState);

/// <summary>
/// Summary returned by <see cref="CleanViewModel.SelectPluginsByKeys"/> when applying a specific
/// Cleaning Queue selection (for example, handing a Dry Run queue from Report to Clean).
/// </summary>
public sealed record QueueSelectionApplyResult(
    int SelectedCount,
    IReadOnlyList<PluginKey> MissingFromLoadOrder,
    IReadOnlyList<PluginKey> ExcludedProtectedPlugins);

/// <summary>
/// View host ViewModel for the Clean (Cleaning Queue &amp; Plugin Inspector) workbench view.
/// Coordinates queue loading, filter chips, search, LOOT-Dirty selection preset, Space multi-row toggling,
/// pre-flight topological-order preview, single-Plugin quick actions, collapsible Plugin Inspector
/// (with confirmation-gated Skip List override &amp; layout persistence), and live execution progress.
/// </summary>
public sealed partial class CleanViewModel : PageViewModelBase
{
    private readonly ILoadOrderResolver? _loadOrderResolver;
    private readonly ICleaningQueueSorter? _cleaningQueueSorter;
    private readonly ISkipListService? _skipListService;
    private readonly ILootMetadataService? _lootMetadataService;
    private readonly ISettingsService? _settingsService;
    private readonly IUiaAnnouncementService? _uiaAnnouncementService;

    private readonly Dictionary<PluginKey, CleanQueuePluginRowViewModel> _rowsByPlugin = new();
    private readonly List<PluginKey> _queuedSelectionOrder = [];
    private readonly HashSet<PluginKey> _activeRunPlugins = [];

    private bool _suppressInspectorPersistence;
    private bool _suppressFilterSync;
    private bool _isBatchUpdatingQueue;
    private int _ownSettingsUpdateDepth;
    private int _activeQueueLoads;

    public CleanViewModel()
        : this(
            loadOrderResolver: null,
            cleaningQueueSorter: null,
            skipListService: null,
            lootMetadataService: null,
            settingsService: null,
            uiaAnnouncementService: null)
    {
    }

    public CleanViewModel(
        ILoadOrderResolver? loadOrderResolver = null,
        ICleaningQueueSorter? cleaningQueueSorter = null,
        ISkipListService? skipListService = null,
        ILootMetadataService? lootMetadataService = null,
        ISettingsService? settingsService = null,
        IUiaAnnouncementService? uiaAnnouncementService = null)
        : base(
            NavigationSection.Clean,
            title: "Clean",
            emptyStateTitle: "No Plugins Loaded",
            emptyStateDescription: "Select a detected Target Game installation or configure a Data/ override in Settings to inspect your Cleaning Queue.",
            emptyStateActionLabel: "Open Settings")
    {
        _loadOrderResolver = loadOrderResolver;
        _cleaningQueueSorter = cleaningQueueSorter;
        _skipListService = skipListService;
        _lootMetadataService = lootMetadataService;
        _settingsService = settingsService;
        _uiaAnnouncementService = uiaAnnouncementService;

        AllPlugins = new ObservableCollection<CleanQueuePluginRowViewModel>();
        VisiblePlugins = new ObservableCollection<CleanQueuePluginRowViewModel>();

        Inspector = new PluginInspectorViewModel(
            requestOverrideCallback: row => RequestOverride(row),
            restoreDefaultCallback: row => RestoreDefaultProtectionAsync(row));

        ExecutionStatus = new CleanExecutionStatusViewModel();
        ExecutionStatus.CancelRunRequested += OnExecutionStatusCancelRunRequested;

        RestoreDefaultProtectionCommand = new AsyncRelayCommand<CleanQueuePluginRowViewModel?>(
            row => RestoreDefaultProtectionAsync(row),
            CanRestoreDefaultForRow);

        PropertyChanged += OnSelfPropertyChanged;
    }

    internal bool IsPersistingOwnSettings => _ownSettingsUpdateDepth > 0;

    public IAsyncRelayCommand<CleanQueuePluginRowViewModel?> RestoreDefaultProtectionCommand { get; }

    public ObservableCollection<CleanQueuePluginRowViewModel> AllPlugins { get; }

    public ObservableCollection<CleanQueuePluginRowViewModel> VisiblePlugins { get; }

    public PluginInspectorViewModel Inspector { get; }

    public CleanExecutionStatusViewModel ExecutionStatus { get; }

    public ResolvedLoadOrder? CurrentLoadOrder { get; private set; }

    public LootMetadataSnapshot? CurrentLootSnapshot { get; private set; }

    public CleaningQueuePlan? CurrentQueuePlan { get; private set; }

    public SelectLootDirtyResult? LastLootDirtySelectionResult { get; private set; }

    [ObservableProperty]
    private CleanQueuePluginRowViewModel? _selectedPlugin;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInspectorEffectivelyVisible))]
    private bool _isInspectorExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInspectorEffectivelyVisible))]
    private bool _isInspectorCollapsedByWidth;

    [ObservableProperty]
    private double _inspectorWidth = UiPreferences.DefaultInspectorWidth;

    [ObservableProperty]
    private int _queuedPluginCount;

    [ObservableProperty]
    private string _selectedFilter = CleanQueueFilterLabels.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllFilterSelected))]
    [NotifyPropertyChangedFor(nameof(IsQueuedFilterSelected))]
    [NotifyPropertyChangedFor(nameof(IsLootDirtyFilterSelected))]
    [NotifyPropertyChangedFor(nameof(IsSkipListFilterSelected))]
    [NotifyPropertyChangedFor(nameof(IsIssuesFilterSelected))]
    private CleanQueueFilterKind _selectedFilterKind = CleanQueueFilterKind.All;

    [ObservableProperty]
    private int _allPluginCount;

    [ObservableProperty]
    private int _lootDirtyCount;

    [ObservableProperty]
    private int _skipListCount;

    [ObservableProperty]
    private int _issuesCount;

    [ObservableProperty]
    private bool _isLoadingQueue;

    [ObservableProperty]
    private bool _isSkipListCorrupt;

    [ObservableProperty]
    private bool _isReducedMotionEnabled;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private bool _showTopologicalOrderPreview;

    [ObservableProperty]
    private string _topologicalOrderSummary = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<PluginKey> _plannedExecutionOrder = Array.Empty<PluginKey>();

    [ObservableProperty]
    private IReadOnlyList<string> _queuedMissingMasterDiagnostics = Array.Empty<string>();

    /// <summary>
    /// True only when the user wants the Inspector open AND the window width is at or above the 1024-DIP breakpoint.
    /// </summary>
    public bool IsInspectorEffectivelyVisible => IsInspectorExpanded && !IsInspectorCollapsedByWidth;

    public bool IsAllFilterSelected => SelectedFilterKind == CleanQueueFilterKind.All;

    public bool IsQueuedFilterSelected => SelectedFilterKind == CleanQueueFilterKind.Queued;

    public bool IsLootDirtyFilterSelected => SelectedFilterKind == CleanQueueFilterKind.LootDirty;

    public bool IsSkipListFilterSelected => SelectedFilterKind == CleanQueueFilterKind.SkipList;

    public bool IsIssuesFilterSelected => SelectedFilterKind == CleanQueueFilterKind.Issues;

    public bool HasVisiblePlugins => VisiblePlugins.Count > 0;

    public bool ShowNoFilterMatchesState => HasContent && VisiblePlugins.Count == 0;

    public event EventHandler<SinglePluginRunRequestedEventArgs>? SinglePluginRunRequested;

    public event EventHandler<SkipListOverrideConfirmationRequestedEventArgs>? SkipListOverrideConfirmationRequested;

    public event EventHandler? CancelRunRequested;

    public event EventHandler<UiPreferences>? InspectorPreferencesChanged;

    public event EventHandler? QueuePlanChanged;

    public void ApplyResponsiveInspectorCollapse(bool collapsedByWidth)
    {
        IsInspectorCollapsedByWidth = collapsedByWidth;
    }

    public void ApplyReducedMotion(bool isReducedMotionEnabled)
    {
        IsReducedMotionEnabled = isReducedMotionEnabled;
        ExecutionStatus.IsReducedMotionEnabled = isReducedMotionEnabled;
    }

    public void ApplyUiPreferences(UiPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var normalized = preferences.Normalize();

        _suppressInspectorPersistence = true;
        try
        {
            IsInspectorExpanded = normalized.InspectorExpanded;
            InspectorWidth = normalized.InspectorWidth;
        }
        finally
        {
            _suppressInspectorPersistence = false;
        }
    }

    public async Task CommitInspectorWidthAsync(double width, CancellationToken cancellationToken = default)
    {
        var clamped = ClampInspectorWidth(width);
        _suppressInspectorPersistence = true;
        try
        {
            InspectorWidth = clamped;
        }
        finally
        {
            _suppressInspectorPersistence = false;
        }

        await PersistInspectorPreferencesAsync(cancellationToken);
    }

    public async Task PersistInspectorPreferencesAsync(CancellationToken cancellationToken = default)
    {
        if (_suppressInspectorPersistence)
        {
            return;
        }

        var clampedWidth = ClampInspectorWidth(InspectorWidth);
        var expanded = IsInspectorExpanded;

        if (_settingsService is null)
        {
            InspectorPreferencesChanged?.Invoke(
                this,
                UiPreferences.Default with
                {
                    InspectorWidth = clampedWidth,
                    InspectorExpanded = expanded
                });
            return;
        }

        Interlocked.Increment(ref _ownSettingsUpdateDepth);
        try
        {
            var updated = await _settingsService.UpdateAsync(
                s => s with
                {
                    Ui = s.Ui with
                    {
                        InspectorWidth = clampedWidth,
                        InspectorExpanded = expanded
                    }
                },
                cancellationToken);

            InspectorPreferencesChanged?.Invoke(this, updated.Ui);
        }
        finally
        {
            Interlocked.Decrement(ref _ownSettingsUpdateDepth);
        }
    }

    public async Task LoadQueueAsync(
        TargetGame game,
        string? dataDirectory,
        string? pluginsTxtPath = null,
        LootMetadataSnapshot? lootSnapshot = null,
        bool preserveQueuedSelection = true,
        CancellationToken cancellationToken = default)
    {
        var previousGame = ActiveGame;
        var previousSelectedPlugin = SelectedPlugin?.Plugin;
        var previousQueuedOrder = preserveQueuedSelection && previousGame == game
            ? _queuedSelectionOrder.ToArray()
            : Array.Empty<PluginKey>();
        var previousQueuedSet = previousQueuedOrder.Length > 0
            ? new HashSet<PluginKey>(previousQueuedOrder)
            : null;

        ActiveGame = game;
        ActiveDataDirectory = dataDirectory;
        CurrentLootSnapshot = lootSnapshot;
        IsSkipListCorrupt = _skipListService?.IsCorrupt == true;

        if (_loadOrderResolver is null || string.IsNullOrWhiteSpace(dataDirectory))
        {
            ClearQueueState();
            return;
        }

        _activeQueueLoads++;
        IsLoadingQueue = true;
        try
        {
            var loadOrderResolver = _loadOrderResolver;
            var resolvedData = await Task.Run(
                () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var resolvedLoadOrder = loadOrderResolver.Resolve(new LoadOrderResolutionRequest
                    {
                        TargetGame = game,
                        DataDirectory = dataDirectory,
                        PluginsTxtPath = pluginsTxtPath
                    });

                    cancellationToken.ThrowIfCancellationRequested();

                    var resolvedEntries = new List<(ResolvedLoadOrderEntry Entry, TransitiveMasterClosure Closure, IReadOnlyList<PluginMasterEntryViewModel> Masters)>(
                        resolvedLoadOrder.Plugins.Count);

                    foreach (var entry in resolvedLoadOrder.Plugins)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var closure = loadOrderResolver.ResolveTransitiveMasters(resolvedLoadOrder, entry.Plugin);
                        var masters = BuildMasterEntries(entry.Header.DeclaredMasters, closure);
                        resolvedEntries.Add((entry, closure, masters));
                    }

                    return (LoadOrder: resolvedLoadOrder, Entries: resolvedEntries);
                },
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            var loadOrder = resolvedData.LoadOrder;
            CurrentLoadOrder = loadOrder;
            var rows = new List<CleanQueuePluginRowViewModel>(resolvedData.Entries.Count + loadOrder.UnreadablePlugins.Count);

            foreach (var (entry, closure, masters) in resolvedData.Entries)
            {
                var row = new CleanQueuePluginRowViewModel(
                    plugin: entry.Plugin,
                    filePath: entry.FilePath,
                    loadOrderIndex: entry.GlobalLoadOrderIndex,
                    activationState: entry.ActivationState,
                    header: entry.Header,
                    masters: masters,
                    missingMasters: closure.MissingMasters,
                    unreadableMasters: closure.UnreadableMasters,
                    dependencyCycles: closure.DependencyCycles,
                    dependencyFailureReason: closure.FailureReason,
                    isUnreadableHeader: false,
                    unreadableHeaderError: null,
                    onQueueSelectionChanged: OnRowQueueSelectionChanged)
                {
                    IsRunActive = IsRunActive
                };

                var skipEval = EvaluateProtectionSafe(game, entry.Plugin);
                row.ApplySkipListEvaluation(skipEval, IsSkipListCorrupt);
                rows.Add(row);
            }

            foreach (var unreadable in loadOrder.UnreadablePlugins)
            {
                var row = new CleanQueuePluginRowViewModel(
                    plugin: unreadable.Plugin,
                    filePath: unreadable.FilePath,
                    loadOrderIndex: -1,
                    activationState: null,
                    header: null,
                    masters: Array.Empty<PluginMasterEntryViewModel>(),
                    missingMasters: Array.Empty<MissingMasterDiagnostic>(),
                    unreadableMasters: Array.Empty<UnreadableMasterDiagnostic>(),
                    dependencyCycles: Array.Empty<DependencyCycleDiagnostic>(),
                    dependencyFailureReason: $"Unreadable TES4 header: {unreadable.ErrorMessage}",
                    isUnreadableHeader: true,
                    unreadableHeaderError: unreadable.ErrorMessage,
                    onQueueSelectionChanged: OnRowQueueSelectionChanged)
                {
                    IsRunActive = IsRunActive
                };

                var skipEval = EvaluateProtectionSafe(game, unreadable.Plugin);
                row.ApplySkipListEvaluation(skipEval, IsSkipListCorrupt);
                rows.Add(row);
            }

            // Enrich with advisory LOOT metadata (failing open if snapshot or service is unavailable).
            await ApplyLootMetadataToRowsAsync(rows, lootSnapshot, cancellationToken);

            _isBatchUpdatingQueue = true;
            try
            {
                AllPlugins.Clear();
                _rowsByPlugin.Clear();
                _queuedSelectionOrder.Clear();

                foreach (var row in rows)
                {
                    AllPlugins.Add(row);
                    _rowsByPlugin[row.Plugin] = row;
                }

                if (previousQueuedSet is not null)
                {
                    foreach (var key in previousQueuedOrder)
                    {
                        if (_rowsByPlugin.TryGetValue(key, out var matchingRow) && matchingRow.CanToggleQueue)
                        {
                            matchingRow.SetQueuedInternal(true, notifyParent: false);
                            _queuedSelectionOrder.Add(key);
                        }
                    }
                }
            }
            finally
            {
                _isBatchUpdatingQueue = false;
            }

            HasContent = AllPlugins.Count > 0;

            if (previousSelectedPlugin is { IsNull: false } prevKey
                && _rowsByPlugin.TryGetValue(prevKey, out var restoredSelection))
            {
                SelectedPlugin = restoredSelection;
            }
            else
            {
                SelectedPlugin = null;
            }

            Inspector.UpdateExecutionGuards(IsRunActive, IsSkipListCorrupt);
            RecomputeQueuePlanAndMetrics();
            RebuildVisiblePlugins();
            NotifyAllCommandsCanExecuteChanged();
        }
        finally
        {
            _activeQueueLoads = Math.Max(0, _activeQueueLoads - 1);
            IsLoadingQueue = _activeQueueLoads > 0;
        }
    }

    public async Task ApplyLootSnapshotAsync(
        LootMetadataSnapshot? lootSnapshot,
        CancellationToken cancellationToken = default)
    {
        CurrentLootSnapshot = lootSnapshot;
        if (AllPlugins.Count == 0)
        {
            return;
        }

        await ApplyLootMetadataToRowsAsync(AllPlugins, lootSnapshot, cancellationToken);
        UpdateFilterCounts();
        if (SelectedFilterKind == CleanQueueFilterKind.LootDirty
            || !string.IsNullOrWhiteSpace(SearchQuery))
        {
            RebuildVisiblePlugins();
        }

        NotifyAllCommandsCanExecuteChanged();
    }

    public void ReevaluateSkipList()
    {
        IsSkipListCorrupt = _skipListService?.IsCorrupt == true;

        if (ActiveGame is { } game && AllPlugins.Count > 0)
        {
            _isBatchUpdatingQueue = true;
            try
            {
                foreach (var row in AllPlugins)
                {
                    var eval = EvaluateProtectionSafe(game, row.Plugin);
                    row.ApplySkipListEvaluation(eval, IsSkipListCorrupt);
                    if (!row.IsQueued)
                    {
                        _queuedSelectionOrder.Remove(row.Plugin);
                    }
                }
            }
            finally
            {
                _isBatchUpdatingQueue = false;
            }
        }

        Inspector.UpdateExecutionGuards(IsRunActive, IsSkipListCorrupt);
        RecomputeQueuePlanAndMetrics();
        if (SelectedFilterKind is CleanQueueFilterKind.SkipList or CleanQueueFilterKind.Queued
            || !string.IsNullOrWhiteSpace(SearchQuery))
        {
            RebuildVisiblePlugins();
        }

        NotifyAllCommandsCanExecuteChanged();
    }

    /// <summary>
    /// Keyboard <c>Space</c> multi-row toggle: toggles queue checkboxes across all selected eligible rows,
    /// skips Hard-Blocked Masters and non-overridden Skip List rows, and announces any skipped count via a
    /// Polite UIA live region.
    /// </summary>
    public QueueMultiToggleResult ToggleQueueSelectionForRows(IReadOnlyList<CleanQueuePluginRowViewModel>? rows)
    {
        if (IsRunActive || rows is null || rows.Count == 0)
        {
            return new QueueMultiToggleResult(0, 0, false);
        }

        var uniqueRows = new List<CleanQueuePluginRowViewModel>(rows.Count);
        var seen = new HashSet<PluginKey>();
        foreach (var row in rows)
        {
            if (row is not null && seen.Add(row.Plugin))
            {
                uniqueRows.Add(row);
            }
        }

        var eligible = new List<CleanQueuePluginRowViewModel>(uniqueRows.Count);
        var skippedProtectedCount = 0;

        foreach (var row in uniqueRows)
        {
            if (row.CanToggleQueue)
            {
                eligible.Add(row);
            }
            else
            {
                skippedProtectedCount++;
            }
        }

        var targetState = eligible.Any(static r => !r.IsQueued);

        if (eligible.Count > 0)
        {
            _isBatchUpdatingQueue = true;
            try
            {
                foreach (var row in eligible)
                {
                    row.SetQueuedInternal(targetState, notifyParent: false);
                    SyncQueuedSelectionOrderForRow(row);
                }
            }
            finally
            {
                _isBatchUpdatingQueue = false;
            }

            RecomputeQueuePlanAndMetrics();
            if (SelectedFilterKind == CleanQueueFilterKind.Queued)
            {
                RebuildVisiblePlugins();
            }
        }

        if (skippedProtectedCount > 0)
        {
            var skippedNoun = skippedProtectedCount == 1 ? "Plugin" : "Plugins";
            var message = eligible.Count > 0
                ? $"{(targetState ? "Queued" : "Unqueued")} {eligible.Count} {(eligible.Count == 1 ? "Plugin" : "Plugins")}. Skipped {skippedProtectedCount} protected {skippedNoun} (Hard-Blocked or Skip List)."
                : $"Skipped {skippedProtectedCount} protected {skippedNoun} (Hard-Blocked or Skip List).";

            StatusMessage = message;
            _uiaAnnouncementService?.AnnouncePolite(message, category: "queue-selection", bypassThrottle: true);
        }

        return new QueueMultiToggleResult(eligible.Count, skippedProtectedCount, targetState);
    }

    public IReadOnlyList<PluginKey> GetQueuedPluginsForExecution()
        => _queuedSelectionOrder.ToArray();

    /// <summary>
    /// Replaces the current Cleaning Queue selection with the eligible Plugins in <paramref name="plugins"/>,
    /// surfacing any provided notice (such as missing Dry Run Plugins or a changed Data/ path) via
    /// <see cref="StatusMessage"/> and a Polite UIA announcement.
    /// </summary>
    public QueueSelectionApplyResult SelectPluginsByKeys(
        IReadOnlyList<PluginKey> plugins,
        string? notice = null)
    {
        ArgumentNullException.ThrowIfNull(plugins);

        if (IsRunActive || IsSkipListCorrupt)
        {
            return new QueueSelectionApplyResult(
                0,
                Array.Empty<PluginKey>(),
                Array.Empty<PluginKey>());
        }

        var requestedSet = new HashSet<PluginKey>();
        var missingFromLoadOrder = new List<PluginKey>();
        var excludedProtected = new List<PluginKey>();

        foreach (var key in plugins)
        {
            if (key.IsNull || !requestedSet.Add(key))
            {
                continue;
            }

            if (!_rowsByPlugin.TryGetValue(key, out var row))
            {
                missingFromLoadOrder.Add(key);
            }
            else if (!row.CanToggleQueue)
            {
                excludedProtected.Add(key);
            }
        }

        _isBatchUpdatingQueue = true;
        try
        {
            _queuedSelectionOrder.Clear();
            foreach (var row in AllPlugins)
            {
                var shouldQueue = requestedSet.Contains(row.Plugin) && row.CanToggleQueue;
                row.SetQueuedInternal(shouldQueue, notifyParent: false);
                if (shouldQueue)
                {
                    _queuedSelectionOrder.Add(row.Plugin);
                }
            }
        }
        finally
        {
            _isBatchUpdatingQueue = false;
        }

        RecomputeQueuePlanAndMetrics();
        if (SelectedFilterKind == CleanQueueFilterKind.Queued)
        {
            RebuildVisiblePlugins();
        }

        var selectedCount = _queuedSelectionOrder.Count;
        var selectedNoun = selectedCount == 1 ? "Plugin" : "Plugins";
        var parts = new List<string>(3)
        {
            selectedCount > 0
                ? $"Loaded {selectedCount} {selectedNoun} into the Cleaning Queue."
                : "No eligible Plugins were queued."
        };

        if (excludedProtected.Count > 0)
        {
            var protectedNoun = excludedProtected.Count == 1 ? "Plugin" : "Plugins";
            parts.Add($"Skipped {excludedProtected.Count} protected {protectedNoun} (Hard-Blocked or Skip List).");
        }

        if (!string.IsNullOrWhiteSpace(notice))
        {
            parts.Add(notice.Trim());
        }
        else if (missingFromLoadOrder.Count > 0)
        {
            var missingVerb = missingFromLoadOrder.Count == 1 ? "Plugin is" : "Plugins are";
            var names = string.Join(", ", missingFromLoadOrder.Select(static p => p.FileName));
            parts.Add($"{missingFromLoadOrder.Count} {missingVerb} not in the current Load Order ({names}).");
        }

        var message = string.Join(" ", parts);
        StatusMessage = message;
        _uiaAnnouncementService?.AnnouncePolite(message, category: "queue-selection", bypassThrottle: true);

        return new QueueSelectionApplyResult(
            selectedCount,
            missingFromLoadOrder,
            excludedProtected);
    }

    public async Task<bool> ConfirmAllowOverrideAsync(
        CleanQueuePluginRowViewModel row,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (_skipListService is null
            || ActiveGame is not { } game
            || IsRunActive
            || IsSkipListCorrupt
            || row.IsHardBlocked
            || !row.IsSkipListBlocked)
        {
            return false;
        }

        await _skipListService.AddAllowOverrideAsync(
            game,
            row.Plugin,
            string.IsNullOrWhiteSpace(reason) ? "Overridden from Clean view" : reason.Trim(),
            cancellationToken);

        ReevaluateSkipList();

        var announcement = $"Allow override active for {row.FileName}. You can now queue it or restore default protection.";
        StatusMessage = announcement;
        _uiaAnnouncementService?.AnnouncePolite(announcement, category: "skiplist-override", bypassThrottle: true);
        return true;
    }

    public async Task<bool> RestoreDefaultProtectionAsync(
        CleanQueuePluginRowViewModel? row = null,
        CancellationToken cancellationToken = default)
    {
        var target = row ?? SelectedPlugin;
        if (target is null
            || _skipListService is null
            || ActiveGame is not { } game
            || IsRunActive
            || IsSkipListCorrupt
            || !target.IsOverrideActive)
        {
            return false;
        }

        var removed = await _skipListService.RemoveAllowOverrideAsync(game, target.Plugin, cancellationToken);
        ReevaluateSkipList();

        if (removed)
        {
            var announcement = $"Restored default Skip List protection for {target.FileName}.";
            StatusMessage = announcement;
            _uiaAnnouncementService?.AnnouncePolite(announcement, category: "skiplist-override", bypassThrottle: true);
        }

        return removed;
    }

    public override void UpdateRunState(bool isRunActive)
    {
        base.UpdateRunState(isRunActive);

        foreach (var row in AllPlugins)
        {
            row.IsRunActive = isRunActive;
        }

        Inspector.UpdateExecutionGuards(isRunActive, IsSkipListCorrupt);
        NotifyAllCommandsCanExecuteChanged();
    }

    public void BeginRun(
        CleaningMode mode,
        IReadOnlyList<PluginKey> plannedPlugins,
        bool isSinglePluginQuickRun = false)
    {
        ArgumentNullException.ThrowIfNull(plannedPlugins);

        UpdateRunState(isRunActive: true);

        _activeRunPlugins.Clear();
        foreach (var plugin in plannedPlugins)
        {
            if (plugin.IsNull)
            {
                continue;
            }

            _activeRunPlugins.Add(plugin);
            if (_rowsByPlugin.TryGetValue(plugin, out var row))
            {
                row.PrepareForRun();
            }
        }

        ExecutionStatus.BeginRun(mode, plannedPlugins.Count, isSinglePluginQuickRun);
        UpdateFilterCounts();
        if (SelectedFilterKind == CleanQueueFilterKind.Issues)
        {
            RebuildVisiblePlugins();
        }
    }

    public void ApplyProgressEvent(CleaningProgressEvent progressEvent)
    {
        ArgumentNullException.ThrowIfNull(progressEvent);

        if (!IsRunActive)
        {
            return;
        }

        ExecutionStatus.ApplyProgressEvent(progressEvent);

        switch (progressEvent)
        {
            case RunStartedProgressEvent startedRun:
                foreach (var plugin in startedRun.ExecutionOrder)
                {
                    if (_rowsByPlugin.TryGetValue(plugin, out var row)
                        && row.LiveState == CleaningLiveState.None
                        && row.RunStatus is null)
                    {
                        _activeRunPlugins.Add(plugin);
                        row.LiveState = CleaningLiveState.Queued;
                    }
                }
                break;

            case PluginStartedProgressEvent started:
                if (_rowsByPlugin.TryGetValue(started.Plugin, out var startedRow))
                {
                    startedRow.LiveState = CleaningLiveState.Cleaning;
                }
                break;

            case PluginPhaseProgressEvent phaseEvent:
                if (_rowsByPlugin.TryGetValue(phaseEvent.Plugin, out var phaseRow))
                {
                    phaseRow.LiveState = (phaseEvent.IsNonCancellable || phaseEvent.Phase == CleaningPhase.Committing)
                        ? CleaningLiveState.Committing
                        : CleaningLiveState.Cleaning;
                }
                break;

            case PluginCompletedProgressEvent completed:
                if (_rowsByPlugin.TryGetValue(completed.Result.Plugin, out var completedRow))
                {
                    completedRow.ApplyCleaningResult(completed.Result);
                    UpdateFilterCounts();
                    if (SelectedFilterKind == CleanQueueFilterKind.Issues)
                    {
                        RebuildVisiblePlugins();
                    }
                }
                break;

            case RunCompletedProgressEvent runCompleted:
                ApplyReportResultsToRows(runCompleted.Report);
                break;
        }
    }

    public void MarkCancelling()
    {
        ExecutionStatus.MarkCancelling();
    }

    public void CompleteRun(CleaningRunReport? report)
    {
        if (report is not null)
        {
            ApplyReportResultsToRows(report);
        }

        // Finalize any remaining live rows that were part of this run but did not emit a result.
        foreach (var plugin in _activeRunPlugins)
        {
            if (!_rowsByPlugin.TryGetValue(plugin, out var row) || row.LiveState == CleaningLiveState.None)
            {
                continue;
            }

            if (report?.WasCancelled == true)
            {
                if (row.LiveState is CleaningLiveState.Cleaning or CleaningLiveState.Committing)
                {
                    row.RunStatus = CleaningStatus.Cancelled;
                    row.RunOutcomeDetail = "Cancelled before completion.";
                }
                else
                {
                    row.RunStatus = CleaningStatus.NotRun;
                    row.RunOutcomeDetail = "Not run.";
                }
            }

            row.LiveState = CleaningLiveState.None;
        }

        _activeRunPlugins.Clear();
        ExecutionStatus.CompleteRun();
        UpdateRunState(isRunActive: false);
        UpdateFilterCounts();
        if (SelectedFilterKind == CleanQueueFilterKind.Issues)
        {
            RebuildVisiblePlugins();
        }
    }

    [RelayCommand]
    private void ToggleInspector()
    {
        if (!IsInspectorCollapsedByWidth)
        {
            IsInspectorExpanded = !IsInspectorExpanded;
        }
    }

    [RelayCommand]
    private void SetFilter(CleanQueueFilterKind filterKind)
    {
        if (SelectedFilterKind == filterKind)
        {
            // Re-assert ToggleButton.IsChecked if the user clicks the already-active filter chip.
            OnPropertyChanged(nameof(IsAllFilterSelected));
            OnPropertyChanged(nameof(IsQueuedFilterSelected));
            OnPropertyChanged(nameof(IsLootDirtyFilterSelected));
            OnPropertyChanged(nameof(IsSkipListFilterSelected));
            OnPropertyChanged(nameof(IsIssuesFilterSelected));
            return;
        }

        SelectedFilterKind = filterKind;
    }

    [RelayCommand]
    private void SetFilterByName(string? filterName)
    {
        if (CleanQueueFilterLabels.TryParse(filterName, out var kind))
        {
            SelectedFilterKind = kind;
        }
    }

    [RelayCommand(CanExecute = nameof(CanSelectLootDirtyPlugins))]
    private void SelectLootDirtyPlugins()
    {
        if (_lootMetadataService is null || ActiveGame is not { } game || IsRunActive || IsSkipListCorrupt)
        {
            return;
        }

        var evaluations = new List<PluginLootEvaluation>(AllPlugins.Count);
        foreach (var row in AllPlugins)
        {
            if (row.LootEvaluation is not null)
            {
                evaluations.Add(row.LootEvaluation);
            }
        }

        SelectLootDirtyResult result;
        try
        {
            result = _lootMetadataService.SelectLootDirtyPlugins(game, evaluations);
        }
        catch (SkipListCorruptException)
        {
            IsSkipListCorrupt = true;
            Inspector.UpdateExecutionGuards(IsRunActive, IsSkipListCorrupt);
            NotifyAllCommandsCanExecuteChanged();
            return;
        }

        LastLootDirtySelectionResult = result;
        var selectedKeys = new HashSet<PluginKey>(result.SelectedPlugins.Select(static p => p.Plugin));

        _isBatchUpdatingQueue = true;
        try
        {
            _queuedSelectionOrder.Clear();
            foreach (var row in AllPlugins)
            {
                var shouldQueue = selectedKeys.Contains(row.Plugin) && row.CanToggleQueue;
                row.SetQueuedInternal(shouldQueue, notifyParent: false);
                if (shouldQueue)
                {
                    _queuedSelectionOrder.Add(row.Plugin);
                }
            }
        }
        finally
        {
            _isBatchUpdatingQueue = false;
        }

        RecomputeQueuePlanAndMetrics();
        if (SelectedFilterKind == CleanQueueFilterKind.Queued)
        {
            RebuildVisiblePlugins();
        }

        var summary = FormatLootDirtySelectionSummary(result);
        StatusMessage = summary;
        _uiaAnnouncementService?.AnnouncePolite(summary, category: "queue-selection", bypassThrottle: true);
    }

    private bool CanSelectLootDirtyPlugins()
        => !IsRunActive
            && !IsSkipListCorrupt
            && _lootMetadataService is not null
            && ActiveGame is not null
            && AllPlugins.Count > 0;

    [RelayCommand(CanExecute = nameof(CanExecuteSinglePluginAction))]
    private void DryRunPlugin(CleanQueuePluginRowViewModel? row)
    {
        var target = row ?? SelectedPlugin;
        if (target is null || !CanExecuteSinglePluginAction(target))
        {
            return;
        }

        SinglePluginRunRequested?.Invoke(this, new SinglePluginRunRequestedEventArgs(target.Plugin, CleaningMode.DryRun));
    }

    [RelayCommand(CanExecute = nameof(CanExecuteSinglePluginAction))]
    private void CleanPlugin(CleanQueuePluginRowViewModel? row)
    {
        var target = row ?? SelectedPlugin;
        if (target is null || !CanExecuteSinglePluginAction(target))
        {
            return;
        }

        SinglePluginRunRequested?.Invoke(this, new SinglePluginRunRequestedEventArgs(target.Plugin, CleaningMode.LiveClean));
    }

    private bool CanExecuteSinglePluginAction(CleanQueuePluginRowViewModel? row)
    {
        var target = row ?? SelectedPlugin;
        return target is not null
            && !IsRunActive
            && !IsSkipListCorrupt
            && !target.IsHardBlocked
            && !target.IsSkipListBlocked;
    }

    [RelayCommand(CanExecute = nameof(CanRequestOverrideForRow))]
    private void RequestOverride(CleanQueuePluginRowViewModel? row)
    {
        var target = row ?? SelectedPlugin;
        if (target is null || !CanRequestOverrideForRow(target) || ActiveGame is not { } game)
        {
            return;
        }

        var ruleSummary = target.ProtectionDecision == SkipListDecision.SkippedByUserRule
            ? target.SkipListEvaluation?.MatchedUserSkipRule is { } userRule
                ? $"a user Skip List rule ('{userRule.Pattern}')"
                : "a user Skip List rule"
            : "a bundled Skip List rule";

        var rationale = target.ProtectionRationale;

        SkipListOverrideConfirmationRequested?.Invoke(
            this,
            new SkipListOverrideConfirmationRequestedEventArgs(
                target,
                game,
                target.ProtectionDecision,
                ruleSummary,
                rationale));
    }

    private bool CanRequestOverrideForRow(CleanQueuePluginRowViewModel? row)
    {
        var target = row ?? SelectedPlugin;
        return target is not null
            && !IsRunActive
            && !IsSkipListCorrupt
            && !target.IsHardBlocked
            && target.IsSkipListBlocked;
    }

    private bool CanRestoreDefaultForRow(CleanQueuePluginRowViewModel? row)
    {
        var target = row ?? SelectedPlugin;
        return target is not null
            && !IsRunActive
            && !IsSkipListCorrupt
            && target.IsOverrideActive;
    }

    protected override void OnEmptyStateAction()
    {
        RequestNavigation(NavigationSection.Settings);
    }

    partial void OnSelectedPluginChanged(CleanQueuePluginRowViewModel? value)
    {
        Inspector.BindPlugin(value);
        DryRunPluginCommand.NotifyCanExecuteChanged();
        CleanPluginCommand.NotifyCanExecuteChanged();
        RequestOverrideCommand.NotifyCanExecuteChanged();
        RestoreDefaultProtectionCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsInspectorExpandedChanged(bool value)
    {
        if (!_suppressInspectorPersistence)
        {
            ViewModelTaskHelpers.FireAndForgetSafe(() => PersistInspectorPreferencesAsync());
        }
    }

    partial void OnInspectorWidthChanged(double value)
    {
        var clamped = ClampInspectorWidth(value);
        if (!clamped.Equals(value))
        {
            InspectorWidth = clamped;
        }
    }

    partial void OnIsReducedMotionEnabledChanged(bool value)
    {
        ExecutionStatus.IsReducedMotionEnabled = value;
    }

    partial void OnSelectedFilterKindChanged(CleanQueueFilterKind value)
    {
        if (!_suppressFilterSync)
        {
            _suppressFilterSync = true;
            try
            {
                SelectedFilter = CleanQueueFilterLabels.ToDisplayLabel(value);
            }
            finally
            {
                _suppressFilterSync = false;
            }
        }

        RebuildVisiblePlugins();
    }

    partial void OnSelectedFilterChanged(string value)
    {
        if (_suppressFilterSync)
        {
            return;
        }

        _suppressFilterSync = true;
        try
        {
            if (CleanQueueFilterLabels.TryParse(value, out var parsed))
            {
                SelectedFilterKind = parsed;
            }
            else
            {
                SelectedFilterKind = CleanQueueFilterKind.All;
            }
        }
        finally
        {
            _suppressFilterSync = false;
        }

        RebuildVisiblePlugins();
    }

    private void OnSelfPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SearchQuery))
        {
            RebuildVisiblePlugins();
        }
    }

    private void OnExecutionStatusCancelRunRequested(object? sender, EventArgs e)
    {
        CancelRunRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnRowQueueSelectionChanged(CleanQueuePluginRowViewModel row)
    {
        if (_isBatchUpdatingQueue)
        {
            return;
        }

        SyncQueuedSelectionOrderForRow(row);
        RecomputeQueuePlanAndMetrics();
        if (SelectedFilterKind == CleanQueueFilterKind.Queued)
        {
            RebuildVisiblePlugins();
        }
    }

    private void SyncQueuedSelectionOrderForRow(CleanQueuePluginRowViewModel row)
    {
        if (row.IsQueued)
        {
            if (!_queuedSelectionOrder.Contains(row.Plugin))
            {
                _queuedSelectionOrder.Add(row.Plugin);
            }
        }
        else
        {
            _queuedSelectionOrder.Remove(row.Plugin);
        }
    }

    private void RecomputeQueuePlanAndMetrics()
    {
        QueuedPluginCount = _queuedSelectionOrder.Count;

        if (_queuedSelectionOrder.Count == 0)
        {
            CurrentQueuePlan = null;
            ShowTopologicalOrderPreview = false;
            TopologicalOrderSummary = string.Empty;
            PlannedExecutionOrder = Array.Empty<PluginKey>();
            QueuedMissingMasterDiagnostics = Array.Empty<string>();
            UpdateFilterCounts();
            QueuePlanChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (_cleaningQueueSorter is not null && CurrentLoadOrder is not null)
        {
            var plan = _cleaningQueueSorter.Sort(CurrentLoadOrder, _queuedSelectionOrder);
            CurrentQueuePlan = plan;
            PlannedExecutionOrder = plan.ExecutionOrder.Select(static e => e.Plugin).ToArray();
            var hasQueuedMasterDependentOrdering = plan.IsReordered
                || plan.ExecutionOrder.Any(static e => e.QueuedDependents.Count > 0);
            ShowTopologicalOrderPreview = hasQueuedMasterDependentOrdering;
            TopologicalOrderSummary = hasQueuedMasterDependentOrdering
                ? FormatTopologicalOrderSummary(plan)
                : string.Empty;

            var missingPlugins = new List<string>();
            foreach (var blocker in plan.Blockers)
            {
                if (blocker.Kind == MasterClosureFailureKind.MissingMaster
                    || blocker.Closure.MissingMasters.Count > 0)
                {
                    missingPlugins.Add(blocker.Plugin.FileName);
                }
            }

            QueuedMissingMasterDiagnostics = missingPlugins
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        else
        {
            CurrentQueuePlan = null;
            PlannedExecutionOrder = _queuedSelectionOrder.ToArray();
            ShowTopologicalOrderPreview = false;
            TopologicalOrderSummary = string.Empty;
            QueuedMissingMasterDiagnostics = _queuedSelectionOrder
                .Where(key => _rowsByPlugin.TryGetValue(key, out var row) && row.HasMissingMasters)
                .Select(static key => key.FileName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        UpdateFilterCounts();
        QueuePlanChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateFilterCounts()
    {
        AllPluginCount = AllPlugins.Count;
        var lootDirty = 0;
        var skipList = 0;
        var issues = 0;

        foreach (var row in AllPlugins)
        {
            if (row.LootStatus == LootCleaningStatus.KnownDirty)
            {
                lootDirty++;
            }

            if (row.ProtectionDecision != SkipListDecision.Cleanable)
            {
                skipList++;
            }

            if (row.HasIssues)
            {
                issues++;
            }
        }

        LootDirtyCount = lootDirty;
        SkipListCount = skipList;
        IssuesCount = issues;
    }

    private void RebuildVisiblePlugins()
    {
        var query = string.IsNullOrWhiteSpace(SearchQuery) ? null : SearchQuery.Trim();

        VisiblePlugins.Clear();
        foreach (var row in AllPlugins)
        {
            if (!MatchesFilter(row, SelectedFilterKind))
            {
                continue;
            }

            if (query is not null && !MatchesSearch(row, query))
            {
                continue;
            }

            VisiblePlugins.Add(row);
        }

        OnPropertyChanged(nameof(HasVisiblePlugins));
        OnPropertyChanged(nameof(ShowNoFilterMatchesState));
    }

    private static bool MatchesFilter(CleanQueuePluginRowViewModel row, CleanQueueFilterKind filter) => filter switch
    {
        CleanQueueFilterKind.All => true,
        CleanQueueFilterKind.Queued => row.IsQueued,
        CleanQueueFilterKind.LootDirty => row.LootStatus == LootCleaningStatus.KnownDirty,
        CleanQueueFilterKind.SkipList => row.ProtectionDecision != SkipListDecision.Cleanable,
        CleanQueueFilterKind.Issues => row.HasIssues,
        _ => true
    };

    private static bool MatchesSearch(CleanQueuePluginRowViewModel row, string query)
    {
        if (row.FileName.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (row.LootStatusLabel.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(row.LootDetail)
            && row.LootDetail.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(row.LootAdvisoryNote)
            && row.LootAdvisoryNote.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (row.ProtectionLabel.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (row.ProtectionRationale.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private async Task ApplyLootMetadataToRowsAsync(
        IReadOnlyList<CleanQueuePluginRowViewModel> rows,
        LootMetadataSnapshot? lootSnapshot,
        CancellationToken cancellationToken)
    {
        if (lootSnapshot is null || _lootMetadataService is null || !lootSnapshot.HasAnyMetadata)
        {
            var reason = lootSnapshot is null || !lootSnapshot.HasAnyMetadata
                ? LootUnknownReason.MetadataUnavailable
                : LootUnknownReason.NotInLoot;

            foreach (var row in rows)
            {
                row.ApplyLootEvaluation(null, reason);
            }

            return;
        }

        try
        {
            var pluginInputs = new List<(PluginKey Plugin, string FilePath)>(rows.Count);
            foreach (var row in rows)
            {
                if (!string.IsNullOrWhiteSpace(row.FilePath))
                {
                    pluginInputs.Add((row.Plugin, row.FilePath));
                }
            }

            var evaluations = await _lootMetadataService.EvaluatePluginsAsync(
                lootSnapshot,
                pluginInputs,
                alwaysComputeCrc: false,
                cancellationToken);

            var evalByPlugin = new Dictionary<PluginKey, PluginLootEvaluation>(evaluations.Count);
            foreach (var eval in evaluations)
            {
                evalByPlugin[eval.Plugin] = eval;
            }

            foreach (var row in rows)
            {
                if (evalByPlugin.TryGetValue(row.Plugin, out var eval))
                {
                    row.ApplyLootEvaluation(eval);
                }
                else
                {
                    row.ApplyLootEvaluation(null, LootUnknownReason.NotInLoot);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // LOOT is strictly advisory and must always fail open.
            foreach (var row in rows)
            {
                row.ApplyLootEvaluation(null, LootUnknownReason.MetadataUnavailable);
            }
        }
    }

    private SkipListEvaluation EvaluateProtectionSafe(TargetGame game, PluginKey plugin)
    {
        if (_skipListService is null)
        {
            return new SkipListEvaluation
            {
                TargetGame = game,
                Plugin = plugin,
                Decision = SkipListDecision.Cleanable
            };
        }

        if (_skipListService.IsCorrupt)
        {
            var isHardBlocked = _skipListService.IsHardBlocked(game, plugin);
            return new SkipListEvaluation
            {
                TargetGame = game,
                Plugin = plugin,
                Decision = isHardBlocked ? SkipListDecision.HardBlockedMaster : SkipListDecision.Cleanable,
                Reason = isHardBlocked ? SkipListEvaluation.HardBlockedMasterReason : null
            };
        }

        try
        {
            return _skipListService.Evaluate(game, plugin);
        }
        catch (SkipListCorruptException)
        {
            IsSkipListCorrupt = true;
            var isHardBlocked = _skipListService.IsHardBlocked(game, plugin);
            return new SkipListEvaluation
            {
                TargetGame = game,
                Plugin = plugin,
                Decision = isHardBlocked ? SkipListDecision.HardBlockedMaster : SkipListDecision.Cleanable,
                Reason = isHardBlocked ? SkipListEvaluation.HardBlockedMasterReason : null
            };
        }
    }

    private void ApplyReportResultsToRows(CleaningRunReport report)
    {
        foreach (var result in report.Results)
        {
            if (_rowsByPlugin.TryGetValue(result.Plugin, out var row))
            {
                row.ApplyCleaningResult(result);
            }
        }
    }

    private void ClearQueueState()
    {
        CurrentLoadOrder = null;
        CurrentQueuePlan = null;
        LastLootDirtySelectionResult = null;
        AllPlugins.Clear();
        VisiblePlugins.Clear();
        _rowsByPlugin.Clear();
        _queuedSelectionOrder.Clear();
        SelectedPlugin = null;
        HasContent = false;
        QueuedPluginCount = 0;
        ShowTopologicalOrderPreview = false;
        TopologicalOrderSummary = string.Empty;
        PlannedExecutionOrder = Array.Empty<PluginKey>();
        QueuedMissingMasterDiagnostics = Array.Empty<string>();
        UpdateFilterCounts();
        Inspector.UpdateExecutionGuards(IsRunActive, IsSkipListCorrupt);
        OnPropertyChanged(nameof(HasVisiblePlugins));
        OnPropertyChanged(nameof(ShowNoFilterMatchesState));
        NotifyAllCommandsCanExecuteChanged();
        QueuePlanChanged?.Invoke(this, EventArgs.Empty);
    }

    private void NotifyAllCommandsCanExecuteChanged()
    {
        SelectLootDirtyPluginsCommand.NotifyCanExecuteChanged();
        DryRunPluginCommand.NotifyCanExecuteChanged();
        CleanPluginCommand.NotifyCanExecuteChanged();
        RequestOverrideCommand.NotifyCanExecuteChanged();
        RestoreDefaultProtectionCommand.NotifyCanExecuteChanged();
    }

    private static IReadOnlyList<PluginMasterEntryViewModel> BuildMasterEntries(
        IReadOnlyList<PluginKey> declaredMasters,
        TransitiveMasterClosure closure)
    {
        var missingByKey = new Dictionary<PluginKey, MissingMasterDiagnostic>();
        foreach (var diag in closure.MissingMasters)
        {
            missingByKey.TryAdd(diag.MissingMaster, diag);
        }

        var unreadableByKey = new Dictionary<PluginKey, UnreadableMasterDiagnostic>();
        foreach (var diag in closure.UnreadableMasters)
        {
            unreadableByKey.TryAdd(diag.UnreadableMaster, diag);
        }

        var cycleMessageByKey = new Dictionary<PluginKey, string>();
        foreach (var cycle in closure.DependencyCycles)
        {
            var formatted = $"Circular dependency: {cycle.FormatCycle()}";
            foreach (var member in cycle.CyclePath)
            {
                cycleMessageByKey.TryAdd(member, formatted);
            }
        }

        var entries = new List<PluginMasterEntryViewModel>(declaredMasters.Count + closure.MissingMasters.Count + closure.UnreadableMasters.Count);
        var seen = new HashSet<PluginKey>();

        foreach (var master in declaredMasters)
        {
            if (!seen.Add(master))
            {
                continue;
            }

            entries.Add(CreateMasterEntry(master, isDirect: true, missingByKey, unreadableByKey, cycleMessageByKey));
        }

        // Append any transitive missing, unreadable, or cyclic Masters not directly declared.
        foreach (var missing in closure.MissingMasters)
        {
            if (seen.Add(missing.MissingMaster))
            {
                entries.Add(CreateMasterEntry(missing.MissingMaster, isDirect: false, missingByKey, unreadableByKey, cycleMessageByKey));
            }
        }

        foreach (var unreadable in closure.UnreadableMasters)
        {
            if (seen.Add(unreadable.UnreadableMaster))
            {
                entries.Add(CreateMasterEntry(unreadable.UnreadableMaster, isDirect: false, missingByKey, unreadableByKey, cycleMessageByKey));
            }
        }

        foreach (var cycle in closure.DependencyCycles)
        {
            foreach (var member in cycle.CyclePath)
            {
                if (member != closure.TargetPlugin && seen.Add(member))
                {
                    entries.Add(CreateMasterEntry(member, isDirect: false, missingByKey, unreadableByKey, cycleMessageByKey));
                }
            }
        }

        return entries;
    }

    private static PluginMasterEntryViewModel CreateMasterEntry(
        PluginKey master,
        bool isDirect,
        Dictionary<PluginKey, MissingMasterDiagnostic> missingByKey,
        Dictionary<PluginKey, UnreadableMasterDiagnostic> unreadableByKey,
        Dictionary<PluginKey, string> cycleMessageByKey)
    {
        var isMissing = missingByKey.ContainsKey(master);
        var isUnreadable = unreadableByKey.TryGetValue(master, out var unreadableDiag);
        var isInCycle = cycleMessageByKey.TryGetValue(master, out var cycleMessage);

        string? diagnostic = null;
        if (isInCycle)
        {
            diagnostic = cycleMessage;
        }
        else if (isMissing)
        {
            diagnostic = isDirect
                ? "Missing required Master from Data/."
                : "Transitive Master missing from Data/.";
        }
        else if (isUnreadable && unreadableDiag is not null)
        {
            diagnostic = $"Unreadable Master header: {unreadableDiag.ErrorMessage}";
        }

        return new PluginMasterEntryViewModel(
            Master: master,
            IsDirect: isDirect,
            IsMissing: isMissing,
            IsUnreadable: isUnreadable,
            IsInCycle: isInCycle,
            DiagnosticMessage: diagnostic);
    }

    private static string FormatTopologicalOrderSummary(CleaningQueuePlan plan)
    {
        const int maxListed = 5;
        var names = plan.ExecutionOrder.Take(maxListed).Select(static e => e.Plugin.FileName).ToArray();
        var chain = string.Join(" → ", names);
        if (plan.ExecutionOrder.Count > maxListed)
        {
            chain = $"{chain} → +{plan.ExecutionOrder.Count - maxListed} more";
        }

        return $"Masters execute before dependent Plugins (reloaded from disk/output in live Clean; chained in-memory in Dry Run): {chain}";
    }

    private static string FormatLootDirtySelectionSummary(SelectLootDirtyResult result)
    {
        var selectedCount = result.SelectedPlugins.Count;
        var selectedNoun = selectedCount == 1 ? "Plugin" : "Plugins";
        var parts = new List<string> { $"Selected {selectedCount} LOOT-dirty {selectedNoun}." };

        if (result.NavWarningSelectedPlugins.Count > 0)
        {
            parts.Add($"{result.NavWarningSelectedPlugins.Count} with deleted navmesh warnings.");
        }

        if (result.ExcludedPlugins.Count > 0)
        {
            var hardBlocked = result.ExcludedPlugins.Count(static e => e.Reason == LootDirtySelectionExclusionReason.HardBlockedMaster);
            var skipListed = result.ExcludedPlugins.Count(static e => e.Reason == LootDirtySelectionExclusionReason.SkipListExcluded);
            var navOnly = result.ExcludedPlugins.Count(static e => e.Reason == LootDirtySelectionExclusionReason.NavOnlyManualFixRequired);

            var reasons = new List<string>(3);
            if (hardBlocked > 0)
            {
                reasons.Add($"{hardBlocked} Hard-Blocked");
            }

            if (skipListed > 0)
            {
                reasons.Add($"{skipListed} Skip List");
            }

            if (navOnly > 0)
            {
                reasons.Add($"{navOnly} nav-only");
            }

            parts.Add($"Auto-excluded {result.ExcludedPlugins.Count} ({string.Join(", ", reasons)}).");
        }

        return string.Join(" ", parts);
    }

    private static double ClampInspectorWidth(double width)
        => double.IsFinite(width)
            ? Math.Clamp(width, UiPreferences.MinInspectorWidth, UiPreferences.MaxInspectorWidth)
            : UiPreferences.DefaultInspectorWidth;
}
