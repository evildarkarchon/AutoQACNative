using AutoQACNative.App.Controls;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using FluentIcons.Avalonia.Fluent;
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
        // Status, warning, protection, Backup, and LOOT semantic pill/banner pairs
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

        // Direct-on-surface text, icon, and live-log/validation foreground tokens
        { "SubduedRowBase", "SubduedRowTextBrush", "WorkbenchSurfaceBaseBrush" },
        { "SubduedRowCard", "SubduedRowTextBrush", "WorkbenchSurfaceCardBrush" },
        { "EmptyStateIconBase", "EmptyStateIconBrush", "WorkbenchSurfaceBaseBrush" },
        { "EmptyStateIconCard", "EmptyStateIconBrush", "WorkbenchSurfaceCardBrush" },
        { "LogNeutralOnBase", "StatusNeutralForegroundBrush", "WorkbenchSurfaceBaseBrush" },
        { "LogWarningOnBase", "StatusWarningForegroundBrush", "WorkbenchSurfaceBaseBrush" },
        { "LogErrorOnBase", "StatusErrorForegroundBrush", "WorkbenchSurfaceBaseBrush" },
        { "ValidationErrorOnCard", "StatusErrorForegroundBrush", "WorkbenchSurfaceCardBrush" },
        { "FocusRingBase", "FocusRingBrush", "WorkbenchSurfaceBaseBrush" },
        { "FocusRingCard", "FocusRingBrush", "WorkbenchSurfaceCardBrush" },
        { "HighlightBorderBase", "StatusHighlightBorderBrush", "WorkbenchSurfaceBaseBrush" },
        { "HighlightBorderCard", "StatusHighlightBorderBrush", "WorkbenchSurfaceCardBrush" }
    };

    [Fact]
    public void WcagContrastCalculator_MatchesKnownWcag21ReferenceRatios_AndAlphaCompositesSemiTransparentSurfaces()
    {
        // W3C WCAG 2.1 boundary values: black/white = 21:1, identical = 1:1
        WcagContrastCalculator.ContrastRatio(Colors.Black, Colors.White).ShouldBe(21.0, tolerance: 0.01);
        WcagContrastCalculator.ContrastRatio(Colors.White, Colors.Black).ShouldBe(21.0, tolerance: 0.01);
        WcagContrastCalculator.ContrastRatio(Colors.White, Colors.White).ShouldBe(1.0, tolerance: 0.001);

        // Well-known WCAG AA 4.5:1 boundary on pure white (#767676 passes at 4.54:1; #777777 fails at 4.48:1)
        WcagContrastCalculator.ContrastRatio(Color.Parse("#FF767676"), Colors.White)
            .ShouldBeGreaterThanOrEqualTo(WcagContrastCalculator.WcagAaNormalTextMinimum);
        WcagContrastCalculator.ContrastRatio(Color.Parse("#FF777777"), Colors.White)
            .ShouldBeLessThan(WcagContrastCalculator.WcagAaNormalTextMinimum);

        // Transparent surface composites over actual backdrop: dark text passes on light backdrop, fails on dark backdrop
        var darkText = Color.Parse("#FF374151");
        var transparentBg = Colors.Transparent;
        WcagContrastCalculator.ContrastRatio(darkText, transparentBg, Colors.White)
            .ShouldBeGreaterThanOrEqualTo(WcagContrastCalculator.WcagAaNormalTextMinimum);
        WcagContrastCalculator.ContrastRatio(darkText, transparentBg, Color.Parse("#FF202020"))
            .ShouldBeLessThan(WcagContrastCalculator.WcagAaNormalTextMinimum);

        // Semi-transparent SolidColorBrush via Opacity property (not only Color.A) must also alpha-composite
        var semiTransparentOverlay = new SolidColorBrush(Colors.White) { Opacity = 0.2 };
        var lightForeground = new SolidColorBrush(Color.Parse("#FFFFFFFF"));
        var compositedRatio = WcagContrastCalculator.ContrastRatio(
            lightForeground,
            semiTransparentOverlay,
            Color.Parse("#FF202020"));
        compositedRatio.ShouldBeGreaterThan(8.0);
        compositedRatio.ShouldBeLessThan(16.0);
    }

    [AvaloniaFact]
    public void SemanticColors_ThemeDictionaries_DeclareIdenticalKeys_AndCoverEverySemanticBrushInContrastMatrix()
    {
        var dictionary = AvaloniaXamlLoader.Load(SemanticColorsUri).ShouldBeOfType<ResourceDictionary>();

        dictionary.ThemeDictionaries.TryGetValue(ThemeVariant.Light, out var lightProvider).ShouldBeTrue();
        dictionary.ThemeDictionaries.TryGetValue(ThemeVariant.Dark, out var darkProvider).ShouldBeTrue();
        dictionary.ThemeDictionaries.TryGetValue(FluentAvaloniaTheme.HighContrastTheme, out var hcProvider).ShouldBeTrue();

        var lightDict = lightProvider.ShouldBeOfType<ResourceDictionary>();
        var darkDict = darkProvider.ShouldBeOfType<ResourceDictionary>();
        var hcDict = hcProvider.ShouldBeOfType<ResourceDictionary>();

        var lightKeys = lightDict.Keys.OfType<string>().OrderBy(static k => k, StringComparer.Ordinal).ToArray();
        var darkKeys = darkDict.Keys.OfType<string>().OrderBy(static k => k, StringComparer.Ordinal).ToArray();
        var hcKeys = hcDict.Keys.OfType<string>().OrderBy(static k => k, StringComparer.Ordinal).ToArray();

        darkKeys.ShouldBe(lightKeys, "Dark ThemeDictionary in SemanticColors.axaml must declare the exact same keys as Light.");
        hcKeys.ShouldBe(lightKeys, "HighContrast ThemeDictionary in SemanticColors.axaml must declare the exact same keys as Light.");

        var testedForegroundKeys = SemanticBrushPairs
            .Select(static row => row.Data.Item2)
            .ToHashSet(StringComparer.Ordinal);
        var testedBackgroundKeys = SemanticBrushPairs
            .Select(static row => row.Data.Item3)
            .ToHashSet(StringComparer.Ordinal);

        // Every custom foreground, text, and icon brush declared in SemanticColors.axaml must be contrast-checked.
        var declaredForegroundKeys = lightKeys
            .Where(static k => k.EndsWith("ForegroundBrush", StringComparison.Ordinal)
                || k.EndsWith("TextBrush", StringComparison.Ordinal)
                || k.EndsWith("IconBrush", StringComparison.Ordinal))
            .ToArray();

        declaredForegroundKeys.ShouldNotBeEmpty();
        foreach (var fgKey in declaredForegroundKeys)
        {
            testedForegroundKeys.ShouldContain(
                fgKey,
                $"Declared semantic foreground brush '{fgKey}' in SemanticColors.axaml is missing from SemanticBrushPairs WCAG AA checks.");
        }

        // Every custom semantic background brush must be paired in SemanticBrushPairs so no new semantic surface escapes CI.
        var declaredBackgroundKeys = lightKeys
            .Where(static k => k.EndsWith("BackgroundBrush", StringComparison.Ordinal))
            .ToArray();

        declaredBackgroundKeys.ShouldNotBeEmpty();
        foreach (var bgKey in declaredBackgroundKeys)
        {
            testedBackgroundKeys.ShouldContain(
                bgKey,
                $"Declared semantic background brush '{bgKey}' in SemanticColors.axaml is missing from SemanticBrushPairs WCAG AA checks.");
        }
    }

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

    [AvaloniaTheory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void RenderedSemanticControls_AllStatusesProtectionsBackupStatesLootChipsAndTones_MeetWcagAaContrast(string themeName)
    {
        var variant = themeName == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;

        var controls = new List<(string Label, StatusBadge Badge)>();

        foreach (var status in Enum.GetValues<CleaningStatus>())
        {
            controls.Add(($"CleaningStatus.{status}", new CleaningStatusBadge { Status = status }));
        }

        foreach (var liveState in Enum.GetValues<CleaningLiveState>().Where(static s => s != CleaningLiveState.None))
        {
            controls.Add(($"CleaningLiveState.{liveState}", new CleaningStatusBadge { LiveState = liveState }));
        }

        controls.Add(("WarningsPill.Single", new WarningsPill { WarningCount = 1 }));
        controls.Add(("WarningsPill.Multiple", new WarningsPill { WarningCount = 3 }));

        foreach (var decision in Enum.GetValues<SkipListDecision>().Where(static d => d != SkipListDecision.Cleanable))
        {
            controls.Add(($"ProtectionBadge.{decision}", new ProtectionBadge { Decision = decision }));
        }

        foreach (var diskState in Enum.GetValues<BackupDiskState>())
        {
            controls.Add(($"BackupDiskState.{diskState}", new BackupDiskStateBadge { DiskState = diskState }));
        }

        foreach (var lootStatus in Enum.GetValues<LootCleaningStatus>())
        {
            controls.Add(($"LootStatusChip.{lootStatus}", new LootStatusChip { Status = lootStatus }));
        }

        foreach (var tone in Enum.GetValues<SemanticBadgeTone>())
        {
            controls.Add(($"StatusBadge.Tone.{tone}", new StatusBadge { Label = tone.ToString(), Tone = tone }));
        }

        var emptyState = new EmptyStateView
        {
            Title = "No Plugins Loaded",
            Description = "Select a Target Game installation to populate the Cleaning Queue.",
            ActionText = "Refresh"
        };

        var panel = new StackPanel();
        foreach (var (_, badge) in controls)
        {
            panel.Children.Add(badge);
        }

        panel.Children.Add(emptyState);

        var window = new Window
        {
            RequestedThemeVariant = variant,
            Width = 640,
            Height = 800,
            Content = new ScrollViewer { Content = panel }
        };

        window.Show();
        try
        {
            window.UpdateLayout();

            var baseSurface = ResolveSolidColor(window, "WorkbenchSurfaceBaseBrush", variant);
            var cardSurface = ResolveSolidColor(window, "WorkbenchSurfaceCardBrush", variant);

            foreach (var (label, badge) in controls)
            {
                badge.ApplyTemplate();
                badge.IsVisible.ShouldBeTrue($"{label} should be visible when rendered.");

                var border = badge.GetVisualDescendants().OfType<Border>().FirstOrDefault();
                border.ShouldNotBeNull($"{label} did not render PART_Border in {themeName} theme.");

                var textBlock = badge.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault();
                textBlock.ShouldNotBeNull($"{label} did not render PART_Label in {themeName} theme.");

                var fgBrush = textBlock!.Foreground.ShouldBeAssignableTo<ISolidColorBrush>(
                    $"{label} label foreground in {themeName} theme should resolve to ISolidColorBrush.").ShouldNotBeNull();
                var bgBrush = border!.Background.ShouldBeAssignableTo<ISolidColorBrush>(
                    $"{label} border background in {themeName} theme should resolve to ISolidColorBrush.").ShouldNotBeNull();

                var fg = WcagContrastCalculator.EffectiveColor(fgBrush);
                var bg = WcagContrastCalculator.EffectiveColor(bgBrush);

                var ratioOnBase = WcagContrastCalculator.ContrastRatio(fg, bg, baseSurface);
                ratioOnBase.ShouldBeGreaterThanOrEqualTo(
                    WcagContrastCalculator.WcagAaNormalTextMinimum,
                    $"{themeName} rendered control '{label}' (fg={fg} on bg={bg} over base={baseSurface}) contrast {ratioOnBase:F2}:1 is below WCAG AA 4.5:1.");

                var ratioOnCard = WcagContrastCalculator.ContrastRatio(fg, bg, cardSurface);
                ratioOnCard.ShouldBeGreaterThanOrEqualTo(
                    WcagContrastCalculator.WcagAaNormalTextMinimum,
                    $"{themeName} rendered control '{label}' (fg={fg} on bg={bg} over card={cardSurface}) contrast {ratioOnCard:F2}:1 is below WCAG AA 4.5:1.");

                var icon = badge.GetVisualDescendants().OfType<SymbolIcon>().FirstOrDefault();
                if (icon is not null && icon.IsVisible)
                {
                    var iconBrush = icon.Foreground.ShouldBeAssignableTo<ISolidColorBrush>(
                        $"{label} icon foreground in {themeName} theme should resolve to ISolidColorBrush.").ShouldNotBeNull();
                    var iconFg = WcagContrastCalculator.EffectiveColor(iconBrush);
                    WcagContrastCalculator.ContrastRatio(iconFg, bg, baseSurface)
                        .ShouldBeGreaterThanOrEqualTo(WcagContrastCalculator.WcagAaNormalTextMinimum);
                    WcagContrastCalculator.ContrastRatio(iconFg, bg, cardSurface)
                        .ShouldBeGreaterThanOrEqualTo(WcagContrastCalculator.WcagAaNormalTextMinimum);
                }
            }

            // Also verify EmptyStateView rendered icon & description brushes from ControlThemes.axaml.
            emptyState.ApplyTemplate();
            var emptyIcon = emptyState.GetVisualDescendants().OfType<SymbolIcon>().FirstOrDefault();
            emptyIcon.ShouldNotBeNull($"EmptyStateView did not render PART_Icon in {themeName} theme.");
            var emptyIconFg = WcagContrastCalculator.EffectiveColor(
                emptyIcon!.Foreground.ShouldBeAssignableTo<ISolidColorBrush>().ShouldNotBeNull());
            WcagContrastCalculator.ContrastRatio(emptyIconFg, baseSurface)
                .ShouldBeGreaterThanOrEqualTo(WcagContrastCalculator.WcagAaNormalTextMinimum);
            WcagContrastCalculator.ContrastRatio(emptyIconFg, cardSurface)
                .ShouldBeGreaterThanOrEqualTo(WcagContrastCalculator.WcagAaNormalTextMinimum);

            var emptyDescription = emptyState.GetVisualDescendants()
                .OfType<TextBlock>()
                .FirstOrDefault(static tb => tb.Name == "PART_Description");
            emptyDescription.ShouldNotBeNull($"EmptyStateView did not render PART_Description in {themeName} theme.");
            emptyDescription!.Opacity.ShouldBe(1.0);
            var emptyDescFg = WcagContrastCalculator.EffectiveColor(
                emptyDescription.Foreground.ShouldBeAssignableTo<ISolidColorBrush>().ShouldNotBeNull());
            WcagContrastCalculator.ContrastRatio(emptyDescFg, baseSurface)
                .ShouldBeGreaterThanOrEqualTo(WcagContrastCalculator.WcagAaNormalTextMinimum);
            WcagContrastCalculator.ContrastRatio(emptyDescFg, cardSurface)
                .ShouldBeGreaterThanOrEqualTo(WcagContrastCalculator.WcagAaNormalTextMinimum);
        }
        finally
        {
            window.Close();
        }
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

        ResolveSolidColor(window, "StatusWarningOutlineBackgroundBrush", FluentAvaloniaTheme.HighContrastTheme)
            .ShouldBe(sentinelWindow);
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
        return WcagContrastCalculator.EffectiveColor(brush);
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
