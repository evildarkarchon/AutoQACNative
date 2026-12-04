using AutoQACNative.Core.Abstractions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace AutoQACNative.App.Services;

/// <summary>
/// Avalonia <see cref="TopLevel"/>-backed implementation of <see cref="ISkipListInteractionService"/>
/// presenting FluentAvalonia <see cref="FAContentDialog"/> confirmations for Skip List overrides,
/// user rule removals, and fail-closed corrupt <c>skiplist.json</c> resets.
/// </summary>
public sealed class AvaloniaSkipListInteractionService : ISkipListInteractionService
{
    private readonly Func<TopLevel?> _topLevelProvider;
    private readonly Action<bool>? _modalDialogStateChanged;

    public AvaloniaSkipListInteractionService(
        Func<TopLevel?> topLevelProvider,
        Action<bool>? modalDialogStateChanged = null)
    {
        _topLevelProvider = topLevelProvider ?? throw new ArgumentNullException(nameof(topLevelProvider));
        _modalDialogStateChanged = modalDialogStateChanged;
    }

    public AvaloniaSkipListInteractionService(
        Visual owner,
        Action<bool>? modalDialogStateChanged = null)
        : this(
            () => TopLevel.GetTopLevel(owner ?? throw new ArgumentNullException(nameof(owner))),
            modalDialogStateChanged)
    {
    }

    /// <summary>
    /// Optional test/host override for allow-override confirmation dialogs.
    /// Defaults to a FluentAvalonia <see cref="FAContentDialog"/>.
    /// </summary>
    public Func<SkipListOverrideConfirmationRequest, CancellationToken, Task<bool>>? OverrideConfirmationDialogPresenter { get; set; }

    /// <summary>
    /// Optional test/host override for user skip rule removal confirmation dialogs.
    /// Defaults to a FluentAvalonia <see cref="FAContentDialog"/>.
    /// </summary>
    public Func<SkipListRemoveRuleConfirmationRequest, CancellationToken, Task<bool>>? RemoveRuleConfirmationDialogPresenter { get; set; }

    /// <summary>
    /// Optional test/host override for corrupt <c>skiplist.json</c> reset confirmation dialogs.
    /// Defaults to a FluentAvalonia <see cref="FAContentDialog"/>.
    /// </summary>
    public Func<SkipListCorruptResetConfirmationRequest, CancellationToken, Task<SkipListCorruptResetConfirmationResult>>? CorruptResetConfirmationDialogPresenter { get; set; }

    public async Task<bool> ConfirmAllowOverrideAsync(
        SkipListOverrideConfirmationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        _modalDialogStateChanged?.Invoke(true);
        try
        {
            if (OverrideConfirmationDialogPresenter is { } presenter)
            {
                return await presenter(request, cancellationToken);
            }

            var dialog = BuildAllowOverrideDialog(request);
            var result = await ShowDialogAsync(dialog);
            return result == FAContentDialogResult.Primary;
        }
        finally
        {
            _modalDialogStateChanged?.Invoke(false);
        }
    }

    public async Task<bool> ConfirmRemoveSkipRuleAsync(
        SkipListRemoveRuleConfirmationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        _modalDialogStateChanged?.Invoke(true);
        try
        {
            if (RemoveRuleConfirmationDialogPresenter is { } presenter)
            {
                return await presenter(request, cancellationToken);
            }

            var dialog = BuildRemoveSkipRuleDialog(request);
            var result = await ShowDialogAsync(dialog);
            return result == FAContentDialogResult.Primary;
        }
        finally
        {
            _modalDialogStateChanged?.Invoke(false);
        }
    }

    public async Task<SkipListCorruptResetConfirmationResult> ConfirmCorruptResetAsync(
        SkipListCorruptResetConfirmationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        _modalDialogStateChanged?.Invoke(true);
        try
        {
            if (CorruptResetConfirmationDialogPresenter is { } presenter)
            {
                return await presenter(request, cancellationToken);
            }

            var dialog = BuildCorruptResetDialog(request, out var quarantineCheckBox);
            var result = await ShowDialogAsync(dialog);
            if (result != FAContentDialogResult.Primary)
            {
                return SkipListCorruptResetConfirmationResult.Cancelled;
            }

            return new SkipListCorruptResetConfirmationResult(
                Confirmed: true,
                QuarantineCorruptCopy: quarantineCheckBox.IsChecked != false);
        }
        finally
        {
            _modalDialogStateChanged?.Invoke(false);
        }
    }

    public static FAContentDialog BuildAllowOverrideDialog(SkipListOverrideConfirmationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new FAContentDialog
        {
            Title = $"Override Skip List for {request.Plugin.FileName}?",
            Content = BuildAllowOverrideDialogContent(request),
            PrimaryButtonText = "Allow Cleaning (Override)",
            CloseButtonText = "Keep Protected",
            DefaultButton = FAContentDialogButton.Close
        };
    }

    public static Control BuildAllowOverrideDialogContent(SkipListOverrideConfirmationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var stack = new StackPanel
        {
            Spacing = 10,
            MaxWidth = 480
        };

        stack.Children.Add(new TextBlock
        {
            Text = $"Add a per-Target Game allow override for '{request.Plugin.FileName}' in {request.TargetGameDisplayName}?",
            TextWrapping = TextWrapping.Wrap
        });

        var noticeLines = new List<string>
        {
            $"Protected by: {request.RuleSummary}",
            $"Why this rule exists: {request.RuleReason}"
        };

        if (!string.IsNullOrWhiteSpace(request.ProposedOverrideReason))
        {
            noticeLines.Add($"Your override note: {request.ProposedOverrideReason}");
        }

        stack.Children.Add(CreateDialogNoticeBlock(
            request.OverridesBundledRule ? "Bundled Safety Rule Explanation" : "Skip List Rule Explanation",
            noticeLines,
            Symbol.Warning,
            "StatusWarningBackgroundBrush",
            "StatusWarningBorderBrush",
            "StatusWarningForegroundBrush"));

        stack.Children.Add(new TextBlock
        {
            Text = "This override takes Tier 2 precedence over bundled and user skip rules. You can revert it anytime with one-click Restore default.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12
        });

        return stack;
    }

    public static FAContentDialog BuildRemoveSkipRuleDialog(SkipListRemoveRuleConfirmationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new FAContentDialog
        {
            Title = $"Remove Skip List Rule '{request.Pattern}'?",
            Content = BuildRemoveSkipRuleDialogContent(request),
            PrimaryButtonText = "Remove Rule",
            CloseButtonText = "Keep Rule",
            DefaultButton = FAContentDialogButton.Close
        };
    }

    public static Control BuildRemoveSkipRuleDialogContent(SkipListRemoveRuleConfirmationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var matchDescription = request.MatchKind == SkipRuleMatchKind.Glob
            ? "filename-only wildcard glob (* / ?)"
            : "exact Plugin filename";

        var stack = new StackPanel
        {
            Spacing = 10,
            MaxWidth = 480
        };

        stack.Children.Add(new TextBlock
        {
            Text = $"Remove the {request.ScopeDisplayName} {matchDescription} Skip List rule '{request.Pattern}'?",
            TextWrapping = TextWrapping.Wrap
        });

        var lines = new List<string>
        {
            "Matching Plugins will become eligible for automated cleaning unless protected by a Hard-Blocked Master or another Skip List rule."
        };

        if (!string.IsNullOrWhiteSpace(request.Reason))
        {
            lines.Insert(0, $"Rule rationale: {request.Reason}");
        }

        stack.Children.Add(CreateDialogNoticeBlock(
            "Protection Removal Notice",
            lines,
            Symbol.Warning,
            "StatusWarningBackgroundBrush",
            "StatusWarningBorderBrush",
            "StatusWarningForegroundBrush"));

        return stack;
    }

    public static FAContentDialog BuildCorruptResetDialog(
        SkipListCorruptResetConfirmationRequest request,
        out CheckBox quarantineCheckBox)
    {
        ArgumentNullException.ThrowIfNull(request);

        var content = BuildCorruptResetDialogContent(request, out quarantineCheckBox);

        return new FAContentDialog
        {
            Title = "Reset Corrupt skiplist.json?",
            Content = content,
            PrimaryButtonText = "Reset skiplist.json",
            CloseButtonText = "Cancel",
            DefaultButton = FAContentDialogButton.Close
        };
    }

    public static Control BuildCorruptResetDialogContent(
        SkipListCorruptResetConfirmationRequest request,
        out CheckBox quarantineCheckBox)
    {
        ArgumentNullException.ThrowIfNull(request);

        var stack = new StackPanel
        {
            Spacing = 10,
            MaxWidth = 480
        };

        stack.Children.Add(new TextBlock
        {
            Text = "Resetting writes a fresh schemaVersion 1 skiplist.json with no custom user rules or overrides, unblocking Dry Run and Live Clean. Hard-Blocked Masters and bundled Skip List rules always remain protected.",
            TextWrapping = TextWrapping.Wrap
        });

        stack.Children.Add(CreateDialogNoticeBlock(
            "Corrupt Configuration Details",
            [
                $"File: {request.FilePath}",
                $"Validation error: {request.CorruptReason}"
            ],
            Symbol.ErrorCircle,
            "StatusErrorBackgroundBrush",
            "StatusErrorBorderBrush",
            "StatusErrorForegroundBrush"));

        quarantineCheckBox = new CheckBox
        {
            Name = "QuarantineCorruptCopyCheckBox",
            IsChecked = true,
            Content = "Preserve a quarantined backup copy (skiplist.json.corrupt.<timestamp>) before resetting"
        };
        quarantineCheckBox.Classes.Add("hit-target");
        AutomationProperties.SetName(
            quarantineCheckBox,
            "Preserve a quarantined backup copy of the corrupt skiplist.json file before resetting");

        stack.Children.Add(quarantineCheckBox);
        return stack;
    }

    private Task<FAContentDialogResult> ShowDialogAsync(FAContentDialog dialog)
    {
        var topLevel = _topLevelProvider();
        return topLevel is not null
            ? dialog.ShowAsync(topLevel)
            : dialog.ShowAsync();
    }

    private static Border CreateDialogNoticeBlock(
        string heading,
        IReadOnlyList<string> lines,
        Symbol iconSymbol,
        string backgroundResourceKey,
        string borderResourceKey,
        string foregroundResourceKey)
    {
        var icon = new SymbolIcon
        {
            Symbol = iconSymbol,
            IconVariant = IconVariant.Filled,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center
        };
        icon[!SymbolIcon.ForegroundProperty] = new DynamicResourceExtension(foregroundResourceKey);
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);

        var headerText = new TextBlock
        {
            Text = heading,
            FontWeight = FontWeight.SemiBold,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        headerText[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(foregroundResourceKey);

        var headerRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { icon, headerText }
        };

        var body = new StackPanel
        {
            Spacing = 4,
            Children = { headerRow }
        };

        foreach (var line in lines)
        {
            var itemText = new TextBlock
            {
                Text = $"• {line}",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            };
            itemText[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(foregroundResourceKey);
            body.Children.Add(itemText);
        }

        var border = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 8),
            Child = body
        };
        border[!Border.BackgroundProperty] = new DynamicResourceExtension(backgroundResourceKey);
        border[!Border.BorderBrushProperty] = new DynamicResourceExtension(borderResourceKey);
        return border;
    }
}
