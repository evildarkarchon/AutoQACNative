using AutoQACNative.App.Accessibility;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Accessibility;

public sealed class AccessibilityHelpersTests
{
    [AvaloniaFact]
    public void ConfigureLandmark_SetsLandmarkTypeControlAccessibilityViewAndName()
    {
        var panel = new StackPanel();

        AccessibilityHelpers.ConfigureLandmark(panel, AutomationLandmarkType.Navigation, "Workbench Navigation");

        AutomationProperties.GetLandmarkType(panel).ShouldBe(AutomationLandmarkType.Navigation);
        AutomationProperties.GetAccessibilityView(panel).ShouldBe(AccessibilityView.Control);
        AutomationProperties.GetName(panel).ShouldBe("Workbench Navigation");
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ConfigureHeading_AcceptsHeadingLevelsOneThroughThree(int level)
    {
        var textBlock = new TextBlock { Text = "Cleaning Queue" };

        AccessibilityHelpers.ConfigureHeading(textBlock, level, "Cleaning Queue");

        AutomationProperties.GetHeadingLevel(textBlock).ShouldBe(level);
        AutomationProperties.GetName(textBlock).ShouldBe("Cleaning Queue");
    }

    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(-1)]
    public void ConfigureHeading_RejectsLevelsOutsideOneThroughThree(int invalidLevel)
    {
        var textBlock = new TextBlock();

        Should.Throw<ArgumentOutOfRangeException>(() =>
            AccessibilityHelpers.ConfigureHeading(textBlock, invalidLevel));
    }

    [AvaloniaFact]
    public void MarkDecorative_SetsAccessibilityViewRaw()
    {
        var icon = new Border();

        AccessibilityHelpers.MarkDecorative(icon);

        AutomationProperties.GetAccessibilityView(icon).ShouldBe(AccessibilityView.Raw);
    }

    [Theory]
    [InlineData("Toggle Live Log Drawer", "Ctrl+L", "Toggle Live Log Drawer (Ctrl+L)")]
    [InlineData("Dry Run", "Ctrl+Shift+D", "Dry Run (Ctrl+Shift+D)")]
    [InlineData("Clean Plugins", null, "Clean Plugins")]
    [InlineData("Clean Plugins", "   ", "Clean Plugins")]
    [InlineData("Refresh (F5)", "F5", "Refresh (F5)")]
    public void FormatTooltipWithShortcut_FormatsExpectedTooltipText(
        string label,
        string? shortcut,
        string expected)
    {
        AccessibilityHelpers.FormatTooltipWithShortcut(label, shortcut).ShouldBe(expected);
    }

    [Theory]
    [InlineData(Key.D1, KeyModifiers.Control, "Ctrl+1")]
    [InlineData(Key.D5, KeyModifiers.Control, "Ctrl+5")]
    [InlineData(Key.L, KeyModifiers.Control, "Ctrl+L")]
    [InlineData(Key.F, KeyModifiers.Control, "Ctrl+F")]
    [InlineData(Key.F5, KeyModifiers.None, "F5")]
    [InlineData(Key.F6, KeyModifiers.None, "F6")]
    [InlineData(Key.F6, KeyModifiers.Shift, "Shift+F6")]
    [InlineData(Key.D, KeyModifiers.Control | KeyModifiers.Shift, "Ctrl+Shift+D")]
    [InlineData(Key.Escape, KeyModifiers.None, "Esc")]
    public void FormatKeyGesture_FormatsCanonicalWindowsGestureText(
        Key key,
        KeyModifiers modifiers,
        string expected)
    {
        AccessibilityHelpers.FormatKeyGesture(key, modifiers).ShouldBe(expected);
    }
}
