using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Execution;
using AutoQACNative.App.Services;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Reporting;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// View host ViewModel for the authoritative Cleaning Report workbench view.
/// Coordinates persisted Recent Runs history, confirmation-gated Clear History,
/// context-aware dynamically verified actions (Backup undo/open, Alternate Output open/reveal .zip,
/// Dry Run live re-run), Export and Copy actions, authoritative on-disk QAC KPIs,
/// topological Plugin master list, and Summary / Records / Warnings detail tabs.
/// </summary>
public sealed partial class ReportViewModel : PageViewModelBase
{
    private readonly IReportHistoryService? _reportHistoryService;
    private readonly IBackupService? _backupService;
    private readonly IPlatformShellService? _platformShellService;
    private readonly IJsonReportFormatter _jsonReportFormatter;
    private readonly IPlainTextReportFormatter _plainTextReportFormatter;
    private readonly ICsvReportFormatter _csvReportFormatter;
    private readonly ILootYamlReportFormatter _lootYamlReportFormatter;
    private readonly ISettingsService? _settingsService;
    private readonly IUiaAnnouncementService? _uiaAnnouncementService;

    private bool _isUpdatingReportState;
    private bool _isUpdatingHistorySelection;
    private bool _suppressPluginFilterSync;
    private bool _suppressRecordFilterSync;
    private bool _suppressSearchSync;
    private bool _suppressTabSync;
    private int _historyLoadGeneration;
    private int _actionVerifyGeneration;
    private string? _backupRootOverride;

    public ReportViewModel()
        : this(
            reportHistoryService: null,
            backupService: null,
            platformShellService: null,
            jsonReportFormatter: null,
            plainTextReportFormatter: null,
            csvReportFormatter: null,
            lootYamlReportFormatter: null,
            settingsService: null,
            uiaAnnouncementService: null,
            interactionService: null)
    {
    }

    [ActivatorUtilitiesConstructor]
    public ReportViewModel(
        IReportHistoryService? reportHistoryService = null,
        IBackupService? backupService = null,
        IPlatformShellService? platformShellService = null,
        IJsonReportFormatter? jsonReportFormatter = null,
        IPlainTextReportFormatter? plainTextReportFormatter = null,
        ICsvReportFormatter? csvReportFormatter = null,
        ILootYamlReportFormatter? lootYamlReportFormatter = null,
        ISettingsService? settingsService = null,
        IUiaAnnouncementService? uiaAnnouncementService = null,
        IReportInteractionService? interactionService = null)
        : base(
            NavigationSection.Report,
            title: "Cleaning Report",
            emptyStateTitle: "No Cleaning Report Yet",
            emptyStateDescription: "Run a Dry Run or Quick Auto Clean session to inspect authoritative ITM, UDR, and deleted navmesh findings.",
            emptyStateActionLabel: "Go to Clean")
    {
        _reportHistoryService = reportHistoryService;
        _backupService = backupService;
        _platformShellService = platformShellService;
        _jsonReportFormatter = jsonReportFormatter ?? new JsonReportFormatter();
        _plainTextReportFormatter = plainTextReportFormatter ?? new PlainTextReportFormatter();
        _csvReportFormatter = csvReportFormatter ?? new CsvReportFormatter();
        _lootYamlReportFormatter = lootYamlReportFormatter ?? new LootYamlReportFormatter();
        _settingsService = settingsService;
        _uiaAnnouncementService = uiaAnnouncementService;
        InteractionService = interactionService;

        RecentRuns = new ObservableCollection<ReportRunHistoryItemViewModel>();
        AllPlugins = new ObservableCollection<ReportPluginItemViewModel>();
        VisiblePlugins = new ObservableCollection<ReportPluginItemViewModel>();
        VisibleRecords = new ObservableCollection<ReportRecordRowViewModel>();
        SelectedPluginWarnings = new ObservableCollection<ReportWarningItemViewModel>();
        RunWarnings = new ObservableCollection<ReportWarningItemViewModel>();

        PropertyChanged += OnSelfPropertyChanged;
    }

    /// <summary>
    /// UI interaction port for clipboard copy, save-file pickers, and confirmation dialogs.
    /// Can be supplied via DI or attached by <c>ReportView</c> once mounted in a visual tree.
    /// </summary>
    public IReportInteractionService? InteractionService { get; set; }

    public ObservableCollection<ReportRunHistoryItemViewModel> RecentRuns { get; }

    public ObservableCollection<ReportPluginItemViewModel> AllPlugins { get; }

    public ObservableCollection<ReportPluginItemViewModel> VisiblePlugins { get; }

    public ObservableCollection<ReportRecordRowViewModel> VisibleRecords { get; }

    public ObservableCollection<ReportWarningItemViewModel> SelectedPluginWarnings { get; }

    public ObservableCollection<ReportWarningItemViewModel> RunWarnings { get; }

    public event EventHandler? FocusRecordsSearchRequested;

    public event EventHandler<DryRunLiveCleanRequestedEventArgs>? RunLiveCleanWithSameQueueRequested;

    public event EventHandler<ReportBackupRestoredEventArgs>? BackupRestored;

    [ObservableProperty]
    private PersistedCleaningReport? _latestReport;

    [ObservableProperty]
    private CleaningRunReport? _latestRunReport;

    [ObservableProperty]
    private string _latestRunSummary = string.Empty;

    [ObservableProperty]
    private int _recentReportCount;

    [ObservableProperty]
    private ReportRunHistoryItemViewModel? _selectedRecentRun;

    [ObservableProperty]
    private bool _isLoadingHistory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHistoryWarnings))]
    private int _historyWarningsCount;

    [ObservableProperty]
    private string? _historyWarningMessage;

    [ObservableProperty]
    private bool _recordsTruncated;

    [ObservableProperty]
    private string? _recordsTruncatedNotice;

    [ObservableProperty]
    private string _reportTitle = "Cleaning Report";

    [ObservableProperty]
    private CleaningStatus? _runStatus;

    [ObservableProperty]
    private bool _isDryRun;

    [ObservableProperty]
    private bool _wasCancelled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFatalError))]
    private string? _fatalError;

    [ObservableProperty]
    private string _primaryCleanedKpiLabel = "Cleaned";

    [ObservableProperty]
    private int _primaryCleanedKpiCount;

    [ObservableProperty]
    private int _cleanedCount;

    [ObservableProperty]
    private int _wouldCleanCount;

    [ObservableProperty]
    private int _alreadyCleanCount;

    [ObservableProperty]
    private int _totalItms;

    [ObservableProperty]
    private int _totalUdrs;

    [ObservableProperty]
    private int _totalDeletedNavmeshes;

    [ObservableProperty]
    private int _skippedCount;

    [ObservableProperty]
    private int _failedCount;

    [ObservableProperty]
    private int _skippedOrFailedCount;

    [ObservableProperty]
    private int _cancelledCount;

    [ObservableProperty]
    private int _notRunCount;

    [ObservableProperty]
    private int _totalPluginsCount;

    [ObservableProperty]
    private int _totalWarningCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedPlugin))]
    private ReportPluginItemViewModel? _selectedPlugin;

    [ObservableProperty]
    private string _selectedPluginFilter = ReportPluginFilterLabels.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllPluginsFilterSelected))]
    [NotifyPropertyChangedFor(nameof(IsChangedPluginsFilterSelected))]
    [NotifyPropertyChangedFor(nameof(IsWarningsPluginsFilterSelected))]
    [NotifyPropertyChangedFor(nameof(IsFailedAndSkippedPluginsFilterSelected))]
    private ReportPluginFilterKind _selectedPluginFilterKind = ReportPluginFilterKind.All;

    [ObservableProperty]
    private int _allPluginsCount;

    [ObservableProperty]
    private int _changedPluginsCount;

    [ObservableProperty]
    private int _warningsPluginsCount;

    [ObservableProperty]
    private int _failedAndSkippedPluginsCount;

    [ObservableProperty]
    private ReportDetailTab _selectedDetailTab = ReportDetailTab.Summary;

    [ObservableProperty]
    private int _selectedDetailTabIndex;

    [ObservableProperty]
    private ReportRecordRowViewModel? _selectedRecord;

    [ObservableProperty]
    private string _selectedRecordFilter = ReportRecordFilterLabels.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllRecordsFilterSelected))]
    [NotifyPropertyChangedFor(nameof(IsItmRecordsFilterSelected))]
    [NotifyPropertyChangedFor(nameof(IsUdrRecordsFilterSelected))]
    [NotifyPropertyChangedFor(nameof(IsDeletedNavmeshRecordsFilterSelected))]
    [NotifyPropertyChangedFor(nameof(IsWarningsRecordsFilterSelected))]
    private ReportRecordFilterKind _selectedRecordFilterKind = ReportRecordFilterKind.All;

    [ObservableProperty]
    private string _recordsSearchText = string.Empty;

    [ObservableProperty]
    private int _allRecordsCount;

    [ObservableProperty]
    private int _itmRecordsCount;

    [ObservableProperty]
    private int _udrRecordsCount;

    [ObservableProperty]
    private int _deletedNavmeshRecordsCount;

    [ObservableProperty]
    private int _warningRecordsCount;

    [ObservableProperty]
    private HistoricalReportActionAvailability? _actionAvailability;

    [ObservableProperty]
    private bool _isRestoringBackup;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RunLootYamlTooltip))]
    private bool _canExportRunLootYaml;

    [ObservableProperty]
    private string? _statusMessage;

    public bool CanExportReport => HasContent;

    public string RunLootYamlTooltip => CanExportRunLootYaml
        ? "Export or copy LOOT v0.29 YAML entries for eligible Plugins in this report."
        : "No Plugins in this report are eligible for LOOT YAML metadata.";

    public bool CanCopySelectedPluginLootYaml => SelectedPlugin is { CanCopyLootYaml: true };

    public string SelectedPluginLootYamlTooltip => SelectedPlugin?.CopyLootYamlTooltip
        ?? "Select a Plugin to copy LOOT YAML metadata.";

    public bool HasRecentRuns => RecentRuns.Count > 0;

    public bool HasPersistedHistory => RecentRuns.Any(static r => r.IsPersisted);

    public bool HasHistoryWarnings => HistoryWarningsCount > 0;

    public bool HasFatalError => !string.IsNullOrWhiteSpace(FatalError);

    public bool ShowBackupActions
        => HasContent && ActionAvailability is { HasBackup: true, HasAlternateOutput: false, IsDryRun: false };

    public bool ShowAlternateOutputActions
        => HasContent && ActionAvailability is { HasAlternateOutput: true, IsDryRun: false };

    public bool ShowRevealOutputArchiveAction
        => ShowAlternateOutputActions && !string.IsNullOrWhiteSpace(ActionAvailability?.ResolvedOutputArchivePath);

    public bool ShowDryRunActions
        => HasContent && IsDryRun;

    public string? DryRunQueueNotice => ActionAvailability?.DryRunQueueNotice;

    public bool HasDryRunQueueNotice
        => ShowDryRunActions && !string.IsNullOrWhiteSpace(DryRunQueueNotice);

    public string UndoWholeRunTooltip
    {
        get
        {
            if (IsRunActive)
            {
                return "Cannot restore Backups while a cleaning run is active.";
            }

            if (IsRestoringBackup)
            {
                return "Restoring Backup…";
            }

            if (ActionAvailability is { CanUndoWholeRun: true })
            {
                return string.IsNullOrWhiteSpace(ActiveDataDirectory)
                    ? "Active Data directory is unavailable."
                    : "Restore all backed-up Plugins from this run.";
            }

            return ActionAvailability?.BackupDisabledReason
                ?? HistoricalReportActionAvailability.BackupMissingReason;
        }
    }

    public string OpenBackupFolderTooltip
        => ActionAvailability is { CanOpenBackupFolder: true }
            ? "Open Backup folder in Explorer."
            : ActionAvailability?.BackupDisabledReason
                ?? HistoricalReportActionAvailability.BackupMissingReason;

    public string OpenOutputFolderTooltip
        => ActionAvailability is { CanOpenOutputFolder: true }
            ? "Open Alternate Output Directory in Explorer."
            : ActionAvailability?.OutputFolderDisabledReason
                ?? HistoricalReportActionAvailability.OutputFolderMissingReason;

    public string RevealOutputArchiveTooltip
        => ActionAvailability is { CanRevealOutputArchive: true }
            ? "Reveal .zip archive in Explorer."
            : ActionAvailability?.OutputArchiveDisabledReason
                ?? HistoricalReportActionAvailability.OutputArchiveMissingReason;

    public string RunLiveCleanWithSameQueueTooltip
    {
        get
        {
            if (IsRunActive)
            {
                return "Wait for the active run to finish before starting a Live Clean.";
            }

            if (ActionAvailability is { CanRunLiveCleanWithSameQueue: true })
            {
                return !string.IsNullOrWhiteSpace(DryRunQueueNotice)
                    ? $"Load available Plugins from this Dry Run into Clean. {DryRunQueueNotice}"
                    : "Load this Dry Run's Cleaning Queue into Clean for a Live Clean.";
            }

            return DryRunQueueNotice
                ?? "No originally queued Plugins exist in the active Data directory.";
        }
    }

    public bool HasSelectedPlugin => SelectedPlugin is not null;

    public bool HasVisiblePlugins => VisiblePlugins.Count > 0;

    public bool ShowNoPluginFilterMatchesState => HasContent && AllPlugins.Count > 0 && VisiblePlugins.Count == 0;

    public bool HasVisibleRecords => VisibleRecords.Count > 0;

    public bool ShowNoRecordFilterMatchesState => SelectedPlugin is { HasRecords: true } && VisibleRecords.Count == 0;

    public bool HasSelectedPluginWarnings => SelectedPluginWarnings.Count > 0;

    public bool HasRunWarnings => RunWarnings.Count > 0;

    public bool HasAnySelectedOrRunWarnings => HasSelectedPluginWarnings || HasRunWarnings;

    public int SelectedOrRunWarningsCount => SelectedPluginWarnings.Count + RunWarnings.Count;

    public bool IsAllPluginsFilterSelected => SelectedPluginFilterKind == ReportPluginFilterKind.All;

    public bool IsChangedPluginsFilterSelected => SelectedPluginFilterKind == ReportPluginFilterKind.Changed;

    public bool IsWarningsPluginsFilterSelected => SelectedPluginFilterKind == ReportPluginFilterKind.Warnings;

    public bool IsFailedAndSkippedPluginsFilterSelected => SelectedPluginFilterKind == ReportPluginFilterKind.FailedAndSkipped;

    public bool IsAllRecordsFilterSelected => SelectedRecordFilterKind == ReportRecordFilterKind.All;

    public bool IsItmRecordsFilterSelected => SelectedRecordFilterKind == ReportRecordFilterKind.Itm;

    public bool IsUdrRecordsFilterSelected => SelectedRecordFilterKind == ReportRecordFilterKind.Udr;

    public bool IsDeletedNavmeshRecordsFilterSelected => SelectedRecordFilterKind == ReportRecordFilterKind.DeletedNavmesh;

    public bool IsWarningsRecordsFilterSelected => SelectedRecordFilterKind == ReportRecordFilterKind.Warnings;

    public void SetLatestReport(PersistedCleaningReport? report)
    {
        SetCompletedRun(report?.Report, report);
    }

    public void SetCompletedRun(
        CleaningRunReport? report,
        PersistedCleaningReport? persistedReport = null,
        int? recentReportCount = null)
    {
        var effectiveReport = report ?? persistedReport?.Report;

        ApplyActiveReport(effectiveReport, persistedReport);

        if (effectiveReport is not null)
        {
            UpsertRecentRunItem(effectiveReport, persistedReport);
        }

        if (recentReportCount is { } count)
        {
            RecentReportCount = Math.Max(0, count);
        }
        else
        {
            RecentReportCount = RecentRuns.Count;
        }

        NotifyHistoryStateChanged();
        TriggerActionAvailabilityRefresh();
    }

    public async Task SetCompletedRunAsync(
        CleaningRunReport? report,
        PersistedCleaningReport? persistedReport = null,
        int? recentReportCount = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveReport = report ?? persistedReport?.Report;

        ApplyActiveReport(effectiveReport, persistedReport);

        if (effectiveReport is not null)
        {
            UpsertRecentRunItem(effectiveReport, persistedReport);
        }

        if (recentReportCount is { } count)
        {
            RecentReportCount = Math.Max(0, count);
        }
        else
        {
            RecentReportCount = RecentRuns.Count;
        }

        NotifyHistoryStateChanged();
        await RefreshActionAvailabilityAsync(cancellationToken);
    }

    /// <summary>
    /// Loads up to 10 persisted Cleaning Reports for <paramref name="game"/> (newest first),
    /// preloading the newest report into the Report view without switching away from the active page.
    /// </summary>
    public async Task LoadHistoryAsync(
        TargetGame game,
        string? activeDataDirectory = null,
        string? backupRootOverride = null,
        CancellationToken cancellationToken = default)
    {
        var loadGeneration = Interlocked.Increment(ref _historyLoadGeneration);

        ActiveGame = game;
        if (activeDataDirectory is not null)
        {
            ActiveDataDirectory = activeDataDirectory;
        }

        if (backupRootOverride is not null)
        {
            _backupRootOverride = backupRootOverride;
        }

        if (_reportHistoryService is null)
        {
            ClearRecentRunsAndActiveReport();
            return;
        }

        IsLoadingHistory = true;
        ClearHistoryCommand.NotifyCanExecuteChanged();
        try
        {
            var listed = await _reportHistoryService.ListReportsAsync(game, cancellationToken);
            if (loadGeneration != Volatile.Read(ref _historyLoadGeneration))
            {
                return;
            }

            HistoryWarningsCount = listed.Warnings.Count;
            HistoryWarningMessage = listed.Warnings.Count switch
            {
                0 => null,
                1 => $"Skipped 1 unreadable persisted report ({listed.Warnings[0].FileName}).",
                var n => string.Create(
                    CultureInfo.InvariantCulture,
                    $"Skipped {n} unreadable persisted reports.")
            };

            _isUpdatingHistorySelection = true;
            try
            {
                RecentRuns.Clear();
                var maxCount = Math.Min(listed.Reports.Count, ReportHistoryPersistOptions.DefaultMaxRetainedReports);
                for (var i = 0; i < maxCount; i++)
                {
                    var persisted = listed.Reports[i];
                    RecentRuns.Add(new ReportRunHistoryItemViewModel(persisted.Report, persisted));
                }

                RecentReportCount = RecentRuns.Count;
                SelectedRecentRun = RecentRuns.FirstOrDefault();
            }
            finally
            {
                _isUpdatingHistorySelection = false;
            }

            if (SelectedRecentRun is { } newest)
            {
                ApplyActiveReport(newest.Report, newest.PersistedReport);
                await RefreshActionAvailabilityAsync(cancellationToken);
            }
            else
            {
                ApplyActiveReport(report: null, persistedReport: null);
                ActionAvailability = null;
            }

            NotifyHistoryStateChanged();
        }
        finally
        {
            if (loadGeneration == Volatile.Read(ref _historyLoadGeneration))
            {
                IsLoadingHistory = false;
                ClearHistoryCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public override void UpdateContext(
        TargetGame? game,
        string? gameDisplayName,
        string? activeDataDirectory)
    {
        var dataDirChanged = !string.Equals(ActiveDataDirectory, activeDataDirectory, StringComparison.OrdinalIgnoreCase);
        base.UpdateContext(game, gameDisplayName, activeDataDirectory);

        if (dataDirChanged && HasContent)
        {
            TriggerActionAvailabilityRefresh();
        }
    }

    public override void UpdateRunState(bool isRunActive)
    {
        base.UpdateRunState(isRunActive);
        NotifyDynamicActionStateChanged();
        ClearHistoryCommand.NotifyCanExecuteChanged();
    }

    protected override void Refresh()
    {
        base.Refresh();
        if (HasContent)
        {
            TriggerActionAvailabilityRefresh();
        }
    }

    /// <summary>
    /// Dynamically re-verifies Backup, Alternate Output Directory / <c>.zip</c>, and Dry Run
    /// <c>Data/</c> Plugin availability against the current filesystem state.
    /// </summary>
    public async Task RefreshActionAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        var generation = Interlocked.Increment(ref _actionVerifyGeneration);
        var activeReport = LatestRunReport ?? LatestReport?.Report;
        if (activeReport is null)
        {
            ActionAvailability = null;
            return;
        }

        var persisted = LatestReport ?? WrapInMemoryReport(activeReport);
        var effectiveDataDir = !string.IsNullOrWhiteSpace(ActiveDataDirectory)
            ? ActiveDataDirectory
            : activeReport.DataDirectory;
        var backupRootOverride = _backupRootOverride ?? _settingsService?.Current.BackupRootOverride;

        HistoricalReportActionAvailability availability;
        if (_reportHistoryService is not null)
        {
            availability = await _reportHistoryService.VerifyHistoricalActionsAsync(
                persisted,
                effectiveDataDir,
                backupRootOverride,
                cancellationToken);
        }
        else
        {
            availability = BuildFallbackActionAvailability(activeReport, persisted, effectiveDataDir);
        }

        if (generation != Volatile.Read(ref _actionVerifyGeneration))
        {
            return;
        }

        ActionAvailability = availability;
    }

    [RelayCommand(CanExecute = nameof(CanExecuteUndoWholeRun))]
    private async Task UndoWholeRunAsync(CancellationToken cancellationToken = default)
    {
        if (!CanExecuteUndoWholeRun()
            || _backupService is null
            || InteractionService is null
            || ActionAvailability is not { ResolvedBackupDirectory: { } backupDir }
            || string.IsNullOrWhiteSpace(ActiveDataDirectory))
        {
            return;
        }

        var activeReport = LatestRunReport ?? LatestReport?.Report;
        if (activeReport is null)
        {
            return;
        }

        IsRestoringBackup = true;
        try
        {
            var plan = await _backupService.PlanRunRestoreAsync(
                backupDir,
                ActiveDataDirectory,
                cancellationToken: cancellationToken);

            var confirmation = await InteractionService.ConfirmBackupRestoreAsync(plan, cancellationToken);
            if (confirmation is null)
            {
                return;
            }

            var result = await _backupService.RestoreRunAsync(
                backupDir,
                ActiveDataDirectory,
                confirmation,
                cancellationToken: cancellationToken);

            var summary = FormatRestoreOutcomeSummary(result);
            StatusMessage = summary;
            _uiaAnnouncementService?.AnnouncePolite(summary, category: "report-backup", bypassThrottle: true);

            BackupRestored?.Invoke(
                this,
                new ReportBackupRestoredEventArgs(
                    activeReport.TargetGame,
                    ActionAvailability.BackupRunId,
                    backupDir,
                    result));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            var errorMessage = $"Failed to restore Backup: {ex.Message}";
            StatusMessage = errorMessage;
            _uiaAnnouncementService?.AnnounceAssertive(errorMessage, category: "report-backup");
        }
        finally
        {
            IsRestoringBackup = false;
            try
            {
                await RefreshActionAvailabilityAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                if (string.IsNullOrWhiteSpace(StatusMessage))
                {
                    StatusMessage = $"Could not verify report actions: {ex.Message}";
                }
            }
        }
    }

    private bool CanExecuteUndoWholeRun()
        => !IsRunActive
            && !IsRestoringBackup
            && ShowBackupActions
            && ActionAvailability is { CanUndoWholeRun: true, ResolvedBackupDirectory.Length: > 0 }
            && _backupService is not null
            && !string.IsNullOrWhiteSpace(ActiveDataDirectory);

    [RelayCommand(CanExecute = nameof(CanExecuteOpenBackupFolder))]
    private void OpenBackupFolder()
    {
        if (!CanExecuteOpenBackupFolder()
            || _platformShellService is null
            || ActionAvailability is not { ResolvedBackupDirectory: { } backupDir })
        {
            return;
        }

        try
        {
            _platformShellService.OpenFolder(backupDir);
        }
        catch (Exception ex)
        {
            var errorMessage = $"Could not open Backup folder: {ex.Message}";
            StatusMessage = errorMessage;
            _uiaAnnouncementService?.AnnouncePolite(errorMessage, category: "report-backup", bypassThrottle: true);
        }
    }

    private bool CanExecuteOpenBackupFolder()
        => ShowBackupActions
            && ActionAvailability is { CanOpenBackupFolder: true, ResolvedBackupDirectory.Length: > 0 };

    [RelayCommand(CanExecute = nameof(CanExecuteOpenOutputFolder))]
    private void OpenOutputFolder()
    {
        if (!CanExecuteOpenOutputFolder()
            || _platformShellService is null
            || ActionAvailability is not { ResolvedOutputDirectory: { } outputDir })
        {
            return;
        }

        try
        {
            _platformShellService.OpenFolder(outputDir);
        }
        catch (Exception ex)
        {
            var errorMessage = $"Could not open Alternate Output Directory: {ex.Message}";
            StatusMessage = errorMessage;
            _uiaAnnouncementService?.AnnouncePolite(errorMessage, category: "report-output", bypassThrottle: true);
        }
    }

    private bool CanExecuteOpenOutputFolder()
        => ShowAlternateOutputActions
            && ActionAvailability is { CanOpenOutputFolder: true, ResolvedOutputDirectory.Length: > 0 };

    [RelayCommand(CanExecute = nameof(CanExecuteRevealOutputArchive))]
    private void RevealOutputArchive()
    {
        if (!CanExecuteRevealOutputArchive()
            || _platformShellService is null
            || ActionAvailability is not { ResolvedOutputArchivePath: { } archivePath })
        {
            return;
        }

        try
        {
            _platformShellService.RevealFileInExplorer(archivePath);
        }
        catch (Exception ex)
        {
            var errorMessage = $"Could not reveal output archive: {ex.Message}";
            StatusMessage = errorMessage;
            _uiaAnnouncementService?.AnnouncePolite(errorMessage, category: "report-output", bypassThrottle: true);
        }
    }

    private bool CanExecuteRevealOutputArchive()
        => ShowRevealOutputArchiveAction
            && ActionAvailability is { CanRevealOutputArchive: true, ResolvedOutputArchivePath.Length: > 0 };

    [RelayCommand(CanExecute = nameof(CanExecuteRunLiveCleanWithSameQueue))]
    private void RunLiveCleanWithSameQueue()
    {
        var activeReport = LatestRunReport ?? LatestReport?.Report;
        if (!CanExecuteRunLiveCleanWithSameQueue()
            || activeReport is null
            || ActionAvailability is not { } availability)
        {
            return;
        }

        RunLiveCleanWithSameQueueRequested?.Invoke(
            this,
            new DryRunLiveCleanRequestedEventArgs(
                activeReport.TargetGame,
                activeReport.DataDirectory,
                ActiveDataDirectory,
                availability.AvailableQueuePlugins,
                availability.MissingQueuePlugins,
                availability.IsDataDirectoryChanged,
                availability.DryRunQueueNotice));
    }

    private bool CanExecuteRunLiveCleanWithSameQueue()
        => !IsRunActive
            && ShowDryRunActions
            && ActionAvailability is { CanRunLiveCleanWithSameQueue: true };

    [RelayCommand(CanExecute = nameof(CanExecuteRunExport))]
    private async Task ExportJsonAsync(CancellationToken cancellationToken = default)
    {
        var activeReport = LatestRunReport ?? LatestReport?.Report;
        if (activeReport is null)
        {
            return;
        }

        var options = JsonReportFormatOptions.ExplicitExport with
        {
            AppVersion = LatestReport?.AppVersion,
            EnvironmentBadge = LatestReport?.EnvironmentBadge,
            BackupRunId = LatestReport?.BackupRunId ?? ActionAvailability?.BackupRunId,
            OutputArchivePath = LatestReport?.OutputArchivePath ?? ActionAvailability?.ResolvedOutputArchivePath
        };

        var formatted = _jsonReportFormatter.Format(activeReport, options);
        await SaveBytesWithFeedbackAsync(
            new ReportSaveFileRequest(
                Title: "Export Cleaning Report (JSON)",
                SuggestedFileName: BuildSuggestedRunExportFileName(activeReport, "CleaningReport", ".json"),
                DefaultExtension: ".json",
                FileTypeFilterName: "JSON files",
                FileTypePatterns: ["*.json"]),
            formatted.Utf8Bytes,
            formatDisplayName: "JSON Cleaning Report",
            cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanExecuteRunExport))]
    private async Task ExportPlainTextAsync(CancellationToken cancellationToken = default)
    {
        var activeReport = LatestRunReport ?? LatestReport?.Report;
        if (activeReport is null)
        {
            return;
        }

        var text = _plainTextReportFormatter.Format(
            activeReport,
            BuildPlainTextOptions(PlainTextReportMode.Full));

        await SaveBytesWithFeedbackAsync(
            new ReportSaveFileRequest(
                Title: "Export Plain Text Cleaning Report",
                SuggestedFileName: BuildSuggestedRunExportFileName(activeReport, "CleaningReport", ".txt"),
                DefaultExtension: ".txt",
                FileTypeFilterName: "Text files",
                FileTypePatterns: ["*.txt"]),
            Encoding.UTF8.GetBytes(text),
            formatDisplayName: "Plain-Text Cleaning Report",
            cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanExecuteRunExport))]
    private async Task ExportRecordsCsvAsync(CancellationToken cancellationToken = default)
    {
        var activeReport = LatestRunReport ?? LatestReport?.Report;
        if (activeReport is null)
        {
            return;
        }

        var csvUtf8Bom = _csvReportFormatter.FormatUtf8Bom(activeReport);
        await SaveBytesWithFeedbackAsync(
            new ReportSaveFileRequest(
                Title: "Export Affected Records CSV",
                SuggestedFileName: BuildSuggestedRunExportFileName(activeReport, "CleaningReport_Records", ".csv"),
                DefaultExtension: ".csv",
                FileTypeFilterName: "CSV files",
                FileTypePatterns: ["*.csv"]),
            csvUtf8Bom,
            formatDisplayName: "Records CSV",
            cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanExecuteRunLootYaml))]
    private async Task ExportLootYamlAsync(CancellationToken cancellationToken = default)
    {
        var activeReport = LatestRunReport ?? LatestReport?.Report;
        if (activeReport is null)
        {
            return;
        }

        var formatted = _lootYamlReportFormatter.FormatRun(
            activeReport,
            new LootYamlReportOptions
            {
                Flavor = LootYamlFlavor.MasterlistPr,
                AppVersion = LatestReport?.AppVersion
            });

        if (!formatted.HasEntries)
        {
            StatusMessage = RunLootYamlTooltip;
            return;
        }

        await SaveBytesWithFeedbackAsync(
            new ReportSaveFileRequest(
                Title: "Export LOOT YAML",
                SuggestedFileName: BuildSuggestedRunExportFileName(activeReport, "LOOT_Entries", ".yaml"),
                DefaultExtension: ".yaml",
                FileTypeFilterName: "YAML files",
                FileTypePatterns: ["*.yaml", "*.yml"]),
            Encoding.UTF8.GetBytes(formatted.Yaml),
            formatDisplayName: "LOOT YAML",
            cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanExecuteRunExport))]
    private async Task CopyPlainTextSummaryAsync(CancellationToken cancellationToken = default)
    {
        var activeReport = LatestRunReport ?? LatestReport?.Report;
        if (activeReport is null)
        {
            return;
        }

        var summaryText = _plainTextReportFormatter.Format(
            activeReport,
            BuildPlainTextOptions(PlainTextReportMode.Compact));

        await CopyTextWithFeedbackAsync(
            summaryText,
            successMessage: "Copied Plain-Text Summary to clipboard.",
            cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanExecuteRunLootYaml))]
    private async Task CopyRunLootMasterlistYamlAsync(CancellationToken cancellationToken = default)
    {
        var activeReport = LatestRunReport ?? LatestReport?.Report;
        if (activeReport is null)
        {
            return;
        }

        var formatted = _lootYamlReportFormatter.FormatRun(
            activeReport,
            new LootYamlReportOptions
            {
                Flavor = LootYamlFlavor.MasterlistPr,
                AppVersion = LatestReport?.AppVersion
            });

        if (!formatted.HasEntries)
        {
            StatusMessage = RunLootYamlTooltip;
            return;
        }

        await CopyTextWithFeedbackAsync(
            formatted.Yaml,
            successMessage: "Copied LOOT Masterlist YAML to clipboard.",
            cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanExecuteRunLootYaml))]
    private async Task CopyRunLootUserlistYamlAsync(CancellationToken cancellationToken = default)
    {
        var activeReport = LatestRunReport ?? LatestReport?.Report;
        if (activeReport is null)
        {
            return;
        }

        var formatted = _lootYamlReportFormatter.FormatRun(
            activeReport,
            new LootYamlReportOptions
            {
                Flavor = LootYamlFlavor.UserlistSafe,
                AppVersion = LatestReport?.AppVersion
            });

        if (!formatted.HasEntries)
        {
            StatusMessage = RunLootYamlTooltip;
            return;
        }

        await CopyTextWithFeedbackAsync(
            formatted.Yaml,
            successMessage: "Copied LOOT Userlist YAML to clipboard.",
            cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanCopyPluginLootYaml))]
    private async Task CopyPluginLootMasterlistYamlAsync(
        ReportPluginItemViewModel? plugin,
        CancellationToken cancellationToken = default)
    {
        var target = plugin ?? SelectedPlugin;
        if (target is not { CanCopyLootYaml: true, MasterlistLootYaml.Length: > 0 })
        {
            return;
        }

        await CopyTextWithFeedbackAsync(
            target.MasterlistLootYaml,
            successMessage: $"Copied LOOT Masterlist PR YAML for {target.FileName} to clipboard.",
            cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanCopyPluginLootYaml))]
    private async Task CopyPluginLootUserlistYamlAsync(
        ReportPluginItemViewModel? plugin,
        CancellationToken cancellationToken = default)
    {
        var target = plugin ?? SelectedPlugin;
        if (target is not { CanCopyLootYaml: true, UserlistLootYaml.Length: > 0 })
        {
            return;
        }

        await CopyTextWithFeedbackAsync(
            target.UserlistLootYaml,
            successMessage: $"Copied LOOT Userlist YAML for {target.FileName} to clipboard.",
            cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanExportPluginCsv))]
    private async Task ExportPluginCsvAsync(
        ReportPluginItemViewModel? plugin,
        CancellationToken cancellationToken = default)
    {
        var target = plugin ?? SelectedPlugin;
        var activeReport = LatestRunReport ?? LatestReport?.Report;
        if (target is null)
        {
            return;
        }

        var csvUtf8Bom = _csvReportFormatter.FormatUtf8Bom(target.Result);
        var timestamp = (activeReport?.CompletedAtUtc ?? DateTimeOffset.UtcNow)
            .ToUniversalTime()
            .ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        var safePluginName = SanitizeFileNameSegment(Path.GetFileNameWithoutExtension(target.FileName));

        await SaveBytesWithFeedbackAsync(
            new ReportSaveFileRequest(
                Title: $"Export {target.FileName} Records CSV",
                SuggestedFileName: $"{safePluginName}_Records_{timestamp}.csv",
                DefaultExtension: ".csv",
                FileTypeFilterName: "CSV files",
                FileTypePatterns: ["*.csv"]),
            csvUtf8Bom,
            formatDisplayName: $"{target.FileName} CSV",
            cancellationToken);
    }

    private bool CanExecuteRunExport() => HasContent;

    private bool CanExecuteRunLootYaml() => HasContent && CanExportRunLootYaml;

    private bool CanCopyPluginLootYaml(ReportPluginItemViewModel? plugin)
    {
        var target = plugin ?? SelectedPlugin;
        return target is { CanCopyLootYaml: true };
    }

    private bool CanExportPluginCsv(ReportPluginItemViewModel? plugin)
        => (plugin ?? SelectedPlugin) is not null;

    [RelayCommand(CanExecute = nameof(CanClearHistory))]
    private async Task ClearHistoryAsync(CancellationToken cancellationToken = default)
    {
        if (!CanClearHistory() || ActiveGame is not { } game || _reportHistoryService is null)
        {
            return;
        }

        if (InteractionService is null)
        {
            return;
        }

        var gameLabel = string.IsNullOrWhiteSpace(ActiveGameDisplayName)
            ? game.ToString()
            : ActiveGameDisplayName;

        try
        {
            var confirmed = await InteractionService.ConfirmAsync(
                new ReportConfirmationRequest(
                    Title: "Clear Report History?",
                    Message: $"Delete all persisted Cleaning Report history files for {gameLabel}? This only removes saved report JSON files and never deletes Backups.",
                    ConfirmButtonText: "Clear History",
                    CancelButtonText: "Cancel",
                    IsDestructive: true),
                cancellationToken);

            if (!confirmed)
            {
                return;
            }

            var result = await _reportHistoryService.ClearHistoryAsync(game, cancellationToken);
            ClearRecentRunsAndActiveReport();

            var noun = result.DeletedReportCount == 1 ? "report" : "reports";
            var message = string.Create(
                CultureInfo.InvariantCulture,
                $"Cleared {result.DeletedReportCount} persisted {noun} for {gameLabel}. Backups were not modified.");
            StatusMessage = message;
            _uiaAnnouncementService?.AnnouncePolite(message, category: "report-history", bypassThrottle: true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            var errorMessage = $"Failed to clear Report history: {ex.Message}";
            StatusMessage = errorMessage;
            _uiaAnnouncementService?.AnnouncePolite(errorMessage, category: "report-history", bypassThrottle: true);
        }
    }

    private bool CanClearHistory()
        => !IsRunActive
            && !IsLoadingHistory
            && _reportHistoryService is not null
            && ActiveGame.HasValue
            && HasPersistedHistory;

    [RelayCommand]
    private void SetPluginFilter(ReportPluginFilterKind filterKind)
    {
        if (SelectedPluginFilterKind == filterKind)
        {
            OnPropertyChanged(nameof(IsAllPluginsFilterSelected));
            OnPropertyChanged(nameof(IsChangedPluginsFilterSelected));
            OnPropertyChanged(nameof(IsWarningsPluginsFilterSelected));
            OnPropertyChanged(nameof(IsFailedAndSkippedPluginsFilterSelected));
            return;
        }

        SelectedPluginFilterKind = filterKind;
    }

    [RelayCommand]
    private void SetPluginFilterByName(string? filterName)
    {
        if (ReportPluginFilterLabels.TryParse(filterName, out var kind))
        {
            SelectedPluginFilterKind = kind;
        }
    }

    [RelayCommand]
    private void SetRecordFilter(ReportRecordFilterKind filterKind)
    {
        if (SelectedRecordFilterKind == filterKind)
        {
            OnPropertyChanged(nameof(IsAllRecordsFilterSelected));
            OnPropertyChanged(nameof(IsItmRecordsFilterSelected));
            OnPropertyChanged(nameof(IsUdrRecordsFilterSelected));
            OnPropertyChanged(nameof(IsDeletedNavmeshRecordsFilterSelected));
            OnPropertyChanged(nameof(IsWarningsRecordsFilterSelected));
            return;
        }

        SelectedRecordFilterKind = filterKind;
    }

    [RelayCommand]
    private void SetRecordFilterByName(string? filterName)
    {
        if (ReportRecordFilterLabels.TryParse(filterName, out var kind))
        {
            SelectedRecordFilterKind = kind;
        }
    }

    [RelayCommand]
    private void ClearRecordsSearch()
    {
        RecordsSearchText = string.Empty;
    }

    /// <summary>
    /// Contextual <c>Ctrl+F</c> hook: activates the Records detail tab and notifies the view to focus its search input.
    /// </summary>
    public void RequestFocusRecordsSearch()
    {
        if (HasContent)
        {
            SelectedDetailTab = ReportDetailTab.Records;
        }

        FocusRecordsSearchRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand(CanExecute = nameof(CanCopyRecordFormId))]
    private async Task CopyRecordFormIdAsync(ReportRecordRowViewModel? row, CancellationToken cancellationToken = default)
    {
        var target = row ?? SelectedRecord;
        if (target is null || string.IsNullOrEmpty(target.CopyableFormId))
        {
            return;
        }

        await CopyTextWithFeedbackAsync(
            target.CopyableFormId,
            successMessage: $"Copied FormID {target.CopyableFormId} to clipboard.",
            cancellationToken);
    }

    private bool CanCopyRecordFormId(ReportRecordRowViewModel? row)
    {
        var target = row ?? SelectedRecord;
        return target is { CanCopyFormId: true };
    }

    [RelayCommand(CanExecute = nameof(CanCopyWarningFormId))]
    private async Task CopyWarningFormIdAsync(ReportWarningItemViewModel? warning, CancellationToken cancellationToken = default)
    {
        if (warning is null || string.IsNullOrEmpty(warning.CopyableFormId))
        {
            return;
        }

        await CopyTextWithFeedbackAsync(
            warning.CopyableFormId,
            successMessage: $"Copied FormID {warning.CopyableFormId} to clipboard.",
            cancellationToken);
    }

    private static bool CanCopyWarningFormId(ReportWarningItemViewModel? warning)
        => warning is { CanCopyFormId: true };

    partial void OnSelectedRecentRunChanged(ReportRunHistoryItemViewModel? value)
    {
        if (_isUpdatingHistorySelection)
        {
            return;
        }

        if (value is null)
        {
            ApplyActiveReport(report: null, persistedReport: null);
            ActionAvailability = null;
            return;
        }

        ApplyActiveReport(value.Report, value.PersistedReport);
        TriggerActionAvailabilityRefresh();
    }

    partial void OnActionAvailabilityChanged(HistoricalReportActionAvailability? value)
    {
        NotifyDynamicActionStateChanged();
    }

    partial void OnIsRestoringBackupChanged(bool value)
    {
        NotifyDynamicActionStateChanged();
    }

    partial void OnSelectedPluginChanged(ReportPluginItemViewModel? value)
    {
        SyncSelectedPluginDetails();
    }

    partial void OnSelectedRecordChanged(ReportRecordRowViewModel? value)
    {
        CopyRecordFormIdCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedDetailTabChanged(ReportDetailTab value)
    {
        if (_suppressTabSync)
        {
            return;
        }

        _suppressTabSync = true;
        try
        {
            SelectedDetailTabIndex = (int)value;
        }
        finally
        {
            _suppressTabSync = false;
        }
    }

    partial void OnSelectedDetailTabIndexChanged(int value)
    {
        if (_suppressTabSync)
        {
            return;
        }

        var clamped = Math.Clamp(value, 0, (int)ReportDetailTab.Warnings);
        _suppressTabSync = true;
        try
        {
            SelectedDetailTab = (ReportDetailTab)clamped;
            if (clamped != value)
            {
                SelectedDetailTabIndex = clamped;
            }
        }
        finally
        {
            _suppressTabSync = false;
        }
    }

    partial void OnSelectedRecordFilterKindChanged(ReportRecordFilterKind value)
    {
        if (!_suppressRecordFilterSync)
        {
            _suppressRecordFilterSync = true;
            try
            {
                SelectedRecordFilter = ReportRecordFilterLabels.ToDisplayLabel(value);
            }
            finally
            {
                _suppressRecordFilterSync = false;
            }
        }

        RebuildVisibleRecords();
    }

    partial void OnSelectedRecordFilterChanged(string value)
    {
        if (_suppressRecordFilterSync)
        {
            return;
        }

        if (ReportRecordFilterLabels.TryParse(value, out var kind))
        {
            _suppressRecordFilterSync = true;
            try
            {
                SelectedRecordFilterKind = kind;
            }
            finally
            {
                _suppressRecordFilterSync = false;
            }

            RebuildVisibleRecords();
        }
    }

    partial void OnRecordsSearchTextChanged(string value)
    {
        if (!_suppressSearchSync)
        {
            _suppressSearchSync = true;
            try
            {
                SearchQuery = value ?? string.Empty;
            }
            finally
            {
                _suppressSearchSync = false;
            }
        }

        RebuildVisibleRecords();
    }

    partial void OnLatestReportChanged(PersistedCleaningReport? value)
    {
        if (_isUpdatingReportState)
        {
            return;
        }

        _isUpdatingReportState = true;
        try
        {
            LatestRunReport = value?.Report;
        }
        finally
        {
            _isUpdatingReportState = false;
        }

        SyncDerivedReportState();
    }

    partial void OnLatestRunReportChanged(CleaningRunReport? value)
    {
        if (_isUpdatingReportState)
        {
            return;
        }

        SyncDerivedReportState();
    }

    partial void OnSelectedPluginFilterKindChanged(ReportPluginFilterKind value)
    {
        if (!_suppressPluginFilterSync)
        {
            _suppressPluginFilterSync = true;
            try
            {
                SelectedPluginFilter = ReportPluginFilterLabels.ToDisplayLabel(value);
            }
            finally
            {
                _suppressPluginFilterSync = false;
            }
        }

        RebuildVisiblePlugins();
    }

    partial void OnSelectedPluginFilterChanged(string value)
    {
        if (_suppressPluginFilterSync)
        {
            return;
        }

        if (ReportPluginFilterLabels.TryParse(value, out var kind))
        {
            _suppressPluginFilterSync = true;
            try
            {
                SelectedPluginFilterKind = kind;
            }
            finally
            {
                _suppressPluginFilterSync = false;
            }

            RebuildVisiblePlugins();
        }
    }

    protected override void OnEmptyStateAction()
    {
        RequestNavigation(NavigationSection.Clean);
    }

    private void ApplyActiveReport(
        CleaningRunReport? report,
        PersistedCleaningReport? persistedReport)
    {
        _isUpdatingReportState = true;
        try
        {
            LatestReport = persistedReport;
            LatestRunReport = report ?? persistedReport?.Report;
        }
        finally
        {
            _isUpdatingReportState = false;
        }

        SyncDerivedReportState();
    }

    private void UpsertRecentRunItem(
        CleaningRunReport report,
        PersistedCleaningReport? persistedReport)
    {
        _isUpdatingHistorySelection = true;
        try
        {
            for (var i = RecentRuns.Count - 1; i >= 0; i--)
            {
                if (RecentRuns[i].RunId == report.RunId)
                {
                    RecentRuns.RemoveAt(i);
                }
            }

            var item = new ReportRunHistoryItemViewModel(report, persistedReport);
            RecentRuns.Insert(0, item);

            while (RecentRuns.Count > ReportHistoryPersistOptions.DefaultMaxRetainedReports)
            {
                RecentRuns.RemoveAt(RecentRuns.Count - 1);
            }

            SelectedRecentRun = item;
        }
        finally
        {
            _isUpdatingHistorySelection = false;
        }
    }

    private void ClearRecentRunsAndActiveReport()
    {
        _isUpdatingHistorySelection = true;
        try
        {
            RecentRuns.Clear();
            SelectedRecentRun = null;
            RecentReportCount = 0;
            HistoryWarningsCount = 0;
            HistoryWarningMessage = null;
        }
        finally
        {
            _isUpdatingHistorySelection = false;
        }

        ApplyActiveReport(report: null, persistedReport: null);
        ActionAvailability = null;
        NotifyHistoryStateChanged();
    }

    private void TriggerActionAvailabilityRefresh()
    {
        ViewModelTaskHelpers.FireAndForgetSafe(
            () => RefreshActionAvailabilityAsync(),
            onError: ex => StatusMessage = $"Could not verify report actions: {ex.Message}");
    }

    private void NotifyDynamicActionStateChanged()
    {
        OnPropertyChanged(nameof(ShowBackupActions));
        OnPropertyChanged(nameof(ShowAlternateOutputActions));
        OnPropertyChanged(nameof(ShowRevealOutputArchiveAction));
        OnPropertyChanged(nameof(ShowDryRunActions));
        OnPropertyChanged(nameof(DryRunQueueNotice));
        OnPropertyChanged(nameof(HasDryRunQueueNotice));
        OnPropertyChanged(nameof(UndoWholeRunTooltip));
        OnPropertyChanged(nameof(OpenBackupFolderTooltip));
        OnPropertyChanged(nameof(OpenOutputFolderTooltip));
        OnPropertyChanged(nameof(RevealOutputArchiveTooltip));
        OnPropertyChanged(nameof(RunLiveCleanWithSameQueueTooltip));

        UndoWholeRunCommand.NotifyCanExecuteChanged();
        OpenBackupFolderCommand.NotifyCanExecuteChanged();
        OpenOutputFolderCommand.NotifyCanExecuteChanged();
        RevealOutputArchiveCommand.NotifyCanExecuteChanged();
        RunLiveCleanWithSameQueueCommand.NotifyCanExecuteChanged();
    }

    private static PersistedCleaningReport WrapInMemoryReport(CleaningRunReport report)
        => new()
        {
            FilePath = string.Empty,
            FileName = string.Empty,
            FileSizeBytes = 0,
            Document = new JsonCleaningReportDocument
            {
                Report = report
            }
        };

    private static HistoricalReportActionAvailability BuildFallbackActionAvailability(
        CleaningRunReport report,
        PersistedCleaningReport persisted,
        string? activeDataDirectory)
    {
        var isDryRun = report.Mode == CleaningMode.DryRun;
        var hasBackup = !isDryRun && (persisted.BackupRunId.HasValue || !string.IsNullOrWhiteSpace(report.BackupDirectory));
        var backupDir = hasBackup && !string.IsNullOrWhiteSpace(report.BackupDirectory) ? report.BackupDirectory.Trim() : null;
        var backupExists = backupDir is not null && Directory.Exists(backupDir);

        var rawAlt = string.IsNullOrWhiteSpace(report.AlternateOutputPath) ? null : report.AlternateOutputPath.Trim();
        var rawZip = string.IsNullOrWhiteSpace(persisted.OutputArchivePath)
            ? (rawAlt is not null && rawAlt.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? rawAlt : null)
            : persisted.OutputArchivePath.Trim();
        var hasAlt = !isDryRun && (rawAlt is not null || rawZip is not null);
        var outDir = rawAlt is not null && !rawAlt.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            ? rawAlt
            : (rawZip is not null ? Path.GetDirectoryName(rawZip) : null);
        var outDirExists = outDir is not null && Directory.Exists(outDir);
        var zipExists = rawZip is not null && File.Exists(rawZip);

        var available = new List<PluginKey>();
        var missing = new List<PluginKey>();
        var dataChanged = false;
        string? notice = null;

        if (isDryRun)
        {
            dataChanged = string.IsNullOrWhiteSpace(activeDataDirectory)
                || !string.Equals(
                    Path.TrimEndingDirectorySeparator(activeDataDirectory.Trim()),
                    Path.TrimEndingDirectorySeparator((report.DataDirectory ?? string.Empty).Trim()),
                    StringComparison.OrdinalIgnoreCase);

            var dirExists = !string.IsNullOrWhiteSpace(activeDataDirectory) && Directory.Exists(activeDataDirectory);
            var seen = new HashSet<PluginKey>();
            foreach (var r in report.Results)
            {
                if (r.Plugin.IsNull || !seen.Add(r.Plugin))
                {
                    continue;
                }

                if (dirExists && File.Exists(Path.Combine(activeDataDirectory!, r.Plugin.FileName)))
                {
                    available.Add(r.Plugin);
                }
                else
                {
                    missing.Add(r.Plugin);
                }
            }

            var parts = new List<string>(2);
            if (dataChanged)
            {
                parts.Add("Active Data directory differs from the original Dry Run Data directory.");
            }

            if (available.Count == 0 && missing.Count > 0)
            {
                parts.Add("None of the originally queued Plugins exist in the active Data directory.");
            }
            else if (missing.Count > 0)
            {
                parts.Add(missing.Count == 1
                    ? "1 originally queued Plugin is missing from the active Data directory."
                    : string.Create(CultureInfo.InvariantCulture, $"{missing.Count} originally queued Plugins are missing from the active Data directory."));
            }

            notice = parts.Count == 0 ? null : string.Join(" ", parts);
        }

        return new HistoricalReportActionAvailability
        {
            HasBackup = hasBackup,
            BackupExists = backupExists,
            BackupRunId = persisted.BackupRunId ?? (hasBackup ? report.RunId : null),
            ResolvedBackupDirectory = backupExists ? backupDir : null,
            CanUndoWholeRun = backupExists,
            CanOpenBackupFolder = backupExists,
            BackupDisabledReason = hasBackup && !backupExists ? HistoricalReportActionAvailability.BackupMissingReason : null,
            HasAlternateOutput = hasAlt,
            ResolvedOutputDirectory = outDir,
            OutputDirectoryExists = outDirExists,
            CanOpenOutputFolder = outDirExists,
            OutputFolderDisabledReason = hasAlt && outDir is not null && !outDirExists ? HistoricalReportActionAvailability.OutputFolderMissingReason : null,
            ResolvedOutputArchivePath = rawZip,
            OutputArchiveExists = zipExists,
            CanRevealOutputArchive = zipExists,
            OutputArchiveDisabledReason = hasAlt && rawZip is not null && !zipExists ? HistoricalReportActionAvailability.OutputArchiveMissingReason : null,
            IsDryRun = isDryRun,
            CanRunLiveCleanWithSameQueue = isDryRun && available.Count > 0,
            IsDataDirectoryChanged = dataChanged,
            AvailableQueuePlugins = available,
            MissingQueuePlugins = missing,
            DryRunQueueNotice = notice
        };
    }

    private static string FormatRestoreOutcomeSummary(BackupRestoreResult result)
    {
        var parts = new List<string>(4);
        if (result.RestoredCount > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"Restored {result.RestoredCount} {(result.RestoredCount == 1 ? "Plugin" : "Plugins")}"));
        }

        if (result.AlreadyMatchesPreCleanCount > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{result.AlreadyMatchesPreCleanCount} already matched pre-clean"));
        }

        if (result.IntegrityFailureCount > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{result.IntegrityFailureCount} failed integrity verification"));
        }

        if (result.FailedCount > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{result.FailedCount} failed"));
        }

        return parts.Count > 0
            ? $"{string.Join(", ", parts)}."
            : "Backup restore complete.";
    }

    private void NotifyHistoryStateChanged()
    {
        OnPropertyChanged(nameof(HasRecentRuns));
        OnPropertyChanged(nameof(HasPersistedHistory));
        ClearHistoryCommand.NotifyCanExecuteChanged();
    }

    private void SyncDerivedReportState()
    {
        var activeRunReport = LatestRunReport ?? LatestReport?.Report;
        HasContent = LatestReport is not null || activeRunReport is not null;

        RecordsTruncated = LatestReport?.RecordsTruncated == true;
        RecordsTruncatedNotice = RecordsTruncated && LatestReport is { } truncated
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"Persisted history truncated raw affected records ({truncated.IncludedRecordCount:N0} of {truncated.TotalRecordCount:N0} shown) to stay under the 10 MiB history cap. Counts, CRCs, and warnings are complete.")
            : null;

        if (activeRunReport is null)
        {
            ReportTitle = "Cleaning Report";
            RunStatus = null;
            IsDryRun = false;
            WasCancelled = false;
            FatalError = null;
            LatestRunSummary = string.Empty;

            PrimaryCleanedKpiLabel = "Cleaned";
            PrimaryCleanedKpiCount = 0;
            CleanedCount = 0;
            WouldCleanCount = 0;
            AlreadyCleanCount = 0;
            TotalItms = 0;
            TotalUdrs = 0;
            TotalDeletedNavmeshes = 0;
            SkippedCount = 0;
            FailedCount = 0;
            SkippedOrFailedCount = 0;
            CancelledCount = 0;
            NotRunCount = 0;
            TotalPluginsCount = 0;
            TotalWarningCount = 0;

            AllPlugins.Clear();
            VisiblePlugins.Clear();
            VisibleRecords.Clear();
            SelectedPluginWarnings.Clear();
            RunWarnings.Clear();
            AllPluginsCount = 0;
            ChangedPluginsCount = 0;
            WarningsPluginsCount = 0;
            FailedAndSkippedPluginsCount = 0;
            AllRecordsCount = 0;
            ItmRecordsCount = 0;
            UdrRecordsCount = 0;
            DeletedNavmeshRecordsCount = 0;
            WarningRecordsCount = 0;
            CanExportRunLootYaml = false;
            SelectedPlugin = null;
            SelectedRecord = null;

            OnPropertyChanged(nameof(CanExportReport));
            OnPropertyChanged(nameof(HasVisiblePlugins));
            OnPropertyChanged(nameof(ShowNoPluginFilterMatchesState));
            OnPropertyChanged(nameof(HasVisibleRecords));
            OnPropertyChanged(nameof(ShowNoRecordFilterMatchesState));
            OnPropertyChanged(nameof(HasSelectedPluginWarnings));
            OnPropertyChanged(nameof(HasRunWarnings));
            OnPropertyChanged(nameof(HasAnySelectedOrRunWarnings));
            OnPropertyChanged(nameof(SelectedOrRunWarningsCount));
            NotifyExportCommandsCanExecuteChanged();
            return;
        }

        IsDryRun = activeRunReport.Mode == CleaningMode.DryRun;
        ReportTitle = IsDryRun ? "Dry Run Report" : "Cleaning Report";
        RunStatus = ReportRunHistoryItemViewModel.ResolveAggregateRunStatus(activeRunReport);
        WasCancelled = activeRunReport.WasCancelled;
        FatalError = string.IsNullOrWhiteSpace(activeRunReport.FatalError) ? null : activeRunReport.FatalError.Trim();
        LatestRunSummary = CleaningRunFormatting.FormatRunOutcomeUiaSummary(
            activeRunReport,
            string.IsNullOrWhiteSpace(ActiveGameDisplayName) ? null : ActiveGameDisplayName);

        PrimaryCleanedKpiLabel = IsDryRun ? "Would Clean" : "Cleaned";
        PrimaryCleanedKpiCount = IsDryRun ? activeRunReport.WouldCleanCount : activeRunReport.CleanedCount;
        CleanedCount = activeRunReport.CleanedCount;
        WouldCleanCount = activeRunReport.WouldCleanCount;
        AlreadyCleanCount = activeRunReport.AlreadyCleanCount;
        TotalItms = activeRunReport.TotalItms;
        TotalUdrs = activeRunReport.TotalUdrs;
        TotalDeletedNavmeshes = activeRunReport.TotalDeletedNavmeshes;
        SkippedCount = activeRunReport.SkippedCount;
        FailedCount = activeRunReport.FailedCount;
        SkippedOrFailedCount = activeRunReport.SkippedCount + activeRunReport.FailedCount;
        CancelledCount = activeRunReport.CancelledCount;
        NotRunCount = activeRunReport.NotRunCount;
        TotalPluginsCount = activeRunReport.Results.Count;
        TotalWarningCount = CleaningRunFormatting.CountTotalWarnings(activeRunReport);

        var appVersion = LatestReport?.AppVersion;
        AllPlugins.Clear();
        for (var i = 0; i < activeRunReport.Results.Count; i++)
        {
            AllPlugins.Add(new ReportPluginItemViewModel(
                executionOrderIndex: i,
                result: activeRunReport.Results[i],
                runMode: activeRunReport.Mode,
                lootYamlFormatter: _lootYamlReportFormatter,
                appVersion: appVersion));
        }

        RunWarnings.Clear();
        foreach (var runWarning in activeRunReport.RunWarnings)
        {
            RunWarnings.Add(new ReportWarningItemViewModel("Run", isRunLevel: true, runWarning));
        }

        OnPropertyChanged(nameof(HasRunWarnings));
        OnPropertyChanged(nameof(HasAnySelectedOrRunWarnings));
        OnPropertyChanged(nameof(SelectedOrRunWarningsCount));

        AllPluginsCount = AllPlugins.Count;
        ChangedPluginsCount = AllPlugins.Count(static p => p.HasChanges);
        WarningsPluginsCount = AllPlugins.Count(static p => p.HasWarnings);
        FailedAndSkippedPluginsCount = AllPlugins.Count(static p => p.IsFailedOrSkipped);
        CanExportRunLootYaml = AllPlugins.Any(static p => p.CanCopyLootYaml);

        RebuildVisiblePlugins();
        SyncSelectedPluginDetails();
        OnPropertyChanged(nameof(CanExportReport));
        NotifyExportCommandsCanExecuteChanged();
    }

    private void RebuildVisiblePlugins()
    {
        var previousSelectedKey = SelectedPlugin?.Plugin;

        VisiblePlugins.Clear();
        foreach (var plugin in AllPlugins)
        {
            if (plugin.MatchesFilter(SelectedPluginFilterKind))
            {
                VisiblePlugins.Add(plugin);
            }
        }

        if (previousSelectedKey is { IsNull: false } key)
        {
            var matching = VisiblePlugins.FirstOrDefault(p => p.Plugin == key);
            SelectedPlugin = matching ?? VisiblePlugins.FirstOrDefault();
        }
        else
        {
            SelectedPlugin = VisiblePlugins.FirstOrDefault();
        }

        OnPropertyChanged(nameof(HasVisiblePlugins));
        OnPropertyChanged(nameof(ShowNoPluginFilterMatchesState));
    }

    private void SyncSelectedPluginDetails()
    {
        SelectedPluginWarnings.Clear();
        if (SelectedPlugin is { } plugin)
        {
            AllRecordsCount = plugin.RecordCount;
            ItmRecordsCount = plugin.ItmRecordCount;
            UdrRecordsCount = plugin.UdrRecordCount;
            DeletedNavmeshRecordsCount = plugin.DeletedNavmeshRecordCount;
            WarningRecordsCount = plugin.WarningRecordCount;

            foreach (var warning in plugin.Warnings)
            {
                SelectedPluginWarnings.Add(warning);
            }
        }
        else
        {
            AllRecordsCount = 0;
            ItmRecordsCount = 0;
            UdrRecordsCount = 0;
            DeletedNavmeshRecordsCount = 0;
            WarningRecordsCount = 0;
        }

        RebuildVisibleRecords();

        OnPropertyChanged(nameof(HasSelectedPluginWarnings));
        OnPropertyChanged(nameof(HasAnySelectedOrRunWarnings));
        OnPropertyChanged(nameof(SelectedOrRunWarningsCount));
        OnPropertyChanged(nameof(CanCopySelectedPluginLootYaml));
        OnPropertyChanged(nameof(SelectedPluginLootYamlTooltip));
        CopyPluginLootMasterlistYamlCommand.NotifyCanExecuteChanged();
        CopyPluginLootUserlistYamlCommand.NotifyCanExecuteChanged();
        ExportPluginCsvCommand.NotifyCanExecuteChanged();
    }

    private void RebuildVisibleRecords()
    {
        var previousSelected = SelectedRecord;
        VisibleRecords.Clear();

        if (SelectedPlugin is { } plugin)
        {
            foreach (var row in plugin.Records)
            {
                if (row.MatchesFilter(SelectedRecordFilterKind) && row.MatchesSearch(RecordsSearchText))
                {
                    VisibleRecords.Add(row);
                }
            }
        }

        SelectedRecord = previousSelected is not null && VisibleRecords.Contains(previousSelected)
            ? previousSelected
            : VisibleRecords.FirstOrDefault();

        OnPropertyChanged(nameof(HasVisibleRecords));
        OnPropertyChanged(nameof(ShowNoRecordFilterMatchesState));
        CopyRecordFormIdCommand.NotifyCanExecuteChanged();
    }

    private void OnSelfPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SearchQuery) && !_suppressSearchSync)
        {
            _suppressSearchSync = true;
            try
            {
                RecordsSearchText = SearchQuery ?? string.Empty;
            }
            finally
            {
                _suppressSearchSync = false;
            }

            RebuildVisibleRecords();
        }
    }

    private void NotifyExportCommandsCanExecuteChanged()
    {
        ExportJsonCommand.NotifyCanExecuteChanged();
        ExportPlainTextCommand.NotifyCanExecuteChanged();
        ExportRecordsCsvCommand.NotifyCanExecuteChanged();
        ExportLootYamlCommand.NotifyCanExecuteChanged();
        CopyPlainTextSummaryCommand.NotifyCanExecuteChanged();
        CopyRunLootMasterlistYamlCommand.NotifyCanExecuteChanged();
        CopyRunLootUserlistYamlCommand.NotifyCanExecuteChanged();
        CopyPluginLootMasterlistYamlCommand.NotifyCanExecuteChanged();
        CopyPluginLootUserlistYamlCommand.NotifyCanExecuteChanged();
        ExportPluginCsvCommand.NotifyCanExecuteChanged();
    }

    private PlainTextReportOptions BuildPlainTextOptions(PlainTextReportMode mode) => new()
    {
        Mode = mode,
        AppVersion = LatestReport?.AppVersion,
        EnvironmentBadge = LatestReport?.EnvironmentBadge,
        OutputArchivePath = LatestReport?.OutputArchivePath ?? ActionAvailability?.ResolvedOutputArchivePath
    };

    private static string BuildSuggestedRunExportFileName(
        CleaningRunReport report,
        string prefix,
        string extension)
    {
        var timestamp = report.CompletedAtUtc
            .ToUniversalTime()
            .ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        return $"{prefix}_{report.TargetGame}_{timestamp}{extension}";
    }

    private static string SanitizeFileNameSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "Plugin";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value.Trim())
        {
            sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        }

        return sb.Length > 0 ? sb.ToString() : "Plugin";
    }

    private async Task<bool> SaveBytesWithFeedbackAsync(
        ReportSaveFileRequest request,
        byte[] payload,
        string formatDisplayName,
        CancellationToken cancellationToken)
    {
        if (InteractionService is null)
        {
            StatusMessage = "File save dialog service is unavailable.";
            return false;
        }

        try
        {
            var destinationPath = await InteractionService.PickSaveFilePathAsync(request, cancellationToken);
            if (string.IsNullOrWhiteSpace(destinationPath))
            {
                return false;
            }

            var directory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllBytesAsync(destinationPath, payload, cancellationToken);

            var fileName = Path.GetFileName(destinationPath);
            var message = $"Exported {formatDisplayName} to {fileName}.";
            StatusMessage = message;
            _uiaAnnouncementService?.AnnouncePolite(message, category: "report-export", bypassThrottle: true);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            var errorMessage = $"Failed to export {formatDisplayName}: {ex.Message}";
            StatusMessage = errorMessage;
            _uiaAnnouncementService?.AnnouncePolite(errorMessage, category: "report-export", bypassThrottle: true);
            return false;
        }
    }

    private async Task<bool> CopyTextWithFeedbackAsync(
        string text,
        string successMessage,
        CancellationToken cancellationToken)
    {
        if (InteractionService is null)
        {
            StatusMessage = "Clipboard service is unavailable.";
            return false;
        }

        try
        {
            var copied = await InteractionService.CopyTextAsync(text, cancellationToken);
            if (copied)
            {
                StatusMessage = successMessage;
                _uiaAnnouncementService?.AnnouncePolite(successMessage, category: "report-export", bypassThrottle: true);
            }
            else
            {
                StatusMessage = "Could not copy to clipboard.";
            }

            return copied;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            var errorMessage = $"Failed to copy to clipboard: {ex.Message}";
            StatusMessage = errorMessage;
            _uiaAnnouncementService?.AnnouncePolite(errorMessage, category: "report-export", bypassThrottle: true);
            return false;
        }
    }
}
