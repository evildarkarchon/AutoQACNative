using System.Globalization;
using System.Text;
using AutoQACNative.Core.Domain;
using AutoQACNative.Parity.Tests.Fixtures;
using AutoQACNative.Parity.Tests.Oracle;
using AutoQACNative.Parity.Tests.Runner;
using Shouldly;
using Xunit;

namespace AutoQACNative.Parity.Tests;

/// <summary>
/// Always-on end-to-end integration self-tests wiring <see cref="Fixtures"/> + <see cref="Oracle"/> +
/// <see cref="Runner"/> + <see cref="ParityHarnessCoordinator"/> together with zero real xEdit
/// installation required.
/// </summary>
public sealed class ParityHarnessIntegrationSelfTests
{
    [Fact]
    public void DeliberateDivergenceMapping_CoversEveryFixtureReasonExhaustively()
    {
        var allReasons = Enum.GetValues<FixtureDeliberateDivergenceReason>();
        var allOracleKinds = Enum.GetValues<FixtureDeliberateDivergenceKind>();

        allReasons.Length.ShouldBe(allOracleKinds.Length);

        var mappedKinds = new HashSet<FixtureDeliberateDivergenceKind>();
        foreach (var reason in allReasons)
        {
            var mapped = ParityHarnessCoordinator.MapDeliberateDivergence(reason);
            Enum.IsDefined(mapped).ShouldBeTrue();
            mapped.ToString().ShouldBe(reason.ToString());
            mappedKinds.Add(mapped).ShouldBeTrue($"Duplicate mapping for {reason}");
        }

        mappedKinds.SetEquals(allOracleKinds).ShouldBeTrue();

        // Verify BuildOracleComparisonOptions wires expected counts, kinds, and canonical scoped record keys on real fixtures.
        var semanticFixture = SyntheticFixtureCatalog.Get(TargetGame.SkyrimSE, "semantic-normalizations");
        var semanticOpts = ParityHarnessCoordinator.BuildOracleComparisonOptions(semanticFixture);
        semanticOpts.HasDeliberate(FixtureDeliberateDivergenceKind.CompressedOnlyItm).ShouldBeTrue();
        semanticOpts.ExpectedCompressedOnlyItmCount.ShouldBe(1);
        semanticOpts.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.CompressedOnlyItm, "Skyrim.esm:000807").ShouldBeTrue();
        semanticOpts.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.CompressedOnlyItm, "Skyrim.esm:000999").ShouldBeFalse();

        var locFixture = SyntheticFixtureCatalog.Get(TargetGame.Fallout4, "localized-strings-and-mapmarker");
        var locOpts = ParityHarnessCoordinator.BuildOracleComparisonOptions(locFixture);
        locOpts.HasDeliberate(FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard).ShouldBeTrue();
        locOpts.HasDeliberate(FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved).ShouldBeTrue();
        locOpts.ExpectedLocalizedMapMarkerUdrSkipCount.ShouldBe(1);
        locOpts.ExpectedLocalizedMultiLanguageItmPreservedCount.ShouldBe(1);
        locOpts.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard, "Fo4LocMaster.esm:000902").ShouldBeTrue();
        locOpts.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard, "Fo4LocMaster.esm:000802").ShouldBeFalse();
        locOpts.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved, "Fo4LocMaster.esm:000802").ShouldBeTrue();
        locOpts.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved, "Fo4LocMaster.esm:000902").ShouldBeFalse();

        var unknownFixture = SyntheticFixtureCatalog.Get(TargetGame.SkyrimSE, "unknown-subrecord-and-corruption");
        var unknownOpts = ParityHarnessCoordinator.BuildOracleComparisonOptions(unknownFixture);
        unknownOpts.HasDeliberate(FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved).ShouldBeTrue();
        unknownOpts.HasDeliberate(FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered).ShouldBeTrue();
        unknownOpts.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved, "Skyrim.esm:000802").ShouldBeTrue();
        unknownOpts.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered, "Skyrim.esm:000803").ShouldBeTrue();
        unknownOpts.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved, "Skyrim.esm:000803").ShouldBeFalse();

        var abortFixture = SyntheticFixtureCatalog.Get(TargetGame.Fallout4, "structural-corruption-abort");
        var abortOpts = ParityHarnessCoordinator.BuildOracleComparisonOptions(abortFixture);
        abortOpts.HasDeliberate(FixtureDeliberateDivergenceKind.StructuralCorruptionFailClosed).ShouldBeTrue();
    }

    [Theory]
    [InlineData(TargetGame.SkyrimSE, "udr-all-signatures-and-rules")]
    [InlineData(TargetGame.Fallout4, "fo4-qust-group10-and-orphan")]
    [InlineData(TargetGame.SkyrimSE, "chained-queue-propagation")]
    [InlineData(TargetGame.SkyrimSE, "sse-onam-esm-vs-esp")]
    [InlineData(TargetGame.Fallout4, "structural-corruption-abort")]
    public async Task GoldenCaptureAndVerify_RoundTripAndSha256DriftHardFail(TargetGame game, string fixtureId)
    {
        var ct = TestContext.Current.CancellationToken;
        var tempRoot = CreateTempDirectory($"AutoQAC_GoldenRoundTrip_{game}_{fixtureId}");
        try
        {
            var goldensDir = Path.Combine(tempRoot, "Goldens");
            var failuresDir = Path.Combine(tempRoot, "Failures");
            var goldenStore = new GoldenManifestStore(goldensDir);
            var bundleWriter = new FailureBundleWriter(failuresDir);
            var autoQacRunner = new AutoQacParityRunner();

            var fixture = SyntheticFixtureCatalog.Get(game, fixtureId);
            var fakeXEditExe = Path.Combine(tempRoot, game == TargetGame.SkyrimSE ? "SSEEdit.exe" : "FO4Edit.exe");
            await File.WriteAllBytesAsync(fakeXEditExe, [0x4D, 0x5A], ct);

            var config = new ParityConfig
            {
                UpdateGoldens = true,
                SkipReclean = false
            };

            var fakeLauncher = new AutoQacBackedFakeXEditLauncher(game, autoQacRunner);
            var xEditRunner = new XEditProcessRunner(fakeLauncher, TimeSpan.FromSeconds(60));

            // 1. Capture golden manifest via live pipeline with AUTOQAC_UPDATE_GOLDENS=1.
            var captureOutcome = await ParityHarnessCoordinator.RunLiveSyntheticCaseAsync(
                fixture: fixture,
                config: config,
                stagedXEditExePath: fakeXEditExe,
                xEditRunner: xEditRunner,
                autoQacRunner: autoQacRunner,
                goldenWriteStore: goldenStore,
                failureBundleWriter: bundleWriter,
                ct: ct);

            captureOutcome.Passed.ShouldBeTrue(captureOutcome.FailureMessage ?? "capture should pass");
            captureOutcome.SavedGoldenManifestPath.ShouldNotBeNullOrWhiteSpace();
            File.Exists(captureOutcome.SavedGoldenManifestPath!).ShouldBeTrue();

            // Temp workspaces must have been cleaned up on pass.
            foreach (var wsRoot in captureOutcome.WorkspaceRootDirectories)
            {
                Directory.Exists(wsRoot).ShouldBeFalse($"Expected temp workspace '{wsRoot}' to be cleaned up on pass.");
            }

            // 2. Load the saved manifest and verify AutoQACNative passes Golden verification.
            ParityHarnessCoordinator.TryLoadGoldenManifest(
                game,
                fixtureId,
                out var loadedManifest,
                out _,
                overrideGoldensRoot: goldensDir).ShouldBeTrue();
            loadedManifest.ShouldNotBeNull();

            var verifyOutcome = await ParityHarnessCoordinator.RunGoldenVerificationAsync(
                fixture,
                loadedManifest!,
                autoQacRunner: autoQacRunner,
                failureBundleWriter: bundleWriter,
                ct: ct);

            verifyOutcome.Passed.ShouldBeTrue(verifyOutcome.FailureMessage ?? "golden verification should pass");
            Directory.Exists(verifyOutcome.WorkspaceRootDirectory).ShouldBeFalse("Expected golden temp workspace to be cleaned up on pass.");

            // 3. Mutate fixtureInputSha256 and confirm verification hard-fails with explicit AUTOQAC_UPDATE_GOLDENS=1 instruction + failure bundle.
            var driftedManifest = loadedManifest! with
            {
                FixtureInputSha256 = new string('0', 64)
            };

            var driftOutcome = await ParityHarnessCoordinator.RunGoldenVerificationAsync(
                fixture,
                driftedManifest,
                autoQacRunner: autoQacRunner,
                failureBundleWriter: bundleWriter,
                ct: ct);

            driftOutcome.Passed.ShouldBeFalse();
            driftOutcome.Verdict.ShouldNotBeNull();
            driftOutcome.Verdict!.Violations.ShouldContain(static v => v.Code == "GOLDEN_INPUT_SHA256_DRIFT");
            driftOutcome.FailureMessage.ShouldNotBeNull();
            driftOutcome.FailureMessage!.ShouldContain(ParityConfigLoader.EnvUpdateGoldens + "=1");
            driftOutcome.FailureBundlePath.ShouldNotBeNullOrWhiteSpace();
            Directory.Exists(driftOutcome.FailureBundlePath!).ShouldBeTrue();
            driftOutcome.FailureMessage!.ShouldContain(driftOutcome.FailureBundlePath!);
            File.Exists(Path.Combine(driftOutcome.FailureBundlePath!, "diff-summary.txt")).ShouldBeTrue();
        }
        finally
        {
            StagingFileOps.TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task LiveDifferentialPipeline_FakeXEdit_ExecutesAllFourLayersAndWritesCompleteFailureBundleOnMismatch()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempRoot = CreateTempDirectory("AutoQAC_LiveFakeXEdit_FullPipeline");
        try
        {
            var failuresDir = Path.Combine(tempRoot, "Failures");
            var bundleWriter = new FailureBundleWriter(failuresDir);
            var autoQacRunner = new AutoQacParityRunner();

            var fixture = SyntheticFixtureCatalog.Get(TargetGame.SkyrimSE, "top-level-itm-override-new");
            var fakeXEditExe = Path.Combine(tempRoot, "SSEEdit.exe");
            await File.WriteAllBytesAsync(fakeXEditExe, [0x4D, 0x5A], ct);

            var config = new ParityConfig
            {
                UpdateGoldens = false,
                SkipReclean = false
            };

            // A. Passing 4-layer differential run (initial clean + Layer 4 dual-direction idempotency)
            var passingLauncher = new AutoQacBackedFakeXEditLauncher(TargetGame.SkyrimSE, autoQacRunner);
            var passingRunner = new XEditProcessRunner(passingLauncher, TimeSpan.FromSeconds(60));

            var passOutcome = await ParityHarnessCoordinator.RunLiveSyntheticCaseAsync(
                fixture: fixture,
                config: config,
                stagedXEditExePath: fakeXEditExe,
                xEditRunner: passingRunner,
                autoQacRunner: autoQacRunner,
                failureBundleWriter: bundleWriter,
                ct: ct);

            passOutcome.Passed.ShouldBeTrue(passOutcome.FailureMessage ?? "passing fake-xEdit run failed");
            passOutcome.Verdicts.Count.ShouldBe(1);
            passOutcome.Verdicts[0].OutcomeResult.ShouldNotBeNull();
            passOutcome.Verdicts[0].StructuralResult.ShouldNotBeNull();
            passOutcome.Verdicts[0].SemanticResult.ShouldNotBeNull();
            passOutcome.Verdicts[0].IdempotencyResult.ShouldNotBeNull();
            passingLauncher.InvocationCount.ShouldBe(2); // Initial clean + Layer 4 re-clean
            passOutcome.FailureBundlePath.ShouldBeNull();

            foreach (var wsRoot in passOutcome.WorkspaceRootDirectories)
            {
                Directory.Exists(wsRoot).ShouldBeFalse($"Expected workspace '{wsRoot}' to be deleted on pass.");
            }

            // B. Failing 4-layer differential run (simulated xEdit reports wrong ITM count + leaves input untouched)
            var mismatchLauncher = new AutoQacBackedFakeXEditLauncher(
                TargetGame.SkyrimSE,
                autoQacRunner,
                simulateItmCountMismatch: true);
            var mismatchRunner = new XEditProcessRunner(mismatchLauncher, TimeSpan.FromSeconds(60));

            var failOutcome = await ParityHarnessCoordinator.RunLiveSyntheticCaseAsync(
                fixture: fixture,
                config: config,
                stagedXEditExePath: fakeXEditExe,
                xEditRunner: mismatchRunner,
                autoQacRunner: autoQacRunner,
                failureBundleWriter: bundleWriter,
                ct: ct);

            failOutcome.Passed.ShouldBeFalse();
            failOutcome.FailureBundlePath.ShouldNotBeNullOrWhiteSpace();
            failOutcome.FailureMessage.ShouldNotBeNull();
            failOutcome.FailureMessage!.ShouldContain(failOutcome.FailureBundlePath!);

            var bundleDir = failOutcome.FailureBundlePath!;
            Directory.Exists(bundleDir).ShouldBeTrue();
            File.Exists(Path.Combine(bundleDir, "input.esp")).ShouldBeTrue();
            File.Exists(Path.Combine(bundleDir, "autoqac.esp")).ShouldBeTrue();
            File.Exists(Path.Combine(bundleDir, "xedit.esp")).ShouldBeTrue();
            File.Exists(Path.Combine(bundleDir, "xedit.log")).ShouldBeTrue();
            File.Exists(Path.Combine(bundleDir, "xedit-reclean.log")).ShouldBeTrue();
            File.Exists(Path.Combine(bundleDir, "autoqac-report.json")).ShouldBeTrue();
            File.Exists(Path.Combine(bundleDir, "diff-summary.txt")).ShouldBeTrue();

            var diffSummary = await File.ReadAllTextAsync(Path.Combine(bundleDir, "diff-summary.txt"), ct);
            diffSummary.ShouldContain("ITM_COUNT_MISMATCH");
        }
        finally
        {
            StagingFileOps.TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task ChainedQueuePropagation_FakeXEdit_RunsMastersBeforeDependentsAndVerifiesAllQueuePlugins()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempRoot = CreateTempDirectory("AutoQAC_ChainedQueue_FakeXEdit");
        try
        {
            var failuresDir = Path.Combine(tempRoot, "Failures");
            var bundleWriter = new FailureBundleWriter(failuresDir);
            var autoQacRunner = new AutoQacParityRunner();
            var fixture = SyntheticFixtureCatalog.Get(TargetGame.Fallout4, "chained-queue-propagation");

            // Confirm fixture declares Dependent before Master in QueuePlugins, and coordinator reorders Master before Dependent for xEdit.
            fixture.QueuePlugins[0].ShouldEndWith("QueueDependent.esp");
            fixture.QueuePlugins[1].ShouldEndWith("QueueMaster.esm");

            var xEditOrder = ParityHarnessCoordinator.OrderQueuePluginsForXEdit(fixture);
            xEditOrder[0].ShouldEndWith("QueueMaster.esm");
            xEditOrder[1].ShouldEndWith("QueueDependent.esp");

            var fakeXEditExe = Path.Combine(tempRoot, "FO4Edit.exe");
            await File.WriteAllBytesAsync(fakeXEditExe, [0x4D, 0x5A], ct);

            var launcher = new AutoQacBackedFakeXEditLauncher(TargetGame.Fallout4, autoQacRunner);
            var xEditRunner = new XEditProcessRunner(launcher, TimeSpan.FromSeconds(60));

            var outcome = await ParityHarnessCoordinator.RunLiveSyntheticCaseAsync(
                fixture: fixture,
                config: new ParityConfig { SkipReclean = false },
                stagedXEditExePath: fakeXEditExe,
                xEditRunner: xEditRunner,
                autoQacRunner: autoQacRunner,
                failureBundleWriter: bundleWriter,
                ct: ct);

            outcome.Passed.ShouldBeTrue(outcome.FailureMessage ?? "chained-queue-propagation should pass");
            outcome.Verdicts.Count.ShouldBe(2);
            launcher.InvokedTargetPlugins.Count.ShouldBe(4); // 2 initial + 2 Layer 4 re-clean
            launcher.InvokedTargetPlugins[0].ShouldEndWith("QueueMaster.esm");
            launcher.InvokedTargetPlugins[1].ShouldEndWith("QueueDependent.esp");
            launcher.InvokedTargetPlugins[2].ShouldEndWith("QueueMaster.esm");
            launcher.InvokedTargetPlugins[3].ShouldEndWith("QueueDependent.esp");
        }
        finally
        {
            StagingFileOps.TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task RealGameCoordinator_FakeXEdit_OverridesBundledSkipListRunsAllFourLayersAndCleansUp()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempRoot = CreateTempDirectory("AutoQAC_RealGameCoordinator_FakeXEdit");
        try
        {
            var failuresDir = Path.Combine(tempRoot, "Failures");
            var bundleWriter = new FailureBundleWriter(failuresDir);
            var autoQacRunner = new AutoQacParityRunner();

            // Materialize a Fallout 4 synthetic fixture and rename its target to DLCRobot.esm (bundled skip-listed FO4 DLC)
            // so this test proves allowSkipListOverride: true actually executes cleaning in Tier 3.
            var baseFixture = SyntheticFixtureCatalog.Get(TargetGame.Fallout4, "top-level-itm-override-new");
            using var sourceWs = baseFixture.Materialize(Path.Combine(tempRoot, "FakeGameInstall"));
            var dlcPlugin = PluginKey.Parse("DLCRobot.esm");
            var sourceDlcPath = Path.Combine(sourceWs.DataDirectory, dlcPlugin.FileName);
            File.Copy(sourceWs.TargetPluginPath, sourceDlcPath, overwrite: true);
            File.Delete(sourceWs.TargetPluginPath);

            var fakeXEditExe = Path.Combine(tempRoot, "FO4Edit.exe");
            await File.WriteAllBytesAsync(fakeXEditExe, [0x4D, 0x5A], ct);

            var launcher = new AutoQacBackedFakeXEditLauncher(TargetGame.Fallout4, autoQacRunner, allowSkipListOverride: true);
            var xEditRunner = new XEditProcessRunner(launcher, TimeSpan.FromSeconds(60));

            using var stager = new RealGameCorpusStager(sessionTempRootDirectory: Path.Combine(tempRoot, "StagerSession"));
            string caseRoot;
            using (var stagedCase = stager.StagePluginCase(TargetGame.Fallout4, sourceWs.DataDirectory, dlcPlugin))
            {
                caseRoot = stagedCase.CaseRootDirectory;

                var outcome = await ParityHarnessCoordinator.RunRealGameCaseAsync(
                    game: TargetGame.Fallout4,
                    plugin: dlcPlugin,
                    stagedCase: stagedCase,
                    config: new ParityConfig { SkipReclean = false },
                    stagedXEditExePath: fakeXEditExe,
                    xEditRunner: xEditRunner,
                    autoQacRunner: autoQacRunner,
                    failureBundleWriter: bundleWriter,
                    ct: ct);

                outcome.Passed.ShouldBeTrue(outcome.FailureMessage ?? "real-game coordinator test should pass");
                outcome.Verdict.ShouldNotBeNull();
                outcome.Verdict!.OutcomeResult.ShouldNotBeNull();
                outcome.Verdict!.StructuralResult.ShouldNotBeNull();
                outcome.Verdict!.SemanticResult.ShouldNotBeNull();
                outcome.Verdict!.IdempotencyResult.ShouldNotBeNull();
            }

            Directory.Exists(caseRoot).ShouldBeFalse("StagedRealGameCase should be deleted on dispose after pass.");
        }
        finally
        {
            StagingFileOps.TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task MultiPluginGoldenManifest_CapturesAndVerifiesAllQueueMembersTes4AndOnam()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempRoot = CreateTempDirectory("AutoQAC_MultiPluginGolden_ONAM");
        try
        {
            var goldensDir = Path.Combine(tempRoot, "Goldens");
            var failuresDir = Path.Combine(tempRoot, "Failures");
            var goldenStore = new GoldenManifestStore(goldensDir);
            var bundleWriter = new FailureBundleWriter(failuresDir);
            var autoQacRunner = new AutoQacParityRunner();
            var fixture = SyntheticFixtureCatalog.Get(TargetGame.SkyrimSE, "sse-onam-esm-vs-esp");

            var fakeXEditExe = Path.Combine(tempRoot, "SSEEdit.exe");
            await File.WriteAllBytesAsync(fakeXEditExe, [0x4D, 0x5A], ct);

            var launcher = new AutoQacBackedFakeXEditLauncher(TargetGame.SkyrimSE, autoQacRunner);
            var xEditRunner = new XEditProcessRunner(launcher, TimeSpan.FromSeconds(60));

            var capture = await ParityHarnessCoordinator.RunLiveSyntheticCaseAsync(
                fixture: fixture,
                config: new ParityConfig { UpdateGoldens = true, SkipReclean = false },
                stagedXEditExePath: fakeXEditExe,
                xEditRunner: xEditRunner,
                autoQacRunner: autoQacRunner,
                goldenWriteStore: goldenStore,
                failureBundleWriter: bundleWriter,
                ct: ct);

            capture.Passed.ShouldBeTrue(capture.FailureMessage ?? "capture should pass");

            var manifest = goldenStore.Load(TargetGame.SkyrimSE, "sse-onam-esm-vs-esp");
            manifest.AdditionalPluginVerdicts.Count.ShouldBe(2);
            manifest.AdditionalPluginVerdicts.Select(static v => v.PluginFileName)
                .ShouldBe(["SseOnamLight.esl", "SseOnamMaster.esm"]);
            manifest.AdditionalPluginVerdicts.Single(static v => v.PluginFileName == "SseOnamMaster.esm")
                .Tes4.OnamFormIds.ShouldBe([0x000901u]);
            manifest.AdditionalPluginVerdicts.Single(static v => v.PluginFileName == "SseOnamLight.esl")
                .Tes4.OnamFormIds.ShouldBe([0x000901u]);

            // Corrupt the additional plugin's expected ONAM in the manifest and confirm Golden verification catches it!
            var mutatedAdditional = manifest.AdditionalPluginVerdicts
                .Select(v => v.PluginFileName == "SseOnamMaster.esm"
                    ? v with { Tes4 = v.Tes4 with { OnamFormIds = Array.Empty<uint>() } }
                    : v)
                .ToArray();
            var tamperedManifest = manifest with { AdditionalPluginVerdicts = mutatedAdditional };

            var failedVerify = await ParityHarnessCoordinator.RunGoldenVerificationAsync(
                fixture,
                tamperedManifest,
                autoQacRunner: autoQacRunner,
                failureBundleWriter: bundleWriter,
                ct: ct);

            failedVerify.Passed.ShouldBeFalse();
            failedVerify.Verdict.ShouldNotBeNull();
            failedVerify.Verdict!.Violations.ShouldContain(static v => v.Code == "TES4_ONAM_MISMATCH");
            failedVerify.FailureBundlePath.ShouldNotBeNullOrWhiteSpace();
            Directory.Exists(failedVerify.FailureBundlePath!).ShouldBeTrue();
        }
        finally
        {
            StagingFileOps.TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task ExpectAutoQacAbort_GoldenCaptureInIsolation_ProbesAndEnforcesBaselineXEditVersion()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempRoot = CreateTempDirectory("AutoQAC_AbortGoldenVersionGate");
        try
        {
            var goldensDir = Path.Combine(tempRoot, "Goldens");
            var goldenStore = new GoldenManifestStore(goldensDir);
            var autoQacRunner = new AutoQacParityRunner();
            var fixture = SyntheticFixtureCatalog.Get(TargetGame.SkyrimSE, "structural-corruption-abort");

            var fakeXEditExe = Path.Combine(tempRoot, "SSEEdit.exe");
            await File.WriteAllBytesAsync(fakeXEditExe, [0x4D, 0x5A], ct);

            // Simulate a non-baseline xEdit (4.1.4) when capturing structural-corruption-abort in isolation.
            var nonBaselineLauncher = new AutoQacBackedFakeXEditLauncher(
                TargetGame.SkyrimSE,
                autoQacRunner,
                reportedXEditVersion: "4.1.4");
            var xEditRunner = new XEditProcessRunner(nonBaselineLauncher, TimeSpan.FromSeconds(60));

            var ex = await Should.ThrowAsync<InvalidOperationException>(() =>
                ParityHarnessCoordinator.RunLiveSyntheticCaseAsync(
                    fixture: fixture,
                    config: new ParityConfig { UpdateGoldens = true, AllowNonBaselineGoldens = false },
                    stagedXEditExePath: fakeXEditExe,
                    xEditRunner: xEditRunner,
                    autoQacRunner: autoQacRunner,
                    goldenWriteStore: goldenStore,
                    ct: ct));

            ex.Message.ShouldContain("4.1.4");
            ex.Message.ShouldContain(ParityGate.BaselineXEditVersion);
            nonBaselineLauncher.InvocationCount.ShouldBe(1); // Probed real xEdit binary
        }
        finally
        {
            StagingFileOps.TryDeleteDirectory(tempRoot);
        }
    }

    private static string CreateTempDirectory(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>
    /// Deterministic fake xEdit launcher that simulates <c>SSEEdit</c>/<c>FO4Edit 4.1.5s</c> QAC
    /// by running AutoQACNative against the staged xEdit Data directory and emitting a verbatim
    /// TES5Edit 4.1.5s <c>-R</c> log file (with optional deliberate count mismatch injection).
    /// </summary>
    private sealed class AutoQacBackedFakeXEditLauncher : IProcessLauncher
    {
        private readonly TargetGame _game;
        private readonly AutoQacParityRunner _runner;
        private readonly bool _simulateItmCountMismatch;
        private readonly bool _allowSkipListOverride;
        private readonly string _reportedXEditVersion;
        private readonly List<string> _invokedTargets = [];

        public AutoQacBackedFakeXEditLauncher(
            TargetGame game,
            AutoQacParityRunner runner,
            bool simulateItmCountMismatch = false,
            bool allowSkipListOverride = false,
            string reportedXEditVersion = "4.1.5s")
        {
            _game = game;
            _runner = runner;
            _simulateItmCountMismatch = simulateItmCountMismatch;
            _allowSkipListOverride = allowSkipListOverride;
            _reportedXEditVersion = reportedXEditVersion;
        }

        public int InvocationCount => _invokedTargets.Count;
        public IReadOnlyList<string> InvokedTargetPlugins => _invokedTargets;

        public async Task<ProcessLaunchResult> LaunchAsync(
            ProcessLaunchRequest request,
            CancellationToken cancellationToken = default)
        {
            var dataDir = ExtractFlagValue(request.Arguments, "-D:");
            var pluginsTxt = ExtractFlagValue(request.Arguments, "-P:");
            var logPath = ExtractFlagValue(request.Arguments, "-R:");
            var targetPluginName = request.Arguments[^1];

            _invokedTargets.Add(targetPluginName);

            var pluginKey = PluginKey.Parse(targetPluginName);
            var report = await _runner.CleanPluginAsync(
                _game,
                dataDir,
                pluginsTxt,
                pluginKey,
                CleaningMode.LiveClean,
                allowSkipListOverride: _allowSkipListOverride,
                cancellationToken).ConfigureAwait(false);

            var result = report.Results.Single();
            var reportedItms = _simulateItmCountMismatch && _invokedTargets.Count == 1
                ? result.ItmCount + 2
                : result.ItmCount;

            var appName = _game == TargetGame.SkyrimSE ? "SSEEdit" : "FO4Edit";
            var logText = BuildRealisticXEdit415sLog(appName, _reportedXEditVersion, targetPluginName, result, reportedItms);
            await File.WriteAllTextAsync(logPath, logText, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);

            return new ProcessLaunchResult(
                ExitCode: 0,
                TimedOut: false,
                Elapsed: TimeSpan.FromMilliseconds(25),
                StandardOutput: string.Empty,
                StandardError: string.Empty);
        }

        private static string ExtractFlagValue(IReadOnlyList<string> args, string prefix)
        {
            var arg = args.First(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            return arg[prefix.Length..];
        }

        private static string BuildRealisticXEdit415sLog(
            string appName,
            string xEditVersion,
            string targetPluginName,
            PluginCleaningResult result,
            int reportedItmCount)
        {
            var sb = new StringBuilder();
            sb.AppendLine(CultureInfo.InvariantCulture, $"{appName} {xEditVersion} x64 (Quick Auto Clean) [Auto Load] [Auto Exit] (A1B2C3D4) starting session 2026-12-03 00:00:00");
            sb.AppendLine(CultureInfo.InvariantCulture, $"[00:00] [Undeleting and Disabling References done]  Processed Records: 100, Undeleted Records: {result.UdrCount}, Elapsed Time: 00:00");

            if (result.DeletedNavmeshCount > 0)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"[00:00] <Warning: Plugin contains {result.DeletedNavmeshCount} deleted NavMeshes which can not be undeleted>");
            }

            var unundeletableCount = OutcomeParityChecker.CountDistinctWarnings(
                result.Warnings,
                CleaningWarningCategory.UnundeletableUdr);
            if (unundeletableCount > 0)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"[00:00] <Warning: Plugin contains {unundeletableCount} deleted references which can not be undeleted>");
            }

            sb.AppendLine(CultureInfo.InvariantCulture, $"[00:00] [Removing \"Identical to Master\" records done]  Processed Records: 100, Removed Records: {reportedItmCount}, Elapsed Time: 00:00");

            var modified = result.Status == CleaningStatus.Cleaned || reportedItmCount > 0 || result.UdrCount > 0;
            sb.AppendLine(CultureInfo.InvariantCulture, $"[00:00] Saving: {targetPluginName}.save.2026_12_03_00_00_00");
            if (!modified)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"[00:00] File has not changed, removing: {targetPluginName}.save.2026_12_03_00_00_00");
            }

            sb.AppendLine("[00:00] Quick Clean mode finished.");
            return sb.ToString();
        }
    }
}
