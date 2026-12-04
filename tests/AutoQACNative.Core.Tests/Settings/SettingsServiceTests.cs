using System.Text.Json;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Settings;

public sealed class SettingsServiceTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly IAppPaths _paths;

    public SettingsServiceTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"Settings_{Guid.NewGuid():N}");
        var appDir = Path.Combine(_sandboxRoot, "app");
        Directory.CreateDirectory(appDir);

        _paths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = Path.Combine(_sandboxRoot, "config"),
            LocalAppDataDirectory = Path.Combine(_sandboxRoot, "localappdata"),
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAsync_WhenSettingsFileDoesNotExist_ReturnsSafeDefaultsWithoutWarning()
    {
        var service = new JsonSettingsService(_paths);

        var result = await service.LoadAsync(TestContext.Current.CancellationToken);

        result.Warning.ShouldBeNull();
        result.Settings.SchemaVersion.ShouldBe(AppSettings.CurrentSchemaVersion);
        result.Settings.LastSelectedGame.ShouldBe(TargetGame.SkyrimSE);
        result.Settings.BackupEnabled.ShouldBeTrue();
        result.Settings.BackupRetentionCount.ShouldBe(5);
        result.Settings.VerboseDiagnosticLogging.ShouldBeFalse();
        result.Settings.CheckForAppUpdatesOnLaunch.ShouldBeTrue();
        result.Settings.Ui.ThemeMode.ShouldBe(AppThemeMode.System);
        result.Settings.Ui.FollowSystemAccentColor.ShouldBeTrue();
        result.Settings.Ui.UseMicaBackdrop.ShouldBeTrue();
        result.Settings.Ui.InspectorWidth.ShouldBe(360);
        result.Settings.Ui.InspectorExpanded.ShouldBeTrue();
        result.Settings.Ui.LogDrawerHeight.ShouldBe(220);
        service.Current.ShouldBe(result.Settings);
    }

    [Fact]
    public async Task SaveAsyncAndLoadAsync_RoundTripsAllGlobalUiCacheAndPerTargetGamePreferencesAtomically()
    {
        var service = new JsonSettingsService(_paths);
        var lastCheck = new DateTimeOffset(2026, 12, 01, 18, 30, 0, TimeSpan.Zero);

        var custom = AppSettings.Default with
        {
            LastSelectedGame = TargetGame.Fallout4,
            StopOnFirstError = true,
            SkipLootVerifiedClean = true,
            LootAutoCheckOnLaunch = false,
            EnableLootUserlist = false,
            BackupEnabled = false,
            BackupRetentionCount = null,
            BackupRootOverride = @"D:\Backups\AutoQAC",
            VerboseDiagnosticLogging = true,
            CheckForAppUpdatesOnLaunch = false,
            LastAppUpdateCheckUtc = lastCheck,
            DismissedUpdateVersion = "1.2.0",
            MasterCacheSoftCeilingBytes = 2L * 1024 * 1024 * 1024,
            MaxOpenMasterHandles = 48,
            PassSpillThresholdBytes = 32L * 1024 * 1024,
            DryRunTotalRamBudgetBytes = 128L * 1024 * 1024,
            Ui = new UiPreferences
            {
                ThemeMode = AppThemeMode.Dark,
                FollowSystemAccentColor = false,
                UseMicaBackdrop = false,
                WindowBounds = new WindowBoundsSettings(120, 80, 1440, 900, IsMaximized: true),
                InspectorWidth = 420,
                InspectorExpanded = false,
                LogDrawerHeight = 300
            }
        };
        custom = custom
            .WithGameSettings(
                TargetGame.SkyrimSE,
                new TargetGameSettings
                {
                    SelectedInstallSource = StoreEdition.Gog,
                    CustomDataPath = @"G:\Games\SkyrimGOG\Data",
                    CustomPluginsTxtPath = @"G:\Profiles\Plugins.txt",
                    CustomLootUserlistPath = @"G:\LOOT\userlist.yaml",
                    AlternateOutputEnabled = true,
                    AlternateOutputDir = @"G:\CleanedOutput",
                    AlternateOutputZip = true
                })
            .WithGameSettings(
                TargetGame.Fallout4,
                new TargetGameSettings
                {
                    SelectedInstallSource = StoreEdition.Steam,
                    AlternateOutputEnabled = false
                });

        AppSettings? eventPayload = null;
        service.SettingsChanged += (_, updated) => eventPayload = updated;

        await service.SaveAsync(custom, TestContext.Current.CancellationToken);

        eventPayload.ShouldNotBeNull();
        File.Exists(_paths.SettingsFilePath).ShouldBeTrue();
        Directory.GetFiles(_paths.AppConfigRoot, "*.tmp.*").ShouldBeEmpty();

        // Verify JSON format conventions (camelCase + string enums + schemaVersion: 1)
        using (var doc = JsonDocument.Parse(await File.ReadAllTextAsync(_paths.SettingsFilePath, TestContext.Current.CancellationToken)))
        {
            doc.RootElement.GetProperty("schemaVersion").GetInt32().ShouldBe(1);
            doc.RootElement.GetProperty("lastSelectedGame").GetString().ShouldBe("Fallout4");
            doc.RootElement.GetProperty("ui").GetProperty("themeMode").GetString().ShouldBe("Dark");
            doc.RootElement.GetProperty("games").GetProperty("SkyrimSE").GetProperty("selectedInstallSource").GetString().ShouldBe("Gog");
        }

        // Reload in a fresh service instance
        var reloadedService = new JsonSettingsService(_paths);
        var loaded = await reloadedService.LoadAsync(TestContext.Current.CancellationToken);

        loaded.Warning.ShouldBeNull();
        loaded.Settings.LastSelectedGame.ShouldBe(TargetGame.Fallout4);
        loaded.Settings.StopOnFirstError.ShouldBeTrue();
        loaded.Settings.SkipLootVerifiedClean.ShouldBeTrue();
        loaded.Settings.LootAutoCheckOnLaunch.ShouldBeFalse();
        loaded.Settings.EnableLootUserlist.ShouldBeFalse();
        loaded.Settings.BackupEnabled.ShouldBeFalse();
        loaded.Settings.BackupRetentionCount.ShouldBeNull();
        loaded.Settings.BackupRootOverride.ShouldBe(@"D:\Backups\AutoQAC");
        loaded.Settings.VerboseDiagnosticLogging.ShouldBeTrue();
        loaded.Settings.CheckForAppUpdatesOnLaunch.ShouldBeFalse();
        loaded.Settings.LastAppUpdateCheckUtc.ShouldBe(lastCheck);
        loaded.Settings.DismissedUpdateVersion.ShouldBe("1.2.0");

        var engineOptions = loaded.Settings.ToCleaningEngineOptions();
        engineOptions.MasterCacheSoftCeilingBytes.ShouldBe(2L * 1024 * 1024 * 1024);
        engineOptions.MaxOpenMasterHandles.ShouldBe(48);
        engineOptions.PassSpillThresholdBytes.ShouldBe(32L * 1024 * 1024);
        engineOptions.DryRunTotalRamBudgetBytes.ShouldBe(128L * 1024 * 1024);

        loaded.Settings.Ui.ThemeMode.ShouldBe(AppThemeMode.Dark);
        loaded.Settings.Ui.FollowSystemAccentColor.ShouldBeFalse();
        loaded.Settings.Ui.UseMicaBackdrop.ShouldBeFalse();
        loaded.Settings.Ui.WindowBounds.ShouldBe(new WindowBoundsSettings(120, 80, 1440, 900, IsMaximized: true));
        loaded.Settings.Ui.InspectorWidth.ShouldBe(420);
        loaded.Settings.Ui.InspectorExpanded.ShouldBeFalse();
        loaded.Settings.Ui.LogDrawerHeight.ShouldBe(300);

        var skyrim = loaded.Settings.GetGameSettings(TargetGame.SkyrimSE);
        skyrim.SelectedInstallSource.ShouldBe(StoreEdition.Gog);
        skyrim.CustomDataPath.ShouldBe(@"G:\Games\SkyrimGOG\Data");
        skyrim.CustomPluginsTxtPath.ShouldBe(@"G:\Profiles\Plugins.txt");
        skyrim.CustomLootUserlistPath.ShouldBe(@"G:\LOOT\userlist.yaml");
        skyrim.AlternateOutputEnabled.ShouldBeTrue();
        skyrim.AlternateOutputDir.ShouldBe(@"G:\CleanedOutput");
        skyrim.AlternateOutputZip.ShouldBeTrue();
    }

    [Fact]
    public async Task LoadAsync_ClampsOutOfRangeUiDimensions()
    {
        await File.WriteAllTextAsync(
            _paths.SettingsFilePath,
            """
            {
              "schemaVersion": 1,
              "ui": {
                "inspectorWidth": 999,
                "logDrawerHeight": 25
              }
            }
            """,
            TestContext.Current.CancellationToken);

        var service = new JsonSettingsService(_paths);
        var loaded = await service.LoadAsync(TestContext.Current.CancellationToken);

        loaded.Warning.ShouldBeNull();
        loaded.Settings.Ui.InspectorWidth.ShouldBe(UiPreferences.MaxInspectorWidth);
        loaded.Settings.Ui.LogDrawerHeight.ShouldBe(UiPreferences.MinLogDrawerHeight);
    }

    [Theory]
    [InlineData("{ broken json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"schemaVersion": 99}""")]
    [InlineData("""{"schemaVersion": 1, "lastSelectedGame": "Oblivion"}""")]
    public async Task LoadAsync_CorruptOrUnsupportedSettingsFile_QuarantinesFileSurfacesWarningAndFallsBackToDefaults(
        string corruptContent)
    {
        await File.WriteAllTextAsync(_paths.SettingsFilePath, corruptContent, TestContext.Current.CancellationToken);

        var service = new JsonSettingsService(_paths);
        var loaded = await service.LoadAsync(TestContext.Current.CancellationToken);

        loaded.Warning.ShouldNotBeNull();
        loaded.Warning.OriginalPath.ShouldBe(_paths.SettingsFilePath);
        loaded.Warning.QuarantinedPath.ShouldStartWith(_paths.SettingsFilePath + ".corrupt.");
        File.Exists(loaded.Warning.QuarantinedPath).ShouldBeTrue();
        (await File.ReadAllTextAsync(loaded.Warning.QuarantinedPath, TestContext.Current.CancellationToken))
            .ShouldBe(corruptContent);
        File.Exists(_paths.SettingsFilePath).ShouldBeFalse();

        loaded.Settings.ShouldBe(AppSettings.Default);
        service.LastLoadWarning.ShouldBe(loaded.Warning);
    }

    [Fact]
    public async Task UpdateAsync_AppliesAtomicReadModifyWriteAndPersistsResult()
    {
        var service = new JsonSettingsService(_paths);
        await service.LoadAsync(TestContext.Current.CancellationToken);

        var updated = await service.UpdateAsync(
            s => s with { VerboseDiagnosticLogging = true, StopOnFirstError = true },
            TestContext.Current.CancellationToken);

        updated.VerboseDiagnosticLogging.ShouldBeTrue();
        updated.StopOnFirstError.ShouldBeTrue();
        service.Current.ShouldBe(updated);

        var fresh = new JsonSettingsService(_paths);
        var reloaded = await fresh.LoadAsync(TestContext.Current.CancellationToken);
        reloaded.Settings.VerboseDiagnosticLogging.ShouldBeTrue();
        reloaded.Settings.StopOnFirstError.ShouldBeTrue();
    }

    [Fact]
    public async Task Dispose_DrainsInFlightUpdatesBeforeClosingFilesAndRejectsSubsequentCalls()
    {
        var service = new JsonSettingsService(_paths);

        // Queue consecutive fire-and-forget updates without awaiting before Dispose()
        var firstTask = service.UpdateAsync(
            s => s with { VerboseDiagnosticLogging = true },
            TestContext.Current.CancellationToken);
        var secondTask = service.UpdateAsync(
            s => s with { VerboseDiagnosticLogging = false, StopOnFirstError = true },
            TestContext.Current.CancellationToken);

        service.Dispose();

        // Both queued updates must have flushed and closed all temp files before Dispose() returned
        Directory.GetFiles(_paths.AppConfigRoot, "settings.json.tmp.*").ShouldBeEmpty();
        await firstTask;
        await secondTask;

        var fresh = new JsonSettingsService(_paths);
        var reloaded = await fresh.LoadAsync(TestContext.Current.CancellationToken);
        reloaded.Settings.VerboseDiagnosticLogging.ShouldBeFalse();
        reloaded.Settings.StopOnFirstError.ShouldBeTrue();

        await Should.ThrowAsync<ObjectDisposedException>(() =>
            service.UpdateAsync(s => s, TestContext.Current.CancellationToken));
    }
}
