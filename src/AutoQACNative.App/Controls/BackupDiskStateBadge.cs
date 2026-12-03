using AutoQACNative.Core.Abstractions;
using Avalonia;
using FluentIcons.Common;

namespace AutoQACNative.App.Controls;

/// <summary>
/// Colorblind-safe badge representing live Backup on-disk CRC-32 comparison states.
/// </summary>
public sealed class BackupDiskStateBadge : StatusBadge
{
    public static readonly StyledProperty<BackupDiskState?> DiskStateProperty =
        AvaloniaProperty.Register<BackupDiskStateBadge, BackupDiskState?>(nameof(DiskState));

    public static readonly StyledProperty<bool> HideWhenUnsetProperty =
        AvaloniaProperty.Register<BackupDiskStateBadge, bool>(nameof(HideWhenUnset), true);

    static BackupDiskStateBadge()
    {
        DiskStateProperty.Changed.AddClassHandler<BackupDiskStateBadge>(static (badge, _) => badge.UpdatePresentation());
        HideWhenUnsetProperty.Changed.AddClassHandler<BackupDiskStateBadge>(static (badge, _) => badge.UpdatePresentation());
    }

    public BackupDiskStateBadge()
    {
        UpdatePresentation();
    }

    protected override Type StyleKeyOverride => typeof(StatusBadge);

    public BackupDiskState? DiskState
    {
        get => GetValue(DiskStateProperty);
        set => SetValue(DiskStateProperty, value);
    }

    public bool HideWhenUnset
    {
        get => GetValue(HideWhenUnsetProperty);
        set => SetValue(HideWhenUnsetProperty, value);
    }

    private void UpdatePresentation()
    {
        if (DiskState is not { } state)
        {
            IsVisible = !HideWhenUnset;
            ApplyPresentation(string.Empty, null, IconVariant.Regular, SemanticBadgeTone.Muted);
            return;
        }

        IsVisible = true;
        switch (state)
        {
            case BackupDiskState.MatchesPreClean:
                ApplyPresentation(
                    "Matches Pre-Clean",
                    Symbol.Checkmark,
                    IconVariant.Regular,
                    SemanticBadgeTone.Success,
                    "Plugin on disk matches the preserved pre-clean Backup CRC-32.");
                break;

            case BackupDiskState.MatchesPostClean:
                ApplyPresentation(
                    "Matches Post-Clean",
                    Symbol.Info,
                    IconVariant.Regular,
                    SemanticBadgeTone.DryRun,
                    "Plugin on disk matches the post-clean CRC-32 recorded by this Backup run.");
                break;

            case BackupDiskState.Crc32Drift:
                ApplyPresentation(
                    "CRC-32 Drift",
                    Symbol.Warning,
                    IconVariant.Filled,
                    SemanticBadgeTone.Warning,
                    "Plugin on disk differs from both pre-clean and post-clean Backup CRC-32 checksums.");
                break;

            case BackupDiskState.FileMissing:
                ApplyPresentation(
                    "File Missing",
                    Symbol.ErrorCircle,
                    IconVariant.Filled,
                    SemanticBadgeTone.Error,
                    "Backed-up Plugin file is currently missing from the active Data/ directory.");
                break;

            default:
                ApplyPresentation(state.ToString(), Symbol.Info, IconVariant.Regular, SemanticBadgeTone.Neutral);
                break;
        }
    }
}
