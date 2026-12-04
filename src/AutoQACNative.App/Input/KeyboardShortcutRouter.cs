using AutoQACNative.App.Accessibility;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace AutoQACNative.App.Input;

/// <summary>
/// Implements the Split Workbench keyboard shortcut contract:
/// <c>Ctrl+1</c>–<c>Ctrl+5</c>, <c>F6</c>/<c>Shift+F6</c>, <c>Ctrl+L</c>, <c>Ctrl+F</c>, <c>F5</c>,
/// <c>Ctrl+Shift+D</c> (Dry Run only), hierarchical <c>Esc</c> (never cancelling active runs),
/// and explicitly no Live Clean hotkey.
/// </summary>
public sealed class KeyboardShortcutRouter : IKeyboardShortcutRouter
{
    private static readonly IReadOnlyList<KeyboardShortcutDescriptor> Shortcuts =
    [
        CreateDescriptor(ShortcutAction.SwitchToClean, Key.D1, KeyModifiers.Control, "Switch to Clean view"),
        CreateDescriptor(ShortcutAction.SwitchToReport, Key.D2, KeyModifiers.Control, "Switch to Report view"),
        CreateDescriptor(ShortcutAction.SwitchToBackups, Key.D3, KeyModifiers.Control, "Switch to Backups view"),
        CreateDescriptor(ShortcutAction.SwitchToSkipList, Key.D4, KeyModifiers.Control, "Switch to Skip List view"),
        CreateDescriptor(ShortcutAction.SwitchToSettings, Key.D5, KeyModifiers.Control, "Switch to Settings view"),
        CreateDescriptor(ShortcutAction.CycleLandmarkForward, Key.F6, KeyModifiers.None, "Next workbench landmark"),
        CreateDescriptor(ShortcutAction.CycleLandmarkBackward, Key.F6, KeyModifiers.Shift, "Previous workbench landmark"),
        CreateDescriptor(ShortcutAction.ToggleLiveLogDrawer, Key.L, KeyModifiers.Control, "Toggle Live Log Drawer"),
        CreateDescriptor(ShortcutAction.FocusActiveSearch, Key.F, KeyModifiers.Control, "Focus active search"),
        CreateDescriptor(ShortcutAction.RefreshActiveView, Key.F5, KeyModifiers.None, "Refresh active view"),
        CreateDescriptor(ShortcutAction.StartDryRun, Key.D, KeyModifiers.Control | KeyModifiers.Shift, "Start Dry Run"),
        CreateDescriptor(ShortcutAction.DismissPopover, Key.Escape, KeyModifiers.None, "Dismiss active layer or clear search")
    ];

    public IReadOnlyList<KeyboardShortcutDescriptor> RegisteredShortcuts => Shortcuts;

    public ShortcutAction ResolveAction(Key key, KeyModifiers modifiers, KeyboardShortcutContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Hierarchical Escape: Popover -> Modal Dialog -> Drawer/Inspector -> Search/Selection.
        // NEVER cancels an active Dry Run or live Clean.
        if (key == Key.Escape && modifiers == KeyModifiers.None)
        {
            if (context.IsPopoverOpen)
            {
                return ShortcutAction.DismissPopover;
            }

            if (context.IsModalDialogOpen)
            {
                return ShortcutAction.DismissDialog;
            }

            if (context.IsTextInputFocused && context.HasClearableSearchOrSelection)
            {
                return ShortcutAction.ClearSearchOrSelection;
            }

            if (context.IsDrawerOrInspectorDismissible)
            {
                return ShortcutAction.DismissDrawerOrInspector;
            }

            if (context.HasClearableSearchOrSelection)
            {
                return ShortcutAction.ClearSearchOrSelection;
            }

            return ShortcutAction.None;
        }

        // Modal dialogs trap keyboard interaction; block background navigation/execution shortcuts.
        if (context.IsModalDialogOpen)
        {
            return ShortcutAction.None;
        }

        // Exact modifier matching guarantees AltGr (Ctrl+Alt) and other typing chords are never stolen.
        if (modifiers == KeyModifiers.None)
        {
            return key switch
            {
                Key.F5 => ShortcutAction.RefreshActiveView,
                Key.F6 => ShortcutAction.CycleLandmarkForward,
                _ => ShortcutAction.None
            };
        }

        if (modifiers == KeyModifiers.Shift)
        {
            return key == Key.F6
                ? ShortcutAction.CycleLandmarkBackward
                : ShortcutAction.None;
        }

        if (modifiers == KeyModifiers.Control)
        {
            return key switch
            {
                Key.D1 or Key.NumPad1 => ShortcutAction.SwitchToClean,
                Key.D2 or Key.NumPad2 => ShortcutAction.SwitchToReport,
                Key.D3 or Key.NumPad3 => ShortcutAction.SwitchToBackups,
                Key.D4 or Key.NumPad4 => ShortcutAction.SwitchToSkipList,
                Key.D5 or Key.NumPad5 => ShortcutAction.SwitchToSettings,
                Key.L => ShortcutAction.ToggleLiveLogDrawer,
                Key.F => ShortcutAction.FocusActiveSearch,
                _ => ShortcutAction.None
            };
        }

        if (modifiers == (KeyModifiers.Control | KeyModifiers.Shift) && key == Key.D)
        {
            // Dry Run hotkey is strictly blocked during active runs, when Dry Run is unavailable, or while typing in a text input.
            if (context.IsRunActive || !context.CanStartDryRun || context.IsTextInputFocused)
            {
                return ShortcutAction.None;
            }

            return ShortcutAction.StartDryRun;
        }

        return ShortcutAction.None;
    }

    public ShortcutDispatchResult HandleKeyDown(
        Key key,
        KeyModifiers modifiers,
        KeyboardShortcutContext context,
        KeyboardShortcutHandlers handlers)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(handlers);

        var action = ResolveAction(key, modifiers, context);
        if (action == ShortcutAction.None)
        {
            return ShortcutDispatchResult.Unhandled;
        }

        var handled = action switch
        {
            ShortcutAction.SwitchToClean => handlers.SwitchView?.Invoke(WorkbenchShortcutView.Clean) ?? false,
            ShortcutAction.SwitchToReport => handlers.SwitchView?.Invoke(WorkbenchShortcutView.Report) ?? false,
            ShortcutAction.SwitchToBackups => handlers.SwitchView?.Invoke(WorkbenchShortcutView.Backups) ?? false,
            ShortcutAction.SwitchToSkipList => handlers.SwitchView?.Invoke(WorkbenchShortcutView.SkipList) ?? false,
            ShortcutAction.SwitchToSettings => handlers.SwitchView?.Invoke(WorkbenchShortcutView.Settings) ?? false,
            ShortcutAction.CycleLandmarkForward => handlers.CycleLandmark?.Invoke(true) ?? false,
            ShortcutAction.CycleLandmarkBackward => handlers.CycleLandmark?.Invoke(false) ?? false,
            ShortcutAction.ToggleLiveLogDrawer => handlers.ToggleLiveLogDrawer?.Invoke() ?? false,
            ShortcutAction.FocusActiveSearch => handlers.FocusActiveSearch?.Invoke() ?? false,
            ShortcutAction.RefreshActiveView => handlers.RefreshActiveView?.Invoke() ?? false,
            ShortcutAction.StartDryRun => handlers.StartDryRun?.Invoke() ?? false,
            ShortcutAction.DismissPopover => handlers.ClosePopover?.Invoke() ?? false,
            ShortcutAction.DismissDialog => handlers.CloseDialog?.Invoke() ?? false,
            ShortcutAction.DismissDrawerOrInspector => handlers.CloseDrawerOrInspector?.Invoke() ?? false,
            ShortcutAction.ClearSearchOrSelection => handlers.ClearSearchOrSelection?.Invoke() ?? false,
            _ => false
        };

        return new ShortcutDispatchResult(action, handled);
    }

    public ShortcutDispatchResult HandleKeyDown(
        KeyEventArgs args,
        KeyboardShortcutContext context,
        KeyboardShortcutHandlers handlers)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(handlers);

        if (args.Handled)
        {
            return ShortcutDispatchResult.Unhandled;
        }

        var effectiveContext = context.IsTextInputFocused || !IsTextInputElement(args.Source)
            ? context
            : context with { IsTextInputFocused = true };

        var result = HandleKeyDown(args.Key, args.KeyModifiers, effectiveContext, handlers);
        if (result.Handled)
        {
            args.Handled = true;
        }

        return result;
    }

    public bool IsTextInputElement(object? element)
    {
        if (element is null)
        {
            return false;
        }

        if (IsDirectTextInputControl(element))
        {
            return true;
        }

        if (element is Visual visual)
        {
            foreach (var ancestor in visual.GetVisualAncestors())
            {
                if (IsDirectTextInputControl(ancestor))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsDirectTextInputControl(object candidate)
        => candidate is TextBox
            or AutoCompleteBox
            or NumericUpDown
            or TextPresenter;

    private static KeyboardShortcutDescriptor CreateDescriptor(
        ShortcutAction action,
        Key key,
        KeyModifiers modifiers,
        string label)
        => new(action, key, modifiers, AccessibilityHelpers.FormatKeyGesture(key, modifiers), label);
}
