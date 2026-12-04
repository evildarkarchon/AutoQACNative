using AutoQACNative.App.Accessibility;
using AutoQACNative.App.ViewModels;
using AutoQACNative.App.ViewModels.Pages;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.LoadOrder;
using AutoQACNative.Core.Settings;
using NSubstitute;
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

    [Fact]
    public async Task CleanViewModel_SelectPluginsByKeys_QueuesEligiblePluginsSkipsProtectedAndReportsMissing()
    {
        var ct = TestContext.Current.CancellationToken;
        var skyrim = PluginKey.Parse("Skyrim.esm");
        var modA = PluginKey.Parse("ModA.esp");
        var modB = PluginKey.Parse("ModB.esp");
        var missing = PluginKey.Parse("Missing.esp");

        var entries = new[] { skyrim, modA, modB }
            .Select((plugin, i) => new ResolvedLoadOrderEntry(
                plugin,
                Path.Combine(@"C:\Skyrim\Data", plugin.FileName),
                i,
                new PluginHeaderInfo(
                    plugin,
                    Path.Combine(@"C:\Skyrim\Data", plugin.FileName),
                    plugin.Type == PluginType.Master ? 1u : 0u,
                    plugin.Type == PluginType.Master,
                    false,
                    false,
                    1.7f,
                    44,
                    Array.Empty<PluginKey>(),
                    DateTimeOffset.UtcNow),
                PluginActivationState.Active,
                null,
                null,
                i))
            .ToArray();

        var loadOrder = new ResolvedLoadOrder(
            TargetGame.SkyrimSE,
            @"C:\Skyrim\Data",
            null,
            null,
            entries,
            Array.Empty<UnreadablePluginDiagnostic>());

        var resolver = Substitute.For<ILoadOrderResolver>();
        resolver.Resolve(Arg.Any<LoadOrderResolutionRequest>()).Returns(loadOrder);
        resolver.ResolveTransitiveMasters(Arg.Any<ResolvedLoadOrder>(), Arg.Any<PluginKey>())
            .Returns(call =>
            {
                var target = call.ArgAt<PluginKey>(1);
                return loadOrder.TryGetPlugin(target, out var entry)
                    ? TransitiveMasterClosure.Success(target, Array.Empty<ResolvedLoadOrderEntry>(), [entry])
                    : TransitiveMasterClosure.TargetMissing(target, @"C:\Skyrim\Data");
            });

        var skipList = Substitute.For<ISkipListService>();
        skipList.Evaluate(TargetGame.SkyrimSE, skyrim).Returns(new SkipListEvaluation
        {
            TargetGame = TargetGame.SkyrimSE,
            Plugin = skyrim,
            Decision = SkipListDecision.HardBlockedMaster,
            Reason = SkipListEvaluation.HardBlockedMasterReason
        });
        skipList.Evaluate(TargetGame.SkyrimSE, modA).Returns(new SkipListEvaluation
        {
            TargetGame = TargetGame.SkyrimSE,
            Plugin = modA,
            Decision = SkipListDecision.Cleanable
        });
        skipList.Evaluate(TargetGame.SkyrimSE, modB).Returns(new SkipListEvaluation
        {
            TargetGame = TargetGame.SkyrimSE,
            Plugin = modB,
            Decision = SkipListDecision.Cleanable
        });

        var uia = new UiaAnnouncementService(TimeSpan.Zero);
        var clean = new CleanViewModel(
            resolver,
            new CleaningQueueSorter(resolver),
            skipList,
            lootMetadataService: null,
            settingsService: null,
            uiaAnnouncementService: uia);

        await clean.LoadQueueAsync(TargetGame.SkyrimSE, @"C:\Skyrim\Data", cancellationToken: ct);
        clean.AllPlugins.Single(r => r.Plugin == modB).IsQueued = true;

        var result = clean.SelectPluginsByKeys([skyrim, modA, missing]);

        result.SelectedCount.ShouldBe(1);
        result.ExcludedProtectedPlugins.ShouldBe([skyrim]);
        result.MissingFromLoadOrder.ShouldBe([missing]);
        clean.GetQueuedPluginsForExecution().ShouldBe([modA]);
        clean.AllPlugins.Single(r => r.Plugin == modB).IsQueued.ShouldBeFalse();
        clean.AllPlugins.Single(r => r.Plugin == skyrim).IsQueued.ShouldBeFalse();
        clean.StatusMessage.ShouldNotBeNull();
        clean.StatusMessage!.ShouldContain("Missing.esp");
        clean.StatusMessage!.ShouldContain("protected");
    }
}
