using AutoQACNative.App.ViewModels;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Settings;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.ViewModels;

public sealed class PageViewModelsTests
{
    [Fact]
    public async Task SettingsViewModel_PersistsAppearanceAndResetWindowLayout()
    {
        var settingsService = new InMemorySettingsService(new AppSettings
        {
            Ui = new UiPreferences
            {
                WindowBounds = new WindowBoundsSettings(100, 120, 1400, 900),
                InspectorWidth = 440,
                InspectorExpanded = false,
                LogDrawerHeight = 320
            }
        });

        var sut = new SettingsViewModel(settingsService);
        var resetRequested = false;
        sut.ResetWindowLayoutRequested += (_, _) => resetRequested = true;

        sut.ThemeMode = AppThemeMode.Dark;
        sut.FollowSystemAccentColor = false;
        sut.UseMicaBackdrop = false;
        sut.VerboseDiagnosticLogging = true;

        settingsService.Current.Ui.ThemeMode.ShouldBe(AppThemeMode.Dark);
        settingsService.Current.Ui.FollowSystemAccentColor.ShouldBeFalse();
        settingsService.Current.Ui.UseMicaBackdrop.ShouldBeFalse();
        settingsService.Current.VerboseDiagnosticLogging.ShouldBeTrue();

        sut.UpdatePlatformBackdropCapabilities(isHighContrastActive: true, isMicaAvailable: true);
        sut.CanToggleMicaBackdrop.ShouldBeFalse();
        sut.MicaBackdropStatusNote.ShouldContain("High Contrast");

        sut.UpdatePlatformBackdropCapabilities(isHighContrastActive: false, isMicaAvailable: false);
        sut.CanToggleMicaBackdrop.ShouldBeFalse();
        sut.MicaBackdropStatusNote.ShouldContain("unavailable");

        await sut.ResetWindowLayoutCommand.ExecuteAsync(null);
        resetRequested.ShouldBeTrue();
        settingsService.Current.Ui.WindowBounds.ShouldBeNull();
        settingsService.Current.Ui.InspectorWidth.ShouldBe(UiPreferences.DefaultInspectorWidth);
        settingsService.Current.Ui.InspectorExpanded.ShouldBeTrue();
        settingsService.Current.Ui.LogDrawerHeight.ShouldBe(UiPreferences.DefaultLogDrawerHeight);
    }

    [Fact]
    public void PageViewModels_ExposeCanonicalEmptyStatesAndLockRefreshDuringActiveRun()
    {
        var clean = new CleanViewModel();
        var report = new ReportViewModel();
        var backups = new BackupsViewModel();
        var skipList = new SkipListViewModel();

        clean.ShowEmptyState.ShouldBeTrue();
        report.ShowEmptyState.ShouldBeTrue();
        backups.ShowEmptyState.ShouldBeTrue();
        skipList.ShowEmptyState.ShouldBeTrue();

        clean.UpdateContext(TargetGame.SkyrimSE, "Skyrim SE/AE", @"C:\Skyrim\Data");
        clean.ActiveGame.ShouldBe(TargetGame.SkyrimSE);
        clean.ActiveDataDirectory.ShouldBe(@"C:\Skyrim\Data");

        clean.UpdateRunState(isRunActive: true);
        clean.RefreshCommand.CanExecute(null).ShouldBeFalse();
        clean.EmptyStateActionCommand.CanExecute(null).ShouldBeFalse();

        clean.UpdateRunState(isRunActive: false);
        clean.RefreshCommand.CanExecute(null).ShouldBeTrue();

        backups.RunCount = 2;
        backups.ShowEmptyState.ShouldBeFalse();

        skipList.HardBlockedMasterCount = 1;
        skipList.ShowEmptyState.ShouldBeFalse();
    }
}
