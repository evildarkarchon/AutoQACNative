using Avalonia.Input;

namespace AutoQACNative.App.Input;

/// <summary>
/// Canonical 5-view workbench slots mapped to <c>Ctrl+1</c> through <c>Ctrl+5</c>.
/// </summary>
public enum WorkbenchShortcutView
{
    Clean = 0,
    Report = 1,
    Backups = 2,
    SkipList = 3,
    Settings = 4
}

/// <summary>
/// Semantic workbench actions dispatched by <see cref="IKeyboardShortcutRouter"/>.
/// Intentionally defines no Live Clean or Cancel Run shortcut for execution safety.
/// </summary>
public enum ShortcutAction
{
    None = 0,
    SwitchToClean = 1,
    SwitchToReport = 2,
    SwitchToBackups = 3,
    SwitchToSkipList = 4,
    SwitchToSettings = 5,
    CycleLandmarkForward = 6,
    CycleLandmarkBackward = 7,
    ToggleLiveLogDrawer = 8,
    FocusActiveSearch = 9,
    RefreshActiveView = 10,
    StartDryRun = 11,
    DismissPopover = 12,
    DismissDialog = 13,
    DismissDrawerOrInspector = 14,
    ClearSearchOrSelection = 15
}

/// <summary>
/// Metadata describing a registered keyboard shortcut for tooltips, accessibility hints, and verification.
/// </summary>
public sealed record KeyboardShortcutDescriptor(
    ShortcutAction Action,
    Key Key,
    KeyModifiers Modifiers,
    string GestureText,
    string Label);

/// <summary>
/// Snapshot of current workbench UI/execution state evaluated when resolving keyboard shortcuts.
/// </summary>
public sealed record KeyboardShortcutContext
{
    public static KeyboardShortcutContext Default { get; } = new();

    /// <summary>
    /// Indicates whether a Cleaning Queue Dry Run or live Clean is currently executing.
    /// </summary>
    public bool IsRunActive { get; init; }

    /// <summary>
    /// Indicates whether a Dry Run can currently be started (for example, queue non-empty and not blocked).
    /// </summary>
    public bool CanStartDryRun { get; init; } = true;

    /// <summary>
    /// Indicates whether a transient popover (such as Output/Backup quick popover) is currently open.
    /// </summary>
    public bool IsPopoverOpen { get; init; }

    /// <summary>
    /// Indicates whether a modal dialog (such as confirmation or close guard) is currently open.
    /// </summary>
    public bool IsModalDialogOpen { get; init; }

    /// <summary>
    /// Indicates whether a dismissible drawer or inspector overlay (such as the Live Log Drawer) can be closed by Esc.
    /// </summary>
    public bool IsDrawerOrInspectorDismissible { get; init; }

    /// <summary>
    /// Indicates whether an active search query or selection can be cleared by Esc.
    /// </summary>
    public bool HasClearableSearchOrSelection { get; init; }

    /// <summary>
    /// Indicates whether keyboard focus is currently inside a text-editing control.
    /// </summary>
    public bool IsTextInputFocused { get; init; }
}

/// <summary>
/// Callbacks invoked by <see cref="IKeyboardShortcutRouter"/> for resolved workbench actions.
/// </summary>
public sealed record KeyboardShortcutHandlers
{
    public Func<WorkbenchShortcutView, bool>? SwitchView { get; init; }
    public Func<bool, bool>? CycleLandmark { get; init; }
    public Func<bool>? ToggleLiveLogDrawer { get; init; }
    public Func<bool>? FocusActiveSearch { get; init; }
    public Func<bool>? RefreshActiveView { get; init; }
    public Func<bool>? StartDryRun { get; init; }
    public Func<bool>? ClosePopover { get; init; }
    public Func<bool>? CloseDialog { get; init; }
    public Func<bool>? CloseDrawerOrInspector { get; init; }
    public Func<bool>? ClearSearchOrSelection { get; init; }
}

/// <summary>
/// Result of handling a keyboard shortcut event.
/// </summary>
public readonly record struct ShortcutDispatchResult(ShortcutAction Action, bool Handled)
{
    public static ShortcutDispatchResult Unhandled => new(ShortcutAction.None, false);
}

/// <summary>
/// Central global keyboard shortcut router for the 5-view Split Workbench shell.
/// </summary>
public interface IKeyboardShortcutRouter
{
    IReadOnlyList<KeyboardShortcutDescriptor> RegisteredShortcuts { get; }

    ShortcutAction ResolveAction(Key key, KeyModifiers modifiers, KeyboardShortcutContext context);

    ShortcutDispatchResult HandleKeyDown(
        Key key,
        KeyModifiers modifiers,
        KeyboardShortcutContext context,
        KeyboardShortcutHandlers handlers);

    ShortcutDispatchResult HandleKeyDown(
        KeyEventArgs args,
        KeyboardShortcutContext context,
        KeyboardShortcutHandlers handlers);

    bool IsTextInputElement(object? element);
}
