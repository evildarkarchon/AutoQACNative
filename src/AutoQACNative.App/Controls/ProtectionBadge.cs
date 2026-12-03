using AutoQACNative.Core.Abstractions;
using Avalonia;
using FluentIcons.Common;

namespace AutoQACNative.App.Controls;

/// <summary>
/// Colorblind-safe badge displaying Hard-Blocked Master, Skip List (Bundled / User),
/// or Override Active protection states without ever using low Opacity.
/// </summary>
public sealed class ProtectionBadge : StatusBadge
{
    public static readonly StyledProperty<SkipListDecision> DecisionProperty =
        AvaloniaProperty.Register<ProtectionBadge, SkipListDecision>(nameof(Decision), SkipListDecision.Cleanable);

    public static readonly StyledProperty<bool> HideWhenCleanableProperty =
        AvaloniaProperty.Register<ProtectionBadge, bool>(nameof(HideWhenCleanable), true);

    static ProtectionBadge()
    {
        DecisionProperty.Changed.AddClassHandler<ProtectionBadge>(static (badge, _) => badge.UpdatePresentation());
        HideWhenCleanableProperty.Changed.AddClassHandler<ProtectionBadge>(static (badge, _) => badge.UpdatePresentation());
    }

    public ProtectionBadge()
    {
        UpdatePresentation();
    }

    protected override Type StyleKeyOverride => typeof(StatusBadge);

    public SkipListDecision Decision
    {
        get => GetValue(DecisionProperty);
        set => SetValue(DecisionProperty, value);
    }

    public bool HideWhenCleanable
    {
        get => GetValue(HideWhenCleanableProperty);
        set => SetValue(HideWhenCleanableProperty, value);
    }

    private void UpdatePresentation()
    {
        switch (Decision)
        {
            case SkipListDecision.HardBlockedMaster:
                IsVisible = true;
                ApplyPresentation(
                    "Hard-Blocked",
                    Symbol.ShieldProhibited,
                    IconVariant.Filled,
                    SemanticBadgeTone.OutlineError,
                    "Hard-Blocked Master permanently barred from automated cleaning.");
                break;

            case SkipListDecision.SkippedByBundledRule:
                IsVisible = true;
                ApplyPresentation(
                    "Skip List (Bundled)",
                    Symbol.Prohibited,
                    IconVariant.Regular,
                    SemanticBadgeTone.Muted,
                    "Excluded from automated cleaning by a bundled Skip List rule.");
                break;

            case SkipListDecision.SkippedByUserRule:
                IsVisible = true;
                ApplyPresentation(
                    "Skip List (User)",
                    Symbol.Prohibited,
                    IconVariant.Regular,
                    SemanticBadgeTone.Muted,
                    "Excluded from automated cleaning by a user Skip List rule.");
                break;

            case SkipListDecision.AllowedByUserOverride:
                IsVisible = true;
                ApplyPresentation(
                    "Override Active",
                    Symbol.ShieldTask,
                    IconVariant.Filled,
                    SemanticBadgeTone.OutlineWarning,
                    "User allow override is active for this Skip List Plugin.");
                break;

            default:
                IsVisible = !HideWhenCleanable;
                ApplyPresentation(string.Empty, null, IconVariant.Regular, SemanticBadgeTone.Muted);
                break;
        }
    }
}
