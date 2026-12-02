using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.SkipList;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.SkipList;

public sealed class SkipListServiceTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly ServiceProvider _provider;
    private readonly IAppPaths _appPaths;
    private readonly IGameRegistry _gameRegistry;

    public SkipListServiceTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"SkipList_{Guid.NewGuid():N}");
        var appDir = Path.Combine(_sandboxRoot, "app");
        Directory.CreateDirectory(appDir);

        _appPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = Path.Combine(_sandboxRoot, "config"),
            LocalAppDataDirectory = Path.Combine(_sandboxRoot, "localappdata"),
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });

        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddSingleton(CreateDescriptor(
            TargetGame.SkyrimSE,
            gameMaster: "Skyrim.esm",
            bundledSkipList: Array.Empty<string>()));
        services.AddSingleton(CreateDescriptor(
            TargetGame.Fallout4,
            gameMaster: "Fallout4.esm",
            bundledSkipList:
            [
                "DLCRobot.esm",
                "DLCworkshop01.esm",
                "DLCCoast.esm",
                "DLCworkshop02.esm",
                "DLCworkshop03.esm",
                "DLCNukaWorld.esm",
                "DLCUltraHighResolution.esm"
            ]));

        _provider = services.BuildServiceProvider();
        _gameRegistry = _provider.GetRequiredService<IGameRegistry>();
    }

    public void Dispose()
    {
        _provider.Dispose();
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    private SkipListService CreateService(TimeProvider? timeProvider = null)
        => new(_appPaths, _gameRegistry, logger: null, timeProvider: timeProvider);

    [Theory]
    [InlineData(TargetGame.SkyrimSE, "Skyrim.esm")]
    [InlineData(TargetGame.SkyrimSE, "SKYRIM.ESM")]
    [InlineData(TargetGame.Fallout4, "Fallout4.esm")]
    [InlineData(TargetGame.Fallout4, "fallout4.esm")]
    public void HardBlockedMasters_AreAlwaysSkippedAndNonOverridable(
        TargetGame game,
        string pluginFileName)
    {
        using var service = CreateService();
        var plugin = PluginKey.Parse(pluginFileName);

        service.IsHardBlocked(game, plugin).ShouldBeTrue();
        var evaluation = service.Evaluate(game, plugin);

        evaluation.Decision.ShouldBe(SkipListDecision.HardBlockedMaster);
        evaluation.IsSkipped.ShouldBeTrue();
        evaluation.IsHardBlocked.ShouldBeTrue();
        evaluation.CanOverride.ShouldBeFalse();
        evaluation.Reason.ShouldBe(SkipListEvaluation.HardBlockedMasterReason);
    }

    [Theory]
    [InlineData("DLCRobot.esm")]
    [InlineData("DLCworkshop01.esm")]
    [InlineData("DLCCoast.esm")]
    [InlineData("DLCworkshop02.esm")]
    [InlineData("DLCworkshop03.esm")]
    [InlineData("DLCNukaWorld.esm")]
    [InlineData("DLCUltraHighResolution.esm")]
    public void BundledDefaults_SkipAllSevenFallout4OfficialDlcs(string dlcFileName)
    {
        using var service = CreateService();
        var plugin = PluginKey.Parse(dlcFileName);

        var eval = service.Evaluate(TargetGame.Fallout4, plugin);

        eval.Decision.ShouldBe(SkipListDecision.SkippedByBundledRule);
        eval.IsSkipped.ShouldBeTrue();
        eval.CanOverride.ShouldBeTrue();
        eval.MatchedBundledRule.ShouldNotBeNull();
        eval.MatchedBundledRule.RuleId.ShouldNotBeNullOrWhiteSpace();
        eval.Reason.ShouldNotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(TargetGame.SkyrimSE, "Update.esm")]
    [InlineData(TargetGame.SkyrimSE, "Dawnguard.esm")]
    [InlineData(TargetGame.SkyrimSE, "HearthFires.esm")]
    [InlineData(TargetGame.SkyrimSE, "Dragonborn.esm")]
    [InlineData(TargetGame.SkyrimSE, "ccbgssse001-fish.esm")]
    [InlineData(TargetGame.SkyrimSE, "_ResourcePack.esl")]
    [InlineData(TargetGame.SkyrimSE, "ThirdPartyMod.esp")]
    [InlineData(TargetGame.Fallout4, "ccOTMFO4001-Remnants.esl")]
    [InlineData(TargetGame.Fallout4, "ThirdPartyMod.esp")]
    public void BundledDefaults_LeaveSkyrimOfficialDlcsCreationClubAndThirdPartyPluginsCleanable(
        TargetGame game,
        string pluginFileName)
    {
        using var service = CreateService();
        var evaluation = service.Evaluate(game, PluginKey.Parse(pluginFileName));

        evaluation.Decision.ShouldBe(SkipListDecision.Cleanable);
        evaluation.IsSkipped.ShouldBeFalse();
        evaluation.IsHardBlocked.ShouldBeFalse();
    }

    [Fact]
    public async Task Precedence_HardBlockedMasterCannotBeOverriddenByUserAllowInSkipListJson()
    {
        await WriteRawSkipListAsync(
            """
            {
              "schemaVersion": 1,
              "global": { "skip": [] },
              "games": {
                "SkyrimSE": {
                  "skip": [],
                  "allow": [
                    { "plugin": "Skyrim.esm", "reason": "Hand-edited override attempt" }
                  ]
                },
                "Fallout4": {
                  "skip": [],
                  "allow": [
                    { "plugin": "Fallout4.esm", "reason": "Hand-edited override attempt" }
                  ]
                }
              }
            }
            """);

        using var service = CreateService();
        var loadResult = await service.LoadAsync(TestContext.Current.CancellationToken);

        loadResult.IsValid.ShouldBeTrue();
        service.IsCorrupt.ShouldBeFalse();

        var skyrimEval = service.Evaluate(TargetGame.SkyrimSE, PluginKey.Parse("Skyrim.esm"));
        skyrimEval.Decision.ShouldBe(SkipListDecision.HardBlockedMaster);
        skyrimEval.IsSkipped.ShouldBeTrue();
        skyrimEval.CanOverride.ShouldBeFalse();

        var fo4Eval = service.Evaluate(TargetGame.Fallout4, PluginKey.Parse("Fallout4.esm"));
        fo4Eval.Decision.ShouldBe(SkipListDecision.HardBlockedMaster);
        fo4Eval.IsSkipped.ShouldBeTrue();
        fo4Eval.CanOverride.ShouldBeFalse();

        // Ignored Hard-Blocked Master allow entries must not leak into CurrentDocument or break SaveDocumentAsync.
        service.CurrentDocument.GetGameSection(TargetGame.SkyrimSE).Allow.ShouldBeEmpty();
        service.CurrentDocument.GetGameSection(TargetGame.Fallout4).Allow.ShouldBeEmpty();
        await service.SaveDocumentAsync(service.CurrentDocument, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Precedence_UserAllowOverridesBundledSkipAndBroaderUserSkipRules()
    {
        await WriteRawSkipListAsync(
            """
            {
              "schemaVersion": 1,
              "global": {
                "skip": [
                  { "pattern": "Example*.esp", "match": "glob", "reason": "Global glob exclusion" }
                ]
              },
              "games": {
                "Fallout4": {
                  "skip": [
                    { "pattern": "MyCustomMod.esp", "match": "exact", "reason": "Intentional ITMs" },
                    { "pattern": "Patch_?.esl", "match": "glob", "reason": "Single-char patch glob" }
                  ],
                  "allow": [
                    { "plugin": "DLCRobot.esm", "reason": "User override of bundled DLC rule" },
                    { "plugin": "ExampleOverride.esp", "reason": "Allow despite global glob" }
                  ]
                },
                "SkyrimSE": {
                  "skip": [],
                  "allow": []
                }
              }
            }
            """);

        using var service = CreateService();
        var loadResult = await service.LoadAsync(TestContext.Current.CancellationToken);
        loadResult.IsValid.ShouldBeTrue();

        // User allow overrides bundled Fallout 4 DLC skip and records overridden bundled rule for badge display.
        var dlcRobot = service.Evaluate(TargetGame.Fallout4, PluginKey.Parse("dlcrobot.esm"));
        dlcRobot.Decision.ShouldBe(SkipListDecision.AllowedByUserOverride);
        dlcRobot.IsSkipped.ShouldBeFalse();
        dlcRobot.IsOverrideActive.ShouldBeTrue();
        dlcRobot.OverridesBundledRule.ShouldBeTrue();
        dlcRobot.MatchedBundledRule.ShouldNotBeNull();
        dlcRobot.MatchedAllowOverride.ShouldNotBeNull();
        dlcRobot.MatchedAllowOverride.Reason.ShouldBe("User override of bundled DLC rule");

        // User allow overrides global glob skip in Fallout 4 only (not SkyrimSE).
        var fo4Override = service.Evaluate(TargetGame.Fallout4, PluginKey.Parse("ExampleOverride.esp"));
        fo4Override.Decision.ShouldBe(SkipListDecision.AllowedByUserOverride);
        fo4Override.IsSkipped.ShouldBeFalse();
        fo4Override.OverridesUserSkipRule.ShouldBeTrue();
        fo4Override.MatchedUserRuleScope.ShouldBe(SkipRuleScope.Global);

        var skyrimStillSkipped = service.Evaluate(TargetGame.SkyrimSE, PluginKey.Parse("ExampleOverride.esp"));
        skyrimStillSkipped.Decision.ShouldBe(SkipListDecision.SkippedByUserRule);
        skyrimStillSkipped.IsSkipped.ShouldBeTrue();
        skyrimStillSkipped.MatchedUserRuleScope.ShouldBe(SkipRuleScope.Global);
        skyrimStillSkipped.Reason.ShouldBe("Global glob exclusion");

        // Game-scoped exact skip and ? single-character glob skip.
        var exactSkip = service.Evaluate(TargetGame.Fallout4, PluginKey.Parse("mycustommod.esp"));
        exactSkip.Decision.ShouldBe(SkipListDecision.SkippedByUserRule);
        exactSkip.MatchedUserRuleScope.ShouldBe(SkipRuleScope.Game);
        exactSkip.Reason.ShouldBe("Intentional ITMs");

        var singleCharMatch = service.Evaluate(TargetGame.Fallout4, PluginKey.Parse("Patch_A.esl"));
        singleCharMatch.Decision.ShouldBe(SkipListDecision.SkippedByUserRule);

        var twoCharNoMatch = service.Evaluate(TargetGame.Fallout4, PluginKey.Parse("Patch_AB.esl"));
        twoCharNoMatch.Decision.ShouldBe(SkipListDecision.Cleanable);

        // Other Fallout 4 bundled DLC remains skipped.
        var dlcCoast = service.Evaluate(TargetGame.Fallout4, PluginKey.Parse("DLCCoast.esm"));
        dlcCoast.Decision.ShouldBe(SkipListDecision.SkippedByBundledRule);
    }

    [Fact]
    public async Task GlobMatching_TreatsRegexMetacharactersLiterallyAndMatchesCaseInsensitively()
    {
        await WriteRawSkipListAsync(
            """
            {
              "schemaVersion": 1,
              "global": {
                "skip": [
                  { "pattern": "Mod[1]+(Test).esp", "match": "glob", "reason": "Literal metacharacters" }
                ]
              },
              "games": {}
            }
            """);

        using var service = CreateService();
        (await service.LoadAsync(TestContext.Current.CancellationToken)).IsValid.ShouldBeTrue();

        service.Evaluate(TargetGame.SkyrimSE, PluginKey.Parse("mod[1]+(test).esp"))
            .Decision.ShouldBe(SkipListDecision.SkippedByUserRule);

        // If regex metacharacters leaked, "Mod1(Test).esp" or "Mod1Test.esp" might falsely match.
        service.Evaluate(TargetGame.SkyrimSE, PluginKey.Parse("Mod1(Test).esp"))
            .Decision.ShouldBe(SkipListDecision.Cleanable);
        service.Evaluate(TargetGame.SkyrimSE, PluginKey.Parse("Mod[1]+(Test)Xesp.esp"))
            .Decision.ShouldBe(SkipListDecision.Cleanable);
    }

    [Fact]
    public async Task CrudOperations_PersistCanonicalSchemaVersion1JsonAndSurviveReload()
    {
        var ct = TestContext.Current.CancellationToken;
        using var service = CreateService();
        var changeEvents = 0;
        service.SkipListChanged += (_, _) => changeEvents++;

        await service.AddUserSkipRuleAsync(
            SkipRuleScope.Global,
            game: null,
            pattern: "Example*.esp",
            matchKind: SkipRuleMatchKind.Glob,
            reason: "Global note",
            cancellationToken: ct);

        await service.AddUserSkipRuleAsync(
            SkipRuleScope.Game,
            TargetGame.Fallout4,
            pattern: "MyCustomMod.esp",
            matchKind: SkipRuleMatchKind.Exact,
            reason: "Intentional ITMs",
            cancellationToken: ct);

        await service.AddAllowOverrideAsync(
            TargetGame.Fallout4,
            PluginKey.Parse("DLCRobot.esm"),
            reason: "User override of bundled DLC rule",
            cancellationToken: ct);

        // Hard-Blocked Masters must be rejected when attempting to add an allow override.
        await Should.ThrowAsync<InvalidOperationException>(() => service.AddAllowOverrideAsync(
            TargetGame.SkyrimSE,
            PluginKey.Parse("Skyrim.esm"),
            reason: "Should fail",
            cancellationToken: ct));

        await Should.ThrowAsync<InvalidOperationException>(() => service.AddAllowOverrideAsync(
            TargetGame.Fallout4,
            PluginKey.Parse("Fallout4.esm"),
            reason: "Should fail",
            cancellationToken: ct));

        // Verify canonical JSON format on disk.
        File.Exists(_appPaths.SkipListFilePath).ShouldBeTrue();
        var rawJson = await File.ReadAllTextAsync(_appPaths.SkipListFilePath, ct);
        rawJson.ShouldContain("\"schemaVersion\": 1");
        rawJson.ShouldContain("\"match\": \"glob\"");
        rawJson.ShouldContain("\"match\": \"exact\"");
        rawJson.ShouldContain("\"plugin\": \"DLCRobot.esm\"");
        changeEvents.ShouldBe(3);

        // Reload in a fresh service instance and verify rules & restore-default behavior.
        using var reloaded = CreateService();
        (await reloaded.LoadAsync(ct)).IsValid.ShouldBeTrue();

        reloaded.Evaluate(TargetGame.Fallout4, PluginKey.Parse("DLCRobot.esm"))
            .Decision.ShouldBe(SkipListDecision.AllowedByUserOverride);
        reloaded.Evaluate(TargetGame.Fallout4, PluginKey.Parse("MyCustomMod.esp"))
            .Decision.ShouldBe(SkipListDecision.SkippedByUserRule);
        reloaded.Evaluate(TargetGame.SkyrimSE, PluginKey.Parse("ExamplePatch.esp"))
            .Decision.ShouldBe(SkipListDecision.SkippedByUserRule);

        // One-click "Restore default" removes allow override so bundled FO4 DLC protection resumes.
        (await reloaded.RemoveAllowOverrideAsync(TargetGame.Fallout4, PluginKey.Parse("DLCRobot.esm"), ct))
            .ShouldBeTrue();
        reloaded.Evaluate(TargetGame.Fallout4, PluginKey.Parse("DLCRobot.esm"))
            .Decision.ShouldBe(SkipListDecision.SkippedByBundledRule);

        (await reloaded.RemoveUserSkipRuleAsync(
            SkipRuleScope.Global,
            game: null,
            pattern: "EXAMPLE*.ESP",
            matchKind: SkipRuleMatchKind.Glob,
            cancellationToken: ct)).ShouldBeTrue();
        reloaded.Evaluate(TargetGame.SkyrimSE, PluginKey.Parse("ExamplePatch.esp"))
            .Decision.ShouldBe(SkipListDecision.Cleanable);
    }

    [Theory]
    [InlineData("{ not valid json")]
    [InlineData("{\"schemaVersion\": 99, \"global\": {\"skip\": []}, \"games\": {}}")]
    [InlineData("{\"global\": {\"skip\": []}, \"games\": {}}")]
    [InlineData("{\"schemaVersion\": 1, \"global\": {\"skip\": [{\"pattern\": \"Data\\\\Bad.esp\", \"match\": \"glob\"}]}, \"games\": {}}")]
    [InlineData("{\"schemaVersion\": 1, \"global\": {\"skip\": [{\"pattern\": \"Bad.esp\", \"match\": \"regex\"}]}, \"games\": {}}")]
    [InlineData("{\"schemaVersion\": 1, \"games\": {\"UnknownGame\": {\"skip\": [], \"allow\": []}}}")]
    [InlineData("{\"schemaVersion\": 1, \"global\": {\"skips\": []}, \"games\": {}}")]
    [InlineData("{\"schemaVersion\": 1, \"global\": {\"allow\": []}, \"games\": {}}")]
    [InlineData("{\"schemaVersion\": 1, \"unexpectedRoot\": true, \"global\": {\"skip\": []}, \"games\": {}}")]
    public async Task FailClosed_CorruptOrInvalidSkipListBlocksExecutionAndLeavesFileUntouched(
        string malformedJson)
    {
        var ct = TestContext.Current.CancellationToken;
        await WriteRawSkipListAsync(malformedJson);

        // Even without calling LoadAsync first, Evaluate must fail closed!
        using var lazyService = CreateService();
        Should.Throw<SkipListCorruptException>(() =>
            lazyService.Evaluate(TargetGame.SkyrimSE, PluginKey.Parse("SomeMod.esp")));

        // Explicit LoadAsync reports structured error without throwing and leaves corrupt file untouched on disk.
        using var service = CreateService();
        var loadResult = await service.LoadAsync(ct);

        loadResult.IsValid.ShouldBeFalse();
        loadResult.Error.ShouldNotBeNull();
        loadResult.Error.FilePath.ShouldBe(_appPaths.SkipListFilePath);
        service.IsCorrupt.ShouldBeTrue();
        service.LoadError.ShouldBe(loadResult.Error);

        // Corrupt file must remain completely untouched on disk.
        (await File.ReadAllTextAsync(_appPaths.SkipListFilePath, ct)).ShouldBe(malformedJson);

        // Execution pre-flight, evaluation, and normal writes are all blocked while corrupt.
        Should.Throw<SkipListCorruptException>(() => service.EnsureReadyForExecution());
        Should.Throw<SkipListCorruptException>(() =>
            service.Evaluate(TargetGame.Fallout4, PluginKey.Parse("AnyMod.esp")));
        await Should.ThrowAsync<SkipListCorruptException>(() =>
            service.AddUserSkipRuleAsync(SkipRuleScope.Global, null, "Test.esp", SkipRuleMatchKind.Exact, cancellationToken: ct));

        // Hard-Blocked Master queries remain readable for UI badges even when corrupt.
        service.IsHardBlocked(TargetGame.SkyrimSE, PluginKey.Parse("Skyrim.esm")).ShouldBeTrue();
    }

    [Fact]
    public async Task FailClosed_RepairingFileAndReloadingOrExplicitResetUnblocksExecution()
    {
        var ct = TestContext.Current.CancellationToken;
        const string corruptContent = "{ broken";
        await WriteRawSkipListAsync(corruptContent);

        var fixedTime = new FixedTimeProvider(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        using var service = CreateService(fixedTime);

        (await service.LoadAsync(ct)).IsValid.ShouldBeFalse();
        service.IsCorrupt.ShouldBeTrue();

        // Recovery path 1: Explicit reset quarantines corrupt copy and writes clean schemaVersion 1 document.
        var quarantinePath = await service.ResetCorruptFileAsync(quarantineCorruptCopy: true, cancellationToken: ct);

        quarantinePath.ShouldNotBeNull();
        File.Exists(quarantinePath).ShouldBeTrue();
        (await File.ReadAllTextAsync(quarantinePath, ct)).ShouldBe(corruptContent);

        service.IsCorrupt.ShouldBeFalse();
        service.LoadError.ShouldBeNull();
        service.EnsureReadyForExecution();
        service.Evaluate(TargetGame.Fallout4, PluginKey.Parse("DLCRobot.esm"))
            .Decision.ShouldBe(SkipListDecision.SkippedByBundledRule);

        // Recovery path 2: Manual file repair + LoadAsync reload.
        await WriteRawSkipListAsync("{ broken again");
        (await service.LoadAsync(ct)).IsValid.ShouldBeFalse();
        service.IsCorrupt.ShouldBeTrue();

        await WriteRawSkipListAsync(
            """
            {
              "schemaVersion": 1,
              "global": { "skip": [{ "pattern": "Repaired.esp", "match": "exact", "reason": "Restored" }] },
              "games": {}
            }
            """);

        (await service.LoadAsync(ct)).IsValid.ShouldBeTrue();
        service.IsCorrupt.ShouldBeFalse();
        service.Evaluate(TargetGame.SkyrimSE, PluginKey.Parse("Repaired.esp"))
            .Decision.ShouldBe(SkipListDecision.SkippedByUserRule);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private Task WriteRawSkipListAsync(string json)
    {
        var directory = Path.GetDirectoryName(_appPaths.SkipListFilePath)!;
        Directory.CreateDirectory(directory);
        return File.WriteAllTextAsync(_appPaths.SkipListFilePath, json, TestContext.Current.CancellationToken);
    }

    private static ITargetGameDescriptor CreateDescriptor(
        TargetGame game,
        string gameMaster,
        IReadOnlyList<string> bundledSkipList)
    {
        var descriptor = Substitute.For<ITargetGameDescriptor>();
        var masterKey = PluginKey.Parse(gameMaster);
        descriptor.Game.Returns(game);
        descriptor.DisplayName.Returns(game.ToString());
        descriptor.GameMasterPlugin.Returns(masterKey);
        descriptor.HardBlockedMasters.Returns([masterKey]);
        descriptor.OfficialImplicitMasters.Returns([masterKey, .. bundledSkipList.Select(PluginKey.Parse)]);
        descriptor.CreationClubFileName.Returns($"{masterKey.Name}.ccc");
        descriptor.BundledSkipListPlugins.Returns(bundledSkipList.Select(PluginKey.Parse).ToArray());
        descriptor.LootCoordinates.Returns(new LootGameCoordinates(game.ToString().ToLowerInvariant(), "v0.29", "assets/loot/test.yaml", game.ToString()));
        descriptor.OnamPolicy.Returns(game == TargetGame.Fallout4 ? OnamPolicy.Always : OnamPolicy.EsmAndEslOnly);
        descriptor.StoreDiscoverySpecs.Returns(Array.Empty<GameStoreDiscoverySpec>());
        return descriptor;
    }
}
