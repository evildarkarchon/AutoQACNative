using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using AutoQACNative.Core.Domain;
using AutoQACNative.Parity.Tests.Fixtures;
using AutoQACNative.Parity.Tests.Oracle;
using AutoQACNative.Parity.Tests.Runner;

namespace AutoQACNative.Parity.Tests;

/// <summary>
/// Outcome of verifying a synthetic fixture against a committed <see cref="GoldenManifest"/>.
/// </summary>
public sealed record GoldenVerificationOutcome(
    bool Passed,
    ParityVerdict? Verdict,
    string? FailureBundlePath,
    string? FailureMessage,
    string WorkspaceRootDirectory);

/// <summary>
/// Outcome of running a live synthetic differential parity case (AutoQACNative vs. xEdit 4.1.5s).
/// </summary>
public sealed record LiveSyntheticCaseOutcome(
    bool Passed,
    IReadOnlyList<ParityVerdict> Verdicts,
    string? FailureBundlePath,
    string? FailureMessage,
    string? SavedGoldenManifestPath,
    IReadOnlyList<string> VersionWarnings,
    IReadOnlyList<string> WorkspaceRootDirectories);

/// <summary>
/// Outcome of running a Tier 3 real-game differential parity case (AutoQACNative vs. xEdit 4.1.5s).
/// </summary>
public sealed record RealGameCaseOutcome(
    bool Passed,
    ParityVerdict? Verdict,
    string? FailureBundlePath,
    string? FailureMessage,
    string? VersionWarning);

/// <summary>
/// Per-session xUnit fixture holding <see cref="ParityConfig"/> and lazily staged per-game
/// <see cref="StagedXEditTool"/> directories so each xEdit binary is staged at most once per test session
/// and cleaned up on disposal.
/// </summary>
public sealed class ParityXEditSessionFixture : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<TargetGame, StagedXEditTool> _stagedTools = new();
    private readonly Dictionary<TargetGame, string> _detectedVersions = new();
    private bool _disposed;

    public ParityXEditSessionFixture()
        : this(ParityConfigLoader.Load())
    {
    }

    internal ParityXEditSessionFixture(ParityConfig config)
    {
        Config = config ?? throw new ArgumentNullException(nameof(config));
    }

    public ParityConfig Config { get; }

    public string GetOrStageXEditExecutable(TargetGame game)
    {
        var sourceExe = ParityGate.RequireXEditExecutablePath(Config, game);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_stagedTools.TryGetValue(game, out var staged))
            {
                staged = XEditExecutableStager.StageExecutable(sourceExe);
                _stagedTools[game] = staged;
            }

            return staged.StagedExecutablePath;
        }
    }

    public void RecordDetectedXEditVersion(TargetGame game, string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return;
        }

        lock (_gate)
        {
            _detectedVersions[game] = version.Trim();
        }
    }

    public string? GetDetectedXEditVersion(TargetGame game)
    {
        lock (_gate)
        {
            return _detectedVersions.TryGetValue(game, out var version) ? version : null;
        }
    }

    public void Dispose()
    {
        List<StagedXEditTool> tools;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            tools = [.. _stagedTools.Values];
            _stagedTools.Clear();
        }

        foreach (var tool in tools)
        {
            tool.Dispose();
        }
    }
}

/// <summary>
/// Shared orchestration layer connecting <see cref="Fixtures"/>, <see cref="Oracle"/>, and
/// <see cref="Runner"/> for Tier 1 (<c>Golden</c>), Tier 2 (<c>Parity</c>), and Tier 3
/// (<c>RealGameParity</c>) xUnit v3 suites as well as deterministic mock-xEdit self-tests.
/// </summary>
public static class ParityHarnessCoordinator
{
    public static FixtureDeliberateDivergenceKind MapDeliberateDivergence(FixtureDeliberateDivergenceReason reason)
        => reason switch
        {
            FixtureDeliberateDivergenceReason.CompressedOnlyItm => FixtureDeliberateDivergenceKind.CompressedOnlyItm,
            FixtureDeliberateDivergenceReason.LocalizedMapMarkerUdrGuard => FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard,
            FixtureDeliberateDivergenceReason.UnknownSubrecordPreserved => FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved,
            FixtureDeliberateDivergenceReason.MalformedRecordBodyRecovered => FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered,
            FixtureDeliberateDivergenceReason.StructuralCorruptionFailClosed => FixtureDeliberateDivergenceKind.StructuralCorruptionFailClosed,
            FixtureDeliberateDivergenceReason.LocalizedMultiLanguageItmPreserved => FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved,
            FixtureDeliberateDivergenceReason.XEditMasterUpdatePersistencePass2Itm => FixtureDeliberateDivergenceKind.XEditMasterUpdatePersistencePass2Itm,
            FixtureDeliberateDivergenceReason.SurgicalInPlaceUdrContainerCellRetained => FixtureDeliberateDivergenceKind.SurgicalInPlaceUdrContainerCellRetained,
            _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unmapped FixtureDeliberateDivergenceReason.")
        };

    public static OracleComparisonOptions BuildOracleComparisonOptions(SyntheticFixtureDefinition fixture)
    {
        ArgumentNullException.ThrowIfNull(fixture);

        if (fixture.ExpectedDeliberateDivergences.Count == 0)
        {
            return OracleComparisonOptions.Default;
        }

        var kinds = new HashSet<FixtureDeliberateDivergenceKind>();
        var scopedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scopedByKind = new Dictionary<FixtureDeliberateDivergenceKind, HashSet<string>>();
        var compressedOnlyCount = 0;
        var localizedMapMarkerCount = 0;
        var localizedMultiLangCount = 0;
        var unknownSubrecordCount = 0;
        var malformedBodyCount = 0;
        var persistencePass2Count = 0;
        var udrContainerCellCount = 0;

        foreach (var divergence in fixture.ExpectedDeliberateDivergences)
        {
            var mapped = MapDeliberateDivergence(divergence.Reason);
            kinds.Add(mapped);

            if (!string.IsNullOrWhiteSpace(divergence.CanonicalRecordKey))
            {
                var canonical = divergence.CanonicalRecordKey.Trim();
                scopedKeys.Add(canonical);
                if (!scopedByKind.TryGetValue(mapped, out var set))
                {
                    set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    scopedByKind[mapped] = set;
                }

                set.Add(canonical);
            }

            switch (mapped)
            {
                case FixtureDeliberateDivergenceKind.CompressedOnlyItm:
                    compressedOnlyCount++;
                    break;
                case FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard:
                    localizedMapMarkerCount++;
                    break;
                case FixtureDeliberateDivergenceKind.LocalizedMultiLanguageItmPreserved:
                    localizedMultiLangCount++;
                    break;
                case FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved:
                    unknownSubrecordCount++;
                    break;
                case FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered:
                    malformedBodyCount++;
                    break;
                case FixtureDeliberateDivergenceKind.XEditMasterUpdatePersistencePass2Itm:
                    persistencePass2Count++;
                    break;
                case FixtureDeliberateDivergenceKind.SurgicalInPlaceUdrContainerCellRetained:
                    udrContainerCellCount++;
                    break;
            }
        }

        var readOnlyScopedByKind = scopedByKind.ToDictionary(
            static kvp => kvp.Key,
            static kvp => (IReadOnlySet<string>)kvp.Value);

        return new OracleComparisonOptions
        {
            DeliberateDivergences = kinds,
            ScopedDeliberateRecordKeys = scopedKeys,
            ScopedDeliberateRecordKeysByKind = readOnlyScopedByKind,
            ExpectedCompressedOnlyItmCount = compressedOnlyCount > 0 ? compressedOnlyCount : null,
            ExpectedLocalizedMapMarkerUdrSkipCount = localizedMapMarkerCount > 0 ? localizedMapMarkerCount : null,
            ExpectedLocalizedMultiLanguageItmPreservedCount = localizedMultiLangCount > 0 ? localizedMultiLangCount : null,
            ExpectedUnknownSubrecordPreservedCount = unknownSubrecordCount > 0 ? unknownSubrecordCount : null,
            ExpectedMalformedRecordBodyRecoveredCount = malformedBodyCount > 0 ? malformedBodyCount : null,
            ExpectedXEditMasterUpdatePersistencePass2ItmCount = persistencePass2Count > 0 ? persistencePass2Count : null,
            ExpectedSurgicalInPlaceUdrContainerCellRetainedCount = udrContainerCellCount > 0 ? udrContainerCellCount : null
        };
    }

    /// <summary>
    /// Orders a fixture's <see cref="SyntheticFixtureDefinition.QueuePlugins"/> according to
    /// <see cref="SyntheticFixtureDefinition.LoadOrderPluginFileNames"/> so sequential single-plugin
    /// xEdit invocations always clean masters before dependent plugins.
    /// </summary>
    public static IReadOnlyList<string> OrderQueuePluginsForXEdit(SyntheticFixtureDefinition fixture)
    {
        ArgumentNullException.ThrowIfNull(fixture);

        var loadOrderIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < fixture.LoadOrderPluginFileNames.Count; i++)
        {
            loadOrderIndex.TryAdd(fixture.LoadOrderPluginFileNames[i], i);
        }

        return fixture.QueuePlugins
            .Select((name, idx) => (Name: name, LoadIdx: loadOrderIndex.TryGetValue(name, out var lo) ? lo : int.MaxValue, OrigIdx: idx))
            .OrderBy(static item => item.LoadIdx)
            .ThenBy(static item => item.OrigIdx)
            .Select(static item => item.Name)
            .ToArray();
    }

    /// <summary>
    /// Creates a <see cref="GoldenManifestStore"/> rooted at the project source tree
    /// (<c>tests/AutoQACNative.Parity.Tests/Goldens</c>) when writing manifests via
    /// <c>AUTOQAC_UPDATE_GOLDENS=1</c>, unless an explicit override directory is provided.
    /// </summary>
    public static GoldenManifestStore CreateGoldenWriteStore(string? overrideGoldensRoot = null)
        => new(overrideGoldensRoot);

    /// <summary>
    /// Loads a golden manifest by checking the project source tree first and falling back to
    /// <c>&lt;AppContext.BaseDirectory&gt;/Goldens</c> (copied via <c>CopyToOutputDirectory</c>).
    /// </summary>
    public static bool TryLoadGoldenManifest(
        TargetGame targetGame,
        string fixtureId,
        [NotNullWhen(true)] out GoldenManifest? manifest,
        out string checkedPathsDescription,
        string? overrideGoldensRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideGoldensRoot))
        {
            var explicitStore = new GoldenManifestStore(overrideGoldensRoot);
            checkedPathsDescription = explicitStore.GetManifestPath(targetGame, fixtureId);
            return explicitStore.TryLoad(targetGame, fixtureId, out manifest);
        }

        var sourceStore = new GoldenManifestStore();
        var sourcePath = sourceStore.GetManifestPath(targetGame, fixtureId);
        if (sourceStore.TryLoad(targetGame, fixtureId, out manifest))
        {
            checkedPathsDescription = sourcePath;
            return true;
        }

        var binGoldensRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Goldens"));
        if (!string.Equals(sourceStore.GoldensRootDirectory, binGoldensRoot, StringComparison.OrdinalIgnoreCase))
        {
            var binStore = new GoldenManifestStore(binGoldensRoot);
            var binPath = binStore.GetManifestPath(targetGame, fixtureId);
            if (binStore.TryLoad(targetGame, fixtureId, out manifest))
            {
                checkedPathsDescription = binPath;
                return true;
            }

            checkedPathsDescription = $"'{sourcePath}' or '{binPath}'";
            manifest = null;
            return false;
        }

        checkedPathsDescription = sourcePath;
        manifest = null;
        return false;
    }

    public static async Task<GoldenVerificationOutcome> RunGoldenVerificationAsync(
        SyntheticFixtureDefinition fixture,
        GoldenManifest manifest,
        AutoQacParityRunner? autoQacRunner = null,
        FailureBundleWriter? failureBundleWriter = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        ArgumentNullException.ThrowIfNull(manifest);

        autoQacRunner ??= new AutoQacParityRunner();
        failureBundleWriter ??= new FailureBundleWriter();

        var targetPluginKey = PluginKey.Parse(fixture.TargetPluginFileName);
        var options = BuildOracleComparisonOptions(fixture);

        using var workspace = fixture.Materialize();
        var workspaceRoot = workspace.RootDirectory;
        var orderedQueueNames = OrderQueuePluginsForXEdit(fixture);
        var inputBytesByPlugin = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var pluginFileName in orderedQueueNames)
        {
            inputBytesByPlugin[pluginFileName] = await File.ReadAllBytesAsync(
                workspace.GetDataFilePath(pluginFileName),
                ct).ConfigureAwait(false);
        }

        var inputBytes = inputBytesByPlugin[fixture.TargetPluginFileName];

        // 1. Always enforce fixtureInputSha256 drift guard first (hard fail, never skip).
        var driftViolation = GoldenManifestStore.VerifyInputHash(manifest, workspace.FixtureInputSha256);
        if (driftViolation is not null)
        {
            var driftVerdict = new ParityVerdict
            {
                TargetGame = fixture.TargetGame,
                Plugin = targetPluginKey,
                Violations = [driftViolation]
            };

            var bundlePath = failureBundleWriter.WriteBundle(new FailureBundleRequest
            {
                TargetGame = fixture.TargetGame,
                CaseName = $"golden_{fixture.FixtureId}",
                Plugin = targetPluginKey,
                InputPluginBytes = inputBytes,
                Verdict = driftVerdict
            });

            var message = FormatFailureMessage(
                $"Golden manifest input SHA-256 drift detected for {fixture.TargetGame}/{fixture.FixtureId}.",
                driftVerdict.FormatDiffSummary(),
                bundlePath);

            return new GoldenVerificationOutcome(false, driftVerdict, bundlePath, message, workspaceRoot);
        }

        // 2. Run AutoQACNative (single plugin or full queue for multi-plugin fixtures).
        var queueKeys = fixture.QueuePlugins.Select(PluginKey.Parse).ToArray();
        var runReport = queueKeys.Length == 1
            ? await autoQacRunner.CleanPluginAsync(
                fixture.TargetGame,
                workspace.DataDirectory,
                workspace.PluginsTxtPath,
                queueKeys[0],
                CleaningMode.LiveClean,
                allowSkipListOverride: false,
                ct).ConfigureAwait(false)
            : await autoQacRunner.CleanQueueAsync(
                fixture.TargetGame,
                workspace.DataDirectory,
                workspace.PluginsTxtPath,
                queueKeys,
                CleaningMode.LiveClean,
                allowSkipListOverride: false,
                ct).ConfigureAwait(false);

        var targetResult = runReport.Results.FirstOrDefault(r => r.Plugin.Equals(targetPluginKey));
        if (targetResult is null)
        {
            var summary = $"AutoQACNative report did not include target plugin '{targetPluginKey.FileName}'. FatalError: {runReport.FatalError ?? "<none>"}.";
            var bundlePath = failureBundleWriter.WriteBundle(new FailureBundleRequest
            {
                TargetGame = fixture.TargetGame,
                CaseName = $"golden_{fixture.FixtureId}",
                Plugin = targetPluginKey,
                InputPluginBytes = inputBytes,
                AutoQacRunReport = runReport,
                DiffSummaryOverride = summary
            });

            return new GoldenVerificationOutcome(
                false,
                null,
                bundlePath,
                FormatFailureMessage($"Golden verification failed for {fixture.TargetGame}/{fixture.FixtureId}.", summary, bundlePath),
                workspaceRoot);
        }

        var postCleanBytes = await File.ReadAllBytesAsync(workspace.TargetPluginPath, ct).ConfigureAwait(false);

        // 3. Handle ExpectAutoQacAbort (structural corruption fail-closed).
        if (fixture.ExpectAutoQacAbort)
        {
            var abortVerdict = GoldenManifestStore.VerifyAgainstGolden(
                manifest,
                workspace.FixtureInputSha256,
                targetResult,
                autoQacPostCleanSnapshot: null,
                autoQacRepairedUdrs: null,
                options);

            var diskMutated = !inputBytes.AsSpan().SequenceEqual(postCleanBytes);
            if (!abortVerdict.Passed || diskMutated || string.IsNullOrWhiteSpace(targetResult.ErrorMessage))
            {
                var extraViolations = new List<ParityViolation>(abortVerdict.Violations);
                if (diskMutated)
                {
                    extraViolations.Add(new ParityViolation(
                        ParityLayer.GoldenManifest,
                        "STRUCTURAL_CORRUPTION_MUTATED_DISK_BYTES",
                        $"AutoQACNative modified target plugin bytes on disk for fail-closed fixture '{fixture.FixtureId}'."));
                }

                if (string.IsNullOrWhiteSpace(targetResult.ErrorMessage))
                {
                    extraViolations.Add(new ParityViolation(
                        ParityLayer.GoldenManifest,
                        "STRUCTURAL_CORRUPTION_MISSING_ERROR_MESSAGE",
                        $"AutoQACNative failed closed on '{fixture.FixtureId}' without emitting an ErrorMessage."));
                }

                var combinedVerdict = abortVerdict with { Violations = extraViolations };
                var bundlePath = failureBundleWriter.WriteBundle(new FailureBundleRequest
                {
                    TargetGame = fixture.TargetGame,
                    CaseName = $"golden_{fixture.FixtureId}",
                    Plugin = targetPluginKey,
                    InputPluginBytes = inputBytes,
                    AutoQacOutputBytes = postCleanBytes,
                    AutoQacResult = targetResult,
                    AutoQacRunReport = runReport,
                    Verdict = combinedVerdict
                });

                return new GoldenVerificationOutcome(
                    false,
                    combinedVerdict,
                    bundlePath,
                    FormatFailureMessage($"Golden fail-closed verification failed for {fixture.TargetGame}/{fixture.FixtureId}.", combinedVerdict.FormatDiffSummary(), bundlePath),
                    workspaceRoot);
            }

            return new GoldenVerificationOutcome(true, abortVerdict, null, null, workspaceRoot);
        }

        // 4. For normal fixtures, build structural snapshot + repaired UDR assertions and verify against golden.
        PluginStructuralSnapshot? snapshot = null;
        IReadOnlyList<RepairedUdrAssertion>? repairedUdrs = null;
        if (targetResult.Status is CleaningStatus.Cleaned or CleaningStatus.AlreadyClean or CleaningStatus.WouldClean)
        {
            snapshot = StructuralParityChecker.BuildSnapshot(postCleanBytes, targetPluginKey, fixture.TargetGame);
            repairedUdrs = SemanticRecordDiffOracle.ExtractRepairedUdrAssertions(
                inputBytes,
                postCleanBytes,
                targetPluginKey,
                fixture.TargetGame,
                targetResult);
        }

        var verdict = GoldenManifestStore.VerifyAgainstGolden(
            manifest,
            workspace.FixtureInputSha256,
            targetResult,
            snapshot,
            repairedUdrs,
            options);

        // Also verify every additional plugin in multi-plugin queue fixtures against GoldenManifest.AdditionalPluginVerdicts.
        var extraQueueViolations = new List<ParityViolation>(verdict.Violations);
        var combinedDivergences = new List<RecordedDivergence>(verdict.RecordedDivergences);

        if (!string.IsNullOrWhiteSpace(runReport.FatalError))
        {
            extraQueueViolations.Add(new ParityViolation(
                ParityLayer.Outcome,
                "AUTOQAC_FATAL_ERROR",
                $"AutoQACNative reported FatalError: {runReport.FatalError}"));
        }

        var additionalGoldenByName = manifest.AdditionalPluginVerdicts.ToDictionary(
            static v => v.PluginFileName,
            StringComparer.OrdinalIgnoreCase);

        foreach (var pluginFileName in orderedQueueNames)
        {
            if (string.Equals(pluginFileName, fixture.TargetPluginFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var otherPluginKey = PluginKey.Parse(pluginFileName);
            var otherResult = runReport.Results.FirstOrDefault(r => r.Plugin.Equals(otherPluginKey));
            if (otherResult is null)
            {
                extraQueueViolations.Add(new ParityViolation(
                    ParityLayer.Outcome,
                    "QUEUE_MEMBER_MISSING",
                    $"AutoQACNative report did not include queue member '{pluginFileName}'."));
                continue;
            }

            if (!additionalGoldenByName.TryGetValue(pluginFileName, out var expectedAdditional))
            {
                extraQueueViolations.Add(new ParityViolation(
                    ParityLayer.GoldenManifest,
                    "GOLDEN_ADDITIONAL_PLUGIN_MISSING",
                    $"Golden manifest for multi-plugin fixture '{fixture.FixtureId}' is missing an AdditionalPluginVerdicts entry for '{pluginFileName}'. "
                    + $"Re-run the live Parity suite with {ParityConfigLoader.EnvUpdateGoldens}=1 to refresh the manifest."));
                continue;
            }

            var otherPostBytes = await File.ReadAllBytesAsync(workspace.GetDataFilePath(pluginFileName), ct).ConfigureAwait(false);
            PluginStructuralSnapshot? otherSnapshot = null;
            IReadOnlyList<RepairedUdrAssertion>? otherRepairedUdrs = null;
            if (otherResult.Status is CleaningStatus.Cleaned or CleaningStatus.AlreadyClean or CleaningStatus.WouldClean)
            {
                otherSnapshot = StructuralParityChecker.BuildSnapshot(otherPostBytes, otherPluginKey, fixture.TargetGame);
                otherRepairedUdrs = SemanticRecordDiffOracle.ExtractRepairedUdrAssertions(
                    inputBytesByPlugin[pluginFileName],
                    otherPostBytes,
                    otherPluginKey,
                    fixture.TargetGame,
                    otherResult);
            }

            var otherVerdict = GoldenManifestStore.VerifyAdditionalPluginAgainstGolden(
                fixture.TargetGame,
                manifest.XEditVersion,
                expectedAdditional,
                otherResult,
                otherSnapshot,
                otherRepairedUdrs,
                OracleComparisonOptions.Default);

            extraQueueViolations.AddRange(otherVerdict.Violations);
            combinedDivergences.AddRange(otherVerdict.RecordedDivergences);

            if (!otherVerdict.Passed)
            {
                var otherBundlePath = failureBundleWriter.WriteBundle(new FailureBundleRequest
                {
                    TargetGame = fixture.TargetGame,
                    CaseName = $"golden_{fixture.FixtureId}_{Path.GetFileNameWithoutExtension(pluginFileName)}",
                    Plugin = otherPluginKey,
                    InputPluginBytes = inputBytesByPlugin[pluginFileName],
                    AutoQacOutputBytes = otherPostBytes,
                    AutoQacResult = otherResult,
                    AutoQacRunReport = runReport,
                    Verdict = otherVerdict
                });

                return new GoldenVerificationOutcome(
                    false,
                    otherVerdict,
                    otherBundlePath,
                    FormatFailureMessage(
                        $"Golden parity verification failed for {fixture.TargetGame}/{fixture.FixtureId} queue member '{pluginFileName}'.",
                        otherVerdict.FormatDiffSummary(),
                        otherBundlePath),
                    workspaceRoot);
            }
        }

        if (extraQueueViolations.Count != verdict.Violations.Count || combinedDivergences.Count != verdict.RecordedDivergences.Count)
        {
            verdict = verdict with
            {
                Violations = extraQueueViolations,
                RecordedDivergences = combinedDivergences
            };
        }

        if (!verdict.Passed)
        {
            var bundlePath = failureBundleWriter.WriteBundle(new FailureBundleRequest
            {
                TargetGame = fixture.TargetGame,
                CaseName = $"golden_{fixture.FixtureId}",
                Plugin = targetPluginKey,
                InputPluginBytes = inputBytes,
                AutoQacOutputBytes = postCleanBytes,
                AutoQacResult = targetResult,
                AutoQacRunReport = runReport,
                Verdict = verdict
            });

            return new GoldenVerificationOutcome(
                false,
                verdict,
                bundlePath,
                FormatFailureMessage($"Golden parity verification failed for {fixture.TargetGame}/{fixture.FixtureId}.", verdict.FormatDiffSummary(), bundlePath),
                workspaceRoot);
        }

        return new GoldenVerificationOutcome(true, verdict, null, null, workspaceRoot);
    }

    public static async Task<LiveSyntheticCaseOutcome> RunLiveSyntheticCaseAsync(
        SyntheticFixtureDefinition fixture,
        ParityConfig config,
        string stagedXEditExePath,
        XEditProcessRunner xEditRunner,
        AutoQacParityRunner autoQacRunner,
        GoldenManifestStore? goldenWriteStore = null,
        FailureBundleWriter? failureBundleWriter = null,
        Action<TargetGame, string>? onXEditVersionDetected = null,
        Func<TargetGame, string?>? getDetectedXEditVersion = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrWhiteSpace(stagedXEditExePath);
        ArgumentNullException.ThrowIfNull(xEditRunner);
        ArgumentNullException.ThrowIfNull(autoQacRunner);

        failureBundleWriter ??= new FailureBundleWriter();

        var targetPluginKey = PluginKey.Parse(fixture.TargetPluginFileName);
        var options = BuildOracleComparisonOptions(fixture);
        var versionWarnings = new List<string>();
        var workspaceRoots = new List<string>();

        // Special handling for fail-closed structural corruption fixtures.
        if (fixture.ExpectAutoQacAbort)
        {
            using var abortWs = fixture.Materialize();
            workspaceRoots.Add(abortWs.RootDirectory);

            var preCleanBytes = await File.ReadAllBytesAsync(abortWs.TargetPluginPath, ct).ConfigureAwait(false);
            var report = await autoQacRunner.CleanPluginAsync(
                fixture.TargetGame,
                abortWs.DataDirectory,
                abortWs.PluginsTxtPath,
                targetPluginKey,
                CleaningMode.LiveClean,
                allowSkipListOverride: false,
                ct).ConfigureAwait(false);

            var postBytes = await File.ReadAllBytesAsync(abortWs.TargetPluginPath, ct).ConfigureAwait(false);
            var result = report.Results.SingleOrDefault();
            var bytesUntouched = preCleanBytes.AsSpan().SequenceEqual(postBytes);

            if (result is null || result.Status != CleaningStatus.Failed || string.IsNullOrWhiteSpace(result.ErrorMessage) || !bytesUntouched)
            {
                var summary = $"Expected AutoQACNative to fail closed without corrupting target plugin bytes on '{fixture.FixtureId}', "
                    + $"but got Status={result?.Status.ToString() ?? "<missing>"}, ErrorMessage='{result?.ErrorMessage ?? "<empty>"}', BytesUntouched={bytesUntouched}.";

                var bundlePath = failureBundleWriter.WriteBundle(new FailureBundleRequest
                {
                    TargetGame = fixture.TargetGame,
                    CaseName = fixture.FixtureId,
                    Plugin = targetPluginKey,
                    InputPluginBytes = preCleanBytes,
                    AutoQacOutputBytes = postBytes,
                    AutoQacResult = result,
                    AutoQacRunReport = report,
                    DiffSummaryOverride = summary
                });

                return new LiveSyntheticCaseOutcome(
                    false,
                    Array.Empty<ParityVerdict>(),
                    bundlePath,
                    FormatFailureMessage($"Live synthetic fail-closed check failed for {fixture.TargetGame}/{fixture.FixtureId}.", summary, bundlePath),
                    null,
                    versionWarnings,
                    workspaceRoots);
            }

            string? savedAbortGoldenPath = null;
            if (config.UpdateGoldens)
            {
                var detectedVersion = getDetectedXEditVersion?.Invoke(fixture.TargetGame);
                if (string.IsNullOrWhiteSpace(detectedVersion))
                {
                    // Probe the real xEdit binary on the minimal already-clean fixture so baseline version gating
                    // is never bypassed when structural-corruption-abort runs in isolation under AUTOQAC_UPDATE_GOLDENS=1.
                    var probeFixture = SyntheticFixtureCatalog.Get(fixture.TargetGame, "already-clean");
                    using var probeWs = probeFixture.Materialize();
                    var probeRun = await xEditRunner.RunAsync(new XEditRunRequest
                    {
                        TargetGame = fixture.TargetGame,
                        StagedExecutablePath = stagedXEditExePath,
                        DataDirectory = probeWs.DataDirectory,
                        PluginsTxtPath = probeWs.PluginsTxtPath,
                        TargetPluginFileName = probeFixture.TargetPluginFileName,
                        Timeout = config.PerPluginTimeout
                    }, ct).ConfigureAwait(false);

                    var parsedProbe = XEditLogParser.Parse(probeRun.RawLogText);
                    detectedVersion = parsedProbe.XEditVersion;
                    if (!string.IsNullOrWhiteSpace(detectedVersion))
                    {
                        onXEditVersionDetected?.Invoke(fixture.TargetGame, detectedVersion);
                    }
                }

                var versionCheck = ParityGate.EnforceXEditVersion(config, detectedVersion, isGoldenCapture: true);
                if (versionCheck.WarningMessage is not null)
                {
                    versionWarnings.Add(versionCheck.WarningMessage);
                }

                var abortManifest = new GoldenManifest
                {
                    SchemaVersion = GoldenManifest.CurrentSchemaVersion,
                    XEditVersion = string.IsNullOrWhiteSpace(detectedVersion) ? "unknown" : detectedVersion.Trim(),
                    TargetGame = fixture.TargetGame,
                    FixtureId = fixture.FixtureId,
                    FixtureInputSha256 = abortWs.FixtureInputSha256,
                    Modified = false,
                    ItmCount = 0,
                    UdrCount = 0,
                    DeletedNavmeshCount = 0,
                    UnundeletableReferenceCount = 0,
                    PassCount = 0,
                    SurvivingRecords = Array.Empty<SurvivingRecordKey>(),
                    Tes4 = new Tes4Summary(),
                    RepairedUdrs = Array.Empty<RepairedUdrAssertion>(),
                    DeliberateDivergences = options.DeliberateDivergences.OrderBy(static d => d).ToArray()
                };

                var store = goldenWriteStore ?? CreateGoldenWriteStore();
                savedAbortGoldenPath = store.Save(abortManifest);
            }

            return new LiveSyntheticCaseOutcome(
                true,
                Array.Empty<ParityVerdict>(),
                null,
                null,
                savedAbortGoldenPath,
                versionWarnings,
                workspaceRoots);
        }

        // Normal synthetic fixtures: materialize two independent copies (AutoQACNative & xEdit).
        using var autoWs = fixture.Materialize();
        using var xEditWs = fixture.Materialize();
        workspaceRoots.Add(autoWs.RootDirectory);
        workspaceRoots.Add(xEditWs.RootDirectory);

        var orderedQueueNames = OrderQueuePluginsForXEdit(fixture);
        var preCleanBytesByPlugin = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var pluginFileName in orderedQueueNames)
        {
            preCleanBytesByPlugin[pluginFileName] = await File.ReadAllBytesAsync(
                autoWs.GetDataFilePath(pluginFileName),
                ct).ConfigureAwait(false);
        }

        // 1. Run AutoQACNative over the fixture's declared QueuePlugins (preserving intentional ordering for topological sort tests).
        var queueKeys = fixture.QueuePlugins.Select(PluginKey.Parse).ToArray();
        var autoQacReport = queueKeys.Length == 1
            ? await autoQacRunner.CleanPluginAsync(
                fixture.TargetGame,
                autoWs.DataDirectory,
                autoWs.PluginsTxtPath,
                queueKeys[0],
                CleaningMode.LiveClean,
                allowSkipListOverride: false,
                ct).ConfigureAwait(false)
            : await autoQacRunner.CleanQueueAsync(
                fixture.TargetGame,
                autoWs.DataDirectory,
                autoWs.PluginsTxtPath,
                queueKeys,
                CleaningMode.LiveClean,
                allowSkipListOverride: false,
                ct).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(autoQacReport.FatalError))
        {
            var summary = $"AutoQACNative reported FatalError on '{fixture.FixtureId}': {autoQacReport.FatalError}";
            var bundlePath = failureBundleWriter.WriteBundle(new FailureBundleRequest
            {
                TargetGame = fixture.TargetGame,
                CaseName = fixture.FixtureId,
                Plugin = targetPluginKey,
                InputPluginBytes = preCleanBytesByPlugin[fixture.TargetPluginFileName],
                AutoQacOutputPath = autoWs.TargetPluginPath,
                AutoQacRunReport = autoQacReport,
                DiffSummaryOverride = summary
            });

            return new LiveSyntheticCaseOutcome(
                false,
                Array.Empty<ParityVerdict>(),
                bundlePath,
                FormatFailureMessage($"AutoQACNative fatal error on {fixture.TargetGame}/{fixture.FixtureId}.", summary, bundlePath),
                null,
                versionWarnings,
                workspaceRoots);
        }

        // Snapshot AutoQACNative cleaned bytes BEFORE any Layer 4 re-clean can touch autoWs.DataDirectory.
        var autoQacBytesByPlugin = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var pluginFileName in orderedQueueNames)
        {
            autoQacBytesByPlugin[pluginFileName] = await File.ReadAllBytesAsync(
                autoWs.GetDataFilePath(pluginFileName),
                ct).ConfigureAwait(false);
        }

        // 2. Run xEdit sequentially over the queue in load order (masters before dependents).
        var xEditRunsByPlugin = new Dictionary<string, XEditRunResult>(StringComparer.OrdinalIgnoreCase);
        var xEditLogsByPlugin = new Dictionary<string, XEditLogParseResult>(StringComparer.OrdinalIgnoreCase);

        foreach (var pluginFileName in orderedQueueNames)
        {
            var pluginKey = PluginKey.Parse(pluginFileName);
            var xEditRun = await xEditRunner.RunAsync(new XEditRunRequest
            {
                TargetGame = fixture.TargetGame,
                StagedExecutablePath = stagedXEditExePath,
                DataDirectory = xEditWs.DataDirectory,
                PluginsTxtPath = xEditWs.PluginsTxtPath,
                TargetPluginFileName = pluginFileName,
                Timeout = config.PerPluginTimeout
            }, ct).ConfigureAwait(false);

            xEditRunsByPlugin[pluginFileName] = xEditRun;

            if (!xEditRun.Succeeded)
            {
                var summary = BuildXEditProcessFailureSummary(fixture.TargetGame, fixture.FixtureId, pluginFileName, xEditRun);
                var bundlePath = failureBundleWriter.WriteBundle(new FailureBundleRequest
                {
                    TargetGame = fixture.TargetGame,
                    CaseName = $"{fixture.FixtureId}_{pluginFileName}",
                    Plugin = pluginKey,
                    InputPluginBytes = preCleanBytesByPlugin[pluginFileName],
                    AutoQacOutputBytes = autoQacBytesByPlugin[pluginFileName],
                    XEditOutputPath = xEditWs.GetDataFilePath(pluginFileName),
                    XEditLogText = xEditRun.RawLogText,
                    AutoQacRunReport = autoQacReport,
                    DiffSummaryOverride = summary
                });

                return new LiveSyntheticCaseOutcome(
                    false,
                    Array.Empty<ParityVerdict>(),
                    bundlePath,
                    FormatFailureMessage($"xEdit invocation failed for {fixture.TargetGame}/{fixture.FixtureId} ({pluginFileName}).", summary, bundlePath),
                    null,
                    versionWarnings,
                    workspaceRoots);
            }

            var parsedLog = XEditLogParser.Parse(xEditRun.RawLogText);
            if (!string.IsNullOrWhiteSpace(parsedLog.XEditVersion))
            {
                onXEditVersionDetected?.Invoke(fixture.TargetGame, parsedLog.XEditVersion);
            }

            var versionCheck = ParityGate.EnforceXEditVersion(config, parsedLog.XEditVersion, isGoldenCapture: config.UpdateGoldens);
            if (versionCheck.WarningMessage is not null)
            {
                versionWarnings.Add(versionCheck.WarningMessage);
            }

            xEditLogsByPlugin[pluginFileName] = parsedLog;
        }

        // Snapshot xEdit cleaned bytes BEFORE Layer 4.
        var xEditBytesByPlugin = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var pluginFileName in orderedQueueNames)
        {
            xEditBytesByPlugin[pluginFileName] = await File.ReadAllBytesAsync(
                xEditWs.GetDataFilePath(pluginFileName),
                ct).ConfigureAwait(false);
        }

        // 3. Layer 4 dual-direction idempotency cross-check (unless SkipReclean is set).
        var xEditRecleanRunsByPlugin = new Dictionary<string, XEditRunResult>(StringComparer.OrdinalIgnoreCase);
        var xEditRecleanLogsByPlugin = new Dictionary<string, XEditLogParseResult>(StringComparer.OrdinalIgnoreCase);
        var autoQacDryRunByPlugin = new Dictionary<string, PluginCleaningResult>(StringComparer.OrdinalIgnoreCase);

        if (!config.SkipReclean)
        {
            foreach (var pluginFileName in orderedQueueNames)
            {
                var pluginKey = PluginKey.Parse(pluginFileName);

                // Direction A: feed AutoQACNative's cleaned output back into xEdit QAC.
                var recleanRun = await xEditRunner.RunAsync(new XEditRunRequest
                {
                    TargetGame = fixture.TargetGame,
                    StagedExecutablePath = stagedXEditExePath,
                    DataDirectory = autoWs.DataDirectory,
                    PluginsTxtPath = autoWs.PluginsTxtPath,
                    TargetPluginFileName = pluginFileName,
                    Timeout = config.PerPluginTimeout
                }, ct).ConfigureAwait(false);

                xEditRecleanRunsByPlugin[pluginFileName] = recleanRun;
                if (!recleanRun.Succeeded)
                {
                    var summary = BuildXEditProcessFailureSummary(
                        fixture.TargetGame,
                        $"{fixture.FixtureId} (Layer 4 xEdit re-clean)",
                        pluginFileName,
                        recleanRun);

                    var bundlePath = failureBundleWriter.WriteBundle(new FailureBundleRequest
                    {
                        TargetGame = fixture.TargetGame,
                        CaseName = $"{fixture.FixtureId}_{pluginFileName}_reclean",
                        Plugin = pluginKey,
                        InputPluginBytes = preCleanBytesByPlugin[pluginFileName],
                        AutoQacOutputBytes = autoQacBytesByPlugin[pluginFileName],
                        XEditOutputBytes = xEditBytesByPlugin[pluginFileName],
                        XEditLogText = xEditRunsByPlugin[pluginFileName].RawLogText,
                        XEditRecleanLogText = recleanRun.RawLogText,
                        AutoQacRunReport = autoQacReport,
                        DiffSummaryOverride = summary
                    });

                    return new LiveSyntheticCaseOutcome(
                        false,
                        Array.Empty<ParityVerdict>(),
                        bundlePath,
                        FormatFailureMessage($"Layer 4 xEdit re-clean failed for {fixture.TargetGame}/{fixture.FixtureId} ({pluginFileName}).", summary, bundlePath),
                        null,
                        versionWarnings,
                        workspaceRoots);
                }

                xEditRecleanLogsByPlugin[pluginFileName] = XEditLogParser.Parse(recleanRun.RawLogText);

                // Direction B: run AutoQACNative DryRun on xEdit's cleaned output.
                var dryRunReport = await autoQacRunner.CleanPluginAsync(
                    fixture.TargetGame,
                    xEditWs.DataDirectory,
                    xEditWs.PluginsTxtPath,
                    pluginKey,
                    CleaningMode.DryRun,
                    allowSkipListOverride: false,
                    ct).ConfigureAwait(false);

                var dryRunResult = dryRunReport.Results.FirstOrDefault(r => r.Plugin.Equals(pluginKey));
                if (dryRunResult is null || !string.IsNullOrWhiteSpace(dryRunReport.FatalError))
                {
                    var summary = $"Layer 4 AutoQACNative DryRun on xEdit output failed for '{pluginFileName}'. "
                        + $"FatalError: {dryRunReport.FatalError ?? "<missing plugin result>"}.";
                    var bundlePath = failureBundleWriter.WriteBundle(new FailureBundleRequest
                    {
                        TargetGame = fixture.TargetGame,
                        CaseName = $"{fixture.FixtureId}_{pluginFileName}_dryrun",
                        Plugin = pluginKey,
                        InputPluginBytes = preCleanBytesByPlugin[pluginFileName],
                        AutoQacOutputBytes = autoQacBytesByPlugin[pluginFileName],
                        XEditOutputBytes = xEditBytesByPlugin[pluginFileName],
                        XEditLogText = xEditRunsByPlugin[pluginFileName].RawLogText,
                        XEditRecleanLogText = recleanRun.RawLogText,
                        AutoQacRunReport = dryRunReport,
                        DiffSummaryOverride = summary
                    });

                    return new LiveSyntheticCaseOutcome(
                        false,
                        Array.Empty<ParityVerdict>(),
                        bundlePath,
                        FormatFailureMessage($"Layer 4 AutoQACNative DryRun failed for {fixture.TargetGame}/{fixture.FixtureId} ({pluginFileName}).", summary, bundlePath),
                        null,
                        versionWarnings,
                        workspaceRoots);
                }

                autoQacDryRunByPlugin[pluginFileName] = dryRunResult;
            }
        }

        // 4. Evaluate all 4 layers via ParityOracle for every plugin in the queue.
        var oracle = new ParityOracle();
        var verdicts = new List<ParityVerdict>(orderedQueueNames.Count);

        foreach (var pluginFileName in orderedQueueNames)
        {
            var pluginKey = PluginKey.Parse(pluginFileName);
            var autoResult = autoQacReport.Results.Single(r => r.Plugin.Equals(pluginKey));
            var xEditLog = xEditLogsByPlugin[pluginFileName];

            // Apply fixture deliberate divergences to the target plugin (and all queue plugins if single-plugin).
            var pluginOptions = orderedQueueNames.Count == 1
                || string.Equals(pluginFileName, fixture.TargetPluginFileName, StringComparison.OrdinalIgnoreCase)
                    ? options
                    : OracleComparisonOptions.Default;

            xEditRecleanLogsByPlugin.TryGetValue(pluginFileName, out var recleanLog);
            autoQacDryRunByPlugin.TryGetValue(pluginFileName, out var dryRunResult);

            var verdict = oracle.Evaluate(new ParityEvaluationInput
            {
                TargetGame = fixture.TargetGame,
                Plugin = pluginKey,
                AutoQacResult = autoResult,
                XEditLog = xEditLog,
                InputPluginBytes = preCleanBytesByPlugin[pluginFileName],
                AutoQacOutputBytes = autoQacBytesByPlugin[pluginFileName],
                XEditOutputBytes = xEditBytesByPlugin[pluginFileName],
                XEditRecleanOfAutoQacLog = recleanLog,
                AutoQacDryRunOfXEditResult = dryRunResult,
                Options = pluginOptions
            });

            verdicts.Add(verdict);

            if (!verdict.Passed)
            {
                xEditRecleanRunsByPlugin.TryGetValue(pluginFileName, out var recleanRun);
                var caseName = orderedQueueNames.Count == 1
                    ? fixture.FixtureId
                    : $"{fixture.FixtureId}_{Path.GetFileNameWithoutExtension(pluginFileName)}";

                var bundlePath = failureBundleWriter.WriteBundle(new FailureBundleRequest
                {
                    TargetGame = fixture.TargetGame,
                    CaseName = caseName,
                    Plugin = pluginKey,
                    InputPluginBytes = preCleanBytesByPlugin[pluginFileName],
                    AutoQacOutputBytes = autoQacBytesByPlugin[pluginFileName],
                    XEditOutputBytes = xEditBytesByPlugin[pluginFileName],
                    XEditLogText = xEditRunsByPlugin[pluginFileName].RawLogText,
                    XEditRecleanLogText = recleanRun?.RawLogText,
                    AutoQacResult = autoResult,
                    AutoQacRunReport = autoQacReport,
                    Verdict = verdict
                });

                return new LiveSyntheticCaseOutcome(
                    false,
                    verdicts,
                    bundlePath,
                    FormatFailureMessage(
                        $"Live differential parity failed for {fixture.TargetGame}/{fixture.FixtureId} ({pluginFileName}).",
                        verdict.FormatDiffSummary(),
                        bundlePath),
                    null,
                    versionWarnings,
                    workspaceRoots);
            }
        }

        // 5. Capture / update committed JSON golden manifest when AUTOQAC_UPDATE_GOLDENS=1 and all verdicts passed.
        string? savedGoldenPath = null;
        if (config.UpdateGoldens)
        {
            var targetXEditLog = xEditLogsByPlugin[fixture.TargetPluginFileName];
            var targetInputBytes = preCleanBytesByPlugin[fixture.TargetPluginFileName];
            var targetXEditBytes = xEditBytesByPlugin[fixture.TargetPluginFileName];

            var xEditSnapshot = StructuralParityChecker.BuildSnapshot(targetXEditBytes, targetPluginKey, fixture.TargetGame);
            var xEditRepairedUdrs = SemanticRecordDiffOracle.ExtractRepairedUdrAssertions(
                targetInputBytes,
                targetXEditBytes,
                targetPluginKey,
                fixture.TargetGame);

            var additionalVerdicts = new List<GoldenPluginVerdict>();
            foreach (var pluginFileName in orderedQueueNames)
            {
                if (string.Equals(pluginFileName, fixture.TargetPluginFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var addKey = PluginKey.Parse(pluginFileName);
                var addXEditBytes = xEditBytesByPlugin[pluginFileName];
                var addSnapshot = StructuralParityChecker.BuildSnapshot(addXEditBytes, addKey, fixture.TargetGame);
                var addUdrs = SemanticRecordDiffOracle.ExtractRepairedUdrAssertions(
                    preCleanBytesByPlugin[pluginFileName],
                    addXEditBytes,
                    addKey,
                    fixture.TargetGame);

                additionalVerdicts.Add(GoldenPluginVerdict.CreateFromXEditRun(
                    pluginFileName,
                    xEditLogsByPlugin[pluginFileName],
                    addSnapshot,
                    addUdrs));
            }

            var manifest = GoldenManifest.CreateFromXEditRun(
                fixture.TargetGame,
                fixture.FixtureId,
                autoWs.FixtureInputSha256,
                targetXEditLog,
                xEditSnapshot,
                xEditRepairedUdrs,
                options.DeliberateDivergences,
                additionalVerdicts);

            var store = goldenWriteStore ?? CreateGoldenWriteStore();
            savedGoldenPath = store.Save(manifest);
        }

        return new LiveSyntheticCaseOutcome(
            true,
            verdicts,
            null,
            null,
            savedGoldenPath,
            versionWarnings,
            workspaceRoots);
    }

    public static async Task<RealGameCaseOutcome> RunRealGameCaseAsync(
        TargetGame game,
        PluginKey plugin,
        StagedRealGameCase stagedCase,
        ParityConfig config,
        string stagedXEditExePath,
        XEditProcessRunner xEditRunner,
        AutoQacParityRunner autoQacRunner,
        FailureBundleWriter? failureBundleWriter = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stagedCase);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrWhiteSpace(stagedXEditExePath);
        ArgumentNullException.ThrowIfNull(xEditRunner);
        ArgumentNullException.ThrowIfNull(autoQacRunner);

        failureBundleWriter ??= new FailureBundleWriter();

        var inputBytes = await File.ReadAllBytesAsync(stagedCase.AutoQacTargetPluginPath, ct).ConfigureAwait(false);

        // 1. Run AutoQACNative with allowSkipListOverride: true on the isolated copy.
        var autoQacReport = await autoQacRunner.CleanPluginAsync(
            game,
            stagedCase.AutoQacDataDirectory,
            stagedCase.AutoQacPluginsTxtPath,
            plugin,
            CleaningMode.LiveClean,
            allowSkipListOverride: true,
            ct).ConfigureAwait(false);

        var autoQacResult = autoQacReport.Results.FirstOrDefault(r => r.Plugin.Equals(plugin));
        if (autoQacResult is null || !string.IsNullOrWhiteSpace(autoQacReport.FatalError))
        {
            var summary = $"AutoQACNative failed to produce a clean result for real-game plugin '{plugin.FileName}'. "
                + $"FatalError: {autoQacReport.FatalError ?? "<none>"}.";
            var bundlePath = failureBundleWriter.WriteBundle(new FailureBundleRequest
            {
                TargetGame = game,
                CaseName = $"realgame_{Path.GetFileNameWithoutExtension(plugin.FileName)}",
                Plugin = plugin,
                InputPluginBytes = inputBytes,
                AutoQacOutputPath = stagedCase.AutoQacTargetPluginPath,
                AutoQacResult = autoQacResult,
                AutoQacRunReport = autoQacReport,
                DiffSummaryOverride = summary
            });

            return new RealGameCaseOutcome(
                false,
                null,
                bundlePath,
                FormatFailureMessage($"AutoQACNative error on real-game plugin {game}/{plugin.FileName}.", summary, bundlePath),
                null);
        }

        // Snapshot AutoQACNative output bytes BEFORE Layer 4.
        var autoQacBytes = await File.ReadAllBytesAsync(stagedCase.AutoQacTargetPluginPath, ct).ConfigureAwait(false);

        // 2. Run real xEdit on its independent isolated copy.
        var xEditRun = await xEditRunner.RunAsync(new XEditRunRequest
        {
            TargetGame = game,
            StagedExecutablePath = stagedXEditExePath,
            DataDirectory = stagedCase.XEditDataDirectory,
            PluginsTxtPath = stagedCase.XEditPluginsTxtPath,
            TargetPluginFileName = plugin.FileName,
            Timeout = config.PerPluginTimeout
        }, ct).ConfigureAwait(false);

        if (!xEditRun.Succeeded)
        {
            var summary = BuildXEditProcessFailureSummary(game, "RealGameParity", plugin.FileName, xEditRun);
            var bundlePath = failureBundleWriter.WriteBundle(new FailureBundleRequest
            {
                TargetGame = game,
                CaseName = $"realgame_{Path.GetFileNameWithoutExtension(plugin.FileName)}",
                Plugin = plugin,
                InputPluginBytes = inputBytes,
                AutoQacOutputBytes = autoQacBytes,
                XEditOutputPath = stagedCase.XEditTargetPluginPath,
                XEditLogText = xEditRun.RawLogText,
                AutoQacResult = autoQacResult,
                AutoQacRunReport = autoQacReport,
                DiffSummaryOverride = summary
            });

            return new RealGameCaseOutcome(
                false,
                null,
                bundlePath,
                FormatFailureMessage($"xEdit invocation failed for real-game plugin {game}/{plugin.FileName}.", summary, bundlePath),
                null);
        }

        var xEditLog = XEditLogParser.Parse(xEditRun.RawLogText);
        var versionCheck = ParityGate.EnforceXEditVersion(config, xEditLog.XEditVersion, isGoldenCapture: false);

        // Snapshot xEdit output bytes BEFORE Layer 4.
        var xEditBytes = await File.ReadAllBytesAsync(stagedCase.XEditTargetPluginPath, ct).ConfigureAwait(false);

        // Resolve strictly-proven real-game deliberate scopes BEFORE Layer 4 reclean mutates AutoQacTargetPluginPath.
        var oracleOptions = RealGameDeliberateScopeResolver.Resolve(
            game,
            plugin,
            stagedCase.AutoQacDataDirectory,
            stagedCase.AutoQacTargetPluginPath,
            stagedCase.LoadOrderPlugins,
            inputBytes,
            autoQacBytes,
            xEditBytes,
            xEditRun.RawLogText,
            autoQacResult);

        // 3. Layer 4 dual-direction idempotency cross-check (unless SkipReclean is set).
        XEditRunResult? recleanRun = null;
        XEditLogParseResult? recleanLog = null;
        PluginCleaningResult? dryRunResult = null;

        if (!config.SkipReclean)
        {
            recleanRun = await xEditRunner.RunAsync(new XEditRunRequest
            {
                TargetGame = game,
                StagedExecutablePath = stagedXEditExePath,
                DataDirectory = stagedCase.AutoQacDataDirectory,
                PluginsTxtPath = stagedCase.AutoQacPluginsTxtPath,
                TargetPluginFileName = plugin.FileName,
                Timeout = config.PerPluginTimeout
            }, ct).ConfigureAwait(false);

            if (!recleanRun.Succeeded)
            {
                var summary = BuildXEditProcessFailureSummary(game, "RealGameParity (Layer 4 xEdit re-clean)", plugin.FileName, recleanRun);
                var bundlePath = failureBundleWriter.WriteBundle(new FailureBundleRequest
                {
                    TargetGame = game,
                    CaseName = $"realgame_{Path.GetFileNameWithoutExtension(plugin.FileName)}_reclean",
                    Plugin = plugin,
                    InputPluginBytes = inputBytes,
                    AutoQacOutputBytes = autoQacBytes,
                    XEditOutputBytes = xEditBytes,
                    XEditLogText = xEditRun.RawLogText,
                    XEditRecleanLogText = recleanRun.RawLogText,
                    AutoQacResult = autoQacResult,
                    AutoQacRunReport = autoQacReport,
                    DiffSummaryOverride = summary
                });

                return new RealGameCaseOutcome(
                    false,
                    null,
                    bundlePath,
                    FormatFailureMessage($"Layer 4 xEdit re-clean failed for real-game plugin {game}/{plugin.FileName}.", summary, bundlePath),
                    versionCheck.WarningMessage);
            }

            recleanLog = XEditLogParser.Parse(recleanRun.RawLogText);

            var dryRunReport = await autoQacRunner.CleanPluginAsync(
                game,
                stagedCase.XEditDataDirectory,
                stagedCase.XEditPluginsTxtPath,
                plugin,
                CleaningMode.DryRun,
                allowSkipListOverride: true,
                ct).ConfigureAwait(false);

            dryRunResult = dryRunReport.Results.FirstOrDefault(r => r.Plugin.Equals(plugin));
            if (dryRunResult is null || !string.IsNullOrWhiteSpace(dryRunReport.FatalError))
            {
                var summary = $"Layer 4 AutoQACNative DryRun on xEdit output failed for real-game plugin '{plugin.FileName}'. "
                    + $"FatalError: {dryRunReport.FatalError ?? "<missing plugin result>"}.";
                var bundlePath = failureBundleWriter.WriteBundle(new FailureBundleRequest
                {
                    TargetGame = game,
                    CaseName = $"realgame_{Path.GetFileNameWithoutExtension(plugin.FileName)}_dryrun",
                    Plugin = plugin,
                    InputPluginBytes = inputBytes,
                    AutoQacOutputBytes = autoQacBytes,
                    XEditOutputBytes = xEditBytes,
                    XEditLogText = xEditRun.RawLogText,
                    XEditRecleanLogText = recleanRun.RawLogText,
                    AutoQacResult = autoQacResult,
                    AutoQacRunReport = dryRunReport,
                    DiffSummaryOverride = summary
                });

                return new RealGameCaseOutcome(
                    false,
                    null,
                    bundlePath,
                    FormatFailureMessage($"Layer 4 AutoQACNative DryRun failed for real-game plugin {game}/{plugin.FileName}.", summary, bundlePath),
                    versionCheck.WarningMessage);
            }
        }

        // 4. Full 4-layer differential evaluation.
        var oracle = new ParityOracle();
        var verdict = oracle.Evaluate(new ParityEvaluationInput
        {
            TargetGame = game,
            Plugin = plugin,
            AutoQacResult = autoQacResult,
            XEditLog = xEditLog,
            InputPluginBytes = inputBytes,
            AutoQacOutputBytes = autoQacBytes,
            XEditOutputBytes = xEditBytes,
            XEditRecleanOfAutoQacLog = recleanLog,
            AutoQacDryRunOfXEditResult = dryRunResult,
            Options = oracleOptions
        });

        if (!verdict.Passed)
        {
            var bundlePath = failureBundleWriter.WriteBundle(new FailureBundleRequest
            {
                TargetGame = game,
                CaseName = $"realgame_{Path.GetFileNameWithoutExtension(plugin.FileName)}",
                Plugin = plugin,
                InputPluginBytes = inputBytes,
                AutoQacOutputBytes = autoQacBytes,
                XEditOutputBytes = xEditBytes,
                XEditLogText = xEditRun.RawLogText,
                XEditRecleanLogText = recleanRun?.RawLogText,
                AutoQacResult = autoQacResult,
                AutoQacRunReport = autoQacReport,
                Verdict = verdict
            });

            return new RealGameCaseOutcome(
                false,
                verdict,
                bundlePath,
                FormatFailureMessage(
                    $"Real-game differential parity failed for {game}/{plugin.FileName}.",
                    verdict.FormatDiffSummary(),
                    bundlePath),
                versionCheck.WarningMessage);
        }

        return new RealGameCaseOutcome(true, verdict, null, null, versionCheck.WarningMessage);
    }

    private static string BuildXEditProcessFailureSummary(
        TargetGame game,
        string caseName,
        string pluginFileName,
        XEditRunResult run)
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"xEdit process execution failed for {game} / {caseName} ({pluginFileName}).");
        sb.AppendLine(CultureInfo.InvariantCulture, $"TimedOut : {run.TimedOut}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"ExitCode : {run.ExitCode}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Elapsed  : {run.Elapsed}");
        if (!string.IsNullOrWhiteSpace(run.StandardOutput))
        {
            sb.AppendLine("--- StdOut ---");
            sb.AppendLine(run.StandardOutput);
        }

        if (!string.IsNullOrWhiteSpace(run.StandardError))
        {
            sb.AppendLine("--- StdErr ---");
            sb.AppendLine(run.StandardError);
        }

        return sb.ToString();
    }

    private static string FormatFailureMessage(string headline, string diffSummary, string bundlePath)
        => $"{headline}{Environment.NewLine}Failure diagnostic bundle: {bundlePath}{Environment.NewLine}{Environment.NewLine}{diffSummary}";
}
