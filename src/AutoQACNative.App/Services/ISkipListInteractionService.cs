using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.App.Services;

/// <summary>
/// Parameters describing a confirmation-gated request to add a per-Target Game user <c>allow</c> override
/// that bypasses a bundled or user Skip List rule.
/// </summary>
public sealed record SkipListOverrideConfirmationRequest(
    TargetGame TargetGame,
    string TargetGameDisplayName,
    PluginKey Plugin,
    string RuleSummary,
    string RuleReason,
    bool OverridesBundledRule,
    bool OverridesUserSkipRule,
    string? MatchedUserSkipPattern = null,
    SkipRuleScope? MatchedUserSkipScope = null,
    string? ProposedOverrideReason = null);

/// <summary>
/// Parameters describing a confirmation-gated request to remove a user-defined Skip List rule.
/// </summary>
public sealed record SkipListRemoveRuleConfirmationRequest(
    string Pattern,
    SkipRuleScope Scope,
    string ScopeDisplayName,
    SkipRuleMatchKind MatchKind,
    string? Reason);

/// <summary>
/// Parameters describing a confirmation-gated request to reset a fail-closed corrupt <c>skiplist.json</c>.
/// </summary>
public sealed record SkipListCorruptResetConfirmationRequest(
    string FilePath,
    string CorruptReason);

/// <summary>
/// User confirmation outcome for resetting a corrupt <c>skiplist.json</c> file.
/// </summary>
public sealed record SkipListCorruptResetConfirmationResult(
    bool Confirmed,
    bool QuarantineCorruptCopy = true)
{
    public static SkipListCorruptResetConfirmationResult Cancelled { get; } = new(Confirmed: false, QuarantineCorruptCopy: true);
}

/// <summary>
/// UI interaction port isolating confirmation-gated Skip List overrides, user rule removals,
/// and fail-closed corrupt <c>skiplist.json</c> reset dialogs from <see cref="ViewModels.Pages.SkipListViewModel"/>.
/// </summary>
public interface ISkipListInteractionService
{
    Task<bool> ConfirmAllowOverrideAsync(
        SkipListOverrideConfirmationRequest request,
        CancellationToken cancellationToken = default);

    Task<bool> ConfirmRemoveSkipRuleAsync(
        SkipListRemoveRuleConfirmationRequest request,
        CancellationToken cancellationToken = default);

    Task<SkipListCorruptResetConfirmationResult> ConfirmCorruptResetAsync(
        SkipListCorruptResetConfirmationRequest request,
        CancellationToken cancellationToken = default);
}
