using Avalonia;
using FluentIcons.Common;

namespace AutoQACNative.App.Controls;

/// <summary>
/// Orthogonal amber triangle pill surfacing non-fatal Cleaning Report warning counts
/// alongside any CleaningStatusBadge.
/// </summary>
public sealed class WarningsPill : StatusBadge
{
    public static readonly StyledProperty<int> WarningCountProperty =
        AvaloniaProperty.Register<WarningsPill, int>(nameof(WarningCount), 0);

    public static readonly StyledProperty<bool> HideWhenZeroProperty =
        AvaloniaProperty.Register<WarningsPill, bool>(nameof(HideWhenZero), true);

    static WarningsPill()
    {
        WarningCountProperty.Changed.AddClassHandler<WarningsPill>(static (pill, _) => pill.UpdatePresentation());
        HideWhenZeroProperty.Changed.AddClassHandler<WarningsPill>(static (pill, _) => pill.UpdatePresentation());
    }

    public WarningsPill()
    {
        UpdatePresentation();
    }

    protected override Type StyleKeyOverride => typeof(StatusBadge);

    public int WarningCount
    {
        get => GetValue(WarningCountProperty);
        set => SetValue(WarningCountProperty, value);
    }

    public bool HideWhenZero
    {
        get => GetValue(HideWhenZeroProperty);
        set => SetValue(HideWhenZeroProperty, value);
    }

    private void UpdatePresentation()
    {
        var count = Math.Max(0, WarningCount);
        IsVisible = !HideWhenZero || count > 0;

        var label = count == 1 ? "1 warning" : $"{count} warnings";
        ApplyPresentation(
            label,
            Symbol.Warning,
            IconVariant.Filled,
            SemanticBadgeTone.Warning,
            count > 0 ? $"Cleaning Report recorded {label}." : null);
    }
}
