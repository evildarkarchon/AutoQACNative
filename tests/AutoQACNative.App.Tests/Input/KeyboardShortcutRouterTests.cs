using AutoQACNative.App.Input;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Input;

public sealed class KeyboardShortcutRouterTests
{
    private readonly KeyboardShortcutRouter _router = new();

    [Theory]
    [InlineData(Key.D1, ShortcutAction.SwitchToClean, WorkbenchShortcutView.Clean)]
    [InlineData(Key.D2, ShortcutAction.SwitchToReport, WorkbenchShortcutView.Report)]
    [InlineData(Key.D3, ShortcutAction.SwitchToBackups, WorkbenchShortcutView.Backups)]
    [InlineData(Key.D4, ShortcutAction.SwitchToSkipList, WorkbenchShortcutView.SkipList)]
    [InlineData(Key.D5, ShortcutAction.SwitchToSettings, WorkbenchShortcutView.Settings)]
    [InlineData(Key.NumPad1, ShortcutAction.SwitchToClean, WorkbenchShortcutView.Clean)]
    [InlineData(Key.NumPad5, ShortcutAction.SwitchToSettings, WorkbenchShortcutView.Settings)]
    public void Ctrl1Through5_SwitchesWorkbenchViews(
        Key key,
        ShortcutAction expectedAction,
        WorkbenchShortcutView expectedView)
    {
        WorkbenchShortcutView? switchedTo = null;
        var handlers = new KeyboardShortcutHandlers
        {
            SwitchView = view =>
            {
                switchedTo = view;
                return true;
            }
        };

        var result = _router.HandleKeyDown(key, KeyModifiers.Control, KeyboardShortcutContext.Default, handlers);

        result.Handled.ShouldBeTrue();
        result.Action.ShouldBe(expectedAction);
        switchedTo.ShouldBe(expectedView);
    }

    [Fact]
    public void F6AndShiftF6_CycleLandmarksForwardAndBackward()
    {
        var directions = new List<bool>();
        var handlers = new KeyboardShortcutHandlers
        {
            CycleLandmark = forward =>
            {
                directions.Add(forward);
                return true;
            }
        };

        var forwardResult = _router.HandleKeyDown(Key.F6, KeyModifiers.None, KeyboardShortcutContext.Default, handlers);
        var backwardResult = _router.HandleKeyDown(Key.F6, KeyModifiers.Shift, KeyboardShortcutContext.Default, handlers);

        forwardResult.Handled.ShouldBeTrue();
        forwardResult.Action.ShouldBe(ShortcutAction.CycleLandmarkForward);
        backwardResult.Handled.ShouldBeTrue();
        backwardResult.Action.ShouldBe(ShortcutAction.CycleLandmarkBackward);
        directions.ShouldBe([true, false]);
    }

    [Fact]
    public void WorkbenchShortcuts_CtrlL_CtrlF_And_F5_DispatchExpectedActions()
    {
        var logToggled = false;
        var searchFocused = false;
        var refreshed = false;

        var handlers = new KeyboardShortcutHandlers
        {
            ToggleLiveLogDrawer = () => { logToggled = true; return true; },
            FocusActiveSearch = () => { searchFocused = true; return true; },
            RefreshActiveView = () => { refreshed = true; return true; }
        };

        _router.HandleKeyDown(Key.L, KeyModifiers.Control, KeyboardShortcutContext.Default, handlers)
            .ShouldBe(new ShortcutDispatchResult(ShortcutAction.ToggleLiveLogDrawer, true));
        _router.HandleKeyDown(Key.F, KeyModifiers.Control, KeyboardShortcutContext.Default, handlers)
            .ShouldBe(new ShortcutDispatchResult(ShortcutAction.FocusActiveSearch, true));
        _router.HandleKeyDown(Key.F5, KeyModifiers.None, KeyboardShortcutContext.Default, handlers)
            .ShouldBe(new ShortcutDispatchResult(ShortcutAction.RefreshActiveView, true));

        logToggled.ShouldBeTrue();
        searchFocused.ShouldBeTrue();
        refreshed.ShouldBeTrue();
    }

    [Fact]
    public void CtrlShiftD_StartsDryRunWhenIdleAndAllowed_AndIsBlockedWhenRunActiveOrUnavailableOrTyping()
    {
        var dryRunStarts = 0;
        var handlers = new KeyboardShortcutHandlers
        {
            StartDryRun = () =>
            {
                dryRunStarts++;
                return true;
            }
        };

        // Idle & allowed -> triggers Dry Run
        var idleResult = _router.HandleKeyDown(
            Key.D,
            KeyModifiers.Control | KeyModifiers.Shift,
            KeyboardShortcutContext.Default with { CanStartDryRun = true },
            handlers);
        idleResult.ShouldBe(new ShortcutDispatchResult(ShortcutAction.StartDryRun, true));
        dryRunStarts.ShouldBe(1);

        // Active run -> blocked
        var runningResult = _router.HandleKeyDown(
            Key.D,
            KeyModifiers.Control | KeyModifiers.Shift,
            KeyboardShortcutContext.Default with { IsRunActive = true, CanStartDryRun = true },
            handlers);
        runningResult.ShouldBe(ShortcutDispatchResult.Unhandled);
        dryRunStarts.ShouldBe(1);

        // Cannot start (e.g. empty queue / hard-blocked) -> blocked
        var disabledResult = _router.HandleKeyDown(
            Key.D,
            KeyModifiers.Control | KeyModifiers.Shift,
            KeyboardShortcutContext.Default with { CanStartDryRun = false },
            handlers);
        disabledResult.ShouldBe(ShortcutDispatchResult.Unhandled);
        dryRunStarts.ShouldBe(1);

        // Text input focused -> blocked so typing/editing does not trigger execution
        var typingResult = _router.HandleKeyDown(
            Key.D,
            KeyModifiers.Control | KeyModifiers.Shift,
            KeyboardShortcutContext.Default with { IsTextInputFocused = true, CanStartDryRun = true },
            handlers);
        typingResult.ShouldBe(ShortcutDispatchResult.Unhandled);
        dryRunStarts.ShouldBe(1);
    }

    [Fact]
    public void NoKeyChord_EverTriggersLiveCleanOrRunCancellation()
    {
        var allModifiers = new[]
        {
            KeyModifiers.None,
            KeyModifiers.Control,
            KeyModifiers.Shift,
            KeyModifiers.Alt,
            KeyModifiers.Meta,
            KeyModifiers.Control | KeyModifiers.Shift,
            KeyModifiers.Control | KeyModifiers.Alt,
            KeyModifiers.Alt | KeyModifiers.Shift,
            KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift
        };

        var context = KeyboardShortcutContext.Default with { IsRunActive = true, CanStartDryRun = true };

        foreach (var key in Enum.GetValues<Key>())
        {
            foreach (var modifiers in allModifiers)
            {
                var action = _router.ResolveAction(key, modifiers, context);
                action.ToString().ShouldNotContain("LiveClean", Case.Insensitive);
                action.ToString().ShouldNotContain("Cancel", Case.Insensitive);
            }
        }

        _router.RegisteredShortcuts.ShouldNotContain(static s =>
            s.Label.Contains("Live Clean", StringComparison.OrdinalIgnoreCase)
            || s.Label.Contains("Cancel Run", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Escape_FollowsStrictHierarchy_Popover_Dialog_DrawerOrInspector_SearchOrSelection()
    {
        var events = new List<string>();
        var handlers = new KeyboardShortcutHandlers
        {
            ClosePopover = () => { events.Add("popover"); return true; },
            CloseDialog = () => { events.Add("dialog"); return true; },
            CloseDrawerOrInspector = () => { events.Add("drawer"); return true; },
            ClearSearchOrSelection = () => { events.Add("search"); return true; }
        };

        // Level 1: Popover wins even if dialog/drawer/search are also open
        _router.HandleKeyDown(
                Key.Escape,
                KeyModifiers.None,
                new KeyboardShortcutContext
                {
                    IsPopoverOpen = true,
                    IsModalDialogOpen = true,
                    IsDrawerOrInspectorDismissible = true,
                    HasClearableSearchOrSelection = true,
                    IsRunActive = true
                },
                handlers)
            .ShouldBe(new ShortcutDispatchResult(ShortcutAction.DismissPopover, true));

        // Level 2: Modal dialog wins over drawer & search
        _router.HandleKeyDown(
                Key.Escape,
                KeyModifiers.None,
                new KeyboardShortcutContext
                {
                    IsModalDialogOpen = true,
                    IsDrawerOrInspectorDismissible = true,
                    HasClearableSearchOrSelection = true,
                    IsRunActive = true
                },
                handlers)
            .ShouldBe(new ShortcutDispatchResult(ShortcutAction.DismissDialog, true));

        // Level 3: Drawer/Inspector wins over search/selection
        _router.HandleKeyDown(
                Key.Escape,
                KeyModifiers.None,
                new KeyboardShortcutContext
                {
                    IsDrawerOrInspectorDismissible = true,
                    HasClearableSearchOrSelection = true,
                    IsRunActive = true
                },
                handlers)
            .ShouldBe(new ShortcutDispatchResult(ShortcutAction.DismissDrawerOrInspector, true));

        // Level 4: Search/Selection clears when nothing higher is open
        _router.HandleKeyDown(
                Key.Escape,
                KeyModifiers.None,
                new KeyboardShortcutContext
                {
                    HasClearableSearchOrSelection = true,
                    IsRunActive = true
                },
                handlers)
            .ShouldBe(new ShortcutDispatchResult(ShortcutAction.ClearSearchOrSelection, true));

        // Level 5: Active run with no dismissible UI -> NEVER cancels active run
        _router.HandleKeyDown(
                Key.Escape,
                KeyModifiers.None,
                new KeyboardShortcutContext
                {
                    IsRunActive = true
                },
                handlers)
            .ShouldBe(ShortcutDispatchResult.Unhandled);

        events.ShouldBe(["popover", "dialog", "drawer", "search"]);
    }

    [Fact]
    public void Escape_WhenSearchTextInputIsFocusedWithClearableQuery_ClearsSearchBeforeDismissingDrawer_WhileRespectingPopoverAndModal()
    {
        var focusedSearchInExpandedDrawer = new KeyboardShortcutContext
        {
            IsTextInputFocused = true,
            HasClearableSearchOrSelection = true,
            IsDrawerOrInspectorDismissible = true,
            IsRunActive = true
        };

        // Focused search box with non-empty text clears search before collapsing drawer.
        _router.ResolveAction(Key.Escape, KeyModifiers.None, focusedSearchInExpandedDrawer)
            .ShouldBe(ShortcutAction.ClearSearchOrSelection);

        // Once search is empty, Esc collapses the expanded drawer.
        _router.ResolveAction(
                Key.Escape,
                KeyModifiers.None,
                focusedSearchInExpandedDrawer with { HasClearableSearchOrSelection = false })
            .ShouldBe(ShortcutAction.DismissDrawerOrInspector);

        // Popover and modal dialog still win over focused search.
        _router.ResolveAction(
                Key.Escape,
                KeyModifiers.None,
                focusedSearchInExpandedDrawer with { IsPopoverOpen = true })
            .ShouldBe(ShortcutAction.DismissPopover);

        _router.ResolveAction(
                Key.Escape,
                KeyModifiers.None,
                focusedSearchInExpandedDrawer with { IsModalDialogOpen = true })
            .ShouldBe(ShortcutAction.DismissDialog);
    }

    [Fact]
    public void ModalDialogOpen_BlocksBackgroundNavigationAndExecutionShortcutsButAllowsEscape()
    {
        var modalContext = KeyboardShortcutContext.Default with
        {
            IsModalDialogOpen = true,
            CanStartDryRun = true
        };

        _router.ResolveAction(Key.D1, KeyModifiers.Control, modalContext).ShouldBe(ShortcutAction.None);
        _router.ResolveAction(Key.F6, KeyModifiers.None, modalContext).ShouldBe(ShortcutAction.None);
        _router.ResolveAction(Key.L, KeyModifiers.Control, modalContext).ShouldBe(ShortcutAction.None);
        _router.ResolveAction(Key.F, KeyModifiers.Control, modalContext).ShouldBe(ShortcutAction.None);
        _router.ResolveAction(Key.F5, KeyModifiers.None, modalContext).ShouldBe(ShortcutAction.None);
        _router.ResolveAction(Key.D, KeyModifiers.Control | KeyModifiers.Shift, modalContext).ShouldBe(ShortcutAction.None);
        _router.ResolveAction(Key.Escape, KeyModifiers.None, modalContext).ShouldBe(ShortcutAction.DismissDialog);
    }

    [Theory]
    [InlineData(Key.C, KeyModifiers.Control)]
    [InlineData(Key.V, KeyModifiers.Control)]
    [InlineData(Key.X, KeyModifiers.Control)]
    [InlineData(Key.A, KeyModifiers.Control)]
    [InlineData(Key.Z, KeyModifiers.Control)]
    [InlineData(Key.Space, KeyModifiers.None)]
    [InlineData(Key.D, KeyModifiers.None)]
    [InlineData(Key.L, KeyModifiers.Control | KeyModifiers.Alt)] // AltGr international typing
    [InlineData(Key.D1, KeyModifiers.Control | KeyModifiers.Alt)] // AltGr international typing
    public void TypingAndEditingChords_AreNeverStolen(Key key, KeyModifiers modifiers)
    {
        var context = KeyboardShortcutContext.Default with { IsTextInputFocused = true };

        _router.ResolveAction(key, modifiers, context).ShouldBe(ShortcutAction.None);
    }

    [AvaloniaFact]
    public void HandleKeyDown_WithFocusedTextBoxInHeadlessWindow_DetectsTextInputAndSuppressesDryRunWhileAllowingEscape()
    {
        var searchBox = new TextBox { Text = "Skyrim" };
        var window = new Window { Content = searchBox };
        var dryRunInvoked = false;
        var clearedSearch = false;

        var handlers = new KeyboardShortcutHandlers
        {
            StartDryRun = () => { dryRunInvoked = true; return true; },
            ClearSearchOrSelection = () =>
            {
                searchBox.Text = string.Empty;
                clearedSearch = true;
                return true;
            }
        };

        window.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            var context = new KeyboardShortcutContext
            {
                CanStartDryRun = true,
                HasClearableSearchOrSelection = !string.IsNullOrEmpty(searchBox.Text)
            };

            _router.HandleKeyDown(args, context, handlers);
        }, RoutingStrategies.Tunnel);

        window.Show();
        try
        {
            searchBox.Focus();
            _router.IsTextInputElement(searchBox).ShouldBeTrue();

            window.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control | RawInputModifiers.Shift);
            dryRunInvoked.ShouldBeFalse();

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            clearedSearch.ShouldBeTrue();
            searchBox.Text.ShouldBe(string.Empty);
        }
        finally
        {
            window.Close();
        }
    }
}
