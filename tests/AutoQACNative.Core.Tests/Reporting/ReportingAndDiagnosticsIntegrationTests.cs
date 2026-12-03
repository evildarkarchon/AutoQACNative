using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.MasterCache;
using AutoQACNative.Core.Diagnostics;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Reporting;
using AutoQACNative.Core.Tests.Engine;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Reporting;

public sealed class ReportingAndDiagnosticsIntegrationTests
{
    private static readonly ModKey SkyrimEsm = ModKey.FromNameAndExtension("Skyrim.esm");
    private static readonly ModKey DirtyPlugin = ModKey.FromNameAndExtension("DirtyMod.esp");

    [Fact]
    public void AddAutoQACCore_ResolvesAllEightReportingAndDiagnosticsServicesAsSingletons()
    {
        using var harness = new CleaningEngineTestHarness();
        using var provider = BuildValidatedProvider(harness);

        var plainText = provider.GetRequiredService<IPlainTextReportFormatter>();
        var csv = provider.GetRequiredService<ICsvReportFormatter>();
        var lootYaml = provider.GetRequiredService<ILootYamlReportFormatter>();
        var json = provider.GetRequiredService<IJsonReportFormatter>();
        var history = provider.GetRequiredService<IReportHistoryService>();
        var redactor = provider.GetRequiredService<IPrivacyRedactor>();
        var latestProvider = provider.GetRequiredService<IDiagnosticLatestReportProvider>();
        var bundleService = provider.GetRequiredService<IDiagnosticBundleService>();

        plainText.ShouldBeOfType<PlainTextReportFormatter>();
        csv.ShouldBeOfType<CsvReportFormatter>();
        lootYaml.ShouldBeOfType<LootYamlReportFormatter>();
        json.ShouldBeOfType<JsonReportFormatter>();
        history.ShouldBeOfType<ReportHistoryService>();
        redactor.ShouldBeOfType<PrivacyRedactor>();
        latestProvider.ShouldBeOfType<ReportHistoryDiagnosticLatestReportProvider>();
        bundleService.ShouldBeOfType<DiagnosticBundleService>();

        plainText.ShouldBeSameAs(provider.GetRequiredService<IPlainTextReportFormatter>());
        csv.ShouldBeSameAs(provider.GetRequiredService<ICsvReportFormatter>());
        lootYaml.ShouldBeSameAs(provider.GetRequiredService<ILootYamlReportFormatter>());
        json.ShouldBeSameAs(provider.GetRequiredService<IJsonReportFormatter>());
        history.ShouldBeSameAs(provider.GetRequiredService<IReportHistoryService>());
        redactor.ShouldBeSameAs(provider.GetRequiredService<IPrivacyRedactor>());
        latestProvider.ShouldBeSameAs(provider.GetRequiredService<IDiagnosticLatestReportProvider>());
        bundleService.ShouldBeSameAs(provider.GetRequiredService<IDiagnosticBundleService>());
    }

    [Fact]
    public async Task CleaningEngine_CompletedRun_AutoPersistsReportToHistory()
    {
        using var harness = new CleaningEngineTestHarness();
        SeedSkyrimBaseAndDirtyMod(harness);

        using var provider = BuildValidatedProvider(harness);
        var engine = provider.GetRequiredService<ICleaningEngine>();
        var historyService = provider.GetRequiredService<IReportHistoryService>();
        var ct = TestContext.Current.CancellationToken;

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [DirtyPlugin.ToPluginKey()],
                Mode = CleaningMode.LiveClean,
                CreateBackup = true
            },
            cancellationToken: ct);

        report.FatalError.ShouldBeNull();
        report.WasCancelled.ShouldBeFalse();
        report.CleanedCount.ShouldBe(1);
        report.BackupDirectory.ShouldNotBeNullOrWhiteSpace();

        var latest = await historyService.GetLatestReportAsync(TargetGame.SkyrimSE, ct);
        latest.ShouldNotBeNull();
        latest.SchemaVersion.ShouldBe(JsonCleaningReportDocument.CurrentSchemaVersion);
        latest.Report.RunId.ShouldBe(report.RunId);
        latest.Report.TargetGame.ShouldBe(TargetGame.SkyrimSE);
        latest.Report.Mode.ShouldBe(CleaningMode.LiveClean);
        latest.Report.WasCancelled.ShouldBeFalse();
        latest.Report.CleanedCount.ShouldBe(1);
        latest.BackupRunId.ShouldBe(report.RunId);
        latest.RecordsTruncated.ShouldBeFalse();
        latest.TotalRecordCount.ShouldBeGreaterThan(0);
        latest.IncludedRecordCount.ShouldBe(latest.TotalRecordCount);
        File.Exists(latest.FilePath).ShouldBeTrue();
    }

    [Fact]
    public async Task CleaningEngine_CancelledRun_AutoPersistsPartialReportEvenWithCancelledToken()
    {
        using var harness = new CleaningEngineTestHarness();
        SeedSkyrimBaseAndDirtyMod(harness);

        using var provider = BuildValidatedProvider(harness);
        var engine = provider.GetRequiredService<ICleaningEngine>();
        var historyService = provider.GetRequiredService<IReportHistoryService>();
        var ct = TestContext.Current.CancellationToken;

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [DirtyPlugin.ToPluginKey()],
                Mode = CleaningMode.DryRun
            },
            cancellationToken: cts.Token);

        report.WasCancelled.ShouldBeTrue();
        report.NotRunCount.ShouldBe(1);

        var latest = await historyService.GetLatestReportAsync(TargetGame.SkyrimSE, ct);
        latest.ShouldNotBeNull();
        latest.Report.RunId.ShouldBe(report.RunId);
        latest.Report.WasCancelled.ShouldBeTrue();
        latest.Report.Mode.ShouldBe(CleaningMode.DryRun);
        latest.Report.NotRunCount.ShouldBe(1);
    }

    [Fact]
    public async Task CleaningEngine_WhenReportPersistenceThrows_FailsOpenWithoutAffectingCleaningResult()
    {
        using var harness = new CleaningEngineTestHarness();
        SeedSkyrimBaseAndDirtyMod(harness);

        var failingHistory = Substitute.For<IReportHistoryService>();
        failingHistory
            .PersistReportAsync(Arg.Any<CleaningRunReport>(), Arg.Any<ReportHistoryPersistOptions?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("Simulated disk full while writing report history"));

        using var provider = BuildValidatedProvider(harness, services =>
        {
            services.AddSingleton(failingHistory);
        });

        var engine = provider.GetRequiredService<ICleaningEngine>();
        var recorder = new SynchronousProgressRecorder();
        var ct = TestContext.Current.CancellationToken;

        var report = await engine.ExecuteAsync(
            new CleaningQueueRequest
            {
                TargetGame = TargetGame.SkyrimSE,
                DataDirectory = harness.DataDir,
                Plugins = [DirtyPlugin.ToPluginKey()],
                Mode = CleaningMode.DryRun
            },
            progress: recorder,
            cancellationToken: ct);

        report.FatalError.ShouldBeNull();
        report.WasCancelled.ShouldBeFalse();
        report.WouldCleanCount.ShouldBe(1);
        recorder.Events.OfType<RunCompletedProgressEvent>().ShouldHaveSingleItem();

        await failingHistory.Received(1).PersistReportAsync(
            Arg.Is<CleaningRunReport>(r => r.RunId == report.RunId),
            Arg.Any<ReportHistoryPersistOptions?>(),
            CancellationToken.None);
    }

    [Fact]
    public async Task ReportHistoryToDiagnosticBundle_Over5MiBReport_TruncatesTo5MiBAndRedactsPiiEndToEnd()
    {
        using var harness = new CleaningEngineTestHarness();
        var ct = TestContext.Current.CancellationToken;

        var redactionContext = new PrivacyRedactionContext
        {
            UserProfile = @"C:\Users\AliceModder",
            LocalAppData = @"C:\Users\AliceModder\AppData\Local",
            AppData = @"C:\Users\AliceModder\AppData\Roaming",
            Temp = @"C:\Users\AliceModder\AppData\Local\Temp",
            UserName = "AliceModder",
            MachineName = "ALICE-DESKTOP"
        };

        using var provider = BuildValidatedProvider(harness, services =>
        {
            services.AddSingleton<IPrivacyRedactor>(new PrivacyRedactor(redactionContext));
        });

        var historyService = provider.GetRequiredService<IReportHistoryService>();
        var jsonFormatter = provider.GetRequiredService<IJsonReportFormatter>();
        var bundleService = provider.GetRequiredService<IDiagnosticBundleService>();

        // Create a >5 MiB (and <10 MiB) CleaningRunReport with realistic affected records and local PII paths.
        const int totalFindings = 20_000;
        var findings = new List<CleaningFinding>(totalFindings);
        var originatingPlugin = PluginKey.Parse("Skyrim.esm");
        for (var i = 0; i < totalFindings; i++)
        {
            findings.Add(new CleaningFinding(
                Category: CleaningFindingCategory.Itm,
                PassNumber: 1,
                Record: new RecordIdentity(
                    originatingPlugin: originatingPlugin,
                    formId: 0x00010000u + (uint)i,
                    signature: "WEAP",
                    editorId: $"LargeReportItmWeapon_{i:D5}"),
                Action: CleaningFindingAction.Removed,
                Detail: $"Identical to Master record in C:\\Users\\AliceModder\\Mods\\ALICE-DESKTOP\\DirtyMod.esp entry #{i:D5}"));
        }

        var largeReport = new CleaningRunReport
        {
            RunId = Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00"),
            TargetGame = TargetGame.SkyrimSE,
            Mode = CleaningMode.LiveClean,
            DataDirectory = @"C:\Users\AliceModder\Games\Skyrim Special Edition\Data",
            StartedAtUtc = new DateTimeOffset(2026, 12, 2, 11, 55, 0, TimeSpan.Zero),
            CompletedAtUtc = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero),
            BackupDirectory = @"C:\Users\AliceModder\AppData\Local\AutoQACNative\Backups\SkyrimSE\run_01",
            Results =
            [
                new PluginCleaningResult
                {
                    Plugin = DirtyPlugin.ToPluginKey(),
                    Status = CleaningStatus.Cleaned,
                    ItmCount = totalFindings,
                    PassesExecuted = 1,
                    PreCleanCrc32 = 0x12345678u,
                    PostCleanCrc32 = 0x87654321u,
                    Duration = TimeSpan.FromSeconds(12.5),
                    Findings = findings
                }
            ]
        };

        var persistResult = await historyService.PersistReportAsync(
            largeReport,
            new ReportHistoryPersistOptions
            {
                AppVersion = "1.0.0-test",
                EnvironmentBadge = "Native (Windows)",
                BackupRunId = largeReport.RunId
            },
            ct);

        // Persisted history cap is 10 MiB, so this ~6-7 MiB report MUST persist untruncated.
        persistResult.PersistedReport.FileSizeBytes.ShouldBeGreaterThan(JsonReportFormatOptions.DiagnosticBundleMaxBytes);
        persistResult.PersistedReport.FileSizeBytes.ShouldBeLessThanOrEqualTo(JsonReportFormatOptions.PersistedHistoryMaxBytes);
        persistResult.PersistedReport.RecordsTruncated.ShouldBeFalse();
        persistResult.PersistedReport.TotalRecordCount.ShouldBe(totalFindings);
        persistResult.PersistedReport.IncludedRecordCount.ShouldBe(totalFindings);

        var bundleRequest = new DiagnosticBundleRequest
        {
            TargetGame = TargetGame.SkyrimSE,
            RedactPaths = true,
            AppVersion = "1.0.0-test"
        };

        var preview = await bundleService.PreviewBundleAsync(bundleRequest, ct);
        preview.LatestReportIncluded.ShouldBeTrue();
        preview.LatestReportTruncated.ShouldBeTrue();
        preview.Entries.ShouldContain(e => e.Kind == DiagnosticBundleEntryKind.LatestReport);

        var bundlePath = Path.Combine(harness.TempDir, bundleService.GetDefaultArchiveFileName());
        var bundleResult = await bundleService.CreateBundleAsync(bundleRequest, bundlePath, ct);

        File.Exists(bundlePath).ShouldBeTrue();
        var reportSummary = bundleResult.Entries.Single(e => e.Kind == DiagnosticBundleEntryKind.LatestReport);
        reportSummary.ArchivePath.ShouldBe($"report/{persistResult.PersistedReport.FileName}");
        reportSummary.IsRedacted.ShouldBeTrue();
        reportSummary.UncompressedBytes.ShouldBeLessThanOrEqualTo(DiagnosticBundleService.MaxLatestReportUncompressedBytes);

        using var archive = ZipFile.OpenRead(bundlePath);

        // Verify diagnostics.json telemetry records latest report inclusion + truncation.
        var diagnosticsEntry = archive.GetEntry("diagnostics.json");
        diagnosticsEntry.ShouldNotBeNull();
        using (var diagReader = new StreamReader(diagnosticsEntry.Open(), Encoding.UTF8))
        using (var diagDoc = JsonDocument.Parse(await diagReader.ReadToEndAsync(ct)))
        {
            var latestReportNode = diagDoc.RootElement.GetProperty("latestReport");
            latestReportNode.GetProperty("included").GetBoolean().ShouldBeTrue();
            latestReportNode.GetProperty("archivePath").GetString().ShouldBe($"report/{persistResult.PersistedReport.FileName}");
            latestReportNode.GetProperty("recordsTruncated").GetBoolean().ShouldBeTrue();
        }

        // Verify the bundled latest report JSON is <= 5 MiB, truncated with preserved totalRecordCount, and PII-redacted.
        var bundledReportEntry = archive.GetEntry(reportSummary.ArchivePath);
        bundledReportEntry.ShouldNotBeNull();
        string bundledJson;
        await using (var entryStream = bundledReportEntry.Open())
        using (var ms = new MemoryStream())
        {
            await entryStream.CopyToAsync(ms, ct);
            var rawBytes = ms.ToArray();
            rawBytes.Length.ShouldBeLessThanOrEqualTo(JsonReportFormatOptions.DiagnosticBundleMaxBytes);
            bundledJson = Encoding.UTF8.GetString(rawBytes);
        }

        bundledJson.ShouldNotContain("AliceModder", Case.Insensitive);
        bundledJson.ShouldNotContain("ALICE-DESKTOP", Case.Insensitive);
        bundledJson.ShouldContain("<USERPROFILE>");
        bundledJson.ShouldContain("<MACHINE>");
        bundledJson.ShouldContain("DirtyMod.esp");
        bundledJson.ShouldContain("Skyrim.esm");

        var deserialized = jsonFormatter.Deserialize(bundledJson);
        deserialized.SchemaVersion.ShouldBe(JsonCleaningReportDocument.CurrentSchemaVersion);
        deserialized.RecordsTruncated.ShouldBeTrue();
        deserialized.TotalRecordCount.ShouldBe(totalFindings);
        deserialized.IncludedRecordCount.ShouldBeGreaterThan(0);
        deserialized.IncludedRecordCount.ShouldBeLessThan(totalFindings);
        deserialized.Report.RunId.ShouldBe(largeReport.RunId);
        deserialized.Report.Results.Single().Findings.Count.ShouldBe(deserialized.IncludedRecordCount);
    }

    [Fact]
    public async Task ReportHistoryDiagnosticLatestReportProvider_ReturnsNullWhenNoHistoryExists()
    {
        using var harness = new CleaningEngineTestHarness();
        using var provider = BuildValidatedProvider(harness);
        var latestProvider = provider.GetRequiredService<IDiagnosticLatestReportProvider>();

        var payload = await latestProvider.GetLatestReportJsonAsync(
            TargetGame.SkyrimSE,
            JsonReportFormatOptions.DiagnosticBundleMaxBytes,
            TestContext.Current.CancellationToken);

        payload.ShouldBeNull();
    }

    [Fact]
    public async Task ReportHistoryDiagnosticLatestReportProvider_FailsOpenWhenHistoryServiceThrowsIoError()
    {
        var failingHistory = Substitute.For<IReportHistoryService>();
        failingHistory
            .GetLatestReportAsync(TargetGame.SkyrimSE, Arg.Any<CancellationToken>())
            .ThrowsAsync(new FileNotFoundException("Report disappeared mid-read"));

        var provider = new ReportHistoryDiagnosticLatestReportProvider(
            failingHistory,
            new JsonReportFormatter());

        var payload = await provider.GetLatestReportJsonAsync(
            TargetGame.SkyrimSE,
            JsonReportFormatOptions.DiagnosticBundleMaxBytes,
            TestContext.Current.CancellationToken);

        payload.ShouldBeNull();
    }

    private static ServiceProvider BuildValidatedProvider(
        CleaningEngineTestHarness harness,
        Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAppPaths>(harness.AppPaths);
        services.AddSingleton<TimeProvider>(harness.TimeProvider);
        services.AddSingleton<ITargetGameDescriptor>(harness.Adapter.Descriptor);
        services.AddSingleton<IGameCleaningAdapter>(harness.Adapter);
        services.AddSingleton<IMasterRunCacheFactory>(harness.MasterCacheFactory);
        services.AddAutoQACCore();
        configure?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
    }

    private static void SeedSkyrimBaseAndDirtyMod(CleaningEngineTestHarness harness)
    {
        var weaponFormKey = new FormKey(SkyrimEsm, 0x000801);

        var masterMod = new SkyrimMod(SkyrimEsm, SkyrimRelease.SkyrimSE);
        masterMod.Weapons.Add(new Weapon(weaponFormKey, SkyrimRelease.SkyrimSE) { EditorID = "IronSword" });
        harness.WriteMod(masterMod);

        var dirtyMod = new SkyrimMod(DirtyPlugin, SkyrimRelease.SkyrimSE);
        dirtyMod.Weapons.Add(new Weapon(weaponFormKey, SkyrimRelease.SkyrimSE) { EditorID = "IronSword" });
        harness.WriteMod(dirtyMod);
    }
}
