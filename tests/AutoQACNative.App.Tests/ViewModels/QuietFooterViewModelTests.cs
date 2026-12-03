using AutoQACNative.App.ViewModels;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.ViewModels;

public sealed class QuietFooterViewModelTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly InMemorySettingsService _settingsService = new();
    private readonly ILootMetadataService _lootMetadataService = Substitute.For<ILootMetadataService>();
    private readonly IPlatformShellService _platformShell = Substitute.For<IPlatformShellService>();
    private readonly FakeTimeProvider _timeProvider = new(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));

    public QuietFooterViewModelTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"QuietFooter_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_sandboxRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    private QuietFooterViewModel CreateSut()
        => new(_lootMetadataService, _settingsService, _platformShell, _timeProvider);

    [Fact]
    public async Task LoadMetadataAsync_DisplaysActiveTargetGameLootRepoAndFreshness()
    {
        var skyrim = ViewModelTestHarness.CreateDescriptor(TargetGame.SkyrimSE);
        var snapshot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(_sandboxRoot, TargetGame.SkyrimSE);
        _lootMetadataService.LoadAsync(TargetGame.SkyrimSE, Arg.Any<LootLoadOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(snapshot));

        var sut = CreateSut();
        sut.SetActiveGame(skyrim, @"C:\Games\SkyrimSE");
        await sut.LoadMetadataAsync(TestContext.Current.CancellationToken);

        sut.ActiveGame.ShouldBe(TargetGame.SkyrimSE);
        sut.LootRepositoryDisplay.ShouldBe("loot/skyrimse (v0.29)");
        sut.LootSourceSummary.ShouldBe("Bundled Snapshot");
        sut.HasSubduedIssue.ShouldBeFalse();
        sut.SubduedIssueLabel.ShouldBeNull();
    }

    [Fact]
    public async Task CorruptLootUserlist_SurfacesSubduedFooterTooltipIndicatorWithoutThrowing()
    {
        var skyrim = ViewModelTestHarness.CreateDescriptor(TargetGame.SkyrimSE);
        var snapshot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(
            _sandboxRoot,
            TargetGame.SkyrimSE,
            customUserlistYaml: "plugins: [unclosed");
        _lootMetadataService.LoadAsync(TargetGame.SkyrimSE, Arg.Any<LootLoadOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(snapshot));

        var sut = CreateSut();
        sut.SetActiveGame(skyrim);
        await sut.LoadMetadataAsync(TestContext.Current.CancellationToken);

        sut.HasSubduedIssue.ShouldBeTrue();
        sut.SubduedIssueLabel.ShouldBe("Userlist warning");
        sut.SubduedIssueTooltip.ShouldNotBeNullOrWhiteSpace();
        sut.SubduedIssueTooltip.ShouldContain("strictly advisory");
    }

    [Fact]
    public async Task CheckLootUpdateCommand_HandlesUpdatedNotModifiedAndFailedQuietly()
    {
        var fallout4 = ViewModelTestHarness.CreateDescriptor(TargetGame.Fallout4);
        var snapshot = await ViewModelTestHarness.CreateRealLootSnapshotAsync(_sandboxRoot, TargetGame.Fallout4);

        _lootMetadataService.RefreshMasterlistAsync(TargetGame.Fallout4, true, Arg.Any<LootLoadOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LootRefreshResult(
                LootRefreshOutcome.Updated,
                snapshot,
                ETag: "\"v1\"",
                CheckedAtUtc: _timeProvider.GetUtcNow())));

        var sut = CreateSut();
        sut.SetActiveGame(fallout4);

        await sut.CheckLootUpdateCommand.ExecuteAsync(null);
        sut.LastRefreshStatusMessage.ShouldBe("LOOT masterlist updated.");
        sut.HasSubduedIssue.ShouldBeFalse();

        // Now simulate a network failure: stays quiet in the footer with subdued indicator.
        _lootMetadataService.RefreshMasterlistAsync(TargetGame.Fallout4, true, Arg.Any<LootLoadOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new LootRefreshResult(
                LootRefreshOutcome.Failed,
                snapshot,
                Warning: new LootDiagnosticWarning(LootDiagnosticCodes.RefreshFailed, "HTTP 503 Service Unavailable"))));

        await sut.CheckLootUpdateCommand.ExecuteAsync(null);
        sut.HasSubduedIssue.ShouldBeTrue();
        sut.SubduedIssueLabel.ShouldBe("Update check failed");
        sut.SubduedIssueTooltip.ShouldNotBeNull();
        sut.SubduedIssueTooltip!.ShouldContain("HTTP 503");
        sut.LastRefreshStatusMessage.ShouldNotBeNull();
        sut.LastRefreshStatusMessage!.ShouldContain("Refresh failed");

        // Even an unexpected exception from the service never escapes to crash the UI.
        _lootMetadataService.RefreshMasterlistAsync(TargetGame.Fallout4, true, Arg.Any<LootLoadOptions>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("DNS resolution failed"));

        await sut.CheckLootUpdateCommand.ExecuteAsync(null);
        sut.HasSubduedIssue.ShouldBeTrue();
        sut.SubduedIssueTooltip.ShouldNotBeNull();
        sut.SubduedIssueTooltip!.ShouldContain("DNS resolution failed");
    }

    [Fact]
    public void CheckLootUpdateCommand_IsDisabledDuringActiveRun()
    {
        var skyrim = ViewModelTestHarness.CreateDescriptor(TargetGame.SkyrimSE);
        var sut = CreateSut();
        sut.SetActiveGame(skyrim);

        sut.CheckLootUpdateCommand.CanExecute(null).ShouldBeTrue();

        sut.UpdateRunState(isRunActive: true);
        sut.CheckLootUpdateCommand.CanExecute(null).ShouldBeFalse();

        sut.UpdateRunState(isRunActive: false);
        sut.CheckLootUpdateCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public async Task QuietAppUpdatePill_OpensReleaseUrlAndPersistsDismissalPerVersion()
    {
        var sut = CreateSut();
        sut.IsAppUpdatePillVisible.ShouldBeFalse();

        var v110 = new AppUpdateNotification(
            "1.1.0",
            new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.1.0"),
            "Bug fixes and LOOT snapshot refresh.");

        sut.SetAvailableAppUpdate(v110);

        sut.IsAppUpdatePillVisible.ShouldBeTrue();
        sut.AppUpdatePillLabel.ShouldBe("Update v1.1.0 available");

        sut.OpenAppUpdateReleaseCommand.Execute(null);
        _platformShell.Received(1).OpenUrl(v110.ReleaseUrl);

        await sut.DismissAppUpdateCommand.ExecuteAsync(null);

        sut.IsAppUpdatePillVisible.ShouldBeFalse();
        _settingsService.Current.DismissedUpdateVersion.ShouldBe("1.1.0");

        // Re-setting the dismissed version keeps the pill hidden.
        sut.SetAvailableAppUpdate(v110);
        sut.IsAppUpdatePillVisible.ShouldBeFalse();

        // A newer release version re-shows the quiet pill.
        var v120 = new AppUpdateNotification(
            "1.2.0",
            new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.2.0"));
        sut.SetAvailableAppUpdate(v120);
        sut.IsAppUpdatePillVisible.ShouldBeTrue();
        sut.AppUpdatePillLabel.ShouldBe("Update v1.2.0 available");
    }
}
