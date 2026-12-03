using System.Windows.Input;
using AutoQACNative.App.Controls;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Controls;

public sealed class EmptyStateViewTests
{
    private static readonly Uri WorkbenchThemeUri = new("avares://AutoQACNative.App/Themes/WorkbenchTheme.axaml");

    [AvaloniaFact]
    public void EmptyStateView_RendersFortyDipMutedIconHeadingLevelTwoDescriptionAndPrimaryCta()
    {
        var commandExecuted = false;
        object? capturedParameter = null;
        var command = new DelegateCommand(param =>
        {
            commandExecuted = true;
            capturedParameter = param;
        });

        var view = new EmptyStateView
        {
            IconSymbol = Symbol.FolderOpen,
            Title = "No Cleaning Report yet",
            Description = "Run a Dry Run or Clean from the Clean view to inspect findings here.",
            ActionText = "Go to Clean",
            ActionCommand = command,
            ActionCommandParameter = "Clean",
            ActionToolTip = "Switch to Clean view (Ctrl+1)"
        };

        var window = CreateHostWindow(view, ThemeVariant.Light);
        try
        {
            var icon = view.GetVisualDescendants().OfType<SymbolIcon>().Single();
            icon.Symbol.ShouldBe(Symbol.FolderOpen);
            icon.FontSize.ShouldBe(40.0);
            AutomationProperties.GetAccessibilityView(icon).ShouldBe(AccessibilityView.Raw);

            var title = view.GetVisualDescendants().OfType<TextBlock>()
                .Single(tb => tb.Text == "No Cleaning Report yet");
            AutomationProperties.GetHeadingLevel(title).ShouldBe(2);

            var description = view.GetVisualDescendants().OfType<TextBlock>()
                .Single(tb => tb.Text == "Run a Dry Run or Clean from the Clean view to inspect findings here.");
            description.IsVisible.ShouldBeTrue();
            description.Opacity.ShouldBe(1.0);

            var button = view.GetVisualDescendants().OfType<Button>().Single();
            button.IsVisible.ShouldBeTrue();
            button.Content.ShouldBe("Go to Clean");
            button.MinWidth.ShouldBeGreaterThanOrEqualTo(32.0);
            button.MinHeight.ShouldBeGreaterThanOrEqualTo(32.0);
            ToolTip.GetTip(button).ShouldBe("Switch to Clean view (Ctrl+1)");

            var clickEventRaised = false;
            view.ActionClick += (_, _) => clickEventRaised = true;

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            clickEventRaised.ShouldBeTrue();

            button.Command!.Execute(button.CommandParameter);
            commandExecuted.ShouldBeTrue();
            capturedParameter.ShouldBe("Clean");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void EmptyStateView_HidesCtaButtonWhenActionTextIsNullOrWhitespace()
    {
        var view = new EmptyStateView
        {
            IconSymbol = Symbol.Info,
            Title = "No Backups found",
            Description = "Backups are created automatically before in-place cleaning.",
            ActionText = null
        };

        var window = CreateHostWindow(view, ThemeVariant.Dark);
        try
        {
            view.HasAction.ShouldBeFalse();
            var button = view.GetVisualDescendants().OfType<Button>().Single();
            button.IsVisible.ShouldBeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void EmptyStateView_RendersCleanlyInHighContrast()
    {
        var view = new EmptyStateView
        {
            IconSymbol = Symbol.Shield,
            Title = "No user Skip List rules",
            Description = "Bundled rules protect sensitive Plugins automatically.",
            ActionText = "Add Skip Rule"
        };

        var window = CreateHostWindow(view, FluentAvaloniaTheme.HighContrastTheme);
        try
        {
            view.GetVisualDescendants().OfType<SymbolIcon>().Single().FontSize.ShouldBe(40.0);
            view.GetVisualDescendants().OfType<Button>().Single().IsVisible.ShouldBeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    private static Window CreateHostWindow(Control content, ThemeVariant variant)
    {
        var window = new Window
        {
            RequestedThemeVariant = variant,
            Width = 640,
            Height = 400
        };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false });
        window.Styles.Add(new StyleInclude(WorkbenchThemeUri) { Source = WorkbenchThemeUri });
        window.Content = content;
        window.Show();
        window.UpdateLayout();
        return window;
    }

    private sealed class DelegateCommand(Action<object?> execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute(parameter);
    }
}
