using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using FluentAvalonia.Styling;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Theming;

public sealed class SemanticThemeContrastTests
{
    private static readonly Uri SemanticColorsUri = new("avares://AutoQACNative.App/Themes/SemanticColors.axaml");
    private static readonly Uri TypographyUri = new("avares://AutoQACNative.App/Themes/TypographyAndAccessibility.axaml");
    private static readonly Uri WorkbenchThemeUri = new("avares://AutoQACNative.App/Themes/WorkbenchTheme.axaml");

    public static TheoryData<string, string, string> SemanticBrushPairs => new()
    {
        { "StatusSuccess", "StatusSuccessForegroundBrush", "StatusSuccessBackgroundBrush" },
        { "StatusDryRun", "StatusDryRunForegroundBrush", "StatusDryRunBackgroundBrush" },
        { "StatusNeutral", "StatusNeutralForegroundBrush", "StatusNeutralBackgroundBrush" },
        { "StatusMuted", "StatusMutedForegroundBrush", "StatusMutedBackgroundBrush" },
        { "StatusError", "StatusErrorForegroundBrush", "StatusErrorBackgroundBrush" },
        { "StatusWarning", "StatusWarningForegroundBrush", "StatusWarningBackgroundBrush" },
        { "StatusWarningOutline", "StatusWarningForegroundBrush", "StatusWarningOutlineBackgroundBrush" },
        { "StatusLiveActive", "StatusLiveActiveForegroundBrush", "StatusLiveActiveBackgroundBrush" },
        { "StatusCommitLock", "StatusCommitLockForegroundBrush", "StatusCommitLockBackgroundBrush" },
        { "AdvisoryLoot", "AdvisoryLootForegroundBrush", "AdvisoryLootBackgroundBrush" },
        { "SubduedRowBase", "SubduedRowTextBrush", "WorkbenchSurfaceBaseBrush" },
        { "SubduedRowCard", "SubduedRowTextBrush", "WorkbenchSurfaceCardBrush" }
    };

    [AvaloniaTheory]
    [MemberData(nameof(SemanticBrushPairs))]
    public void LightTheme_AllSemanticBrushPairs_MeetWcagAaMinimumContrast(
        string tokenName,
        string foregroundKey,
        string backgroundKey)
    {
        AssertPairMeetsWcagAa(ThemeVariant.Light, tokenName, foregroundKey, backgroundKey);
    }

    [AvaloniaTheory]
    [MemberData(nameof(SemanticBrushPairs))]
    public void DarkTheme_AllSemanticBrushPairs_MeetWcagAaMinimumContrast(
        string tokenName,
        string foregroundKey,
        string backgroundKey)
    {
        AssertPairMeetsWcagAa(ThemeVariant.Dark, tokenName, foregroundKey, backgroundKey);
    }

    [AvaloniaFact]
    public void HighContrastTheme_MapsAllSemanticBrushesToSystemColorResources_WithOneDipBorder()
    {
        var window = CreateThemedHostWindow(FluentAvaloniaTheme.HighContrastTheme);

        // Inject distinctive sentinel SystemColor brushes so we prove DynamicResource indirection
        // routes to Windows High Contrast SystemColor* resources instead of hardcoded Light/Dark colors.
        var sentinelWindow = Color.FromRgb(0x01, 0x02, 0x03);
        var sentinelWindowText = Color.FromRgb(0xF8, 0xF9, 0xFA);
        var sentinelHighlight = Color.FromRgb(0x10, 0xE0, 0xF0);
        var sentinelGrayText = Color.FromRgb(0x90, 0xD0, 0x90);

        window.Resources["SystemColorWindowColor"] = sentinelWindow;
        window.Resources["SystemColorWindowColorBrush"] = new SolidColorBrush(sentinelWindow);
        window.Resources["SystemColorWindowTextColor"] = sentinelWindowText;
        window.Resources["SystemColorWindowTextColorBrush"] = new SolidColorBrush(sentinelWindowText);
        window.Resources["SystemColorHighlightColor"] = sentinelHighlight;
        window.Resources["SystemColorHighlightColorBrush"] = new SolidColorBrush(sentinelHighlight);
        window.Resources["SystemColorGrayTextColor"] = sentinelGrayText;
        window.Resources["SystemColorGrayTextColorBrush"] = new SolidColorBrush(sentinelGrayText);

        var statusPrefixes = new[]
        {
            "StatusSuccess",
            "StatusDryRun",
            "StatusNeutral",
            "StatusMuted",
            "StatusError",
            "StatusWarning",
            "StatusLiveActive",
            "StatusCommitLock",
            "AdvisoryLoot"
        };

        foreach (var prefix in statusPrefixes)
        {
            var bg = ResolveSolidColor(window, $"{prefix}BackgroundBrush", FluentAvaloniaTheme.HighContrastTheme);
            var fg = ResolveSolidColor(window, $"{prefix}ForegroundBrush", FluentAvaloniaTheme.HighContrastTheme);
            var border = ResolveSolidColor(window, $"{prefix}BorderBrush", FluentAvaloniaTheme.HighContrastTheme);

            bg.ShouldBe(sentinelWindow, $"{prefix}BackgroundBrush must route to SystemColorWindowColor in HighContrast.");
            fg.ShouldBe(sentinelWindowText, $"{prefix}ForegroundBrush must route to SystemColorWindowTextColor in HighContrast.");
            border.ShouldBe(sentinelWindowText, $"{prefix}BorderBrush must route to SystemColorWindowTextColor in HighContrast.");
        }

        ResolveSolidColor(window, "SubduedRowTextBrush", FluentAvaloniaTheme.HighContrastTheme)
            .ShouldBe(sentinelGrayText);
        ResolveSolidColor(window, "FocusRingBrush", FluentAvaloniaTheme.HighContrastTheme)
            .ShouldBe(sentinelHighlight);
        ResolveSolidColor(window, "StatusHighlightBorderBrush", FluentAvaloniaTheme.HighContrastTheme)
            .ShouldBe(sentinelHighlight);

        window.TryFindResource("BadgeBorderThickness", FluentAvaloniaTheme.HighContrastTheme, out var borderThicknessObj)
            .ShouldBeTrue();
        var borderThickness = borderThicknessObj.ShouldBeOfType<Thickness>();
        borderThickness.ShouldBe(new Thickness(1));
    }

    [AvaloniaFact]
    public void TypographyAndAccessibilityResources_ExposeRequiredFontsFocusRingAndHitTargetMetrics()
    {
        var window = CreateThemedHostWindow(ThemeVariant.Light);

        window.TryFindResource("MonospaceFontFamily", ThemeVariant.Light, out var monoObj).ShouldBeTrue();
        var mono = monoObj.ShouldBeOfType<FontFamily>();
        mono.FamilyNames.ShouldContain("Cascadia Mono");
        mono.FamilyNames.ShouldContain("Consolas");
        mono.FamilyNames.ShouldContain("ui-monospace");
        mono.FamilyNames.ShouldContain("monospace");

        window.TryFindResource("UiFontFamily", ThemeVariant.Light, out var uiObj).ShouldBeTrue();
        uiObj.ShouldBeOfType<FontFamily>().Name.ShouldNotBeNullOrWhiteSpace();

        window.TryFindResource("FocusRingThickness", ThemeVariant.Light, out var focusThicknessObj).ShouldBeTrue();
        focusThicknessObj.ShouldBeOfType<Thickness>().ShouldBe(new Thickness(2));

        window.TryFindResource("MinInteractiveHitTargetSize", ThemeVariant.Light, out var hitTargetObj).ShouldBeTrue();
        Convert.ToDouble(hitTargetObj).ShouldBeGreaterThanOrEqualTo(32.0);
    }

    [AvaloniaFact]
    public void WorkbenchTheme_LoadsCleanlyUnderLightDarkAndHighContrastVariants()
    {
        foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark, FluentAvaloniaTheme.HighContrastTheme })
        {
            var window = CreateThemedHostWindow(variant);
            var button = new Button { Content = "Action" };
            button.Classes.Add("hit-target");
            var monoText = new TextBlock { Text = "0x00012345" };
            monoText.Classes.Add("tabular-mono");
            var subduedText = new TextBlock { Text = "Skip List Entry" };
            subduedText.Classes.Add("subdued-row");

            window.Content = new StackPanel
            {
                Children = { button, monoText, subduedText }
            };
            window.Show();

            button.MinWidth.ShouldBeGreaterThanOrEqualTo(32.0);
            button.MinHeight.ShouldBeGreaterThanOrEqualTo(32.0);
            subduedText.Opacity.ShouldBe(1.0);
            monoText.FontFamily.Name.ShouldContain("Cascadia Mono");

            window.Close();
        }
    }

    private static void AssertPairMeetsWcagAa(
        ThemeVariant variant,
        string tokenName,
        string foregroundKey,
        string backgroundKey)
    {
        var window = CreateThemedHostWindow(variant);

        var baseSurface = ResolveSolidColor(window, "WorkbenchSurfaceBaseBrush", variant);
        var cardSurface = ResolveSolidColor(window, "WorkbenchSurfaceCardBrush", variant);
        var fg = ResolveSolidColor(window, foregroundKey, variant);
        var bg = ResolveSolidColor(window, backgroundKey, variant);

        var ratioOnBg = WcagContrastCalculator.ContrastRatio(fg, bg, baseSurface);
        ratioOnBg.ShouldBeGreaterThanOrEqualTo(
            WcagContrastCalculator.WcagAaNormalTextMinimum,
            $"{variant} token '{tokenName}' ({foregroundKey}={fg} on {backgroundKey}={bg}) contrast {ratioOnBg:F2}:1 is below WCAG AA 4.5:1.");

        var ratioOnCard = WcagContrastCalculator.ContrastRatio(fg, bg, cardSurface);
        ratioOnCard.ShouldBeGreaterThanOrEqualTo(
            WcagContrastCalculator.WcagAaNormalTextMinimum,
            $"{variant} token '{tokenName}' ({foregroundKey}={fg} on {backgroundKey}={bg} over card {cardSurface}) contrast {ratioOnCard:F2}:1 is below WCAG AA 4.5:1.");
    }

    private static Color ResolveSolidColor(IResourceHost host, string resourceKey, ThemeVariant variant)
    {
        host.TryFindResource(resourceKey, variant, out var value)
            .ShouldBeTrue($"Missing theme resource '{resourceKey}' for variant '{variant}'.");

        var brush = value.ShouldBeAssignableTo<ISolidColorBrush>(
            $"Resource '{resourceKey}' for variant '{variant}' should be an ISolidColorBrush.")
            .ShouldNotBeNull();
        return brush.Color;
    }

    private static Window CreateThemedHostWindow(ThemeVariant variant)
    {
        var window = new Window
        {
            RequestedThemeVariant = variant
        };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false });
        window.Styles.Add(new StyleInclude(WorkbenchThemeUri) { Source = WorkbenchThemeUri });
        return window;
    }
}
