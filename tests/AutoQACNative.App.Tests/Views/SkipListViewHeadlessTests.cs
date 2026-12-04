using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Controls;
using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.App.Views.Pages;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.SkipList;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using FluentIcons.Avalonia.Fluent;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.PageViews;

[Collection("HeadlessMainWindow")]
public sealed class SkipListViewHeadlessTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly IAppPaths _paths;
    private readonly IGameRegistry _gameRegistry;
    private readonly SkipListService _skipListService;
    private readonly IPlatformShellService _platformShell;
    private readonly UiaAnnouncementService _uia;

    public SkipListViewHeadlessTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"SkipListView_{Guid.NewGuid():N}");
        var appDir = Path.Combine(_sandboxRoot, "app");
        var cfgDir = Path.Combine(_sandboxRoot, "config");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(cfgDir);

        _paths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = cfgDir,
            LocalAppDataDirectory = Path.Combine(_sandboxRoot, "localappdata"),
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });

        _gameRegistry = CreateSpecGameRegistry();
        _skipListService = new SkipListService(_paths, _gameRegistry);
        _platformShell = Substitute.For<IPlatformShellService>();
        _uia = new UiaAnnouncementService(TimeSpan.Zero);
    }

    public void Dispose()
    {
        HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        _uia.Dispose();
        _skipListService.Dispose();
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    [AvaloniaFact]
    public void SkipListView_EmptyState_AttachesDefaultInteractionService_PreservesInjectedDouble_AndFocusesSearchBox()
    {
        var defaultVm = new SkipListViewModel();
        defaultVm.InteractionService.ShouldBeNull();

        var (window1, view1) = CreateHostWindow(defaultVm);
        window1.Show();
        try
        {
            FlushLayout(window1);

            defaultVm.InteractionService.ShouldBeSameAs(view1.DefaultInteractionService);
            view1.FindControl<EmptyStateView>("EmptySkipListStateView")!.IsVisible.ShouldBeTrue();
            view1.FindControl<DataGrid>("SkipListRulesDataGrid")!.IsVisible.ShouldBeFalse();
            view1.FindControl<Border>("CorruptSkipListBanner")!.IsVisible.ShouldBeFalse();

            view1.FocusSearchBox().ShouldBeTrue();
            view1.FindControl<TextBox>("SkipListSearchBox")!.IsFocused.ShouldBeTrue();
            view1.FocusPrimaryControl().ShouldBeTrue();
        }
        finally
        {
            window1.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }

        defaultVm.InteractionService.ShouldBeNull();

        var injectedDouble = Substitute.For<ISkipListInteractionService>();
        var injectedVm = new SkipListViewModel(interactionService: injectedDouble);
        var (window2, _) = CreateHostWindow(injectedVm);
        window2.Show();
        try
        {
            FlushLayout(window2);
            injectedVm.InteractionService.ShouldBeSameAs(injectedDouble);
        }
        finally
        {
            window2.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }

        injectedVm.InteractionService.ShouldBeSameAs(injectedDouble);
    }

    [AvaloniaFact]
    public async Task SkipListView_FourLevelPrecedence_ComposerValidation_FilterChips_AndSearchEscape()
    {
        var ct = TestContext.Current.CancellationToken;
        var vm = new SkipListViewModel(
            skipListService: _skipListService,
            platformShellService: _platformShell,
            uiaAnnouncementService: _uia);

        vm.UpdateContext(TargetGame.Fallout4, "Fallout 4", @"C:\Games\Fallout 4\Data");
        await vm.LoadAsync(TargetGame.Fallout4, ct);

        var (window, view) = CreateHostWindow(vm);
        window.Show();
        try
        {
            FlushLayout(window);

            var grid = view.FindControl<DataGrid>("SkipListRulesDataGrid")!;
            grid.IsVisible.ShouldBeTrue();
            grid.IsReadOnly.ShouldBeTrue();
            grid.Columns.Count.ShouldBe(5);
            vm.VisibleRules.Count.ShouldBe(8); // 1 Hard-Blocked + 7 Bundled FO4 DLCs

            // Add global wildcard glob rule via composer + Enter key.
            vm.SetNewRuleScopeCommand.Execute(SkipRuleScope.Global);
            vm.SetNewRuleMatchKindCommand.Execute(SkipRuleMatchKind.Glob);
            var patternBox = view.FindControl<TextBox>("RulePatternTextBox")!;
            var reasonBox = view.FindControl<TextBox>("RuleReasonTextBox")!;
            patternBox.Text = "Patch?.es*";
            reasonBox.Text = "Generated merge patches";
            FlushLayout(window);

            var enterArgs = RaiseKeyDown(patternBox, Key.Enter, KeyModifiers.None);
            enterArgs.Handled.ShouldBeTrue();
            await Task.Delay(30, ct);
            FlushLayout(window);

            vm.UserSkipRuleCount.ShouldBe(1);
            vm.VisibleRules.ShouldContain(r => r.Pattern == "Patch?.es*" && r.Scope == SkipRuleScope.Global && r.MatchKind == SkipRuleMatchKind.Glob);
            view.FindControl<Border>("StatusMessageBanner")!.IsVisible.ShouldBeTrue();

            // Attempt Hard-Blocked Master allow override -> inline ValidationErrorBanner shown.
            vm.SetNewRuleKindCommand.Execute(SkipListRuleInputKind.UserAllowOverride);
            view.FindControl<ToggleButton>("NewRuleScopeGlobalButton")!.IsEffectivelyEnabled.ShouldBeFalse();
            view.FindControl<ToggleButton>("NewRuleMatchGlobButton")!.IsEffectivelyEnabled.ShouldBeFalse();
            vm.NewRulePattern = "Fallout4.esm";
            await vm.AddRuleCommand.ExecuteAsync(null);
            FlushLayout(window);

            view.FindControl<Border>("ValidationErrorBanner")!.IsVisible.ShouldBeTrue();
            view.FindControl<TextBlock>("ValidationErrorText")!.Text!.ShouldContain("Hard-Blocked Master");

            // Typing clears validation error automatically.
            vm.NewRulePattern = "Other.esp";
            FlushLayout(window);
            view.FindControl<Border>("ValidationErrorBanner")!.IsVisible.ShouldBeFalse();

            // Search box + Esc clear + NoFilterMatchesStateView.
            var searchBox = view.FindControl<TextBox>("SkipListSearchBox")!;
            vm.SearchQuery = "ZZZ_NoMatch";
            FlushLayout(window);

            view.FindControl<EmptyStateView>("NoFilterMatchesStateView")!.IsVisible.ShouldBeTrue();
            grid.IsVisible.ShouldBeFalse();

            var escArgs = RaiseKeyDown(searchBox, Key.Escape, KeyModifiers.None);
            FlushLayout(window);
            escArgs.Handled.ShouldBeTrue();
            vm.SearchQuery.ShouldBeEmpty();
            grid.IsVisible.ShouldBeTrue();

            // Filter chip switches to Hard-Blocked only.
            vm.SetFilterCommand.Execute(SkipListFilterKind.HardBlocked);
            FlushLayout(window);
            vm.VisibleRules.Select(static r => r.Pattern).ShouldBe(["Fallout4.esm"]);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task SkipListView_ConfirmationGatedOverrideAndRemove_OneClickRestoreDefault_AndModalDialogState()
    {
        var ct = TestContext.Current.CancellationToken;
        await _skipListService.AddUserSkipRuleAsync(
            SkipRuleScope.Game,
            TargetGame.Fallout4,
            "CustomSkip.esp",
            SkipRuleMatchKind.Exact,
            "Keep untouched",
            cancellationToken: ct);

        var vm = new SkipListViewModel(
            skipListService: _skipListService,
            platformShellService: _platformShell,
            uiaAnnouncementService: _uia);
        vm.UpdateContext(TargetGame.Fallout4, "Fallout 4", @"C:\Games\Fallout 4\Data");
        await vm.LoadAsync(TargetGame.Fallout4, ct);

        var (window, view) = CreateHostWindow(vm);
        var modalStates = new List<bool>();
        view.ModalDialogStateChanged += (_, isOpen) => modalStates.Add(isOpen);

        var overrideResponses = new Queue<bool>([false, true]);
        view.DefaultInteractionService.OverrideConfirmationDialogPresenter = (_, _) =>
            Task.FromResult(overrideResponses.Dequeue());
        view.DefaultInteractionService.RemoveRuleConfirmationDialogPresenter = (_, _) =>
            Task.FromResult(true);

        window.Show();
        try
        {
            FlushLayout(window);

            var bundledRobot = vm.AllRules.Single(r => r.Tier == SkipListPrecedenceTier.BundledSkipRule && r.Pattern == "DLCRobot.esm");

            // 1. Cancel override -> raises ModalDialogStateChanged(true, false), no override persisted.
            await vm.OverrideRuleCommand.ExecuteAsync(bundledRobot);
            FlushLayout(window);
            modalStates.ShouldBe([true, false]);
            vm.AllowOverrideCount.ShouldBe(0);

            // 2. Confirm override -> activates Tier 2 override and subdues Tier 4 row with Opacity == 1.
            await vm.OverrideRuleCommand.ExecuteAsync(bundledRobot);
            FlushLayout(window);
            modalStates.ShouldBe([true, false, true, false]);
            vm.AllowOverrideCount.ShouldBe(1);
            vm.AllRules[1].Tier.ShouldBe(SkipListPrecedenceTier.UserAllowOverride);
            vm.AllRules[1].Pattern.ShouldBe("DLCRobot.esm");

            foreach (var visualRow in view.GetVisualDescendants().OfType<DataGridRow>())
            {
                visualRow.Opacity.ShouldBe(1.0);
            }

            // 3. One-click Restore default -> removes override with ZERO modal dialogs.
            var allowRow = vm.AllRules.Single(r => r.Tier == SkipListPrecedenceTier.UserAllowOverride && r.Pattern == "DLCRobot.esm");
            await vm.RestoreDefaultCommand.ExecuteAsync(allowRow);
            FlushLayout(window);
            modalStates.ShouldBe([true, false, true, false]); // Unchanged!
            vm.AllowOverrideCount.ShouldBe(0);

            // 4. Confirmation-gated Remove user skip rule -> raises ModalDialogStateChanged(true, false).
            var customSkipRow = vm.AllRules.Single(r => r.Tier == SkipListPrecedenceTier.UserSkipRule && r.Pattern == "CustomSkip.esp");
            await vm.RemoveRuleCommand.ExecuteAsync(customSkipRow);
            FlushLayout(window);
            modalStates.ShouldBe([true, false, true, false, true, false]);
            vm.UserSkipRuleCount.ShouldBe(0);
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task SkipListView_CorruptRepairResetFlow_AndActiveRunLocking()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.SkipListFilePath)!);
        await File.WriteAllTextAsync(_paths.SkipListFilePath, "{ broken json", ct);

        var vm = new SkipListViewModel(
            skipListService: _skipListService,
            platformShellService: _platformShell,
            uiaAnnouncementService: _uia);
        vm.UpdateContext(TargetGame.Fallout4, "Fallout 4", @"C:\Games\Fallout 4\Data");
        await vm.LoadAsync(TargetGame.Fallout4, ct);

        var (window, view) = CreateHostWindow(vm);
        var modalStates = new List<bool>();
        view.ModalDialogStateChanged += (_, isOpen) => modalStates.Add(isOpen);
        view.DefaultInteractionService.CorruptResetConfirmationDialogPresenter = (_, _) =>
            Task.FromResult(new SkipListCorruptResetConfirmationResult(Confirmed: true, QuarantineCorruptCopy: true));

        window.Show();
        try
        {
            FlushLayout(window);

            // Corrupt banner visible, mutations disabled.
            view.FindControl<Border>("CorruptSkipListBanner")!.IsVisible.ShouldBeTrue();
            view.FindControl<TextBlock>("CorruptReasonText")!.Text.ShouldNotBeNullOrWhiteSpace();
            view.FindControl<TextBlock>("CorruptFilePathText")!.Text.ShouldBe(_paths.SkipListFilePath);
            view.FindControl<Button>("AddRuleButton")!.IsEffectivelyEnabled.ShouldBeFalse();
            view.FindControl<TextBox>("RulePatternTextBox")!.IsEffectivelyEnabled.ShouldBeFalse();
            view.FindControl<Button>("ResetCorruptSkipListButton")!.IsEffectivelyEnabled.ShouldBeTrue();

            // Active run locks Reset & Reload even while corrupt.
            vm.SetRunActive(true);
            FlushLayout(window);
            view.FindControl<Button>("ResetCorruptSkipListButton")!.IsEffectivelyEnabled.ShouldBeFalse();
            view.FindControl<Button>("ReloadSkipListButton")!.IsEffectivelyEnabled.ShouldBeFalse();
            view.FindControl<Button>("RefreshSkipListButton")!.IsEffectivelyEnabled.ShouldBeFalse();

            vm.SetRunActive(false);
            FlushLayout(window);
            view.FindControl<Button>("ResetCorruptSkipListButton")!.IsEffectivelyEnabled.ShouldBeTrue();

            // Open file to repair.
            vm.OpenCorruptFileToRepairCommand.Execute(null);
            _platformShell.Received(1).OpenFile(_paths.SkipListFilePath);

            // Reset corrupt file -> clears banner and unlocks rule mutations.
            await vm.ResetCorruptSkipListCommand.ExecuteAsync(null);
            FlushLayout(window);

            modalStates.ShouldBe([true, false]);
            view.FindControl<Border>("CorruptSkipListBanner")!.IsVisible.ShouldBeFalse();
            view.FindControl<Button>("AddRuleButton")!.IsEffectivelyEnabled.ShouldBeTrue();
            view.FindControl<TextBox>("RulePatternTextBox")!.IsEffectivelyEnabled.ShouldBeTrue();
            view.FindControl<Border>("StatusMessageBanner")!.IsVisible.ShouldBeTrue();

            // Active run locks composer and refresh when healthy.
            vm.SetRunActive(true);
            FlushLayout(window);
            view.FindControl<Button>("AddRuleButton")!.IsEffectivelyEnabled.ShouldBeFalse();
            view.FindControl<TextBox>("RulePatternTextBox")!.IsEffectivelyEnabled.ShouldBeFalse();
            view.FindControl<Button>("RefreshSkipListButton")!.IsEffectivelyEnabled.ShouldBeFalse();
        }
        finally
        {
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    [AvaloniaFact]
    public async Task SkipListView_AndDialogContents_RenderAcrossLightDarkHighContrast_AndPassAccessibilityAudit()
    {
        var ct = TestContext.Current.CancellationToken;
        await _skipListService.AddUserSkipRuleAsync(
            SkipRuleScope.Global,
            game: null,
            pattern: "Patch*.esp",
            matchKind: SkipRuleMatchKind.Glob,
            reason: "Global glob rule",
            cancellationToken: ct);
        await _skipListService.AddAllowOverrideAsync(
            TargetGame.Fallout4,
            PluginKey.Parse("DLCRobot.esm"),
            reason: "Allowed for test",
            cancellationToken: ct);

        var vm = new SkipListViewModel(
            skipListService: _skipListService,
            platformShellService: _platformShell,
            uiaAnnouncementService: _uia);
        vm.UpdateContext(TargetGame.Fallout4, "Fallout 4", @"C:\Games\Fallout 4\Data");
        await vm.LoadAsync(TargetGame.Fallout4, ct);
        vm.StatusMessage = "Audit status banner";
        vm.ValidationErrorMessage = "Audit validation message";

        var overrideDialogContent = AvaloniaSkipListInteractionService.BuildAllowOverrideDialogContent(
            new SkipListOverrideConfirmationRequest(
                TargetGame.Fallout4,
                "Fallout 4",
                PluginKey.Parse("DLCCoast.esm"),
                "Bundled Fallout 4 Skip List rule",
                "Official Fallout 4 DLCs are skipped by default.",
                OverridesBundledRule: true,
                OverridesUserSkipRule: false));

        var removeDialogContent = AvaloniaSkipListInteractionService.BuildRemoveSkipRuleDialogContent(
            new SkipListRemoveRuleConfirmationRequest(
                "Patch*.esp",
                SkipRuleScope.Global,
                "Global (All Games)",
                SkipRuleMatchKind.Glob,
                "Global glob rule"));

        var resetDialogContent = AvaloniaSkipListInteractionService.BuildCorruptResetDialogContent(
            new SkipListCorruptResetConfirmationRequest(_paths.SkipListFilePath, "Invalid JSON"),
            out var quarantineCheckBox);
        quarantineCheckBox.IsChecked.ShouldBe(true);

        var dialogPreviewPanel = new StackPanel
        {
            Spacing = 8,
            Children = { overrideDialogContent, removeDialogContent, resetDialogContent }
        };

        var app = Application.Current!;
        var originalVariant = app.RequestedThemeVariant;
        var skipListView = new SkipListView { DataContext = vm };
        var window = new Window
        {
            Width = 1240,
            Height = 900,
            Content = new Grid
            {
                RowDefinitions = RowDefinitions.Parse("*,Auto"),
                Children = { skipListView, dialogPreviewPanel }
            }
        };
        Grid.SetRow(dialogPreviewPanel, 1);

        window.Show();
        try
        {
            ThemeVariant[] variants = [ThemeVariant.Light, ThemeVariant.Dark, FluentAvaloniaTheme.HighContrastTheme];
            foreach (var variant in variants)
            {
                app.RequestedThemeVariant = variant;
                FlushLayout(window);

                var grid = skipListView.FindControl<DataGrid>("SkipListRulesDataGrid")!;
                foreach (var column in grid.Columns)
                {
                    var headerControl = column.Header as Control;
                    headerControl.ShouldNotBeNull();
                    AutomationProperties.GetName(headerControl!).ShouldNotBeNullOrWhiteSpace();
                }

                AssertVisualTreeAccessibility(skipListView);
                AssertVisualTreeAccessibility(dialogPreviewPanel);
            }
        }
        finally
        {
            app.RequestedThemeVariant = originalVariant;
            window.Close();
            HeadlessAppWindowCleanup.ClearStaleHeadlessHwnd();
        }
    }

    private static (Window Window, SkipListView View) CreateHostWindow(SkipListViewModel vm)
    {
        var view = new SkipListView { DataContext = vm };
        var window = new Window
        {
            Width = 1240,
            Height = 760,
            Content = view
        };
        return (window, view);
    }

    private static void FlushLayout(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static KeyEventArgs RaiseKeyDown(Control target, Key key, KeyModifiers modifiers)
    {
        var args = new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = key,
            KeyModifiers = modifiers,
            Source = target
        };
        target.RaiseEvent(args);
        Dispatcher.UIThread.RunJobs();
        return args;
    }

    private static void AssertVisualTreeAccessibility(Visual root)
    {
        foreach (var descendant in root.GetVisualDescendants())
        {
            if (descendant is SymbolIcon icon)
            {
                AutomationProperties.GetAccessibilityView(icon).ShouldBe(
                    AccessibilityView.Raw,
                    $"Decorative SymbolIcon ({icon.Symbol}) must use AccessibilityView.Raw.");
            }

            if (descendant is Button button && button.IsVisible && button.IsEffectivelyVisible && button.Focusable)
            {
                var hasVisibleText = button.Content is string s && !string.IsNullOrWhiteSpace(s)
                    || button.GetVisualDescendants().OfType<TextBlock>().Any(static tb => tb.IsVisible && !string.IsNullOrWhiteSpace(tb.Text));
                var autoName = AutomationProperties.GetName(button);
                var labeledBy = AutomationProperties.GetLabeledBy(button);

                if (!hasVisibleText)
                {
                    (string.IsNullOrWhiteSpace(autoName) && labeledBy is null).ShouldBeFalse(
                        $"Icon-only {button.GetType().Name} '{button.Name ?? "(unnamed)"}' must expose AutomationProperties.Name or LabeledBy.");
                }
            }

            if (descendant is TextBox textBox && textBox.IsVisible)
            {
                var autoName = AutomationProperties.GetName(textBox);
                var labeledBy = AutomationProperties.GetLabeledBy(textBox);
                (string.IsNullOrWhiteSpace(autoName) && labeledBy is null).ShouldBeFalse(
                    $"TextBox '{textBox.Name ?? "(unnamed)"}' must expose AutomationProperties.Name or LabeledBy.");
            }
        }
    }

    private static IGameRegistry CreateSpecGameRegistry()
    {
        var skyrim = Substitute.For<ITargetGameDescriptor>();
        skyrim.Game.Returns(TargetGame.SkyrimSE);
        skyrim.DisplayName.Returns("Skyrim SE/AE");
        skyrim.GameMasterPlugin.Returns(PluginKey.Parse("Skyrim.esm"));
        skyrim.HardBlockedMasters.Returns([PluginKey.Parse("Skyrim.esm")]);
        skyrim.BundledSkipListPlugins.Returns(Array.Empty<PluginKey>());
        skyrim.BundledSkipListRationale.Returns(string.Empty);

        var fallout4 = Substitute.For<ITargetGameDescriptor>();
        fallout4.Game.Returns(TargetGame.Fallout4);
        fallout4.DisplayName.Returns("Fallout 4");
        fallout4.GameMasterPlugin.Returns(PluginKey.Parse("Fallout4.esm"));
        fallout4.HardBlockedMasters.Returns([PluginKey.Parse("Fallout4.esm")]);
        fallout4.BundledSkipListPlugins.Returns(
        [
            PluginKey.Parse("DLCRobot.esm"),
            PluginKey.Parse("DLCworkshop01.esm"),
            PluginKey.Parse("DLCCoast.esm"),
            PluginKey.Parse("DLCworkshop02.esm"),
            PluginKey.Parse("DLCworkshop03.esm"),
            PluginKey.Parse("DLCNukaWorld.esm"),
            PluginKey.Parse("DLCUltraHighResolution.esm")
        ]);
        fallout4.BundledSkipListRationale.Returns(
            "Fallout 4 official DLCs are default-skipped because cleaning them is generally not recommended despite LOOT dirty entries.");

        var registry = Substitute.For<IGameRegistry>();
        registry.SupportedGames.Returns([TargetGame.SkyrimSE, TargetGame.Fallout4]);
        registry.Descriptors.Returns([skyrim, fallout4]);
        registry.IsSupported(TargetGame.SkyrimSE).Returns(true);
        registry.IsSupported(TargetGame.Fallout4).Returns(true);
        registry.GetDescriptor(TargetGame.SkyrimSE).Returns(skyrim);
        registry.GetDescriptor(TargetGame.Fallout4).Returns(fallout4);
        return registry;
    }
}
