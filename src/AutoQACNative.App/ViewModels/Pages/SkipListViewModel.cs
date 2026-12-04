using System.Collections.ObjectModel;
using System.ComponentModel;
using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Services;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// View host ViewModel for the Skip List rules, confirmation-gated overrides,
/// one-click Restore default, and fail-closed corrupt <c>skiplist.json</c> Repair / Reset flow.
/// </summary>
public sealed partial class SkipListViewModel : PageViewModelBase
{
    private const string HardBlockedMasterRationale =
        "Permanently barred from automated cleaning in Live Clean and Dry Run. Cannot be overridden via the Skip List.";

    private readonly ISkipListService? _skipListService;
    private readonly IPlatformShellService? _platformShellService;
    private readonly IUiaAnnouncementService? _uiaAnnouncementService;

    private int _loadGeneration;

    public SkipListViewModel()
        : this(
            skipListService: null,
            platformShellService: null,
            uiaAnnouncementService: null,
            interactionService: null)
    {
    }

    [ActivatorUtilitiesConstructor]
    public SkipListViewModel(
        ISkipListService? skipListService = null,
        IPlatformShellService? platformShellService = null,
        IUiaAnnouncementService? uiaAnnouncementService = null,
        ISkipListInteractionService? interactionService = null)
        : base(
            NavigationSection.SkipList,
            title: "Skip List",
            emptyStateTitle: "No Custom Skip List Rules",
            emptyStateDescription: "Hard-Blocked Masters and bundled rules are always protected. Add custom exact or wildcard rules here when needed.",
            emptyStateActionLabel: "Refresh Skip List")
    {
        _skipListService = skipListService;
        _platformShellService = platformShellService;
        _uiaAnnouncementService = uiaAnnouncementService;
        InteractionService = interactionService;

        AllRules = new ObservableCollection<SkipListRuleItemViewModel>();
        VisibleRules = new ObservableCollection<SkipListRuleItemViewModel>();

        PropertyChanged += OnSelfPropertyChanged;
    }

    /// <summary>
    /// UI interaction port for confirmation-gated overrides, rule removals, and corrupt reset dialogs.
    /// Can be supplied via DI or attached by <c>SkipListView</c> once mounted in a visual tree.
    /// </summary>
    public ISkipListInteractionService? InteractionService { get; set; }

    public ObservableCollection<SkipListRuleItemViewModel> AllRules { get; }

    public ObservableCollection<SkipListRuleItemViewModel> VisibleRules { get; }

    /// <summary>
    /// Raised whenever Skip List rules change or a corrupt <c>skiplist.json</c> is repaired/reset,
    /// allowing shell wiring to refresh <c>CleanViewModel</c> and <c>SafetyBannerViewModel</c>.
    /// </summary>
    public event EventHandler? SkipListChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMutateRules))]
    private bool _isSkipListCorrupt;

    [ObservableProperty]
    private string? _corruptReason;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCorruptFilePath))]
    private string? _corruptFilePath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalRuleCount))]
    private int _hardBlockedMasterCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalRuleCount))]
    private int _allowOverrideCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalRuleCount))]
    private int _userSkipRuleCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalRuleCount))]
    private int _bundledRuleCount;

    [ObservableProperty]
    private int _userRuleCount;

    [ObservableProperty]
    private SkipListRuleItemViewModel? _selectedRule;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllFilterSelected))]
    [NotifyPropertyChangedFor(nameof(IsHardBlockedFilterSelected))]
    [NotifyPropertyChangedFor(nameof(IsOverridesFilterSelected))]
    [NotifyPropertyChangedFor(nameof(IsUserSkipRulesFilterSelected))]
    [NotifyPropertyChangedFor(nameof(IsBundledRulesFilterSelected))]
    private SkipListFilterKind _selectedFilterKind = SkipListFilterKind.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMutateRules))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAddingSkipRule))]
    [NotifyPropertyChangedFor(nameof(IsAddingAllowOverride))]
    [NotifyPropertyChangedFor(nameof(CanSelectNewRuleScope))]
    [NotifyPropertyChangedFor(nameof(CanSelectNewRuleMatchKind))]
    [NotifyPropertyChangedFor(nameof(AddRuleActionLabel))]
    private SkipListRuleInputKind _newRuleKind = SkipListRuleInputKind.UserSkipRule;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNewRuleGameScope))]
    [NotifyPropertyChangedFor(nameof(IsNewRuleGlobalScope))]
    private SkipRuleScope _newRuleScope = SkipRuleScope.Game;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNewRuleExactMatch))]
    [NotifyPropertyChangedFor(nameof(IsNewRuleGlobMatch))]
    private SkipRuleMatchKind _newRuleMatchKind = SkipRuleMatchKind.Exact;

    [ObservableProperty]
    private string _newRulePattern = string.Empty;

    [ObservableProperty]
    private string _newRuleReason = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidationError))]
    private string? _validationErrorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    private string? _statusMessage;

    public bool HasCorruptFilePath => !string.IsNullOrWhiteSpace(CorruptFilePath);

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationErrorMessage);

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);

    public bool IsAddingSkipRule => NewRuleKind == SkipListRuleInputKind.UserSkipRule;

    public bool IsAddingAllowOverride => NewRuleKind == SkipListRuleInputKind.UserAllowOverride;

    public bool CanSelectNewRuleScope => IsAddingSkipRule && CanMutateRules;

    public bool CanSelectNewRuleMatchKind => IsAddingSkipRule && CanMutateRules;

    public bool IsNewRuleGameScope => NewRuleScope == SkipRuleScope.Game;

    public bool IsNewRuleGlobalScope => NewRuleScope == SkipRuleScope.Global;

    public bool IsNewRuleExactMatch => NewRuleMatchKind == SkipRuleMatchKind.Exact;

    public bool IsNewRuleGlobMatch => NewRuleMatchKind == SkipRuleMatchKind.Glob;

    public string AddRuleActionLabel => IsAddingAllowOverride ? "Add Allow Override…" : "Add Skip Rule";

    public int TotalRuleCount => HardBlockedMasterCount + AllowOverrideCount + UserSkipRuleCount + BundledRuleCount;

    public bool HasVisibleRules => VisibleRules.Count > 0;

    public bool ShowNoFilterMatchesState => AllRules.Count > 0 && VisibleRules.Count == 0;

    public bool CanMutateRules => !IsRunActive && !IsSkipListCorrupt && !IsBusy && _skipListService is not null;

    public string ActiveGameScopeLabel => !string.IsNullOrWhiteSpace(ActiveGameDisplayName)
        ? ActiveGameDisplayName
        : ActiveGame?.ToString() ?? "Current Game";

    public bool IsAllFilterSelected => SelectedFilterKind == SkipListFilterKind.All;

    public bool IsHardBlockedFilterSelected => SelectedFilterKind == SkipListFilterKind.HardBlocked;

    public bool IsOverridesFilterSelected => SelectedFilterKind == SkipListFilterKind.Overrides;

    public bool IsUserSkipRulesFilterSelected => SelectedFilterKind == SkipListFilterKind.UserSkipRules;

    public bool IsBundledRulesFilterSelected => SelectedFilterKind == SkipListFilterKind.BundledRules;

    public async Task LoadAsync(
        TargetGame? game = null,
        CancellationToken cancellationToken = default)
    {
        var generation = Interlocked.Increment(ref _loadGeneration);
        if (game is { } targetGame)
        {
            ActiveGame = targetGame;
            OnPropertyChanged(nameof(ActiveGameScopeLabel));
        }

        if (_skipListService is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            _ = await _skipListService.LoadAsync(cancellationToken);
            if (generation != Volatile.Read(ref _loadGeneration))
            {
                return;
            }

            RefreshFromService();
        }
        finally
        {
            if (generation == Volatile.Read(ref _loadGeneration))
            {
                IsBusy = false;
            }
        }
    }

    public void RefreshFromService()
    {
        if (_skipListService is null)
        {
            return;
        }

        IsSkipListCorrupt = _skipListService.IsCorrupt;
        CorruptReason = _skipListService.LoadError?.Reason;
        CorruptFilePath = _skipListService.LoadError?.FilePath;

        var items = new List<SkipListRuleItemViewModel>();
        var hardBlockedCount = 0;
        var allowOverrideCount = 0;
        var userSkipCount = 0;
        var bundledCount = 0;

        if (ActiveGame is { } activeGame)
        {
            var gameLabel = ActiveGameScopeLabel;
            var hardBlocked = _skipListService.GetHardBlockedMasters(activeGame);
            var bundledRules = _skipListService.GetBundledRules(activeGame);
            var bundledByPlugin = new Dictionary<PluginKey, BundledSkipRule>();
            foreach (var bundled in bundledRules)
            {
                bundledByPlugin[bundled.Plugin] = bundled;
            }

            var hardBlockedSet = new HashSet<PluginKey>(hardBlocked);
            var document = _skipListService.IsCorrupt
                ? UserSkipListDocument.Empty
                : (_skipListService.CurrentDocument ?? UserSkipListDocument.Empty);
            var gameSection = document.GetGameSection(activeGame);

            var allowByPlugin = new Dictionary<PluginKey, UserAllowOverride>();
            foreach (var allow in gameSection.Allow)
            {
                allowByPlugin[allow.Plugin] = allow;
            }

            // Tier 1: Hard-Blocked Masters (non-overridable)
            foreach (var master in hardBlocked)
            {
                hardBlockedCount++;
                items.Add(new SkipListRuleItemViewModel(
                    tier: SkipListPrecedenceTier.HardBlockedMaster,
                    badgeDecision: SkipListDecision.HardBlockedMaster,
                    pattern: master.FileName,
                    plugin: master,
                    matchKind: SkipRuleMatchKind.Exact,
                    scope: null,
                    scopeLabel: $"Base Game ({gameLabel})",
                    reason: HardBlockedMasterRationale,
                    effectNote: "Non-overridable",
                    isOverriddenByUserAllow: false,
                    canOverride: false,
                    canRestoreDefault: false,
                    canRemove: false));
            }

            // Tier 2: Per-Target Game exact user allow overrides
            if (!_skipListService.IsCorrupt)
            {
                foreach (var allow in gameSection.Allow)
                {
                    allowOverrideCount++;
                    var effectNote = BuildAllowOverrideEffectNote(allow.Plugin, bundledByPlugin, gameSection.Skip, document.Global.Skip);
                    var reason = string.IsNullOrWhiteSpace(allow.Reason)
                        ? "User allow override enabling cleaning for this Plugin."
                        : allow.Reason;

                    items.Add(new SkipListRuleItemViewModel(
                        tier: SkipListPrecedenceTier.UserAllowOverride,
                        badgeDecision: SkipListDecision.AllowedByUserOverride,
                        pattern: allow.Plugin.FileName,
                        plugin: allow.Plugin,
                        matchKind: SkipRuleMatchKind.Exact,
                        scope: SkipRuleScope.Game,
                        scopeLabel: $"Game · {gameLabel}",
                        reason: reason,
                        effectNote: effectNote,
                        isOverriddenByUserAllow: false,
                        canOverride: false,
                        canRestoreDefault: true,
                        canRemove: false));
                }

                // Tier 3: User skip rules (game-scoped first, then global)
                foreach (var rule in gameSection.Skip)
                {
                    userSkipCount++;
                    items.Add(CreateUserSkipRow(rule, SkipRuleScope.Game, $"Game · {gameLabel}", hardBlockedSet, allowByPlugin));
                }

                foreach (var rule in document.Global.Skip)
                {
                    userSkipCount++;
                    items.Add(CreateUserSkipRow(rule, SkipRuleScope.Global, "Global (All Games)", hardBlockedSet, allowByPlugin));
                }
            }

            // Tier 4: Read-only bundled game-specific defaults
            foreach (var bundled in bundledRules)
            {
                bundledCount++;
                var isOverridden = !_skipListService.IsCorrupt && allowByPlugin.ContainsKey(bundled.Plugin);
                items.Add(new SkipListRuleItemViewModel(
                    tier: SkipListPrecedenceTier.BundledSkipRule,
                    badgeDecision: isOverridden ? SkipListDecision.AllowedByUserOverride : SkipListDecision.SkippedByBundledRule,
                    pattern: bundled.Plugin.FileName,
                    plugin: bundled.Plugin,
                    matchKind: SkipRuleMatchKind.Exact,
                    scope: null,
                    scopeLabel: $"Bundled · {gameLabel}",
                    reason: bundled.Reason,
                    effectNote: isOverridden ? "Overridden by Tier 2 user allow override" : "Read-only bundled default",
                    isOverriddenByUserAllow: isOverridden,
                    canOverride: !isOverridden && !_skipListService.IsCorrupt,
                    canRestoreDefault: isOverridden && !_skipListService.IsCorrupt,
                    canRemove: false));
            }
        }
        else if (!_skipListService.IsCorrupt)
        {
            var document = _skipListService.CurrentDocument;
            foreach (var rule in document.Global.Skip)
            {
                userSkipCount++;
                items.Add(CreateUserSkipRow(
                    rule,
                    SkipRuleScope.Global,
                    "Global (All Games)",
                    hardBlockedSet: [],
                    allowByPlugin: new Dictionary<PluginKey, UserAllowOverride>()));
            }
        }

        AllRules.Clear();
        foreach (var item in items)
        {
            AllRules.Add(item);
        }

        HardBlockedMasterCount = hardBlockedCount;
        AllowOverrideCount = allowOverrideCount;
        UserSkipRuleCount = userSkipCount;
        BundledRuleCount = bundledCount;
        UserRuleCount = userSkipCount + allowOverrideCount;

        ApplyFilters();
    }

    public override void UpdateContext(
        TargetGame? game,
        string? gameDisplayName,
        string? activeDataDirectory)
    {
        base.UpdateContext(game, gameDisplayName, activeDataDirectory);
        OnPropertyChanged(nameof(ActiveGameScopeLabel));

        if (_skipListService is not null)
        {
            RefreshFromService();
        }
    }

    public void SetRunActive(bool isRunActive) => UpdateRunState(isRunActive);

    public override void UpdateRunState(bool isRunActive)
    {
        base.UpdateRunState(isRunActive);
        NotifyMutationCommandsChanged();
    }

    [RelayCommand]
    private void SetNewRuleKind(SkipListRuleInputKind kind)
    {
        NewRuleKind = kind;
    }

    [RelayCommand]
    private void SetNewRuleScope(SkipRuleScope scope)
    {
        NewRuleScope = scope;
    }

    [RelayCommand]
    private void SetNewRuleMatchKind(SkipRuleMatchKind matchKind)
    {
        NewRuleMatchKind = matchKind;
    }

    [RelayCommand]
    private void DismissStatusMessage()
    {
        StatusMessage = null;
    }

    [RelayCommand(CanExecute = nameof(CanExecuteAddRule))]
    private async Task AddRuleAsync(CancellationToken cancellationToken = default)
    {
        if (!CanExecuteAddRule() || _skipListService is null)
        {
            return;
        }

        ValidationErrorMessage = null;

        var rawPattern = NewRulePattern?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(rawPattern))
        {
            ValidationErrorMessage = "Enter a Plugin filename or wildcard pattern.";
            return;
        }

        if (ContainsPathSeparator(rawPattern))
        {
            ValidationErrorMessage = "Pattern must be a filename only and must not contain path separators (\\, /, :).";
            return;
        }

        if (ContainsInvalidFileNameCharacters(rawPattern))
        {
            ValidationErrorMessage = "Pattern contains invalid filename characters (<, >, \", |, or control characters).";
            return;
        }

        var normalizedReason = string.IsNullOrWhiteSpace(NewRuleReason) ? null : NewRuleReason.Trim();

        if (NewRuleKind == SkipListRuleInputKind.UserSkipRule)
        {
            await AddUserSkipRuleCoreAsync(rawPattern, normalizedReason, cancellationToken);
        }
        else
        {
            await AddAllowOverrideCoreAsync(rawPattern, normalizedReason, cancellationToken);
        }
    }

    private bool CanExecuteAddRule() => CanMutateRules;

    [RelayCommand(CanExecute = nameof(CanExecuteOverrideRule))]
    private async Task OverrideRuleAsync(SkipListRuleItemViewModel? item, CancellationToken cancellationToken = default)
    {
        if (item is null
            || !CanExecuteOverrideRule(item)
            || _skipListService is null
            || ActiveGame is not { } game
            || item.Plugin is not { } plugin)
        {
            return;
        }

        await RequestAndApplyAllowOverrideAsync(
            game,
            plugin,
            proposedReason: null,
            clearComposerOnSuccess: false,
            cancellationToken);
    }

    private bool CanExecuteOverrideRule(SkipListRuleItemViewModel? item)
        => CanMutateRules
            && ActiveGame is not null
            && item is { CanOverride: true, IsHardBlocked: false, Plugin: not null };

    [RelayCommand(CanExecute = nameof(CanExecuteRestoreDefault))]
    private async Task RestoreDefaultAsync(SkipListRuleItemViewModel? item, CancellationToken cancellationToken = default)
    {
        if (item is null
            || !CanExecuteRestoreDefault(item)
            || _skipListService is null
            || ActiveGame is not { } game
            || item.Plugin is not { } plugin)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var removed = await _skipListService.RemoveAllowOverrideAsync(game, plugin, cancellationToken);
            if (removed)
            {
                RefreshFromService();
                var summary = $"Restored default Skip List protection for '{plugin.FileName}'.";
                StatusMessage = summary;
                _uiaAnnouncementService?.AnnouncePolite(summary, category: "skiplist-override", bypassThrottle: true);
                RaiseSkipListChanged();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ValidationErrorMessage = $"Failed to restore default protection: {ex.Message}";
            _uiaAnnouncementService?.AnnounceAssertive(ValidationErrorMessage, category: "skiplist-error");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanExecuteRestoreDefault(SkipListRuleItemViewModel? item)
        => CanMutateRules
            && ActiveGame is not null
            && item is { CanRestoreDefault: true, Plugin: not null };

    [RelayCommand(CanExecute = nameof(CanExecuteRemoveRule))]
    private async Task RemoveRuleAsync(SkipListRuleItemViewModel? item, CancellationToken cancellationToken = default)
    {
        if (item is null || !CanExecuteRemoveRule(item) || _skipListService is null || item.Scope is not { } scope)
        {
            return;
        }

        if (scope == SkipRuleScope.Game && ActiveGame is null)
        {
            return;
        }

        if (InteractionService is null)
        {
            return;
        }

        var confirmed = await InteractionService.ConfirmRemoveSkipRuleAsync(
            new SkipListRemoveRuleConfirmationRequest(
                Pattern: item.Pattern,
                Scope: scope,
                ScopeDisplayName: item.ScopeLabel,
                MatchKind: item.MatchKind,
                Reason: item.Reason),
            cancellationToken);
        if (!confirmed)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var removed = await _skipListService.RemoveUserSkipRuleAsync(
                scope,
                scope == SkipRuleScope.Game ? ActiveGame : null,
                item.Pattern,
                item.MatchKind,
                cancellationToken);

            if (removed)
            {
                RefreshFromService();
                var summary = $"Removed {item.ScopeLabel} Skip List rule '{item.Pattern}'.";
                StatusMessage = summary;
                _uiaAnnouncementService?.AnnouncePolite(summary, category: "skiplist-mutation", bypassThrottle: true);
                RaiseSkipListChanged();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ValidationErrorMessage = $"Failed to remove Skip List rule: {ex.Message}";
            _uiaAnnouncementService?.AnnounceAssertive(ValidationErrorMessage, category: "skiplist-error");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanExecuteRemoveRule(SkipListRuleItemViewModel? item)
        => CanMutateRules && item is { CanRemove: true, Tier: SkipListPrecedenceTier.UserSkipRule, Scope: not null };

    private async Task AddUserSkipRuleCoreAsync(
        string rawPattern,
        string? normalizedReason,
        CancellationToken cancellationToken)
    {
        if (_skipListService is null)
        {
            return;
        }

        var scope = NewRuleScope;
        if (scope == SkipRuleScope.Game && ActiveGame is null)
        {
            ValidationErrorMessage = "Select a Target Game before adding a game-scoped Skip List rule.";
            return;
        }

        var matchKind = NewRuleMatchKind;
        var canonicalPattern = rawPattern;

        if (matchKind == SkipRuleMatchKind.Exact)
        {
            if (ContainsWildcard(rawPattern))
            {
                ValidationErrorMessage = "Exact rules cannot contain wildcards ('*' or '?'). Switch Match Mode to Glob (* / ?).";
                return;
            }

            if (!PluginKey.TryParse(rawPattern, out var parsedPlugin))
            {
                ValidationErrorMessage = $"'{rawPattern}' is not a valid Bethesda Plugin filename (.esm, .esp, or .esl).";
                return;
            }

            canonicalPattern = parsedPlugin.FileName;
        }

        var document = _skipListService.CurrentDocument;
        var existingRules = scope == SkipRuleScope.Global
            ? document.Global.Skip
            : document.GetGameSection(ActiveGame!.Value).Skip;

        if (existingRules.Any(r =>
            r.Match == matchKind
            && string.Equals(r.Pattern, canonicalPattern, StringComparison.OrdinalIgnoreCase)))
        {
            var scopeText = scope == SkipRuleScope.Global ? "Global" : ActiveGameScopeLabel;
            var matchText = matchKind == SkipRuleMatchKind.Glob ? "glob" : "exact";
            ValidationErrorMessage = $"A {scopeText} {matchText} Skip List rule for '{canonicalPattern}' already exists.";
            return;
        }

        IsBusy = true;
        try
        {
            var added = await _skipListService.AddUserSkipRuleAsync(
                scope,
                scope == SkipRuleScope.Game ? ActiveGame : null,
                canonicalPattern,
                matchKind,
                normalizedReason,
                cancellationToken);

            NewRulePattern = string.Empty;
            NewRuleReason = string.Empty;
            ValidationErrorMessage = null;

            RefreshFromService();

            var scopeLabel = scope == SkipRuleScope.Global ? "Global" : ActiveGameScopeLabel;
            var matchLabel = added.Match == SkipRuleMatchKind.Glob ? "glob" : "exact";
            var summary = $"Added {scopeLabel} {matchLabel} Skip List rule '{added.Pattern}'.";
            StatusMessage = summary;
            _uiaAnnouncementService?.AnnouncePolite(summary, category: "skiplist-mutation", bypassThrottle: true);
            RaiseSkipListChanged();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ValidationErrorMessage = ex.Message;
            _uiaAnnouncementService?.AnnounceAssertive(ex.Message, category: "skiplist-error");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task AddAllowOverrideCoreAsync(
        string rawPattern,
        string? normalizedReason,
        CancellationToken cancellationToken)
    {
        if (_skipListService is null)
        {
            return;
        }

        if (ActiveGame is not { } game)
        {
            ValidationErrorMessage = "Select a Target Game before adding an allow override.";
            return;
        }

        if (ContainsWildcard(rawPattern))
        {
            ValidationErrorMessage = "Allow overrides must target an exact Plugin filename without wildcards ('*' or '?').";
            return;
        }

        if (!PluginKey.TryParse(rawPattern, out var plugin))
        {
            ValidationErrorMessage = $"'{rawPattern}' is not a valid Bethesda Plugin filename (.esm, .esp, or .esl).";
            return;
        }

        if (_skipListService.IsHardBlocked(game, plugin))
        {
            ValidationErrorMessage = $"'{plugin.FileName}' is a Hard-Blocked Master for {ActiveGameScopeLabel} and cannot be overridden via the Skip List.";
            return;
        }

        var existingAllows = _skipListService.CurrentDocument.GetGameSection(game).Allow;
        if (existingAllows.Any(a => a.Plugin.Equals(plugin)))
        {
            ValidationErrorMessage = $"An active allow override for '{plugin.FileName}' already exists for {ActiveGameScopeLabel}.";
            return;
        }

        await RequestAndApplyAllowOverrideAsync(
            game,
            plugin,
            proposedReason: normalizedReason,
            clearComposerOnSuccess: true,
            cancellationToken);
    }

    private async Task RequestAndApplyAllowOverrideAsync(
        TargetGame game,
        PluginKey plugin,
        string? proposedReason,
        bool clearComposerOnSuccess,
        CancellationToken cancellationToken)
    {
        if (_skipListService is null || InteractionService is null)
        {
            return;
        }

        if (_skipListService.IsHardBlocked(game, plugin))
        {
            ValidationErrorMessage = $"'{plugin.FileName}' is a Hard-Blocked Master for {ActiveGameScopeLabel} and cannot be overridden via the Skip List.";
            return;
        }

        SkipListEvaluation evaluation;
        try
        {
            evaluation = _skipListService.Evaluate(game, plugin);
        }
        catch (SkipListCorruptException ex)
        {
            RefreshFromService();
            ValidationErrorMessage = ex.Message;
            return;
        }

        if (evaluation.IsHardBlocked)
        {
            ValidationErrorMessage = $"'{plugin.FileName}' is a Hard-Blocked Master for {ActiveGameScopeLabel} and cannot be overridden via the Skip List.";
            return;
        }

        var confirmationRequest = BuildOverrideConfirmationRequest(game, plugin, evaluation, proposedReason);
        var confirmed = await InteractionService.ConfirmAllowOverrideAsync(confirmationRequest, cancellationToken);
        if (!confirmed)
        {
            return;
        }

        var effectiveReason = !string.IsNullOrWhiteSpace(proposedReason)
            ? proposedReason
            : evaluation.MatchedBundledRule is not null
                ? "User override of bundled Skip List rule"
                : evaluation.MatchedUserSkipRule is not null
                    ? $"User override of Skip List rule '{evaluation.MatchedUserSkipRule.Pattern}'"
                    : "User allow override";

        IsBusy = true;
        try
        {
            await _skipListService.AddAllowOverrideAsync(game, plugin, effectiveReason, cancellationToken);

            if (clearComposerOnSuccess)
            {
                NewRulePattern = string.Empty;
                NewRuleReason = string.Empty;
            }

            ValidationErrorMessage = null;
            RefreshFromService();

            var summary = $"Override active for '{plugin.FileName}' ({ActiveGameScopeLabel}).";
            StatusMessage = summary;
            _uiaAnnouncementService?.AnnouncePolite(summary, category: "skiplist-override", bypassThrottle: true);
            RaiseSkipListChanged();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ValidationErrorMessage = ex.Message;
            _uiaAnnouncementService?.AnnounceAssertive(ex.Message, category: "skiplist-error");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private SkipListOverrideConfirmationRequest BuildOverrideConfirmationRequest(
        TargetGame game,
        PluginKey plugin,
        SkipListEvaluation evaluation,
        string? proposedReason)
    {
        var bundled = evaluation.MatchedBundledRule;
        var userSkip = evaluation.MatchedUserSkipRule;
        var userScope = evaluation.MatchedUserRuleScope;

        string summary;
        string reason;

        if (bundled is not null && userSkip is not null)
        {
            var scopeLabel = userScope == SkipRuleScope.Global ? "Global" : ActiveGameScopeLabel;
            summary = $"Bundled Skip List rule and {scopeLabel} user rule '{userSkip.Pattern}'";
            reason = string.IsNullOrWhiteSpace(userSkip.Reason)
                ? bundled.Reason
                : $"{bundled.Reason}\nUser rule reason: {userSkip.Reason}";
        }
        else if (bundled is not null)
        {
            summary = $"Bundled {ActiveGameScopeLabel} Skip List rule";
            reason = bundled.Reason;
        }
        else if (userSkip is not null)
        {
            var scopeLabel = userScope == SkipRuleScope.Global ? "Global" : ActiveGameScopeLabel;
            var matchLabel = userSkip.Match == SkipRuleMatchKind.Glob ? "wildcard glob" : "exact";
            summary = $"{scopeLabel} user {matchLabel} Skip List rule '{userSkip.Pattern}'";
            reason = string.IsNullOrWhiteSpace(userSkip.Reason)
                ? $"Matched user Skip List rule '{userSkip.Pattern}'."
                : userSkip.Reason;
        }
        else
        {
            summary = "No active Skip List rule currently matches this Plugin";
            reason = $"Adding a Tier 2 allow override for '{plugin.FileName}' will explicitly allow cleaning it even if a future bundled or user Skip List rule matches it.";
        }

        return new SkipListOverrideConfirmationRequest(
            TargetGame: game,
            TargetGameDisplayName: ActiveGameScopeLabel,
            Plugin: plugin,
            RuleSummary: summary,
            RuleReason: reason,
            OverridesBundledRule: bundled is not null,
            OverridesUserSkipRule: userSkip is not null,
            MatchedUserSkipPattern: userSkip?.Pattern,
            MatchedUserSkipScope: userScope,
            ProposedOverrideReason: proposedReason);
    }

    protected override void Refresh()
    {
        base.Refresh();
        if (_skipListService is not null)
        {
            ViewModelTaskHelpers.FireAndForgetSafe(() => LoadAsync(ActiveGame, CancellationToken.None));
        }
    }

    [RelayCommand(CanExecute = nameof(CanExecuteOpenCorruptFileToRepair))]
    private void OpenCorruptFileToRepair()
    {
        if (!CanExecuteOpenCorruptFileToRepair() || _platformShellService is null || string.IsNullOrWhiteSpace(CorruptFilePath))
        {
            return;
        }

        try
        {
            _platformShellService.OpenFile(CorruptFilePath);
            StatusMessage = $"Opened '{CorruptFilePath}' for repair. Save your changes and click Reload to verify.";
        }
        catch (Exception ex)
        {
            ValidationErrorMessage = $"Could not open '{CorruptFilePath}': {ex.Message}";
            _uiaAnnouncementService?.AnnounceAssertive(ValidationErrorMessage, category: "skiplist-error");
        }
    }

    private bool CanExecuteOpenCorruptFileToRepair()
        => IsSkipListCorrupt && HasCorruptFilePath && _platformShellService is not null;

    [RelayCommand(CanExecute = nameof(CanExecuteReloadSkipList))]
    private async Task ReloadSkipListAsync(CancellationToken cancellationToken = default)
    {
        if (!CanExecuteReloadSkipList() || _skipListService is null)
        {
            return;
        }

        var wasCorrupt = IsSkipListCorrupt;
        IsBusy = true;
        try
        {
            var result = await _skipListService.LoadAsync(cancellationToken);
            RefreshFromService();

            if (result.IsValid)
            {
                ValidationErrorMessage = null;
                var summary = wasCorrupt
                    ? "Skip List configuration repaired and reloaded cleanly. Cleaning is unlocked."
                    : "Reloaded Skip List configuration.";
                StatusMessage = summary;
                _uiaAnnouncementService?.AnnouncePolite(summary, category: "skiplist-reload", bypassThrottle: true);
                RaiseSkipListChanged();
            }
            else
            {
                var errorMessage = $"skiplist.json is still invalid: {result.Error?.Reason}";
                StatusMessage = errorMessage;
                _uiaAnnouncementService?.AnnounceAssertive(errorMessage, category: "skiplist-error");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ValidationErrorMessage = $"Failed to reload Skip List: {ex.Message}";
            _uiaAnnouncementService?.AnnounceAssertive(ValidationErrorMessage, category: "skiplist-error");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanExecuteReloadSkipList()
        => !IsRunActive && !IsBusy && _skipListService is not null;

    [RelayCommand(CanExecute = nameof(CanExecuteResetCorruptSkipList))]
    private async Task ResetCorruptSkipListAsync(CancellationToken cancellationToken = default)
    {
        if (!CanExecuteResetCorruptSkipList() || _skipListService is null || InteractionService is null)
        {
            return;
        }

        var filePath = CorruptFilePath ?? _skipListService.LoadError?.FilePath ?? "skiplist.json";
        var reason = CorruptReason ?? _skipListService.LoadError?.Reason ?? "Configuration failed schema validation.";

        var confirmation = await InteractionService.ConfirmCorruptResetAsync(
            new SkipListCorruptResetConfirmationRequest(filePath, reason),
            cancellationToken);

        if (!confirmation.Confirmed)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var quarantinedPath = await _skipListService.ResetCorruptFileAsync(
                quarantineCorruptCopy: confirmation.QuarantineCorruptCopy,
                cancellationToken: cancellationToken);

            ValidationErrorMessage = null;
            RefreshFromService();

            var summary = !string.IsNullOrWhiteSpace(quarantinedPath)
                ? $"Reset skiplist.json to a clean schemaVersion 1 document. Corrupt file backed up to '{quarantinedPath}'."
                : "Reset skiplist.json to a clean schemaVersion 1 document.";
            StatusMessage = summary;
            _uiaAnnouncementService?.AnnouncePolite(summary, category: "skiplist-reset", bypassThrottle: true);
            RaiseSkipListChanged();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ValidationErrorMessage = $"Failed to reset skiplist.json: {ex.Message}";
            _uiaAnnouncementService?.AnnounceAssertive(ValidationErrorMessage, category: "skiplist-error");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanExecuteResetCorruptSkipList()
        => !IsRunActive && !IsBusy && IsSkipListCorrupt && _skipListService is not null;

    private void NotifyMutationCommandsChanged()
    {
        OnPropertyChanged(nameof(CanMutateRules));
        OnPropertyChanged(nameof(CanSelectNewRuleScope));
        OnPropertyChanged(nameof(CanSelectNewRuleMatchKind));
        AddRuleCommand.NotifyCanExecuteChanged();
        OverrideRuleCommand.NotifyCanExecuteChanged();
        RestoreDefaultCommand.NotifyCanExecuteChanged();
        RemoveRuleCommand.NotifyCanExecuteChanged();
        OpenCorruptFileToRepairCommand.NotifyCanExecuteChanged();
        ReloadSkipListCommand.NotifyCanExecuteChanged();
        ResetCorruptSkipListCommand.NotifyCanExecuteChanged();
    }

    partial void OnCorruptFilePathChanged(string? value)
        => OpenCorruptFileToRepairCommand.NotifyCanExecuteChanged();

    partial void OnIsBusyChanged(bool value) => NotifyMutationCommandsChanged();

    partial void OnIsSkipListCorruptChanged(bool value) => NotifyMutationCommandsChanged();

    partial void OnNewRuleKindChanged(SkipListRuleInputKind value)
    {
        ValidationErrorMessage = null;
        if (value == SkipListRuleInputKind.UserAllowOverride)
        {
            NewRuleScope = SkipRuleScope.Game;
            NewRuleMatchKind = SkipRuleMatchKind.Exact;
        }
    }

    partial void OnNewRulePatternChanged(string value)
    {
        if (ValidationErrorMessage is not null)
        {
            ValidationErrorMessage = null;
        }
    }

    partial void OnNewRuleScopeChanged(SkipRuleScope value)
    {
        if (ValidationErrorMessage is not null)
        {
            ValidationErrorMessage = null;
        }
    }

    partial void OnNewRuleMatchKindChanged(SkipRuleMatchKind value)
    {
        if (ValidationErrorMessage is not null)
        {
            ValidationErrorMessage = null;
        }
    }

    private static bool ContainsPathSeparator(string value)
        => value.IndexOfAny(['\\', '/', ':']) >= 0;

    private static bool ContainsWildcard(string value)
        => value.IndexOfAny(['*', '?']) >= 0;

    private static bool ContainsInvalidFileNameCharacters(string value)
    {
        foreach (var ch in value)
        {
            if (ch is '<' or '>' or '"' or '|' or '\0' || ch < 32)
            {
                return true;
            }
        }

        return false;
    }

    [RelayCommand]
    private void SetFilter(SkipListFilterKind filterKind)
    {
        SelectedFilterKind = filterKind;
    }

    [RelayCommand]
    private void ClearFilters()
    {
        ClearSearch();
        SelectedFilterKind = SkipListFilterKind.All;
    }

    partial void OnBundledRuleCountChanged(int value) => UpdateHasContent();

    partial void OnUserRuleCountChanged(int value) => UpdateHasContent();

    partial void OnHardBlockedMasterCountChanged(int value) => UpdateHasContent();

    partial void OnAllowOverrideCountChanged(int value) => UpdateHasContent();

    partial void OnUserSkipRuleCountChanged(int value) => UpdateHasContent();

    partial void OnSelectedFilterKindChanged(SkipListFilterKind value) => ApplyFilters();

    private void OnSelfPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SearchQuery))
        {
            ApplyFilters();
        }
    }

    private void UpdateHasContent()
    {
        HasContent = HardBlockedMasterCount > 0
            || AllowOverrideCount > 0
            || UserSkipRuleCount > 0
            || BundledRuleCount > 0
            || UserRuleCount > 0;
    }

    protected override void OnEmptyStateAction()
    {
        RefreshCommand.Execute(null);
    }

    private void ApplyFilters()
    {
        var query = SearchQuery?.Trim() ?? string.Empty;
        var hasQuery = !string.IsNullOrEmpty(query);
        var previousSelected = SelectedRule;

        VisibleRules.Clear();
        foreach (var item in AllRules)
        {
            if (!MatchesFilter(item, SelectedFilterKind))
            {
                continue;
            }

            if (hasQuery && !MatchesSearch(item, query))
            {
                continue;
            }

            VisibleRules.Add(item);
        }

        if (previousSelected is not null && VisibleRules.Contains(previousSelected))
        {
            SelectedRule = previousSelected;
        }
        else
        {
            SelectedRule = VisibleRules.FirstOrDefault();
        }

        OnPropertyChanged(nameof(HasVisibleRules));
        OnPropertyChanged(nameof(ShowNoFilterMatchesState));
    }

    private static bool MatchesFilter(SkipListRuleItemViewModel item, SkipListFilterKind filter) => filter switch
    {
        SkipListFilterKind.All => true,
        SkipListFilterKind.HardBlocked => item.Tier == SkipListPrecedenceTier.HardBlockedMaster,
        SkipListFilterKind.Overrides => item.Tier == SkipListPrecedenceTier.UserAllowOverride,
        SkipListFilterKind.UserSkipRules => item.Tier == SkipListPrecedenceTier.UserSkipRule,
        SkipListFilterKind.BundledRules => item.Tier == SkipListPrecedenceTier.BundledSkipRule,
        _ => true
    };

    private static bool MatchesSearch(SkipListRuleItemViewModel item, string query)
        => item.Pattern.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.Reason.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.ScopeLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.PrecedenceLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.MatchKindLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (item.EffectNote is not null && item.EffectNote.Contains(query, StringComparison.OrdinalIgnoreCase));

    private static SkipListRuleItemViewModel CreateUserSkipRow(
        UserSkipRule rule,
        SkipRuleScope scope,
        string scopeLabel,
        HashSet<PluginKey> hardBlockedSet,
        Dictionary<PluginKey, UserAllowOverride> allowByPlugin)
    {
        PluginKey? exactPlugin = null;
        if (rule.Match == SkipRuleMatchKind.Exact && PluginKey.TryParse(rule.Pattern, out var parsed))
        {
            exactPlugin = parsed;
        }

        var isHardBlocked = exactPlugin is { } plugin && hardBlockedSet.Contains(plugin);
        var isOverridden = exactPlugin is { } exactKey && allowByPlugin.ContainsKey(exactKey);

        string? effectNote = null;
        if (isHardBlocked)
        {
            effectNote = "Already protected as a Hard-Blocked Master";
        }
        else if (isOverridden)
        {
            effectNote = "Overridden by Tier 2 user allow override";
        }
        else if (rule.Match == SkipRuleMatchKind.Glob)
        {
            effectNote = "Filename-only * / ? glob match";
        }

        var reason = string.IsNullOrWhiteSpace(rule.Reason)
            ? $"User skip rule ({(rule.Match == SkipRuleMatchKind.Glob ? "wildcard glob" : "exact Plugin")})."
            : rule.Reason;

        return new SkipListRuleItemViewModel(
            tier: SkipListPrecedenceTier.UserSkipRule,
            badgeDecision: isOverridden ? SkipListDecision.AllowedByUserOverride : SkipListDecision.SkippedByUserRule,
            pattern: rule.Pattern,
            plugin: exactPlugin,
            matchKind: rule.Match,
            scope: scope,
            scopeLabel: scopeLabel,
            reason: reason,
            effectNote: effectNote,
            isOverriddenByUserAllow: isOverridden,
            canOverride: exactPlugin is not null && !isHardBlocked && !isOverridden,
            canRestoreDefault: isOverridden,
            canRemove: true);
    }

    private static string BuildAllowOverrideEffectNote(
        PluginKey plugin,
        Dictionary<PluginKey, BundledSkipRule> bundledByPlugin,
        IReadOnlyList<UserSkipRule> gameSkips,
        IReadOnlyList<UserSkipRule> globalSkips)
    {
        var targets = new List<string>(3);
        if (bundledByPlugin.ContainsKey(plugin))
        {
            targets.Add("bundled rule");
        }

        if (HasMatchingUserSkip(gameSkips, plugin.FileName))
        {
            targets.Add("game user skip rule");
        }

        if (HasMatchingUserSkip(globalSkips, plugin.FileName))
        {
            targets.Add("global user skip rule");
        }

        return targets.Count > 0
            ? $"Overrides {string.Join(" and ", targets)}"
            : "Active allow override (takes precedence over skip rules)";
    }

    private static bool HasMatchingUserSkip(IReadOnlyList<UserSkipRule> rules, string fileName)
    {
        foreach (var rule in rules)
        {
            if (rule.Match == SkipRuleMatchKind.Exact
                && string.Equals(rule.Pattern, fileName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (rule.Match == SkipRuleMatchKind.Glob
                && MatchesSimpleGlob(fileName, rule.Pattern))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesSimpleGlob(ReadOnlySpan<char> fileName, ReadOnlySpan<char> pattern)
    {
        var textIndex = 0;
        var patternIndex = 0;
        var lastStarPatternIndex = -1;
        var lastStarTextIndex = 0;

        while (textIndex < fileName.Length)
        {
            if (patternIndex < pattern.Length
                && (pattern[patternIndex] == '?'
                    || char.ToUpperInvariant(pattern[patternIndex]) == char.ToUpperInvariant(fileName[textIndex])))
            {
                textIndex++;
                patternIndex++;
            }
            else if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            {
                lastStarPatternIndex = patternIndex;
                lastStarTextIndex = textIndex;
                patternIndex++;
            }
            else if (lastStarPatternIndex >= 0)
            {
                patternIndex = lastStarPatternIndex + 1;
                lastStarTextIndex++;
                textIndex = lastStarTextIndex;
            }
            else
            {
                return false;
            }
        }

        while (patternIndex < pattern.Length && pattern[patternIndex] == '*')
        {
            patternIndex++;
        }

        return patternIndex == pattern.Length;
    }

    private void RaiseSkipListChanged() => SkipListChanged?.Invoke(this, EventArgs.Empty);
}
