using AutoQACNative.Core.Domain;

namespace AutoQACNative.Parity.Tests.Fixtures;

/// <summary>
/// Central registry of all programmatic, byte-deterministic synthetic parity fixtures across both
/// <see cref="TargetGame.SkyrimSE"/> and <see cref="TargetGame.Fallout4"/>.
/// </summary>
public static class SyntheticFixtureCatalog
{
    public static IReadOnlyList<SyntheticFixtureDefinition> SkyrimSe => SkyrimSyntheticFixtures.All;

    public static IReadOnlyList<SyntheticFixtureDefinition> Fallout4 => Fallout4SyntheticFixtures.All;

    public static IReadOnlyList<SyntheticFixtureDefinition> All { get; } =
        SkyrimSyntheticFixtures.All.Concat(Fallout4SyntheticFixtures.All).ToArray();

    public static IReadOnlyList<SyntheticFixtureDefinition> ForGame(TargetGame game)
        => game switch
        {
            TargetGame.SkyrimSE => SkyrimSe,
            TargetGame.Fallout4 => Fallout4,
            _ => throw new ArgumentOutOfRangeException(nameof(game), game, "Unsupported TargetGame.")
        };

    public static SyntheticFixtureDefinition Get(TargetGame game, string fixtureId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fixtureId);

        var match = ForGame(game).FirstOrDefault(f =>
            string.Equals(f.FixtureId, fixtureId, StringComparison.OrdinalIgnoreCase));

        return match ?? throw new KeyNotFoundException(
            $"Synthetic fixture '{fixtureId}' was not found for TargetGame.{game}.");
    }
}
