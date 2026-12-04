using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Canonical 4-level Skip List protection precedence tiers (1 = highest priority, 4 = lowest priority).
/// </summary>
public enum SkipListPrecedenceTier
{
    HardBlockedMaster = 1,
    UserAllowOverride = 2,
    UserSkipRule = 3,
    BundledSkipRule = 4
}

/// <summary>
/// Filter categories for narrowing the Skip List precedence table.
/// </summary>
public enum SkipListFilterKind
{
    All = 0,
    HardBlocked = 1,
    Overrides = 2,
    UserSkipRules = 3,
    BundledRules = 4
}

/// <summary>
/// Rule authoring mode in the Skip List composer.
/// </summary>
public enum SkipListRuleInputKind
{
    UserSkipRule = 0,
    UserAllowOverride = 1
}

/// <summary>
/// Display row representing a single entry in the 4-level Skip List precedence table:
/// Hard-Blocked Master &gt; user allow &gt; user skip &gt; bundled skip.
/// </summary>
public sealed partial class SkipListRuleItemViewModel : ObservableObject
{
    public SkipListRuleItemViewModel(
        SkipListPrecedenceTier tier,
        SkipListDecision badgeDecision,
        string pattern,
        PluginKey? plugin,
        SkipRuleMatchKind matchKind,
        SkipRuleScope? scope,
        string scopeLabel,
        string reason,
        string? effectNote,
        bool isOverriddenByUserAllow,
        bool canOverride,
        bool canRestoreDefault,
        bool canRemove)
    {
        Tier = tier;
        BadgeDecision = badgeDecision;
        Pattern = pattern;
        Plugin = plugin;
        MatchKind = matchKind;
        Scope = scope;
        ScopeLabel = scopeLabel;
        Reason = reason;
        EffectNote = effectNote;
        IsOverriddenByUserAllow = isOverriddenByUserAllow;
        CanOverride = canOverride;
        CanRestoreDefault = canRestoreDefault;
        CanRemove = canRemove;
    }

    public SkipListPrecedenceTier Tier { get; }

    public int PrecedenceRank => (int)Tier;

    public string PrecedenceLabel => Tier switch
    {
        SkipListPrecedenceTier.HardBlockedMaster => "Tier 1 · Hard-Blocked",
        SkipListPrecedenceTier.UserAllowOverride => "Tier 2 · User Allow",
        SkipListPrecedenceTier.UserSkipRule => "Tier 3 · User Skip",
        SkipListPrecedenceTier.BundledSkipRule => "Tier 4 · Bundled Skip",
        _ => string.Empty
    };

    public SkipListDecision BadgeDecision { get; }

    public string Pattern { get; }

    public PluginKey? Plugin { get; }

    public SkipRuleMatchKind MatchKind { get; }

    public string MatchKindLabel => MatchKind == SkipRuleMatchKind.Glob ? "Glob (* / ?)" : "Exact";

    public SkipRuleScope? Scope { get; }

    public string ScopeLabel { get; }

    public string Reason { get; }

    public string? EffectNote { get; }

    public bool HasEffectNote => !string.IsNullOrWhiteSpace(EffectNote);

    public bool IsOverriddenByUserAllow { get; }

    /// <summary>
    /// Subdued styling via accessible secondary text brush (never low Opacity) when a lower-precedence rule
    /// is currently bypassed by an active Tier 2 user allow override.
    /// </summary>
    public bool IsSubduedRow => IsOverriddenByUserAllow;

    public bool IsHardBlocked => Tier == SkipListPrecedenceTier.HardBlockedMaster;

    public bool CanOverride { get; }

    public bool CanRestoreDefault { get; }

    public bool CanRemove { get; }

    public string RowAutomationName
    {
        get
        {
            var status = BadgeDecision switch
            {
                SkipListDecision.HardBlockedMaster => "Hard-Blocked Master, non-overridable",
                SkipListDecision.AllowedByUserOverride => "User allow override active",
                SkipListDecision.SkippedByUserRule => IsOverriddenByUserAllow
                    ? "User Skip List rule, overridden by active user allow"
                    : "User Skip List rule",
                SkipListDecision.SkippedByBundledRule => IsOverriddenByUserAllow
                    ? "Bundled Skip List rule, overridden by active user allow"
                    : "Bundled Skip List rule",
                _ => "Cleanable"
            };

            return $"{Pattern}, {PrecedenceLabel}, {status}, {MatchKindLabel}, {ScopeLabel}. {Reason}";
        }
    }
}
