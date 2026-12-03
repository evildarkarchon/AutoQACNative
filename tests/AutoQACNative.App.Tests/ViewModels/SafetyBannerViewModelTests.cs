using AutoQACNative.App.ViewModels;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.ViewModels;

public sealed class SafetyBannerViewModelTests
{
    private readonly InMemorySettingsService _settingsService = new();
    private readonly ISkipListService _skipListService = Substitute.For<ISkipListService>();
    private readonly IDiskSpaceProbe _diskSpaceProbe = Substitute.For<IDiskSpaceProbe>();
    private readonly IPlatformShellService _platformShell = Substitute.For<IPlatformShellService>();

    private SafetyBannerViewModel CreateSut()
        => new(_settingsService, _skipListService, _diskSpaceProbe, _platformShell);

    [Fact]
    public void SafetyBannerKind_OnlyDefinesActionableSafetyAndBlockingConditions_NeverLootOrAppUpdate()
    {
        var kinds = Enum.GetNames<SafetyBannerKind>();

        kinds.ShouldBe(
            [
                nameof(SafetyBannerKind.CorruptSkipList),
                nameof(SafetyBannerKind.InPlaceBackupsDisabled),
                nameof(SafetyBannerKind.QuarantinedSettings),
                nameof(SafetyBannerKind.MissingMasters),
                nameof(SafetyBannerKind.LowDiskSpace),
                nameof(SafetyBannerKind.UnsafeInstallInsideData)
            ],
            ignoreOrder: true);
    }

    [Fact]
    public async Task InPlaceBackupsDisabled_ShowsCriticalNonDismissibleBanner_AndEnableActionFixesIt()
    {
        await _settingsService.UpdateAsync(static s => s with { BackupEnabled = false }, TestContext.Current.CancellationToken);
        var sut = CreateSut();

        sut.EvaluateSettingsAndSkipList(_settingsService.Current, TargetGameSettings.Default);

        sut.HasBanners.ShouldBeTrue();
        sut.HasCriticalBanner.ShouldBeTrue();
        var banner = sut.Banners.ShouldHaveSingleItem();
        banner.Kind.ShouldBe(SafetyBannerKind.InPlaceBackupsDisabled);
        banner.Severity.ShouldBe(SafetyBannerSeverity.Critical);
        banner.IsAssertive.ShouldBeTrue();
        banner.IsDismissible.ShouldBeFalse();
        banner.PrimaryActionLabel.ShouldBe("Enable Backups");
        sut.AssertiveAnnouncementText.ShouldContain("In-Place Backups Disabled");

        // Dismiss must be ignored for critical non-dismissible banners.
        sut.DismissBanner(SafetyBannerKind.InPlaceBackupsDisabled);
        sut.Banners.Count.ShouldBe(1);

        // Activating the primary action persists BackupEnabled=true and clears the banner.
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)banner.PrimaryActionCommand!).ExecuteAsync(null);
        _settingsService.Current.BackupEnabled.ShouldBeTrue();
        sut.HasBanners.ShouldBeFalse();
    }

    [Fact]
    public async Task AlternateOutputMode_DoesNotShowInPlaceBackupsDisabledBanner()
    {
        await _settingsService.UpdateAsync(static s => s with { BackupEnabled = false }, TestContext.Current.CancellationToken);
        var sut = CreateSut();

        var altGameSettings = new TargetGameSettings { AlternateOutputEnabled = true, AlternateOutputDir = @"D:\CleanedOut" };
        sut.EvaluateSettingsAndSkipList(_settingsService.Current, altGameSettings);

        sut.HasBanners.ShouldBeFalse();
    }

    [Fact]
    public async Task CorruptSkipList_BlocksExecution_SupportsRepairAndResetActions()
    {
        var corruptError = new SkipListLoadError(@"C:\Config\skiplist.json", "Unexpected JSON token at line 3.");
        _skipListService.IsCorrupt.Returns(true);
        _skipListService.LoadError.Returns(corruptError);

        var sut = CreateSut();
        var recoveredRaised = false;
        sut.SkipListRecovered += (_, _) => recoveredRaised = true;

        sut.EvaluateSettingsAndSkipList(_settingsService.Current, TargetGameSettings.Default);

        sut.IsExecutionBlocked.ShouldBeTrue();
        sut.ExecutionBlockedReason.ShouldNotBeNullOrWhiteSpace();
        var banner = sut.Banners.ShouldHaveSingleItem();
        banner.Kind.ShouldBe(SafetyBannerKind.CorruptSkipList);
        banner.Severity.ShouldBe(SafetyBannerSeverity.Critical);
        banner.IsDismissible.ShouldBeFalse();
        banner.PrimaryActionLabel.ShouldNotBeNull();
        banner.PrimaryActionLabel!.ShouldContain("Repair");
        banner.SecondaryActionLabel.ShouldNotBeNull();
        banner.SecondaryActionLabel!.ShouldContain("Reset");

        // Repair opens skiplist.json via IPlatformShellService.
        banner.PrimaryActionCommand!.Execute(null);
        _platformShell.Received(1).OpenFile(@"C:\Config\skiplist.json");

        // Reset calls ResetCorruptFileAsync(quarantineCorruptCopy: true) and unblocks when healthy.
        _skipListService.ResetCorruptFileAsync(true, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>(@"C:\Config\skiplist.json.corrupt.20261203"));
        _skipListService.When(s => s.ResetCorruptFileAsync(true, Arg.Any<CancellationToken>()))
            .Do(_ =>
            {
                _skipListService.IsCorrupt.Returns(false);
                _skipListService.LoadError.Returns((SkipListLoadError?)null);
            });

        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)banner.SecondaryActionCommand!).ExecuteAsync(null);

        sut.IsExecutionBlocked.ShouldBeFalse();
        sut.HasBanners.ShouldBeFalse();
        recoveredRaised.ShouldBeTrue();
    }

    [Fact]
    public void QuarantinedSettings_ShowsDismissibleWarningWithRevealAction()
    {
        _settingsService.LastLoadWarning = new SettingsLoadWarning(
            @"C:\Config\settings.json",
            @"C:\Config\settings.json.corrupt.20261203",
            "Invalid JSON syntax");
        var sut = CreateSut();

        sut.EvaluateSettingsAndSkipList(_settingsService.Current, TargetGameSettings.Default);

        var banner = sut.Banners.ShouldHaveSingleItem();
        banner.Kind.ShouldBe(SafetyBannerKind.QuarantinedSettings);
        banner.Severity.ShouldBe(SafetyBannerSeverity.Warning);
        banner.IsAssertive.ShouldBeFalse();
        banner.IsDismissible.ShouldBeTrue();

        banner.PrimaryActionCommand!.Execute(null);
        _platformShell.Received(1).RevealFileInExplorer(@"C:\Config\settings.json.corrupt.20261203");

        banner.DismissCommand!.Execute(null);
        sut.HasBanners.ShouldBeFalse();
    }

    [Fact]
    public void MissingMasters_ShowsWarningBannerListingAffectedPlugins()
    {
        var sut = CreateSut();

        sut.UpdateMissingMasters(["BrokenPatch.esp", "DependentAddon.esp"]);

        var banner = sut.Banners.ShouldHaveSingleItem();
        banner.Kind.ShouldBe(SafetyBannerKind.MissingMasters);
        banner.Severity.ShouldBe(SafetyBannerSeverity.Warning);
        banner.IsDismissible.ShouldBeFalse();
        banner.Message.ShouldContain("BrokenPatch.esp");
        banner.Message.ShouldContain("DependentAddon.esp");

        sut.UpdateMissingMasters([]);
        sut.HasBanners.ShouldBeFalse();
    }

    [Fact]
    public void LowDiskSpace_EvaluatesDiskProbeAndShowsDismissibleWarning()
    {
        _diskSpaceProbe.GetVolumeKey(@"C:\Backups").Returns(@"C:\");
        _diskSpaceProbe.TryGetAvailableFreeSpaceBytes(@"C:\Backups").Returns(50L * 1024 * 1024);

        var sut = CreateSut();
        sut.EvaluateLowDiskSpace(@"C:\Backups", 250L * 1024 * 1024);

        var banner = sut.Banners.ShouldHaveSingleItem();
        banner.Kind.ShouldBe(SafetyBannerKind.LowDiskSpace);
        banner.Severity.ShouldBe(SafetyBannerSeverity.Warning);
        banner.IsDismissible.ShouldBeTrue();
        banner.Message.ShouldContain("50");
        banner.Message.ShouldContain("250");

        banner.DismissCommand!.Execute(null);
        sut.HasBanners.ShouldBeFalse();
    }

    [Fact]
    public void UnsafeInstallInsideData_ShowsDismissibleWarning()
    {
        var env = ViewModelTestHarness.CreateEnvironment(
            TargetGame.SkyrimSE,
            isUnsafeInstallLocation: true,
            unsafeInstallWarning: "Move AutoQACNative out of Data/.");

        var sut = CreateSut();
        sut.EvaluateEnvironmentSafety(env);

        var banner = sut.Banners.ShouldHaveSingleItem();
        banner.Kind.ShouldBe(SafetyBannerKind.UnsafeInstallInsideData);
        banner.Severity.ShouldBe(SafetyBannerSeverity.Warning);
        banner.IsDismissible.ShouldBeTrue();
        banner.Message.ShouldContain("Move AutoQACNative out of Data/.");

        banner.DismissCommand!.Execute(null);
        sut.HasBanners.ShouldBeFalse();
    }

    [Fact]
    public async Task CriticalBannersOrderBeforeWarnings_AndMutatingActionsLockDuringActiveRun()
    {
        await _settingsService.UpdateAsync(static s => s with { BackupEnabled = false }, TestContext.Current.CancellationToken);
        _settingsService.LastLoadWarning = new SettingsLoadWarning("a", "b", "corrupt");
        _skipListService.IsCorrupt.Returns(true);
        _skipListService.LoadError.Returns(new SkipListLoadError(@"C:\skiplist.json", "bad schema"));

        var sut = CreateSut();
        sut.EvaluateSettingsAndSkipList(_settingsService.Current, TargetGameSettings.Default);
        sut.UpdateMissingMasters(["Broken.esp"]);

        sut.Banners.Select(static b => b.Kind).ShouldBe(
        [
            SafetyBannerKind.CorruptSkipList,
            SafetyBannerKind.InPlaceBackupsDisabled,
            SafetyBannerKind.QuarantinedSettings,
            SafetyBannerKind.MissingMasters
        ]);

        sut.UpdateRunState(isRunActive: true);
        sut.EnableBackupsCommand.CanExecute(null).ShouldBeFalse();
        sut.ResetCorruptSkipListCommand.CanExecute(null).ShouldBeFalse();
        sut.ReloadSkipListCommand.CanExecute(null).ShouldBeFalse();

        sut.UpdateRunState(isRunActive: false);
        sut.EnableBackupsCommand.CanExecute(null).ShouldBeTrue();
        sut.ResetCorruptSkipListCommand.CanExecute(null).ShouldBeTrue();
    }
}
