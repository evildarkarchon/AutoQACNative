using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Input;

namespace AutoQACNative.App.Accessibility;

/// <summary>
/// Helpers for configuring Windows UIA landmarks, semantic headings (levels 1–3),
/// decorative exclusions, and shortcut-hint tooltip strings.
/// </summary>
public static class AccessibilityHelpers
{
    public const int MinHeadingLevel = 1;
    public const int MaxHeadingLevel = 3;

    /// <summary>
    /// Configures a structural UIA landmark with <see cref="AccessibilityView.Control"/> so Windows Narrator discovers it.
    /// </summary>
    public static void ConfigureLandmark(
        StyledElement element,
        AutomationLandmarkType landmarkType,
        string accessibleName)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentException.ThrowIfNullOrWhiteSpace(accessibleName);

        AutomationProperties.SetLandmarkType(element, landmarkType);
        AutomationProperties.SetAccessibilityView(element, AccessibilityView.Control);
        AutomationProperties.SetName(element, accessibleName.Trim());
    }

    /// <summary>
    /// Configures a semantic heading level constrained to the workbench's supported hierarchy (levels 1–3).
    /// </summary>
    public static void ConfigureHeading(
        StyledElement element,
        int headingLevel,
        string? accessibleName = null)
    {
        ArgumentNullException.ThrowIfNull(element);

        if (headingLevel is < MinHeadingLevel or > MaxHeadingLevel)
        {
            throw new ArgumentOutOfRangeException(
                nameof(headingLevel),
                headingLevel,
                $"HeadingLevel must be between {MinHeadingLevel} and {MaxHeadingLevel}.");
        }

        AutomationProperties.SetHeadingLevel(element, headingLevel);
        if (!string.IsNullOrWhiteSpace(accessibleName))
        {
            AutomationProperties.SetName(element, accessibleName.Trim());
        }
    }

    /// <summary>
    /// Marks a purely decorative element (such as a redundant glyph next to a visible text label) as <see cref="AccessibilityView.Raw"/>.
    /// </summary>
    public static void MarkDecorative(StyledElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        AutomationProperties.SetAccessibilityView(element, AccessibilityView.Raw);
    }

    /// <summary>
    /// Applies explicit accessible name, optional help text, and optional accelerator key metadata to a control.
    /// </summary>
    public static void ConfigureAccessibleControl(
        StyledElement element,
        string accessibleName,
        string? helpText = null,
        string? acceleratorKey = null)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentException.ThrowIfNullOrWhiteSpace(accessibleName);

        AutomationProperties.SetName(element, accessibleName.Trim());

        if (!string.IsNullOrWhiteSpace(helpText))
        {
            AutomationProperties.SetHelpText(element, helpText.Trim());
        }

        if (!string.IsNullOrWhiteSpace(acceleratorKey))
        {
            AutomationProperties.SetAcceleratorKey(element, acceleratorKey.Trim());
        }
    }

    /// <summary>
    /// Appends a parenthesized keyboard shortcut hint to a tooltip label when a shortcut exists
    /// (for example, <c>"Toggle Live Log Drawer (Ctrl+L)"</c>).
    /// </summary>
    public static string FormatTooltipWithShortcut(string label, string? shortcutGesture)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);

        var trimmedLabel = label.Trim();
        if (string.IsNullOrWhiteSpace(shortcutGesture))
        {
            return trimmedLabel;
        }

        var trimmedShortcut = shortcutGesture.Trim();
        var suffix = $"({trimmedShortcut})";
        if (trimmedLabel.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return trimmedLabel;
        }

        return $"{trimmedLabel} {suffix}";
    }

    /// <summary>
    /// Formats a <see cref="Key"/> and <see cref="KeyModifiers"/> pair into a canonical Windows shortcut string.
    /// </summary>
    public static string FormatKeyGesture(Key key, KeyModifiers modifiers)
    {
        var parts = new List<string>(4);

        if (modifiers.HasFlag(KeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (modifiers.HasFlag(KeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (modifiers.HasFlag(KeyModifiers.Meta))
        {
            parts.Add("Win");
        }

        parts.Add(FormatKeyName(key));
        return string.Join('+', parts);
    }

    private static string FormatKeyName(Key key)
        => key switch
        {
            Key.D0 or Key.NumPad0 => "0",
            Key.D1 or Key.NumPad1 => "1",
            Key.D2 or Key.NumPad2 => "2",
            Key.D3 or Key.NumPad3 => "3",
            Key.D4 or Key.NumPad4 => "4",
            Key.D5 or Key.NumPad5 => "5",
            Key.D6 or Key.NumPad6 => "6",
            Key.D7 or Key.NumPad7 => "7",
            Key.D8 or Key.NumPad8 => "8",
            Key.D9 or Key.NumPad9 => "9",
            Key.Escape => "Esc",
            _ => key.ToString()
        };
}
