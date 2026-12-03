using AutoQACNative.App.Controls;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Represents a single Master dependency displayed in the Plugin Inspector for a Plugin row.
/// </summary>
public sealed record PluginMasterEntryViewModel(
    PluginKey Master,
    bool IsDirect,
    bool IsMissing,
    bool IsUnreadable,
    bool IsInCycle,
    string? DiagnosticMessage = null)
{
    public string FileName => Master.FileName;

    public bool HasIssue => IsMissing || IsUnreadable || IsInCycle;

    public string ScopeLabel => IsDirect ? "Direct" : "Transitive";

    public string StatusLabel => IsInCycle
        ? "Circular Dependency"
        : IsMissing
            ? "Missing"
            : IsUnreadable
                ? "Unreadable"
                : "Present";
}

/// <summary>
/// Row ViewModel representing a discovered Plugin in the Cleaning Queue DataGrid.
/// Tracks Load Order metadata, transitive Master diagnostics, advisory LOOT Cleaning Status,
/// 4-level Skip List / Hard-Blocked Master protection, guarded queue checkbox state,
/// and live/final Quick Auto Clean execution status.
/// </summary>
public sealed partial class CleanQueuePluginRowViewModel : ObservableObject
{
    private readonly Action<CleanQueuePluginRowViewModel>? _onQueueSelectionChanged;
    private bool _isQueued;
    private bool _suppressQueueNotification;

    public CleanQueuePluginRowViewModel(
        PluginKey plugin,
        string filePath,
        int loadOrderIndex,
        PluginActivationState? activationState,
        PluginHeaderInfo? header,
        IReadOnlyList<PluginMasterEntryViewModel> masters,
        IReadOnlyList<MissingMasterDiagnostic> missingMasters,
        IReadOnlyList<UnreadableMasterDiagnostic> unreadableMasters,
        IReadOnlyList<DependencyCycleDiagnostic> dependencyCycles,
        string? dependencyFailureReason,
        bool isUnreadableHeader = false,
        string? unreadableHeaderError = null,
        Action<CleanQueuePluginRowViewModel>? onQueueSelectionChanged = null)
    {
        if (plugin.IsNull)
        {
            throw new ArgumentException("PluginKey must not be null.", nameof(plugin));
        }

        Plugin = plugin;
        FileName = plugin.FileName;
        FilePath = filePath ?? string.Empty;
        LoadOrderIndex = loadOrderIndex;
        ActivationState = activationState;
        Header = header;
        Masters = masters ?? Array.Empty<PluginMasterEntryViewModel>();
        MissingMasters = missingMasters ?? Array.Empty<MissingMasterDiagnostic>();
        UnreadableMasters = unreadableMasters ?? Array.Empty<UnreadableMasterDiagnostic>();
        DependencyCycles = dependencyCycles ?? Array.Empty<DependencyCycleDiagnostic>();
        DependencyFailureReason = dependencyFailureReason;
        IsUnreadableHeader = isUnreadableHeader;
        UnreadableHeaderError = unreadableHeaderError;
        _onQueueSelectionChanged = onQueueSelectionChanged;
    }

    public PluginKey Plugin { get; }

    public string FileName { get; }

    public string FilePath { get; }

    public PluginType PluginType => Plugin.Type;

    public int LoadOrderIndex { get; }

    public string LoadOrderIndexDisplay => LoadOrderIndex >= 0 ? $"#{LoadOrderIndex + 1}" : "—";

    public PluginActivationState? ActivationState { get; }

    public PluginHeaderInfo? Header { get; }

    public bool IsActiveInLoadOrder => ActivationState is PluginActivationState.ImplicitOfficial
        or PluginActivationState.ImplicitCreationClub
        or PluginActivationState.Active;

    public bool IsUnreadableHeader { get; }

    public string? UnreadableHeaderError { get; }

    public string PluginTypeLabel
    {
        get
        {
            var baseLabel = Plugin.Type switch
            {
                PluginType.Master => "Master (.esm)",
                PluginType.Light => "Light Master (.esl)",
                PluginType.Plugin => "Plugin (.esp)",
                _ => "Plugin"
            };

            if (Header is null)
            {
                return baseLabel;
            }

            if (Plugin.Type == PluginType.Plugin && Header.HasEsmFlag && Header.HasEslFlag)
            {
                return "Plugin (.esp · ESM + ESL flags)";
            }

            if (Plugin.Type == PluginType.Plugin && Header.HasEsmFlag)
            {
                return "Plugin (.esp · ESM flag)";
            }

            if (Plugin.Type == PluginType.Plugin && Header.HasEslFlag)
            {
                return "Plugin (.esp · ESL flag)";
            }

            if (Plugin.Type == PluginType.Master && Header.HasEslFlag)
            {
                return "Master (.esm · ESL flag)";
            }

            return baseLabel;
        }
    }

    public string LoadOrderStatusLabel => IsUnreadableHeader
        ? "Unreadable Header"
        : ActivationState switch
        {
            PluginActivationState.ImplicitOfficial => "Official Master (Implicit)",
            PluginActivationState.ImplicitCreationClub => "Creation Club (Implicit)",
            PluginActivationState.Active => "Active in Load Order",
            PluginActivationState.Inactive => "Inactive in Load Order",
            PluginActivationState.Unlisted => "Unlisted (Data/ only)",
            _ => "Discovered"
        };

    public IReadOnlyList<PluginMasterEntryViewModel> Masters { get; }

    public IReadOnlyList<MissingMasterDiagnostic> MissingMasters { get; }

    public IReadOnlyList<UnreadableMasterDiagnostic> UnreadableMasters { get; }

    public IReadOnlyList<DependencyCycleDiagnostic> DependencyCycles { get; }

    public bool HasMissingMasters => MissingMasters.Count > 0;

    public bool HasUnreadableMasters => UnreadableMasters.Count > 0;

    public bool HasDependencyCycles => DependencyCycles.Count > 0;

    public bool HasDependencyIssues => IsUnreadableHeader
        || HasMissingMasters
        || HasUnreadableMasters
        || HasDependencyCycles;

    public string? DependencyFailureReason { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LootStatusLabel))]
    [NotifyPropertyChangedFor(nameof(RowAutomationName))]
    private LootCleaningStatus _lootStatus = LootCleaningStatus.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LootStatusLabel))]
    private LootUnknownReason? _lootUnknownReason;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LootItmCount))]
    [NotifyPropertyChangedFor(nameof(LootUdrCount))]
    [NotifyPropertyChangedFor(nameof(LootNavCount))]
    [NotifyPropertyChangedFor(nameof(IsNavOnly))]
    [NotifyPropertyChangedFor(nameof(HasDeletedNavmeshes))]
    [NotifyPropertyChangedFor(nameof(HasDeletedNavmeshWarning))]
    [NotifyPropertyChangedFor(nameof(LootUtil))]
    [NotifyPropertyChangedFor(nameof(LootDetail))]
    [NotifyPropertyChangedFor(nameof(Crc32Hex))]
    [NotifyPropertyChangedFor(nameof(LootStatusLabel))]
    [NotifyPropertyChangedFor(nameof(LootAdvisoryNote))]
    [NotifyPropertyChangedFor(nameof(HasLootAdvisoryNote))]
    [NotifyPropertyChangedFor(nameof(RowAutomationName))]
    private PluginLootEvaluation? _lootEvaluation;

    public uint? LootItmCount => LootEvaluation?.MatchedDirtyEntry?.ItmCount;

    public uint? LootUdrCount => LootEvaluation?.MatchedDirtyEntry?.UdrCount;

    public uint? LootNavCount => LootEvaluation?.MatchedDirtyEntry?.NavCount;

    public bool IsNavOnly => LootEvaluation?.IsNavOnly == true;

    public bool HasDeletedNavmeshes => LootEvaluation?.HasDeletedNavmeshes == true;

    /// <summary>
    /// True when LOOT reports deleted navmeshes alongside cleanable ITM or UDR records
    /// (nav-only entries are surfaced via <see cref="IsNavOnly"/> instead).
    /// </summary>
    public bool HasDeletedNavmeshWarning => LootEvaluation?.HasDeletedNavmeshes == true && !IsNavOnly;

    public string? LootUtil => LootEvaluation?.MatchedDirtyEntry?.Utility
        ?? LootEvaluation?.MatchedCleanEntry?.Utility;

    public string? LootDetail => LootEvaluation?.MatchedDirtyEntry?.Detail;

    public string? Crc32Hex => LootEvaluation?.ComputedCrc32 is { } computed
        ? $"0x{computed:X8}"
        : LootEvaluation?.MatchedDirtyEntry?.FormattedCrc32
            ?? LootEvaluation?.MatchedCleanEntry?.FormattedCrc32;

    public string LootStatusLabel => LootEvaluation is not null
        ? LootEvaluation.StatusDisplayText
        : LootStatus switch
        {
            LootCleaningStatus.KnownDirty => "Known Dirty",
            LootCleaningStatus.KnownClean => "Known Clean",
            LootCleaningStatus.Unknown => LootUnknownReason switch
            {
                Core.Domain.LootUnknownReason.UnrecognizedCrc => "Unknown (unrecognized CRC — LOOT lists other versions)",
                Core.Domain.LootUnknownReason.MetadataUnavailable => "Unknown (LOOT metadata unavailable)",
                _ => "Unknown (not in LOOT)"
            },
            _ => "Unknown"
        };

    public string? LootAdvisoryNote
    {
        get
        {
            var notes = new List<string>(2);

            if (IsNavOnly)
            {
                notes.Add(SelectLootDirtyResult.NavOnlyExclusionMessage);
            }
            else if (HasDeletedNavmeshWarning && LootNavCount is { } navCount)
            {
                var noun = navCount == 1 ? "deleted navmesh" : "deleted navmeshes";
                notes.Add($"LOOT reports {navCount} {noun} (reported as warnings; never modified automatically).");
            }

            if (LootEvaluation?.RequiresManualFix == true)
            {
                notes.Add("LOOT notes manual fixing is required for this Plugin.");
            }

            return notes.Count switch
            {
                0 => null,
                1 => notes[0],
                _ => string.Join(" ", notes)
            };
        }
    }

    public bool HasLootAdvisoryNote => !string.IsNullOrWhiteSpace(LootAdvisoryNote);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProtectionLabel))]
    [NotifyPropertyChangedFor(nameof(ProtectionRationale))]
    [NotifyPropertyChangedFor(nameof(RowAutomationName))]
    private SkipListEvaluation? _skipListEvaluation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHardBlocked))]
    [NotifyPropertyChangedFor(nameof(IsSkipListBlocked))]
    [NotifyPropertyChangedFor(nameof(IsOverrideActive))]
    [NotifyPropertyChangedFor(nameof(CanToggleQueue))]
    [NotifyPropertyChangedFor(nameof(CanQuickRun))]
    [NotifyPropertyChangedFor(nameof(CanRequestSkipListOverride))]
    [NotifyPropertyChangedFor(nameof(IsSubduedRow))]
    [NotifyPropertyChangedFor(nameof(ProtectionLabel))]
    [NotifyPropertyChangedFor(nameof(ProtectionRationale))]
    [NotifyPropertyChangedFor(nameof(RowAutomationName))]
    private SkipListDecision _protectionDecision = SkipListDecision.Cleanable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleQueue))]
    [NotifyPropertyChangedFor(nameof(CanQuickRun))]
    [NotifyPropertyChangedFor(nameof(CanRequestSkipListOverride))]
    private bool _isRunActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanQuickRun))]
    [NotifyPropertyChangedFor(nameof(CanRequestSkipListOverride))]
    private bool _isSkipListCorrupt;

    public bool IsHardBlocked => ProtectionDecision == SkipListDecision.HardBlockedMaster;

    public bool IsSkipListBlocked => ProtectionDecision is SkipListDecision.SkippedByBundledRule
        or SkipListDecision.SkippedByUserRule;

    public bool IsOverrideActive => ProtectionDecision == SkipListDecision.AllowedByUserOverride;

    public bool CanToggleQueue => !IsHardBlocked && !IsSkipListBlocked && !IsRunActive;

    public bool CanQuickRun => !IsHardBlocked && !IsSkipListBlocked && !IsRunActive && !IsSkipListCorrupt;

    public bool CanRequestSkipListOverride => !IsHardBlocked && IsSkipListBlocked && !IsRunActive && !IsSkipListCorrupt;

    /// <summary>
    /// True for non-overridden Skip List rows so the view can style them with an accessible
    /// secondary text brush (never low Opacity).
    /// </summary>
    public bool IsSubduedRow => IsSkipListBlocked;

    public string ProtectionLabel => ProtectionDecision switch
    {
        SkipListDecision.HardBlockedMaster => "Hard-Blocked",
        SkipListDecision.SkippedByBundledRule => "Skip List (Bundled)",
        SkipListDecision.SkippedByUserRule => "Skip List (User)",
        SkipListDecision.AllowedByUserOverride => "Override Active",
        _ => "Cleanable"
    };

    public string ProtectionRationale => ProtectionDecision switch
    {
        SkipListDecision.HardBlockedMaster =>
            "Tier 1 Hard-Blocked Master (highest precedence). Permanently barred from automated cleaning and cannot be overridden.",
        SkipListDecision.AllowedByUserOverride =>
            BuildOverrideRationale(),
        SkipListDecision.SkippedByUserRule =>
            string.IsNullOrWhiteSpace(SkipListEvaluation?.Reason)
                ? "Excluded by a user-defined Skip List rule."
                : SkipListEvaluation.Reason!,
        SkipListDecision.SkippedByBundledRule =>
            string.IsNullOrWhiteSpace(SkipListEvaluation?.Reason)
                ? "Excluded by a bundled Target Game Skip List default."
                : SkipListEvaluation.Reason!,
        _ => IsSkipListCorrupt
            ? "skiplist.json is corrupt; cleaning is blocked until repaired or reset."
            : "Eligible for Quick Auto Clean and Dry Run."
    };

    public bool IsQueued
    {
        get => _isQueued;
        set
        {
            var effectiveValue = value;
            if (effectiveValue && (IsHardBlocked || IsSkipListBlocked))
            {
                effectiveValue = false;
            }

            if (IsRunActive && effectiveValue != _isQueued)
            {
                // Preserve frozen queue checkboxes during an active run; notify binding to snap back.
                OnPropertyChanged();
                return;
            }

            if (_isQueued == effectiveValue)
            {
                if (value != effectiveValue)
                {
                    // Notify UI checkbox binding that a blocked toggle was rejected.
                    OnPropertyChanged();
                }

                return;
            }

            _isQueued = effectiveValue;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RowAutomationName));

            if (!_suppressQueueNotification)
            {
                _onQueueSelectionChanged?.Invoke(this);
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRunOutcome))]
    [NotifyPropertyChangedFor(nameof(RowAutomationName))]
    private CleaningLiveState _liveState = CleaningLiveState.None;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRunOutcome))]
    [NotifyPropertyChangedFor(nameof(HasIssues))]
    [NotifyPropertyChangedFor(nameof(RowAutomationName))]
    private CleaningStatus? _runStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarnings))]
    [NotifyPropertyChangedFor(nameof(HasIssues))]
    [NotifyPropertyChangedFor(nameof(RowAutomationName))]
    private int _warningCount;

    [ObservableProperty]
    private string? _runOutcomeDetail;

    [ObservableProperty]
    private PluginCleaningResult? _lastCleaningResult;

    public bool HasWarnings => WarningCount > 0;

    public bool HasRunOutcome => RunStatus.HasValue || LiveState != CleaningLiveState.None;

    public bool HasIssues => HasDependencyIssues
        || RunStatus is CleaningStatus.Failed or CleaningStatus.Cancelled
        || WarningCount > 0;

    public string QueueToggleAutomationName => $"Queue {FileName} for cleaning";

    public string RowAutomationName =>
        $"{FileName}, {(IsQueued ? "Queued" : "Not queued")}, {LootStatusLabel}, {ProtectionLabel}";

    public void ApplyLootEvaluation(PluginLootEvaluation? evaluation, Core.Domain.LootUnknownReason fallbackUnknownReason = Core.Domain.LootUnknownReason.NotInLoot)
    {
        LootEvaluation = evaluation;
        if (evaluation is not null)
        {
            LootStatus = evaluation.Status;
            LootUnknownReason = evaluation.UnknownReason;
        }
        else
        {
            LootStatus = LootCleaningStatus.Unknown;
            LootUnknownReason = fallbackUnknownReason;
        }
    }

    public void ApplySkipListEvaluation(SkipListEvaluation? evaluation, bool isSkipListCorrupt)
    {
        IsSkipListCorrupt = isSkipListCorrupt;
        SkipListEvaluation = evaluation;
        ProtectionDecision = evaluation?.Decision ?? SkipListDecision.Cleanable;

        if ((IsHardBlocked || IsSkipListBlocked) && _isQueued)
        {
            SetQueuedInternal(false, notifyParent: true);
        }
    }

    internal void SetQueuedInternal(bool isQueued, bool notifyParent)
    {
        var effectiveValue = isQueued && !IsHardBlocked && !IsSkipListBlocked;
        if (_isQueued == effectiveValue)
        {
            return;
        }

        _suppressQueueNotification = !notifyParent;
        try
        {
            _isQueued = effectiveValue;
            OnPropertyChanged(nameof(IsQueued));
            OnPropertyChanged(nameof(RowAutomationName));
            if (notifyParent)
            {
                _onQueueSelectionChanged?.Invoke(this);
            }
        }
        finally
        {
            _suppressQueueNotification = false;
        }
    }

    public void PrepareForRun()
    {
        LastCleaningResult = null;
        RunStatus = null;
        WarningCount = 0;
        RunOutcomeDetail = null;
        LiveState = CleaningLiveState.Queued;
    }

    public void ApplyCleaningResult(PluginCleaningResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        LastCleaningResult = result;
        LiveState = CleaningLiveState.None;
        RunStatus = result.Status;
        WarningCount = result.Warnings.Count;
        RunOutcomeDetail = FormatOutcomeDetail(result);
    }

    internal static string FormatOutcomeDetail(PluginCleaningResult result)
    {
        return result.Status switch
        {
            CleaningStatus.Cleaned =>
                $"Removed {result.ItmCount} ITM(s), repaired {result.UdrCount} UDR(s) in {result.PassesExecuted} pass(es).",
            CleaningStatus.WouldClean =>
                $"Dry Run: would remove {result.ItmCount} ITM(s), repair {result.UdrCount} UDR(s) in {result.PassesExecuted} pass(es).",
            CleaningStatus.AlreadyClean =>
                "No ITMs or UDRs found.",
            CleaningStatus.Skipped =>
                string.IsNullOrWhiteSpace(result.SkipReason) ? "Skipped." : result.SkipReason!,
            CleaningStatus.Failed =>
                string.IsNullOrWhiteSpace(result.ErrorMessage) ? "Cleaning failed." : result.ErrorMessage!,
            CleaningStatus.Cancelled =>
                "Cancelled before completion.",
            CleaningStatus.NotRun =>
                "Not run.",
            _ => result.Status.ToString()
        };
    }

    private string BuildOverrideRationale()
    {
        var baseRule = SkipListEvaluation?.MatchedUserSkipRule is { } userSkip
            ? $"overrides user Skip List rule '{userSkip.Pattern}'"
            : SkipListEvaluation?.MatchedBundledRule is { } bundled
                ? $"overrides bundled Skip List rule ({bundled.Reason})"
                : "overrides Skip List rule";

        return string.IsNullOrWhiteSpace(SkipListEvaluation?.Reason)
            ? $"User allow override active ({baseRule})."
            : $"User allow override active ({baseRule}): {SkipListEvaluation.Reason}";
    }
}
