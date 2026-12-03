using AutoQACNative.Core.Domain;
using AutoQACNative.Parity.Tests.Fixtures;
using AutoQACNative.Parity.Tests.Runner;
using Xunit;

namespace AutoQACNative.Parity.Tests;

/// <summary>
/// Tier 2 live differential parity suite (<c>[Trait("Category", "Parity")]</c>).
/// Runs AutoQACNative and pinned <c>SSEEdit</c>/<c>FO4Edit 4.1.5s</c> side-by-side over every
/// synthetic fixture, enforces all 4 parity oracle layers (including dual-direction idempotency
/// unless <c>AUTOQAC_PARITY_SKIP_RECLEAN=1</c>), and optionally captures/refreshes committed JSON
/// golden manifests when <c>AUTOQAC_UPDATE_GOLDENS=1</c>.
/// </summary>
[Trait("Category", "Parity")]
public sealed class LiveSyntheticParityTests : IClassFixture<ParityXEditSessionFixture>
{
    private readonly ParityXEditSessionFixture _session;

    public LiveSyntheticParityTests(ParityXEditSessionFixture session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    public static TheoryData<TargetGame, string> AllSyntheticFixtures()
    {
        var data = new TheoryData<TargetGame, string>();
        foreach (var fixture in SyntheticFixtureCatalog.All)
        {
            data.Add(fixture.TargetGame, fixture.FixtureId);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(AllSyntheticFixtures))]
    public async Task SyntheticFixture_MatchesLiveXEditQuickAutoClean(TargetGame targetGame, string fixtureId)
    {
        var config = _session.Config;
        var stagedXEditExe = _session.GetOrStageXEditExecutable(targetGame);
        var fixture = SyntheticFixtureCatalog.Get(targetGame, fixtureId);

        var xEditRunner = new XEditProcessRunner(defaultTimeout: config.PerPluginTimeout);
        var autoQacRunner = new AutoQacParityRunner();

        var outcome = await ParityHarnessCoordinator.RunLiveSyntheticCaseAsync(
            fixture: fixture,
            config: config,
            stagedXEditExePath: stagedXEditExe,
            xEditRunner: xEditRunner,
            autoQacRunner: autoQacRunner,
            onXEditVersionDetected: _session.RecordDetectedXEditVersion,
            getDetectedXEditVersion: _session.GetDetectedXEditVersion,
            ct: TestContext.Current.CancellationToken);

        foreach (var warning in outcome.VersionWarnings)
        {
            TestContext.Current.SendDiagnosticMessage("{0}", warning);
        }

        if (outcome.SavedGoldenManifestPath is not null)
        {
            TestContext.Current.SendDiagnosticMessage(
                "Updated golden manifest for {0}/{1}: {2}",
                targetGame,
                fixtureId,
                outcome.SavedGoldenManifestPath);
        }

        if (!outcome.Passed)
        {
            Assert.Fail(outcome.FailureMessage ?? $"Live synthetic parity failed for {targetGame}/{fixtureId}.");
        }
    }
}
