using AutoQACNative.Core.Domain;
using Avalonia;
using FluentIcons.Common;

namespace AutoQACNative.App.Controls;

/// <summary>
/// Colorblind-safe badge covering all 7 canonical Cleaning Report statuses and live run states
/// (Queued, Cleaning…, Committing…).
/// </summary>
public sealed class CleaningStatusBadge : StatusBadge
{
    public static readonly StyledProperty<CleaningStatus?> StatusProperty =
        AvaloniaProperty.Register<CleaningStatusBadge, CleaningStatus?>(nameof(Status));

    public static readonly StyledProperty<CleaningLiveState> LiveStateProperty =
        AvaloniaProperty.Register<CleaningStatusBadge, CleaningLiveState>(nameof(LiveState), CleaningLiveState.None);

    public static readonly StyledProperty<bool> HideWhenUnsetProperty =
        AvaloniaProperty.Register<CleaningStatusBadge, bool>(nameof(HideWhenUnset), true);

    static CleaningStatusBadge()
    {
        StatusProperty.Changed.AddClassHandler<CleaningStatusBadge>(static (badge, _) => badge.UpdatePresentation());
        LiveStateProperty.Changed.AddClassHandler<CleaningStatusBadge>(static (badge, _) => badge.UpdatePresentation());
        HideWhenUnsetProperty.Changed.AddClassHandler<CleaningStatusBadge>(static (badge, _) => badge.UpdatePresentation());
    }

    public CleaningStatusBadge()
    {
        UpdatePresentation();
    }

    protected override Type StyleKeyOverride => typeof(StatusBadge);

    public CleaningStatus? Status
    {
        get => GetValue(StatusProperty);
        set => SetValue(StatusProperty, value);
    }

    public CleaningLiveState LiveState
    {
        get => GetValue(LiveStateProperty);
        set => SetValue(LiveStateProperty, value);
    }

    public bool HideWhenUnset
    {
        get => GetValue(HideWhenUnsetProperty);
        set => SetValue(HideWhenUnsetProperty, value);
    }

    private void UpdatePresentation()
    {
        switch (LiveState)
        {
            case CleaningLiveState.Queued:
                IsVisible = true;
                ApplyPresentation("Queued", Symbol.Clock, IconVariant.Regular, SemanticBadgeTone.Neutral);
                return;
            case CleaningLiveState.Cleaning:
                IsVisible = true;
                ApplyPresentation("Cleaning…", Symbol.ArrowSync, IconVariant.Regular, SemanticBadgeTone.LiveActive);
                return;
            case CleaningLiveState.Committing:
                IsVisible = true;
                ApplyPresentation(
                    "Committing…",
                    Symbol.LockClosed,
                    IconVariant.Filled,
                    SemanticBadgeTone.CommitLock,
                    "Committing cleaned Plugin atomically; cancellation waits until commit completes.");
                return;
        }

        if (Status is not { } status)
        {
            IsVisible = !HideWhenUnset;
            ApplyPresentation(string.Empty, null, IconVariant.Regular, SemanticBadgeTone.Muted);
            return;
        }

        IsVisible = true;
        switch (status)
        {
            case CleaningStatus.Cleaned:
                ApplyPresentation("Cleaned", Symbol.CheckmarkCircle, IconVariant.Filled, SemanticBadgeTone.Success);
                break;
            case CleaningStatus.WouldClean:
                ApplyPresentation("Would Clean", Symbol.Beaker, IconVariant.Filled, SemanticBadgeTone.DryRun);
                break;
            case CleaningStatus.AlreadyClean:
                ApplyPresentation("Already Clean", Symbol.CheckmarkCircle, IconVariant.Regular, SemanticBadgeTone.Neutral);
                break;
            case CleaningStatus.Skipped:
                ApplyPresentation("Skipped", Symbol.SubtractCircle, IconVariant.Regular, SemanticBadgeTone.Muted);
                break;
            case CleaningStatus.Failed:
                ApplyPresentation("Failed", Symbol.ErrorCircle, IconVariant.Filled, SemanticBadgeTone.Error);
                break;
            case CleaningStatus.Cancelled:
                ApplyPresentation("Cancelled", Symbol.DismissCircle, IconVariant.Filled, SemanticBadgeTone.Warning);
                break;
            case CleaningStatus.NotRun:
                ApplyPresentation("Not Run", Symbol.Circle, IconVariant.Regular, SemanticBadgeTone.Muted);
                break;
            default:
                ApplyPresentation(status.ToString(), Symbol.Circle, IconVariant.Regular, SemanticBadgeTone.Muted);
                break;
        }
    }
}
