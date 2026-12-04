using System.Collections.ObjectModel;
using System.Globalization;
using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Services;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Categories of Backup mutations raised by <see cref="BackupsViewModel.BackupsChanged"/>.
/// </summary>
public enum BackupsChangeKind
{
    Restored = 0,
    RunDeleted = 1,
    ClearedAll = 2
}

/// <summary>
/// Event arguments emitted when the Backups view restores a Backup, deletes a run, or clears all Backups.
/// </summary>
public sealed class BackupsChangedEventArgs(
    TargetGame targetGame,
    BackupsChangeKind changeKind,
    string? runDirectoryPath = null,
    BackupRestoreResult? restoreResult = null) : EventArgs
{
    public TargetGame TargetGame { get; } = targetGame;
    public BackupsChangeKind ChangeKind { get; } = changeKind;
    public string? RunDirectoryPath { get; } = runDirectoryPath;
    public BackupRestoreResult? RestoreResult { get; } = restoreResult;
}

/// <summary>
/// View host ViewModel for the Backups management and restore view.
/// Displays <c>&lt;BackupRoot&gt;\&lt;TargetGame&gt;\</c>, retention policy summary, total disk usage,
/// Open Backup Folder, confirmation-gated Clear All and per-run Delete, run cards with Undo Whole Run
/// and per-Plugin Restore, live disk CRC-32 state pills, integrity verification, batched restore
/// warnings, non-blocking Master-dependent advisories, and active-run edit locking.
/// </summary>
public sealed partial class BackupsViewModel : PageViewModelBase
{
    private readonly IBackupService? _backupService;
    private readonly IPlatformShellService? _platformShellService;
    private readonly ISettingsService? _settingsService;
    private readonly IUiaAnnouncementService? _uiaAnnouncementService;

    private string? _backupRootOverride;
    private int _loadGeneration;

    public BackupsViewModel()
        : this(
            backupService: null,
            platformShellService: null,
            settingsService: null,
            uiaAnnouncementService: null,
            interactionService: null)
    {
    }

    [ActivatorUtilitiesConstructor]
    public BackupsViewModel(
        IBackupService? backupService = null,
        IPlatformShellService? platformShellService = null,
        ISettingsService? settingsService = null,
        IUiaAnnouncementService? uiaAnnouncementService = null,
        IBackupsInteractionService? interactionService = null)
        : base(
            NavigationSection.Backups,
            title: "Backups",
            emptyStateTitle: "No Backups Yet",
            emptyStateDescription: "Pre-clean Plugin Backups will appear here after an in-place Quick Auto Clean run with Backups enabled.",
            emptyStateActionLabel: "Go to Clean")
    {
        _backupService = backupService;
        _platformShellService = platformShellService;
        _settingsService = settingsService;
        _uiaAnnouncementService = uiaAnnouncementService;
        InteractionService = interactionService;

        Runs = new ObservableCollection<BackupRunItemViewModel>();
        Warnings = new ObservableCollection<BackupWarningItemViewModel>();

        ApplySettings(_settingsService?.Current ?? AppSettings.Default);
    }

    /// <summary>
    /// UI interaction port for restore, delete, and clear-all confirmation dialogs.
    /// Can be supplied via DI or attached by <c>BackupsView</c> once mounted in a visual tree.
    /// </summary>
    public IBackupsInteractionService? InteractionService { get; set; }

    public ObservableCollection<BackupRunItemViewModel> Runs { get; }

    public ObservableCollection<BackupWarningItemViewModel> Warnings { get; }

    public event EventHandler<BackupsChangedEventArgs>? BackupsChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenBackupFolderTooltip))]
    [NotifyCanExecuteChangedFor(nameof(OpenBackupFolderCommand))]
    private string? _backupDirectoryPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RunsAndPluginsSummary))]
    private int _runCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RunsAndPluginsSummary))]
    private int _totalPluginBackupCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormattedTotalDiskUsage))]
    private long _totalDiskUsageBytes;

    [ObservableProperty]
    private bool _isBackupEnabled = true;

    [ObservableProperty]
    private string _retentionPolicySummary = BackupFormatting.FormatRetentionSummary(true, AppSettings.DefaultBackupRetentionCount);

    [ObservableProperty]
    private bool _isBackupRootInsideDataDirectory;

    [ObservableProperty]
    private string? _backupRootInsideDataWarning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    private bool _isOperating;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrorStatus))]
    [NotifyPropertyChangedFor(nameof(HasInfoStatus))]
    private string? _statusMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrorStatus))]
    [NotifyPropertyChangedFor(nameof(HasInfoStatus))]
    private bool _isStatusError;

    public bool HasErrorStatus => !string.IsNullOrWhiteSpace(StatusMessage) && IsStatusError;

    public bool HasInfoStatus => !string.IsNullOrWhiteSpace(StatusMessage) && !IsStatusError;

    public bool IsBusy => IsLoading || IsOperating;

    public string FormattedTotalDiskUsage => BackupFormatting.FormatByteSize(TotalDiskUsageBytes);

    public string RunsAndPluginsSummary
    {
        get
        {
            var runNoun = RunCount == 1 ? "run" : "runs";
            var pluginNoun = TotalPluginBackupCount == 1 ? "Plugin Backup" : "Plugin Backups";
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{RunCount} {runNoun}  •  {TotalPluginBackupCount} {pluginNoun}");
        }
    }

    public bool HasWarnings => Warnings.Count > 0;

    public string? WarningsHeaderSummary => Warnings.Count switch
    {
        0 => null,
        1 => "1 Backup folder has a missing or corrupt manifest.json and was preserved for manual recovery via Open Backup Folder.",
        var n => string.Create(
            CultureInfo.InvariantCulture,
            $"{n} Backup folders have a missing or corrupt manifest.json and were preserved for manual recovery via Open Backup Folder.")
    };

    public bool HasDeletableBackups => Runs.Count > 0 || Warnings.Count > 0;

    public string OpenBackupFolderTooltip => !string.IsNullOrWhiteSpace(BackupDirectoryPath)
        ? $"Open '{BackupDirectoryPath}' in Explorer."
        : "Backup folder path is unavailable.";

    public string ClearAllTooltip
    {
        get
        {
            if (IsRunActive)
            {
                return "Cannot clear Backups while a cleaning run is active.";
            }

            if (IsBusy)
            {
                return "Wait for the current Backup operation to finish.";
            }

            return HasDeletableBackups
                ? "Delete all Backups for the active Target Game."
                : "There are no Backups to clear for the active Target Game.";
        }
    }

    partial void OnRunCountChanged(int value)
    {
        HasContent = value > 0;
    }

    partial void OnIsLoadingChanged(bool value)
    {
        NotifyAllCommandsCanExecuteChanged();
    }

    partial void OnIsOperatingChanged(bool value)
    {
        NotifyAllCommandsCanExecuteChanged();
    }

    /// <summary>
    /// Synchronizes active-run edit locking on this view (alias for <see cref="UpdateRunState"/>).
    /// </summary>
    public void SetRunActive(bool isRunActive) => UpdateRunState(isRunActive);

    public override void UpdateRunState(bool isRunActive)
    {
        base.UpdateRunState(isRunActive);
        NotifyAllCommandsCanExecuteChanged();
    }

    public override void UpdateContext(
        TargetGame? game,
        string? gameDisplayName,
        string? activeDataDirectory)
    {
        base.UpdateContext(game, gameDisplayName, activeDataDirectory);

        if (_backupService is not null && game is { } activeGame)
        {
            var effectiveOverride = ResolveEffectiveBackupRootOverride();
            BackupDirectoryPath = _backupService.ResolveTargetGameBackupDirectory(activeGame, effectiveOverride);
            UpdateBackupRootInsideDataWarning(activeDataDirectory, effectiveOverride);
        }

        NotifyAllCommandsCanExecuteChanged();
    }

    /// <summary>
    /// Refreshes retention policy summary, enabled status, and Backup root safety check from settings.
    /// </summary>
    public void ApplySettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        IsBackupEnabled = settings.BackupEnabled;
        RetentionPolicySummary = BackupFormatting.FormatRetentionSummary(
            settings.BackupEnabled,
            settings.BackupRetentionCount);

        _backupRootOverride = NormalizeOptionalPath(settings.BackupRootOverride);
        if (_backupService is not null && ActiveGame is { } activeGame)
        {
            BackupDirectoryPath = _backupService.ResolveTargetGameBackupDirectory(activeGame, _backupRootOverride);
        }

        UpdateBackupRootInsideDataWarning(ActiveDataDirectory, _backupRootOverride);
    }

    public void RefreshSettingsSnapshot()
    {
        if (_settingsService is not null)
        {
            ApplySettings(_settingsService.Current);
        }
    }

    /// <summary>
    /// Loads all Backup runs, live disk CRC-32 states, total disk usage, and corrupt-manifest
    /// warnings for <paramref name="game"/>.
    /// </summary>
    public async Task LoadBackupsAsync(
        TargetGame game,
        string? activeDataDirectory = null,
        string? backupRootOverride = null,
        CancellationToken cancellationToken = default)
    {
        var loadGeneration = Interlocked.Increment(ref _loadGeneration);

        ActiveGame = game;
        if (activeDataDirectory is not null)
        {
            ActiveDataDirectory = activeDataDirectory;
        }

        var settings = _settingsService?.Current ?? AppSettings.Default;
        ApplySettings(settings);

        if (backupRootOverride is not null)
        {
            _backupRootOverride = NormalizeOptionalPath(backupRootOverride);
            if (_backupService is not null)
            {
                BackupDirectoryPath = _backupService.ResolveTargetGameBackupDirectory(game, _backupRootOverride);
            }

            UpdateBackupRootInsideDataWarning(ActiveDataDirectory, _backupRootOverride);
        }

        var effectiveRootOverride = ResolveEffectiveBackupRootOverride();
        var effectiveDataDir = ActiveDataDirectory;

        if (_backupService is null)
        {
            ClearLoadedRuns();
            return;
        }

        IsLoading = true;
        try
        {
            var listed = await _backupService.ListRunsAsync(
                game,
                effectiveDataDir,
                effectiveRootOverride,
                cancellationToken);

            if (loadGeneration != Volatile.Read(ref _loadGeneration))
            {
                return;
            }

            if (listed is null)
            {
                ClearLoadedRuns();
                return;
            }

            BackupDirectoryPath = listed.TargetGameBackupDirectory;
            TotalDiskUsageBytes = listed.TotalDiskUsageBytes;
            UpdateBackupRootInsideDataWarning(effectiveDataDir, effectiveRootOverride);

            Runs.Clear();
            var pluginTotal = 0;
            foreach (var runInfo in listed.Runs)
            {
                var runVm = new BackupRunItemViewModel(
                    runInfo,
                    effectiveDataDir,
                    UndoRunCommand,
                    DeleteRunCommand,
                    RestorePluginCommand);
                Runs.Add(runVm);
                pluginTotal += runVm.PluginCount;
            }

            Warnings.Clear();
            foreach (var warning in listed.Warnings)
            {
                Warnings.Add(new BackupWarningItemViewModel(warning));
            }

            TotalPluginBackupCount = pluginTotal;
            RunCount = Runs.Count;
            NotifyCollectionDerivedStateChanged();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (loadGeneration == Volatile.Read(ref _loadGeneration))
            {
                SetStatus($"Failed to load Backups: {ex.Message}", isError: true);
                _uiaAnnouncementService?.AnnounceAssertive(StatusMessage!, category: "backups");
            }
        }
        finally
        {
            if (loadGeneration == Volatile.Read(ref _loadGeneration))
            {
                IsLoading = false;
            }
        }
    }

    protected override void Refresh()
    {
        base.Refresh();
        if (_backupService is not null && ActiveGame is { } activeGame && !IsBusy)
        {
            var overrideForRefresh = _settingsService is not null ? null : _backupRootOverride;
            ViewModelTaskHelpers.FireAndForgetSafe(
                () => LoadBackupsAsync(activeGame, ActiveDataDirectory, overrideForRefresh));
        }
    }

    protected override bool CanRefresh() => !IsRunActive && !IsBusy;

    protected override void OnEmptyStateAction()
    {
        RequestNavigation(NavigationSection.Clean);
    }

    [RelayCommand(CanExecute = nameof(CanExecuteOpenBackupFolder))]
    private void OpenBackupFolder()
    {
        if (!CanExecuteOpenBackupFolder() || _platformShellService is null)
        {
            return;
        }

        try
        {
            _platformShellService.OpenFolder(BackupDirectoryPath!);
        }
        catch (Exception ex)
        {
            SetStatus($"Could not open Backup folder: {ex.Message}", isError: true);
            _uiaAnnouncementService?.AnnouncePolite(StatusMessage!, category: "backups", bypassThrottle: true);
        }
    }

    private bool CanExecuteOpenBackupFolder()
        => !string.IsNullOrWhiteSpace(BackupDirectoryPath);

    [RelayCommand(CanExecute = nameof(CanExecuteClearAll))]
    private async Task ClearAllAsync(CancellationToken cancellationToken = default)
    {
        if (!CanExecuteClearAll()
            || _backupService is null
            || InteractionService is null
            || ActiveGame is not { } activeGame)
        {
            return;
        }

        IsOperating = true;
        try
        {
            var gameLabel = string.IsNullOrWhiteSpace(ActiveGameDisplayName)
                ? activeGame.ToString()
                : ActiveGameDisplayName;
            var totalFolderCount = Runs.Count + Warnings.Count;
            var folderNoun = totalFolderCount == 1 ? "Backup folder" : "Backup folders";

            var confirmed = await InteractionService.ConfirmAsync(
                new BackupsConfirmationRequest(
                    Title: "Clear All Backups?",
                    Message: string.Create(
                        CultureInfo.InvariantCulture,
                        $"Permanently delete all {totalFolderCount} {folderNoun} ({FormattedTotalDiskUsage}) for {gameLabel}? This cannot be undone and will remove all pre-clean recovery copies for this Target Game."),
                    ConfirmButtonText: "Clear All",
                    CancelButtonText: "Cancel",
                    IsDestructive: true),
                cancellationToken);

            if (!confirmed)
            {
                return;
            }

            var deleteResult = await _backupService.ClearAllBackupsAsync(
                activeGame,
                ResolveEffectiveBackupRootOverride(),
                cancellationToken);

            await ReloadAfterMutationAsync(activeGame);

            var runNoun = deleteResult.DeletedRunCount == 1 ? "Backup folder" : "Backup folders";
            var summary = string.Create(
                CultureInfo.InvariantCulture,
                $"Cleared {deleteResult.DeletedRunCount} {runNoun} (freed {BackupFormatting.FormatByteSize(deleteResult.BytesFreed)}).");
            SetStatus(summary, isError: false);
            _uiaAnnouncementService?.AnnouncePolite(summary, category: "backups", bypassThrottle: true);
            BackupsChanged?.Invoke(this, new BackupsChangedEventArgs(activeGame, BackupsChangeKind.ClearedAll));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SetStatus($"Failed to clear Backups: {ex.Message}", isError: true);
            _uiaAnnouncementService?.AnnounceAssertive(StatusMessage!, category: "backups");
        }
        finally
        {
            IsOperating = false;
        }
    }

    private bool CanExecuteClearAll()
        => !IsRunActive
            && !IsBusy
            && HasDeletableBackups
            && _backupService is not null
            && ActiveGame is not null;

    [RelayCommand(CanExecute = nameof(CanExecuteDeleteRun))]
    private async Task DeleteRunAsync(BackupRunItemViewModel? run, CancellationToken cancellationToken = default)
    {
        if (!CanExecuteDeleteRun(run)
            || run is null
            || _backupService is null
            || InteractionService is null
            || ActiveGame is not { } activeGame)
        {
            return;
        }

        IsOperating = true;
        try
        {
            var confirmed = await InteractionService.ConfirmAsync(
                new BackupsConfirmationRequest(
                    Title: "Delete Backup Run?",
                    Message: $"Permanently delete Backup run '{run.FolderName}' ({run.PluginCountDisplay}, {run.FormattedTotalSize})? This cannot be undone.",
                    ConfirmButtonText: "Delete Backup",
                    CancelButtonText: "Cancel",
                    IsDestructive: true),
                cancellationToken);

            if (!confirmed)
            {
                return;
            }

            var deleteResult = await _backupService.DeleteRunAsync(
                activeGame,
                run.RunDirectoryPath,
                ResolveEffectiveBackupRootOverride(),
                cancellationToken);

            await ReloadAfterMutationAsync(activeGame);

            var summary = $"Deleted Backup run '{run.FolderName}' (freed {BackupFormatting.FormatByteSize(deleteResult.BytesFreed)}).";
            SetStatus(summary, isError: false);
            _uiaAnnouncementService?.AnnouncePolite(summary, category: "backups", bypassThrottle: true);
            BackupsChanged?.Invoke(
                this,
                new BackupsChangedEventArgs(activeGame, BackupsChangeKind.RunDeleted, run.RunDirectoryPath));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SetStatus($"Failed to delete Backup run '{run.FolderName}': {ex.Message}", isError: true);
            _uiaAnnouncementService?.AnnounceAssertive(StatusMessage!, category: "backups");
        }
        finally
        {
            IsOperating = false;
        }
    }

    private bool CanExecuteDeleteRun(BackupRunItemViewModel? run)
        => !IsRunActive
            && !IsBusy
            && run is not null
            && _backupService is not null
            && ActiveGame is not null;

    [RelayCommand(CanExecute = nameof(CanExecuteUndoRun))]
    private async Task UndoRunAsync(BackupRunItemViewModel? run, CancellationToken cancellationToken = default)
    {
        if (!CanExecuteUndoRun(run)
            || run is null
            || _backupService is null
            || InteractionService is null
            || string.IsNullOrWhiteSpace(ActiveDataDirectory))
        {
            return;
        }

        IsOperating = true;
        try
        {
            var plan = await _backupService.PlanRunRestoreAsync(
                run.RunDirectoryPath,
                ActiveDataDirectory!,
                selectedPlugins: null,
                cancellationToken);

            var dialogRequest = new BackupRestoreDialogRequest(plan, IsSinglePluginRestore: false);
            var dialogResult = await InteractionService.ConfirmBackupRestoreAsync(dialogRequest, cancellationToken);

            if (!plan.CanRestoreAny)
            {
                ReportUnrestorablePlan(plan, singlePluginFileName: null);
                return;
            }

            if (dialogResult is null)
            {
                return;
            }

            var result = await _backupService.RestoreRunAsync(
                run.RunDirectoryPath,
                ActiveDataDirectory!,
                dialogResult.ConfirmationOptions,
                selectedPlugins: null,
                cancellationToken);

            if (ActiveGame is { } activeGame)
            {
                await ReloadAfterMutationAsync(activeGame);
            }

            PublishRestoreResult(result, run.TargetGame, run.RunDirectoryPath);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SetStatus($"Failed to restore Backup run '{run.FolderName}': {ex.Message}", isError: true);
            _uiaAnnouncementService?.AnnounceAssertive(StatusMessage!, category: "backups");
        }
        finally
        {
            IsOperating = false;
        }
    }

    private bool CanExecuteUndoRun(BackupRunItemViewModel? run)
        => !IsRunActive
            && !IsBusy
            && run is not null
            && _backupService is not null
            && !string.IsNullOrWhiteSpace(ActiveDataDirectory);

    [RelayCommand(CanExecute = nameof(CanExecuteRestorePlugin))]
    private async Task RestorePluginAsync(BackupPluginItemViewModel? pluginItem, CancellationToken cancellationToken = default)
    {
        if (!CanExecuteRestorePlugin(pluginItem)
            || pluginItem is null
            || _backupService is null
            || InteractionService is null
            || string.IsNullOrWhiteSpace(ActiveDataDirectory))
        {
            return;
        }

        IsOperating = true;
        try
        {
            var primaryPlan = await _backupService.PlanPluginRestoreAsync(
                pluginItem.RunDirectoryPath,
                pluginItem.Plugin,
                ActiveDataDirectory!,
                cancellationToken);

            BackupRestorePlan? expandedPlan = null;
            IReadOnlyList<PluginKey>? expandedPluginKeys = null;
            if (primaryPlan.CanRestoreAny && primaryPlan.MasterDependentAdvisories.Count > 0)
            {
                expandedPluginKeys = BuildOrderedMasterAndDependents(primaryPlan, pluginItem.Plugin);
                expandedPlan = await _backupService.PlanRunRestoreAsync(
                    pluginItem.RunDirectoryPath,
                    ActiveDataDirectory!,
                    expandedPluginKeys,
                    cancellationToken);
            }

            var dialogRequest = new BackupRestoreDialogRequest(
                PrimaryPlan: primaryPlan,
                IsSinglePluginRestore: true,
                ExpandedDependentsPlan: expandedPlan);

            var dialogResult = await InteractionService.ConfirmBackupRestoreAsync(dialogRequest, cancellationToken);

            if (!primaryPlan.CanRestoreAny)
            {
                ReportUnrestorablePlan(primaryPlan, singlePluginFileName: pluginItem.PluginFileName);
                return;
            }

            if (dialogResult is null)
            {
                return;
            }

            BackupRestoreResult result;
            if (dialogResult.IncludeMasterDependents)
            {
                if (expandedPlan is not null && !expandedPlan.CanRestoreAny)
                {
                    ReportUnrestorablePlan(expandedPlan, singlePluginFileName: null);
                    return;
                }

                var selectedPlugins = dialogResult.SelectedPlugins is { Count: > 0 }
                    ? dialogResult.SelectedPlugins
                    : expandedPluginKeys ?? [pluginItem.Plugin];

                result = await _backupService.RestoreRunAsync(
                    pluginItem.RunDirectoryPath,
                    ActiveDataDirectory!,
                    dialogResult.ConfirmationOptions,
                    selectedPlugins,
                    cancellationToken);
            }
            else
            {
                result = await _backupService.RestorePluginAsync(
                    pluginItem.RunDirectoryPath,
                    pluginItem.Plugin,
                    ActiveDataDirectory!,
                    dialogResult.ConfirmationOptions,
                    cancellationToken);
            }

            var targetGame = ActiveGame ?? primaryPlan.Manifest.TargetGame;
            if (ActiveGame is { } activeGame)
            {
                await ReloadAfterMutationAsync(activeGame);
            }

            PublishRestoreResult(result, targetGame, pluginItem.RunDirectoryPath);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SetStatus($"Failed to restore '{pluginItem.PluginFileName}': {ex.Message}", isError: true);
            _uiaAnnouncementService?.AnnounceAssertive(StatusMessage!, category: "backups");
        }
        finally
        {
            IsOperating = false;
        }
    }

    private bool CanExecuteRestorePlugin(BackupPluginItemViewModel? pluginItem)
        => !IsRunActive
            && !IsBusy
            && pluginItem is not null
            && _backupService is not null
            && !string.IsNullOrWhiteSpace(ActiveDataDirectory);

    [RelayCommand]
    private void DismissStatusMessage()
    {
        StatusMessage = null;
        IsStatusError = false;
    }

    private async Task ReloadAfterMutationAsync(TargetGame game)
    {
        try
        {
            await LoadBackupsAsync(game, ActiveDataDirectory, _backupRootOverride, CancellationToken.None);
        }
        catch
        {
            // Preserve the primary operation's outcome message if refresh fails transiently.
        }
    }

    private void ReportUnrestorablePlan(BackupRestorePlan plan, string? singlePluginFileName)
    {
        if (plan.HasIntegrityFailures)
        {
            var detail = plan.Warnings.FirstOrDefault(static w => w.Kind == BackupRestoreWarningKind.BackupIntegrityFailed)?.Message
                ?? plan.Items.SelectMany(static i => i.Warnings)
                    .FirstOrDefault(static w => w.Kind == BackupRestoreWarningKind.BackupIntegrityFailed)?.Message;

            var message = !string.IsNullOrWhiteSpace(detail)
                ? $"Restore refused: {detail}"
                : singlePluginFileName is not null
                    ? $"Restore refused: Backup pre-clean CRC-32 integrity check failed for '{singlePluginFileName}'."
                    : "Restore refused: Backup pre-clean CRC-32 integrity verification failed for all Plugins in this run.";

            SetStatus(message, isError: true);
            _uiaAnnouncementService?.AnnounceAssertive(message, category: "backups");
            return;
        }

        var accessError = plan.Items.FirstOrDefault(static i => i.HasTargetAccessError)?.TargetAccessError;
        if (!string.IsNullOrWhiteSpace(accessError))
        {
            SetStatus($"Restore blocked: {accessError}", isError: true);
            _uiaAnnouncementService?.AnnounceAssertive(StatusMessage!, category: "backups");
            return;
        }

        var noOpMessage = singlePluginFileName is not null
            ? $"'{singlePluginFileName}' already matches the pre-clean original CRC-32 — no restore needed."
            : "All backed-up Plugins in this selection already match the pre-clean original CRC-32 — no restore needed.";
        SetStatus(noOpMessage, isError: false);
        _uiaAnnouncementService?.AnnouncePolite(noOpMessage, category: "backups", bypassThrottle: true);
    }

    private void PublishRestoreResult(
        BackupRestoreResult result,
        TargetGame targetGame,
        string runDirectoryPath)
    {
        var summary = FormatRestoreOutcomeSummary(result);
        var hasErrors = !result.Succeeded;
        SetStatus(summary, isError: hasErrors);

        if (hasErrors)
        {
            _uiaAnnouncementService?.AnnounceAssertive(summary, category: "backups");
        }
        else
        {
            _uiaAnnouncementService?.AnnouncePolite(summary, category: "backups", bypassThrottle: true);
        }

        BackupsChanged?.Invoke(
            this,
            new BackupsChangedEventArgs(targetGame, BackupsChangeKind.Restored, runDirectoryPath, result));
    }

    private static IReadOnlyList<PluginKey> BuildOrderedMasterAndDependents(
        BackupRestorePlan primaryPlan,
        PluginKey primaryPlugin)
    {
        var selected = new HashSet<PluginKey> { primaryPlugin };
        foreach (var advisory in primaryPlan.MasterDependentAdvisories)
        {
            foreach (var dep in advisory.DependentPlugins)
            {
                selected.Add(dep);
            }
        }

        var ordered = new List<PluginKey>(selected.Count);
        foreach (var entry in primaryPlan.Manifest.Plugins)
        {
            if (selected.Remove(entry.Plugin))
            {
                ordered.Add(entry.Plugin);
            }
        }

        foreach (var remaining in selected)
        {
            ordered.Add(remaining);
        }

        return ordered;
    }

    private static string FormatRestoreOutcomeSummary(BackupRestoreResult result)
    {
        var parts = new List<string>(4);
        if (result.RestoredCount > 0)
        {
            var noun = result.RestoredCount == 1 ? "Plugin" : "Plugins";
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"Restored {result.RestoredCount} {noun}"));
        }

        if (result.AlreadyMatchesPreCleanCount > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{result.AlreadyMatchesPreCleanCount} already matched pre-clean"));
        }

        if (result.IntegrityFailureCount > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{result.IntegrityFailureCount} failed integrity check"));
        }

        if (result.FailedCount > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{result.FailedCount} failed"));
        }

        if (result.ConfirmationRequiredCount > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{result.ConfirmationRequiredCount} required confirmation"));
        }

        return parts.Count == 0
            ? "Backup restore finished with no changes."
            : $"{string.Join("; ", parts)}.";
    }

    private string? ResolveEffectiveBackupRootOverride()
        => _backupRootOverride;

    private static string? NormalizeOptionalPath(string? path)
        => string.IsNullOrWhiteSpace(path) ? null : path.Trim();

    private void UpdateBackupRootInsideDataWarning(string? dataDirectory, string? backupRootOverride)
    {
        if (_backupService is null || string.IsNullOrWhiteSpace(dataDirectory))
        {
            IsBackupRootInsideDataDirectory = false;
            BackupRootInsideDataWarning = null;
            return;
        }

        try
        {
            var isInside = _backupService.IsBackupRootInsideDataDirectory(dataDirectory, backupRootOverride);
            IsBackupRootInsideDataDirectory = isInside;
            BackupRootInsideDataWarning = isInside
                ? "Backup root is configured inside the active Data/ folder. Store Backups outside Data/ to avoid polluting MO2 Overwrite or Vortex deployments."
                : null;
        }
        catch
        {
            IsBackupRootInsideDataDirectory = false;
            BackupRootInsideDataWarning = null;
        }
    }

    private void ClearLoadedRuns()
    {
        Runs.Clear();
        Warnings.Clear();
        TotalPluginBackupCount = 0;
        TotalDiskUsageBytes = 0;
        RunCount = 0;
        NotifyCollectionDerivedStateChanged();
    }

    private void SetStatus(string? message, bool isError)
    {
        StatusMessage = message;
        IsStatusError = isError;
    }

    private void NotifyCollectionDerivedStateChanged()
    {
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(WarningsHeaderSummary));
        OnPropertyChanged(nameof(HasDeletableBackups));
        NotifyAllCommandsCanExecuteChanged();
    }

    private void NotifyAllCommandsCanExecuteChanged()
    {
        OnPropertyChanged(nameof(ClearAllTooltip));
        OnPropertyChanged(nameof(OpenBackupFolderTooltip));
        RefreshCommand.NotifyCanExecuteChanged();
        OpenBackupFolderCommand.NotifyCanExecuteChanged();
        ClearAllCommand.NotifyCanExecuteChanged();
        DeleteRunCommand.NotifyCanExecuteChanged();
        UndoRunCommand.NotifyCanExecuteChanged();
        RestorePluginCommand.NotifyCanExecuteChanged();
    }
}
