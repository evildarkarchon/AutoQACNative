using AutoQACNative.Core.Domain;
using AutoQACNative.Parity.Tests.Fixtures;
using AutoQACNative.Parity.Tests.Runner;
using Xunit;

namespace AutoQACNative.Parity.Tests;

/// <summary>
/// Tier 1 committed JSON golden verdict suite (<c>[Trait("Category", "Golden")]</c>).
/// Runs AutoQACNative on every synthetic fixture and verifies outcomes, structural snapshots,
/// TES4 headers, and repaired UDR field-level assertions against committed JSON golden manifests
/// captured from <c>SSEEdit</c>/<c>FO4Edit 4.1.5s</c> (without requiring xEdit on CI).
/// </summary>
[Trait("Category", "Golden")]
public sealed class GoldenParityTests
{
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
    public async Task SyntheticFixture_MatchesCommittedGoldenManifest(TargetGame targetGame, string fixtureId)
    {
        var config = ParityConfigLoader.Load();
        var fixture = SyntheticFixtureCatalog.Get(targetGame, fixtureId);

        if (!ParityHarnessCoordinator.TryLoadGoldenManifest(
                targetGame,
                fixtureId,
                out var manifest,
                out var checkedPaths))
        {
            ParityGate.SkipOrFailIfRequired(
                config,
                $"Golden manifest for {targetGame}/{fixtureId} was not found at {checkedPaths}. "
                + $"Capture committed manifests by running the live Parity suite with {ParityConfigLoader.EnvUpdateGoldens}=1 (companion issue #31).");
        }

        var outcome = await ParityHarnessCoordinator.RunGoldenVerificationAsync(
            fixture,
            manifest,
            ct: TestContext.Current.CancellationToken);

        if (!outcome.Passed)
        {
            Assert.Fail(outcome.FailureMessage ?? $"Golden parity verification failed for {targetGame}/{fixtureId}.");
        }
    }
}
