using AutoQACNative.Core.Domain;
using AutoQACNative.Parity.Tests.Runner;
using Xunit;

namespace AutoQACNative.Parity.Tests;

/// <summary>
/// Per-session fixture for <see cref="RealGameParityTests"/> owning both the lazily staged xEdit
/// executables and the session-level read-only <see cref="RealGameCorpusStager"/> master/archive cache.
/// </summary>
public sealed class RealGameParitySessionFixture : IDisposable
{
    public RealGameParitySessionFixture()
    {
        XEditSession = new ParityXEditSessionFixture();
        CorpusStager = new RealGameCorpusStager();
    }

    public ParityXEditSessionFixture XEditSession { get; }
    public RealGameCorpusStager CorpusStager { get; }
    public ParityConfig Config => XEditSession.Config;

    public void Dispose()
    {
        CorpusStager.Dispose();
        XEditSession.Dispose();
    }
}

/// <summary>
/// Tier 3 local real-game corpus differential parity suite (<c>[Trait("Category", "RealGameParity")]</c>).
/// Never modifies the user's real game installation: stages isolated temp copies of official DLCs
/// and any user-configured mods from <c>parity.local.json</c> with minimal transitive masters and
/// string-bearing archives, then compares AutoQACNative (with <c>allowSkipListOverride: true</c>)
/// against live <c>SSEEdit</c>/<c>FO4Edit 4.1.5s</c> across all 4 oracle layers.
/// </summary>
[Trait("Category", "RealGameParity")]
public sealed class RealGameParityTests : IClassFixture<RealGameParitySessionFixture>
{
    private readonly RealGameParitySessionFixture _session;

    public RealGameParityTests(RealGameParitySessionFixture session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    public static TheoryData<TargetGame, string, bool> RealGameCorpusCases()
    {
        var data = new TheoryData<TargetGame, string, bool>();
        var seen = new HashSet<(TargetGame Game, string Plugin)>(new GamePluginComparer());

        void AddCase(TargetGame game, string pluginFileName, bool isOptional)
        {
            if (seen.Add((game, pluginFileName)))
            {
                data.Add(game, pluginFileName, isOptional);
            }
        }

        // Default Skyrim SE official DLC corpus
        foreach (var plugin in RealGameCorpusStager.DefaultSkyrimOfficialCorpus)
        {
            AddCase(TargetGame.SkyrimSE, plugin.FileName, isOptional: false);
        }

        // Default Fallout 4 official DLC corpus + optional Ultra High Resolution pack
        foreach (var plugin in RealGameCorpusStager.DefaultFallout4OfficialCorpus)
        {
            AddCase(TargetGame.Fallout4, plugin.FileName, isOptional: false);
        }

        AddCase(TargetGame.Fallout4, RealGameCorpusStager.Fallout4OptionalUltraHighResPlugin.FileName, isOptional: true);

        // Append any user-configured local mods declared in parity.local.json / AUTOQAC_PARITY_CONFIG
        try
        {
            var config = ParityConfigLoader.Load();
            foreach (var game in new[] { TargetGame.SkyrimSE, TargetGame.Fallout4 })
            {
                foreach (var configuredPlugin in config.GetAdditionalRealGamePlugins(game))
                {
                    AddCase(game, configuredPlugin, isOptional: false);
                }
            }
        }
        catch
        {
            // Keep test discovery resilient; config loading errors will surface cleanly during test execution.
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RealGameCorpusCases))]
    public async Task RealGamePlugin_MatchesLiveXEditQuickAutoClean(
        TargetGame targetGame,
        string pluginFileName,
        bool isOptional)
    {
        var config = _session.Config;
        var stagedXEditExe = _session.XEditSession.GetOrStageXEditExecutable(targetGame);

        var source = _session.CorpusStager.ResolveGameSource(targetGame, config);
        if (source is null)
        {
            ParityGate.SkipOrFailIfRequired(
                config,
                $"No {targetGame} installation or Data/ directory override was found. Install the game or set skyrimDataDirectory/fallout4DataDirectory in {ParityConfig.DefaultConfigFileName}.");
        }

        var sourcePluginPath = Path.Combine(source.DataDirectory, pluginFileName);
        if (!File.Exists(sourcePluginPath))
        {
            if (isOptional)
            {
                Assert.Skip($"Optional {targetGame} plugin '{pluginFileName}' is not installed in '{source.DataDirectory}'.");
            }

            ParityGate.SkipOrFailIfRequired(
                config,
                $"Real-game plugin '{pluginFileName}' was not found in {targetGame} Data directory '{source.DataDirectory}'.");
        }

        var pluginKey = PluginKey.Parse(pluginFileName);
        using var stagedCase = _session.CorpusStager.StagePluginCase(
            targetGame,
            source.DataDirectory,
            pluginKey,
            source.SourcePluginsTxtPath);

        var xEditRunner = new XEditProcessRunner(defaultTimeout: config.PerPluginTimeout);
        var autoQacRunner = new AutoQacParityRunner();

        var outcome = await ParityHarnessCoordinator.RunRealGameCaseAsync(
            game: targetGame,
            plugin: pluginKey,
            stagedCase: stagedCase,
            config: config,
            stagedXEditExePath: stagedXEditExe,
            xEditRunner: xEditRunner,
            autoQacRunner: autoQacRunner,
            ct: TestContext.Current.CancellationToken);

        if (outcome.VersionWarning is not null)
        {
            TestContext.Current.SendDiagnosticMessage("{0}", outcome.VersionWarning);
        }

        if (!outcome.Passed)
        {
            Assert.Fail(outcome.FailureMessage ?? $"Real-game differential parity failed for {targetGame}/{pluginFileName}.");
        }
    }

    private sealed class GamePluginComparer : IEqualityComparer<(TargetGame Game, string Plugin)>
    {
        public bool Equals((TargetGame Game, string Plugin) x, (TargetGame Game, string Plugin) y)
            => x.Game == y.Game && string.Equals(x.Plugin, y.Plugin, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((TargetGame Game, string Plugin) obj)
            => HashCode.Combine(obj.Game, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Plugin));
    }
}
