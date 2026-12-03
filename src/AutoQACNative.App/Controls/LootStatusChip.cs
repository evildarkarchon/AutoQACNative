using AutoQACNative.Core.Domain;
using Avalonia;
using FluentIcons.Common;

namespace AutoQACNative.App.Controls;

/// <summary>
/// Subdued outline-only advisory LOOT Cleaning Status chip (KnownDirty, KnownClean, Unknown).
/// Styled intentionally with low-chroma neutral outlines — never high-chroma warning fills.
/// </summary>
public sealed class LootStatusChip : StatusBadge
{
    public static readonly StyledProperty<LootCleaningStatus?> StatusProperty =
        AvaloniaProperty.Register<LootStatusChip, LootCleaningStatus?>(nameof(Status));

    public static readonly StyledProperty<LootUnknownReason?> UnknownReasonProperty =
        AvaloniaProperty.Register<LootStatusChip, LootUnknownReason?>(nameof(UnknownReason));

    public static readonly StyledProperty<bool> HideWhenUnsetProperty =
        AvaloniaProperty.Register<LootStatusChip, bool>(nameof(HideWhenUnset), true);

    static LootStatusChip()
    {
        StatusProperty.Changed.AddClassHandler<LootStatusChip>(static (chip, _) => chip.UpdatePresentation());
        UnknownReasonProperty.Changed.AddClassHandler<LootStatusChip>(static (chip, _) => chip.UpdatePresentation());
        HideWhenUnsetProperty.Changed.AddClassHandler<LootStatusChip>(static (chip, _) => chip.UpdatePresentation());
    }

    public LootStatusChip()
    {
        UpdatePresentation();
    }

    protected override Type StyleKeyOverride => typeof(StatusBadge);

    public LootCleaningStatus? Status
    {
        get => GetValue(StatusProperty);
        set => SetValue(StatusProperty, value);
    }

    public LootUnknownReason? UnknownReason
    {
        get => GetValue(UnknownReasonProperty);
        set => SetValue(UnknownReasonProperty, value);
    }

    public bool HideWhenUnset
    {
        get => GetValue(HideWhenUnsetProperty);
        set => SetValue(HideWhenUnsetProperty, value);
    }

    private void UpdatePresentation()
    {
        if (Status is not { } status)
        {
            IsVisible = !HideWhenUnset;
            ApplyPresentation(string.Empty, null, IconVariant.Regular, SemanticBadgeTone.AdvisoryLoot);
            return;
        }

        IsVisible = true;
        switch (status)
        {
            case LootCleaningStatus.KnownDirty:
                ApplyPresentation(
                    "LOOT: Dirty",
                    Symbol.Info,
                    IconVariant.Regular,
                    SemanticBadgeTone.AdvisoryLoot,
                    "Advisory LOOT Cleaning Status: Plugin matches a LOOT dirty entry.");
                break;

            case LootCleaningStatus.KnownClean:
                ApplyPresentation(
                    "LOOT: Clean",
                    Symbol.Checkmark,
                    IconVariant.Regular,
                    SemanticBadgeTone.AdvisoryLoot,
                    "Advisory LOOT Cleaning Status: Plugin matches a LOOT clean entry.");
                break;

            case LootCleaningStatus.Unknown:
                var unknownHelp = UnknownReason switch
                {
                    LootUnknownReason.NotInLoot =>
                        "Advisory LOOT Cleaning Status: Plugin filename is not listed in loaded LOOT metadata.",
                    LootUnknownReason.UnrecognizedCrc =>
                        "Advisory LOOT Cleaning Status: Plugin CRC-32 does not match any listed LOOT entry.",
                    LootUnknownReason.MetadataUnavailable =>
                        "Advisory LOOT Cleaning Status: LOOT metadata is unavailable.",
                    _ =>
                        "Advisory LOOT Cleaning Status: Unknown."
                };

                ApplyPresentation(
                    "LOOT: Unknown",
                    null,
                    IconVariant.Regular,
                    SemanticBadgeTone.AdvisoryLoot,
                    unknownHelp);
                break;

            default:
                ApplyPresentation("LOOT: Unknown", null, IconVariant.Regular, SemanticBadgeTone.AdvisoryLoot);
                break;
        }
    }
}
