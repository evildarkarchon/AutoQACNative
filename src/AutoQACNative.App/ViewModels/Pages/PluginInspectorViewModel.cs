using System.ComponentModel;
using AutoQACNative.App.Controls;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Event arguments raised when the user requests a Skip List override so the View can present
/// a confirmation dialog explaining why the Skip List rule exists before persisting an exact allow rule.
/// </summary>
public sealed class SkipListOverrideConfirmationRequestedEventArgs : EventArgs
{
    public SkipListOverrideConfirmationRequestedEventArgs(
        CleanQueuePluginRowViewModel row,
        TargetGame targetGame,
        SkipListDecision currentDecision,
        string ruleSummary,
        string ruleRationale)
    {
        Row = row ?? throw new ArgumentNullException(nameof(row));
        TargetGame = targetGame;
        CurrentDecision = currentDecision;
        RuleSummary = ruleSummary ?? string.Empty;
        RuleRationale = ruleRationale ?? string.Empty;
    }

    public CleanQueuePluginRowViewModel Row { get; }

    public TargetGame TargetGame { get; }

    public PluginKey Plugin => Row.Plugin;

    public SkipListDecision CurrentDecision { get; }

    public string RuleSummary { get; }

    public string RuleRationale { get; }

    public string ConfirmationTitle => $"Override Skip List for {Plugin.FileName}?";

    public string ConfirmationMessage =>
        $"{Plugin.FileName} is currently excluded by {RuleSummary}.\n\n"
        + $"Reason: {RuleRationale}\n\n"
        + "Confirming writes a per-Target Game exact allow override to skiplist.json so this Plugin can be queued and cleaned. "
        + "You can restore the default protection with one click at any time.";
}

/// <summary>
/// ViewModel for the collapsible right Plugin Inspector pane bound to <see cref="CleanViewModel.SelectedPlugin"/>.
/// Surfaces Plugin metadata, Master dependency diagnostics, subdued LOOT advisory details,
/// 4-level Skip List protection rationale, confirmation-gated override requests, and one-click restore default.
/// </summary>
public sealed partial class PluginInspectorViewModel : ObservableObject
{
    private readonly Action<CleanQueuePluginRowViewModel> _requestOverrideCallback;
    private readonly Func<CleanQueuePluginRowViewModel, Task> _restoreDefaultCallback;

    private CleanQueuePluginRowViewModel? _selectedPlugin;
    private bool _isRunActive;
    private bool _isSkipListCorrupt;

    public PluginInspectorViewModel(
        Action<CleanQueuePluginRowViewModel> requestOverrideCallback,
        Func<CleanQueuePluginRowViewModel, Task> restoreDefaultCallback)
    {
        _requestOverrideCallback = requestOverrideCallback ?? throw new ArgumentNullException(nameof(requestOverrideCallback));
        _restoreDefaultCallback = restoreDefaultCallback ?? throw new ArgumentNullException(nameof(restoreDefaultCallback));
    }

    public CleanQueuePluginRowViewModel? SelectedPlugin => _selectedPlugin;

    public bool HasSelection => _selectedPlugin is not null;

    public bool ShowEmptyInspectorState => _selectedPlugin is null;

    public bool IsRunActive => _isRunActive;

    public bool IsSkipListCorrupt => _isSkipListCorrupt;

    public string PluginFileName => _selectedPlugin?.FileName ?? string.Empty;

    public string PluginFilePath => _selectedPlugin?.FilePath ?? string.Empty;

    public string PluginTypeLabel => _selectedPlugin?.PluginTypeLabel ?? string.Empty;

    public string LoadOrderStatusLabel => _selectedPlugin?.LoadOrderStatusLabel ?? string.Empty;

    public string LoadOrderIndexDisplay => _selectedPlugin?.LoadOrderIndexDisplay ?? string.Empty;

    public bool IsActiveInLoadOrder => _selectedPlugin?.IsActiveInLoadOrder == true;

    public IReadOnlyList<PluginMasterEntryViewModel> Masters =>
        _selectedPlugin?.Masters ?? Array.Empty<PluginMasterEntryViewModel>();

    public bool HasMasters => Masters.Count > 0;

    public bool HasNoMasters => HasSelection && Masters.Count == 0;

    public bool HasMasterIssues => _selectedPlugin?.HasDependencyIssues == true;

    public string? MasterIssueSummary => _selectedPlugin?.DependencyFailureReason;

    public LootCleaningStatus? LootStatus => _selectedPlugin?.LootStatus;

    public LootUnknownReason? LootUnknownReason => _selectedPlugin?.LootUnknownReason;

    public string LootStatusHeadline
    {
        get
        {
            if (_selectedPlugin is null)
            {
                return string.Empty;
            }

            return _selectedPlugin.LootStatus switch
            {
                LootCleaningStatus.KnownDirty => "LOOT: Dirty",
                LootCleaningStatus.KnownClean => "LOOT: Clean",
                LootCleaningStatus.Unknown => _selectedPlugin.LootUnknownReason switch
                {
                    Core.Domain.LootUnknownReason.UnrecognizedCrc =>
                        "Unknown (unrecognized CRC — LOOT lists other versions)",
                    Core.Domain.LootUnknownReason.MetadataUnavailable =>
                        "Unknown (LOOT metadata unavailable)",
                    _ => "Unknown (not in LOOT)"
                },
                _ => "Unknown (not in LOOT)"
            };
        }
    }

    public bool ShowLootDirtyCounts => _selectedPlugin?.LootStatus == LootCleaningStatus.KnownDirty
        && _selectedPlugin.LootEvaluation?.MatchedDirtyEntry is not null;

    public uint LootItmCount => _selectedPlugin?.LootItmCount ?? 0;

    public uint LootUdrCount => _selectedPlugin?.LootUdrCount ?? 0;

    public uint LootNavCount => _selectedPlugin?.LootNavCount ?? 0;

    public string LootCountsSummary => ShowLootDirtyCounts
        ? $"ITM: {LootItmCount}  ·  UDR: {LootUdrCount}  ·  Deleted NAVM: {LootNavCount}"
        : string.Empty;

    public bool IsNavOnly => _selectedPlugin?.IsNavOnly == true;

    public bool HasDeletedNavmeshWarning => _selectedPlugin?.HasDeletedNavmeshWarning == true;

    public string? LootAdvisoryNote => _selectedPlugin?.LootAdvisoryNote;

    public bool HasLootAdvisoryNote => !string.IsNullOrWhiteSpace(LootAdvisoryNote);

    public string? LootUtil => _selectedPlugin?.LootUtil;

    public bool HasLootUtil => !string.IsNullOrWhiteSpace(LootUtil);

    public string? LootDetail => _selectedPlugin?.LootDetail;

    public bool HasLootDetail => !string.IsNullOrWhiteSpace(LootDetail);

    public string? Crc32Hex => _selectedPlugin?.Crc32Hex;

    public bool HasCrc32 => !string.IsNullOrWhiteSpace(Crc32Hex);

    public SkipListDecision ProtectionDecision => _selectedPlugin?.ProtectionDecision ?? SkipListDecision.Cleanable;

    public bool ShowCleanableProtectionLabel => HasSelection && ProtectionDecision == SkipListDecision.Cleanable;

    public string ProtectionStatusLabel => _selectedPlugin?.ProtectionLabel ?? string.Empty;

    public string ProtectionPrecedenceNote
    {
        get
        {
            if (_selectedPlugin is null)
            {
                return string.Empty;
            }

            const string precedenceChain = "Precedence: Hard-Blocked Master > user allow > user skip > bundled skip.";
            var levelNote = _selectedPlugin.ProtectionDecision switch
            {
                SkipListDecision.HardBlockedMaster =>
                    $"Level 1 (Hard-Blocked Master): {_selectedPlugin.ProtectionRationale}",
                SkipListDecision.AllowedByUserOverride =>
                    $"Level 2 (User allow override): {_selectedPlugin.ProtectionRationale}",
                SkipListDecision.SkippedByUserRule =>
                    $"Level 3 (User skip rule): {_selectedPlugin.ProtectionRationale}",
                SkipListDecision.SkippedByBundledRule =>
                    $"Level 4 (Bundled skip rule): {_selectedPlugin.ProtectionRationale}",
                _ => _selectedPlugin.ProtectionRationale
            };

            return $"{levelNote} {precedenceChain}";
        }
    }

    public bool IsHardBlocked => _selectedPlugin?.IsHardBlocked == true;

    public bool IsOverrideActive => _selectedPlugin?.IsOverrideActive == true;

    /// <summary>
    /// True only for bundled or user Skip List rows (never for Hard-Blocked Masters, active overrides,
    /// active runs, or corrupt skiplist.json).
    /// </summary>
    public bool CanRequestSkipListOverride =>
        _selectedPlugin is { IsHardBlocked: false, IsSkipListBlocked: true }
        && !_isRunActive
        && !_isSkipListCorrupt;

    public bool CanRestoreDefaultProtection =>
        _selectedPlugin is { IsOverrideActive: true }
        && !_isRunActive
        && !_isSkipListCorrupt;

    public CleaningLiveState LiveState => _selectedPlugin?.LiveState ?? CleaningLiveState.None;

    public CleaningStatus? RunStatus => _selectedPlugin?.RunStatus;

    public int WarningCount => _selectedPlugin?.WarningCount ?? 0;

    public string? RunOutcomeDetail => _selectedPlugin?.RunOutcomeDetail;

    public bool HasRunOutcome => _selectedPlugin?.HasRunOutcome == true;

    public void BindPlugin(CleanQueuePluginRowViewModel? plugin)
    {
        if (ReferenceEquals(_selectedPlugin, plugin))
        {
            NotifyAllDerivedProperties();
            return;
        }

        if (_selectedPlugin is not null)
        {
            _selectedPlugin.PropertyChanged -= OnSelectedPluginPropertyChanged;
        }

        _selectedPlugin = plugin;

        if (_selectedPlugin is not null)
        {
            _selectedPlugin.PropertyChanged += OnSelectedPluginPropertyChanged;
        }

        NotifyAllDerivedProperties();
    }

    public void UpdateExecutionGuards(bool isRunActive, bool isSkipListCorrupt)
    {
        var changed = _isRunActive != isRunActive || _isSkipListCorrupt != isSkipListCorrupt;
        _isRunActive = isRunActive;
        _isSkipListCorrupt = isSkipListCorrupt;

        if (changed)
        {
            OnPropertyChanged(nameof(IsRunActive));
            OnPropertyChanged(nameof(IsSkipListCorrupt));
            OnPropertyChanged(nameof(CanRequestSkipListOverride));
            OnPropertyChanged(nameof(CanRestoreDefaultProtection));
            OnPropertyChanged(nameof(ProtectionPrecedenceNote));
        }

        RequestOverrideCommand.NotifyCanExecuteChanged();
        RestoreDefaultProtectionCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanExecuteRequestOverride))]
    private void RequestOverride()
    {
        if (_selectedPlugin is not null && CanRequestSkipListOverride)
        {
            _requestOverrideCallback(_selectedPlugin);
        }
    }

    private bool CanExecuteRequestOverride() => CanRequestSkipListOverride;

    [RelayCommand(CanExecute = nameof(CanExecuteRestoreDefaultProtection))]
    private async Task RestoreDefaultProtectionAsync()
    {
        if (_selectedPlugin is not null && CanRestoreDefaultProtection)
        {
            await _restoreDefaultCallback(_selectedPlugin);
        }
    }

    private bool CanExecuteRestoreDefaultProtection() => CanRestoreDefaultProtection;

    private void OnSelectedPluginPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        NotifyAllDerivedProperties();
    }

    private void NotifyAllDerivedProperties()
    {
        OnPropertyChanged(string.Empty);
        RequestOverrideCommand.NotifyCanExecuteChanged();
        RestoreDefaultProtectionCommand.NotifyCanExecuteChanged();
    }
}
