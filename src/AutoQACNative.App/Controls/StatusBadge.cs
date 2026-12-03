using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using FluentIcons.Common;

namespace AutoQACNative.App.Controls;

/// <summary>
/// Reusable WCAG AA (>= 4.5:1) colorblind-safe icon + text label badge primitive.
/// Never relies on color alone and collapses cleanly to SystemColor* + 1px borders in High Contrast.
/// </summary>
[PseudoClasses(
    ":success",
    ":dryrun",
    ":neutral",
    ":muted",
    ":error",
    ":warning",
    ":liveactive",
    ":commitlock",
    ":advisoryloot",
    ":outline-error",
    ":outline-warning",
    ":has-icon",
    ":no-icon")]
public class StatusBadge : TemplatedControl
{
    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<StatusBadge, string>(nameof(Label), string.Empty);

    public static readonly StyledProperty<Symbol?> IconSymbolProperty =
        AvaloniaProperty.Register<StatusBadge, Symbol?>(nameof(IconSymbol));

    public static readonly StyledProperty<IconVariant> IconVariantProperty =
        AvaloniaProperty.Register<StatusBadge, IconVariant>(nameof(IconVariant), IconVariant.Regular);

    public static readonly StyledProperty<SemanticBadgeTone> ToneProperty =
        AvaloniaProperty.Register<StatusBadge, SemanticBadgeTone>(nameof(Tone), SemanticBadgeTone.Neutral);

    public static readonly StyledProperty<string?> AccessibleDescriptionProperty =
        AvaloniaProperty.Register<StatusBadge, string?>(nameof(AccessibleDescription));

    public static readonly DirectProperty<StatusBadge, bool> HasIconProperty =
        AvaloniaProperty.RegisterDirect<StatusBadge, bool>(
            nameof(HasIcon),
            static badge => badge.HasIcon);

    public static readonly DirectProperty<StatusBadge, Symbol> ResolvedIconSymbolProperty =
        AvaloniaProperty.RegisterDirect<StatusBadge, Symbol>(
            nameof(ResolvedIconSymbol),
            static badge => badge.ResolvedIconSymbol);

    private bool _hasIcon;
    private Symbol _resolvedIconSymbol = Symbol.Info;

    static StatusBadge()
    {
        LabelProperty.Changed.AddClassHandler<StatusBadge>(static (badge, _) => badge.SyncAutomation());
        AccessibleDescriptionProperty.Changed.AddClassHandler<StatusBadge>(static (badge, _) => badge.SyncAutomation());
        IconSymbolProperty.Changed.AddClassHandler<StatusBadge>(static (badge, _) => badge.SyncIconState());
        ToneProperty.Changed.AddClassHandler<StatusBadge>(static (badge, _) => badge.SyncTonePseudoClasses());
    }

    public StatusBadge()
    {
        SyncTonePseudoClasses();
        SyncIconState();
        SyncAutomation();
    }

    public string Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public Symbol? IconSymbol
    {
        get => GetValue(IconSymbolProperty);
        set => SetValue(IconSymbolProperty, value);
    }

    public IconVariant IconVariant
    {
        get => GetValue(IconVariantProperty);
        set => SetValue(IconVariantProperty, value);
    }

    public SemanticBadgeTone Tone
    {
        get => GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    public string? AccessibleDescription
    {
        get => GetValue(AccessibleDescriptionProperty);
        set => SetValue(AccessibleDescriptionProperty, value);
    }

    public bool HasIcon
    {
        get => _hasIcon;
        private set => SetAndRaise(HasIconProperty, ref _hasIcon, value);
    }

    public Symbol ResolvedIconSymbol
    {
        get => _resolvedIconSymbol;
        private set => SetAndRaise(ResolvedIconSymbolProperty, ref _resolvedIconSymbol, value);
    }

    protected void ApplyPresentation(
        string label,
        Symbol? symbol,
        IconVariant iconVariant,
        SemanticBadgeTone tone,
        string? accessibleDescription = null)
    {
        Label = label;
        IconSymbol = symbol;
        IconVariant = iconVariant;
        Tone = tone;
        AccessibleDescription = accessibleDescription;
    }

    private void SyncIconState()
    {
        var symbol = IconSymbol;
        HasIcon = symbol.HasValue;
        ResolvedIconSymbol = symbol ?? Symbol.Info;

        PseudoClasses.Set(":has-icon", HasIcon);
        PseudoClasses.Set(":no-icon", !HasIcon);
    }

    private void SyncTonePseudoClasses()
    {
        var tone = Tone;
        PseudoClasses.Set(":success", tone == SemanticBadgeTone.Success);
        PseudoClasses.Set(":dryrun", tone == SemanticBadgeTone.DryRun);
        PseudoClasses.Set(":neutral", tone == SemanticBadgeTone.Neutral);
        PseudoClasses.Set(":muted", tone == SemanticBadgeTone.Muted);
        PseudoClasses.Set(":error", tone == SemanticBadgeTone.Error);
        PseudoClasses.Set(":warning", tone == SemanticBadgeTone.Warning);
        PseudoClasses.Set(":liveactive", tone == SemanticBadgeTone.LiveActive);
        PseudoClasses.Set(":commitlock", tone == SemanticBadgeTone.CommitLock);
        PseudoClasses.Set(":advisoryloot", tone == SemanticBadgeTone.AdvisoryLoot);
        PseudoClasses.Set(":outline-error", tone == SemanticBadgeTone.OutlineError);
        PseudoClasses.Set(":outline-warning", tone == SemanticBadgeTone.OutlineWarning);
    }

    private void SyncAutomation()
    {
        AutomationProperties.SetName(this, Label);

        if (!string.IsNullOrWhiteSpace(AccessibleDescription))
        {
            AutomationProperties.SetHelpText(this, AccessibleDescription);
        }
        else
        {
            ClearValue(AutomationProperties.HelpTextProperty);
        }
    }
}
