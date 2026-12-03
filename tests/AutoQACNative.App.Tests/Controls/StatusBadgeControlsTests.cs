using AutoQACNative.App.Controls;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Controls;

public sealed class StatusBadgeControlsTests
{
    private static readonly Uri WorkbenchThemeUri = new("avares://AutoQACNative.App/Themes/WorkbenchTheme.axaml");

    [AvaloniaTheory]
    [InlineData(CleaningStatus.Cleaned, Symbol.CheckmarkCircle, IconVariant.Filled, "Cleaned", SemanticBadgeTone.Success)]
    [InlineData(CleaningStatus.WouldClean, Symbol.Beaker, IconVariant.Filled, "Would Clean", SemanticBadgeTone.DryRun)]
    [InlineData(CleaningStatus.AlreadyClean, Symbol.CheckmarkCircle, IconVariant.Regular, "Already Clean", SemanticBadgeTone.Neutral)]
    [InlineData(CleaningStatus.Skipped, Symbol.SubtractCircle, IconVariant.Regular, "Skipped", SemanticBadgeTone.Muted)]
    [InlineData(CleaningStatus.Failed, Symbol.ErrorCircle, IconVariant.Filled, "Failed", SemanticBadgeTone.Error)]
    [InlineData(CleaningStatus.Cancelled, Symbol.DismissCircle, IconVariant.Filled, "Cancelled", SemanticBadgeTone.Warning)]
    [InlineData(CleaningStatus.NotRun, Symbol.Circle, IconVariant.Regular, "Not Run", SemanticBadgeTone.Muted)]
    public void CleaningStatusBadge_MapsAllSevenCanonicalStatuses_WithDistinctIconAndLabel(
        CleaningStatus status,
        Symbol expectedSymbol,
        IconVariant expectedVariant,
        string expectedLabel,
        SemanticBadgeTone expectedTone)
    {
        var badge = new CleaningStatusBadge { Status = status };
        using var host = MountInThemedWindow(badge, ThemeVariant.Light);

        badge.IsVisible.ShouldBeTrue();
        badge.IconSymbol.ShouldBe(expectedSymbol);
        badge.IconVariant.ShouldBe(expectedVariant);
        badge.Label.ShouldBe(expectedLabel);
        badge.Tone.ShouldBe(expectedTone);
        AutomationProperties.GetName(badge).ShouldBe(expectedLabel);

        var icon = badge.GetVisualDescendants().OfType<SymbolIcon>().Single();
        icon.IsVisible.ShouldBeTrue();
        icon.Symbol.ShouldBe(expectedSymbol);
        icon.IconVariant.ShouldBe(expectedVariant);
        AutomationProperties.GetAccessibilityView(icon).ShouldBe(AccessibilityView.Raw);

        var label = badge.GetVisualDescendants().OfType<TextBlock>().Single();
        label.Text.ShouldBe(expectedLabel);
    }

    [AvaloniaTheory]
    [InlineData(CleaningLiveState.Queued, Symbol.Clock, IconVariant.Regular, "Queued", SemanticBadgeTone.Neutral)]
    [InlineData(CleaningLiveState.Cleaning, Symbol.ArrowSync, IconVariant.Regular, "Cleaning…", SemanticBadgeTone.LiveActive)]
    [InlineData(CleaningLiveState.Committing, Symbol.LockClosed, IconVariant.Filled, "Committing…", SemanticBadgeTone.CommitLock)]
    public void CleaningStatusBadge_LiveStateTakesPrecedenceOverStaticStatus(
        CleaningLiveState liveState,
        Symbol expectedSymbol,
        IconVariant expectedVariant,
        string expectedLabel,
        SemanticBadgeTone expectedTone)
    {
        var badge = new CleaningStatusBadge
        {
            Status = CleaningStatus.NotRun,
            LiveState = liveState
        };
        using var host = MountInThemedWindow(badge, ThemeVariant.Dark);

        badge.IsVisible.ShouldBeTrue();
        badge.IconSymbol.ShouldBe(expectedSymbol);
        badge.IconVariant.ShouldBe(expectedVariant);
        badge.Label.ShouldBe(expectedLabel);
        badge.Tone.ShouldBe(expectedTone);
        AutomationProperties.GetName(badge).ShouldBe(expectedLabel);

        if (liveState == CleaningLiveState.Committing)
        {
            AutomationProperties.GetHelpText(badge).ShouldNotBeNullOrWhiteSpace();
        }
    }

    [AvaloniaFact]
    public void WarningsPill_RendersOrthogonalWarningTriangleAndPluralizesCount()
    {
        var pill = new WarningsPill { WarningCount = 0 };
        using var host = MountInThemedWindow(pill, ThemeVariant.Light);

        pill.IsVisible.ShouldBeFalse();

        pill.WarningCount = 1;
        pill.IsVisible.ShouldBeTrue();
        pill.IconSymbol.ShouldBe(Symbol.Warning);
        pill.IconVariant.ShouldBe(IconVariant.Filled);
        pill.Label.ShouldBe("1 warning");
        pill.Tone.ShouldBe(SemanticBadgeTone.Warning);
        AutomationProperties.GetName(pill).ShouldBe("1 warning");

        pill.WarningCount = 4;
        pill.Label.ShouldBe("4 warnings");
        AutomationProperties.GetName(pill).ShouldBe("4 warnings");
    }

    [AvaloniaTheory]
    [InlineData(SkipListDecision.HardBlockedMaster, Symbol.ShieldProhibited, IconVariant.Filled, "Hard-Blocked", SemanticBadgeTone.OutlineError)]
    [InlineData(SkipListDecision.SkippedByBundledRule, Symbol.Prohibited, IconVariant.Regular, "Skip List (Bundled)", SemanticBadgeTone.Muted)]
    [InlineData(SkipListDecision.SkippedByUserRule, Symbol.Prohibited, IconVariant.Regular, "Skip List (User)", SemanticBadgeTone.Muted)]
    [InlineData(SkipListDecision.AllowedByUserOverride, Symbol.ShieldTask, IconVariant.Filled, "Override Active", SemanticBadgeTone.OutlineWarning)]
    public void ProtectionBadge_MapsAllSkipListDecisions_WithFullOpacityAndAccessibleLabels(
        SkipListDecision decision,
        Symbol expectedSymbol,
        IconVariant expectedVariant,
        string expectedLabel,
        SemanticBadgeTone expectedTone)
    {
        var badge = new ProtectionBadge { Decision = decision };
        using var host = MountInThemedWindow(badge, ThemeVariant.Light);

        badge.IsVisible.ShouldBeTrue();
        badge.Opacity.ShouldBe(1.0);
        badge.IconSymbol.ShouldBe(expectedSymbol);
        badge.IconVariant.ShouldBe(expectedVariant);
        badge.Label.ShouldBe(expectedLabel);
        badge.Tone.ShouldBe(expectedTone);
        AutomationProperties.GetName(badge).ShouldBe(expectedLabel);
        AutomationProperties.GetHelpText(badge).ShouldNotBeNullOrWhiteSpace();
    }

    [AvaloniaFact]
    public void ProtectionBadge_HidesWhenCleanableByDefault()
    {
        var badge = new ProtectionBadge { Decision = SkipListDecision.Cleanable };
        using var host = MountInThemedWindow(badge, ThemeVariant.Light);

        badge.IsVisible.ShouldBeFalse();
    }

    [AvaloniaTheory]
    [InlineData(BackupDiskState.MatchesPreClean, Symbol.Checkmark, IconVariant.Regular, "Matches Pre-Clean", SemanticBadgeTone.Success)]
    [InlineData(BackupDiskState.MatchesPostClean, Symbol.Info, IconVariant.Regular, "Matches Post-Clean", SemanticBadgeTone.DryRun)]
    [InlineData(BackupDiskState.Crc32Drift, Symbol.Warning, IconVariant.Filled, "CRC-32 Drift", SemanticBadgeTone.Warning)]
    [InlineData(BackupDiskState.FileMissing, Symbol.ErrorCircle, IconVariant.Filled, "File Missing", SemanticBadgeTone.Error)]
    public void BackupDiskStateBadge_MapsAllFourBackupDiskStates(
        BackupDiskState state,
        Symbol expectedSymbol,
        IconVariant expectedVariant,
        string expectedLabel,
        SemanticBadgeTone expectedTone)
    {
        var badge = new BackupDiskStateBadge { DiskState = state };
        using var host = MountInThemedWindow(badge, ThemeVariant.Dark);

        badge.IsVisible.ShouldBeTrue();
        badge.IconSymbol.ShouldBe(expectedSymbol);
        badge.IconVariant.ShouldBe(expectedVariant);
        badge.Label.ShouldBe(expectedLabel);
        badge.Tone.ShouldBe(expectedTone);
        AutomationProperties.GetName(badge).ShouldBe(expectedLabel);
    }

    [AvaloniaFact]
    public void LootStatusChip_MapsKnownDirtyKnownCleanAndUnknown_WithSubduedOutlineOnlyStyling()
    {
        var dirtyChip = new LootStatusChip { Status = LootCleaningStatus.KnownDirty };
        var cleanChip = new LootStatusChip { Status = LootCleaningStatus.KnownClean };
        var unknownChip = new LootStatusChip
        {
            Status = LootCleaningStatus.Unknown,
            UnknownReason = LootUnknownReason.UnrecognizedCrc
        };

        var panel = new StackPanel { Children = { dirtyChip, cleanChip, unknownChip } };
        using var host = MountInThemedWindow(panel, ThemeVariant.Light);

        dirtyChip.IconSymbol.ShouldBe(Symbol.Info);
        dirtyChip.IconVariant.ShouldBe(IconVariant.Regular);
        dirtyChip.Label.ShouldBe("LOOT: Dirty");
        dirtyChip.Tone.ShouldBe(SemanticBadgeTone.AdvisoryLoot);
        dirtyChip.Background.ShouldBeAssignableTo<ISolidColorBrush>()!.Color.A.ShouldBe((byte)0);

        cleanChip.IconSymbol.ShouldBe(Symbol.Checkmark);
        cleanChip.IconVariant.ShouldBe(IconVariant.Regular);
        cleanChip.Label.ShouldBe("LOOT: Clean");
        cleanChip.Tone.ShouldBe(SemanticBadgeTone.AdvisoryLoot);
        cleanChip.Background.ShouldBeAssignableTo<ISolidColorBrush>()!.Color.A.ShouldBe((byte)0);

        unknownChip.IconSymbol.ShouldBeNull();
        unknownChip.HasIcon.ShouldBeFalse();
        unknownChip.Label.ShouldBe("LOOT: Unknown");
        unknownChip.Tone.ShouldBe(SemanticBadgeTone.AdvisoryLoot);
        AutomationProperties.GetHelpText(unknownChip).ShouldNotBeNull().ShouldContain("CRC-32");
        unknownChip.GetVisualDescendants().OfType<SymbolIcon>().Single().IsVisible.ShouldBeFalse();
    }

    [AvaloniaFact]
    public void AllBadges_RenderCleanlyInHighContrastWithOneDipBorder()
    {
        var panel = new StackPanel
        {
            Children =
            {
                new CleaningStatusBadge { Status = CleaningStatus.Cleaned },
                new WarningsPill { WarningCount = 2 },
                new ProtectionBadge { Decision = SkipListDecision.HardBlockedMaster },
                new ProtectionBadge { Decision = SkipListDecision.AllowedByUserOverride },
                new BackupDiskStateBadge { DiskState = BackupDiskState.Crc32Drift },
                new LootStatusChip { Status = LootCleaningStatus.KnownDirty }
            }
        };

        using var host = MountInThemedWindow(panel, FluentAvaloniaTheme.HighContrastTheme);

        foreach (var badge in panel.Children.OfType<StatusBadge>())
        {
            var border = badge.GetVisualDescendants().OfType<Border>().First();
            border.BorderThickness.ShouldBe(new Thickness(1));
            border.BorderBrush.ShouldNotBeNull();
            border.Background.ShouldNotBeNull();
        }
    }

    [AvaloniaFact]
    public void CleaningStatusBadge_UpdatesLiveThroughQueuedCleaningCommittingToCleaned_AndAcrossThemeSwitches()
    {
        var badge = new CleaningStatusBadge
        {
            Status = CleaningStatus.NotRun,
            LiveState = CleaningLiveState.Queued
        };

        var window = new Window
        {
            RequestedThemeVariant = ThemeVariant.Light,
            Width = 400,
            Height = 200
        };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false });
        window.Styles.Add(new StyleInclude(WorkbenchThemeUri) { Source = WorkbenchThemeUri });
        window.Content = badge;
        window.Show();
        window.UpdateLayout();

        try
        {
            badge.Label.ShouldBe("Queued");
            badge.IconSymbol.ShouldBe(Symbol.Clock);

            badge.LiveState = CleaningLiveState.Cleaning;
            badge.Label.ShouldBe("Cleaning…");
            badge.IconSymbol.ShouldBe(Symbol.ArrowSync);
            badge.Tone.ShouldBe(SemanticBadgeTone.LiveActive);

            badge.LiveState = CleaningLiveState.Committing;
            badge.Label.ShouldBe("Committing…");
            badge.IconSymbol.ShouldBe(Symbol.LockClosed);
            badge.Tone.ShouldBe(SemanticBadgeTone.CommitLock);

            badge.LiveState = CleaningLiveState.None;
            badge.Status = CleaningStatus.Cleaned;
            badge.Label.ShouldBe("Cleaned");
            badge.IconSymbol.ShouldBe(Symbol.CheckmarkCircle);
            badge.Tone.ShouldBe(SemanticBadgeTone.Success);

            var lightBg = badge.Background.ShouldBeAssignableTo<ISolidColorBrush>()!.Color;

            window.RequestedThemeVariant = ThemeVariant.Dark;
            window.UpdateLayout();
            var darkBg = badge.Background.ShouldBeAssignableTo<ISolidColorBrush>()!.Color;
            darkBg.ShouldNotBe(lightBg);

            window.RequestedThemeVariant = FluentAvaloniaTheme.HighContrastTheme;
            window.UpdateLayout();
            var hcBorder = badge.GetVisualDescendants().OfType<Border>().First();
            hcBorder.BorderThickness.ShouldBe(new Thickness(1));
        }
        finally
        {
            window.Close();
        }
    }

    private static IDisposable MountInThemedWindow(Control content, ThemeVariant variant)
    {
        var window = new Window
        {
            RequestedThemeVariant = variant,
            Width = 600,
            Height = 400
        };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false });
        window.Styles.Add(new StyleInclude(WorkbenchThemeUri) { Source = WorkbenchThemeUri });
        window.Content = content;
        window.Show();
        window.UpdateLayout();
        return new WindowCloser(window);
    }

    private sealed class WindowCloser(Window window) : IDisposable
    {
        public void Dispose() => window.Close();
    }
}
