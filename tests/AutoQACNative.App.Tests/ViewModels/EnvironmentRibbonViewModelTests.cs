using AutoQACNative.App.ViewModels;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.ViewModels;

public sealed class EnvironmentRibbonViewModelTests
{
    private readonly InMemorySettingsService _settingsService = new();
    private readonly IGameDiscoveryService _discoveryService = Substitute.For<IGameDiscoveryService>();
    private readonly IAlternateOutputService _alternateOutputService = Substitute.For<IAlternateOutputService>();
    private readonly IGameRegistry _gameRegistry;
    private readonly ITargetGameDescriptor _skyrim;
    private readonly ITargetGameDescriptor _fallout4;

    public EnvironmentRibbonViewModelTests()
    {
        _gameRegistry = ViewModelTestHarness.CreateGameRegistry(out _skyrim, out _fallout4);

        _discoveryService.ResolveEnvironment(TargetGame.SkyrimSE, Arg.Any<TargetGameSettings?>())
            .Returns(_ => ViewModelTestHarness.CreateEnvironment(TargetGame.SkyrimSE, RuntimeEnvironmentKind.Mo2Usvfs));
        _discoveryService.ResolveEnvironment(TargetGame.Fallout4, Arg.Any<TargetGameSettings?>())
            .Returns(_ => ViewModelTestHarness.CreateEnvironment(TargetGame.Fallout4, RuntimeEnvironmentKind.VortexDeployed, @"D:\Games\Fallout4\Data"));

        _alternateOutputService.ValidateOutputDirectory(Arg.Any<string>(), Arg.Any<string?>())
            .Returns(call =>
            {
                var dataDir = call.ArgAt<string>(0);
                var outDir = call.ArgAt<string?>(1);
                if (string.IsNullOrWhiteSpace(outDir))
                {
                    return new AlternateOutputValidationResult(false, null, "Alternate Output Directory is required.");
                }

                if (outDir.StartsWith(dataDir, StringComparison.OrdinalIgnoreCase))
                {
                    return new AlternateOutputValidationResult(false, null, "Alternate Output Directory must be outside Data/.");
                }

                return new AlternateOutputValidationResult(true, outDir);
            });
    }

    private EnvironmentRibbonViewModel CreateSut(LaunchOptions? launchOptions = null)
        => new(_gameRegistry, _settingsService, _discoveryService, _alternateOutputService, launchOptions ?? LaunchOptions.Empty);

    [Theory]
    [InlineData(RuntimeEnvironmentKind.Mo2Usvfs, "MO2 USVFS", "Overwrite")]
    [InlineData(RuntimeEnvironmentKind.VortexDeployed, "Vortex Deployed", "Deploy Mods")]
    [InlineData(RuntimeEnvironmentKind.ManualOverride, "Manual Override", "Plugins.txt")]
    [InlineData(RuntimeEnvironmentKind.NativeDirect, "Native", "Steam/GOG")]
    public void EnvironmentBadge_FormatsCanonicalLabelAndContextualSetupTooltip(
        RuntimeEnvironmentKind kind,
        string expectedLabel,
        string expectedTooltipFragment)
    {
        _discoveryService.ResolveEnvironment(TargetGame.SkyrimSE, Arg.Any<TargetGameSettings?>())
            .Returns(ViewModelTestHarness.CreateEnvironment(
                TargetGame.SkyrimSE,
                kind,
                isManualOverride: kind == RuntimeEnvironmentKind.ManualOverride));

        var sut = CreateSut();

        sut.EnvironmentBadgeLabel.ShouldBe(expectedLabel);
        sut.EnvironmentHelpTooltip.ShouldContain(expectedTooltipFragment);
    }

    [Fact]
    public void LaunchGameOverride_SelectsOverriddenGameWithoutMutatingSavedLastSelectedGame()
    {
        _settingsService.Current.LastSelectedGame.ShouldBe(TargetGame.SkyrimSE);

        var sut = CreateSut(new LaunchOptions(InitialGameOverride: TargetGame.Fallout4));

        sut.SelectedGame.ShouldBeSameAs(_fallout4);
        _settingsService.Current.LastSelectedGame.ShouldBe(TargetGame.SkyrimSE);
        _settingsService.UpdateCallCount.ShouldBe(0);

        // User-driven Target Game switch persists LastSelectedGame.
        sut.SelectedGame = _skyrim;
        _settingsService.Current.LastSelectedGame.ShouldBe(TargetGame.SkyrimSE);
        _settingsService.UpdateCallCount.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void InstallDropdown_IncludesDetectedStoresAndManualOverride()
    {
        var sut = CreateSut();

        sut.AvailableInstallOptions.Select(static o => o.DisplayLabel)
            .ShouldBe(["Steam", "GOG", "Manual Data/ Override"]);
        sut.SelectedInstallOption.ShouldNotBeNull();
        sut.SelectedInstallOption!.Edition.ShouldBe(StoreEdition.Steam);
    }

    [Fact]
    public async Task OutputBackupPopover_TogglesInPlaceBackupRetentionAndAlternateOutputModes()
    {
        var sut = CreateSut();
        sut.QueuedPluginCount = 3;

        sut.OutputStatusPillLabel.ShouldBe("In-Place · Backup ON (5)");
        sut.IsBackupDisabledWarning.ShouldBeFalse();
        sut.IsOutputPopoverOpen.ShouldBeFalse();

        sut.ToggleOutputPopoverCommand.Execute(null);
        sut.IsOutputPopoverOpen.ShouldBeTrue();

        await sut.SetBackupRetentionCountAsync(null);
        sut.OutputStatusPillLabel.ShouldBe("In-Place · Backup ON (Unlimited)");
        sut.IsBackupRetentionUnlimited.ShouldBeTrue();

        await sut.SetBackupEnabledAsync(false);
        sut.OutputStatusPillLabel.ShouldBe("In-Place · Backup OFF");
        sut.IsBackupDisabledWarning.ShouldBeTrue();

        // Switch to Alternate Output without directory -> Clean blocked, Dry Run still allowed!
        await sut.SetAlternateOutputModeAsync();
        sut.IsAlternateOutputEnabled.ShouldBeTrue();
        sut.IsAlternateOutputValid.ShouldBeFalse();
        sut.OutputStatusPillLabel.ShouldBe("Alternate Output (Loose)");
        sut.CleanCommand.CanExecute(null).ShouldBeFalse();
        sut.DryRunCommand.CanExecute(null).ShouldBeTrue();

        // Reject directory inside Data/
        await sut.SetAlternateOutputDirectoryAsync(@"C:\Games\SkyrimSE\Data\Cleaned");
        sut.IsAlternateOutputValid.ShouldBeFalse();
        sut.AlternateOutputValidationError.ShouldNotBeNullOrWhiteSpace();
        sut.CleanCommand.CanExecute(null).ShouldBeFalse();

        // Accept directory outside Data/ and toggle .zip
        await sut.SetAlternateOutputDirectoryAsync(@"D:\AutoQAC_Cleaned");
        await sut.SetAlternateOutputZipAsync(true);
        sut.IsAlternateOutputValid.ShouldBeTrue();
        sut.OutputStatusPillLabel.ShouldBe("Alternate Output (.zip)");
        sut.CleanCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public void RunCommands_ReflectQueueCount_LockEditsDuringActiveRun_AndEnforceSafetyRules()
    {
        var sut = CreateSut();

        sut.DryRunButtonLabel.ShouldBe("Dry Run (0)");
        sut.CleanButtonLabel.ShouldBe("Clean (0)");
        sut.DryRunCommand.CanExecute(null).ShouldBeFalse();
        sut.CleanCommand.CanExecute(null).ShouldBeFalse();
        sut.CancelRunCommand.CanExecute(null).ShouldBeFalse();

        // Shortcut hints: Dry Run advertises Ctrl+Shift+D; Live Clean intentionally has no shortcut.
        sut.DryRunTooltip.ShouldContain("Ctrl+Shift+D");
        sut.CleanTooltip.ShouldNotContain("Ctrl+");

        sut.QueuedPluginCount = 4;
        sut.DryRunButtonLabel.ShouldBe("Dry Run (4)");
        sut.CleanButtonLabel.ShouldBe("Clean (4)");
        sut.DryRunCommand.CanExecute(null).ShouldBeTrue();
        sut.CleanCommand.CanExecute(null).ShouldBeTrue();

        // Corrupt skiplist blocks both Dry Run and Clean.
        sut.UpdateExecutionBlock(true, "skiplist.json is corrupt");
        sut.DryRunCommand.CanExecute(null).ShouldBeFalse();
        sut.CleanCommand.CanExecute(null).ShouldBeFalse();
        sut.UpdateExecutionBlock(false, null);

        // Open popover, then start active run -> popover closes & edits are locked.
        sut.ToggleOutputPopoverCommand.Execute(null);
        sut.IsOutputPopoverOpen.ShouldBeTrue();

        sut.UpdateRunState(isRunActive: true, activeRunMode: CleaningMode.LiveClean);
        sut.IsOutputPopoverOpen.ShouldBeFalse();
        sut.CanEditConfiguration.ShouldBeFalse();
        sut.ShowRunActionButtons.ShouldBeFalse();
        sut.ShowCancelButton.ShouldBeTrue();
        sut.CancelRunButtonLabel.ShouldBe("Cancel Run");
        sut.CancelRunCommand.CanExecute(null).ShouldBeTrue();

        // Locked properties reject mutations during active runs.
        sut.SelectedGame = _fallout4;
        sut.SelectedGame.ShouldBeSameAs(_skyrim);

        sut.BackupEnabled = false;
        sut.BackupEnabled.ShouldBeTrue();

        // Atomic commit window updates cancel button label; cooperative cancel disables duplicate cancels.
        sut.UpdateRunState(isRunActive: true, activeRunMode: CleaningMode.LiveClean, isCancelling: false, isInAtomicCommitWindow: true);
        sut.CancelRunButtonLabel.ShouldBe("Committing…");

        sut.UpdateRunState(isRunActive: true, activeRunMode: CleaningMode.LiveClean, isCancelling: true, isInAtomicCommitWindow: false);
        sut.CancelRunButtonLabel.ShouldBe("Cancelling…");
        sut.CancelRunCommand.CanExecute(null).ShouldBeFalse();
    }
}
