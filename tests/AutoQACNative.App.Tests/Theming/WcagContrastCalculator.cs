using Avalonia.Media;

namespace AutoQACNative.App.Tests.Theming;

/// <summary>
/// Implements WCAG 2.1 relative luminance and contrast ratio math for sRGB colors.
/// </summary>
internal static class WcagContrastCalculator
{
    public const double WcagAaNormalTextMinimum = 4.5;

    public static double RelativeLuminance(Color color)
    {
        var r = LinearizeChannel(color.R / 255.0);
        var g = LinearizeChannel(color.G / 255.0);
        var b = LinearizeChannel(color.B / 255.0);
        return (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
    }

    public static Color EffectiveColor(ISolidColorBrush brush)
    {
        ArgumentNullException.ThrowIfNull(brush);

        var clampedOpacity = Math.Clamp(brush.Opacity, 0.0, 1.0);
        var effectiveAlpha = (byte)Math.Clamp(Math.Round(brush.Color.A * clampedOpacity), 0, 255);
        return Color.FromArgb(effectiveAlpha, brush.Color.R, brush.Color.G, brush.Color.B);
    }

    public static double ContrastRatio(ISolidColorBrush foreground, ISolidColorBrush background, Color? opaqueBackdrop = null)
        => ContrastRatio(EffectiveColor(foreground), EffectiveColor(background), opaqueBackdrop);

    public static double ContrastRatio(Color foreground, Color background, Color? opaqueBackdrop = null)
    {
        var resolvedBackground = background.A < 255
            ? AlphaComposite(background, opaqueBackdrop ?? Colors.White)
            : background;
        var resolvedForeground = foreground.A < 255
            ? AlphaComposite(foreground, resolvedBackground)
            : foreground;

        var l1 = RelativeLuminance(resolvedForeground);
        var l2 = RelativeLuminance(resolvedBackground);
        var lighter = Math.Max(l1, l2);
        var darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    public static Color AlphaComposite(Color top, Color bottom)
    {
        var alpha = top.A / 255.0;
        var invAlpha = 1.0 - alpha;

        var r = (byte)Math.Clamp(Math.Round((top.R * alpha) + (bottom.R * invAlpha)), 0, 255);
        var g = (byte)Math.Clamp(Math.Round((top.G * alpha) + (bottom.G * invAlpha)), 0, 255);
        var b = (byte)Math.Clamp(Math.Round((top.B * alpha) + (bottom.B * invAlpha)), 0, 255);
        return Color.FromArgb(255, r, g, b);
    }

    private static double LinearizeChannel(double channel)
        => channel <= 0.04045
            ? channel / 12.92
            : Math.Pow((channel + 0.055) / 1.055, 2.4);
}
