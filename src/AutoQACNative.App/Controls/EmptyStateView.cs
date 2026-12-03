using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using FluentIcons.Common;

namespace AutoQACNative.App.Controls;

/// <summary>
/// Standardized empty state view shared across all 5 Split Workbench views:
/// 40-DIP muted Fluent icon, HeadingLevel=2 title, concise explanation, and a single primary CTA button.
/// </summary>
public sealed class EmptyStateView : TemplatedControl
{
    public static readonly StyledProperty<Symbol> IconSymbolProperty =
        AvaloniaProperty.Register<EmptyStateView, Symbol>(nameof(IconSymbol), Symbol.Info);

    public static readonly StyledProperty<IconVariant> IconVariantProperty =
        AvaloniaProperty.Register<EmptyStateView, IconVariant>(nameof(IconVariant), IconVariant.Regular);

    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<EmptyStateView, string>(nameof(Title), string.Empty);

    public static readonly StyledProperty<string> DescriptionProperty =
        AvaloniaProperty.Register<EmptyStateView, string>(nameof(Description), string.Empty);

    public static readonly StyledProperty<string?> ActionTextProperty =
        AvaloniaProperty.Register<EmptyStateView, string?>(nameof(ActionText));

    public static readonly StyledProperty<ICommand?> ActionCommandProperty =
        AvaloniaProperty.Register<EmptyStateView, ICommand?>(nameof(ActionCommand));

    public static readonly StyledProperty<object?> ActionCommandParameterProperty =
        AvaloniaProperty.Register<EmptyStateView, object?>(nameof(ActionCommandParameter));

    public static readonly StyledProperty<string?> ActionToolTipProperty =
        AvaloniaProperty.Register<EmptyStateView, string?>(nameof(ActionToolTip));

    public static readonly DirectProperty<EmptyStateView, bool> HasActionProperty =
        AvaloniaProperty.RegisterDirect<EmptyStateView, bool>(
            nameof(HasAction),
            static view => view.HasAction);

    public static readonly DirectProperty<EmptyStateView, bool> HasDescriptionProperty =
        AvaloniaProperty.RegisterDirect<EmptyStateView, bool>(
            nameof(HasDescription),
            static view => view.HasDescription);

    private bool _hasAction;
    private bool _hasDescription;
    private Button? _actionButton;

    static EmptyStateView()
    {
        ActionTextProperty.Changed.AddClassHandler<EmptyStateView>(static (view, _) => view.UpdateFlags());
        DescriptionProperty.Changed.AddClassHandler<EmptyStateView>(static (view, _) => view.UpdateFlags());
    }

    public EmptyStateView()
    {
        UpdateFlags();
    }

    public event EventHandler<RoutedEventArgs>? ActionClick;

    public Symbol IconSymbol
    {
        get => GetValue(IconSymbolProperty);
        set => SetValue(IconSymbolProperty, value);
    }

    public IconVariant IconVariant
    {
        get => GetValue(IconVariantProperty);
        set => SetValue(IconVariantProperty, value);
    }

    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Description
    {
        get => GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public string? ActionText
    {
        get => GetValue(ActionTextProperty);
        set => SetValue(ActionTextProperty, value);
    }

    public ICommand? ActionCommand
    {
        get => GetValue(ActionCommandProperty);
        set => SetValue(ActionCommandProperty, value);
    }

    public object? ActionCommandParameter
    {
        get => GetValue(ActionCommandParameterProperty);
        set => SetValue(ActionCommandParameterProperty, value);
    }

    public string? ActionToolTip
    {
        get => GetValue(ActionToolTipProperty);
        set => SetValue(ActionToolTipProperty, value);
    }

    public bool HasAction
    {
        get => _hasAction;
        private set => SetAndRaise(HasActionProperty, ref _hasAction, value);
    }

    public bool HasDescription
    {
        get => _hasDescription;
        private set => SetAndRaise(HasDescriptionProperty, ref _hasDescription, value);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        if (_actionButton is not null)
        {
            _actionButton.Click -= OnActionButtonClick;
        }

        _actionButton = e.NameScope.Find<Button>("PART_ActionButton");
        if (_actionButton is not null)
        {
            _actionButton.Click += OnActionButtonClick;
        }
    }

    private void OnActionButtonClick(object? sender, RoutedEventArgs e)
        => ActionClick?.Invoke(this, e);

    private void UpdateFlags()
    {
        HasAction = !string.IsNullOrWhiteSpace(ActionText);
        HasDescription = !string.IsNullOrWhiteSpace(Description);
    }
}
